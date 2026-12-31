using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Proteus.Gui;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.AutoRefitTargetsTests;

namespace Proteus.Tests;

/// <summary>
/// "None" for a part in Settings > Body refit: gear worn in that slot is left alone. What is saved, what picking a body
/// does beside it, what the panel shows, and which pieces the walk leaves. What a None piece may not lose to another
/// piece's refit is <see cref="RefitPartNoneGuardTests"/>.
/// </summary>
public class RefitPartNoneTests
{
    private const string Watcher = "Proteus/Services/AutoRefit/AutoRefitWatcher.cs";
    private const string Accessories = "Proteus/Services/AutoRefit/AutoRefitWatcher.Accessories.cs";
    private const string Panel = "Proteus/Gui/AutoRefitPanel.cs";

    private static AutoRefitPreference SetUp(params string[] none)
    {
        var pref = new AutoRefitPreference();
        AutoRefitDecisions.ChooseBody(pref, "_top", Bibo, "0201", canReadWorn: false);
        foreach (string slot in none) pref.SetNone(slot);
        return pref;
    }

    private static AutoRefitPreference AllNone() => SetUp("_top", "_dwn", "_glv", "_sho");

    private static AutoRefitTargets At(AutoRefitPreference pref) => new(pref, Find, "0201");

    private static IEnumerable<string> Bodies(AutoRefitPreference pref) => AutoRefitDecisions.Slots.Select(pref.BodyOf);

    private static void InOrder(string text, params string[] parts)
    {
        int from = 0;
        foreach (string part in parts)
        {
            int at = text.IndexOf(part, from, StringComparison.Ordinal);
            Assert.True(at >= 0, $"\"{part}\" is missing or out of order");
            from = at + part.Length;
        }
    }

    // ── what is saved ────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-refit-part-none-1")]
    public void None_row_shows_none_and_no_size()
    {
        var pref = ConfigJson.Read<AutoRefitPreference>(ConfigJson.Serialize(SetUp("_dwn", "_glv")))!;   // [AC-1] kept over a reload
        var rows = AutoRefitPanel.Rows(pref, Find, "0201");
        Assert.Equal([false, true, true, false], rows.Select(r => r.None));
        foreach (var row in rows.Where(r => r.None))
        {
            Assert.Equal("", row.BodyDir);
            Assert.Null(row.Body);
            Assert.Null(row.Shown);
            Assert.False(row.Missing);
        }
        Assert.Equal(Bibo, rows[0].Body);
    }

    [Fact]
    [Trait("Plan", "AC-refit-part-none-9")]
    public void Old_json_reads_without_none_and_behaves_the_same()
    {
        var legacy = ConfigJson.Read<AutoRefitPreference>("""{ "CollectionName": "c", "BodyDir": "Bibo+", "Chest": { "Rel": "top/m.mdl" } }""")!;
        Assert.Empty(legacy.NotRefitted);
        Assert.True(legacy.HasAnyBody());
        Assert.All(AutoRefitDecisions.Slots, s => Assert.False(legacy.IsNone(s)));
        Assert.Equal(["Bibo+", "Bibo+", "Bibo+", "Bibo+"], Bodies(legacy));
        var perPart = ConfigJson.Read<AutoRefitPreference>("""{ "BodyDir": "YAB+", "LegsBody": "YAB+" }""")!;
        Assert.Equal(["", "YAB+", "", ""], Bodies(perPart));
        Assert.All(AutoRefitDecisions.WornSlots, s => Assert.False(AutoRefitDecisions.LeftByNone(perPart, s)));
    }

    /// <summary>The members an older build reads.</summary>
    private sealed class Older
    {
        public string BodyDir { get; set; } = "?";
        public string ChestBody { get; set; } = "?";
        public string LegsBody { get; set; } = "?";
        public BodySizeRef? Chest { get; set; }
    }

