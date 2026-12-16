using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Proteus.Services;
using Proteus.Services.Matcap;
using Xunit;

namespace Proteus.Tests;

/// <summary>The pure rules of overlay row matcaps (plan overlay-row-matcap): picking, names, masks, the cut and the combine.</summary>
public class ShellMatcapTests
{
    private static ColorTableRowPreset Row(int row, ColorTableSubRowPreset? a = null, ColorTableSubRowPreset? b = null)
        => new() { Row = row, SubRowA = a, SubRowB = b };

    private static ColorTableSubRowPreset Mc(string name) => new() { Matcap = name };

    // ── Pick / KeepOne / IsBlank ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Pick_ReturnsTheMatcapSubRow() // [AC-overlay-row-matcap-1]
    {
        var pick = ShellMatcap.Pick([Row(3, a: new() { Diffuse = "#FF0000" }, b: Mc("gold.png"))]);
        Assert.NotNull(pick);
        Assert.Equal(3, pick!.Row);
        Assert.False(pick.IsA);
        Assert.Equal("B", pick.Sub);
        Assert.Equal("gold.png", pick.Image);
        Assert.Equal(0, pick.Extra);
        Assert.False(pick.Print);
    }

    [Fact]
    public void Pick_NullAfterNone() // [AC-overlay-row-matcap-3]
    {
        var rows = new List<ColorTableRowPreset> { Row(2, a: Mc("gold.png")) };
        Assert.NotNull(ShellMatcap.Pick(rows));
        rows[0].SubRowA!.Matcap = null;
        Assert.Null(ShellMatcap.Pick(rows));
        Assert.Null(ShellMatcap.Pick(null));
        Assert.Null(ShellMatcap.Pick([]));
    }

    [Fact]
    public void Pick_TwoMatcaps_FirstByRowThenA_CountsExtra() // [EDGE-overlay-row-matcap-8]
    {
        var pick = ShellMatcap.Pick([Row(5, a: Mc("late.png")), Row(2, a: null, b: Mc("b.png")), Row(2, a: Mc("a.png"))]);
        Assert.NotNull(pick);
        Assert.Equal(2, pick!.Row);
        // Both row-2 entries sort before row 5; within the row the order in the list is kept, A of one, B of the other.
        Assert.Equal(2, pick.Extra);
        var same = ShellMatcap.Pick([Row(2, a: Mc("a.png"), b: Mc("b.png"))]);
        Assert.True(same!.IsA);
        Assert.Equal("a.png", same.Image);
        Assert.Equal(1, same.Extra);
        Assert.Null(ShellMatcap.Pick([Row(17, a: Mc("x.png")), Row(0, a: Mc("y.png"))]));
    }

    [Fact]
    public void KeepOne_MovesMatcap_AndDropsBlankCell() // [AC-overlay-row-matcap-2]
    {
        var rows = new List<ColorTableRowPreset>
        {
            Row(1, a: Mc("old.png")),
            Row(4, a: new() { Diffuse = "#00FF00", Matcap = "other.png" }),
            Row(6, b: Mc("new.png")),
        };
        var moved = ShellMatcap.KeepOne(rows, 6, isA: false);
        Assert.Equal((1, true), moved);
        Assert.DoesNotContain(rows, r => r.Row == 1);                // a matcap-only cell left blank goes
        var four = Assert.Single(rows, r => r.Row == 4);
        Assert.Null(four.SubRowA!.Matcap);                           // a colour cell keeps its colour
        Assert.NotNull(four.SubRowA.Diffuse);
        Assert.Equal("new.png", rows.Single(r => r.Row == 6).SubRowB!.Matcap);
        Assert.Null(ShellMatcap.KeepOne(rows, 6, isA: false));
    }

    [Fact]
    public void IsBlank_CountsMatcap() // [AC-overlay-row-matcap-3]
    {
        Assert.False(ContentGlowRow.IsBlank(Mc("x.png")));
        Assert.True(ContentGlowRow.IsBlank(Mc("x.png"), ignoreMatcap: true));
        Assert.True(ContentGlowRow.IsBlank(new ColorTableSubRowPreset()));
        Assert.False(ContentGlowRow.IsBlank(new ColorTableSubRowPreset { Diffuse = "#FFFFFF" }, ignoreMatcap: true));
    }

