extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;
using static Proteus.Tests.GlbFixtures;
using GlbLimits = RefitCli::Proteus.Refit.Glb.GlbLimits;
using GlbBoundsPatch = RefitCli::Proteus.Refit.Glb.GlbBoundsPatch;

namespace Proteus.Tests;

/// <summary>Compact geometry (glb-quantize): KHR_mesh_quantization positions/normals/UVs and 16-bit indices.</summary>
public sealed partial class GlbExportTests
{
    private static string Mat(string leaf) => $"chara/equipment/e9001/material/v0001/{leaf}";

    /// <summary>
    /// Five materials on five quads: textured with emissive and a metallic-roughness map (MASK), a sheer BLEND, two
    /// missing materials (equal flat fallbacks), and one sharing top_a's normal and id textures.
    /// </summary>
    private static GlbPackBuilder MaterialMix()
    {
        var rows = new Dictionary<int, Row>
        {
            [0] = new Row(new Vector3(1, 0, 0), new Vector3(0.5f, 0, 0), 0.2f, 0f),
            [2] = new Row(new Vector3(0, 1, 0), Vector3.Zero, 0.9f, 1f),
        };
        (byte, byte, byte, byte)[] id = [(0, 255, 0, 255), (17, 255, 0, 255)];
        return new GlbPackBuilder()
            .File(TopModel, Model(Quad(TopMaterial, 0), Quad("/mt_c0201e9001_top_b.mtrl", 10), Quad("/mt_c0201e9001_top_c.mtrl", 20),
                                  Quad("/mt_c0201e9001_top_d.mtrl", 30), Quad("/mt_c0201e9001_top_e.mtrl", 40)))
            .File(TopMaterialPath, Material(rows: rows, diffuse: DiffuseTex, threshold: 0.5f))
            .File(NormalTex, Tex(2, 1, (x, _) => ((byte)128, (byte)128, x == 0 ? (byte)255 : (byte)0, (byte)0)))
            .File(IndexTex, Tex(2, 1, (x, _) => id[x]))
            .File(DiffuseTex, Flat(2, 1, 200, 180, 160))
            .File(Mat("mt_c0201e9001_top_b.mtrl"), Material(normal: "chara/equipment/e9001/texture/b_n.tex", rows: RedRow,
                                                            threshold: 0.5f, flags: 0x10))
            .File("chara/equipment/e9001/texture/b_n.tex", FlatNormal(blue: 100))
            .File(Mat("mt_c0201e9001_top_e.mtrl"), Material(rows: rows, flags: 0x1));
    }

    /// <summary>The materials, textures and samplers JSON and each image's SHA-256, in file order.</summary>
    private static string MaterialSignature(GlbFile glb)
    {
        string Part(string key) => glb.Root.TryGetProperty(key, out var v) ? v.GetRawText() : "-";
        var images = Enumerable.Range(0, glb.ImageCount).Select(i =>
        {
            var img = glb.Root.GetProperty("images")[i];
            var bv = glb.Root.GetProperty("bufferViews")[img.GetProperty("bufferView").GetInt32()];
            int off = bv.TryGetProperty("byteOffset", out var o) ? o.GetInt32() : 0;
            var bytes = glb.Bytes.AsSpan(glb.BinStart + off, bv.GetProperty("byteLength").GetInt32());
            return Convert.ToHexString(SHA256.HashData(bytes))[..16] + ":" + img.GetProperty("mimeType").GetString();
        });
        return $"materials={Part("materials")}\ntextures={Part("textures")}\nsamplers={Part("samplers")}\nimages={string.Join(",", images)}";
    }

    // [AC-glb-quantize-6]
    // Characterization: captured from the pre-quantization writer (SceneBuilder/ToGltf2); the encoder must reproduce
    // the materials, textures, samplers and image bytes exactly.
    [Fact]
    public void Glb_MaterialsTexturesImages_UnchangedByEncoder()
    {
        var glb = Bake(MaterialMix());
        // [AC-ci-runner-fixes-3] The raw literal takes this file's own line endings; the signature joins with "\n".
        Assert.Equal(ExpectedMaterialSignature.ReplaceLineEndings("\n"), MaterialSignature(glb));
    }

    private const string ExpectedMaterialSignature = """
        materials=[{"alphaMode":"MASK","doubleSided":true,"emissiveFactor":[1,1,1],"emissiveTexture":{"index":1},"normalTexture":{"index":0},"pbrMetallicRoughness":{"baseColorTexture":{"index":2},"metallicRoughnessTexture":{"index":3}}},{"alphaMode":"BLEND","doubleSided":true,"normalTexture":{"index":4},"pbrMetallicRoughness":{"baseColorTexture":{"index":5},"metallicRoughnessTexture":{"index":6}}},{"doubleSided":true,"pbrMetallicRoughness":{"baseColorFactor":[0.6,0.6,0.6,1],"metallicFactor":0,"roughnessFactor":0.800000011920929}},{"emissiveFactor":[1,1,1],"emissiveTexture":{"index":1},"normalTexture":{"index":0},"pbrMetallicRoughness":{"baseColorTexture":{"index":7},"metallicRoughnessTexture":{"index":3}}}]
        textures=[{"source":0},{"source":1},{"source":2},{"source":3},{"source":4},{"source":5},{"source":6},{"source":7}]
        samplers=-
        images=EE615318F6C78F08:image/png,E248E4A35D22B868:image/png,ADB034E5D3FA1D5C:image/png,C895937FF3E6F6C5:image/png,F1B1B1DD16FB27E8:image/png,0C5D96CD1FC762DC:image/png,7CCD50D2A70F2496:image/png,3D7E059994738D9D:image/png
        """;

