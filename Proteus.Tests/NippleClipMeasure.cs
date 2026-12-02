using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;

namespace Proteus.Tests;

/// <summary>
/// How far a model's own body skin stands in front of its cloth around the nipples — skin showing through the cloth in
/// game. Read on a written model (its cloth and the skin it draws), never on an export, and through the cloth's FACES:
/// the skin pokes between cloth vertices, where a vertex measure (Proteus.Refit --measure) sees nothing.
/// </summary>
internal static class NippleClipMeasure
{
    /// <summary>How far from each nipple tip the skin is read (35 mm).</summary>
    public const float Reach = 0.035f;

    /// <summary>How far along the skin's normal, either way, a cloth face is looked for (40 mm).</summary>
    public const float RayReach = 0.04f;

    /// <summary>A measured model: its cloth parts and how deep the skin is through each, per side (metres, positive = skin
    /// in front of the cloth), and the nipple tips it was read around.</summary>
    public sealed record Result(Vector3 TipLeft, Vector3 TipRight, IReadOnlyDictionary<string, (float Left, float Right)> Deepest,
                                int SkinVerticesRead)
    {
        /// <summary>The deeper of the two sides over the given parts.</summary>
        public float Worst(IEnumerable<string> parts) => parts.Max(p => MathF.Max(Deepest[p].Left, Deepest[p].Right));
    }

