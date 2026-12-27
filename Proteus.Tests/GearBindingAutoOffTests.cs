using System;
using System.Collections.Generic;
using System.Linq;
using Penumbra.Api.Enums;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.GearRig;

namespace Proteus.Tests;

/// <summary>Taking a bound piece off switches off the Proteus mods its binding brought (plan gear-auto-off).</summary>
public class GearBindingAutoOffTests
{
    // ── Helpers ────────────────────────────────────────────────────────────────

    /// <summary>The mod on with G1=b, priority 5: what the shorts' binding holds.</summary>
    private static void MOn(GearRig r, string g1 = "b", int priority = 5)
        => r.Port.Set("M", true, priority, ("G1", [g1]), ("G2", ["x"]));

    private static ProteusModBinding Lace(string g1 = "b", int priority = 5) => Mod("M", true, priority, ("G1", [g1]));

    private static GearBinding New(GearKey key, bool others, params ProteusModBinding[] mods)
    {
        var b = new GearBinding { Slot = key.Slot, ItemId = key.ItemId, ItemName = key.Slot.ToLowerInvariant(), SwitchOffOthers = others };
        b.Mods.AddRange(mods);
        return b;
    }

    /// <summary>The popup's Bind while gear bindings are on.</summary>
    private static void BindNow(TickRig t, GearBinding b) => GearBindingActions.Bind(t.R.Engine, true, t.Tick.IsWorn(b.Key), b);

    private static void Wear(TickRig t, params GearKey[] keys) { t.Host.Wear(keys); t.Trigger(); t.Settle(); }
    private static void TakeOff(TickRig t, params GearKey[] keys) { t.Host.TakeOff(keys); t.Trigger(); t.Settle(); }

    /// <summary>The shorts worn with no binding yet, M on.</summary>
    private static TickRig WornUnbound()
    {
        var t = new TickRig(settled: false);
        t.R.Store.Remove(Shorts);
        MOn(t.R);
        t.Host.Wear(Shorts);
        t.Settle();
        return t;
    }

    /// <summary>The shorts bound to M while worn.</summary>
    private static TickRig BoundWhileWorn()
    {
        var t = WornUnbound();
        BindNow(t, New(Shorts, false, Lace()));
        return t;
    }

    private static IEnumerable<GearKey[]> Orders(params GearKey[] keys)
        => keys.Length <= 1 ? [keys] : keys.SelectMany(k => Orders(keys.Where(x => x != k).ToArray()).Select(rest => rest.Prepend(k).ToArray()));

    private static bool HasStep(TickRig t, string step) => t.R.Engine.LastDecision!.Steps.Any(s => s.Step == step);

