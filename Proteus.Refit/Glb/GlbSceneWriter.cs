using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin.Services;
using Proteus.Services;
using Proteus.Services.Bulge;
using SharpGLTF.Materials;
using SharpGLTF.Memory;

namespace Proteus.Refit.Glb;

/// <summary>
/// The chosen models' LOD0 geometry, in bind pose, with one glTF material per pack material and gear item: positions, normals and
/// the first UV set only (no joints, weights, morphs or vertex colours). This stage decides what to draw; how it is
/// stored (quantized attributes, 16-bit indices) is <see cref="GlbMeshEncoder"/>'s. Every name and extra is stripped
/// afterwards, whatever the toolkit filled in, and the generator is a neutral string. A dyeable material also gets its
/// <c>SOLONA_dye</c> rest and mask images, listed in the root extension (<see cref="GlbDyeExtension"/>) with the gear item
/// (<see cref="GlbGearItem"/>) that drew it, so the site can dye each item on its own (KAN-42).
/// </summary>
internal static class GlbSceneWriter
{
    internal const string Generator = "solona.art glb";

    private readonly record struct TriangleKey(string Material, Vector3 A, Vector3 B, Vector3 C);

    /// <summary>
    /// A (glTF material, gear item)'s dye, from the first pack material that drew triangles on it. A content-equal builder (same maps
    /// and factors) whose dye differs, or that has none, marks it <see cref="Conflict"/>: no entry, since a mask must never
    /// tint another material's triangles.
    /// </summary>
    private sealed class DyeSlot(GlbDyeMaps? dye)
    {
        public GlbDyeMaps? Dye { get; } = dye;
        public bool Conflict { get; set; }
    }

    /// <summary>The finished GLB bytes. Throws <see cref="GlbRefusal"/> (<c>no-geometry</c>) when no triangle survives.</summary>
    public static byte[] Build(GlbPackView view, TextureLoader loader, IDataManager data, int maxTexture, GlbLimits limits)
        => Build(view, loader, data, maxTexture, limits, dye: true, out _);

