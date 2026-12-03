extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.GlbFixtures;
using GlbMaterialBaker = RefitCli::Proteus.Refit.Glb.GlbMaterialBaker;

namespace Proteus.Tests;

/// <summary>The colour bake: table rows through the index map, alpha, normals, sizes and shader dispatch.</summary>
public sealed partial class GlbExportTests
{
    private static void Near(int expected, byte actual, int tolerance = 2)
        => Assert.InRange(actual, Math.Max(0, expected - tolerance), Math.Min(255, expected + tolerance));

    private static (byte R, byte G, byte B, byte A) Px(StbImageSharp.ImageResult img, int x, int y = 0)
    {
        int o = (y * img.Width + x) * 4;
        return (img.Data[o], img.Data[o + 1], img.Data[o + 2], img.Data[o + 3]);
    }

    private static int Srgb(float linear) => GlbMaterialBaker.ToSrgb8(linear);

    private GlbFile Bake(GlbPackBuilder pack, params string[] extra)
    {
        var r = Run(Pack(pack, Guid.NewGuid().ToString("N") + ".pmp"), Out(Guid.NewGuid().ToString("N") + ".glb"), extra);
        Assert.True(r.Code == 0, r.Stdout + r.Stderr);
        return r.Glb;
    }

    private static StbImageSharp.ImageResult BaseImage(GlbFile glb, int material = 0)
        => glb.TextureOf(glb.Materials[material], "pbrMetallicRoughness", "baseColorTexture")
           ?? throw new Xunit.Sdk.XunitException("no base colour texture");

    // [AC-glb-export-4]
    [Fact]
    public void Glb_BaseColour_FromTableThroughId_LinearLerp()
    {
        var rows = new Dictionary<int, Row>
        {
            [0] = new Row(new Vector3(1, 0, 0)), [1] = new Row(Vector3.Zero), [2] = new Row(new Vector3(0.214f)),
        };
        (byte, byte, byte, byte)[] id = [(0, 255, 0, 255), (0, 0, 0, 255), (0, 128, 0, 255), (17, 255, 0, 255)];
        var glb = Bake(Basic(Material(rows: rows), FlatNormal(4, 1), Tex(4, 1, (x, _) => id[x])));
        var img = BaseImage(glb);
        Assert.Equal(4, img.Width);
        var a = Px(img, 0); Near(255, a.R); Near(0, a.G); Near(0, a.B);
        var b = Px(img, 1); Near(0, b.R);
        var mid = Px(img, 2); Near(Srgb(128 / 255f), mid.R); Assert.InRange(mid.R, 185, 191);   // linear midpoint, not 128
        var pair2 = Px(img, 3); Near(128, pair2.R); Near(128, pair2.G); Near(128, pair2.B);
    }

    // [AC-glb-export-4]
    [Fact]
    public void Glb_BaseTexture_TimesRow()
    {
        var red = Bake(Basic(Material(diffuse: DiffuseTex, rows: RedRow), FlatNormal(), Flat(4, 4, 0, 255, 0), Flat(4, 4, 188, 188, 188)));
        var p = Px(BaseImage(red), 0);
        Near(188, p.R); Near(0, p.G); Near(0, p.B);

        var white = new Dictionary<int, Row> { [0] = new Row(Vector3.One) };
        var tex = Tex(4, 4, (x, y) => ((byte)(x * 60), (byte)(y * 60), 77, 255));
        var same = Px(BaseImage(Bake(Basic(Material(diffuse: DiffuseTex, rows: white), FlatNormal(), Flat(4, 4, 0, 255, 0), tex))), 3, 2);
        Near(180, same.R, 1); Near(120, same.G, 1); Near(77, same.B, 1);
    }

