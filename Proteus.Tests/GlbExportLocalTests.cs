extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Services;
using Proteus.Services.Bulge;
using Proteus.Services.Matcap;
using Xunit;
using Xunit.Abstractions;
using static Proteus.Tests.GlbFixtures;
using GlbAlpha = RefitCli::Proteus.Refit.Glb.GlbAlpha;
using GlbBakeBudget = RefitCli::Proteus.Refit.Glb.GlbBakeBudget;
using GlbMaterialKind = RefitCli::Proteus.Refit.Glb.GlbMaterialKind;
using GlbLimits = RefitCli::Proteus.Refit.Glb.GlbLimits;
using GlbMaterialBaker = RefitCli::Proteus.Refit.Glb.GlbMaterialBaker;
using GlbPackView = RefitCli::Proteus.Refit.Glb.GlbPackView;

namespace Proteus.Tests;

/// <summary>The <c>--glb</c> exporter on the owner's real packs (skipped elsewhere).</summary>
[Trait("Speed", "Slow")]
public sealed class GlbExportLocalTests(ITestOutputHelper output) : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("proteus-glb-local-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* temp */ }
    }

    private static readonly string[] Packs = [LocalData.DeiGratiaPack, LocalData.StarlightLingeriePack];

    private static readonly GlbLimits NoDyeBudget = GlbLimits.Default with { MaxDyeTexels = 0 };

    private Result Export(string need, GlbLimits limits)
    {
        var r = Run(LocalData.Path(need), Path.Combine(dir, Guid.NewGuid().ToString("N") + ".glb"), limits);
        Assert.True(r.Code == 0, r.Stdout + r.Stderr);
        return r;
    }

    private Result Export(string need, params string[] extra)
    {
        var r = Run(LocalData.Path(need), Path.Combine(dir, Guid.NewGuid().ToString("N") + ".glb"), extra);
        Assert.True(r.Code == 0, r.Stdout + r.Stderr);
        output.WriteLine($"{Path.GetFileName(LocalData.Path(need))}: {new FileInfo(r.Out).Length / 1024} KiB, {r.Glb.TriangleCount} triangles, {r.Glb.ImageCount} images");
        return r;
    }

    // [AC-glb-export-1] [AC-glb-export-7] [AC-glb-export-8] [EDGE-glb-export-29]
    [LocalDataFact(LocalData.DeiGratiaPack, LocalData.StarlightLingeriePack)]
    public void GlbLocal_RealPack_ValidAndClean()
    {
        foreach (var need in Packs)
        {
            var r = Export(need);   // exit 0 also proves no game-data read was recorded (EDGE-29)
            var model = SharpGLTF.Schema2.ModelRoot.ParseGLB(File.ReadAllBytes(r.Out));
            Assert.NotEmpty(model.LogicalMeshes);
            var keys = r.Glb.Keys().ToList();
            Assert.DoesNotContain("name", keys);
            Assert.DoesNotContain("extras", keys);
            Assert.DoesNotContain("uri", keys);
            Assert.All(r.Glb.Primitives, p => Assert.Subset(new HashSet<string> { "POSITION", "NORMAL", "TEXCOORD_0" },
                                                             p.GetProperty("attributes").EnumerateObject().Select(a => a.Name).ToHashSet()));
            foreach (var k in new[] { "skins", "animations", "cameras" }) Assert.False(r.Glb.Root.TryGetProperty(k, out _));
        }
    }

    // [EDGE-glb-export-22]
    [LocalDataFact(LocalData.DeiGratiaPack, LocalData.StarlightLingeriePack)]
    public void GlbLocal_RealPack_WindingAgrees()
    {
        foreach (var need in new[] { LocalData.DeiGratiaPack, LocalData.StarlightLingeriePack })
        {
            var glb = Export(need).Glb;
            foreach (var p in glb.Primitives)
            {
                var pos = glb.Positions(p);
                var nrm = glb.Normals(p);
                var idx = glb.Indices(p);
                int agree = 0;
                for (int i = 0; i < idx.Length; i += 3)
                {
                    var face = Vector3.Cross(pos[idx[i + 1]] - pos[idx[i]], pos[idx[i + 2]] - pos[idx[i]]);
                    if (Vector3.Dot(face, nrm[idx[i]] + nrm[idx[i + 1]] + nrm[idx[i + 2]]) > 0) agree++;
                }
                Assert.True(agree * 10 >= idx.Length / 3 * 9, $"{agree} of {idx.Length / 3} agree");
            }
        }
    }

    // [AC-glb-export-6]
    [LocalDataFact(LocalData.DeiGratiaPack, LocalData.StarlightLingeriePack)]
    public void GlbLocal_RealPack_TexturesCapped()
    {
        foreach (var need in new[] { LocalData.DeiGratiaPack, LocalData.StarlightLingeriePack })
        {
            var glb = Export(need, "--max-texture", "512").Glb;
            for (int i = 0; i < glb.ImageCount; i++)
                Assert.True(Math.Max(glb.Image(i).Width, glb.Image(i).Height) <= 512);
            var alpha = glb.Materials.Select(m => m.TryGetProperty("alphaMode", out var a) ? a.GetString() : "OPAQUE").ToList();
            output.WriteLine("alpha modes: " + string.Join(", ", alpha.GroupBy(a => a).Select(g => $"{g.Key} {g.Count()}")));
        }
    }

    // [AC-glb-export-4]
    [LocalDataFact(LocalData.DeiGratiaPack, LocalData.StarlightLingeriePack)]
    public void GlbLocal_BaseColourOnRowLerps()
    {
        var loader = new TextureLoader(Substitute.For<IDataManager>(), Substitute.For<IPluginLog>());
        int checkedMaterials = 0;
        foreach (var need in new[] { LocalData.DeiGratiaPack, LocalData.StarlightLingeriePack })
        {
            using var view = GlbPackView.Open(LocalData.Path(need), null, GlbLimits.Default);
            var edits = ContentImcEdits.From(view.Contents);
            foreach (var model in view.Models)
            {
                if (view.ReadGameFile(model.GamePath) is not { } mdl) continue;
                foreach (var name in SecondSkinWriter.MaterialNames(mdl).Distinct())
                {
                    if (view.MaterialPath(model, name, edits) is not { } path || view.ReadGameFile(path) is not { } mtrl) continue;
                    var header = MatcapMaterial.ReadHeader(mtrl);
                    var paths = TextureLoader.ParseMtrlBytes(mtrl);
                    var table = GearMaterialWriter.ReadTable(mtrl);
                    if (header?.Shader != "character.shpk" || table == null || paths.Diffuse != null || paths.Index == null
                        || view.ReadGameFile(paths.Index) is not { } idBytes || loader.LoadTexBytesAsRgba(idBytes, "id") is not { } id)
                        continue;
                    var baked = GlbMaterialBaker.Bake(path, p => view.ReadGameFile(p), loader, Substitute.For<IDataManager>(),
                                                      new GlbBakeBudget(GlbLimits.Default), 4096, GlbLimits.Default);
                    if (baked.BaseColor == null) continue;
                    var img = StbImageSharp.ImageResult.FromMemory(baked.BaseColor, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
                    var idFit = img.Width == id.width && img.Height == id.height ? id.rgba
                              : TextureLoader.Resample(id.rgba, id.width, id.height, img.Width, img.Height, ResampleFilter.Nearest);
                    var rng = new Random(7);
                    for (int s = 0; s < 1000; s++)
                    {
                        int p = rng.Next(img.Width * img.Height);
                        int pair = ContentIndexTexture.RowOf(idFit[p * 4]);
                        var a = table[(pair - 1) * 2].Diffuse;
                        var b = table[(pair - 1) * 2 + 1].Diffuse;
                        bool near = Enumerable.Range(0, 256).Any(k =>
                        {
                            var c = Vector3.Lerp(b, a, k / 255f);
                            return Math.Abs(GlbMaterialBaker.ToSrgb8(c.X) - img.Data[p * 4]) <= 3
                                && Math.Abs(GlbMaterialBaker.ToSrgb8(c.Y) - img.Data[p * 4 + 1]) <= 3
                                && Math.Abs(GlbMaterialBaker.ToSrgb8(c.Z) - img.Data[p * 4 + 2]) <= 3;
                        });
                        Assert.True(near, $"texel {p} of a material is off its pair {pair}'s rows");
                    }
                    checkedMaterials++;
                }
            }
        }
        output.WriteLine($"{checkedMaterials} materials checked");
        Assert.True(checkedMaterials > 0);
    }

    // [AC-glb-export-4]
    [LocalDataFact(LocalData.DeiGratiaPack, LocalData.StarlightLingeriePack)]
    public void GlbLocal_BinormalHandedness()
    {
        long agree = 0, total = 0;
        foreach (var need in new[] { LocalData.DeiGratiaPack, LocalData.StarlightLingeriePack })
        {
            using var view = GlbPackView.Open(LocalData.Path(need), null, GlbLimits.Default);
            foreach (var model in view.Models)
                if (view.ReadGameFile(model.GamePath) is { } mdl)
                {
                    var (a, t) = MeasureBinormals(mdl);
                    agree += a;
                    total += t;
                }
        }
        Assert.True(total > 0, "no binormals read");
        double share = (double)agree / total;
        output.WriteLine($"stored binormal agrees with +dP/dv at {agree} of {total} vertices ({share:P1})");
        if (share >= 0.9) Assert.True(GlbMaterialBaker.FlipNormalGreen, $"measured {share:P1} agreement: green must be flipped");
        else if (share <= 0.1) Assert.False(GlbMaterialBaker.FlipNormalGreen, $"measured {share:P1} agreement: green must be kept");
        else Assert.Fail($"inconclusive: {share:P1} of vertices agree");
    }

    /// <summary>Per LOD0 vertex with a stored binormal (usage 6): does it point along +dP/dv from the UVs (V down)?</summary>
    private static (long Agree, long Total) MeasureBinormals(byte[] mdl)
    {
        var src = SecondSkinWriter.Parse(mdl);
        var s = src.S;
        long agree = 0, total = 0;
        Span<float> tmp = stackalloc float[4];
        int end = Math.Min(src.Lod0MeshIndex + src.Lod0MeshCount, src.MeshCount);
        for (int m = src.Lod0MeshIndex; m < end; m++)
        {
            int mo = src.MeshStart + m * 36;
            int vc = BitConverter.ToUInt16(s, mo);
            uint ic = BitConverter.ToUInt32(s, mo + 4), start = BitConverter.ToUInt32(s, mo + 16);
            var decl = m < src.Decls.Length ? src.Decls[m] : [];
            SecondSkinWriter.VElem? pe = null, ue = null, be = null;
            foreach (var el in decl)
            {
                if (el.Usage == 0) pe ??= el;
                else if (el.Usage == 4 && el.UsageIndex == 0) ue ??= el;
                else if (el.Usage == 6) be ??= el;
            }
            if (pe is not { } p || ue is not { } u || be is not { } b) continue;
            int Addr(SecondSkinWriter.VElem e, int k)
                => src.Vb + (int)BitConverter.ToUInt32(s, mo + 20 + e.Stream * 4) + k * s[mo + 32 + e.Stream] + e.Offset;
            var pos = new Vector3[vc];
            var uv = new Vector2[vc];
            var bin = new Vector3[vc];
            for (int k = 0; k < vc; k++)
            {
                SecondSkinWriter.ReadTyped(s, Addr(p, k), p.Type, tmp); pos[k] = new(tmp[0], tmp[1], tmp[2]);
                SecondSkinWriter.ReadTyped(s, Addr(u, k), u.Type, tmp); uv[k] = new(tmp[0], tmp[1]);
                SecondSkinWriter.ReadTyped(s, Addr(b, k), b.Type, tmp);
                bin[k] = b.Type == 8 ? new(tmp[0] * 2 - 1, tmp[1] * 2 - 1, tmp[2] * 2 - 1) : new(tmp[0], tmp[1], tmp[2]);
            }
            var dpdv = new Vector3[vc];
            for (uint i = 0; i + 2 < ic; i += 3)
            {
                int at = src.Ib + (int)(start + i) * 2;
                int i0 = BitConverter.ToUInt16(s, at), i1 = BitConverter.ToUInt16(s, at + 2), i2 = BitConverter.ToUInt16(s, at + 4);
                if (i0 >= vc || i1 >= vc || i2 >= vc) continue;
                var e1 = pos[i1] - pos[i0];
                var e2 = pos[i2] - pos[i0];
                var d1 = uv[i1] - uv[i0];
                var d2 = uv[i2] - uv[i0];
                float det = d1.X * d2.Y - d2.X * d1.Y;
                if (MathF.Abs(det) < 1e-12f) continue;
                var v = (e2 * d1.X - e1 * d2.X) / det;
                dpdv[i0] += v; dpdv[i1] += v; dpdv[i2] += v;
            }
            for (int k = 0; k < vc; k++)
            {
                if (dpdv[k].LengthSquared() < 1e-20f || bin[k].LengthSquared() < 1e-6f) continue;
                total++;
                if (Vector3.Dot(dpdv[k], bin[k]) > 0) agree++;
            }
        }
        return (agree, total);
    }

    // [EDGE-glb-export-30]
    [LocalDataFact(LocalData.BeachBriefsPack)]
    public void GlbLocal_BeachBriefs_NoGenitals()
    {
        // Its default options hide the briefs (Imc groups), leaving the legs' skin alone: a body, never published. The
        // seam lets the skin through so the genital rule is still checked on real data.
        var refused = Run(LocalData.Path(LocalData.BeachBriefsPack), Path.Combine(dir, "refused.glb"));
        Assert.True(refused.Code == 0 || refused.Stdout == "{\"why\":\"no-geometry\"}\n", refused.Stdout + refused.Stderr);
        var skinOk = GlbLimits.Default with { AllowSkinOnlyScene = true };
        var with = Run(LocalData.Path(LocalData.BeachBriefsPack), Path.Combine(dir, "on.glb"), skinOk);
        var without = Run(LocalData.Path(LocalData.BeachBriefsPack), Path.Combine(dir, "off.glb"),
                          skinOk with { SkipGenitalRule = true });
        Assert.Equal(0, with.Code);
        Assert.Equal(0, without.Code);

        // Garment triangles (any material but the mannequin) are the same with the rule on and off.
        static int Garment(GlbFile g) => g.Primitives
            .Where(p => !GlbExportTests.IsMannequin(g.Materials[p.GetProperty("material").GetInt32()]))
            .Sum(p => g.Indices(p).Length / 3);
        Assert.Equal(Garment(without.Glb), Garment(with.Glb));

        // No emitted triangle is a rule b/c genital triangle GenitalParts finds on the legs' body-namespace parts.
        using var view = GlbPackView.Open(LocalData.Path(LocalData.BeachBriefsPack), null, GlbLimits.Default);
        var keys = new HashSet<(Vector3, Vector3, Vector3)>();
        foreach (var model in view.Models.Where(m => m.Slot == "dwn"))
        {
            if (view.ReadGameFile(model.GamePath) is not { } mdl || ModelPartReader.Read(mdl) is not { } parts
                || ModelSkinReader.Read(mdl, null, null) is not { } skin) continue;
            var body = new ModelParts
            {
                Positions = parts.Positions, Normals = parts.Normals, MeshSpans = parts.MeshSpans,
                Parts = parts.Parts.Where(p => GlbMaterialBaker.BodyNamespace(p.Material) != null).ToList(),
                AttributeNames = parts.AttributeNames, Min = parts.Min, Max = parts.Max, ShatteredSubmeshes = parts.ShatteredSubmeshes,
            };
            if (GenitalParts.Read(body, skin) is not { } reading) continue;
            foreach (var g in reading.Genitals.Where(g => g.Rule is "b" or "c"))
                foreach (int t in g.Triangles)
                    keys.Add(Sorted(GenitalParts.At(parts, g.Part.Triangles[t * 3]), GenitalParts.At(parts, g.Part.Triangles[t * 3 + 1]),
                                    GenitalParts.At(parts, g.Part.Triangles[t * 3 + 2])));
        }
        output.WriteLine($"{keys.Count} genital triangles read; {without.Glb.TriangleCount - with.Glb.TriangleCount} left out");
        Assert.DoesNotContain(with.Glb.Triangles(), t => keys.Contains(Sorted(t.A, t.B, t.C)));
    }

    private static (Vector3, Vector3, Vector3) Sorted(Vector3 a, Vector3 b, Vector3 c)
    {
        var l = new[] { a, b, c }.OrderBy(v => v.X).ThenBy(v => v.Y).ThenBy(v => v.Z).ToArray();
        return (l[0], l[1], l[2]);
    }

    // [AC-glb-variant-dye-6] [AC-glb-variant-dye-2] [AC-glb-variant-dye-3] [AC-glb-variant-dye-1] [EDGE-kan-41-glb-dye-masks-26]
    [LocalDataFact(LocalData.FireworksPack)]
    public void GlbLocal_Fireworks_RedWithWhitePrint()
    {
        // The default dye, now only without SOLONA_dye: the dye budget spent.
        var r = Export(LocalData.FireworksPack, NoDyeBudget);   // exit 0 also means no game-data read was recorded
        var glb = r.Glb;
        var garment = glb.Materials.Select((m, i) => (m, i)).Single(x => !GlbExportTests.IsMannequin(x.m));
        Assert.Contains(glb.Materials, GlbExportTests.IsMannequin);
        var img = glb.TextureOf(garment.m, "pbrMetallicRoughness", "baseColorTexture")!;
        Assert.Equal(2048, Math.Max(img.Width, img.Height));   // v0005's 4096 maps, capped; not the 16×16 placeholder

        // The pack's own v0005 _id, resampled Nearest to the base size, tells cloth (pair 16, A) from print (pair 15).
        using var view = GlbPackView.Open(LocalData.Path(LocalData.FireworksPack), null, GlbLimits.Default);
        var idBytes = view.ReadGameFile("chara/equipment/e0485/texture/v05_c0201e0485_top_b_id_2774667971.tex")!;
        var loader = new TextureLoader(Substitute.For<IDataManager>(), Substitute.For<IPluginLog>());
        var id = loader.LoadTexBytesAsRgba(idBytes, "id")!.Value;
        var idFit = TextureLoader.Resample(id.rgba, id.width, id.height, img.Width, img.Height, ResampleFilter.Nearest);
        int cloth = 0, clothRed = 0, print = 0, printWhite = 0;
        for (int p = 0; p < img.Width * img.Height; p++)
        {
            int pair = ContentIndexTexture.RowOf(idFit[p * 4]);
            byte r8 = img.Data[p * 4], g8 = img.Data[p * 4 + 1], b8 = img.Data[p * 4 + 2];
            if (pair == 16 && idFit[p * 4 + 1] > 127)
            {
                cloth++;
                if (Math.Abs(r8 - 120) <= 6 && Math.Abs(g8 - 26) <= 6 && Math.Abs(b8 - 26) <= 6) clothRed++;
            }
            else if (pair == 15)
            {
                print++;
                if (r8 >= 245 && g8 >= 245 && b8 >= 245) printWhite++;
            }
        }
        output.WriteLine($"cloth {clothRed}/{cloth} red, print {printWhite}/{print} white");
        Assert.True(cloth > 0 && clothRed * 10 >= cloth * 9, $"cloth {clothRed}/{cloth}");
        Assert.True(print > 0 && printWhite * 10 >= print * 9, $"print {printWhite}/{print}");
    }

    // [AC-158-glb-blend-alpha-1] [EDGE-158-glb-blend-alpha-6] [EDGE-158-glb-blend-alpha-9]
    [LocalDataFact(LocalData.FireworksPack)]
    public void GlbLocal_Fireworks_SheerClothNotCut()
    {
        var glb = Export(LocalData.FireworksPack).Glb;
        var garment = glb.Materials.Single(m => !GlbExportTests.IsMannequin(m));
        Assert.Equal("BLEND", garment.GetProperty("alphaMode").GetString());
        Assert.False(garment.TryGetProperty("alphaCutoff", out _));
        var img = glb.TextureOf(garment, "pbrMetallicRoughness", "baseColorTexture")!;

        using var view = GlbPackView.Open(LocalData.Path(LocalData.FireworksPack), null, GlbLimits.Default);
        var loader = new TextureLoader(Substitute.For<IDataManager>(), Substitute.For<IPluginLog>());
        (byte[] Rgba, int W, int H) Load(string path)
        {
            var t = loader.LoadTexBytesAsRgba(view.ReadGameFile(path)!, "tex")!.Value;
            return (t.rgba, t.width, t.height);
        }
        var id = Load("chara/equipment/e0485/texture/v05_c0201e0485_top_b_id_2774667971.tex");
        var nrm = Load("chara/equipment/e0485/texture/v05_c0201e0485_top_b_norm_2774667971.tex");
        var idFit = TextureLoader.Resample(id.Rgba, id.W, id.H, img.Width, img.Height, ResampleFilter.Nearest);
        var nFit = TextureLoader.Resample(nrm.Rgba, nrm.W, nrm.H, img.Width, img.Height, ResampleFilter.Auto);

        var clothTexels = new List<int>();
        var printAlpha = new int[4];
        int binary = 0, pixels = img.Width * img.Height;
        for (int p = 0; p < pixels; p++)
        {
            byte a = img.Data[p * 4 + 3];
            if (a <= 13 || a >= 242) binary++;
            int pair = ContentIndexTexture.RowOf(idFit[p * 4]);
            if (pair == 16 && idFit[p * 4 + 1] > 127) clothTexels.Add(p);
            else if (pair == 15) printAlpha[a / 64]++;
        }
        Assert.NotEmpty(clothTexels);

        var rng = new Random(158);
        for (int s = 0; s < 2000; s++)
        {
            int p = clothTexels[rng.Next(clothTexels.Count)];
            int expected = GlbMaterialBaker.Opacity(nFit[p * 4 + 2], 0.5f);
            Assert.True(Math.Abs(expected - img.Data[p * 4 + 3]) <= 1,
                        $"cloth texel {p}: alpha {img.Data[p * 4 + 3]}, expected saturate(blue {nFit[p * 4 + 2]} / 0.5) = {expected}");
        }
        int kept = clothTexels.Count(p => img.Data[p * 4 + 3] >= 127);
        int sheer = clothTexels.Count(p => img.Data[p * 4 + 3] <= 250);
        output.WriteLine($"cloth {clothTexels.Count}: alpha >= 127 {kept} ({(double)kept / clothTexels.Count:P1}), "
                         + $"alpha <= 250 {sheer} ({(double)sheer / clothTexels.Count:P1}); whole image near-binary "
                         + $"{(double)binary / pixels:P1}; print alpha quarters {string.Join('/', printAlpha)}");

        var mdlPath = view.Models.Select(m => m.GamePath).Single(g => g.Contains("e0485", StringComparison.Ordinal));
        var (vaMin, vaMax, vaCount) = VertexAlpha(view.ReadGameFile(mdlPath)!);
        output.WriteLine(vaCount > 0 ? $"top mesh vertex alpha {vaMin:F3}..{vaMax:F3} over {vaCount} vertices"
                                     : "top mesh has no vertex colours");

        Assert.True(kept * 10 >= clothTexels.Count * 9, $"only {kept}/{clothTexels.Count} cloth texels kept");
        Assert.True(sheer * 2 >= clothTexels.Count, $"only {sheer}/{clothTexels.Count} cloth texels sheer");
    }

    /// <summary>The alpha range of the first vertex colour (usage 7) over the LOD0 meshes; log only.</summary>
    private static (float Min, float Max, long Count) VertexAlpha(byte[] mdl)
    {
        var src = SecondSkinWriter.Parse(mdl);
        var s = src.S;
        float min = float.MaxValue, max = float.MinValue;
        long count = 0;
        Span<float> tmp = stackalloc float[4];
        int end = Math.Min(src.Lod0MeshIndex + src.Lod0MeshCount, src.MeshCount);
        for (int m = src.Lod0MeshIndex; m < end; m++)
        {
            int mo = src.MeshStart + m * 36;
            int vc = BitConverter.ToUInt16(s, mo);
            var decl = m < src.Decls.Length ? src.Decls[m] : [];
            SecondSkinWriter.VElem? ce = null;
            foreach (var el in decl) if (el.Usage == 7) { ce = el; break; }
            if (ce is not { } c) continue;
            for (int k = 0; k < vc; k++)
            {
                int at = src.Vb + (int)BitConverter.ToUInt32(s, mo + 20 + c.Stream * 4) + k * s[mo + 32 + c.Stream] + c.Offset;
                SecondSkinWriter.ReadTyped(s, at, c.Type, tmp);
                min = MathF.Min(min, tmp[3]); max = MathF.Max(max, tmp[3]); count++;
            }
        }
        return (min, max, count);
    }

    private static readonly string[] CensusPacks =
    [
        LocalData.DeiGratiaPack, LocalData.StarlightLingeriePack, LocalData.FireworksPack, LocalData.FrayedPack,
        LocalData.JeanJacketPack, LocalData.CristalSitePack,
    ];

    // [AC-158-glb-blend-alpha-6] [AC-158-glb-blend-alpha-4] [EDGE-glb-legacy-sheer-8]
    [LocalDataFact(LocalData.DeiGratiaPack, LocalData.StarlightLingeriePack, LocalData.FireworksPack, LocalData.FrayedPack,
                   LocalData.JeanJacketPack, LocalData.CristalSitePack)]
    public void GlbLocal_AlphaModeCensus()
    {
        var loader = new TextureLoader(Substitute.For<IDataManager>(), Substitute.For<IPluginLog>());
        int checkedMaterials = 0, flaggedBlend = 0, flaggedLegacy = 0, sheerBlend = 0, cutMask = 0;
        foreach (var need in CensusPacks)
        {
            using var view = GlbPackView.Open(LocalData.Path(need), null, GlbLimits.Default);
            var edits = ContentImcEdits.From(view.Contents);
            var counts = new Dictionary<GlbAlpha, int>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var budget = new GlbBakeBudget(GlbLimits.Default);
            var normalUsers = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var model in view.Models)
            {
                if (view.ReadGameFile(model.GamePath) is not { } mdl) continue;
                // The scene writer's own loop: capped names, the item's variant folder, body-namespace parts skipped.
                var names = SecondSkinWriter.MaterialNames(mdl).Distinct(StringComparer.Ordinal)
                                            .Take(GlbLimits.Default.MaxMaterialsPerModel).ToList();
                view.ChooseVariant(model, names, edits);
                foreach (var name in names)
                {
                    if (GlbMaterialBaker.BodyNamespace(name) != null) continue;
                    if (view.MaterialPath(model, name, edits) is not { } path || !seen.Add(path)
                        || view.ReadGameFile(path) is not { } mtrl || MatcapMaterial.ReadHeader(mtrl) is not { } header) continue;
                    if (TextureLoader.ParseMtrlBytes(mtrl).Normal is { } usedNormal)
                        (normalUsers.TryGetValue(usedNormal, out var users) ? users : normalUsers[usedNormal] = []).Add(path);
                    var baked = GlbMaterialBaker.Bake(path, p => view.ReadGameFile(p), loader, Substitute.For<IDataManager>(),
                                                      budget, 2048, GlbLimits.Default);
                    if (baked.Kind != GlbMaterialKind.Baked && baked.Kind != GlbMaterialKind.Fallback) continue;
                    string shader = header.Shader.ToLowerInvariant();
                    uint flags = GearMaterialWriter.ShaderFlags(mtrl) ?? 0;
                    bool flagged = (flags & 0x10) != 0;
                    float t = header.AlphaThreshold is { } v && float.IsFinite(v) ? v : 0f;
                    bool blendShader = shader is "character.shpk" or "characterlegacy.shpk";   // the blend-divide shaders

                    // The sheer share, measured as the baker does: the pack's normal at its own resolution, divided by t.
                    double sheerShare = -1;
                    bool sheerEnough = false;
                    if (blendShader && flagged && t > 0f && TextureLoader.ParseMtrlBytes(mtrl).Normal is { } np
                        && view.ReadGameFile(np) is { } nb && loader.LoadTexBytesAsRgba(nb, "n") is { } n)
                    {
                        var (sheer, drawn) = GlbMaterialBaker.SheerCounts(n.rgba, n.width, n.height, t);
                        sheerShare = drawn > 0 ? (double)sheer / drawn : 0;
                        sheerEnough = GlbMaterialBaker.SheerEnough(sheer, drawn);
                    }
                    output.WriteLine($"{Path.GetFileName(LocalData.Path(need))}: {shader} flags 0x{flags:X} t {t} "
                                     + $"sheer {(sheerShare < 0 ? "n/a" : sheerShare.ToString("P2"))} -> {baked.Alpha}");
                    counts[baked.Alpha] = counts.GetValueOrDefault(baked.Alpha) + 1;
                    checkedMaterials++;

                    if (baked.Alpha == GlbAlpha.Blend)
                        Assert.True((blendShader && flagged && t > 0f && sheerEnough)
                                    || (!blendShader && flagged && t >= 1f),
                                    $"unexpected BLEND: {shader} flags 0x{flags:X} t {t} sheer {sheerShare:P2}");
                    if (sheerShare >= 0 && baked.BaseColor != null && baked.Normal != null)
                    {
                        flaggedBlend++;
                        if (shader == "characterlegacy.shpk") flaggedLegacy++;
                        bool expectBlend = sheerEnough;
                        Assert.Equal(expectBlend ? GlbAlpha.Blend : GlbAlpha.Mask, baked.Alpha);
                        if (expectBlend) sheerBlend++;
                        else { cutMask++; Assert.Equal(0.5f, baked.Cutoff, 3); }
                    }
                }
            }
            output.WriteLine($"{Path.GetFileName(LocalData.Path(need))}: "
                             + string.Join(", ", counts.Select(kv => $"{kv.Key} {kv.Value}"))
                             + $"; normals shared by several materials: {normalUsers.Count(kv => kv.Value.Count > 1)}");
            foreach (var (normalPath, users) in normalUsers.Where(kv => kv.Value.Count > 1))
                output.WriteLine($"  shared normal {normalPath}: {string.Join(", ", users)}");
        }
        Assert.True(checkedMaterials > 0);
        Assert.True(flaggedBlend > 0, "no transparency-flagged character/characterlegacy material with a threshold was checked");
        Assert.True(flaggedLegacy > 0, "no transparency-flagged characterlegacy material was checked");
        Assert.True(sheerBlend > 0 && cutMask > 0, $"both outcomes must be exercised: {sheerBlend} BLEND, {cutMask} MASK");
    }

    // [AC-158-glb-blend-alpha-7] [AC-158-glb-blend-alpha-1] [EDGE-158-glb-blend-alpha-13]
    // QA's regressions: a solid garment with soft cut edges (Frayed), and hard cuts that a small --max-texture blurs
    // (Jean Jacket at 512), export as MASK; Fireworks' sheer cloth stays BLEND at either size.
    [LocalDataFact(LocalData.FrayedPack, LocalData.JeanJacketPack, LocalData.FireworksPack)]
    public void GlbLocal_SolidGarments_StayMask()
    {
        static string[] Modes(GlbFile glb) => glb.Materials.Where(m => !GlbExportTests.IsMannequin(m))
            .Select(m => m.TryGetProperty("alphaMode", out var a) ? a.GetString()! : "OPAQUE").ToArray();

        var frayed = Modes(Export(LocalData.FrayedPack).Glb);
        output.WriteLine($"Frayed: {string.Join(", ", frayed)}");
        Assert.DoesNotContain("BLEND", frayed);
        Assert.Contains("MASK", frayed);

        var jj = Modes(Export(LocalData.JeanJacketPack).Glb);
        var jj512 = Modes(Export(LocalData.JeanJacketPack, "--max-texture", "512").Glb);
        output.WriteLine($"Jean Jacket: {string.Join(", ", jj)} | at 512: {string.Join(", ", jj512)}");
        Assert.DoesNotContain("BLEND", jj);
        Assert.Equal(jj, jj512);

        foreach (var extra in new[] { Array.Empty<string>(), new[] { "--max-texture", "512" } })
            Assert.Equal(["BLEND"], Modes(Export(LocalData.FireworksPack, extra).Glb));
    }

    // [AC-glb-legacy-id-5] [EDGE-kan-41-glb-dye-masks-26]
    [LocalDataFact(LocalData.CristalSitePack)]
    public void GlbLocal_Cristal_LegacyIdColour()
    {
        // Cristal's only table-shader garment materials are characterlegacy, so a Dalamud Red one can only come from its _id path.
        using (var view = GlbPackView.Open(LocalData.Path(LocalData.CristalSitePack), null, GlbLimits.Default))
        {
            var edits = ContentImcEdits.From(view.Contents);
            int legacy = 0;
            foreach (var model in view.Models)
            {
                if (view.ReadGameFile(model.GamePath) is not { } mdl) continue;
                var names = SecondSkinWriter.MaterialNames(mdl).Distinct(StringComparer.Ordinal)
                                            .Take(GlbLimits.Default.MaxMaterialsPerModel).ToList();
                view.ChooseVariant(model, names, edits);
                foreach (var name in names)
                {
                    if (GlbMaterialBaker.BodyNamespace(name) != null) continue;
                    if (view.MaterialPath(model, name, edits) is not { } path || view.ReadGameFile(path) is not { } mtrl) continue;
                    // The default dye only reaches table shaders; glass (no table) can't be Dalamud Red.
                    string? shader = MatcapMaterial.ReadHeader(mtrl)?.Shader.ToLowerInvariant();
                    Assert.DoesNotContain(shader, new[] { "character.shpk", "characterscroll.shpk" });
                    if (shader == "characterlegacy.shpk") legacy++;
                }
            }
            Assert.True(legacy > 0, "Cristal has no characterlegacy garment material");
        }

        var glb = Export(LocalData.CristalSitePack, NoDyeBudget).Glb;   // the default dye: the dye budget spent
        bool dyedRed = false, allWhite = true;
        foreach (var m in glb.Materials.Where(m => !GlbExportTests.IsMannequin(m)))
        {
            if (glb.TextureOf(m, "pbrMetallicRoughness", "baseColorTexture") is not { } img) continue;
            long drawn = 0, chroma = 0, white = 0, r = 0, g = 0, b = 0;
            for (int p = 0; p < img.Width * img.Height; p++)
            {
                if (img.Data[p * 4 + 3] == 0) continue;
                byte pr = img.Data[p * 4], pg = img.Data[p * 4 + 1], pb = img.Data[p * 4 + 2];
                drawn++; r += pr; g += pg; b += pb;
                if (Math.Max(pr, Math.Max(pg, pb)) - Math.Min(pr, Math.Min(pg, pb)) > 20) chroma++;
                if (pr >= 245 && pg >= 245 && pb >= 245) white++;
            }
            if (drawn == 0) continue;
            var avg = (r / drawn, g / drawn, b / drawn);
            output.WriteLine($"material avg {avg}, chromatic {(double)chroma / drawn:P0}, near-white {(double)white / drawn:P0}");
            if (chroma * 10 >= drawn * 9 && Math.Abs(avg.Item1 - 120) <= 8 && Math.Abs(avg.Item2 - 26) <= 8 && Math.Abs(avg.Item3 - 26) <= 8)
                dyedRed = true;
            if (white * 100 < drawn * 95) allWhite = false;
        }
        Assert.True(dyedRed, "no garment material came out Dalamud Red");
        Assert.False(allWhite, "every garment material is near-white");
    }

    // [AC-glb-legacy-sheer-5]
    [LocalDataFact(LocalData.CristalSitePack)]
    public void GlbLocal_Cristal_LegacyTopSheer()
    {
        var loader = new TextureLoader(Substitute.For<IDataManager>(), Substitute.For<IPluginLog>());
        using var view = GlbPackView.Open(LocalData.Path(LocalData.CristalSitePack), null, GlbLimits.Default);
        const string top = "chara/equipment/e6087/material/v0001/mt_c0201e6087_top_a.mtrl";
        Assert.Equal("characterlegacy.shpk", MatcapMaterial.ReadHeader(view.ReadGameFile(top)!)?.Shader.ToLowerInvariant());
        var baked = GlbMaterialBaker.Bake(top, p => view.ReadGameFile(p), loader, Substitute.For<IDataManager>(),
                                          new GlbBakeBudget(GlbLimits.Default), 2048, GlbLimits.Default);
        Assert.Equal(GlbAlpha.Blend, baked.Alpha);
        var img = StbImageSharp.ImageResult.FromMemory(baked.BaseColor!, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
        long sheer = 0, drawn = 0;
        for (int p = 0; p < img.Width * img.Height; p++)
        {
            byte a = img.Data[p * 4 + 3];
            if (a > 13) drawn++;
            if (a > 13 && a < 242) sheer++;
        }
        output.WriteLine($"Cristal top: {drawn} drawn texels, {sheer} of them in between ({(double)sheer / Math.Max(1, drawn):P0})");
        // The bug was the whole top cut away: most of what is drawn must be in between, not clear and not solid.
        Assert.True(drawn > 0 && sheer * 2 >= drawn, $"only {sheer} of {drawn} drawn texels are sheer");
    }

    private Result ExportWith(string need, GlbLimits limits, params string[] extra)
    {
        var r = Run(LocalData.Path(need), Path.Combine(dir, Guid.NewGuid().ToString("N") + ".glb"), limits, extra);
        Assert.True(r.Code == 0, r.Stdout + r.Stderr);
        return r;
    }

    /// <summary>
    /// A real pack exported quantized and with the float seam: every corner of each material's triangle sequence within
    /// 0.1 mm per component, 1° and half a UV step, every POSITION accessor with min/max; prints the maxima.
    /// </summary>
    private void MatchesFloatSeam(string need)
    {
        var q = ExportWith(need, GlbLimits.Default).Glb;
        var f = ExportWith(need, GlbLimits.Default with { FloatGeometry = true }).Glb;
        var tq = q.MaterialSequence(); var tf = f.MaterialSequence();
        Assert.Equal(tf.Count, tq.Count);
        float pos = 0, uv = 0, cosMin = 1;
        static float Axis(Vector3 e, Vector3 g) => MathF.Max(MathF.Abs(e.X - g.X), MathF.Max(MathF.Abs(e.Y - g.Y), MathF.Abs(e.Z - g.Z)));
        static float Uv(Vector2 e, Vector2 g) => MathF.Max(MathF.Abs(e.X - g.X), MathF.Abs(e.Y - g.Y));
        for (int i = 0; i < tq.Count; i++)
        {
            Assert.Equal(tf[i].Material, tq[i].Material);
            pos = MathF.Max(pos, MathF.Max(Axis(tf[i].PA, tq[i].PA), MathF.Max(Axis(tf[i].PB, tq[i].PB), Axis(tf[i].PC, tq[i].PC))));
            uv = MathF.Max(uv, MathF.Max(Uv(tf[i].TA, tq[i].TA), MathF.Max(Uv(tf[i].TB, tq[i].TB), Uv(tf[i].TC, tq[i].TC))));
            cosMin = MathF.Min(cosMin, MathF.Min(Vector3.Dot(tf[i].NA, tq[i].NA), MathF.Min(Vector3.Dot(tf[i].NB, tq[i].NB), Vector3.Dot(tf[i].NC, tq[i].NC))));
        }
        foreach (var p in q.Primitives)
        {
            var a = q.RawAccessor(p, "POSITION");
            Assert.True(a.TryGetProperty("min", out _) && a.TryGetProperty("max", out _));
        }
        output.WriteLine($"{Path.GetFileName(LocalData.Path(need))}: {tq.Count} triangles, max position error {pos * 1000:F4} mm, "
                         + $"max uv error {uv:E2}, max normal angle {MathF.Acos(MathF.Min(1, cosMin)) * 180 / MathF.PI:F2}°");
        Assert.InRange(pos, 0f, GlbFile.PositionTolerance);
        Assert.InRange(uv, 0f, GlbFile.UvTolerance);
        Assert.True(cosMin >= MathF.Cos(MathF.PI / 180f));
    }

    // [AC-glb-quantize-2]
    [LocalDataFact(LocalData.DeiGratiaPack)] public void GlbLocal_Quantize_MatchesFloatSeam_DeiGratia() => MatchesFloatSeam(LocalData.DeiGratiaPack);
    // [AC-glb-quantize-2]
    [LocalDataFact(LocalData.StarlightLingeriePack)] public void GlbLocal_Quantize_MatchesFloatSeam_Starlight() => MatchesFloatSeam(LocalData.StarlightLingeriePack);
    // [AC-glb-quantize-2]
    [LocalDataFact(LocalData.FireworksPack)] public void GlbLocal_Quantize_MatchesFloatSeam_Fireworks() => MatchesFloatSeam(LocalData.FireworksPack);
    // [AC-glb-quantize-2]
    [LocalDataFact(LocalData.BlackRoseSitePack)] public void GlbLocal_Quantize_MatchesFloatSeam_BlackRose() => MatchesFloatSeam(LocalData.BlackRoseSitePack);
    // [AC-glb-quantize-2]
    [LocalDataFact(LocalData.ClockworkAlchemistSitePack)] public void GlbLocal_Quantize_MatchesFloatSeam_Clockwork() => MatchesFloatSeam(LocalData.ClockworkAlchemistSitePack);
    // [AC-glb-quantize-2]
    [LocalDataFact(LocalData.FallenSitePack)] public void GlbLocal_Quantize_MatchesFloatSeam_Fallen() => MatchesFloatSeam(LocalData.FallenSitePack);
    // [AC-glb-quantize-2]
    [LocalDataFact(LocalData.FarfallaSitePack)] public void GlbLocal_Quantize_MatchesFloatSeam_Farfalla() => MatchesFloatSeam(LocalData.FarfallaSitePack);
    // [AC-glb-quantize-2]
    [LocalDataFact(LocalData.ReboundSitePack)] public void GlbLocal_Quantize_MatchesFloatSeam_Rebound() => MatchesFloatSeam(LocalData.ReboundSitePack);
    // [AC-glb-quantize-2]
    [LocalDataFact(LocalData.ValkyrieSitePack)] public void GlbLocal_Quantize_MatchesFloatSeam_Valkyrie() => MatchesFloatSeam(LocalData.ValkyrieSitePack);

    /// <summary>
    /// A site pack's geometry against the float seam (at most 0.62×), with the handover breakdown: total, JSON, geometry,
    /// PNG image bytes, geometry saved, and the longest printable run in the vertex data (as written, and per attribute
    /// as the site's sanitiser rebuilds it).
    /// </summary>
    private void GeometryHalved(string need)
    {
        var q = ExportWith(need, GlbLimits.Default).Glb;
        var f = ExportWith(need, GlbLimits.Default with { FloatGeometry = true }).Glb;
        long json = BitConverter.ToUInt32(q.Bytes, 12);
        long images = q.Bytes.Length - q.BinStart - q.GeometryBytes;
        var (written, perAttribute) = q.VertexPrintableRuns();
        output.WriteLine($"{Path.GetFileName(LocalData.Path(need))}: total {q.Bytes.Length:N0}, JSON {json:N0}, geometry {q.GeometryBytes:N0} "
                         + $"(float {f.GeometryBytes:N0}, {(double)q.GeometryBytes / f.GeometryBytes:P0}, saved {f.GeometryBytes - q.GeometryBytes:N0}), "
                         + $"PNG images {images:N0}; longest printable vertex run {written} as written, {perAttribute} per attribute");
        Assert.True(q.GeometryBytes <= f.GeometryBytes * 0.62, $"{need}: {q.GeometryBytes} vs {f.GeometryBytes}");
    }

    // [AC-glb-quantize-7]
    [LocalDataFact(LocalData.BlackRoseSitePack)] public void GlbLocal_SitePacks_GeometryHalved_BlackRose() => GeometryHalved(LocalData.BlackRoseSitePack);
    // [AC-glb-quantize-7]
    [LocalDataFact(LocalData.ClockworkAlchemistSitePack)] public void GlbLocal_SitePacks_GeometryHalved_Clockwork() => GeometryHalved(LocalData.ClockworkAlchemistSitePack);
    // [AC-glb-quantize-7]
    [LocalDataFact(LocalData.FallenSitePack)] public void GlbLocal_SitePacks_GeometryHalved_Fallen() => GeometryHalved(LocalData.FallenSitePack);
    // [AC-glb-quantize-7]
    [LocalDataFact(LocalData.FarfallaSitePack)] public void GlbLocal_SitePacks_GeometryHalved_Farfalla() => GeometryHalved(LocalData.FarfallaSitePack);
    // [AC-glb-quantize-7]
    [LocalDataFact(LocalData.ReboundSitePack)] public void GlbLocal_SitePacks_GeometryHalved_Rebound() => GeometryHalved(LocalData.ReboundSitePack);
    // [AC-glb-quantize-7]
    [LocalDataFact(LocalData.ValkyrieSitePack)] public void GlbLocal_SitePacks_GeometryHalved_Valkyrie() => GeometryHalved(LocalData.ValkyrieSitePack);

    // [AC-glb-variant-dye-3]
    [LocalDataFact(LocalData.GameData)]
    public void GlbLocal_DefaultDye_IsDalamudRed()
    {
        var data = new Lumina.GameData(LocalData.Path(LocalData.GameData));
        var sheet = data.GetExcelSheet<Lumina.Excel.Sheets.Stain>(Lumina.Data.Language.English)!;
        var red = sheet.First(s => s.Name.ExtractText() == "Dalamud Red");
        var (r, g, b) = RefitCli::Proteus.Refit.Glb.GlbDye.DefaultDyeSrgb;
        Assert.Equal((uint)((r << 16) | (g << 8) | b), red.Color & 0xFFFFFF);
    }

    /// <summary>The site packs on this machine (KAN-41's re-export candidates).</summary>
    private static readonly string[] SitePacks =
    [
        LocalData.FireworksPack, LocalData.FrayedPack, LocalData.JeanJacketPack, LocalData.CristalSitePack,
        LocalData.BlackRoseSitePack, LocalData.ClockworkAlchemistSitePack, LocalData.FallenSitePack,
        LocalData.FarfallaSitePack, LocalData.ReboundSitePack, LocalData.ValkyrieSitePack,
    ];

    // [AC-kan-41-glb-dye-masks-1] [AC-kan-41-glb-dye-masks-6]
    [LocalDataFact(LocalData.FireworksPack, LocalData.FrayedPack, LocalData.JeanJacketPack)]
    public void GlbLocal_Dye_ContractOnRealPacks()
    {
        foreach (var need in SitePacks.Where(p => File.Exists(LocalData.Path(p))))
        {
            var r = Export(need);
            var entries = GlbDyeReference.Check(r.Glb);
            output.WriteLine($"  dye: {string.Join(" ", entries.Select(e => "[" + string.Join(",", e.Channels) + "]"))}"
                             + (r.Stderr.Length > 0 ? " — " + r.Stderr.Trim() : ""));
        }
    }

    // [AC-kan-41-glb-dye-masks-2] [AC-kan-41-glb-dye-masks-3]
    [LocalDataFact(LocalData.FireworksPack)]
    public void GlbLocal_Fireworks_DyeMaskComposite()
    {
        var glb = Export(LocalData.FireworksPack).Glb;
        var entries = GlbDyeReference.Check(glb);
        int garment = glb.Materials.Select((m, i) => (m, i)).Single(x => !GlbExportTests.IsMannequin(x.m)).i;
        var e = Assert.Single(entries, x => x.Material == garment);
        Assert.Equal(new[] { 0, 1 }, e.Channels);
        var img = glb.TextureOf(glb.Materials[garment], "pbrMetallicRoughness", "baseColorTexture")!;
        var rest = GlbDyeReference.Decode(glb, e.Rest);
        var mask = GlbDyeReference.Decode(glb, e.Mask);

        using var view = GlbPackView.Open(LocalData.Path(LocalData.FireworksPack), null, GlbLimits.Default);
        var idBytes = view.ReadGameFile("chara/equipment/e0485/texture/v05_c0201e0485_top_b_id_2774667971.tex")!;
        var loader = new TextureLoader(Substitute.For<IDataManager>(), Substitute.For<IPluginLog>());
        var id = loader.LoadTexBytesAsRgba(idBytes, "id")!.Value;
        var idFit = TextureLoader.Resample(id.rgba, id.width, id.height, img.Width, img.Height, ResampleFilter.Nearest);
        int cloth = 0, clothWhite = 0, clothRed = 0, print = 0, printWhite = 0;
        for (int p = 0; p < img.Width * img.Height; p++)
        {
            int pair = ContentIndexTexture.RowOf(idFit[p * 4]);
            bool isCloth = pair == 16 && idFit[p * 4 + 1] > 127, isPrint = pair == 15;
            if (!isCloth && !isPrint) continue;
            byte[] baseRgb = [img.Data[p * 4], img.Data[p * 4 + 1], img.Data[p * 4 + 2]];
            var c = GlbDyeReference.Composite(rest.Data[(p * rest.Components)..(p * rest.Components + 3)], baseRgb,
                                              mask.Data[(p * 3)..(p * 3 + 3)], "#781a1a", null, e.Channels);
            if (isCloth)
            {
                cloth++;
                if (baseRgb.All(v => v >= 245)) clothWhite++;
                if (Math.Abs(c.R - 120) <= 6 && Math.Abs(c.G - 26) <= 6 && Math.Abs(c.B - 26) <= 6) clothRed++;
            }
            else
            {
                print++;
                if (c.R >= 245 && c.G >= 245 && c.B >= 245) printWhite++;
            }
        }
        output.WriteLine($"cloth {clothWhite}/{cloth} white undyed, {clothRed}/{cloth} red dyed; print {printWhite}/{print} white");
        Assert.True(cloth > 0 && clothWhite * 10 >= cloth * 9, $"undyed cloth {clothWhite}/{cloth}");
        Assert.True(clothRed * 10 >= cloth * 9, $"dyed cloth {clothRed}/{cloth}");
        Assert.True(print > 0 && printWhite * 10 >= print * 9, $"print {printWhite}/{print}");
    }

    // [AC-kan-41-glb-dye-masks-6] [AC-kan-41-glb-dye-masks-9] [AC-kan-42-dye-per-item-6]
    [LocalDataFact(LocalData.SolonaArt, LocalData.FireworksPack)]
    public void GlbLocal_SolonaArt_AcceptsDye()
    {
        // solona-art's own convert() (what `models.py add` runs before storing), never `add` itself: nothing is written
        // there. Paths go to Python as arguments only; -E -P ignore PYTHON* variables and the script-folder path entry
        // but keep the user site-packages, where Pillow lives (-I would hide it).
        const string code = "import sys; sys.path.insert(0, sys.argv[1]); import models; "
                          + "out, s = models.convert(open(sys.argv[2], 'rb').read(), []); print(s['dye'])";
        string root = LocalData.Path(LocalData.SolonaArt);
        (int Code, string Out, string Err) Convert(string glb)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("python")
            {
                WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            };
            foreach (var a in new[] { "-E", "-P", "-c", code, Path.Combine(root, "scripts"), glb }) psi.ArgumentList.Add(a);
            using var py = System.Diagnostics.Process.Start(psi)!;
            var err = py.StandardError.ReadToEndAsync();
            string stdout = py.StandardOutput.ReadToEnd();
            py.WaitForExit();
            return (py.ExitCode, stdout, err.Result);
        }
        int checkedPacks = 0;
        foreach (var need in SitePacks.Where(p => File.Exists(LocalData.Path(p))))
        {
            var r = Export(need);
            int entries = GlbDyeReference.Check(r.Glb).Count;
            if (entries == 0) continue;
            var (code_, stdout, stderr) = Convert(r.Out);
            if (code_ != 0 && stderr.Contains("Refused: too big", StringComparison.Ordinal))
            {
                // Over the site's 15 MiB cap. Either the pack's own pictures do it (its --no-dye export is too big as
                // well: Black Rose) or the dye pictures tip it over (Clockwork Alchemist, 13.6 → 16.0 MiB; a known issue, #192:
                // the rest/mask must be the base's size, so the exporter can't shrink them alone). Either way the site
                // stores it as `add` asks, exported at a smaller --max-texture: check that export, dye and all.
                var plain = Convert(Export(need, "--no-dye").Out);
                bool dyeTips = plain.Code == 0;
                output.WriteLine($"{Path.GetFileName(LocalData.Path(need))}: too big "
                                 + (dyeTips ? "only with dye (known issue)" : "with or without dye") + "; checked at --max-texture 1024");
                r = Export(need, "--max-texture", "1024");
                entries = GlbDyeReference.Check(r.Glb).Count;
                (code_, stdout, stderr) = Convert(r.Out);
            }
            output.WriteLine($"{Path.GetFileName(LocalData.Path(need))}: models.py dye {stdout.Trim()} ({entries} entries) {stderr.Trim()}");
            Assert.True(code_ == 0, stderr);
            Assert.True(entries > 0, "the smaller export kept no dye");
            Assert.Equal(entries.ToString(System.Globalization.CultureInfo.InvariantCulture), stdout.Trim());
            checkedPacks++;
        }
        Assert.True(checkedPacks > 0, "no local site pack carries dye");
    }

    // [AC-kan-42-dye-per-item-8] [AC-kan-42-dye-per-item-1] [EDGE-kan-42-dye-per-item-19] [EDGE-kan-42-dye-per-item-27]
    [LocalDataFact(LocalData.ChenillePack, LocalData.SolonaArt)]
    public void GlbLocal_Chenille_ItemsAndBudget()
    {
        // At 1024 all four dyeable materials fit the budget, tagged with their two items, and solona-art accepts them.
        var small = Export(LocalData.ChenillePack, "--max-texture", "1024");
        Assert.Equal(0, small.Code);
        Assert.Equal("", small.Stderr);
        var entries = GlbDyeReference.Check(small.Glb);
        Assert.Equal(4, entries.Count);
        Assert.Equal([("dwn", 6198), ("dwn", 6198), ("top", 6197), ("top", 6197)], entries.Select(e => e.Item!.Value).Order());
        foreach (var slot in new[] { "top", "dwn" })
            Assert.Equal(new[] { 0, 1 }, entries.Where(e => e.Item!.Value.Slot == slot).SelectMany(e => e.Channels).Order());

        const string code = "import sys; sys.path.insert(0, sys.argv[1]); import models; "
                          + "out, s = models.convert(open(sys.argv[2], 'rb').read(), []); print(s['dye'], s['dye_items'])";
        string root = LocalData.Path(LocalData.SolonaArt);
        var psi = new System.Diagnostics.ProcessStartInfo("python")
        {
            WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        foreach (var a in new[] { "-E", "-P", "-c", code, Path.Combine(root, "scripts"), small.Out }) psi.ArgumentList.Add(a);
        using (var py = System.Diagnostics.Process.Start(psi)!)
        {
            var err = py.StandardError.ReadToEndAsync();
            string stdout = py.StandardOutput.ReadToEnd();
            py.WaitForExit();
            Assert.True(py.ExitCode == 0, err.Result);
            Assert.Equal("4 2", stdout.Trim());
        }

        // At full size the budget runs out, and bake order (dwn before top) decides: every kept entry is the skirt's.
        var full = Export(LocalData.ChenillePack);
        Assert.Equal(0, full.Code);
        Assert.Contains("left out over the dye budget", full.Stderr);
        var kept = GlbDyeReference.Check(full.Glb);
        Assert.NotEmpty(kept);
        Assert.All(kept, e => Assert.Equal("dwn", e.Item!.Value.Slot));
    }
}
