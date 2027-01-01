using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;

namespace Proteus.Services;

// ── The engine's view of the outside world ─────────────────────────────────────

/// <summary>
/// The harness's hook around a gear write (D23): <see cref="Before"/> records the mod's Before value first and may refuse
/// (a reason), <see cref="After"/> notes the write. Absent outside harness builds.
/// </summary>
public interface IGearWriteObserver
{
    /// <summary>The harness has something recorded, so gear writes are recorded too.</summary>
    bool Recording { get; }

    /// <summary>Null to go ahead, or why the write must not be made (<c>record-failed</c>, …).</summary>
    string? Before(Guid collection, string mod);

    void After(Guid collection, string mod);
}

/// <summary>Everything the engine reads from and writes to: Penumbra, discovery, presets, the compositor.</summary>
public interface IGearBindingPort
{
    /// <summary>The player's collection, or null when Penumbra isn't answering.</summary>
    Guid? Collection();

    /// <summary>
    /// Every configured mod's permanent setting in the collection (inheritance resolved, temporary settings ignored).
    /// Mods never configured there are absent. Null when unreadable.
    /// </summary>
    IReadOnlyDictionary<string, ModSettingState>? PermanentSettings(Guid collection);

    /// <summary>One mod's permanent setting: <see cref="ModSettingState.Unset"/> when not configured, null when unreadable.</summary>
    ModSettingState? PermanentSetting(Guid collection, string mod);

    /// <summary>Whether a temporary setting (another plugin's) hides the permanent one. Never cleared by gear bindings.</summary>
    bool HeldTemporarily(Guid collection, string mod);

    /// <summary>
    /// The discovered Proteus mods' directories, or null when discovery has nothing yet. With <paramref name="strict"/>, also
    /// null when Penumbra didn't answer every question: an operation on a piece that already owns mods must not read a mod
    /// left out of an incomplete answer as uninstalled, or it would put that mod back while the piece is worn.
    /// </summary>
    IReadOnlyList<string>? ProteusMods(bool strict = false);

    /// <summary>The Proteus mods outside <paramref name="bound"/> that ship their own Penumbra content (never switched off).</summary>
    IReadOnlyCollection<string> ContentPublishing(IReadOnlyCollection<string> bound);

    /// <summary>The mod's option groups and their options, or null when its manifest can't be read.</summary>
    IReadOnlyDictionary<string, HashSet<string>>? OptionCatalogue(string mod);

    PenumbraApiEc SetEnabled(Guid collection, string mod, bool enabled);
    PenumbraApiEc SetPriority(Guid collection, string mod, int priority);
    PenumbraApiEc SetOptions(Guid collection, string mod, string group, IReadOnlyList<string> options);
    PenumbraApiEc SetInherited(Guid collection, string mod);

    /// <summary>Unpin a preset on the mod (D5); true when one was pinned.</summary>
    bool UnpinPreset(string mod);

    void Recomposite(string reason);

    /// <summary>The mod ships its own Penumbra content (models, textures), which a recomposite alone doesn't reload.</summary>
    bool ShipsContent(string mod);

    /// <summary>Redraw the character once so the game loads the models a mod's change brought or took away.</summary>
    void RedrawModels(string cause);

    /// <summary>Our own writes must not echo back as setting changes (<c>CompositorService.SuppressModSettingEvents</c>).</summary>
    IDisposable SuppressModSettingEvents();

    IGearWriteObserver? Observer { get; }
}

public enum WriteOutcomeKind { Written, Refused, Partial }

/// <summary>What one mod's writes came to (D12). <c>AllNothingChanged</c>: Penumbra had nothing to change.</summary>
public readonly record struct GearWriteOutcome(WriteOutcomeKind Kind, bool AllNothingChanged, string? Reason = null)
{
    public bool Ok => Kind == WriteOutcomeKind.Written;
}

/// <summary>One step of a decision, as the harness view and the log show it.</summary>
public sealed record GearStep(string Mod, GearKey Slot, string Step);

/// <summary>One piece the release work handled (D24).</summary>
public sealed record GearReleased(GearKey Key, string From, string Result);

/// <summary>What the last settle or action decided.</summary>
public sealed class GearDecision
{
    public DateTime AtUtc { get; init; } = DateTime.UtcNow;
    public string Outcome { get; set; } = "applied";
    public List<string> Slots { get; } = new();
    public List<(string Mod, GearKey Slot)> Winners { get; } = new();
    public List<(string Mod, GearKey Slot)> Losers { get; } = new();
    public List<GearStep> Steps { get; } = new();
    public List<(string Mod, string Reason)> Skipped { get; } = new();
    public List<GearReleased> Released { get; } = new();
    public bool AutomationHoldCapped { get; set; }
}

/// <summary>What <see cref="GearBindingEngine.QuiesceHarness"/> did.</summary>
public readonly record struct QuiesceResult(int Forgotten, int Kept, bool RolledBack);

/// <summary>What <see cref="GearBindingEngine.SettleRelease"/> did; <c>NeedsPenumbra</c> keeps the work for a retry.</summary>
public sealed record ReleaseReport(bool NeedsPenumbra, IReadOnlyList<GearReleased> Released);

/// <summary>
/// Applies and puts back gear bindings (D29). One ledger entry per mod a binding wrote records the mod's original value,
/// what was written and who owns it; only the owner leaving writes the mod back — to the next worn claimant's value, to
/// the original, or off when the piece brought it on. A piece first seen already worn is recorded too, without a write
/// (<see cref="Track"/>). A binding's captured colours, layer settings and stack order ride on the compositor's gear layer.
/// Framework thread only.
/// </summary>
public sealed class GearBindingEngine
{
    private readonly GearBindingStore store;
    private readonly IGearBindingPort port;
    private readonly OverlayOverrideBag bag;
    private readonly IPluginLog log;
    private readonly Action? storeChanged;

    private List<GearApplication> active = new();
    private Dictionary<string, LedgerEntry> ledger = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, GearKey> bagOwner = new(StringComparer.OrdinalIgnoreCase);
    private long counter;

    // ── Harness state (D24) ────────────────────────────────────────────────────

    // The bag owners are not part of it: they say what is published now, and SyncBag republishes only what differs.
    private sealed record EngineSnapshot(List<GearApplication> Active, Dictionary<string, LedgerEntry> Ledger);

    private EngineSnapshot? snapshot;

    /// <summary>Pieces a harness session applied that were forgotten at put-back; re-published colours only at release.</summary>
    public HashSet<GearKey> QuiescedKeys { get; } = new();

    /// <summary>A put-back quiesced and the release work hasn't run yet.</summary>
    public bool ReleaseOwed { get; private set; }

    public GearBindingEngine(GearBindingStore store, IGearBindingPort port, OverlayOverrideBag bag, IPluginLog log,
        Action? storeChanged = null)
    {
        this.store        = store;
        this.port         = port;
        this.bag          = bag;
        this.log          = log;
        this.storeChanged = storeChanged;
    }

    // ── Reading ─────────────────────────────────────────────────────────────────

    public GearBindingStore Store => store;
    public OverlayOverrideBag Bag => bag;
    public IReadOnlyList<GearApplication> Active => active;
    public IReadOnlyDictionary<string, LedgerEntry> Ledger => ledger;
    public GearDecision? LastDecision { get; set; }

