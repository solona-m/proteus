using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Proteus.Interop;
using Proteus.Services;

namespace Proteus.TestHarness;

/// <summary>One slot the harness equipped: what it found there first, and what it put on (read back when it could).</summary>
/// <param name="Requested">The model asked for (mode 2); null for an item id (mode 1).</param>
/// <param name="Verified">Whether <paramref name="Applied"/> was read back after the equip; false when the read-back failed.</param>
/// <param name="Nothing">The slot was emptied (Glamourer's Nothing), so Proteus may have put its carrier there since.</param>
internal sealed record GearRecord(string Slot, Worn Original, Worn Applied, (int Set, int Variant)? Requested, bool Verified,
                                  DateTime AtUtc, bool Nothing = false);

/// <summary>A mod's effective state before the harness first held it this session.</summary>
internal sealed record HoldBefore(bool Enabled, int Priority, bool Temporary, bool Configured);

/// <param name="Options">The groups the harness selected this session (group → options, the mod's spelling), accumulated
/// across holds; null when it selected none. Put-back clears the whole temporary setting, so there is no option Before.</param>
internal sealed record HoldRecord(Guid Collection, string ModDir, bool Enabled, int Priority, HoldBefore Before, DateTime AtUtc,
                                  IReadOnlyDictionary<string, IReadOnlyList<string>>? Options = null);

/// <summary>One undone change: its slot or mod, and restored / cleared / changed / gone / failed (with a code).</summary>
internal sealed record UndoEntry(string Name, string Result, string? Code = null);

internal sealed record PutBackReport(IReadOnlyList<UndoEntry> Gear, IReadOnlyList<UndoEntry> Holds, string Sweep, bool RedrawRequested,
                                    BindingPutBack? Binding = null)
{
    /// <summary>The Studio session put-back ended (or left recorded), if there was one.</summary>
    public IReadOnlyList<StudioPutBack> Studio { get; init; } = [];

    /// <summary>The test images the matcap seed route wrote: deleted, changed (left) or gone.</summary>
    public IReadOnlyList<UndoEntry> MatcapImages { get; init; } = [];

    /// <summary>The library mods a matcap job changed the setting of (put back through the binding session's ledger).</summary>
    public IReadOnlyList<string> MatcapMods { get; init; } = [];

    /// <summary>The sidecars the sidecar-edit route saved into, put back.</summary>
    public IReadOnlyList<SidecarUndo> Sidecar { get; init; } = [];

    /// <summary>The auto-refit override: cleared or none, and the mods auto refit wrote into while it stood (not undone).</summary>
    public (string Result, IReadOnlyList<string> RefitsWhileOverridden) AutoRefit { get; init; } = ("none", []);

    /// <summary>The output locks, move fault, shell fault and auto-redraw override (issue sweep D).</summary>
    public OutputPutBack? Output { get; init; }

    /// <summary>The auto refit preference the worn-refit trigger recorded: restored, changed, skipped-busy,
    /// recorded-before-finish, dropped, failed or none (see <see cref="HarnessAutoRefitPreference.PutBack"/>).</summary>
    public string AutoRefitPreference { get; init; } = "none";

    /// <summary>Mods the worn-refit trigger refitted, each with the job to restore it by (put-back leaves their files).</summary>
    public IReadOnlyList<UndoEntry> JobBackedMods { get; init; } = [];

    /// <summary>What put-back sent for the pose routes (knee standoff QA): the emote and the camera.</summary>
    public PoseSent Pose { get; init; } = PoseSent.Nothing;

    /// <summary>What put-back did about gear bindings (D16): always present.</summary>
    public GearBindingPutBack GearBinding { get; init; } = GearBindingPutBack.None;
}

/// <summary>
/// Put-back's gear-binding answer (D16). <c>Release</c>: armed (released with the release work), owed (released without
/// it: a gear write is still recorded, or a step threw), none (no quiesce ran). Null counts: the quiesce threw after
/// holding, so how far it got is unknown.
/// </summary>
internal sealed record GearBindingPutBack(string? Override, int? SessionBindings, int? Forgotten, int? Kept, bool? RolledBack,
                                         bool Quiesced, string Release)
{
    public static readonly GearBindingPutBack None = new("none", 0, 0, 0, false, false, "none");

    public static GearBindingPutBack From(GearQuiesceReport r, string release)
        => new(r.Override, r.SessionBindings, r.Forgotten, r.Kept, r.RolledBack, true, release);
}

/// <summary>What put-back did about the shell output routes: each held file, the move fault, the shell fault (cleared and
/// recomposited) and the auto-redraw override.</summary>
internal sealed record OutputPutBack(IReadOnlyList<UndoEntry> Locks, string MoveFault, string Fault, string AutoRedraw,
                                     string Freeze = "none")
{
    public static readonly OutputPutBack Nothing = new([], "none", "none", "none");
}

/// <summary>The harness's session-only Studio freeze switch: what it set, and the effective setting before the first set.</summary>
internal sealed record FreezeOverrideRecord(bool Enabled, bool BeforeEffective, DateTime AtUtc);

/// <summary>The harness's session-only auto-redraw switch: what it set, and the effective state before the first set.</summary>
internal sealed record AutoRedrawOverrideRecord(bool Enabled, bool BeforeEffective, DateTime AtUtc);

/// <summary>The harness's session-only auto-refit switch: what it set, and the effective state before the first set.</summary>
internal sealed record AutoRefitOverrideRecord(bool Enabled, bool BeforeEffective, DateTime AtUtc);

/// <summary>The session override the auto-refit route set on "Keep my body's pubes", and what it was before.</summary>
internal sealed record AutoRefitPubesOverrideRecord(bool Pubes, bool BeforeEffective, DateTime AtUtc);

/// <summary>A change route's answer: 200 with a body, or an error status, code and message.</summary>
internal sealed record ChangeResult(int Status, string? Code, string? Message, object? Body)
{
    public static ChangeResult Ok(object body) => new(200, null, null, body);
    public static ChangeResult Fail(int status, string code, string message) => new(status, code, message, null);
}

