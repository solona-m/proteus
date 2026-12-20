using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Proteus.Services;

namespace Proteus.Tests;

/// <summary>
/// What a refit of a garment onto one or more bodies came to, measured on its final positions — read straight from
/// what the solve reports (<see cref="BodyRetarget.Planned.Edit"/>), never from the trace, whose arrays are node DELTAS
/// (BodyRetarget's <c>Stage</c> hands out copies of <c>nodeDelta</c>). Region by region: the chest above the waist
/// band, the legs below it, and the band itself, the waist line being where the chest target's body ends.
/// Shared by <see cref="MultiBodyRefitLocalTests"/> and <see cref="KeptOnOwnBodyAcceptanceTests"/>.
/// </summary>
internal static class MultiBodyMeasure
{
    /// <summary>Half the height of the band around the waist line.</summary>
    internal const float WaistBand = 0.06f;

    /// <summary>Fewest samples a region needs to be judged; below it the region is N/A (see <see cref="Region"/>).</summary>
    internal const int SampleFloor = 200;

    /// <summary>How close an authored skin point, laid, must come to the output's skin to count as covered.</summary>
    internal const float CoverReach = 0.003f;

    /// <summary>How deep inside its region's body a cloth point counts as buried.</summary>
    internal const float BuriedDepth = 0.001f;

    internal const int Chest = 0, Band = 1, Legs = 2;
    internal static readonly string[] RegionNames = ["chest", "band", "legs"];

    /// <summary>One region's numbers. A share is NaN when the region has fewer than <see cref="SampleFloor"/> samples.</summary>
    internal sealed record Region(int Folds, int Buried, int ClothPoints, float Coverage, int CoverSamples,
                                  float OnBody, int OnBodySamples);