    // [AC-glb-export-4] [EDGE-glb-export-36]
    [Fact]
    public void Glb_MetalRough_And_Emissive_FromRows()
    {
        var rows = new Dictionary<int, Row>
        {
            [0] = new Row(Vector3.One, new Vector3(2, 1, 0), Roughness: 0.25f, Metalness: 1f),
            [2] = new Row(Vector3.One, Vector3.Zero, Roughness: 1f, Metalness: 0f),
        };
        var glb = Bake(Basic(Material(rows: rows), FlatNormal(2, 1), Tex(2, 1, (x, _) => ((byte)(x * 17), 255, 0, 255))));
        var m = glb.Materials[0];
        var mr = glb.TextureOf(m, "pbrMetallicRoughness", "metallicRoughnessTexture")!;
        Near(64, Px(mr, 0).G); Near(255, Px(mr, 0).B);
        Near(255, Px(mr, 1).G); Near(0, Px(mr, 1).B);
        var em = glb.TextureOf(m, "emissiveTexture")!;
        Near(255, Px(em, 0).R); Near(Srgb(0.5f), Px(em, 0).G); Near(0, Px(em, 1).R);
        Assert.Equal(2f, m.GetProperty("extensions").GetProperty("KHR_materials_emissive_strength")
                          .GetProperty("emissiveStrength").GetSingle(), 2);

        var uniform = Bake(Basic(Material(rows: new Dictionary<int, Row> { [0] = new Row(Vector3.One, Vector3.Zero, 0.4f, 0.5f) }),
                                 FlatNormal(), Flat(4, 4, 0, 255, 0)));
        var u = uniform.Materials[0];
        Assert.Null(uniform.TextureOf(u, "pbrMetallicRoughness", "metallicRoughnessTexture"));
        Assert.Null(uniform.TextureOf(u, "emissiveTexture"));
        Assert.Equal(0.4f, u.GetProperty("pbrMetallicRoughness").GetProperty("roughnessFactor").GetSingle(), 2);
        Assert.Equal(0.5f, u.GetProperty("pbrMetallicRoughness").GetProperty("metallicFactor").GetSingle(), 2);
    }

    // [AC-glb-export-4]
    [Fact]
    public void Glb_Normal_FromPack_ZRebuilt()
    {
        (byte, byte, byte, byte)[] n = [(128, 128, 255, 0), (200, 100, 255, 0)];
        var glb = Bake(Basic(Material(rows: RedRow), Tex(2, 1, (x, _) => n[x]), Flat(2, 1, 0, 255, 0)));
        var img = glb.TextureOf(glb.Materials[0], "normalTexture")!;
        var flat = Px(img, 0);
        Near(128, flat.R); Near(128, flat.G); Near(255, flat.B);
        var tilt = Px(img, 1);
        Assert.Equal(200, tilt.R);
        float x = 200 / 255f * 2 - 1, y = (GlbMaterialBaker.FlipNormalGreen ? 155 : 100) / 255f * 2 - 1;
        Near((int)MathF.Round((MathF.Sqrt(1 - x * x - y * y) * 0.5f + 0.5f) * 255), tilt.B);
    }

    // [AC-glb-export-4]
    [Fact]
    public void Glb_NormalGreen_FollowsMeasuredRule()
    {
        var glb = Bake(Basic(Material(rows: RedRow), Tex(1, 1, (_, _) => (128, 200, 255, 0)), Flat(1, 1, 0, 255, 0)));
        var g = Px(glb.TextureOf(glb.Materials[0], "normalTexture")!, 0).G;
        // GlbLocal_BinormalHandedness measured it on real models: 6 of 62569 stored binormals agree with +dP/dv
        // (0.0%), so the game's green already runs as glTF's. Pinned here, where CI runs.
        Assert.False(GlbMaterialBaker.FlipNormalGreen);
        Assert.Equal(200, g);
    }