/// <summary>
/// What the harness equipped and held this session, and how to put it all back (ADR 0002: harness writes are undoable).
/// Equips go through Glamourer (Once, key 0, no lock); holds are Penumbra temporary settings under the harness's own key
/// and source, never saved to the collection. Put-back restores each slot's first original and removes each hold, but
/// never overwrites a slot or removes a hold something else changed since: those are reported <c>changed</c>.
/// <para/>
/// Framework thread only, except <see cref="Stopping"/>, which the host sets from wherever <c>Stop</c> runs.
/// </summary>
internal sealed partial class HarnessChanges(IHarnessGame game, SessionNames names, IPluginLog? log, string? recordRoot = null,
                                     string session = "", int build = 0)
{
    /// <summary>The harness's temporary-setting key: negative (it locks nobody out) and distinct from design binding's.</summary>
    internal const int HoldKey = -0x50544853;
    internal const string HoldSource = "Proteus test harness";

    private readonly Dictionary<string, GearRecord> gear = new(StringComparer.Ordinal);
    private readonly Dictionary<(Guid, string), HoldRecord> holds = new();

    /// <summary>Test images the matcap seed route wrote (path → hash): deleted at put-back while unchanged.</summary>
    private readonly Dictionary<string, string> seededImages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Library mods a matcap job wrote a setting of this session.</summary>
    private readonly HashSet<string> matcapMods = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Mods the worn-refit trigger backed up and refitted, by the job that did (restored by job, not by put-back).</summary>
    private readonly Dictionary<string, string> jobBackedMods = new(StringComparer.OrdinalIgnoreCase);

    private HarnessAutoRefitPreference? autoRefitPreference;

    /// <summary>The auto refit preference the worn-refit trigger recorded (see <see cref="HarnessAutoRefitPreference"/>).</summary>
    public HarnessAutoRefitPreference AutoRefitPreference => autoRefitPreference ??= new(game, log, recordRoot, session);

    /// <summary>A mod the worn-refit trigger refitted under a job's backup: put-back's notes name the job to restore by.</summary>
    public void NoteJobBackedMod(string modDir, string jobId) => jobBackedMods[modDir] = jobId;

    /// <summary>The job-backed mods for put-back's report, said once: the next put-back no longer lists them.</summary>
    private List<UndoEntry> TakeJobBackedMods()
    {
        var taken = jobBackedMods.Select(kv => new UndoEntry(kv.Key, "restore-by-job", kv.Value)).ToList();
        jobBackedMods.Clear();
        return taken;
    }

    /// <summary>Record a test image the seed route wrote, to delete at put-back.</summary>
    public void NoteSeededImage(string path, byte[] bytes) => seededImages[path] = HairPortPlan.Sha8(bytes);

    /// <summary>Record that a matcap job changed a library's setting (the Before is in the binding session's ledger).</summary>
    public void NoteMatcapMod(string modDir) => matcapMods.Add(modDir);

    private List<UndoEntry> PutBackSeededImages()
    {
        var results = new List<UndoEntry>();
        foreach (var (path, sha) in seededImages.ToList())
        {
            string name = System.IO.Path.GetFileName(path);
            UndoEntry entry;
            try
            {
                if (!System.IO.File.Exists(path)) entry = new UndoEntry(name, "gone");
                else if (HairPortPlan.Sha8(System.IO.File.ReadAllBytes(path)) != sha) entry = new UndoEntry(name, "changed");
                else { System.IO.File.Delete(path); entry = new UndoEntry(name, "deleted"); }
            }
            catch (Exception ex)
            {
                log?.Warning(ex, "[Proteus] test harness: putting back the seeded image {0} failed", name);
                entry = new UndoEntry(name, "failed", "internal");
            }
            if (entry.Result != "failed") seededImages.Remove(path);
            results.Add(entry);
        }
        return results;
    }
    private volatile bool stopping;
    private volatile bool applySettling;
    private HarnessBindings? bindings;

    /// <summary>Design applies, live binding edits and permanent Proteus-mod settings (see <see cref="HarnessBindings"/>).</summary>
    public HarnessBindings Bindings => bindings ??= new HarnessBindings(game, Scrub, log, recordRoot, session, build);

    /// <summary>
    /// A design apply is between its first and final hop, waiting for its deferred work to settle: every change route and
    /// put-back answer 409 busy meanwhile, so nothing lands between the apply and its After readings. Set and cleared by the
    /// glamourer-apply route (cleared in a finally, from whichever thread it ends on).
    /// </summary>
    public bool ApplySettling { get => applySettling; set => applySettling = value; }

    /// <summary>Whether harness equips are recorded (a design apply must come first).</summary>
    public bool EquipsRecorded => gear.Count > 0;

    public bool Stopping => stopping;

    /// <summary>From now on equips, holds and sidecar edits are refused (503 harness-stopping); put-back still runs. A
    /// sidecar edit in flight finishes first (it holds no framework hop, so this never deadlocks).</summary>
    public void BeginStop()
    {
        stopping = true;
        Sidecar.BeginStop();
    }

    // ── sidecar edits and the auto-refit override (idle disk I/O routes) ────

    /// <summary>Made with the session, never lazily: a stop and the first edit on two threads must see the same ledger.</summary>
    private readonly HarnessSidecar sidecar =
        new(recordRoot ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "proteus-harness-records"), session, log);

    /// <summary>The sidecar-edit route's backups and ledger.</summary>
    public HarnessSidecar Sidecar => sidecar;

    /// <summary>Earlier sessions' sidecar ledgers left without a put-back, found at start (<c>/state.leftoverSidecar</c>).</summary>
    public IReadOnlyList<LeftoverSidecar> LeftoverSidecars { get; set; } = [];

    private AutoRefitOverrideRecord? autoRefitOverride;
    private AutoRefitPubesOverrideRecord? autoRefitPubesOverride;

    /// <summary>What auto refit's switch was before the route first overrode it this session; null when it has not.</summary>
    public bool? AutoRefitBeforeEffective => autoRefitOverride?.BeforeEffective;

    // ── shell output failures (issue sweep D) ──

    /// <summary>The output-lock route's handles and move fault.</summary>
    public HarnessOutputLocks OutputLocks { get; } = new(log);

    private bool shellFaultArmed;
    private AutoRedrawOverrideRecord? autoRedrawOverride;
    private FreezeOverrideRecord? freezeOverride;

    /// <summary>Record the session override <c>studio-set</c>'s freeze set; the first set keeps its Before.</summary>
    public FreezeOverrideRecord NoteFreezeOverride(bool enabled, bool beforeEffective)
        => freezeOverride = new FreezeOverrideRecord(enabled, freezeOverride?.BeforeEffective ?? beforeEffective, DateTime.UtcNow);

    /// <summary>Record that the shell-fault route armed the fault (cleared at put-back, with a recomposite).</summary>
    public void NoteShellFault(bool armed) => shellFaultArmed = armed;

    /// <summary>Record the session override the auto-redraw route set; the first set keeps its Before.</summary>
    public AutoRedrawOverrideRecord NoteAutoRedrawOverride(bool enabled, bool beforeEffective)
        => autoRedrawOverride = new AutoRedrawOverrideRecord(enabled, autoRedrawOverride?.BeforeEffective ?? beforeEffective, DateTime.UtcNow);

    /// <summary>
    /// Releases the output locks, disarms the move fault, clears the shell fault and the auto-redraw override — memory and
    /// handles only, no framework hop, so the off-thread stop runs it too. Whether a recomposite is owed (the fault left a
    /// texture out of the manifest) is in the result's <see cref="OutputPutBack.Fault"/> == "cleared".
    /// </summary>
    internal OutputPutBack PutBackOutput()
    {
        // The memory-only overrides first: nothing below that can throw ever leaves one set.
        string redraw = "none";
        if (autoRedrawOverride != null)
        {
            game.SetAutoRedrawOverride(null);
            autoRedrawOverride = null;
            redraw = "cleared";
        }
        // The Studio freeze override: memory only, cleared here whether or not a Studio session is left.
        string freeze = "none";
        if (freezeOverride != null)
        {
            game.SetFreezeOverride(null);
            freezeOverride = null;
            freeze = "cleared";
        }
        try
        {
            var (released, _, moveFault) = OutputLocks.ReleaseAll("put back");
            string fault = "none";
            if (shellFaultArmed || game.ClearShellFault())
            {
                game.ClearShellFault();
                fault = "cleared";
            }
            shellFaultArmed = false;
            return new OutputPutBack(released.Select(r => new UndoEntry(r.File, r.Result)).ToList(), moveFault, fault, redraw, freeze);
        }
        catch (Exception ex)
        {
            log?.Warning(ex, "[Proteus] test harness: putting back the output routes failed");
            return OutputPutBack.Nothing with { AutoRedraw = redraw, Freeze = freeze };
        }
    }

    /// <summary>Record the session override the auto-refit route set; the first set keeps its Before.</summary>
    public AutoRefitOverrideRecord NoteAutoRefitOverride(bool enabled, bool beforeEffective)
        => autoRefitOverride = new AutoRefitOverrideRecord(enabled, autoRefitOverride?.BeforeEffective ?? beforeEffective, DateTime.UtcNow);

    /// <summary>Record the session override the auto-refit route set on the pubes setting; the first set keeps its Before.</summary>
    public AutoRefitPubesOverrideRecord NoteAutoRefitPubesOverride(bool pubes, bool beforeEffective)
        => autoRefitPubesOverride = new AutoRefitPubesOverrideRecord(pubes, autoRefitPubesOverride?.BeforeEffective ?? beforeEffective,
                                                                     DateTime.UtcNow);

    /// <summary>Put the sidecars back and clear the override, from any thread (the off-thread stop): file work, the cache's
    /// forget and an in-memory switch, no framework hop. The recomposite is the caller's.</summary>
    internal (List<SidecarUndo> Sidecar, (string, IReadOnlyList<string>) AutoRefit) PutBackOffThreadParts()
    {
        List<SidecarUndo> sidecars;
        try { sidecars = sidecar.PutBack(game.HasStaged, game.ForgetSidecar); }
        catch (Exception ex) { log?.Warning(ex, "[Proteus] test harness: putting back the sidecars failed"); sidecars = []; }

        (string, IReadOnlyList<string>) refit = ("none", []);
        try
        {
            // Either override alone counts: the pubes one is set without the switch's (auto refit's own setting decides).
            if (autoRefitOverride != null || autoRefitPubesOverride != null)
            {
                game.SetAutoRefitOverride(null);
                game.SetAutoRefitPubesOverride(null);
                refit = ("cleared", game.TakeRefitsWhileOverridden());
                autoRefitOverride = null;
                autoRefitPubesOverride = null;
                if (refit.Item2.Count > 0)
                    log?.Information("[Proteus] test harness: auto refit wrote into {0} while its override stood (not undone by put-back)",
                                     string.Join(", ", refit.Item2.Select(m => jobBackedMods.TryGetValue(m, out var job)
                                                                                ? $"{m} (written by job {job}: restore by job)"
                                                                                : m)));
            }
        }
        catch (Exception ex) { log?.Warning(ex, "[Proteus] test harness: clearing the auto-refit override failed"); }
        return (sidecars, refit);
    }

    internal string Scrub(string source) => LogAnonymizer.Scrub(names.Scrub(source));

    /// <summary>A hold's options as <c>{group, options}</c> pairs, every name scrubbed (<see cref="Scrub"/>): a list, so two
    /// names scrubbing to one placeholder never collide as keys. Penumbra is always sent the real names.</summary>
    private List<object> OptionPairs<TList>(IEnumerable<KeyValuePair<string, TList>> options) where TList : IEnumerable<string>
        => options.Select(e => (object)new { group = Scrub(e.Key), options = e.Value.Select(Scrub).ToList() }).ToList();

    /// <summary>The gate equips and holds share, in the contract's order; null when they may go ahead.</summary>
    public ChangeResult? Gate(bool jobBusy, bool autoRefitBusy)
    {
        if (stopping) return ChangeResult.Fail(503, "harness-stopping", "the test harness is stopping");
        if (jobBusy) return ChangeResult.Fail(409, "busy", "a harness job is running");
        if (applySettling) return ChangeResult.Fail(409, "busy", "a design apply is still settling; wait for its answer");
        if (poseSettling) return ChangeResult.Fail(409, "busy", SettlingMessage);
        if (autoRefitBusy) return ChangeResult.Fail(409, "auto-refit-busy", "auto refit is working; wait for /state autoRefit.busy == false");
        return null;
    }

    // ── gear bindings (D16) ─────────────────────────────────────────────────

    /// <summary><c>/actions/gear-binding</c>'s refusals before its own: stopping, a job, an apply settling.</summary>
    public ChangeResult? GearGate(bool jobBusy)
    {
        if (stopping) return ChangeResult.Fail(503, "harness-stopping", "the test harness is stopping");
        if (jobBusy) return ChangeResult.Fail(409, "busy", "a harness job is running");
        if (applySettling) return ChangeResult.Fail(409, "busy", "a design apply is still settling; wait for its answer");
        return null;
    }

    // ── equip ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Equip <paramref name="sentId"/> in <paramref name="slot"/> (a canonical slot name) once <see cref="Gate"/> passed,
    /// recording the slot's first original and what is worn after (read back in the same tick).
    /// </summary>
    /// <param name="nothing">Empty the slot: <paramref name="sentId"/> is 0, Glamourer's Nothing for any slot.</param>
    public ChangeResult Equip(string slot, ulong sentId, (int Set, int Variant)? requested, byte dye1 = 0, byte dye2 = 0,
                              bool nothing = false)
    {
        if (!game.PlayerPresent()) return ChangeResult.Fail(409, "not-logged-in", "there is no character to equip");
        if (game.GearNow() is not { } before)
            return ChangeResult.Fail(503, "glamourer-unavailable", "Glamourer's state cannot be read");
        if (game.CarrierSlots().Contains(slot, StringComparer.OrdinalIgnoreCase))
            return ChangeResult.Fail(409, "carrier-slot", $"Proteus has an invisible carrier in {slot}; it is never replaced");

        // A slot the state leaves out is unknown, not Nothing: putting back item 0 would unequip the real piece.
        if (!before.TryGetValue(slot, out var prev))
            return ChangeResult.Fail(503, "glamourer-unavailable", $"Glamourer's state has no readable {slot} slot");
        // A bound piece's mods are written at the settle after the equip: their Before values are recorded first (D16).
        bool hadRecord = Bindings.HasRecord;
        if (Bindings.RecordForEquip() is { } recordFailed) return recordFailed;
        var ec = game.SetGear(slot, sentId, dye1, dye2);
        // Only a record this equip wrote, with nothing else recorded since, goes with its refusal.
        if (ec != null && !hadRecord && gear.Count == 0) Bindings.ResetUnusedRecord();
        if (ec == "ItemInvalid") return ChangeResult.Fail(400, "item-invalid", $"Glamourer cannot put {sentId} in {slot}");
        if (ec != null) return ChangeResult.Fail(409, "glamourer-refused", $"Glamourer refused the equip: {ec}");

        Worn? readBack = game.GearNow() is { } after && after.TryGetValue(slot, out var worn) ? worn : null;
        bool verified = readBack != null;
        var applied = readBack ?? new Worn(sentId, dye1, dye2);
        var original = gear.TryGetValue(slot, out var existing) ? existing.Original : prev;
        // Only the equip that empties the slot marks it: after an item equip the slot holds a real piece, where no carrier
        // can land (and an equip into a carrier slot is refused), so the ordinary rules apply again.
        gear[slot] = new GearRecord(slot, original, applied, requested, verified, DateTime.UtcNow, nothing);
        if (nothing) log?.Information("[Proteus] test harness: emptied {0}: worn {1}, was {2}", slot, applied.Item, prev.Item);
        else log?.Information("[Proteus] test harness: equipped {0}: sent {1}, worn {2}, was {3}", slot, sentId, applied.Item, prev.Item);

        var decoded = requested ?? HarnessGear.TryDecode(applied.Item);
        return ChangeResult.Ok(new Dictionary<string, object?>
        {
            ["slot"] = slot, ["sent"] = sentId, ["item"] = applied.Item, ["set"] = decoded?.Set, ["variant"] = decoded?.Variant,
            ["dyes"] = new int[] { applied.Dye1, applied.Dye2 },
            ["previous"] = WornJson(prev), ["original"] = WornJson(original),
            ["readBack"] = verified ? null : false,
            ["nothing"] = nothing,
        });
    }

    /// <summary>
    /// Take Proteus's own invisible carrier off <paramref name="slot"/> in place (Glamourer's Nothing, Once, no redraw),
    /// once <see cref="Gate"/> passed: what an outside slot change does, so QA can watch Proteus put its carrier back.
    /// Only a slot holding the carrier Proteus RECORDED there, by the item of the same Glamourer read. Records nothing
    /// and leaves Proteus's record standing: the piece is Proteus's, and putting it back is the behaviour under test.
    /// </summary>
    public ChangeResult CarrierOff(string slot)
    {
        if (!game.PlayerPresent()) return ChangeResult.Fail(409, "not-logged-in", "there is no character to change");
        if (game.GearNow() is not { } before || !before.TryGetValue(slot, out var prev))
            return ChangeResult.Fail(503, "glamourer-unavailable", $"Glamourer's state has no readable {slot} slot");
        // The record and the worn item of this same read are the proof — not CarrierSlots(), which filters through the held
        // walk and drops a carrier equipped since it (QA: carrierOff refused a carrier that was on, in the bug's own state).
        if (game.RecordedCarrierItemId(slot) is not { } ours || prev.Item != ours)
            return ChangeResult.Fail(409, "no-carrier", $"{slot} does not hold the carrier Proteus recorded there");
        var ec = game.SetGear(slot, 0, 0, 0);
        if (ec != null) return ChangeResult.Fail(409, "glamourer-refused", $"Glamourer refused the change: {ec}");

        Worn? readBack = game.GearNow() is { } after && after.TryGetValue(slot, out var worn) ? worn : null;
        log?.Information("[Proteus] test harness: took Proteus's carrier off {0} in place (worn {1}, was {2})",
                         slot, readBack?.Item.ToString() ?? "unread", prev.Item);
        return ChangeResult.Ok(new Dictionary<string, object?>
        {
            ["slot"] = slot, ["carrierOff"] = true, ["sent"] = 0UL, ["item"] = readBack?.Item,
            ["previous"] = WornJson(prev), ["readBack"] = readBack != null ? null : false,
            ["nothing"] = false,   // every equip answer carries it
        });
    }

    /// <summary>Some slot was emptied this session: put-back must wait for the compositor (see the put-back route).</summary>
    public bool HasNothingRecord => gear.Values.Any(g => g.Nothing);

    /// <summary>A worn slot as JSON. Dyes as numbers: a byte[] would serialise as base64.</summary>
    private static object WornJson(Worn w) => new { item = w.Item, dyes = new int[] { w.Dye1, w.Dye2 } };

    // ── hold ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Hold a mod in a collection with a temporary setting, its options kept. Checks in one order: the temporary-setting
    /// query, someone else's hold, the effective-settings read, the write. A failed read never falls back to "off".
    /// </summary>
    /// <param name="select">Groups to select for the hold (group → options, already resolved in the mod's spelling): each
    /// replaces that group's selection; every other group is sent as read. Null keeps every group as read.</param>
    public ChangeResult Hold(Guid collection, string modDir, bool? enabled, int? priority,
                             IReadOnlyDictionary<string, List<string>>? select = null)
    {
        if (game.QueryHold(collection, modDir) is not { } q)
            return ChangeResult.Fail(503, "penumbra-unavailable", "Penumbra could not say whether the mod is held");
        if (q.Present && (q.Locked || q.Source != HoldSource))
        {
            var who = Scrub(q.Source);
            log?.Information("[Proteus] test harness: {0} is held by {1}; not held", modDir, who);
            return ChangeResult.Fail(409, "held-elsewhere", $"{modDir} is held by {who}");
        }

        PenumbraBridge.SettingsRead read;
        try { read = game.ReadSettings(collection, modDir); }
        catch (Exception ex)
        {
            log?.Warning(ex, "[Proteus] test harness: reading {0}'s settings failed", modDir);
            read = new PenumbraBridge.SettingsRead(PenumbraBridge.SettingsReadKind.Failed, null);
        }
        if (read.Kind == PenumbraBridge.SettingsReadKind.Failed)
            return ChangeResult.Fail(503, "penumbra-unavailable", "Penumbra could not read the mod's settings; nothing was held");
        var s = read.Settings;
        bool baseEnabled = s?.Enabled ?? false;
        int basePriority = s?.Priority ?? 0;
        // A new dictionary: the snapshot Penumbra returned is never changed. Penumbra resets a group a temporary setting
        // leaves out to its default, so every group read is sent, the selected ones replaced.
        var options = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (group, chosen) in s?.Options ?? new Dictionary<string, List<string>>()) options[group] = [.. chosen];
        if (select != null)
            foreach (var (group, chosen) in select) options[group] = [.. chosen];

        bool newEnabled = enabled ?? baseEnabled;
        int newPriority = priority ?? basePriority;
        if (game.SetHold(collection, modDir, newEnabled, newPriority, options, HoldSource, HoldKey) is { } ec)
            return ChangeResult.Fail(409, "penumbra-refused", $"Penumbra refused the hold: {ec}");

        var key = (collection, modDir);
        var before = holds.TryGetValue(key, out var old) ? old.Before
                   : new HoldBefore(baseEnabled, basePriority, q.Present || s?.Temporary == true, s != null);
        Dictionary<string, IReadOnlyList<string>>? selected = old?.Options?.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        if (select != null)
        {
            selected ??= new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var (group, chosen) in select) selected[group] = [.. chosen];
        }
        holds[key] = new HoldRecord(collection, modDir, newEnabled, newPriority, before, DateTime.UtcNow, selected);
        // Only a hold in the player's own collection changes what the character draws; a redraw for another collection's
        // would itself wake every watcher and hide what QA is checking (that they ignore other collections).
        bool redraw = game.PlayerCollection() == collection;
        if (redraw) game.RequestRedraw();
        if (select == null)
            log?.Information("[Proteus] test harness: holding {0} enabled={1} priority={2}", modDir, newEnabled, newPriority);
        else
            log?.Information("[Proteus] test harness: holding {0} enabled={1} priority={2}, options {3}", modDir, newEnabled,
                             newPriority, string.Join("; ", select.Select(e => $"{e.Key}: {string.Join(", ", e.Value)}")));
        return ChangeResult.Ok(new Dictionary<string, object?>
        {
            ["mod"] = modDir, ["collection"] = collection, ["enabled"] = newEnabled, ["priority"] = newPriority,
            ["options"] = OptionPairs(options),
            ["before"] = new { enabled = before.Enabled, priority = before.Priority, temporary = before.Temporary,
                               configured = before.Configured },
            ["redrawRequested"] = redraw,
        });
    }

    // ── put back ────────────────────────────────────────────────────────────

    /// <summary>
    /// Undo every hold, then every equip, then sweep leftover harness holds, then end the Studio session, then the binding
    /// session, each in its own try/catch. Never refused. Only failures stay recorded (and a Studio session something
    /// else touched).
    /// </summary>
    public PutBackReport PutBack() => PutBack(skipHalfRecordedBinding: false);

    /// <inheritdoc cref="PutBack()"/>
    /// <param name="skipHalfRecordedBinding">An apply is still settling (off/unload mid-apply): leave the binding session as
    /// recorded and log it rather than undo half-recorded state.</param>
    public PutBackReport PutBack(bool skipHalfRecordedBinding)
    {
        // First (D16): hold gear bindings and roll their session back, so no settle writes while the rest is put back. Only
        // when something is recorded or the gear engine still holds harness state (a retry after a throw).
        bool gearQuiesced = false;
        GearQuiesceReport? gearReport = null;
        bool needsQuiesce;
        try { needsQuiesce = !Empty || game.GearBindingHarnessState; }
        catch (Exception ex)
        {
            log?.Warning(ex, "[Proteus] test harness: reading the gear-binding harness state failed");
            needsQuiesce = !Empty;
        }
        if (needsQuiesce)
        {
            gearQuiesced = true;   // before the call: a throw inside it still releases
            gearReport = Bindings.QuiesceGear();
        }

        bool completed = false, gearSettled = false;
        try
        {
            var report = PutBackSteps(skipHalfRecordedBinding);
            completed = true;
            gearSettled = !(bindings?.GearWritesRecorded ?? false);
            return report with
            {
                GearBinding = gearReport is { } g ? GearBindingPutBack.From(g, gearSettled ? "armed" : "owed") : GearBindingPutBack.None,
            };
        }
        finally
        {
            if (!completed)
                log?.Warning("[Proteus] test harness: put-back stopped part-way; the binding session, auto refit preference, "
                           + "matcap images and pose may not be put back — put back again");
            else if (gearQuiesced && !gearSettled)
                log?.Warning("[Proteus] test harness: gear-binding release work waits for the next put-back: {0} gear-binding setting(s) still recorded",
                             bindings?.GearWrittenRecordedCount ?? 0);
            if (gearQuiesced)
            {
                try { game.GearBindingRelease(completed && gearSettled); }
                catch (Exception ex) { log?.Warning(ex, "[Proteus] test harness: releasing gear bindings failed"); }
            }
        }
    }

    private PutBackReport PutBackSteps(bool skipHalfRecordedBinding)
    {
        var holdResults = new List<UndoEntry>();
        var gearResults = new List<UndoEntry>();
        bool redraw = false;
        var collections = new HashSet<Guid>();

        foreach (var (key, rec) in holds.ToList())
        {
            collections.Add(rec.Collection);
            UndoEntry entry;
            try { entry = UndoHold(rec); }
            catch (Exception ex)
            {
                log?.Warning(ex, "[Proteus] test harness: putting back {0} failed", rec.ModDir);
                entry = new UndoEntry(rec.ModDir, "failed", "internal");
            }
            if (entry.Result != "failed") holds.Remove(key);
            if (entry.Result == "cleared") redraw = true;
            holdResults.Add(entry);
        }

        foreach (var slot in HarnessGear.Slots)
        {
            if (!gear.TryGetValue(slot, out var rec)) continue;
            UndoEntry entry;
            try { entry = UndoGear(rec); }
            catch (Exception ex)
            {
                log?.Warning(ex, "[Proteus] test harness: putting back {0} failed", slot);
                entry = new UndoEntry(slot, "failed", "internal");
            }
            if (entry.Result != "failed") gear.Remove(slot);
            gearResults.Add(entry);
        }

        string sweep = "skipped";
        try
        {
            // Every collection Penumbra lists, so a hold an earlier session left in another collection goes too; the
            // recorded ones plus the player's when the list cannot be read.
            if (game.Collections() is { } all) foreach (var (id, _) in all) collections.Add(id);
            if (game.PlayerCollection() is { } current) collections.Add(current);
            if (collections.Count > 0)
            {
                sweep = "ok";
                foreach (var c in collections)
                {
                    var ec = game.SweepHolds(c, HoldKey);
                    if (ec == "Success") redraw = true;
                    else if (ec != "NothingChanged") sweep = "failed";
                }
            }
        }
        catch (Exception ex)
        {
            log?.Warning(ex, "[Proteus] test harness: the hold sweep failed");
            sweep = "failed";
        }

        // The Studio after holds and gear (the order agreed with design binding's put-back, which comes after it); its own
        // try/catch, so a throwing step above never stops it.
        var studioResults = new List<StudioPutBack>();
        if (studio is { } session)
        {
            StudioPutBack entry;
            try
            {
                entry = game.Studio is { } port
                    ? port.EndSession(session, refreshGame: true)
                    : new StudioPutBack(session.ModDir, "failed", "none", "studio-unavailable", true);
            }
            catch (Exception ex)
            {
                log?.Warning(ex, "[Proteus] test harness: putting back the Studio session on {0} failed", session.ModDir);
                entry = new StudioPutBack(session.ModDir, "failed", "none", "internal", true);
            }
            if (!entry.Keep) studio = null;
            studioResults.Add(entry);
        }

        // After the Studio and before the binding session: the sidecars the harness saved, and the auto-refit override.
        var (sidecars, autoRefit) = PutBackOffThreadParts();
        // The shell output routes: a cleared shell fault left a texture out of the manifest, so the composite puts it back.
        var output = PutBackOutput();
        if (output.Fault == "cleared")
        {
            try { game.Recomposite("test harness: shell fault cleared"); }
            catch (Exception ex) { log?.Warning(ex, "[Proteus] test harness: the recomposite after clearing the shell fault failed"); }
        }
        if (sidecars.Any(s => s.Result == "restored"))
        {
            try { game.Recomposite("test harness: sidecar put back"); }
            catch (Exception ex) { log?.Warning(ex, "[Proteus] test harness: the recomposite after the sidecar put-back failed"); }
        }

        if (redraw) game.RequestRedraw();
        log?.Information("[Proteus] test harness: put back {0} slot(s), {1} hold(s); sweep {2}; studio {3}",
                         gearResults.Count, holdResults.Count, sweep,
                         studioResults.Count == 0 ? "none" : string.Join(", ", studioResults.Select(s => $"{s.Files}/{s.Panel}{(s.Code is { } c ? $" ({c})" : "")}")));

        // Last: the Glamourer state goes back over what gear put-back restored (its originals are post-apply states).
        BindingPutBack? binding = null;
        try { binding = bindings?.PutBack(skipHalfRecordedBinding); }
        catch (Exception ex) { log?.Warning(ex, "[Proteus] test harness: putting back the binding session failed"); }

        // The auto refit preference the worn-refit trigger recorded: back while still what its job left.
        string preference;
        try { preference = autoRefitPreference?.PutBack(game.AutoRefit().Busy) ?? "none"; }
        catch (Exception ex) { log?.Warning(ex, "[Proteus] test harness: putting back the auto refit preference failed"); preference = "failed"; }

        // The matcap seed route's images: files of the harness's own, deleted while still what it wrote.
        List<UndoEntry> images;
        try { images = PutBackSeededImages(); }
        catch (Exception ex) { log?.Warning(ex, "[Proteus] test harness: putting back the matcap images failed"); images = []; }
        var mods = matcapMods.ToList();
        matcapMods.Clear();

        // After the existing steps, in the same call: the camera back and the emote stood up (sent only; confirmed later).
        PoseSent pose;
        try { pose = PutBackPose(); }
        catch (Exception ex) { log?.Warning(ex, "[Proteus] test harness: putting back the pose failed"); pose = PoseSent.Nothing; }
        return new PutBackReport(gearResults, holdResults, sweep, redraw || binding?.Restored == true, binding)
               { Studio = studioResults, MatcapImages = images, MatcapMods = mods, Sidecar = sidecars, AutoRefit = autoRefit,
                 Output = output, AutoRefitPreference = preference,
                 JobBackedMods = TakeJobBackedMods(), Pose = pose };
    }

    // ── the Studio ──────────────────────────────────────────────────────────

    private StudioSession? studio;

    /// <summary>
    /// A Studio session is recorded: from the first <c>studio-open</c> until put-back ends it. While it is, design
    /// binding's apply refuses (put-back-first). A put-back that finds the session touched leaves it recorded.
    /// </summary>
    public bool HasStudioSession => studio != null;

    internal StudioSession? StudioSessionNow => studio;

    /// <summary>The session as <c>/studio</c> and <c>/state</c> show it; null with none.</summary>
    internal object? StudioSessionView() => studio is not { } s ? null : new
    {
        modDir = s.ModDir, file = s.File, windowOpened = s.WindowOpened, editVersion = s.EditVersion, snapshotTaken = true,
        filesSaved = s.Files.Select(f => new { file = f.Key, sha256 = f.Value }).ToList(),
    };

    /// <summary>Open a mod's model in the Studio once the gate and the folder check passed. One session at a time.</summary>
    /// <param name="wear">Then put it on the character, as the player's click in the model list does. The mod's setting and
    /// the slot are recorded first, and go back at put-back; a mod something holds is refused, as a hold is not recorded.</param>
    public ChangeResult StudioOpen(string modDir, string model, bool show, bool wear = false)
    {
        if (game.Studio is not { } port) return ChangeResult.Fail(503, "studio-unavailable", "the Studio is not available");
        if (studio != null)
            return ChangeResult.Fail(409, "put-back-first", $"a Studio session on {studio.ModDir} is recorded; put back first");
        Guid collection = default;
        var before = PermanentSetting.Inherits;
        bool hadRecord = Bindings.HasRecord;
        if (wear)
        {
            if (game.PlayerCollection() is not { } c)
                return ChangeResult.Fail(503, "penumbra-unavailable", "Penumbra is not available");
            collection = c;
            if (game.QueryHold(c, modDir) is not { Present: false })
                return ChangeResult.Fail(409, "held", $"a temporary setting holds {modDir}, or it could not be read; wear records none");
            if (Bindings.BeginExternalPermanent(c, modDir, out before) is { } unrecorded) return unrecorded;
        }
        var o = port.Open(modDir, model, show);
        if (o.Refused is { } r)
        {
            if (wear && !hadRecord && gear.Count == 0) Bindings.ResetUnusedRecord();
            return ChangeResult.Fail(r.Status, r.Code, r.Message);
        }
        studio = new StudioSession(modDir, o.File!, o.Snapshot!, o.WindowOpened) { EditVersion = o.EditVersion };
        log?.Information("[Proteus] test harness: opened {0} in the Studio ({1})", studio.File, modDir);
        if (!wear) return ChangeResult.Ok(WithSession(o.State));

        object? wore;
        try { wore = port.Wear((slot, item) => Equip(slot, item, null) is { Status: not 200 } refused ? refused.Code ?? "refused" : null); }
        finally { Bindings.NoteExternalPermanent(collection, modDir, before); }
        var state = WithSession(port.View());
        state["wear"] = wore;
        return ChangeResult.Ok(state);
    }

    /// <summary>Set the Studio's controls for the session's model.</summary>
    public ChangeResult StudioSet(StudioSetRequest request)
    {
        if (SessionRefusal() is { } refused) return refused;
        var o = game.Studio!.Set(request, studio!);
        if (o.Refused is { } r) return ChangeResult.Fail(r.Status, r.Code, r.Message);
        studio!.EditVersion = o.EditVersion;
        var state = o.State;
        if (request.Freeze is { } fz)
        {
            // Applied last; memory only, never the user's saved setting.
            var before = game.FreezeSetting();
            game.SetFreezeOverride(fz);
            NoteFreezeOverride(fz, before.Override ?? before.Setting);
            state = game.Studio.View();
        }
        return ChangeResult.Ok(new Dictionary<string, object?>
        {
            ["applied"] = new
            {
                tool = request.Tool, mode = request.Mode, view = request.View, mirror = request.Mirror, adjacent = request.Adjacent, falloffMm = request.FalloffMm,
                moveSkin = request.MoveSkin, unlockAll = request.UnlockAll ? true : (bool?)null,
                part = request.Part, freeze = request.Freeze,
            },
            ["locks"] = o.Locks.Select(l => new { label = l.Label, result = l.Result }).ToList(),
            ["chosen"] = o.Chosen,
            ["state"] = WithSession(state),
        });
    }

    /// <summary>One drag (or undo) of the session's model, saved; what it saved is recorded for put-back.</summary>
    public ChangeResult StudioDrag(StudioDragRequest request)
    {
        if (SessionRefusal() is { } refused) return refused;
        var o = game.Studio!.Drag(request, studio!);
        // Only a drag that went ahead is recorded: a refusal's counters are not the harness's.
        if (o.Refused is { } r) return ChangeResult.Fail(r.Status, r.Code, r.Message);
        studio!.Record(o.Files, o.EditVersion);
        return ChangeResult.Ok(new Dictionary<string, object?>
        {
            ["kind"] = o.Kind, ["moved"] = o.Moved, ["nodes"] = o.Nodes, ["worstMm"] = o.WorstMm,
            ["pivot"] = o.Pivot is { } p ? new[] { p.X, p.Y, p.Z } : null, ["saved"] = o.Saved,
            ["status"] = o.Status is { } text ? new { text = Scrub(text), isError = o.StatusIsError } : null,
            ["state"] = WithSession(o.State),
        });
    }

    /// <summary>One stroke of the Hair flow tool on the session's model, saved; what it saved is recorded for put-back.</summary>
    public ChangeResult StudioComb(StudioCombRequest request)
    {
        if (SessionRefusal() is { } refused) return refused;
        var o = game.Studio!.Comb(request, studio!);
        if (o.Refused is { } r) return ChangeResult.Fail(r.Status, r.Code, r.Message);
        studio!.Record(o.Files, o.EditVersion);
        static float[] xyz(System.Numerics.Vector3 v) => [v.X, v.Y, v.Z];
        var answer = new Dictionary<string, object?>
        {
            ["kind"] = o.Kind, ["changed"] = o.Changed, ["meshesAdded"] = o.MeshesAdded, ["meshesRefused"] = o.MeshesRefused,
            ["saved"] = o.Saved, ["status"] = o.Status is { } text ? new { text = Scrub(text), isError = o.StatusIsError } : null,
            ["sample"] = o.Sample.Select(s => new { vertex = s.Vertex, before = xyz(s.Before), after = xyz(s.After) }).ToList(),
            ["state"] = WithSession(o.State),
        };
        if (o.BoneTurnDeg is { } turn) answer["boneTurnDeg"] = turn;
        return ChangeResult.Ok(answer);
    }

    /// <summary>Start the Hair flow tool's Shine job on the session's model. Null run on a refusal.</summary>
    public (ChangeResult? Refused, int Run) StudioShine(int percent)
    {
        if (SessionRefusal() is { } refused) return (refused, 0);
        var o = game.Studio!.StartShine(percent, studio!);
        if (o.Refused is { } r) return (ChangeResult.Fail(r.Status, r.Code, r.Message), 0);
        log?.Information("[Proteus] test harness: set the hair's shine to {0}% in {1}", percent, studio!.ModDir);
        return (null, o.Run);
    }

    /// <summary>How that job stands. Once it is done, what it wrote is recorded for put-back in the same framework call.</summary>
    internal StudioShineStatus? StudioShineStatus(int run)
    {
        if (game.Studio is not { } port || studio is not { } session) return null;
        var status = port.ShineStatus(run, session);
        if (status?.Result is { } result) session.Record(result.Files, session.EditVersion);   // the model itself is as it was
        return status;
    }

    /// <summary>The Matcaps tool's click preview on the session's model: a Penumbra temporary mod, never a mod write.</summary>
    public ChangeResult StudioMatcapPreview(StudioMatcapPreviewRequest request)
    {
        if (SessionRefusal() is { } refused) return refused;
        var o = game.Studio!.MatcapPreview(request, studio!);
        if (o.Refused is { } r) return ChangeResult.Fail(r.Status, r.Code, r.Message);
        return ChangeResult.Ok(new Dictionary<string, object?> { ["preview"] = o.Preview, ["state"] = WithSession(o.State) });
    }

    /// <summary>
    /// Start "Save the selected parts to an accessory mod" on the session's model. The source mod is never written and
    /// the new mod is kept (as install-mod's): nothing is recorded for put-back. Null run on a refusal.
    /// </summary>
    public (ChangeResult? Refused, int Run) StudioAccessory(StudioAccessoryRequest request)
    {
        if (SessionRefusal() is { } refused) return (refused, 0);
        var o = game.Studio!.StartAccessory(request, studio!);
        if (o.Refused is { } r) return (ChangeResult.Fail(r.Status, r.Code, r.Message), 0);
        log?.Information("[Proteus] test harness: started accessory save {0} from {1}", o.Run, studio!.ModDir);
        return (null, o.Run);
    }

    /// <summary>
    /// <c>studio-reconcile</c>'s panel call, on the session's mod: the session checked, the pass run, and every free-text
    /// field (the status line, switch names) scrubbed as the other Studio answers are.
    /// </summary>
    public (ChangeResult? Refused, StudioReconcileResult? Result) StudioReconcile(StudioReconcileRequest request)
    {
        if (SessionRefusal() is { } refused) return (refused, null);
        var o = game.Studio!.Reconcile(request, studio!);
        if (o.Refused is { } r) return (ChangeResult.Fail(r.Status, r.Code, r.Message), null);
        var x = o.Result!;
        log?.Information("[Proteus] test harness: ran the part-switch cleanup on {0}: {1}", studio!.ModDir, x.Summary);
        return (null, x with
        {
            Done = ScrubDone(x.Done), Status = x.Status is { } st ? Scrub(st) : null, Switches = ScrubSwitches(x.Switches),
        });
    }

    /// <summary><c>studio-switch</c>'s panel call: one switch staged and written, answered scrubbed.</summary>
    public (ChangeResult? Refused, StudioSwitchResult? Result) StudioSwitch(StudioSwitchRequest request)
    {
        if (SessionRefusal() is { } refused) return (refused, null);
        var o = game.Studio!.WriteSwitch(request, studio!);
        if (o.Refused is { } r) return (ChangeResult.Fail(r.Status, r.Code, r.Message), null);
        var x = o.Result!;
        log?.Information("[Proteus] test harness: wrote a part switch into {0}: {1}", studio!.ModDir, x.Ok ? "ok" : "refused");
        return (null, x with
        {
            Message = x.Message is { } m ? Scrub(m) : null, Status = x.Status is { } st ? Scrub(st) : null,
            GroupName = x.GroupName is { } g ? Scrub(g) : null, Reconciled = ScrubDone(x.Reconciled),
            Switches = ScrubSwitches(x.Switches),
        });
    }

    private StudioReconciled? ScrubDone(StudioReconciled? d)
        => d is null ? null : d with { Dropped = d.Dropped.Select(Scrub).ToList() };

    private StudioSwitchesView? ScrubSwitches(StudioSwitchesView? v)
        => v is null ? null : v with
        {
            Items = v.Items.Select(i => i with
            {
                Group = Scrub(i.Group), Switches = i.Switches.Select(s => s with { Name = Scrub(s.Name) }).ToList(),
            }).ToList(),
        };

    /// <summary>The state body with the session added.</summary>
    internal Dictionary<string, object?> WithSession(IReadOnlyDictionary<string, object?>? state)
    {
        var body = state != null ? new Dictionary<string, object?>(state) : new Dictionary<string, object?>();
        if (body.TryGetValue("status", out var line) && line is StudioStatusLine s0)
            body["status"] = new { text = Scrub(s0.text), isError = s0.isError };
        // Switch names and group names are the user's own text: scrubbed as the status line is.
        if (body.TryGetValue("switches", out var sw) && sw is StudioSwitchesView switches)
            body["switches"] = ScrubSwitches(switches);
        body["harnessOpened"] = studio is { } s && game.Studio is { } port && port.IsOpen(s.ModDir, s.File);
        body["session"] = StudioSessionView();
        return body;
    }

    private ChangeResult? SessionRefusal()
    {
        if (game.Studio is not { } port) return ChangeResult.Fail(503, "studio-unavailable", "the Studio is not available");
        if (studio is not { } s) return ChangeResult.Fail(409, "no-studio-session", "open a model with /actions/studio-open first");
        if (!port.IsOpen(s.ModDir, s.File))
            return ChangeResult.Fail(409, "studio-changed", "the Studio no longer has the model the harness opened");
        return null;
    }

    private UndoEntry UndoHold(HoldRecord rec)
    {
        if (game.QueryHold(rec.Collection, rec.ModDir) is not { } q) return new UndoEntry(rec.ModDir, "failed", "penumbra-unavailable");
        if (!q.Present) return new UndoEntry(rec.ModDir, "gone");
        if (q.Locked || q.Source != HoldSource) return new UndoEntry(rec.ModDir, "changed");
        return game.ClearHold(rec.Collection, rec.ModDir) switch
        {
            null or "NothingChanged" => new UndoEntry(rec.ModDir, "cleared"),
            "ModMissing" or "CollectionMissing" => new UndoEntry(rec.ModDir, "gone"),
            var ec => new UndoEntry(rec.ModDir, "failed", ec),
        };
    }

    private UndoEntry UndoGear(GearRecord rec)
    {
        if (game.GearNow() is not { } now) return new UndoEntry(rec.Slot, "failed", "glamourer-unavailable");
        if (!now.TryGetValue(rec.Slot, out var worn)) return new UndoEntry(rec.Slot, "failed", "glamourer-unavailable");
        if (!StillOurs(rec, worn)) return new UndoEntry(rec.Slot, "changed");
        // The slot was empty before the session and Proteus's carrier sits there now: empty from the player's side, and
        // taking the carrier off would only strip a hosted shell until Proteus re-equips it.
        bool overOurCarrier = rec.Nothing && IsOurCarrier(rec.Slot, worn);
        if (overOurCarrier && GlamourerItemIds.IsEmpty(rec.Original.Item))
            return new UndoEntry(rec.Slot, "restored");
        if (game.SetGear(rec.Slot, rec.Original.Item, rec.Original.Dye1, rec.Original.Dye2) is { } ec)
            return new UndoEntry(rec.Slot, "failed", ec);
        // The player's piece is back over Proteus's carrier: drop Proteus's record of it now, or its teardown on unload
        // (which reads a walk taken before this write) would take the player's piece off again.
        if (overOurCarrier) game.ForgetCarrierRecord(rec.Slot);
        return new UndoEntry(rec.Slot, "restored");
    }

    /// <summary>
    /// Whether the slot still holds what the harness put on: exactly <see cref="GearRecord.Applied"/>; or, unverified,
    /// anything but a Proteus carrier; or the requested model in any spelling with the same dyes.
    /// </summary>
    private bool StillOurs(GearRecord rec, Worn worn)
    {
        if (worn == rec.Applied) return true;
        // An emptied slot: still empty, or holding one of Proteus's RECORDED carriers by this very read's item id. Being a
        // carrier slot never counts alone: a piece the player put on since is theirs.
        if (rec.Nothing)
            return GlamourerItemIds.IsEmpty(worn.Item) || IsOurCarrier(rec.Slot, worn);
        if (!rec.Verified) return !game.CarrierSlots().Contains(rec.Slot, StringComparer.OrdinalIgnoreCase);
        return rec.Requested is { } req && HarnessGear.TryDecode(worn.Item) == req
            && worn.Dye1 == rec.Applied.Dye1 && worn.Dye2 == rec.Applied.Dye2;
    }

    /// <summary>The slot holds the carrier Proteus recorded equipping in THAT slot (both rings share one item id).</summary>
    private bool IsOurCarrier(string slot, Worn worn)
        => game.RecordedCarrierItemId(slot) is { } id && worn.Item == id;

    // ── views ───────────────────────────────────────────────────────────────

    /// <summary>What <c>/state.harnessChanges</c> shows.</summary>
    public object View() => new
    {
        stopping,
        gear = HarnessGear.Slots.Where(gear.ContainsKey).Select(s => gear[s]).Select(g => new
        {
            slot = g.Slot, original = WornJson(g.Original), applied = WornJson(g.Applied),
            requested = g.Requested is { } r ? new { set = r.Set, variant = r.Variant } : null,
            verified = g.Verified, atUtc = g.AtUtc, nothing = g.Nothing,
        }).ToList(),
        holds = holds.Values.Select(h => new
        {
            mod = h.ModDir, collection = h.Collection, enabled = h.Enabled, priority = h.Priority,
            before = new { enabled = h.Before.Enabled, priority = h.Before.Priority, temporary = h.Before.Temporary,
                           configured = h.Before.Configured },
            options = h.Options == null ? null : OptionPairs(h.Options),
            atUtc = h.AtUtc,
        }).ToList(),
        studio = StudioSessionView(),
        binding = bindings?.View(),
        applySettling,
        poseSettling,
        emote = emote is { } em ? new { name = em.Name, mode = em.Mode, settled = em.Settled, atUtc = em.AtUtc } : null,
        camera = camera is { } cr ? new { atUtc = cr.AtUtc } : null,
        sidecar = sidecar.View(),
        autoRefitOverride = autoRefitOverride is { } o ? new { enabled = o.Enabled, before = o.BeforeEffective, atUtc = o.AtUtc } : null,
        autoRefitPubesOverride = autoRefitPubesOverride is { } po
            ? new { pubes = po.Pubes, before = po.BeforeEffective, atUtc = po.AtUtc } : null,
        output = new
        {
            locksActive = OutputLocks.Active,
            shellFault = shellFaultArmed,
            autoRedrawOverride = autoRedrawOverride is { } r ? new { enabled = r.Enabled, before = r.BeforeEffective, atUtc = r.AtUtc } : null,
        },
        freezeOverride = freezeOverride is { } fo ? new { enabled = fo.Enabled, before = fo.BeforeEffective, atUtc = fo.AtUtc } : null,
    };

    /// <summary>The slots and mods still recorded, for the warning when put-back cannot run.</summary>
    public string Leftovers()
        => string.Join(", ", gear.Keys.Concat(holds.Values.Select(h => h.ModDir)).Concat(bindings?.Leftovers() ?? [])
                                 .Concat(studio is { } s
                                     ? [$"Studio edits in {s.ModDir} ({(s.Files.Count == 0 ? "nothing saved" : string.Join(", ", s.Files.Keys))}): press Undo saved changes"]
                                     : [])
                                 .Concat(sidecar.Leftovers())
                                 .Concat(autoRefitOverride != null ? ["the auto-refit override"] : [])
                                 .Concat(autoRefitPubesOverride != null ? ["the auto-refit pubes override"] : [])
                                 .Concat(OutputLocks.Active ? ["output locks"] : [])
                                 .Concat(shellFaultArmed ? ["the shell fault"] : [])
                                 .Concat(autoRedrawOverride != null ? ["the auto-redraw override"] : [])
                                 .Concat(freezeOverride != null ? ["the freeze override"] : [])
                                 .Concat(autoRefitPreference?.Recorded == true ? ["the auto refit preference (the worn-refit trigger's)"] : [])
                                 .Concat(jobBackedMods.Select(kv => $"{kv.Key}: restore by job {kv.Value}"))
                                 .Concat(PoseLeftovers()));

    internal bool Empty => gear.Count == 0 && holds.Count == 0 && bindings?.HasSession != true && studio == null
                        && sidecar.Empty && autoRefitOverride == null && autoRefitPubesOverride == null
                        && !OutputLocks.Active && !shellFaultArmed && autoRedrawOverride == null && freezeOverride == null
                        && autoRefitPreference?.Recorded != true && jobBackedMods.Count == 0 && PoseEmpty;
}
