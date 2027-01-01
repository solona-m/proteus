using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Codes = Proteus.Services.SizeSetRefit.Codes;
using MadeOnFit = Proteus.Services.SizeSetRefit.MadeOnFit;
using TwinFit = Proteus.Services.SizeSetRefit.TwinFit;

namespace Proteus.Tests;

/// <summary>
/// The body chosen under "Made on" is always used (plan made-on-always): the rules, on invented bodies and hand-made
/// models. The real runs are in <see cref="MadeOnAlwaysHsLocalTests"/> and its neighbours.
/// </summary>
public class MadeOnAlwaysTests
{
    private const string Legs = "chara/equipment/e0375/model/c0101e0375_dwn.mdl";
    private const string HerLegs = "chara/equipment/e0375/model/c0201e0375_dwn.mdl";

    private static SizeSetRefit.Piece Mens(string? group = "Size", string slot = "_dwn", string race = "0101",
                                           params (string?, string)[] options)
        => new(Legs.Replace("_dwn", slot).Replace("c0101", "c" + race), slot, group,
               options.Length > 0 ? options : [("One", "one/m.mdl")], "Legs", "Legs", race);

    private static BodyOption Option(string name, string slot = "_dwn", string race = "0201")
        => new("Legs", "", name, name + ".mdl", $"chara/equipment/e0000/model/c{race}e0000{slot}.mdl", slot);

    private static BodySizeCatalog Body(params BodyOption[] options) => new("C:/none", options);

    /// <summary><paramref name="n"/> points 1 cm apart along x, from <paramref name="from"/>.</summary>
    private static float[] Points(int n, int from = 0)
        => Enumerable.Range(from, n).SelectMany(i => new[] { i * 0.01f, 0f, 0f }).ToArray();

    // ── when a men's piece is made from the women's model ────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-made-on-always-2")]
    public void Crossing_is_only_for_a_mens_body_part_the_picked_body_has_for_women_alone() // [AC-made-on-always-2]
    {
        var womens = Body(Option("M"), Option("M", "_top"));
        Assert.True(SizeSetRefit.CrossesByMadeOn(Mens(), womens));
        Assert.True(SizeSetRefit.CrossesByMadeOn(Mens(slot: "_top"), womens));
        Assert.False(SizeSetRefit.CrossesByMadeOn(Mens(), null));
        Assert.False(SizeSetRefit.CrossesByMadeOn(Mens(slot: "_sho"), womens));
        Assert.False(SizeSetRefit.CrossesByMadeOn(Mens(race: "0201"), womens));
        Assert.False(SizeSetRefit.CrossesByMadeOn(Mens(), Body(Option("M"), Option("Him", race: "0101"))));
        Assert.False(SizeSetRefit.CrossesByMadeOn(Mens(), Body(Option("M", "_top"))));
    }

    [Fact]
    [Trait("Plan", "AC-made-on-always-2")]
    public void Mens_inputs_are_built_for_a_ticked_mens_body_with_made_on() // [AC-made-on-always-2]
    {
        string hs = DerivedBodies.KeyOf("Some Men's Body", true);
        string hers = DerivedBodies.KeyOf("Some Women's Body", false);
        Assert.True(SizeSetRefit.NeedsAcross([hs], "Body A"));
        Assert.True(SizeSetRefit.NeedsAcross(["tbse"], "Body A"));
        Assert.False(SizeSetRefit.NeedsAcross([hs, "tbse"], null));
        Assert.False(SizeSetRefit.NeedsAcross([hers, "rue"], "Body A"));
        Assert.True(SizeSetRefit.NeedsAcross(["tbse" + SizeSetKey.ForMenSuffix], null));
    }

