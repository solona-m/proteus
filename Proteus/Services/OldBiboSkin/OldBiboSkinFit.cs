using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services.OldBiboSkin;

/// <summary>
/// Whether a garment's <c>_b</c> skin is drawn in the Bibo layout (plan old-bibo-skin, decision 2): each skin vertex is
/// matched by POSITION to the nearest skin vertex of a Bibo-layout body, and its uv is compared with that body point's
/// uv (the Bibo reading) and with the same point converted to gen3 (the gen3 reading). The name cannot tell old Bibo
/// from gen3, and the two sheets overlap too much (about 62%) for "is this uv on the sheet" to tell them apart; where the
/// same surface point sits is different on the two sheets almost everywhere.
/// <para/>Pure: bytes and a converter in, a vote out.
/// </summary>
internal static class OldBiboSkinFit
{
    /// <summary>A skin vertex counts as matched to the body within this distance (model units ≈ metres). Chosen, not
    /// measured: 2 cm is well inside the gap between a skin copy (on the body, ≈ 0) and a sleeve or a posed-off foot; the
    /// measured Matched shares (<see cref="MinMatched"/>) show it separates them.</summary>
    internal const float MaxNearM = 0.02f;

    /// <summary>A worn size whose median nearest distance is over this (or whose Matched is under
    /// <see cref="MinMatched"/>) sends the vote to the size fallback. Chosen, not measured: 8 mm, beneath the 2 cm match
    /// distance so that a size that only just matches is tried against the others; the fallback can only lower a vote's
    /// reach, never write on its own.</summary>
    internal const float MaxMedianNearM = 0.008f;

    /// <summary>A matched vertex agrees with a reading when its wrapped uv is within this circular distance. Chosen, not
    /// measured: 0.02 of the sheet (about 20 texels of a 1024 map), far below the distance between the two readings of the
    /// same point almost everywhere on the body.</summary>
    internal const float UvTol = 0.02f;

    /// <summary>Of the skin's area, at least this much must be matched to the body for a vote at all. Measured: old Bibo
    /// garments against Bibo+ 0.61–1.00 (the heeled shoe lowest); a piece the reference body lacks reads near 0.</summary>
    internal const float MinMatched = 0.5f;

    /// <summary>Of the matched area, at least this much must agree with the Bibo reading. Measured 2026-12-16 over every
    /// women's <c>_b</c> model in the owner's mods (129 voted, against Bibo+, Rue+ and Neolithe): old Bibo garments
    /// 0.68–0.98 (the lowest a heeled shoe, "Pleaser Butterfly [bibo+ legacy]"), gen3 ones 0.00–0.37 (the highest a
    /// zori whose foot is posed off the body).</summary>
    internal const float MinBiboShare = 0.6f;

    /// <summary>The Bibo reading must lead the gen3 reading by at least this share of the matched area. Measured: old
    /// Bibo leads 0.64–0.98, gen3 garments at most 0.36 (the same zori; every other gen3 one leads by ≤ 0.04): a margin
    /// of 0.09 above gen3's highest and 0.19 below old Bibo's lowest.</summary>
    internal const float MinLead = 0.45f;

    /// <summary>Fewer skin vertices than this is too little skin to judge. Chosen, not measured: the smallest real skin
    /// pieces seen (a shoe's ankle) have hundreds; 30 only keeps a stray triangle fan from deciding.</summary>
    internal const int MinSkinVertices = 30;

    /// <summary>At most this many sizes per body slot of the body mod are read by the size fallback. Chosen, not measured:
    /// bounds the reads; Neolithe ships up to eight sizes of a slot.</summary>
    internal const int MaxSizesTried = 8;

    /// <summary>LOD0 geometry of the meshes drawn with one set of materials.</summary>
    internal sealed record Geometry(float[] Positions, float[] Uvs, int[] Triangles)
    {
        internal int VertexCount => Positions.Length / 3;
    }

    /// <summary>The vote on one skin material.</summary>
    /// <param name="Matched">Matched skin area / all skin area.</param>
    /// <param name="MedianNearM">Median nearest distance of every skin vertex to the body.</param>
    /// <param name="Bibo">Matched area agreeing with the Bibo reading / matched area.</param>
    /// <param name="Gen3">Matched area agreeing with the gen3 reading / matched area.</param>
    /// <param name="Vertices">Skin vertices judged.</param>
    /// <param name="Size">The body size the vote was cast against, when the caller named one.</param>
    internal readonly record struct Vote(float Matched, float MedianNearM, float Bibo, float Gen3, int Vertices, string? Size);

