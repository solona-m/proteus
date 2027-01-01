using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Proteus.Localization;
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
    public void Flow_never_moves_skin_and_has_no_movement_limit()
    {
        var skin = Source("PartsPanel.SkinMoves.cs");
        Assert.Equal(2, skin.Split("Tool.Bridge or Tool.Wind or Tool.Flow").Length - 1);
        Assert.Contains("tool is not (Tool.Wind or Tool.Flow or Tool.Grab)", Method(Source("PartsPanel.cs"), "private void DrawBrush("));
    }
}
