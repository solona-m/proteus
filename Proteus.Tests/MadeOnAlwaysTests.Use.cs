using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Xunit;
using Confidence = Proteus.Services.BodySizeMatch.Confidence;
using MadeOnFit = Proteus.Services.SizeSetRefit.MadeOnFit;
using Reading = Proteus.Services.SizeSetRefit.SourceReading;
using Use = Proteus.Services.SizeSetRefit.SourceUse;

namespace Proteus.Tests;

/// <summary>Whether the body chosen under "Made on" or the automatic reading is used, and which size is put there by best
/// guess when none can be placed (plan made-on-always).</summary>
public class MadeOnAlwaysUseTests
{
    private static BodyOption Option(string name) => new("Legs", "", name, name + ".mdl", "x_dwn.mdl", "_dwn");

    private static AutoRefitDecisions.Pick Auto(string dir, Confidence confidence) => new(dir, Option("M"), confidence, false);

    private static Reading OnPick(MadeOnFit? fit, bool placed, int own = 0)
        => new(placed ? Auto("Body A", Confidence.Likely) : null, true, fit) { OwnPoints = own };

    private static Use Of(AutoRefitDecisions.Pick? auto, Reading read, string? madeOn = "Body A")
        => SizeSetRefit.UseOf(auto, madeOn, () => read);

    [Fact]
    [Trait("Plan", "AC-made-on-always-4")]
    [Trait("Plan", "EDGE-made-on-always-9")]
    public void The_pick_wins_but_over_a_size_plainly_another_bodys() // [AC-made-on-always-4] [EDGE-made-on-always-9]
    {
        var taken = OnPick(MadeOnFit.Taken, true);
        foreach (var c in new[] { Confidence.Likely, Confidence.Guess, Confidence.Exact })
            if (AutoRefitDecisions.Proceed(c)) Assert.Equal(Use.Pick, Of(Auto("Body B", c), taken));
        Assert.Equal(Use.Pick, Of(null, taken));
        Assert.Equal(Use.Pick, Of(Auto("Body B", Confidence.Exact), OnPick(MadeOnFit.Trusted, true)));

        // 100 points only the other body explains keep an Exact size there; 99 don't.
        Assert.Equal(Use.Pick, Of(Auto("Body B", Confidence.Exact), OnPick(MadeOnFit.Taken, true, 99)));
        Assert.Equal(Use.Automatic, Of(Auto("Body B", Confidence.Exact), OnPick(MadeOnFit.Taken, true, 100)));
        Assert.Equal(Use.Automatic, Of(Auto("Body B", Confidence.Exact), OnPick(MadeOnFit.TooFar, false, 100)));
        // Not Exact: only when a quarter of its skin is that body's alone, and never by fewer than 100 points.
        var likely = Auto("Body B", Confidence.Likely);
        Assert.Equal(Use.Pick, Of(likely, OnPick(MadeOnFit.Taken, true, 5000) with { OwnShare = 0.24f }));
        Assert.Equal(Use.Automatic, Of(likely, OnPick(MadeOnFit.Taken, true, 5000) with { OwnShare = 0.25f }));
        Assert.Equal(Use.Pick, Of(likely, OnPick(MadeOnFit.Taken, true, 99) with { OwnShare = 0.9f }));
    }

    [Fact]
    [Trait("Plan", "AC-made-on-always-3")]
    [Trait("Plan", "AC-made-on-always-9")]
    [Trait("Plan", "EDGE-made-on-always-8")]
    [Trait("Plan", "EDGE-made-on-always-10")]
    public void What_the_pick_cannot_say() // [AC-made-on-always-3] [AC-made-on-always-9] [EDGE-made-on-always-8] [EDGE-made-on-always-10]
    {
        // It is the body the size reads on: read as ever, the pick never asked.
        Reading Never() => throw new InvalidOperationException("not needed");
        Assert.Equal(Use.Automatic, SizeSetRefit.UseOf(Auto("body a", Confidence.Likely), "Body A", Never));
        // No Made on: as ever.
        Assert.Equal(Use.Automatic, SizeSetRefit.UseOf(Auto("Body B", Confidence.Likely), null, Never));
        Assert.Equal(Use.Nothing, SizeSetRefit.UseOf(null, null, Never));

        // Not installed, or with no model of the part: the automatic reading, else nothing.
        foreach (var fit in new MadeOnFit?[] { null, MadeOnFit.NoSizes })
        {
            Assert.Equal(Use.Automatic, Of(Auto("Body B", Confidence.Likely), OnPick(fit, false)));
            Assert.Equal(Use.Nothing, Of(null, OnPick(fit, false)));
        }
        // Every other refusal is set aside, never a reading on another body.
        foreach (var fit in Enum.GetValues<MadeOnFit>().Except([MadeOnFit.Taken, MadeOnFit.Trusted, MadeOnFit.NoSizes]))
        {
            Assert.Equal(Use.SetAside, Of(null, OnPick(fit, false)));
            Assert.Equal(Use.SetAside, Of(Auto("Body B", Confidence.Likely), OnPick(fit, false)));
        }
    }

