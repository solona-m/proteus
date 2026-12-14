using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// Cuts a model down to some of its parts, for a slotless accessory made from the ticked parts of a garment
/// (<c>PartsAccessory</c>). Nothing moves in the file: every LOD0 triangle outside the kept parts collapses to one corner
/// (as <see cref="ModelPartHider"/> collapses them, shape values included), a LOD0 mesh left with nothing to draw is
/// EMPTIED — its vertex count, index count and its submeshes' index counts go to 0, the shape content packs already ship
/// — and the IMC variant tags come off, so the parts the user picked always draw.
/// <para/>
/// An emptied mesh keeps its start index, vertex-buffer offsets, strides, bone table and its place in every table, so no
/// two meshes alias and a shape value of its can only address its own (collapsed) slots. Every reader of LOD0 skips a
/// mesh with no vertices (<see cref="SecondSkinWriter.TryReadLod0Geometry"/>, <see cref="SecondSkinWriter.DrawnMaterialNames"/>,
/// <see cref="ModelPartReader"/>), so its material needs no binding in the accessory.
/// <para/>
/// The game never loads this file itself: only Proteus's carrier rebuild reads it.
/// </summary>
internal static class ModelSubsetWriter
{
    /// <summary>What a cut kept and dropped.</summary>
    /// <param name="Kept">LOD0 triangles still drawn.</param>
    /// <param name="Collapsed">LOD0 triangles collapsed by the cut.</param>
    /// <param name="EmptiedMeshes">LOD0 meshes emptied, by their index in the model's mesh table.</param>
    /// <param name="Materials">The materials the cut model still draws with, as the model names them.</param>
    /// <param name="Bones">The model's bone names.</param>
    internal sealed record SubsetStats(int Kept, int Collapsed, IReadOnlyList<int> EmptiedMeshes,
                                       IReadOnlyList<string> Materials, IReadOnlyList<string> Bones);

    /// <summary>
    /// A copy of <paramref name="mdl"/> drawing only the parts named in <paramref name="keptLabels"/>.
    /// <paramref name="parts"/> must be <see cref="ModelPartReader.Read"/> of these very bytes (or of bytes with the same
    /// topology): its rebased triangles are matched against the file's own.
    /// </summary>
    /// <exception cref="ModelAttributeWriter.ModelEditException">The model can't be read, or no triangle is kept.</exception>
    internal static byte[] Keep(byte[] mdl, ModelParts parts, IReadOnlySet<string> keptLabels, out SubsetStats stats)
    {
        SecondSkinWriter.Source src;
        try { src = SecondSkinWriter.Parse(mdl); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new ModelAttributeWriter.ModelEditException($"the model could not be read: {ex.Message}");
        }

        // Every kept triangle by its rebased corners. A whole-submesh row and its islands are both parts; a ticked row
        // keeps the submesh whole, a ticked island only itself.
        var kept = new HashSet<PolygonSelection.Key>();
        foreach (var part in parts.Parts)
        {
            if (!keptLabels.Contains(part.Label)) continue;
            for (int t = 0; t + 2 < part.Triangles.Length; t += 3)
                kept.Add(PolygonSelection.Key.Of(part.Triangles[t], part.Triangles[t + 1], part.Triangles[t + 2]));
        }
        if (kept.Count == 0) throw new ModelAttributeWriter.ModelEditException("no triangle of the model is kept");

        var o = (byte[])mdl.Clone();
        var spanOf = parts.MeshSpans.ToDictionary(s => s.Mesh);
        var collapse = new List<long>();
        var empty = new List<int>();
        int keptCount = 0;

        int end = Math.Min(src.Lod0MeshIndex + src.Lod0MeshCount, src.MeshCount);
        for (int m = src.Lod0MeshIndex; m < end; m++)
        {
            int mo = src.MeshStart + m * 36;
            if (mo + 36 > o.Length) break;
            ushort vc = BitConverter.ToUInt16(o, mo);
            if (vc == 0) continue;   // already empty

            // A mesh the part reader skipped (no position, a truncated buffer) has no part to keep.
            if (!spanOf.TryGetValue(m, out var span)) { empty.Add(m); continue; }

            uint ic = BitConverter.ToUInt32(o, mo + 4), start = BitConverter.ToUInt32(o, mo + 16);
            if ((long)src.Ib + ((long)start + ic) * 2 > o.Length) { empty.Add(m); continue; }

            var mine = new List<long>();
            int keptHere = 0;
            for (uint t = 0; t + 3 <= ic; t += 3)
            {
                int at = src.Ib + (int)(start + t) * 2;
                ushort a = BitConverter.ToUInt16(o, at), b = BitConverter.ToUInt16(o, at + 2), c = BitConverter.ToUInt16(o, at + 4);
                if (a == b && b == c) continue;   // already collapsed
                if (a < vc && b < vc && c < vc
                    && kept.Contains(PolygonSelection.Key.Of(span.BaseVertex + a, span.BaseVertex + b, span.BaseVertex + c)))
                {
                    keptHere++;
                    continue;
                }
                mine.Add(start + t);
            }

            // Collapsed even when the mesh is then emptied: its shape values are rewired onto its own collapsed
            // corners, so no shape can open a triangle of it again.
            collapse.AddRange(mine);
            if (keptHere == 0) empty.Add(m);
            keptCount += keptHere;
        }
        if (keptCount == 0) throw new ModelAttributeWriter.ModelEditException("no triangle of the model is kept");

        int collapsed = collapse.Count == 0 ? 0 : ModelPartHider.CollapseTriangles(o, collapse);
        foreach (var m in empty) EmptyMesh(o, src, m);

        foreach (var name in src.AttrNames.Where(SecondSkinWriter.IsVariantAttribute).ToList())
            o = ModelAttributeWriter.ClearAttribute(o, name);

        stats = new SubsetStats(keptCount, collapsed, empty, SecondSkinWriter.DrawnMaterialNames(o), src.BoneNames);
        return o;
    }

    /// <summary>
    /// Mesh <paramref name="m"/> draws nothing and is skipped by every reader: vertex count, index count and each of its
    /// submeshes' index counts set to 0. Nothing else in the file moves.
    /// </summary>
    private static void EmptyMesh(byte[] o, SecondSkinWriter.Source src, int m)
    {
        int mo = src.MeshStart + m * 36;
        BitConverter.TryWriteBytes(o.AsSpan(mo), (ushort)0);
        BitConverter.TryWriteBytes(o.AsSpan(mo + 4), 0u);
        ushort subIdx = BitConverter.ToUInt16(o, mo + 10), subCount = BitConverter.ToUInt16(o, mo + 12);
        for (int s = 0; s < subCount; s++)
        {
            int at = src.SubmeshStart + (subIdx + s) * 16;
            if (at + 16 > o.Length) break;
            BitConverter.TryWriteBytes(o.AsSpan(at + 4), 0u);
        }
    }
}
