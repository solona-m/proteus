using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Proteus.Services.HairFlow;

/// <summary>
/// What a model says about the direction its hair runs: vertex element usage 5 (TexTools' "Flow", exported as Vertex
/// Color 3), a model-space unit vector hair.shpk lays into the surface and draws the highlight across. Vanilla points it
/// from the tip to the root. Zero is not neutral (it decodes to an arbitrary diagonal), so nothing here ever answers it
/// for a seed.
/// <para/>
/// Arrays are indexed like <see cref="ModelParts.Positions"/>.
/// </summary>
internal sealed class HairFlowData
{
    /// <summary>Shorter than this, a stored vector is no direction (about 2% of vanilla's corners).</summary>
    internal const float NoDirection = 0.25f;

    /// <summary>A piece whose mean seed rises or falls less than this lies flat, so up cannot tell its root from its tip.</summary>
    private const float Flat = 0.2f;

    private const int MaxFillPasses = 16;

    public required IReadOnlyList<MeshSpan> Spans { get; init; }

    /// <summary>The stored direction, unit length; zero where there is none.</summary>
    public required Vector3[] Stored { get; init; }

    public required Vector2[] Uv { get; init; }

    /// <summary>The vertex a shape key's spare stands in for, or -1. A vertex the mesh itself draws is never a spare.</summary>
    public required int[] SpareOf { get; init; }

    /// <summary>Which index-connected piece a vertex belongs to, named by one of its vertices.</summary>
    public required int[] Piece { get; init; }

    /// <summary>The meshes that already have the element.</summary>
    public required IReadOnlySet<int> MeshesWithElement { get; init; }

    private int[] triangles = [];

    public int Count => Stored.Length;

    internal static bool IsFlow(SecondSkinWriter.VElem e) => e.Usage == SecondSkinWriter.UseTangent2 && e.UsageIndex == 0;

    /// <summary>A mesh's direction element, when it has one in a stream that exists.</summary>
    internal static SecondSkinWriter.VElem? ElementOf(SecondSkinWriter.Source src, int mesh)
    {
        if (mesh >= src.Decls.Length) return null;
        foreach (var e in src.Decls[mesh])
            if (IsFlow(e) && e.Stream <= 2 && src.S[src.MeshStart + mesh * 36 + 32 + e.Stream] != 0) return e;
        return null;
    }

    public static HairFlowData Read(byte[] mdl, ModelParts parts)
    {
        var src = SecondSkinWriter.Parse(mdl);
        var s = src.S;
        int count = parts.Positions.Length / 3;
        var stored = new Vector3[count];
        var uv = new Vector2[count];
        var with = new HashSet<int>();
        Span<float> tmp = stackalloc float[4];

        foreach (var span in parts.MeshSpans)
        {
            int mo = src.MeshStart + span.Mesh * 36;
            if (ElementOf(src, span.Mesh) is { } flow)
            {
                with.Add(span.Mesh);
                for (int k = 0; k < span.Count; k++)
                {
                    if (!At(src, mo, flow, k, out int at)) break;
                    SecondSkinWriter.ReadTyped(s, at, flow.Type, tmp);
                    var v = new Vector3(tmp[0], tmp[1], tmp[2]);
                    if (flow.Type == 8) v = v * 2f - Vector3.One;
                    else if (flow.Type == 5) v = v / 127.5f - Vector3.One;
                    float l = v.Length();
                    if (float.IsFinite(l) && l >= NoDirection) stored[span.BaseVertex + k] = v / l;
                }
            }

            foreach (var e in src.Decls[span.Mesh])
            {
                if (e.Usage != SecondSkinWriter.UseUV || e.UsageIndex != 0 || e.Stream > 2 || s[mo + 32 + e.Stream] == 0) continue;
                for (int k = 0; k < span.Count; k++)
                {
                    if (!At(src, mo, e, k, out int at)) break;
                    SecondSkinWriter.ReadTyped(s, at, e.Type, tmp);
                    uv[span.BaseVertex + k] = new Vector2(tmp[0], tmp[1]);
                }
                break;
            }
        }

        // Whole submeshes only: an island repeats triangles its submesh already listed.
        var triangles = parts.Parts.Where(p => p.Island < 0).SelectMany(p => p.Triangles).ToArray();
        var drawn = new bool[count];
        var piece = new int[count];
        for (int v = 0; v < count; v++) piece[v] = v;
        int Find(int x)
        {
            while (piece[x] != x) x = piece[x] = piece[piece[x]];
            return x;
        }
        for (int t = 0; t + 2 < triangles.Length; t += 3)
        {
            int a = Find(triangles[t]), b = Find(triangles[t + 1]);
            piece[a] = b;
            piece[b] = Find(triangles[t + 2]);
            drawn[triangles[t]] = drawn[triangles[t + 1]] = drawn[triangles[t + 2]] = true;
        }
        for (int v = 0; v < count; v++) piece[v] = Find(v);

        return new HairFlowData
        {
            Spans = parts.MeshSpans,
            Stored = stored,
            Uv = uv,
            SpareOf = Spares(src, parts.MeshSpans, drawn),
            Piece = piece,
            MeshesWithElement = with,
            triangles = triangles,
        };
    }