    [Fact]
    [Trait("Plan", "AC-made-on-always-3")]
    [Trait("Plan", "EDGE-made-on-always-5")]
    public void The_best_guess_is_the_nearest_skin_then_cloth_then_the_authors_first() // [AC-made-on-always-3] [EDGE-made-on-always-5]
    {
        static (string, Reading, int) Aside(string key, int order, float? rms, bool cloth = false, float? off = null)
            => (key, new Reading(null, true, MadeOnFit.Unclear)
            {
                Nearest = rms is { } r ? new BodySizeMatch.Score(Option(key), 0f, r) : null, NearestByCloth = cloth, NearestOff = off,
            }, order);

        Assert.Equal("near", SizeSetRefit.BestAside([Aside("far", 0, 0.02f), Aside("near", 1, 0.01f), Aside("cloth", 2, 0.001f, true)]));
        Assert.Equal("cloth", SizeSetRefit.BestAside([Aside("bare", 0, null), Aside("cloth", 1, 0.02f, true)]));
        Assert.Equal("close", SizeSetRefit.BestAside([Aside("off", 0, 0.01f, off: 0.02f), Aside("close", 1, 0.01f, off: 0.01f)]));
        Assert.Equal("first", SizeSetRefit.BestAside([Aside("second", 1, null), Aside("first", 0, null)]));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-17")]
    public void Own_points_are_a_set_difference_never_one_of_counts() // [EDGE-made-on-always-17]
    {
        string dir = Directory.CreateTempSubdirectory("made-on-always-").FullName;
        try
        {
            // The garment's points 0–299: one body holds 0–149 of them, the other 150–299. As many each, and none shared.
            string Write(string name, int from, int count)
            {
                string path = Path.Combine(dir, name + ".mdl");
                File.WriteAllBytes(path, Strip(from, count));
                return path;
            }
            string other = Write("other", 0, 150), pick = Write("pick", 150, 150), both = Write("both", 0, 300);
            var garment = ModelPartReader.Read(Strip(0, 300))!;
            Assert.Equal(300, BodySizeMatch.AllSkinPoints(garment).Count);
            Assert.Equal(150, BodySizeMatch.ExactOnlyOn(garment, other, pick));
            Assert.Equal(150, BodySizeMatch.ExactOnlyOn(garment, other, null));
            Assert.Equal(0, BodySizeMatch.ExactOnlyOn(garment, other, both));
            Assert.Equal(0, BodySizeMatch.ExactOnlyOn(garment, Path.Combine(dir, "gone.mdl"), pick));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>A strip of body skin over points <paramref name="from"/> onwards, 1 cm apart, each at its own place.</summary>
    private static byte[] Strip(int from, int count)
    {
        var at = Enumerable.Range(from, count).Select(i => new Vector3(i / 2 * 0.01f, i % 2 * 0.01f, 0f)).ToArray();
        return SyntheticModel.BuildSurface([], new SyntheticModel.SurfaceMesh(
            "/mt_c0201b0001_bibo.mtrl", at, at.Select(_ => Vector3.UnitZ).ToArray(), at.Select(p => new Vector2(p.X, p.Y)).ToArray(),
            new (string, float)[]?[count],
            [(0u, Enumerable.Range(0, count - 2).SelectMany(i => new[] { i, i + 1, i + 2 }).ToArray())]));
    }
}
