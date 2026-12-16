using System;
using System.IO;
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

        ushort driven = ImcEntrySource.BitsDrivenFor(m, 43, "Body", null);

        Assert.Equal(0b10, driven);                       // Belt's bit b; Bow's deleted a is not driven
        Assert.Equal(0b10, ImcEntrySource.BitsDrivenFor(m, 43, "body", null));
        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(m, 44, "Body", null));
        Assert.Equal(0b10, ImcEntrySource.BitsDrivenFor(m, 44, "Body", "Toggles (Body)"));   // the item's own group, by name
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
        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(bare, 43, "Body", "G"));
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
        // Single: one option sets bit a, the other doesn't. Multi: an option over "none ticked". Combining: containers.
        var m = Read("{\"FileVersion\":4,\"Groups\":["
          + $"{{\"Type\":\"Single\",\"Name\":\"S\",\"Options\":[{{\"Name\":\"On\",\"Manipulations\":[{Manip(1)}]}},{{\"Name\":\"Off\",\"Manipulations\":[{Manip(0)}]}}]}},"
          + $"{{\"Type\":\"Multi\",\"Name\":\"M\",\"Options\":[{{\"Name\":\"Lace\",\"Manipulations\":[{Manip(4)}]}}]}},"
          + $"{{\"Type\":\"Combining\",\"Name\":\"C\",\"Options\":[{{\"Name\":\"x\"}}],\"Containers\":[{{\"Manipulations\":[{Manip(8)}]}},{{\"Manipulations\":[]}}]}}"
          + "]}");

        Assert.Equal(1 | 4 | 8, ImcEntrySource.BitsDrivenFor(m, 43, "Body", null));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-6")]
    public void BitsDrivenFor_never_counts_DefaultData_or_another_items_manipulation()
    {
        var m = Read("{\"FileVersion\":4,\"DefaultData\":{\"Manipulations\":[" + Manip(1) + "]},\"Groups\":["
          + $"{{\"Type\":\"Single\",\"Name\":\"S\",\"Options\":[{{\"Name\":\"A\",\"Manipulations\":[{Manip(2, set: 44)},{Manip(4, slot: "Legs")},{Manip(8, type: "Weapon")}]}},{{\"Name\":\"B\"}}]}}"
          + "]}");

        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(m, 43, "Body", null));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-42")]
    public void BitsDrivenFor_ignores_a_uniform_1023_manipulation()
    {
        var m = Read("{\"FileVersion\":4,\"DefaultData\":{\"Manipulations\":[" + Manip(1023) + "]},\"Groups\":["
          + $"{{\"Type\":\"Single\",\"Name\":\"Colour\",\"Options\":[{{\"Name\":\"Red\",\"Manipulations\":[{Manip(1023)}]}},{{\"Name\":\"Blue\",\"Manipulations\":[{Manip(1023)}]}}]}},"
          + $"{{\"Type\":\"Multi\",\"Name\":\"Extra\",\"Options\":[{{\"Name\":\"Gloss\",\"Manipulations\":[{Manip(1023)}]}}]}}"
          + "]}");

        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(m, 43, "Body", null));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-44")]
    public void BitsDrivenFor_ors_an_alternatives_manipulations_across_variants()
    {
        // One option carries variants 1 and 2 with different masks: ORed to 0b11. The other carries 0b01 only.
        var m = Read("{\"FileVersion\":4,\"Groups\":["
          + $"{{\"Type\":\"Single\",\"Name\":\"S\",\"Options\":[{{\"Name\":\"A\",\"Manipulations\":[{Manip(1, 1)},{Manip(2, 2)}]}},{{\"Name\":\"B\",\"Manipulations\":[{Manip(1, 1)}]}}]}}"
          + "]}");
        Assert.Equal(0b10, ImcEntrySource.BitsDrivenFor(m, 43, "Body", null));

        // The DefaultData base ORs the same way: variant 1 a, variant 2 b → base 0b11, and an option at 0b11 changes nothing.
        var d = Read("{\"FileVersion\":4,\"DefaultData\":{\"Manipulations\":[" + Manip(1, 1) + "," + Manip(2, 2) + "]},\"Groups\":["
          + $"{{\"Type\":\"Multi\",\"Name\":\"M\",\"Options\":[{{\"Name\":\"A\",\"Manipulations\":[{Manip(3)}]}}]}}"
          + "]}");
        Assert.Equal(0, ImcEntrySource.BitsDrivenFor(d, 43, "Body", null));
    }
}
