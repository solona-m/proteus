extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Xunit;
using static Proteus.Tests.GlbFixtures;
using GlbCommand = RefitCli::Proteus.Refit.Glb.GlbCommand;
using GlbLimits = RefitCli::Proteus.Refit.Glb.GlbLimits;
using GlbMaterialBaker = RefitCli::Proteus.Refit.Glb.GlbMaterialBaker;

namespace Proteus.Tests;

/// <summary>
/// <c>SOLONA_dye</c> (KAN-41, solona-art ADR 0004): per dyeable material a rest picture and a lossless mask, the undyed
/// base, the dye budget and <c>--no-dye</c>. Every export is held to the site's rules by <see cref="GlbDyeReference.Check"/>.
/// </summary>
public sealed partial class GlbExportTests
{
    private const uint Ch0 = 0x05F00003, Ch1 = 0x0DF00003;
    private const string MatB = "/mt_c0201e9001_top_b.mtrl";
    private const string MatBPath = "chara/equipment/e9001/material/v0001/mt_c0201e9001_top_b.mtrl";

    /// <summary>The dye budget spent before anything asks: every dyeable material takes the old default-dye path.</summary>
    private static readonly GlbLimits NoDyeBudget = GlbLimits.Default with { MaxDyeTexels = 0 };

    private GlbFile Bake(GlbPackBuilder pack, GlbLimits limits)
    {
        var r = Run(Pack(pack, Guid.NewGuid().ToString("N") + ".pmp"), Out(Guid.NewGuid().ToString("N") + ".glb"), limits);
        Assert.True(r.Code == 0, r.Stdout + r.Stderr);
        return r.Glb;
    }

    private (byte R, byte G, byte B) Texel(GlbPackBuilder pack, int x, GlbLimits limits)
        => Px(BaseImage(Bake(pack, limits)), x) is var p ? (p.R, p.G, p.B) : default;

    /// <summary>A baked file and its dye entries, the site's rules checked.</summary>
    private (GlbFile Glb, List<GlbDyeReference.Entry> Entries) Dyed(GlbPackBuilder pack, params string[] extra)
    {
        var glb = Bake(pack, extra);
        return (glb, GlbDyeReference.Check(glb));
    }

    private static byte[] Rgb(byte[] data, int components, int x) => data[(x * components)..(x * components + 3)];

    private static byte[] BaseRgb(GlbFile glb, int material, int x)
    {
        var p = Px(BaseImage(glb, material), x);
        return [p.R, p.G, p.B];
    }

    /// <summary>Rows 0 (A) and 1 (B) with their dye words, every texel on pair 1 at green <paramref name="g"/>.</summary>
    private static GlbPackBuilder Pair(Vector3 a, Vector3 b, uint dyeA, uint dyeB, byte g, byte[]? diffuseTex = null)
        => Basic(Material(diffuse: diffuseTex != null ? DiffuseTex : null,
                          rows: new Dictionary<int, Row> { [0] = new Row(a), [1] = new Row(b) },
                          dye: new Dictionary<int, uint> { [0] = dyeA, [1] = dyeB }),
                 FlatNormal(2, 1), Tex(2, 1, (_, _) => (0, g, 0, 255)), diffuseTex);

    /// <summary>The Fireworks shape (<see cref="Dyeable"/>) with an alpha mode: threshold, flags, the normal's blue.</summary>
    private static GlbPackBuilder DyeableAlpha(float? threshold, uint flags, byte blue)
    {
        var table = new Dictionary<int, Row>();
        for (int i = 0; i < 32; i++) table[i] = new Row(i >= 28 ? Vector3.One : Vector3.Zero);
        var dye = new Dictionary<int, uint> { [28] = Ch1, [29] = Ch1, [30] = Ch0, [31] = Ch0 };
        (byte R, byte G)[] id = [(255, 255), (238, 255)];
        return Basic(Material(rows: table, dye: dye, threshold: threshold, flags: flags), FlatNormal(2, 1, blue: blue),
                     Tex(2, 1, (x, _) => (id[x].R, id[x].G, 0, 255)));
    }

    private static float H(float v) => (float)(Half)v;

    private static Vector3 H(Vector3 v) => new(H(v.X), H(v.Y), H(v.Z));