    // ---- quantized geometry ----

    private Result Export(GlbPackBuilder pack, bool floatGeometry = false, params string[] extra)
    {
        string id = Guid.NewGuid().ToString("N");
        var r = Run(Pack(pack, id + ".pmp"), Out(id + ".glb"), GlbLimits.Default with { FloatGeometry = floatGeometry }, extra);
        Assert.True(r.Code == 0, r.Stdout + r.Stderr);
        return r;
    }

    private static void AssertQuantizedPositions(GlbFile glb) => glb.AssertQuantized();

    private static string[] Extensions(GlbFile glb, string key)
        => glb.Root.TryGetProperty(key, out var e) ? [.. e.EnumerateArray().Select(x => x.GetString()!)] : [];

    /// <summary>A quad at x..x+1 with its own UVs and one shared normal.</summary>
    private static SyntheticModel.SurfaceMesh QuadWith(string material, float x, Vector2[] uv, Vector3? normal = null)
    {
        var n = normal ?? Vector3.UnitZ;
        return new SyntheticModel.SurfaceMesh(material, [new(x, 0, 0), new(x + 1, 0, 0), new(x + 1, 1, 0), new(x, 1, 0)],
                                              [n, n, n, n], uv, [null, null, null, null], [(0u, [0, 1, 2, 0, 2, 3])]);
    }

    /// <summary>Three quads on two materials (one with flipped normals) inside 5 m, so positions quantize.</summary>
    private static GlbPackBuilder SmallMix()
        => new GlbPackBuilder()
            .File(TopModel, Model(Quad(TopMaterial, 0), Quad("/mt_c0201e9001_top_b.mtrl", 2, flipNormals: true), Quad(TopMaterial, 4, z: 0.5f),
                                  QuadWith(TopMaterial, 1, [new(0, 1), new(1, 1), new(1, 0), new(0, 0)], Vector3.Zero) with
                                  { Positions = [new(1, 2, 0), new(2, 2, 0), new(2, 3, 0), new(1, 3, 0)] }))
            .File(TopMaterialPath, Material(rows: RedRow))
            .File(Mat("mt_c0201e9001_top_b.mtrl"), Material(rows: RedRow, flags: 0x1))
            .File(NormalTex, FlatNormal())
            .File(IndexTex, Flat(4, 4, 0, 255, 0));

    /// <summary>
    /// The quantized export's material sequence against the float seam's, every corner: positions per component within
    /// <see cref="GlbFile.PositionTolerance"/>, normals within 1°, UVs within <see cref="GlbFile.UvTolerance"/>.
    /// </summary>
    private static void AssertMatchesFloat(GlbFile quantized, GlbFile floats)
    {
        var tq = quantized.MaterialSequence(); var tf = floats.MaterialSequence();
        Assert.Equal(tf.Count, tq.Count);
        float cos1 = MathF.Cos(MathF.PI / 180f);
        for (int i = 0; i < tq.Count; i++)
        {
            Assert.Equal(tf[i].Material, tq[i].Material);
            Near(tf[i].PA, tq[i].PA, GlbFile.PositionTolerance); Near(tf[i].PB, tq[i].PB, GlbFile.PositionTolerance);
            Near(tf[i].PC, tq[i].PC, GlbFile.PositionTolerance);
            Assert.True(Vector3.Dot(tf[i].NA, tq[i].NA) >= cos1 && Vector3.Dot(tf[i].NB, tq[i].NB) >= cos1
                        && Vector3.Dot(tf[i].NC, tq[i].NC) >= cos1, $"triangle {i}: a normal is off by more than 1°");
            foreach (var (e, g) in new[] { (tf[i].TA, tq[i].TA), (tf[i].TB, tq[i].TB), (tf[i].TC, tq[i].TC) })
            {
                Assert.InRange(MathF.Abs(e.X - g.X), 0f, GlbFile.UvTolerance);
                Assert.InRange(MathF.Abs(e.Y - g.Y), 0f, GlbFile.UvTolerance);
            }
        }
    }

    private static void Near(Vector3 expected, Vector3 actual, float tolerance)
    {
        Assert.InRange(MathF.Abs(expected.X - actual.X), 0f, tolerance);
        Assert.InRange(MathF.Abs(expected.Y - actual.Y), 0f, tolerance);
        Assert.InRange(MathF.Abs(expected.Z - actual.Z), 0f, tolerance);
    }

