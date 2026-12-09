extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.GlbFixtures;
using BakedMaterial = RefitCli::Proteus.Refit.Glb.BakedMaterial;
using GlbDye = RefitCli::Proteus.Refit.Glb.GlbDye;
using GlbLimits = RefitCli::Proteus.Refit.Glb.GlbLimits;
using GlbMaterialBaker = RefitCli::Proteus.Refit.Glb.GlbMaterialBaker;

namespace Proteus.Tests;

/// <summary>Plan glb-variant-dye: the flesh-tone mannequin, the richest material variant, the default dye.</summary>
public sealed partial class GlbExportTests
{
    private static string Mat(int v, string leaf = "mt_c0201e9001_top_a.mtrl") => $"chara/equipment/e9001/material/v{v:D4}/{leaf}";
    private static string Tx(int v, string kind, string leaf = "a") => $"chara/equipment/e9001/texture/v{v:D2}_{leaf}_{kind}.tex";

    /// <summary>A material in folder <paramref name="v"/> whose normal and id maps are <paramref name="side"/> px, row 0 coloured.</summary>
    private static void Variant(GlbPackBuilder b, int v, int side, Vector3 colour, string leaf = "mt_c0201e9001_top_a.mtrl",
                                string key = "a", int maskSide = 0)
    {
        b.File(Mat(v, leaf), Material(normal: Tx(v, "n", key), index: Tx(v, "id", key),
                                      rows: new Dictionary<int, Row> { [0] = new Row(colour) }));
        b.File(Tx(v, "n", key), FlatNormal(side, side));
        b.File(Tx(v, "id", key), Flat(side, side, 0, 255, 0));
        if (maskSide > 0) b.File(Tx(v, "m", key), Flat(maskSide, maskSide, 1, 2, 3));
    }

    private static string ImcManip(int materialId)
        => "[{\"Type\":\"Imc\",\"Manipulation\":{\"Entry\":{\"MaterialId\":" + materialId
         + ",\"DecalId\":0,\"VfxId\":0,\"MaterialAnimationId\":0,\"AttributeMask\":1023,\"SoundId\":0},"
         + "\"ObjectType\":\"Equipment\",\"PrimaryId\":9001,\"SecondaryId\":0,\"Variant\":1,\"EquipSlot\":\"Body\",\"BodySlot\":\"Unknown\"}}]";

    /// <summary>The red of material <paramref name="index"/>'s base texture at its first texel.</summary>
    private static int BaseRed(GlbFile glb, int index = 0) => BaseImage(glb, index).Data[0];

    // [AC-glb-variant-dye-1] [EDGE-glb-variant-dye-15] [EDGE-glb-own-set-material-9]
    [Fact]
    public void Glb_Mannequin_FleshTone()
    {
        var b = new GlbPackBuilder()
            .File(TopModel, Model(Quad("/mt_c0201b0001_bibo.mtrl", 0), Quad("/mt_c0201b0001_nails.mtrl", 2), Quad("/mt_c0201b0001_finger.mtrl", 4),
                                  Quad("/mt_c0201b0001_neolithe_undies.mtrl", 6), Quad("/mt_c0201e9001_top_b.mtrl", 8), Quad(TopMaterial, 20)))
            .File("chara/equipment/e9001/material/v0001/mt_c0201e9001_top_b.mtrl", Material("skin.shpk"));
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        var mannequin = r.Glb.Materials.Where(IsMannequin).ToList();
        var m = Assert.Single(mannequin);
        var f = m.GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor");
        Assert.InRange(f[0].GetSingle(), 0.7444f, 0.7464f);
        Assert.InRange(f[1].GetSingle(), 0.4115f, 0.4135f);
        Assert.InRange(f[2].GetSingle(), 0.2737f, 0.2757f);
        Assert.Equal((224, 172, 143), (GlbMaterialBaker.ToSrgb8(f[0].GetSingle()), GlbMaterialBaker.ToSrgb8(f[1].GetSingle()),
                                       GlbMaterialBaker.ToSrgb8(f[2].GetSingle())));
        Assert.False(m.GetProperty("pbrMetallicRoughness").TryGetProperty("baseColorTexture", out _));
        Assert.Equal(10, r.Glb.Primitives.Where(p => IsMannequin(r.Glb.Materials[p.GetProperty("material").GetInt32()]))
                                         .Sum(p => r.Glb.Indices(p).Length / 3));
    }