    /// <summary>Record a settle that wrote nothing (the harness view's <c>lastDecision</c>).</summary>
    public void Note(string outcome, IEnumerable<string>? slots = null, IEnumerable<GearReleased>? released = null)
    {
        var d = new GearDecision { Outcome = outcome };
        if (slots != null) d.Slots.AddRange(slots);
        if (released != null) d.Released.AddRange(released);
        LastDecision = d;
    }

    /// <summary>
    /// The release work gave up (Penumbra not answering): every piece it would have put back or re-published is named
    /// <c>gave-up</c>, then the harness state is cleared.
    /// </summary>
    public void ReleaseGaveUp(IReadOnlyDictionary<string, ulong> worn)
    {
        bool IsWorn(GearKey k) => worn.TryGetValue(k.Slot, out var id) && id == k.ItemId;
        var released = active.Where(a => !IsWorn(a.Key)).Select(a => new GearReleased(a.Key, "active", "gave-up"))
            .Concat(QuiescedKeys.Where(k => IsWorn(k) && ActiveFor(k) == null).Select(k => new GearReleased(k, "quiesced", "gave-up")))
            .ToList();
        Note("absorbed-put-back", released: released);
        ClearHarnessState("gave-up");
    }

    /// <summary>The piece owns at least one ledger entry (a put-back is riding on it).</summary>
    private bool Owns(GearKey key) => ledger.Values.Any(e => e.Owner == key);

    /// <summary>
    /// Debug builds check invariant (L) after each operation and log a break (never <c>Debug.Assert</c>: with no debugger
    /// attached that ends the game process). Compiled out of Release builds.
    /// </summary>
    [System.Diagnostics.Conditional("DEBUG")]
    private void CheckInvariant(string after)
    {
        var bad = InvariantViolations();
        if (bad.Count > 0)
            log.Error("[Proteus] gear-binding: ledger invariant broken after {0}: {1}", after, string.Join("; ", bad));
    }

    public bool HasSnapshot => snapshot != null;
    public int SnapshotLedgerCount => snapshot?.Ledger.Count ?? 0;

    /// <summary>Active keys that were not in the harness snapshot (created during the session); empty with none.</summary>
    public bool IsSessionCreated(GearKey key) => snapshot != null && snapshot.Active.All(a => a.Key != key);

    public GearApplication? ActiveFor(GearKey key) => active.FirstOrDefault(a => a.Key == key);

    /// <summary>The piece whose captured colours the mod shows, if any.</summary>
    public GearKey? BagOwnerOf(string mod) => bagOwner.TryGetValue(mod, out var k) ? k : null;

    public bool Drives(string mod) => bagOwner.ContainsKey(mod) && bag.Governs(mod);

    // ── A mutation ──────────────────────────────────────────────────────────────

    private sealed class Mutation
    {
        public Guid Coll;
        public Dictionary<string, ModSettingState> Live = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Stale = new(StringComparer.OrdinalIgnoreCase);
        public bool Loaded;
        public bool Bypass;
        public bool Wrote;
        public readonly List<(GearKey Piece, PriorityWrite Write)> Priorities = new();

        /// <summary>Each written mod's state before the batch's first write, for the redraw decision.</summary>
        public readonly Dictionary<string, ModSettingState> Before = new(StringComparer.OrdinalIgnoreCase);
        public readonly GearDecision Decision = new();
    }

    private Mutation Begin(bool snapshotFirst = true, bool bypassObserver = false)
    {
        if (snapshotFirst && !bypassObserver) EnsureSnapshot();
        return new Mutation { Bypass = bypassObserver };
    }

    /// <summary>Read the collection and every permanent setting once; false when Penumbra isn't answering.</summary>
    private bool Load(Mutation mu)
    {
        if (mu.Loaded) return true;
        if (port.Collection() is not { } coll) return false;
        var all = port.PermanentSettings(coll);
        if (all == null) return false;
        mu.Coll = coll;
        mu.Live = new Dictionary<string, ModSettingState>(all, StringComparer.OrdinalIgnoreCase);
        mu.Loaded = true;
        return true;
    }

    /// <summary>The live cache's value of a mod (absent → Unset); a stale one is re-read, and null if that fails.</summary>
    private ModSettingState? LiveOf(Mutation mu, string mod)
    {
        if (mu.Stale.Remove(mod))
        {
            if (port.PermanentSetting(mu.Coll, mod) is not { } fresh) return null;
            mu.Live[mod] = fresh;
            return fresh;
        }
        return mu.Live.TryGetValue(mod, out var s) ? s : ModSettingState.Unset;
    }

    private void End(Mutation mu, GearKey? actor, IReadOnlyCollection<string>? force, string reason)
    {
        if (mu.Loaded) ReleaseOrphans(mu);
        bool bagChanged = SyncBag(actor, force);
        VerifyPriorities(mu);
        LastDecision = mu.Decision;
        CheckInvariant(reason);
        RedrawChangedContent(mu);
        if (mu.Wrote || bagChanged) port.Recomposite($"gear-binding:{reason}");
    }

    /// <summary>
    /// One redraw when the batch changed a mod that ships its own files (see <see cref="GearBindingPlanner.NeedsRedraw"/>);
    /// a recomposite's in-place reload loads no model. A mod that can't be read back counts as changed.
    /// </summary>
    private void RedrawChangedContent(Mutation mu)
    {
        var changed = mu.Before
            .Where(kv => LiveOf(mu, kv.Key) is not { } now || GearBindingPlanner.NeedsRedraw(kv.Value, now))
            .Select(kv => kv.Key).Where(port.ShipsContent)
            .OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList();
        if (changed.Count > 0) port.RedrawModels($"gear binding: {string.Join(", ", changed)}");
    }

    /// <param name="sessionBind">A harness bind, which the session counts as recorded only once it is done.</param>
    private void EnsureSnapshot(bool sessionBind = false)
    {
        if (snapshot != null || (!sessionBind && port.Observer?.Recording != true)) return;
        snapshot = new EngineSnapshot(
            active.Select(a => a.Clone()).ToList(),
            new Dictionary<string, LedgerEntry>(ledger, StringComparer.OrdinalIgnoreCase));
        log.Debug("[Proteus] gear-binding: harness snapshot taken ({0} piece(s), {1} record(s))", active.Count, ledger.Count);
    }

    // ── Writing one mod ─────────────────────────────────────────────────────────

    private GearWriteOutcome Write(Mutation mu, string mod, IReadOnlyList<Func<PenumbraApiEc>> writes)
    {
        var obs = mu.Bypass ? null : port.Observer;
        bool asked = false;
        if (obs?.Recording == true)
        {
            if (obs.Before(mu.Coll, mod) is { } refusal) return new GearWriteOutcome(WriteOutcomeKind.Refused, false, refusal);
            asked = true;
        }

        mu.Before.TryAdd(mod, mu.Live.TryGetValue(mod, out var was) ? was : ModSettingState.Unset);
        int accepted = 0;
        bool allNothing = true;
        try
        {
            foreach (var w in writes)
            {
                var ec = w();
                if (ec is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged)
                {
                    accepted++;
                    if (ec != PenumbraApiEc.NothingChanged) allNothing = false;
                    continue;
                }
                if (accepted > 0) mu.Wrote = true;
                return new GearWriteOutcome(accepted == 0 ? WriteOutcomeKind.Refused : WriteOutcomeKind.Partial, false, ec.ToString());
            }
        }
        finally
        {
            if (asked) obs!.After(mu.Coll, mod);
        }

        if (!allNothing) mu.Wrote = true;
        return new GearWriteOutcome(WriteOutcomeKind.Written, allNothing);
    }