    // ── The three causes ───────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-1")]
    public void Bound_while_worn_goes_off_on_first_and_later_removals()
    {
        var t = BoundWhileWorn();
        Assert.Empty(t.R.Port.Writes);
        for (int cycle = 0; cycle < 2; cycle++)
        {
            TakeOff(t, Shorts);
            Assert.False(t.R.M().Enabled, $"cycle {cycle}");
            Wear(t, Shorts);
            Assert.True(t.R.M().Enabled, $"cycle {cycle}");
        }
        TakeOff(t, Shorts);
        Assert.False(t.R.M().Enabled);
        Assert.Empty(t.R.Engine.Ledger);
    }

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-2")]
    public void Worn_at_load_goes_off_when_taken_off()
    {
        var t = new TickRig(settled: false);
        MOn(t.R);
        t.Host.Wear(Shorts);
        t.Settle();
        Assert.Empty(t.R.Port.Writes);
        TakeOff(t, Shorts);
        Assert.False(t.R.M().Enabled);
        Assert.Contains(t.R.Lines(), l => l.Contains("M switched off (Legs legs came off)"));
    }

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-2")]
    public void Worn_when_toggle_comes_on_goes_off_when_taken_off()
    {
        var t = new TickRig();
        t.Host.FeatureOn = false;
        t.Step();
        MOn(t.R);
        t.Host.Wear(Shorts);
        t.Host.FeatureOn = true;
        t.Settle();
        Assert.Empty(t.R.Port.Writes);
        TakeOff(t, Shorts);
        Assert.False(t.R.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-3")]
    public void Changed_while_worn_goes_off_and_keeps_the_change()
    {
        var t = new TickRig();   // M off before
        Wear(t, Shorts);
        t.R.PlayerSets("M", s => { s.Priority = 42; s.Options["G1"] = ["c"]; });
        TakeOff(t, Shorts);
        Assert.False(t.R.M().Enabled);
        Assert.Equal(42, t.R.M().Priority);
        Assert.Equal(["c"], Opt(t.R.M(), "G1"));
    }

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-3")]
    public void Switched_off_by_hand_writes_nothing()
    {
        var t = new TickRig();
        Wear(t, Shorts);
        t.R.PlayerSets("M", s => s.Enabled = false);
        int writes = t.R.Port.Writes.Count;
        TakeOff(t, Shorts);
        Assert.Equal(writes, t.R.Port.Writes.Count);
        Assert.False(t.R.M().Enabled);
        Assert.Empty(t.R.Engine.Ledger);
    }

    /// <summary>The other worn piece only wants the mod off ("switch off the others", or ticked while it was off): the
    /// player's options and priority survive both removals.</summary>
    [Theory]
    [InlineData("off", true)]
    [InlineData("off", false)]
    [InlineData("inherited", true)]
    [InlineData("inherited", false)]
    [InlineData("unknown", true)]
    [InlineData("unknown", false)]
    [Trait("Plan", "AC-gear-auto-off-3")]
    public void Change_survives_beside_a_piece_that_wants_the_mod_off(string before, bool switchOffOthers)
    {
        var t = before == "unknown" ? BoundWhileWorn() : new TickRig();
        if (before == "inherited") t.R.Port.Own.Remove("M");
        if (before != "unknown") Assert.Equal((false, before == "inherited"), (t.R.M().Enabled, t.R.M().Inherits));
        if (switchOffOthers) t.R.Bind(Boots, switchOffOthers: true);
        else t.R.Bind(Boots, Mod("M", false, 7, ("G1", ["a"])));
        Wear(t, Boots);
        if (before != "unknown") Wear(t, Shorts);
        else if (!switchOffOthers) t.R.Apply(Shorts);   // the latest tick wins
        Assert.Equal((Shorts, true), (t.R.Engine.Ledger["M"].Owner, t.R.M().Enabled));
        t.R.PlayerSets("M", s => { s.Priority = 42; s.Options["G1"] = ["c"]; });

        foreach (var k in new[] { Shorts, Boots })
        {
            TakeOff(t, k);
            Assert.Equal((false, 42), (t.R.M().Enabled, t.R.M().Priority));
            Assert.Equal(["c"], Opt(t.R.M(), "G1"));
        }
        Assert.Empty(t.R.Engine.Ledger);
    }

    // ── On before the piece went on ────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-4")]
    public void On_before_goes_back_as_it_was()
    {
        var t = new TickRig();
        MOn(t.R, "a", 1);
        var before = t.R.M();
        Wear(t, Shorts);
        Assert.Equal(5, t.R.M().Priority);
        TakeOff(t, Shorts);
        Assert.True(ModSettingState.Equivalent(before, t.R.M()));
    }

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-4")]
    public void On_before_and_changed_is_left_as_set()
    {
        var t = new TickRig();
        MOn(t.R, "a", 1);
        Wear(t, Shorts);
        t.R.PlayerSets("M", s => s.Priority = 42);
        int writes = t.R.Port.Writes.Count;
        TakeOff(t, Shorts);
        Assert.Equal(writes, t.R.Port.Writes.Count);
        Assert.True(t.R.M().Enabled);
        Assert.Equal(42, t.R.M().Priority);
    }

    // ── Several pieces ─────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-5")]
    public void Last_claimant_leaving_switches_off_every_order()
    {
        foreach (var change in new[] { false, true })
            foreach (var order in Orders(Shorts, Boots, Gloves))
            {
                var t = BoundWhileWorn();
                t.R.Bind(Boots, Lace("c", 7));
                t.R.Bind(Gloves, Lace("a", 9));
                Wear(t, Boots);
                Wear(t, Gloves);
                if (change) t.R.PlayerSets("M", s => s.Priority = 42);
                for (int i = 0; i < order.Length; i++)
                {
                    TakeOff(t, order[i]);
                    Assert.Equal(i < order.Length - 1, t.R.M().Enabled);
                    if (change) Assert.Equal(42, t.R.M().Priority);
                }
                Assert.Empty(t.R.Engine.Ledger);
            }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-1")]
    public void Hand_over_keeps_turns_off_both_orders()
    {
        foreach (var order in Orders(Shorts, Boots))
        {
            var t = BoundWhileWorn();
            t.R.Bind(Boots, Lace("c", 7));
            Wear(t, Boots);
            Assert.True(t.R.Engine.Ledger["M"].TurnsOff);
            TakeOff(t, order[0]);
            Assert.True(t.R.M().Enabled);
            Assert.True(t.R.Engine.Ledger["M"].TurnsOff);
            TakeOff(t, order[1]);
            Assert.False(t.R.M().Enabled);
        }
    }

    /// <summary>Both worn at load: settings the piece's binding doesn't hold are the player's own and stay through the
    /// hand-over; ones it does hold give way to the other piece's look.</summary>
    [Theory]
    [InlineData(42, 42)]
    [InlineData(5, 7)]
    [Trait("Plan", "AC-gear-auto-off-5")]
    public void Hand_over_after_load_keeps_only_hand_set_settings(int live, int afterHandOver)
    {
        var t = new TickRig(settled: false);
        MOn(t.R, "b", live);
        t.R.Bind(Boots, Lace("c", 7));
        t.Host.Wear(Shorts, Boots);
        t.Settle();
        Assert.Equal(Shorts, t.R.Engine.Ledger["M"].Owner);   // the top slot of a batch
        TakeOff(t, Shorts);
        Assert.Equal((true, afterHandOver), (t.R.M().Enabled, t.R.M().Priority));
        TakeOff(t, Boots);
        Assert.Equal((false, afterHandOver), (t.R.M().Enabled, t.R.M().Priority));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-2")]
    public void Second_piece_after_load_ends_off_both_orders()
    {
        foreach (var order in Orders(Shorts, Boots))
        {
            var t = new TickRig(settled: false);
            MOn(t.R);
            t.R.Bind(Boots, Lace("c", 7));
            t.Host.Wear(Shorts);
            t.Settle();
            Wear(t, Boots);
            foreach (var k in order) TakeOff(t, k);
            Assert.False(t.R.M().Enabled);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-9")]
    public void Tracked_mod_under_another_switch_off_others_piece_ends_off()
    {
        foreach (var order in Orders(Shorts, Boots))
        {
            var t = BoundWhileWorn();
            t.R.Bind(Boots, switchOffOthers: true);
            Wear(t, Boots);
            Assert.True(t.R.M().Enabled);   // ticked beats "the others"
            foreach (var k in order) TakeOff(t, k);
            Assert.False(t.R.M().Enabled);
            Assert.Empty(t.R.Engine.Ledger);
        }
    }

    /// <summary>Unticked from the piece that brought it while another worn piece switches the others off: nothing worn
    /// brings it any more, so it comes back when that piece comes off.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Plan", "EDGE-gear-auto-off-20")]
    public void Unticked_beside_a_switch_off_others_piece_comes_back(bool shortsSwitchOffToo)
    {
        var t = BoundWhileWorn();
        var before = t.R.M();
        t.R.Bind(Boots, switchOffOthers: true);
        Wear(t, Boots);
        BindNow(t, New(Shorts, shortsSwitchOffToo));
        Assert.False(t.R.M().Enabled);
        TakeOff(t, Boots);
        TakeOff(t, Shorts);
        Assert.True(ModSettingState.Equivalent(before, t.R.M()));
        Assert.Empty(t.R.Engine.Ledger);
    }

    /// <summary>Three worn at load: unticked from the shorts, the mod goes to the boots, which want it off, while the
    /// gloves still bring it. It goes off with the last piece that brings it.</summary>
    [Fact]
    [Trait("Plan", "AC-gear-auto-off-5")]
    public void Unticked_while_a_third_piece_still_brings_it_ends_off()
    {
        var t = new TickRig(settled: false);
        MOn(t.R);
        t.R.Bind(Boots, Mod("M", false, 7));
        t.R.Bind(Gloves, Lace("a", 9));
        t.Host.Wear(Shorts, Boots, Gloves);
        t.Settle();
        Assert.Equal((Shorts, true), (t.R.Engine.Ledger["M"].Owner, t.R.Engine.Ledger["M"].TurnsOff));
        BindNow(t, New(Shorts, false));
        Assert.Equal((Boots, false), (t.R.Engine.Ledger["M"].Owner, t.R.M().Enabled));
        TakeOff(t, Boots);
        Assert.True(t.R.M().Enabled);
        TakeOff(t, Gloves);
        Assert.False(t.R.M().Enabled);
        Assert.Empty(t.R.Engine.Ledger);
    }

    /// <summary>A piece bound to the mod while it was off covers the one that brings it; the mod still ends off.</summary>
    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-1")]
    public void Captured_off_piece_over_a_tracked_one_keeps_turns_off()
    {
        foreach (var order in Orders(Shorts, Boots))
        {
            var t = BoundWhileWorn();
            t.R.Bind(Boots, Mod("M", false, 7));
            Wear(t, Boots);
            Assert.False(t.R.M().Enabled);
            Assert.True(t.R.Engine.Ledger["M"].TurnsOff);
            foreach (var k in order) TakeOff(t, k);
            Assert.False(t.R.M().Enabled);
        }
    }

    /// <summary>A bound design took over while the piece stayed worn: the row's Apply and Update count as Bind does.</summary>
    [Theory]
    [InlineData("apply")]
    [InlineData("update")]
    [InlineData("replace")]
    [Trait("Plan", "AC-gear-auto-off-1")]
    public void Row_buttons_after_a_takeover_make_the_mod_go_off_with_the_piece(string button)
    {
        var t = BoundWhileWorn();
        t.Tick.OnTakeover(t.Now);
        t.Settle();
        Assert.Empty(t.R.Engine.Active);
        bool worn = t.Tick.IsWorn(Shorts);
        if (button == "apply") Assert.True(GearBindingActions.ApplyNow(t.R.Engine, true, worn, Shorts));
        else if (button == "update") Assert.True(GearBindingActions.Update(t.R.Engine, true, worn, Shorts, _ => Lace(), DateTime.UtcNow));
        else BindNow(t, New(Shorts, false, Lace()));
        Assert.True(t.R.M().Enabled);
        TakeOff(t, Shorts);
        Assert.False(t.R.M().Enabled);
    }

    /// <summary>Update after the collection changed starts a new record there: the mod goes off in the new one only.</summary>
    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-11")]
    public void Update_in_another_collection_records_the_mod_there()
    {
        var t = BoundWhileWorn();
        t.R.Port.Coll = Guid.NewGuid();
        Assert.True(GearBindingActions.Update(t.R.Engine, true, true, Shorts, _ => Lace(), DateTime.UtcNow));
        Assert.Equal(t.R.Port.Coll, t.R.Engine.Ledger["M"].Collection);
        TakeOff(t, Shorts);
        Assert.True(HasStep(t, "switched-off"));
        Assert.False(t.R.M().Enabled);
    }

    /// <summary>The same when another worn piece holds the record from the old collection.</summary>
    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-11")]
    public void Update_in_another_collection_takes_over_another_pieces_record()
    {
        var t = BoundWhileWorn();
        t.R.Bind(Boots, Lace("c", 7));
        Wear(t, Boots);
        t.R.Apply(Shorts);
        Assert.Equal(Shorts, t.R.Engine.Ledger["M"].Owner);
        t.R.Port.Coll = Guid.NewGuid();
        t.R.Engine.ActiveFor(Boots)!.Seq = 1_000;   // the latest tick
        Assert.True(GearBindingActions.Update(t.R.Engine, true, true, Boots, _ => Lace(), DateTime.UtcNow));
        Assert.Equal((Boots, t.R.Port.Coll), (t.R.Engine.Ledger["M"].Owner, t.R.Engine.Ledger["M"].Collection));
        TakeOff(t, Shorts);
        Assert.True(t.R.M().Enabled);
        TakeOff(t, Boots);
        Assert.False(t.R.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-21")]
    public void Track_takes_over_implicit_entry_and_keeps_original()
    {
        foreach (var order in Orders(Shorts, Boots))
        {
            var t = WornUnbound();
            MOn(t.R, "a", 1);
            t.R.Bind(Boots, switchOffOthers: true);
            Wear(t, Boots);
            Assert.False(t.R.M().Enabled);
            t.R.PlayerSets("M", s => s.Enabled = true);
            BindNow(t, New(Shorts, false, Lace("a", 1)));
            var e = t.R.Engine.Ledger["M"];
            Assert.Equal((Shorts, ClaimKind.Explicit, true), (e.Owner, e.Kind, e.TurnsOff));
            Assert.True(e.Original.Enabled);
            foreach (var k in order) TakeOff(t, k);
            Assert.False(t.R.M().Enabled);
        }
    }

    [Theory]
    [InlineData("off")]
    [InlineData("unknown")]
    [InlineData("on")]
    [Trait("Plan", "EDGE-gear-auto-off-22")]
    public void Untick_changed_mod_is_kept_for_other_worn_claimant(string before)
    {
        // The boots own M; the shorts also tick it.
        var t = before == "unknown" ? BoundWhileWorn() : new TickRig();
        if (before == "on") MOn(t.R, "a", 1);
        t.R.Bind(Boots, Lace("c", 7));
        if (before != "unknown") Wear(t, Shorts);
        Wear(t, Boots);
        Assert.Equal(Boots, t.R.Engine.Ledger["M"].Owner);
        t.R.PlayerSets("M", s => s.Priority = 42);
        int writes = t.R.Port.Writes.Count;

        BindNow(t, New(Boots, false));   // unticked
        Assert.Equal(writes, t.R.Port.Writes.Count);
        Assert.Equal((true, 42), (t.R.M().Enabled, t.R.M().Priority));
        Assert.True(HasStep(t, before == "on" ? "left-changed" : "kept-change"));

        TakeOff(t, Shorts);
        TakeOff(t, Boots);
        Assert.Equal(before == "on", t.R.M().Enabled);
        Assert.Equal(42, t.R.M().Priority);
    }

    // ── Nothing extra ──────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-6")]
    public void Takeover_collection_unbind_and_feature_off_write_nothing()
    {
        var events = new Dictionary<string, Action<TickRig>>
        {
            ["takeover"]    = t => { t.Tick.OnTakeover(t.Now); t.Settle(); },
            ["unbind"]      = t => t.R.Engine.Unbind(Shorts),
            ["feature off"] = t => { t.Host.FeatureOn = false; t.Step(); },
        };
        foreach (var (name, happens) in events)
        {
            var t = BoundWhileWorn();
            happens(t);
            TakeOff(t, Shorts);
            Assert.True(t.R.Port.Writes.Count == 0, name);
            Assert.True(t.R.M().Enabled, name);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-11")]
    [Trait("Plan", "AC-gear-auto-off-6")]
    public void Tracked_piece_in_another_collection_is_skipped()
    {
        var t = BoundWhileWorn();
        t.R.Port.Coll = Guid.NewGuid();
        TakeOff(t, Shorts);
        Assert.Empty(t.R.Port.Writes);
        Assert.True(HasStep(t, "skipped-collection"));
        Assert.Empty(t.R.Engine.Ledger);
    }

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-6")]
    public void Implicit_captured_off_and_untick_unchanged()
    {
        // "Switch off the others" and a mod bound while off both go back on; untick is EDGE-5.
        foreach (var binding in new[] { New(Shorts, true), New(Shorts, false, Mod("M", false, 1)) })
        {
            var t = new TickRig();
            MOn(t.R, "a", 1);
            t.R.Store.Set(binding);
            Wear(t, Shorts);
            Assert.False(t.R.M().Enabled);
            TakeOff(t, Shorts);
            Assert.True(t.R.M().Enabled);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-5")]
    [Trait("Plan", "AC-gear-auto-off-6")]
    public void Unticked_while_worn_is_left_on()
    {
        var t = BoundWhileWorn();
        var before = t.R.M();
        BindNow(t, New(Shorts, false));
        Assert.Empty(t.R.Port.Writes);
        Assert.True(ModSettingState.Equivalent(before, t.R.M()));
        TakeOff(t, Shorts);
        Assert.True(ModSettingState.Equivalent(before, t.R.M()));
        Assert.Empty(t.R.Engine.Ledger);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Plan", "EDGE-gear-auto-off-5")]
    [Trait("Plan", "EDGE-gear-auto-off-20")]
    [Trait("Plan", "AC-gear-auto-off-6")]
    public void Untick_after_update_keeps_the_updated_settings(bool switchOffOthers)
    {
        var t = BoundWhileWorn();
        t.R.PlayerSets("M", s => { s.Priority = 42; s.Options["G1"] = ["c"]; });
        BindNow(t, New(Shorts, false, Lace("c", 42)));   // Update
        var updated = t.R.M();
        BindNow(t, New(Shorts, switchOffOthers));        // untick
        Assert.Equal(!switchOffOthers, t.R.M().Enabled);
        TakeOff(t, Shorts);
        Assert.True(ModSettingState.Equivalent(updated, t.R.M()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Plan", "EDGE-gear-auto-off-5")]
    [Trait("Plan", "EDGE-gear-auto-off-20")]
    [Trait("Plan", "AC-gear-auto-off-6")]
    public void Untick_after_another_pieces_update_keeps_this_pieces_settings(bool switchOffOthers)
    {
        var t = BoundWhileWorn();
        t.R.Bind(Boots, Lace("c", 7));
        Wear(t, Boots);
        t.R.PlayerSets("M", s => s.Priority = 42);
        BindNow(t, New(Boots, false, Lace("c", 42)));    // Update on the boots
        TakeOff(t, Boots);
        var shorts = t.R.M();
        Assert.Equal((5, "b"), (shorts.Priority, Opt(shorts, "G1").Single()));
        BindNow(t, New(Shorts, switchOffOthers));        // untick
        Assert.Equal(!switchOffOthers, t.R.M().Enabled);
        TakeOff(t, Shorts);
        Assert.True(ModSettingState.Equivalent(shorts, t.R.M()));
    }

    // ── What is recorded ───────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-3")]
    public void Inherited_mod_tracked_goes_off_untracked_inherits_again()
    {
        static TickRig Inheriting()
        {
            var t = new TickRig(settled: false);
            MOn(t.R);
            t.R.Port.Own.Remove("M", out var own);
            t.R.Port.Parent["M"] = own!;
            return t;
        }

        var tracked = Inheriting();
        tracked.Host.Wear(Shorts);
        tracked.Settle();
        TakeOff(tracked, Shorts);
        Assert.Equal((false, false), (tracked.R.M().Enabled, tracked.R.M().Inherits));

        var plain = Inheriting();
        plain.R.Bind(Shorts, Lace("c", 7));
        plain.Settle();
        Wear(plain, Shorts);
        Assert.False(plain.R.M().Inherits);
        TakeOff(plain, Shorts);
        Assert.Equal((true, true), (plain.R.M().Enabled, plain.R.M().Inherits));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-4")]
    public void Off_at_load_is_not_tracked()
    {
        var t = new TickRig(settled: false);
        t.Host.Wear(Shorts);
        t.Settle();
        Assert.Empty(t.R.Engine.Ledger);
        TakeOff(t, Shorts);
        Assert.Empty(t.R.Port.Writes);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-4")]
    public void Off_at_load_then_switched_on_by_hand_stays_on()
    {
        var t = new TickRig(settled: false);
        t.Host.Wear(Shorts);
        t.Settle();
        t.R.PlayerSets("M", s => s.Enabled = true);
        TakeOff(t, Shorts);
        Assert.True(t.R.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-6")]
    public void Newly_ticked_while_worn_goes_off()
    {
        var t = WornUnbound();
        t.R.WithM("N");
        t.R.Port.Set("N", true, 2);
        BindNow(t, New(Shorts, false, Lace()));
        BindNow(t, New(Shorts, false, Lace(), Mod("N", true, 2)));
        Assert.True(t.R.Port.State("N").Enabled);
        TakeOff(t, Shorts);
        Assert.False(t.R.M().Enabled);
        Assert.False(t.R.Port.State("N").Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-7")]
    public void Update_with_mod_off_stays_off_after_removal()
    {
        var t = BoundWhileWorn();
        t.R.PlayerSets("M", s => s.Enabled = false);
        BindNow(t, New(Shorts, false, Mod("M", false, 5, ("G1", ["b"]))));
        Assert.Empty(t.R.Engine.Ledger);
        TakeOff(t, Shorts);
        Assert.False(t.R.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-20")]
    public void Same_piece_switch_off_others_clears_turns_off_and_puts_back()
    {
        var t = BoundWhileWorn();
        BindNow(t, New(Shorts, true));
        Assert.False(t.R.M().Enabled);
        Assert.False(t.R.Engine.Ledger["M"].TurnsOff);
        TakeOff(t, Shorts);
        Assert.True(t.R.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-30")]
    public void Toggle_off_and_on_loses_the_earlier_state()
    {
        var t = new TickRig();
        MOn(t.R, "a", 1);
        Wear(t, Shorts);
        t.Host.FeatureOn = false;
        t.Step();
        t.Host.FeatureOn = true;
        t.Settle();
        TakeOff(t, Shorts);
        Assert.False(t.R.M().Enabled);
    }

    // ── Penumbra answers ───────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-10")]
    public void Unreadable_penumbra_retries_baseline_and_keeps_the_binding()
    {
        var t = new TickRig(settled: false);
        MOn(t.R);
        t.Host.Wear(Shorts);
        t.R.Port.SettingsUnreadable = true;
        t.Step(); t.Step(); t.Step();
        Assert.Equal(GearTickMode.FirstBaseline, t.Tick.Mode);
        Assert.Empty(t.R.Engine.Active);
        Assert.NotEqual(0, t.Tick.DueAt);
        t.R.Port.SettingsUnreadable = false;
        t.Settle();
        TakeOff(t, Shorts);
        Assert.False(t.R.M().Enabled);

        var never = new TickRig(settled: false);
        never.Host.Wear(Shorts);
        never.R.Port.SettingsUnreadable = true;
        never.Settle(60);
        Assert.Equal(0, never.Tick.DueAt);
        Assert.Single(never.R.Lines("Warning"), l => l.Contains("Penumbra isn't answering"));

        var bind = WornUnbound();
        bind.R.Port.SettingsUnreadable = true;
        BindNow(bind, New(Shorts, false, Lace()));
        Assert.NotNull(bind.R.Store.Find(Shorts));
        Assert.Empty(bind.R.Engine.Active);
        Assert.Contains(bind.R.Lines("Warning"), l => l.Contains("binding is saved and takes effect at its next equip"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-18")]
    public void Refused_switch_off_drops_the_record()
    {
        var t = BoundWhileWorn();
        t.R.Port.FailOnce[("enabled", "M")] = PenumbraApiEc.UnknownError;
        TakeOff(t, Shorts);
        Assert.Empty(t.R.Engine.Ledger);
        Assert.True(HasStep(t, "write-failed"));
        Assert.Contains(t.R.Lines("Warning"), l => l.Contains("M could not be switched off for Legs legs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-26")]
    public void Switch_off_is_one_enabled_write()
    {
        var t = BoundWhileWorn();
        TakeOff(t, Shorts);
        Assert.Equal(["M enabled=False → Success"], t.R.Port.Writes);
        Assert.Equal(0, t.R.Port.WritesOutsideSuppression);
        Assert.Equal((5, "b"), (t.R.M().Priority, Opt(t.R.M(), "G1").Single()));
    }

    // ── Redraws ────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-7")]
    public void Content_mod_redraws_once_on_and_once_off()
    {
        var t = new TickRig();
        t.R.Port.Content.Add("M");
        Wear(t, Shorts);
        Assert.Single(t.R.Port.Redraws);
        TakeOff(t, Shorts);
        Assert.Equal(["gear binding: M", "gear binding: M"], t.R.Port.Redraws);
    }

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-7")]
    public void Overlay_only_mod_never_redraws()
    {
        var t = new TickRig();
        Wear(t, Shorts);
        TakeOff(t, Shorts);
        Assert.Empty(t.R.Port.Redraws);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-8")]
    [Trait("Plan", "AC-gear-auto-off-7")]
    public void Swap_sharing_a_mod_is_one_batch_and_redraws_only_for_different_options()
    {
        var jeans = new GearKey("Legs", 101);
        foreach (var differs in new[] { false, true })
        {
            var t = new TickRig();
            t.R.Port.Content.Add("M");
            t.R.Bind(jeans, Lace(differs ? "c" : "b"));
            Wear(t, Shorts);
            int recomposites = t.R.Port.Recomposites;
            Wear(t, jeans);
            Assert.Equal(recomposites + 1, t.R.Port.Recomposites);
            Assert.Equal(differs ? 2 : 1, t.R.Port.Redraws.Count);
            Assert.True(t.R.M().Enabled);
            TakeOff(t, jeans);
            Assert.False(t.R.M().Enabled);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-17")]
    public void Redraw_echo_settles_without_reads_writes_or_redraw()
    {
        var t = BoundWhileWorn();
        t.R.Port.Content.Add("M");
        TakeOff(t, Shorts);
        Assert.Single(t.R.Port.Redraws);
        int reads = t.PenumbraReads, writes = t.R.Port.Writes.Count;
        t.Trigger();   // Penumbra's redraw event
        t.Settle();
        Assert.Equal((reads, writes, 1), (t.PenumbraReads, t.R.Port.Writes.Count, t.R.Port.Redraws.Count));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-28")]
    public void Redraw_rule_enabled_options_priority_and_off()
    {
        static ModSettingState S(bool on, int prio, params (string, string[])[] g) => GearBindingPlannerTests.S(on, prio, g);
        var on = S(true, 1, ("G", ["a"]));
        Assert.True(GearBindingPlanner.NeedsRedraw(on, on with { Enabled = false }));
        Assert.True(GearBindingPlanner.NeedsRedraw(on with { Enabled = false }, on));
        Assert.True(GearBindingPlanner.NeedsRedraw(on, S(true, 1, ("g", ["b"]))));
        Assert.False(GearBindingPlanner.NeedsRedraw(on, on with { Priority = 9 }));
        Assert.False(GearBindingPlanner.NeedsRedraw(on, S(true, 1, ("G", ["a"]), ("New", ["z"]))));
        Assert.False(GearBindingPlanner.NeedsRedraw(S(false, 1, ("G", ["a"])), S(false, 1, ("G", ["b"]))));

        // Through the engine: what M was before, what the binding brings, and the redraws putting it on asks for.
        foreach (var (g1, prio, enabled, captured, redraws) in new[]
                 {
                     ("a", 5, true, Lace(), 1),
                     ("b", 1, true, Lace(), 0),
                     ("a", 1, false, Mod("M", false, 5, ("G1", ["b"])), 0),
                 })
        {
            var t = new TickRig();
            t.R.Port.Content.Add("M");
            t.R.Port.Set("M", enabled, prio, ("G1", [g1]), ("G2", ["x"]));
            t.R.Bind(Shorts, captured);
            Wear(t, Shorts);
            Assert.Equal(redraws, t.R.Port.Redraws.Count);
        }
    }

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-7")]
    public void Release_after_a_put_back_redraws_a_content_mod()
    {
        var t = new TickRig();
        t.R.Port.Content.Add("M");
        Wear(t, Shorts);
        t.R.Engine.SettleRelease(GearBindingPlanner.SlotOrder.ToDictionary(s => s, _ => 0UL), designActive: false);
        Assert.False(t.R.M().Enabled);
        Assert.Equal(2, t.R.Port.Redraws.Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-28")]
    public void Content_mod_that_cannot_be_read_back_is_redrawn()
    {
        var t = new TickRig();
        t.R.Port.Content.Add("M");
        t.R.Port.FailOnce[("options", "M")] = PenumbraApiEc.UnknownError;   // a partial write
        t.R.Port.SingleReadFails = true;
        Wear(t, Shorts);
        Assert.True(HasStep(t, "write-failed"));
        Assert.Single(t.R.Port.Redraws);
    }

    // ── Bound designs ──────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-12")]
    public void Design_active_baseline_not_tracked_bind_tracked_takeover_forgets()
    {
        var t = new TickRig(settled: false);
        MOn(t.R);
        t.Host.DesignActive = true;
        t.Host.Wear(Shorts);
        t.Settle();
        Assert.Empty(t.R.Engine.Ledger);

        BindNow(t, New(Shorts, false, Lace()));
        Assert.True(t.R.Engine.Ledger["M"].TurnsOff);

        t.Tick.OnTakeover(t.Now);
        t.Settle();
        Assert.Empty(t.R.Engine.Ledger);
        TakeOff(t, Shorts);
        Assert.Empty(t.R.Port.Writes);
    }

    // ── Colours held back after binding a worn piece ───────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-13")]
    public void Bind_while_worn_publishes_no_colours_until_next_equip()
    {
        var t = BoundWhileWorn();
        Assert.False(t.R.Bag.Governs("M"));
        Assert.False(t.R.Engine.Drives("M"));
        TakeOff(t, Shorts);
        Wear(t, Shorts);
        Assert.True(t.R.Bag.Governs("M"));
        Assert.Equal(Shorts, t.R.Engine.BagOwnerOf("M"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-23")]
    public void Bag_owner_falls_through_past_a_holding_owner()
    {
        static GearApplication App(GearKey key, long seq, bool holds)
        {
            var a = new GearApplication { Key = key, Binding = New(key, false, Lace()), Seq = seq };
            a.Claims["M"] = ClaimKind.Explicit;
            if (holds) a.HeldBack.Add("m");
            return a;
        }
        var live = GearBindingPlannerTests.S(true, 5);
        var entry = new LedgerEntry(live, live, new HashSet<string>(), Shorts, ClaimKind.Explicit, Guid.Empty, true);
        var holding = App(Shorts, 2, true);
        Assert.Equal(Boots, GearBindingPlanner.BagOwner("M", entry, [holding, App(Boots, 1, false)]));
        Assert.Null(GearBindingPlanner.BagOwner("M", entry, [holding, App(Boots, 1, true)]));
        Assert.Null(GearBindingPlanner.BagOwner("M", entry, [holding]));
        Assert.Equal(Shorts, GearBindingPlanner.BagOwner("M", entry, [App(Shorts, 1, false), App(Boots, 2, false)]));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-24")]
    public void Refused_take_keeps_colours_held_back()
    {
        var t = BoundWhileWorn();
        t.R.Port.FakeObserver = new FakeGearObserver { Recording = true };
        t.R.Port.FakeObserver.Refuse["M"] = "record-failed";
        t.R.Engine.ApplyNow(Shorts);
        Assert.Contains("M", t.R.Engine.ActiveFor(Shorts)!.HeldBack);
        Assert.False(t.R.Bag.Governs("M"));
        t.R.Engine.ApplyNow(Shorts);
        Assert.Empty(t.R.Engine.ActiveFor(Shorts)!.HeldBack);
        Assert.True(t.R.Bag.Governs("M"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-24")]
    public void Refused_hand_over_keeps_colours_held_back()
    {
        var t = BoundWhileWorn();                         // the shorts hold M's colours back
        t.R.Bind(Boots, Lace("c", 7));
        Wear(t, Boots);
        t.R.Port.FakeObserver = new FakeGearObserver { Recording = true };
        t.R.Port.FakeObserver.Refuse["M"] = "record-failed";
        TakeOff(t, Boots);
        Assert.True(HasStep(t, "hand-over-refused"));
        Assert.Contains("M", t.R.Engine.ActiveFor(Shorts)!.HeldBack);
        Assert.False(t.R.Bag.Governs("M"));

        t.R.Port.FakeObserver = null;
        Wear(t, Boots);
        TakeOff(t, Boots);
        Assert.True(HasStep(t, "handed-over"));
        Assert.Empty(t.R.Engine.ActiveFor(Shorts)!.HeldBack);
        Assert.True(t.R.Bag.Governs("M"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-25")]
    public void Replace_prunes_held_back_mods_it_no_longer_ticks()
    {
        var t = WornUnbound();
        t.R.WithM("N");
        BindNow(t, New(Shorts, false, Lace(), Mod("N", true, 2)));
        BindNow(t, New(Shorts, false, Lace()));
        Assert.Equal(["M"], t.R.Engine.ActiveFor(Shorts)!.HeldBack);
        t.R.Engine.ApplyNow(Shorts);
        BindNow(t, New(Shorts, false, Lace(), Mod("N", true, 2)));
        Assert.Empty(t.R.Engine.ActiveFor(Shorts)!.HeldBack);
    }

    /// <summary>A piece that ticked nothing holds back what it ticks next, put on or bound while worn alike: the captured
    /// colours are the ones already showing, and later edits stay the mod's own until the next equip or Apply.</summary>
    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-13")]
    public void First_tick_on_a_worn_piece_with_none_is_held_back()
    {
        var t = new TickRig();
        MOn(t.R);
        t.R.Bind(Shorts, switchOffOthers: false);
        Wear(t, Shorts);
        BindNow(t, New(Shorts, false, Lace()));
        Assert.Equal(["M"], t.R.Engine.ActiveFor(Shorts)!.HeldBack);
        Assert.False(t.R.Bag.Governs("M"));
        t.R.Engine.ApplyNow(Shorts);
        Assert.True(t.R.Bag.Governs("M"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-19")]
    public void Mod_rename_moves_record_and_held_back_colours()
    {
        var t = BoundWhileWorn();
        t.R.WithM("Other");
        t.R.Bind(Boots, Mod("Other", true, 2));
        t.R.Port.FakeObserver = new FakeGearObserver { Recording = true };
        Wear(t, Boots);   // the session's first change takes the snapshot
        Assert.True(t.R.Engine.HasSnapshot);

        t.R.Port.Mods.Remove("M", out var def);
        t.R.Port.Mods["Renamed"] = def!;
        t.R.Port.Own.Remove("M", out var own);
        t.R.Port.Own["Renamed"] = own!;
        t.R.Engine.MoveMod("m", "Renamed");
        void AssertMoved()
        {
            Assert.Equal(["Renamed"], t.R.Engine.ActiveFor(Shorts)!.HeldBack);
            Assert.True(t.R.Engine.Ledger["Renamed"].TurnsOff);
            Assert.False(t.R.Engine.Ledger.ContainsKey("M"));
        }
        AssertMoved();
        Assert.True(t.R.Engine.QuiesceHarness(true).RolledBack);
        AssertMoved();
    }

    // ── When the worn gear is read ─────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-14")]
    public void Bind_before_first_baseline_is_tracked_by_it()
    {
        var t = new TickRig(settled: false);
        t.R.Store.Remove(Shorts);
        MOn(t.R);
        t.Host.Wear(Shorts);
        BindNow(t, New(Shorts, false, Lace()));
        Assert.Empty(t.R.Engine.Active);
        t.Settle();
        TakeOff(t, Shorts);
        Assert.False(t.R.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-15")]
    public void First_baseline_waits_until_player_is_drawn()
    {
        var t = new TickRig(settled: false);
        MOn(t.R);
        t.Host.PlayerDrawn = false;
        t.Host.Wear(Shorts);   // the game's own gear, before automation dresses the character
        for (int i = 0; i < 10; i++) t.Step();
        Assert.Equal((GearTickMode.FirstBaseline, 0), (t.Tick.Mode, t.Host.StateReads));

        t.Host.TakeOff(Shorts);
        t.Host.PlayerDrawn = true;
        t.Settle();
        Assert.Equal(GearTickMode.Running, t.Tick.Mode);
        Assert.Empty(t.R.Engine.Active);
        Assert.Empty(t.R.Port.Writes);
        Assert.True(t.R.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-27")]
    public void First_draw_restarts_the_settle()
    {
        var t = new TickRig(settled: false);
        t.Host.PlayerDrawn = false;
        t.Trigger();
        t.Step(2_000);   // long due
        t.Host.PlayerDrawn = true;
        t.Step(16);
        t.Step(GearBindingTick.SettleMs - 50);
        Assert.Equal(0, t.Host.StateReads);
        t.Step(100);
        Assert.Equal(1, t.Host.StateReads);
        Assert.Equal(GearTickMode.Running, t.Tick.Mode);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-16")]
    public void Carrier_in_bound_accessory_slot_reads_as_removed()
    {
        var ring = new GearKey("RFinger", 500);
        var t = new TickRig();
        t.R.Bind(ring, Lace());
        Wear(t, ring);
        Assert.True(t.R.M().Enabled);
        t.Host.Wearing["RFinger"] = 999;
        t.Host.CarrierItemIds = [999UL];
        t.Host.CarrierSlots = ["RFinger"];
        t.Trigger();
        t.Settle();
        Assert.False(t.R.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-auto-off-29")]
    public void Two_rings_with_the_same_id_bound_one_stays_worn()
    {
        var emperors = new GearKey("RFinger", 999);
        var t = new TickRig();
        t.R.Bind(emperors, Lace());
        Wear(t, emperors);
        t.Host.Wearing["LFinger"] = 999;   // Proteus's carrier
        t.Host.CarrierItemIds = [999UL];
        t.Host.CarrierSlots = ["LFinger"];
        int writes = t.R.Port.Writes.Count;
        t.Trigger();
        t.Settle();
        Assert.True(t.Tick.IsWorn(emperors));
        Assert.False(t.Tick.IsWorn(new GearKey("LFinger", 999)));
        Assert.Equal(writes, t.R.Port.Writes.Count);
    }
}