    private static bool At(SecondSkinWriter.Source src, int mo, SecondSkinWriter.VElem e, int k, out int at)
    {
        long where = src.Vb + (long)BitConverter.ToUInt32(src.S, mo + 20 + e.Stream * 4) + (long)k * src.S[mo + 32 + e.Stream] + e.Offset;
        at = (int)where;
        return where >= 0 && where + 16 <= src.S.Length;   // 16: the widest element ReadTyped touches
    }

    private static int[] Spares(SecondSkinWriter.Source src, IReadOnlyList<MeshSpan> spans, bool[] drawn)
    {
        var of = new int[drawn.Length];
        Array.Fill(of, -1);
        foreach (var entry in src.Shapes.Values.SelectMany(e => e))
        foreach (var span in spans)
        {
            int mo = src.MeshStart + span.Mesh * 36;
            uint start = BitConverter.ToUInt32(src.S, mo + 16), indices = BitConverter.ToUInt32(src.S, mo + 4);
            if (entry.MeshIndexOffset < start || entry.MeshIndexOffset >= (long)start + indices) continue;
            foreach (var (slot, replace) in entry.Values)
            {
                long at = src.Ib + ((long)entry.MeshIndexOffset + slot) * 2;
                if (at + 2 > src.S.Length || replace >= span.Count) continue;
                int vertex = BitConverter.ToUInt16(src.S, (int)at);
                if (vertex < span.Count && !drawn[span.BaseVertex + replace]) of[span.BaseVertex + replace] = span.BaseVertex + vertex;
            }
            break;
        }
        return of;
    }

    /// <summary>
    /// A direction for every vertex from the UVs alone: along the strip (v), laid into the surface, root end up. A piece
    /// that stores directions keeps the root end those say. Always unit length.
    /// </summary>
    public Vector3[] Seed(IReadOnlyList<Vector3> positions, IReadOnlyList<Vector3> normals)
    {
        int count = Count;
        var along = new Vector3[count];
        var facing = new Vector3[count];
        for (int t = 0; t + 2 < triangles.Length; t += 3)
        {
            int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
            var e1 = positions[b] - positions[a];
            var e2 = positions[c] - positions[a];
            var face = Vector3.Cross(e1, e2);
            float area = face.Length();
            if (!(area > 0f) || !float.IsFinite(area)) continue;
            facing[a] += face; facing[b] += face; facing[c] += face;

            var d1 = Uv[b] - Uv[a];
            var d2 = Uv[c] - Uv[a];
            float det = d1.X * d2.Y - d2.X * d1.Y;
            if (!(MathF.Abs(det) > 1e-10f)) continue;
            var g = (e2 * d1.X - e1 * d2.X) / det;   // dP/dv
            float l = g.Length();
            if (!(l > 1e-9f) || !float.IsFinite(l)) continue;
            g *= -area / l;                          // v runs down the strand, the stored direction up it
            along[a] += g; along[b] += g; along[c] += g;
        }

        var normal = new Vector3[count];
        var seed = new Vector3[count];
        for (int v = 0; v < count; v++)
        {
            normal[v] = Unit(normals[v]) is { } n ? n : Unit(facing[v]) ?? Vector3.Zero;
            seed[v] = InSurface(along[v], normal[v]) ?? Vector3.Zero;
        }
        FillFromNeighbours(seed, normal);
        ChooseSigns(seed);

        for (int v = 0; v < count; v++)
        {
            if (SpareOf[v] >= 0) continue;
            if (seed[v] == Vector3.Zero) seed[v] = InSurface(Vector3.UnitY, normal[v]) ?? InSurface(Vector3.UnitZ, normal[v])!.Value;
        }
        for (int v = 0; v < count; v++)
            if (SpareOf[v] >= 0) seed[v] = seed[SpareOf[v]];
        return seed;
    }

