using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// #130 on real garments across four body families: the cloth fold count leaves out exactly the non-cloth triangles the
/// old count included, drops no cloth triangle, finds no cloth corner at a non-finite place, and changes nothing written.
/// </summary>
[Trait("Speed", "Slow")]
public class ClothFoldedLocalTests(ITestOutputHelper output)
{
    internal const string Auricula = LocalData.Mods + ":Auricula - by Solona";
    private const string Bibo = LocalData.Mods + ":Bibo+";
    private const string Rue = LocalData.Mods + ":hs-Rue+-2.2.7-y0f";
    private const string Neolithe = LocalData.Mods + ":Neolithe [ALL IN ONE]";
    private const string RueLegs = "files/legs - smallclothes/skull crushers - a/chara/equipment/e0000/model/c0201e0000_dwn.mdl";
    private const string BiboLegs = "Bottoms - Small Clothes/Type A - Medium/chara/equipment/e0000/model/c0201e0000_dwn.mdl";
    private const string RueChest = "files/chest - smallclothes/medium/chara/equipment/e0000/model/c0201e0000_top.mdl";
    private const string NeolitheXs = "default chest - smallclothes/sfw xs.mdl";
    private const string AuriculaTop = "top size/neolithe xs/chara/equipment/e9098/model/c0201e9098_top.mdl";
    private const string GenA = BulgeLocalTests.TbseOpt + "gen a" + BulgeLocalTests.E0;

    private static string PathOf(string mod, string rel) => BodySizeCatalog.ResolveCaseInsensitive(LocalData.Path(mod), rel);

    private static string NeolithePath(string rel)
    {
        var cat = BodySizeCatalog.Read(LocalData.Path(Neolithe));
        return cat.PathOf(cat.For("_top", "0201").First(o => RefitCore.Normal(o.Rel) == rel));
    }

    private static BodyRetarget.Planned Across(byte[] garment, byte[] from, byte[] to, string slot, bool targetMale = false,
                                               UVRemapService? maps = null)
    {
        Assert.Null(BodyRetarget.BuildPair(slot, from, to, slot, false, null, null, maps, out var pair, targetMale: targetMale));
        return BodyRetarget.Plan(ModelPartReader.Read(garment)!, (byte[])garment.Clone(), [pair], slot, replaceSkin: true,
                                 acrossBodies: true, cutHidden: true);
    }

    /// <summary>The four garments and their plans.</summary>
    private static List<(string Name, byte[] Garment, BodyRetarget.Planned Plan)> Garments()
    {
        var tbseMaps = new UVRemapService(Substitute.For<IPluginLog>(), LocalData.Path(LocalData.TbseUvMaps));
        var rueLegs = File.ReadAllBytes(PathOf(Rue, RueLegs));
        var mistletoe = File.ReadAllBytes(LocalData.Path(BulgeSpikeLocalTests.MistletoeLegs));
        var storm = File.ReadAllBytes(LocalData.Path(CrossSexNudeLegsLocalTests.StormblessedLegs));
        var (stormCat, stormOn) = CrossSexNudeLegsLocalTests.MadeFor(CrossSexNudeLegsLocalTests.StormblessedLegs, CrossSexNudeLegsLocalTests.LavaBod);
        var auricula = File.ReadAllBytes(PathOf(Auricula, AuriculaTop));
        return
        [
            ("Rue+ bare legs onto Bibo+", rueLegs, Across(rueLegs, rueLegs, File.ReadAllBytes(PathOf(Bibo, BiboLegs)), "_dwn")),
            ("Mistletoe onto TBSE Gen A (bulge)", mistletoe,
             BulgeLocalTests.WomensOntoMens(BulgeSpikeLocalTests.MistletoeLegs, BulgeLocalTests.BiboTypeAM, GenA, noBulge: false).Plan),
            ("Stormblessed onto TBSE Gen A", storm,
             Across(storm, File.ReadAllBytes(stormCat.PathOf(stormOn)), File.ReadAllBytes(LocalData.Path(GenA)), "_dwn", true, tbseMaps)),
            ("Auricula top (Neolithe XS) onto Rue+", auricula,
             Across(auricula, File.ReadAllBytes(NeolithePath(NeolitheXs)), File.ReadAllBytes(PathOf(Rue, RueChest)), "_top")),
        ];
    }

    private static readonly Regex BodyFamily = new(@"(^|/)mt_c\d{4}b\d{4}_", RegexOptions.IgnoreCase);

    /// <summary>The count as it was before cloth-fold-count, verbatim: every non-skin part, no finite check.</summary>
    private static int OldClothFolded(ModelParts before, ModelParts after, Func<ModelPart, bool>? only = null)
    {
        int folded = 0;
        foreach (var part in before.Parts.Where(p => p.Island < 0 && !SecondSkinWriter.IsBodySkinMaterial(p.Material)
                                                     && (only == null || only(p))))
            for (int t = 0; t + 2 < part.Triangles.Length; t += 3)
            {
                int a = part.Triangles[t], b = part.Triangles[t + 1], c = part.Triangles[t + 2];
                var was = Vector3.Cross(At(before.Positions, b) - At(before.Positions, a), At(before.Positions, c) - At(before.Positions, a));
                if (was.Length() * 0.5f < 1e-6f) continue;
                var now = Vector3.Cross(At(after.Positions, b) - At(after.Positions, a), At(after.Positions, c) - At(after.Positions, a));
                if (Vector3.Dot(was, now) > 0f) continue;
                folded++;
            }
        return folded;
    }

