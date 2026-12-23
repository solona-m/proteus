using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

public class GearBindingPlannerTests
{
    // ── Helpers ────────────────────────────────────────────────────────────────

    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> G(params (string Group, string[] Options)[] groups)
        => ModSettingState.Groups(groups.Select(g => new KeyValuePair<string, IReadOnlyList<string>>(g.Group, g.Options)));

    internal static ModSettingState S(bool on, int prio, params (string, string[])[] groups) => new(on, prio, G(groups), false);

    private static Dictionary<string, ulong> Worn(params (string Slot, ulong Id)[] items)
    {
        var d = GearBindingPlanner.SlotOrder.ToDictionary(s => s, _ => 0UL);
        foreach (var (s, id) in items) d[s] = id;
        return d;
    }

    private static JObject State(params (string Slot, ulong Id, int Stain)[] items)
    {
        var eq = new JObject();
        foreach (var (s, id, stain) in items) eq[s] = new JObject { ["ItemId"] = id, ["Stain"] = stain };
        return new JObject { ["Equipment"] = eq };
    }

    private static GearApplication App(string slot, ulong id, long seq, params (string Mod, ClaimKind Kind)[] claims)
    {
        var a = new GearApplication { Key = new GearKey(slot, id), Binding = new GearBinding { Slot = slot, ItemId = id }, Seq = seq };
        foreach (var (m, k) in claims) a.Claims[m] = k;
        return a;
    }

    private static readonly Func<GearKey, bool> AllBound = _ => true;

