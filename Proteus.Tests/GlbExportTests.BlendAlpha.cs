extern alias RefitCli;

using System;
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
        // Row 0 carries the blues under test; rows 1-5 are a sheer block (blue 100) so the material has a sheer region.
        byte[] blues = [0, 64, 100, 128, 200];
        var normal = Tex(5, 6, (x, y) => ((byte)128, (byte)128, y == 0 ? blues[x] : (byte)100, (byte)0));
        var glb = Bake(Basic(Material(rows: RedRow, threshold: 0.5f, flags: flags), normal, Flat(5, 6, 0, 255, 0)));
        Assert.Equal("BLEND", Mode(glb));
        Assert.False(glb.Materials[0].TryGetProperty("alphaCutoff", out _));
        var img = BaseImage(glb);
        Assert.Equal((5, 6), (img.Width, img.Height));
        Assert.Equal(new byte[] { 0, 128, 200, 255, 255 }, Enumerable.Range(0, 5).Select(x => Px(img, x).A).ToArray());
        for (int x = 0; x < 5; x++) { var p = Px(img, x); Near(255, p.R); Near(0, p.G); Near(0, p.B); }
    }

    // [AC-158-glb-blend-alpha-4] [AC-glb-legacy-sheer-4] (characterlegacy blends too since glb-legacy-sheer)
    [Theory]
    [InlineData("characterscroll.shpk")]
    [InlineData("characterglass.shpk")]
    public void Glb_TransparentOtherShaders_KeepMask(string shader)
    {
        var mtrl = shader switch
        {
            "characterglass.shpk" => Material(shader, diffuse: DiffuseTex, rows: RedRow, threshold: 0.5f, flags: 0x10),
            _ => Material(shader, rows: RedRow, threshold: 0.5f, flags: 0x10),
        };
        var pack = shader switch
        {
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
        // Left half: column stripes 0/200, which average to 100 under the 2:1 box filter and then divide to 200;
        // dividing first would give 0/255 averaged to ~128. Right half: a sheer block (blue 100) keeping it BLEND.
        var normal = Tex(16, 8, (x, _) => ((byte)128, (byte)128, x >= 8 ? (byte)100 : x % 2 == 0 ? (byte)0 : (byte)200, (byte)0));
        var glb = Bake(Basic(Material(rows: RedRow, threshold: 0.5f, flags: 0x10), normal, Flat(16, 8, 0, 255, 0)),
                       "--max-texture", "8");
        Assert.Equal("BLEND", Mode(glb));
        var img = BaseImage(glb);
        Assert.Equal((8, 4), (img.Width, img.Height));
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

    /// <summary>A size×size normal of <paramref name="background"/> blue with a centred k×k block of blue 100 (divided
    /// 200 at t 0.5: in between).</summary>
    private static byte[] BlockNormal(int size, int k, byte background)
    {
        int lo = (size - k) / 2;
        return Tex(size, size, (x, y) => ((byte)128, (byte)128,
                                          x >= lo && x < lo + k && y >= lo && y < lo + k ? (byte)100 : background, (byte)0));
    }

    // [AC-158-glb-blend-alpha-6] [EDGE-158-glb-blend-alpha-11]
    [Theory]
    [InlineData("block5", "BLEND")]    // a 5x5 in-between block on clear: its centre is sheer, 1 of 25 drawn = 4%
    [InlineData("block4", "MASK")]     // 4x4: no texel has a whole 5x5 in-between neighbourhood
    [InlineData("dither", "MASK")]     // fine mesh (in between on a checker with clear): no sheer region
    [InlineData("share-over", "BLEND")] // 9x9 block on opaque 30x30: 25 sheer of 900 drawn = 2.8%
    [InlineData("share-under", "MASK")] // 8x8: 16 of 900 = 1.8%
    [InlineData("flat-clear", "MASK")]  // nothing drawn
    public void Glb_Sheer_Boundary(string pattern, string mode)
    {
        byte[] normal = pattern switch
        {
            "block5" => BlockNormal(20, 5, 0),
            "block4" => BlockNormal(20, 4, 0),
            "dither" => Tex(20, 20, (x, y) => ((byte)128, (byte)128, (x + y) % 2 == 0 ? (byte)100 : (byte)0, (byte)0)),
            "share-over" => BlockNormal(30, 9, 255),
            "share-under" => BlockNormal(30, 8, 255),
            _ => FlatNormal(20, 20, blue: 0),
        };
        int size = pattern.StartsWith("share", StringComparison.Ordinal) ? 30 : 20;
        var glb = Bake(Basic(Material(rows: RedRow, threshold: 0.5f, flags: 0x10), normal, Flat(size, size, 0, 255, 0)));
        Assert.Equal(mode, Mode(glb));
        if (mode == "MASK")
            Assert.Equal(0.5f, glb.Materials[0].TryGetProperty("alphaCutoff", out var cut) ? cut.GetSingle() : 0.5f, 3);
        else Assert.False(glb.Materials[0].TryGetProperty("alphaCutoff", out _));
        // The alpha bytes are the divided ones whichever the mode.
        var img = BaseImage(glb);
        int lo = pattern == "share-over" ? (30 - 9) / 2 : pattern == "share-under" ? (30 - 8) / 2 : 9;
        if (pattern != "flat-clear" && pattern != "dither") Assert.Equal(200, Px(img, lo, lo).A);
        if (pattern.StartsWith("share", StringComparison.Ordinal)) Assert.Equal(255, Px(img, 0, 0).A);
    }

    // [EDGE-158-glb-blend-alpha-13]
    // The sheer share is measured on the normal at its own resolution: --max-texture never changes the mode.
    [Theory]
    [InlineData(9, "BLEND")]
    [InlineData(8, "MASK")]
    public void Glb_Sheer_IndependentOfMaxTexture(int k, string mode)
    {
        var pack = Basic(Material(rows: RedRow, threshold: 0.5f, flags: 0x10), BlockNormal(30, k, 255), Flat(30, 30, 0, 255, 0));
        foreach (var cap in new[] { "2048", "16", "4" })
            Assert.Equal(mode, Mode(Bake(pack, "--max-texture", cap)));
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

    // [AC-158-glb-blend-alpha-4] [AC-glb-legacy-sheer-4]
    // D6's own BLEND (a flagged glass material at t >= 1) is not demoted, binary alpha or not.
    [Fact]
    public void Glb_TransparentOtherShaders_BinaryBlend_NotDemoted()
    {
        var glb = Bake(Basic(Material("characterglass.shpk", diffuse: DiffuseTex, rows: RedRow, threshold: 1f, flags: 0x10),
                             FlatNormal(blue: 255), null, Flat(4, 4, 10, 200, 30)));
        Assert.Equal("BLEND", Mode(glb));
        Assert.Equal(255, Px(BaseImage(glb), 0).A);
    }

    // ---- characterlegacy.shpk (glb-legacy-sheer): the same blend divide as character.shpk ----

    // [AC-glb-legacy-sheer-1] [EDGE-glb-legacy-sheer-1]
    [Theory]
    [InlineData(0x10u)]
    [InlineData(0x1Cu)]
    public void Glb_TransparentLegacy_BlendScaledAlpha(uint flags)
    {
        byte[] blues = [0, 64, 100, 128, 200];
        var normal = Tex(5, 6, (x, y) => ((byte)128, (byte)128, y == 0 ? blues[x] : (byte)100, (byte)0));
        var glb = Bake(Basic(Material("characterlegacy.shpk", index: null, rows: RedRow, threshold: 0.5f, flags: flags), normal));
        Assert.Equal("BLEND", Mode(glb));
        Assert.False(glb.Materials[0].TryGetProperty("alphaCutoff", out _));
        var img = BaseImage(glb);
        Assert.Equal(new byte[] { 0, 128, 200, 255, 255 }, Enumerable.Range(0, 5).Select(x => Px(img, x).A).ToArray());
    }

    // [AC-glb-legacy-sheer-2]
    [Fact]
    public void Glb_TransparentLegacy_SolidDemoted()
    {
        var glb = Bake(Basic(Material("characterlegacy.shpk", index: null, rows: RedRow, threshold: 0.5f, flags: 0x10),
                             BlockNormal(30, 8, 255)));
        Assert.Equal("MASK", Mode(glb));
        Assert.Equal(0.5f, glb.Materials[0].TryGetProperty("alphaCutoff", out var cut) ? cut.GetSingle() : 0.5f, 3);
        var img = BaseImage(glb);
        Assert.Equal(200, Px(img, 15, 15).A);
        Assert.Equal(255, Px(img, 0, 0).A);
    }

    // [AC-glb-legacy-sheer-3]
    [Fact]
    public void Glb_UnflaggedLegacy_KeepsD6()
    {
        var glb = Bake(Basic(Material("characterlegacy.shpk", index: null, rows: RedRow, threshold: 0.5f, flags: 0x1),
                             FlatNormal(blue: 100)));
        Assert.Equal("MASK", Mode(glb));
        Assert.Equal(0.5f, glb.Materials[0].TryGetProperty("alphaCutoff", out var cut) ? cut.GetSingle() : 0.5f, 3);
        Assert.Equal(100, Px(BaseImage(glb), 0).A);
    }

    // [EDGE-glb-legacy-sheer-3] [EDGE-glb-legacy-id-9] (the no-_id case; Glb_Legacy_WithId_BinaryBlend_Demoted has the _id one)
    [Fact]
    public void Glb_TransparentLegacy_BinaryBlend_Demoted()
    {
        var glb = Bake(Basic(Material("characterlegacy.shpk", index: null, rows: RedRow, threshold: 1f, flags: 0x10),
                             FlatNormal(blue: 255)));
        Assert.Equal("MASK", Mode(glb));
        Assert.Equal(0.5f, glb.Materials[0].TryGetProperty("alphaCutoff", out var cut) ? cut.GetSingle() : 0.5f, 3);
        Assert.Equal(255, Px(BaseImage(glb), 0).A);
    }

    // [EDGE-glb-legacy-sheer-4]
    [Fact]
    public void Glb_TransparentLegacy_SheerAtOne()
    {
        var glb = Bake(Basic(Material("characterlegacy.shpk", index: null, rows: RedRow, threshold: 1f, flags: 0x10),
                             FlatNormal(blue: 100)));
        Assert.Equal("BLEND", Mode(glb));
        Assert.Equal(100, Px(BaseImage(glb), 0).A);
    }

    // [EDGE-glb-legacy-sheer-5]
    [Fact]
    public void Glb_TransparentLegacy_ZeroThreshold()
    {
        var glb = Bake(Basic(Material("characterlegacy.shpk", index: null, rows: RedRow, threshold: 0f, flags: 0x10),
                             FlatNormal(blue: 100)));
        Assert.Equal("MASK", Mode(glb));
        Assert.Equal(0.004f, glb.Materials[0].GetProperty("alphaCutoff").GetSingle(), 3);
        Assert.Equal(100, Px(BaseImage(glb), 0).A);
    }

    // [EDGE-glb-legacy-sheer-6]
    [Fact]
    public void Glb_TransparentLegacy_ShaderNameCase()
    {
        var glb = Bake(Basic(Material("CharacterLegacy.SHPK", index: null, rows: RedRow, threshold: 0.5f, flags: 0x10),
                             FlatNormal(blue: 100)));
        Assert.Equal("BLEND", Mode(glb));
        Assert.Equal(200, Px(BaseImage(glb), 0).A);
    }

    // [EDGE-glb-legacy-sheer-7]
    [Fact]
    public void Glb_TransparentLegacy_NoTable_BlendScaled()
    {
        var mtrl = Material("characterlegacy.shpk", diffuse: DiffuseTex, tableBytes: 512, additional: 4, threshold: 0.5f, flags: 0x10);
        var glb = Bake(Basic(mtrl, FlatNormal(blue: 100), null, Flat(4, 4, 10, 200, 30)));
        Assert.Equal("BLEND", Mode(glb));
        var p = Px(BaseImage(glb), 0);
        Assert.Equal(200, p.A);
        Near(10, p.R); Near(200, p.G); Near(30, p.B);
    }

    /// <summary>A raw RGBA normal (blue from <paramref name="blue"/>) for <see cref="GlbMaterialBaker.SheerCounts"/>.</summary>
    private static byte[] Rgba(int w, int h, System.Func<int, int, byte> blue)
    {
        var b = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) { int o = (y * w + x) * 4; b[o] = 128; b[o + 1] = 128; b[o + 2] = blue(x, y); b[o + 3] = 255; }
        return b;
    }

    // [EDGE-158-glb-blend-alpha-14]
    // A neighbour past the image's edge reads the nearest edge texel.
    [Fact]
    public void Glb_Sheer_BorderClamp()
    {
        Assert.Equal((9L, 25L), GlbMaterialBaker.SheerCounts(Rgba(20, 20, (x, y) => x < 5 && y < 5 ? (byte)100 : (byte)0), 20, 20, 0.5f));
        Assert.Equal((16L, 16L), GlbMaterialBaker.SheerCounts(Rgba(4, 4, (_, _) => 100), 4, 4, 0.5f));
        Assert.Equal((5L, 5L), GlbMaterialBaker.SheerCounts(Rgba(5, 1, (_, _) => 100), 5, 1, 0.5f));
        var corner = Tex(20, 20, (x, y) => ((byte)128, (byte)128, x < 5 && y < 5 ? (byte)100 : (byte)0, (byte)0));
        Assert.Equal("BLEND", Mode(Bake(Basic(Material(rows: RedRow, threshold: 0.5f, flags: 0x10), corner, Flat(20, 20, 0, 255, 0)))));
    }

    // [EDGE-158-glb-blend-alpha-15]
    [Theory]
    [InlineData(9664, 10000L, true)]    // exactly 2%
    [InlineData(9665, 10001L, false)]
    public void Glb_SheerCounts_ExactShare(int opaque, long drawn, bool enough)
    {
        // A 24x14 in-between block at (10,10) has 20x10 = 200 sheer texels; the first `opaque` other texels in raster
        // order are solid (drawn, not in between), the rest clear.
        int seen = 0;
        var buf = Rgba(101, 100, (x, y) =>
        {
            if (x >= 10 && x < 34 && y >= 10 && y < 24) return 100;
            return seen++ < opaque ? (byte)255 : (byte)0;
        });
        var counts = GlbMaterialBaker.SheerCounts(buf, 101, 100, 0.5f);
        Assert.Equal((200L, drawn), counts);
        Assert.Equal(enough, GlbMaterialBaker.SheerEnough(counts.Sheer, counts.Drawn));
    }
}
