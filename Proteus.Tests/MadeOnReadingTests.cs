using System.Collections.Generic;
using Proteus.Services;
using Xunit;
using Entry = Proteus.Services.SizeSetRefit.SameSizeEntry;
using Action = Proteus.Services.SizeSetRefit.SameSizeAction;

namespace Proteus.Tests;

/// <summary>#152: among the author's options read as one size, the one whose skin sits nearer it stands for it.</summary>
public partial class MadeOnReadingTests
{
    private const string Dir = "The Body SE", Rel = "legs/gen b.mdl";

    private static Entry E(float? fitMm, bool yas = false, bool byMadeOn = false, bool trusted = false, string rel = Rel)
        => new(yas, Dir, rel, byMadeOn, trusted, fitMm / 1000f);

    [Fact]
    [Trait("Plan", "AC-made-on-reading-3")]
    public void A_nearer_twin_stands_for_the_size()
    {
        Assert.True(SizeSetRefit.SitsNearer(0.0025f, 0.0016f));
        Assert.False(SizeSetRefit.SitsNearer(0.0016f, 0.0025f));
        Assert.Equal((Action.Replace, 0), SizeSetRefit.SameSize([E(2.5f)], E(1.6f)));
    }

    [Fact]
    [Trait("Plan", "AC-made-on-reading-4")]
    [Trait("Plan", "EDGE-made-on-reading-11")]
    public void Twins_within_half_a_millimetre_keep_the_authors_first()
    {
        Assert.False(SizeSetRefit.SitsNearer(0.0006f, 0.0005f));
        Assert.False(SizeSetRefit.SitsNearer(0.0025f, 0.0021f));
        Assert.True(SizeSetRefit.SitsNearer(0.0025f, 0.00199f));
        Assert.Equal(Action.Drop, SizeSetRefit.SameSize([E(0.6f)], E(0.5f)).Action);
    }

    [Fact]
    [Trait("Plan", "AC-made-on-reading-4")]
    [Trait("Plan", "EDGE-made-on-reading-12")]
    public void Unknown_fits_never_replace()
    {
        Assert.False(SizeSetRefit.SitsNearer(null, 0.001f));
        Assert.False(SizeSetRefit.SitsNearer(0.003f, null));
        Assert.False(SizeSetRefit.SitsNearer(null, null));
        Assert.Equal(Action.Drop, SizeSetRefit.SameSize([E(null)], E(1f)).Action);
        Assert.Equal(Action.Drop, SizeSetRefit.SameSize([E(3f)], E(null)).Action);
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-13")]
    [Trait("Plan", "EDGE-made-on-reading-14")]
    [Trait("Plan", "EDGE-made-on-reading-16")]
    [Trait("Plan", "EDGE-made-on-reading-17")]
    public void Same_size_rule_keeps_todays_answers_outside_its_case()
    {
        Assert.Equal(Action.Add, SizeSetRefit.SameSize([E(2.5f)], E(1.6f, yas: true)).Action);
        Assert.Equal(Action.Add, SizeSetRefit.SameSize([E(2.5f)], E(1.6f, rel: "legs/gen a.mdl")).Action);
        Assert.Equal(Action.Drop, SizeSetRefit.SameSize([E(2.5f, trusted: true)], E(1.6f)).Action);
        Assert.Equal(Action.Drop, SizeSetRefit.SameSize([E(2.5f)], E(1.6f, trusted: true)).Action);
        Assert.Equal(Action.Drop, SizeSetRefit.SameSize([E(2.5f)], E(1.6f, byMadeOn: true)).Action);
        Assert.Equal(Action.Add, SizeSetRefit.SameSize([E(14f)], E(1f)).Action);   // 13 mm better: KeepsBoth
        Assert.Equal((Action.Replace, 1), SizeSetRefit.SameSize([E(3f), E(1f)], E(0.4f)));
        Assert.Equal((Action.Drop, 1), SizeSetRefit.SameSize([E(3f), E(1f)], E(2f)));
        Assert.Equal(Action.Drop, SizeSetRefit.SameSize([E(2.5f)], E(1.6f), nearerTwin: false).Action);
        // The nearest kept one: an unknown fit ranks last; among equals, the earliest.
        Assert.Equal((Action.Replace, 1), SizeSetRefit.SameSize([E(null), E(1f)], E(0.4f)));
        Assert.Equal((Action.Replace, 0), SizeSetRefit.SameSize([E(1f), E(1f)], E(0.4f)));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-15")]
    public void A_replaced_primary_is_followed()
        => Assert.Equal((Action.Replace, 0), SizeSetRefit.SameSize([E(2.5f), E(1f, yas: true)], E(1.6f)));
}
