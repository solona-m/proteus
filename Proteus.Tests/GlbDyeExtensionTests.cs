extern alias RefitCli;

using System;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;
using GlbDyeEntry = RefitCli::Proteus.Refit.Glb.GlbDyeEntry;
using GlbDyeExtension = RefitCli::Proteus.Refit.Glb.GlbDyeExtension;
using GlbGearItem = RefitCli::Proteus.Refit.Glb.GlbGearItem;
using GlbModel = RefitCli::Proteus.Refit.Glb.GlbModel;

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

    // [AC-kan-42-dye-per-item-7]
    [Fact]
    public void GlbDyeExtension_WritesItemOnEveryEntry()
    {
        var root = Root(null);
        GlbDyeExtension.Write(root, [new GlbDyeEntry(1, 2, 3, [0], new GlbGearItem("top", 6197)),
                                     new GlbDyeEntry(0, 0, 1, [1], new GlbGearItem("dwn", 6198))]);
        Assert.Equal("""{"materials":[{"material":0,"rest":0,"mask":1,"channels":[1],"item":{"slot":"dwn","id":6198}},{"material":1,"rest":2,"mask":3,"channels":[0],"item":{"slot":"top","id":6197}}]}""",
                     root["extensions"]!["SOLONA_dye"]!.ToJsonString());
    }

    // [EDGE-kan-42-dye-per-item-16] [EDGE-kan-42-dye-per-item-4]
    [Fact]
    public void GlbDyeExtension_ItemOmittedWhenAnyEntryLacksOne()
    {
        var root = Root(null);
        GlbDyeExtension.Write(root, [new GlbDyeEntry(1, 2, 3, [0], new GlbGearItem("top", 6197)), new GlbDyeEntry(0, 0, 1, [1])]);
        Assert.DoesNotContain("item", root["extensions"]!["SOLONA_dye"]!.ToJsonString());
    }

    // [EDGE-kan-42-dye-per-item-5] [EDGE-kan-42-dye-per-item-6]
    [Theory]
    [InlineData("top", 0, "dwn", 6198)]       // id below range
    [InlineData("top", 10000, "dwn", 6198)]   // id above range
    [InlineData("top", 6197, "top", 6198)]    // two ids in one slot
    [InlineData("hir", 6197, "dwn", 6198)]    // a slot outside the list, built directly
    public void GlbDyeExtension_BadItem_ThrowsAndLeavesRoot(string slotA, int idA, string slotB, int idB)
    {
        var root = Root("KHR_mesh_quantization");
        string before = root.ToJsonString();
        Assert.Throws<InvalidOperationException>(() => GlbDyeExtension.Write(root,
            [new GlbDyeEntry(0, 0, 1, [0], new GlbGearItem(slotA, idA)), new GlbDyeEntry(1, 2, 3, [0], new GlbGearItem(slotB, idB))]));
        Assert.Equal(before, root.ToJsonString());
    }

    // [EDGE-kan-42-dye-per-item-21] the exporter's slot list is the reference's (and so solona-art's DYE_SLOTS), in order
    [Fact]
    public void GlbGearItem_Slots_MatchReference()
        => Assert.Equal(GlbDyeReference.DyeSlots, GlbGearItem.Slots);

    // [EDGE-kan-42-dye-per-item-16] [EDGE-kan-42-dye-per-item-17]
    [Theory]
    [InlineData("chara/equipment/e6197/model/c0201e6197_top.mdl", "equipment", "e6197", "top", "top", 6197)]
    [InlineData("chara/accessory/a9001/model/c0201a9001_wrs.mdl", "accessory", "a9001", "wrs", "wrs", 9001)]
    [InlineData("chara/accessory/a0012/model/c0201a0012_rir.mdl", "accessory", "a0012", "rir", "rir", 12)]
    [InlineData("chara/equipment/e9002/model/c0201e9002_xyz.mdl", "equipment", "e9002", "xyz", null, 0)]
    public void GlbGearItem_Of_ListedSlotsOnly(string path, string kind, string set, string slot, string? wantSlot, int wantId)
    {
        var item = GlbGearItem.Of(new GlbModel(path, kind, set, slot, "0201"));
        Assert.Equal(wantSlot == null ? null : new GlbGearItem(wantSlot, wantId), item);
    }
}