    /// <summary>
    /// The finished GLB bytes, with <c>SOLONA_dye</c> pictures for dyeable materials unless <paramref name="dye"/> is
    /// false; <paramref name="dyeLeftOut"/> counts the dyeable materials left out over the dye budget.
    /// </summary>
    public static byte[] Build(GlbPackView view, TextureLoader loader, IDataManager data, int maxTexture, GlbLimits limits,
                               bool dye, out int dyeLeftOut)
    {
        var edits = ContentImcEdits.From(view.Contents);
        var attributeGroups = ContentImportService.AttributeGroups(view.Contents);
        var budget = new GlbBakeBudget(limits, dye);
        var slots = new Dictionary<(MaterialBuilder Material, GlbGearItem? Item), DyeSlot>(GroupKey.Comparer);
        var baked = new Dictionary<string, BakedMaterial>(StringComparer.OrdinalIgnoreCase);
        var builders = new Dictionary<BakedMaterial, MaterialBuilder>(ReferenceEqualityComparer.Instance);
        var geometry = new GlbGeometry();
        int emitted = 0, garment = 0;

        for (int index = 0; index < view.Models.Count; index++)
        {
            var model = view.Models[index];
            var item = GlbGearItem.Of(model);
            if (view.ReadGameFile(model.GamePath, keep: false) is not { } mdl) continue;
            try
            {
                if (limits.ModelFault?.Invoke(index) is { } fault) throw fault;
                var matNames = SecondSkinWriter.MaterialNames(mdl);
                var attrNames = SecondSkinWriter.AttributeNames(mdl);
                // Parts shown as the pack's default options show them (an Imc group's default ticks, an option's edit).
                var hidden = ContentImcVisibility.For(attributeGroups, edits, model.GamePath, null, attrNames,
                                                      view.Defaults.Selection, (_, _) => null).Hidden;
                var genital = limits.SkipGenitalRule ? [] : GenitalTriangles(mdl, matNames);
                var names = matNames.Distinct(StringComparer.Ordinal).Take(limits.MaxMaterialsPerModel).ToList();
                view.ChooseVariant(model, names, edits);

                foreach (var name in names)
                {
                    var material = GlbMaterialBaker.BodyNamespace(name);
                    if (material?.Kind == GlbMaterialKind.Omit) continue;
                    if (material == null)
                    {
                        var path = view.MaterialPath(model, name, edits);
                        string key = path ?? "\0" + name;
                        if (!baked.TryGetValue(key, out material))
                            baked[key] = material = GlbMaterialBaker.Bake(path, p => view.ReadGameFile(p), loader, data, budget,
                                                                          maxTexture, limits, item);
                    }
                    if (!SecondSkinWriter.TryReadLod0Geometry(mdl, out var pos, out var uv, out var tri, out _, out var nrm,
                                                               skinOnly: false, keepMaterial: n => n == name,
                                                               hiddenAttributes: hidden))
                        continue;
                    if (!builders.TryGetValue(material, out var builder))
                        builders[material] = builder = ToBuilder(material);
                    int added = Emit(geometry, builder, item, name, pos, uv, tri, nrm, genital);
                    if (added > 0)
                    {
                        // An item's dye is charged where its (material, item) slot is first made: the item that baked it
                        // was charged at bake time (a free hit here); another item drawing the same bake is charged now,
                        // and refused it gets no dye, so its triangles show the undyed bake with no entry. A refused slot
                        // may later also be marked Conflict by the check below; harmless, it still gives no entry.
                        if (!slots.TryGetValue((builder, item), out var slot))
                            slots[(builder, item)] = new DyeSlot(material.Dye is { } d && budget.TakeDyeTexels(d.ChargeKey, d.Texels, item)
                                                                     ? d : null);
                        else if (!(slot.Dye == null ? material.Dye == null : slot.Dye.SameAs(material.Dye))) slot.Conflict = true;
                    }
                    emitted += added;
                    if (material.Kind != GlbMaterialKind.Mannequin) garment += added;
                }
            }
            catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or InvalidDataException
                                          or EndOfStreamException or OverflowException or FormatException)
            {
                // One unreadable model is skipped; the rest of the garment still shows.
            }
        }

        // Mannequin skin alone is a body, not a garment: never published on its own.
        if (emitted == 0 || (garment == 0 && !limits.AllowSkinOnlyScene)) throw new GlbRefusal(GlbRefusal.NoGeometry);
        if (limits.SceneFault?.Invoke() is { } sceneFault) throw sceneFault;

        var gltf = SharpGLTF.Schema2.ModelRoot.CreateModel();
        var bounds = GlbMeshEncoder.Write(gltf, geometry, limits.FloatGeometry, out var groupMaterial);

        // Dye pictures: two images per dyed glTF material, created after every material's own (UseImage dedupes those;
        // CreateImage never does), so rest ≠ mask, each belongs to one entry and none is a texture source.
        var entries = new List<GlbDyeEntry>();
        for (int g = 0; g < geometry.Groups.Count; g++)
        {
            var group = geometry.Groups[g];
            if (!slots.TryGetValue((group.Material, group.Item), out var slot) || slot.Conflict || slot.Dye is not { } maps)
                continue;
            var rest = gltf.CreateImage();
            rest.Content = new MemoryImage(maps.Rest);
            var mask = gltf.CreateImage();
            mask.Content = new MemoryImage(maps.Mask);
            entries.Add(new GlbDyeEntry(groupMaterial[g], rest.LogicalIndex, mask.LogicalIndex, maps.Channels, group.Item));
        }

