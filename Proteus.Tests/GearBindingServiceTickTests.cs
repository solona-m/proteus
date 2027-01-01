using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.GearRig;

namespace Proteus.Tests;

internal sealed class FakeTickHost : IGearTickHost
{
    public bool FeatureOn { get; set; } = true;
    public bool PlayerPresent { get; set; } = true;
    public bool PlayerDrawn { get; set; } = true;
    public bool BootRestoreArmed { get; set; }
    public bool DesignActive { get; set; }
    public bool GlamourerUnreadable;
    public long MsSinceForeignReapply { get; set; } = -1;
    public IReadOnlyCollection<string> CarrierSlots { get; set; } = [];
    public IReadOnlyCollection<ulong> CarrierItemIds { get; set; } = [];
    public readonly Dictionary<string, ulong> Wearing = new();
    public int StateReads;

    public JObject? ReadState()
    {
        StateReads++;
        if (GlamourerUnreadable) return null;
        var eq = new JObject();
        foreach (var slot in GearBindingPlanner.SlotOrder)
            eq[slot] = new JObject { ["ItemId"] = Wearing.GetValueOrDefault(slot) };
        return new JObject { ["Equipment"] = eq };
    }

    public void Wear(params GearKey[] keys) { foreach (var k in keys) Wearing[k.Slot] = k.ItemId; }
    public void TakeOff(params GearKey[] keys) { foreach (var k in keys) Wearing.Remove(k.Slot); }
}

/// <summary>The tick over the engine, the fake port and a fake host; time is passed in.</summary>
internal sealed class TickRig
{
    public readonly GearRig R = new GearRig().WithM();
    public readonly FakeTickHost Host = new();
    public readonly GearBindingTick Tick;
    public long Now = 10_000;

    public TickRig(bool settled = true)
    {
        R.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
        Tick = new GearBindingTick(R.Engine, Host, R.Log, DesignBindingService.AutomationPairWindowMs);
        if (settled) Settle();   // the first baseline
    }

    public int PenumbraReads => R.Port.SettingsReads + R.Port.SettingReads + R.Port.CollectionReads + R.Port.DiscoveryReads;

    /// <summary>Advance time and tick until nothing is due (bounded).</summary>
    public void Settle(int maxTicks = 40)
    {
        for (int i = 0; i < maxTicks; i++)
        {
            Now += 600;
            Tick.Tick(Now);
            if (Tick.DueAt == 0 && i > 0) break;
        }
    }

    public void Step(long ms = 600) { Now += ms; Tick.Tick(Now); }
    public void Trigger() => Tick.Trigger(Now);
}