    // [AC-glb-quantize-1] [EDGE-glb-quantize-2] [EDGE-glb-quantize-11]
    [Fact]
    public void Glb_Quantize_PositionsShortNormalized_NodeScaleTranslation()
    {
        var glb = Export(Coloured()).Glb;
        AssertQuantizedPositions(glb);
        var node = Assert.Single(glb.Root.GetProperty("nodes").EnumerateArray());
        Assert.False(node.TryGetProperty("skin", out _));
        Assert.False(node.TryGetProperty("rotation", out _));
        Assert.False(node.TryGetProperty("matrix", out _));
        var scale = node.GetProperty("scale");
        Assert.Equal(0.5f, scale[0].GetSingle(), 5); Assert.Equal(0.5f, scale[1].GetSingle(), 5); Assert.Equal(0.5f, scale[2].GetSingle(), 5);
        var t = node.GetProperty("translation");
        Assert.Equal(0.5f, t[0].GetSingle(), 5); Assert.Equal(0.5f, t[1].GetSingle(), 5); Assert.Equal(0f, t[2].GetSingle(), 5);
        Assert.Contains("KHR_mesh_quantization", Extensions(glb, "extensionsUsed"));
        Assert.Contains("KHR_mesh_quantization", Extensions(glb, "extensionsRequired"));
        Assert.All(Extensions(glb, "extensionsUsed"), e => Assert.Contains(e, new[] { "KHR_mesh_quantization", "KHR_materials_emissive_strength", "KHR_texture_transform", "EXT_texture_webp", "SOLONA_dye" }));
        Assert.DoesNotContain("SOLONA_dye", Extensions(glb, "extensionsRequired"));

        var a = glb.RawAccessor(glb.Primitives.Single(), "POSITION");
        Assert.Equal(new long[] { -32767, -32767, 0 }, a.GetProperty("min").EnumerateArray().Select(v => v.GetInt64()).ToArray());
        Assert.Equal(new long[] { 32767, 32767, 0 }, a.GetProperty("max").EnumerateArray().Select(v => v.GetInt64()).ToArray());
        var pos = glb.Positions(glb.Primitives.Single());
        Assert.Contains(pos, v => Vector3.Distance(v, new Vector3(1, 1, 0)) < 1e-5f);
        Assert.Contains(pos, v => Vector3.Distance(v, Vector3.Zero) < 1e-5f);
    }

    // [AC-glb-quantize-2] [EDGE-glb-quantize-9]
    [Fact]
    public void Glb_Quantize_MatchesFloatSeam_Synthetic()
    {
        var q = Export(SmallMix()).Glb;
        var f = Export(SmallMix(), floatGeometry: true).Glb;
        AssertQuantizedPositions(q);
        AssertMatchesFloat(q, f);
        Assert.Equal(f.Materials.Length, q.Materials.Length);
        Assert.Contains(q.MaterialSequence(), t => Vector3.Dot(t.NA, Vector3.UnitZ) > 0.999f && t.PA.Y > 1.99f);   // the rebuilt normal (quad at y 2..3)
    }

    // [AC-glb-quantize-3] [EDGE-glb-quantize-6]
    [Fact]
    public void Glb_Quantize_UvKindPerMaterial()
    {
        Vector2[] unit = [new(0, 1), new(1, 1), new(1, 0), new(0, 0)];
        Vector2[] signed = [new(-1, 1), new(1, 1), new(1, -0.5f), new(-0.25f, 0)];
        Vector2[] tiled = [new(0, 1), new(2.5f, 1), new(2.5f, 0), new(0, 0)];
        Vector2[] noise = [new(0, 1.0000001f), new(1, 1), new(1, 0), new(0, 0)];
        string[] mats = ["/mt_c0201e9001_top_a.mtrl", "/mt_c0201e9001_top_b.mtrl", "/mt_c0201e9001_top_c.mtrl", "/mt_c0201e9001_top_d.mtrl"];
        var pack = new GlbPackBuilder().File(TopModel, Model(QuadWith(mats[0], 0, unit), QuadWith(mats[1], 1.5f, signed),
                                                                 QuadWith(mats[2], 3, tiled), QuadWith(mats[3], 4.5f, noise)));
        for (int i = 0; i < mats.Length; i++)   // a distinct colour each, so the four don't merge as equal content
            pack.File(Mat(mats[i].TrimStart('/')), Material(normal: null, index: null,
                                                            rows: new Dictionary<int, Row> { [0] = new Row(new Vector3(0.2f * (i + 1), 0, 0)) }));
        var glb = Export(pack).Glb;
        AssertQuantizedPositions(glb);
        var prims = glb.Primitives.ToArray();
        Assert.Equal(4, prims.Length);
        int[] expectedType = [5123, 5122, 5126, 5123];
        Vector2[][] expectedUv = [unit, signed, tiled, [new(0, 1), new(1, 1), new(1, 0), new(0, 0)]];
        for (int i = 0; i < 4; i++)
        {
            var uv = glb.RawAccessor(prims[i], "TEXCOORD_0");
            Assert.Equal(expectedType[i], uv.GetProperty("componentType").GetInt32());
            if (expectedType[i] != 5126) Assert.True(uv.GetProperty("normalized").GetBoolean());
            var got = glb.Uvs(prims[i]);
            foreach (var e in expectedUv[i])
                Assert.Contains(got, g => MathF.Abs(g.X - e.X) <= GlbFile.UvTolerance && MathF.Abs(g.Y - e.Y) <= GlbFile.UvTolerance);
        }
        Assert.DoesNotContain("KHR_texture_transform", glb.Keys());
    }

