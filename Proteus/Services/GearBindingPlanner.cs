using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Proteus.Services;

/// <summary>How a worn piece claims a mod: it ticked it, or it switches the unticked Proteus mods off.</summary>
public enum ClaimKind { Explicit, Implicit }

/// <summary>
/// One mod's permanent Penumbra setting in the player's collection. For an "inherits" value, <see cref="Enabled"/>,
/// <see cref="Priority"/> and <see cref="Options"/> hold the effective inherited values. A mod never configured in the
/// collection reads as <see cref="Unset"/>.
/// </summary>
public readonly record struct ModSettingState(
    bool Enabled, int Priority, IReadOnlyDictionary<string, IReadOnlyList<string>> Options, bool Inherits)
{
    public static readonly ModSettingState Unset =
        new(false, 0, new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase), true);

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Groups(
        IEnumerable<KeyValuePair<string, IReadOnlyList<string>>>? groups)
    {
        var d = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (groups != null) foreach (var (g, o) in groups) d[g] = o.ToList();
        return d;
    }

    /// <summary>Every field equal; group names ignoring case, options order-insensitive. For tests and logs.</summary>
    public static bool Equivalent(ModSettingState a, ModSettingState b)
    {
        if (a.Inherits != b.Inherits || a.Enabled != b.Enabled || a.Priority != b.Priority) return false;
        if (a.Options.Count != b.Options.Count) return false;
        foreach (var (g, o) in a.Options)
        {
            if (!GearBindingPlanner.TryGetGroup(b.Options, g, out var other)) return false;
            if (!GearBindingPlanner.SameSelection(o, other)) return false;
        }
        return true;
    }

    public override string ToString()
        => $"{(Inherits ? "inherits " : "")}{(Enabled ? "on" : "off")} p{Priority} " +
           string.Join("; ", Options.Select(kv => $"{kv.Key}=[{string.Join(",", kv.Value)}]"));
}

/// <summary>
/// The put-back record for one mod a gear binding wrote. Only the owner leaving writes the mod back (D29).
/// </summary>
/// <param name="Original">The mod's permanent value just before the gear write that created the entry.</param>
/// <param name="Written">The mod's full state after the last gear write (or the live value an Update adopted).</param>
/// <param name="WrittenGroups">The option groups that last write wrote, in the mod's own spelling.</param>
/// <param name="TurnsOff">The state before the piece went on is unknown (it was already worn when it was bound, at load or
/// when gear bindings came on), so the mod counts as brought by it: the last claimant leaving switches it off, and
/// <paramref name="Original"/> is never written back.</param>
/// <param name="HandSet">Never written by gear bindings, and not as the piece's binding holds it: the settings are the
/// player's own, so a departure treats them as changed.</param>
public readonly record struct LedgerEntry(
    ModSettingState Original, ModSettingState Written, IReadOnlySet<string> WrittenGroups,
    GearKey Owner, ClaimKind Kind, Guid Collection, bool TurnsOff = false, bool HandSet = false);

