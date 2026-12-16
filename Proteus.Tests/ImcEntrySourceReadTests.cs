using System;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Which attribute bits a mod can still switch for an item, read off its manifest: what decides whether a Proteus
/// switch was deleted in Penumbra.
/// </summary>
public class ImcEntrySourceReadTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "proteus_imcread_" + Path.GetRandomFileName());

    public ImcEntrySourceReadTests() => Directory.CreateDirectory(root);

    public void Dispose() { try { Directory.Delete(root, true); } catch { } }

    private string Meta => Path.Combine(root, "meta.json");

    private ImcEntrySource.ManifestImc Read(string json)
    {
        File.WriteAllText(Meta, json);
        return ImcEntrySource.TryReadManifestImc(root)!;
    }

    private const string Body = "\"ObjectType\":\"Equipment\",\"PrimaryId\":43,\"Variant\":1,\"EquipSlot\":\"Body\"";

    private static string Manip(int mask, int variant = 1, int set = 43, string slot = "Body", string type = "Equipment")
        => $"{{\"Type\":\"Imc\",\"Manipulation\":{{\"ObjectType\":\"{type}\",\"PrimaryId\":{set},\"Variant\":{variant},"
         + $"\"EquipSlot\":\"{slot}\",\"Entry\":{{\"MaterialId\":1,\"AttributeMask\":{mask}}}}}}}";

    /// <summary>
    /// The shape Penumbra itself saves an <c>Imc</c> group in after an option was deleted
    /// (<c>ModSerialization.WriteMod</c> + <c>GroupSerialization.FillGroup</c>, Penumbra 1.7): string ids, zero
    /// <c>Priority</c> and <c>DefaultSettings</c> left out, the identifier's own spellings, the six-key default entry,
    /// and a disabling option carrying no mask.
    /// </summary>
    private const string PenumbraSaved =
        "{\"FileVersion\":4,\"Name\":\"Frock\",\"Author\":\"\",\"Description\":\"\",\"Image\":\"\",\"Version\":\"\","
      + "\"Website\":\"\",\"ModTags\":[],\"DefaultData\":{\"Files\":{},\"FileSwaps\":{},\"Manipulations\":[]},"
      + "\"Groups\":[{\"Version\":0,\"Name\":\"Toggles (Body)\",\"Description\":\"\",\"Image\":\"\",\"Page\":0,"
      + "\"Type\":\"Imc\",\"AllVariants\":true,\"OnlyAttributes\":true,"
      + "\"Identifier\":{" + Body + "},"
      + "\"DefaultEntry\":{\"MaterialId\":3,\"DecalId\":7,\"VfxId\":5,\"MaterialAnimationId\":9,\"AttributeMask\":0,\"SoundId\":2},"
      + "\"Options\":[{\"Id\":\"0b6f\",\"Name\":\"Belt\",\"Description\":\"\",\"AttributeMask\":2},"
      + "{\"Id\":\"9c1d\",\"Name\":\"Off\",\"Description\":\"\",\"IsDisableSubMod\":true}]}]}";

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-4")]
    [Trait("Plan", "EDGE-ghost-part-switches-1")]
    public void BitsDrivenFor_reads_penumbras_saved_imc_group_after_an_option_delete()
    {
        var m = Read(PenumbraSaved);

        ushort driven = ImcEntrySource.BitsDrivenFor(m, 43, "Body");

        Assert.Equal(0b10, driven);                       // Belt's bit b; Bow's deleted a is not driven
        Assert.Equal(0b10, ImcEntrySource.BitsDrivenFor(m, 43, "body"));
        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(m, 44, "Body"));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-4")]
    [Trait("Plan", "EDGE-ghost-part-switches-10")]
    public void TryReadManifestImc_reads_a_manifest_without_Groups_and_a_group_without_Options()
    {
        var none = Read("{\"FileVersion\":4,\"Name\":\"Frock\"}");
        Assert.Empty(none.ImcGroups);
        Assert.Empty(none.ChoiceGroups);

        var bare = Read("{\"FileVersion\":4,\"Groups\":[{\"Type\":\"Imc\",\"Name\":\"G\",\"Identifier\":{" + Body + "},"
                      + "\"DefaultEntry\":{\"AttributeMask\":0}}]}");
        Assert.Single(bare.ImcGroups);
        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(bare, 43, "Body"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("garbled")]
    [InlineData("array")]
    [InlineData("held")]
    [Trait("Plan", "AC-ghost-part-switches-10")]
    [Trait("Plan", "EDGE-ghost-part-switches-22")]
    public void TryReadManifestImc_returns_null_for_missing_garbled_or_held_manifest(string how)
    {
        FileStream? hold = null;
        switch (how)
        {
            case "garbled": File.WriteAllText(Meta, "{\"Groups\":["); break;
            case "array": File.WriteAllText(Meta, "[]"); break;
            case "held":
                File.WriteAllText(Meta, PenumbraSaved);
                hold = new FileStream(Meta, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                break;
        }
        try { Assert.Null(ImcEntrySource.TryReadManifestImc(root, waitIfHeld: false)); }
        finally { hold?.Dispose(); }
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-4")]
    [Trait("Plan", "EDGE-ghost-part-switches-5")]
    public void BitsDrivenFor_counts_a_bit_an_option_choice_changes()
    {
        // Single: one option sets bit a, the other doesn't. Multi: an option over "none ticked" (DefaultData's 0).
        // Combining: one container sets d, the other holds 0. Every alternative known, so only what varies is driven.
        var m = Read("{\"FileVersion\":4,\"DefaultData\":{\"Manipulations\":[" + Manip(0) + "]},\"Groups\":["
          + $"{{\"Type\":\"Single\",\"Name\":\"S\",\"Options\":[{{\"Name\":\"On\",\"Manipulations\":[{Manip(1)}]}},{{\"Name\":\"Off\",\"Manipulations\":[{Manip(0)}]}}]}},"
          + $"{{\"Type\":\"Multi\",\"Name\":\"M\",\"Options\":[{{\"Name\":\"Lace\",\"Manipulations\":[{Manip(4)}]}}]}},"
          + $"{{\"Type\":\"Combining\",\"Name\":\"C\",\"Options\":[{{\"Name\":\"x\"}}],\"Containers\":[{{\"Manipulations\":[{Manip(8)}]}},{{\"Manipulations\":[{Manip(0)}]}}]}}"
          + "]}");

        Assert.Equal(1 | 4 | 8, ImcEntrySource.BitsDrivenFor(m, 43, "Body"));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-6")]
    public void BitsDrivenFor_never_counts_DefaultData_or_another_items_manipulation()
    {
        var m = Read("{\"FileVersion\":4,\"DefaultData\":{\"Manipulations\":[" + Manip(1) + "]},\"Groups\":["
          + $"{{\"Type\":\"Single\",\"Name\":\"S\",\"Options\":[{{\"Name\":\"A\",\"Manipulations\":[{Manip(2, set: 44)},{Manip(4, slot: "Legs")},{Manip(8, type: "Weapon")}]}},{{\"Name\":\"B\"}}]}}"
          + "]}");

        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(m, 43, "Body"));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-42")]
    public void BitsDrivenFor_ignores_a_uniform_1023_manipulation()
    {
        var m = Read("{\"FileVersion\":4,\"DefaultData\":{\"Manipulations\":[" + Manip(1023) + "]},\"Groups\":["
          + $"{{\"Type\":\"Single\",\"Name\":\"Colour\",\"Options\":[{{\"Name\":\"Red\",\"Manipulations\":[{Manip(1023)}]}},{{\"Name\":\"Blue\",\"Manipulations\":[{Manip(1023)}]}}]}},"
          + $"{{\"Type\":\"Multi\",\"Name\":\"Extra\",\"Options\":[{{\"Name\":\"Gloss\",\"Manipulations\":[{Manip(1023)}]}}]}}"
          + "]}");

        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(m, 43, "Body"));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-44")]
    public void BitsDrivenFor_ors_an_alternatives_manipulations_across_variants()
    {
        // One option carries variants 1 and 2 with different masks: ORed to 0b11. The other carries 0b01 only.
        var m = Read("{\"FileVersion\":4,\"Groups\":["
          + $"{{\"Type\":\"Single\",\"Name\":\"S\",\"Options\":[{{\"Name\":\"A\",\"Manipulations\":[{Manip(1, 1)},{Manip(2, 2)}]}},{{\"Name\":\"B\",\"Manipulations\":[{Manip(1, 1)}]}}]}}"
          + "]}");
        Assert.Equal(0b10, ImcEntrySource.BitsDrivenFor(m, 43, "Body"));

        // The DefaultData base ORs the same way: variant 1 a, variant 2 b → base 0b11, and an option at 0b11 changes nothing.
        var d = Read("{\"FileVersion\":4,\"DefaultData\":{\"Manipulations\":[" + Manip(1, 1) + "," + Manip(2, 2) + "]},\"Groups\":["
          + $"{{\"Type\":\"Multi\",\"Name\":\"M\",\"Options\":[{{\"Name\":\"A\",\"Manipulations\":[{Manip(3)}]}}]}}"
          + "]}");
        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(d, 43, "Body"));
    }

    private static ImcEntrySource.DrivenDetail Detail(ImcEntrySource.ManifestImc m) => ImcEntrySource.DrivenDetailFor(m, 43, "Body");

    private static string Defaults(params int[] masks)
        => "\"DefaultData\":{\"Manipulations\":[" + string.Join(",", masks.Select(x => Manip(x))) + "]},";

    private static string Group(string kind, string name, params string?[] options)
        => $"{{\"Type\":\"{kind}\",\"Name\":\"{name}\",\"Options\":["
         + string.Join(",", options.Select((o, i) => o == null ? $"{{\"Name\":\"o{i}\"}}" : $"{{\"Name\":\"o{i}\",\"Manipulations\":[{o}]}}"))
         + "]}";

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-12")]
    [Trait("Plan", "EDGE-ghost-part-switches-46")]
    public void BitsDrivenFor_items_group_with_1023_and_no_manipulation_drives_nothing()
    {
        // ModPacker's "Items": options at 1023 on several variants, others with no manipulation, no DefaultData IMC.
        var m = Read("{\"FileVersion\":4,\"Groups\":["
          + Group("Multi", "Items", Manip(1023, 1) + "," + Manip(1023, 2), null, Manip(1023, 3)) + "]}");

        Assert.Equal(default, Detail(m));
        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(m, 43, "Body"));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-4")]
    [Trait("Plan", "EDGE-ghost-part-switches-47")]
    public void BitsDrivenFor_one_option_1022_drives_a()
    {
        var m = Read("{\"FileVersion\":4,\"Groups\":[" + Group("Single", "S", Manip(1022), null, null) + "]}");

        var d = Detail(m);
        Assert.Equal(1, d.ClearBesideUnknown);
        Assert.Equal(0, d.Varies);
        Assert.Equal(1, ImcEntrySource.BitsDrivenFor(m, 43, "Body"));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-48")]
    public void BitsDrivenFor_DefaultData_counts_only_next_to_an_alternatives_manipulation()
    {
        var beside = Read("{\"FileVersion\":4," + Defaults(1022) + "\"Groups\":[" + Group("Multi", "M", Manip(1023)) + "]}");
        Assert.Equal(1, Detail(beside).Varies);

        var alone = Read("{\"FileVersion\":4," + Defaults(1022) + "\"Groups\":[" + Group("Single", "S", null, null) + "]}");
        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(alone, 43, "Body"));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-49")]
    public void BitsDrivenFor_combining_containers_follow_the_known_mask_rule()
    {
        string Combining(string containers)
            => "{\"FileVersion\":4,\"Groups\":[{\"Type\":\"Combining\",\"Name\":\"C\",\"Options\":[{\"Name\":\"x\"}],"
             + "\"Containers\":[" + containers + "]}]}";

        var varies = Read(Combining($"{{\"Manipulations\":[{Manip(1023)}]}},{{\"Manipulations\":[{Manip(1022)}]}}"));
        Assert.Equal(1, Detail(varies).Varies);

        // A container with no manipulation is the game's own entry: it adds no mask, and 1023 leaves nothing clear.
        var bare = Read(Combining($"{{\"Manipulations\":[{Manip(1023)}]}},{{\"Manipulations\":[]}}"));
        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(bare, 43, "Body"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Plan", "AC-ghost-part-switches-12")]
    [Trait("Plan", "EDGE-ghost-part-switches-67")]
    public void BitsDrivenFor_a_uniform_mask_with_a_bit_clear_does_not_drive_it(bool withDefault)
    {
        var m = Read("{\"FileVersion\":4," + (withDefault ? Defaults(0x0FF) : "") + "\"Groups\":["
          + Group("Single", "Fit", Manip(0x0FF), Manip(0x0FF)) + "]}");

        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(m, 43, "Body") & (1 << 8));
        Assert.Equal(default, Detail(m));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-4")]
    [Trait("Plan", "EDGE-ghost-part-switches-68")]
    public void BitsDrivenFor_a_single_option_multi_without_DefaultData_drives_its_clear_bit()
    {
        var m = Read("{\"FileVersion\":4,\"Groups\":[" + Group("Multi", "M", Manip(0x3FF & ~(1 << 8))) + "]}");

        var d = Detail(m);
        Assert.Equal(1 << 8, d.ClearBesideUnknown);
        Assert.Equal(0, d.Varies);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-4")]
    [Trait("Plan", "EDGE-ghost-part-switches-68")]
    public void BitsDrivenFor_a_single_option_multi_with_DefaultData_drives_it_by_variation()
    {
        var m = Read("{\"FileVersion\":4," + Defaults(0x3FF) + "\"Groups\":[" + Group("Multi", "M", Manip(0x3FF & ~(1 << 8))) + "]}");

        var d = Detail(m);
        Assert.Equal(1 << 8, d.Varies);
        Assert.Equal(0, d.ClearBesideUnknown);
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-69")]
    public void DrivenDetailFor_parts_OR_to_BitsDrivenFor()
    {
        string[] fixtures =
        [
            PenumbraSaved,
            "{\"FileVersion\":4,\"Groups\":[" + Group("Multi", "Items", Manip(1023, 1) + "," + Manip(1023, 2), null) + "]}",
            "{\"FileVersion\":4,\"Groups\":[" + Group("Single", "S", Manip(1022), null) + "]}",
            "{\"FileVersion\":4," + Defaults(1022) + "\"Groups\":[" + Group("Multi", "M", Manip(1023)) + "]}",
            "{\"FileVersion\":4," + Defaults(0x0FF) + "\"Groups\":[" + Group("Single", "Fit", Manip(0x0FF), Manip(0x0FF)) + "]}",
            "{\"FileVersion\":4,\"Groups\":[" + Group("Multi", "M", Manip(0x2FF)) + "," + Group("Single", "T", Manip(5), Manip(6)) + "]}",
        ];
        foreach (var json in fixtures)
        {
            var m = Read(json);
            var d = Detail(m);
            Assert.Equal((ushort)(d.Imc | d.Varies | d.ClearBesideUnknown), ImcEntrySource.BitsDrivenFor(m, 43, "Body"));
            Assert.Equal(d.All, ImcEntrySource.BitsDrivenFor(m, 43, "Body"));
        }
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-13")]
    public void An_imc_group_named_like_the_items_own_but_editing_another_item_never_counts()
    {
        var m = Read("{\"FileVersion\":4,\"Groups\":[{\"Type\":\"Imc\",\"Name\":\"Toggles (Body)\","
          + "\"Identifier\":{\"ObjectType\":\"Equipment\",\"PrimaryId\":44,\"Variant\":1,\"EquipSlot\":\"Body\"},"
          + "\"DefaultEntry\":{\"AttributeMask\":0},\"Options\":[{\"Name\":\"Belt\",\"AttributeMask\":2}]}]}");

        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(m, 43, "Body"));
        Assert.Equal(2, ImcEntrySource.BitsDrivenFor(m, 44, "Body"));
        Assert.Contains("Toggles (Body)", m.AllGroupNames);
    }
}