    [Fact]
    [Trait("Plan", "AC-made-on-always-11")]
    [Trait("Plan", "EDGE-made-on-always-29")]
    public void A_run_gets_skeletons_for_every_feature_that_needs_them() // [AC-made-on-always-11] [EDGE-made-on-always-29]
    {
        void Needs(bool want, string? madeOn, params string[] keys)
        {
            Assert.Equal(want, SizeSetRefit.NeedsAcross(keys, madeOn));
            var prepared = SizeSetLaunch.Prepare(new Dictionary<string, string>(), @"C:\mods", _ => new Dictionary<string, string?>(),
                                                 @"C:\mods\Outfit", keys, true, false, true, false, false, madeOn, null!, _ => null,
                                                 NSubstitute.Substitute.For<Dalamud.Plugin.Services.IPluginLog>());
            Assert.Equal(want, prepared.Request.Across != null);
        }
        Needs(true, null, "rue@men");
        Needs(true, null, "tbse@women");
        Needs(true, "Body A", "tbse");
        Needs(true, "Body A", "tbse", "rue@men");
        Needs(false, "Body A", "tbse@men", "rue");   // no such tick
        Needs(false, null, "tbse", "rue");
        // A body's folder may be called anything.
        foreach (string suffix in new[] { SizeSetKey.ForMenSuffix, SizeSetKey.ForWomenSuffix })
        {
            Needs(true, "Body A", DerivedBodies.KeyOf("Body" + suffix, true));
            Needs(false, null, DerivedBodies.KeyOf("Body" + suffix, true));
            Needs(false, "Body A", DerivedBodies.KeyOf("Body" + suffix, false));
        }
    }

    [Fact]
    [Trait("Plan", "AC-made-on-always-2")]
    [Trait("Plan", "EDGE-made-on-always-1")]
    [Trait("Plan", "EDGE-made-on-always-2")]
    [Trait("Plan", "EDGE-made-on-always-3")]
    public void The_twin_is_the_same_options_women_model_and_the_same_shape() // [AC-made-on-always-2] [EDGE-made-on-always-1] [EDGE-made-on-always-2] [EDGE-made-on-always-3]
    {
        var piece = Mens();
        var files = new Dictionary<string, float[]>
        {
            ["one/m.mdl"] = Points(100), ["one/w.mdl"] = Points(95), ["base/w.mdl"] = Points(100), ["other/w.mdl"] = Points(100, 500),
        };
        float[]? Read(string f) => files.GetValueOrDefault(f);
        PenumbraModMeta.Redirect R(string path, string file, string source) => new(path, file, source);

        // Another group giving both paths is never the twin.
        PenumbraModMeta.Redirect[] own = [R(Legs, "x.mdl", "Items / Breeches"), R(HerLegs, "other/w.mdl", "Items / Breeches"),
                                          R(HerLegs, "one/w.mdl", "Size / One"), R(HerLegs, "base/w.mdl", "")];
        var twin = SizeSetRefit.TwinOf(piece, "One", "one/m.mdl", own, Read);
        Assert.Equal((TwinFit.Same, "one/w.mdl"), (twin.Fit, twin.File));
        Assert.Equal(0.95, twin.Likeness, 3);

        // The option gives none: the default files' one.
        Assert.Equal("base/w.mdl", SizeSetRefit.TwinOf(piece, "One", "one/m.mdl", [own[3]], Read).File);
        // None at all, or only another group's.
        Assert.Equal(TwinFit.None, SizeSetRefit.TwinOf(piece, "One", "one/m.mdl", [own[0], own[1]], Read).Fit);
        // Another shape; and one that can't be read, on either side, which is no other shape.
        Assert.Equal(TwinFit.OtherShape,
                     SizeSetRefit.TwinOf(piece, "One", "one/m.mdl", [R(HerLegs, "other/w.mdl", "Size / One")], Read).Fit);
        Assert.Equal(TwinFit.Unreadable,
                     SizeSetRefit.TwinOf(piece, "One", "one/m.mdl", [R(HerLegs, "gone.mdl", "Size / One")], Read).Fit);
        Assert.Equal(TwinFit.Unreadable, SizeSetRefit.TwinOf(piece, "One", "gone.mdl", [own[2]], Read).Fit);
    }

    // ── the same build ───────────────────────────────────────────────────────────────────────────────────────────

    private static readonly BodyOption Sfw = Option("SFW"), NudeA = Option("Nude A"), NudeB = Option("Nude B"),
                                       Large = Option("Large");

    private static readonly Dictionary<string, SameBuild.Skin> Skins = new()
    {
        // The underwear one's 100 points: 90 on A, 96 on B, 50 on the larger size.
        [Sfw.Rel] = new(Points(100), 50),
        [NudeA.Rel] = new(Points(90).Concat(Points(60, 1000)).ToArray(), 80),
        [NudeB.Rel] = new(Points(96).Concat(Points(60, 2000)).ToArray(), 80),
        [Large.Rel] = new(Points(50).Concat(Points(100, 3000)).ToArray(), 80),
    };