    [Fact]
    public void IsMatcapOnly_And_ColourRows_SplitInertCells() // [EDGE-overlay-row-matcap-37]
    {
        var rows = new List<ColorTableRowPreset>
        {
            Row(1, a: Mc("x.png")),
            Row(2, a: new() { Diffuse = "#FF0000" }, b: Mc("y.png")),
            Row(3, a: new() { Diffuse = "#FF0000", Matcap = "z.png" }),
            Row(4, a: new() { Matcap = "p.png", Blend = RowBlend.Multiply }),
        };
        var split = ShellMatcap.ColourRows(rows)!;
        Assert.DoesNotContain(split, r => r.Row == 1);
        Assert.Null(split.Single(r => r.Row == 2).SubRowB);
        Assert.NotNull(split.Single(r => r.Row == 3).SubRowA);
        Assert.NotNull(split.Single(r => r.Row == 4).SubRowA);   // a print cell is not inert
        var none = new List<ColorTableRowPreset> { Row(2, a: new() { Diffuse = "#FF0000" }) };
        Assert.Same(none, ShellMatcap.ColourRows(none));
    }

    // ── names ───────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("..\\..\\x.png")]
    [InlineData("C:\\x.png")]
    [InlineData("a/b.png")]
    [InlineData("a\\b.png")]
    [InlineData("x\0.png")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("..png")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(" x.png")]
    [InlineData("x.jpg")]
    [InlineData("x.bmp")]
    [InlineData("x.tga")]
    [InlineData("x")]
    [InlineData("C:x.png")]
    public void ValidName_RejectsSeparatorsDotsRootedNulLong(string name) // [EDGE-overlay-row-matcap-7]
    {
        Assert.False(ShellMatcap.ValidName(name));
    }

    [Fact]
    public void ValidName_AcceptsBareNames_AndRejectsLong() // [EDGE-overlay-row-matcap-7]
    {
        Assert.True(ShellMatcap.ValidName("gold.png"));
        Assert.True(ShellMatcap.ValidName("Gold Sphere (2).DDS"));
        Assert.True(ShellMatcap.ValidName("a.tex"));
        Assert.False(ShellMatcap.ValidName(null));
        Assert.False(ShellMatcap.ValidName(new string('a', 125) + ".png"));
        Assert.True(ShellMatcap.ValidName(new string('a', 124) + ".png"));
    }

    // ── Applies ─────────────────────────────────────────────────────────────────────────────────

    private static OverlayDescriptor Desc(string shader) => shader == OverlayDescriptor.SkinShader
        ? new() { Layer = OverlayLayer.Skin }
        : new() { Layer = OverlayLayer.Gear, Shader = shader };

    [Fact]
    public void Applies_NotCloth_ForCharacterscroll() // [EDGE-overlay-row-matcap-9]
    {
        var pick = new ShellMatcapPick(1, true, "x.png");
        Assert.Equal(ShellMatcapStatus.NotCloth, ShellMatcap.Applies(Desc(RenderModeInference.GlowShader), pick));
        Assert.Null(ShellMatcap.Applies(Desc(OverlayDescriptor.DefaultGearShader), pick));
        Assert.Equal(ShellMatcapStatus.NeedsCloth, ShellMatcap.Applies(Desc(OverlayDescriptor.SkinShader), pick));
    }

    [Fact]
    public void Applies_PrintRow() // [EDGE-overlay-row-matcap-34]
    {
        var pick = ShellMatcap.Pick([Row(1, a: new() { Matcap = "x.png", Blend = RowBlend.Multiply })])!;
        Assert.True(pick.Print);
        Assert.Equal(ShellMatcapStatus.PrintRow, ShellMatcap.Applies(Desc(OverlayDescriptor.DefaultGearShader), pick));
    }

