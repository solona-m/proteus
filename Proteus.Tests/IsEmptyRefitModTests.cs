using System;
using System.IO;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// <see cref="AutoRefitUndo.IsEmptyRefitMod"/> never takes an accessory saved from ticked parts for an empty refit mod:
/// it is made by Proteus and has no groups, but draws through its sidecar.
/// </summary>
public class IsEmptyRefitModTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "proteus-empty-refit", Guid.NewGuid().ToString("N"));

    public IsEmptyRefitModTests()
    {
        Directory.CreateDirectory(root);
        // As Penumbra leaves a mod it has loaded: a v4 manifest with an empty Groups array.
        File.WriteAllText(Path.Combine(root, "meta.json"),
            """{"FileVersion":4,"Name":"Belt (Robe)","Author":"Proteus","Groups":[]}""");
    }

    public void Dispose() { try { Directory.Delete(root, true); } catch { /* best effort */ } }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-24")]
    public void IsEmptyRefitMod_false_with_sidecar()
    {
        Assert.True(AutoRefitUndo.IsEmptyRefitMod(root));   // a fresh, empty Proteus mod: empty

        Directory.CreateDirectory(Path.Combine(root, SidecarDiscoveryService.SidecarSubdir));
        File.WriteAllText(Path.Combine(root, SidecarDiscoveryService.SidecarSubdir, "metadata.json"), "{}");
        Assert.False(AutoRefitUndo.IsEmptyRefitMod(root));
    }

    [Fact] // [EDGE-show-accessories-21]
    public void Emptied_refit_mod_is_still_empty()
    {
        const int set = 330;
        var edit = new PenumbraModMeta.EqpEdit(new PenumbraModMeta.ContainerRef(""), set, "Body", null, 0x3F0B);
        Assert.Equal(Proteus.Services.ShowAccessories.ShowAccessoriesWriter.Applied.Written,
                     Proteus.Services.ShowAccessories.ShowAccessoriesWriter.Apply(root, set, [edit], () => true, out _));
        Assert.True(AutoRefitUndo.IsEmptyRefitMod(root));

        // An entry that isn't ours is content.
        Assert.True(PenumbraModMeta.EditEqp(root, [edit with { SetId = 331 }]));
        Assert.False(AutoRefitUndo.IsEmptyRefitMod(root));
    }
}
