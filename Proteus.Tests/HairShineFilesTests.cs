using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Proteus.Services;
using Proteus.Services.HairFlow;
using Proteus.Services.Matcap;
using Xunit;
using static Proteus.Services.HairFlow.HairShineFiles;

namespace Proteus.Tests;

/// <summary>Which files the Shine slider changes: every one the hair's mask is read from in the mod, and no other.</summary>
public sealed class HairShineFilesTests : IDisposable
{
    private const string Model = "chara/human/c0201/obj/hair/h0001/model/c0201h0001_hir.mdl";
    private const string Name = "/mt_c0201h0001_hir_a.mtrl";
    private const string MaskPath = "chara/human/c0201/obj/hair/h0001/texture/c0201h0001_hir_mask.tex";
    private const string NormalPath = "chara/human/c0201/obj/hair/h0001/texture/c0201h0001_hir_norm.tex";

    private readonly string outer = Path.Combine(Path.GetTempPath(), "proteus-shinefiles-" + Guid.NewGuid().ToString("N"));
    private string Root => Path.Combine(outer, "mod");

    public HairShineFilesTests() => Directory.CreateDirectory(Root);

    public void Dispose()
    {
        try { Directory.Delete(outer, true); } catch (IOException) { }
    }

    private static string At(string name, ushort race = 201) => HairMaterialPath.GamePath(race, 1, name)!;

    private static byte[] Material(string shader = "hair.shpk", string normal = NormalPath, string mask = MaskPath)
        => SyntheticMatcapMod.Material(shader, [normal, mask], [(MatcapMaterial.SamplerNormal, 0), (MatcapMaterial.SamplerMask, 1)], [(0x59BDA0B1, [0f])]);

    /// <summary>A texture of one flat value, with this size and format.</summary>
    private static byte[] Texture(uint format = 0x1450, int side = 8)
    {
        var tex = new byte[80 + TextureLoader.Mip0ByteSize(format, side, side)];
        BinaryPrimitives.WriteUInt32LittleEndian(tex, 0x00800000);
        BinaryPrimitives.WriteUInt32LittleEndian(tex.AsSpan(4), format);
        BinaryPrimitives.WriteUInt16LittleEndian(tex.AsSpan(8), (ushort)side);
        BinaryPrimitives.WriteUInt16LittleEndian(tex.AsSpan(10), (ushort)side);
        (tex[12], tex[14], tex[15], tex[28]) = (1, 1, 1, 80);
        tex.AsSpan(80).Fill(120);
        return tex;
    }

    private void Put(string rel, byte[] bytes)
    {
        var at = Path.Combine(Root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(at)!);
        File.WriteAllBytes(at, bytes);
    }

    private void Mod(Dictionary<string, string> files, Dictionary<string, string>? first = null,
                     Dictionary<string, string>? second = null, Dictionary<string, string>? third = null)
    {
        var options = new[] { first, second, third }.OfType<Dictionary<string, string>>().ToArray();
        File.WriteAllText(Path.Combine(Root, "meta.json"), """{"FileVersion":3,"Name":"Shine"}""");
        File.WriteAllText(Path.Combine(Root, "default_mod.json"), JsonSerializer.Serialize(new { Files = files }));
        if (options.Length > 0)
            File.WriteAllText(Path.Combine(Root, "group_001_look.json"), JsonSerializer.Serialize(new
            {
                Name = "Look", Type = "Single", Options = options.Select((o, i) => new { Name = $"Look {i}", Files = o }),
            }));
    }

    private Found Find(string model = Model, string rel = "hair.mdl", string name = Name, Func<string, byte[]?>? game = null, bool native = true)
        => HairShineFiles.Find(Root, rel, model, [name, "/mt_c0201b0001_bibo.mtrl"], game ?? (_ => null), native);

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-14")]
    public void Every_option_and_port_serving_the_mask_is_found()
    {
        const string other = "chara/human/c0201/obj/hair/h0001/texture/own_mask.tex";
        Mod(new() { [Model] = "hair.mdl", [At(Name)] = "a.mtrl", [MaskPath] = "mask.tex" },
            new() { [MaskPath.ToUpperInvariant()] = "option\\mask.tex" },
            new() { [At(Name)] = "b.mtrl", [other] = "b mask.tex" },            // an option with a material, and a mask, of its own
            new() { [At(Name, 101)] = "a.mtrl", [MaskPath] = "mask.tex" });     // the same files again, for another race
        Put("a.mtrl", Material());
        Put("b.mtrl", Material(mask: other));
        foreach (var t in new[] { "mask.tex", "option/mask.tex", "b mask.tex" }) Put(t, Texture());
        var found = Find();
        Assert.Equal(["b mask.tex", "mask.tex", "option/mask.tex"], found.Files.Order());
        Assert.Empty(found.Left);
        Assert.Equal(Reason.None, found.Why);
    }