    [Fact]
    public void Applies_FalseForMaskShell() // [EDGE-overlay-row-matcap-11]
    {
        // A mask shell is never asked: the service skips it before Applies, and Applies itself refuses one.
        var d = Desc(OverlayDescriptor.DefaultGearShader);
        d.IsMaskShell = true;
        Assert.Equal(ShellMatcapStatus.NotCloth, ShellMatcap.Applies(d, new ShellMatcapPick(1, true, "x.png")));
    }

    // ── masks ───────────────────────────────────────────────────────────────────────────────────

    private static byte[] Index(int size, Func<int, int, (byte R, byte G)> f)
    {
        var idx = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                var (r, g) = f(x, y);
                int i = (y * size + x) * 4;
                idx[i] = r; idx[i + 1] = g; idx[i + 3] = 255;
            }
        return idx;
    }

    private static byte RedFor(int row) => (byte)((row - 1) * 17);

    [Fact]
    public void Masks_OffRowSeeThroughFlagged_OpaqueOffRowNot() // [AC-overlay-row-matcap-4]
    {
        const int s = 8;
        var alpha = Enumerable.Repeat((byte)255, s * s).ToArray();
        alpha[7] = 100;                                  // off-row, sheer
        alpha[6] = 0;                                    // off-row, bare
        var idx = Index(s, (x, y) => x < 4 ? (RedFor(3), (byte)255) : (RedFor(5), (byte)255));
        var (row, see, toe, n) = ShellMatcap.Masks(alpha, idx, s, 3, true);
        Assert.Null(toe);
        Assert.Equal(32, n);
        Assert.True(row[0]);
        Assert.False(row[4]);
        Assert.True(see[7]);
        Assert.True(see[6]);
        Assert.False(see[5]);                            // opaque off-row is not see-through
        Assert.False(see[0]);
    }

    [Fact]
    public void Masks_NoIndex_IsRow16A() // [EDGE-overlay-row-matcap-1]
    {
        var alpha = Enumerable.Repeat((byte)255, 16).ToArray();
        Assert.Equal(16, ShellMatcap.Masks(alpha, null, 4, 16, true).RowTexels);
        Assert.Equal(0, ShellMatcap.Masks(alpha, null, 4, 16, false).RowTexels);
        Assert.Equal(0, ShellMatcap.Masks(alpha, null, 4, 3, true).RowTexels);
    }

    /// <summary>
    /// A uniform toe-cap map (the Stockings' flat "Toe Cap.png") only says a cap is wanted: non-zero everywhere, so handed to
    /// the masks raw it ruled out every texel and the row came out empty in game. The masks get where the cap lies instead
    /// (<see cref="SecondSkinService.ToeGateRegion"/>): the toes, for a uniform map.
    /// </summary>
    [Fact]
    public void Masks_UniformToeCap_OnlyTheToesLeaveTheRow() // [EDGE-overlay-row-matcap-42]
    {
        const int s = 8, cap = 4;
        var alpha = Enumerable.Repeat((byte)255, s * s).ToArray();
        var uniform = Enumerable.Repeat((byte)187, cap * cap).ToArray();
        Assert.True(SecondSkinService.IsUniformCap(uniform));
        // The raw map is what broke: every texel counted as toe.
        Assert.Equal(0, ShellMatcap.Masks(alpha, null, s, 16, true, uniform, cap).RowTexels);

        var toes = new byte[cap * cap];
        toes[cap * (cap - 1)] = 255;                     // one cap texel: the sheet's bottom-left 2×2
        var where = SecondSkinService.ToeGateRegion(uniform, sourceUniform: true, toes);
        var (row, _, toe, n) = ShellMatcap.Masks(alpha, null, s, 16, true, where, cap);
        Assert.Equal(s * s - 4, n);
        Assert.False(row[(s - 1) * s]);
        Assert.True(toe![(s - 1) * s]);
        Assert.True(row[0]);
    }

    [Fact]
    public void Masks_ToeCapWiring_GetsWhereTheCapLies() // [EDGE-overlay-row-matcap-42]
    {
        var bake = System.IO.File.ReadAllText(Src("Services/SecondSkinService.ShellTextureBake.cs"));
        Assert.Contains("deferredNormal.MatcapToeCap = capWhere;", bake);
        Assert.DoesNotContain("deferredNormal.MatcapToeCap = toeCap;", bake);
        var svc = System.IO.File.ReadAllText(Src("Services/SecondSkinService.cs"));
        int at = svc.IndexOf("private byte[]? ToeCapFor(", StringComparison.Ordinal);
        var body = svc[at..svc.IndexOf("/// A REINFORCED TOE", at, StringComparison.Ordinal)];
        Assert.Contains("where = MatcapToeWhere(mask, uniform, region);", body);
    }

    [Fact]
    public void MatcapToeWhere_UniformWithoutToeRegion_NoRegion_RowKept() // [EDGE-overlay-row-matcap-42]
    {
        var uniform = Enumerable.Repeat((byte)187, 16).ToArray();
        var toes = new byte[16]; toes[12] = 255;
        var authored = new byte[16]; authored[3] = 200;
        // No toe region in this UV: the gate fell back to the map itself; the matcap gets no region, not the whole sheet.
        var gateNone = SecondSkinService.ToeGateRegion(uniform, sourceUniform: true, null);
        Assert.Null(SecondSkinService.MatcapToeWhere(uniform, true, gateNone));
        var alpha = Enumerable.Repeat((byte)255, 64).ToArray();
        Assert.Equal(64, ShellMatcap.Masks(alpha, null, 8, 16, true, null, 0).RowTexels);
        // With one: the toes. An authored map: the map itself.
        Assert.Same(toes, SecondSkinService.MatcapToeWhere(uniform, true, SecondSkinService.ToeGateRegion(uniform, true, toes)));
        Assert.Same(authored, SecondSkinService.MatcapToeWhere(authored, false, SecondSkinService.ToeGateRegion(authored, false, toes)));
    }

    private static string Src(string relative, [System.Runtime.CompilerServices.CallerFilePath] string here = "")
        => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(here)!, "..", "Proteus", relative);

    [Fact]
    public void Masks_RowAbsent_ZeroRowTexels() // [EDGE-overlay-row-matcap-2]
    {
        var alpha = Enumerable.Repeat((byte)255, 16).ToArray();
        var idx = Index(4, (_, _) => (RedFor(2), 255));
        Assert.Equal(0, ShellMatcap.Masks(alpha, idx, 4, 9, true).RowTexels);
        Assert.Equal(0, ShellMatcap.Masks(alpha, idx, 4, 2, false).RowTexels);   // the other sub-row
    }

    [Fact]
    public void Masks_RowTexelBelowHalfAlpha_IsSeeThrough() // [EDGE-overlay-row-matcap-13]
    {
        var alpha = new byte[] { 255, 128, 127, 0 };
        var idx = Index(2, (_, _) => (RedFor(1), 255));
        var (row, see, _, n) = ShellMatcap.Masks(alpha, idx, 2, 1, true);
        Assert.Equal(2, n);
        Assert.True(row[1]);
        Assert.False(row[2]);
        Assert.True(see[2]);
        Assert.True(see[3]);
        Assert.False(see[1]);
    }

    [Fact]
    public void Masks_ZeroAlphaRow_Empty() // [EDGE-overlay-row-matcap-14]
    {
        var alpha = new byte[16];
        var idx = Index(4, (_, _) => (RedFor(1), 255));
        Assert.Equal(0, ShellMatcap.Masks(alpha, idx, 4, 1, true).RowTexels);
    }

    [Fact]
    public void Masks_ToeCapRegionIsSeeThrough() // [EDGE-overlay-row-matcap-15]
    {
        var alpha = Enumerable.Repeat((byte)255, 16).ToArray();
        var idx = Index(4, (_, _) => (RedFor(1), 255));
        var toe = new byte[4];                       // 2×2 toe map: top-left quadrant
        toe[0] = 255;
        var (row, see, region, n) = ShellMatcap.Masks(alpha, idx, 4, 1, true, toe, 2);
        Assert.NotNull(region);
        Assert.Equal(12, n);
        foreach (var i in new[] { 0, 1, 4, 5 })
        {
            Assert.True(see[i]);
            Assert.False(row[i]);
            Assert.True(region![i]);
        }
        Assert.False(see[2]);
    }

    // ── normal, cut and combine ─────────────────────────────────────────────────────────────────

    [Fact]
    public void CompanionNormal_KeepsReliefOpensBlueAndAlpha()
    {
        var n = ShellMatcap.CompanionNormal([10, 20, 0, 0, 30, 40, 128, 7]);
        Assert.Equal(new byte[] { 10, 20, 255, 255, 30, 40, 255, 255 }, n);
    }

    private static BitMask Full(int size)
    {
        var m = new BitMask(size);
        for (int i = 0; i < size * size; i++) m[i] = true;
        return m;
    }

    [Fact]
    public void ApplyCut_OpensOnlyRowTexelsInFootprint() // [AC-overlay-row-matcap-1]
    {
        const int s = 32;
        var norm = Enumerable.Repeat((byte)255, s * s * 4).ToArray();
        var row = new BitMask(s);
        for (int y = 0; y < s; y++) for (int x = 0; x < 16; x++) row[y * s + x] = true;
        int cut = ShellMatcap.ApplyCut(norm, s, row, Full(s));
        Assert.True(cut > 0);
        for (int i = 0; i < s * s; i++)
        {
            bool opened = norm[i * 4 + 2] == 0;
            if (opened) Assert.True(row[i]);
            Assert.Equal(255, norm[i * 4]);            // red, green, alpha untouched
            Assert.Equal(255, norm[i * 4 + 3]);
        }
        Assert.Equal(0, norm[(16 * s + 8) * 4 + 2]);
    }

    [Fact]
    public void ApplyCut_EmptyFootprint_Identity() // [EDGE-overlay-row-matcap-3]
    {
        var norm = Enumerable.Repeat((byte)200, 16 * 16 * 4).ToArray();
        var copy = (byte[])norm.Clone();
        Assert.Equal(0, ShellMatcap.ApplyCut(norm, 16, Full(16), new BitMask(16)));
        Assert.Equal(0, ShellMatcap.ApplyCut(norm, 16, Full(16), null));
        Assert.Equal(0, ShellMatcap.ApplyCut(norm, 16, Full(16), Full(8)));
        Assert.Equal(copy, norm);
    }

    [Theory]
    [InlineData(512)]
    [InlineData(1024)]
    [InlineData(4096)]
    public void ApplyCut_Conservative_AtSheet512_1024_4096(int s) // [EDGE-overlay-row-matcap-31]
    {
        var norm = Enumerable.Repeat((byte)255, s * s * 4).ToArray();
        var row = Full(s);
        // A footprint disc with a notch: every cut texel's whole window must lie in it.
        var fp = new BitMask(s);
        int c = s / 2, r = s / 8;
        for (int y = c - r; y <= c + r; y++)
            for (int x = c - r; x <= c + r; x++)
                if ((x - c) * (x - c) + (y - c) * (y - c) <= r * r && !(x == c && y < c)) fp[y * s + x] = true;
        int cut = ShellMatcap.ApplyCut(norm, s, row, fp);
        Assert.True(cut > 0);
        int m = ShellMatcap.CutMargin;
        for (int y = c - r - 1; y <= c + r + 1; y++)
            for (int x = c - r - 1; x <= c + r + 1; x++)
            {
                if (norm[(y * s + x) * 4 + 2] != 0) continue;
                for (int dy = -m; dy <= m; dy++)
                    for (int dx = -m; dx <= m; dx++)
                        Assert.True(fp[(y + dy) * s + x + dx], $"cut ({x},{y}) has ({x + dx},{y + dy}) outside the footprint");
            }
        // Never at the sheet's edge.
        var edgeNorm = Enumerable.Repeat((byte)255, s * s * 4).ToArray();
        ShellMatcap.ApplyCut(edgeNorm, s, row, Full(s));
        for (int x = 0; x < s; x++) Assert.Equal(255, edgeNorm[x * 4 + 2]);
    }

    private static BitMask Mask(int size, params int[] set)
    {
        var m = new BitMask(size);
        foreach (var i in set) m[i] = true;
        return m;
    }

    [Fact]
    public void CombineFootprints_UnionAllowedMinusUnionDenied_SizeMismatchNoCut() // [EDGE-overlay-row-matcap-40]
    {
        var a = new MatcapFootprint(Mask(4, 0, 1, 2), Mask(4, 5), 4, 3, 1, false);
        var b = new MatcapFootprint(Mask(4, 3, 5), Mask(4, 1), 4, 2, 1, false);
        var c = ShellMatcap.CombineFootprints([a, b])!;
        Assert.True(c[0]); Assert.True(c[2]); Assert.True(c[3]);
        Assert.False(c[1]);                    // allowed on one host, denied on the other
        Assert.False(c[5]);
        var other = new MatcapFootprint(Mask(8, 0), null, 8, 1, 0, false);
        Assert.Null(ShellMatcap.CombineFootprints([a, other]));
        Assert.Null(ShellMatcap.CombineFootprints([new MatcapFootprint(null, Mask(4, 0), 4, 0, 1, false)]));
    }

    [Fact]
    public void CombineFootprints_UnsafeMember_GroupUncut() // [EDGE-overlay-row-matcap-43]
    {
        var a = new MatcapFootprint(Mask(4, 0, 1), null, 4, 2, 0, false);
        Assert.Null(ShellMatcap.CombineFootprints([a, new MatcapFootprint(null, null, 4, 0, 0, true)]));
    }

    // ── the companion layer ─────────────────────────────────────────────────────────────────────

    private static SecondSkinLayer Main() => new()
    {
        MaterialName = "/mt_main_b.mtrl", Coverage = new byte[256 * 256], ToeCap = [1], ToeCapWidth = 1, ToeCapHeight = 1,
        ToeCapStrength = 1f, ToeReinforceSize = 512, BustBridgeStrength = 0.3f, NippleSmoothStrength = 0.4f,
        CleftBridgeStrength = 0.5f, NavelBridgeStrength = 0.6f, FoldSmoothStrength = 0.7f, PushScale = 1.25f,
    };

    [Fact]
    public void CompanionLayerFor_HasNoToeCap() // [EDGE-overlay-row-matcap-15]
    {
        var c = ShellMatcap.CompanionLayerFor(Main(), "/mt_c_a.mtrl", new BitMask(4), new BitMask(4), null);
        Assert.Null(c.ToeCap);
        Assert.Null(c.Coverage);
        Assert.Equal(0, c.ToeReinforceSize);
        Assert.Empty(c.Geometry);
        Assert.Equal("/mt_main_b.mtrl", c.MatcapFor);
    }

    [Fact]
    public void CompanionLayerFor_CopiesPushAndShapingStrengths() // [EDGE-overlay-row-matcap-16]
    {
        var m = Main();
        var c = ShellMatcap.CompanionLayerFor(m, "/mt_c_a.mtrl", new BitMask(4), new BitMask(4), null);
        Assert.Equal(m.PushScale, c.PushScale);
        Assert.Equal(m.BustBridgeStrength, c.BustBridgeStrength);
        Assert.Equal(m.NippleSmoothStrength, c.NippleSmoothStrength);
        Assert.Equal(m.CleftBridgeStrength, c.CleftBridgeStrength);
        Assert.Equal(m.NavelBridgeStrength, c.NavelBridgeStrength);
        Assert.Equal(m.FoldSmoothStrength, c.FoldSmoothStrength);
    }

    // ── the verdict cache ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void CompanionVerdicts_KeyedByInputs_LruBounded() // [EDGE-overlay-row-matcap-38]
    {
        var cache = new CompanionVerdictCache();
        var k1 = CompanionVerdictCache.Key("geo", 1, 2, 3, 512, "c0201e0001_top");
        Assert.NotEqual(k1, CompanionVerdictCache.Key("geo2", 1, 2, 3, 512, "c0201e0001_top"));
        Assert.NotEqual(k1, CompanionVerdictCache.Key("geo", 1, 9, 3, 512, "c0201e0001_top"));
        Assert.NotEqual(k1, CompanionVerdictCache.Key("geo", 1, 2, 9, 512, "c0201e0001_top"));
        Assert.NotEqual(k1, CompanionVerdictCache.Key("geo", 1, 2, 3, 1024, "c0201e0001_top"));
        cache.Put(k1, new(ShellMatcapStatus.NothingDrawable, null, 512, 3));
        Assert.True(cache.TryGet(k1, out var v));
        Assert.Equal(ShellMatcapStatus.NothingDrawable, v.Status);
        for (int i = 0; i < CompanionVerdictCache.MaxEntries + 5; i++)
            cache.Put("k" + i, new(ShellMatcapStatus.UvUnsafe, null, 4, 0));
        Assert.Equal(CompanionVerdictCache.MaxEntries, cache.Count);
        Assert.False(cache.TryGet(k1, out _));
    }

    [Fact]
    public void CompanionVerdicts_StoresDenied() // [EDGE-overlay-row-matcap-43]
    {
        var cache = new CompanionVerdictCache();
        var denied = Mask(8, 3, 4);
        cache.Put("k", new(ShellMatcapStatus.NothingDrawable, denied, 8, 2));
        Assert.True(cache.TryGet("k", out var v));
        Assert.Same(denied, v.Denied);
        Assert.Equal(denied.Bytes, cache.HeldBytes);
    }

    [Fact]
    public void CompanionVerdicts_EvictsPast32MB() // [EDGE-overlay-row-matcap-43]
    {
        var cache = new CompanionVerdictCache();
        for (int i = 0; i < 20; i++)
            cache.Put("k" + i, new(ShellMatcapStatus.NothingDrawable, new BitMask(4096), 4096, 1));
        Assert.True(cache.HeldBytes <= CompanionVerdictCache.MaxBytes);
        Assert.Equal(16, cache.Count);                // 2 MB each
        Assert.False(cache.TryGet("k0", out _));
        Assert.True(cache.TryGet("k19", out _));
    }

    [Fact]
    public void CompanionVerdicts_KeyIncludesToeCapAndAuthoredCaps_AndHostIdentity() // [EDGE-overlay-row-matcap-43]
    {
        // The host geometry key carries each layer's toe cap (ShellGeometryKey); the verdict key adds the authored caps'
        // hash and the host's identity on top.
        var k = CompanionVerdictCache.Key("geo|cap:abc", 7, 1, 2, 512, "c0201e0001_top");
        Assert.NotEqual(k, CompanionVerdictCache.Key("geo|cap:abd", 7, 1, 2, 512, "c0201e0001_top"));
        Assert.NotEqual(k, CompanionVerdictCache.Key("geo|cap:abc", 8, 1, 2, 512, "c0201e0001_top"));
        Assert.NotEqual(k, CompanionVerdictCache.Key("geo|cap:abc", 7, 1, 2, 512, "c0201e0001_dwn"));
    }

    // ── BitMask ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void BitMask_HashFollowsContent()
    {
        var a = Mask(64, 1, 100);
        var b = Mask(64, 1, 100);
        Assert.Equal(a.Hash(), b.Hash());
        b[101] = true;
        Assert.NotEqual(a.Hash(), b.Hash());
        Assert.NotEqual(new BitMask(8).Hash(), new BitMask(16).Hash());
        Assert.Equal(2, a.Count());
        Assert.True(a.At(65, 64));          // wraps onto (1, 0)
    }

    // ── the persisted field ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void NullMatcap_NotSerialised() // [EDGE-overlay-row-matcap-22]
    {
        var json = JsonSerializer.Serialize(new ColorTableSubRowPreset { Diffuse = "#FF0000" });
        Assert.DoesNotContain("Matcap", json);
        var with = JsonSerializer.Serialize(Mc("x.png"));
        Assert.Contains("\"Matcap\":\"x.png\"", with);
        Assert.Equal("x.png", JsonSerializer.Deserialize<ColorTableSubRowPreset>(with)!.Matcap);
        Assert.Equal("x.png", Mc("x.png").Clone().Matcap);
    }
}
