using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;
using Worn = Proteus.Services.AutoRefitDecisions.Worn;

namespace Proteus.Tests;

/// <summary>
/// #100: a piece drawn from the Studio's live preview is the mod's own file standing in, and comes down again. Neither the
/// push nor the take-down is a change; a shoe, glove or accessory waits while its chest or legs piece is previewed.
/// </summary>
public partial class AutoRefitDecisionsTests
{
    private const string Legs = "chara/equipment/e6255/model/c0201e6255_dwn.mdl";
    private const string Shoes = "chara/equipment/e6255/model/c0201e6255_sho.mdl";
    private const string Gloves = "chara/equipment/e6255/model/c0201e6255_glv.mdl";
    private const string Ring = "chara/accessory/a0001/model/c0201a0001_ril.mdl";
    private const string OtherCoat = "chara/equipment/e0777/model/c0201e0777_top.mdl";
    private const string ManagedRoot = @"C:\Penumbra\Proteus";

    private static readonly string PrivatePreview = Path.Combine(Path.GetTempPath(), "proteus-live-brush", "1-ab12cd34-000001.mdl");
    private const string SharedPreview = @"C:\Penumbra\Proteus\LivePreview\1-ab12cd34-000002.mdl";

    private static bool IsPreview(string p) => LiveBrushPreview.IsPreviewFile(p, ManagedRoot);

    private static readonly Worn OldCoat = new(Coat, "Old Thing", "top.mdl");
    private static readonly Worn OldLegs = new(Legs, "Old Thing", "dwn.mdl");

    /// <summary>What the walk reads while a slot is drawn from a private preview: a file outside the mods.</summary>
    private static Worn UnderPrivate(string gamePath) => new(gamePath, null, null);

    /// <summary>What the walk reads while a slot is drawn from a shared preview: inside Proteus's own mod.</summary>
    private static Worn UnderShared(string gamePath)
        => new(gamePath, SidecarDiscoveryService.ManagedModDir, "LivePreview/1-ab12cd34-000002.mdl");

    private static HashSet<string> Set(params string[] slots) => new(slots, StringComparer.Ordinal);

    /// <summary>A watcher's state across walks, stepped as <c>Walk</c> steps it.</summary>
    private sealed class Walker(Dictionary<string, Worn>? look = null)
    {
        public Dictionary<string, Worn>? Look = look;
        public Dictionary<string, string> Note = new(StringComparer.Ordinal);

        public AutoRefitDecisions.PreviewStepResult Step(Dictionary<string, Worn> read, HashSet<string> previewed,
                                                         bool all = false, Func<string, bool>? mayRefit = null)
        {
            var step = AutoRefitDecisions.PreviewStep(Look, read, previewed, Note, all, mayRefit ?? (_ => true));
            Look = step.Look;
            Note = step.NoteOnly;
            return step;
        }

        /// <summary>A job's Abandon on a preview: the slot is forgotten.</summary>
        public void Forget(string slot) => Look?.Remove(slot);
    }

    private static Dictionary<string, Worn> Read(params (string Slot, Worn Worn)[] slots)
        => slots.ToDictionary(s => s.Slot, s => s.Worn, StringComparer.Ordinal);