    internal enum Verdict { Bibo, NotBibo, TooLittleSkin, OffBody, NoBiboBody, MapsMissing }

    /// <summary>The LOD0 meshes of <paramref name="mdl"/> whose material <paramref name="keep"/> accepts, or null when
    /// it cannot be read or has none.</summary>
    internal static Geometry? Read(byte[] mdl, Func<string, bool> keep)
    {
        if (!SecondSkinWriter.TryReadLod0Geometry(mdl, out var pos, out var uv, out var tri, keepMaterial: keep)
            || tri.Length == 0)
            return null;
        return new Geometry(pos, uv, tri);
    }

    /// <summary>A Bibo-layout body model's skin, or null.</summary>
    internal static Geometry? ReadBody(byte[] mdl)
        => Read(mdl, n => SecondSkinWriter.SkinMaterialBodyType(n) == "bibo");

    /// <summary>Several pieces as one reference.</summary>
    internal static Geometry Concat(IReadOnlyList<Geometry> pieces)
    {
        var pos = new List<float>();
        var uv = new List<float>();
        var tri = new List<int>();
        foreach (var p in pieces)
        {
            int baseV = pos.Count / 3;
            pos.AddRange(p.Positions);
            uv.AddRange(p.Uvs);
            foreach (var t in p.Triangles) tri.Add(t + baseV);
        }
        return new Geometry(pos.ToArray(), uv.ToArray(), tri.ToArray());
    }

    /// <summary>Wrapped into tile 0: Bibo+'s legs sit a tile below (−0.67..−0.02) where other bodies sit in 0..1.</summary>
    internal static float Wrap(float x) => x - MathF.Floor(x);

    /// <summary>Distance between two wrapped uvs on the torus, so a seam at 0/1 is not a jump.</summary>
    internal static float Circular(float au, float av, float bu, float bv)
    {
        float du = MathF.Abs(Wrap(au) - Wrap(bu)); du = MathF.Min(du, 1f - du);
        float dv = MathF.Abs(Wrap(av) - Wrap(bv)); dv = MathF.Min(dv, 1f - dv);
        return MathF.Sqrt(du * du + dv * dv);
    }

    /// <summary>A third of each triangle's area to each of its corners, so dense regions don't outvote big ones.</summary>
    internal static float[] AreaWeights(Geometry g)
    {
        var w = new float[g.VertexCount];
        var p = g.Positions;
        for (int t = 0; t + 2 < g.Triangles.Length; t += 3)
        {
            int a = g.Triangles[t], b = g.Triangles[t + 1], c = g.Triangles[t + 2];
            if ((uint)a >= w.Length || (uint)b >= w.Length || (uint)c >= w.Length) continue;
            float ux = p[b * 3] - p[a * 3], uy = p[b * 3 + 1] - p[a * 3 + 1], uz = p[b * 3 + 2] - p[a * 3 + 2];
            float vx = p[c * 3] - p[a * 3], vy = p[c * 3 + 1] - p[a * 3 + 1], vz = p[c * 3 + 2] - p[a * 3 + 2];
            float cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
            float area = 0.5f * MathF.Sqrt(cx * cx + cy * cy + cz * cz);
            if (!float.IsFinite(area)) continue;
            w[a] += area / 3f; w[b] += area / 3f; w[c] += area / 3f;
        }
        return w;
    }

    /// <summary>A uniform grid over a body's vertices, for nearest-vertex queries within <see cref="MaxNearM"/>.</summary>
    internal sealed class Grid
    {
        private readonly Dictionary<(int, int, int), List<int>> cells = new();
        private readonly float[] pos;
        private readonly float cell;

        internal Grid(float[] positions, float cellSize = MaxNearM)
        {
            pos = positions;
            cell = cellSize;
            for (int v = 0; v < positions.Length / 3; v++)
            {
                float x = positions[v * 3], y = positions[v * 3 + 1], z = positions[v * 3 + 2];
                if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) continue;
                var key = Key(x, y, z);
                if (!cells.TryGetValue(key, out var list)) cells[key] = list = [];
                list.Add(v);
            }
        }

        private (int, int, int) Key(float x, float y, float z)
            => ((int)MathF.Floor(x / cell), (int)MathF.Floor(y / cell), (int)MathF.Floor(z / cell));

