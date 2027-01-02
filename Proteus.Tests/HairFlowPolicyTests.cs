using System.Collections.Generic;
using System.Linq;
using Proteus.Gui;
using Proteus.Localization;
using Proteus.Services;
using Proteus.Services.HairFlow;
using Xunit;
using static Proteus.Gui.HairFlowPolicy;
using Answer = Proteus.Services.HairFlow.HairFlowMeshes.Answer;

namespace Proteus.Tests;

public class HairFlowPolicyTests
{
    private static Dictionary<int, Answer> Answers(params Answer[] of)
    {
        var d = new Dictionary<int, Answer>();
        for (int i = 0; i < of.Length; i++) d[i] = of[i];
        return d;
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-2")]
    public void Ctrl_smooths_instead_of_combing()
    {
        Assert.Equal(Stroke.Smooth, StrokeFor(ctrl: true));
        Assert.Equal(Stroke.Comb, StrokeFor(ctrl: false));
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-8")]
    public void Says_why_parts_or_the_whole_model_cannot_be_combed()
    {
        var all = new HashSet<int> { 0, 1, 2, 3 };
        Assert.Equal([Note.NoHair], Notes(Answers(Answer.NotHair, Answer.Skin), all));
        Assert.Equal([Note.NoHair], Notes(Answers(), all));
        Assert.Equal([Note.NoRoom], Notes(Answers(Answer.NoRoom, Answer.NotHair), all));
        Assert.Equal([Note.NoRoom], Notes(Answers(Answer.UnwritableType), all));
        Assert.Equal([Note.SomePartsNotHair, Note.SomePartsNoRoom], Notes(Answers(Answer.Combable, Answer.NotHair, Answer.NoRoom), all));
        Assert.Empty(Notes(Answers(Answer.Combable, Answer.Skin), all));
        Assert.Equal([Note.AddsDirections], Notes(Answers(Answer.Combable, Answer.Combable), new HashSet<int> { 1 }));
        // One that can't be combed gains nothing, so nothing is said of it.
        Assert.Equal([Note.SomePartsNotHair], Notes(Answers(Answer.Combable, Answer.NotHair), new HashSet<int> { 0 }));
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-6")]
    public void A_dab_refreshes_the_view_in_use_during_the_stroke()
    {
        Assert.Equal(new Refresh(ModelView: true, InPlacePreview: false), AfterChange(modelView: true));
        Assert.Equal(new Refresh(ModelView: false, InPlacePreview: true), AfterChange(modelView: false));
    }

    private static HairShineFiles.Found Found(HairShineFiles.Reason why, params HairShineFiles.LeftWhy[] left)
        => new(why == HairShineFiles.Reason.None ? ["m.tex"] : [], [.. left.Select(l => new HairShineFiles.Left("x.tex", l))], why);

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-16")]
    [Trait("Plan", "EDGE-hair-flow-brush-35")]
    [Trait("Plan", "EDGE-hair-flow-brush-58")]
    public void Shine_is_off_with_its_reason()
    {
        var ready = Found(HairShineFiles.Reason.None);
        var cases = new (ShineBlock Want, ShineBlock Got)[]
        {
            (ShineBlock.None, ShineBlockFor(false, false, false, ready)),
            (ShineBlock.NotInMod, ShineBlockFor(true, false, false, null)),   // the game's own hair
            (ShineBlock.Reading, ShineBlockFor(false, false, false, null)),
            (ShineBlock.Working, ShineBlockFor(false, true, true, ready)),
            (ShineBlock.Busy, ShineBlockFor(false, false, true, ready)),
            (ShineBlock.NotHair, ShineBlockFor(false, false, true, Found(HairShineFiles.Reason.NotHair))),
            (ShineBlock.NoMask, ShineBlockFor(false, false, false, Found(HairShineFiles.Reason.NoMask))),
            (ShineBlock.NotInMod, ShineBlockFor(false, false, false, Found(HairShineFiles.Reason.NotInMod))),
            (ShineBlock.OtherUse, ShineBlockFor(false, false, false, Found(HairShineFiles.Reason.AllLeft, HairShineFiles.LeftWhy.OtherUse))),
            (ShineBlock.OtherUse, ShineBlockFor(false, false, false, Found(HairShineFiles.Reason.AllLeft, HairShineFiles.LeftWhy.LegacyMask))),
            (ShineBlock.Unsupported, ShineBlockFor(false, false, false, Found(HairShineFiles.Reason.AllLeft, HairShineFiles.LeftWhy.Unsupported))),
            (ShineBlock.NoEncoder, ShineBlockFor(false, false, false, Found(HairShineFiles.Reason.AllLeft, HairShineFiles.LeftWhy.NoEncoder))),
        };
        Assert.All(cases, c => Assert.Equal(c.Want, c.Got));
        // Each says something of its own; a job's line stands in for it while one runs.
        var said = System.Enum.GetValues<ShineBlock>().Except([ShineBlock.None, ShineBlock.Working]).Select(ShineReason).ToList();
        Assert.All(said, s => Assert.False(string.IsNullOrEmpty(s)));
        Assert.Equal(said.Count, said.Distinct().Count());
        Assert.Null(ShineReason(ShineBlock.None));
        Assert.Null(ShineReason(ShineBlock.Working));
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-14")]
    public void Shine_tip_says_options_sharing_the_texture_change_too()
    {
        Assert.Contains("every option and hairstyle in this mod that shares it changes too", Strings.Parts.FlowShineTip);
        Assert.Contains("0 puts the author's texture back", Strings.Parts.FlowShineTip);
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-flow-brush-62")]
    [InlineData(-5, 0)]
    [InlineData(42, 42)]
    [InlineData(900, 100)]
    public void Typed_shine_values_are_clamped(int typed, int used) => Assert.Equal(used, ClampShine(typed));

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-55")]
    public void Status_lines_name_what_was_left()
    {
        MeshVolumeService.ShineResult R(string rel, MeshVolumeService.ShineProblem p) => new(rel, p == MeshVolumeService.ShineProblem.None, p);
        Assert.Equal(("Shine set to 40%.", false), ShineStatus(40, [R("a.tex", MeshVolumeService.ShineProblem.None)]));
        Assert.Equal((Strings.Parts.FlowShineRestored, false), ShineStatus(0, [R("a.tex", MeshVolumeService.ShineProblem.None)]));
        var (mixed, error) = ShineStatus(40, [R("a.tex", MeshVolumeService.ShineProblem.None), R("b.tex", MeshVolumeService.ShineProblem.BackupMissing)]);
        Assert.True(error);
        Assert.Contains("40%", mixed);
        Assert.Contains("b.tex", mixed);
        Assert.DoesNotContain("40%", ShineStatus(40, [R("b.tex", MeshVolumeService.ShineProblem.NotWritten)]).Text);

        Assert.Equal(("no", true), UndoStatus(new MeshVolumeService.Outcome(false, "no", 0)));
        Assert.Equal((string.Format(Strings.Parts.BrushRevertedFmt, 2), false), UndoStatus(new MeshVolumeService.Outcome(true, "", 2)));
        Assert.Equal((string.Format(Strings.Parts.BrushRevertKeptFmt, 1), false), UndoStatus(new MeshVolumeService.Outcome(true, "", 0, TexturesKept: 1)));
        Assert.True(UndoStatus(new MeshVolumeService.Outcome(true, "", 1, TexturesStuck: 1)).IsError);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(50f, 0.2f)]
    [InlineData(100f, 0.4f)]
    [InlineData(900f, 0.4f)]
    public void Strength_is_spread_over_the_dabs_of_a_pass(float percent, float rate) => Assert.Equal(rate, DabRate(percent), 5);
}
