using System.Collections.Generic;
using Proteus.Gui;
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

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(50f, 0.2f)]
    [InlineData(100f, 0.4f)]
    [InlineData(900f, 0.4f)]
    public void Strength_is_spread_over_the_dabs_of_a_pass(float percent, float rate) => Assert.Equal(rate, DabRate(percent), 5);
}