    [Fact]
    [Trait("Plan", "AC-refit-part-none-9")]
    public void An_older_build_reads_none_as_no_body()
    {
        var older = JsonConvert.DeserializeObject<Older>(ConfigJson.Serialize(SetUp("_top")))!;
        Assert.Equal(("Bibo+", "", "Bibo+"), (older.BodyDir, older.ChestBody, older.LegsBody));
        Assert.Null(older.Chest);
        Assert.Equal("", JsonConvert.DeserializeObject<Older>(ConfigJson.Serialize(AllNone()))!.BodyDir);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-1")]
    public void None_on_a_legacy_preference_keeps_the_other_parts()
    {
        var pref = new AutoRefitPreference { LegacyBodyDir = Bibo.Dir, Chest = Ref(Bibo, "_top", "L"), Legs = Ref(Bibo, "_dwn", "L") };
        pref.SetNone("_top");
        Assert.Equal(["", "Bibo+", "Bibo+", "Bibo+"], Bodies(pref));
        Assert.Null(pref.Chest);
        Assert.Equal("L", pref.Legs!.Name);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-2")]
    public void The_last_body_removed_does_not_come_back()
    {
        var pref = AllNone();
        Assert.All(Bodies(pref), b => Assert.Equal("", b));
        Assert.Contains("\"BodyDir\": \"\"", ConfigJson.Serialize(pref));

        // The same without None: the last part's body taken away.
        var only = new AutoRefitPreference();
        only.SetBody("_dwn", "Bibo+");
        only.SetBody("_dwn", "");
        Assert.False(only.HasAnyBody());
        Assert.All(Bodies(only), b => Assert.Equal("", b));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-3")]
    public void None_on_a_new_preference()
    {
        var pref = new AutoRefitPreference();
        pref.SetNone("_dwn");
        pref.SetNone("_nek");   // no part of the table
        Assert.True(pref.IsNone("_dwn"));
        Assert.Equal(["_dwn"], pref.NotRefitted);
        Assert.False(pref.HasAnyBody());
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-22")]
    public void Copy_carries_none_apart()
    {
        var pref = SetUp("_dwn");
        var copy = pref.Copy();
        Assert.True(copy.IsNone("_dwn"));
        copy.SetNone("_top");
        Assert.False(pref.IsNone("_top"));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-21")]
    public void Harness_preference_text_keeps_none()
    {
        // The harness keeps the preference as this text and reads it back (HarnessBindingAdapter).
        var pref = SetUp("_sho");
        string text = ConfigJson.Serialize(pref);
        Assert.Equal(text, ConfigJson.Serialize(ConfigJson.Read<AutoRefitPreference>(text)!));
        Assert.True(ConfigJson.Read<AutoRefitPreference>(text)!.IsNone("_sho"));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-20")]
    public void Forget_clears_none()
    {
        var config = new Configuration();
        config.AutoRefitByCollection["c"] = SetUp("_top");
        config.AutoRefitByCollection.Remove("c");   // what the button does
        config.AutoRefitByCollection.TryGetValue("c", out var gone);
        Assert.All(AutoRefitPanel.Rows(gone, Find, "0201"), r => Assert.False(r.None));
        Assert.Contains("config.AutoRefitByCollection.Remove(key);", SourceText.Method(Panel, "public void Draw()"));
    }

    // ── picking a body ───────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-refit-part-none-4")]
    public void First_body_skips_none_parts()
    {
        var pref = new AutoRefitPreference();
        pref.SetNone("_top");
        pref.SetNone("_glv");
        var first = AutoRefitDecisions.ChooseBody(pref, "_dwn", Bibo, "0201", canReadWorn: false);
        Assert.Equal(["", "Bibo+", "", "Bibo+"], Bodies(pref));
        Assert.Equal(["_dwn"], first);
        Assert.True(pref.IsNone("_top") && pref.IsNone("_glv"));
        Assert.Null(pref.Chest);
    }

    [Fact]
    [Trait("Plan", "AC-refit-part-none-4")]
    public void None_alone_is_no_body()
    {
        var pref = new AutoRefitPreference();
        pref.SetNone("_top");
        Assert.False(pref.HasAnyBody());
        Assert.False(AutoRefitPanel.CanRunNow(true, pref, false));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-4")]
    public void All_none_then_one_body_fills_only_that_part()
    {
        var pref = AllNone();
        AutoRefitDecisions.ChooseBody(pref, "_dwn", Yab, "0201", canReadWorn: false);
        Assert.Equal(["", "YAB+", "", ""], Bodies(pref));
        Assert.Equal(["_glv", "_sho", "_top"], pref.NotRefitted.Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Plan", "AC-refit-part-none-5")]
    public void Picking_a_body_clears_none()
    {
        var pref = SetUp("_dwn");
        AutoRefitDecisions.ChooseBody(pref, "_dwn", Bibo, "0201", canReadWorn: true);
        Assert.False(pref.IsNone("_dwn"));
        Assert.Equal("Bibo+", pref.BodyOf("_dwn"));
        Assert.False(pref.PendingFill["_dwn"]);   // waits for the size worn, as any later pick
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-5")]
    public void A_body_without_the_race_leaves_none()
    {
        var pref = new AutoRefitPreference();
        pref.SetNone("_top");
        AutoRefitDecisions.ChooseBody(pref, "_top", Bibo, "0101", canReadWorn: false);
        Assert.True(pref.IsNone("_top"));
        Assert.False(pref.HasAnyBody());
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-6")]
    public void A_late_worn_reading_fills_nothing()
    {
        var pref = new AutoRefitPreference();
        AutoRefitDecisions.ChooseBody(pref, "_top", Bibo, "0201", canReadWorn: true);
        var readIn = AutoRefitDecisions.Slots.ToDictionary(s => s, pref.BodyOf, StringComparer.Ordinal);
        var worn = new Dictionary<string, BodyOption?>
        {
            ["_top"] = Bibo.Catalog.For("_top").First(o => o.Name == "L"),
            ["_dwn"] = Bibo.Catalog.For("_dwn").First(o => o.Name == "L"),
        };
        pref.SetNone("_top");
        Assert.True(AutoRefitDecisions.ApplySnapshot(pref, new AutoRefitTargets(pref, Find, "0201", worn), readIn, out var prefilled));
        Assert.Empty(prefilled);
        Assert.Null(pref.Chest);
        Assert.True(pref.IsNone("_top"));
        Assert.Equal("L", pref.Legs!.Name);
    }

    // ── the panel ────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-refit-part-none-1")]
    [Trait("Plan", "EDGE-refit-part-none-19")]
    public void None_entry_is_drawn_before_the_list_can_return_early()
    {
        string combo = SourceText.Method(Panel, "private void DrawBodyCombo(");
        InOrder(combo, "row.None ? s.None", "watcher.RefreshBodies()", "ImGui.Selectable(s.None + id, row.None)", "s.FindingBodies", "s.NoBodies",
                "ComboSearch.Box(");
        Assert.Contains("SetNone(row.Slot)", combo);
        Assert.Contains("Where(p => p != row.Slot)", combo);   // no longer named as given a first size
    }

    [Fact]
    [Trait("Plan", "AC-refit-part-none-7")]
    [Trait("Plan", "EDGE-refit-part-none-10")]
    public void The_hint_shows_when_none_leaves_other_gear()
    {
        Assert.False(AutoRefitPanel.EndsLeft(null));
        Assert.False(AutoRefitPanel.EndsLeft(SetUp()));
        Assert.True(AutoRefitPanel.EndsLeft(SetUp("_top")));
        Assert.True(AutoRefitPanel.EndsLeft(SetUp("_dwn")));
        Assert.False(AutoRefitPanel.EndsLeft(SetUp("_dwn", "_sho")));
        Assert.False(AutoRefitPanel.EndsLeft(SetUp("_glv", "_sho")));
        Assert.False(AutoRefitPanel.EndsLeft(AllNone()));

        // [EDGE-10] Hands still matched: by the legs now.
        var pref = SetUp("_top");
        var hands = AutoRefitPanel.Rows(pref, Find, "0201")[2];
        Assert.True(hands.Matched);
        Assert.Equal("M", hands.Shown!.Name);
        Assert.Equal(At(pref).Chosen("_dwn"), At(pref).Anchor);
        Assert.Contains("if (EndsLeft(pref))", SourceText.Method(Panel, "private void DrawParts("));
    }

    [Fact]
    [Trait("Plan", "AC-refit-part-none-8")]
    public void All_none_disables_run_now_and_warns_of_nothing()
    {
        var pref = AllNone();
        Assert.False(AutoRefitPanel.CanRunNow(true, pref, false));
        Assert.False(pref.HasAnyBody());   // the "No body chosen" hint
        Assert.All(AutoRefitPanel.Rows(pref, Find, "0201"), r => Assert.True(r is { None: true, Missing: false, NoSizesForSex: false }));
        Assert.Null(At(pref).RueSides());
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-18")]
    public void None_parts_are_on_no_side_of_the_rue_line()
    {
        var pref = SetUp();
        AutoRefitDecisions.ChooseBody(pref, "_dwn", Rue, "0201", canReadWorn: false);
        Assert.NotNull(At(pref).RueSides());
        foreach (string slot in new[] { "_top", "_glv", "_sho" }) pref.SetNone(slot);
        Assert.Null(At(pref).RueSides());
    }

    // ── which pieces are left ────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-refit-part-none-2")]
    [Trait("Plan", "AC-refit-part-none-7")]
    [Trait("Plan", "EDGE-refit-part-none-11")]
    [Trait("Plan", "EDGE-refit-part-none-15")]
    public void LeftByNone_by_slot()
    {
        string[] Left(params string[] none)
            => AutoRefitDecisions.WornSlots.Where(s => AutoRefitDecisions.LeftByNone(SetUp(none), s)).ToArray();
        Assert.Empty(Left());
        Assert.Equal(["_top", "_glv", "_nek", "_ear", "_wrs", "_rir", "_ril"], Left("_top"));
        Assert.Equal(["_dwn", "_sho"], Left("_dwn"));
        Assert.Equal(["_glv"], Left("_glv"));
        Assert.Equal(["_sho"], Left("_sho"));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-11")]
    public void Hands_none_leaves_the_chest_target()
    {
        var pref = SetUp("_glv");
        Assert.Equal("M", At(pref).TargetFor("_top", "_top")!.Name);
        Assert.Null(At(pref).TargetFor("_glv", "_glv"));
    }

    [Fact]
    [Trait("Plan", "AC-refit-part-none-6")]
    [Trait("Plan", "EDGE-refit-part-none-12")]
    public void A_dress_with_legs_none()
    {
        var pref = SetUp("_dwn");
        Assert.False(AutoRefitDecisions.LeftByNone(pref, "_top"));
        var targets = At(pref);
        var to = targets.Chosen("_top")!;
        BodyOption From(BodyModIndex.Entry body, string slot) => body.Catalog.For(slot).First(o => o.Name == "M");

        // Made on the chest's body: its legs go along on it.
        var stays = targets.PlanParts("_top", Bibo, to, Bibo.Dir, Bibo.Catalog.For("_top").First(o => o.Name == "L"),
                                      [("_dwn", Bibo.Catalog.For("_dwn").First(o => o.Name == "L"))]);
        Assert.Equal((Bibo, "_dwn"), (Assert.Single(stays.Others).Body, stays.Others[0].Slot));

        // Made on another: left out, and not said.
        var moves = targets.PlanParts("_top", Bibo, to, Yab.Dir, From(Yab, "_top"), [("_dwn", From(Yab, "_dwn"))]);
        Assert.Empty(moves.Others);
        Assert.False(Assert.Single(moves.Left).Listed);
    }

    [Fact]
    [Trait("Plan", "AC-refit-part-none-2")]
    [Trait("Plan", "EDGE-refit-part-none-8")]
    [Trait("Plan", "EDGE-refit-part-none-9")]
    public void WalkSlot_gates_none_first()
    {
        string slot = SourceText.Method(Watcher, "private string WalkSlot(");
        InOrder(slot, "LeftByNone(pref, slot)", "\"skipped:PartNone\"", "ShouldRefit(", "OwnRefitSource.Resolve(", "SayUntraced(",
                "pref.Declined.Remove(", "Enqueue(");
        string gate = slot[..slot.IndexOf("\"skipped:PartNone\"", StringComparison.Ordinal)];
        Assert.DoesNotContain("Say", gate);
        Assert.DoesNotContain("Chat", gate);
        Assert.DoesNotContain("log.Information", gate);
        Assert.Contains("WalkSlot(slot, now, resolvedOf, pref,", SourceText.Method(Watcher, "private void Walk()"));
        Assert.Contains("WalkSlot(slot, now, resolvedOf, pref,", SourceText.Read("Proteus/Services/AutoRefit/AutoRefitWatcher.Harness.cs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-7")]
    public void Gather_asks_the_same_predicate()
        => InOrder(SourceText.Method(Watcher, "private Gathered? Gather("), "HasAnyBody()", "LeftByNone(pref, r.Slot)", "return null;",
                   "penumbra.GetAllMods()");

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-7")]
    public void Jewellery_queued_before_none_was_picked_is_not_switched_back()
        => InOrder(SourceText.Method(Accessories, "private async Task RunAccessory("), "KnownJewellery(", "r.Remake != null",
                   "PreferenceOf(r.Collection)", "now.IsNone(\"_dwn\")", "LeftByNone(now, r.Slot)", "return;", "SwitchBackToSource(");

    // ── accessories, with the legs None ──────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-16")]
    public void Legs_none_still_covers_the_chest()
    {
        Assert.False(AutoRefitDecisions.LeftByNone(SetUp("_dwn"), "_nek"));
        Assert.Equal(["_top"], new AccessoryCover.Cover(0.6f, 0).Covered(_ => false));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-17")]
    public void Legs_none_leaves_quietly_at_both_exits()
    {
        string run = SourceText.Method(Accessories, "private async Task RunAccessory(");
        InOrder(run, "KnownJewellery(", "if (r.LegsNone", "return;", "SwitchBackToSource(", "covered.Count == 0", "await UseExisting(",
                "if (g.Preference.IsNone(\"_dwn\"))", "return;", "SwitchBackToSource(", "Chat.AutoRefit.Accessory.Jewellery.Fmt");
        Assert.Contains("LegsNone: pref.IsNone(\"_dwn\")", SourceText.Method(Watcher, "private string WalkSlot("));
    }
}
