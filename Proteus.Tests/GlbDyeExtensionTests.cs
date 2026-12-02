extern alias RefitCli;

using System;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;
using GlbDyeEntry = RefitCli::Proteus.Refit.Glb.GlbDyeEntry;
using GlbDyeExtension = RefitCli::Proteus.Refit.Glb.GlbDyeExtension;

namespace Proteus.Tests;

/// <summary><see cref="GlbDyeExtension.Write"/> on a bare glTF root: the guard and the JSON it adds (KAN-41).</summary>
public sealed class GlbDyeExtensionTests
{
    /// <summary>Two materials and four images; <paramref name="used"/> an extensionsUsed list to start from.</summary>
    private static JsonObject Root(params string[]? used)
    {
        var root = new JsonObject
        {
            ["materials"] = new JsonArray(new JsonObject(), new JsonObject()),
            ["images"] = new JsonArray(new JsonObject(), new JsonObject(), new JsonObject(), new JsonObject()),
        };
        if (used != null) root["extensionsUsed"] = new JsonArray([.. used.Select(u => (JsonNode?)JsonValue.Create(u))]);
        return root;
    }

    // [AC-kan-41-glb-dye-masks-1] [AC-kan-41-glb-dye-masks-4]
    [Fact]
    public void GlbDyeExtension_NoEntries_RootUnchanged()
    {
        var root = Root(null);
        string before = root.ToJsonString();
        GlbDyeExtension.Write(root, []);
        Assert.Equal(before, root.ToJsonString());
    }

    // [AC-kan-41-glb-dye-masks-1]
    [Fact]
    public void GlbDyeExtension_CreatesExtensionsAndUsed_SortedByMaterial()
    {
        var root = Root(null);
        GlbDyeExtension.Write(root, [new GlbDyeEntry(1, 2, 3, [0, 1]), new GlbDyeEntry(0, 0, 1, [1])]);
        Assert.Equal(["SOLONA_dye"], root["extensionsUsed"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Null(root["extensionsRequired"]);
        Assert.Equal("""{"materials":[{"material":0,"rest":0,"mask":1,"channels":[1]},{"material":1,"rest":2,"mask":3,"channels":[0,1]}]}""",
                     root["extensions"]!["SOLONA_dye"]!.ToJsonString());
    }

    // [AC-kan-41-glb-dye-masks-1]
    [Fact]
    public void GlbDyeExtension_KeepsOtherExtensions_NoDuplicateUse()
    {
        var root = Root("KHR_mesh_quantization", "SOLONA_dye");
        root["extensions"] = new JsonObject { ["OTHER"] = new JsonObject { ["x"] = 1 } };
        GlbDyeExtension.Write(root, [new GlbDyeEntry(0, 0, 1, [0])]);
        Assert.Equal(["KHR_mesh_quantization", "SOLONA_dye"], root["extensionsUsed"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(1, root["extensions"]!["OTHER"]!["x"]!.GetValue<int>());
        Assert.NotNull(root["extensions"]!["SOLONA_dye"]);
    }

    // [AC-kan-41-glb-dye-masks-1]
    [Theory]
    [InlineData(-1, 0, 1, "0")]
    [InlineData(2, 0, 1, "0")]     // material past the end
    [InlineData(0, -1, 1, "0")]
    [InlineData(0, 4, 1, "0")]     // rest past the end
    [InlineData(0, 0, 4, "0")]     // mask past the end
    [InlineData(0, 2, 2, "0")]     // rest == mask
    [InlineData(0, 0, 1, "")]      // no channel
    [InlineData(0, 0, 1, "1,0")]   // unsorted
    [InlineData(0, 0, 1, "2")]
    [InlineData(0, 0, 1, "0,0")]
    public void GlbDyeExtension_BadEntry_ThrowsAndLeavesRoot(int material, int rest, int mask, string channels)
    {
        var root = Root("KHR_mesh_quantization");
        string before = root.ToJsonString();
        int[] ch = channels.Length == 0 ? [] : [.. channels.Split(',').Select(int.Parse)];
        Assert.Throws<InvalidOperationException>(() => GlbDyeExtension.Write(root,
            [new GlbDyeEntry(1, 2, 3, [0]), new GlbDyeEntry(material, rest, mask, ch)]));
        Assert.Equal(before, root.ToJsonString());
    }
}
