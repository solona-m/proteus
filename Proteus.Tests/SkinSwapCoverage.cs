using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;

namespace Proteus.Tests;

/// <summary>
/// The "no hole" checks of plan skin-swap-feet-only, shared by the synthetic and the real-data tests: a garment skin mesh
/// the refit dropped for the new body's skin must have that skin drawn wherever it stood over the body.
/// </summary>
internal static class SkinSwapCoverage
{
    /// <summary>Where vertex <paramref name="v"/> of the garment ended up in the plan.</summary>
    internal static Vector3 Final(ModelParts garment, BodyRetarget.Planned plan, int v)
    {
        var d = plan.Edit.DeltaAt(v);
        return new Vector3(garment.Positions[3 * v] + d.X, garment.Positions[3 * v + 1] + d.Y, garment.Positions[3 * v + 2] + d.Z);
    }

    internal static List<int> VerticesOf(ModelParts garment, IReadOnlySet<int> meshes)
        => garment.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material) && meshes.Contains(p.Mesh))
                        .SelectMany(p => p.Triangles).Distinct().ToList();

    private static BodySurface SurfaceOf(ModelParts m) => new(m, BodySurface.CellFor(BodyRetarget.MeanEdgeOf(m)));

    /// <summary>
    /// Every vertex of the dropped meshes whose final position projects onto a swapped target over its body (not past its
    /// open edge — see <see cref="BodyRetarget.OverBodyLanding"/>) has the rebuilt model's skin within
    /// <see cref="BodyRetarget.CutReach"/> of that projection.
    /// </summary>
    /// <param name="judged">How many vertices projected over a target and were judged.</param>
    /// <param name="worst">The furthest a judged projection was from the rebuilt skin (or the reach searched, when none).</param>
    internal static bool AllVerticesCovered(ModelParts garment, BodyRetarget.Planned plan, IEnumerable<ModelParts> targets,
                                            IReadOnlySet<int> dropped, out int judged, out float worst)
    {
        judged = 0;
        worst = 0f;
        var rebuilt = ModelPartReader.Read(plan.Model)!;
        var skin = SurfaceOf(rebuilt);
        var bodies = targets.Select(t => (Surface: SurfaceOf(t), Edges: BodyRetarget.SkinEdges.Of(t))).ToList();
        bool all = true;
        foreach (int v in VerticesOf(garment, dropped))
        {
            var at = Final(garment, plan, v);
            foreach (var (surface, edges) in bodies)
            {
                if (!surface.Nearest(at, BodyRetarget.OverBodyCheckReach, out var hit) || !BodyRetarget.OverBodyLanding(edges, hit))
                    continue;
                judged++;
                float d = skin.Nearest(hit.Point, BodyRetarget.CutReach, out var s) ? s.Distance : BodyRetarget.CutReach * 10f;
                worst = MathF.Max(worst, d);
                if (d > BodyRetarget.CutReach) all = false;
                break;
            }
        }
        return all;
    }

    /// <summary>
    /// No skin triangle of a target is left out inside the dropped meshes' footprint: wherever a target triangle's middle
    /// lies under the dropped skin as laid (within 1 mm, over it rather than past its edge), the rebuilt model draws skin
    /// there.
    /// </summary>
    /// <param name="inside">How many target triangles lay inside the footprint.</param>
    /// <param name="cut">How many of those the rebuilt model does not draw.</param>
    internal static bool FootprintUncut(ModelParts garment, BodyRetarget.Planned plan, IEnumerable<ModelParts> targets,
                                        IReadOnlySet<int> dropped, out int inside, out int cut)
    {
        inside = 0;
        cut = 0;
        int vc = garment.Positions.Length / 3;
        var moved = new float[garment.Positions.Length];
        for (int v = 0; v < vc; v++)
        {
            var at = Final(garment, plan, v);
            moved[3 * v] = at.X;
            moved[3 * v + 1] = at.Y;
            moved[3 * v + 2] = at.Z;
        }
        var laid = new ModelParts
        {
            Positions = moved,
            Normals = garment.Normals,
            MeshSpans = garment.MeshSpans,
            Parts = garment.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material)
                                             && dropped.Contains(p.Mesh)).ToList(),
            AttributeNames = garment.AttributeNames,
            Min = garment.Min,
            Max = garment.Max,
            ShatteredSubmeshes = garment.ShatteredSubmeshes,
        };
        var footprint = SurfaceOf(laid);
        var footEdges = BodyRetarget.SkinEdges.Of(laid);
        var skin = SurfaceOf(ModelPartReader.Read(plan.Model)!);
        foreach (var target in targets)
            foreach (var part in target.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material)))
                for (int t = 0; t + 2 < part.Triangles.Length; t += 3)
                {
                    Vector3 P(int i) => new(target.Positions[3 * i], target.Positions[3 * i + 1], target.Positions[3 * i + 2]);
                    var c = (P(part.Triangles[t]) + P(part.Triangles[t + 1]) + P(part.Triangles[t + 2])) / 3f;
                    if (!footprint.Nearest(c, 0.001f, out var hit) || !BodyRetarget.OverBodyLanding(footEdges, hit)) continue;
                    inside++;
                    if (!skin.Nearest(c, 0.001f, out _)) cut++;
                }
        return cut == 0;
    }
}
