using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// "Starlight Tunic TF3 L", a gen3 top whose own skin mesh carries a sculpted bust, refitted onto Neolithe with the new
/// body's skin (plan skin-swap-feet-only). The bust stood up to 24 mm proud of Neolithe XS's chest, so under the old
/// whole-mesh rule (95% within 10 mm) the mesh was kept as "posed", then its uvs were converted gen3 → bibo vertex by
/// vertex, and the triangles straddling bibo's seams drew lines across the shoulders. Only feet keep that rule now: the
/// mesh is mostly on the body, so it is laid whole and swapped.
/// </summary>
[Trait("Speed", "Slow")]
public class StarlightTunicSkinSwapLocalTests(ITestOutputHelper output)
{
    internal const string Tunic = LocalData.StarlightTunicMod + "/Base/SFW/chara/equipment/e0231/model/c0201e0231_top.mdl";
    internal const string FreyjaLarge = LocalData.CryAbBodyMod
        + "/emperor's new robe/freyjaaf - large/chara/equipment/e0279/model/c0201e0279_top.mdl";
    internal const string AbLSoft = LocalData.CryAbBodyMod
        + "/emperor's new robe/l - soft/chara/equipment/e0279/model/c0201e0279_top.mdl";
    internal const string NeolitheXs = LocalData.NeolitheMod + "/DEFAULT CHEST - The Emperor's New Robe/NSFW XS.mdl";
    internal const string NeolitheL = LocalData.NeolitheMod + "/DEFAULT CHEST - The Emperor's New Robe/NSFW L.mdl";

    /// <summary>The body the user refitted onto: DEFAULT ALMOND · NSFW Almond XS.</summary>
    internal const string NeolitheAlmondXs = LocalData.NeolitheMod + "/extra chest - smallclothes/nsfw almond xs.mdl";

    public static TheoryData<string, string> Runs() => new()
    {
        { FreyjaLarge, NeolitheAlmondXs },
        { FreyjaLarge, NeolitheXs },
        { AbLSoft, NeolitheXs },
        { FreyjaLarge, NeolitheL },
        { AbLSoft, NeolitheL },
    };

    /// <summary>
    /// The body the Studio detects the tunic as made on ("Likely", 3.14 mm). From AB L Soft — a body it was not made on,
    /// which today's refit already folds 163 triangles from onto XS — laying the proud bust whole folds 22 more (185,
    /// measured 2026-12-01): the cloth over it follows the smaller skin in. Logged there, not gated; a known issue.
    /// </summary>
    private static bool MadeOn(string source) => source == FreyjaLarge;

    private BodyRetarget.Planned PlanOnto(ModelParts garment, byte[] bytes, BodyRetarget.SlotPair pair, List<string> log)
        => BodyRetarget.Plan(garment, bytes, [pair], "_top", replaceSkin: true, acrossBodies: true, clearBody: true,
                             log: log.Add, warn: log.Add);