    private static ProteusModBinding? CapturedFor(GearBinding b, string mod)
        => b.Mods.FirstOrDefault(m => string.Equals(m.ModDirectory, mod, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Write one binding's value for a mod <see cref="GearBindingPlanner.Resolve"/> gave it, and record it (D29). On a
    /// refusal or a partial write the ledger is unchanged.
    /// </summary>
    private GearWriteOutcome Take(Mutation mu, GearApplication app, string mod, bool handOver)
    {
        if (!app.Claims.TryGetValue(mod, out var kind)) return new GearWriteOutcome(WriteOutcomeKind.Refused, false, "not-claimed");

        // 1. An entry from another collection is dropped and the take starts fresh.
        if (ledger.TryGetValue(mod, out var old) && old.Collection != mu.Coll)
        {
            ledger.Remove(mod);
            mu.Decision.Steps.Add(new GearStep(mod, old.Owner, "skipped-collection"));
            log.Information("[Proteus] gear-binding: {0}'s put-back record was for another collection; dropped", mod);
        }

        if (LiveOf(mu, mod) is not { } live)
        {
            mu.Decision.Steps.Add(new GearStep(mod, app.Key, "write-failed"));
            log.Warning("[Proteus] gear-binding: {0} could not be read back; not written for {1}", mod, Describe(app.Key));
            return new GearWriteOutcome(WriteOutcomeKind.Refused, false, "unreadable");
        }

        // 2. The option writes, in the mod's own group spelling.
        var captured = kind == ClaimKind.Explicit ? CapturedFor(app.Binding, mod) : null;
        var writes = new List<(string Group, List<string> Selection)>();
        if (captured != null)
        {
            var catalogue = port.OptionCatalogue(mod);
            var plan = PresetService.PlanOptionWrites(captured.Options, catalogue is null ? null : new(catalogue, StringComparer.OrdinalIgnoreCase));
            foreach (var (g, sel) in plan.Writes) writes.Add((GearBindingPlanner.GroupSpelling(g, catalogue, live.Options), sel));
            if (plan.MissingGroups.Count > 0 || plan.MissingOptions.Count > 0)
            {
                mu.Decision.Skipped.Add((mod, "missing-options"));
                log.Information("[Proteus] gear-binding: {0} for {1}: {2} missing group(s), {3} missing option(s) left out",
                    mod, Describe(app.Key), plan.MissingGroups.Count, plan.MissingOptions.Count);
            }
        }

        // 3. The latest act wins over a pinned preset.
        if (port.UnpinPreset(mod))
            log.Information("[Proteus] gear-binding: {0}'s pinned preset unpinned by {1}", mod, Describe(app.Key));

        if (port.HeldTemporarily(mu.Coll, mod))
            log.Information("[Proteus] gear-binding: {0} is held by a temporary setting; {1}'s value shows once the hold is released",
                mod, Describe(app.Key));

        // 4. The write.
        var coll = mu.Coll;
        PenumbraApiEc? priorityEc = null;
        var calls = new List<Func<PenumbraApiEc>>();
        if (captured != null)
        {
            calls.Add(() => port.SetEnabled(coll, mod, captured.Enabled));
            calls.Add(() => (priorityEc = port.SetPriority(coll, mod, captured.Priority)).Value);
            foreach (var (g, sel) in writes)
            {
                var (group, selection) = (g, sel);
                calls.Add(() => port.SetOptions(coll, mod, group, selection));
            }
        }
        else
        {
            calls.Add(() => port.SetEnabled(coll, mod, false));
        }

        var outcome = Write(mu, mod, calls);
        if (captured != null && priorityEc is { } pec && PriorityWriteCheck.Accepted(pec, out var already))
            mu.Priorities.Add((app.Key, new PriorityWrite(mod, captured.Priority, already)));

        // 5. Refused or partial: the ledger is unchanged.
        if (!outcome.Ok)
        {
            if (outcome.Kind == WriteOutcomeKind.Partial) mu.Stale.Add(mod);
            if (!handOver)
            {
                mu.Decision.Steps.Add(new GearStep(mod, app.Key, "write-failed"));
                if (outcome.Reason != null) mu.Decision.Skipped.Add((mod, outcome.Reason));
            }
            log.Warning("[Proteus] gear-binding: {0} not written for {1} ({2}, {3})", mod, Describe(app.Key),
                outcome.Kind, outcome.Reason ?? "?");
            return outcome;
        }

        // 6. Record it.
        var value = GearBindingPlanner.TakeValue(captured, writes, kind, live, captured?.Priority ?? live.Priority,
            outcome.AllNothingChanged);
        mu.Live[mod] = value;
        var groups = new HashSet<string>(writes.Select(w => w.Group), StringComparer.OrdinalIgnoreCase);

        if (ledger.TryGetValue(mod, out var e))
        {
            if (!SameFull(e.Written, live))
                log.Debug("[Proteus] gear-binding: {0} had been changed since {1} wrote it; {2} writes over it",
                    mod, Describe(e.Owner), Describe(app.Key));
            ledger[mod] = GearBindingPlanner.MoveTo(e, app, mod, live, active) with
            {
                Written = value, WrittenGroups = groups, HandSet = false,
            };
        }
        else
        {
            ledger[mod] = new LedgerEntry(live, value, groups, app.Key, kind, mu.Coll);
        }

        app.OverridesOnly = false;
        app.HeldBack.Remove(mod);
        if (!handOver) mu.Decision.Steps.Add(new GearStep(mod, app.Key, "wrote"));
        return outcome;
    }

    private static bool SameFull(ModSettingState a, ModSettingState b) => ModSettingState.Equivalent(a, b);

    /// <summary>Put a mod back to its entry's original value (D29 step 4), in the mod's current group spelling.</summary>
    private GearWriteOutcome WriteOriginal(Mutation mu, string mod, LedgerEntry e, ModSettingState live)
    {
        var o = e.Original;
        var coll = mu.Coll;
        var calls = new List<Func<PenumbraApiEc>>();
        if (o.Inherits)
        {
            calls.Add(() => port.SetInherited(coll, mod));
        }
        else
        {
            calls.Add(() => port.SetEnabled(coll, mod, o.Enabled));
            calls.Add(() => port.SetPriority(coll, mod, o.Priority));
            // Every group the original holds, not just the last writer's: an earlier owner may have written another
            // group before handing the mod over. Unchanged groups answer NothingChanged; a group the mod no longer has
            // is left out rather than failing the put-back.
            var catalogue = o.Options.Count > 0 ? port.OptionCatalogue(mod) : null;
            foreach (var (g, sel) in o.Options)
            {
                var group = GearBindingPlanner.GroupSpelling(g, catalogue, live.Options);
                bool exists = catalogue != null
                    ? catalogue.ContainsKey(group)
                    : GearBindingPlanner.TryGetGroup(live.Options, group, out _);
                if (!exists) continue;
                var selection = sel.ToList();
                calls.Add(() => port.SetOptions(coll, mod, group, selection));
            }
        }

        var outcome = Write(mu, mod, calls);
        if (outcome.Ok)
            mu.Live[mod] = o;
        else
            mu.Stale.Add(mod);
        return outcome;
    }

    /// <summary>Switch a mod off and nothing else: its options and priority stay as they are.</summary>
    private GearWriteOutcome SwitchOff(Mutation mu, string mod, ModSettingState live)
    {
        var coll = mu.Coll;
        var outcome = Write(mu, mod, [() => port.SetEnabled(coll, mod, false)]);
        if (!outcome.Ok) mu.Stale.Add(mod);
        else if (!outcome.AllNothingChanged) mu.Live[mod] = live with { Enabled = false, Inherits = false };
        return outcome;
    }

    // ── Pieces first seen already worn ──────────────────────────────────────────

    /// <summary>
    /// Record the mods a piece that is already worn brings on, with no write: what they were before it went on is unknown,
    /// so they go off with it. A mod another piece had switched off with the others and that is on again (the player did
    /// that) is taken over from it; one another piece ticks stays that piece's until it leaves. A record from another
    /// collection ends here, as in <see cref="Take"/>.
    /// </summary>
    /// <param name="only">Look at this mod alone; null looks at every mod the piece claims.</param>
    private void Track(Mutation mu, GearApplication app, string? only = null)
    {
        foreach (var mod in app.Claims.Keys.ToList())
        {
            if (only != null && !string.Equals(mod, only, StringComparison.OrdinalIgnoreCase)) continue;
            if (!GearBindingPlanner.BringsOn(app, mod) || GearBindingPlanner.Resolve(mod, active) != app) continue;
            bool had = ledger.TryGetValue(mod, out var e) && e.Collection == mu.Coll;
            if (had && e.Kind == ClaimKind.Explicit) continue;
            if (LiveOf(mu, mod) is not { Enabled: true } live) continue;

            var groups = CapturedGroups(app.Binding, mod, live);
            bool handSet = IsHandSet(app.Binding, mod, live);
            ledger[mod] = had
                ? e with
                {
                    Owner = app.Key, Kind = ClaimKind.Explicit, Written = live, WrittenGroups = groups, TurnsOff = true, HandSet = handSet,
                }
                : new LedgerEntry(live, live, groups, app.Key, ClaimKind.Explicit, mu.Coll, TurnsOff: true, HandSet: handSet);
            log.Debug("[Proteus] gear-binding: {0} counts as brought by {1}, already worn; it goes off with it", mod, Describe(app.Key));
        }
    }

    /// <summary>The mod isn't set as the binding holds it, so its settings are saved nowhere else.</summary>
    private static bool IsHandSet(GearBinding binding, string mod, ModSettingState live)
        => CapturedFor(binding, mod) is not { } captured || !GearBindingPlanner.AsCaptured(captured, live);

    /// <summary>The option groups the binding captured for the mod that it has now, in its own spelling.</summary>
    private static HashSet<string> CapturedGroups(GearBinding binding, string mod, ModSettingState live)
    {
        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (CapturedFor(binding, mod) is { } captured)
            foreach (var g in captured.Options.Keys)
                if (GearBindingPlanner.TryGetGroup(live.Options, g, out _))
                    groups.Add(GearBindingPlanner.GroupSpelling(g, null, live.Options));
        return groups;
    }

    // ── Departures ──────────────────────────────────────────────────────────────

    /// <summary>Give an entry to another worn claimant with no write: it keeps the mod's value until it comes off.</summary>
    private void Reown(string mod, LedgerEntry e, GearApplication succ, ModSettingState live)
    {
        var newKind = succ.Claims[mod];
        var groups = e.Kind == ClaimKind.Implicit && newKind == ClaimKind.Explicit
            ? new HashSet<string>(e.Written.Options.Keys, StringComparer.OrdinalIgnoreCase)
            : e.WrittenGroups;
        ledger[mod] = GearBindingPlanner.MoveTo(e, succ, mod, live, active) with { WrittenGroups = groups };
        succ.OverridesOnly = false;
    }

    /// <summary>
    /// Every entry whose owner left or no longer claims its mod: skipped (other collection), left (the player changed
    /// it), handed to the next worn claimant, switched off (the piece brought it on), or put back to its original (D29).
    /// </summary>
    private void ReleaseOrphans(Mutation mu)
    {
        foreach (var (mod, e) in ledger.ToList())
        {
            var owner = active.FirstOrDefault(a => a.Key == e.Owner);
            bool orphan = owner == null
                       || !owner.Claims.TryGetValue(mod, out var k)
                       || (e.Kind == ClaimKind.Explicit && k == ClaimKind.Implicit);
            if (!orphan) continue;

            if (e.Collection != mu.Coll)
            {
                ledger.Remove(mod);
                mu.Decision.Steps.Add(new GearStep(mod, e.Owner, "skipped-collection"));
                log.Information("[Proteus] gear-binding: {0} left as it is: {1} set it in another collection", mod, Describe(e.Owner));
                continue;
            }

            if (LiveOf(mu, mod) is not { } live)
            {
                ledger.Remove(mod);
                mu.Decision.Steps.Add(new GearStep(mod, e.Owner, "write-failed"));
                log.Warning("[Proteus] gear-binding: {0} could not be read back; {1}'s put-back dropped", mod, Describe(e.Owner));
                continue;
            }

            var step = GearBindingPlanner.PlanRelease(mod, e, live, mu.Coll, GearBindingPlanner.Resolve(mod, active),
                ownerLeft: owner == null);
            switch (step.Kind)
            {
                case ReleaseKind.LeaveChanged:
                    ledger.Remove(mod);
                    mu.Decision.Steps.Add(new GearStep(mod, e.Owner, "left-changed"));
                    log.Information("[Proteus] gear-binding: {0} left as you set it ({1} came off)", mod, Describe(e.Owner));
                    break;

                case ReleaseKind.HandTo:
                {
                    var succ = step.Successor!;
                    var r = Take(mu, succ, mod, handOver: true);
                    if (r.Ok)
                    {
                        mu.Decision.Steps.Add(new GearStep(mod, succ.Key, "handed-over"));
                        log.Information("[Proteus] gear-binding: {0} handed over from {1} to {2}", mod, Describe(e.Owner), Describe(succ.Key));
                    }
                    else if (r.Kind == WriteOutcomeKind.Refused)
                    {
                        Reown(mod, e, succ, live);
                        mu.Decision.Steps.Add(new GearStep(mod, succ.Key, "hand-over-refused"));
                        log.Warning("[Proteus] gear-binding: {0} could not be handed to {1} ({2}); it keeps {3}'s value until {1} comes off",
                            mod, Describe(succ.Key), r.Reason ?? "?", Describe(e.Owner));
                    }
                    else
                    {
                        ledger.Remove(mod);
                        mu.Decision.Steps.Add(new GearStep(mod, succ.Key, "write-failed"));
                    }
                    break;
                }

                case ReleaseKind.KeepForSuccessor:
                    Reown(mod, e, step.Successor!, live);
                    mu.Decision.Steps.Add(new GearStep(mod, step.Successor!.Key, "kept-change"));
                    log.Information("[Proteus] gear-binding: {0} stays as you set it and now goes with {1}", mod,
                        Describe(step.Successor!.Key));
                    break;

                case ReleaseKind.LeaveOn:
                    ledger.Remove(mod);
                    mu.Decision.Steps.Add(new GearStep(mod, e.Owner, "left-on"));
                    break;

                case ReleaseKind.TurnOff:
                {
                    var r = SwitchOff(mu, mod, live);
                    ledger.Remove(mod);
                    mu.Decision.Steps.Add(new GearStep(mod, e.Owner, r.Ok ? "switched-off" : "write-failed"));
                    if (r.Ok)
                        log.Information("[Proteus] gear-binding: {0} switched off ({1} came off)", mod, Describe(e.Owner));
                    else
                        log.Warning("[Proteus] gear-binding: {0} could not be switched off for {1} ({2})", mod, Describe(e.Owner), r.Reason ?? "?");
                    break;
                }

                case ReleaseKind.WriteOriginal:
                {
                    var r = WriteOriginal(mu, mod, e, live);
                    ledger.Remove(mod);
                    mu.Decision.Steps.Add(new GearStep(mod, e.Owner, r.Ok ? "wrote-original" : "write-failed"));
                    if (!r.Ok)
                        log.Warning("[Proteus] gear-binding: {0} could not be put back for {1} ({2})", mod, Describe(e.Owner), r.Reason ?? "?");
                    break;
                }

                default:
                    ledger.Remove(mod);
                    mu.Decision.Steps.Add(new GearStep(mod, e.Owner, "skipped-collection"));
                    break;
            }
        }
    }

    // ── The bag ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Publish each mod's bag owner's captured overrides only when its owner changed, or when it is in
    /// <paramref name="force"/> and owned by <paramref name="actor"/> (D14), so live edits survive unrelated changes.
    /// </summary>
    private bool SyncBag(GearKey? actor, IReadOnlyCollection<string>? force)
    {
        var mods = new HashSet<string>(ledger.Keys, StringComparer.OrdinalIgnoreCase);
        mods.UnionWith(bagOwner.Keys);
        foreach (var a in active)
            foreach (var (m, k) in a.Claims)
                if (k == ClaimKind.Explicit) mods.Add(m);

        bool changed = false;
        foreach (var mod in mods)
        {
            var owner = GearBindingPlanner.BagOwner(mod, ledger.TryGetValue(mod, out var e) ? e : null, active);
            if (owner is not { } o)
            {
                if (bagOwner.Remove(mod)) changed |= bag.RemoveMod(mod);
                continue;
            }

            bool had = bagOwner.TryGetValue(mod, out var current);
            bool forced = actor == o && force != null && force.Contains(mod, StringComparer.OrdinalIgnoreCase);
            if (had && current == o && !forced && bag.Governs(mod)) continue;

            var captured = ActiveFor(o) is { } app ? CapturedFor(app.Binding, mod) : null;
            if (captured == null)
            {
                if (bagOwner.Remove(mod)) changed |= bag.RemoveMod(mod);
                continue;
            }

            bag.SetMod(mod, Clone(captured.Colors), Clone(captured.Gear),
                captured.StackOrder.Count > 0 ? new List<string>(captured.StackOrder) : null);
            bagOwner[mod] = o;
            changed = true;
        }
        return changed;
    }

    private static T Clone<T>(T value) where T : new()
        => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value)) ?? new T();