    private static Vector3 P(ModelParts m, int i) => new(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]);

    /// <summary>The cloth parts of a model: whole parts, not body skin, not what a body mod draws on it.</summary>
    public static IEnumerable<ModelPart> Cloth(ModelParts m)
        => m.Parts.Where(p => p.Island < 0 && !SecondSkinWriter.IsBodySkinMaterial(p.Material)
                              && !System.Text.RegularExpressions.Regex.IsMatch(p.Material, @"(^|/)mt_c\d{4}b\d{4}_"));

    /// <summary>The nipple tips: the model's body skin's most forward point either side, at chest height.</summary>
    public static (Vector3 Left, Vector3 Right, HashSet<int> Skin) Tips(ModelParts m)
    {
        var skin = m.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material))
                          .SelectMany(p => p.Triangles).ToHashSet();
        Vector3 left = default, right = default;
        foreach (int v in skin)
        {
            var p = P(m, v);
            if (p.Y < 1.12f || p.Y > 1.32f) continue;
            if (p.X > 0 && p.Z > left.Z) left = p;
            if (p.X < 0 && p.Z > right.Z) right = p;
        }
        return (left, right, skin);
    }

    /// <summary>
    /// Per cloth part and side, the deepest any skin vertex within <see cref="Reach"/> of a tip stands in front of that
    /// part's nearest face along the skin's own normal (cast both ways, <see cref="RayReach"/>).
    /// </summary>
    public static Result Measure(ModelParts m)
    {
        var (left, right, skin) = Tips(m);
        if (left == default || right == default) throw new InvalidOperationException("the model draws no chest skin to read");
        var probes = skin.Where(v => Vector3.Distance(P(m, v), left) < Reach || Vector3.Distance(P(m, v), right) < Reach).ToList();
        var deepest = new Dictionary<string, (float Left, float Right)>();
        foreach (var part in Cloth(m))
        {
            float l = 0f, r = 0f;
            foreach (int v in probes)
            {
                var o = P(m, v);
                var n = new Vector3(m.Normals[v * 3], m.Normals[v * 3 + 1], m.Normals[v * 3 + 2]);
                if (n.LengthSquared() < 1e-12f) continue;
                float t = NearestHit(m, part.Triangles, o, Vector3.Normalize(n), -RayReach, RayReach);
                if (float.IsNaN(t) || t >= 0f) continue;
                if (o.X > 0) l = MathF.Max(l, -t);
                else r = MathF.Max(r, -t);
            }
            deepest[part.Label] = (l, r);
        }
        return new Result(left, right, deepest, probes.Count);
    }

    /// <summary>The ray's nearest hit on the triangles, by |t| within [from, to], or NaN.</summary>
    public static float NearestHit(ModelParts m, int[] triangles, Vector3 o, Vector3 d, float from, float to)
        => NearestHit(m, triangles, o, d, from, to, out _, out _, out _);

    public static float NearestHit(ModelParts m, int[] triangles, Vector3 o, Vector3 d, float from, float to,
                                   out int triangle, out float u, out float w)
    {
        float best = float.NaN;
        triangle = -1;
        u = w = 0f;
        for (int k = 0; k + 2 < triangles.Length; k += 3)
        {
            var a = P(m, triangles[k]);
            var e1 = P(m, triangles[k + 1]) - a;
            var e2 = P(m, triangles[k + 2]) - a;
            var h = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, h);
            if (MathF.Abs(det) < 1e-12f) continue;
            float f = 1f / det;
            var s = o - a;
            float bu = f * Vector3.Dot(s, h);
            if (bu < 0f || bu > 1f) continue;
            var q = Vector3.Cross(s, e1);
            float bw = f * Vector3.Dot(d, q);
            if (bw < 0f || bu + bw > 1f) continue;
            float t = f * Vector3.Dot(e2, q);
            if (t < from || t > to) continue;
            if (float.IsNaN(best) || MathF.Abs(t) < MathF.Abs(best)) { best = t; triangle = k; u = bu; w = bw; }
        }
        return best;
    }

    /// <summary>
    /// Cloth triangles the refit turned over: per cloth part the two models share, triangles whose face normal points
    /// against the authored one. The refit moves positions only, so the authored model's indices name the same vertices.
    /// </summary>
    public static int TurnedOver(ModelParts authored, ModelParts refit) => TurnedOverByPart(authored, refit).Values.Sum();

    /// <summary>
    /// Where each authored cloth vertex is in the refit's model: the refit moves positions only, so a cloth part keeps its
    /// label and its triangles, though the meshes around it (the swapped skin) can shift every index. -1 where a part
    /// did not come through unchanged in shape.
    /// </summary>
    public static int[] VertexMap(ModelParts authored, ModelParts refit)
    {
        var map = new int[authored.Positions.Length / 3];
        Array.Fill(map, -1);
        var theirs = Cloth(refit).ToDictionary(p => p.Label);
        foreach (var part in Cloth(authored))
        {
            if (!theirs.TryGetValue(part.Label, out var other) || other.Triangles.Length != part.Triangles.Length) continue;
            for (int k = 0; k < part.Triangles.Length; k++) map[part.Triangles[k]] = other.Triangles[k];
        }
        return map;
    }

    /// <summary><see cref="TurnedOver"/> per cloth part (the parts the refit carried through).</summary>
    /// <param name="reach">When given, only triangles whose refit centre lies within this of either of the refit's tips.</param>
    public static Dictionary<string, int> TurnedOverByPart(ModelParts authored, ModelParts refit, float? reach = null)
    {
        var (tipL, tipR, _) = reach != null ? Tips(refit) : default;
        var byPart = new Dictionary<string, int>();
        var theirs = Cloth(refit).ToDictionary(p => p.Label);
        foreach (var part in Cloth(authored))
        {
            if (!theirs.TryGetValue(part.Label, out var other) || other.Triangles.Length != part.Triangles.Length) continue;
            int turned = 0;
            var t = part.Triangles;
            var u = other.Triangles;
            for (int k = 0; k + 2 < t.Length; k += 3)
            {
                var n0 = Vector3.Cross(P(authored, t[k + 1]) - P(authored, t[k]), P(authored, t[k + 2]) - P(authored, t[k]));
                var n1 = Vector3.Cross(P(refit, u[k + 1]) - P(refit, u[k]), P(refit, u[k + 2]) - P(refit, u[k]));
                if (n0.LengthSquared() < 1e-16f) continue;
                if (reach is { } r)
                {
                    var centre = (P(refit, u[k]) + P(refit, u[k + 1]) + P(refit, u[k + 2])) / 3f;
                    if (Vector3.Distance(centre, tipL) >= r && Vector3.Distance(centre, tipR) >= r) continue;
                }
                if (n1.LengthSquared() < 1e-16f || Vector3.Dot(n0, n1) <= 0f) turned++;
            }
            byPart[part.Label] = turned;
        }
        return byPart;
    }

    /// <summary>A cloth vertex the author covered with a fur card: the card's triangle and where on it.</summary>
    public readonly record struct CardPair(int Vertex, int Triangle, float U, float W);

    /// <summary>
    /// Cloth vertices of <paramref name="clothParts"/> within <see cref="Reach"/> of the nipple tips that the author
    /// covered with a face of <paramref name="cardPart"/>: along the vertex's own normal, 0.2-10 mm in front.
    /// </summary>
    public static List<CardPair> CardPairs(ModelParts authored, IEnumerable<string> clothParts, string cardPart)
    {
        var (left, right, _) = Tips(authored);
        var cards = authored.Parts.Single(p => p.Island < 0 && p.Label == cardPart).Triangles;
        var pairs = new List<CardPair>();
        foreach (var part in Cloth(authored).Where(p => clothParts.Contains(p.Label)))
            foreach (int v in part.Triangles.Distinct())
            {
                var o = P(authored, v);
                if (Vector3.Distance(o, left) >= Reach && Vector3.Distance(o, right) >= Reach) continue;
                var n = new Vector3(authored.Normals[v * 3], authored.Normals[v * 3 + 1], authored.Normals[v * 3 + 2]);
                if (n.LengthSquared() < 1e-12f) continue;
                float t = NearestHit(authored, cards, o, Vector3.Normalize(n), 0.0002f, 0.01f, out int tri, out float u, out float w);
                if (!float.IsNaN(t)) pairs.Add(new CardPair(v, tri, u, w));
            }
        return pairs;
    }

    /// <summary>
    /// How far behind the cloth vertex each pair's card point now lies (metres; positive = the card behind the cloth it
    /// covered), along the cloth's normal as the refit left it — computed from its faces, the refit writing no normals.
    /// </summary>
    public static float[] CardsBehind(ModelParts authored, ModelParts refit, IReadOnlyList<CardPair> pairs, string cardPart)
        => CardsBehindWhere(authored, refit, pairs, cardPart).Behind;

    /// <summary>
    /// <see cref="CardsBehind"/>, with whether each pair's card point is outside the refit's skin (visible fur): in front
    /// of the nearest skin vertex along that vertex's normal. A card point inside the skin is a root, never seen.
    /// </summary>
    public static (float[] Behind, bool[] Visible) CardsBehindWhere(ModelParts authored, ModelParts refit,
                                                                    IReadOnlyList<CardPair> pairs, string cardPart)
    {
        var (_, _, skinSet) = Tips(refit);
        var skin = skinSet.Select(v => (At: P(refit, v), N: new Vector3(refit.Normals[v * 3], refit.Normals[v * 3 + 1], refit.Normals[v * 3 + 2])))
                          .ToArray();
        var visible = new bool[pairs.Count];
        var map = VertexMap(authored, refit);
        var cards = refit.Parts.Single(p => p.Island < 0 && p.Label == cardPart).Triangles;
        var normals = new Vector3[refit.Positions.Length / 3];
        foreach (var part in Cloth(refit))
        {
            var t = part.Triangles;
            for (int k = 0; k + 2 < t.Length; k += 3)
            {
                var n = Vector3.Cross(P(refit, t[k + 1]) - P(refit, t[k]), P(refit, t[k + 2]) - P(refit, t[k]));
                normals[t[k]] += n;
                normals[t[k + 1]] += n;
                normals[t[k + 2]] += n;
            }
        }
        var behind = pairs.Select((pr, i) =>
        {
            var a = P(refit, cards[pr.Triangle]);
            var b = P(refit, cards[pr.Triangle + 1]);
            var c = P(refit, cards[pr.Triangle + 2]);
            var at = a * (1f - pr.U - pr.W) + b * pr.U + c * pr.W;
            if (skin.Length > 0)
            {
                var near = skin.MinBy(s => Vector3.DistanceSquared(s.At, at));
                visible[i] = Vector3.Dot(at - near.At, near.N) > 0f;
            }
            int v = map[pr.Vertex];
            if (v < 0) throw new InvalidOperationException($"cloth vertex {pr.Vertex} did not come through the refit");
            var n = normals[v];
            if (n.LengthSquared() < 1e-16f) return 0f;
            return -Vector3.Dot(at - P(refit, v), Vector3.Normalize(n));
        }).ToArray();
        return (behind, visible);
    }

    /// <summary>
    /// The bodice's standoff compared ray for ray: each forward-facing skin vertex within <paramref name="reach"/> of a tip
    /// whose ray (along its normal) meets <paramref name="part"/> in front in BOTH models — the same skin, so the same
    /// vertex — and how much further off <paramref name="b"/> stands than <paramref name="a"/> there (metres): the median
    /// and 90th percentile. A clip one of them clears is no ray of the other's, so the means of unpaired rays would compare
    /// different points.
    /// </summary>
    public static (float Median, float P90, int Rays) PairedStandoff(ModelParts a, ModelParts b, string part, float reach = 0.09f,
                                                                    float clearInA = 0f)
    {
        var (la, ra, skinA) = Tips(a);
        var (_, _, skinB) = Tips(b);
        if (skinA.Count != skinB.Count || a.Positions.Length != b.Positions.Length) return (float.NaN, float.NaN, 0);
        var clothA = Cloth(a).Single(p => p.Label == part).Triangles;
        var clothB = Cloth(b).Single(p => p.Label == part).Triangles;
        var diffs = new List<float>();
        foreach (int v in skinA)
        {
            if (!skinB.Contains(v)) continue;
            var at = P(a, v);
            if (Vector3.Distance(at, la) >= reach && Vector3.Distance(at, ra) >= reach) continue;
            var na = new Vector3(a.Normals[v * 3], a.Normals[v * 3 + 1], a.Normals[v * 3 + 2]);
            var nb = new Vector3(b.Normals[v * 3], b.Normals[v * 3 + 1], b.Normals[v * 3 + 2]);
            if (na.Z <= 0f || na.LengthSquared() < 1e-12f || nb.LengthSquared() < 1e-12f) continue;
            float ta = NearestHit(a, clothA, at, Vector3.Normalize(na), -RayReach, RayReach);
            float tb = NearestHit(b, clothB, P(b, v), Vector3.Normalize(nb), -RayReach, RayReach);
            if (float.IsNaN(ta) || float.IsNaN(tb) || ta <= clearInA || tb <= 0f) continue;
            diffs.Add(tb - ta);
        }
        if (diffs.Count == 0) return (float.NaN, float.NaN, 0);
        diffs.Sort();
        return (diffs[diffs.Count / 2], diffs[(int)(diffs.Count * 0.9f)], diffs.Count);
    }

    /// <summary>What <see cref="BustScan"/> found: the deepest skin stands in front of the cloth (metres; 0 when clear),
    /// how many skin points stand more than 1 mm and 0.5 mm in front, how many were read, where the worst is from its tip,
    /// and the part it is through.</summary>
    public sealed record BustScanResult(float Worst, int Over1mm, int OverHalfMm, int Probes, string Where, string Part)
    {
        public override string ToString()
            => Worst <= 0f ? $"clear ({Probes} skin points)"
               : $"worst {Worst * 1000:F1} mm ({Part}, {Where}); {OverHalfMm} points > 0.5 mm, {Over1mm} > 1 mm, of {Probes}";
    }

    /// <summary>
    /// The whole bust, not just the nipple disc of <see cref="Measure"/>: every forward-facing skin vertex within
    /// <paramref name="reach"/> of either tip, cast both ways along its normal to the nearest face of
    /// <paramref name="parts"/>. Skin in front of that face by more than 0.5 mm counts.
    /// </summary>
    public static BustScanResult BustScan(ModelParts m, IReadOnlyCollection<string> parts, float reach = 0.09f)
    {
        var (left, right, skin) = Tips(m);
        if (left == default || right == default) return new BustScanResult(0f, 0, 0, 0, "no chest skin", "");
        var cloth = Cloth(m).Where(p => parts.Contains(p.Label)).ToList();
        float worst = 0f;
        int over1 = 0, overHalf = 0, probes = 0;
        string where = "", part = "";
        foreach (int v in skin)
        {
            var at = P(m, v);
            if (Vector3.Distance(at, left) >= reach && Vector3.Distance(at, right) >= reach) continue;
            var n = new Vector3(m.Normals[v * 3], m.Normals[v * 3 + 1], m.Normals[v * 3 + 2]);
            if (n.Z <= 0f || n.LengthSquared() < 1e-12f) continue;
            n = Vector3.Normalize(n);
            probes++;
            float best = float.NaN;
            string bestPart = "";
            foreach (var c in cloth)
            {
                float t = NearestHit(m, c.Triangles, at, n, -RayReach, RayReach);
                if (float.IsNaN(t)) continue;
                if (float.IsNaN(best) || MathF.Abs(t) < MathF.Abs(best)) { best = t; bestPart = c.Label; }
            }
            if (float.IsNaN(best) || best >= -0.0005f) continue;
            overHalf++;
            if (-best > 0.001f) over1++;
            if (-best <= worst) continue;
            worst = -best;
            part = bestPart;
            var tip = at.X > 0 ? left : right;
            var d = at - tip;
            where = $"{(at.X > 0 ? "L" : "R")} dx {d.X * 1000:F0} dy {d.Y * 1000:F0} dz {d.Z * 1000:F0} mm from tip";
        }
        return new BustScanResult(worst, over1, overHalf, probes, where, part);
    }

    /// <summary>The height of the top band <see cref="BodiceStandoff"/> reads (metres).</summary>
    public const float TopBand = 0.02f;

    /// <summary>
    /// How far <paramref name="part"/> stands off the chest within <paramref name="reach"/> of either tip (metres): the
    /// mean over the forward skin's rays that meet it in front (the same rays as <see cref="BustScan"/>), and over its top
    /// band — its vertices near a tip in the topmost <see cref="TopBand"/> of those above the higher tip — the mean and
    /// largest distance to the nearest skin vertex, and how many vertices the band holds. A bound on ballooning: lifting
    /// the whole cloth clear of the skin would pass the scan.
    /// </summary>
    public static (float Mean, float TopBandMean, float TopBandMax, int TopBandCount) BodiceStandoff(ModelParts m, string part, float reach = 0.09f)
    {
        var (left, right, skin) = Tips(m);
        var cloth = Cloth(m).Single(p => p.Label == part);
        double sum = 0;
        int count = 0;
        foreach (int v in skin)
        {
            var at = P(m, v);
            if (Vector3.Distance(at, left) >= reach && Vector3.Distance(at, right) >= reach) continue;
            var n = new Vector3(m.Normals[v * 3], m.Normals[v * 3 + 1], m.Normals[v * 3 + 2]);
            if (n.Z <= 0f || n.LengthSquared() < 1e-12f) continue;
            float t = NearestHit(m, cloth.Triangles, at, Vector3.Normalize(n), -RayReach, RayReach);
            if (float.IsNaN(t) || t <= 0f) continue;
            sum += t;
            count++;
        }
        // The top band: the part's vertices near a tip in the topmost 20 mm of those above the tips (Slay Ride's bodice is a
        // closed thick shell, so it has no open top edge to read).
        float low = MathF.Max(left.Y, right.Y);
        var near = cloth.Triangles.Distinct().Select(v => P(m, v))
            .Where(at => at.Y > low && (Vector3.Distance(at, left) < reach || Vector3.Distance(at, right) < reach)).ToList();
        float top = near.Count == 0 ? low : near.Max(at => at.Y);
        var skinAt = skin.Select(v => P(m, v)).ToArray();
        double edgeSum = 0;
        float edgeMax = 0f;
        int edgeCount = 0;
        foreach (var at in near)
        {
            if (at.Y < top - TopBand) continue;
            float d = skinAt.Min(s => Vector3.Distance(s, at));
            edgeSum += d;
            edgeMax = MathF.Max(edgeMax, d);
            edgeCount++;
        }
        return (count == 0 ? 0f : (float)(sum / count), edgeCount == 0 ? 0f : (float)(edgeSum / edgeCount), edgeMax, edgeCount);
    }
}