    // [AC-glb-export-6]
    [Fact]
    public void Glb_TexturesCapped_AspectKept()
    {
        var glb = Bake(Basic(Material(rows: RedRow), FlatNormal(512, 256), Flat(512, 256, 0, 255, 0)), "--max-texture", "128");
        for (int i = 0; i < glb.ImageCount; i++) { Assert.Equal(128, glb.Image(i).Width); Assert.Equal(64, glb.Image(i).Height); }

        var wide = Bake(Basic(Material(rows: RedRow), FlatNormal(2050, 4), Flat(2050, 4, 0, 255, 0)));
        for (int i = 0; i < wide.ImageCount; i++) { Assert.Equal(2048, wide.Image(i).Width); Assert.Equal(4, wide.Image(i).Height); }
    }

    // [AC-glb-export-6]
    [Fact]
    public void Glb_LaceAlpha_MaskMode()
    {
        var checker = Tex(4, 4, (x, y) => ((byte)128, (byte)128, (x + y) % 2 == 0 ? (byte)255 : (byte)0, (byte)0));
        var glb = Bake(Basic(Material(rows: RedRow, threshold: 0.5f), checker, Flat(4, 4, 0, 255, 0)));
        var m = glb.Materials[0];
        Assert.Equal("MASK", m.GetProperty("alphaMode").GetString());
        Assert.Equal(0.5f, m.TryGetProperty("alphaCutoff", out var c) ? c.GetSingle() : 0.5f, 3);
        var img = BaseImage(glb);
        Assert.Equal(255, Px(img, 0, 0).A);
        Assert.Equal(0, Px(img, 1, 0).A);
    }

    // [EDGE-glb-export-10]
    [Fact]
    public void Glb_NoGatedTable_UsesDiffuseOrFallback()
    {
        var diffuse = Flat(4, 4, 10, 200, 30);
        var legacy512 = Material(diffuse: DiffuseTex, tableBytes: 512, additional: 4);
        var fooled = Material(diffuse: DiffuseTex, tableBytes: 512, additional: 4, extraConstants: 40);
        Assert.True(GearMaterialWriter.ColorTableStart(fooled) >= 0, "the padded legacy material passes the length test");
        foreach (var mtrl in new[] { legacy512, fooled })
        {
            var glb = Bake(Basic(mtrl, FlatNormal(), null, diffuse));
            var p = Px(BaseImage(glb), 0);
            Near(10, p.R); Near(200, p.G); Near(30, p.B);
            Assert.Null(glb.TextureOf(glb.Materials[0], "pbrMetallicRoughness", "metallicRoughnessTexture"));
            Assert.Null(glb.TextureOf(glb.Materials[0], "emissiveTexture"));
        }
        var none = Bake(Basic(Material(diffuse: null, tableBytes: 512, additional: 4), FlatNormal()));
        Assert.Equal(0.6f, BaseFactor(none.Materials[0]), 3);
    }

