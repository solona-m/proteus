using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NSubstitute;
using Proteus.Services;
using Proteus.TestHarness;
using Xunit;
using static Proteus.Tests.GearRig;

namespace Proteus.Tests.TestHarness;

/// <summary>
/// The real gear-binding engine, tick and harness core under a harness fixture's fake game (D16, D23, D24, D28): the
/// fake game's permanent settings are the engine's fake port, the real <see cref="HarnessGearWriteObserver"/> is
/// installed as <c>HarnessHost.Start</c> does, and what Glamourer says is worn feeds the tick through
/// <see cref="SyncWorn"/>. Every engine and tick call runs on the fake framework thread.
/// </summary>
internal sealed class GearHarnessRig
{
    public readonly HarnessFixture Fx;
    public readonly GearRig R = new GearRig().WithM();
    public readonly FakeTickHost Host = new();
    public readonly GearBindingTick Tick;
    public readonly GearBindingHarness H;
    public bool Config;
    public bool? Over;
    public long Now = 10_000;

    public FakeGame Game => Fx.Game;
    public HarnessChanges C => Fx.Changes;

    public GearHarnessRig(HarnessFixture fx, bool configOn = true)
    {
        Fx = fx;
        Config = configOn;
        Host.FeatureOn = configOn;
        Tick = new GearBindingTick(R.Engine, Host, R.Log, DesignBindingService.AutomationPairWindowMs);
        H = new GearBindingHarness(R.Engine, Tick, () => Over ?? Config, () => Config, () => Over,
                                   v => { Over = v; Host.FeatureOn = Over ?? Config; }, () => Now);
        var g = fx.Game;
        g.GearHarness = H;
        g.InstallObserver = o => R.Port.RealObserver = o;
        g.Collection = R.Port.Coll;
        g.Proteus.Add("M");
        g.PermanentSource = () => R.Port.Mods.Keys.ToDictionary(m => m, m => ToPermanent(R.Port.State(m)), StringComparer.OrdinalIgnoreCase);
        g.PermanentSink = (mod, s) =>
        {
            if (s.Own)
                R.Port.Own[mod] = new FakeGearPort.Setting
                {
                    Enabled = s.Enabled, Priority = s.Priority,
                    Options = s.Options.ToDictionary(kv => kv.Key, kv => kv.Value.ToList(), StringComparer.Ordinal),
                };
            else R.Port.Own.Remove(mod);
            return null;
        };
        // As HarnessHost.Start does.
        g.GearWriteObserver = new HarnessGearWriteObserver(fx.Changes);
        Settle();   // the first baseline
    }

    public static PermanentSetting ToPermanent(ModSettingState s)
        => s.Inherits && s.Options.Count == 0 && !s.Enabled && s.Priority == 0
            ? PermanentSetting.Inherits
            : new PermanentSetting(s.Enabled, s.Priority,
                                   s.Options.ToDictionary(kv => kv.Key, kv => kv.Value.ToList(), StringComparer.Ordinal), !s.Inherits);

    /// <summary>Glamourer's worn gear into the tick's host, as Glamourer's events would report it.</summary>
    public void SyncWorn()
    {
        foreach (var (slot, worn) in Game.Gear) Host.Wearing[slot] = worn.Item;
    }

    /// <summary>A gear change and its settle: sync what is worn, trigger, and tick until nothing is due.</summary>
    public void Settle(int maxTicks = 40)
    {
        Trigger();
        Ticks(maxTicks);
    }

    /// <summary>Sync and trigger only: the settle is left due.</summary>
    public void Trigger()
    {
        SyncWorn();
        Fx.Dispatcher.Run(() => Tick.Trigger(Now));
    }

    /// <summary>Tick until nothing is due (bounded), without a new trigger: the release work and absorbs.</summary>
    public void Ticks(int maxTicks = 40)
    {
        SyncWorn();
        for (int i = 0; i < maxTicks; i++)
        {
            Now += 600;
            Fx.Dispatcher.Run(() => Tick.Tick(Now));
            if (Tick.DueAt == 0 && i > 0) break;
        }
    }

    /// <summary>The player (not the harness) wears an item in a slot, and it settles.</summary>
    public void PlayerWears(string slot, ulong item)
    {
        Game.Gear[slot] = new Worn(item, 0, 0);
        Settle();
    }

