using System;
using Proteus.Gui;
using Xunit;

namespace Proteus.Tests;

/// <summary>The Body size tool: every size first and open, one size by hand below it, closed. The drawing itself needs ImGui,
/// so its order is read from the source.</summary>
public class BodySizeLayoutTests
{
    private const string Panel = "Proteus/Gui/BodyRetargetPanel.cs";
    private const string SizeSet = "Proteus/Gui/SizeSetPanel.cs";
    private const string Studio = "Proteus/Gui/PartsPanel.cs";

    private static int At(string text, string part, int from = 0)
    {
        int at = text.IndexOf(part, from, StringComparison.Ordinal);
        Assert.True(at >= 0, "no " + part);
        return at;
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-1")]
    public void Every_size_comes_first_and_open()
    {
        string draw = SourceText.Method(Studio, "private void DrawRetarget()");
        Assert.True(At(draw, "sizeSet.Draw(") < At(draw, "retarget.Draw("));
        Assert.Contains("ImGui.CollapsingHeader(s.Header, ImGuiTreeNodeFlags.DefaultOpen)", SourceText.Method(SizeSet, "public void Draw("));
        Assert.DoesNotContain("DrawBeforeSaved", SourceText.Read(Panel));   // it was drawn from inside the manual tool
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-2")]
    public void One_size_by_hand_starts_closed_under_it_and_open_on_its_own()
    {
        Assert.False(BodySizeLayout.ManualDefaultOpen(hasSizeSet: true));
        Assert.True(BodySizeLayout.ManualDefaultOpen(hasSizeSet: false));
        Assert.NotEqual(BodySizeLayout.ManualId(true), BodySizeLayout.ManualId(false));

        // Every picker is under the header; what the parts list reads of the tool is worked out open or closed.
        string draw = SourceText.Method(Panel, "public void Draw(in RetargetContext given)");
        int header = At(draw, "if (!DrawManualHeader(given))");
        Assert.True(At(draw, "CrossSexEndOpen =") < header);
        foreach (string below in new[] { "Effective(given", "DrawSourceBodyPicker(ctx);", "DrawBodyPicker(ctx);", "DrawActions(ctx);" })
            Assert.True(At(draw, below) > header, below);
    }

    [Theory]
    [Trait("Plan", "AC-body-size-ease-3")]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void It_cannot_be_closed_over_a_refit_being_made_or_shown(bool previewUp, bool planning, bool held)
        => Assert.Equal(held, BodySizeLayout.ManualHeldOpen(previewUp, planning));

    [Fact]
    [Trait("Plan", "AC-body-size-ease-3")]
    [Trait("Plan", "EDGE-body-size-ease-1")]
    public void Closed_the_saved_sizes_still_show_and_an_undo_still_finishes()
    {
        string draw = SourceText.Method(Panel, "public void Draw(in RetargetContext given)");
        int closed = At(draw, "if (!DrawManualHeader(given))");
        int took = At(draw, "ConsumeSave(given);", closed), saved = At(draw, "DrawSaved(given);", closed);
        Assert.True(took < saved && saved < At(draw, "return;", closed));

        // Open, the same step runs with everything else that finished.
        Assert.Contains("ConsumeSave(ctx);", SourceText.Method(Panel, "private void Consume("));
        // An undo is not a refit shown: it never springs the section open.
        string header = SourceText.Method(Panel, "private bool DrawManualHeader(");
        Assert.Contains("BodySizeLayout.ManualHeldOpen(planned != null, planTask != null && planOf == modelOpened)", header);
        Assert.DoesNotContain("saveTask", header);
    }

    [Theory]
    [Trait("Plan", "EDGE-body-size-ease-2")]
    [InlineData(true, false, 9, 10, true)]    // opened
    [InlineData(true, true, 9, 10, false)]    // still open
    [InlineData(true, true, 5, 10, true)]     // back from another tool
    [InlineData(false, true, 5, 10, false)]
    public void Coming_back_to_the_tool_counts_as_opening_it(bool open, bool wasOpen, int last, int frame, bool opened)
        => Assert.Equal(opened, BodySizeLayout.JustOpened(open, wasOpen, last, frame));
}
