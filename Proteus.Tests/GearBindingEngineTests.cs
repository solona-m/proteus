using System;
using System.Collections.Generic;
using System.Linq;
using Penumbra.Api.Enums;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.GearRig;

namespace Proteus.Tests;

public class GearBindingEngineTests
{
    private static GearRig ShortsOnM(out GearBinding shorts)
    {
        var r = new GearRig().WithM();
        shorts = r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
        return r;
    }

    private static List<ColorTableRowPreset> Rows(int row) => [new ColorTableRowPreset { Row = row }];

    [Fact]
    [Trait("Plan", "AC-gear-bindings-1")]
    public void Apply_writes_enabled_priority_options_and_publishes_overrides()
    {
        var r = ShortsOnM(out _);
        r.On(Shorts);
        var m = r.M();
        Assert.True(m.Enabled);
        Assert.Equal(5, m.Priority);
        Assert.Equal(["b"], Opt(m, "G1"));
        Assert.True(r.Bag.Governs("M"));
        Assert.Equal(Shorts, r.Engine.BagOwnerOf("M"));
        Assert.NotNull(r.PublishedColors);
        Assert.True(r.PublishedColors!.ContainsKey("M"));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-1")]
    public void Apply_logs_priorities_with_read_back()
    {
        var r = ShortsOnM(out _);
        r.On(Shorts);
        Assert.Contains(r.Lines(), l => l.Contains("gear-binding: applied Legs legs — priorities set: M=5"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-58")]
    [Trait("Plan", "AC-gear-bindings-1")]
    public void NothingChanged_write_counts_as_written()
    {
        var r = new GearRig().WithM();
        r.Port.Set("M", true, 5, ("G1", ["b"]), ("G2", ["x"]));
        r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
        r.On(Shorts);
        Assert.True(r.Engine.Ledger.ContainsKey("M"));
        Assert.True(r.Bag.Governs("M"));
        Assert.Contains(r.Lines(), l => l.Contains("M=5 (already)"));
        Assert.All(r.Port.Writes, w => Assert.EndsWith("NothingChanged", w));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-2")]
    public void Unequip_restores_original_and_drops_overrides()
    {
        var r = ShortsOnM(out _);
        r.On(Shorts);
        r.Off(Shorts);
        Assert.False(r.M().Enabled);
        Assert.Equal(1, r.M().Priority);
        Assert.Equal(["a"], Opt(r.M(), "G1"));
        Assert.False(r.Bag.Governs("M"));
        Assert.Null(r.PublishedColors);
        Assert.Empty(r.Engine.Ledger);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-3")]
    [Trait("Plan", "EDGE-gear-bindings-5")]
    [Trait("Plan", "EDGE-gear-bindings-6")]
    [Trait("Plan", "EDGE-gear-bindings-34")]
    public void YieldToDesign_clears_state_without_writes()
    {
        var r = ShortsOnM(out _);
        r.On(Shorts);
        int writes = r.Port.Writes.Count;
        r.Engine.YieldToDesign();
        Assert.Empty(r.Engine.Active);
        Assert.Empty(r.Engine.Ledger);
        Assert.False(r.Bag.Governs("M"));
        Assert.Equal(writes, r.Port.Writes.Count);
        Assert.Equal(5, r.M().Priority);   // the design owns the look; nothing is put back
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-68")]
    [Trait("Plan", "EDGE-gear-bindings-5")]
    [Trait("Plan", "AC-gear-bindings-3")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void YieldToDesign_clears_harness_state_and_logs_dropped_records()
    {
        var r = ShortsOnM(out _);
        r.Bind(Boots, Mod("Other", true, 2));
        r.Port.Mod("Other");
        r.On(Shorts);
        r.Port.FakeObserver = new FakeGearObserver { Recording = true };
        r.On(Boots);   // a session mutation: snapshot taken
        Assert.True(r.Engine.HasSnapshot);
        r.Engine.QuiescedKeys.Add(Gloves);

        int writes = r.Port.Writes.Count;
        r.Engine.YieldToDesign();
        Assert.Empty(r.Engine.Active);
        Assert.Empty(r.Engine.Ledger);
        Assert.False(r.Engine.HasSnapshot);
        Assert.Empty(r.Engine.QuiescedKeys);
        Assert.False(r.Engine.ReleaseOwed);
        Assert.Single(r.Lines(), l => l.Contains("a bound design took over during a harness session") && l.Contains("Legs legs"));

        var q = r.Engine.QuiesceHarness(true);
        Assert.False(q.RolledBack);
        Assert.Equal(0, q.Kept);
        Assert.Equal(0, q.Forgotten);

        var worn = GearBindingPlanner.SlotOrder.ToDictionary(s => s, _ => 0UL);
        worn["Legs"] = Shorts.ItemId;
        var rel = r.Engine.SettleRelease(worn, designActive: true);
        Assert.Empty(rel.Released);
        Assert.Equal(writes, r.Port.Writes.Count);

        // Not recording, entries, no snapshot → no line.
        var a = ShortsOnM(out _);
        a.On(Shorts);
        a.Engine.YieldToDesign();
        Assert.DoesNotContain(a.Lines(), l => l.Contains("took over during a harness session"));

        // An empty live ledger and a snapshot holding entries (kept by ForgetAll("off")) → one line, recording or not.
        var b = ShortsOnM(out _);
        b.On(Shorts);
        b.Port.FakeObserver = new FakeGearObserver { Recording = true };
        b.Engine.ForgetAll("off");
        Assert.Equal(1, b.Engine.SnapshotLedgerCount);
        b.Port.FakeObserver.Recording = false;
        b.Engine.YieldToDesign();
        Assert.Single(b.Lines(), l => l.Contains("took over during a harness session") && l.Contains("Legs legs"));

        // An empty ledger and a snapshot with no entries → no line.
        var c = new GearRig().WithM();
        c.Port.FakeObserver = new FakeGearObserver { Recording = true };
        c.Engine.ForgetAll("off");
        Assert.True(c.Engine.HasSnapshot);
        c.Engine.YieldToDesign();
        Assert.DoesNotContain(c.Lines(), l => l.Contains("took over during a harness session"));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-4")]
    public void Apply_while_design_bag_active_publishes_gear_layer()
    {
        var design = OverlayOverrideBag.Detached();
        design.SetMod("M", new OverlayColorOverride { Top = Rows(1) }, new OverlayGearOverride(), null);
        var r = ShortsOnM(out _);
        r.On(Shorts);
        Assert.True(design.Governs("M"));
        Assert.True(r.Bag.Governs("M"));
        Assert.True(r.PublishedColors!.ContainsKey("M"));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-5")]
    public void Losing_binding_does_not_write_contested_mod_and_log_names_both()
    {
        var r = ShortsOnM(out _);
        r.Bind(Boots, Mod("M", true, 7, ("G1", ["c"])));
        r.On(Shorts, Boots);
        Assert.DoesNotContain(r.Port.Writes, w => w.StartsWith("M priority=7"));
        Assert.Contains(r.Lines(), l => l.Contains("M goes with Legs legs (also on Feet feet)"));
        Assert.Contains(r.Engine.LastDecision!.Winners, w => w.Mod == "M" && w.Slot == Shorts);
        Assert.Contains(r.Engine.LastDecision!.Losers, w => w.Mod == "M" && w.Slot == Boots);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-39")]
    public void Loser_contributes_no_overrides_while_winner_owns()
    {
        var r = ShortsOnM(out var shorts);
        shorts.Mods[0].Colors.Top = Rows(11);
        var boots = r.Bind(Boots, Mod("M", true, 7, ("G1", ["c"])));
        boots.Mods[0].Colors.Top = Rows(22);
        r.On(Shorts, Boots);
        Assert.Equal(11, r.Bag.PeekRows("M", null, null)![0].Row);
        r.Off(Shorts);
        Assert.Equal(22, r.Bag.PeekRows("M", null, null)![0].Row);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-47")]
    [Trait("Plan", "AC-gear-bindings-5")]
    public void Unrelated_piece_keeps_live_row_and_stack_edits()
    {
        var r = ShortsOnM(out _);
        r.Port.Mod("Other");
        r.Bind(Boots, Mod("Other", true, 2));
        r.On(Shorts);
        var edited = Rows(77);
        Assert.True(r.Bag.SetRows("M", null, null, edited));
        r.Bag.SetStackOrder("M", [("G1", "b")]);

        r.On(Boots);
        Assert.Same(edited, r.Bag.PeekRows("M", null, null));
        r.Off(Boots);
        Assert.Same(edited, r.Bag.PeekRows("M", null, null));
        Assert.Equal([Configuration.ModStackEntry("G1", "b")], r.Bag.StackOrderFor("M"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-47")]
    public void SyncBag_sets_only_mods_whose_owner_changed()
    {
        var r = ShortsOnM(out _);
        r.Port.Mod("Other");
        r.Bind(Boots, Mod("Other", true, 2));
        r.On(Shorts);
        int publishes = r.ColorPublishes;
        r.On(Boots);
        Assert.Equal(publishes + 1, r.ColorPublishes);   // Other only
        r.Engine.Unbind(Boots);
        Assert.Equal(publishes + 2, r.ColorPublishes);   // Other removed, M untouched
        Assert.True(r.Bag.Governs("M"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-54")]
    [Trait("Plan", "AC-gear-bindings-5")]
    public void Implicit_off_never_enters_bag()
    {
        var r = new GearRig().WithM();
        r.Port.Set("M", true, 1);
        r.Bind(Shorts, switchOffOthers: true);
        r.On(Shorts);
        Assert.Equal(ClaimKind.Implicit, r.Engine.Ledger["M"].Kind);
        Assert.False(r.Bag.Governs("M"));
        Assert.Null(r.Engine.BagOwnerOf("M"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-53")]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void ApplyNow_republishes_captured_rows_over_live_edit()
    {
        var r = ShortsOnM(out var shorts);
        shorts.Mods[0].Colors.Top = Rows(11);
        r.On(Shorts);
        r.Bag.SetRows("M", null, null, Rows(99));
        r.Apply(Shorts);
        Assert.Equal(11, r.Bag.PeekRows("M", null, null)![0].Row);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-20")]
    public void Replace_and_Update_force_republish_only_mods_they_drive()
    {
        var r = ShortsOnM(out _);
        r.Port.Mod("N");
        r.Bind(Boots, Mod("N", true, 3));
        r.On(Shorts); r.On(Boots);
        r.Bag.SetRows("M", null, null, Rows(99));
        r.Bag.SetRows("N", null, null, Rows(98));

        var replaced = new GearBinding { Slot = "Legs", ItemId = 100, Mods = { Mod("M", true, 5, ("G1", ["b"])) } };
        replaced.Mods[0].Colors.Top = Rows(12);
        r.Engine.Recapture(Shorts, replaced);
        Assert.Equal(12, r.Bag.PeekRows("M", null, null)![0].Row);
        Assert.Equal(98, r.Bag.PeekRows("N", null, null)![0].Row);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-57")]
    [Trait("Plan", "AC-gear-bindings-5")]
    public void Update_on_piece_that_does_not_drive_M_leaves_M_bag_entry()
    {
        var r = ShortsOnM(out _);
        r.Bind(Boots, Mod("M", true, 7, ("G1", ["c"])));
        r.On(Boots); r.On(Shorts);   // shorts drive M
        var edited = Rows(55);
        r.Bag.SetRows("M", null, null, edited);
        int publishes = r.ColorPublishes;
        r.Engine.Recapture(Boots, new GearBinding { Slot = "Feet", ItemId = 200, Mods = { Mod("M", true, 8, ("G1", ["c"])) } });
        Assert.Equal(publishes, r.ColorPublishes);
        Assert.Same(edited, r.Bag.PeekRows("M", null, null));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-20")]
    public void Replace_newly_ticked_unowned_mod_is_published_without_ledger_entry()
    {
        var r = ShortsOnM(out _);
        r.Port.Mod("N");
        r.On(Shorts);
        r.Engine.Recapture(Shorts, new GearBinding { Slot = "Legs", ItemId = 100,
            Mods = { Mod("M", true, 5, ("G1", ["b"])), Mod("N", true, 4) } });
        Assert.False(r.Engine.Ledger.ContainsKey("N"));
        Assert.True(r.Bag.Governs("N"));
        Assert.Equal(Shorts, r.Engine.BagOwnerOf("N"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-48")]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void ApplyNow_on_overrides_only_records_original_from_live()
    {
        var r = ShortsOnM(out _);
        r.Engine.Republish([Shorts]);
        Assert.True(r.Engine.ActiveFor(Shorts)!.OverridesOnly);
        Assert.Empty(r.Engine.Ledger);
        r.Apply(Shorts);
        Assert.False(r.Engine.ActiveFor(Shorts)!.OverridesOnly);
        Assert.Equal(1, r.Engine.Ledger["M"].Original.Priority);
        r.Off(Shorts);
        Assert.Equal(1, r.M().Priority);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-67")]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void ReplaceStored_changes_only_the_store()
    {
        var r = ShortsOnM(out _);
        r.On(Shorts);
        var ledger = r.Engine.Ledger.ToDictionary(kv => kv.Key, kv => kv.Value);
        int reads = r.Port.SettingsReads + r.Port.SettingReads, writes = r.Port.Writes.Count, publishes = r.ColorPublishes;
        r.Port.FakeObserver = new FakeGearObserver { Recording = true };

        var b = new GearBinding { Slot = "Legs", ItemId = 100, Mods = { Mod("M", true, 9) } };
        r.Engine.ReplaceStored(b);
        Assert.Same(b, r.Store.Find(Shorts));
        Assert.Equal(ledger, r.Engine.Ledger.ToDictionary(kv => kv.Key, kv => kv.Value));
        Assert.NotSame(b, r.Engine.ActiveFor(Shorts)!.Binding);
        Assert.Equal(reads, r.Port.SettingsReads + r.Port.SettingReads);
        Assert.Equal(writes, r.Port.Writes.Count);
        Assert.Equal(publishes, r.ColorPublishes);
        Assert.False(r.Engine.HasSnapshot);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-7")]
    public void Republish_is_overrides_only_and_returns_lost_put_backs()
    {
        var r = ShortsOnM(out _);
        var keys = r.Engine.Republish([Shorts, Boots]);
        Assert.Equal([Shorts], keys);
        Assert.True(r.Engine.ActiveFor(Shorts)!.OverridesOnly);
        Assert.Empty(r.Engine.Ledger);
        Assert.Empty(r.Port.Writes);
        Assert.True(r.Bag.Governs("M"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-37")]
    public void ForgetAll_logout_drops_everything_and_snapshot()
    {
        var r = ShortsOnM(out _);
        r.Port.FakeObserver = new FakeGearObserver { Recording = true };
        r.On(Shorts);
        Assert.True(r.Engine.HasSnapshot);
        int writes = r.Port.Writes.Count;
        r.Engine.ForgetAll("logout");
        Assert.Empty(r.Engine.Active);
        Assert.Empty(r.Engine.Ledger);
        Assert.False(r.Engine.HasSnapshot);
        Assert.False(r.Bag.Governs("M"));
        Assert.Equal(writes, r.Port.Writes.Count);
        Assert.Contains(r.Lines(), l => l.Contains("logout: put-back no longer possible for Legs legs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-8")]
    public void Missing_mod_is_skipped()
    {
        var r = ShortsOnM(out var shorts);
        shorts.Mods.Add(Mod("Gone", true, 3));
        r.On(Shorts);
        Assert.Contains(r.Engine.LastDecision!.Skipped, s => s.Mod == "Gone" && s.Reason == "not-installed");
        Assert.True(r.M().Enabled);
        Assert.DoesNotContain(r.Port.Writes, w => w.StartsWith("Gone"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-9")]
    public void Missing_option_is_filtered_not_cleared()
    {
        var r = new GearRig().WithM();
        r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b", "gone"]), ("G2", ["gone"]), ("G9", ["z"])));
        r.On(Shorts);
        Assert.Contains("M G1=[b] → Success", r.Port.Writes);
        Assert.DoesNotContain(r.Port.Writes, w => w.StartsWith("M G2") || w.StartsWith("M G9"));
        Assert.Equal(["b"], Opt(r.Engine.Ledger["M"].Written, "G1"));
        Assert.Equal(["x"], Opt(r.M(), "G2"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-10")]
    public void Temporary_hold_is_not_cleared()
    {
        var r = ShortsOnM(out _);
        r.Port.Temporary.Add("M");
        r.On(Shorts);
        Assert.True(r.Port.Temporary.Contains("M"));
        Assert.Equal(5, r.M().Priority);
        Assert.Contains(r.Lines(), l => l.Contains("M is held by a temporary setting"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-11")]
    public void Inherited_original_is_put_back_with_SetInherited()
    {
        var r = new GearRig();
        r.Port.Mod("M", ("G1", ["a", "b"], ["a"]));
        r.Port.Parent["M"] = new FakeGearPort.Setting { Enabled = false, Priority = 2, Options = { ["G1"] = ["a"] } };
        r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
        r.On(Shorts);
        Assert.True(r.Engine.Ledger["M"].Original.Inherits);
        Assert.False(r.M().Inherits);
        r.Off(Shorts);
        Assert.True(r.M().Inherits);
        Assert.Contains("M inherit → Success", r.Port.Writes);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-13")]
    public void ForgetAll_off_clears_without_writes_and_keeps_snapshot()
    {
        var r = ShortsOnM(out _);
        r.On(Shorts);
        r.Port.FakeObserver = new FakeGearObserver { Recording = true };
        int writes = r.Port.Writes.Count;
        r.Engine.ForgetAll("off");
        Assert.Empty(r.Engine.Ledger);
        Assert.False(r.Bag.Governs("M"));
        Assert.True(r.Engine.HasSnapshot);
        Assert.Equal(1, r.Engine.SnapshotLedgerCount);
        Assert.Equal(writes, r.Port.Writes.Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-16")]
    public void Unreadable_penumbra_writes_nothing()
    {
        var r = ShortsOnM(out _);
        r.Port.SettingsUnreadable = true;
        Assert.False(r.Engine.ApplyPlan(new GearPlan([], [Shorts], false)));
        Assert.Empty(r.Port.Writes);
        Assert.Empty(r.Engine.Active);
        r.Port.SettingsUnreadable = false;
        r.Port.CollectionUnreadable = true;
        Assert.False(r.Engine.ApplyNow(Shorts));
        Assert.Empty(r.Port.Writes);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-17")]
    public void Take_unpins_presets()
    {
        var r = ShortsOnM(out _);
        r.Port.Pinned.Add("M");
        r.On(Shorts);
        Assert.Equal(["M"], r.Port.Unpinned);
        Assert.Contains(r.Lines(), l => l.Contains("M's pinned preset unpinned by Legs legs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-18")]
    [Trait("Plan", "EDGE-gear-bindings-19")]
    public void SwitchOffOthers_switches_off_unticked_except_content_publishers()
    {
        var r = ShortsOnM(out var shorts);
        shorts.SwitchOffOthers = true;
        r.Port.Mod("N");
        r.Port.Set("N", true, 1);
        r.Port.Mod("Pack");
        r.Port.Set("Pack", true, 1);
        r.Port.Content.Add("Pack");
        r.On(Shorts);
        Assert.False(r.M("N").Enabled);
        Assert.True(r.M("Pack").Enabled);
        Assert.True(r.M().Enabled);
        r.Off(Shorts);
        Assert.True(r.M("N").Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-18")]
    [Trait("Plan", "EDGE-gear-bindings-19")]
    public void Zero_mod_binding_with_switch_off_is_valid()
    {
        var r = new GearRig().WithM();
        r.Port.Set("M", true, 1);
        r.Bind(Shorts, switchOffOthers: true);
        r.On(Shorts);
        Assert.False(r.M().Enabled);
        r.Off(Shorts);
        Assert.True(r.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void Update_recaptures_only_ticked_mods()
    {
        var r = ShortsOnM(out var shorts);
        shorts.Mods.Add(Mod("Gone", true, 3));
        r.Port.Mod("N");
        r.On(Shorts);
        var captured = new List<string>();
        Assert.True(GearBindingActions.Update(r.Engine, true, true, Shorts, dir =>
        {
            captured.Add(dir);
            return dir == "M" ? Mod("M", true, 6, ("G1", ["c"])) : null;
        }, DateTime.UtcNow));
        Assert.Equal(["M", "Gone"], captured);
        var b = r.Store.Find(Shorts)!;
        Assert.Equal(["M", "Gone"], b.Mods.Select(m => m.ModDirectory));
        Assert.Equal(6, b.Mods[0].Priority);
        Assert.Equal(3, b.Mods[1].Priority);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void ApplyNow_and_Update_refused_when_not_worn()
    {
        var r = ShortsOnM(out _);
        Assert.False(GearBindingActions.ApplyNow(r.Engine, featureOn: true, worn: false, Shorts));
        Assert.False(GearBindingActions.Update(r.Engine, true, false, Shorts, _ => Mod("M", false, 0), DateTime.UtcNow));
        Assert.False(GearBindingActions.ApplyNow(r.Engine, featureOn: false, worn: true, Shorts));
        Assert.Empty(r.Port.Writes);
        Assert.Empty(r.Engine.Active);
        Assert.Equal(5, r.Store.Find(Shorts)!.Mods[0].Priority);
        Assert.True(GearBindingActions.ApplyNow(r.Engine, true, true, Shorts));
        Assert.Equal(5, r.M().Priority);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-9")]
    [Trait("Plan", "EDGE-gear-bindings-25")]
    public void MoveMod_follows_ledger_claims_bagOwner_bag_and_snapshot()
    {
        var r = ShortsOnM(out _);
        r.Port.FakeObserver = new FakeGearObserver { Recording = true };
        r.On(Shorts);
        Assert.True(r.Engine.HasSnapshot);
        r.Port.FakeObserver.Recording = false;
        r.On(Boots);   // no binding: nothing

        r.Port.Mods["M2"] = r.Port.Mods["M"];
        r.Port.Own["M2"] = r.Port.Own["M"];
        r.Port.Mods.Remove("M");
        r.Port.Own.Remove("M");
        r.Engine.MoveMod("M", "M2");

        Assert.Equal("M2", r.Store.Find(Shorts)!.Mods[0].ModDirectory);
        Assert.True(r.Engine.Ledger.ContainsKey("M2"));
        Assert.True(r.Engine.ActiveFor(Shorts)!.Claims.ContainsKey("M2"));
        Assert.Equal(Shorts, r.Engine.BagOwnerOf("M2"));
        Assert.True(r.Bag.Governs("M2"));
        Assert.False(r.Bag.Governs("M"));

        r.Off(Shorts);
        Assert.Equal(1, r.M("M2").Priority);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-23")]
    public void Writes_are_one_suppressed_batch_with_one_recomposite()
    {
        var r = ShortsOnM(out _);
        r.Bind(Boots, Mod("M", true, 7, ("G1", ["c"])));
        r.Port.Mod("N");
        r.Store.Find(Boots)!.Mods.Add(Mod("N", true, 2));
        r.On(Shorts, Boots);
        Assert.Equal(0, r.Port.WritesOutsideSuppression);
        Assert.Equal(1, r.Port.Recomposites);
        r.Off(Shorts, Boots);
        Assert.Equal(2, r.Port.Recomposites);
        Assert.Equal(0, r.Port.WritesOutsideSuppression);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-41")]
    public void Observer_not_recording_is_never_asked()
    {
        var r = ShortsOnM(out _);
        r.Port.FakeObserver = new FakeGearObserver { Recording = false };
        r.On(Shorts);
        r.Off(Shorts);
        Assert.Empty(r.Port.FakeObserver.Calls);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-41")]
    public void Observer_refusal_skips_write()
    {
        var r = ShortsOnM(out _);
        r.Port.FakeObserver = new FakeGearObserver { Recording = true };
        r.Port.FakeObserver.Refuse["M"] = "record-failed";
        r.On(Shorts);
        Assert.Empty(r.Port.Writes);
        Assert.Empty(r.Engine.Ledger);
        Assert.Contains(r.Engine.LastDecision!.Skipped, s => s.Mod == "M" && s.Reason == "record-failed");

        var ok = ShortsOnM(out _);
        ok.Port.FakeObserver = new FakeGearObserver { Recording = true };
        ok.On(Shorts);
        Assert.Equal(["before M", "after M"], ok.Port.FakeObserver.Calls);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-46")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Snapshot_taken_once_at_first_change_while_recording()
    {
        var r = ShortsOnM(out _);
        r.Bind(Boots, Mod("M", true, 7, ("G1", ["c"])));
        r.On(Shorts);
        Assert.False(r.Engine.HasSnapshot);
        Assert.Equal(0, r.Engine.SnapshotLedgerCount);

        r.Port.FakeObserver = new FakeGearObserver { Recording = true };
        r.On(Boots);
        Assert.True(r.Engine.HasSnapshot);
        Assert.Equal(1, r.Engine.SnapshotLedgerCount);
        Assert.False(r.Engine.IsSessionCreated(Shorts));
        Assert.True(r.Engine.IsSessionCreated(Boots));
        r.Off(Boots);
        Assert.Equal(1, r.Engine.SnapshotLedgerCount);

        // Release work takes none.
        var s = ShortsOnM(out _);
        s.On(Shorts);
        s.Port.FakeObserver = new FakeGearObserver { Recording = true };
        s.Engine.SettleRelease(GearBindingPlanner.SlotOrder.ToDictionary(x => x, _ => 0UL), false);
        Assert.False(s.Engine.HasSnapshot);

        // After a yield cleared it, the next session mutation takes a fresh one.
        r.Remember(() => r.Engine.YieldToDesign());
        Assert.False(r.Engine.HasSnapshot);
        r.On(Shorts);
        Assert.True(r.Engine.HasSnapshot);
        Assert.Equal(0, r.Engine.SnapshotLedgerCount);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-46")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Quiesce_rolls_back_and_lists_session_keys()
    {
        var r = ShortsOnM(out _);
        r.Port.Mod("N");
        r.Bind(Boots, Mod("N", true, 2));
        r.On(Shorts);
        var pre = r.Engine.Ledger["M"];
        r.Port.FakeObserver = new FakeGearObserver { Recording = true };
        r.On(Boots);
        int publishes = r.ColorPublishes;

        var q = r.Engine.QuiesceHarness(true);
        Assert.True(q.RolledBack);
        Assert.Equal(1, q.Kept);
        Assert.Equal(1, q.Forgotten);
        Assert.Equal([Boots], r.Engine.QuiescedKeys);
        Assert.True(r.Engine.ReleaseOwed);
        Assert.Equal(pre, r.Engine.Ledger["M"]);
        Assert.False(r.Engine.Ledger.ContainsKey("N"));
        Assert.True(r.Bag.Governs("M"));
        Assert.False(r.Bag.Governs("N"));
        Assert.Equal(publishes + 1, r.ColorPublishes);   // N removed; no SetMod for M
        Assert.False(r.Engine.HasSnapshot);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-46")]
    public void Ownership_moved_during_session_is_rolled_back()
    {
        var r = ShortsOnM(out var shorts);
        shorts.Mods[0].Colors.Top = Rows(11);
        var boots = r.Bind(Boots, Mod("M", true, 7, ("G1", ["c"])));
        boots.Mods[0].Colors.Top = Rows(22);
        r.On(Shorts);
        r.Port.FakeObserver = new FakeGearObserver { Recording = true };
        r.On(Boots);
        Assert.Equal(Boots, r.Engine.Ledger["M"].Owner);

        r.Engine.QuiesceHarness(true);
        Assert.Equal(Shorts, r.Engine.Ledger["M"].Owner);
        Assert.Equal(1, r.Engine.Ledger["M"].Original.Priority);
        Assert.Equal(11, r.Bag.PeekRows("M", null, null)![0].Row);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-13")]
    [Trait("Plan", "EDGE-gear-bindings-46")]
    public void Quiesce_with_feature_off_forgets_and_clears_harness_state()
    {
        var r = ShortsOnM(out _);
        r.Port.FakeObserver = new FakeGearObserver { Recording = true };
        r.On(Shorts);
        r.Engine.QuiescedKeys.Add(Boots);
        int writes = r.Port.Writes.Count;
        var q = r.Engine.QuiesceHarness(false);
        Assert.False(q.RolledBack);
        Assert.Empty(r.Engine.Active);
        Assert.Empty(r.Engine.Ledger);
        Assert.False(r.Engine.HasSnapshot);
        Assert.Empty(r.Engine.QuiescedKeys);
        Assert.False(r.Engine.ReleaseOwed);
        Assert.Equal(writes, r.Port.Writes.Count);
    }

    private static Dictionary<string, ulong> Worn(params GearKey[] keys)
    {
        var d = GearBindingPlanner.SlotOrder.ToDictionary(s => s, _ => 0UL);
        foreach (var k in keys) d[k.Slot] = k.ItemId;
        return d;
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-52")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void SettleRelease_puts_back_pre_session_piece_not_worn()
    {
        var r = ShortsOnM(out _);
        r.Bind(Boots, Mod("M", true, 7, ("G1", ["c"])));
        r.On(Boots); r.On(Shorts);
        r.Port.FakeObserver = new FakeGearObserver { Recording = true };
        var rel = r.Engine.SettleRelease(Worn(Boots), designActive: false);
        Assert.False(rel.NeedsPenumbra);
        Assert.Contains(rel.Released, x => x.Key == Shorts && x.From == "active" && x.Result == "put-back");
        Assert.Contains(r.Engine.LastDecision!.Steps, s => s.Step == "handed-over");
        Assert.Empty(r.Port.FakeObserver.Calls);
        Assert.Equal(7, r.M().Priority);

        var c = ShortsOnM(out _);
        c.On(Shorts);
        c.Port.Own["M"].Priority = 40;
        c.Engine.SettleRelease(Worn(), false);
        Assert.Contains(c.Engine.LastDecision!.Steps, s => s.Step == "switched-off");
        Assert.Equal((false, 40), (c.M().Enabled, c.M().Priority));

        var n = ShortsOnM(out _);
        n.On(Shorts);
        n.Engine.QuiescedKeys.Add(Boots);
        n.Port.SettingsUnreadable = true;
        var need = n.Engine.SettleRelease(Worn(), false);
        Assert.True(need.NeedsPenumbra);
        Assert.NotNull(n.Engine.ActiveFor(Shorts));
        Assert.Contains(Boots, n.Engine.QuiescedKeys);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-46")]
    [Trait("Plan", "EDGE-gear-bindings-52")]
    public void SettleRelease_republishes_worn_quiesced_keys_colours_only()
    {
        var r = ShortsOnM(out _);
        r.Engine.QuiescedKeys.Add(Shorts);
        var designOn = r.Engine.SettleRelease(Worn(Shorts), designActive: true);
        Assert.Empty(designOn.Released);
        Assert.Empty(r.Engine.Active);
        Assert.Empty(r.Engine.QuiescedKeys);
        Assert.False(r.Engine.ReleaseOwed);

        var s = ShortsOnM(out _);
        s.Engine.QuiescedKeys.Add(Shorts);
        s.Engine.QuiescedKeys.Add(Boots);   // not bound
        var rel = s.Engine.SettleRelease(Worn(Shorts, Boots), designActive: false);
        Assert.Contains(rel.Released, x => x.Key == Shorts && x.From == "quiesced" && x.Result == "republished");
        Assert.Contains(rel.Released, x => x.Key == Boots && x.Result == "not-bound");
        Assert.True(s.Engine.ActiveFor(Shorts)!.OverridesOnly);
        Assert.Empty(s.Port.Writes);
        Assert.Empty(s.Engine.QuiescedKeys);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-65")]
    public void UI_ApplyNow_on_pre_session_piece_while_recording_is_rolled_back()
    {
        var r = ShortsOnM(out var shorts);
        r.Bind(Boots, Mod("M", true, 7, ("G1", ["c"])));
        r.On(Boots); r.On(Shorts);
        r.Port.FakeObserver = new FakeGearObserver { Recording = true };

        // A UI Update during the session saves the binding; the engine is rolled back, the store keeps it.
        var updated = GearBindingActions.Recaptured(shorts, _ => Mod("M", true, 6, ("G1", ["a"])), DateTime.UtcNow);
        r.Engine.Recapture(Shorts, updated);
        r.Engine.QuiesceHarness(true);
        Assert.Same(updated, r.Store.Find(Shorts));
        Assert.Same(shorts, r.Engine.ActiveFor(Shorts)!.Binding);   // the stale binding object (known limit)

        // A HandTo to it writes the old captured value.
        r.Port.FakeObserver.Recording = false;
        r.Engine.ApplyPlan(new GearPlan([], [Gloves], false));
        r.Engine.ApplyNow(Boots);
        r.Engine.ApplyPlan(new GearPlan([Boots], [], false));
        Assert.Equal(5, r.M().Priority);

        // A rolled-back application whose binding was removed is dropped.
        var u = ShortsOnM(out _);
        u.On(Shorts);
        u.Port.FakeObserver = new FakeGearObserver { Recording = true };
        u.Engine.Unbind(Shorts);
        u.Engine.QuiesceHarness(true);
        Assert.Null(u.Engine.ActiveFor(Shorts));
        Assert.Empty(u.Engine.Ledger);
    }
}
