using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Proteus.Services;

/// <summary>
/// Appends every mesh of one model to another: how a hair port gets the game's own Miqo'te ears (<see cref="HairEars"/>).
/// <para/>
/// The host keeps everything it draws with, byte for byte: its vertex and index data, its mesh and submesh records, its
/// shape keys. Each donor mesh goes after them with its own vertex declaration, its own bone table and a material of its
/// own at the end of the material table. What is shared is matched by name (bones, attributes) and added when the host
/// lacks it, so the string block and the tables that point into it are written anew, in the format's order.
/// <para/>
/// <see cref="SecondSkinWriter"/>'s host append is not used because it drops the host's shape keys — an author's hat
/// shape among them. Like it, this writes version 6 whatever the host was: a v5 host's fixed bone tables are converted,
/// and each mesh keeps the vertex formats it declares.
/// <para/>
/// The file is re-emitted the way <see cref="ModelMaterialWriter"/> does it, behind the same layout check
/// (<see cref="ModelMaterialWriter.CheckLayout"/>); what that does not understand is refused.
/// </summary>
internal static class ModelMeshAppendWriter
{
    private const int FileHeaderSize = 0x44, ModelHeaderSize = 56;
    private const int LodSize = 60, MeshSize = 36, SubmeshSize = 16;
    private const int ShapeSize = 16, ShapeMeshSize = 12, ShapeValueSize = 4, ElementIdSize = 32, BBoxSize = 32;

    /// <summary><paramref name="host"/> with every mesh of <paramref name="donor"/> after its own.</summary>
    /// <param name="donor">A model of one level of detail, as <see cref="SecondSkinWriter.Build"/> writes.</param>
    /// <exception cref="ModelMaterialWriter.Refused">The host can't take them; nothing was changed.</exception>
    public static byte[] Append(byte[] host, byte[] donor)
    {
        var s = host;
        if (ModelLodTrimmer.LodCount(s) > 1)
            s = ModelLodTrimmer.KeepLod0(s, out var why) ?? throw Layout(why);

        try
        {
            var src = SecondSkinWriter.Parse(s);
            var add = SecondSkinWriter.Parse(donor);
            var o = Emit(s, src, donor, add);

            // Read back the way everything downstream will read it.
            var back = SecondSkinWriter.Parse(o);
            if (back.MeshCount != src.MeshCount + add.MeshCount
                || !back.MatNames.Take(src.MatCount).SequenceEqual(src.MatNames)
                || !back.BoneNames.Take(src.BoneCount).SequenceEqual(src.BoneNames)
                || !back.AttrNames.Take(src.AttrNames.Length).SequenceEqual(src.AttrNames)
                || ModelPartReader.Read(o) == null)
                throw Layout("the joined model did not read back");
            return o;
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or IOException or OverflowException)
        {
            throw Layout($"its tables are not where the format says they are ({ex.Message})");
        }
    }

