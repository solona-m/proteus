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
using GlbBakeBudget = RefitCli::Proteus.Refit.Glb.GlbBakeBudget;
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
            .Where(p => Math.Abs(GlbExportTests.BaseFactor(g.Materials[p.GetProperty("material").GetInt32()]) - 0.8f) > 1e-3
                        || g.Materials[p.GetProperty("material").GetInt32()].TryGetProperty("normalTexture", out _))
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
}