    // [AC-glb-variant-dye-2] [AC-glb-own-set-material-3]
    [Fact]
    public void Glb_Variant_RichestWins()
    {
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)));
        Variant(b, 1, 16, new Vector3(0.1f, 0, 0));
        Variant(b, 5, 64, new Vector3(0.5f, 0, 0));
        b.DefaultManipulations = ImcManip(1);
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        Assert.Equal(64, BaseImage(r.Glb).Width);
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.5f), (byte)BaseRed(r.Glb));

        // A big mask, never decoded, doesn't make a variant richer: the IMC folder stays.
        var masked = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)));
        Variant(masked, 1, 16, new Vector3(0.1f, 0, 0));
        Variant(masked, 3, 16, new Vector3(0.5f, 0, 0), maskSide: 256);
        masked.File(Mat(3), Material(normal: Tx(3, "n"), index: Tx(3, "id"), diffuse: null, mask: Tx(3, "m"),
                                     rows: new Dictionary<int, Row> { [0] = new Row(new Vector3(0.5f, 0, 0)) }));
        masked.DefaultManipulations = ImcManip(1);
        var m = Run(Pack(masked, "masked.pmp"), Out("masked.glb"));
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.1f), (byte)BaseRed(m.Glb));

        // An _id on a material without a gated table isn't decoded, so it doesn't count either.
        var tableless = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)));
        Variant(tableless, 1, 16, new Vector3(0.1f, 0, 0));
        tableless.File(Mat(4), Material(normal: Tx(1, "n"), index: Tx(4, "id"), tableBytes: 512, additional: 4));
        tableless.File(Tx(4, "id"), Flat(256, 256, 0, 255, 0));
        tableless.DefaultManipulations = ImcManip(1);
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.1f), (byte)BaseRed(Run(Pack(tableless, "tl.pmp"), Out("tl.glb")).Glb));
    }

    // [EDGE-glb-variant-dye-18] [AC-glb-own-set-material-3] [EDGE-glb-own-set-material-5]
    [Fact]
    public void Glb_Variant_OneFolderPerItem()
    {
        const string LeafB = "mt_c0201e9001_top_b.mtrl", LeafC = "mt_c0201e9002_top_c.mtrl";
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial, 0), Quad("/" + LeafB, 10), Quad("/" + LeafC, 20)));
        Variant(b, 1, 16, new Vector3(0.1f, 0, 0), key: "a");
        Variant(b, 1, 16, new Vector3(0.2f, 0, 0), LeafB, "b");
        b.File("chara/equipment/e9002/material/v0001/" + LeafC, Material(normal: Tx(1, "n", "c"), index: Tx(1, "id", "c"),
                                     rows: new Dictionary<int, Row> { [0] = new Row(new Vector3(0.3f, 0, 0)) }));
        b.File(Tx(1, "n", "c"), FlatNormal(16, 16));
        b.File(Tx(1, "id", "c"), Flat(16, 16, 0, 255, 0));
        Variant(b, 5, 64, new Vector3(0.6f, 0, 0), key: "a");
        Variant(b, 5, 16, new Vector3(0.7f, 0, 0), LeafB, "b");
        b.DefaultManipulations = ImcManip(1);
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        var reds = r.Glb.Primitives.Select(p => (X: r.Glb.Positions(p).Min(v => v.X),
                                                 Red: BaseRed(r.Glb, p.GetProperty("material").GetInt32())))
                                   .OrderBy(x => x.X).Select(x => x.Red).ToList();
        // a and b from v0005 (one folder for the item); c, of another set, from today's rule (v0001).
        Assert.Equal(new[] { 0.6f, 0.7f, 0.3f }.Select(c => (int)GlbMaterialBaker.ToSrgb8((float)(Half)c)).ToList(), reds);

        // A folder shipping more of the item's materials beats one with bigger textures for fewer of them.
        var more = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial, 0), Quad("/" + LeafB, 10)));
        Variant(more, 2, 64, new Vector3(0.1f, 0, 0), key: "a");
        Variant(more, 2, 64, new Vector3(0.2f, 0, 0), LeafB, "b");
        Variant(more, 6, 256, new Vector3(0.6f, 0, 0), key: "a");
        var m = Run(Pack(more, "more.pmp"), Out("more.glb"));
        Assert.All(m.Glb.Primitives, p => Assert.Equal(64, BaseImage(m.Glb, p.GetProperty("material").GetInt32()).Width));
    }

    // [EDGE-glb-variant-dye-19]
    [Fact]
    public void Glb_Variant_CandidateReadsBounded()
    {
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)));
        var padded = Material(normal: null, index: null).Concat(new byte[1 << 20]).ToArray();
        for (int v = 1; v <= 32; v++) b.File(Mat(v), padded);
        var read = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var r = Run(Pack(b), Out(), GlbLimits.Default with { BytesRead = (n, c) => read[n] = read.GetValueOrDefault(n) + c });
        Assert.Equal(0, r.Code);
        var candidates = read.Where(k => k.Key.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.All(candidates.Where(k => !k.Key.Contains("v0001")), k => Assert.True(k.Value <= 64 * 1024 + 1, $"{k.Key}: {k.Value}"));
        Assert.True(candidates.Where(k => !k.Key.Contains("v0001")).Sum(k => k.Value) <= 31L * (64 * 1024 + 1));
        // Every candidate declares past the cap, so none is opened (all score -1): the tie rule picks v0001, which the
        // bake then reads whole.
        Assert.True(read.Where(k => k.Key.Contains("v0001")).Sum(k => k.Value) > 1 << 20);
    }

    // [AC-glb-variant-dye-2] [EDGE-glb-variant-dye-1] [AC-glb-own-set-material-3]
    [Theory]
    [InlineData(3, 3)]
    [InlineData(-1, 1)]
    public void Glb_Variant_TieKeepsImcThenLowest(int materialId, int expected)
    {
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)));
        Variant(b, 1, 16, new Vector3(0.1f, 0, 0), key: "a");
        Variant(b, 3, 16, new Vector3(0.3f, 0, 0), key: "c");
        if (materialId > 0) b.DefaultManipulations = ImcManip(materialId);
        var r = Run(Pack(b), Out());
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)(expected / 10f)), (byte)BaseRed(r.Glb));
    }

    // [EDGE-glb-variant-dye-2]
    [Fact]
    public void Glb_Variant_UnreadableCandidateLoses()
    {
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)))
            .File(Mat(2), Material(normal: null, index: null, rows: new Dictionary<int, Row> { [0] = new Row(new Vector3(0.1f, 0, 0)) }))
            .File(Mat(1), [1, 2, 3, 4]);   // junk in the lower folder: it must lose (-1), not tie and win (0)
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        Assert.Equal(GlbMaterialBaker.Linear(GlbMaterialBaker.ToSrgb8((float)(Half)0.1f)), BaseFactor(r.Glb.Materials[0]), 2);
    }

    // [EDGE-glb-variant-dye-3]
    [Theory]
    [InlineData("small-entry")]
    [InlineData("8192")]
    [InlineData("zero")]
    [InlineData("offset")]
    public void Glb_Variant_LyingHeaderLoses(string kind)
    {
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)));
        Variant(b, 1, 16, new Vector3(0.1f, 0, 0), key: "a");
        Variant(b, 2, 64, new Vector3(0.2f, 0, 0), key: "b");   // larger: a broken check would let it win
        var lie = (byte[])b.Entries[Tx(2, "n", "b")].Clone();
        switch (kind)
        {
            case "small-entry": lie = lie[..200]; BitConverter.TryWriteBytes(lie.AsSpan(8), (ushort)4096); BitConverter.TryWriteBytes(lie.AsSpan(10), (ushort)4096); break;
            case "8192": BitConverter.TryWriteBytes(lie.AsSpan(8), (ushort)8192); BitConverter.TryWriteBytes(lie.AsSpan(10), (ushort)8192); break;
            case "zero": BitConverter.TryWriteBytes(lie.AsSpan(8), (ushort)0); BitConverter.TryWriteBytes(lie.AsSpan(10), (ushort)16); break;
            default: BitConverter.TryWriteBytes(lie.AsSpan(28), 0x7FFF0000u); break;
        }
        b.Entries[Tx(2, "n", "b")] = lie;
        b.Entries[Tx(2, "id", "b")] = lie;
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.1f), (byte)BaseRed(r.Glb));
    }

    // [EDGE-glb-variant-dye-4]
    [Fact]
    public void Glb_Variant_UnshippedTexturesCountZero()
    {
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)));
        Variant(b, 1, 16, new Vector3(0.1f, 0, 0));
        b.File(Mat(2), Material(normal: "chara/common/texture/big_n.tex", index: "chara/common/texture/big_id.tex",
                                rows: new Dictionary<int, Row> { [0] = new Row(new Vector3(0.2f, 0, 0)) }));
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);   // exit 0: no game-data read was recorded
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.1f), (byte)BaseRed(r.Glb));
    }

    // [EDGE-glb-variant-dye-5]
    [Fact]
    public void Glb_Variant_CandidateCap()
    {
        GlbPackBuilder Three(int? imc)
        {
            var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)));
            Variant(b, 1, 16, new Vector3(0.1f, 0, 0), key: "a");
            Variant(b, 2, 32, new Vector3(0.2f, 0, 0), key: "b");
            Variant(b, 3, 64, new Vector3(0.3f, 0, 0), key: "c");
            if (imc is { } i) b.DefaultManipulations = ImcManip(i);
            return b;
        }
        var capped = GlbLimits.Default with { MaxVariantCandidates = 2 };
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.2f), (byte)BaseRed(Run(Pack(Three(null), "a.pmp"), Out("a.glb"), capped).Glb));
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.3f), (byte)BaseRed(Run(Pack(Three(3), "b.pmp"), Out("b.glb"), capped).Glb));
    }

    // [AC-glb-variant-dye-5] [EDGE-glb-variant-dye-6]
    [Fact]
    public void Glb_Variant_PeekBounded()
    {
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)));
        Variant(b, 1, 16, new Vector3(0.1f, 0, 0), key: "a");
        Variant(b, 2, 64, new Vector3(0.2f, 0, 0), key: "b");
        b.Entries[Tx(2, "id", "b")] = new byte[20];   // shorter than a header: contributes 0
        var pack = Pack(b);
        var peeks = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var r = Run(pack, Out(), GlbLimits.Default with { HeaderPeek = (n, c) => peeks[n] = c });
        Assert.Equal(0, r.Code);
        Assert.NotEmpty(peeks);
        Assert.All(peeks.Values, c => Assert.True(c <= 32));
        Assert.Equal(20, peeks[Tx(2, "id", "b")]);

        // No allowance left after the materials: peeks read nothing and the tie rule picks the lowest.
        // Room for the model and the first candidate material: that folder's peeks then find under 32 bytes left.
        long spent = b.Entries[TopModel].Length + b.Entries[Mat(1)].Length + 10;
        var starved = new Dictionary<string, long>();
        var s = Run(pack, Out("s.glb"), GlbLimits.Default with { MaxInflatedBytes = spent, HeaderPeek = (n, c) => starved[n] = c });
        Assert.Equal(0, s.Code);
        Assert.Empty(starved);
        Assert.Equal(0.6f, BaseFactor(s.Glb.Materials[0]), 3);   // no allowance left to bake either: the flat fallback
    }

    // [EDGE-glb-variant-dye-7] [EDGE-glb-own-set-material-9]
    [Fact]
    public void Glb_Variant_FullPathAndSingleFolder_Unchanged()
    {
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(Mat(2))));
        Variant(b, 1, 64, new Vector3(0.1f, 0, 0), key: "a");
        Variant(b, 2, 16, new Vector3(0.2f, 0, 0), key: "b");
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.2f), (byte)BaseRed(Run(Pack(b), Out()).Glb));

        var one = Coloured();
        var peeks = new List<string>();
        Assert.Equal(0, Run(Pack(one, "one.pmp"), Out("one.glb"), GlbLimits.Default with { HeaderPeek = (n, _) => peeks.Add(n) }).Code);
        Assert.Empty(peeks);
    }

    /// <summary>The Fireworks shape: rows 28–31 white (all others black), dye 28/29 channel 1 and 30/31 channel 0; the left
    /// half of the _id on row 30, the right half on row 28.</summary>
    private static GlbPackBuilder Dyeable(Action<Dictionary<int, Row>>? rows = null, Dictionary<int, uint>? dye = null,
                                          string? diffuse = null, bool shipDiffuse = false, string shader = "character.shpk",
                                          int? dataSetSize = null, uint additional = 0x534, (byte R, byte G)[]? id = null)
    {
        var table = new Dictionary<int, Row>();
        for (int i = 0; i < 32; i++) table[i] = new Row(i >= 28 ? Vector3.One : Vector3.Zero);
        rows?.Invoke(table);
        dye ??= new Dictionary<int, uint> { [28] = 0x0DF00003, [29] = 0x0DF00003, [30] = 0x05F00003, [31] = 0x05F00003 };
        id ??= [(255, 255), (238, 255)];
        var ids = id;
        var b = Basic(Material(shader, diffuse: diffuse, rows: table, dye: dye, dataSetSize: dataSetSize, additional: additional),
                      FlatNormal(2, 1), Tex(2, 1, (x, _) => (ids[x].R, ids[x].G, 0, 255)));
        if (shipDiffuse && diffuse != null) b.File(diffuse, Flat(2, 1, 255, 255, 255));
        return b;
    }

    private (byte R, byte G, byte B) Texel(GlbPackBuilder pack, int x, params string[] extra)
    {
        var glb = Bake(pack, extra);
        return Px(BaseImage(glb), x) is var p ? (p.R, p.G, p.B) : default;
    }

    // [AC-glb-variant-dye-3] [AC-kan-41-glb-dye-masks-3] [EDGE-kan-41-glb-dye-masks-26]
    [Fact]
    public void Glb_Dye_PureWhite_Channel0Red_Channel1White()
    {
        // The default dye now applies only without SOLONA_dye: here the dye budget is spent.
        var pack = Dyeable();
        var left = Texel(pack, 0, NoDyeBudget);
        Near(120, left.R); Near(26, left.G); Near(26, left.B);
        var right = Texel(pack, 1, NoDyeBudget);
        Assert.Equal((255, 255, 255), (right.R, right.G, right.B));
    }

    // [AC-glb-variant-dye-4] [EDGE-glb-variant-dye-8]
    [Fact]
    public void Glb_Dye_NotWhite_Undyed()
    {
        var pack = Dyeable(rows: t => t[28] = new Row(new Vector3(0.5f)));
        Assert.Equal((255, 255, 255), Texel(pack, 0));
        var right = Texel(pack, 1);
        Near(GlbMaterialBaker.ToSrgb8(0.5f), right.R);
    }

    // [AC-glb-variant-dye-4] [EDGE-glb-variant-dye-9]
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Glb_Dye_BaseTexture_Undyed(bool shipped)
    {
        var pack = Dyeable(diffuse: DiffuseTex, shipDiffuse: shipped);
        Assert.Equal((255, 255, 255), Texel(pack, 0));
    }

    // [EDGE-glb-variant-dye-10]
    [Theory]
    [InlineData("no-flag")]
    [InlineData("short")]
    [InlineData("no-diffuse-bit")]
    public void Glb_Dye_NoDyeTable_Undyed(string kind)
    {
        var pack = kind switch
        {
            "no-flag" => Dyeable(additional: 0x534) is var p && Strip(p) ? p : p,
            "short" => Dyeable(dataSetSize: 2100),
            _ => Dyeable(dye: new Dictionary<int, uint> { [30] = 0x05F00002, [31] = 0x05F00002 }),
        };
        var glb = Bake(pack);
        var img = glb.TextureOf(glb.Materials[0], "pbrMetallicRoughness", "baseColorTexture");
        if (img == null) Assert.NotEqual(GlbDye.DefaultDyeLinear.X, BaseFactor(glb.Materials[0]), 3);   // unreadable: flat, undyed
        else Assert.Equal((255, 255, 255), (Px(img, 0).R, Px(img, 0).G, Px(img, 0).B));
    }

    /// <summary>Clears the dye flag 0x8 in the additional data of the pack's top material.</summary>
    private static bool Strip(GlbPackBuilder pack)
    {
        var m = pack.Entries[TopMaterialPath];
        int at = GearMaterialWriter.ColorTableStart(m);
        BitConverter.TryWriteBytes(m.AsSpan(at - m[15]), BitConverter.ToUInt32(m, at - m[15]) & ~0x8u);
        return true;
    }

    // [EDGE-glb-variant-dye-11]
    [Theory]
    [InlineData(0x05F00002u)]   // channel 0, no diffuse flag
    [InlineData(0x00000003u)]   // channel 0, flag but template 0
    [InlineData(0x15F00003u)]   // channel 2
    [InlineData(0x1DF00003u)]   // channel 3
    public void Glb_Dye_FlagAndChannelRules(uint row)
    {
        var pack = Dyeable(dye: new Dictionary<int, uint> { [30] = row, [31] = row, [28] = 0x0DF00003 });
        Assert.Equal((255, 255, 255), Texel(pack, 0));
    }

    // [EDGE-glb-variant-dye-12] [AC-glb-legacy-id-4] [EDGE-glb-legacy-id-4]
    [Theory]
    [InlineData("characterlegacy.shpk")]
    [InlineData("characterglass.shpk")]
    public void Glb_Dye_OtherShaders_Undyed(string shader)
    {
        // Every row white and the normal's alpha on pair 16, so a legacy material without an _id samples row 30 (white,
        // dyeable) through its normal-alpha fallback: that fallback is never dyed (glass never is).
        var table = new Dictionary<int, Row>();
        for (int i = 0; i < 32; i++) table[i] = new Row(Vector3.One);
        var dye = new Dictionary<int, uint> { [0] = 0x05F00003, [30] = 0x05F00003, [31] = 0x05F00003 };
        var glb = Bake(Basic(Material(shader, index: null, rows: table, dye: dye), FlatNormal(2, 1, alpha: 255)));
        var img = glb.TextureOf(glb.Materials[0], "pbrMetallicRoughness", "baseColorTexture");
        if (img == null)
        {
            Assert.NotEqual(GlbDye.DefaultDyeLinear.X, BaseFactor(glb.Materials[0]), 3);
            return;
        }
        for (int x = 0; x < img.Width; x++) Assert.True(Px(img, x).G > 100, $"texel {x} is dyed");
    }

    // [EDGE-glb-variant-dye-13] [EDGE-kan-41-glb-dye-masks-26]
    [Fact]
    public void Glb_Dye_DiffuseOnly()
    {
        var dyed = Bake(Dyeable(), NoDyeBudget);
        var plain = Bake(Dyeable(dye: new Dictionary<int, uint>()), NoDyeBudget);
        var a = dyed.Materials[0];
        var b = plain.Materials[0];
        static string Mode(System.Text.Json.JsonElement m) => m.TryGetProperty("alphaMode", out var x) ? x.GetString()! : "OPAQUE";
        Assert.Equal(Mode(b), Mode(a));
        Assert.Equal(plain.TextureOf(b, "normalTexture")!.Data, dyed.TextureOf(a, "normalTexture")!.Data);
        Assert.Equal(b.GetProperty("pbrMetallicRoughness").TryGetProperty("metallicRoughnessTexture", out _),
                     a.GetProperty("pbrMetallicRoughness").TryGetProperty("metallicRoughnessTexture", out _));
        Assert.Equal(b.TryGetProperty("emissiveFactor", out _), a.TryGetProperty("emissiveFactor", out _));
        Assert.NotEqual(BaseImage(plain).Data, BaseImage(dyed).Data);
    }

    // [EDGE-glb-variant-dye-14] [EDGE-kan-41-glb-dye-masks-26]
    [Fact]
    public void Glb_Dye_SampledRowsFollowBake()
    {
        // Green 255 samples only A (row 30): a non-white B (row 31) doesn't block the dye.
        var a = Dyeable(rows: t => t[31] = new Row(new Vector3(0.5f)), id: [(255, 255), (255, 255)]);
        Near(120, Texel(a, 0, NoDyeBudget).R);
        // Green 0 samples B: a non-white row 31 blocks it.
        var b = Dyeable(rows: t => t[31] = new Row(new Vector3(0.5f)), id: [(255, 0), (255, 0)]);
        Assert.NotEqual(120, Texel(b, 0, NoDyeBudget).R);
        // Green 128 samples both.
        var both = Dyeable(rows: t => t[31] = new Row(new Vector3(0.5f)), id: [(255, 128), (255, 128)]);
        Assert.NotEqual(120, Texel(both, 0, NoDyeBudget).R);
        Assert.Equal(new[] { 30, 31 }.ToHashSet(), GlbDye.SampledRows([255, 128, 0, 255], 1));
        Assert.Equal(new[] { 0 }.ToHashSet(), GlbDye.SampledRows(null, 4));
    }

    // [EDGE-glb-variant-dye-16]
    [Fact]
    public void Glb_VariantDye_Deterministic()
    {
        var b = Dyeable();
        Variant(b, 2, 16, new Vector3(0.2f, 0, 0), key: "b");
        var pack = Pack(b);
        Assert.Equal(File.ReadAllBytes(Run(pack, Out("a.glb")).Out), File.ReadAllBytes(Run(pack, Out("b.glb")).Out));
    }

    // [AC-glb-variant-dye-5] [EDGE-glb-variant-dye-17]
    [Fact]
    public void Glb_VariantDye_PrivacyAndGuard()
    {
        const string secret = "Qwxzyv";
        var b = Dyeable();
        b.Name = "Name" + secret;
        b.Author = "Author" + secret;
        Variant(b, 2, 16, new Vector3(0.2f, 0, 0), key: "b");
        var pack = Pack(b);
        var ok = Run(pack, Out());
        Assert.Equal(0, ok.Code);   // 0 also means no game-data read was recorded
        Assert.DoesNotContain(secret, Encoding.UTF8.GetString(File.ReadAllBytes(ok.Out)));
        Assert.DoesNotContain(secret, ok.Stdout + ok.Stderr);
        var refused = Run(pack, Out("r.glb"), "--race", "c1501");
        Assert.Equal("{\"why\":\"race-not-covered\"}\n", refused.Stdout);
    }

    // [AC-glb-variant-dye-3]
    [Fact]
    public void GlbDye_RowLayout()
    {
        Assert.True(GlbDye.Diffuse(0x0DF00003));
        Assert.Equal(1520, GlbDye.Template(0x0DF00003));
        Assert.Equal(1, GlbDye.Channel(0x0DF00003));
        Assert.Equal(1520, GlbDye.Template(0x05F00003));
        Assert.Equal(0, GlbDye.Channel(0x05F00003));
        Assert.False(GlbDye.Diffuse(0x00000002));
        Assert.Equal((120, 26, 26), GlbDye.DefaultDyeSrgb);
        Assert.Equal(0.1878f, GlbDye.DefaultDyeLinear.X, 3);
        Assert.Equal(BakedMaterial.Mannequin.BaseFactor.X, GlbMaterialBaker.Linear(224), 5);
    }

    // [EDGE-glb-variant-dye-14] [EDGE-kan-41-glb-dye-masks-26]
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Glb_Dye_NoIdMap_Row0Decides(bool row0White)
    {
        // No _id: the bake samples pair 1 A (row 0) only.
        var table = new Dictionary<int, Row> { [0] = new Row(row0White ? Vector3.One : new Vector3(0.5f)) };
        var mtrl = Material(index: null, rows: table, dye: new Dictionary<int, uint> { [0] = 0x05F00003 });
        var glb = Bake(Basic(mtrl, FlatNormal()), NoDyeBudget);
        var p = Px(BaseImage(glb), 0);
        if (row0White) { Near(120, p.R); Near(26, p.G); }
        else Near(GlbMaterialBaker.ToSrgb8(0.5f), p.G);
    }

    // [AC-glb-variant-dye-5] [EDGE-glb-variant-dye-19]
    [Fact]
    public void Glb_Variant_MaterialNamesPastCap_DontVote()
    {
        // Five names, the cap at 1: only the first (shipped small in v0001 and v0002 alike) votes. Names past the cap,
        // shipped big in v0002 only, would make v0002 win if they counted.
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial, 0), Quad("/mt_c0201e9001_top_b.mtrl", 10),
                                                          Quad("/mt_c0201e9001_top_c.mtrl", 20)));
        Variant(b, 1, 16, new Vector3(0.1f, 0, 0), key: "a");
        Variant(b, 2, 16, new Vector3(0.2f, 0, 0), key: "a2");
        Variant(b, 2, 256, new Vector3(0.3f, 0, 0), "mt_c0201e9001_top_b.mtrl", "b");
        Variant(b, 2, 256, new Vector3(0.3f, 0, 0), "mt_c0201e9001_top_c.mtrl", "c");
        var r = Run(Pack(b), Out(), GlbLimits.Default with { MaxMaterialsPerModel = 1 });
        Assert.Equal(0, r.Code);
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.1f), (byte)BaseRed(r.Glb));
    }

    // [EDGE-glb-variant-dye-19]
    [Fact]
    public void Glb_Variant_ItemCandidateBudget()
    {
        // Three materials of about 50 KiB in two folders, the candidate cap at 1: the item may spend 1 × 64 KiB on
        // candidates. top_a is read (50 KiB); top_b and top_c no longer fit what is left, so each is read only once, by
        // the bake. The budget is never overshot.
        string[] leaves = ["mt_c0201e9001_top_a.mtrl", "mt_c0201e9001_top_b.mtrl", "mt_c0201e9001_top_c.mtrl"];
        var b = new GlbPackBuilder().File(TopModel, Model(Quad("/" + leaves[0], 0), Quad("/" + leaves[1], 10), Quad("/" + leaves[2], 20)));
        var padded = Material(normal: null, index: null).Concat(new byte[50 * 1024]).ToArray();
        foreach (var leaf in leaves)
            for (int v = 1; v <= 2; v++) b.File(Mat(v, leaf), padded);
        var reads = new List<string>();
        var r = Run(Pack(b), Out(), GlbLimits.Default with { MaxVariantCandidates = 1, BytesRead = (n, _) => reads.Add(n) });
        Assert.Equal(0, r.Code);
        int Count(string leaf) => reads.Count(n => n.EndsWith("v0001/" + leaf, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, Count(leaves[0]));   // scored, then baked
        Assert.Equal(1, Count(leaves[1]));   // bigger than what is left: scored -1 unread, baked only
        Assert.Equal(1, Count(leaves[2]));
    }

    // [AC-glb-variant-dye-3]
    [Fact]
    public void GlbDye_InfiniteDiffuse_NotWhite()
    {
        var table = Enumerable.Range(0, 32).Select(_ => new GearMaterialWriter.TableRow(
            new Vector3(float.PositiveInfinity, 1, 1), default, default, 0, 0, 0)).ToArray();
        var dye = new uint[32];
        dye[0] = 0x05F00003;
        Assert.False(GlbDye.ShouldDye(table, dye, new HashSet<int> { 0 }, namesDiffuse: false));
    }

    // [AC-glb-variant-dye-2] [EDGE-glb-variant-dye-3]
    [Fact]
    public void Glb_Variant_DecodeLimitsBoundScoring()
    {
        // An honest 64 px v0002 against 16 px v0001: it wins normally, but not past the decode side limit (32 here), and
        // not when its entries are over the per-entry cap.
        GlbPackBuilder Two()
        {
            var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)));
            Variant(b, 1, 16, new Vector3(0.1f, 0, 0), key: "a");
            Variant(b, 2, 64, new Vector3(0.2f, 0, 0), key: "b");
            return b;
        }
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.2f), (byte)BaseRed(Run(Pack(Two(), "a.pmp"), Out("a.glb")).Glb));
        var side = Run(Pack(Two(), "b.pmp"), Out("b.glb"), GlbLimits.Default with { MaxTextureSide = 32 });
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.1f), (byte)BaseRed(side.Glb));
        var entry = Run(Pack(Two(), "c.pmp"), Out("c.glb"), GlbLimits.Default with { MaxEntryBytes = 8000 });
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.1f), (byte)BaseRed(entry.Glb));
    }

    // [AC-glb-variant-dye-2]
    [Fact]
    public void Glb_Variant_DiffuseCounts()
    {
        // Same normal and _id everywhere; v0002's only advantage is a larger diffuse, and it wins.
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)))
            .File(NormalTex, FlatNormal(16, 16)).File(IndexTex, Flat(16, 16, 0, 255, 0))
            .File(Tx(1, "d"), Flat(16, 16, 255, 255, 255)).File(Tx(2, "d"), Flat(64, 64, 255, 255, 255));
        var white = new Dictionary<int, Row> { [0] = new Row(new Vector3(1, 1, 1)) };
        b.File(Mat(1), Material(diffuse: Tx(1, "d"), rows: white));
        b.File(Mat(2), Material(diffuse: Tx(2, "d"), rows: white));
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        Assert.Equal(64, BaseImage(r.Glb).Width);
    }

    // [AC-glb-variant-dye-2] [EDGE-glb-variant-dye-1]
    [Theory]
    [InlineData(32, 48, 2)]    // the IMC folder (v0002) is a real colourway, under 4x poorer: kept
    [InlineData(32, 64, 2)]    // exactly 4x poorer: still kept (only MORE than 4x replaces it)
    [InlineData(16, 64, 1)]    // 16x poorer: a placeholder, replaced by the richest (v0001)
    public void Glb_Variant_ImcKeptUnlessPlaceholder(int imcSide, int otherSide, int expected)
    {
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)));
        Variant(b, 1, otherSide, new Vector3(0.1f, 0, 0), key: "a");
        Variant(b, 2, imcSide, new Vector3(0.2f, 0, 0), key: "b");
        b.DefaultManipulations = ImcManip(2);
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)(expected / 10f)), (byte)BaseRed(r.Glb));
    }

    // [EDGE-glb-variant-dye-3]
    [Fact]
    public void Glb_Variant_UnknownFormatHeaderScoresZero()
    {
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)));
        Variant(b, 1, 16, new Vector3(0.1f, 0, 0), key: "a");
        Variant(b, 2, 16, new Vector3(0.2f, 0, 0), key: "b");
        var liar = new byte[80];
        BitConverter.TryWriteBytes(liar.AsSpan(4), 0xDEADu);
        BitConverter.TryWriteBytes(liar.AsSpan(8), (ushort)4096);
        BitConverter.TryWriteBytes(liar.AsSpan(10), (ushort)4096);
        BitConverter.TryWriteBytes(liar.AsSpan(28), 80u);
        b.Entries[Tx(2, "n", "b")] = liar;
        b.Entries[Tx(2, "id", "b")] = liar;
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.1f), (byte)BaseRed(r.Glb));
    }

    // [AC-glb-variant-dye-2] [EDGE-glb-variant-dye-18]
    [Fact]
    public void Glb_Variant_ImcShippingFewerMaterials_Loses()
    {
        // The IMC folder (v0002) ships only top_a; v0001 ships top_a and top_b at the same size: v0001 wins on count,
        // although v0002's pixels are within 4x.
        const string LeafB = "mt_c0201e9001_top_b.mtrl";
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial, 0), Quad("/" + LeafB, 10)));
        Variant(b, 1, 32, new Vector3(0.1f, 0, 0), key: "a");
        Variant(b, 1, 32, new Vector3(0.1f, 0, 0), LeafB, "b");
        Variant(b, 2, 32, new Vector3(0.2f, 0, 0), key: "a2");
        b.DefaultManipulations = ImcManip(2);
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        var first = r.Glb.Primitives.OrderBy(p => r.Glb.Positions(p).Min(v => v.X)).First();
        Near(GlbMaterialBaker.ToSrgb8((float)(Half)0.1f), (byte)BaseRed(r.Glb, first.GetProperty("material").GetInt32()));
    }
}
