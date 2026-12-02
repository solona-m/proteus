extern alias RefitCli;

using System.Collections.Generic;
using System.Numerics;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.GlbFixtures;
using GlbLimits = RefitCli::Proteus.Refit.Glb.GlbLimits;

namespace Proteus.Tests;

/// <summary>
/// Dawntrail characterlegacy.shpk reads its colour rows from the <c>_id</c> map (the game's shader samples
/// g_SamplerIndex .xy), exactly like character.shpk; only a legacy material without a usable <c>_id</c> falls back to
/// the normal's alpha, and that fallback is never dyed.
/// </summary>
public sealed partial class GlbExportTests
{
    private const string Legacy = "characterlegacy.shpk";

    // [AC-glb-legacy-id-1] [EDGE-glb-legacy-id-1]
    [Fact]
    public void Glb_Legacy_IdRows()
    {
        var rows = new Dictionary<int, Row>
        {
            [0] = new Row(new Vector3(1, 0, 0)), [1] = new Row(Vector3.Zero), [2] = new Row(new Vector3(0.214f)),
            [3] = new Row(new Vector3(0, 0, 1)),
        };
        (byte, byte, byte, byte)[] id = [(0, 255, 0, 255), (0, 0, 0, 255), (0, 128, 0, 255), (17, 255, 0, 255)];
        // The normal's alpha (17) points every texel at pair 2: the _id must win.
        var glb = Bake(Basic(Material(Legacy, rows: rows), FlatNormal(4, 1, alpha: 17), Tex(4, 1, (x, _) => id[x])));
        var img = BaseImage(glb);
        var a = Px(img, 0); Near(255, a.R); Near(0, a.G); Near(0, a.B);
        var b = Px(img, 1); Near(0, b.R); Near(0, b.B);
        var mid = Px(img, 2); Assert.InRange(mid.R, 185, 191);   // linear midpoint of red and black, by the _id green
        var pair2 = Px(img, 3); Near(128, pair2.R); Near(128, pair2.G); Near(128, pair2.B);
    }

    // [AC-glb-legacy-id-2] [EDGE-kan-41-glb-dye-masks-26]
    [Fact]
    public void Glb_Dye_Legacy_WithId_Dyed()
    {
        var pack = Dyeable(shader: Legacy);   // the default dye, past the (spent) dye budget
        var left = Texel(pack, 0, NoDyeBudget);
        Near(120, left.R); Near(26, left.G); Near(26, left.B);
        var right = Texel(pack, 1, NoDyeBudget);   // pair 15: rows 28/29 dyeable on channel 1 only, so white
        Assert.Equal((255, 255, 255), (right.R, right.G, right.B));
    }

    // [AC-glb-legacy-id-3] [EDGE-glb-legacy-id-6]
    [Fact]
    public void Glb_Dye_Legacy_WithId_NonWhiteRows_Undyed()
    {
        var pack = Dyeable(rows: t => t[30] = new Row(new Vector3(0.5f)), shader: Legacy);
        var left = Texel(pack, 0);   // pair 16, green 255: row 30 (grey)
        int grey = Srgb(0.5f);
        Near(grey, left.R); Near(grey, left.G); Near(grey, left.B);
    }

    // [AC-glb-legacy-id-3] [EDGE-glb-legacy-id-5]
    [Fact]
    public void Glb_Dye_Legacy_WithId_UnsampledDyeRows_StayWhite()
    {
        // Sampled rows (28 and 30) white; channel-0 dye only on rows 6/7, which the _id never samples; rows 30/31 on channel 1.
        var dye = new Dictionary<int, uint> { [6] = 0x05F00003, [7] = 0x05F00003, [30] = 0x0DF00003, [31] = 0x0DF00003 };
        var pack = Dyeable(dye: dye, shader: Legacy);
        foreach (int x in new[] { 0, 1 })
        {
            var p = Texel(pack, x);
            Assert.True(p.R >= 250 && p.G >= 250 && p.B >= 250, $"texel {x} is {p}");
        }
    }

    // [AC-glb-legacy-id-4] [EDGE-glb-legacy-id-2]
    [Fact]
    public void Glb_Legacy_IdMissingFromPack_Fallback()
    {
        var rows = new Dictionary<int, Row> { [0] = new Row(new Vector3(1, 0, 0)), [2] = new Row(new Vector3(0, 1, 0)) };
        // The material names IndexTex, but the pack ships no index file: the normal's alpha (pair 2) decides.
        var glb = Bake(Basic(Material(Legacy, rows: rows), FlatNormal(alpha: 17)));
        var p = Px(BaseImage(glb), 0); Near(0, p.R); Near(255, p.G);
    }

    // [EDGE-glb-legacy-id-7]
    [Fact]
    public void Glb_Legacy_IdWithDiffuse_RowTimesTexture_Undyed()
    {
        var pack = Dyeable(diffuse: DiffuseTex, shader: Legacy);
        pack.File(DiffuseTex, Flat(2, 1, 5, 6, 7));
        var p = Texel(pack, 0);
        Near(5, p.R); Near(6, p.G); Near(7, p.B);
    }