    /// <summary>Flag 0x8000 on a material's texture: the game loads "--name.tex" beside the name written.</summary>
    private static byte[] Flagged(byte[] material, params int[] textures)
    {
        foreach (int i in textures) material[16 + i * 4 + 3] |= 0x80;
        return material;
    }

    private const string DashedMask = "chara/human/c0201/obj/hair/h0001/texture/--c0201h0001_hir_mask.tex";

    [Fact]
    public void A_material_that_loads_the_dashed_name_has_that_file_changed()
    {
        Mod(new() { [Model] = "hair.mdl", [At(Name)] = "a.mtrl", [MaskPath] = "old.tex", [DashedMask] = "drawn.tex" });
        Put("old.tex", Texture());
        Put("drawn.tex", Texture());

        Put("a.mtrl", Material());
        Assert.Equal(["old.tex"], Find().Files);
        Put("a.mtrl", Flagged(Material(), 1));
        Assert.Equal(["drawn.tex"], Find().Files);
        Put("a.mtrl", Flagged(Material(), 0));   // the normal's flag says nothing of the mask
        Assert.Equal(["old.tex"], Find().Files);
    }

    [Fact]
    public void A_dashed_mask_the_mod_does_not_ship_is_not_in_the_mod()
    {
        Mod(new() { [Model] = "hair.mdl", [At(Name)] = "a.mtrl", [MaskPath] = "old.tex" });
        Put("old.tex", Texture());
        Put("a.mtrl", Flagged(Material(), 1));
        Assert.Equal(Reason.NotInMod, Find().Why);
    }

