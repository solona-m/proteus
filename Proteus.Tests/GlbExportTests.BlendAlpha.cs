extern alias RefitCli;

using System.Linq;
using Xunit;
using static Proteus.Tests.GlbFixtures;
using GlbMaterialBaker = RefitCli::Proteus.Refit.Glb.GlbMaterialBaker;

namespace Proteus.Tests;

/// <summary>
/// Transparency-flagged character.shpk materials (#158): opacity = saturate(normal blue / g_AlphaThreshold), blended
/// where it is sheer, cut at 0.5 where it is effectively binary; other shaders and unflagged materials keep the cut.
/// </summary>
public sealed partial class GlbExportTests
{
    private static string Mode(GlbFile glb, int material = 0)
        => glb.Materials[material].TryGetProperty("alphaMode", out var a) ? a.GetString()! : "OPAQUE";

    private static byte[] BlueRow(params byte[] blues)
        => Tex(blues.Length, 1, (x, _) => ((byte)128, (byte)128, blues[x], (byte)0));

    // [AC-158-glb-blend-alpha-2] [EDGE-158-glb-blend-alpha-9]
    [Theory]
    [InlineData(0x10u)]
    [InlineData(0x1Du)]
    public void Glb_TransparentCharacter_BlendScaledAlpha(uint flags)
    {
        var glb = Bake(Basic(Material(rows: RedRow, threshold: 0.5f, flags: flags), BlueRow(0, 64, 100, 128, 200),
                             Flat(5, 1, 0, 255, 0)));
        Assert.Equal("BLEND", Mode(glb));
        Assert.False(glb.Materials[0].TryGetProperty("alphaCutoff", out _));
        var img = BaseImage(glb);
        Assert.Equal((5, 1), (img.Width, img.Height));
        Assert.Equal(new byte[] { 0, 128, 200, 255, 255 }, Enumerable.Range(0, 5).Select(x => Px(img, x).A).ToArray());
        for (int x = 0; x < 5; x++) { var p = Px(img, x); Near(255, p.R); Near(0, p.G); Near(0, p.B); }
    }

    // [AC-158-glb-blend-alpha-4]
    [Theory]
    [InlineData("characterlegacy.shpk")]
    [InlineData("characterscroll.shpk")]
    [InlineData("characterglass.shpk")]
    public void Glb_TransparentOtherShaders_KeepMask(string shader)
    {
        var mtrl = shader switch
        {
            "characterlegacy.shpk" => Material(shader, index: null, rows: RedRow, threshold: 0.5f, flags: 0x10),
            "characterglass.shpk" => Material(shader, diffuse: DiffuseTex, rows: RedRow, threshold: 0.5f, flags: 0x10),
            _ => Material(shader, rows: RedRow, threshold: 0.5f, flags: 0x10),
        };
        var pack = shader switch
        {
            "characterlegacy.shpk" => Basic(mtrl, FlatNormal(blue: 100)),
            "characterglass.shpk" => Basic(mtrl, FlatNormal(blue: 100), null, Flat(4, 4, 10, 200, 30)),
            _ => Basic(mtrl, FlatNormal(blue: 100), Flat(4, 4, 0, 255, 0)),
        };
        var glb = Bake(pack);
        Assert.Equal("MASK", Mode(glb));
        Assert.Equal(0.5f, glb.Materials[0].TryGetProperty("alphaCutoff", out var cut) ? cut.GetSingle() : 0.5f, 3);
        var p = Px(BaseImage(glb), 0);
        Assert.Equal(100, p.A);
        if (shader == "characterglass.shpk") { Near(10, p.R); Near(200, p.G); Near(30, p.B); }
    }

    // [EDGE-158-glb-blend-alpha-5]
    [Fact]
    public void Glb_TransparentCharacter_NoTable_BlendScaled()
    {
        var mtrl = Material(diffuse: DiffuseTex, tableBytes: 512, additional: 4, threshold: 0.5f, flags: 0x10);
        var glb = Bake(Basic(mtrl, FlatNormal(blue: 100), null, Flat(4, 4, 10, 200, 30)));
        Assert.Equal("BLEND", Mode(glb));
        var p = Px(BaseImage(glb), 0);
        Assert.Equal(200, p.A);
        Near(10, p.R); Near(200, p.G); Near(30, p.B);
    }