    /// <summary>A refit, measured.</summary>
    /// <param name="Stretch">The most any cloth edge in the waist band grew or shrank, in metres, on final positions.</param>
    /// <param name="Bones">Bones the output names.</param>
    /// <param name="ClothBust">Share of the chest cloth's bust weight on each bust bone family (j_mune, iv_c_mune,
    /// iv_nitoukin), and the share on bones the chest target lacks.</param>
    internal sealed record Outcome(string What, Region[] Regions, float Stretch, int Unplaced, int Kept, int Posed,
                                   int Removed, int Added, int ExtrasDropped, int Bones, bool Reparses,
                                   Bust ClothBust, Bust SkinBust, IReadOnlyList<string> SkinMaterials,
                                   IReadOnlyList<string> StrayBones)
    {
        /// <summary>Every bone the output's table names.</summary>
        public IReadOnlySet<string> Named { get; init; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The bones carrying any vertex weight anywhere in the output: chest, band or legs.</summary>
        public IReadOnlySet<string> Weighted { get; init; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The bone tables of the bodies this refit went onto (its chest and legs targets).</summary>
        public IReadOnlySet<string> TargetBones { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    }

    /// <summary>How a model's bust weight is split, over the chest region's vertices of one kind (cloth or skin).</summary>
    internal readonly record struct Bust(float Total, float Mune, float IvMune, float Nitoukin, float Absent)
    {
        public float IvShare => Total > 0 ? IvMune / Total : float.NaN;
        public float MuneShare => Total > 0 ? Mune / Total : float.NaN;
        public float AbsentShare => Total > 0 ? Absent / Total : float.NaN;
        public override string ToString()
            => Total <= 0 ? "no bust weight" : $"j_mune {MuneShare:P1}, iv_c_mune {IvShare:P1}, iv_nitoukin {Nitoukin / Total:P1}, absent {AbsentShare:P1}";
    }

    /// <summary>The bodies a refit is measured against: each region's target body, and where the waist line is.</summary>
    internal sealed class Targets
    {
        public required float Waist { get; init; }
        public required BodySurface ChestBody { get; init; }
        public required BodySurface LegsBody { get; init; }
        public required IReadOnlySet<string> ChestBones { get; init; }
        public required IReadOnlySet<string> TargetBones { get; init; }

        public static Targets Of(string chestTo, string legsTo)
        {
            var chest = ModelPartReader.Read(File.ReadAllBytes(chestTo))!;
            var legs = ModelPartReader.Read(File.ReadAllBytes(legsTo))!;
            var chestBones = SecondSkinWriter.Parse(File.ReadAllBytes(chestTo)).BoneNames.ToHashSet(StringComparer.Ordinal);
            var all = new HashSet<string>(chestBones, StringComparer.Ordinal);
            all.UnionWith(SecondSkinWriter.Parse(File.ReadAllBytes(legsTo)).BoneNames);
            return new Targets
            {
                Waist = chest.Positions.Where((_, i) => i % 3 == 1).Min(),
                ChestBody = new BodySurface(chest, BodySurface.CellFor(BodyRetarget.MeanEdgeOf(chest))),
                LegsBody = new BodySurface(legs, BodySurface.CellFor(BodyRetarget.MeanEdgeOf(legs))),
                ChestBones = chestBones,
                TargetBones = all,
            };
        }

        public int RegionOf(float y) => y > Waist + WaistBand ? Chest : y < Waist - WaistBand ? Legs : Band;
    }

    /// <summary>Each vertex's final position: as authored, moved by the solve's own edit.</summary>
    internal static Vector3[] Final(ModelParts garment, RetargetEdit? edit)
    {
        int vc = garment.Positions.Length / 3;
        var at = new Vector3[vc];
        for (int v = 0; v < vc; v++)
        {
            var d = edit?.DeltaAt(v) ?? default;
            at[v] = new Vector3(garment.Positions[v * 3] + d.X, garment.Positions[v * 3 + 1] + d.Y,
                                garment.Positions[v * 3 + 2] + d.Z);
        }
        return at;
    }

    private static Vector3 Authored(ModelParts m, int v) => new(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);

    private static IEnumerable<ModelPart> Cloth(ModelParts g)
        => g.Parts.Where(q => q.Island < 0 && !SecondSkinWriter.IsBodySkinMaterial(q.Material)
                              && !BodyRetarget.IsBodyExtraMaterial(q.Material));

    private static IEnumerable<ModelPart> Skin(ModelParts g)
        => g.Parts.Where(q => q.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(q.Material));

    /// <summary>
    /// A refit measured: <paramref name="plan"/> null measures the garment as authored, as a refit that changed nothing
    /// (the automatic refit's "already fits").
    /// </summary>
    internal static Outcome Measure(string what, ModelParts garment, byte[] garmentBytes, BodyRetarget.Planned? plan,
                                    Targets t)
    {
        var final = Final(garment, plan?.Edit);
        byte[] model = plan?.Model ?? garmentBytes;
        var output = ModelPartReader.Read(model);
        bool reparses = output != null;
        try { _ = SecondSkinWriter.Parse(model); }
        catch { reparses = false; }

        var folds = new int[3];
        var buried = new int[3];
        var clothPoints = new int[3];
        // Folds: a cloth triangle facing the other way from how its author drew it.
        foreach (var part in Cloth(garment))
            for (int i = 0; i + 2 < part.Triangles.Length; i += 3)
            {
                int a = part.Triangles[i], b = part.Triangles[i + 1], c = part.Triangles[i + 2];
                var n0 = Vector3.Cross(Authored(garment, b) - Authored(garment, a), Authored(garment, c) - Authored(garment, a));
                var n1 = Vector3.Cross(final[b] - final[a], final[c] - final[a]);
                if (n0.LengthSquared() < 1e-14f || n1.LengthSquared() < 1e-14f) continue;
                if (Vector3.Dot(n0, n1) < 0f) folds[t.RegionOf((final[a].Y + final[b].Y + final[c].Y) / 3f)]++;
            }
        // Buried: a cloth point standing more than a millimetre inside its region's body.
        foreach (int v in Cloth(garment).SelectMany(p => p.Triangles).Distinct())
        {
            var p = final[v];
            int r = t.RegionOf(p.Y);
            clothPoints[r]++;
            if (Inside(r == Legs ? t.LegsBody : t.ChestBody, p) || (r == Band && Inside(t.LegsBody, p))) buried[r]++;
        }

        // Coverage: the garment's own skin, laid, still has the output's skin there.
        var cover = new int[3];
        var coverOf = new int[3];
        BodySurface? outSkin = output != null ? new BodySurface(output, BodySurface.CellFor(BodyRetarget.MeanEdgeOf(output))) : null;
        foreach (var part in Skin(garment))
            for (int i = 0; i + 2 < part.Triangles.Length; i += 3)
            {
                var c = (final[part.Triangles[i]] + final[part.Triangles[i + 1]] + final[part.Triangles[i + 2]]) / 3f;
                int r = t.RegionOf(c.Y);
                coverOf[r]++;
                if (outSkin != null && !outSkin.IsEmpty && outSkin.Nearest(c, CoverReach, out _)) cover[r]++;
            }
        // On-body: the output's skin lies on its region's target body.
        var on = new int[3];
        var onOf = new int[3];
        if (output != null)
            foreach (int v in Skin(output).SelectMany(p => p.Triangles).Distinct())
            {
                var p = Authored(output, v);
                int r = t.RegionOf(p.Y);
                onOf[r]++;
                bool hit = r == Chest ? t.ChestBody.Nearest(p, BodyRetarget.SwapOnBody, out _)
                         : r == Legs ? t.LegsBody.Nearest(p, BodyRetarget.SwapOnBody, out _)
                         : t.ChestBody.Nearest(p, BodyRetarget.SwapOnBody, out _) || t.LegsBody.Nearest(p, BodyRetarget.SwapOnBody, out _);
                if (hit) on[r]++;
            }

        var regions = new Region[3];
        for (int r = 0; r < 3; r++)
            regions[r] = new Region(folds[r], buried[r], clothPoints[r],
                                    coverOf[r] >= SampleFloor ? (float)cover[r] / coverOf[r] : float.NaN, coverOf[r],
                                    onOf[r] >= SampleFloor ? (float)on[r] / onOf[r] : float.NaN, onOf[r]);

        var swap = plan?.Report.Swap ?? default;
        int ownSkin = Skin(garment).Sum(p => p.Triangles.Length / 3);
        IReadOnlyList<string> bones = reparses ? SecondSkinWriter.Parse(model).BoneNames.ToList() : [];
        var (cloth, skin, weighted) = BustOf(model, t);
        return new Outcome(what, regions, WaistStretch(garment, final, t.Waist), swap.Unplaced, swap.Kept, swap.Posed,
                           plan == null ? ownSkin : swap.Removed, plan == null ? ownSkin : swap.Added, swap.ExtrasDropped,
                           bones.Count, reparses, cloth, skin,
                           output == null ? [] : Skin(output).Select(p => p.Material).Distinct().ToList(),
                           bones.Where(b => !t.TargetBones.Contains(b) && IsBodyBone(b)).ToList())
        {
            Named = bones.ToHashSet(StringComparer.Ordinal),
            Weighted = weighted,
            TargetBones = t.TargetBones,
        };
    }

    /// <summary>A bone of a body's own families (j_mune, iv_*): never a garment's own, whatever tables it is missing from.</summary>
    internal static bool IsBodyBone(string bone)
        => bone.StartsWith("j_mune", StringComparison.Ordinal) || bone.StartsWith("iv_", StringComparison.Ordinal);

    private static bool Inside(BodySurface body, Vector3 p)
        => body.Nearest(p, 0.05f, out var hit) && hit.Distance > BuriedDepth
           && Vector3.Dot(p - hit.Point, hit.Normal) < -BuriedDepth;

    /// <summary>The most any cloth edge in the waist band grew or shrank, on final positions.</summary>
    internal static float WaistStretch(ModelParts garment, Vector3[] final, float waist)
    {
        float stretch = 0f;
        foreach (var part in Cloth(garment))
            for (int t = 0; t + 2 < part.Triangles.Length; t += 3)
                for (int e = 0; e < 3; e++)
                {
                    int a = part.Triangles[t + e], b = part.Triangles[t + (e + 1) % 3];
                    var pa = Authored(garment, a);
                    var pb = Authored(garment, b);
                    if (MathF.Abs(pa.Y - waist) > WaistBand || MathF.Abs(pb.Y - waist) > WaistBand) continue;
                    stretch = MathF.Max(stretch, MathF.Abs(Vector3.Distance(final[a], final[b]) - Vector3.Distance(pa, pb)));
                }
        return stretch;
    }

    /// <summary>The chest region's bust weight on cloth and on skin, by bone family; and every bone weighted anywhere.</summary>
    private static (Bust Cloth, Bust Skin, HashSet<string> Weighted) BustOf(byte[] model, Targets t)
    {
        var weighted = new HashSet<string>(StringComparer.Ordinal);
        var mesh = ModelSkinReader.Read(model, null, null);
        if (mesh == null) return (default, default, weighted);
        for (int i = 0; i < mesh.BoneWeights.Length; i++)
            if (mesh.BoneWeights[i] > 0f) weighted.Add(mesh.BoneNames[mesh.BoneIndices[i]]);
        var isSkinVert = new sbyte[mesh.VertexCount];   // 0 unseen, 1 cloth, 2 skin
        for (int tri = 0; tri < mesh.TriangleMaterials.Length; tri++)
        {
            string mat = mesh.MaterialNames[mesh.TriangleMaterials[tri]];
            sbyte kind = SecondSkinWriter.IsBodySkinMaterial(mat) ? (sbyte)2
                       : BodyRetarget.IsBodyExtraMaterial(mat) ? (sbyte)0 : (sbyte)1;
            if (kind == 0) continue;
            for (int k = 0; k < 3; k++)
            {
                int v = mesh.Triangles[tri * 3 + k];
                if (isSkinVert[v] == 0) isSkinVert[v] = kind;
            }
        }
        var sums = new float[3, 5];
        for (int v = 0; v < mesh.VertexCount; v++)
        {
            int kind = isSkinVert[v];
            if (kind == 0 || t.RegionOf(mesh.Positions[v].Y) != Chest) continue;
            for (int k = 0; k < XivLiveMesh.SkinnedMesh.MaxInfluences; k++)
            {
                float w = mesh.BoneWeights[v * XivLiveMesh.SkinnedMesh.MaxInfluences + k];
                if (w <= 0f) continue;
                string bone = mesh.BoneNames[mesh.BoneIndices[v * XivLiveMesh.SkinnedMesh.MaxInfluences + k]];
                int family = bone.StartsWith("j_mune", StringComparison.Ordinal) ? 1
                           : bone.StartsWith("iv_c_mune", StringComparison.Ordinal) ? 2
                           : bone.StartsWith("iv_nitoukin", StringComparison.Ordinal) ? 3 : 0;
                if (family == 0) continue;
                sums[kind, 0] += w;
                sums[kind, family] += w;
                if (!t.ChestBones.Contains(bone)) sums[kind, 4] += w;
            }
        }
        Bust Of(int k) => new(sums[k, 0], sums[k, 1], sums[k, 2], sums[k, 3], sums[k, 4]);
        return (Of(1), Of(2), weighted);
    }

    internal static string Describe(Outcome o)
        => $"{o.What}: unplaced {o.Unplaced}, kept {o.Kept}, posed {o.Posed}, removed {o.Removed}, added {o.Added}, "
         + $"extras dropped {o.ExtrasDropped}, stretch {o.Stretch * 1000f:F2} mm, bones {o.Bones}, reparses {o.Reparses}; "
         + string.Join("; ", o.Regions.Select((r, i) => $"{RegionNames[i]}: folds {r.Folds}, buried {r.Buried}/{r.ClothPoints}, "
                                                       + $"cover {r.Coverage:F3} ({r.CoverSamples}), on-body {r.OnBody:F3} ({r.OnBodySamples})"))
         + $"; cloth bust [{o.ClothBust}]; skin bust [{o.SkinBust}]; skin {string.Join(", ", o.SkinMaterials)}"
         + (o.StrayBones.Count > 0 ? $"; stray bones {string.Join(", ", o.StrayBones)}" : "");

    /// <summary>
    /// The acceptance thresholds (plan keep-own-body, Step 2) of a kept-on-own refit <paramref name="c"/> against its
    /// chest-body baseline <paramref name="b1"/> and its legs-body baseline <paramref name="b2"/>: every failure, worded.
    /// </summary>
    internal static List<string> Judge(Outcome c, Outcome b1, Outcome b2)
    {
        var fail = new List<string>();
        void Must(bool ok, string why) { if (!ok) fail.Add($"{c.What}: {why}"); }
        Must(c.Unplaced == 0, $"{c.Unplaced} weights unplaced");
        Must(c.Kept == 0, $"{c.Kept} skin meshes kept");
        Must(c.Posed == 0, $"{c.Posed} skin meshes posed");
        Must(c.Reparses, "the output does not read back");
        Must(c.Bones <= 64, $"{c.Bones} bones");
        Must(c.Removed == b1.Removed, $"removed {c.Removed} skin triangles against {b1.Removed}");
        var (cc, cb, cl) = (c.Regions[Chest], c.Regions[Band], c.Regions[Legs]);
        Must(cc.Folds <= b1.Regions[Chest].Folds, $"chest folds {cc.Folds} > {b1.Regions[Chest].Folds}");
        Must(cl.Folds <= b2.Regions[Legs].Folds, $"legs folds {cl.Folds} > {b2.Regions[Legs].Folds}");
        Must(cb.Folds <= Math.Max(b1.Regions[Band].Folds, b2.Regions[Band].Folds), $"band folds {cb.Folds}");
        Must(cc.Buried <= b1.Regions[Chest].Buried * 1.1f + 5, $"chest buried {cc.Buried} > {b1.Regions[Chest].Buried}");
        Must(cl.Buried <= b2.Regions[Legs].Buried * 1.1f + 5, $"legs buried {cl.Buried} > {b2.Regions[Legs].Buried}");
        Must(cb.Buried <= Math.Max(b1.Regions[Band].Buried, b2.Regions[Band].Buried) * 1.1f + 5, $"band buried {cb.Buried}");
        Share("cover", cc.Coverage, cc.CoverSamples, b1.Regions[Chest].Coverage, "chest");
        Share("cover", cl.Coverage, cl.CoverSamples, b2.Regions[Legs].Coverage, "legs");
        Share("cover", cb.Coverage, cb.CoverSamples, Min(b1.Regions[Band].Coverage, b2.Regions[Band].Coverage), "band");
        Share("on-body", cc.OnBody, cc.OnBodySamples, b1.Regions[Chest].OnBody, "chest");
        Share("on-body", cl.OnBody, cl.OnBodySamples, b2.Regions[Legs].OnBody, "legs");
        Share("on-body", cb.OnBody, cb.OnBodySamples, Min(b1.Regions[Band].OnBody, b2.Regions[Band].OnBody), "band");
        float maxB = MathF.Max(b1.Stretch, b2.Stretch);
        Must(c.Stretch <= MathF.Max(maxB * 1.5f, maxB + 0.002f), $"stretch {c.Stretch * 1000f:F2} mm against {maxB * 1000f:F2}");
        return fail;

        // N/A only where the baseline has nothing there either; otherwise a region with too few samples fails.
        void Share(string kind, float got, int samples, float want, string region)
        {
            if (float.IsNaN(want)) return;
            if (float.IsNaN(got)) { fail.Add($"{c.What}: {region} {kind} has {samples} samples, baseline {want:F3}"); return; }
            Must(got >= want - 0.01f, $"{region} {kind} {got:F3} < {want:F3}");
        }
    }

    /// <summary>
    /// The garment's own bones (plan D16a): in its authored table, in none of <paramref name="bodyTables"/> (every body
    /// table the refit could have drawn from), and of no body-bone family — so <c>j_mune_*</c> is never one.
    /// </summary>
    internal static IReadOnlySet<string> OwnBones(IReadOnlySet<string> authored, IEnumerable<IReadOnlySet<string>> bodyTables)
    {
        var tables = bodyTables.ToList();
        return authored.Where(b => !IsBodyBone(b) && !tables.Any(t => t.Contains(b))).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Bones weighted anywhere in <paramref name="o"/> that neither of its targets has and the garment does not own.</summary>
    internal static IReadOnlyList<string> StrayWeighted(Outcome o, IReadOnlySet<string> ownBones)
        => o.Weighted.Where(b => !o.TargetBones.Contains(b) && !ownBones.Contains(b)).OrderBy(b => b, StringComparer.Ordinal).ToList();

    /// <summary>Bones <paramref name="o"/>'s table names that neither of its own targets has.</summary>
    internal static IReadOnlySet<string> NamedOutside(Outcome o)
        => o.Named.Where(b => !o.TargetBones.Contains(b)).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// AC-8 (plan keep-own-body) for a refit onto a chest with the iv_c_mune bust: the chest cloth and the swapped skin each
    /// carry ≥ 95% of their bust weight on <c>iv_c_mune_*</c>; no bone outside both targets is weighted unless the garment
    /// owns it (D16a); and every bone it names outside its targets is one a baseline names outside its own (D16b).
    /// </summary>
    internal static List<string> JudgeRig(Outcome c, Outcome b1, Outcome b2, IReadOnlySet<string> ownBones)
    {
        var fail = new List<string>();
        if (!(c.ClothBust.IvShare >= 0.95f)) fail.Add($"{c.What}: chest cloth bust [{c.ClothBust}] is not on iv_c_mune");
        if (!(c.SkinBust.IvShare >= 0.95f)) fail.Add($"{c.What}: skin bust [{c.SkinBust}] is not on iv_c_mune");
        var stray = StrayWeighted(c, ownBones);
        if (stray.Count > 0) fail.Add($"{c.What}: weighted outside both bodies: {string.Join(", ", stray)}");
        var allowed = new HashSet<string>(NamedOutside(b1), StringComparer.Ordinal);
        allowed.UnionWith(NamedOutside(b2));
        var extra = NamedOutside(c).Where(b => !allowed.Contains(b)).OrderBy(b => b, StringComparer.Ordinal).ToList();
        if (extra.Count > 0) fail.Add($"{c.What}: names outside its bodies, unlike either baseline: {string.Join(", ", extra)}");
        return fail;
    }

    private static float Min(float a, float b) => float.IsNaN(a) ? b : float.IsNaN(b) ? a : MathF.Min(a, b);
}
