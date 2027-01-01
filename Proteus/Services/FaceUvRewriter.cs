using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services;

using static Proteus.Services.SecondSkinWriter;

internal static partial class FaceUvRewriter
{
    /// <summary>What <see cref="RewriteFaceUv0"/> actually did, for the log line. <paramref name="Unsided"/> is
    /// the one to watch: on a real face it is 0.</summary>
    internal readonly record struct FaceUvStats(int MeshesTouched, int VerticesWritten, int LodsTouched,
                                                int Conflicted, int Straddling, int MorphSided, int Unsided);

    /// <summary>One mesh <see cref="RewriteFaceUv0"/> converted: uv0 as it was authored, the whole sheets each vertex lay off
    /// the tile, and the side of the body it was read on. What <see cref="ModelSkinSeamWriter"/> needs to finish it.</summary>
    internal sealed record ConvertedMesh(int Lod, int Mesh, (float U, float V)[] Source, (float U, float V)[] Shift, sbyte[] Sides);

    /// <summary>
    /// Rewrite a face model's uv0 into the doubled (<see cref="UVRemapService.FaceSplitSpace"/>) layout, in
    /// place, so the character's own face samples an un-mirrored sheet: the +X side into the right half,
    /// the -X side into the left. Returns a modified copy, or null when nothing qualified.
    /// A shell cannot carry a whole face: it has no shape keys, so it cannot blink or talk.
    /// In place and length-neutral: uv0 is overwritten where it sits, in the declared type; uv1 shares the
    /// packed lanes and is never touched. Tangents are left alone: the doubled sheet's left half is a pixel
    /// mirror of its right, so an unchanged frame renders symmetric art bit-for-bit as before.
    /// All-or-nothing: every LOD is rewritten or none is, and anything this cannot vouch for returns null,
    /// and the caller falls back to folding the sheet.
    /// </summary>
    /// <param name="keepMaterial">Which meshes to convert, by material name: the face material only.</param>
    /// <param name="convert">
    /// <c>UvConverter(FaceSpace, FaceSplitSpace, unmirror: true)</c>, taken rather than built so the one
    /// affine the shell path uses is the one applied here.
    /// </param>
    /// <param name="tiled">
    /// Take a mesh laid out wholly inside one OTHER tile of the sheet (u 1..2, say) as the same layout shifted: it is
    /// converted inside that tile and the shift put back, since the texture repeats and the game draws it the same.
    /// Gear authors do that with skin — Beautiful Slayer's lies at u 1.03..1.99. A mesh whose islands sit in more than
    /// one tile (Romper's skin: some at v -1..0, the rest at 0..1) is converted island by island the same way
    /// (<see cref="IslandShifts"/>); an island that itself crosses a tile line is read as authored. Off for faces,
    /// where it has never been seen and a refusal is the safer answer.
    /// </param>
    /// <param name="converted">Takes every mesh converted, when given.</param>
    internal static byte[]? RewriteFaceUv0(byte[] mdl, Func<string, bool> keepMaterial,
                                           UVRemapService.UvConversion convert,
                                           out FaceUvStats stats, Action<string>? log = null, bool tiled = false,
                                           List<ConvertedMesh>? converted = null)
    {
        stats = default;
        if (mdl is not { Length: > 0 }) return null;

        Source src;
        try { src = Parse(mdl); }
        catch { return null; }

        var s = src.S;
        uint U32(int o) => BitConverter.ToUInt32(s, o);
        ushort U16(int o) => BitConverter.ToUInt16(s, o);

        // Each LOD's buffers come from the file header's own per-LOD arrays (vertexOffset[3] at 0x10,
        // indexOffset[3] at 0x1C); Parse reads only [0] as Vb/Ib.
        int VertexBase(int l) => (int)U32(16 + l * 4);
        int IndexBase(int l) => (int)U32(28 + l * 4);
        long VertexBytes(int l) => U32(0x28 + l * 4);

        // Cross-checked against the one value Parse derived independently; if they disagree every write
        // below lands in someone else's bytes.
        if (mdl.Length < 0x44 || VertexBase(0) != src.Vb || IndexBase(0) != src.Ib) return null;

        var matNames = ReadMaterialNames(s, src);
        var outBytes = (byte[])mdl.Clone();
        // A malformed LOD range that repeats LOD0's meshes would otherwise convert the same vertices twice.
        var done = new HashSet<int>();
        int meshes = 0, written = 0, lods = 0, conflicted = 0, straddled = 0, morphSided = 0, unsided = 0;
        Span<float> tmp = stackalloc float[4];

        for (int lod = 0; lod < 3; lod++)
        {
            int ls = src.LodStart + lod * 60;
            if (ls + 60 > s.Length) break;
            ushort mi = U16(ls), mc = U16(ls + 2);
            if (mc == 0) continue;
            int vbBase = VertexBase(lod), ibBase = IndexBase(lod);
            if (vbBase <= 0 || ibBase <= 0) continue;      // a LOD the file does not actually carry
            long vbBytes = VertexBytes(lod);
            bool touchedLod = false;

            int end = Math.Min(mi + mc, src.MeshCount);
            for (int m = mi; m < end; m++)
            {
                if (!done.Add(m)) continue;
                int mo = src.MeshStart + m * 36;
                if (mo + 36 > s.Length) break;
                ushort vc = U16(mo);
                if (vc == 0) continue;
                ushort matIdx = U16(mo + 8);
                if (matIdx >= matNames.Count || !keepMaterial(matNames[matIdx])) continue;

                var decl = m < src.Decls.Length ? src.Decls[m] : [];
                VElem? pe = null, ue = null;
                foreach (var el in decl)
                {
                    if (el.Usage == UsePosition) pe ??= el;
                    else if (el.Usage == UseUV && el.UsageIndex == 0) ue ??= el;
                }
                if (pe is not { } pos || ue is not { } uvE) continue;
                if (pos.Stream > 2 || uvE.Stream > 2) continue;

                uint[] vbo = { U32(mo + 20), U32(mo + 24), U32(mo + 28) };
                byte[] bs = { s[mo + 32], s[mo + 33], s[mo + 34] };
                if (bs[pos.Stream] == 0 || bs[uvE.Stream] == 0) continue;

                // Both spans must fit inside the file and inside this LOD's declared vertex buffer, measured by what
                // ReadTyped will actually read for each declared type. A refusal is all-or-nothing.
                bool Fits(VElem el)
                {
                    long rel = vbo[el.Stream] + (long)(vc - 1) * bs[el.Stream] + el.Offset + TypeWidth(el.Type);
                    return vbBase + rel <= s.Length && (vbBytes <= 0 || rel <= vbBytes);
                }
                if (!Fits(pos) || !Fits(uvE)) return null;

                int posAt = vbBase + (int)vbo[pos.Stream] + pos.Offset, posStride = bs[pos.Stream];
                int uvAt = vbBase + (int)vbo[uvE.Stream] + uvE.Offset, uvStride = bs[uvE.Stream];

                var x = new float[vc];
                var uv = new (float U, float V)[vc];
                float uLo = float.MaxValue, uHi = float.MinValue, vLo = float.MaxValue, vHi = float.MinValue;
                for (int i = 0; i < vc; i++)
                {
                    ReadTyped(s, posAt + i * posStride, pos.Type, tmp);
                    x[i] = tmp[0];
                    ReadTyped(s, uvAt + i * uvStride, uvE.Type, tmp);
                    uv[i] = (tmp[0], tmp[1]);
                    if (tmp[0] < uLo) uLo = tmp[0];
                    if (tmp[0] > uHi) uHi = tmp[0];
                    if (tmp[1] < vLo) vLo = tmp[1];
                    if (tmp[1] > vHi) vHi = tmp[1];
                }

                // A mesh wholly inside one other tile is the same layout shifted by whole sheets: converted where it
                // would sit in [0,1], the shift put back after. Only when nothing of it straddles a tile edge.
                float uShift = 0f, vShift = 0f;
                float rawULo = uLo, rawUHi = uHi, rawVLo = vLo, rawVHi = vHi;
                bool fitsOneTile = true;
                if (tiled)
                {
                    float uTile = MathF.Floor(uLo + UvTileSlack), vTile = MathF.Floor(vLo + UvTileSlack);
                    if (uHi <= uTile + 1f + UvTileSlack) uShift = uTile;
                    if (vHi <= vTile + 1f + UvTileSlack) vShift = vTile;
                    fitsOneTile = uHi <= uTile + 1f + UvTileSlack && vHi <= vTile + 1f + UvTileSlack;
                    uLo -= uShift;
                    uHi -= uShift;
                }

                // The affine reads u as a position in the [0,1] sheet; a mesh tiled outside it is refused whole. A tiled
                // mesh never is: each vertex left off the tile is shifted onto it by its own whole sheets below.
                if (!tiled && (uLo < -UvTileSlack || uHi > 1f + UvTileSlack))
                {
                    log?.Invoke($"face uv: mesh {m} sits outside the [0,1] tile (u {uLo:F3}..{uHi:F3}) — "
                              + "refusing to rewrite this model");
                    return null;
                }

                ushort subIdx = U16(mo + 10), subCount = U16(mo + 12);
                var tris = MeshTrianglesAt(src, ibBase, subIdx, subCount);
                var sides = SurfaceMirror.AssignSides(x, tris, out int conf, out int strad);
                conflicted += conf;
                straddled += strad;

                // Morph replacements no authored triangle names. LOD0 only, the LOD Parse reads shapes for; a
                // LOD1/LOD2 morph vertex is placed by its own X.
                var pairs = lod == 0 && src.Shapes.Count > 0 ? MorphPairs(src, ibBase, U32(mo + 16), vc).ToList() : null;
                SurfaceMirror.PlaceUnclaimed(sides, x, tris, pairs, out int morphs, out int lost);
                morphSided += morphs;
                unsided += lost;

                var counts = new IslandCounts();
                var islandShift = tiled ? IslandShifts(uv, tris, uShift, vShift, pairs, counts) : null;
                // An island that itself crosses a U tile line has no tile to be read in, and the affine pins its far side
                // to the sheet's edge: refused, so the skin stays as authored (what such a mesh always got).
                if (counts.CrossingU > 0)
                {
                    log?.Invoke($"face uv: mesh {m}: {counts.CrossingU} island(s) cross a U tile line (u {rawULo:F2}..{rawUHi:F2}) "
                              + "— refusing to rewrite this model");
                    return null;
                }
                if (tiled && (!fitsOneTile || counts.Moved > 0 || counts.Crossing > 0))
                {
                    log?.Invoke($"face uv: mesh {m} lies across UV tiles (u {rawULo:F2}..{rawUHi:F2}, v {rawVLo:F2}..{rawVHi:F2}) "
                              + $"— {counts.Moved} island(s) converted in their own tile, {counts.Crossing} crossing a tile line");
                    if (counts.Crossing > 0)
                        log?.Invoke($"face uv: mesh {m}: {counts.Crossing} island(s) cross a tile line — their vertices past "
                                  + "it read at the sheet's edge");
                }
                var shifts = converted != null ? new (float U, float V)[vc] : null;
                for (int i = 0; i < vc; i++)
                {
                    // A tiled mesh whose islands sit in more than one tile (Romper's skin: some at v -1..0, the rest
                    // at 0..1) has no one shift: each island takes its own whole sheets too, so the maps read it where
                    // the game draws it, and gets them back after, so the island stays whole in its own tile.
                    float us = uShift, vs = vShift;
                    if (islandShift != null)
                    {
                        us += islandShift[i].U;
                        vs += islandShift[i].V;
                    }
                    if (shifts != null) shifts[i] = (us, vs);
                    if (convert(uv[i].U - us, uv[i].V - vs, sides[i]) is not { } r) continue;   // unmapped: as authored
                    // Clamped because the affine's ends land a rounding step outside the sheet, and a u of
                    // 1.0005 does not clip — it WRAPS to the far edge and drags the triangle across the face.
                    if (!WriteUv0(outBytes, uvAt + i * uvStride, uvE.Type,
                                  Math.Clamp(r.U, 0f, 1f) + us, r.V + vs))
                    {
                        log?.Invoke($"face uv: mesh {m} declares a uv0 type ({uvE.Type}) this cannot write "
                                  + "— refusing to rewrite this model");
                        return null;
                    }
                    written++;
                }
                converted?.Add(new ConvertedMesh(lod, m, uv, shifts!, sides));
                meshes++;
                touchedLod = true;
            }
            if (touchedLod) lods++;
        }

        if (written == 0) return null;
        stats = new FaceUvStats(meshes, written, lods, conflicted, straddled, morphSided, unsided);
        log?.Invoke($"face uv: {written} vertex(es) across {meshes} mesh(es) in {lods} LOD(s) "
                  + $"(conflicted {conflicted}, straddling {straddled}, morph-sided {morphSided}, "
                  + $"unsided {unsided})");
        return outBytes;
    }

