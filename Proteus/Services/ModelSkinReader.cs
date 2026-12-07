using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.RegularExpressions;
using XivLiveMesh;

namespace Proteus.Services;

/// <summary>
/// A model as <see cref="XivLiveMesh"/> poses it: bind-pose vertices, their bone weights, and the triangles
/// the game is drawing with the model's shape keys applied.
/// <para/>
/// VERTEX ORDER IS <see cref="ModelPartReader.Read"/>'S, index for index: the same LOD0 meshes, skipped for
/// the same reasons, concatenated the same way. A point picked on the live character therefore names the
/// same vertices the brush's <see cref="MeshVolumeSolve"/> edits, with no mapping in between.
/// <para/>
/// Parts the game is hiding (<c>hiddenAttributes</c>) drop their TRIANGLES only: every vertex stays, in the same
/// order. With no hidden set the submesh table is not even read, so every other caller gets exactly what it always did.
/// </summary>
public static partial class ModelSkinReader
{
    /// <summary>Read a model, or null when it cannot be read (or every triangle of it is hidden).</summary>
    /// <param name="enabledShapes">Shape keys the game has on for this model; null or empty for none.</param>
    /// <param name="gamePath">The path the game asked for, used for the race the model was authored for.</param>
    /// <param name="hiddenAttributes">Attributes the game has switched off for this model: the triangles of LOD0
    /// submeshes that name one are left out (<see cref="SecondSkinWriter.IsHidden(IReadOnlyList{string}, uint, IReadOnlySet{string})"/>).
    /// Null or empty for none.</param>
    public static SkinnedMesh? Read(byte[] mdl, IReadOnlySet<string>? enabledShapes, string? gamePath,
                                    IReadOnlySet<string>? hiddenAttributes = null)
        => ReadCore(mdl, enabledShapes, gamePath, hiddenAttributes, wantMasks: false, out _, out _);

    /// <summary>
    /// As <see cref="Read(byte[], IReadOnlySet{string}?, string?, IReadOnlySet{string}?)"/>, also giving each output
    /// triangle's submesh attribute mask (0 for a triangle no submesh holds) and the file's attribute names, which the
    /// mask's bits index — so a caller can tell later which triangles a change of switches hides.
    /// </summary>
    internal static SkinnedMesh? Read(byte[] mdl, IReadOnlySet<string>? enabledShapes, string? gamePath,
                                      IReadOnlySet<string>? hiddenAttributes, out uint[] triangleMasks,
                                      out string[] attributeNames)
        => ReadCore(mdl, enabledShapes, gamePath, hiddenAttributes, wantMasks: true, out triangleMasks, out attributeNames);

    /// <summary>One flag per triangle: its submesh names an attribute in <paramref name="hidden"/>. Empty for none hidden.</summary>
    internal static bool[] HiddenTriangles(uint[] triangleMasks, IReadOnlyList<string> attributeNames, IReadOnlySet<string> hidden)
    {
        if (hidden.Count == 0) return [];
        var flags = new bool[triangleMasks.Length];
        for (int t = 0; t < flags.Length; t++)
            flags[t] = SecondSkinWriter.IsHidden(attributeNames, triangleMasks[t], hidden);
        return flags;
    }