    /// <summary>A two-row zigzag strip of <paramref name="vertices"/> unique vertices inside 1 m, on one material.</summary>
    private static SyntheticModel.SurfaceMesh Strip(string material, int vertices, float y0)
    {
        var pos = new Vector3[vertices]; var nrm = new Vector3[vertices]; var uv = new Vector2[vertices];
        int columns = (vertices + 1) / 2;
        for (int i = 0; i < vertices; i++)
        {
            float x = (i / 2) / (float)columns;
            pos[i] = new Vector3(x, y0 + (i % 2) * 0.01f, 0);
            nrm[i] = Vector3.UnitZ;
            uv[i] = new Vector2(x, i % 2);
        }
        var tri = new List<int>();
        for (int i = 0; i + 2 < vertices; i++)
            if (i % 2 == 0) tri.AddRange([i, i + 1, i + 2]); else tri.AddRange([i, i + 2, i + 1]);
        return new SyntheticModel.SurfaceMesh(material, pos, nrm, uv, new (string, float)[]?[vertices], [(0u, tri.ToArray())]);
    }

    private const string DwnModel = "chara/equipment/e9001/model/c0201e9001_dwn.mdl";

    /// <summary>
    /// One material over two meshes of one model with <paramref name="total"/> unique vertices: one geometry group (two
    /// models would be two groups since KAN-42, one per gear item).
    /// </summary>
    private static GlbPackBuilder BigPiece(int total)
        => new GlbPackBuilder()
            .File(TopModel, Model(Strip(TopMaterial, 32768, 0), Strip(TopMaterial, total - 32768, 0.5f)))
            .File(TopMaterialPath, Material(normal: null, index: null, rows: RedRow));

    // [AC-glb-quantize-4] [EDGE-glb-quantize-3] [EDGE-glb-quantize-4] [EDGE-glb-quantize-5] [EDGE-glb-quantize-13]
    [Theory]
    [InlineData(65535, 1)]
    [InlineData(65536, 2)]
    public void Glb_Quantize_SplitsAt65535Vertices(int total, int primitives)
    {
        var r = Export(BigPiece(total));
        var glb = r.Glb;
        AssertQuantizedPositions(glb);
        var prims = glb.Primitives.ToArray();
        Assert.Equal(primitives, prims.Length);
        int material = prims[0].GetProperty("material").GetInt32();
        foreach (var p in prims)
        {
            Assert.Equal(material, p.GetProperty("material").GetInt32());
            var ia = glb.Root.GetProperty("accessors")[p.GetProperty("indices").GetInt32()];
            Assert.Equal(5123, ia.GetProperty("componentType").GetInt32());
            int count = glb.RawAccessor(p, "POSITION").GetProperty("count").GetInt32();
            Assert.InRange(count, 1, 65535);
            Assert.All(glb.Indices(p), i => Assert.InRange(i, 0, count - 1));   // no straddle, no 65535
        }
        int expectedTriangles = (32768 - 2) + (total - 32768 - 2);
        Assert.Equal(expectedTriangles, glb.TriangleCount);

        AssertMatchesFloat(glb, Export(BigPiece(total), floatGeometry: true).Glb);   // every triangle, the chunk border included

        if (total == 65536)   // determinism of the split export
            Assert.Equal(System.IO.File.ReadAllBytes(r.Out), System.IO.File.ReadAllBytes(Export(BigPiece(total)).Out));
    }

    // [AC-glb-quantize-4]
    [Fact]
    public void Glb_Quantize_SmallPrimitives_Uint16()
    {
        foreach (var (pack, small) in new[] { (Coloured(), true), (SmallMix(), true), (MaterialMix(), false) })
        {
            var glb = Export(pack).Glb;
            if (small) AssertQuantizedPositions(glb);
            foreach (var p in glb.Primitives)
                Assert.Equal(5123, glb.Root.GetProperty("accessors")[p.GetProperty("indices").GetInt32()].GetProperty("componentType").GetInt32());
        }
    }

