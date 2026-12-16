using System;
using System.Collections.Generic;
using System.Numerics;
using Proteus.Services;
using Proteus.Services.OldBiboSkin;
using Xunit;
using static Proteus.Tests.OldBiboSkinKit;

namespace Proteus.Tests;

/// <summary>The vote on a <c>_b</c> skin (plan old-bibo-skin, decision 2), on synthetic bodies and garments.</summary>
public class OldBiboSkinFitTests
{
    private static OldBiboSkinFit.Geometry BodyGeo() => OldBiboSkinFit.ReadBody(Body())!;

    private static OldBiboSkinFit.Vote? Vote(byte[] garment, UVRemapService.UvConversion? toGen3 = null)
        => OldBiboSkinFit.Measure(OldBiboSkinFit.Read(garment, n => n == SkinB)!, BodyGeo(), toGen3 ?? ToGen3);

    [Fact] // [AC-old-bibo-skin-1]
    public void Garment_whose_uvs_match_the_bibo_body_votes_bibo()
    {
        var v = Vote(OldBiboGarment());
        Assert.NotNull(v);
        Assert.True(v!.Value.Matched > 0.95f, $"matched {v.Value.Matched}");
        Assert.True(v.Value.Bibo > 0.95f, $"bibo {v.Value.Bibo}");
        Assert.True(v.Value.Gen3 < 0.05f, $"gen3 {v.Value.Gen3}");
        Assert.Equal(OldBiboSkinFit.Verdict.Bibo, OldBiboSkinFit.Decide(v));
    }

    [Fact] // [AC-old-bibo-skin-2]
    public void Garment_matching_the_gen3_reading_votes_not_bibo()
    {
        var v = Vote(Gen3Garment());
        Assert.True(v!.Value.Gen3 > 0.95f, $"gen3 {v.Value.Gen3}");
        Assert.True(v.Value.Bibo < 0.05f, $"bibo {v.Value.Bibo}");
        Assert.Equal(OldBiboSkinFit.Verdict.NotBibo, OldBiboSkinFit.Decide(v));
    }

    [Fact] // [AC-old-bibo-skin-2]
    public void Decide_thresholds_at_and_around_the_edges()
    {
        OldBiboSkinFit.Vote V(float m, float b, float g, int n = 100) => new(m, 0.001f, b, g, n, null);
        Assert.Equal(OldBiboSkinFit.Verdict.Bibo, OldBiboSkinFit.Decide(V(OldBiboSkinFit.MinMatched, OldBiboSkinFit.MinBiboShare, 0)));
        Assert.Equal(OldBiboSkinFit.Verdict.OffBody, OldBiboSkinFit.Decide(V(OldBiboSkinFit.MinMatched - 0.01f, 1, 0)));
        Assert.Equal(OldBiboSkinFit.Verdict.NotBibo, OldBiboSkinFit.Decide(V(1, OldBiboSkinFit.MinBiboShare - 0.01f, 0)));
        // A share above the floor that does not lead gen3 by enough: too close to call, left.
        Assert.Equal(OldBiboSkinFit.Verdict.NotBibo, OldBiboSkinFit.Decide(V(1, 0.8f, 0.8f - OldBiboSkinFit.MinLead + 0.01f)));
        Assert.Equal(OldBiboSkinFit.Verdict.Bibo, OldBiboSkinFit.Decide(V(1, 0.8f, 0.8f - OldBiboSkinFit.MinLead - 0.01f)));
        Assert.Equal(OldBiboSkinFit.Verdict.TooLittleSkin, OldBiboSkinFit.Decide(V(1, 1, 0, OldBiboSkinFit.MinSkinVertices - 1)));
        Assert.Equal(OldBiboSkinFit.Verdict.TooLittleSkin, OldBiboSkinFit.Decide(null));
    }

