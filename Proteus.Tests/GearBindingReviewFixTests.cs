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
    [Trait("Plan", "EDGE-gear-bindings-26")]
    public void Failed_copy_of_refused_file_keeps_the_save_owed_for_the_next_flush()
    {
        using var dir = TempDir.New();
        var path = Path.Combine(dir.Path, "gear_bindings.json");
        const string text = "{ \"Version\": 2, \"Bindings\": [] }";
        File.WriteAllText(path, text);

        var at = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        var file = new GearBindingFile(path, null) { Clock = () => at };
        var store = file.Load();
        var blocker = path + ".refused-20261216-120000.bak";
        Directory.CreateDirectory(blocker);   // the copy can't be made

        store.Set(new GearBinding { Slot = "Feet", ItemId = 9 });
        file.SaveNow(store);
        Assert.Equal(text, File.ReadAllText(path));   // not saved over

        Directory.Delete(blocker);
        file.FlushPending();                          // what unload does: the save was still owed
        Assert.Equal(text, File.ReadAllText(blocker));
        Assert.Single(GearBindingStore.Load(path, null).All);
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

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    [Trait("Plan", "EDGE-gear-bindings-13")]
    public void Toggle_coming_on_republishes_what_is_worn()
    {
        var t = new TickRig();
        t.Host.Wear(Shorts);
        t.Trigger();
        t.Settle();
        Assert.Equal("applied", t.R.Engine.LastDecision?.Outcome);
        t.Host.FeatureOn = false;
        t.Step();
        Assert.Equal("skipped-off", t.R.Engine.LastDecision?.Outcome);
        t.Host.FeatureOn = true;
        t.Settle();
        Assert.Equal("republished", t.R.Engine.LastDecision?.Outcome);
        Assert.True(t.R.Engine.ActiveFor(Shorts)!.OverridesOnly);   // colours only: the edge never applies
    }

    // ── Discovery unreadable in the engine's own operations (re-review F1, N4) ──

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-16")]
    public void Unreadable_discovery_makes_apply_and_update_write_nothing()
    {
        var r = new GearRig().WithM();
        r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
        r.On(Shorts);
        var ledger = r.Engine.Ledger.ToDictionary(kv => kv.Key, kv => kv.Value);
        int writes = r.Port.Writes.Count;

        r.Port.ProteusUnreadable = true;
        Assert.False(r.Engine.ApplyNow(Shorts));
        Assert.False(r.Engine.Recapture(Shorts, r.Engine.Store.Find(Shorts)!));
        Assert.False(r.Engine.ApplyPlan(new GearPlan([], [Boots], false)));
        Assert.Equal(writes, r.Port.Writes.Count);
        Assert.Equal(ledger, r.Engine.Ledger.ToDictionary(kv => kv.Key, kv => kv.Value));
        Assert.DoesNotContain(r.Lines(), l => l.Contains("isn't installed"));
        Assert.Contains(r.Lines("Warning"), l => l.Contains("binding is saved and takes effect at its next equip"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-16")]
    public void Incomplete_discovery_blocks_apply_only_for_a_piece_that_owns_mods()
    {
        // Owns M: an incomplete answer could leave M out and put it back while worn.
        var r = new GearRig().WithM();
        r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
        r.On(Shorts);
        int writes = r.Port.Writes.Count;
        r.Port.ProteusIncomplete = true;
        Assert.False(r.Engine.ApplyNow(Shorts));
        Assert.Equal(writes, r.Port.Writes.Count);
        Assert.True(r.Engine.Ledger.ContainsKey("M"));

        // Owns nothing yet: an incomplete answer is good enough (one bad sidecar doesn't block gear bindings).
        var u = new GearRig().WithM();
        u.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
        u.Port.ProteusIncomplete = true;
        Assert.True(u.Engine.ApplyNow(Shorts));
        Assert.True(u.Engine.Ledger.ContainsKey("M"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-52")]
    public void Release_work_with_unreadable_discovery_keeps_all_its_work()
    {
        var c = new TickRig();
        c.Host.Wear(Shorts);
        c.Trigger();
        c.Settle();
        // The shorts came off (their mods are owed a put-back) and a session piece waits to be re-published.
        c.R.Engine.QuiescedKeys.Add(Boots);
        c.R.Port.ProteusUnreadable = true;
        int writes = c.R.Port.Writes.Count;
        var report = c.R.Engine.SettleRelease(new Dictionary<string, ulong> { ["Legs"] = 0, ["Feet"] = Boots.ItemId },
            designActive: false);
        Assert.True(report.NeedsPenumbra);
        Assert.Equal(writes, c.R.Port.Writes.Count);
        Assert.NotNull(c.R.Engine.ActiveFor(Shorts));
        Assert.Contains(Boots, c.R.Engine.QuiescedKeys);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-26")]
    [Trait("Plan", "EDGE-gear-bindings-16")]
    public void Service_wiring_unload_flushes_only_and_discovery_answer_is_used()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "proteus.slnx"))) root = root.Parent;
        var svc = File.ReadAllText(Path.Combine(root!.FullName, "Proteus", "Services", "GearBindingService.cs")).Replace("\r\n", "\n");
        int d = svc.IndexOf("public void Dispose()", StringComparison.Ordinal);
        var dispose = svc[d..svc.IndexOf("\n    }\n", d, StringComparison.Ordinal)];
        Assert.Contains("file.FlushPending();", dispose);
        Assert.DoesNotContain("SaveNow", dispose);

        Assert.Contains("var all = s.discovery.DiscoverAll(out bool complete);", svc);
        Assert.Contains("return ProteusModsAnswer(all.Select(e => e.ModDirectory).ToList(), complete, strict);", svc);
        Assert.Null(GearBindingService.ProteusModsAnswer(["M"], complete: false, strict: true));
    }

    // ── QA finding 1: session bindings never write the saved file ───────────────

    [Fact]
    [Trait("Plan", "AC-gear-bindings-10")]
    [Trait("Plan", "AC-gear-bindings-9")]
    public void Session_binding_changes_never_save_and_the_file_has_no_All_key()
    {
        var r = new GearRig().WithM();
        var session = new GearBinding { Slot = "Legs", ItemId = Shorts.ItemId, Session = true,
            Mods = { new ProteusModBinding { ModDirectory = "M", Enabled = true, Priority = 5 } } };
        Assert.Equal(SessionAdd.Added, r.Store.TryAddSession(session));
        r.Engine.ReplaceStored(session);              // the harness bind while off
        r.On(Shorts);
        r.Engine.Recapture(Shorts, session);          // the harness bind while on and worn
        r.Engine.MoveMod("M", "M2");                  // a rename only the session binding names
        Assert.Equal("M2", Assert.Single(r.Store.Find(Shorts)!.Mods).ModDirectory);
        r.Engine.Unbind(Shorts);
        Assert.Equal(0, r.StoreSaves);

        // A saved binding's changes do save.
        r.Engine.ReplaceStored(new GearBinding { Slot = "Feet", ItemId = Boots.ItemId });
        r.Engine.Unbind(Boots);
        Assert.Equal(2, r.StoreSaves);

        var store = new GearBindingStore();
        store.Set(new GearBinding { Slot = "Feet", ItemId = 9 });
        var json = store.Serialize();
        Assert.DoesNotContain("\"All\"", json);
        Assert.Single(System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("Bindings").EnumerateArray());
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