    private static SameBuild.Skin? SkinOf(BodyOption o) => Skins.GetValueOrDefault(o.Rel);

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-16")]
    public void Same_build_is_told_by_skin_and_the_best_share_is_the_nude_one() // [EDGE-made-on-always-16]
    {
        BodyOption[] all = [Sfw, NudeA, NudeB, Large];
        Assert.Equal([NudeB, NudeA], SameBuild.Of(Sfw, all, SkinOf));
        Assert.Equal(NudeB, SameBuild.NudeOf(Sfw, all, SkinOf));
        Assert.Null(SameBuild.NudeOf(NudeB, all, SkinOf));
        Assert.Empty(SameBuild.Of(Option("unreadable"), all, SkinOf));
    }

    private static SizeSetRefit.Attempt<string> Tried(BodyOption o, bool ok, double coverage) => new(o, o.Name, ok, coverage);

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-12")]
    [Trait("Plan", "EDGE-made-on-always-16")]
    [Trait("Plan", "EDGE-made-on-always-20")]
    public void Coverage_decides_which_of_the_build_is_used() // [EDGE-made-on-always-12] [EDGE-made-on-always-16] [EDGE-made-on-always-20]
    {
        // The size as read passes: nothing else is tried.
        var read = SizeSetRefit.BestBuild(NudeA, () => throw new InvalidOperationException("not needed"), o => Tried(o, true, 0.91));
        Assert.Same(NudeA, read.MadeFor);
        // Refused: every other one is, and the best coverage wins over the better share, which is listed first.
        var tried = new List<BodyOption>();
        var best = SizeSetRefit.BestBuild(Sfw, () => [NudeB, NudeA], o =>
        {
            tried.Add(o);
            return o == Sfw ? Tried(o, false, 0.8) : Tried(o, true, o == NudeA ? 0.97 : 0.93);
        });
        Assert.Equal([Sfw, NudeB, NudeA], tried);
        Assert.Same(NudeA, best.MadeFor);
        // Equal coverage: the listed order.
        Assert.Same(NudeB, SizeSetRefit.BestBuild(Sfw, () => [NudeB, NudeA], o => Tried(o, o != Sfw, 0.95)).MadeFor);
        // None passes: the size as read, with its own refusal.
        var none = SizeSetRefit.BestBuild(Sfw, () => [NudeB, NudeA], o => Tried(o, false, o == Sfw ? 0.6 : 0.89));
        Assert.Equal((Sfw, false, "SFW"), (none.MadeFor, none.Ok, none.Result));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-19")]
    public void A_skin_of_many_points_keeps_its_whole_share() // [EDGE-made-on-always-19]
    {
        // 5000 points against the same 5000 and one before them: thinned, every second point of one is none of the other's.
        var a = Grid(5000, 0);
        var b = Grid(5001, -1);
        Assert.True(BodySizeMatch.SkinPoints(a).Count < 5000);
        Assert.Equal(5000, BodySizeMatch.AllSkinPoints(a).Count);
        Assert.Equal(1.0, SameBuild.Share(SameBuild.SkinOf(a)!, SameBuild.SkinOf(b)!), 3);
    }

    private static ModelParts Grid(int points, int from)
    {
        var at = Enumerable.Range(from, points).Select(i => new Vector3(i % 100 * 0.01f, i / 100 * 0.01f, i < 0 ? 1f : 0f)).ToArray();
        var triangles = Enumerable.Range(0, points - 2).SelectMany(i => new[] { i, i + 1, i + 2 }).ToArray();
        return new ModelParts
        {
            Positions = at.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray(),
            Normals = new float[points * 3],
            MeshSpans = [new MeshSpan(0, 0, points)],
            Parts =
            [
                new ModelPart
                {
                    Mesh = 0, Submesh = 0, Island = -1, Label = "1.1", Material = "/mt_c0201b0001_bibo.mtrl", Triangles = triangles,
                    Ordinals = Enumerable.Range(0, points - 2).ToArray(), AttributeMask = 0, Min = default, Max = default,
                    Toggleable = true,
                },
            ],
            AttributeNames = [], Min = default, Max = default, ShatteredSubmeshes = new Dictionary<string, int>(),
        };
    }

    // ── the trans men's bodies' skin name ────────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-14")]
    public void Ftmse_is_a_mans_skin_in_the_Tbse_layout() // [EDGE-made-on-always-14]
    {
        Assert.Equal("gen3", SecondSkinWriter.SkinMaterialBodyType("/mt_c0101b0001_ftmse.mtrl"));
        Assert.Equal(SecondSkinWriter.SkinMaterialBodyType("/mt_c0101b0001_b.mtrl"),
                     SecondSkinWriter.SkinMaterialBodyType("/mt_c0101b0001_ftmse.mtrl"));
        Assert.True(SecondSkinWriter.IsBodySkinMaterial("/mt_c0101b0001_ftmse.mtrl"));
        Assert.False(SecondSkinWriter.IsBodySkinMaterial("/mt_c0101e0375_dwn_ftmse.mtrl"));
        Assert.Equal(UVRemapService.TbseSpace, UVRemapService.LayoutOfPartMaterial("/mt_c0101b0001_ftmse.mtrl", true));
        Assert.Null(UVRemapService.LayoutOfPartMaterial("/mt_c0101b0001_ftmse.mtrl", false));
        Assert.Null(UVRemapService.LayoutOfPartMaterial("/mt_c0101e0375_dwn_ftmse.mtrl", true));
    }

    [Theory]
    [InlineData("/mt_c0101b0001_ftmse.mtrl", "/mt_c0101b0001_ftmse.mtrl")]
    [InlineData("/mt_c0101b0001_ftmse.mtrl", "/mt_c0101b0001_b.mtrl")]
    [InlineData("/mt_c0101b0001_b.mtrl", "/mt_c0101b0001_ftmse.mtrl")]
    [Trait("Plan", "EDGE-made-on-always-14")]
    public void Shells_on_all_and_mixed_ftmse_bodies_take_womens_art_in_the_Tbse_layout(string first, string second) // [EDGE-made-on-always-14]
    {
        SyntheticModel.SurfaceMesh Mesh(string material, float y) => new(
            material, [new(0, y, 0), new(0.1f, y, 0), new(0, y + 0.1f, 0)], [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [new(0, 0), new(1, 0), new(0, 1)], new (string, float)[]?[3], [(0u, [0, 1, 2])]);
        byte[] body = SyntheticModel.BuildSurface([], Mesh(first, 0), Mesh(second, 1));
        Assert.Equal(UVRemapService.TbseSpace, SecondSkinService.PartMenLayout(body));
    }

    // ── what is said ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-made-on-always-6")]
    [Trait("Plan", "EDGE-made-on-always-1")]
    [Trait("Plan", "EDGE-made-on-always-2")]
    public void Each_refusal_gives_its_own_reason() // [AC-made-on-always-6] [EDGE-made-on-always-1] [EDGE-made-on-always-2]
    {
        var s = Strings.SizeSet;
        Assert.Equal((string.Format(s.MadeOnNoModelsFmt, "Legs", "Body A"), Codes.NotMadeOn),
                     SizeSetRefit.UnreadableNote("Legs", "a", "Body A", false, [MadeOnFit.NoSizes], noneParsed: false));
        Assert.Equal((string.Format(s.MadeOnNoTwinFmt, "Legs", "Body A"), Codes.NotMadeOn),
                     SizeSetRefit.NoTwinNote("Legs", "Body A", [TwinFit.None]));
        Assert.Equal((string.Format(s.MadeOnOtherShapeFmt, "Legs", "Body A"), Codes.NotMadeOn),
                     SizeSetRefit.NoTwinNote("Legs", "Body A", [TwinFit.None, TwinFit.OtherShape, TwinFit.Unreadable]));
        Assert.Equal((string.Format(s.UnreadableFmt, "Legs"), Codes.Unreadable),
                     SizeSetRefit.NoTwinNote("Legs", "Body A", [TwinFit.None, TwinFit.Unreadable]));
        string[] said = [s.MadeOnNoModelsFmt, s.MadeOnNoTwinFmt, s.MadeOnOtherShapeFmt, s.NotMadeOnFmt, s.MadeOnMissingFmt];
        Assert.Equal(said.Length, said.Distinct().Count());
    }

    [Fact]
    [Trait("Plan", "AC-made-on-always-5")]
    public void A_warning_is_added_once() // [AC-made-on-always-5]
    {
        var log = new SizeSetRefit.RunLog();
        SizeSetRefit.AddWarningOnce(log, "a");
        SizeSetRefit.AddWarningOnce(log, "a");
        Assert.Equal(["a"], log.Warnings);
    }
}