    // [AC-kan-41-glb-dye-masks-2]
    [Theory]
    [InlineData("V1", new byte[] { 0, 0, 0 }, null, new byte[] { 255, 0, 255 }, "#ff0000", null, new[] { 0 }, new byte[] { 255, 0, 0 })]
    [InlineData("V2", new byte[] { 128, 128, 128 }, null, new byte[] { 128, 0, 255 }, "#4080c0", null, new[] { 0 }, new byte[] { 135, 154, 184 })]
    [InlineData("V3", new byte[] { 60, 30, 10 }, null, new byte[] { 200, 0, 128 }, "#e4dfd0", null, new[] { 0 }, new byte[] { 160, 150, 137 })]
    [InlineData("V4", new byte[] { 20, 40, 60 }, null, new byte[] { 100, 155, 200 }, "#c03020", "#2050a0", new[] { 0, 1 }, new byte[] { 116, 74, 128 })]
    [InlineData("V5", new byte[] { 20, 40, 60 }, new byte[] { 120, 110, 90 }, new byte[] { 64, 128, 255 }, "#c03020", null, new[] { 0, 1 }, new byte[] { 139, 97, 83 })]
    [InlineData("V6", new byte[] { 200, 200, 200 }, null, new byte[] { 255, 0, 255 }, "#ffffff", null, new[] { 0 }, new byte[] { 255, 255, 255 })]
    [InlineData("V7", new byte[] { 90, 80, 70 }, null, new byte[] { 0, 0, 255 }, "#ff0000", null, new[] { 0 }, new byte[] { 90, 80, 70 })]
    [InlineData("V8", new byte[] { 20, 40, 60 }, new byte[] { 120, 110, 90 }, new byte[] { 64, 128, 255 }, null, "#2050a0", new[] { 0, 1 }, new byte[] { 77, 92, 135 })]
    public void GlbDyeReference_ContractVectors(string name, byte[] rest, byte[]? orig, byte[] mask, string? s0, string? s1,
                                                int[] channels, byte[] expected)
    {
        var o = GlbDyeReference.Composite(rest, orig, mask, s0, s1, channels);
        Assert.True(expected.SequenceEqual(new[] { o.R, o.G, o.B }), $"{name}: got {o}");
    }

    // [AC-kan-41-glb-dye-masks-1]
    [Theory]
    [InlineData("0", new[] { 0 })]
    [InlineData("1", new[] { 1 })]
    [InlineData("01", new[] { 0, 1 })]
    public void Glb_DyeMask_Channels(string layout, int[] expected)
    {
        var dye = layout switch
        {
            "0" => new Dictionary<int, uint> { [30] = Ch0, [31] = Ch0 },
            "1" => new Dictionary<int, uint> { [28] = Ch1, [29] = Ch1 },
            _ => null,
        };
        var (glb, entries) = Dyed(Dyeable(dye: dye));
        var e = Assert.Single(entries);
        Assert.Equal(expected, e.Channels);
        Assert.Equal(0, e.Material);
        Assert.Contains("SOLONA_dye", glb.Root.GetProperty("extensionsUsed").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(4, glb.ImageCount);   // base + normal + rest + mask (the bake writes no MR or emissive here)
    }

    // [AC-kan-41-glb-dye-masks-1] [EDGE-kan-41-glb-dye-masks-10]
    [Theory]
    [InlineData("opaque", null, 0u, (byte)255, "OPAQUE")]
    [InlineData("mask", 0.5f, 0u, (byte)255, "MASK")]
    [InlineData("blend", 1f, 0x10u, (byte)128, "BLEND")]
    [InlineData("demoted", 1f, 0x10u, (byte)255, "MASK")]
    public void Glb_DyeMask_ImageFormatsAndAlpha(string kind, float? threshold, uint flags, byte blue, string mode)
    {
        var (glb, entries) = Dyed(DyeableAlpha(threshold, flags, blue));
        var m = glb.Materials[0];
        Assert.True(mode == (m.TryGetProperty("alphaMode", out var am) ? am.GetString() : "OPAQUE"), kind);
        var e = Assert.Single(entries);
        var rest = GlbDyeReference.Decode(glb, e.Rest);
        var mask = GlbDyeReference.Decode(glb, e.Mask);
        Assert.Equal(3, mask.Components);
        Assert.Equal(mode == "OPAQUE" ? 3 : 4, rest.Components);
        var baseImg = BaseImage(glb);
        Assert.Equal((baseImg.Width, baseImg.Height), (rest.W, rest.H));
        if (rest.Components == 4)
            for (int x = 0; x < rest.W; x++) Assert.Equal(Px(baseImg, x).A, rest.Data[x * 4 + 3]);
    }

    // [AC-kan-41-glb-dye-masks-1] [EDGE-kan-41-glb-dye-masks-1] [EDGE-kan-41-glb-dye-masks-2] [EDGE-kan-41-glb-dye-masks-3] [EDGE-kan-41-glb-dye-masks-4]
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(128)]
    [InlineData(254)]
    [InlineData(255)]
    public void Glb_DyeMask_WeightsExact(int g)
    {
        var x = new Vector3(0.8f, 0.4f, 0.2f);
        var y = new Vector3(0.1f, 0.3f, 0.6f);
        foreach (var (dyeA, dyeB) in new[] { (Ch0, 0u), (Ch0, Ch1), (Ch0, Ch0), (0u, Ch1) })
        {
            var (glb, entries) = Dyed(Pair(x, y, dyeA, dyeB, (byte)g));
            int? chA = dyeA == 0 ? null : GlbExportTestsDye.Channel(dyeA), chB = dyeB == 0 ? null : GlbExportTestsDye.Channel(dyeB);
            int wa = g, wb = 255 - g;
            int r = (chA == 0 ? wa : 0) + (chB == 0 ? wb : 0), gg = (chA == 1 ? wa : 0) + (chB == 1 ? wb : 0);
            if (r == 0 && gg == 0)
            {
                Assert.Empty(entries);   // only undyed rows sampled at this g
                continue;
            }
            var e = Assert.Single(entries);
            var mask = GlbDyeReference.Decode(glb, e.Mask);
            var rest = GlbDyeReference.Decode(glb, e.Rest);
            Assert.Equal((byte)r, mask.Data[0]);
            Assert.Equal((byte)gg, mask.Data[1]);
            Assert.Equal(255, mask.Data[2]);
            var share = Vector3.Lerp(chB != null ? Vector3.Zero : H(y), chA != null ? Vector3.Zero : H(x), g / 255f);
            var restPx = Rgb(rest.Data, rest.Components, 0);
            Near(Srgb(share.X), restPx[0], 1); Near(Srgb(share.Y), restPx[1], 1); Near(Srgb(share.Z), restPx[2], 1);
        }
    }