    [Fact] // [EDGE-old-bibo-skin-2]
    public void Tiny_skin_is_too_little()
    {
        var v = Vote(Garment(BiboUv, n: 5));   // 25 vertices
        Assert.Equal(OldBiboSkinFit.Verdict.TooLittleSkin, OldBiboSkinFit.Decide(v));
    }

    [Fact] // [EDGE-old-bibo-skin-16]
    public void Tile_below_uvs_compare_wrapped()
    {
        // Bibo+'s legs sit a tile below: the garment's uv one tile down is the same point.
        var v = Vote(Garment((x, y) => BiboUv(x, y) - new Vector2(0, 1)));
        Assert.Equal(OldBiboSkinFit.Verdict.Bibo, OldBiboSkinFit.Decide(v));
    }

    [Fact] // [EDGE-old-bibo-skin-16]
    public void Gen3Residual_wraps_before_conversion()
    {
        // The body's uvs a tile below: the converter must be asked a [0,1] uv (the lookup clamps), and the residual is
        // what it is in tile 0.
        var asked = new List<(float, float)>();
        UVRemapService.UvConversion recording = (u, v, s) => { asked.Add((u, v)); return ToGen3(u, v, s); };
        var bodyBelow = OldBiboSkinFit.ReadBody(Proteus.Tests.SyntheticModel.BuildSurface([],
            Plane(SkinBibo, (x, y) => BiboUv(x, y) - new Vector2(0, 1))))!;
        var skin = OldBiboSkinFit.Read(Gen3Garment(), n => n == SkinB)!;
        var below = OldBiboSkinFit.Measure(skin, bodyBelow, recording)!.Value;
        Assert.All(asked, a => Assert.InRange(a.Item2, 0f, 1f));
        var tile0 = OldBiboSkinFit.Measure(skin, BodyGeo(), ToGen3)!.Value;
        Assert.Equal(tile0.Gen3, below.Gen3, 3);
        Assert.True(below.Gen3 > 0.95f);
    }

    [Fact] // [EDGE-old-bibo-skin-29]
    public void No_bibo_body_and_off_body()
    {
        // A body whose skin is not Bibo-named reads as no reference at all.
        var gen3Body = Proteus.Tests.SyntheticModel.BuildSurface([], Plane("/mt_c0201b0001_a.mtrl", BiboUv));
        Assert.Null(OldBiboSkinFit.ReadBody(gen3Body));

        // Skin a metre away from every body vertex: matched nothing.
        var far = OldBiboSkinFit.Read(Proteus.Tests.SyntheticModel.BuildSurface([], Plane(SkinB, BiboUv, z: 1f)), n => n == SkinB)!;
        var v = OldBiboSkinFit.Measure(far, BodyGeo(), ToGen3);
        Assert.Equal(0f, v!.Value.Matched);
        Assert.Equal(OldBiboSkinFit.Verdict.OffBody, OldBiboSkinFit.Decide(v));
    }

    [Fact] // [EDGE-old-bibo-skin-30]
    public void Size_picked_by_shape_not_by_bibo_share()
    {
        // Three sizes: the shape-best has a lower Bibo share than a worse-shaped one; the shape decides.
        var best = new OldBiboSkinFit.Vote(0.95f, 0.002f, 0.70f, 0.05f, 100, "M");
        var worse = new OldBiboSkinFit.Vote(0.60f, 0.007f, 0.99f, 0.00f, 100, "XL");
        var worst = new OldBiboSkinFit.Vote(0.40f, 0.012f, 0.99f, 0.00f, 100, "S");
        var picked = OldBiboSkinFit.PickByShape([worse, best, worst, null]);
        Assert.Equal("M", picked!.Value.Size);
        Assert.Equal(0.70f, picked.Value.Bibo);

        // A tie on Matched goes to the closer one.
        var closer = best with { MedianNearM = 0.001f, Size = "L" };
        Assert.Equal("L", OldBiboSkinFit.PickByShape([best, closer])!.Value.Size);
    }
}
