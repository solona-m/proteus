using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The foot's lift and its taper. The body was brought in from 1 mm on a sweep that pinned the feet as its control, so the
/// feet were never measured below 1 mm; at 0.05, 0.50 and 0.75 mm the shell z-fights the skin it was cut from. These pin the
/// value the foot was swept back up to, and the heights the band covers. Built models are measured in ShellPushTests.
/// </summary>
public class FootPushTests
{
    private static float FirstLayerAt(float y)
        => SecondSkinWriter.BaseOffset + SecondSkinWriter.FootLiftOf(0, 1f) * SecondSkinWriter.FootTaperAt(y);

    /// <summary>1.00 mm: what the re-sweep found clean, with 0.50 mm and 0.75 mm both measured short.</summary>
    [Fact] // [AC-shell-distance-gap-3]
    public void The_foot_s_first_layer_sits_at_a_millimetre()
        => Assert.Equal(1e-3f, FirstLayerAt(0f), 7);

    /// <summary>A heeled foot is modelled below the origin — the sole of the shoes this was measured against
    /// sits at y -0.032 — so the foot band has no bottom.</summary>
    [Theory] // [EDGE-shell-distance-gap-3]
    [InlineData(-0.05f)]
    [InlineData(-0.032f)]
    [InlineData(0f)]
    [InlineData(0.15f)]
    [InlineData(0.20f)]
    public void A_heeled_foot_below_the_origin_is_still_in_the_foot_band(float y)
        => Assert.Equal(1f, SecondSkinWriter.FootTaperAt(y));

    /// <summary>
    /// THE property that matters, not the shape: no step anywhere. The shell is one mesh, so a jump between two
    /// heights is a fold in its surface — and a gap wherever a part join straddles it, which the crack weld only
    /// closes within 1 mm. Walked finely enough to catch a discontinuity at either band edge.
    /// </summary>
    [Fact] // [AC-shell-distance-gap-3] [EDGE-shell-distance-gap-2]
    public void The_band_is_continuous_so_no_edge_can_straddle_a_step()
    {
        const float step = 0.0005f;                    // 0.5 mm, far finer than any body mesh's edge length
        float worst = 0f;
        for (float y = -0.10f; y < 0.45f; y += step)
            worst = System.MathF.Max(worst, System.MathF.Abs(FirstLayerAt(y + step) - FirstLayerAt(y)));
        // In millimetres of shell height across one 0.5 mm step of body.
        Assert.True(worst * 1000f < 0.01f, $"the band steps {worst * 1000f:F4} mm within 0.5 mm of travel");
    }

    /// <summary>Monotone: the shell may not rise again on the way up, or it would tent over the shin.</summary>
    [Fact]
    public void The_taper_only_ever_descends()
    {
        float previous = SecondSkinWriter.FootTaperAt(-0.10f);
        for (float y = -0.10f; y < 0.45f; y += 0.001f)
        {
            float here = SecondSkinWriter.FootTaperAt(y);
            Assert.True(here <= previous + 1e-5f, $"the band rises again at y {y:F3}");
            previous = here;
        }
    }

    /// <summary>The taper spans the whole band and reaches both ends exactly.</summary>
    [Fact]
    public void The_taper_runs_from_the_whole_lift_to_none()
    {
        Assert.Equal(1f, SecondSkinWriter.FootTaperAt(SecondSkinWriter.FootBandTop));
        Assert.Equal(0f, SecondSkinWriter.FootTaperAt(SecondSkinWriter.FootRampTop));
        Assert.Equal(0.5f, SecondSkinWriter.FootTaperAt((SecondSkinWriter.FootBandTop + SecondSkinWriter.FootRampTop) / 2f), 4);
    }

    /// <summary>
    /// Set from the TALLEST race, not the measured one. A male Roegadyn is about 1.22x c0201, so the ankle the
    /// band has to cover sits near y 0.184; reaching past it only puts that region's first layer at up to 1 mm.
    /// </summary>
    [Fact] // [EDGE-shell-distance-gap-3]
    public void The_band_covers_the_tallest_race_s_ankle()
        => Assert.Equal(1f, SecondSkinWriter.FootTaperAt(0.151f * 1.22f));

    /// <summary>The first layer never stands past the 1 mm the whole body once shipped with.</summary>
    [Theory]
    [InlineData(-0.05f)]
    [InlineData(0.2f)]
    [InlineData(0.26f)]
    [InlineData(1.19f)]
    public void The_first_layer_never_stands_past_a_millimetre(float y)
        => Assert.True(FirstLayerAt(y) <= 1e-3f + 1e-9f);

    /// <summary>Above the taper nothing is lifted.</summary>
    [Theory]
    [InlineData(0.32f)]     // the taper ends AT its height
    [InlineData(0.5f)]      // thigh
    [InlineData(1.19f)]     // bust apex
    [InlineData(1.45f)]     // shoulders
    public void Above_the_ramp_the_shipped_offset_stands(float y)
        => Assert.Equal(0f, SecondSkinWriter.FootTaperAt(y));

    /// <summary>The feet-slot skin mesh this was diagnosed on reaches y 0.151 on c0201; the band must cover it.</summary>
    [Fact]
    public void The_band_covers_the_feet_slot_skin_mesh()
        => Assert.True(SecondSkinWriter.FootBandTop > 0.151f);

    [Fact]
    public void The_bands_are_ordered()
        => Assert.True(SecondSkinWriter.FootBandTop < SecondSkinWriter.FootRampTop);
}
