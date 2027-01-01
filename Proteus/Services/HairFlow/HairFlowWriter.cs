using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Proteus.Services.HairFlow;

/// <summary>
/// Writes hair directions (see <see cref="HairFlowData"/>) into a model's LOD0: only the vertices that were combed, and the
/// element itself only into the meshes that have one of those and lack it. Everything else keeps its bytes.
/// </summary>
internal static class HairFlowWriter
{
    /// <summary>LOD0's vertex buffer may not pass 2^23 bytes: the game wraps around past it (TexTools'
    /// <c>_MaxVertexBufferSize</c>).</summary>
    internal const int MaxVertexBuffer = 1 << 23;

    private const byte NByte4 = 8;
    private const int Grow = 4;

    internal enum Room
    {
        /// <summary>The mesh stores directions already, in a type that can be written.</summary>
        Stores,
        /// <summary>The element can be added.</summary>
        Fits,
        /// <summary>No slot, no stride or no buffer left for it.</summary>
        Full,
        /// <summary>It stores them in a type this cannot write.</summary>
        Unwritable,
    }

    /// <param name="MeshesAdded">Meshes that gained the element.</param>
    /// <param name="MeshesRefused">Meshes with combed vertices that could not be written, left as they were.</param>
    /// <param name="Vertices">Vertices written.</param>
    internal readonly record struct Report(int MeshesAdded, int MeshesRefused, int Vertices);

    /// <summary>
    /// Whether each of <paramref name="meshes"/> can hold directions, the shared buffer given out in mesh order. Pass the
    /// model as it will be when they are written: with wind in it, when wind is painted in the same edit.
    /// </summary>
    internal static Dictionary<int, Room> RoomFor(byte[] mdl, IEnumerable<int> meshes)
    {
        var src = SecondSkinWriter.Parse(mdl);
        var rooms = new Dictionary<int, Room>();
        long buffer = BitConverter.ToUInt32(src.S, 40);
        foreach (int m in meshes.Distinct().Order())
        {
            if (HairFlowData.ElementOf(src, m) is { } e)
            {
                rooms[m] = e.Type is 2 or 3 or NByte4 or 10 or 14 ? Room.Stores : Room.Unwritable;
                continue;
            }
            int vertices = BitConverter.ToUInt16(src.S, src.MeshStart + m * 36);
            if (Place(src, m) == null || buffer + (long)vertices * Grow > MaxVertexBuffer) { rooms[m] = Room.Full; continue; }
            buffer += (long)vertices * Grow;
            rooms[m] = Room.Fits;
        }
        return rooms;
    }

    /// <summary>Where the element goes: right after the binormal, as the game's own hair has it, else at the end of the last
    /// stream. Null when the mesh has no slot or stride left, or its vertices run past the buffer.</summary>
    private static (int Stream, int At)? Place(SecondSkinWriter.Source src, int mesh)
    {
        if (mesh >= src.Decls.Length || src.Decls[mesh].Length + 1 > VertexElementInserter.ElementSlots) return null;
        int mo = src.MeshStart + mesh * 36;
        (int Stream, int At)? place = null;
        for (int j = 2; j >= 0 && place == null; j--)
            if (src.S[mo + 32 + j] != 0) place = (j, src.S[mo + 32 + j]);
        foreach (var e in src.Decls[mesh])
            if (e.Usage == SecondSkinWriter.UseTangent1 && e.UsageIndex == 0 && e.Type == NByte4 && e.Stream <= 2
                && e.Offset + 4 <= src.S[mo + 32 + e.Stream])
                place = (e.Stream, e.Offset + 4);
        if (place is not { } p) return null;

        int stride = src.S[mo + 32 + p.Stream];
        long end = BitConverter.ToUInt32(src.S, mo + 20 + p.Stream * 4) + (long)BitConverter.ToUInt16(src.S, mo) * stride;
        return stride + Grow <= VertexElementInserter.MaxStride && end <= BitConverter.ToUInt32(src.S, 40) ? p : null;
    }