    // [AC-kan-41-glb-dye-masks-2]
    [Fact]
    public void Glb_DyeMask_ReproducesUndyedBake()
    {
        var x = new Vector3(0.8f, 0.4f, 0.2f);
        var y = new Vector3(0.1f, 0.3f, 0.6f);
        var z = new Vector3(0.05f, 0.6f, 0.3f);
        string Hex(Vector3 v) => $"#{Srgb(H(v.X)):x2}{Srgb(H(v.Y)):x2}{Srgb(H(v.Z)):x2}";
        foreach (var grey in new byte[]?[] { null, Flat(2, 1, 200, 200, 200) })
        {
            // One channel: A dyed on 0 in X, B undyed; the page dyes channel 0 with X itself.
            var (one, oneEntries) = Dyed(Pair(x, y, Ch0, 0u, 128, grey));
            var e1 = Assert.Single(oneEntries);
            var c1 = GlbDyeReference.Composite(Rgb(GlbDyeReference.Decode(one, e1.Rest).Data, 3, 0), null,
                                               Rgb(GlbDyeReference.Decode(one, e1.Mask).Data, 3, 0), Hex(x), null, e1.Channels);
            var b1 = BaseRgb(one, 0, 0);
            Near(b1[0], c1.R); Near(b1[1], c1.G); Near(b1[2], c1.B);

            // Two channels: A on 0 in X, B on 1 in Z.
            var (two, twoEntries) = Dyed(Pair(x, z, Ch0, Ch1, 128, grey));
            var e2 = Assert.Single(twoEntries);
            Assert.Equal(new[] { 0, 1 }, e2.Channels);
            var b2 = BaseRgb(two, 0, 0);
            var c2 = GlbDyeReference.Composite(Rgb(GlbDyeReference.Decode(two, e2.Rest).Data, 3, 0), b2,
                                               Rgb(GlbDyeReference.Decode(two, e2.Mask).Data, 3, 0), Hex(x), Hex(z), e2.Channels);
            Near(b2[0], c2.R); Near(b2[1], c2.G); Near(b2[2], c2.B);
        }
    }

    // [AC-kan-41-glb-dye-masks-2] [AC-kan-41-glb-dye-masks-3]
    [Fact]
    public void Glb_DyeMask_DalamudRedReproducesOldDefault()
    {
        var (glb, entries) = Dyed(Dyeable());
        var e = Assert.Single(entries);
        var rest = GlbDyeReference.Decode(glb, e.Rest);
        var mask = GlbDyeReference.Decode(glb, e.Mask);
        for (int x = 0; x < 2; x++)
        {
            var c = GlbDyeReference.Composite(Rgb(rest.Data, 3, x), BaseRgb(glb, 0, x), Rgb(mask.Data, 3, x), "#781a1a", null,
                                              e.Channels);
            var old = Texel(Dyeable(), x, NoDyeBudget);
            Near(old.R, c.R); Near(old.G, c.G); Near(old.B, c.B);
        }
        var cloth = Texel(Dyeable(), 0, NoDyeBudget);
        Near(120, cloth.R); Near(26, cloth.G); Near(26, cloth.B);
    }

    // [AC-kan-41-glb-dye-masks-3]
    [Fact]
    public void Glb_DyeMask_BaseIsUndyedOriginal()
    {
        var (glb, entries) = Dyed(Dyeable());
        Assert.Single(entries);
        Assert.Equal(new byte[] { 255, 255, 255 }, BaseRgb(glb, 0, 0));
        Assert.Equal(new byte[] { 255, 255, 255 }, BaseRgb(glb, 0, 1));
        var plain = Bake(Dyeable(dye: new Dictionary<int, uint>()));
        Assert.Empty(GlbDyeReference.Check(plain));
        Assert.Equal(BaseImage(plain).Data, BaseImage(glb).Data);
    }