    // [EDGE-glb-legacy-id-8]
    [Fact]
    public void Glb_Legacy_IdPath_RoughnessFromShininess()
    {
        var rows = new Dictionary<int, Row> { [0] = new Row(Vector3.One, Field3: 64f, Metalness: 1f) };
        var glb = Bake(Basic(Material(Legacy, rows: rows), FlatNormal(), Flat(4, 4, 0, 255, 0)));
        var pbr = glb.Materials[0].GetProperty("pbrMetallicRoughness");
        Assert.Equal(CharacterShaderUpgrade.RoughnessFromShininess(64f), pbr.GetProperty("roughnessFactor").GetSingle(), 2);
        Assert.Equal(0f, pbr.TryGetProperty("metallicFactor", out var mf) ? mf.GetSingle() : 1f, 3);
    }

    // [AC-glb-legacy-id-4] [EDGE-glb-legacy-id-2]
    // A named _id that the bake can't use (over the side limit) is the same as none: the normal-alpha fallback, undyed.
    [Fact]
    public void Glb_Legacy_IdOverMaxTextureSide_Fallback()
    {
        var rows = new Dictionary<int, Row>();
        for (int i = 0; i < 32; i++) rows[i] = new Row(Vector3.One);
        rows[2] = new Row(new Vector3(0, 1, 0));
        // Row 2 (the one the fallback samples) is dyeable too, so a wrongly dyed fallback would turn it red.
        var dye = new Dictionary<int, uint> { [0] = 0x05F00003, [2] = 0x05F00003, [30] = 0x05F00003, [31] = 0x05F00003 };
        var pack = Basic(Material(Legacy, rows: rows, dye: dye), FlatNormal(alpha: 17), Flat(16, 16, 255, 255, 0));
        var r = Run(Pack(pack, System.Guid.NewGuid().ToString("N") + ".pmp"), Out(System.Guid.NewGuid().ToString("N") + ".glb"),
                    GlbLimits.Default with { MaxTextureSide = 8 });
        Assert.Equal(0, r.Code);
        var p = Px(BaseImage(r.Glb), 0);   // pair 2 from the normal alpha: row 2 green, not the _id's pair 16, not dyed
        Near(0, p.R); Near(255, p.G); Near(0, p.B);
    }

    // [EDGE-glb-legacy-id-8]
    // On the _id path the legacy roughness lerps between the two sub-rows' shininess by the _id green.
    [Fact]
    public void Glb_Legacy_IdPath_RoughnessLerp()
    {
        var rows = new Dictionary<int, Row> { [0] = new Row(Vector3.One, Field3: 64f), [1] = new Row(Vector3.One, Field3: 8f) };
        var glb = Bake(Basic(Material(Legacy, rows: rows), FlatNormal(), Flat(4, 4, 0, 128, 0)));
        var pbr = glb.Materials[0].GetProperty("pbrMetallicRoughness");
        float ra = CharacterShaderUpgrade.RoughnessFromShininess(64f), rb = CharacterShaderUpgrade.RoughnessFromShininess(8f);
        float w = 128 / 255f, expected = rb + (ra - rb) * w;
        Assert.Equal(expected, pbr.GetProperty("roughnessFactor").GetSingle(), 2);
    }

    // [EDGE-glb-legacy-id-9] [EDGE-glb-legacy-sheer-3]
    // A flagged legacy material at t = 1 takes the blend divide (glb-legacy-sheer); all-solid alpha has no sheer region,
    // so it is cut at 0.5 like character.shpk; the alpha bytes are unchanged.
    [Fact]
    public void Glb_Legacy_WithId_BinaryBlend_Demoted()
    {
        var glb = Bake(Basic(Material(Legacy, rows: RedRow, threshold: 1f, flags: 0x10), FlatNormal(blue: 255), Flat(4, 4, 0, 255, 0)));
        Assert.Equal("MASK", Mode(glb));
        Assert.Equal(0.5f, glb.Materials[0].TryGetProperty("alphaCutoff", out var cut) ? cut.GetSingle() : 0.5f, 3);
        Assert.Equal(255, Px(BaseImage(glb), 0).A);
    }

    // [AC-glb-legacy-sheer-1] [EDGE-glb-legacy-sheer-2]
    [Fact]
    public void Glb_Legacy_WithId_SheerBlend()
    {
        var glb = Bake(Basic(Material(Legacy, rows: RedRow, threshold: 0.5f, flags: 0x10), FlatNormal(blue: 100), Flat(4, 4, 0, 255, 0)));
        Assert.Equal("BLEND", Mode(glb));
        var p = Px(BaseImage(glb), 0);
        Assert.Equal(200, p.A);
        Near(255, p.R); Near(0, p.G); Near(0, p.B);
    }

    // [AC-glb-legacy-id-1]
    // The variant chooser counts a legacy material's _id pixels, as the bake decodes them: the folder with the larger
    // _id wins (with the _id left out of the score the two folders tie and the lower one would be kept).
    [Fact]
    public void Glb_Variant_Legacy_IdCounts()
    {
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial))).File(NormalTex, FlatNormal(16, 16))
            .File(Tx(1, "id"), Flat(16, 16, 0, 255, 0)).File(Tx(2, "id"), Flat(64, 64, 0, 255, 0));
        var white = new Dictionary<int, Row> { [0] = new Row(new Vector3(1, 1, 1)) };
        b.File(Mat(1), Material(Legacy, index: Tx(1, "id"), rows: white));
        b.File(Mat(2), Material(Legacy, index: Tx(2, "id"), rows: white));
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        Assert.Equal(64, BaseImage(r.Glb).Width);
    }
}