    /// <summary>
    /// <paramref name="mdl"/> with a brush's combed directions in it. Room is asked for again on the bytes as they are now and
    /// for every mesh the brush may comb, so wind added in the same edit leaves out the same meshes whatever was combed first.
    /// </summary>
    internal static byte[] Write(byte[] mdl, HairFlowEdit edit, out Report report)
    {
        var allowed = RoomFor(mdl, edit.Meshes).Where(r => r.Value is Room.Stores or Room.Fits).Select(r => r.Key).ToHashSet();
        int left = edit.Data.Spans.Count(s => !allowed.Contains(s.Mesh) && edit.Set.AsSpan(s.BaseVertex, s.Count).Contains(true));
        var o = Write(mdl, edit.Data, allowed, edit.Set, edit.Direction, edit.Seed, out report);
        report = report with { MeshesRefused = report.MeshesRefused + left };
        return o;
    }

    /// <summary>
    /// The model with every combed vertex's direction written. Never writes into the input.
    /// </summary>
    /// <param name="data">Read from the same model, before or after an edit that kept its vertices in order.</param>
    /// <param name="allowed">The meshes judged able to take directions; nothing else is touched.</param>
    /// <param name="set">Which vertices were combed.</param>
    /// <param name="direction">Their directions.</param>
    /// <param name="seed">What an added element holds everywhere else: <see cref="HairFlowData.Seed"/>.</param>
    internal static byte[] Write(byte[] mdl, HairFlowData data, IReadOnlySet<int> allowed, IReadOnlyList<bool> set,
                                 IReadOnlyList<Vector3> direction, IReadOnlyList<Vector3> seed, out Report report)
    {
        // A spare is its base vertex in another pose, so it answers with the base's.
        int Of(int v) => data.SpareOf[v] >= 0 ? data.SpareOf[v] : v;
        bool Combed(int v) => set[Of(v)] && HairFlowData.Unit(direction[Of(v)]) != null;

        var spans = data.Spans.Where(s => allowed.Contains(s.Mesh)
                                          && Enumerable.Range(s.BaseVertex, s.Count).Any(Combed)).ToList();
        var rooms = RoomFor(mdl, spans.Select(s => s.Mesh));
        int refused = spans.RemoveAll(s => rooms[s.Mesh] is Room.Full or Room.Unwritable);

        var src = SecondSkinWriter.Parse(mdl);
        var inserts = new List<VertexElementInserter.MeshInsert>();
        foreach (var span in spans)
        {
            if (rooms[span.Mesh] != Room.Fits) continue;
            var (stream, at) = Place(src, span.Mesh)!.Value;
            inserts.Add(new VertexElementInserter.MeshInsert(
                span.Mesh, stream, at, [new((byte)stream, (byte)at, NByte4, SecondSkinWriter.UseTangent2, 0)], Grow,
                k => Encode(seed[Of(span.BaseVertex + k)])));
        }

        var o = inserts.Count > 0 ? VertexElementInserter.Insert(mdl, inserts) : (byte[])mdl.Clone();
        var now = inserts.Count > 0 ? SecondSkinWriter.Parse(o) : src;
        int written = 0;
        foreach (var span in spans)
        {
            var e = HairFlowData.ElementOf(now, span.Mesh)!.Value;
            int mo = now.MeshStart + span.Mesh * 36, stride = o[mo + 32 + e.Stream];
            long block = now.Vb + (long)BitConverter.ToUInt32(o, mo + 20 + e.Stream * 4) + e.Offset;
            for (int k = 0; k < span.Count; k++)
            {
                int v = span.BaseVertex + k;
                long at = block + (long)k * stride;
                if (!Combed(v) || at + 16 > o.Length) continue;
                var d = HairFlowData.Unit(direction[Of(v)])!.Value;
                if (SecondSkinWriter.WriteNormal(o, (int)at, e.Type, d.X, d.Y, d.Z)) written++;
            }
        }

        report = new Report(inserts.Count, refused, written);
        return o;
    }

    /// <summary>A direction as the four bytes the file holds.</summary>
    internal static byte[] Encode(Vector3 v)
    {
        var b = new byte[] { 0, 0, 0, 255 };
        SecondSkinWriter.WriteNormal(b, 0, NByte4, v.X, v.Y, v.Z);
        return b;
    }
}