    private static Vector3 At(float[] p, int v) => new(p[v * 3], p[v * 3 + 1], p[v * 3 + 2]);

    [LocalDataFact(Rue, Bibo, Neolithe, Auricula, BulgeSpikeLocalTests.MistletoeLegs, BulgeLocalTests.BiboTypeAM, GenA,
                   CrossSexNudeLegsLocalTests.StormblessedLegs, CrossSexNudeLegsLocalTests.LavaBod, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-cloth-fold-count-1")]
    [Trait("Plan", "AC-cloth-fold-count-3")]
    [Trait("Plan", "EDGE-cloth-fold-count-10")]
    [Trait("Plan", "EDGE-cloth-fold-count-11")]
    public void Extras_never_count_and_no_cloth_triangle_is_dropped()
    {
        bool reached = false;
        foreach (var (name, garment, plan) in Garments())
        {
            var before = ModelPartReader.Read(garment)!;
            var after = ModelPartReader.Read(MeshVolumeService.Inflate(garment, plan.Edit).Model)!;
            var folds = CrossSexRefit.ClothFoldsOf(before, after);
            int old = OldClothFolded(before, after);
            int oldCloth = OldClothFolded(before, after, p => !BodyFamily.IsMatch(p.Material));
            var byMaterial = before.Parts.Where(p => p.Island < 0 && !BodyRetarget.IsGarmentClothMaterial(p.Material))
                                   .GroupBy(p => p.Material).Select(g => $"{g.Key} {g.Sum(p => p.Triangles.Length / 3)}");
            output.WriteLine($"{name}: old {old}, new {folds.Folded}, non-cloth {folds.SkippedNonCloth} ({string.Join(", ", byMaterial)}), "
                             + $"non-finite cloth {folds.SkippedNonFiniteCloth}");
            Assert.True(folds.SkippedNonFiniteCloth == 0, $"{name}: cloth at a non-finite place in {string.Join(", ", folds.NonFiniteParts)}");
            Assert.Equal(oldCloth, folds.Folded);   // old minus new lies wholly in body-mod or skin parts
            if (old > folds.Folded) reached = true;
            if (name.StartsWith("Rue+ bare legs", StringComparison.Ordinal)) Assert.Equal(0, folds.Folded);
            if (name.StartsWith("Auricula", StringComparison.Ordinal))
            {
                int piercings = before.Parts.Where(p => p.Island < 0 && p.Material.EndsWith("_neolithe_piercings.mtrl", StringComparison.OrdinalIgnoreCase))
                                      .Sum(p => p.Triangles.Length / 3);
                Assert.True(piercings > 0, "the Neolithe case is not reached: Auricula's top carries no _neolithe_piercings");
                Assert.True(folds.SkippedNonCloth >= piercings);
                Assert.All(before.Parts.Where(p => p.Material.EndsWith("_neolithe_piercings.mtrl", StringComparison.OrdinalIgnoreCase)),
                           p => Assert.False(BodyRetarget.IsGarmentClothMaterial(p.Material), p.Material));
            }
        }
        Assert.True(reached, "the defect is not reached: no garment's old count was above its new one");
    }

    [LocalDataFact(Rue, Bibo, Neolithe, Auricula, BulgeSpikeLocalTests.MistletoeLegs, BulgeLocalTests.BiboTypeAM, GenA,
                   CrossSexNudeLegsLocalTests.StormblessedLegs, CrossSexNudeLegsLocalTests.LavaBod, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-cloth-fold-count-3")]
    public void Written_models_hold_no_non_finite_position()
    {
        foreach (var (name, garment, plan) in Garments())
            foreach (var (what, model) in new[] { ("saved", plan.Model), ("inflated", MeshVolumeService.Inflate(garment, plan.Edit).Model) })
            {
                var m = ModelPartReader.Read(model)!;
                foreach (var part in m.Parts.Where(p => p.Island < 0))
                {
                    int bad = part.Triangles.Distinct().Count(v => !float.IsFinite(m.Positions[v * 3]) || !float.IsFinite(m.Positions[v * 3 + 1])
                                                                   || !float.IsFinite(m.Positions[v * 3 + 2]));
                    if (bad == 0) continue;
                    output.WriteLine($"{name} {what}: {part.Label} ({part.Material}) {bad} non-finite vertices");
                    Assert.False(what == "saved", $"{name}: the saved model holds {bad} non-finite vertices in {part.Label}");
                    Assert.False(BodyRetarget.IsGarmentClothMaterial(part.Material), $"{name}: cloth {part.Label} inflated to a non-finite place");
                }
            }
    }

    [LocalDataFact(Rue, Bibo, Neolithe, Auricula, BulgeSpikeLocalTests.MistletoeLegs, BulgeLocalTests.BiboTypeAM, GenA,
                   CrossSexNudeLegsLocalTests.StormblessedLegs, CrossSexNudeLegsLocalTests.LavaBod, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-cloth-fold-count-6")]
    public void Measuring_folds_changes_nothing_written()
    {
        foreach (var (name, garment, plan) in Garments())
        {
            var model = (byte[])plan.Model.Clone();
            var materials = plan.Materials?.Select(m => (byte[])m.Bytes.Clone()).ToList();
            var input = (byte[])garment.Clone();
            CrossSexRefit.ClothFolded(garment, plan, _ => { }, _ => { }, _ => { });
            Assert.Equal(model, plan.Model);
            Assert.Equal(input, garment);
            if (materials != null)
                Assert.Equal(materials, plan.Materials!.Select(m => m.Bytes).ToList());
            output.WriteLine($"{name}: unchanged");
        }
    }
}