    // [EDGE-glb-export-11] [AC-glb-legacy-id-4] [EDGE-glb-legacy-id-3]
    [Fact]
    public void Glb_NoId_Rows()
    {
        var rows = new Dictionary<int, Row> { [0] = new Row(new Vector3(1, 0, 0)), [2] = new Row(new Vector3(0, 1, 0)) };
        var noId = Bake(Basic(Material(rows: rows), FlatNormal()));
        var p = Px(BaseImage(noId), 0); Near(255, p.R); Near(0, p.G);

        var legacy = Bake(Basic(Material("characterlegacy.shpk", index: null, rows: rows), FlatNormal(alpha: 17)));
        var l = Px(BaseImage(legacy), 0); Near(0, l.R); Near(255, l.G);

        var bare = Bake(Basic(Material("characterlegacy.shpk", normal: null, index: null, rows: rows)));
        Assert.Equal(1f, BaseFactor(bare.Materials[0]), 3);
        Assert.Equal(0f, bare.Materials[0].GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor")[1].GetSingle(), 3);
    }

    // [EDGE-glb-export-12]
    [Theory]
    [InlineData(16)]
    [InlineData(18)]
    public void Glb_LossyIdRed_Rounded(byte red)
    {
        var rows = new Dictionary<int, Row> { [0] = new Row(new Vector3(1, 0, 0)), [2] = new Row(new Vector3(0, 0, 1)) };
        var p = Px(BaseImage(Bake(Basic(Material(rows: rows), FlatNormal(), Flat(4, 4, red, 255, 0)))), 0);
        Near(0, p.R); Near(255, p.B);
    }

    // [EDGE-glb-export-13]
    [Fact]
    public void Glb_HdrAndNaNRows_Clamped()
    {
        var rows = new Dictionary<int, Row> { [0] = new Row(new Vector3(3, -1, float.NaN)) };
        var glb = Bake(Basic(Material(rows: rows), FlatNormal(), Flat(4, 4, 0, 255, 0)));
        var p = Px(BaseImage(glb), 0);
        Assert.Equal((255, 0, 0), (p.R, p.G, p.B));
        var m = glb.Materials[0];
        Assert.False(m.TryGetProperty("emissiveTexture", out _));
        Assert.False(m.TryGetProperty("emissiveFactor", out _));
        Assert.False(m.TryGetProperty("extensions", out _));
    }

    // [EDGE-glb-export-14]
    [Fact]
    public void Glb_MixedSizes_OneBakeSize_NoUpscale()
    {
        var pack = Basic(Material(rows: RedRow), FlatNormal(256, 128), Flat(64, 64, 0, 255, 0));
        var full = Bake(pack);
        for (int i = 0; i < full.ImageCount; i++) Assert.Equal((256, 128), (full.Image(i).Width, full.Image(i).Height));
        var capped = Bake(pack, "--max-texture", "100");
        for (int i = 0; i < capped.ImageCount; i++) Assert.Equal((100, 50), (capped.Image(i).Width, capped.Image(i).Height));
    }

    // [EDGE-glb-export-15] (amended by 158-glb-blend-alpha: a transparency-flagged character.shpk material divides)
    // [AC-158-glb-blend-alpha-3] [AC-158-glb-blend-alpha-4] [AC-158-glb-blend-alpha-5] [AC-158-glb-blend-alpha-6]
    // [EDGE-158-glb-blend-alpha-1] [EDGE-158-glb-blend-alpha-2] [EDGE-158-glb-blend-alpha-3] [EDGE-158-glb-blend-alpha-4]
    // [EDGE-158-glb-blend-alpha-8]
    // -1 marks an absent threshold; every other value (NaN, infinity, negatives included) is written to the material.
    [Theory]
    [InlineData(0.3f, 0u, "MASK", 0.3f, 100)]
    [InlineData(0.3f, 0x0Du, "MASK", 0.3f, 100)]
    [InlineData(0.3f, 0x10u, "MASK", 0.5f, 255)]    // divided flat blue saturates: near-binary, so a cut at 0.5
    [InlineData(0.5f, 0x10u, "BLEND", 0f, 200)]
    [InlineData(1f, 0x10u, "BLEND", 0f, 100)]
    [InlineData(2f, 0x10u, "BLEND", 0f, 50)]
    [InlineData(1f, 0u, "MASK", 1f - 1f / 512f, 100)]
    [InlineData(2f, 0u, "MASK", 1f - 1f / 512f, 100)]
    [InlineData(0f, 0u, "OPAQUE", 0f, 255)]
    [InlineData(-1f, 0u, "OPAQUE", 0f, 255)]
    [InlineData(0f, 0x10u, "MASK", 0.004f, 100)]
    [InlineData(-1f, 0x10u, "MASK", 0.004f, 100)]
    [InlineData(-0.5f, 0x10u, "MASK", 0.004f, 100)]
    [InlineData(float.NaN, 0x10u, "MASK", 0.004f, 100)]
    [InlineData(float.PositiveInfinity, 0x10u, "MASK", 0.004f, 100)]
    [InlineData(1e-4f, 0x10u, "MASK", 0.5f, 255)]
    [InlineData(1e-45f, 0x10u, "MASK", 0.5f, 255)]
    public void Glb_AlphaModes(float threshold, uint flags, string mode, float cutoff, int alpha)
    {
        float? t = threshold == -1f ? null : threshold;
        var glb = Bake(Basic(Material(rows: RedRow, threshold: t, flags: flags), FlatNormal(blue: 100), Flat(4, 4, 0, 255, 0)));
        var m = glb.Materials[0];
        Assert.Equal(mode, m.TryGetProperty("alphaMode", out var a) ? a.GetString() : "OPAQUE");
        if (mode == "MASK") Assert.Equal(cutoff, m.TryGetProperty("alphaCutoff", out var c) ? c.GetSingle() : 0.5f, 3);
        else Assert.False(m.TryGetProperty("alphaCutoff", out _));
        Assert.Equal(alpha, Px(BaseImage(glb), 0).A);

        var noNormal = Bake(Basic(Material(normal: null, rows: RedRow, threshold: 0.3f, flags: flags), null, Flat(4, 4, 0, 255, 0)));
        Assert.False(noNormal.Materials[0].TryGetProperty("alphaMode", out var none) && none.GetString() != "OPAQUE");
    }

    // [EDGE-glb-export-16]
    [Theory]
    [InlineData(0x01u, false)]
    [InlineData(0x00u, true)]
    public void Glb_DoubleSided_FromHideBackfaces(uint flags, bool doubleSided)
    {
        var m = Bake(Basic(Material(rows: RedRow, flags: flags), FlatNormal(), Flat(4, 4, 0, 255, 0))).Materials[0];
        Assert.Equal(doubleSided, m.TryGetProperty("doubleSided", out var d) && d.GetBoolean());
    }

    // [EDGE-glb-export-35] [EDGE-glb-legacy-id-8] (the no-_id legacy path)
    [Fact]
    public void Glb_ShaderDispatch()
    {
        var legacyRows = new Dictionary<int, Row> { [0] = new Row(Vector3.One, Field3: 64f, Metalness: 1f) };
        var legacy = Bake(Basic(Material("characterlegacy.shpk", index: null, rows: legacyRows), FlatNormal()));
        var pbr = legacy.Materials[0].GetProperty("pbrMetallicRoughness");
        Assert.Equal(CharacterShaderUpgrade.RoughnessFromShininess(64f), pbr.GetProperty("roughnessFactor").GetSingle(), 2);
        Assert.Equal(0f, pbr.TryGetProperty("metallicFactor", out var mf) ? mf.GetSingle() : 1f, 3);

        var glass = Bake(Basic(Material("characterglass.shpk", diffuse: DiffuseTex, rows: RedRow), FlatNormal(), null, Flat(4, 4, 5, 6, 7)));
        var gp = Px(BaseImage(glass), 0); Near(5, gp.R); Near(6, gp.G); Near(7, gp.B);
        Assert.Null(glass.TextureOf(glass.Materials[0], "pbrMetallicRoughness", "metallicRoughnessTexture"));

        var glow = new Dictionary<int, Row> { [0] = new Row(new Vector3(1, 0, 0), new Vector3(1, 1, 1)) };
        var scroll = Bake(Basic(Material("characterscroll.shpk", rows: glow), FlatNormal(), Flat(4, 4, 0, 255, 0)));
        Near(255, Px(BaseImage(scroll), 0).R);
        Assert.False(scroll.Materials[0].TryGetProperty("emissiveFactor", out _));
        Assert.False(scroll.Materials[0].TryGetProperty("emissiveTexture", out _));
        var character = Bake(Basic(Material(rows: glow), FlatNormal(), Flat(4, 4, 0, 255, 0)));
        Assert.True(character.Materials[0].TryGetProperty("emissiveFactor", out _));
    }
}