        Scrub(gltf);
        using var mem = new MemoryStream();
        gltf.WriteGLB(mem);
        dyeLeftOut = budget.DyeLeftOut;
        return GlbBoundsPatch.Apply(mem.ToArray(), bounds, root => GlbDyeExtension.Write(root, entries));
    }

    /// <summary>
    /// The triangles of a penis inside a skin submesh (<see cref="GenitalParts"/> rules b and c), read over the model's
    /// body-namespace parts only so garment cloth at the crotch is never judged. Keyed on material and corner positions,
    /// which both readers take from the same vertex stream. Empty without skinning or a crotch.
    /// </summary>
    private static HashSet<TriangleKey> GenitalTriangles(byte[] mdl, IReadOnlyList<string> matNames)
    {
        var result = new HashSet<TriangleKey>();
        if (!matNames.Any(n => GlbMaterialBaker.BodyNamespace(n)?.Kind == GlbMaterialKind.Mannequin)) return result;
        if (ModelPartReader.Read(mdl) is not { } parts || ModelSkinReader.Read(mdl, null, null) is not { } skin
            || skin.VertexCount * 3 != parts.Positions.Length) return result;

        var body = new ModelParts
        {
            Positions = parts.Positions,
            Normals = parts.Normals,
            MeshSpans = parts.MeshSpans,
            Parts = parts.Parts.Where(p => GlbMaterialBaker.BodyNamespace(p.Material) != null).ToList(),
            AttributeNames = parts.AttributeNames,
            Min = parts.Min,
            Max = parts.Max,
            ShatteredSubmeshes = parts.ShatteredSubmeshes,
        };
        if (body.Parts.Count == 0 || GenitalParts.Read(body, skin) is not { } reading) return result;

        foreach (var g in reading.Genitals.Where(g => g.Rule is "b" or "c"))
            foreach (int t in g.Triangles)
            {
                if (t * 3 + 2 >= g.Part.Triangles.Length) continue;
                result.Add(Key(g.Part.Material, GenitalParts.At(parts, g.Part.Triangles[t * 3]),
                               GenitalParts.At(parts, g.Part.Triangles[t * 3 + 1]),
                               GenitalParts.At(parts, g.Part.Triangles[t * 3 + 2])));
            }
        return result;
    }

    /// <summary>An unordered corner set: the same triangle keys alike however its corners are listed.</summary>
    private static TriangleKey Key(string material, Vector3 a, Vector3 b, Vector3 c)
    {
        static int Cmp(Vector3 x, Vector3 y) => x.X != y.X ? x.X.CompareTo(y.X) : x.Y != y.Y ? x.Y.CompareTo(y.Y) : x.Z.CompareTo(y.Z);
        if (Cmp(a, b) > 0) (a, b) = (b, a);
        if (Cmp(b, c) > 0) (b, c) = (c, b);
        if (Cmp(a, b) > 0) (a, b) = (b, a);
        return new TriangleKey(material.TrimStart('/'), a, b, c);
    }

    /// <summary>
    /// One material's triangles into the geometry: genital, non-finite and zero-area triangles dropped, zero normals
    /// rebuilt from the faces, and the winding flipped when fewer than half the faces agree with the stored normals.
    /// Returns how many triangles were added.
    /// </summary>
    private static int Emit(GlbGeometry geometry, MaterialBuilder builder, GlbGearItem? item, string material, float[] pos,
                            float[] uv, int[] tri, float[] nrm, HashSet<TriangleKey> genital)
    {
        Vector3 P(int v) => new(pos[v * 3], pos[v * 3 + 1], pos[v * 3 + 2]);
        Vector2 T(int v) => new(uv[v * 2], uv[v * 2 + 1]);
        Vector3 N(int v) => v * 3 + 2 < nrm.Length ? new(nrm[v * 3], nrm[v * 3 + 1], nrm[v * 3 + 2]) : Vector3.Zero;
        static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

        var kept = new List<(int A, int B, int C, Vector3 Face)>();
        for (int i = 0; i + 2 < tri.Length; i += 3)
        {
            int a = tri[i], b = tri[i + 1], c = tri[i + 2];
            var pa = P(a); var pb = P(b); var pc = P(c);
            if (!Finite(pa) || !Finite(pb) || !Finite(pc)) continue;
            var ta = T(a); var tb = T(b); var tc = T(c);
            if (!float.IsFinite(ta.X + ta.Y + tb.X + tb.Y + tc.X + tc.Y)) continue;
            var face = Vector3.Cross(pb - pa, pc - pa);
            if (face.Length() < 1e-12f) continue;
            if (genital.Count > 0 && genital.Contains(Key(material, pa, pb, pc))) continue;
            kept.Add((a, b, c, face));
        }
        if (kept.Count == 0) return 0;

        // Normals: the stored ones, rebuilt from the area-weighted faces where a vertex has none.
        var normals = new Dictionary<int, Vector3>();
        var rebuilt = new Dictionary<int, Vector3>();
        foreach (var (a, b, c, face) in kept)
            foreach (int v in new[] { a, b, c })
            {
                var n = N(v);
                if (Finite(n) && n.LengthSquared() > 1e-12f) normals[v] = Vector3.Normalize(n);
                else rebuilt[v] = rebuilt.GetValueOrDefault(v) + face;
            }
        foreach (var (v, sum) in rebuilt)
            normals[v] = sum.LengthSquared() > 0f ? Vector3.Normalize(sum) : Vector3.UnitY;

        int agree = kept.Count(t => Vector3.Dot(t.Face, normals[t.A] + normals[t.B] + normals[t.C]) > 0f);
        bool flip = agree * 2 < kept.Count;

        GlbCorner V(int v) => new(P(v), normals[v], T(v));
        var corners = geometry.For(builder, item);
        foreach (var (a, b, c, _) in kept)
        {
            corners.Add(V(a));
            if (flip) { corners.Add(V(c)); corners.Add(V(b)); }
            else { corners.Add(V(b)); corners.Add(V(c)); }
        }
        return kept.Count;
    }

    private static MaterialBuilder ToBuilder(BakedMaterial m)
    {
        static ImageBuilder Image(byte[] png) => ImageBuilder.From(new MemoryImage(png));
        var b = new MaterialBuilder().WithMetallicRoughnessShader().WithDoubleSide(m.DoubleSided);
        b.WithAlpha(m.Alpha switch
        {
            GlbAlpha.Mask => SharpGLTF.Materials.AlphaMode.MASK,
            GlbAlpha.Blend => SharpGLTF.Materials.AlphaMode.BLEND,
            _ => SharpGLTF.Materials.AlphaMode.OPAQUE,
        }, m.Cutoff);
        if (m.BaseColor != null) b.WithBaseColor(Image(m.BaseColor), m.BaseFactor);
        else b.WithBaseColor(m.BaseFactor);
        if (m.MetallicRoughness != null) b.WithMetallicRoughness(Image(m.MetallicRoughness), m.Metallic, m.Roughness);
        else b.WithMetallicRoughness(m.Metallic, m.Roughness);
        if (m.Normal != null) b.WithNormal(Image(m.Normal));
        if (m.Emissive != null) b.WithEmissive(Image(m.Emissive), m.EmissiveFactor, m.EmissiveStrength);
        else if (m.EmissiveFactor != Vector3.Zero) b.WithEmissive(m.EmissiveFactor, m.EmissiveStrength);
        return b;
    }

    /// <summary>No names, no extras, no copyright, a neutral generator: nothing the toolkit filled in survives.</summary>
    internal static void Scrub(SharpGLTF.Schema2.ModelRoot gltf)
    {
        foreach (var x in gltf.LogicalScenes) { x.Name = null; x.Extras = null; }
        foreach (var x in gltf.LogicalNodes) { x.Name = null; x.Extras = null; }
        foreach (var x in gltf.LogicalMeshes) { x.Name = null; x.Extras = null; }
        foreach (var x in gltf.LogicalMaterials) { x.Name = null; x.Extras = null; }
        foreach (var x in gltf.LogicalImages) { x.Name = null; x.Extras = null; }
        foreach (var x in gltf.LogicalTextures) { x.Name = null; x.Extras = null; }
        foreach (var x in gltf.LogicalTextureSamplers) { x.Name = null; x.Extras = null; }
        foreach (var x in gltf.LogicalAccessors) { x.Name = null; x.Extras = null; }
        foreach (var x in gltf.LogicalBufferViews) { x.Name = null; x.Extras = null; }
        foreach (var x in gltf.LogicalBuffers) { x.Name = null; x.Extras = null; }
        gltf.Extras = null;
        gltf.Asset.Extras = null;
        gltf.Asset.Copyright = null;
        gltf.Asset.Generator = Generator;
    }
}