    [LocalDataTheory(Tunic, FreyjaLarge, AbLSoft, NeolitheXs, NeolitheL, NeolitheAlmondXs, LocalData.UvMaps)]
    [MemberData(nameof(Runs))]
    public void Starlight_tunic_swaps_its_skin(string sourceNeed, string targetNeed)
    {
        // [AC-skin-swap-feet-only-2]
        var bytes = File.ReadAllBytes(LocalData.Path(Tunic));
        var garment = ModelPartReader.Read(bytes)!;
        var maps = new UVRemapService(Substitute.For<IPluginLog>(), LocalData.Path(LocalData.UvMaps));
        Assert.Null(BodyRetarget.BuildPair("_top", LocalData.Path(sourceNeed), LocalData.Path(targetNeed), "_top", false,
                                           null, null, maps, out var pair));
        var skinMeshes = garment.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material))
                                      .Select(p => p.Mesh).ToHashSet();
        int authored = garment.Parts.Where(p => p.Island < 0 && skinMeshes.Contains(p.Mesh)).Sum(p => p.TriangleCount);

        var log = new List<string>();
        var plan = PlanOnto(garment, bytes, pair, log);
        var oldLog = new List<string>();
        var old = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoLooseSkinSwap: true), () => PlanOnto(garment, bytes, pair, oldLog));
        foreach (var line in log.Where(l => l.StartsWith("skin swap", StringComparison.Ordinal))) output.WriteLine(line);
        output.WriteLine($"new: {plan.Report.Swap}; folded {plan.Report.Folded}; refused {plan.Report.LooseRefused}, unlanded {plan.Report.WholeUnlanded}");
        output.WriteLine($"old: {old.Report.Swap}; folded {old.Report.Folded}");

        var swap = Assert.NotNull(plan.Report.Swap);
        Assert.Equal(0, plan.Report.LooseRefused);
        Assert.Equal(0, plan.Report.WholeUnlanded);
        Assert.Equal(0, swap.Posed);
        Assert.Equal(0, swap.Kept);
        Assert.Equal(authored, swap.Removed);
        Assert.True(swap.Added > 0);
        // None of the garment's own gen3 skin is left for the uv conversion to stretch over bibo's seams.
        // (Its material's name may stay in the table, drawing nothing: RefitCore.MatchSkinToBody only renames it.)
        var drawnSkin = ModelPartReader.Read(plan.Model)!.Parts
                                       .Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material))
                                       .Select(p => p.Material).Distinct().ToList();
        output.WriteLine($"skin drawn with: {string.Join(", ", drawnSkin)}");
        Assert.DoesNotContain(drawnSkin, m => m.EndsWith("b0001_b.mtrl", StringComparison.Ordinal));

        bool covered = SkinSwapCoverage.AllVerticesCovered(garment, plan, [pair.Target], skinMeshes, out int judged, out float worst);
        bool uncut = SkinSwapCoverage.FootprintUncut(garment, plan, [pair.Target], skinMeshes, out int inside, out int cutInside);
        float rim = RimGap(garment, plan, skinMeshes, out int rimPoints);
        output.WriteLine($"coverage: {judged} judged, worst {worst * 1000f:0.00} mm; footprint {inside} triangles, {cutInside} cut; "
                         + $"rim {rimPoints} points, worst {rim * 1000f:0.00} mm");
        output.WriteLine($"cloth over the skin, new: {ClothGap(garment, plan)}");
        output.WriteLine($"cloth over the skin, today: {ClothGap(garment, old)}");
        Assert.True(covered, $"a dropped vertex over the body has no new skin within 4 mm (worst {worst * 1000f:0.0} mm)");
        Assert.True(uncut, $"{cutInside} of the new body's triangles inside the dropped skin's footprint were cut");
        Assert.True(rim <= 0.003f, $"the cloth once welded to the skin ends {rim * 1000f:0.0} mm off the new skin");
        if (MadeOn(sourceNeed))
            Assert.True(plan.Report.Folded <= old.Report.Folded, $"folded {plan.Report.Folded}, today {old.Report.Folded}");
    }

    /// <summary>How far the cloth points that shared a position with the dropped skin end up from the rebuilt skin.</summary>
    internal static float RimGap(ModelParts garment, BodyRetarget.Planned plan, IReadOnlySet<int> dropped, out int points)
    {
        points = 0;
        var skinVerts = SkinSwapCoverage.VerticesOf(garment, dropped);
        var skinAt = new HashSet<(int, int, int)>(skinVerts.Select(v => Key(garment, v)));
        var isSkin = new HashSet<int>(garment.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material))
                                                   .SelectMany(p => p.Triangles));
        var rebuilt = ModelPartReader.Read(plan.Model)!;
        var skin = new BodySurface(rebuilt, BodySurface.CellFor(BodyRetarget.MeanEdgeOf(rebuilt)));
        float worst = 0f;
        foreach (int v in garment.Parts.Where(p => p.Island < 0).SelectMany(p => p.Triangles).Distinct())
        {
            if (isSkin.Contains(v) || !skinAt.Contains(Key(garment, v))) continue;
            points++;
            var at = SkinSwapCoverage.Final(garment, plan, v);
            worst = MathF.Max(worst, skin.Nearest(at, 0.05f, out var hit) ? hit.Distance : 0.05f);
        }
        return worst;
    }

    /// <summary>How far the cloth stands off the skin the plan draws, over the front of the chest (z &gt; 0.06, above the
    /// waist): the share within 5 / 10 / 20 mm and the 95th percentile and worst, of cloth points with skin under them
    /// within 50 mm.</summary>
    private static string ClothGap(ModelParts garment, BodyRetarget.Planned plan)
    {
        var rebuilt = ModelPartReader.Read(plan.Model)!;
        var skin = new BodySurface(rebuilt, BodySurface.CellFor(BodyRetarget.MeanEdgeOf(rebuilt)));
        var isSkin = new HashSet<int>(garment.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material))
                                                   .SelectMany(p => p.Triangles));
        var gaps = new List<float>();
        foreach (int v in garment.Parts.Where(p => p.Island < 0).SelectMany(p => p.Triangles).Distinct())
        {
            if (isSkin.Contains(v)) continue;
            var at = SkinSwapCoverage.Final(garment, plan, v);
            if (at.Z < 0.06f || at.Y < 1.15f) continue;
            if (skin.Nearest(at, 0.05f, out var hit)) gaps.Add(hit.Distance);
        }
        gaps.Sort();
        if (gaps.Count == 0) return "none";
        string Share(float d) => $"{100.0 * gaps.Count(g => g <= d) / gaps.Count:F0}%";
        return $"{gaps.Count} points; ≤5 mm {Share(0.005f)}, ≤10 mm {Share(0.01f)}, ≤20 mm {Share(0.02f)}; "
             + $"p95 {gaps[(int)(gaps.Count * 0.95)] * 1000f:0.0} mm, worst {gaps[^1] * 1000f:0.0} mm";
    }

    private static (int, int, int) Key(ModelParts m, int v)
        => ((int)MathF.Round(m.Positions[3 * v] * 2000f), (int)MathF.Round(m.Positions[3 * v + 1] * 2000f),
            (int)MathF.Round(m.Positions[3 * v + 2] * 2000f));

    /// <summary>Step 0: the tunic's skin mesh measured on the body it was made on, against the loose rule's gates.</summary>
    [LocalDataTheory(Tunic, FreyjaLarge, AbLSoft, NeolitheXs, NeolitheL, NeolitheAlmondXs)]
    [MemberData(nameof(Runs))]
    [Trait("Suite", "Diagnostic")]
    public void Step0_the_tunic_skin_on_its_made_on_body(string sourceNeed, string targetNeed)
    {
        _ = targetNeed;
        var garment = ModelPartReader.Read(File.ReadAllBytes(LocalData.Path(Tunic)))!;
        var source = ModelPartReader.Read(File.ReadAllBytes(LocalData.Path(sourceNeed)))!;
        var surface = new BodySurface(source, BodySurface.CellFor(BodyRetarget.MeanEdgeOf(source)));
        var edges = BodyRetarget.SkinEdges.Of(source);
        foreach (var mesh in garment.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material))
                                          .GroupBy(p => p.Mesh))
        {
            var verts = mesh.SelectMany(p => p.Triangles).Distinct().ToList();
            int strict = 0, anchor = 0, loose08 = 0, loose095 = 0, over = 0;
            var band = new List<float>();
            foreach (int v in verts)
            {
                var p = new Vector3(garment.Positions[v * 3], garment.Positions[v * 3 + 1], garment.Positions[v * 3 + 2]);
                bool on = BodyRetarget.OnBody(surface, p);
                if (on) { strict++; anchor++; }
                if (on || (surface.Nearest(p, BodyRetarget.SwapOverReach, out var h)
                           && MathF.Abs(Vector3.Dot((p - h.Point) / h.Distance, h.Normal)) >= BodyRetarget.OverBody))
                    loose08++;
                if (BodyRetarget.OnBodyLoose(surface, p)) loose095++;
                else if (BodyRetarget.StandsOverBeyondReach(surface, edges, p)) over++;
                if (!on && surface.Nearest(p, BodyRetarget.SwapOverReach, out var b) && b.Distance > BodyRetarget.LayFull)
                    band.Add(MathF.Abs(Vector3.Dot((p - b.Point) / b.Distance, b.Normal)));
            }
            int n = verts.Count;
            band.Sort();
            string q(float f) => band.Count == 0 ? "-" : band[(int)Math.Min(band.Count - 1, f * band.Count)].ToString("0.000");
            output.WriteLine($"{Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(LocalData.Path(sourceNeed))))))} mesh {mesh.Key}: "
                             + $"{n} verts; strict {100.0 * strict / n:F1}%, anchor {100.0 * anchor / n:F1}%, "
                             + $"30 mm @0.8 {100.0 * loose08 / n:F1}%, 30 mm @0.95 {100.0 * loose095 / n:F1}%, "
                             + $"over beyond 30 mm {over}; band {band.Count} cos p5 {q(0.05f)} p50 {q(0.5f)}");
        }
    }
}
