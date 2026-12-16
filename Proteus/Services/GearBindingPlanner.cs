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
public readonly record struct LedgerEntry(
    ModSettingState Original, ModSettingState Written, IReadOnlySet<string> WrittenGroups,
    GearKey Owner, ClaimKind Kind, Guid Collection);

/// <summary>A bound piece that is worn and in effect.</summary>
public sealed class GearApplication
{
    public required GearKey Key { get; init; }
    public required GearBinding Binding { get; set; }
    public Guid Collection { get; set; }
    public long Seq { get; set; }
    public Dictionary<string, ClaimKind> Claims { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Republished after a reload or login: its colours show, but taking it off puts nothing back.</summary>
    public bool OverridesOnly { get; set; }

    public GearApplication Clone() => new()
    {
        Key = Key, Binding = Binding, Collection = Collection, Seq = Seq,
        Claims = new Dictionary<string, ClaimKind>(Claims, StringComparer.OrdinalIgnoreCase),
        OverridesOnly = OverridesOnly,
    };
}

/// <summary>What the next settle does with the change it saw.</summary>
public sealed record GearPlan(IReadOnlyList<GearKey> PutBack, IReadOnlyList<GearKey> Apply, bool Absorb)
{
    public static readonly GearPlan Nothing = new([], [], false);
    public bool IsEmpty => PutBack.Count == 0 && Apply.Count == 0;
}

public enum ReleaseKind { SkipCollection, LeaveChanged, HandTo, WriteOriginal }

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
    /// Proteus carrier keeps what <paramref name="previous"/> had (0 when it had nothing), so it never reads as a change.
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

            bool unknown = read == null;
            bool carrier = unknown || carrierSlots.Contains(slot) || (id != 0 && carrierItemIds.Contains(id));
            if (carrier) id = previous != null && previous.TryGetValue(slot, out var had) ? had : 0;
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
    /// mod off, and with no entry the latest active application that ticks it.
    /// </summary>
    public static GearKey? BagOwner(string mod, LedgerEntry? entry, IEnumerable<GearApplication> active)
    {
        if (entry is { } e) return e.Kind == ClaimKind.Explicit ? e.Owner : null;
        GearApplication? best = null;
        foreach (var a in active)
            if (a.Claims.TryGetValue(mod, out var k) && k == ClaimKind.Explicit && (best == null || a.Seq > best.Seq))
                best = a;
        return best?.Key;
    }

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
    /// What an orphaned entry's departure does (D29): another collection is skipped; a mod the player changed since is
    /// left; a worn claimant takes it over; else the original goes back.
    /// </summary>
    public static ReleaseStep PlanRelease(LedgerEntry entry, ModSettingState? live, Guid currentColl, GearApplication? successor)
    {
        if (entry.Collection != currentColl) return new(ReleaseKind.SkipCollection);
        if (live is not { } l || !SameState(entry, l)) return new(ReleaseKind.LeaveChanged);
        if (successor != null) return new(ReleaseKind.HandTo, successor);
        return new(ReleaseKind.WriteOriginal);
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