/// <summary>A bound piece that is worn and in effect.</summary>
public sealed class GearApplication
{
    public required GearKey Key { get; init; }
    public required GearBinding Binding { get; set; }
    public Guid Collection { get; set; }
    public long Seq { get; set; }
    public Dictionary<string, ClaimKind> Claims { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Republished after a reload, a login or gear bindings coming on: its colours show, but its saved settings weren't
    /// applied. Taking it off switches off the mods it brings.
    /// </summary>
    public bool OverridesOnly { get; set; }

    /// <summary>
    /// Ticked mods whose captured colours aren't published yet: the piece was bound while worn, so colour edits keep going
    /// where they went before. A successful write of the mod for this piece ends the hold.
    /// </summary>
    public HashSet<string> HeldBack { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public GearApplication Clone() => new()
    {
        Key = Key, Binding = Binding, Collection = Collection, Seq = Seq,
        Claims = new Dictionary<string, ClaimKind>(Claims, StringComparer.OrdinalIgnoreCase),
        OverridesOnly = OverridesOnly,
        HeldBack = new HashSet<string>(HeldBack, StringComparer.OrdinalIgnoreCase),
    };
}

/// <summary>What the next settle does with the change it saw.</summary>
public sealed record GearPlan(IReadOnlyList<GearKey> PutBack, IReadOnlyList<GearKey> Apply, bool Absorb)
{
    public static readonly GearPlan Nothing = new([], [], false);
    public bool IsEmpty => PutBack.Count == 0 && Apply.Count == 0;
}

/// <summary><c>LeaveOn</c>: unticked while worn with nothing known from before, so the mod stays exactly as it is.
/// <c>KeepForSuccessor</c>: the player's change stays and the record moves to another worn piece, unwritten.</summary>
public enum ReleaseKind { SkipCollection, LeaveChanged, HandTo, WriteOriginal, TurnOff, KeepForSuccessor, LeaveOn }

/// <summary>What an orphaned ledger entry's departure does (D29).</summary>
public readonly record struct ReleaseStep(ReleaseKind Kind, GearApplication? Successor = null);

/// <summary>Whether a row's Apply/Update may run.</summary>
public enum RowGate { Allowed, Off, NotWorn }

/// <summary>The settle's automation-hold decision (D21).</summary>
public readonly record struct SettleDecision(bool Run, long NewDueAt, long HeldSince, bool Capped);

/// <summary>
/// The gear-binding decisions, free of Dalamud: which slots changed, what to put back and apply, who wins a mod, what a
/// write leaves the mod at, and what a departure does.
/// </summary>
public static class GearBindingPlanner
{
    /// <summary>Glamourer's equipment slots gear bindings watch, top first: a later application wins a shared mod.</summary>
    public static readonly string[] SlotOrder =
        ["Body", "Legs", "Feet", "Hands", "Head", "Ears", "Neck", "Wrists", "RFinger", "LFinger"];

    public static readonly HashSet<string> AccessorySlots = new(StringComparer.Ordinal)
        { "Ears", "Neck", "Wrists", "RFinger", "LFinger" };

    /// <summary>How long Glamourer automation's reapply/finalize pair may take; the settle is capped at this.</summary>
    public const int AutomationHoldCapMs = 5000;

    public static int SlotRank(string slot)
    {
        var i = Array.IndexOf(SlotOrder, slot);
        return i < 0 ? SlotOrder.Length : i;
    }

    // ── Reading what is worn ───────────────────────────────────────────────────

    /// <summary>
    /// Slot → item id from a Glamourer state. An empty slot (0 or Glamourer's "Nothing") reads 0; a slot holding a
    /// Proteus carrier known only by slot keeps what <paramref name="previous"/> had (0 when it had nothing), so it never
    /// reads as a change. A carrier's own item id in the slot reads as empty: carriers never replace a real piece, so what
    /// was there has come off (unless it is that very item, as with two of the same ring).
    /// A slot the state doesn't hold, or holds in a shape that can't be read, is unknown, not empty: it too keeps what
    /// <paramref name="previous"/> had, so it never reads as the piece coming off.
    /// </summary>
    public static Dictionary<string, ulong> ReadWorn(
        JObject state, IReadOnlyCollection<string> carrierSlots, IReadOnlyCollection<ulong> carrierItemIds,
        IReadOnlyDictionary<string, ulong>? previous)
    {
        var worn = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var slot in SlotOrder)
        {
            ulong? read;
            try { read = state["Equipment"]?[slot]?["ItemId"]?.ToObject<ulong?>(); }
            catch (Exception) { read = null; }
            ulong id = read ?? 0;
            if (GlamourerItemIds.IsEmpty(id)) id = 0;

            ulong had = previous != null && previous.TryGetValue(slot, out var p) ? p : 0;
            if (id != 0 && carrierItemIds.Contains(id)) id = id == had ? had : 0;
            else if (read == null || carrierSlots.Contains(slot)) id = had;
            worn[slot] = id;
        }
        return worn;
    }

    /// <summary>The slots whose item changed, in <see cref="SlotOrder"/>.</summary>
    public static List<string> Diff(IReadOnlyDictionary<string, ulong> before, IReadOnlyDictionary<string, ulong> after)
        => SlotOrder.Where(s => before.GetValueOrDefault(s) != after.GetValueOrDefault(s)).ToList();

    // ── Settling ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Whether a due settle runs now, or waits out Glamourer automation's pairing window (D21). <paramref name="heldSince"/>
    /// 0 means not deferred yet; the hold is capped at <see cref="AutomationHoldCapMs"/>.
    /// </summary>
    public static SettleDecision SettleDue(long now, long dueAt, long msSinceForeignReapply, long heldSince, int windowMs)
    {
        if (dueAt == 0 || now < dueAt) return new(false, dueAt, heldSince, false);
        if (msSinceForeignReapply >= 0 && msSinceForeignReapply < windowMs)
        {
            if (heldSince == 0) return new(false, now + (windowMs - msSinceForeignReapply), now, false);
            if (now - heldSince >= AutomationHoldCapMs) return new(true, 0, 0, true);
            return new(false, now + (windowMs - msSinceForeignReapply), heldSince, false);
        }
        return new(true, 0, 0, false);
    }

    // ── Planning a settled change ──────────────────────────────────────────────

    /// <summary>
    /// Pieces to put back (an active key whose slot changed) and to apply (a bound, non-empty key that went on and isn't
    /// already active). An absorbed settle does neither.
    /// </summary>
    public static GearPlan PlanGearApply(
        IReadOnlyDictionary<string, ulong> before, IReadOnlyDictionary<string, ulong> after,
        Func<GearKey, bool> isBound, IReadOnlyCollection<GearKey> active, bool absorb)
    {
        if (absorb) return new GearPlan([], [], true);

        var putBack = new List<GearKey>();
        var apply   = new List<GearKey>();
        foreach (var slot in Diff(before, after))
        {
            var oldId = before.GetValueOrDefault(slot);
            var newId = after.GetValueOrDefault(slot);
            var oldKey = new GearKey(slot, oldId);
            var newKey = new GearKey(slot, newId);
            if (oldId != 0 && active.Contains(oldKey)) putBack.Add(oldKey);
            if (newId != 0 && isBound(newKey) && !active.Contains(newKey)) apply.Add(newKey);
        }
        return new GearPlan(putBack, apply, false);
    }

    /// <summary>
    /// Sequence numbers for one batch's new applications, from <paramref name="nextSeq"/> up, in reverse slot order: the
    /// top slot (Body) gets the latest, so it wins a mod it shares with a piece applied in the same batch.
    /// </summary>
    public static List<(GearKey Key, long Seq)> AssignSeq(IEnumerable<GearKey> apply, long nextSeq)
    {
        var result = new List<(GearKey, long)>();
        foreach (var key in apply.OrderByDescending(k => SlotRank(k.Slot)).ThenBy(k => k.ItemId))
            result.Add((key, nextSeq++));
        return result;
    }

    // ── Claims and winners ─────────────────────────────────────────────────────

    /// <summary>
    /// The mods a binding claims: its ticked mods that are installed (explicit), and with "switch off the others", every
    /// other discovered Proteus mod but the ones that ship their own Penumbra content (implicit).
    /// </summary>
    public static Dictionary<string, ClaimKind> Claims(
        GearBinding binding, IReadOnlyCollection<string> proteusMods, IReadOnlyCollection<string> exempt)
    {
        var installed = new HashSet<string>(proteusMods, StringComparer.OrdinalIgnoreCase);
        var claims = new Dictionary<string, ClaimKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in binding.Mods)
            if (installed.Contains(m.ModDirectory)) claims[m.ModDirectory] = ClaimKind.Explicit;

        if (binding.SwitchOffOthers)
        {
            var skip = new HashSet<string>(exempt, StringComparer.OrdinalIgnoreCase);
            foreach (var m in installed)
                if (!claims.ContainsKey(m) && !skip.Contains(m)) claims[m] = ClaimKind.Implicit;
        }
        return claims;
    }