    // ── the walk's look ──────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-1")]
    public void PreviewStep_private_preview_reads_as_the_last_look()
    {
        var previewed = AutoRefitDecisions.PreviewedSlots([("_top", PrivatePreview)], IsPreview);
        var w = new Walker(Read(("_top", OldCoat)));
        var step = w.Step(Read(("_top", UnderPrivate(Coat))), previewed);

        Assert.Equal(OldCoat, step.Look["_top"]);
        Assert.Empty(step.Changed);
        Assert.Equal(["_top"], step.Previewed);
    }

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-1")]
    public void PreviewStep_shared_preview_reads_as_the_last_look()
    {
        var previewed = AutoRefitDecisions.PreviewedSlots([("_top", SharedPreview)], IsPreview);
        var w = new Walker(Read(("_top", OldCoat)));
        var step = w.Step(Read(("_top", UnderShared(Coat))), previewed);

        Assert.Equal(OldCoat, step.Look["_top"]);
        Assert.Empty(step.Changed);
        Assert.Equal(["_top"], step.Previewed);
    }

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-2")]
    public void Sequence_push_push_down_is_no_change()
    {
        var w = new Walker(Read(("_top", OldCoat)));
        Assert.Empty(w.Step(Read(("_top", UnderPrivate(Coat))), Set("_top")).Changed);
        Assert.Empty(w.Step(Read(("_top", UnderShared(Coat))), Set("_top")).Changed);
        Assert.Empty(w.Step(Read(("_top", OldCoat)), Set()).Changed);
        Assert.Equal(OldCoat, w.Look!["_top"]);
    }

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-2")]
    public void Rapid_previews_one_after_another_are_no_change()
    {
        var w = new Walker(Read(("_top", OldCoat)));
        for (int i = 0; i < 10; i++)
        {
            var step = i % 2 == 0
                ? w.Step(Read(("_top", UnderPrivate(Coat))), Set("_top"))
                : w.Step(Read(("_top", OldCoat)), Set());
            Assert.Empty(step.Changed);
            Assert.Empty(step.Deferred);
        }
    }

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-3")]
    public void Another_slot_put_on_under_a_preview_still_counts()
    {
        var w = new Walker(Read(("_top", OldCoat)));
        var step = w.Step(Read(("_top", UnderPrivate(Coat)), ("_dwn", OldLegs)), Set("_top"));
        Assert.Equal(["_dwn"], step.Changed);
        Assert.Equal(OldLegs, step.Look["_dwn"]);
    }

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-3")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-4")]
    public void Item_switched_to_another_mod_behind_a_preview_counts_once_down()
    {
        var newCoat = new Worn(Coat, "New Thing", "top.mdl");
        var w = new Walker(Read(("_top", OldCoat)));
        Assert.Empty(w.Step(Read(("_top", UnderPrivate(Coat))), Set("_top")).Changed);
        Assert.Equal(["_top"], w.Step(Read(("_top", newCoat)), Set()).Changed);
        Assert.Empty(w.Step(Read(("_top", newCoat)), Set()).Changed);
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-1")]
    public void Sequence_first_look_with_preview_up_then_down_is_no_job()
    {
        var w = new Walker();
        var first = w.Step(Read(("_top", UnderPrivate(Coat))), Set("_top"));
        Assert.Empty(first.Changed);
        Assert.False(first.Look.ContainsKey("_top"));
        Assert.Equal(Coat, first.NoteOnly["_top"]);

        var down = w.Step(Read(("_top", OldCoat)), Set());
        Assert.Empty(down.Changed);
        Assert.Empty(down.NoteOnly);
        Assert.Equal(OldCoat, down.Look["_top"]);
        Assert.Empty(w.Step(Read(("_top", OldCoat)), Set()).Changed);
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-17")]
    [Trait("Plan", "AC-100-154-preview-redirects-3")]
    public void Sequence_first_look_with_preview_up_then_another_item_in_that_slot_is_refitted()
    {
        var w = new Walker();
        w.Step(Read(("_top", UnderPrivate(Coat))), Set("_top"));
        var other = w.Step(Read(("_top", new Worn(OtherCoat, "Old Thing", "other.mdl"))), Set());
        Assert.Equal(["_top"], other.Changed);
        Assert.Empty(other.NoteOnly);
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-2")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-6")]
    public void Sequence_forgotten_slot_under_preview_then_down_is_counted()
    {
        var w = new Walker(Read(("_top", OldCoat)));
        w.Step(Read(("_top", UnderPrivate(Coat))), Set("_top"));
        w.Forget("_top");   // the queued job's Abandon on the preview

        var still = w.Step(Read(("_top", UnderPrivate(Coat))), Set("_top"));
        Assert.Empty(still.Changed);
        Assert.False(still.Look.ContainsKey("_top"));
        Assert.Empty(still.NoteOnly);   // not a first look: nothing noted

        Assert.Equal(["_top"], w.Step(Read(("_top", OldCoat)), Set()).Changed);
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-3")]
    public void Another_item_in_the_previewed_slot_counts_when_drawn_for_real()
    {
        var w = new Walker(Read(("_top", OldCoat)));
        w.Step(Read(("_top", UnderPrivate(Coat))), Set("_top"));
        Assert.Equal(["_top"], w.Step(Read(("_top", new Worn(OtherCoat, "Old Thing", "other.mdl"))), Set()).Changed);
    }

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-6")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-5")]
    public void Forced_step_leaves_previewed_slots_out_and_lists_every_one()
    {
        // Carried: the last look saw the coat, so it is kept and not walked.
        var carried = new Walker(Read(("_top", OldCoat), ("_dwn", OldLegs)))
            .Step(Read(("_top", UnderPrivate(Coat)), ("_dwn", OldLegs)), Set("_top"), all: true);
        Assert.Equal(["_dwn"], carried.Changed);
        Assert.Equal(["_top"], carried.Previewed);
        Assert.Equal(OldCoat, carried.Look["_top"]);

        // Left out: a first look never saw it.
        var leftOut = new Walker()
            .Step(Read(("_top", UnderPrivate(Coat)), ("_dwn", UnderShared(Legs))), Set("_top", "_dwn"), all: true);
        Assert.Empty(leftOut.Changed);
        Assert.Equal(["_dwn", "_top"], leftOut.Previewed);
        Assert.Empty(leftOut.Look);
    }

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-7")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-15")]
    public void Dependents_wait_for_a_previewed_partner()
    {
        var shoes = new Worn(Shoes, "Boots", "sho.mdl");
        var gloves = new Worn(Gloves, "Gloves", "glv.mdl");
        var ring = new Worn(Ring, "Rings", "ril.mdl");

        foreach (bool all in new[] { false, true })
        {
            var w = new Walker(Read(("_top", OldCoat)));
            var up = w.Step(Read(("_top", UnderPrivate(Coat)), ("_sho", shoes), ("_glv", gloves), ("_ril", ring)), Set("_top"), all);
            Assert.Empty(up.Changed);
            Assert.Equal(["_glv", "_ril", "_sho"], up.Deferred.Order(StringComparer.Ordinal));
            Assert.False(up.Look.ContainsKey("_sho"));
            Assert.False(up.Look.ContainsKey("_glv"));
            Assert.False(up.Look.ContainsKey("_ril"));

            var down = w.Step(Read(("_top", OldCoat), ("_sho", shoes), ("_glv", gloves), ("_ril", ring)), Set());
            Assert.Equal(["_glv", "_sho", "_ril"], down.Changed);
            Assert.Empty(down.Deferred);
        }
    }

    [Theory]
    [Trait("Plan", "AC-100-154-preview-redirects-7")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-15")]
    [InlineData("_sho", "_top", true)]
    [InlineData("_glv", "_dwn", true)]
    [InlineData("_ril", "_top", true)]
    [InlineData("_ear", "_dwn", true)]
    [InlineData("_nek", "_top,_dwn", true)]
    [InlineData("_dwn", "_top", false)]
    [InlineData("_top", "_dwn", false)]
    [InlineData("_sho", "_glv", false)]
    [InlineData("_nek", "_sho", false)]
    [InlineData("_sho", "", false)]
    public void WaitsForPartner_rule(string slot, string previewed, bool waits)
        => Assert.Equal(waits, AutoRefitDecisions.WaitsForPartner(slot,
            Set(previewed.Split(',', StringSplitOptions.RemoveEmptyEntries))));

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-31")]
    public void A_dependent_ShouldRefit_refuses_is_never_deferred()
    {
        var ring = new Worn(Ring, null, null);   // the game's own ring: GameAccessory
        var step = new Walker(Read(("_top", OldCoat)))
            .Step(Read(("_top", UnderPrivate(Coat)), ("_ril", ring)), Set("_top"), mayRefit: s => s != "_ril");
        Assert.Equal(["_ril"], step.Changed);
        Assert.Empty(step.Deferred);
        Assert.Equal(ring, step.Look["_ril"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-30")]
    public void A_note_only_entry_for_a_slot_no_longer_read_is_dropped()
    {
        var w = new Walker();
        Assert.Equal(Coat, w.Step(Read(("_top", UnderPrivate(Coat))), Set("_top")).NoteOnly["_top"]);
        Assert.Empty(w.Step(Read(), Set()).NoteOnly);   // taken off: neither read nor previewed
        Assert.Equal(["_top"], w.Step(Read(("_top", OldCoat)), Set()).Changed);   // put on for real: counts
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-23")]
    public void A_preview_that_never_comes_down_keeps_the_slot_carried()
    {
        var w = new Walker(Read(("_top", OldCoat)));
        for (int i = 0; i < 20; i++)
        {
            var step = w.Step(Read(("_top", UnderPrivate(Coat))), Set("_top"));
            Assert.Empty(step.Changed);
            Assert.Equal(OldCoat, step.Look["_top"]);
        }
    }

    // ── which slots are previewed ───────────────────────────────────────────

    private static bool Throws(string? p) => throw new InvalidOperationException("asked about " + (p ?? "null"));

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-25")]
    public void DrawnFromPreview_null_is_false_without_asking()
    {
        Assert.False(AutoRefitDecisions.DrawnFromPreview(null, Throws));
        Assert.Empty(AutoRefitDecisions.PreviewedSlots([("_top", null), ("_dwn", null)], Throws));
        Assert.Equal(["_dwn"], AutoRefitDecisions.PreviewedSlots([("_top", null), ("_dwn", PrivatePreview)], IsPreview));
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-25")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-22")]
    public void Reresolved_under_a_preview_and_as_game_gear()
    {
        // A mod piece now the game's own: abandoned, and no preview asked about.
        Assert.Equal(AutoRefitDecisions.Reread.Abandon, AutoRefitDecisions.Reresolved(OldCoat, new Worn(Coat, null, null)));
        Assert.False(AutoRefitDecisions.DrawnFromPreview(null, Throws));

        // The game's own coat under a private preview reads as the game's own still: the job goes on (WalkSlot's own
        // preview check leaves it).
        var vanilla = new Worn(Coat, null, null);
        Assert.Equal(AutoRefitDecisions.Reread.Proceed, AutoRefitDecisions.Reresolved(vanilla, UnderPrivate(Coat)));

        // A mod piece under either preview: abandoned, and recognised as a preview so the slot is forgotten.
        Assert.Equal(AutoRefitDecisions.Reread.Abandon, AutoRefitDecisions.Reresolved(OldCoat, UnderPrivate(Coat)));
        Assert.True(AutoRefitDecisions.DrawnFromPreview(PrivatePreview, IsPreview));
        Assert.Equal(AutoRefitDecisions.Reread.Abandon, AutoRefitDecisions.Reresolved(OldCoat, UnderShared(Coat)));
        Assert.True(AutoRefitDecisions.DrawnFromPreview(SharedPreview, IsPreview));
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-8")]
    public void PreviewedSlots_reads_Penumbra_spelling()
    {
        string privateSpelt = "|1_2_3|" + PrivatePreview.Replace('\\', '/').ToUpperInvariant();
        const string sharedSpelt = "|9_9|c:/penumbra/proteus/livepreview/1-ab12cd34-000002.mdl";
        Assert.Equal(["_dwn", "_top"], AutoRefitDecisions.PreviewedSlots([("_top", privateSpelt), ("_dwn", sharedSpelt)], IsPreview)
                                                          .Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-9")]
    public void PreviewedSlots_lists_matcap_multi_file_names()
    {
        string privateDir = Path.Combine(Path.GetTempPath(), "proteus-live-brush");
        var (map, _) = LiveBrushPreview.LayOut(
        [
            new LiveBrushPreview.PreviewFile([Coat], ".mdl", [1]),
            new LiveBrushPreview.PreviewFile(["chara/equipment/e6255/material/v0001/mt_c0201e6255_top_mcap0.mtrl"], ".mtrl", [2]),
            new LiveBrushPreview.PreviewFile(["chara/equipment/e6255/texture/c0201e6255_top_mcap0.tex"], ".tex", [3]),
        ], privateDir, 4242, "ab12cd34", 7);

        var slots = map.Select((kv, i) => ("slot" + i, (string?)kv.Value)).ToList();
        Assert.Equal(3, slots.Count);
        Assert.Equal(slots.Select(s => s.Item1).Order(StringComparer.Ordinal),
                     AutoRefitDecisions.PreviewedSlots(slots, IsPreview).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-14")]
    public void PreviewedSlots_lists_only_preview_files()
    {
        const string elsewhere = @"D:\Other\plugin\c0201e6255_dwn.mdl";
        Assert.Equal(["_top"], AutoRefitDecisions.PreviewedSlots([("_top", PrivatePreview), ("_dwn", elsewhere)], IsPreview));
        // The outside file is judged as before.
        Assert.Equal(AutoRefitDecisions.Skip.Unknown, AutoRefitDecisions.ShouldRefit("_dwn", new Worn(Legs, null, null), true, true));
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-7")]
    public void A_shared_preview_from_an_earlier_load_is_recognised()
    {
        const string earlier = @"C:\Penumbra\Proteus\LivePreview\4242-ffffffff-000001.mdl";
        Assert.True(LiveBrushPreview.IsPreviewFile(earlier, ManagedRoot));
        Assert.Equal(["_top"], AutoRefitDecisions.PreviewedSlots([("_top", earlier)], IsPreview));
        // Before the managed root is known only private previews are: as today.
        Assert.False(LiveBrushPreview.IsPreviewFile(earlier, managedRoot: null));
    }
}