    [Fact]
    public void Another_use_of_the_dashed_file_is_seen()
    {
        Mod(new() { [Model] = "hair.mdl", [At(Name)] = "a.mtrl", [DashedMask] = "drawn.tex", ["chara/x/other.mtrl"] = "other.mtrl" });
        Put("drawn.tex", Texture());
        Put("a.mtrl", Flagged(Material(), 1));
        Put("other.mtrl", Flagged(Material(normal: MaskPath, mask: "chara/x/none.tex"), 0));
        Assert.Equal(new Left("drawn.tex", LeftWhy.OtherUse), Assert.Single(Find().Left));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-35")]
    public void Mask_outside_the_mod_gives_a_reason()
    {
        Mod(new() { [Model] = "hair.mdl", [At(Name)] = "a.mtrl" });
        Put("a.mtrl", Material());
        Assert.Equal(Reason.NotInMod, Find().Why);

        Put("a.mtrl", SyntheticMatcapMod.Gear(NormalPath, shader: "hair.shpk"));   // binds no mask
        Assert.Equal(Reason.NoMask, Find().Why);

        Put("a.mtrl", Material("character.shpk"));
        Assert.Equal(Reason.NotHair, Find().Why);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-36")]
    public void Outside_and_missing_files_are_skipped()
    {
        Mod(new() { [Model] = "hair.mdl", [At(Name)] = "a.mtrl", [MaskPath] = "..\\outside.tex" }, new() { [MaskPath] = "gone.tex" });
        Put("a.mtrl", Material());
        File.WriteAllBytes(Path.Combine(outer, "outside.tex"), Texture());
        Assert.Equal(Reason.NotInMod, Find().Why);
        Assert.Empty(Find().Files);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-37")]
    public void Normal_maps_and_legacy_masks_are_left_alone()
    {
        const string shared = "chara/equipment/e0001/texture/shared.tex";
        Mod(new() { [Model] = "hair.mdl", [At(Name)] = "a.mtrl", [MaskPath] = "mask.tex", ["chara/x/other.mtrl"] = "other.mtrl" },
            new() { [MaskPath] = "second.tex", [shared] = "second.tex" });
        Put("a.mtrl", Material());
        Put("mask.tex", Texture());
        Put("second.tex", Texture());

        // The rainbow's material shares the mask, and reads it the same way.
        Put("other.mtrl", Material("characterscroll.shpk", mask: shared));
        Assert.Equal(["mask.tex", "second.tex"], Find().Files.Order());

        Put("other.mtrl", Material("characterlegacy.shpk", mask: shared));
        Assert.Equal(["mask.tex"], Find().Files);
        Assert.Equal([new Left("second.tex", LeftWhy.LegacyMask)], Find().Left);

        Put("other.mtrl", Material("character.shpk", normal: shared, mask: "chara/x/m.tex"));
        Assert.Equal([new Left("second.tex", LeftWhy.OtherUse)], Find().Left);

        Put("other.mtrl", Material("character.shpk", normal: MaskPath, mask: "chara/x/m.tex"));
        Assert.Equal((Reason.AllLeft, 2), (Find().Why, Find().Left.Count));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-46")]
    public void Two_models_sharing_a_mask_read_one_value()
    {
        const string second = "chara/human/c0101/obj/hair/h0001/model/c0101h0001_hir.mdl";
        Mod(new() { [Model] = "hair.mdl", [second] = "hair m.mdl", [At(Name)] = "a.mtrl", [At(Name, 101)] = "a.mtrl", [MaskPath] = "mask.tex" },
            new() { [MaskPath] = "option.tex" });
        Put("a.mtrl", Material());
        Put("mask.tex", Texture());
        Put("option.tex", Texture(side: 16));
        var codec = new HairShineTexture.Codec((_, _, _, _) => null, (_, _, _) => []);
        Assert.Equal(0, ValueOf(Root, Find().Files));
        MeshVolumeService.SetShine(Root, ["mask.tex"], 45, codec);
        Assert.Equal(45, ValueOf(Root, Find().Files));
        Assert.Equal(45, ValueOf(Root, Find(second, "hair m.mdl").Files));
        Assert.Null(ValueOf(Root, []));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-51")]
    public void A_port_finds_the_authors_mask()
    {
        const string port = "chara/human/c0101/obj/hair/h0001/model/c0101h0001_hir.mdl", own = "/mt_c0201h0001_hir_a_port0101.mtrl";
        Mod(new() { [Model] = "hair.mdl", [At(Name)] = "a.mtrl", [MaskPath] = "mask.tex" },
            new() { [port] = "port.mdl", [At(own, 101)] = "a_port0101.mtrl" });
        Put("a.mtrl", Material());
        Put("a_port0101.mtrl", Material());
        Put("mask.tex", Texture());
        Assert.Equal(["mask.tex"], Find(port, "port.mdl", own).Files);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-52")]
    public void The_games_material_still_finds_the_mods_mask()
    {
        Mod(new() { [Model] = "hair.mdl", [MaskPath] = "mask.tex" });
        Put("mask.tex", Texture());
        Assert.Equal(["mask.tex"], Find(game: path => path == At(Name) ? Material() : null).Files);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-58")]
    public void Without_the_native_encoder_large_compressed_masks_are_refused()
    {
        Mod(new() { [Model] = "hair.mdl", [At(Name)] = "a.mtrl", [MaskPath] = "mask.tex" }, new() { [MaskPath] = "plain.tex" });
        Put("a.mtrl", Material());
        Put("mask.tex", Texture(0x6432, 2048));
        Put("plain.tex", Texture());
        Assert.Equal(["mask.tex", "plain.tex"], Find(native: false).Files.Order());   // exactly the limit

        Put("mask.tex", Texture(0x6432, 2052));
        Assert.Equal(2, Find().Files.Count);
        var found = Find(native: false);
        Assert.Equal(["plain.tex"], found.Files);
        Assert.Equal([new Left("mask.tex", LeftWhy.NoEncoder)], found.Left);

        Put("plain.tex", [1, 2, 3]);
        Assert.Equal(Reason.AllLeft, Find(native: false).Why);
        Assert.Contains(new Left("plain.tex", LeftWhy.Unsupported), Find().Left);
    }
}