    /// <summary>
    /// How many bytes <see cref="ReadTyped"/> consumes for a vertex element of this type, exactly; 16 (the
    /// widest) for a type it does not know.
    /// </summary>
    internal static int TypeWidth(byte type) => type switch
    {
        0 => 4,                      // Float1
        1 => 8,                      // Float2
        2 => 12,                     // Float3
        3 => 16,                     // Float4
        5 or 8 => 4,                 // Ubyte4 / Ubyte4n
        6 or 9 or 13 or 16 => 4,     // Short2 / Short2n / Half2 / Ushort2
        7 or 10 or 14 or 17 => 8,    // Short4 / Short4n / Half4 / Ushort4
        _ => 16,
    };

    /// <summary>How far outside the [0,1] tile a face mesh's u may stray before <see cref="RewriteFaceUv0"/>
    /// refuses it: for the rounding at an island's edge, not for a tiled mesh.</summary>
    private const float UvTileSlack = 0.01f;

    /// <summary>What <see cref="IslandShifts"/> found in one mesh, for the log: islands moved to another tile, islands
    /// crossing a tile line (read as authored; <see cref="CrossingU"/> of them across a U line, which refuses the model),
    /// and vertices no triangle names (one-point islands).</summary>
    internal sealed class IslandCounts
    {
        internal int Moved, Crossing, CrossingU, OnePoint;
    }