    // ── Planning ───────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-gear-bindings-1")]
    public void Bound_piece_going_on_is_applied()
    {
        var plan = GearBindingPlanner.PlanGearApply(Worn(("Legs", 1)), Worn(("Legs", 2)),
            k => k.ItemId == 2, [], absorb: false);
        Assert.Equal([new GearKey("Legs", 2)], plan.Apply);
        Assert.Empty(plan.PutBack);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-2")]
    public void Bound_piece_coming_off_is_put_back()
    {
        var plan = GearBindingPlanner.PlanGearApply(Worn(("Legs", 2)), Worn(("Legs", 0)),
            AllBound, [new GearKey("Legs", 2)], absorb: false);
        Assert.Equal([new GearKey("Legs", 2)], plan.PutBack);
        Assert.Empty(plan.Apply);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-3")]
    public void Absorb_applies_nothing_even_when_bound_pieces_went_on()
    {
        var plan = GearBindingPlanner.PlanGearApply(Worn(("Legs", 1)), Worn(("Legs", 2), ("Feet", 3)),
            AllBound, [new GearKey("Legs", 1)], absorb: true);
        Assert.True(plan.Absorb);
        Assert.True(plan.IsEmpty);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-1")]
    public void Dye_only_change_is_no_change()
    {
        var before = GearBindingPlanner.ReadWorn(State(("Legs", 2, 1)), [], [], null);
        var after  = GearBindingPlanner.ReadWorn(State(("Legs", 2, 7)), [], [], before);
        Assert.Empty(GearBindingPlanner.Diff(before, after));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-2")]
    public void Same_slot_swap_puts_back_before_applying()
    {
        var plan = GearBindingPlanner.PlanGearApply(Worn(("Legs", 1)), Worn(("Legs", 2)),
            AllBound, [new GearKey("Legs", 1)], absorb: false);
        Assert.Equal([new GearKey("Legs", 1)], plan.PutBack);
        Assert.Equal([new GearKey("Legs", 2)], plan.Apply);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-14")]
    [Trait("Plan", "EDGE-gear-auto-off-16")]
    public void Carrier_item_reads_empty_and_carrier_slot_keeps_previous()
    {
        var before = Worn(("RFinger", 50), ("Wrists", 60));
        var byItem = GearBindingPlanner.ReadWorn(State(("RFinger", 999, 0)), [], [999UL], before);
        Assert.Equal(0UL, byItem["RFinger"]);

        var bySlot = GearBindingPlanner.ReadWorn(State(("Wrists", 888, 0)), ["Wrists"], [], before);
        Assert.Equal(60UL, bySlot["Wrists"]);
        Assert.Equal(0UL, GearBindingPlanner.ReadWorn(State(("Wrists", 888, 0)), ["Wrists"], [], null)["Wrists"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-55")]
    [Trait("Plan", "AC-gear-bindings-7")]
    public void Glamourer_nothing_ids_read_as_empty()
    {
        ulong nothing = GlamourerItemIds.NothingIdHigh - 3;
        var worn = GearBindingPlanner.ReadWorn(State(("Legs", nothing, 0), ("Feet", 0, 0)), [], [], null);
        Assert.Equal(0UL, worn["Legs"]);
        Assert.Equal(0UL, worn["Feet"]);

        var plan = GearBindingPlanner.PlanGearApply(Worn(("Legs", 1)), worn, AllBound, [], absorb: false);
        Assert.Empty(plan.Apply);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-22")]
    public void Multi_slot_burst_orders_put_backs_first()
    {
        var plan = GearBindingPlanner.PlanGearApply(
            Worn(("Body", 1), ("Legs", 2), ("Feet", 3)), Worn(("Body", 11), ("Legs", 12), ("Feet", 13)),
            AllBound, [new GearKey("Body", 1), new GearKey("Legs", 2), new GearKey("Feet", 3)], absorb: false);
        Assert.Equal(3, plan.PutBack.Count);
        Assert.Equal(3, plan.Apply.Count);
        Assert.DoesNotContain(plan.Apply, plan.PutBack.Contains);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-24")]
    public void Ring_slots_are_separate_keys()
    {
        var plan = GearBindingPlanner.PlanGearApply(Worn(), Worn(("RFinger", 5)),
            k => k == new GearKey("LFinger", 5), [], absorb: false);
        Assert.Empty(plan.Apply);
        Assert.NotEqual(new GearKey("RFinger", 5), new GearKey("LFinger", 5));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-33")]
    public void Revert_is_a_plain_change()
    {
        // Glamourer's revert puts the game's own piece back: an ordinary slot change.
        var plan = GearBindingPlanner.PlanGearApply(Worn(("Legs", 2)), Worn(("Legs", 1)),
            k => k.ItemId == 1, [new GearKey("Legs", 2)], absorb: false);
        Assert.Equal([new GearKey("Legs", 2)], plan.PutBack);
        Assert.Equal([new GearKey("Legs", 1)], plan.Apply);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-63")]
    public void Key_already_active_is_not_applied_again()
    {
        var plan = GearBindingPlanner.PlanGearApply(Worn(("Legs", 0)), Worn(("Legs", 2)),
            AllBound, [new GearKey("Legs", 2)], absorb: false);
        Assert.Empty(plan.Apply);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-5")]
    [Trait("Plan", "EDGE-gear-bindings-39")]
    public void AssignSeq_gives_top_slot_latest_seq()
    {
        var seq = GearBindingPlanner.AssignSeq(
            [new("Feet", 1), new("LFinger", 2), new("Body", 3), new("Legs", 4), new("Ears", 5), new("RFinger", 6)], 10)
            .ToDictionary(x => x.Key.Slot, x => x.Seq);
        Assert.True(seq["Body"] > seq["Legs"]);
        Assert.True(seq["Legs"] > seq["Feet"]);
        Assert.True(seq["Ears"] > seq["RFinger"]);
        Assert.True(seq["RFinger"] > seq["LFinger"]);
        Assert.Equal(10, seq.Values.Min());
        Assert.Equal(15, seq.Values.Max());
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-5")]
    public void Resolve_picks_latest_explicit_claimant()
    {
        var a = App("Legs", 1, 1, ("M", ClaimKind.Explicit));
        var b = App("Feet", 2, 2, ("M", ClaimKind.Explicit));
        Assert.Same(b, GearBindingPlanner.Resolve("m", [a, b]));
        Assert.Null(GearBindingPlanner.Resolve("other", [a, b]));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-40")]
    [Trait("Plan", "AC-gear-bindings-5")]
    public void Resolve_prefers_any_explicit_over_implicit()
    {
        var older = App("Legs", 1, 1, ("M", ClaimKind.Explicit));
        var newer = App("Feet", 2, 5, ("M", ClaimKind.Implicit));
        Assert.Same(older, GearBindingPlanner.Resolve("M", [older, newer]));

        var implicitOnly = App("Body", 3, 7, ("M", ClaimKind.Implicit));
        Assert.Same(implicitOnly, GearBindingPlanner.Resolve("M", [newer, implicitOnly]));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-18")]
    [Trait("Plan", "EDGE-gear-bindings-19")]
    public void Claims_implicit_covers_unticked_minus_content_publishers()
    {
        var b = new GearBinding
        {
            SwitchOffOthers = true,
            Mods = { new ProteusModBinding { ModDirectory = "Ticked" }, new ProteusModBinding { ModDirectory = "Gone" } },
        };
        var claims = GearBindingPlanner.Claims(b, ["ticked", "Other", "Pack"], ["Pack"]);
        Assert.Equal(ClaimKind.Explicit, claims["Ticked"]);
        Assert.Equal(ClaimKind.Implicit, claims["Other"]);
        Assert.False(claims.ContainsKey("Pack"));
        Assert.False(claims.ContainsKey("Gone"));

        // A binding with no mods but "switch off the others" is valid: it only switches off.
        var zero = new GearBinding { SwitchOffOthers = true };
        Assert.All(GearBindingPlanner.Claims(zero, ["A", "B"], []).Values, k => Assert.Equal(ClaimKind.Implicit, k));

        b.SwitchOffOthers = false;
        Assert.Single(GearBindingPlanner.Claims(b, ["Ticked", "Other"], []));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-1")]
    [Trait("Plan", "EDGE-gear-bindings-11")]
    [Trait("Plan", "EDGE-gear-bindings-58")]
    [Trait("Plan", "EDGE-gear-bindings-9")]
    public void TakeValue_merges_written_selections_over_live_with_read_back_priority()
    {
        var live = S(false, 1, ("G1", ["x"]), ("G2", ["y"]));
        var captured = new ProteusModBinding { Enabled = true, Priority = 9, Options = new() { ["G1"] = ["a", "gone"] } };

        var v = GearBindingPlanner.TakeValue(captured, [("G1", ["a"])], ClaimKind.Explicit, live, 7, false);
        Assert.True(v.Enabled);
        Assert.Equal(7, v.Priority);
        Assert.False(v.Inherits);
        Assert.Equal(["a"], v.Options["G1"]);
        Assert.Equal(["y"], v.Options["G2"]);

        var off = GearBindingPlanner.TakeValue(null, [], ClaimKind.Implicit, live with { Enabled = true }, 0, false);
        Assert.False(off.Enabled);
        Assert.Equal(1, off.Priority);
        Assert.False(off.Inherits);
        Assert.Equal(["x"], off.Options["G1"]);

        var inherited = live with { Inherits = true, Enabled = true };
        var fromInherited = GearBindingPlanner.TakeValue(captured, [("G1", ["a"])], ClaimKind.Explicit, inherited, 7, false);
        Assert.False(fromInherited.Inherits);
        Assert.Equal(["y"], fromInherited.Options["G2"]);

        Assert.Equal(inherited, GearBindingPlanner.TakeValue(captured, [("G1", ["a"])], ClaimKind.Explicit, inherited, 7, true));
        var unset = GearBindingPlanner.TakeValue(null, [], ClaimKind.Implicit, ModSettingState.Unset, 0, true);
        Assert.True(unset.Inherits);
        Assert.Equal(ModSettingState.Unset, unset);

        var cased = GearBindingPlanner.TakeValue(captured, [("COLOUR", ["a"])], ClaimKind.Explicit,
            S(true, 1, ("Colour", ["b"])), 1, false);
        Assert.Single(cased.Options);
        Assert.Equal(["a"], cased.Options["COLOUR"]);
        Assert.Equal("COLOUR", cased.Options.Keys.Single());
    }

    private static LedgerEntry Entry(ModSettingState written, ClaimKind kind, params string[] writtenGroups)
        => new(ModSettingState.Unset, written, new HashSet<string>(writtenGroups, StringComparer.OrdinalIgnoreCase),
               new GearKey("Legs", 1), kind, Guid.Empty);

    [Fact]
    [Trait("Plan", "AC-gear-bindings-2")]
    [Trait("Plan", "EDGE-gear-bindings-3")]
    [Trait("Plan", "EDGE-gear-bindings-12")]
    public void PlanRelease_steps()
    {
        var w = S(true, 5, ("G1", ["a"]));
        var e = Entry(w, ClaimKind.Explicit, "G1");
        var succ = App("Feet", 2, 3, ("M", ClaimKind.Explicit));
        succ.Binding.Mods.Add(new ProteusModBinding { ModDirectory = "m", Enabled = true });
        var offs = App("Feet", 2, 3, ("M", ClaimKind.Implicit));
        static ReleaseKind Kind(LedgerEntry e, ModSettingState? live, GearApplication? succ, bool left = true)
            => GearBindingPlanner.PlanRelease("M", e, live, Guid.Empty, succ, left).Kind;

        // Unchanged since the write.
        Assert.Equal(ReleaseKind.WriteOriginal, Kind(e, w, null));
        var hand = GearBindingPlanner.PlanRelease("M", e, w, Guid.Empty, succ, true);
        Assert.Equal(ReleaseKind.HandTo, hand.Kind);
        Assert.Same(succ, hand.Successor);
        var unknown = e with { Original = w, TurnsOff = true };
        Assert.Equal(ReleaseKind.TurnOff, Kind(unknown, w, null));
        Assert.Equal(ReleaseKind.LeaveOn, Kind(unknown, w, null, left: false));   // unticked while worn
        Assert.Equal(ReleaseKind.HandTo, Kind(unknown, w, succ));
        var off = w with { Enabled = false };
        Assert.Equal(ReleaseKind.TurnOff, Kind(unknown with { Kind = ClaimKind.Implicit, Written = off }, off, null, left: false));

        // Changed by the player.
        var changed = w with { Priority = 6 };
        foreach (var brought in new[] { e, unknown })
        {
            Assert.Equal(ReleaseKind.TurnOff, Kind(brought, changed, null));
            Assert.Equal(ReleaseKind.LeaveChanged, Kind(brought, changed, null, left: false));
            Assert.Equal(ReleaseKind.KeepForSuccessor, Kind(brought, changed, succ));
            Assert.Equal(ReleaseKind.KeepForSuccessor, Kind(brought, changed, succ, left: false));
            Assert.Equal(ReleaseKind.TurnOff, Kind(brought, changed, offs));   // never written over
            Assert.Equal(ReleaseKind.LeaveChanged, Kind(brought, changed, offs, left: false));
            Assert.Equal(ReleaseKind.LeaveChanged, Kind(brought, changed with { Enabled = false }, succ));
        }
        // Never written, and not as the binding holds it: the player's own.
        var handSet = unknown with { HandSet = true };
        Assert.Equal(ReleaseKind.KeepForSuccessor, Kind(handSet, w, succ));
        Assert.Equal(ReleaseKind.TurnOff, Kind(handSet, w, offs));
        Assert.Equal(ReleaseKind.TurnOff, Kind(handSet, w, null));
        Assert.Equal(ReleaseKind.LeaveOn, Kind(handSet, w, null, left: false));
        Assert.Equal(ReleaseKind.HandTo, Kind(handSet, w, offs, left: false));
        Assert.Equal(ReleaseKind.LeaveChanged, Kind(e with { Original = w }, changed, succ));   // on before
        Assert.Equal(ReleaseKind.LeaveChanged, Kind(e with { Kind = ClaimKind.Implicit }, changed, succ));
        Assert.Equal(ReleaseKind.LeaveChanged, Kind(e with { Written = off }, changed, succ));

        Assert.Equal(ReleaseKind.LeaveChanged, Kind(e, null, succ));
        Assert.Equal(ReleaseKind.SkipCollection, GearBindingPlanner.PlanRelease("M", e, w, Guid.NewGuid(), succ, true).Kind);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-70")]
    [Trait("Plan", "EDGE-gear-bindings-9")]
    public void SameState_compares_enabled_priority_and_the_entry_groups()
    {
        var w = S(false, 2, ("G1", ["a"]), ("G2", ["b", "c"]));
        var imp = Entry(w, ClaimKind.Implicit);
        Assert.True(GearBindingPlanner.SameState(imp, S(false, 2, ("G1", ["a"]), ("G2", ["c", "b"]))));
        Assert.False(GearBindingPlanner.SameState(imp, w with { Priority = 3 }));
        Assert.False(GearBindingPlanner.SameState(imp, S(false, 2, ("G1", ["a"]), ("G2", ["b"]))));
        Assert.False(GearBindingPlanner.SameState(imp, S(false, 2, ("G1", ["a"]))));
        Assert.True(GearBindingPlanner.SameState(imp, S(false, 2, ("G1", ["a"]), ("G2", ["b", "c"]), ("New", ["z"]))));

        var exp = Entry(w, ClaimKind.Explicit, "G1", "G9");
        Assert.True(GearBindingPlanner.SameState(exp, S(false, 2, ("G1", ["a"]), ("G2", ["other"]))));
        Assert.True(GearBindingPlanner.SameState(exp, S(false, 2, ("G1", ["a"]))));
        Assert.False(GearBindingPlanner.SameState(exp, S(false, 2, ("G2", ["b", "c"]))));

        var cased = Entry(S(true, 1, ("Colour", ["Red"])), ClaimKind.Explicit, "Colour");
        Assert.True(GearBindingPlanner.SameState(cased, S(true, 1, ("COLOUR", ["Red"]))));
        Assert.False(GearBindingPlanner.SameState(cased, S(true, 1, ("Colour", ["red"]))));

        Assert.False(GearBindingPlanner.SameState(Entry(w, ClaimKind.Implicit), w with { Inherits = true }));
        Assert.True(GearBindingPlanner.SameState(Entry(ModSettingState.Unset, ClaimKind.Implicit), ModSettingState.Unset));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-9")]
    public void GroupSpelling_prefers_catalogue_then_live_then_as_given()
    {
        var cat = new Dictionary<string, HashSet<string>> { ["Colour"] = [] };
        Assert.Equal("Colour", GearBindingPlanner.GroupSpelling("colour", cat, G(("COLOUR", []))));
        Assert.Equal("COLOUR", GearBindingPlanner.GroupSpelling("colour", null, G(("COLOUR", []))));
        Assert.Equal("colour", GearBindingPlanner.GroupSpelling("colour", null, G()));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-54")]
    [Trait("Plan", "AC-gear-bindings-5")]
    public void BagOwner_rules()
    {
        var a = App("Legs", 1, 1, ("M", ClaimKind.Explicit));
        var b = App("Feet", 2, 2, ("M", ClaimKind.Explicit));
        var c = App("Body", 3, 3, ("M", ClaimKind.Implicit));

        var expEntry = new LedgerEntry(ModSettingState.Unset, ModSettingState.Unset, new HashSet<string>(), a.Key, ClaimKind.Explicit, Guid.Empty);
        Assert.Equal(a.Key, GearBindingPlanner.BagOwner("M", expEntry, [a, b, c]));
        Assert.Null(GearBindingPlanner.BagOwner("M", expEntry with { Owner = c.Key, Kind = ClaimKind.Implicit }, [a, b, c]));
        Assert.Equal(b.Key, GearBindingPlanner.BagOwner("M", null, [a, b, c]));
        Assert.Null(GearBindingPlanner.BagOwner("M", null, [c]));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-67")]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void Gate_checks_off_before_not_worn()
    {
        Assert.Equal(RowGate.Off, GearBindingPlanner.Gate(false, true));
        Assert.Equal(RowGate.Off, GearBindingPlanner.Gate(false, false));
        Assert.Equal(RowGate.NotWorn, GearBindingPlanner.Gate(true, false));
        Assert.Equal(RowGate.Allowed, GearBindingPlanner.Gate(true, true));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-35")]
    public void SettleDue_defers_inside_automation_window()
    {
        const long now = 1_000_000_000;
        var d = GearBindingPlanner.SettleDue(now, now - 1, 500, 0, 2000);
        Assert.False(d.Run);
        Assert.Equal(now + 1500, d.NewDueAt);

        var notDue = GearBindingPlanner.SettleDue(now, now + 10, long.MaxValue, 0, 2000);
        Assert.False(notDue.Run);
        Assert.Equal(now + 10, notDue.NewDueAt);

        Assert.True(GearBindingPlanner.SettleDue(now, now, long.MaxValue, 0, 2000).Run);
        Assert.True(GearBindingPlanner.SettleDue(now, now, 2000, 0, 2000).Run);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-56")]
    public void SettleDue_first_deferral_starts_hold_at_now()
    {
        const long now = 1_000_000_000;
        var d = GearBindingPlanner.SettleDue(now, now, 100, 0, 2000);
        Assert.False(d.Run);
        Assert.False(d.Capped);
        Assert.Equal(now, d.HeldSince);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-56")]
    public void SettleDue_caps_the_hold_at_5s()
    {
        const long now = 1_000_000_000;
        var held = GearBindingPlanner.SettleDue(now + 4999, now + 4999, 100, now, 2000);
        Assert.False(held.Run);
        Assert.Equal(now, held.HeldSince);

        var capped = GearBindingPlanner.SettleDue(now + 5000, now + 5000, 100, now, 2000);
        Assert.True(capped.Run);
        Assert.True(capped.Capped);
        Assert.Equal(0, capped.HeldSince);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-7")]
    public void DrawsOnPiece_matches_equipment_and_accessory_sets()
    {
        string[] paths = ["chara/equipment/e6255/material/v0001/mt_c0201e6255_bot_a.mtrl", "chara\\accessory\\a0042\\material\\x.mtrl"];
        Assert.True(GearBindingPlanner.DrawsOnPiece(paths, "Legs", 6255));
        Assert.False(GearBindingPlanner.DrawsOnPiece(paths, "Legs", 6256));
        Assert.True(GearBindingPlanner.DrawsOnPiece(paths, "Wrists", 42));
        Assert.False(GearBindingPlanner.DrawsOnPiece(paths, "Body", 42));
        Assert.False(GearBindingPlanner.DrawsOnPiece(paths, "Legs", null));
    }
}
