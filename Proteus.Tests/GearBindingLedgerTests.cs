using System;
using System.Collections.Generic;
using System.Linq;
using Penumbra.Api.Enums;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.GearRig;

namespace Proteus.Tests;

/// <summary>The D29 walk-throughs: the engine over a fake Penumbra, invariant (L) checked after every step.</summary>
public class GearBindingLedgerTests
{
    // O: off p1 G1=a G2=x. Shorts A: on p5 G1=b. Boots B: on p7 G1=c. Gloves C: on p9 G2=y.
    private static GearRig ThreePieces()
    {
        var r = new GearRig().WithM();
        r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
        r.Bind(Boots,  Mod("M", true, 7, ("G1", ["c"])));
        r.Bind(Gloves, Mod("M", true, 9, ("G2", ["y"])));
        return r;
    }

    private static readonly Dictionary<GearKey, int> Prio = new() { [Shorts] = 5, [Boots] = 7, [Gloves] = 9 };

    private static void AssertAt(GearRig r, GearKey? piece)
    {
        var m = r.M();
        if (piece is { } p)
        {
            Assert.True(m.Enabled);
            Assert.Equal(Prio[p], m.Priority);
            if (p == Shorts) Assert.Equal(["b"], Opt(m, "G1"));
            if (p == Boots)  Assert.Equal(["c"], Opt(m, "G1"));
            if (p == Gloves) Assert.Equal(["y"], Opt(m, "G2"));
        }
        else
        {
            Assert.False(m.Enabled);
            Assert.Equal(1, m.Priority);
            Assert.Equal(["a"], Opt(m, "G1"));
            Assert.Equal(["x"], Opt(m, "G2"));
            Assert.False(m.Inherits);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-4")]
    [Trait("Plan", "AC-gear-bindings-2")]
    [Trait("Plan", "AC-gear-bindings-5")]
    public void Two_pieces_both_orders_show_remaining_then_original()
    {
        foreach (var bootsFirst in new[] { true, false })
        {
            var r = ThreePieces();
            r.On(Shorts);
            AssertAt(r, Shorts);
            r.On(Boots);
            AssertAt(r, Boots);
            Assert.Equal(Boots, r.Engine.Ledger["M"].Owner);

            if (bootsFirst)
            {
                r.Off(Boots);
                AssertAt(r, Shorts);
                r.Off(Shorts);
            }
            else
            {
                r.Off(Shorts);
                AssertAt(r, Boots);
                r.Off(Boots);
            }
            AssertAt(r, null);
            Assert.Empty(r.Engine.Ledger);
            Assert.DoesNotContain(r.AllSteps, s => s.Step == "left-changed");
        }
    }

    private static IEnumerable<GearKey[]> Orders()
    {
        GearKey[] all = [Shorts, Boots, Gloves];
        foreach (var a in all)
            foreach (var b in all.Where(x => x != a))
                yield return [a, b, all.Single(x => x != a && x != b)];
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-59")]
    [Trait("Plan", "AC-gear-bindings-5")]
    public void Three_pieces_all_six_orders()
    {
        foreach (var order in Orders())
        {
            var r = ThreePieces();
            r.On(Shorts); r.On(Boots); r.On(Gloves);
            var worn = new List<GearKey> { Shorts, Boots, Gloves };   // apply order = seq order
            foreach (var k in order)
            {
                r.Off(k);
                worn.Remove(k);
                AssertAt(r, worn.Count > 0 ? worn[^1] : null);
            }
            Assert.Empty(r.Engine.Ledger);
            Assert.DoesNotContain(r.AllSteps, s => s.Step == "left-changed");
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-39")]
    [Trait("Plan", "AC-gear-bindings-5")]
    public void Same_batch_loser_takes_over_when_winner_leaves_first()
    {
        foreach (var winnerFirst in new[] { true, false })
        {
            var r = ThreePieces();
            r.On(Shorts, Boots);   // Legs over Feet: the shorts win
            AssertAt(r, Shorts);
            Assert.Contains(r.Engine.LastDecision!.Losers, l => l.Mod == "M" && l.Slot == Boots);
            Assert.DoesNotContain(r.Port.Writes, w => w.StartsWith("M priority=7"));

            if (winnerFirst)
            {
                r.Off(Shorts);
                AssertAt(r, Boots);
                r.Off(Boots);
            }
            else
            {
                r.Off(Boots);
                AssertAt(r, Shorts);
                r.Off(Shorts);
            }
            AssertAt(r, null);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-53")]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void ApplyNow_on_owner_both_orders()
    {
        foreach (var bootsFirst in new[] { true, false })
        {
            var r = ThreePieces();
            r.On(Shorts); r.On(Boots);
            r.Apply(Boots);
            AssertAt(r, Boots);
            Assert.Equal(Boots, r.Engine.Ledger["M"].Owner);
            r.Off(bootsFirst ? Boots : Shorts);
            AssertAt(r, bootsFirst ? Shorts : Boots);
            r.Off(bootsFirst ? Shorts : Boots);
            AssertAt(r, null);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-53")]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void ApplyNow_on_non_owner_both_orders()
    {
        foreach (var shortsFirst in new[] { true, false })
        {
            var r = ThreePieces();
            r.On(Shorts); r.On(Boots);
            r.Apply(Shorts);
            AssertAt(r, Shorts);
            Assert.Equal(Shorts, r.Engine.Ledger["M"].Owner);
            if (shortsFirst)
            {
                r.Off(Shorts);
                AssertAt(r, Boots);
                r.Off(Boots);
            }
            else
            {
                r.Off(Boots);
                AssertAt(r, Shorts);
                r.Off(Shorts);
            }
            AssertAt(r, null);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-53")]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void ApplyNow_on_same_batch_loser_both_orders()
    {
        foreach (var loserFirst in new[] { true, false })
        {
            var r = ThreePieces();
            r.On(Shorts, Boots);   // shorts win
            r.Apply(Boots);
            AssertAt(r, Boots);
            if (loserFirst)
            {
                r.Off(Boots);
                AssertAt(r, Shorts);
                r.Off(Shorts);
            }
            else
            {
                r.Off(Shorts);
                AssertAt(r, Boots);
                r.Off(Boots);
            }
            AssertAt(r, null);
        }

        var without = ThreePieces();
        without.On(Shorts, Boots);
        without.Off(Shorts);
        AssertAt(without, Boots);
        without.Off(Boots);
        AssertAt(without, null);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-20")]
    public void Replace_untick_owned_writes_original()
    {
        var r = ThreePieces();
        r.On(Shorts);
        r.Remember(() => r.Engine.Recapture(Shorts, new GearBinding { Slot = "Legs", ItemId = 100 }));
        AssertAt(r, null);
        Assert.Empty(r.Engine.Ledger);
        r.Off(Shorts);
        AssertAt(r, null);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-20")]
    public void Replace_untick_owned_hands_to_other_claimant()
    {
        var r = ThreePieces();
        r.On(Boots); r.On(Shorts);   // shorts own M
        r.Remember(() => r.Engine.Recapture(Shorts, new GearBinding { Slot = "Legs", ItemId = 100 }));
        AssertAt(r, Boots);
        Assert.Equal(Boots, r.Engine.Ledger["M"].Owner);
        r.Off(Boots);
        AssertAt(r, null);
        r.Off(Shorts);
        AssertAt(r, null);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-20")]
    public void Replace_untick_then_retick_ends_at_original()
    {
        var r = ThreePieces();
        r.On(Shorts);
        r.Remember(() => r.Engine.Recapture(Shorts, new GearBinding { Slot = "Legs", ItemId = 100 }));
        AssertAt(r, null);
        r.Remember(() => r.Engine.Recapture(Shorts, new GearBinding { Slot = "Legs", ItemId = 100, Mods = { Mod("M", true, 5, ("G1", ["b"])) } }));
        Assert.Empty(r.Engine.Ledger);
        AssertAt(r, null);
        r.Off(Shorts);
        AssertAt(r, null);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-20")]
    public void Replace_ticking_implicitly_owned_mod_makes_it_explicit_then_original()
    {
        var r = new GearRig().WithM();
        r.Port.Set("M", true, 1, ("G1", ["a"]), ("G2", ["x"]));
        r.Bind(Shorts, switchOffOthers: true);
        r.On(Shorts);
        Assert.False(r.M().Enabled);
        Assert.Equal(ClaimKind.Implicit, r.Engine.Ledger["M"].Kind);

        // The replace captures M as it is now (off).
        r.Remember(() => r.Engine.Recapture(Shorts, new GearBinding { Slot = "Legs", ItemId = 100, SwitchOffOthers = true,
            Mods = { Mod("M", false, 1, ("G1", ["a"])) } }));
        var e = r.Engine.Ledger["M"];
        Assert.Equal(ClaimKind.Explicit, e.Kind);
        Assert.Contains("G1", e.WrittenGroups);
        r.Off(Shorts);
        Assert.True(r.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-20")]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void Update_on_owner_adopts_live_then_unequip_writes_original()
    {
        var r = ThreePieces();
        r.On(Shorts);
        r.PlayerSets("M", s => s.Options["G1"] = ["c"]);   // a tweak the Update then saves
        r.Engine.Recapture(Shorts, new GearBinding { Slot = "Legs", ItemId = 100, Mods = { Mod("M", true, 5, ("G1", ["c"]), ("Gone", ["z"])) } });
        var e = r.Engine.Ledger["M"];
        Assert.Equal(["c"], Opt(e.Written, "G1"));
        Assert.Equal(new HashSet<string> { "G1" }, e.WrittenGroups.ToHashSet());
        r.Off(Shorts);
        AssertAt(r, null);
        Assert.Contains(r.Engine.LastDecision!.Steps, s => s.Step == "wrote-original");
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-60")]
    [Trait("Plan", "EDGE-gear-bindings-3")]
    [Trait("Plan", "AC-gear-bindings-5")]
    [Trait("Plan", "AC-gear-auto-off-5")]
    public void Player_change_with_three_worn_is_kept_until_the_last_leaves_every_order()
    {
        foreach (var order in Orders())
        {
            var r = ThreePieces();
            r.On(Shorts); r.On(Boots); r.On(Gloves);
            r.PlayerSets("M", s => s.Priority = 42);
            foreach (var k in order) r.Off(k);
            Assert.Single(r.AllSteps, s => s.Step == "switched-off");
            Assert.False(r.M().Enabled);
            Assert.Equal(42, r.M().Priority);
            Assert.Empty(r.Engine.Ledger);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-40")]
    public void Implicit_off_under_later_explicit_and_ApplyNow_on_implicit()
    {
        foreach (var shortsFirst in new[] { true, false })
        {
            var r = new GearRig().WithM();
            r.Port.Set("M", true, 1, ("G1", ["a"]), ("G2", ["x"]));
            r.Bind(Shorts, switchOffOthers: true);
            r.Bind(Boots, Mod("M", true, 7, ("G1", ["c"])));
            r.On(Shorts);
            Assert.False(r.M().Enabled);
            r.On(Boots);
            Assert.Equal(7, r.M().Priority);
            Assert.True(r.M().Enabled);

            r.Apply(Shorts);
            Assert.Equal(Boots, r.Engine.Ledger["M"].Owner);
            Assert.True(r.M().Enabled);

            if (shortsFirst)
            {
                r.Off(Shorts);
                Assert.True(r.M().Enabled);
                r.Off(Boots);
            }
            else
            {
                r.Off(Boots);
                Assert.False(r.M().Enabled);
                r.Off(Shorts);
            }
            Assert.True(r.M().Enabled);
            Assert.Equal(1, r.M().Priority);
            Assert.Equal(["a"], Opt(r.M(), "G1"));
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-70")]
    [Trait("Plan", "AC-gear-bindings-2")]
    public void Player_priority_change_on_implicit_off_is_left_changed()
    {
        var r = new GearRig().WithM();
        r.Port.Set("M", true, 1, ("G1", ["a"]), ("G2", ["x"]));
        r.Bind(Shorts, switchOffOthers: true);
        r.On(Shorts);
        r.PlayerSets("M", s => s.Priority = 30);
        r.Off(Shorts);
        Assert.Single(r.AllSteps, s => s.Step == "left-changed");
        Assert.Equal(30, r.M().Priority);
        Assert.False(r.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-70")]
    public void Implicit_off_mod_gaining_a_group_while_worn_is_put_back()
    {
        var r = new GearRig().WithM();
        r.Port.Set("M", true, 1, ("G1", ["a"]), ("G2", ["x"]));
        r.Bind(Shorts, switchOffOthers: true);
        r.On(Shorts);
        r.Port.AddGroup("M", "G3", ["p", "q"], ["p"]);
        r.Off(Shorts);
        Assert.Contains(r.AllSteps, s => s.Step == "wrote-original");
        Assert.DoesNotContain(r.AllSteps, s => s.Step == "left-changed");
        Assert.True(r.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-9")]
    [Trait("Plan", "AC-gear-bindings-2")]
    public void Binding_group_the_mod_no_longer_has_is_put_back_without_left_changed()
    {
        var r = new GearRig();
        r.Port.Mod("M", ("G1", ["a", "b"], ["a"]), ("G2", ["x", "y"], ["x"]));
        r.Port.Set("M", false, 1, ("G1", ["a"]), ("G2", ["x"]));
        r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"]), ("G9", ["z"])));
        r.On(Shorts);
        Assert.Equal(new HashSet<string> { "G1" }, r.Engine.Ledger["M"].WrittenGroups.ToHashSet());
        r.Off(Shorts);
        Assert.Contains(r.AllSteps, s => s.Step == "wrote-original");
        Assert.False(r.M().Enabled);
        Assert.Equal(["a"], Opt(r.M(), "G1"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-9")]
    [Trait("Plan", "AC-gear-bindings-2")]
    public void Binding_option_the_mod_no_longer_has_is_put_back_without_left_changed()
    {
        var r = new GearRig();
        r.Port.Mod("M", ("G1", ["a", "b"], ["b"]));
        r.Port.Set("M", false, 1, ("G1", ["b"]));
        r.Bind(Shorts, Mod("M", true, 5, ("G1", ["a", "gone"])));
        r.On(Shorts);
        Assert.Contains("M G1=[a] → Success", r.Port.Writes);
        var e = r.Engine.Ledger["M"];
        Assert.Equal(new HashSet<string> { "G1" }, e.WrittenGroups.ToHashSet());
        Assert.Equal(["a"], Opt(e.Written, "G1"));
        r.Off(Shorts);
        Assert.Contains(r.AllSteps, s => s.Step == "wrote-original");
        Assert.Equal(["b"], Opt(r.M(), "G1"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-9")]
    [Trait("Plan", "AC-gear-bindings-2")]
    public void Binding_group_renamed_only_in_case_is_put_back_without_left_changed()
    {
        var r = new GearRig();
        r.Port.Mod("M", ("Colour", ["Red", "Blue"], ["Red"]));
        r.Port.Set("M", false, 1, ("Colour", ["Red"]));
        r.Bind(Shorts, Mod("M", true, 5, ("colour", ["Blue"])));
        r.On(Shorts);
        Assert.Contains("M Colour=[Blue] → Success", r.Port.Writes);
        var e = r.Engine.Ledger["M"];
        Assert.Equal("Colour", e.WrittenGroups.Single());
        Assert.Contains("Colour", e.Written.Options.Keys);

        r.Port.RenameGroup("M", "Colour", "COLOUR");
        r.Off(Shorts);
        Assert.Contains(r.AllSteps, s => s.Step == "wrote-original");
        Assert.Contains("M COLOUR=[Red] → Success", r.Port.Writes);
        Assert.Equal(["Red"], r.Port.Own["M"].Options["COLOUR"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-58")]
    [Trait("Plan", "EDGE-gear-bindings-11")]
    [Trait("Plan", "AC-gear-bindings-2")]
    public void Switch_off_on_unconfigured_mod_stays_inherits_and_puts_back_cleanly()
    {
        // N is absent: the switch-off answers NothingChanged and N keeps no setting of its own.
        var r = new GearRig();
        r.Port.Mod("N", ("G1", ["a", "b"], ["a"]));
        r.Bind(Shorts, switchOffOthers: true);
        r.On(Shorts);
        Assert.False(r.Port.Own.ContainsKey("N"));
        var e = r.Engine.Ledger["N"];
        Assert.Equal(ModSettingState.Unset, e.Original);
        Assert.Equal(ModSettingState.Unset, e.Written);
        Assert.Equal(ClaimKind.Implicit, e.Kind);
        r.Off(Shorts);
        Assert.Contains(r.AllSteps, s => s.Step == "wrote-original");
        Assert.False(r.Port.Own.ContainsKey("N"));

        // N inherits "on" from a parent: the switch-off gives it a setting of its own, put back by SetInherited.
        var p = new GearRig();
        p.Port.Mod("N", ("G1", ["a", "b"], ["a"]));
        p.Port.Parent["N"] = new FakeGearPort.Setting { Enabled = true, Options = { ["G1"] = ["a"] } };
        p.Bind(Shorts, switchOffOthers: true);
        p.On(Shorts);
        Assert.False(p.M("N").Inherits);
        Assert.False(p.M("N").Enabled);
        p.Off(Shorts);
        Assert.True(p.M("N").Inherits);
        Assert.Contains("N inherit → Success", p.Port.Writes);

        // An explicit capture at the defaults on an unconfigured mod: every write NothingChanged, Written is Unset.
        var d = new GearRig();
        d.Port.Mod("N", ("G1", ["a", "b"], ["a"]));
        d.Bind(Shorts, Mod("N", false, 0, ("G1", ["a"])));
        d.On(Shorts);
        Assert.False(d.Port.Own.ContainsKey("N"));
        Assert.Equal(ModSettingState.Unset, d.Engine.Ledger["N"].Written);
        d.Off(Shorts);
        Assert.Contains(d.AllSteps, s => s.Step == "wrote-original");

        // The known limit: N follows a parent that changes it while worn → one LeaveChanged, no write, N still inherits.
        var k = new GearRig();
        k.Port.Mod("N", ("G1", ["a", "b"], ["a"]));
        k.Port.Parent["N"] = new FakeGearPort.Setting { Enabled = false, Options = { ["G1"] = ["a"] } };
        k.Bind(Shorts, switchOffOthers: true);
        k.On(Shorts);
        Assert.True(k.M("N").Inherits);
        k.Port.Parent["N"].Enabled = true;
        int writes = k.Port.Writes.Count;
        k.Engine.ApplyPlan(new GearPlan([Shorts], [], false));
        Assert.Single(k.Engine.LastDecision!.Steps, s => s.Step == "left-changed");
        Assert.Equal(writes, k.Port.Writes.Count);
        Assert.True(k.M("N").Inherits);
        Assert.True(k.M("N").Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-61")]
    public void Later_piece_over_player_change_keeps_original()
    {
        var r = ThreePieces();
        r.On(Shorts);
        r.Port.Own["M"].Priority = 33;   // the player, before the boots go on
        r.Engine.ApplyPlan(new GearPlan([], [Boots], false));
        Assert.Equal(1, r.Engine.Ledger["M"].Original.Priority);
        Assert.Equal(7, r.M().Priority);
        r.Engine.ApplyPlan(new GearPlan([Boots], [], false));
        r.Engine.ApplyPlan(new GearPlan([Shorts], [], false));
        AssertAt(r, null);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-62")]
    public void Refused_take_leaves_ledger_unchanged()
    {
        foreach (var how in new[] { "observer", "port", "partial" })
        {
            foreach (var hadEntry in new[] { false, true })
            {
                var r = ThreePieces();
                r.Port.FakeObserver = new FakeGearObserver { Recording = true };
                if (hadEntry) r.On(Shorts);
                var before = r.Engine.Ledger.ToDictionary(kv => kv.Key, kv => kv.Value);
                var valueBefore = r.M();

                if (how == "observer") r.Port.FakeObserver.Refuse["M"] = "record-failed";
                if (how == "port")     r.Port.FailOnce[("enabled", "M")] = PenumbraApiEc.UnknownError;
                if (how == "partial")  r.Port.FailOnce[("options", "M")] = PenumbraApiEc.UnknownError;
                r.Engine.ApplyPlan(new GearPlan([], [Boots], false));

                Assert.Equal(before.Count, r.Engine.Ledger.Count);
                if (hadEntry) Assert.Equal(before["M"], r.Engine.Ledger["M"]);
                Assert.Contains(r.Engine.LastDecision!.Steps, s => s.Step == "write-failed");
                if (how != "partial") Assert.True(GearRig.WrittenMatches(valueBefore, r.M()));
            }
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-62")]
    public void HandTo_refused_keeps_entry_for_successor_and_partial_drops_it()
    {
        foreach (var how in new[] { "observer", "port" })
        {
            var r = ThreePieces();
            r.Port.FakeObserver = new FakeGearObserver { Recording = false };
            r.On(Shorts); r.On(Boots);
            var e = r.Engine.Ledger["M"];
            r.Port.FakeObserver.Recording = how == "observer";
            if (how == "observer") r.Port.FakeObserver.Refuse["M"] = "record-failed";
            else r.Port.FailOnce[("enabled", "M")] = PenumbraApiEc.UnknownError;
            r.Engine.ApplyPlan(new GearPlan([Boots], [], false));
            r.Port.FakeObserver.Recording = false;

            var kept = r.Engine.Ledger["M"];
            Assert.Equal(Shorts, kept.Owner);
            Assert.Equal(ClaimKind.Explicit, kept.Kind);
            Assert.Equal(e.Original, kept.Original);
            Assert.Equal(e.Written, kept.Written);
            Assert.Equal(e.WrittenGroups, kept.WrittenGroups);
            Assert.Equal(7, r.M().Priority);
            Assert.Contains(r.Engine.LastDecision!.Steps, s => s.Step == "hand-over-refused");
            Assert.False(r.Engine.ActiveFor(Shorts)!.OverridesOnly);
            Assert.True(r.Bag.Governs("M"));
            Assert.Equal(Shorts, r.Engine.BagOwnerOf("M"));
            r.AssertLedger();
            r.Off(Shorts);
            AssertAt(r, null);
        }

        // Refused to an implicit successor: M has no bag owner, stays on with the boots' options, then goes back.
        {
            var r = new GearRig().WithM();
            r.Bind(Shorts, switchOffOthers: true);
            r.Bind(Boots, Mod("M", true, 7, ("G1", ["c"])));
            r.Port.FakeObserver = new FakeGearObserver();
            r.On(Shorts); r.On(Boots);
            r.Port.FailOnce[("enabled", "M")] = PenumbraApiEc.UnknownError;
            r.Engine.ApplyPlan(new GearPlan([Boots], [], false));
            Assert.Equal(ClaimKind.Implicit, r.Engine.Ledger["M"].Kind);
            Assert.False(r.Bag.Governs("M"));
            Assert.True(r.M().Enabled);
            Assert.Equal(["c"], Opt(r.M(), "G1"));
            r.Off(Shorts);
            Assert.Contains(r.Engine.LastDecision!.Steps, s => s.Step == "wrote-original");
            AssertAt(r, null);
        }

        // Refused from an implicit owner to an explicit successor added by replace: the player's option change is seen.
        {
            var r = new GearRig().WithM();
            r.Port.Set("M", true, 1, ("G1", ["a"]), ("G2", ["x"]));
            r.Bind(Shorts, switchOffOthers: true);
            r.Bind(Boots, Mod("Other", true, 1));
            r.Port.Mod("Other");
            r.On(Boots);
            r.On(Shorts);
            Assert.Equal(ClaimKind.Implicit, r.Engine.Ledger["M"].Kind);
            r.Engine.Recapture(Boots, new GearBinding { Slot = "Feet", ItemId = 200, Mods = { Mod("M", true, 7, ("G1", ["c"])) } });
            Assert.Equal(Shorts, r.Engine.Ledger["M"].Owner);

            r.Port.FailOnce[("enabled", "M")] = PenumbraApiEc.UnknownError;
            r.Engine.ApplyPlan(new GearPlan([Shorts], [], false));
            var e = r.Engine.Ledger["M"];
            Assert.Equal(ClaimKind.Explicit, e.Kind);
            Assert.Equal(e.Written.Options.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), e.WrittenGroups.ToHashSet(StringComparer.OrdinalIgnoreCase));

            r.Port.Own["M"].Options["G2"] = ["y"];
            int writes = r.Port.Writes.Count;
            r.Engine.ApplyPlan(new GearPlan([Boots], [], false));
            Assert.Single(r.Engine.LastDecision!.Steps, s => s.Step == "left-changed");
            Assert.Equal(writes, r.Port.Writes.Count);
            Assert.Equal(["y"], Opt(r.M(), "G2"));
        }

        // Partial on a hand-over: dropped.
        {
            var r = ThreePieces();
            r.On(Shorts); r.On(Boots);
            r.Port.FailOnce[("options", "M")] = PenumbraApiEc.UnknownError;
            r.Engine.ApplyPlan(new GearPlan([Boots], [], false));
            Assert.Empty(r.Engine.Ledger);
            Assert.Contains(r.Engine.LastDecision!.Steps, s => s.Step == "write-failed");
        }

        // A failed WriteOriginal: dropped.
        {
            var r = ThreePieces();
            r.On(Shorts);
            r.Port.FailOnce[("enabled", "M")] = PenumbraApiEc.UnknownError;
            r.Engine.ApplyPlan(new GearPlan([Shorts], [], false));
            Assert.Empty(r.Engine.Ledger);
            Assert.Contains(r.Engine.LastDecision!.Steps, s => s.Step == "write-failed");
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-62")]
    public void Partial_write_marks_live_cache_stale_and_rereads()
    {
        // One batch: the boots leave and their hand-over to the shorts writes only part (M goes stale, the entry is
        // dropped), then the gloves go on and take M: the take re-reads M once.
        var r = ThreePieces();
        r.On(Shorts); r.On(Boots);
        r.Port.FailOnce[("options", "M")] = PenumbraApiEc.UnknownError;
        int reads = r.Port.SettingReads;
        r.Engine.ApplyPlan(new GearPlan([Boots], [Gloves], false));
        Assert.Equal(reads + 1, r.Port.SettingReads);
        Assert.Contains(r.Engine.LastDecision!.Steps, s => s.Step == "write-failed" && s.Slot == Shorts);
        Assert.Equal(Gloves, r.Engine.Ledger["M"].Owner);
        Assert.True(GearRig.WrittenMatches(r.Engine.Ledger["M"].Written, r.M()));

        // The same, with the re-read failing: the take counts as a failed write and leaves no entry.
        var q = ThreePieces();
        q.On(Shorts); q.On(Boots);
        q.Port.FailOnce[("options", "M")] = PenumbraApiEc.UnknownError;
        q.Port.SingleReadFails = true;
        q.Engine.ApplyPlan(new GearPlan([Boots], [Gloves], false));
        Assert.Equal(2, q.Engine.LastDecision!.Steps.Count(s => s.Step == "write-failed"));
        Assert.Empty(q.Engine.Ledger);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-69")]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void HandTo_overrides_only_successor_becomes_full()
    {
        foreach (var refused in new[] { false, true })
        {
            var r = ThreePieces();
            r.Engine.Republish([Shorts]);
            Assert.True(r.Engine.ActiveFor(Shorts)!.OverridesOnly);
            r.On(Boots);
            if (refused) r.Port.FailOnce[("enabled", "M")] = PenumbraApiEc.UnknownError;
            r.Engine.ApplyPlan(new GearPlan([Boots], [], false));
            Assert.False(r.Engine.ActiveFor(Shorts)!.OverridesOnly);
            Assert.Equal(Shorts, r.Engine.Ledger["M"].Owner);
            if (!refused) AssertAt(r, Shorts);
            r.Engine.ApplyPlan(new GearPlan([Shorts], [], false));
            AssertAt(r, null);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-21")]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void Unbind_drops_entries_without_writes()
    {
        var r = ThreePieces();
        r.On(Shorts);
        int writes = r.Port.Writes.Count;
        r.Engine.Unbind(Shorts);
        Assert.Empty(r.Engine.Ledger);
        Assert.Empty(r.Engine.Active);
        Assert.False(r.Bag.Governs("M"));
        Assert.Equal(writes, r.Port.Writes.Count);
        Assert.Null(r.Store.Find(Shorts));
        AssertAt(r, Shorts);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-12")]
    public void Collection_change_skips_release_and_take_starts_fresh()
    {
        var r = ThreePieces();
        r.On(Shorts);
        r.Port.Coll = Guid.NewGuid();
        int writes = r.Port.Writes.Count;
        r.Engine.ApplyPlan(new GearPlan([Shorts], [], false));
        Assert.Equal(writes, r.Port.Writes.Count);
        Assert.Contains(r.Engine.LastDecision!.Steps, s => s.Step == "skipped-collection");
        Assert.Empty(r.Engine.Ledger);

        var t = ThreePieces();
        t.On(Shorts);
        t.Port.Coll = Guid.NewGuid();
        t.Engine.ApplyPlan(new GearPlan([], [Boots], false));
        var e = t.Engine.Ledger["M"];
        Assert.Equal(t.Port.Coll, e.Collection);
        Assert.Equal(5, e.Original.Priority);   // starts fresh from the shorts' value in the new collection's read
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-2")]
    public void Swap_reads_original_after_departure()
    {
        var r = ThreePieces();
        r.On(Shorts);
        r.Swap(Shorts, Boots);
        var e = r.Engine.Ledger["M"];
        Assert.Equal(1, e.Original.Priority);
        Assert.False(e.Original.Enabled);
        r.Off(Boots);
        AssertAt(r, null);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-2")]
    [Trait("Plan", "AC-gear-bindings-2")]
    public void Same_batch_release_then_take_records_post_release_original()
    {
        var r = new GearRig().WithM();
        r.Port.Set("M", false, 1, ("G1", ["a"]), ("G2", ["y"]));
        r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
        r.Bind(Boots,  Mod("M", true, 7, ("G1", ["c"])));
        r.On(Shorts);
        r.Swap(Shorts, Boots);

        var e = r.Engine.Ledger["M"];
        Assert.Equal(1, e.Original.Priority);
        Assert.Equal(["a"], Opt(e.Original, "G1"));
        Assert.Equal(new HashSet<string> { "G1" }, e.WrittenGroups.ToHashSet());
        Assert.Equal(["c"], Opt(e.Written, "G1"));
        Assert.Equal(["y"], Opt(e.Written, "G2"));
        Assert.True(e.Written.Enabled);
        Assert.Equal(7, e.Written.Priority);
        Assert.True(GearRig.WrittenMatches(e.Written, r.M()));

        r.Off(Boots);
        Assert.False(r.M().Enabled);
        Assert.Equal(1, r.M().Priority);
        Assert.Equal(["a"], Opt(r.M(), "G1"));
    }
}