        /// <summary>The nearest body vertex within one cell's reach and its distance, or (-1, ∞).</summary>
        internal (int Vertex, float Distance) Nearest(float x, float y, float z)
        {
            var (kx, ky, kz) = Key(x, y, z);
            int best = -1; float bestD2 = float.PositiveInfinity;
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dz = -1; dz <= 1; dz++)
            {
                if (!cells.TryGetValue((kx + dx, ky + dy, kz + dz), out var list)) continue;
                foreach (var v in list)
                {
                    float ex = pos[v * 3] - x, ey = pos[v * 3 + 1] - y, ez = pos[v * 3 + 2] - z;
                    float d2 = ex * ex + ey * ey + ez * ez;
                    if (d2 < bestD2) { bestD2 = d2; best = v; }
                }
            }
            return (best, MathF.Sqrt(bestD2));
        }
    }

    /// <summary>
    /// The vote on <paramref name="skin"/> against <paramref name="body"/> (a Bibo-layout body's skin, pieces
    /// concatenated). <paramref name="toGen3"/> converts a wrapped Bibo uv to gen3 (bibo → gen3); a body point with no
    /// gen3 counterpart agrees with nothing on the gen3 side. Null when the skin has no vertex.
    /// </summary>
    internal static Vote? Measure(Geometry skin, Geometry body, UVRemapService.UvConversion toGen3, string? size = null)
        => Measure(skin, body, new Grid(body.Positions), toGen3, size);

    internal static Vote? Measure(Geometry skin, Geometry body, Grid grid, UVRemapService.UvConversion toGen3,
                                  string? size = null)
    {
        int n = skin.VertexCount;
        if (n == 0) return null;
        var weights = AreaWeights(skin);
        double total = 0, matched = 0, bibo = 0, gen3 = 0;
        var near = new float[n];
        var gen3Of = new Dictionary<int, (float U, float V)?>();

        for (int v = 0; v < n; v++)
        {
            float w = weights[v];
            total += w;
            var (b, d) = grid.Nearest(skin.Positions[v * 3], skin.Positions[v * 3 + 1], skin.Positions[v * 3 + 2]);
            near[v] = d;
            if (b < 0 || d > MaxNearM) continue;
            matched += w;

            float gu = skin.Uvs[v * 2], gv = skin.Uvs[v * 2 + 1];
            float bu = Wrap(body.Uvs[b * 2]), bv = Wrap(body.Uvs[b * 2 + 1]);
            if (Circular(gu, gv, bu, bv) <= UvTol) bibo += w;

            // Wrapped BEFORE converting: the lookup clamps to [0,1], so a tile-below uv would read the sheet's edge.
            if (!gen3Of.TryGetValue(b, out var g)) gen3Of[b] = g = toGen3(bu, bv, 0);
            if (g is { } gp && Circular(gu, gv, gp.U, gp.V) <= UvTol) gen3 += w;
        }

        Array.Sort(near);
        float median = near[n / 2];
        if (total <= 0) return new Vote(0, median, 0, 0, n, size);
        float m = (float)(matched / total);
        return new Vote(m, median, matched > 0 ? (float)(bibo / matched) : 0, matched > 0 ? (float)(gen3 / matched) : 0,
                        n, size);
    }

    /// <summary>Whether a vote's body was a close enough shape, or the size fallback should look further.</summary>
    internal static bool ShapeFits(Vote v) => v.Matched >= MinMatched && v.MedianNearM <= MaxMedianNearM;

    /// <summary>
    /// The size whose shape fits the skin best — the highest Matched, then the lowest median nearest distance — never
    /// by the Bibo share, so a gen3 garment does not get several draws at a Bibo vote. Null when there is none.
    /// </summary>
    internal static Vote? PickByShape(IEnumerable<Vote?> votes)
        => votes.Where(v => v != null).Select(v => v!.Value)
                .OrderByDescending(v => MathF.Round(v.Matched, 3)).ThenBy(v => v.MedianNearM)
                .Cast<Vote?>().FirstOrDefault();

    /// <summary>The verdict on a vote (null: no vote could be cast).</summary>
    internal static Verdict Decide(Vote? vote)
    {
        if (vote is not { } v) return Verdict.TooLittleSkin;
        if (v.Vertices < MinSkinVertices) return Verdict.TooLittleSkin;
        if (v.Matched < MinMatched) return Verdict.OffBody;
        return v.Bibo >= MinBiboShare && v.Bibo - v.Gen3 >= MinLead ? Verdict.Bibo : Verdict.NotBibo;
    }
}