    // ── Priorities ──────────────────────────────────────────────────────────────

    /// <summary>Read the priorities back and log them per piece (D12); a stuck one is recorded at its real value.</summary>
    private void VerifyPriorities(Mutation mu)
    {
        if (mu.Priorities.Count == 0) return;

        var read = port.PermanentSettings(mu.Coll);
        var map = read?.ToDictionary(kv => kv.Key, kv => kv.Value.Priority, StringComparer.OrdinalIgnoreCase);

        foreach (var group in mu.Priorities.GroupBy(p => p.Piece))
        {
            // A mod the collection never configured answers NothingChanged to a default (0) priority and stays absent from
            // the read-back: it IS at that value, not stuck (EDGE-58's group-default case). Gear only: the design log keeps
            // PriorityWriteCheck's text as it is.
            bool Unconfigured(PriorityWrite w) => w.Already && map != null && !map.ContainsKey(w.ModDirectory);
            var writes = group.Select(g => g.Write).ToList();
            var (notes, stuck) = PriorityWriteCheck.Verify(map, writes.Where(w => !Unconfigured(w)).ToList());
            notes.InsertRange(0, writes.Where(Unconfigured).Select(w => $"{w.ModDirectory}={w.Priority} (already)"));
            // Each argument is its own quoted value in the log: the suffix gets its own text, not an argument.
            if (notes.Count > 0)
                log.Information("[Proteus] gear-binding: applied {0} — priorities set: {1}", Describe(group.Key), string.Join(", ", notes));
            else
                log.Information("[Proteus] gear-binding: applied {0}", Describe(group.Key));
            if (stuck.Count > 0)
                log.Warning("[Proteus] gear-binding: Penumbra accepted {0} priority change(s) but still reports the old value — " +
                            "the collection in use may be a temporary one that cannot be written to: {1}",
                    stuck.Count, string.Join(", ", stuck));
        }

        if (map == null) return;
        foreach (var (_, w) in mu.Priorities)
        {
            if (!map.TryGetValue(w.ModDirectory, out var real) || real == w.Priority) continue;
            if (ledger.TryGetValue(w.ModDirectory, out var e) && e.Written.Priority == w.Priority)
                ledger[w.ModDirectory] = e with { Written = e.Written with { Priority = real } };
        }
    }