    /// <summary>A vertex the UVs say nothing about runs as the ones it shares triangles with do.</summary>
    private void FillFromNeighbours(Vector3[] seed, Vector3[] normal)
    {
        for (int pass = 0; pass < MaxFillPasses; pass++)
        {
            var sum = new Dictionary<int, Vector3>();
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                var (a, b, c) = (triangles[t], triangles[t + 1], triangles[t + 2]);
                if (seed[a] != Vector3.Zero && seed[b] != Vector3.Zero && seed[c] != Vector3.Zero) continue;
                var all = seed[a] + seed[b] + seed[c];
                foreach (int v in (ReadOnlySpan<int>)[a, b, c])
                    if (seed[v] == Vector3.Zero) sum[v] = sum.GetValueOrDefault(v) + all;
            }
            bool any = false;
            foreach (var (v, s) in sum)
                if (InSurface(s, normal[v]) is { } d) { seed[v] = d; any = true; }
            if (!any) return;
        }
    }

    /// <summary>
    /// Which end of each connected piece is the root. Measured on 643 vanilla meshes without looking at what they store:
    /// up per piece, the mesh's own way for a flat piece, is right on 87.5% of points; -v as authored on 76%.
    /// </summary>
    private void ChooseSigns(Vector3[] seed)
    {
        var pieces = new Dictionary<int, (Vector3 Sum, int Count, double Agrees, bool Stores)>();
        foreach (var span in Spans)
        {
            pieces.Clear();
            float mesh = 0f;
            int end = span.BaseVertex + span.Count;
            for (int v = span.BaseVertex; v < end; v++)
            {
                if (seed[v] == Vector3.Zero) continue;
                mesh += seed[v].Y;
                var p = pieces.GetValueOrDefault(Piece[v]);
                bool stores = Stored[v] != Vector3.Zero;
                pieces[Piece[v]] = (p.Sum + seed[v], p.Count + 1, p.Agrees + Vector3.Dot(Stored[v], seed[v]), p.Stores || stores);
            }
            for (int v = span.BaseVertex; v < end; v++)
            {
                if (seed[v] == Vector3.Zero) continue;
                var p = pieces[Piece[v]];
                float rises = p.Sum.Y / p.Count;
                bool flip = p.Stores ? p.Agrees < 0 : (MathF.Abs(rises) < Flat ? mesh : rises) < 0;
                if (flip) seed[v] = -seed[v];
            }
        }
    }

    /// <summary><paramref name="v"/> laid into the surface facing <paramref name="normal"/>, unit length; null when nothing is
    /// left of it. A zero normal constrains nothing.</summary>
    internal static Vector3? InSurface(Vector3 v, Vector3 normal)
    {
        if (Unit(v) is not { } u) return null;
        var flat = u - normal * Vector3.Dot(u, normal);
        return flat.Length() > 1e-3f ? Unit(flat) : null;
    }

    internal static Vector3? Unit(Vector3 v)
    {
        float l = v.Length();
        return l > 1e-12f && float.IsFinite(l) ? v / l : null;
    }

    /// <summary>A flat xyz array, as <see cref="ModelParts"/> holds, as vectors.</summary>
    internal static Vector3[] Vectors(float[] xyz)
    {
        var o = new Vector3[xyz.Length / 3];
        for (int i = 0; i < o.Length; i++) o[i] = new Vector3(xyz[i * 3], xyz[i * 3 + 1], xyz[i * 3 + 2]);
        return o;
    }
}
