using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// Gives LOD0 meshes another vertex element in place: their vertex records grow, and every offset that counts past them
/// follows. Shared by the wind channel (<see cref="VertexColorWriter"/>) and the hair flow (<c>HairFlowWriter</c>), so the
/// arithmetic that crashes the game when it is wrong exists once.
/// <para/>
/// It decides nothing: whether a mesh has a free slot, a stride that can grow and room in the buffer is the caller's to
/// check first (<see cref="ElementSlots"/>, <see cref="MaxStride"/>).
/// </summary>
internal static class VertexElementInserter
{
    /// <summary>Bytes per element slot in a declaration block, and slots per block.</summary>
    internal const int ElementSize = 8, ElementSlots = 17;

    /// <summary>The widest vertex record a mesh can have: its stride is a byte.</summary>
    internal const int MaxStride = 255;

    /// <summary>One mesh's new elements, all in one stream and side by side.</summary>
    /// <param name="Stream">The stream whose records grow.</param>
    /// <param name="At">Where in each record the new bytes go; elements at or past it move on. The stride itself appends.</param>
    /// <param name="Added">The new elements, their offsets as they are in the GROWN record.</param>
    /// <param name="Size">How many bytes each record grows by.</param>
    /// <param name="Record">Vertex k's new bytes, <paramref name="Size"/> of them.</param>
    internal readonly record struct MeshInsert(int Mesh, int Stream, int At, SecondSkinWriter.VElem[] Added, int Size,
                                               Func<int, byte[]> Record);

    /// <summary>The model with every insert made; the input itself when there are none. One insert per mesh.</summary>
    internal static byte[] Insert(byte[] mdl, IReadOnlyList<MeshInsert> meshes)
    {
        if (meshes.Count == 0) return mdl;
        var src = SecondSkinWriter.Parse(mdl);
        var s = src.S;

        var splices = new List<(int At, byte[] Bytes)>();
        var grown = new List<(long Start, long By)>();   // each grown stream block: where it began, how much longer it is
        foreach (var i in meshes)
        {
            int mo = src.MeshStart + i.Mesh * 36;
            int count = BitConverter.ToUInt16(s, mo);
            byte stride = s[mo + 32 + i.Stream];
            long block = src.Vb + BitConverter.ToUInt32(s, mo + 20 + i.Stream * 4);
            for (int k = 0; k < count; k++)
            {
                var bytes = i.Record(k);
                if (bytes.Length != i.Size) throw new ArgumentException($"vertex {k} of mesh {i.Mesh}: {bytes.Length} bytes, not {i.Size}");
                splices.Add(((int)block + k * stride + i.At, bytes));
            }
            grown.Add((block, (long)count * i.Size));
        }

        int total = (int)grown.Sum(g => g.By);
        var o = ModelAttributeWriter.Splice(mdl, splices.ToArray());

        // Declarations and mesh structs sit ahead of the vertex data, so they did not move.
        foreach (var i in meshes)
        {
            var elements = src.Decls[i.Mesh]
                .Select(e => e.Stream == i.Stream && e.Offset >= i.At ? e with { Offset = (byte)(e.Offset + i.Size) } : e)
                .Concat(i.Added);
            WriteDecl(o, i.Mesh, elements);
            int strideAt = src.MeshStart + i.Mesh * 36 + 32 + i.Stream;
            o[strideAt] = (byte)(s[strideAt] + i.Size);
        }

        // Every LOD0 stream block moves by what the blocks ahead of it grew; a block that grew does not move itself.
        int end = Math.Min(src.Lod0MeshIndex + src.Lod0MeshCount, src.MeshCount);
        for (int m = src.Lod0MeshIndex; m < end; m++)
        {
            int mo = src.MeshStart + m * 36;
            for (int j = 0; j < 3; j++)
            {
                if (s[mo + 32 + j] == 0) continue;
                uint offset = BitConverter.ToUInt32(s, mo + 20 + j * 4);
                long shift = 0;
                foreach (var (start, by) in grown)
                    if (start < src.Vb + offset) shift += by;
                if (shift != 0) BitConverter.TryWriteBytes(o.AsSpan(mo + 20 + j * 4), (uint)(offset + shift));
            }
        }

        BitConverter.TryWriteBytes(o.AsSpan(40), BitConverter.ToUInt32(s, 40) + (uint)total);                      // VertexBufferSize[0]
        BitConverter.TryWriteBytes(o.AsSpan(src.LodStart + 44), BitConverter.ToUInt32(s, src.LodStart + 44) + (uint)total);
        ModelAttributeWriter.ShiftOffsets(o, src.LodStart, total, src.Vb);
        return o;
    }

    /// <summary>Rewrite one mesh's declaration block, elements ordered by stream then offset.</summary>
    private static void WriteDecl(byte[] o, int mesh, IEnumerable<SecondSkinWriter.VElem> elements)
    {
        int block = 0x44 + mesh * ElementSlots * ElementSize;
        var ordered = elements.OrderBy(e => e.Stream).ThenBy(e => e.Offset).ToList();
        if (ordered.Count > ElementSlots) throw new ArgumentException($"mesh {mesh} has no slot left for another vertex element");
        for (int e = 0; e < ElementSlots; e++)
        {
            int at = block + e * ElementSize;
            if (e < ordered.Count)
            {
                var el = ordered[e];
                o[at] = el.Stream; o[at + 1] = el.Offset; o[at + 2] = el.Type; o[at + 3] = el.Usage; o[at + 4] = el.UsageIndex;
                o[at + 5] = o[at + 6] = o[at + 7] = 0;
            }
            else if (e == ordered.Count)
            {
                o[at] = 0xFF;
            }
        }
    }
}
