using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;
using Confidence = Proteus.Services.BodySizeMatch.Confidence;
using HemTuck = Proteus.Services.BodySizeMatch.HemTuck;

namespace Proteus.Tests;

/// <summary>
/// The tucked-hem rule of <see cref="BodySizeMatch.RankByCloth"/>: a chest piece's hem read by the legs size it NEARLY
/// clears when no size clears it strictly (Slay Ride's bodysuit, 1.3% into Neolithe's SFW Small). Against flat sheet
/// "legs" and cloth made of columns of tiny triangles at set heights, so each size's inside share and gap are known:
/// a body at height b holds inside it every cloth point below b, and its gap is the mean height of the rest above b.
/// </summary>
public sealed class BodySizeMatchHemTests : IDisposable
{
    private const string Skin = "/mt_c0201b0001_bibo.mtrl";
    private const string Cloth = "/mt_c0201e6070_top_a.mtrl";
    private const string Legs = "chara/equipment/e0000/model/c0201e0000_dwn.mdl";

    private readonly string dir = Path.Combine(Path.GetTempPath(), "proteus-hem-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<BodyOption, string> paths = [];

    public BodySizeMatchHemTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    /// <summary>A column of <paramref name="Count"/> cloth points at height <paramref name="Z"/> and x
    /// <paramref name="X"/>, spread over y 0.92–1.08.</summary>
    private sealed record Column(int Count, float Z, float X);

    /// <summary>A garment of cloth only, one tiny upward-facing triangle per point (three probes each).</summary>
    private static ModelParts ClothOf(params Column[] columns)
    {
        var corners = new List<(float, float, float)>();
        foreach (var c in columns)
            for (int i = 0; i < c.Count; i++)
            {
                float y = 0.92f + 0.16f * (i + 0.5f) / c.Count;
                corners.AddRange([(c.X, y, c.Z), (c.X + 0.0003f, y, c.Z), (c.X, y + 0.0003f, c.Z)]);
            }
        return ModelPartReader.Read(SyntheticModel.Build([], new SyntheticModel.Mesh(Cloth,
            new SyntheticModel.Sub(0, Corners: corners.ToArray()))))!;
    }

    /// <summary>
    /// A flat legs "body" at height <paramref name="z"/>, 0.24 m square in <paramref name="cells"/>² cells — one
    /// topology family per cell count. <paramref name="bump"/> raises every vertex from x 0.06 on to that height (a
    /// belly, say); <paramref name="shift"/> moves the sheet sideways, making another model of the same shape where the
    /// cloth is.
    /// </summary>
    private BodyOption Body(string name, float z, float? bump = null, float shift = 0f, int cells = 48)
    {
        const float half = 0.12f;
        float step = 2 * half / cells;
        float H(float x) => bump is { } b && x >= 0.06f - 1e-5f ? b : z;
        var corners = new List<(float, float, float)>();
        for (int i = 0; i < cells; i++)
            for (int j = 0; j < cells; j++)
            {
                float x = -half + i * step, y = 1f - half + j * step, x2 = x + step, y2 = y + step;
                corners.AddRange([(x + shift, y, H(x)), (x2 + shift, y, H(x2)), (x + shift, y2, H(x))]);
                corners.AddRange([(x2 + shift, y, H(x2)), (x2 + shift, y2, H(x2)), (x + shift, y2, H(x))]);
            }
        string path = Path.Combine(dir, name + ".mdl");
        File.WriteAllBytes(path, SyntheticModel.Build([], new SyntheticModel.Mesh(Skin,
            new SyntheticModel.Sub(0, Corners: corners.ToArray()))));
        var option = new BodyOption("Legs", "", name, name + ".mdl", Legs, "_dwn");
        paths[option] = path;
        return option;
    }

    private BodySizeMatch.Ranking Read(ModelParts cloth, IReadOnlyList<BodyOption> options, bool hem)
        => BodySizeMatch.RankByCloth(cloth, options, o => paths[o], hem)!;

    private (float Share, float GapMm) On(ModelParts cloth, BodyOption body)
    {
        var on = BodySizeMatch.ClothAgainst(cloth, paths[body])!.Value;
        return ((float)on.Inside / on.Near, on.Gap * 1000f);
    }

    /// <summary>1% tucked under Small, half the hem between Small and Medium, half above both.</summary>
    private static ModelParts Tucked()
        => ClothOf(new Column(3, -0.001f, -0.07f), new Column(147, 0.001f, -0.03f), new Column(150, 0.004f, 0.01f));

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-1")]
    [Trait("Plan", "AC-hem-legs-tuck-7")]
    [Trait("Plan", "EDGE-hem-legs-tuck-8")]
    [Trait("Plan", "EDGE-hem-legs-tuck-18")]
    public void Tucked_hem_reads_the_size_it_nearly_clears()
    {
        var cloth = Tucked();
        BodyOption s = Body("s", 0f), m = Body("m", 0.002f), l = Body("l", 0.003f);
        Assert.Equal(0.01f, On(cloth, s).Share, 3);
        Assert.Equal(0.5f, On(cloth, m).Share, 3);

        var hem = Read(cloth, [s, m, l], hem: true);
        Assert.Equal(Confidence.Likely, hem.Confidence);
        Assert.True(hem.FromCloth);
        Assert.Equal(HemTuck.Read, hem.HemStep);
        // Small first; the sizes it passes into follow by gap (Large's 1 mm before Medium's 2 mm).
        Assert.Equal([s, l, m], hem.Scores.Select(x => x.Option));

        // Without the hem rule, today's reading: nothing clears, so Ambiguous, sorted by gap; leaving it out is the same.
        var plain = Read(cloth, [s, m, l], hem: false);
        Assert.Equal(Confidence.Ambiguous, plain.Confidence);
        Assert.Equal(HemTuck.NotTried, plain.HemStep);
        Assert.Equal([l, m, s], plain.Scores.Select(x => x.Option));
        var omitted = BodySizeMatch.RankByCloth(cloth, [s, m, l], o => paths[o])!;
        Assert.Equal(plain.Confidence, omitted.Confidence);
        Assert.Equal(plain.Scores, omitted.Scores);
        Assert.Equal(HemTuck.NotTried, omitted.HemStep);
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-2")]
    [Trait("Plan", "EDGE-hem-legs-tuck-4")]
    public void Twins_in_the_tuck_read_as_the_first_listed()
    {
        // The twin sits 10 µm higher: as tucked (1%), its gap 0.4% SMALLER — so only the author's listing, not the gap,
        // can put the first-listed first in both orders.
        var cloth = Tucked();
        BodyOption s = Body("s", 0f), twin = Body("s2", 0.00001f, shift: 0.001f), m = Body("m", 0.002f);
        Assert.Equal(On(cloth, s).Share, On(cloth, twin).Share, 4);
        Assert.True(On(cloth, twin).GapMm < On(cloth, s).GapMm, "the twin's gap must be the smaller");

        var first = Read(cloth, [s, twin, m], hem: true);
        Assert.Equal(Confidence.Likely, first.Confidence);
        Assert.Equal(HemTuck.Read, first.HemStep);
        Assert.Equal(s, first.Best!.Value.Option);

        var swapped = Read(cloth, [twin, s, m], hem: true);
        Assert.Equal(Confidence.Likely, swapped.Confidence);
        Assert.Equal(twin, swapped.Best!.Value.Option);

        Assert.Equal(first.Scores, Read(cloth, [s, twin, m], hem: true).Scores);
    }

    [Fact]
    [Trait("Plan", "EDGE-hem-legs-tuck-18")]
    public void Larger_sizes_with_larger_gaps_read_the_one_nearly_cleared()
    {
        // As Slay Ride: the sizes the hem passes into sit with MORE room over the rest of it (Medium 4.09 mm vs 3.21 mm).
        var cloth = ClothOf(new Column(3, -0.001f, -0.07f), new Column(147, 0.001f, -0.03f), new Column(150, 0.009f, 0.01f));
        BodyOption s = Body("s", 0f), m = Body("m", 0.002f), l = Body("l", 0.003f);
        Assert.True(On(cloth, m).GapMm > On(cloth, s).GapMm && On(cloth, l).GapMm > On(cloth, s).GapMm);

        var hem = Read(cloth, [s, m, l], hem: true);
        Assert.Equal(Confidence.Likely, hem.Confidence);
        Assert.Equal(HemTuck.Read, hem.HemStep);
        Assert.Equal(s, hem.Best!.Value.Option);
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-2")]
    [Trait("Plan", "EDGE-hem-legs-tuck-5")]
    public void A_twin_further_inside_does_not_block_the_reading()
    {
        // The twin's belly (from x 0.06) holds 4% more of the hem, at about the hem's mean gap: Neobelly SFW Small.
        var cloth = ClothOf(new Column(3, -0.001f, -0.07f), new Column(12, 0.0026f, 0.075f),
                            new Column(120, 0.001f, -0.03f), new Column(165, 0.004f, 0.01f));
        BodyOption s = Body("s", 0f), twin = Body("belly", 0f, bump: 0.003f), m = Body("m", 0.002f);
        Assert.Equal(0.05f, On(cloth, twin).Share, 3);
        Assert.True(MathF.Abs(On(cloth, twin).GapMm - On(cloth, s).GapMm) <= On(cloth, s).GapMm * BodySizeMatch.SameAnswer);

        var hem = Read(cloth, [s, twin, m], hem: true);
        Assert.Equal(Confidence.Likely, hem.Confidence);
        Assert.Equal(HemTuck.Read, hem.HemStep);
        Assert.Equal([s, twin, m], hem.Scores.Select(x => x.Option));
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-3")]
    [Trait("Plan", "EDGE-hem-legs-tuck-3")]
    public void Two_sizes_nearly_cleared_stay_ambiguous()
    {
        var cloth = Tucked();
        BodyOption xs = Body("xs", -0.0005f), s = Body("s", 0f), m = Body("m", 0.002f);
        Assert.True(On(cloth, xs).Share <= BodySizeMatch.NearlyClearsBelow);

        var hem = Read(cloth, [xs, s, m], hem: true);
        Assert.Equal(Confidence.Ambiguous, hem.Confidence);
        Assert.Equal(HemTuck.SizesTie, hem.HemStep);
        Assert.Equal(Read(cloth, [xs, s, m], hem: false).Scores, hem.Scores);
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-3")]
    [Trait("Plan", "EDGE-hem-legs-tuck-2")]
    public void A_best_size_more_than_tucked_stays_ambiguous()
    {
        var cloth = ClothOf(new Column(9, -0.001f, -0.07f), new Column(141, 0.001f, -0.03f), new Column(150, 0.004f, 0.01f));
        BodyOption s = Body("s", 0f), m = Body("m", 0.002f);
        Assert.Equal(0.03f, On(cloth, s).Share, 3);

        var hem = Read(cloth, [s, m], hem: true);
        Assert.Equal(Confidence.Ambiguous, hem.Confidence);
        Assert.Equal(HemTuck.NoneNearlyClear, hem.HemStep);
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-3")]
    [Trait("Plan", "EDGE-hem-legs-tuck-6")]
    public void No_size_plainly_passed_into_stays_ambiguous()
    {
        // Medium holds 6% of the hem: not a twin (its gap is another), not plainly passed into either.
        var cloth = ClothOf(new Column(3, -0.001f, -0.07f), new Column(15, 0.0005f, -0.05f), new Column(282, 0.004f, 0.01f));
        BodyOption s = Body("s", 0f), m = Body("m", 0.001f);
        Assert.Equal(0.06f, On(cloth, m).Share, 3);
        var middle = Read(cloth, [s, m], hem: true);
        Assert.Equal(Confidence.Ambiguous, middle.Confidence);
        Assert.Equal(HemTuck.MiddleSize, middle.HemStep);

        // Small and its twin only: nothing larger pins Small as the tightest.
        var tucked = Tucked();
        BodyOption s1 = Body("s1", 0f), twin = Body("s1b", 0f, shift: 0.001f);
        var alone = Read(tucked, [s1, twin], hem: true);
        Assert.Equal(Confidence.Ambiguous, alone.Confidence);
        Assert.Equal(HemTuck.NothingPassedInto, alone.HemStep);
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-3")]
    [Trait("Plan", "EDGE-hem-legs-tuck-7")]
    public void A_middle_size_stays_ambiguous()
    {
        var cloth = ClothOf(new Column(3, -0.001f, -0.07f), new Column(12, 0.0005f, -0.05f),
                            new Column(105, 0.0015f, -0.03f), new Column(180, 0.004f, 0.01f));
        BodyOption s = Body("s", 0f), m = Body("m", 0.001f), l = Body("l", 0.002f);
        Assert.Equal(0.05f, On(cloth, m).Share, 3);
        Assert.Equal(0.4f, On(cloth, l).Share, 3);

        var hem = Read(cloth, [s, m, l], hem: true);
        Assert.Equal(Confidence.Ambiguous, hem.Confidence);
        Assert.Equal(HemTuck.MiddleSize, hem.HemStep);
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-3")]
    [Trait("Plan", "EDGE-hem-legs-tuck-17")]
    public void A_size_the_gap_cannot_tell_apart_stays_ambiguous()
    {
        // Medium's belly holds 13% of the hem and leaves the rest at Small's gap.
        var cloth = ClothOf(new Column(3, -0.001f, -0.07f), new Column(36, 0.0026f, 0.075f),
                            new Column(111, 0.001f, -0.03f), new Column(150, 0.004f, 0.01f));
        BodyOption s = Body("s", 0f), m = Body("m", 0f, bump: 0.003f), l = Body("l", 0.002f);
        Assert.True(On(cloth, m).Share >= BodySizeMatch.PlainlyInside);
        Assert.True(MathF.Abs(On(cloth, m).GapMm - On(cloth, s).GapMm) <= On(cloth, s).GapMm * BodySizeMatch.SameAnswer);

        var hem = Read(cloth, [s, m, l], hem: true);
        Assert.Equal(Confidence.Ambiguous, hem.Confidence);
        Assert.Equal(HemTuck.GapCannotTell, hem.HemStep);
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-7")]
    [Trait("Plan", "EDGE-hem-legs-tuck-1")]
    public void A_hem_that_clears_reads_as_before()
    {
        var cloth = ClothOf(new Column(150, 0.001f, -0.03f), new Column(150, 0.004f, 0.01f));
        BodyOption s = Body("s", 0f), m = Body("m", 0.002f);

        var hem = Read(cloth, [s, m], hem: true);
        var plain = Read(cloth, [s, m], hem: false);
        Assert.Equal(Confidence.Likely, hem.Confidence);
        Assert.Equal(plain.Confidence, hem.Confidence);
        Assert.Equal(plain.Scores, hem.Scores);
        Assert.Equal(HemTuck.NotTried, hem.HemStep);
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-7")]
    [Trait("Plan", "EDGE-hem-legs-tuck-20")]
    public void A_hem_tucked_into_the_larger_size_it_was_made_on_reads_the_smaller_known_limitation()
    {
        // Made on Medium, 1.3% tucked into it; it clears Small strictly, so the strict rule reads Small, as before.
        var cloth = ClothOf(new Column(4, 0.0015f, -0.07f), new Column(116, 0.0025f, -0.03f), new Column(180, 0.004f, 0.01f));
        BodyOption s = Body("s", 0f), m = Body("m", 0.002f), l = Body("l", 0.003f);
        Assert.Equal(0f, On(cloth, s).Share);
        Assert.Equal(4f / 300f, On(cloth, m).Share, 3);

        foreach (bool hem in new[] { true, false })
        {
            var reading = Read(cloth, [s, m, l], hem);
            Assert.Equal(Confidence.Likely, reading.Confidence);
            Assert.Equal(s, reading.Best!.Value.Option);
            Assert.Equal(HemTuck.NotTried, reading.HemStep);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-hem-legs-tuck-9")]
    public void Other_families_never_decide_the_hem()
    {
        var cloth = Tucked();
        BodyOption s = Body("s", 0f), m = Body("m", 0.002f), other = Body("gen", -0.002f, cells: 40);
        Assert.Equal(0f, On(cloth, other).Share);

        var hem = Read(cloth, [s, m, other], hem: true);
        Assert.Equal(Confidence.Likely, hem.Confidence);
        Assert.Equal(HemTuck.Read, hem.HemStep);
        Assert.Equal([s, m, other], hem.Scores.Select(x => x.Option));
    }

    [Fact]
    [Trait("Plan", "EDGE-hem-legs-tuck-15")]
    public void Too_little_hem_near_the_legs_reads_nothing()
    {
        var cloth = ClothOf(new Column(10, 0.001f, 0f));
        BodyOption s = Body("s", 0f), m = Body("m", 0.002f);
        Assert.Null(BodySizeMatch.RankByCloth(cloth, [s, m], o => paths[o], hem: true));
    }
}