    // [EDGE-158-glb-blend-alpha-6]
    [Fact]
    public void Glb_TransparentCharacter_ScaledAfterResample()
    {
        // Column stripes 0/200 average to 100 under the 2:1 box filter, then divide to 200; dividing first would
        // give 0/255 averaged to ~128.
        var stripes = Tex(8, 8, (x, _) => ((byte)128, (byte)128, x % 2 == 0 ? (byte)0 : (byte)200, (byte)0));
        var glb = Bake(Basic(Material(rows: RedRow, threshold: 0.5f, flags: 0x10), stripes, Flat(8, 8, 0, 255, 0)),
                       "--max-texture", "4");
        Assert.Equal("BLEND", Mode(glb));
        var img = BaseImage(glb);
        Assert.Equal((4, 4), (img.Width, img.Height));
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++) Assert.InRange(Px(img, x, y).A, 197, 203);
    }

    // [EDGE-158-glb-blend-alpha-7]
    [Fact]
    public void Glb_TransparentCharacter_ShaderNameCase()
    {
        var glb = Bake(Basic(Material("Character.SHPK", rows: RedRow, threshold: 0.5f, flags: 0x10), FlatNormal(blue: 100),
                             Flat(4, 4, 0, 255, 0)));
        Assert.Equal("BLEND", Mode(glb));
        Assert.Equal(200, Px(BaseImage(glb), 0).A);
    }

    // [EDGE-158-glb-blend-alpha-10]
    [Theory]
    [InlineData("character.shpk", 0.5f)]
    [InlineData("characterglass.shpk", 1f)]
    public void Glb_UntexturedFallback_NeverBlend(string shader, float threshold)
    {
        var mtrl = shader == "character.shpk"
            ? Material(diffuse: null, tableBytes: 512, additional: 4, threshold: threshold, flags: 0x10)
            : Material(shader, diffuse: null, threshold: threshold, flags: 0x10);
        var glb = Bake(Basic(mtrl, FlatNormal(blue: 100)));
        Assert.Equal("OPAQUE", Mode(glb));
        Assert.Null(glb.TextureOf(glb.Materials[0], "pbrMetallicRoughness", "baseColorTexture"));
        Assert.Equal(0.6f, BaseFactor(glb.Materials[0]), 3);
    }

    // [AC-158-glb-blend-alpha-6] [EDGE-158-glb-blend-alpha-11]
    [Theory]
    [InlineData("99-binary", 0.5f, "MASK", -1)]
    [InlineData("98-binary", 0.5f, "BLEND", -1)]
    [InlineData("121", 0.5f, "MASK", 242)]     // divided 242: inside the band
    [InlineData("120", 0.5f, "BLEND", 240)]    // divided 240
    [InlineData("6", 0.5f, "MASK", 12)]       // divided 12
    [InlineData("7", 0.5f, "BLEND", 14)]      // divided 14
    [InlineData("13", 1f, "MASK", 13)]        // at t = 1 opacity is the blue: the band's exact edges
    [InlineData("14", 1f, "BLEND", 14)]
    [InlineData("241", 1f, "BLEND", 241)]
    [InlineData("242", 1f, "MASK", 242)]
    public void Glb_NearBinary_Boundary(string pattern, float threshold, string mode, int flatAlpha)
    {
        byte[] blues = Enumerable.Range(0, 100).Select(i => pattern switch
        {
            "99-binary" => i == 99 ? (byte)64 : i % 2 == 0 ? (byte)0 : (byte)255,
            "98-binary" => i >= 98 ? (byte)64 : i % 2 == 0 ? (byte)0 : (byte)255,
            _ => byte.Parse(pattern),
        }).ToArray();
        var glb = Bake(Basic(Material(rows: RedRow, threshold: threshold, flags: 0x10), BlueRow(blues),
                             Flat(100, 1, 0, 255, 0)));
        Assert.Equal(mode, Mode(glb));
        if (mode == "MASK") Assert.Equal(0.5f, glb.Materials[0].TryGetProperty("alphaCutoff", out var cut) ? cut.GetSingle() : 0.5f, 3);
        var img = BaseImage(glb);
        for (int x = 0; x < 100; x++) Assert.Equal(GlbMaterialBaker.Opacity(blues[x], threshold), Px(img, x).A);
        if (pattern == "99-binary") Assert.Equal(128, Px(img, 99).A);
        if (flatAlpha >= 0) Assert.Equal(flatAlpha, Px(img, 0).A);   // the literal divided byte
    }

    // [EDGE-158-glb-blend-alpha-12]
    [Fact]
    public void Glb_Opacity_IdentityAtOne()
    {
        for (int b = 0; b < 256; b++)
        {
            Assert.Equal(b, GlbMaterialBaker.Opacity((byte)b, 1f));
            Assert.Equal(b, GlbMaterialBaker.Opacity((byte)b, null));
        }
    }

    // [AC-158-glb-blend-alpha-4]
    // D6's own BLEND (a flagged non-character material at t >= 1) is not demoted, binary alpha or not.
    [Theory]
    [InlineData("characterglass.shpk")]
    [InlineData("characterlegacy.shpk")]
    public void Glb_TransparentOtherShaders_BinaryBlend_NotDemoted(string shader)
    {
        var glb = shader == "characterglass.shpk"
            ? Bake(Basic(Material(shader, diffuse: DiffuseTex, rows: RedRow, threshold: 1f, flags: 0x10), FlatNormal(blue: 255),
                         null, Flat(4, 4, 10, 200, 30)))
            : Bake(Basic(Material(shader, index: null, rows: RedRow, threshold: 1f, flags: 0x10), FlatNormal(blue: 255)));
        Assert.Equal("BLEND", Mode(glb));
        Assert.Equal(255, Px(BaseImage(glb), 0).A);
    }
}