    /// <summary>
    /// Per vertex, the whole sheets its UV island (the vertices its triangles join) lies off the [0,1] tile once the
    /// mesh's own shift is taken off: 0 for an island on the tile (within <see cref="UvTileSlack"/>), or one that itself
    /// crosses a tile line (left as it was); otherwise the floor of the island's low corner, so the whole island moves
    /// together and stays whole. A vertex no triangle names is an island of one point, under the same rule — unless it
    /// is a shape key's replacement (<paramref name="morphs"/>, LOD0's), which takes the tile of the vertex it replaces
    /// (the first pair naming it wins), since it is drawn in that vertex's place. A replacement never widens an island.
    /// Indices and pairs past the vertex count are ignored.
    /// </summary>
    internal static (float U, float V)[] IslandShifts((float U, float V)[] uv, IReadOnlyList<ushort> tris,
                                                     float uShift, float vShift,
                                                     IReadOnlyList<(ushort Base, ushort Replacement)>? morphs = null,
                                                     IslandCounts? counts = null)
    {
        int n = uv.Length;
        var parent = new int[n];
        var named = new bool[n];
        for (int i = 0; i < n; i++) parent[i] = i;
        int Find(int a) { while (parent[a] != a) a = parent[a] = parent[parent[a]]; return a; }
        for (int t = 0; t + 2 < tris.Count; t += 3)
        {
            int a = tris[t], b = tris[t + 1], c = tris[t + 2];
            if (a >= n || b >= n || c >= n) continue;
            named[a] = named[b] = named[c] = true;
            parent[Find(b)] = Find(a);
            parent[Find(c)] = Find(a);
        }
        var lo = new Dictionary<int, (float U, float V)>();
        var hi = new Dictionary<int, (float U, float V)>();
        for (int i = 0; i < n; i++)
        {
            int r = Find(i);
            float u = uv[i].U - uShift, v = uv[i].V - vShift;
            lo[r] = lo.TryGetValue(r, out var l) ? (MathF.Min(l.U, u), MathF.Min(l.V, v)) : (u, v);
            hi[r] = hi.TryGetValue(r, out var h) ? (MathF.Max(h.U, u), MathF.Max(h.V, v)) : (u, v);
        }
        static bool OnTile(float low, float high) => low >= -UvTileSlack && high <= 1f + UvTileSlack;
        static bool Crosses(float low, float high)
            => !OnTile(low, high) && high > MathF.Floor(low + UvTileSlack) + 1f + UvTileSlack;
        static float Shift(float low, float high)
        {
            if (OnTile(low, high)) return 0f;
            float tile = MathF.Floor(low + UvTileSlack);
            return high <= tile + 1f + UvTileSlack ? tile : 0f;               // wholly in one other tile, or crossing
        }
        var shifts = new (float U, float V)[n];
        for (int i = 0; i < n; i++)
        {
            int r = Find(i);
            shifts[i] = (Shift(lo[r].U, hi[r].U), Shift(lo[r].V, hi[r].V));
        }
        if (counts != null)
            foreach (int r in lo.Keys)
            {
                if (!named[r]) { counts.OnePoint++; continue; }
                if (Crosses(lo[r].U, hi[r].U)) counts.CrossingU++;
                if (Crosses(lo[r].U, hi[r].U) || Crosses(lo[r].V, hi[r].V)) counts.Crossing++;
                else if (Shift(lo[r].U, hi[r].U) != 0f || Shift(lo[r].V, hi[r].V) != 0f) counts.Moved++;
            }
        if (morphs != null)
        {
            var set = new bool[n];
            foreach (var (b, rep) in morphs)
            {
                if (b >= n || rep >= n || named[rep] || set[rep]) continue;
                shifts[rep] = shifts[b];
                set[rep] = true;
            }
        }
        return shifts;
    }
}