    /// <summary>
    /// The application that decides a mod: the latest that ticks it, else the latest that switches it off, else none. An
    /// explicit tick beats an implicit off whatever their order (D20).
    /// </summary>
    public static GearApplication? Resolve(string mod, IEnumerable<GearApplication> active)
    {
        GearApplication? bestExplicit = null, bestImplicit = null;
        foreach (var a in active)
        {
            if (!a.Claims.TryGetValue(mod, out var kind)) continue;
            if (kind == ClaimKind.Explicit) { if (bestExplicit == null || a.Seq > bestExplicit.Seq) bestExplicit = a; }
            else if (bestImplicit == null || a.Seq > bestImplicit.Seq) bestImplicit = a;
        }
        return bestExplicit ?? bestImplicit;
    }

    /// <summary>
    /// Whose captured colours a mod shows (D14): the ledger owner when it ticked the mod, nobody when it only switches the
    /// mod off, and with no entry (or an owner holding the mod's colours back) the latest active application that ticks it
    /// and doesn't hold it back.
    /// </summary>
    public static GearKey? BagOwner(string mod, LedgerEntry? entry, IReadOnlyCollection<GearApplication> active)
    {
        if (entry is { } e)
        {
            if (e.Kind != ClaimKind.Explicit) return null;
            if (!active.Any(a => a.Key == e.Owner && a.HeldBack.Contains(mod))) return e.Owner;
        }
        GearApplication? best = null;
        foreach (var a in active)
            if (a.Claims.TryGetValue(mod, out var k) && k == ClaimKind.Explicit && !a.HeldBack.Contains(mod)
                && (best == null || a.Seq > best.Seq))
                best = a;
        return best?.Key;
    }