    // [AC-glb-quantize-5] [EDGE-glb-quantize-1]
    [Theory]
    [InlineData(12f, true)]    // span 0..13: half-extent 6.5, quantized
    [InlineData(13f, false)]   // span 0..14: half-extent 7, float positions, identity node
    public void Glb_Quantize_ErrorBound_FloatFallback(float x, bool quantized)
    {
        Assert.Equal(6.5534, RefitCli::Proteus.Refit.Glb.GlbMeshEncoder.MaxHalfExtent);   // s/65534 = 0.1 mm per axis
        var pack = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial, 0), Quad(TopMaterial, x)))
            .File(TopMaterialPath, Material(rows: RedRow)).File(NormalTex, FlatNormal()).File(IndexTex, Flat(4, 4, 0, 255, 0));
        var glb = Export(pack).Glb;
        var p = glb.Primitives.Single();
        var a = glb.RawAccessor(p, "POSITION");
        Assert.Equal(quantized ? 5122 : 5126, a.GetProperty("componentType").GetInt32());
        Assert.Equal(5120, glb.RawAccessor(p, "NORMAL").GetProperty("componentType").GetInt32());
        var node = glb.Root.GetProperty("nodes")[0];
        Assert.Equal(quantized, node.TryGetProperty("scale", out _));
        Assert.Equal(quantized, node.TryGetProperty("translation", out _));
        Assert.True(a.TryGetProperty("min", out _) && a.TryGetProperty("max", out _));
        var pos = glb.Positions(p);
        float tol = quantized ? GlbFile.PositionTolerance : 0f;
        foreach (var e in new[] { Vector3.Zero, new Vector3(x + 1, 1, 0) })
            Assert.Contains(pos, v => MathF.Abs(v.X - e.X) <= tol && MathF.Abs(v.Y - e.Y) <= tol && MathF.Abs(v.Z - e.Z) <= tol);
    }

    // [AC-glb-quantize-1] [EDGE-glb-quantize-11]
    // Every POSITION accessor's min/max equal the extremes of its own stored values (raw integers when quantized, metres
    // in the float fallback): on several primitives, so accessor-order drift in the bounds patch would show.
    [Theory]
    [InlineData("small")]
    [InlineData("split")]
    [InlineData("wide")]
    public void Glb_Quantize_PositionMinMax_PresentAndExact(string scene)
    {
        var pack = scene switch
        {
            "small" => SmallMix(),
            "split" => BigPiece(65536),
            _ => MaterialMix(),
        };
        var glb = Export(pack).Glb;
        Assert.True(glb.Primitives.Count() >= 2);
        foreach (var p in glb.Primitives)
        {
            var a = glb.RawAccessor(p, "POSITION");
            int type = a.GetProperty("componentType").GetInt32();
            Assert.Equal(scene == "wide" ? 5126 : 5122, type);
            var raw = glb.RawValues(p.GetProperty("attributes").GetProperty("POSITION").GetInt32(), 3);
            for (int k = 0; k < 3; k++)
            {
                var axis = Enumerable.Range(0, raw.Length / 3).Select(i => raw[i * 3 + k]).ToArray();
                if (type == 5122)
                {
                    Assert.Equal((long)axis.Min(), a.GetProperty("min")[k].GetInt64());
                    Assert.Equal((long)axis.Max(), a.GetProperty("max")[k].GetInt64());
                }
                else
                {
                    Assert.Equal(axis.Min(), a.GetProperty("min")[k].GetDouble());
                    Assert.Equal(axis.Max(), a.GetProperty("max")[k].GetDouble());
                }
            }
        }
        Assert.Equal(0, glb.Root.GetProperty("scene").GetInt32());
    }

    // [EDGE-glb-quantize-7]
    [Fact]
    public void Glb_Quantize_EqualBuilders_ShareMaterial()
    {
        // Two different .mtrl paths with identical content bake to equal builders: one glTF material.
        var pack = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial, 0), Quad("/mt_c0201e9001_top_b.mtrl", 2)))
            .File(TopMaterialPath, Material(rows: RedRow)).File(Mat("mt_c0201e9001_top_b.mtrl"), Material(rows: RedRow))
            .File(NormalTex, FlatNormal()).File(IndexTex, Flat(4, 4, 0, 255, 0));
        var glb = Export(pack).Glb;
        AssertQuantizedPositions(glb);
        Assert.Single(glb.Materials);
        Assert.Equal(0, Assert.Single(glb.Primitives).GetProperty("material").GetInt32());   // one material, one primitive run
        var seq = glb.MaterialSequence();
        Assert.Equal(4, seq.Count);
        Assert.True(seq[0].PA.X < 1.5f && seq[3].PA.X > 1.5f, "first-use order: the x=0 quad's triangles before the x=2 quad's");
    }

    // [EDGE-glb-quantize-8]
    [Fact]
    public void Glb_Quantize_EncodedDuplicates_Merged_TrianglesKept()
    {
        var a = Quad(TopMaterial, 0);
        var b = a with { Positions = [.. a.Positions.Select(v => v + new Vector3(1e-7f, 0, 0))] };
        var pack = new GlbPackBuilder().File(TopModel, Model(a, b)).File(TopMaterialPath, Material(rows: RedRow))
            .File(NormalTex, FlatNormal()).File(IndexTex, Flat(4, 4, 0, 255, 0));
        var glb = Export(pack).Glb;
        AssertQuantizedPositions(glb);
        var p = glb.Primitives.Single();
        Assert.True(glb.RawAccessor(p, "POSITION").GetProperty("count").GetInt32() < 8);
        Assert.Equal(4, glb.TriangleCount);

        // A 1e-6 m sliver (non-zero area as floats, collapsing once quantized) is still kept.
        var sliver = new SyntheticModel.SurfaceMesh(TopMaterial, [new(0, 0, 0), new(1, 0, 0), new(0.5f, 1e-6f, 0)],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ], [new(0, 0), new(1, 0), new(0.5f, 0)], [null, null, null], [(0u, [0, 1, 2])]);
        var withSliver = Export(new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial, 0), sliver)).File(TopMaterialPath, Material(rows: RedRow))
            .File(NormalTex, FlatNormal()).File(IndexTex, Flat(4, 4, 0, 255, 0))).Glb;
        Assert.Equal(3, withSliver.TriangleCount);
    }

    // [EDGE-glb-quantize-9]
    [Fact]
    public void Glb_Quantize_DiagonalNormal_WithinOneDegree()
    {
        var n = Vector3.Normalize(new Vector3(1, 1, 1));
        var pack = new GlbPackBuilder().File(TopModel, Model(QuadWith(TopMaterial, 0, [new(0, 1), new(1, 1), new(1, 0), new(0, 0)], n)))
            .File(TopMaterialPath, Material(normal: null, index: null, rows: RedRow));
        var glb = Export(pack).Glb;
        AssertQuantizedPositions(glb);
        Assert.All(glb.Normals(glb.Primitives.Single()), g => Assert.True(Vector3.Dot(g, n) >= MathF.Cos(MathF.PI / 180f)));
    }

    // [EDGE-glb-quantize-10]
    [Fact]
    public void Glb_Quantize_VertexLayout_ZeroPaddingBoundsPrintableRuns()
    {
        var glb = Export(SmallMix()).Glb;
        AssertQuantizedPositions(glb);
        foreach (var p in glb.Primitives)
        {
            var a = glb.RawAccessor(p, "POSITION");
            var bv = glb.Root.GetProperty("bufferViews")[a.GetProperty("bufferView").GetInt32()];
            Assert.Equal(16, bv.GetProperty("byteStride").GetInt32());
            int off = bv.TryGetProperty("byteOffset", out var o) ? o.GetInt32() : 0;
            var view = glb.Bytes.AsSpan(glb.BinStart + off, bv.GetProperty("byteLength").GetInt32());
            int run = 0, longest = 0;
            for (int i = 0; i < view.Length; i++)
            {
                if (i % 16 is 6 or 7 or 15) Assert.Equal(0, view[i]);
                run = view[i] is >= 0x20 and <= 0x7E ? run + 1 : 0;
                longest = Math.Max(longest, run);
            }
            Assert.InRange(longest, 0, 7);
        }
    }

    // [EDGE-glb-quantize-12]
    [Fact]
    public void Glb_FloatSeam_NoQuantizationExtension()
    {
        var glb = Export(SmallMix(), floatGeometry: true).Glb;
        Assert.DoesNotContain("KHR_mesh_quantization", Extensions(glb, "extensionsUsed"));
        Assert.DoesNotContain("KHR_mesh_quantization", Extensions(glb, "extensionsRequired"));
        foreach (var p in glb.Primitives)
        {
            foreach (var attr in new[] { "POSITION", "NORMAL", "TEXCOORD_0" })
                Assert.Equal(5126, glb.RawAccessor(p, attr).GetProperty("componentType").GetInt32());
            Assert.Equal(5125, glb.Root.GetProperty("accessors")[p.GetProperty("indices").GetInt32()].GetProperty("componentType").GetInt32());
        }
    }

    // [EDGE-glb-quantize-15]
    [Fact]
    public void Glb_Quantize_OddIndexCount_ViewsAligned()
    {
        var tri = new SyntheticModel.SurfaceMesh(TopMaterial, [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
                                                 [new(0, 0), new(1, 0), new(0, 1)], [null, null, null], [(0u, [0, 1, 2])]);
        var pack = new GlbPackBuilder().File(TopModel, Model(tri, Quad("/mt_c0201e9001_top_b.mtrl", 2)))
            .File(TopMaterialPath, Material(normal: null, index: null, rows: RedRow))
            .File(Mat("mt_c0201e9001_top_b.mtrl"), Material(normal: null, index: null, rows: RedRow, flags: 0x1));
        var r = Export(pack);
        AssertQuantizedPositions(r.Glb);
        foreach (var bv in r.Glb.Root.GetProperty("bufferViews").EnumerateArray())
            Assert.Equal(0, (bv.TryGetProperty("byteOffset", out var o) ? o.GetInt32() : 0) % 4);
        SharpGLTF.Schema2.ModelRoot.ParseGLB(System.IO.File.ReadAllBytes(r.Out));
    }

    // [AC-glb-quantize-2]
    // The test reader's decoding is checked against SharpGLTF's own (strict parse, accessor decode × node world matrix),
    // on a quantized scene and on one past the bound (float positions).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Glb_Quantize_ReaderMatchesSharpGltfDecode(bool wide)
    {
        var pack = wide
            ? new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial, 0), Quad(TopMaterial, 13)))
                .File(TopMaterialPath, Material(rows: RedRow)).File(NormalTex, FlatNormal()).File(IndexTex, Flat(4, 4, 0, 255, 0))
            : SmallMix();
        var r = Export(pack);
        if (wide) Assert.Equal(5126, r.Glb.RawAccessor(r.Glb.Primitives.First(), "POSITION").GetProperty("componentType").GetInt32());
        else AssertQuantizedPositions(r.Glb);
        var model = SharpGLTF.Schema2.ModelRoot.ParseGLB(System.IO.File.ReadAllBytes(r.Out));
        var node = model.LogicalNodes.Single(n => n.Mesh != null);
        var world = node.WorldMatrix;
        var prims = r.Glb.Primitives.ToArray();
        var sprims = node.Mesh.Primitives;
        Assert.Equal(prims.Length, sprims.Count);
        for (int i = 0; i < prims.Length; i++)
        {
            var mine = r.Glb.Positions(prims[i]);
            var theirs = sprims[i].GetVertexAccessor("POSITION").AsVector3Array().Select(v => Vector3.Transform(v, world)).ToArray();
            for (int k = 0; k < mine.Length; k++) Near(theirs[k], mine[k], 1e-6f);
            var mn = r.Glb.Normals(prims[i]);
            var tn = sprims[i].GetVertexAccessor("NORMAL").AsVector3Array().Select(Vector3.Normalize).ToArray();
            for (int k = 0; k < mn.Length; k++) Near(tn[k], mn[k], 1e-6f);
            var mu = r.Glb.Uvs(prims[i]);
            var tu = sprims[i].GetVertexAccessor("TEXCOORD_0").AsVector2Array().ToArray();
            for (int k = 0; k < mu.Length; k++) { Assert.Equal(tu[k].X, mu[k].X, 6); Assert.Equal(tu[k].Y, mu[k].Y, 6); }
        }
    }

    // [AC-glb-quantize-3] [AC-glb-quantize-4]
    // Both chunks of a split material run carry the run's UV kind (classified before chunking).
    [Fact]
    public void Glb_Quantize_SplitRun_SharesUvKind()
    {
        var glb = Export(BigPiece(65536)).Glb;
        AssertQuantizedPositions(glb);
        var kinds = glb.Primitives.Select(p => glb.RawAccessor(p, "TEXCOORD_0").GetProperty("componentType").GetInt32()).Distinct().ToArray();
        Assert.Equal([5123], kinds);
    }

    // [EDGE-glb-quantize-17]
    // Every string in an export's JSON is printable ASCII the default encoder leaves alone, so the bounds patch's
    // re-serialization leaves them byte-identical.
    [Fact]
    public void Glb_BoundsPatch_JsonStringsAscii()
    {
        var glb = Export(MaterialMix()).Glb;
        var stack = new Stack<JsonElement>([glb.Root]);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) { Assert.Matches("^[A-Za-z0-9_]+$", p.Name); stack.Push(p.Value); }
            else if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) stack.Push(x);
            else if (e.ValueKind == JsonValueKind.String) Assert.Matches("^[A-Za-z0-9 ._/:-]*$", e.GetString()!);
        }
    }

    // ---- GlbBoundsPatch ----

    /// <summary>A minimal GLB: the given JSON (space-padded) and a BIN chunk.</summary>
    private static byte[] MiniGlb(string json, byte[] bin)
    {
        var j = System.Text.Encoding.UTF8.GetBytes(json);
        int jl = (j.Length + 3) & ~3, bl = (bin.Length + 3) & ~3;
        var b = new byte[12 + 8 + jl + 8 + bl];
        BitConverter.TryWriteBytes(b.AsSpan(0), 0x46546C67u); BitConverter.TryWriteBytes(b.AsSpan(4), 2u);
        BitConverter.TryWriteBytes(b.AsSpan(8), (uint)b.Length);
        BitConverter.TryWriteBytes(b.AsSpan(12), (uint)jl); BitConverter.TryWriteBytes(b.AsSpan(16), 0x4E4F534Au);
        j.CopyTo(b, 20); b.AsSpan(20 + j.Length, jl - j.Length).Fill((byte)' ');
        BitConverter.TryWriteBytes(b.AsSpan(20 + jl), (uint)bl); BitConverter.TryWriteBytes(b.AsSpan(24 + jl), 0x004E4942u);
        bin.CopyTo(b, 28 + jl);
        return b;
    }

    private const string PatchJson = """{"asset":{"generator":"a+b<c>é\"q","version":"2.0"},"accessors":[{"componentType":5122,"count":3,"type":"VEC3","max":[1,2,3],"min":[0,0,0]},{"componentType":5126,"count":3,"type":"VEC2","x":0.30000001192092896,"y":1e-05,"z":2.50}]}""";

    // [EDGE-glb-quantize-16]
    [Fact]
    public void GlbBoundsPatch_ContainerConsistent()
    {
        var bin = Enumerable.Range(0, 37).Select(i => (byte)i).ToArray();
        var outB = GlbBoundsPatch.Apply(MiniGlb(PatchJson, bin), new Dictionary<int, (double[], double[])> { [0] = ([-32767, -5, 0], [32767, 7, 0]) });
        Assert.Equal((uint)outB.Length, BitConverter.ToUInt32(outB, 8));
        int jl = (int)BitConverter.ToUInt32(outB, 12);
        Assert.Equal(0, jl % 4);
        Assert.Equal(0x004E4942u, BitConverter.ToUInt32(outB, 24 + jl));
        Assert.Equal(outB.Length, 20 + jl + 8 + (int)BitConverter.ToUInt32(outB, 20 + jl));
    }

    // [EDGE-glb-quantize-17]
    [Fact]
    public void GlbBoundsPatch_ReplacesBounds_OtherJsonUnchanged_BinUnchanged()
    {
        var bin = Enumerable.Range(0, 40).Select(i => (byte)(i * 7)).ToArray();
        var outB = GlbBoundsPatch.Apply(MiniGlb(PatchJson, bin), new Dictionary<int, (double[], double[])> { [0] = ([-32767, -5, 0], [32767, 7, 0]) });
        int jl = (int)BitConverter.ToUInt32(outB, 12);
        var text = System.Text.Encoding.UTF8.GetString(outB, 20, jl).TrimEnd(' ');
        using var doc = JsonDocument.Parse(text);
        var acc = doc.RootElement.GetProperty("accessors")[0];
        Assert.Equal("[-32767,-5,0]", acc.GetProperty("min").GetRawText());
        Assert.Equal("[32767,7,0]", acc.GetProperty("max").GetRawText());
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(text, "\"min\"").Count);
        var second = doc.RootElement.GetProperty("accessors")[1];
        Assert.Equal("0.30000001192092896", second.GetProperty("x").GetRawText());
        Assert.Equal("1e-05", second.GetProperty("y").GetRawText());   // copied as written, not re-formatted
        Assert.Equal("2.50", second.GetProperty("z").GetRawText());
        Assert.Equal("a+b<c>é\"q", doc.RootElement.GetProperty("asset").GetProperty("generator").GetString());

        // Padding is spaces; the BIN chunk (header and payload) is copied whole.
        int textLength = System.Text.Encoding.UTF8.GetByteCount(text);
        Assert.All(outB.AsSpan(20 + textLength, jl - textLength).ToArray(), b => Assert.Equal((byte)' ', b));
        var input = MiniGlb(PatchJson, bin);
        int inJl = (int)BitConverter.ToUInt32(input, 12);
        Assert.Equal(input.AsSpan(20 + inJl).ToArray(), outB.AsSpan(20 + jl).ToArray());

        // Without the patched keys, the output's JSON equals the input's.
        var before = System.Text.Json.Nodes.JsonNode.Parse(PatchJson)!;
        var after = System.Text.Json.Nodes.JsonNode.Parse(text)!;
        foreach (var n in new[] { before, after }) { n["accessors"]![0]!.AsObject().Remove("min"); n["accessors"]![0]!.AsObject().Remove("max"); }
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(before, after));
    }

    // [EDGE-glb-quantize-18]
    [Theory]
    [InlineData("magic")]
    [InlineData("version")]
    [InlineData("length")]
    [InlineData("nobin")]
    [InlineData("index")]
    public void GlbBoundsPatch_MalformedInput_Throws(string fault)
    {
        var glb = MiniGlb(PatchJson, [1, 2, 3, 4]);
        var bounds = new Dictionary<int, (double[], double[])> { [fault == "index" ? 5 : 0] = ([0, 0, 0], [1, 1, 1]) };
        if (fault == "magic") glb[0] = 0;
        if (fault == "version") BitConverter.TryWriteBytes(glb.AsSpan(4), 1u);
        if (fault == "length") BitConverter.TryWriteBytes(glb.AsSpan(8), (uint)glb.Length + 4);
        if (fault == "nobin") glb = glb[..^12].ToArray().Also(g => BitConverter.TryWriteBytes(g.AsSpan(8), (uint)g.Length));
        Assert.Throws<InvalidOperationException>(() => GlbBoundsPatch.Apply(glb, bounds));
    }
}

internal static class GlbTestExtensions
{
    public static T Also<T>(this T value, Action<T> act) { act(value); return value; }
}
