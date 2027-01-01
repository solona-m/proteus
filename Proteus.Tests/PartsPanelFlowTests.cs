using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Proteus.Gui;
using Proteus.Localization;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>The Hair flow tool's wiring that nothing else reaches: what the panel asks, and what it leaves the tool out of.</summary>
public class PartsPanelFlowTests
{
    private static string Source(string file, [CallerFilePath] string here = "")
        => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus", "Gui", file)).Replace("\r\n", "\n");

    private static string Method(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"{signature} not found");
        int end = source.IndexOf("\n    }\n", at, StringComparison.Ordinal);
        return source[at..end];
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-6")]
    [Trait("Plan", "EDGE-hair-flow-brush-25")]
    public void Flow_is_in_none_of_winds_redraw_exceptions()
    {
        var panel = Source("PartsPanel.cs");
        // A hairstyle is shown by the redraw a save asks for, and gear in place: wind's own path is neither.
        Assert.Contains("bool wind = tool == Tool.Wind;", Method(panel, "private void AfterBrushWritten("));
        Assert.DoesNotContain("Tool.Flow", Method(panel, "private void AfterBrushWritten("));
        Assert.DoesNotContain("Tool.Flow", Method(panel, "private void TickLivePreview("));
        Assert.Contains("HairFlowPolicy.AfterChange(showModelView)", Method(Source("PartsPanel.Flow.cs"), "private void FlowChanged("));
        // Undo and start over go the way every brush's do.
        var actions = Method(panel, "private void DrawEditActions(");
        Assert.Contains("vol.Undo(); AfterBrushEdit(); SaveBrush();", actions);
        Assert.Contains("vol.Reset(); AfterBrushEdit(); SaveBrush();", actions);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-21")]
    public void Switching_tool_flushes_the_stroke()
    {
        var panel = Source("PartsPanel.cs");
        var change = Method(panel, "private void SwitchTool(");
        Assert.True(change.IndexOf("FinishMove();", StringComparison.Ordinal) < change.IndexOf("tool = value;", StringComparison.Ordinal));
        Assert.True(change.IndexOf("FlushPending();", StringComparison.Ordinal) < change.IndexOf("tool = value;", StringComparison.Ordinal));
        Assert.Contains("StrokeOpen", Method(panel, "private void FinishMove("));
        Assert.Contains("if (surface.StrokeEnded || (!surface.Painting && vol.StrokeOpen)) EndBrushStroke(vol);",
                        Method(Source("PartsPanel.Flow.cs"), "private void PumpFlow("));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-2")]
    public void Ctrl_hint_says_to_comb_opposed_strands()
    {
        Assert.Contains("Ctrl", Strings.Parts.FlowHelp);
        Assert.Contains("opposite ways first", Strings.Parts.FlowHelp);
        Assert.Contains("ps.FlowHelp", Method(Source("PartsPanel.Flow.cs"), "private void DrawFlowSettings("));
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-2")]
    [Trait("Plan", "AC-hair-flow-brush-8")]
    public void The_panel_asks_the_policy()
    {
        var flow = Source("PartsPanel.Flow.cs");
        Assert.Contains("HairFlowPolicy.StrokeFor(ImGui.GetIO().KeyCtrl)", Method(flow, "private void PumpFlow("));
        Assert.Contains("HairFlowPolicy.Notes(flowAnswers, flowStored)", Method(flow, "private void DrawFlowSettings("));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-28")]
    public void A_read_for_a_closed_model_is_dropped()
    {
        var parts = ModelPartReader.Read(SyntheticHair.Build(new SyntheticHair.HairMesh([SyntheticHair.Strip(System.Numerics.Vector3.UnitY, System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ)])))!;
        MeshVolumeSolve mine = new(parts), other = new(parts);
        Assert.True(PartsPanel.FlowReadLands(mine, false, mine, (mine, false)));
        Assert.False(PartsPanel.FlowReadLands(mine, false, null, (mine, false)));     // closed
        Assert.False(PartsPanel.FlowReadLands(mine, false, other, (other, false)));   // another opened
        Assert.False(PartsPanel.FlowReadLands(mine, false, other, (mine, false)));    // another opened, not asked for yet
        Assert.False(PartsPanel.FlowReadLands(mine, false, mine, (mine, true)));      // wind since: a newer reading is on its way

        // The slow work is in the task, and what it gives is taken up only once it is known to be wanted.
        var ensure = Method(Source("PartsPanel.Flow.cs"), "private void EnsureFlow(");
        int task = ensure.IndexOf("Task.Run(", StringComparison.Ordinal), lands = ensure.IndexOf("if (!FlowReadLands(", StringComparison.Ordinal);
        foreach (var slow in new[] { "HairFlowData.Read(", "PrepareFlow(", "HairFlowMeshes.Judge(" })
        {
            int at = ensure.IndexOf(slow, StringComparison.Ordinal);
            Assert.True(at > task && at < lands, slow);
        }
        Assert.True(lands < ensure.IndexOf("vol.UseFlow(", StringComparison.Ordinal));
        Assert.Contains("ps.FlowReading", Method(Source("PartsPanel.Flow.cs"), "private void DrawFlowSettings("));
    }

    private static string Shine => Source("PartsPanel.Shine.cs");

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-11")]
    public void Shine_applies_on_release_and_redraws_without_reopening_the_model()
    {
        var draw = Method(Shine, "private void DrawShine(");
        Assert.True(draw.IndexOf("IsItemDeactivatedAfterEdit()", StringComparison.Ordinal) < draw.IndexOf("StartShine(chosen)", StringComparison.Ordinal));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(draw, @"StartShine\("));
        Assert.Contains("DrawShine();", Method(Source("PartsPanel.Flow.cs"), "private void DrawFlowSettings("));
        // Slow work is never on the frame.
        Assert.Contains("Task.Run(() => MeshVolumeService.SetShine(", Method(Shine, "private HairFlowPolicy.ShineBlock StartShine("));
        var finish = Method(Shine, "private void FinishShine(");
        Assert.True(finish.IndexOf("penumbra.ReloadModDirectory(job.ModDir);", StringComparison.Ordinal)
                    < finish.IndexOf("compositor.RedrawForChangedModel(", StringComparison.Ordinal));
        foreach (var never in new[] { "AfterModChange", "SelectModel", "AfterBrushWritten" }) Assert.DoesNotContain(never, finish);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-68")]
    public void A_stroke_waiting_to_save_survives_a_finished_set()
    {
        foreach (var method in new[] { Method(Shine, "private void FinishShine("), Method(Shine, "private HairFlowPolicy.ShineBlock StartShine(") })
            foreach (var never in new[] { "brushChangedAt", "lastSave", "knownFile", "FlushPending" }) Assert.DoesNotContain(never, method);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-44")]
    public void A_finished_job_reloads_its_own_mod_and_leaves_another_models_slider()
    {
        // A set: its own mod by name whatever is open, and the open model never reopened.
        Assert.Equal(new PartsPanel.ShineAfter(false, true, true), PartsPanel.AfterShineJob(PartsPanel.ShineKind.Set, wrote: true, sameMod: true));
        Assert.Equal(new PartsPanel.ShineAfter(false, true, false), PartsPanel.AfterShineJob(PartsPanel.ShineKind.Set, wrote: true, sameMod: false));
        Assert.Equal(new PartsPanel.ShineAfter(false, false, true), PartsPanel.AfterShineJob(PartsPanel.ShineKind.Set, wrote: false, sameMod: true));
        // An undo: the open mod read again, whichever of its models is open; another mod's panel left alone.
        Assert.Equal(new PartsPanel.ShineAfter(true, false, false), PartsPanel.AfterShineJob(PartsPanel.ShineKind.Undo, wrote: true, sameMod: true));
        Assert.Equal(new PartsPanel.ShineAfter(false, true, false), PartsPanel.AfterShineJob(PartsPanel.ShineKind.Undo, wrote: true, sameMod: false));
        Assert.Equal(new PartsPanel.ShineAfter(false, false, false), PartsPanel.AfterShineJob(PartsPanel.ShineKind.Undo, wrote: false, sameMod: false));

        Assert.Contains("if (job.ModelKey == ViewportKey && !statusIsError) shineShown = job.Percent;", Method(Shine, "private void FinishShine("));
        Assert.Contains("penumbra.ReloadModDirectory(job.ModDir);", Method(Shine, "private void FinishUndoJob("));
        // A reading begun for another model, or before a job, never lands.
        Assert.Contains("if (shineReading?.Id != id) return;", Method(Shine, "private void EnsureShine("));
        Assert.Contains("ForgetShine(newModel: true);", Method(Source("PartsPanel.cs"), "private void ResetForNewModel("));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-45")]
    public void Shine_and_every_other_writer_wait_for_each_other()
    {
        var panel = Source("PartsPanel.cs");
        foreach (var signature in new[] { "private bool BeforeRefitSave(", "private void RevertBrush(", "private void ApplyToOtherSizes(", "private void Revert(",
                                          "private void DrawRetarget(", "private void DrawEditActions(" })
            Assert.Contains("shineJob != null", Method(panel, signature));
        Assert.Contains("applySizesTask == null && shineJob == null && FlushPending()", panel);
        Assert.Contains("blocked: shineJob != null", Method(panel, "private void DrawEditActions("));
        var matcaps = Source("PartsPanel.Matcaps.cs");
        Assert.Contains("shineJob != null", Method(matcaps, "private void StartMatcapApply("));
        Assert.Contains("shineJob != null", Method(matcaps, "private void StartMatcapUndo("));
        Assert.Contains("shineJob != null", Method(Source("PartsPanel.Accessory.cs"), "private AccessoryBlock CurrentAccessoryBlock("));
        Assert.Contains("shineJob != null);", Source("PartsPanel.Reconcile.cs"));
        // The other way round.
        var block = Method(Shine, "private HairFlowPolicy.ShineBlock ShineBlockNow(");
        foreach (var other in new[] { "JobsRunning", "sizeSet.RunningOn(modDir)", "retarget.SavingInto(modDir)", "copyAwaitingEnable" }) Assert.Contains(other, block);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-57")]
    public void Undo_is_a_job_when_any_texture_is_recorded()
    {
        var revert = Method(Source("PartsPanel.cs"), "private void RevertBrush(");
        int asks = revert.IndexOf("MeshVolumeService.HasTextures(root)", StringComparison.Ordinal);
        Assert.True(asks >= 0 && asks < revert.IndexOf("MeshVolumeService.Revert(root)", StringComparison.Ordinal));
        Assert.Contains("StartUndoJob(root, dir);", revert);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-60")]
    public void Strokes_and_saves_wait_for_an_undo_job()
    {
        var panel = Source("PartsPanel.cs");
        foreach (var signature in new[] { "private void PumpBrush(", "private void PumpMove(", "private void HandleUndoShortcut(", "private void SaveBrush(", "private void DrawEditActions(" })
            Assert.Contains("UndoRunning", Method(panel, signature));
        Assert.Contains("!UndoRunning", Method(Source("PartsPanel.Flow.cs"), "private void DrawFlowSettings("));
        // It can't begin under an open stroke, and what slipped in while it ran is dropped before the model is read again.
        Assert.Contains("Editing", Method(panel, "private void RevertBrush("));
        var finish = Method(Shine, "private void FinishUndoJob(");
        Assert.True(finish.IndexOf("brushChangedAt = -1;", StringComparison.Ordinal) < finish.IndexOf("AfterModChange(job.Root);", StringComparison.Ordinal));
    }

    [Fact]
    public void Flow_never_moves_skin_and_has_no_movement_limit()
    {
        var skin = Source("PartsPanel.SkinMoves.cs");
        Assert.Contains("tool is Tool.Bridge or Tool.Wind or Tool.Flow", Method(skin, "private void UpdateSkinMoves("));
        // The box itself is left out, not greyed: it has no meaning here.
        var box = Method(skin, "private void DrawSkinMoves(");
        Assert.True(box.IndexOf("if (tool == Tool.Flow) return;", StringComparison.Ordinal) is var hidden and >= 0
                    && hidden < box.IndexOf("ImGui.Checkbox(", StringComparison.Ordinal));
        Assert.Contains("tool is not (Tool.Wind or Tool.Flow or Tool.Grab)", Method(Source("PartsPanel.cs"), "private void DrawBrush("));
    }
}
