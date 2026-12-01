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
        Assert.Equal(ExpectedMaterialSignature, MaterialSignature(glb));
    }

    private const string ExpectedMaterialSignature = """
        materials=[{"alphaMode":"MASK","doubleSided":true,"emissiveFactor":[1,1,1],"emissiveTexture":{"index":1},"normalTexture":{"index":0},"pbrMetallicRoughness":{"baseColorTexture":{"index":2},"metallicRoughnessTexture":{"index":3}}},{"alphaMode":"BLEND","doubleSided":true,"normalTexture":{"index":4},"pbrMetallicRoughness":{"baseColorTexture":{"index":5},"metallicRoughnessTexture":{"index":6}}},{"doubleSided":true,"pbrMetallicRoughness":{"baseColorFactor":[0.6,0.6,0.6,1],"metallicFactor":0,"roughnessFactor":0.800000011920929}},{"emissiveFactor":[1,1,1],"emissiveTexture":{"index":1},"normalTexture":{"index":0},"pbrMetallicRoughness":{"baseColorTexture":{"index":7},"metallicRoughnessTexture":{"index":3}}}]
        textures=[{"source":0},{"source":1},{"source":2},{"source":3},{"source":4},{"source":5},{"source":6},{"source":7}]
        samplers=-
        images=EE615318F6C78F08:image/png,E248E4A35D22B868:image/png,ADB034E5D3FA1D5C:image/png,C895937FF3E6F6C5:image/png,F1B1B1DD16FB27E8:image/png,0C5D96CD1FC762DC:image/png,7CCD50D2A70F2496:image/png,3D7E059994738D9D:image/png
        """;
}