    public ChangeResult Equip(string slot, ulong item) => Fx.Dispatcher.Run(() => C.Equip(slot, item, null, nothing: item == 0));
    public PutBackReport PutBack() => Fx.Dispatcher.Run(() => C.PutBack());

    public ModSettingState M => R.Port.State("M");

    public static bool Same(ModSettingState a, ModSettingState b) => ModSettingState.Equivalent(a, b);

    /// <summary>Shorts (Legs 100) bound with M on at priority 5, G1 b; boots (Feet 200) with M on at priority 7, G1 c.</summary>
    public void BindShortsAndBoots()
    {
        R.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
        R.Bind(Boots, Mod("M", true, 7, ("G1", ["c"])));
    }

    /// <summary>Before the session: the player wears the shorts, which take M (Original → A).</summary>
    public (ModSettingState Original, ModSettingState A) ShortsOwnM()
    {
        var o = M;
        PlayerWears("Legs", Shorts.ItemId);
        return (o, M);
    }
}

/// <summary>The gear-binding half of the harness's session changes (D16, D23, D24, D28, D31), headless.</summary>
[Collection(HarnessTimingCollection.Name)]
public class HarnessGearBindingsTests : IDisposable
{
    private readonly HarnessFixture fx = new();
    private FakeGame Game => fx.Game;
    private HarnessChanges C => fx.Changes;
    private HarnessBindings B => fx.Changes.Bindings;

    private string SessionDir => Path.Combine(fx.Temp.Path, "config", "test-harness", "backups", "session-a");
    private string RecordPath => Path.Combine(SessionDir, "binding.json");

    public void Dispose() => fx.Dispose();

    private ChangeResult Run(Func<ChangeResult> f) => fx.Dispatcher.Run(f);