public class GearBindingServiceTickTests
{
    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-38")]
    public void Takeover_latch_is_consumed_by_its_own_empty_settle()
    {
        var t = new TickRig();
        t.Tick.OnTakeover(t.Now);
        Assert.True(t.Tick.AbsorbArmed);
        t.Settle();
        Assert.False(t.Tick.AbsorbArmed);
        Assert.Equal(0, t.Tick.DueAt);

        // A later hand equip is not swallowed.
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Settle();
        Assert.NotNull(t.R.Engine.ActiveFor(Shorts));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-5")]
    public void Takeover_settle_absorbs_design_equips()
    {
        var t = new TickRig();
        t.Tick.OnTakeover(t.Now);
        t.Host.Wear(Shorts);   // the design put the shorts on
        t.Trigger();
        int reads = t.PenumbraReads;
        t.Settle();
        Assert.Null(t.R.Engine.ActiveFor(Shorts));
        Assert.Equal(reads, t.PenumbraReads);
        Assert.True(t.Tick.IsWorn(Shorts));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-13")]
    [Trait("Plan", "AC-gear-bindings-3")]
    public void Takeover_while_off_arms_nothing_and_hand_equip_after_turn_on_applies()
    {
        var t = new TickRig();
        t.Host.FeatureOn = false;
        t.Step();
        t.Tick.OnTakeover(t.Now);
        Assert.False(t.Tick.AbsorbArmed);
        Assert.Equal(0, t.Tick.DueAt);

        t.Host.FeatureOn = true;
        t.Settle();          // the turn-on baseline
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Settle();
        Assert.NotNull(t.R.Engine.ActiveFor(Shorts));
        Assert.Equal(5, t.R.M().Priority);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-13")]
    [Trait("Plan", "EDGE-gear-bindings-68")]
    public void Takeover_while_off_clears_harness_state()
    {
        var t = new TickRig();
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Settle();
        t.R.Port.FakeObserver = new FakeGearObserver { Recording = true };
        t.Host.FeatureOn = false;
        t.Step();            // the off edge: ForgetAll("off") keeps a snapshot
        Assert.Empty(t.R.Engine.Ledger);
        Assert.Equal(1, t.R.Engine.SnapshotLedgerCount);
        t.R.Engine.QuiescedKeys.Add(Boots);

        t.Tick.OnTakeover(t.Now);
        Assert.False(t.R.Engine.HasSnapshot);
        Assert.Empty(t.R.Engine.QuiescedKeys);
        Assert.False(t.R.Engine.ReleaseOwed);
        Assert.False(t.Tick.AbsorbArmed);
        Assert.Single(t.R.Lines(), l => l.Contains("a bound design took over during a harness session") && l.Contains("Legs legs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-13")]
    public void Piece_put_on_while_off_is_baseline_after_turn_on()
    {
        var t = new TickRig();
        t.Host.FeatureOn = false;
        t.Step();
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Step();
        t.Host.FeatureOn = true;
        t.Settle();
        Assert.True(t.R.Engine.ActiveFor(Shorts)!.OverridesOnly);   // colours only, as at load
        Assert.True(t.Tick.IsWorn(Shorts));
        Assert.Empty(t.R.Port.Writes);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-13")]
    public void Turn_on_with_unreadable_glamourer_keeps_baseline_only_settle_armed()
    {
        var t = new TickRig();
        t.Host.FeatureOn = false;
        t.Step();
        t.Host.Wear(Shorts);
        t.Host.GlamourerUnreadable = true;
        t.Host.FeatureOn = true;
        t.Step(); t.Step(); t.Step();
        Assert.Equal(GearTickMode.FirstBaseline, t.Tick.Mode);
        Assert.NotEqual(0, t.Tick.DueAt);
        t.Host.GlamourerUnreadable = false;
        t.Settle();
        Assert.Equal(GearTickMode.Running, t.Tick.Mode);
        Assert.True(t.R.Engine.ActiveFor(Shorts)!.OverridesOnly);
        Assert.Empty(t.R.Port.Writes);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-13")]
    public void Off_tick_clears_due_absorb_and_release_pending()
    {
        var t = new TickRig();
        t.Tick.EnterHeld();
        t.Tick.Release(true, t.Now);
        Assert.True(t.Tick.ReleasePending);
        Assert.True(t.Tick.AbsorbArmed);
        t.Host.FeatureOn = false;
        t.Step();
        Assert.Equal(0, t.Tick.DueAt);
        Assert.False(t.Tick.AbsorbArmed);
        Assert.False(t.Tick.ReleasePending);
        Assert.False(t.Tick.Pending);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-13")]
    public void Off_tick_clearing_release_pending_clears_quiesced_keys_and_release_owed()
    {
        var t = new TickRig();
        t.R.Engine.QuiescedKeys.Add(Boots);
        t.Tick.EnterHeld();
        t.R.Engine.QuiesceHarness(true);
        Assert.True(t.R.Engine.ReleaseOwed);
        t.Tick.Release(true, t.Now);
        t.Host.FeatureOn = false;
        t.Step();
        Assert.Empty(t.R.Engine.QuiescedKeys);
        Assert.False(t.R.Engine.ReleaseOwed);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-67")]
    [Trait("Plan", "EDGE-gear-bindings-13")]
    public void Edge_to_off_clears_worn_baseline_and_turn_on_refills_it()
    {
        var t = new TickRig();
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Settle();
        Assert.True(t.Tick.IsWorn(Shorts));
        t.Host.FeatureOn = false;
        t.Step();
        Assert.False(t.Tick.IsWorn(Shorts));
        Assert.Null(t.R.Engine.ActiveFor(Shorts));
        int writes = t.R.Port.Writes.Count;
        t.Host.FeatureOn = true;
        t.Settle();
        Assert.True(t.Tick.IsWorn(Shorts));
        Assert.True(t.R.Engine.ActiveFor(Shorts)!.OverridesOnly);
        Assert.Equal(writes, t.R.Port.Writes.Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-13")]
    [Trait("Plan", "EDGE-gear-bindings-51")]
    public void Turn_on_during_held_maps_heldFrom()
    {
        var t = new TickRig(settled: false);
        t.Host.FeatureOn = false;
        t.Step();
        t.Tick.EnterHeld();
        Assert.Equal(GearTickMode.FirstBaseline, t.Tick.HeldFrom);
        t.Host.FeatureOn = true;
        t.Step();
        Assert.Equal(GearTickMode.Held, t.Tick.Mode);
        Assert.Equal(GearTickMode.Running, t.Tick.HeldFrom);
        Assert.False(t.Tick.AbsorbArmed);
        t.Tick.Release(false, t.Now);
        Assert.Equal(GearTickMode.Running, t.Tick.Mode);
        Assert.True(t.Tick.AbsorbArmed);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-13")]
    [Trait("Plan", "EDGE-gear-bindings-7")]
    public void First_tick_with_toggle_on_is_not_an_edge()
    {
        var t = new TickRig(settled: false);
        t.Host.Wear(Shorts);
        t.Settle();
        Assert.Equal(GearTickMode.Running, t.Tick.Mode);
        // The first baseline republished the worn piece (an edge would have absorbed it instead).
        Assert.True(t.R.Engine.ActiveFor(Shorts)!.OverridesOnly);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-49")]
    public void Absorb_consumes_after_glamourer_read_without_penumbra_reads()
    {
        var t = new TickRig();
        t.Tick.OnTakeover(t.Now);
        int reads = t.PenumbraReads, state = t.Host.StateReads;
        t.Settle();
        Assert.False(t.Tick.AbsorbArmed);
        Assert.True(t.Host.StateReads > state);
        Assert.Equal(reads, t.PenumbraReads);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-49")]
    public void Penumbra_give_up_never_leaves_absorb_armed()
    {
        var t = new TickRig();
        t.R.Port.CollectionUnreadable = true;
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Tick.OnTakeover(t.Now);
        t.Settle(60);
        Assert.False(t.Tick.AbsorbArmed);
        Assert.Equal(0, t.Tick.DueAt);

        var u = new TickRig();
        u.R.Port.CollectionUnreadable = true;
        u.Host.Wear(Shorts);
        u.Trigger();
        u.Settle(60);
        Assert.Equal(0, u.Tick.DueAt);
        Assert.False(u.Tick.AbsorbArmed);
        Assert.Contains(u.R.Lines("Warning"), l => l.Contains("Penumbra isn't answering; this change is skipped"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-52")]
    public void Release_work_reads_penumbra_only_for_not_worn_active_piece()
    {
        // Nothing active: no Penumbra read.
        var a = new TickRig();
        a.Tick.EnterHeld();
        a.R.Engine.QuiesceHarness(true);
        int reads = a.PenumbraReads;
        a.Tick.Release(true, a.Now);
        a.Settle();
        Assert.Equal(reads, a.R.Port.SettingsReads + a.R.Port.SettingReads + a.R.Port.CollectionReads + a.R.Port.DiscoveryReads);
        Assert.False(a.Tick.ReleasePending);

        // An active piece no longer worn: read once, after the latch.
        var b = new TickRig();
        b.Host.Wear(Shorts);
        b.Trigger();
        b.Settle();
        b.Tick.EnterHeld();
        b.R.Engine.QuiesceHarness(true);
        b.Host.TakeOff(Shorts);
        int settings = b.R.Port.SettingsReads;
        b.Tick.Release(true, b.Now);
        b.Settle();
        Assert.Equal(settings + 1, b.R.Port.SettingsReads);
        Assert.False(b.R.Engine.Ledger.ContainsKey("M"));
        Assert.Equal(1, b.R.M().Priority);

        // An outage: retried with Pending true until gave-up.
        var c = new TickRig();
        c.Host.Wear(Shorts);
        c.Trigger();
        c.Settle();
        c.Tick.EnterHeld();
        c.R.Engine.QuiesceHarness(true);
        c.Host.TakeOff(Shorts);
        c.R.Port.SettingsUnreadable = true;
        c.Tick.Release(true, c.Now);
        c.Step(); c.Step();
        Assert.True(c.Tick.Pending);
        Assert.True(c.Tick.ReleasePending);
        c.Settle(60);
        Assert.False(c.Tick.ReleasePending);
        Assert.False(c.R.Engine.ReleaseOwed);
        Assert.Contains(c.R.Lines("Warning"), l => l.Contains("release work gave up"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-51")]
    public void Release_returns_to_the_mode_held_replaced()
    {
        var t = new TickRig(settled: false);
        t.Tick.EnterHeld();
        t.Tick.Release(true, t.Now);
        Assert.Equal(GearTickMode.FirstBaseline, t.Tick.Mode);
        var u = new TickRig();
        u.Tick.EnterHeld();
        u.Tick.Release(true, u.Now);
        Assert.Equal(GearTickMode.Running, u.Tick.Mode);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-51")]
    public void Release_when_not_held_does_nothing()
    {
        var t = new TickRig();
        t.Tick.Release(true, t.Now);
        Assert.False(t.Tick.ReleasePending);
        Assert.False(t.Tick.AbsorbArmed);
        Assert.Equal(0, t.Tick.DueAt);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-51")]
    public void Release_with_feature_off_clears_harness_state()
    {
        var t = new TickRig();
        t.Tick.EnterHeld();
        t.R.Engine.QuiesceHarness(true);
        t.R.Engine.QuiescedKeys.Add(Boots);
        t.Host.FeatureOn = false;
        t.Tick.Release(true, t.Now);
        Assert.False(t.R.Engine.ReleaseOwed);
        Assert.Empty(t.R.Engine.QuiescedKeys);
        Assert.False(t.Tick.ReleasePending);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-51")]
    [Trait("Plan", "EDGE-gear-bindings-66")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Release_false_arms_absorb_only_and_keeps_release_owed()
    {
        var t = new TickRig();
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Settle();
        t.Tick.EnterHeld();
        t.R.Engine.QuiesceHarness(true);
        t.Host.TakeOff(Shorts);
        t.Tick.Release(false, t.Now);
        Assert.True(t.Tick.AbsorbArmed);
        Assert.False(t.Tick.ReleasePending);
        t.Settle();
        Assert.True(t.R.Engine.ReleaseOwed);
        Assert.NotNull(t.R.Engine.ActiveFor(Shorts));   // not put back: the work waits

        t.Tick.EnterHeld();
        t.R.Engine.QuiesceHarness(true);
        t.Tick.Release(true, t.Now);
        t.Settle();
        Assert.False(t.R.Engine.ReleaseOwed);
        Assert.Null(t.R.Engine.ActiveFor(Shorts));
        Assert.Equal(1, t.R.M().Priority);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-51")]
    [Trait("Plan", "EDGE-gear-bindings-64")]
    public void Off_thread_release_and_end_requests_apply_on_next_tick()
    {
        var t = new TickRig();
        t.Tick.EnterHeld();
        t.Tick.RequestRelease(true);
        Assert.Equal(GearTickMode.Held, t.Tick.Mode);
        t.Step();
        Assert.Equal(GearTickMode.Running, t.Tick.Mode);

        var u = new TickRig();
        u.R.Port.FakeObserver = new FakeGearObserver { Recording = true };
        u.Host.Wear(Shorts);
        u.Trigger();
        u.Settle();
        Assert.True(u.R.Engine.HasSnapshot);
        u.Tick.EnterHeld();
        u.Tick.RequestEnd();
        u.Step();
        Assert.Equal(GearTickMode.Running, u.Tick.Mode);
        Assert.False(u.R.Engine.HasSnapshot);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-64")]
    public void End_harness_with_release_pending_keeps_quiesced_keys_for_release_work()
    {
        var t = new TickRig();
        t.R.Bind(Boots, Mod("N", true, 2));
        t.R.Port.Mod("N");
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Settle();
        t.R.Port.FakeObserver = new FakeGearObserver { Recording = true };
        t.Host.Wear(Boots);
        t.Trigger();
        t.Settle();
        t.R.Port.FakeObserver.Recording = false;

        t.Tick.EnterHeld();
        t.R.Engine.QuiesceHarness(true);           // boots are a session piece: quiesced
        t.Host.TakeOff(Shorts);                    // and the shorts are no longer worn
        t.Tick.Release(true, t.Now);
        t.Tick.EndHarness(t.Now);
        Assert.Contains(Boots, t.R.Engine.QuiescedKeys);
        Assert.True(t.R.Engine.ReleaseOwed);
        t.Settle();
        Assert.True(t.R.Engine.ActiveFor(Boots)!.OverridesOnly);
        Assert.Null(t.R.Engine.ActiveFor(Shorts));
        Assert.Equal(1, t.R.M().Priority);

        var u = new TickRig();
        u.R.Engine.QuiescedKeys.Add(Boots);
        u.Tick.EndHarness(u.Now);
        Assert.Empty(u.R.Engine.QuiescedKeys);
        Assert.False(u.R.Engine.ReleaseOwed);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-44")]
    public void Feature_off_clears_due_and_is_not_pending()
    {
        var t = new TickRig();
        t.Trigger();
        Assert.True(t.Tick.Pending);
        t.Host.FeatureOn = false;
        Assert.False(t.Tick.Pending);
        t.Step();
        Assert.Equal(0, t.Tick.DueAt);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-37")]
    public void Logout_waits_for_departure_then_first_baseline()
    {
        var t = new TickRig();
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Settle();
        Assert.NotNull(t.R.Engine.ActiveFor(Shorts));
        int writes = t.R.Port.Writes.Count;
        t.Tick.OnLogout(t.Now);
        Assert.Empty(t.R.Engine.Active);
        Assert.Equal(writes, t.R.Port.Writes.Count);
        t.Settle();
        Assert.Equal(GearTickMode.AwaitingDeparture, t.Tick.Mode);
        t.Host.PlayerPresent = false;
        t.Step();
        Assert.Equal(GearTickMode.FirstBaseline, t.Tick.Mode);
        t.Host.PlayerPresent = true;
        t.Settle();
        Assert.Equal(GearTickMode.Running, t.Tick.Mode);
        Assert.True(t.R.Engine.ActiveFor(Shorts)!.OverridesOnly);

        // Bounded: the character never leaves.
        var u = new TickRig();
        u.Tick.OnLogout(u.Now);
        u.Now += GearBindingTick.DepartureTimeoutMs;
        u.Step();
        Assert.Equal(GearTickMode.FirstBaseline, u.Tick.Mode);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-7")]
    public void First_baseline_republishes_only_without_active_design()
    {
        var t = new TickRig(settled: false);
        t.Host.Wear(Shorts);
        t.Host.DesignActive = true;
        t.Settle();
        Assert.Equal(GearTickMode.Running, t.Tick.Mode);
        Assert.Empty(t.R.Engine.Active);

        var u = new TickRig(settled: false);
        u.Host.Wear(Shorts);
        u.Settle();
        Assert.True(u.R.Engine.ActiveFor(Shorts)!.OverridesOnly);
        Assert.Empty(u.R.Port.Writes);
        Assert.Contains(u.R.Lines(), l => l.Contains("already worn") && l.Contains("Legs legs"));

        var w = new TickRig(settled: false);
        w.Host.BootRestoreArmed = true;
        w.Host.Wear(Shorts);
        w.Settle();
        Assert.Equal(GearTickMode.FirstBaseline, w.Tick.Mode);
        w.Host.BootRestoreArmed = false;
        w.Settle();
        Assert.Equal(GearTickMode.Running, w.Tick.Mode);
    }

    /// <summary>Bind to All waits for the worn pieces' colours, and never for ones that aren't coming.</summary>
    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-19")]
    public void Baselining_ends_with_the_baseline_or_when_it_gives_up()
    {
        var t = new TickRig(settled: false);
        t.Host.Wear(Shorts);
        Assert.True(t.Tick.Baselining);
        t.Host.FeatureOn = false;
        Assert.False(t.Tick.Baselining);
        t.Host.FeatureOn = true;
        t.Settle();
        Assert.False(t.Tick.Baselining);

        var u = new TickRig(settled: false);
        u.Host.Wear(Shorts);
        u.R.Port.SettingsUnreadable = true;
        for (int i = 0; i < 40 && u.Tick.Baselining; i++) u.Settle();
        Assert.Equal(GearTickMode.FirstBaseline, u.Tick.Mode);
        Assert.False(u.Tick.Baselining);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-23")]
    public void Empty_diff_reads_no_mods_or_settings()
    {
        var t = new TickRig();
        int reads = t.PenumbraReads;
        t.Trigger();
        t.Settle();
        Assert.Equal(reads, t.PenumbraReads);
        Assert.Equal(0, t.Tick.DueAt);

        // An unbound piece going on reads nothing either.
        t.Host.Wear(Boots);
        t.Trigger();
        t.Settle();
        Assert.Equal(reads, t.PenumbraReads);
        Assert.True(t.Tick.IsWorn(Boots));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-35")]
    public void Tick_holds_during_automation_window()
    {
        var t = new TickRig();
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Host.MsSinceForeignReapply = 100;
        t.Step();
        Assert.Null(t.R.Engine.ActiveFor(Shorts));
        Assert.NotEqual(0, t.Tick.DueAt);
        t.Host.MsSinceForeignReapply = -1;
        t.Settle();
        Assert.NotNull(t.R.Engine.ActiveFor(Shorts));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-56")]
    public void Tick_first_deferral_is_held_not_capped()
    {
        var t = new TickRig();
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Host.MsSinceForeignReapply = 100;
        t.Step();
        Assert.Null(t.R.Engine.ActiveFor(Shorts));
        Assert.DoesNotContain(t.R.Lines(), l => l.Contains("automation hold capped"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-56")]
    public void Tick_caps_automation_hold_and_logs_once()
    {
        var t = new TickRig();
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Host.MsSinceForeignReapply = 100;   // automation keeps reapplying
        for (int i = 0; i < 20; i++) t.Step(500);
        Assert.NotNull(t.R.Engine.ActiveFor(Shorts));
        Assert.Single(t.R.Lines(), l => l.Contains("automation hold capped at 5 s"));
    }
}