    // [AC-kan-41-glb-dye-masks-4] [EDGE-kan-41-glb-dye-masks-20]
    [Fact]
    public void Glb_DyeMask_NonDyeable_Unchanged()
    {
        foreach (var pack in new[] { Coloured(), Dyeable(id: [(0, 255), (0, 128)]) })
        {
            var glb = Bake(pack);
            Assert.Empty(GlbDyeReference.Check(glb));
            Assert.False(glb.Root.TryGetProperty("extensions", out var ext) && ext.TryGetProperty("SOLONA_dye", out _));
            if (glb.Root.TryGetProperty("extensionsUsed", out var used))
                Assert.DoesNotContain("SOLONA_dye", used.EnumerateArray().Select(u => u.GetString()));
            var sources = glb.Root.GetProperty("textures").EnumerateArray().Select(t => t.GetProperty("source").GetInt32()).ToHashSet();
            Assert.Equal(sources.Count, glb.ImageCount);
        }
    }

    /// <summary>Two quads: <see cref="TopMaterial"/> and <see cref="MatB"/>, sharing the Fireworks normal and _id.</summary>
    private static GlbPackBuilder TwoMaterials(byte[] a, byte[] b, float bX = 10)
    {
        var shape = Dyeable();
        return new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial, 0), Quad(MatB, bX)))
            .File(TopMaterialPath, a).File(MatBPath, b)
            .File(NormalTex, shape.Entries[NormalTex]).File(IndexTex, shape.Entries[IndexTex]);
    }

    private static byte[] MaterialOf(GlbPackBuilder pack) => pack.Entries[TopMaterialPath];

    // [AC-kan-41-glb-dye-masks-5] [EDGE-kan-41-glb-dye-masks-13] [EDGE-kan-41-glb-dye-masks-29]
    [Fact]
    public void Glb_DyeMask_Budget()
    {
        // A: one channel (2 texels × 2 pictures = 4); B: two channels (2 × 3 = 6), pure white so refused it is Dalamud Red.
        // A's roughness differs, so the two never share a glTF material.
        var a = MaterialOf(Dyeable(rows: t => { for (int i = 28; i < 32; i++) t[i] = new Row(Vector3.One, Roughness: 0.9f); },
                                   dye: new Dictionary<int, uint> { [30] = Ch0, [31] = Ch0 }));
        var b = MaterialOf(Dyeable());
        var pack = Pack(TwoMaterials(a, b), "budget.pmp");

        var both = Run(pack, Out("both.glb"), GlbLimits.Default with { MaxDyeTexels = 10 });
        Assert.Equal(0, both.Code);
        Assert.Equal("", both.Stderr);
        Assert.Equal(2, GlbDyeReference.Check(both.Glb).Count);

        var short1 = Run(pack, Out("short.glb"), GlbLimits.Default with { MaxDyeTexels = 9 });
        Assert.Equal(0, short1.Code);
        Assert.Equal("", short1.Stdout);
        Assert.Equal(GlbCommand.DyeLeftOutLine(1) + Environment.NewLine, short1.Stderr);
        Assert.Contains("1 dyeable material(s) left out", short1.Stderr);
        var entries = GlbDyeReference.Check(short1.Glb);
        var kept = Assert.Single(entries);
        Assert.Equal(new[] { 0 }, kept.Channels);
        int other = Enumerable.Range(0, short1.Glb.Materials.Length).Single(i => i != kept.Material);
        var red = BaseRgb(short1.Glb, other, 0);
        Near(120, red[0]); Near(26, red[1]); Near(26, red[2]);

        // A two-channel material alone costs 3 × w × h: 6 fits, 5 doesn't.
        var only = Pack(Dyeable(), "only.pmp");
        Assert.Single(GlbDyeReference.Check(Run(only, Out("six.glb"), GlbLimits.Default with { MaxDyeTexels = 6 }).Glb));
        Assert.Empty(GlbDyeReference.Check(Run(only, Out("five.glb"), GlbLimits.Default with { MaxDyeTexels = 5 }).Glb));
    }

    // [AC-kan-41-glb-dye-masks-5] [EDGE-kan-41-glb-dye-masks-28]
    [Fact]
    public void Glb_NoDye_Flag()
    {
        var pack = Pack(Dyeable(), "nodye.pmp");
        foreach (var extra in new[] { new[] { "--no-dye" }, new[] { "--no-dye", "--max-texture", "128" } })
        {
            var r = Run(pack, Out(Guid.NewGuid().ToString("N") + ".glb"), extra);
            Assert.Equal(0, r.Code);
            Assert.Equal("", r.Stdout);
            Assert.Equal("", r.Stderr);
            Assert.Empty(GlbDyeReference.Check(r.Glb));
            var sources = r.Glb.Root.GetProperty("textures").EnumerateArray().Select(t => t.GetProperty("source").GetInt32()).ToHashSet();
            Assert.Equal(sources.Count, r.Glb.ImageCount);
            var left = Px(BaseImage(r.Glb), 0);
            Near(120, left.R); Near(26, left.G); Near(26, left.B);
        }
        var bad = Run(pack, Out("bad.glb"), "--no-dye", "foo");
        Assert.Equal(2, bad.Code);
        Assert.Equal("{\"why\":\"usage\"}\n", bad.Stdout);
        Assert.False(File.Exists(Out("bad.glb")));
    }

    // [EDGE-kan-41-glb-dye-masks-27] [EDGE-kan-42-dye-per-item-26] [EDGE-kan-42-dye-per-item-15]
    // A byte-identical copy at another path, on the same item: one (SHA-256, item) charge, one entry.
    [Fact]
    public void Glb_DyeMask_IdenticalCopiesChargedOnce()
    {
        var m = MaterialOf(Dyeable());
        var r = Run(Pack(TwoMaterials(m, m.ToArray())), Out(), GlbLimits.Default with { MaxDyeTexels = 6 });
        Assert.Equal(0, r.Code);
        Assert.Equal("", r.Stderr);
        Assert.Single(GlbDyeReference.Check(r.Glb));
        Assert.Equal(new byte[] { 255, 255, 255 }, BaseRgb(r.Glb, 0, 0));
    }

    // [EDGE-kan-41-glb-dye-masks-5]
    [Fact]
    public void Glb_DyeMask_NoIdRow0Decides()
    {
        var white = new Dictionary<int, Row> { [0] = new Row(Vector3.One), [1] = new Row(Vector3.One) };
        var (glb, entries) = Dyed(Basic(Material(index: null, rows: white, dye: new Dictionary<int, uint> { [0] = Ch0 }), FlatNormal(2, 1)));
        var e = Assert.Single(entries);
        Assert.Equal(new[] { 0 }, e.Channels);
        var mask = GlbDyeReference.Decode(glb, e.Mask);
        for (int x = 0; x < mask.W; x++) Assert.Equal(new byte[] { 255, 0, 255 }, Rgb(mask.Data, 3, x));

        var (_, none) = Dyed(Basic(Material(index: null, rows: white, dye: new Dictionary<int, uint> { [0] = 0, [1] = Ch0 }), FlatNormal(2, 1)));
        Assert.Empty(none);
    }

    // [EDGE-kan-41-glb-dye-masks-6]
    [Fact]
    public void Glb_DyeMask_LegacyFallbackNeverDyed()
    {
        var table = new Dictionary<int, Row>();
        for (int i = 0; i < 32; i++) table[i] = new Row(Vector3.One);
        var dye = new Dictionary<int, uint> { [0] = Ch0, [30] = Ch0, [31] = Ch0 };
        var (_, fallback) = Dyed(Basic(Material(Legacy, index: null, rows: table, dye: dye), FlatNormal(2, 1, alpha: 255)));
        Assert.Empty(fallback);
        var (_, withId) = Dyed(Dyeable(shader: Legacy));
        Assert.Equal(new[] { 0, 1 }, Assert.Single(withId).Channels);
    }

    // [EDGE-kan-41-glb-dye-masks-7]
    [Theory]
    [InlineData("0x05F00002")]   // channel 0, no diffuse flag
    [InlineData("0x00000003")]   // flag but template 0
    [InlineData("0x15F00003")]   // channel 2
    [InlineData("0x1DF00003")]   // channel 3
    [InlineData("no-flag")]
    [InlineData("short")]
    public void Glb_DyeMask_RowRules(string kind)
    {
        GlbPackBuilder pack;
        if (kind == "no-flag") { pack = Dyeable(); Strip(pack); }
        else if (kind == "short") pack = Dyeable(dataSetSize: 2100);
        else
        {
            uint row = Convert.ToUInt32(kind, 16);
            pack = Dyeable(dye: new Dictionary<int, uint> { [28] = row, [29] = row, [30] = row, [31] = row });
        }
        Assert.Empty(Dyed(pack).Entries);

        // Mixed: rows 30/31 on channel 0, row 28 on channel 2, which stays in the rest.
        var (glb, entries) = Dyed(Dyeable(dye: new Dictionary<int, uint> { [30] = Ch0, [31] = Ch0, [28] = 0x15F00003 }));
        var e = Assert.Single(entries);
        Assert.Equal(new[] { 0 }, e.Channels);
        var mask = GlbDyeReference.Decode(glb, e.Mask);
        Assert.Equal((byte)0, mask.Data[3]);
        Assert.Equal((byte)0, mask.Data[4]);
        Assert.Equal(BaseRgb(glb, 0, 1), Rgb(GlbDyeReference.Decode(glb, e.Rest).Data, 3, 1));
    }

    // [EDGE-kan-41-glb-dye-masks-8]
    [Fact]
    public void Glb_DyeMask_OtherShadersAndFlat()
    {
        var white = new Dictionary<int, Row> { [0] = new Row(Vector3.One), [1] = new Row(Vector3.One) };
        var dye = new Dictionary<int, uint> { [0] = Ch0, [1] = Ch0 };
        Assert.Empty(Dyed(Basic(Material("characterglass.shpk", rows: white, dye: dye), FlatNormal(2, 1),
                                Tex(2, 1, (_, _) => (0, 255, 0, 255)))).Entries);
        var flat = Bake(Basic(Material(normal: null, index: null, rows: white, dye: dye)));
        Assert.Empty(GlbDyeReference.Check(flat));
        Assert.Equal(0, flat.ImageCount);
    }

    // [EDGE-kan-41-glb-dye-masks-9]
    [Fact]
    public void Glb_DyeMask_DiffuseMultiplier()
    {
        var (glb, entries) = Dyed(Pair(Vector3.One, Vector3.One, Ch0, 0u, 128, Flat(2, 1, 200, 100, 50)));
        var e = Assert.Single(entries);
        float l(byte v) => GlbMaterialBaker.Linear(v);
        var mask = GlbDyeReference.Decode(glb, e.Mask);
        Assert.Equal(GlbMaterialBaker.Byte8(0.2126f * l(200) + 0.7152f * l(100) + 0.0722f * l(50)), mask.Data[2]);
        var rest = Rgb(GlbDyeReference.Decode(glb, e.Rest).Data, 3, 0);
        float share = 1f - 128 / 255f;
        Near(Srgb(share * l(200)), rest[0], 1); Near(Srgb(share * l(100)), rest[1], 1); Near(Srgb(share * l(50)), rest[2], 1);
    }

    // [EDGE-kan-41-glb-dye-masks-11]
    [Fact]
    public void Glb_DyeMask_UndyedTexelsEqualBase()
    {
        // Channel 0 only, rows 28/29 grey and undyed: the right texel (row 28) has R = G = 0.
        var (glb, entries) = Dyed(Dyeable(rows: t => { t[28] = new Row(new Vector3(0.3f, 0.5f, 0.7f)); },
                                          dye: new Dictionary<int, uint> { [30] = Ch0, [31] = Ch0 }));
        var e = Assert.Single(entries);
        var mask = GlbDyeReference.Decode(glb, e.Mask);
        Assert.Equal(new byte[] { 0, 0 }, mask.Data[3..5]);
        Assert.Equal(BaseRgb(glb, 0, 1), Rgb(GlbDyeReference.Decode(glb, e.Rest).Data, 3, 1));
    }

    // [EDGE-kan-41-glb-dye-masks-12]
    [Fact]
    public void Glb_DyeMask_HdrAndNonFinite()
    {
        var x = new Vector3(0.8f, 0.4f, 0.2f);
        var (hdr, he) = Dyed(Pair(x, new Vector3(2f), Ch0, 0u, 128));
        Assert.Equal(new byte[] { 255, 255, 255 }, Rgb(GlbDyeReference.Decode(hdr, Assert.Single(he).Rest).Data, 3, 0));
        var (nan, ne) = Dyed(Pair(x, new Vector3(float.NaN), Ch0, 0u, 128));
        Assert.Equal(new byte[] { 0, 0, 0 }, Rgb(GlbDyeReference.Decode(nan, Assert.Single(ne).Rest).Data, 3, 0));
    }

    // [EDGE-kan-42-dye-per-item-15] [EDGE-kan-42-dye-per-item-25] [EDGE-kan-42-dye-per-item-27]
    // Supersedes [EDGE-kan-41-glb-dye-masks-14] ("a shared material is one entry"): a dyeable material drawn by two items
    // is one glTF material and one entry per item, charged per item, in bake order (dwn before top).
    [Fact]
    public void Glb_DyeMask_SharedMaterialEntryPerItem()
    {
        var pack = Pack(Dyeable().File(DwnModel, Model(Quad(TopMaterial, 3))));
        var r = Run(pack, Out("both.glb"), GlbLimits.Default with { MaxDyeTexels = 12 });
        Assert.Equal(0, r.Code);
        Assert.Equal("", r.Stderr);
        Assert.Equal(2, r.Glb.Materials.Length);
        var entries = GlbDyeReference.Check(r.Glb);
        Assert.Equal(["dwn", "top"], entries.Select(e => e.Item!.Value.Slot).Order());
        Assert.All(entries, e => Assert.Equal(9001, e.Item!.Value.Id));
        Assert.Equal(4, entries.SelectMany(e => new[] { e.Rest, e.Mask }).Distinct().Count());

        // Room for one item's dye only: the first in bake order (dwn) keeps it; top's half shows the undyed bake.
        var tight = Run(pack, Out("tight.glb"), GlbLimits.Default with { MaxDyeTexels = 6 });
        Assert.Equal(0, tight.Code);
        Assert.Equal(GlbCommand.DyeLeftOutLine(1) + Environment.NewLine, tight.Stderr);
        Assert.Equal(2, tight.Glb.Materials.Length);
        var kept = Assert.Single(GlbDyeReference.Check(tight.Glb));
        Assert.Equal(("dwn", 9001), kept.Item);
        int top = Enumerable.Range(0, 2).Single(i => i != kept.Material);
        Assert.Equal(new byte[] { 255, 255, 255 }, BaseRgb(tight.Glb, top, 0));
    }

    // [EDGE-kan-42-dye-per-item-26]
    [Fact]
    public void Glb_DyeMask_ZeroTriangleItemNotCharged()
    {
        // dwn bakes (and is charged for) the shared material; top reaches it through the bake cache with a zero-area piece.
        var p = new Vector3(5, 0, 0);
        var n = Vector3.UnitZ;
        var flat = new SyntheticModel.SurfaceMesh(TopMaterial, [p, p, p, p], [n, n, n, n], [new(0, 1), new(1, 1), new(1, 0), new(0, 0)],
                                                  [null, null, null, null], [(0u, [0, 1, 2, 0, 2, 3])]);
        var pack = Dyeable().File(TopModel, Model(flat)).File(DwnModel, Model(Quad(TopMaterial, 3)));
        var r = Run(Pack(pack), Out(), GlbLimits.Default with { MaxDyeTexels = 6 });
        Assert.Equal(0, r.Code);
        Assert.Equal("", r.Stderr);
        Assert.Equal(("dwn", 9001), Assert.Single(GlbDyeReference.Check(r.Glb)).Item);
    }

    // [AC-kan-42-dye-per-item-7]
    [Fact]
    public void Glb_DyeMask_ItemsTagged()
    {
        var m = MaterialOf(Dyeable());
        var pack = Dyeable().File("chara/equipment/e9002/model/c0201e9002_dwn.mdl", Model(Quad("/mt_c0201e9002_dwn_a.mtrl", 3)))
                            .File("chara/equipment/e9002/material/v0001/mt_c0201e9002_dwn_a.mtrl", m.ToArray());
        var (glb, entries) = Dyed(pack);
        Assert.Equal(2, glb.Materials.Length);
        Assert.Equal([("dwn", 9002), ("top", 9001)], entries.Select(e => e.Item!.Value).Order());
    }

    // [AC-kan-42-dye-per-item-7] [AC-kan-42-dye-per-item-3]
    [Fact]
    public void Glb_DyeMask_SingleItemTagged()
    {
        var (glb, entries) = Dyed(Dyeable());
        Assert.Equal(("top", 9001), Assert.Single(entries).Item);
        Assert.Single(glb.Materials);
        Assert.Equal(4, glb.ImageCount);   // as before: base, normal, rest, mask
    }

    // [EDGE-kan-42-dye-per-item-17]
    [Fact]
    public void Glb_DyeMask_AccessoryItem()
    {
        var shape = Dyeable();
        var pack = new GlbPackBuilder()
            .File("chara/accessory/a9001/model/c0201a9001_wrs.mdl", Model(Quad("/mt_c0201a9001_wrs_a.mtrl")))
            .File("chara/accessory/a9001/material/v0001/mt_c0201a9001_wrs_a.mtrl", MaterialOf(shape))
            .File(NormalTex, shape.Entries[NormalTex]).File(IndexTex, shape.Entries[IndexTex]);
        Assert.Equal(("wrs", 9001), Assert.Single(Dyed(pack).Entries).Item);
    }

    // [EDGE-kan-42-dye-per-item-16]
    [Fact]
    public void Glb_DyeMask_UnlistedSlotNoItems()
    {
        var m = MaterialOf(Dyeable());
        var pack = Dyeable().File("chara/equipment/e9002/model/c0201e9002_xyz.mdl", Model(Quad("/mt_c0201e9002_xyz_a.mtrl", 3)))
                            .File("chara/equipment/e9002/material/v0001/mt_c0201e9002_xyz_a.mtrl", m.ToArray());
        var (_, entries) = Dyed(pack);
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e => Assert.Null(e.Item));
    }

    // [EDGE-kan-42-dye-per-item-18]
    // Supersedes [EDGE-glb-export-19] ("one material, one image set"): still one image set, now one material per item.
    [Fact]
    public void Glb_SharedUndyedMaterialPerItem()
    {
        var one = Bake(Coloured());
        var two = Bake(Coloured().File(DwnModel, Model(Quad(TopMaterial, 3))));
        Assert.Single(one.Materials);
        Assert.Equal(2, two.Materials.Length);
        Assert.Equal(one.ImageCount, two.ImageCount);
        Assert.Empty(GlbDyeReference.Check(two));
    }

    // [EDGE-kan-41-glb-dye-masks-15]
    [Fact]
    public void Glb_DyeMask_ContentEqualConflictDropped()
    {
        (byte, byte)[] row30 = [(255, 255), (255, 255)];
        var a = MaterialOf(Dyeable(dye: new Dictionary<int, uint> { [30] = Ch0, [31] = Ch0 }, id: row30));
        var b = MaterialOf(Dyeable(dye: new Dictionary<int, uint> { [30] = Ch1, [31] = Ch1 }, id: row30));
        var pack = TwoMaterials(a, b).File(IndexTex, Dyeable(id: row30).Entries[IndexTex]);
        var glb = Bake(pack);
        Assert.Single(glb.Materials);
        Assert.Empty(GlbDyeReference.Check(glb));
        var sources = glb.Root.GetProperty("textures").EnumerateArray().Select(t => t.GetProperty("source").GetInt32()).ToHashSet();
        Assert.Equal(sources.Count, glb.ImageCount);
    }

    // [EDGE-kan-41-glb-dye-masks-16]
    [Fact]
    public void Glb_DyeMask_UnemittedMaterialNoEntry()
    {
        // MatB is content-equal to the top's material but dyed on another channel: had its (zero-area) piece counted,
        // it would mark the shared glTF material "no dye".
        (byte, byte)[] row30 = [(255, 255), (255, 255)];
        var a = MaterialOf(Dyeable(dye: new Dictionary<int, uint> { [30] = Ch0, [31] = Ch0 }, id: row30));
        var b = MaterialOf(Dyeable(dye: new Dictionary<int, uint> { [30] = Ch1, [31] = Ch1 }, id: row30));
        var p = new Vector3(5, 0, 0);
        var n = Vector3.UnitZ;
        var flat = new SyntheticModel.SurfaceMesh(MatB, [p, p, p, p], [n, n, n, n], [new(0, 1), new(1, 1), new(1, 0), new(0, 0)],
                                                  [null, null, null, null], [(0u, [0, 1, 2, 0, 2, 3])]);
        var pack = TwoMaterials(a, b).File(IndexTex, Dyeable(id: row30).Entries[IndexTex])
                                     .File(TopModel, Model(Quad(TopMaterial, 0), flat));
        var glb = Bake(pack);
        var e = Assert.Single(GlbDyeReference.Check(glb));
        Assert.Equal(new[] { 0 }, e.Channels);
        Assert.Equal(4, glb.ImageCount);   // base, normal, rest, mask: nothing for the piece that drew nothing
    }

    // [EDGE-kan-41-glb-dye-masks-17]
    [Fact]
    public void Glb_DyeMask_SizesFollowBase()
    {
        var m = MaterialOf(Dyeable());
        GlbPackBuilder Sized(int w, int h)
            => Basic(m, FlatNormal(w, h), Tex(w, h, (x, _) => x < w / 2 ? ((byte)255, (byte)255, (byte)0, (byte)255)
                                                                          : ((byte)238, (byte)255, (byte)0, (byte)255)));
        foreach (var (w, h, extra, expected) in new[] { (512, 256, new[] { "--max-texture", "128" }, (128, 64)),
                                                         (2050, 4, Array.Empty<string>(), (2048, 4)) })
        {
            var (glb, entries) = Dyed(Sized(w, h), extra);
            var e = Assert.Single(entries);
            var baseImg = BaseImage(glb);
            Assert.Equal(expected, (baseImg.Width, baseImg.Height));
            var rest = GlbDyeReference.Decode(glb, e.Rest);
            var mask = GlbDyeReference.Decode(glb, e.Mask);
            Assert.Equal(expected, (rest.W, rest.H));
            Assert.Equal(expected, (mask.W, mask.H));
        }
    }

    // [EDGE-kan-41-glb-dye-masks-18]
    [Fact]
    public void Glb_DyeMask_ImagesDistinct()
    {
        // Same colours and dye (byte-identical rest and mask), different roughness: two glTF materials, two entries.
        var a = MaterialOf(Dyeable());
        var b = MaterialOf(Dyeable(rows: t => { for (int i = 28; i < 32; i++) t[i] = new Row(Vector3.One, Roughness: 0.9f); }));
        var glb = Bake(TwoMaterials(a, b));
        var entries = GlbDyeReference.Check(glb);
        Assert.Equal(2, entries.Count);
        var images = entries.SelectMany(e => new[] { e.Rest, e.Mask }).ToList();
        Assert.Equal(4, images.Distinct().Count());
        Assert.Equal(GlbDyeReference.ImageBytes(glb, entries[0].Mask), GlbDyeReference.ImageBytes(glb, entries[1].Mask));
    }

    // [EDGE-kan-41-glb-dye-masks-19] [EDGE-kan-42-dye-per-item-22]
    [Fact]
    public void Glb_DyeMask_GuardPrivacyDeterminism()
    {
        const string secret = "Qwxzyv";
        var b = Dyeable();
        b.Name = "Name" + secret;
        b.Author = "Author" + secret;
        var pack = Pack(b);
        Assert.Equal(1, Run(pack, Out("guard.glb"), GlbLimits.Default with { TouchGameData = true }).Code);
        var first = Run(pack, Out("a.glb"));
        var second = Run(pack, Out("b.glb"));
        Assert.Equal(0, first.Code);
        Assert.Single(GlbDyeReference.Check(first.Glb));
        var bytes = File.ReadAllBytes(first.Out);
        Assert.Equal(bytes, File.ReadAllBytes(second.Out));
        Assert.DoesNotContain(secret, Encoding.UTF8.GetString(bytes));
        var ext = first.Glb.Root.GetProperty("extensions").GetProperty("SOLONA_dye").GetRawText();
        Assert.DoesNotContain("\"", ext.Replace("\"materials\"", "").Replace("\"material\"", "").Replace("\"rest\"", "")
                                       .Replace("\"mask\"", "").Replace("\"channels\"", "").Replace("\"item\"", "")
                                       .Replace("\"slot\"", "").Replace("\"id\"", "").Replace("\"top\"", ""));   // no strings but its keys and slot codes
    }
}

/// <summary>Dye-word helpers for the dye-mask tests.</summary>
internal static class GlbExportTestsDye
{
    internal static int Channel(uint row) => (int)((row >> 27) & 0x3);
}