    private static byte[] Emit(byte[] s, SecondSkinWriter.Source src, byte[] d, SecondSkinWriter.Source add)
    {
        int mh = src.Mh;
        bool v6 = U32(s, 0) >= SecondSkinWriter.MdlVersionV6;
        // Read by version 6 alone, as the sizes of two more tables: a v5 file with something there would grow them.
        if (!v6 && (s[mh + 43] != 0 || U16(s, mh + 48) != 0)) throw Layout("its header holds values an old model should not");
        var (shapesEnd, padAt) = ModelMaterialWriter.CheckLayout(s, src);

        if (ModelLodTrimmer.LodCount(d) != 1 || add.MeshCount == 0 || add.Lod0MeshIndex != 0 || add.Lod0MeshCount != add.MeshCount
            || add.Decls.Length != add.MeshCount)
            throw Layout("the meshes to add are not one level of detail");

        int meshCount = src.MeshCount, submeshCount = src.SubmeshCount, boneCount = src.BoneCount, matCount = src.MatCount;
        int shapeCount = U16(s, mh + 16), shapeMeshCount = U16(s, mh + 18), shapeValueCount = U16(s, mh + 20);
        int elementCount = U16(s, mh + 24);
        long vb = src.Vb, ib = src.Ib, vSize = U32(s, 40), iSize = U32(s, 52);
        if (vb - src.ModelBBoxAt < (4 + boneCount) * BBoxSize) throw Layout("its bounding boxes are not where the format says they are");

        // ── names: what the host has, then what the donor's meshes need on top ──
        // Read and written as Latin-1, which keeps every byte: a name that is not plain ASCII comes out as it went in.
        var attrs = Names(src.AttrStart, src.AttrNames.Length);
        if (attrs.Count > ModelAttributeWriter.MaxAttributes)
            throw Layout($"it declares {attrs.Count} attributes, more than a submesh mask can hold");
        var mats = Names(src.MatOffStart, matCount);
        var bones = Names(src.MatOffStart + matCount * 4, boneCount);
        var addedBoxes = new List<byte[]>();
        var boneIndex = new Dictionary<string, ushort>(StringComparer.Ordinal);
        for (int i = 0; i < bones.Count; i++) boneIndex.TryAdd(bones[i], (ushort)i);

        ushort Bone(ushort donorBone)
        {
            if (donorBone >= add.BoneNames.Length) throw Layout("the meshes to add name a bone they do not have");
            string name = add.BoneNames[donorBone];
            if (boneIndex.TryGetValue(name, out var at)) return at;
            at = boneIndex[name] = (ushort)bones.Count;
            bones.Add(name);
            addedBoxes.Add(add.BoneBBoxes.AsSpan(donorBone * BBoxSize, BBoxSize).ToArray());
            return at;
        }

        uint Mask(uint donorMask)
        {
            uint mask = 0;
            for (int bit = 0; bit < 32; bit++)
            {
                if ((donorMask & (1u << bit)) == 0) continue;
                if (bit >= add.AttrNames.Length) throw Layout("the meshes to add name an attribute they do not have");
                int at = attrs.IndexOf(add.AttrNames[bit]);
                if (at < 0)
                {
                    at = attrs.Count;
                    if (at >= ModelAttributeWriter.MaxAttributes)
                        throw Layout($"it already declares {attrs.Count} attributes, which is all a submesh mask can hold");
                    attrs.Add(add.AttrNames[bit]);
                }
                mask |= 1u << at;
            }
            return mask;
        }

        var matIndex = new Dictionary<ushort, ushort>();
        ushort Material(ushort donorMat)
        {
            if (matIndex.TryGetValue(donorMat, out var at)) return at;
            if (donorMat >= add.MatNames.Count) throw Layout("the meshes to add name a material they do not have");
            string name = add.MatNames[donorMat];
            if (mats.Contains(name, StringComparer.OrdinalIgnoreCase)) throw Layout($"it already names {name}");
            if (mats.Count >= SecondSkinWriter.MaxMaterials)
                throw new ModelMaterialWriter.Refused(ModelMaterialWriter.CodeMaterialCap,
                    $"it already has {mats.Count} materials, and a model can carry at most {SecondSkinWriter.MaxMaterials}");
            matIndex[donorMat] = at = (ushort)mats.Count;
            mats.Add(name);
            return at;
        }

        // ── the donor's meshes: streams each 16-aligned, index runs each on an 8-index boundary, as the game's are ──
        using var extraV = new MemoryStream();
        using var extraI = new MemoryStream();
        using var extraSub = new MemoryStream();
        using var extraMap = new MemoryStream();
        var meshes = new List<byte[]>();
        var tables = src.BoneTables.ToList();
        var tableIndex = new Dictionary<ushort, ushort>();
        int mapCursor = src.SubmeshBoneMap.Length, subCursor = submeshCount;
        long iEnd = iSize / 2;
        for (int m = 0; m < add.MeshCount; m++)
        {
            int mo = add.MeshStart + m * MeshSize;
            var rec = d.AsSpan(mo, MeshSize).ToArray();
            ushort vc = U16(d, mo), subIdx = U16(d, mo + 10), subCnt = U16(d, mo + 12), table = U16(d, mo + 14);
            uint ic = U32(d, mo + 4), start = U32(d, mo + 16);
            W16(rec, 8, Material(U16(d, mo + 8)));

            if (!tableIndex.TryGetValue(table, out var newTable))
            {
                if (table >= add.BoneTables.Length) throw Layout("the meshes to add name a bone table they do not have");
                tableIndex[table] = newTable = (ushort)tables.Count;
                tables.Add(add.BoneTables[table].Select(Bone).ToArray());
            }
            W16(rec, 14, newTable);

            for (int j = 0; j < 3; j++)
            {
                byte stride = d[mo + 32 + j];
                if (stride == 0) continue;
                long from = add.Vb + (long)U32(d, mo + 20 + j * 4), len = (long)vc * stride;
                if (from + len > add.Ib) throw Layout("the meshes to add run past their vertex data");
                while ((vSize + extraV.Length) % 16 != 0) extraV.WriteByte(0);
                W32(rec, 20 + j * 4, (uint)(vSize + extraV.Length));
                extraV.Write(d, (int)from, (int)len);
            }

            while ((iEnd + extraI.Length / 2) % 8 != 0) extraI.Write([0, 0]);
            uint newStart = (uint)(iEnd + extraI.Length / 2);
            long indices = add.Ib + (long)start * 2;
            if (indices + (long)ic * 2 > d.Length) throw Layout("the meshes to add run past their index data");
            for (uint i = 0; i < ic; i++)
                if (U16(d, (int)(indices + i * 2)) >= vc) throw Layout("the meshes to add name a vertex they do not have");
            extraI.Write(d, (int)indices, (int)ic * 2);
            W32(rec, 16, newStart);

            W16(rec, 10, (ushort)subCursor);
            for (int k = 0; k < subCnt; k++)
            {
                var sub = d.AsSpan(add.SubmeshStart + (subIdx + k) * SubmeshSize, SubmeshSize).ToArray();
                uint so = U32(sub, 0), sc = U32(sub, 4);
                if (so < start || so + sc > start + ic) throw Layout("the meshes to add have a part outside its mesh");
                W32(sub, 0, newStart + (so - start));
                W32(sub, 8, Mask(U32(sub, 8)));
                // Its own window onto the submesh bone map. Real models claim windows past the end of theirs.
                int window = U16(sub, 12), count = Math.Clamp(add.SubmeshBoneMap.Length - window, 0, U16(sub, 14));
                W16(sub, 12, (ushort)mapCursor);
                W16(sub, 14, (ushort)count);
                for (int b = 0; b < count; b++) extraMap.Write(BitConverter.GetBytes(Bone(add.SubmeshBoneMap[window + b])));
                mapCursor += count;
                extraSub.Write(sub);
            }
            subCursor += subCnt;
            meshes.Add(rec);
        }
        // The index region ends on a 16-byte boundary, as the game's does.
        while ((iSize + extraI.Length) % 16 != 0) extraI.WriteByte(0);

        int newMeshCount = meshCount + meshes.Count;
        if (newMeshCount > ushort.MaxValue || subCursor > ushort.MaxValue || mapCursor > ushort.MaxValue)
            throw Layout("it would have more meshes than the format counts");

        // ── string block, in the format's order: attributes, bones, materials, shapes ──
        // A reader that walks the block as a list assigns names by position (see ModelAttributeWriter.AddAttribute), so
        // every table entry gets its own string, two bones of one name included.
        using var strings = new MemoryStream();
        int stringCount = 0;
        uint[] Intern(IEnumerable<string> names) => names.Select(n =>
        {
            uint at = (uint)strings.Position;
            strings.Write(Encoding.Latin1.GetBytes(n));
            strings.WriteByte(0);
            stringCount++;
            return at;
        }).ToArray();
        var attrAt = Intern(attrs);
        var boneAt = Intern(bones);
        var matAt = Intern(mats);
        var shapeAt = Intern(Enumerable.Range(0, shapeCount).Select(i => Name(U32(s, src.ShapeBlock + i * ShapeSize))));
        // An element id names the bone it hangs from; nearly always one of the model's own.
        var elements = s.AsSpan(mh + ModelHeaderSize, elementCount * ElementIdSize).ToArray();
        for (int i = 0; i < elementCount; i++)
        {
            string parent = Name(U32(elements, i * ElementIdSize + 4));
            W32(elements, i * ElementIdSize + 4, boneIndex.TryGetValue(parent, out var b) ? boneAt[b] : Intern([parent])[0]);
        }
        while (strings.Length % 4 != 0) strings.WriteByte(0);

        string Name(uint rel)
        {
            if (rel >= src.StrSize) throw Layout("a name lies outside its string block");
            int from = src.StrBlock + (int)rel, end = from;
            while (s[end] != 0) end++;
            return Encoding.Latin1.GetString(s, from, end - from);
        }

        List<string> Names(int table, int count) => Enumerable.Range(0, count).Select(i => Name(U32(s, table + i * 4))).ToList();

        // ── emit ─────────────────────────────────────────────────────────────
        using var ms = new MemoryStream(s.Length + d.Length);
        ms.Write(s, 0, FileHeaderSize);                                                    // patched below
        ms.Write(s, FileHeaderSize, meshCount * SecondSkinWriter.DeclSize);
        ms.Write(d, FileHeaderSize, add.MeshCount * SecondSkinWriter.DeclSize);
        ms.Write(s, src.DeclEnd, 8);                                                       // patched: string count, size
        int countOut = (int)ms.Position - 8;
        ms.Write(strings.ToArray());
        int mhOut = (int)ms.Position;
        ms.Write(s, mh, ModelHeaderSize);                                                  // patched below
        ms.Write(elements);
        int lodOut = (int)ms.Position;
        ms.Write(s, src.LodStart, src.MeshStart - src.LodStart);
        ms.Write(s, src.MeshStart, meshCount * MeshSize);
        foreach (var rec in meshes) ms.Write(rec);
        WriteAll(attrAt);
        ms.Write(s, src.SubmeshStart, submeshCount * SubmeshSize);
        ms.Write(extraSub.ToArray());
        WriteAll(matAt);
        WriteAll(boneAt);
        SecondSkinWriter.WriteBoneTablesV6(ms, tables);

        var shapes = s.AsSpan(src.ShapeBlock, shapeCount * ShapeSize).ToArray();
        for (int i = 0; i < shapeCount; i++) W32(shapes, i * ShapeSize, shapeAt[i]);
        ms.Write(shapes);
        ms.Write(s, src.ShapeBlock + shapes.Length, shapeMeshCount * ShapeMeshSize + shapeValueCount * ShapeValueSize);

        int mapBytes = (int)U32(s, shapesEnd);
        if (mapBytes != src.SubmeshBoneMap.Length * 2) throw Layout("its submesh bone map is not whole");
        ms.Write(BitConverter.GetBytes((uint)(mapBytes + extraMap.Length)));
        ms.Write(s, shapesEnd + 4, mapBytes);
        ms.Write(extraMap.ToArray());
        ms.Write(s, shapesEnd + 4 + mapBytes, padAt - (shapesEnd + 4 + mapBytes));         // face tables

        int ownBoxes = (4 + boneCount) * BBoxSize;
        long boxes = vb - src.ModelBBoxAt + addedBoxes.Count * BBoxSize;
        int pad = (int)((16 - (ms.Position + 1 + boxes) % 16) % 16);
        ms.WriteByte((byte)pad);
        for (int i = 0; i < pad; i++) ms.WriteByte(0);
        ms.Write(SecondSkinWriter.UnionModelBBoxes([src, add]));
        ms.Write(s, src.ModelBBoxAt + 4 * BBoxSize, boneCount * BBoxSize);
        foreach (var box in addedBoxes) ms.Write(box);
        ms.Write(s, src.ModelBBoxAt + ownBoxes, (int)(vb - src.ModelBBoxAt) - ownBoxes);

        int vbOut = (int)ms.Position;
        ms.Write(s, (int)vb, (int)vSize);
        ms.Write(extraV.ToArray());
        uint newVSize = (uint)(ms.Position - vbOut);
        ms.Write(s, (int)(vb + vSize), (int)(ib - (vb + vSize)));                          // any gap, verbatim
        int ibOut = (int)ms.Position;
        ms.Write(s, (int)ib, (int)iSize);
        ms.Write(extraI.ToArray());
        uint newISize = (uint)(ms.Position - ibOut);
        ms.Write(s, (int)(ib + iSize), (int)(s.Length - (ib + iSize)));
        var o = ms.ToArray();

        void WriteAll(uint[] offsets) { foreach (var off in offsets) ms.Write(BitConverter.GetBytes(off)); }

        // ── file header ──────────────────────────────────────────────────────
        uint stack = (uint)(newMeshCount * SecondSkinWriter.DeclSize);
        if (!v6) W32(o, 0, SecondSkinWriter.MdlVersionV6);
        W32(o, 4, stack);
        W32(o, 8, (uint)(vbOut - FileHeaderSize) - stack);                                 // runtime size
        W16(o, 12, (ushort)newMeshCount);
        W16(o, 14, (ushort)mats.Count);
        W32(o, 16, (uint)vbOut); W32(o, 28, (uint)ibOut);
        W32(o, 40, newVSize); W32(o, 52, newISize);
        // One level of detail is left: the other slots point at nothing, as ModelLodTrimmer writes them.
        for (int l = 1; l < 3; l++)
            foreach (var f in new[] { 16, 28, 40, 52 }) W32(o, f + l * 4, 0);
        W16(o, countOut, (ushort)stringCount);
        W32(o, countOut + 4, (uint)strings.Length);

        // ── model header: the game culls by the radius and clip distances, so the larger of each ──
        BitConverter.TryWriteBytes(o.AsSpan(mhOut), Math.Max(src.Radius, add.Radius));
        W16(o, mhOut + 4, (ushort)newMeshCount);
        W16(o, mhOut + 6, (ushort)attrs.Count);
        W16(o, mhOut + 8, (ushort)subCursor);
        W16(o, mhOut + 10, (ushort)mats.Count);
        W16(o, mhOut + 12, (ushort)bones.Count);
        W16(o, mhOut + 14, (ushort)tables.Count);
        BitConverter.TryWriteBytes(o.AsSpan(mhOut + 28), Math.Max(src.ModelClip, add.ModelClip));
        BitConverter.TryWriteBytes(o.AsSpan(mhOut + 32), Math.Max(src.ShadowClip, add.ShadowClip));
        W16(o, mhOut + 44, checked((ushort)tables.Sum(t => (t.Length + 1) & ~1)));         // the bone tables' shared pool

        // ── levels of detail ─────────────────────────────────────────────────
        W16(o, lodOut + 2, (ushort)newMeshCount);
        W32(o, lodOut + 44, newVSize); W32(o, lodOut + 48, newISize);
        W32(o, lodOut + 52, (uint)vbOut); W32(o, lodOut + 56, (uint)ibOut);
        for (int l = 0; l < 3; l++)
            foreach (var f in l == 0 ? new[] { 12, 16, 20, 24 } : [0, 12, 16, 20, 24])
                if (U16(o, lodOut + l * LodSize + f) == meshCount) W16(o, lodOut + l * LodSize + f, (ushort)newMeshCount);
        return o;
    }

    private static ModelMaterialWriter.Refused Layout(string why) => new(ModelMaterialWriter.CodeLayout, why);

    private static ushort U16(byte[] b, int o) => BitConverter.ToUInt16(b, o);

    private static uint U32(byte[] b, int o) => BitConverter.ToUInt32(b, o);

    private static void W16(byte[] b, int o, ushort v) => BitConverter.TryWriteBytes(b.AsSpan(o), v);

    private static void W32(byte[] b, int o, uint v) => BitConverter.TryWriteBytes(b.AsSpan(o), v);
}