    /// <summary>
    /// The attribute names a live model has switched off: those whose bit in its enabled-attribute mask is clear.
    /// <paramref name="attributes"/> is the model resource's name → bit map. A bit outside 0–31 and an empty name are
    /// never hidden. Without <paramref name="includeVariants"/>, IMC variant attributes
    /// (<see cref="SecondSkinWriter.IsVariantAttribute"/>) are left out.
    /// </summary>
    internal static HashSet<string> HiddenAttributes(uint enabledMask, IEnumerable<(string Name, int Index)> attributes,
                                                     bool includeVariants = true)
    {
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, index) in attributes)
        {
            if (index is < 0 or >= 32 || (enabledMask & (1u << index)) != 0 || string.IsNullOrEmpty(name)) continue;
            if (!includeVariants && SecondSkinWriter.IsVariantAttribute(name)) continue;
            hidden.Add(name);
        }
        return hidden;
    }

    private static SkinnedMesh? ReadCore(byte[] mdl, IReadOnlySet<string>? enabledShapes, string? gamePath,
                                         IReadOnlySet<string>? hiddenAttributes, bool wantMasks,
                                         out uint[] triangleMasks, out string[] attributeNames)
    {
        triangleMasks = [];
        attributeNames = [];
        SecondSkinWriter.Source src;
        try { src = SecondSkinWriter.Parse(mdl); }
        catch { return null; }

        bool filter = hiddenAttributes is { Count: > 0 };
        bool scan = wantMasks || filter;
        var masks = wantMasks ? new List<uint>() : null;
        var ranges = scan ? new List<(uint From, uint To, uint Mask)>() : null;

        var s = src.S;
        var positions = new List<Vector3>();
        var boneIdx = new List<ushort>();
        var boneW = new List<float>();
        var tris = new List<int>();
        var baseTris = new List<int>();
        var triMats = new List<ushort>();
        Span<float> tmp = stackalloc float[4];

        // Shape edits keyed by absolute index-buffer slot, for the enabled shapes only.
        var rewire = new Dictionary<long, ushort>();
        if (enabledShapes is { Count: > 0 })
            foreach (var (name, entries) in src.Shapes)
            {
                if (!enabledShapes.Contains(name)) continue;
                foreach (var entry in entries)
                foreach (var (b, replace) in entry.Values)
                    rewire[entry.MeshIndexOffset + (long)b] = replace;
            }

        int end = Math.Min(src.Lod0MeshIndex + src.Lod0MeshCount, src.MeshCount);
        for (int m = src.Lod0MeshIndex; m < end; m++)
        {
            int mo = src.MeshStart + m * 36;
            if (mo + 36 > s.Length) break;

            ushort vc = BitConverter.ToUInt16(s, mo);
            if (vc == 0) continue;                                     // same skips as ModelPartReader.Read

            var decl = m < src.Decls.Length ? src.Decls[m] : [];
            SecondSkinWriter.VElem? posEl = null, wEl = null, iEl = null;
            foreach (var el in decl)
            {
                if (el.Usage == SecondSkinWriter.UsePosition) posEl = el;
                else if (el.Usage == SecondSkinWriter.UseBlendWeight) wEl ??= el;
                else if (el.Usage == SecondSkinWriter.UseBlendIndices) iEl ??= el;
            }
            if (posEl is not { } pe) continue;

            uint[] vbo =
            {
                BitConverter.ToUInt32(s, mo + 20), BitConverter.ToUInt32(s, mo + 24),
                BitConverter.ToUInt32(s, mo + 28),
            };
            byte[] bs = { s[mo + 32], s[mo + 33], s[mo + 34] };
            if (pe.Stream > 2 || bs[pe.Stream] == 0) continue;

            ushort meshBoneTbl = BitConverter.ToUInt16(s, mo + 14);
            var boneTbl = meshBoneTbl < src.BoneTables.Length ? src.BoneTables[meshBoneTbl] : [];
            bool weighted = wEl is { } we && iEl is { } ie && we.Stream <= 2 && ie.Stream <= 2
                            && bs[we.Stream] != 0 && bs[ie.Stream] != 0;
            int nInf = weighted && wEl!.Value.Type == 17 ? 8 : 4;

            int baseVertex = positions.Count;
            bool ok = true;
            for (int k = 0; k < vc; k++)
            {
                int pa = (int)(src.Vb + vbo[pe.Stream]) + k * bs[pe.Stream] + pe.Offset;
                if (pa < 0 || pa + 16 > s.Length) { ok = false; break; }
                SecondSkinWriter.ReadTyped(s, pa, pe.Type, tmp);
                positions.Add(new Vector3(tmp[0], tmp[1], tmp[2]));

                int written = 0;
                if (weighted)
                {
                    var w = wEl!.Value;
                    var ix = iEl!.Value;
                    int wa = (int)(src.Vb + vbo[w.Stream]) + k * bs[w.Stream] + w.Offset;
                    int ia = (int)(src.Vb + vbo[ix.Stream]) + k * bs[ix.Stream] + ix.Offset;
                    if (wa >= 0 && ia >= 0 && wa + nInf <= s.Length && ia + nInf <= s.Length)
                        for (int q = 0; q < nInf && written < SkinnedMesh.MaxInfluences; q++)
                        {
                            float f = s[wa + q] / 255f;
                            int local = s[ia + q];
                            if (f <= 0f || local >= boneTbl.Length || boneTbl[local] >= src.BoneNames.Length) continue;
                            boneIdx.Add(boneTbl[local]);
                            boneW.Add(f);
                            written++;
                        }
                }
                for (; written < SkinnedMesh.MaxInfluences; written++) { boneIdx.Add(0); boneW.Add(0f); }
            }
            if (!ok)
            {
                positions.RemoveRange(baseVertex, positions.Count - baseVertex);
                boneIdx.RemoveRange(baseVertex * SkinnedMesh.MaxInfluences, boneIdx.Count - baseVertex * SkinnedMesh.MaxInfluences);
                boneW.RemoveRange(baseVertex * SkinnedMesh.MaxInfluences, boneW.Count - baseVertex * SkinnedMesh.MaxInfluences);
                continue;
            }

            ushort matIdx = BitConverter.ToUInt16(s, mo + 8);
            uint ic = BitConverter.ToUInt32(s, mo + 4), start = BitConverter.ToUInt32(s, mo + 16);

            // Which submesh each index slot belongs to, for the hidden filter and the masks: absolute index ranges,
            // read the way TryReadLod0Geometry reads them, bounded by the file's own submesh count, then walked in
            // step with the ascending slots below. Skipped entirely when neither is wanted.
            int rp = 0;
            if (ranges != null)
            {
                ranges.Clear();
                ushort subIdx = BitConverter.ToUInt16(s, mo + 10), subCount = BitConverter.ToUInt16(s, mo + 12);
                for (int su = 0; su < subCount; su++)
                {
                    if (subIdx + su >= src.SubmeshCount) break;
                    int ss = src.SubmeshStart + (subIdx + su) * 16;
                    if (ss + 16 > s.Length) break;
                    uint so = BitConverter.ToUInt32(s, ss), cnt = BitConverter.ToUInt32(s, ss + 4);
                    ranges.Add((so, so + cnt, BitConverter.ToUInt32(s, ss + 8)));
                }
                ranges.Sort((x, y) => x.From.CompareTo(y.From));
            }

            for (uint t = 0; t + 2 < ic; t += 3)
            {
                uint mask = 0;
                if (ranges != null)
                {
                    uint slotAt = start + t;
                    while (rp < ranges.Count && ranges[rp].To <= slotAt) rp++;
                    // Overlapping (malformed) ranges: the earliest-starting one still covering the slot answers.
                    for (int q = rp; q < ranges.Count && ranges[q].From <= slotAt; q++)
                        if (ranges[q].To > slotAt) { mask = ranges[q].Mask; break; }
                    if (filter && SecondSkinWriter.IsHidden(src.AttrNames, mask, hiddenAttributes!)) continue;
                }
                int at = (int)(src.Ib + (start + t) * 2);
                if (at < 0 || at + 6 > s.Length) break;
                int a = BitConverter.ToUInt16(s, at), b = BitConverter.ToUInt16(s, at + 2), c = BitConverter.ToUInt16(s, at + 4);
                if (a >= vc || b >= vc || c >= vc) continue;

                long slot = start + t;
                int sa = rewire.TryGetValue(slot, out var ra) && ra < vc ? ra : a;
                int sb = rewire.TryGetValue(slot + 1, out var rb) && rb < vc ? rb : b;
                int sc = rewire.TryGetValue(slot + 2, out var rc) && rc < vc ? rc : c;
                tris.Add(baseVertex + sa); tris.Add(baseVertex + sb); tris.Add(baseVertex + sc);
                baseTris.Add(baseVertex + a); baseTris.Add(baseVertex + b); baseTris.Add(baseVertex + c);
                triMats.Add(matIdx);
                masks?.Add(mask);
            }
        }

        if (tris.Count == 0) return null;
        var mesh = new SkinnedMesh
        {
            Positions = positions.ToArray(),
            Triangles = tris.ToArray(),
            BaseTriangles = baseTris.ToArray(),
            MaterialNames = [.. src.MatNames],
            TriangleMaterials = triMats.ToArray(),
            BoneNames = src.BoneNames,
            BoneIndices = boneIdx.ToArray(),
            BoneWeights = boneW.ToArray(),
            GenderRace = RaceOf(gamePath),
        };
        mesh.Validate();
        if (masks != null)
        {
            triangleMasks = masks.ToArray();
            attributeNames = src.AttrNames;
        }
        return mesh;
    }

    /// <summary>The cXXXX race code in a game path as a number (c0201 → 201), or 0 when it has none.</summary>
    public static ushort RaceOf(string? path)
    {
        if (string.IsNullOrEmpty(path)) return 0;
        var match = RaceCode().Match(path);
        return match.Success ? ushort.Parse(match.Groups[1].Value) : (ushort)0;
    }

    // A 'c' and four digits not preceded by a letter, so "chara" and "acc0101" do not match.
    [GeneratedRegex(@"(?<![a-z])c(\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex RaceCode();
}