    // ── Operations ──────────────────────────────────────────────────────────────

    private Dictionary<string, ClaimKind> ClaimsFor(GearBinding b, IReadOnlyList<string> proteusMods)
    {
        var bound = b.Mods.Select(m => m.ModDirectory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var exempt = b.SwitchOffOthers ? port.ContentPublishing(bound) : [];
        return GearBindingPlanner.Claims(b, proteusMods, exempt);
    }

    private void NoteMissing(Mutation mu, GearBinding b, IReadOnlyList<string> proteusMods)
    {
        var installed = proteusMods.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var m in b.Mods.Where(m => !installed.Contains(m.ModDirectory)))
        {
            mu.Decision.Skipped.Add((m.ModDirectory, "not-installed"));
            log.Information("[Proteus] gear-binding: {0} for {1} isn't installed; skipped", m.ModDirectory, Describe(b.Key));
        }
    }

    /// <summary>
    /// A settled batch (D14): the leavers go first and their mods are released, then the new pieces are applied, each mod
    /// written only by the application <see cref="GearBindingPlanner.Resolve"/> picks. False when Penumbra isn't
    /// answering (nothing changed).
    /// </summary>
    public bool ApplyPlan(GearPlan plan, string outcome = "applied")
    {
        if (plan.IsEmpty) return true;
        using var suppress = port.SuppressModSettingEvents();
        var mu = Begin();
        if (!Load(mu)) return false;
        // Unreadable discovery is "not yet", never "nothing installed" (that would apply with no claims).
        if (port.ProteusMods() is not { } proteus) return false;
        mu.Decision.Outcome = outcome;

        foreach (var key in plan.PutBack)
            if (active.RemoveAll(a => a.Key == key) > 0) mu.Decision.Slots.Add(key.Slot);
        ReleaseOrphans(mu);

        var added = new List<GearApplication>();
        foreach (var (key, seq) in GearBindingPlanner.AssignSeq(plan.Apply, counter + 1))
        {
            if (store.Find(key) is not { } binding) continue;
            counter = Math.Max(counter, seq);
            NoteMissing(mu, binding, proteus);
            var app = new GearApplication { Key = key, Binding = binding, Collection = mu.Coll, Seq = seq, Claims = ClaimsFor(binding, proteus) };
            active.Add(app);
            added.Add(app);
            if (!mu.Decision.Slots.Contains(key.Slot)) mu.Decision.Slots.Add(key.Slot);
        }

        var contested = added.SelectMany(a => a.Claims.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
                             .OrderBy(m => m, StringComparer.OrdinalIgnoreCase);
        foreach (var mod in contested)
        {
            var winner = GearBindingPlanner.Resolve(mod, active);
            if (winner == null) continue;
            var losers = active.Where(a => a != winner && a.Claims.ContainsKey(mod)).ToList();
            if (losers.Count > 0)
            {
                mu.Decision.Winners.Add((mod, winner.Key));
                foreach (var l in losers) mu.Decision.Losers.Add((mod, l.Key));
                log.Information("[Proteus] gear-binding: {0} goes with {1} (also on {2})", mod, Describe(winner.Key),
                    string.Join(", ", losers.Select(l => Describe(l.Key))));
            }
            if (added.Contains(winner)) Take(mu, winner, mod, handOver: false);
        }

        End(mu, null, null, outcome);
        return true;
    }

    /// <summary>
    /// The row's Apply (D10): a fresh sequence number, and every mod <see cref="GearBindingPlanner.Resolve"/> now gives it
    /// is written and owned; its ticked mods show its captured colours again, over any live edit. A worn piece that wasn't
    /// active (a bound design had taken over) counts as bringing its mods that are on, as when it is bound while worn.
    /// </summary>
    public bool ApplyNow(GearKey key)
    {
        if (store.Find(key) is not { } binding) return false;
        using var suppress = port.SuppressModSettingEvents();
        var mu = Begin();
        if (!Load(mu)) return false;
        // A piece that owns mods would put back any mod missing from the answer: it needs a complete one.
        if (port.ProteusMods(strict: Owns(key)) is not { } proteus) return false;
        mu.Decision.Outcome = "applied";
        mu.Decision.Slots.Add(key.Slot);

        var app = ActiveFor(key);
        bool alreadyWorn = app == null;
        if (app == null)
        {
            app = new GearApplication { Key = key, Binding = binding };
            active.Add(app);
        }
        app.Binding    = binding;
        app.Collection = mu.Coll;
        app.Seq        = ++counter;
        app.Claims     = ClaimsFor(binding, proteus);
        app.OverridesOnly = false;
        NoteMissing(mu, binding, proteus);
        if (alreadyWorn) Track(mu, app);

        var took = new List<string>();
        foreach (var mod in app.Claims.Keys.OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList())
        {
            if (GearBindingPlanner.Resolve(mod, active) != app) continue;
            if (Take(mu, app, mod, handOver: false).Ok && app.Claims[mod] == ClaimKind.Explicit) took.Add(mod);
        }

        End(mu, key, took, "apply");
        return true;
    }

    /// <summary>
    /// Update or replace a worn piece's binding (D29): the store changes; the mods it still ticks and owns now hold their
    /// live value; a mod it no longer claims is released; a newly ticked mod that is on goes off with the piece. With no
    /// active application only the store changes, unless the piece is worn (<paramref name="wornNow"/>): then it becomes
    /// active, with no write, so taking it off switches its mods off.
    /// </summary>
    public bool Recapture(GearKey key, GearBinding newBinding, bool wornNow = false)
    {
        var app = ActiveFor(key);
        if (app == null)
        {
            if (wornNow) return BindWorn(key, newBinding);
            ReplaceStored(newBinding);
            return true;
        }

        using var suppress = port.SuppressModSettingEvents();
        var mu = Begin();
        var proteus = Load(mu) ? port.ProteusMods(strict: Owns(key)) : null;
        if (proteus == null)
        {
            // The binding is still saved; the worn piece keeps its old application until its next equip or Apply.
            ReplaceStored(newBinding);
            log.Warning("[Proteus] gear-binding: Penumbra isn't answering; {0}'s binding is saved and takes effect at its next equip",
                Describe(key));
            return false;
        }
        mu.Decision.Outcome = "applied";
        mu.Decision.Slots.Add(key.Slot);

        store.Set(newBinding);
        Saved(newBinding.Session);
        var ticked = ExplicitClaims(app);
        bool allHeld = ticked.All(app.HeldBack.Contains);
        app.Binding    = newBinding;
        app.Collection = mu.Coll;
        app.Claims     = ClaimsFor(newBinding, proteus);
        var ticks = ExplicitClaims(app);
        app.HeldBack.IntersectWith(ticks);
        if (allHeld) app.HeldBack.UnionWith(ticks.Except(ticked, StringComparer.OrdinalIgnoreCase));

        foreach (var (mod, e) in ledger.Where(kv => kv.Value.Owner == key).ToList())
        {
            if (!app.Claims.TryGetValue(mod, out var kind)) continue;   // an orphan: released in End
            if (e.Collection != mu.Coll)
            {
                // Recorded in another collection: that record ends, and Track starts one for this collection.
                ledger.Remove(mod);
                mu.Decision.Steps.Add(new GearStep(mod, key, "skipped-collection"));
                continue;
            }
            if (kind == ClaimKind.Explicit)
            {
                // Saved as off with nothing known from before: there is nothing to undo when the piece comes off.
                if (e.TurnsOff && !GearBindingPlanner.BringsOn(app, mod)) { ledger.Remove(mod); continue; }
                var live = LiveOf(mu, mod) ?? e.Written;
                ledger[mod] = e with
                {
                    Written = live, WrittenGroups = CapturedGroups(newBinding, mod, live), Kind = ClaimKind.Explicit,
                    HandSet = e.TurnsOff && IsHandSet(newBinding, mod, live),
                };
            }
            // Still claimed implicitly by an implicit entry: unchanged. Explicit entry now implicit: an orphan.
        }

        // The mods it ticks and will drive show the newly captured values.
        ReleaseOrphans(mu);
        Track(mu, app);
        var drives = app.Claims.Where(c => c.Value == ClaimKind.Explicit
                                        && GearBindingPlanner.BagOwner(c.Key, ledger.TryGetValue(c.Key, out var le) ? le : null, active) == key)
                               .Select(c => c.Key).ToList();
        End(mu, key, drives, "update");
        return true;
    }

    private static HashSet<string> ExplicitClaims(GearApplication app)
        => app.Claims.Where(c => c.Value == ClaimKind.Explicit).Select(c => c.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Bind a piece that is worn and not active: it becomes active with no Penumbra write, its mods that are on go off with
    /// it, and its captured colours are held back until its next equip or Apply.
    /// </summary>
    private bool BindWorn(GearKey key, GearBinding binding)
    {
        EnsureSnapshot(sessionBind: binding.Session);
        var mu = Begin();
        ReplaceStored(binding);
        if (!Load(mu) || port.ProteusMods() is not { } proteus)
        {
            log.Warning("[Proteus] gear-binding: Penumbra isn't answering; {0}'s binding is saved and takes effect at its next equip",
                Describe(key));
            return false;
        }
        var app = new GearApplication
        {
            Key = key, Binding = binding, Collection = mu.Coll, Seq = ++counter, Claims = ClaimsFor(binding, proteus),
        };
        app.HeldBack.UnionWith(ExplicitClaims(app));
        active.Add(app);
        Track(mu, app);
        if (SyncBag(null, null)) port.Recomposite("gear-binding:bind");
        CheckInvariant("bind");
        return true;
    }

    /// <summary>
    /// Bind to All: one mod's record replaces what every binding that lists it holds. No Penumbra write, and no save: the
    /// caller saves, since <c>storeChanged</c> would start a background write its own save then waits for. Unlike
    /// <see cref="Recapture"/> it touches no other mod's put-back record and releases nothing.
    /// </summary>
    /// <param name="live">Gear bindings are on: the mod's put-back record and published colours follow.</param>
    internal BindAllPut RebindMod(ProteusModBinding record, bool live)
    {
        var mod = record.ModDirectory;
        EnsureSnapshot();
        var put = store.ReplaceMod(record);

        // A worn piece, or the harness's snapshot of one, can hold a binding the store has since replaced (an Update that
        // Penumbra didn't answer): its colours and a later hand-over come from that one.
        foreach (var b in active.Concat(snapshot?.Active ?? []).Select(a => a.Binding).Distinct())
            if (!ReferenceEquals(store.Find(b.Key), b) && BindToAll.Replaced(b.Mods, record, addIfMissing: false) is { } mods)
                b.Mods = mods;

        if (!live || active.Count == 0) return put;

        var mu = Begin();
        if (Load(mu))
        {
            if (ledger.TryGetValue(mod, out var e) && e.Collection == mu.Coll && ActiveFor(e.Owner) is { } owner
                && LiveOf(mu, mod) is { } now && GearBindingPlanner.RebindAdopts(e, GearBindingPlanner.BringsOn(owner, mod), now))
                ledger[mod] = e with
                {
                    Written = now, WrittenGroups = CapturedGroups(owner.Binding, mod, now), TurnsOff = true, HandSet = false,
                };
            foreach (var app in active) Track(mu, app, mod);
        }

        // Read after Track, which can change whose colours the mod shows.
        if (GearBindingPlanner.BagOwner(mod, ledger.TryGetValue(mod, out var entry) ? entry : null, active) is { } shows)
            SyncBag(shows, [mod]);
        CheckInvariant("bind to all");
        return put;
    }

    /// <summary>Change only the stored binding (gear bindings off, or nothing applied for the key): D30.</summary>
    public void ReplaceStored(GearBinding binding)
    {
        store.Set(binding);
        Saved(binding.Session);
    }

    /// <summary>The saved store changed: write it. A session (harness) binding's change never touches the file.</summary>
    private void Saved(bool session)
    {
        if (!session) storeChanged?.Invoke();
    }

    /// <summary>Forget a binding: its application and put-back records go, nothing is written (the mods stay as they are).</summary>
    public void Unbind(GearKey key)
    {
        EnsureSnapshot();
        bool session = store.Find(key)?.Session == true;
        store.Remove(key);
        Saved(session);
        DropApplication(key);
        if (SyncBag(null, null)) port.Recomposite("gear-binding:unbind");
        CheckInvariant("unbind");
    }

    private void DropApplication(GearKey key)
    {
        active.RemoveAll(a => a.Key == key);
        foreach (var mod in ledger.Where(kv => kv.Value.Owner == key).Select(kv => kv.Key).ToList())
            ledger.Remove(mod);
    }

    /// <summary>A mod was renamed in Penumbra: the bindings, claims, records, bag and snapshot follow it.</summary>
    public void MoveMod(string oldDir, string newDir)
    {
        bool stored = store.MoveMod(oldDir, newDir) > 0;
        if (stored) storeChanged?.Invoke();

        void RekeyApps(IEnumerable<GearApplication> apps)
        {
            foreach (var a in apps)
            {
                ModMoveMigration.RekeyKey(a.Claims, oldDir, newDir);
                ModMoveMigration.RekeySet(a.HeldBack, oldDir, newDir);
            }
        }

        RekeyApps(active);
        ModMoveMigration.RekeyKey(ledger, oldDir, newDir);
        ModMoveMigration.RekeyKey(bagOwner, oldDir, newDir);
        bag.RenameMod(oldDir, newDir);
        if (snapshot != null)
        {
            RekeyApps(snapshot.Active);
            ModMoveMigration.RekeyKey(snapshot.Ledger, oldDir, newDir);
        }
        CheckInvariant("mod move");
    }

    /// <summary>
    /// A bound design took over (D6): forget every application, record and overrides with no write, and end the harness
    /// state; no snapshot is taken.
    /// </summary>
    public void YieldToDesign()
    {
        var dropped = new HashSet<GearKey>();
        if (ledger.Count > 0 && port.Observer?.Recording == true)
            foreach (var e in ledger.Values) dropped.Add(e.Owner);
        if (snapshot != null)
            foreach (var e in snapshot.Ledger.Values) dropped.Add(e.Owner);
        if (dropped.Count > 0)
            log.Information("[Proteus] gear-binding: a bound design took over during a harness session; put-back records for {0} " +
                            "end here and harness put-back won't restore them", string.Join(", ", dropped.Select(Describe)));

        if (active.Count > 0 || ledger.Count > 0)
            log.Debug("[Proteus] gear-binding: a bound design took over; {0} piece(s) and {1} record(s) forgotten",
                active.Count, ledger.Count);
        Clear();
        ClearHarnessState("design took over");
        CheckInvariant("design takeover");
    }

    /// <summary>
    /// Forget everything with no write (D7, D8). <c>"off"</c> takes the harness snapshot first and keeps the harness state;
    /// <c>"logout"</c> ends it.
    /// </summary>
    public void ForgetAll(string reason)
    {
        if (reason == "off") EnsureSnapshot();
        if (ledger.Count > 0)
            log.Information("[Proteus] gear-binding: {0}: put-back no longer possible for {1}", reason,
                string.Join(", ", ledger.Values.Select(e => e.Owner).Distinct().Select(Describe)));
        if (Clear()) port.Recomposite($"gear-binding:{reason}");
        if (reason != "off") ClearHarnessState(reason);
        CheckInvariant(reason);
    }

    /// <summary>Forget the applications, records and overrides; true when overrides were published.</summary>
    private bool Clear()
    {
        active.Clear();
        ledger.Clear();
        bagOwner.Clear();
        return bag.Clear();
    }

    /// <summary>
    /// After a reload, a login or gear bindings coming on (D7): publish worn bound pieces' captured colours as
    /// overrides-only applications, with no Penumbra write; their mods that are on go off with them. Returns the keys
    /// republished, or null (nothing changed) when Penumbra isn't answering.
    /// </summary>
    public List<GearKey>? Republish(IEnumerable<GearKey> wornBound)
    {
        var keys = wornBound.Where(k => ActiveFor(k) == null && store.Find(k) != null).ToList();
        if (keys.Count == 0) return keys;
        var mu = Begin();
        if (!Load(mu) || port.ProteusMods() is not { } proteus) return null;

        var added = new List<GearApplication>();
        foreach (var (key, seq) in GearBindingPlanner.AssignSeq(keys, counter + 1))
        {
            var binding = store.Find(key)!;
            counter = Math.Max(counter, seq);
            added.Add(new GearApplication
            {
                Key = key, Binding = binding, Seq = seq, Claims = ClaimsFor(binding, proteus), OverridesOnly = true,
                Collection = mu.Coll,
            });
        }
        active.AddRange(added);
        foreach (var app in added) Track(mu, app);
        if (SyncBag(null, null)) port.Recomposite("gear-binding:republish");
        CheckInvariant("republish");
        return keys;
    }

    // ── Harness ─────────────────────────────────────────────────────────────────

    /// <summary>The harness stopped (D28): drop the snapshot; the release work's sets stay only while it is still to run.</summary>
    public void EndHarness(bool releasePending)
    {
        if (!releasePending) { ClearHarnessState("harness stopped"); return; }
        if (snapshot != null) log.Debug("[Proteus] gear-binding: harness stopped; snapshot dropped, release work kept");
        snapshot = null;
    }

    public void ClearHarnessState(string reason)
    {
        if (snapshot != null || QuiescedKeys.Count > 0 || ReleaseOwed)
            log.Debug("[Proteus] gear-binding: harness state cleared ({0})", reason);
        snapshot = null;
        QuiescedKeys.Clear();
        ReleaseOwed = false;
    }

    /// <summary>
    /// Harness put-back's first step (D24): roll the engine back to its pre-session snapshot, so the binding put-back that
    /// follows leaves Penumbra as the snapshot's ledger says. With the feature off everything is forgotten.
    /// </summary>
    public QuiesceResult QuiesceHarness(bool featureOn)
    {
        if (!featureOn)
        {
            int n = active.Count;
            Clear();
            ClearHarnessState("quiesce while off");
            return new QuiesceResult(n, 0, false);
        }

        if (snapshot == null)
        {
            ReleaseOwed = true;
            return new QuiesceResult(0, active.Count, false);
        }

        var forgotten = active.Where(a => snapshot.Active.All(s => s.Key != a.Key)).Select(a => a.Key).ToList();
        QuiescedKeys.UnionWith(forgotten);

        active   = snapshot.Active.Select(a => a.Clone()).ToList();
        ledger   = new Dictionary<string, LedgerEntry>(snapshot.Ledger, StringComparer.OrdinalIgnoreCase);
        foreach (var gone in active.Where(a => store.Find(a.Key) == null).Select(a => a.Key).ToList())
            DropApplication(gone);

        snapshot = null;
        SyncBag(null, null);
        ReleaseOwed = true;
        log.Information("[Proteus] gear-binding: harness put-back rolled gear bindings back ({0} kept, {1} forgotten)",
            active.Count, forgotten.Count);
        CheckInvariant("harness quiesce");
        return new QuiesceResult(forgotten.Count, active.Count, true);
    }

    /// <summary>
    /// The release work after a put-back that completed (D24): active pieces no longer worn are put back by the departure
    /// rule (unrecorded), and still-worn session pieces are re-published colours only unless a design is active.
    /// </summary>
    public ReleaseReport SettleRelease(IReadOnlyDictionary<string, ulong> worn, bool designActive)
    {
        bool IsWorn(GearKey k) => worn.TryGetValue(k.Slot, out var id) && id == k.ItemId;

        var released = new List<GearReleased>();
        var gone = active.Where(a => !IsWorn(a.Key)).ToList();
        // Read before any write, so an unreadable discovery keeps all the work for the retry.
        IReadOnlyList<string>? proteus = QuiescedKeys.Count > 0 ? port.ProteusMods() : [];
        if (proteus == null) return new ReleaseReport(true, []);
        Mutation? mu = null;
        if (gone.Count > 0)
        {
            mu = Begin(snapshotFirst: false, bypassObserver: true);
            if (!Load(mu)) return new ReleaseReport(true, []);
        }

        using (port.SuppressModSettingEvents())
        {
            if (mu != null)
            {
                foreach (var a in gone) active.Remove(a);
                ReleaseOrphans(mu);
                foreach (var a in gone) released.Add(new GearReleased(a.Key, "active", "put-back"));
            }

            foreach (var key in QuiescedKeys.OrderBy(k => GearBindingPlanner.SlotRank(k.Slot)))
            {
                if (!IsWorn(key) || ActiveFor(key) != null) continue;
                if (store.Find(key) is not { } binding) { released.Add(new GearReleased(key, "quiesced", "not-bound")); continue; }
                if (designActive) continue;
                active.Add(new GearApplication
                {
                    Key = key, Binding = binding, Seq = ++counter, Claims = ClaimsFor(binding, proteus), OverridesOnly = true,
                    Collection = port.Collection() ?? Guid.Empty,
                });
                released.Add(new GearReleased(key, "quiesced", "republished"));
            }

            QuiescedKeys.Clear();
            ReleaseOwed = false;

            var decision = mu?.Decision ?? new GearDecision();
            decision.Outcome = "absorbed-put-back";
            decision.Released.AddRange(released);
            bool bagChanged = SyncBag(null, null);
            if (mu != null) VerifyPriorities(mu);
            LastDecision = decision;
            CheckInvariant("release");
            if (mu != null) RedrawChangedContent(mu);
            if ((mu?.Wrote ?? false) || bagChanged) port.Recomposite("gear-binding:release");
        }

        return new ReleaseReport(false, released);
    }

    // ── Checks ──────────────────────────────────────────────────────────────────

    /// <summary>Invariant (L) part 1, for tests and debug builds: every entry's owner is active and claims the mod.</summary>
    public List<string> InvariantViolations()
    {
        var bad = new List<string>();
        foreach (var (mod, e) in ledger)
        {
            var owner = ActiveFor(e.Owner);
            if (owner == null) { bad.Add($"{mod}: owner {e.Owner} not active"); continue; }
            if (!owner.Claims.TryGetValue(mod, out var k)) { bad.Add($"{mod}: owner {e.Owner} doesn't claim it"); continue; }
            if (e.Kind == ClaimKind.Explicit && k != ClaimKind.Explicit) bad.Add($"{mod}: explicit entry, implicit claim");
        }
        return bad;
    }

    /// <summary>The collection and the discovered mods can be read (the settle's step 10).</summary>
    public bool PenumbraReadable() => port.Collection() != null && port.ProteusMods() != null;

    public string Describe(GearKey key)
    {
        var name = store.Find(key)?.ItemName;
        return string.IsNullOrEmpty(name) ? $"{key.Slot} #{key.ItemId}" : $"{key.Slot} {name}";
    }
}
