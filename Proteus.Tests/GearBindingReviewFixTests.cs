using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.GearRig;

namespace Proteus.Tests;

/// <summary>The code review's findings on gear bindings, each pinned by a test.</summary>
public class GearBindingReviewFixTests
{
    // ── The store file (review 1) ───────────────────────────────────────────────

    [Theory]
    [InlineData("{ \"Version\": 2, \"Bindings\": [ { \"Slot\": \"Legs\", \"ItemId\": 1 } ] }")]
    [InlineData("{ not json")]
    [Trait("Plan", "EDGE-gear-bindings-26")]
    public void Refused_file_is_never_rewritten_by_unload_and_is_kept_before_a_real_save(string text)
    {
        using var dir = TempDir.New();
        var path = Path.Combine(dir.Path, "gear_bindings.json");
        File.WriteAllText(path, text);

        var file = new GearBindingFile(path, null);
        var store = file.Load();
        Assert.Empty(store.All);

        file.FlushPending();   // what dispose does: nothing was owed
        Assert.Equal(text, File.ReadAllText(path));

        // The user binds something: the refused file is copied aside first, then replaced.
        store.Set(new GearBinding { Slot = "Feet", ItemId = 9, ItemName = "Boots" });
        file.SaveNow(store);
        var kept = Assert.Single(Directory.GetFiles(dir.Path, "gear_bindings.json.refused-*.bak"));
        Assert.Equal(text, File.ReadAllText(kept));
        Assert.Single(GearBindingStore.Load(path, null).All);

        // Later saves don't copy again.
        file.SaveNow(store);
        Assert.Single(Directory.GetFiles(dir.Path, "*.bak"));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-9")]
    public void Readable_file_saves_without_a_copy_and_unload_writes_only_an_owed_save()
    {
        using var dir = TempDir.New();
        var path = Path.Combine(dir.Path, "gear_bindings.json");
        var file = new GearBindingFile(path, null);
        var store = file.Load();   // missing: not refused

        file.FlushPending();
        Assert.False(File.Exists(path));

        store.Set(new GearBinding { Slot = "Feet", ItemId = 9 });
        file.SaveNow(store);
        Assert.True(File.Exists(path));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.bak"));
    }

    // ── lastDecision outcomes (review 2, 3) ─────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Settles_report_applied_then_put_back()
    {
        var t = new TickRig();
        Assert.Equal("baseline", t.R.Engine.LastDecision?.Outcome);

        t.Host.Wear(Shorts);
        t.Trigger();
        t.Settle();
        Assert.Equal("applied", t.R.Engine.LastDecision?.Outcome);

        t.Host.TakeOff(Shorts);
        t.Trigger();
        t.Settle();
        Assert.Equal("put-back", t.R.Engine.LastDecision?.Outcome);
        Assert.Contains("Legs", t.R.Engine.LastDecision!.Slots);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    [Trait("Plan", "EDGE-gear-bindings-5")]
    public void Takeover_settle_reports_absorbed_design()
    {
        var t = new TickRig();
        t.Tick.OnTakeover(t.Now);
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Settle();
        Assert.Equal("absorbed-design", t.R.Engine.LastDecision?.Outcome);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Release_without_put_back_reports_absorbed_put_back()
    {
        var t = new TickRig();
        t.Tick.EnterHeld();
        t.Tick.Release(false, t.Now);
        t.Settle();
        Assert.Equal("absorbed-put-back", t.R.Engine.LastDecision?.Outcome);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    [Trait("Plan", "EDGE-gear-bindings-7")]
    public void First_baseline_reports_republished_or_baseline()
    {
        var t = new TickRig(settled: false);
        t.Host.Wear(Shorts);
        t.Settle();
        Assert.Equal("republished", t.R.Engine.LastDecision?.Outcome);
        Assert.Equal(["Legs"], t.R.Engine.LastDecision!.Slots);

        var u = new TickRig(settled: false);
        u.Settle();
        Assert.Equal("baseline", u.R.Engine.LastDecision?.Outcome);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    [Trait("Plan", "EDGE-gear-bindings-37")]
    public void Logout_reports_forgotten_logout_and_off_reports_skipped_off()
    {
        var t = new TickRig();
        t.Tick.OnLogout(t.Now);
        Assert.Equal("forgotten-logout", t.R.Engine.LastDecision?.Outcome);

        var u = new TickRig();
        u.Host.FeatureOn = false;
        u.Step();
        Assert.Equal("skipped-off", u.R.Engine.LastDecision?.Outcome);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    [Trait("Plan", "EDGE-gear-bindings-35")]
    [Trait("Plan", "EDGE-gear-bindings-56")]
    public void Automation_hold_reports_held_then_capped_settle()
    {
        var t = new TickRig();
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Host.MsSinceForeignReapply = 100;
        t.Step();
        Assert.Equal("held-automation", t.R.Engine.LastDecision?.Outcome);
        Assert.False(t.R.Engine.LastDecision!.AutomationHoldCapped);

        for (int i = 0; i < 20; i++) t.Step(500);
        Assert.NotNull(t.R.Engine.ActiveFor(Shorts));
        Assert.Equal("applied", t.R.Engine.LastDecision?.Outcome);
        Assert.True(t.R.Engine.LastDecision!.AutomationHoldCapped);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    [Trait("Plan", "EDGE-gear-bindings-16")]
    public void Penumbra_give_up_reports_skipped_unreadable()
    {
        var t = new TickRig();
        t.R.Port.CollectionUnreadable = true;
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Settle(60);
        Assert.Equal("skipped-unreadable", t.R.Engine.LastDecision?.Outcome);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    [Trait("Plan", "EDGE-gear-bindings-52")]
    public void Release_work_give_up_names_each_piece_gave_up()
    {
        var c = new TickRig();
        c.Host.Wear(Shorts);
        c.Trigger();
        c.Settle();
        c.Tick.EnterHeld();
        c.R.Engine.QuiesceHarness(true);
        c.Host.TakeOff(Shorts);
        c.R.Port.SettingsUnreadable = true;
        c.Tick.Release(true, c.Now);
        c.Settle(60);

        var d = c.R.Engine.LastDecision!;
        Assert.Equal("absorbed-put-back", d.Outcome);
        var r = Assert.Single(d.Released);
        Assert.Equal((Shorts, "active", "gave-up"), (r.Key, r.From, r.Result));
        Assert.False(c.R.Engine.ReleaseOwed);
    }

    // ── The first baseline's give-up (NEEDS_DECISION 11) ────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-16")]
    public void First_baseline_gives_up_once_then_waits_for_a_real_trigger()
    {
        var t = new TickRig(settled: false);
        t.Host.Wear(Shorts);
        t.R.Port.CollectionUnreadable = true;
        for (int i = 0; i < 200; i++) t.Step(1000);
        Assert.Single(t.R.Lines("Warning"), l => l.Contains("Penumbra isn't answering"));
        Assert.Equal(0, t.Tick.DueAt);
        Assert.Equal(GearTickMode.FirstBaseline, t.Tick.Mode);

        // Penumbra is back and something happens: the first baseline runs.
        t.R.Port.CollectionUnreadable = false;
        t.Trigger();
        t.Settle();
        Assert.Equal(GearTickMode.Running, t.Tick.Mode);
        Assert.True(t.R.Engine.ActiveFor(Shorts)!.OverridesOnly);
    }

    // ── Bind captures all or nothing (NEEDS_DECISION 12) ────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-18")]
    public void Bind_capture_is_all_or_nothing()
    {
        ProteusModBinding? Cap(string dir) => dir == "Gone" ? null : new ProteusModBinding { ModDirectory = dir };

        var all = GearBindingActions.CaptureAll(["A", "B"], Cap, out var none);
        Assert.Equal(["A", "B"], all!.Select(m => m.ModDirectory));
        Assert.Empty(none);

        Assert.Null(GearBindingActions.CaptureAll(["A", "Gone"], Cap, out var failed));
        Assert.Equal(["Gone"], failed);

        // Penumbra down: every capture null, nothing saved.
        Assert.Null(GearBindingActions.CaptureAll(["A"], _ => null, out failed));
        Assert.Equal(["A"], failed);
    }

    // ── The Mods tab's colour tooltip (review 6) ────────────────────────────────

    [Theory]
    [InlineData(false, true, false, ColourNoticeKind.GearBinding)]
    [InlineData(false, true, true, ColourNoticeKind.GearBinding)]
    [InlineData(true, true, false, ColourNoticeKind.Preset)]          // a pinned preset over the gear bag: no gear tip
    [InlineData(true, false, true, ColourNoticeKind.DesignBinding)]   // design tip as before gear bindings
    [InlineData(true, true, true, ColourNoticeKind.DesignBinding)]
    [InlineData(false, false, true, ColourNoticeKind.DesignBinding)]
    [InlineData(false, false, false, ColourNoticeKind.None)]
    [Trait("Plan", "EDGE-gear-bindings-42")]
    [Trait("Plan", "AC-gear-bindings-11")]
    public void Mods_tab_colour_tip_follows_colour_notice(bool preset, bool gear, bool design, ColourNoticeKind want)
        => Assert.Equal(want, GearBindingsView.ModsTabColourTip(preset, gear, design));

    // ── Priority read-back (review 5) ───────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-58")]
    [Trait("Plan", "AC-gear-bindings-1")]
    public void Default_priority_on_unconfigured_mod_is_already_not_stuck()
    {
        var d = new GearRig();
        d.Port.Mod("N", ("G1", ["a", "b"], ["a"]));
        d.Bind(Shorts, Mod("N", false, 0, ("G1", ["a"])));
        d.On(Shorts);
        Assert.False(d.Port.Own.ContainsKey("N"));
        Assert.DoesNotContain(d.Lines("Warning"), l => l.Contains("still reports the old value"));
    }

    // ── Discovery with nothing yet (review 8) ───────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-16")]
    public void Empty_incomplete_discovery_reads_as_unreadable()
    {
        Assert.Null(GearBindingService.ProteusModsAnswer([], complete: false));
        Assert.Empty(GearBindingService.ProteusModsAnswer([], complete: true)!);
        Assert.Equal(["M"], GearBindingService.ProteusModsAnswer(["M"], complete: false)!);
    }

    // ── A slot Glamourer's state leaves out (open question 15) ──────────────────

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-14")]
    public void Missing_or_unreadable_slot_keeps_what_was_worn()
    {
        var previous = new Dictionary<string, ulong> { ["Legs"] = Shorts.ItemId, ["Feet"] = 0 };
        var state = new JObject
        {
            ["Equipment"] = new JObject
            {
                ["Feet"] = new JObject { ["ItemId"] = 0 },
                ["Body"] = new JObject { ["ItemId"] = "not a number" },
            },
        };
        var worn = GearBindingPlanner.ReadWorn(state, [], [], previous);
        Assert.Equal(Shorts.ItemId, worn["Legs"]);   // missing: unknown, not taken off
        Assert.Equal(0ul, worn["Feet"]);             // present and empty: empty
        Assert.Equal(0ul, worn["Body"]);             // unreadable with nothing before
        Assert.Empty(GearBindingPlanner.Diff(previous, worn));
    }
}