    /// <summary>The piece ticks the mod and its binding has it on.</summary>
    public static bool BringsOn(GearApplication app, string mod)
        => app.Claims.TryGetValue(mod, out var kind) && kind == ClaimKind.Explicit
        && app.Binding.Mods.Any(m => m.Enabled && string.Equals(m.ModDirectory, mod, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The entry under a new owner and claim. <see cref="LedgerEntry.TurnsOff"/> ends when the piece it was recorded for is
    /// still worn and no worn piece brings the mod any more (it was unticked, and the new owner only switches it off), so
    /// removal puts back what it was at that moment (<paramref name="live"/>).
    /// </summary>
    public static LedgerEntry MoveTo(
        LedgerEntry entry, GearApplication to, string mod, ModSettingState live, IReadOnlyCollection<GearApplication> active)
    {
        var moved = entry with { Owner = to.Key, Kind = to.Claims[mod] };
        bool dropped = active.Any(a => a.Key == entry.Owner) && !active.Any(a => BringsOn(a, mod));
        return entry.TurnsOff && dropped ? moved with { TurnsOff = false, HandSet = false, Original = live } : moved;
    }

    /// <summary>
    /// Bind to All saved the mod as on for a worn piece that last wrote it off, and it is on now: the record takes that over,
    /// so the mod goes off with the piece. Left alone it would read as the player's own change and stay on. Every other
    /// record already gives the right departure, and taking the live value there would write the old settings over the
    /// player's. A mod known to have been on before the piece is never taken over.
    /// </summary>
    /// <param name="bringsOn">The owner's binding, as it is now, has the mod on (<see cref="BringsOn"/>).</param>
    public static bool RebindAdopts(LedgerEntry entry, bool bringsOn, ModSettingState live)
        => entry.Kind == ClaimKind.Explicit && !entry.Written.Enabled && (entry.TurnsOff || !entry.Original.Enabled)
        && bringsOn && live.Enabled;

    /// <summary>The mod is set as the binding captured it; a captured group the mod no longer has is ignored.</summary>
    public static bool AsCaptured(ProteusModBinding captured, ModSettingState live)
        => captured.Enabled == live.Enabled && captured.Priority == live.Priority
        && captured.Options.All(kv => !TryGetGroup(live.Options, kv.Key, out var sel) || SameSelection(kv.Value, sel));

    // ── The value a write leaves ───────────────────────────────────────────────

    /// <summary>
    /// The mod's own spelling of a captured option group: the catalogue's key that matches ignoring case, else live's,
    /// else as given. Penumbra's single-option write finds a group by its exact name.
    /// </summary>
    public static string GroupSpelling(
        string group, IReadOnlyDictionary<string, HashSet<string>>? catalogue,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? liveGroups)
    {
        if (catalogue != null)
            foreach (var k in catalogue.Keys)
                if (string.Equals(k, group, StringComparison.OrdinalIgnoreCase)) return k;
        if (liveGroups != null)
            foreach (var k in liveGroups.Keys)
                if (string.Equals(k, group, StringComparison.OrdinalIgnoreCase)) return k;
        return group;
    }

    /// <summary>
    /// The mod's full state after a Take (D29). Explicit: each written selection replaces live's group of the same name
    /// (ignoring case), the binding's enabled state, the read-back priority. Implicit: live switched off. When every write
    /// answered "nothing changed", Penumbra kept no setting of the mod's own: live, unchanged.
    /// </summary>
    /// <param name="captured">Supplies only the enabled state; its raw options are never read.</param>
    /// <param name="optionWrites">What was actually written: <c>PlanOptionWrites</c>' writes, in the mod's spelling.</param>
    public static ModSettingState TakeValue(
        ProteusModBinding? captured, IReadOnlyList<(string Group, List<string> Selection)> optionWrites,
        ClaimKind kind, ModSettingState live, int readBackPriority, bool allNothingChanged)
    {
        if (allNothingChanged) return live;

        if (kind == ClaimKind.Implicit)
            return live with { Enabled = false, Inherits = false };

        var groups = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (g, o) in live.Options) groups[g] = o;
        foreach (var (g, sel) in optionWrites)
        {
            // Replace the group in place under the written spelling, never a second key differing only in case.
            var existing = groups.Keys.FirstOrDefault(k => string.Equals(k, g, StringComparison.OrdinalIgnoreCase));
            if (existing != null) groups.Remove(existing);
            groups[g] = sel.ToList();
        }
        return new ModSettingState(captured?.Enabled ?? false, readBackPriority, groups, false);
    }

    // ── Departures ─────────────────────────────────────────────────────────────

    /// <summary>
    /// What an orphaned entry's departure does (D29). Another collection is skipped. A mod the piece brought on goes off
    /// with it, even when the player changed it meanwhile, unless another worn piece brings it too; the player's own options
    /// and priority are never written over. A mod that was on before goes back to how it was, or is left when the player
    /// changed it.
    /// </summary>
    /// <param name="ownerLeft">The piece came off; false when it is still worn but no longer ticks the mod.</param>
    public static ReleaseStep PlanRelease(
        string mod, LedgerEntry entry, ModSettingState? live, Guid currentColl, GearApplication? successor, bool ownerLeft)
    {
        if (entry.Collection != currentColl) return new(ReleaseKind.SkipCollection);
        if (live is not { } l) return new(ReleaseKind.LeaveChanged);

        bool changed = !SameState(entry, l);
        if (changed || entry.HandSet)
        {
            bool broughtOn = entry.Kind == ClaimKind.Explicit && entry.Written.Enabled
                          && (entry.TurnsOff || !entry.Original.Enabled);
            if (!broughtOn || !l.Enabled) return new(ReleaseKind.LeaveChanged);
            if (successor != null && successor.Key != entry.Owner && BringsOn(successor, mod))
                return new(ReleaseKind.KeepForSuccessor, successor);
            // Any other claimant wants it off too, but handing it over would write that piece's options now, or an earlier
            // owner's original later: only switch it off, and end the record.
            if (ownerLeft) return new(ReleaseKind.TurnOff);
            if (changed) return new(ReleaseKind.LeaveChanged);
        }

        if (successor != null) return new(ReleaseKind.HandTo, successor);
        if (entry.TurnsOff) return new(ownerLeft || entry.Kind == ClaimKind.Implicit ? ReleaseKind.TurnOff : ReleaseKind.LeaveOn);
        return new(ReleaseKind.WriteOriginal);
    }

    /// <summary>
    /// Whether a mod that ships its own files must be redrawn after a batch: it went on or off, or it stays on and an option
    /// group both states hold changed (an option can pick another model). Priority alone doesn't count.
    /// </summary>
    public static bool NeedsRedraw(ModSettingState before, ModSettingState after)
    {
        if (before.Enabled != after.Enabled) return true;
        if (!after.Enabled) return false;
        foreach (var (g, sel) in before.Options)
            if (TryGetGroup(after.Options, g, out var now) && !SameSelection(sel, now)) return true;
        return false;
    }

    /// <summary>
    /// Whether the mod is still as gear bindings left it (D29). Enabled and priority always; an implicit entry compares
    /// every group in <c>Written</c>, an explicit one only the groups it wrote. A compared group missing from live is a
    /// change; groups only live has are ignored. Group names ignore case, option names don't. "Inherits" matches only
    /// "inherits".
    /// </summary>
    public static bool SameState(LedgerEntry entry, ModSettingState live)
    {
        var w = entry.Written;
        if (w.Inherits != live.Inherits) return false;
        if (w.Enabled != live.Enabled || w.Priority != live.Priority) return false;

        IEnumerable<string> compared = entry.Kind == ClaimKind.Implicit
            ? w.Options.Keys
            : w.Options.Keys.Where(g => entry.WrittenGroups.Any(x => string.Equals(x, g, StringComparison.OrdinalIgnoreCase)));

        foreach (var g in compared)
        {
            if (!TryGetGroup(live.Options, g, out var liveSel)) return false;
            if (!SameSelection(w.Options[g], liveSel)) return false;
        }
        return true;
    }

    internal static bool TryGetGroup(
        IReadOnlyDictionary<string, IReadOnlyList<string>> groups, string name, out IReadOnlyList<string> selection)
    {
        if (groups.TryGetValue(name, out selection!)) return true;
        foreach (var (k, v) in groups)
            if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) { selection = v; return true; }
        selection = [];
        return false;
    }

    /// <summary>Same options, order-insensitive; option names compare exactly, as Penumbra does.</summary>
    internal static bool SameSelection(IReadOnlyList<string> a, IReadOnlyList<string> b)
        => a.Count == b.Count && new HashSet<string>(a, StringComparer.Ordinal).SetEquals(b);

    // ── UI ─────────────────────────────────────────────────────────────────────

    /// <summary>Whether a row's Apply/Update may run: off is checked first, then worn (D30).</summary>
    public static RowGate Gate(bool featureOn, bool worn)
        => !featureOn ? RowGate.Off : !worn ? RowGate.NotWorn : RowGate.Allowed;

    /// <summary>Whether any of a mod's materials sit on this piece's model set (a label and sort key only).</summary>
    public static bool DrawsOnPiece(IEnumerable<string> materialPaths, string slot, int? set)
    {
        if (set is not { } s || s <= 0) return false;
        var prefix = AccessorySlots.Contains(slot) ? $"chara/accessory/a{s:D4}/" : $"chara/equipment/e{s:D4}/";
        foreach (var p in materialPaths)
            if (p.Replace('\\', '/').Contains(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