    // ── override and session bindings ───────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Enabled_override_records_first_and_put_back_restores()
    {
        var rig = new GearHarnessRig(fx, configOn: false);
        var r = Run(() => B.GearSet(true));
        Assert.Equal(200, r.Status);
        Assert.True(File.Exists(RecordPath));
        Assert.True(rig.Over);
        Assert.Equal(false, ((Dictionary<string, object?>)r.Body!)["before"]);
        Assert.True(B.HasSession);

        var report = rig.PutBack();
        Assert.Null(rig.Over);
        Assert.Equal("restored", report.GearBinding.Override);
        Assert.True(report.GearBinding.Quiesced);
        Assert.Equal("armed", report.GearBinding.Release);
        Assert.False(B.HasSession);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Session_bind_unbind_and_not_session_refusal()
    {
        var rig = new GearHarnessRig(fx);
        var bound = Run(() => B.GearBind("Legs", ["M"], false));
        Assert.Equal(200, bound.Status);
        Assert.Equal(1, rig.H.SessionBindings);
        Assert.Contains(rig.R.Store.All, b => b.Session && b.Slot == "Legs" && b.ItemId == Game.Gear["Legs"].Item);
        // Never saved.
        Assert.DoesNotContain("Legs", rig.R.Store.Serialize());

        var unbound = Run(() => B.GearUnbind("Legs"));
        Assert.Equal(200, unbound.Status);
        Assert.Equal(new GearUnbound("Legs", Game.Gear["Legs"].Item), unbound.Body);
        Assert.Equal(0, rig.H.SessionBindings);
        Assert.Equal("not-session", Run(() => B.GearUnbind("Legs")).Code);

        // A saved binding is never unbound by the harness.
        rig.R.Bind(new GearKey("Feet", Game.Gear["Feet"].Item), Mod("M", true, 3));
        var saved = Run(() => B.GearUnbind("Feet"));
        Assert.Equal((409, "not-session"), (saved.Status, saved.Code));
        Assert.Contains(rig.R.Store.All, b => b.Slot == "Feet" && !b.Session);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Record_failed_refuses_change()
    {
        var rig = new GearHarnessRig(fx);
        Directory.CreateDirectory(Path.GetDirectoryName(SessionDir)!);
        File.WriteAllText(SessionDir, "in the way");
        Assert.Equal((503, "record-failed"), (Run(() => B.GearSet(true)).Status, Run(() => B.GearSet(true)).Code));
        Assert.Null(rig.Over);
        Assert.Equal("record-failed", Run(() => B.GearBind("Legs", ["M"], false)).Code);
        Assert.Equal(0, rig.H.SessionBindings);
        Assert.False(B.HasSession);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void HasSession_counts_gear_override_and_session_bindings()
    {
        var rig = new GearHarnessRig(fx);
        Assert.False(B.HasSession);
        Run(() => B.GearBind("Legs", ["M"], false));
        Assert.True(B.HasSession);
        Assert.False(C.Empty);
        rig.PutBack();
        Assert.False(B.HasSession);
        Assert.True(C.Empty);
        Assert.Equal(0, rig.H.SessionBindings);

        Run(() => B.GearSet(false));
        Assert.True(B.HasSession);
        Assert.Contains("gear-binding session state", B.Leftovers());
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-67")]
    public void Session_bind_while_off_changes_only_the_store()
    {
        var rig = new GearHarnessRig(fx, configOn: false);
        int writes = rig.R.Port.Writes.Count;
        Assert.Equal(200, Run(() => B.GearBind("Legs", ["M"], false)).Status);
        Assert.Equal(1, rig.H.SessionBindings);
        Assert.Equal(writes, rig.R.Port.Writes.Count);
        Assert.Empty(rig.R.Engine.Active);
        Assert.Empty(rig.R.Engine.Ledger);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-55")]
    public void Bind_on_slot_holding_nothing_id_is_slot_empty()
    {
        var rig = new GearHarnessRig(fx);
        foreach (var nothing in new ulong[] { 0, GlamourerItemIds.NothingIdLow, GlamourerItemIds.NothingIdHigh })
        {
            Game.Gear["Legs"] = new Worn(nothing, 0, 0);
            var r = Run(() => B.GearBind("Legs", ["M"], false));
            Assert.Equal((404, "slot-empty"), (r.Status, r.Code));
        }
        Assert.Equal(0, rig.H.SessionBindings);
        Assert.False(B.HasRecord);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-36")]
    public void Session_bind_on_stored_key_is_refused_and_stored_binding_survives_save_and_put_back()
    {
        var rig = new GearHarnessRig(fx);
        var worn = new GearKey("Legs", Game.Gear["Legs"].Item);
        rig.R.Bind(worn, Mod("M", true, 3, ("G1", ["c"])));
        string saved = rig.R.Store.Serialize();

        var r = Run(() => B.GearBind("Legs", ["M"], true));
        Assert.Equal((409, "stored-binding"), (r.Status, r.Code));
        Assert.Equal(saved, rig.R.Store.Serialize());
        Assert.False(B.HasRecord);   // the refused bind's own record went with it
        Assert.False(B.HasSession);

        rig.PutBack();
        Assert.Equal(saved, rig.R.Store.Serialize());
        var kept = Assert.Single(rig.R.Store.All);
        Assert.False(kept.Session);
    }

    // ── the observer ────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-41")]
    public void Gear_write_with_nothing_recorded_is_not_recorded()
    {
        var rig = new GearHarnessRig(fx);
        rig.BindShortsAndBoots();
        var (_, a) = rig.ShortsOwnM();
        Assert.Equal(5, a.Priority);
        Assert.True(C.Empty);
        Assert.False(B.HasSession);
        Assert.False(B.GearWritesRecorded);
        Assert.False(File.Exists(RecordPath));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-41")]
    public void Gear_write_while_recorded_uses_external_permanent_and_marks_gear_written()
    {
        var rig = new GearHarnessRig(fx);
        rig.BindShortsAndBoots();
        var o = rig.M;
        // Something recorded: a hold-free equip in another slot.
        Assert.Equal(200, rig.Equip("Hands", 777).Status);
        rig.PlayerWears("Legs", Shorts.ItemId);   // the shorts settle while the session records

        Assert.True(B.GearWritesRecorded);
        Assert.Equal(1, B.GearWrittenRecordedCount);
        Assert.True(File.Exists(RecordPath));
        // The observer read Before (Original) and noted the write: put-back restores it.
        var report = rig.PutBack();
        var perm = Assert.Single(report.Binding!.Permanent);
        Assert.Equal(("M", "restored"), (perm.Name, perm.Result));
        Assert.Equal("armed", report.GearBinding.Release);
        Assert.False(B.GearWritesRecorded);
        Assert.True(GearHarnessRig.Same(o, rig.M) || rig.M.Priority == 5);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-41")]
    public void Refused_record_skips_the_write_and_leaves_the_ledger()
    {
        var rig = new GearHarnessRig(fx);
        rig.BindShortsAndBoots();
        var o = rig.M;
        Assert.Equal(200, rig.Equip("Hands", 777).Status);
        Game.PermanentReadable = false;   // the observer's Before read fails: penumbra-unavailable
        rig.PlayerWears("Legs", Shorts.ItemId);
        Assert.True(GearHarnessRig.Same(o, rig.M));
        Assert.Empty(rig.R.Engine.Ledger);
        Game.PermanentReadable = true;
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-43")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Harness_equip_of_bound_piece_records_gear_write_without_gear_binding_call()
    {
        var rig = new GearHarnessRig(fx);
        rig.BindShortsAndBoots();
        var o = rig.M;
        Assert.Equal(200, rig.Equip("Legs", Shorts.ItemId).Status);
        Assert.True(File.Exists(RecordPath));      // recorded first: the binding exists and gear bindings are on
        rig.Settle();
        Assert.Equal(5, rig.M.Priority);
        Assert.Contains("M (permanent)", B.Leftovers());
        Assert.DoesNotContain(Game.Order, o2 => o2.StartsWith(nameof(IHarnessGame.GearBindingBind)));

        var report = rig.PutBack();
        Assert.Equal("restored", Assert.Single(report.Binding!.Permanent).Result);
        rig.Ticks();
        Assert.True(GearHarnessRig.Same(o, rig.M));
        Assert.Empty(rig.R.Engine.Ledger);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-44")]
    public void Gear_off_triggers_keep_quiet_and_enable_is_not_busy()
    {
        var rig = new GearHarnessRig(fx, configOn: false);
        for (int i = 0; i < 3; i++) rig.Trigger();
        Assert.False(rig.H.Pending);
        Assert.True(fx.Dispatcher.Run(B.Quiet));
        var r = Run(() => C.GearGate(false) ?? B.GearSet(true));
        Assert.Equal(200, r.Status);
    }

    // ── put-back ────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-32")]
    public void Equip_with_gear_bindings_on_records_first()
    {
        var rig = new GearHarnessRig(fx);
        Assert.Equal(200, rig.Equip("Hands", 777).Status);
        Assert.False(File.Exists(RecordPath));   // no binding: nothing to record first

        rig.BindShortsAndBoots();
        var order = Game.Order.Count;
        Assert.Equal(200, rig.Equip("Legs", Shorts.ItemId).Status);
        Assert.True(File.Exists(RecordPath));
        var calls = Game.Order.Skip(order).Select(o => o.Split('@')[0]).ToList();
        Assert.True(calls.IndexOf(nameof(IHarnessGame.PermanentSettings)) < calls.IndexOf(nameof(IHarnessGame.SetGear)));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-32")]
    public void Put_back_quiesces_before_holds_and_gear()
    {
        var rig = new GearHarnessRig(fx);
        rig.BindShortsAndBoots();
        rig.Equip("Legs", Shorts.ItemId);
        rig.Settle();
        int from = Game.Order.Count;
        rig.PutBack();
        var calls = Game.Order.Skip(from).Select(o => o.Split('@')[0]).ToList();
        int quiesce = calls.IndexOf(nameof(IHarnessGame.GearBindingQuiesce));
        Assert.True(quiesce >= 0);
        Assert.True(quiesce < calls.IndexOf(nameof(IHarnessGame.SetGear)));
        Assert.True(calls.LastIndexOf(nameof(IHarnessGame.GearBindingRelease)) > calls.LastIndexOf(nameof(IHarnessGame.WritePermanent)));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-32")]
    public void Put_back_with_pending_settle_quiesces_not_busy()
    {
        var rig = new GearHarnessRig(fx);
        rig.BindShortsAndBoots();
        var o = rig.M;
        rig.Equip("Legs", Shorts.ItemId);
        rig.Trigger();
        Assert.True(rig.H.Pending);
        // Through the router's own busy check: a due settle never makes put-back answer busy.
        Assert.True(fx.Dispatcher.Run(() => !B.Quiet()));
        var report = rig.PutBack();
        Assert.True(report.GearBinding.Quiesced);
        Assert.NotEqual(GearTickMode.Held, rig.Tick.Mode);
        rig.Ticks();
        // Nothing was re-applied: the shorts came off again in the gear put-back, and their equip was never settled.
        Assert.True(GearHarnessRig.Same(o, rig.M));
        Assert.Empty(rig.R.Engine.Active);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-32")]
    public void Gear_permanent_writes_are_put_back_when_still_as_left()
    {
        var rig = new GearHarnessRig(fx);
        rig.BindShortsAndBoots();
        var o = rig.M;
        rig.Equip("Legs", Shorts.ItemId);
        rig.Settle();
        rig.R.PlayerSets("M", s => s.Priority = 42);   // changed since the harness left it
        var report = rig.PutBack();
        Assert.Equal("changed", Assert.Single(report.Binding!.Permanent).Result);
        Assert.Equal(42, rig.M.Priority);
        Assert.False(GearHarnessRig.Same(o, rig.M));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-32")]
    public void Put_back_releases_with_absorb()
    {
        var rig = new GearHarnessRig(fx);
        rig.BindShortsAndBoots();
        rig.Equip("Legs", Shorts.ItemId);
        rig.Settle();
        rig.PutBack();
        Assert.Equal(GearTickMode.Running, rig.Tick.Mode);
        Assert.True(rig.Tick.AbsorbArmed);
        Assert.True(rig.Tick.ReleasePending);
        rig.Ticks();
        Assert.False(rig.Tick.AbsorbArmed);
        Assert.Equal("absorbed-put-back", rig.R.Engine.LastDecision?.Outcome);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-32")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Put_back_answers_gearBinding_beside_binding()
    {
        var rig = new GearHarnessRig(fx);
        rig.BindShortsAndBoots();
        rig.Equip("Legs", Shorts.ItemId);
        rig.Settle();
        var report = rig.PutBack();
        Assert.NotNull(report.Binding);
        Assert.Equal(("armed", true), (report.GearBinding.Release, report.GearBinding.Quiesced));

        // Nothing recorded, no harness state left: the guard skips the quiesce.
        rig.Ticks();
        var idle = rig.PutBack();
        Assert.Equal(("none", false), (idle.GearBinding.Release, idle.GearBinding.Quiesced));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-46")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Pre_session_application_untouched_keeps_record_after_put_back()
    {
        var rig = new GearHarnessRig(fx);
        rig.BindShortsAndBoots();
        var (o, a) = rig.ShortsOwnM();
        int writes = rig.R.Port.Writes.Count;

        Assert.Equal(200, rig.Equip("Hands", 777).Status);      // a session equip of an unbound piece
        Run(() => B.GearBind("Feet", ["M"], false));             // and a session binding, unworn
        rig.Settle();
        var report = rig.PutBack();
        Assert.Equal(1, report.GearBinding.SessionBindings);
        rig.Ticks();

        Assert.Equal(writes, rig.R.Port.Writes.Count);
        Assert.True(GearHarnessRig.Same(a, rig.M));
        Assert.NotNull(rig.R.Engine.ActiveFor(Shorts));
        Assert.True(rig.R.Engine.Ledger.ContainsKey("M"));

        // A later real unequip puts M back.
        rig.PlayerWears("Legs", 1003);
        Assert.True(GearHarnessRig.Same(o, rig.M));
    }

    // ── real-engine scenarios ───────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-46")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Ownership_moved_to_session_piece_is_rolled_back_and_ends_at_original()
    {
        var rig = new GearHarnessRig(fx);
        rig.BindShortsAndBoots();
        var (o, a) = rig.ShortsOwnM();

        rig.Equip("Feet", Boots.ItemId);
        rig.Settle();
        Assert.Equal(7, rig.M.Priority);                        // the boots took M
        rig.Equip("Legs", 0);
        rig.Settle();
        Assert.Equal(7, rig.M.Priority);                        // the shorts weren't the owner: no write

        var report = rig.PutBack();
        Assert.True(report.GearBinding.RolledBack);
        Assert.True(GearHarnessRig.Same(a, rig.M));             // the binding put-back
        rig.Ticks();
        Assert.Equal(Shorts.ItemId, Game.Gear["Legs"].Item);    // the gear put-back re-equipped the shorts
        Assert.True(GearHarnessRig.Same(a, rig.M));
        Assert.NotNull(rig.R.Engine.ActiveFor(Shorts));

        rig.PlayerWears("Legs", 1003);
        Assert.True(GearHarnessRig.Same(o, rig.M));
        int writes = rig.R.Port.Writes.Count;
        var again = rig.PutBack();
        rig.Ticks();
        Assert.Equal(writes, rig.R.Port.Writes.Count);
        Assert.False(again.GearBinding.Quiesced);
    }

    /// <summary>The shorts, owning M before the session, are taken off by the harness; the player then wears something
    /// else in Legs, so the gear put-back answers changed.</summary>
    private (GearHarnessRig Rig, ModSettingState O, ModSettingState A) ShortsTakenOff(bool settle)
    {
        var rig = new GearHarnessRig(fx);
        rig.BindShortsAndBoots();
        var (o, a) = rig.ShortsOwnM();
        rig.Equip("Legs", 0);
        if (settle) rig.Settle();
        else rig.Trigger();
        Game.Gear["Legs"] = new Worn(1003, 0, 0);
        if (settle) rig.Settle();
        return (rig, o, a);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-52")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Pre_session_shorts_taken_off_by_harness_are_put_back_at_release()
    {
        var (rig, o, a) = ShortsTakenOff(settle: true);
        Assert.True(GearHarnessRig.Same(o, rig.M));     // the departure wrote Original (recorded)

        var report = rig.PutBack();
        Assert.Equal("changed", Assert.Single(report.Gear).Result);
        Assert.True(report.GearBinding.RolledBack);
        Assert.True(GearHarnessRig.Same(a, rig.M));     // the binding put-back
        rig.Ticks();
        Assert.True(GearHarnessRig.Same(o, rig.M));     // the release work, unrecorded
        Assert.True(C.Empty);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-52")]
    public void Pre_session_piece_unequipped_with_settle_pending_is_put_back_at_release()
    {
        var (rig, o, a) = ShortsTakenOff(settle: false);
        Assert.True(GearHarnessRig.Same(a, rig.M));
        var report = rig.PutBack();
        Assert.False(report.GearBinding.RolledBack);
        rig.Ticks();
        Assert.True(GearHarnessRig.Same(o, rig.M));
        Assert.Contains(rig.R.Engine.LastDecision!.Released, r => r.Key == Shorts && r.From == "active");
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-51")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Thrown_put_back_then_retry_with_empty_record_settles_release()
    {
        var (rig, o, _) = ShortsTakenOff(settle: false);
        Game.SweepAnswer = (_, _) => "Success";       // the sweep asks for a redraw…
        Game.RequestRedrawThrows = true;              // …which throws after the gear loop
        Assert.Throws<InvalidOperationException>(() => rig.PutBack());
        Assert.True(rig.R.Engine.ReleaseOwed);
        Assert.False(rig.Tick.ReleasePending);
        Assert.NotEqual(GearTickMode.Held, rig.Tick.Mode);

        Assert.True(C.Empty);
        var retry = rig.PutBack();
        Assert.True(retry.GearBinding.Quiesced);
        Assert.Equal("armed", retry.GearBinding.Release);
        rig.Ticks();
        Assert.True(GearHarnessRig.Same(o, rig.M));
        Assert.False(rig.R.Engine.ReleaseOwed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Plan", "EDGE-gear-bindings-68")]
    [Trait("Plan", "AC-gear-bindings-3")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Bound_design_takeover_during_session_ends_pre_session_records(bool designStillActive)
    {
        var rig = new GearHarnessRig(fx);
        rig.BindShortsAndBoots();
        var (_, a) = rig.ShortsOwnM();
        var design = Guid.Parse("dddddddd-0000-0000-0000-000000000009");
        Game.DesignNames[design] = "Bound Look";
        Game.GlamourerNow = FakeGame.GlamState(("Legs", Shorts.ItemId));
        Game.ApplyEffects[design] = () =>
        {
            Game.GlamourerNow = FakeGame.GlamState(("Legs", 555));
            Game.Gear["Legs"] = new Worn(555, 0, 0);
            rig.R.Port.Set("M", true, 9, ("G1", ["c"]));                  // the design's restore writes M = D
        };
        Game.AfterRestore = () => Game.Gear["Legs"] = new Worn(Shorts.ItemId, 0, 0);

        var (error, pending) = fx.Dispatcher.Run(() => B.BeginApply(design, false, C.EquipsRecorded));
        Assert.Null(error);
        fx.Dispatcher.Run(() => rig.Tick.OnTakeover(rig.Now));          // after ApplyDesign returns, as AdoptOverrides does
        Assert.Equal(200, fx.Dispatcher.Run(() => B.FinishApply(pending!, settled: true)).Status);
        Assert.False(rig.R.Engine.HasSnapshot);
        Assert.Equal(0, rig.R.Engine.SnapshotLedgerCount);
        Assert.Empty(rig.R.Engine.Active);
        Assert.Empty(rig.R.Engine.Ledger);
        rig.R.Log.Received(1).Information(Arg.Is<string>(s => s.Contains("took over during a harness session")), Arg.Any<object[]>());
        rig.Ticks();                                                      // the takeover's absorb
        Assert.Equal(9, rig.M.Priority);

        rig.Host.DesignActive = designStillActive;
        int writes = rig.R.Port.Writes.Count;
        var report = rig.PutBack();
        Assert.Equal("restored", report.Binding!.Glamourer);
        Assert.True(GearHarnessRig.Same(a, rig.M));
        Assert.Equal((false, 0), (report.GearBinding.RolledBack, report.GearBinding.Kept));
        rig.Ticks();
        Assert.Equal(writes, rig.R.Port.Writes.Count);
        Assert.Empty(rig.R.Engine.LastDecision?.Released ?? []);
        Assert.True(GearHarnessRig.Same(a, rig.M));
        Assert.Empty(rig.R.Engine.Ledger);
        Assert.Null(rig.R.Engine.ActiveFor(Shorts));

        // The truthful limit: the shorts' unequip writes nothing; Original isn't recovered.
        rig.Host.DesignActive = false;
        rig.PlayerWears("Legs", 1003);
        Assert.Equal(writes, rig.R.Port.Writes.Count);
        Assert.True(GearHarnessRig.Same(a, rig.M));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-66")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Permanent_restore_unavailable_then_retry_ends_at_original()
    {
        var (rig, o, a) = ShortsTakenOff(settle: true);
        Game.PermanentReadable = false;
        var first = rig.PutBack();
        Assert.Equal(("M", "failed", "penumbra-unavailable"), (first.Binding!.Permanent[0].Name, first.Binding.Permanent[0].Result, first.Binding.Permanent[0].Code));
        Assert.Equal("owed", first.GearBinding.Release);
        Assert.True(rig.R.Engine.ReleaseOwed);
        Assert.False(rig.Tick.ReleasePending);
        fx.Log.Received(1).Warning(Arg.Is<string>(s => s.Contains("waits for the next put-back")), Arg.Any<object[]>());
        rig.Ticks();
        Assert.True(GearHarnessRig.Same(o, rig.M));                          // still as the session left it
        Assert.DoesNotContain(rig.R.Engine.LastDecision?.Released ?? [], r => r.Key == Shorts);

        Game.PermanentReadable = true;
        var retry = rig.PutBack();
        Assert.Equal("restored", retry.Binding!.Permanent[0].Result);
        Assert.Equal("armed", retry.GearBinding.Release);
        Assert.True(GearHarnessRig.Same(a, rig.M));
        rig.Ticks();
        Assert.True(GearHarnessRig.Same(o, rig.M));
        Assert.Contains(rig.R.Engine.LastDecision!.Released, r => r.Key == Shorts && r.From == "active");
        rig.R.Log.DidNotReceive().Information(Arg.Is<string>(s => s.Contains("left-changed")), Arg.Any<object[]>());
    }

    // ── Taking a piece off switches its mods off (gear-auto-off) ─────────────

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-10")]
    public void Bound_while_worn_then_removed_is_put_back()
    {
        var rig = new GearHarnessRig(fx);
        rig.R.Port.Set("M", true, 1, ("G1", ["b"]));
        var o = rig.M;
        Assert.Equal(200, Run(() => B.GearBind("Legs", ["M"], false)).Status);
        Assert.True(rig.R.Engine.Ledger["M"].TurnsOff);
        Assert.True(GearHarnessRig.Same(o, rig.M));

        rig.Equip("Legs", 0);
        rig.Settle();
        Assert.False(rig.M.Enabled);

        var report = rig.PutBack();
        Assert.Equal("restored", Assert.Single(report.Binding!.Permanent).Result);
        rig.Ticks();
        Assert.True(GearHarnessRig.Same(o, rig.M));
        Assert.Empty(rig.R.Engine.Ledger);
        Assert.Empty(rig.R.Store.All);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Plan", "AC-gear-auto-off-10")]
    public void Session_bind_put_back_while_still_worn_leaves_nothing_behind(bool overPreSessionPiece)
    {
        var rig = new GearHarnessRig(fx);
        rig.R.Port.Set("M", true, 1, ("G1", ["b"]));
        if (overPreSessionPiece)
        {
            // Boots worn before the session switched M off; the player switched it on again.
            rig.R.Bind(Boots, switchOffOthers: true);
            rig.PlayerWears("Feet", Boots.ItemId);
            Assert.False(rig.M.Enabled);
            rig.R.PlayerSets("M", s => s.Enabled = true);
        }
        var before = rig.R.Engine.Ledger.ToDictionary(kv => kv.Key, kv => kv.Value);
        var o = rig.M;

        Assert.Equal(200, Run(() => B.GearBind("Legs", ["M"], false)).Status);   // the session's first change
        Assert.True(rig.R.Engine.Ledger["M"].TurnsOff);
        Assert.True(rig.PutBack().GearBinding.RolledBack);
        rig.Ticks();
        Assert.Equal(before, rig.R.Engine.Ledger.ToDictionary(kv => kv.Key, kv => kv.Value));
        Assert.False(rig.R.Engine.HasSnapshot);

        int writes = rig.R.Port.Writes.Count;
        var legs = new GearKey("Legs", 1003);
        Assert.True(rig.Tick.IsWorn(legs));
        rig.PlayerWears("Legs", 2003);   // after the session, the piece comes off
        Assert.False(rig.Tick.IsWorn(legs));
        Assert.Equal(writes, rig.R.Port.Writes.Count);
        Assert.True(GearHarnessRig.Same(o, rig.M));
    }

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-10")]
    public void Tracked_pre_session_piece_not_back_on_is_switched_off_at_release()
    {
        // Before the session: the shorts are bound while worn, with M on.
        var rig = new GearHarnessRig(fx);
        rig.R.Port.Set("M", true, 5, ("G1", ["b"]));
        rig.PlayerWears("Legs", Shorts.ItemId);
        var binding = new GearBinding { Slot = "Legs", ItemId = Shorts.ItemId, Mods = { Mod("M", true, 5, ("G1", ["b"])) } };
        rig.R.Engine.Recapture(Shorts, binding, wornNow: true);

        rig.Equip("Legs", 0);
        rig.Settle();
        Assert.False(rig.M.Enabled);
        Game.Gear["Legs"] = new Worn(1003, 0, 0);   // the player's own change: the gear put-back leaves it
        rig.Settle();

        rig.PutBack();
        Assert.True(rig.M.Enabled);                 // as before the session
        rig.Ticks();
        Assert.False(rig.M.Enabled);                // and the release work lets the shorts go
        Assert.Empty(rig.R.Engine.Ledger);
        Assert.True(C.Empty);
    }

    // ── binding-edit ────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-42")]
    public void Binding_edit_on_gear_driven_mod_is_refused()
    {
        Game.Proteus.Add("Panties");
        Game.EditStates["Panties"] = new BindingEditState(true, true, true, false, GearDriven: true);
        var r = Run(() => B.EditRow("Panties", null, null, 0, "#FF0000"));
        Assert.Equal((409, "gear-binding-driven"), (r.Status, r.Code));
        Assert.False(B.HasSession);
    }
}
