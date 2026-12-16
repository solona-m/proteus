using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The one manifest write the cleanup of deleted switches makes: a group's default attribute mask, and nothing else.
/// </summary>
public class PenumbraModMetaDefaultMaskTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "proteus_defmask_" + Path.GetRandomFileName());

    public PenumbraModMetaDefaultMaskTests() => Directory.CreateDirectory(root);

    public void Dispose() { try { Directory.Delete(root, true); } catch { } }

    private string Meta => Path.Combine(root, "meta.json");

    private const string Manifest =
        "{\"FileVersion\":4,\"Name\":\"Frock\",\"Unknown\":\"kept\",\"Groups\":["
      + "{\"Type\":\"Single\",\"Name\":\"Size\",\"Options\":[{\"Name\":\"S\"}]},"
      + "{\"Type\":\"Imc\",\"Name\":\"Straps\",\"Priority\":4,\"Page\":7,\"Odd\":[1,2],\"DefaultSettings\":5,"
      + "\"Identifier\":{\"ObjectType\":\"Equipment\",\"PrimaryId\":43,\"Variant\":1,\"EquipSlot\":\"Body\"},"
      + "\"DefaultEntry\":{\"MaterialId\":3,\"DecalId\":7,\"AttributeMask\":1022,\"SoundId\":2,\"Extra\":true},"
      + "\"Options\":[{\"Name\":\"Up\",\"AttributeMask\":512},{\"Name\":\"Down\",\"AttributeMask\":256}]},"
      + "{\"Type\":\"Multi\",\"Name\":\"Last\",\"Options\":[]}]}";

    private JsonObject Group(int at) => JsonNode.Parse(File.ReadAllText(Meta))!["Groups"]![at]!.AsObject();

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-6")]
    [Trait("Plan", "EDGE-ghost-part-switches-10")]
    public void SetImcDefaultMask_changes_only_the_mask_and_keeps_position_options_and_unknown_fields()
    {
        File.WriteAllText(Meta, Manifest);
        var before = Group(1);

        Assert.True(PenumbraModMeta.SetImcDefaultMask(root, "straps", 43, "Body", 1023));

        var after = Group(1);
        Assert.Equal(1023, (int)after["DefaultEntry"]!["AttributeMask"]!);
        after["DefaultEntry"]!.AsObject().Remove("AttributeMask");
        before["DefaultEntry"]!.AsObject().Remove("AttributeMask");
        Assert.True(JsonNode.DeepEquals(before, after), after.ToJsonString());

        var all = JsonNode.Parse(File.ReadAllText(Meta))!;
        Assert.Equal(["Size", "Straps", "Last"], all["Groups"]!.AsArray().Select(g => (string)g!["Name"]!));
        Assert.Equal("kept", (string)all["Unknown"]!);
    }

    [Theory]
    [InlineData("Gone")]
    [InlineData("Size")]
    [Trait("Plan", "EDGE-ghost-part-switches-38")]
    public void SetImcDefaultMask_writes_nothing_when_the_group_is_gone_or_not_Imc(string name)
    {
        File.WriteAllText(Meta, Manifest);
        var time = File.GetLastWriteTimeUtc(Meta);

        Assert.False(PenumbraModMeta.SetImcDefaultMask(root, name, 43, "Body", 1023));
        Assert.Equal(Manifest, File.ReadAllText(Meta));
        Assert.Equal(time, File.GetLastWriteTimeUtc(Meta));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-38")]
    public void SetImcDefaultMask_never_inserts_a_group_removed_since_it_was_read()
    {
        File.WriteAllText(Meta, Manifest);
        var read = ImcEntrySource.TryReadManifestImc(root)!;   // the cleanup's earlier read saw Straps
        Assert.Single(read.ImcGroups);

        // Penumbra deletes it meanwhile.
        var now = JsonNode.Parse(Manifest)!;
        now["Groups"]!.AsArray().RemoveAt(1);
        File.WriteAllText(Meta, now.ToJsonString());
        var written = File.ReadAllText(Meta);

        Assert.False(PenumbraModMeta.SetImcDefaultMask(root, "Straps", 43, "Body", 1023));
        Assert.Equal(written, File.ReadAllText(Meta));
        Assert.Equal(2, JsonNode.Parse(File.ReadAllText(Meta))!["Groups"]!.AsArray().Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-21")]
    public void SetImcDefaultMask_writes_nothing_when_unchanged_or_without_DefaultEntry()
    {
        File.WriteAllText(Meta, Manifest);
        Assert.False(PenumbraModMeta.SetImcDefaultMask(root, "Straps", 43, "Body", 1022));
        Assert.Equal(Manifest, File.ReadAllText(Meta));

        var noEntry = JsonNode.Parse(Manifest)!;
        noEntry["Groups"]![1]!.AsObject().Remove("DefaultEntry");
        var text = noEntry.ToJsonString();
        File.WriteAllText(Meta, text);
        Assert.False(PenumbraModMeta.SetImcDefaultMask(root, "Straps", 43, "Body", 1023));
        Assert.Equal(text, File.ReadAllText(Meta));
    }

    [Theory]
    [InlineData(44, "Body")]
    [InlineData(43, "Legs")]
    [Trait("Plan", "EDGE-ghost-part-switches-52")]
    [Trait("Plan", "AC-ghost-part-switches-13")]
    public void SetImcDefaultMask_writes_nothing_when_the_named_group_edits_another_item(int set, string slot)
    {
        File.WriteAllText(Meta, Manifest);
        var time = File.GetLastWriteTimeUtc(Meta);

        Assert.False(PenumbraModMeta.SetImcDefaultMask(root, "Straps", set, slot, 1023));
        Assert.Equal(Manifest, File.ReadAllText(Meta));
        Assert.Equal(time, File.GetLastWriteTimeUtc(Meta));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-52")]
    public void SetImcDefaultMask_writes_nothing_when_another_group_shares_the_name()
    {
        // A user's Single of the same name (another case): the rewrite would drop every group of the name.
        var manifest = Manifest.Replace("{\"Type\":\"Multi\",\"Name\":\"Last\"",
            "{\"Type\":\"Single\",\"Name\":\"STRAPS\",\"Options\":[{\"Name\":\"Mine\"}]},{\"Type\":\"Multi\",\"Name\":\"Last\"");
        File.WriteAllText(Meta, manifest);
        var time = File.GetLastWriteTimeUtc(Meta);

        Assert.False(PenumbraModMeta.SetImcDefaultMask(root, "Straps", 43, "Body", 1023));
        Assert.Equal(manifest, File.ReadAllText(Meta));
        Assert.Equal(time, File.GetLastWriteTimeUtc(Meta));
    }
}
