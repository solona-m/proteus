using System;
using System.Collections.Generic;
using System.Linq;
using Proteus;
using Proteus.Services;
using Proteus.Services.ActorHost;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The actor route's two destinations and their ordering, pinned to the original local route's SortStacks / ShellPhase
/// keys. The actor composer must not invent a second stacking order.
/// </summary>
public class ActorHostOverlayLayoutTests
{
    private const string ActiveBody = "chara/human/c1401/obj/body/b0001/material/v0001/mt_c1401b0001_bibo.mtrl";
    private const string InactiveBody = "chara/human/c9999/obj/body/b0001/material/v0001/mt_c9999b0001_bibo.mtrl";

    private static readonly ActorHostContext Ctx = new()
    {
        Identity = new ActorHostIdentity(2, (nint)0x111, (nint)0x222, "房屋佣人", "EventNpc"),
        CollectionId = Guid.Parse("814c1761-83c7-4938-868a-4d73bf9b581f"),
        CollectionName = "Default",
    };

    private static OverlayEntry Entry(string mod, int priority)
        => new(mod, "Test Mod", priority, true, new ProteusMetadata(), "/unused/Proteus");

    private static ResolvedOverlay Overlay(string group, string option, string material = ActiveBody)
        => new(new OverlayDescriptor { Layer = OverlayLayer.Skin, MaterialGamePaths = [material] },
            [new ColorTableRowPreset { Row = 16, SubRowA = new ColorTableSubRowPreset { Blend = RowBlend.Paint } }],
            group, option);

    private static ActorHostPlannedOverlay Planned(OverlayEntry entry, ResolvedOverlay overlay, OverlayLayer rendered)
        => new(entry, overlay, OverlayLayer.Skin, rendered, rendered == OverlayLayer.Gear,
            rendered == OverlayLayer.Gear, true,
            rendered == OverlayLayer.Gear ? OverlayDescriptor.DefaultGearShader : OverlayDescriptor.SkinShader, false);

    private static ActorHostPlan Plan(IReadOnlyList<ActorHostPlannedOverlay> overlays)
        => new() { Context = Ctx, Overlays = overlays };

    [Fact]
    public void GearOrder_UsesPriorityThenModTabStack_BottomToTop()
    {
        var config = new Configuration();
        config.OverlayModStackOrder["A"] = [Configuration.ModStackEntry("G", "top"), Configuration.ModStackEntry("G", "low")];
        var e5 = Entry("A", 5);
        var e1 = Entry("A", 1);
        var plan = Plan([
            Planned(e5, Overlay("G", "top"), OverlayLayer.Gear),
            Planned(e1, Overlay("G", "low"), OverlayLayer.Gear),
            Planned(Entry("A", 0), Overlay("G", "top"), OverlayLayer.Gear),
        ]);

        var ordered = ActorHostOverlayLayout.OrderGearOverlays(plan, config);

        Assert.Equal(3, ordered.Count);
        Assert.Equal(0, ordered[0].Entry.Priority);
        Assert.Equal(1, ordered[1].Entry.Priority);
        Assert.Equal(5, ordered[2].Entry.Priority);
        // A's tab stack says "top" is above "low"; bottom→top therefore puts low before top when priority ties.
        var tied = ordered.Where(o => o.Entry.Priority == 0).ToList();
        Assert.Single(tied);
        Assert.Equal("top", tied[0].Overlay.Option);
    }

    [Fact]
    public void GearOrder_TabStackBreaksEqualPriority_LowerOptionFirst()
    {
        var config = new Configuration();
        config.OverlayModStackOrder["A"] = [Configuration.ModStackEntry("G", "top"), Configuration.ModStackEntry("G", "low")];
        var e = Entry("A", 0);
        var plan = Plan([
            Planned(e, Overlay("G", "top"), OverlayLayer.Gear),
            Planned(e, Overlay("G", "low"), OverlayLayer.Gear),
        ]);

        var ordered = ActorHostOverlayLayout.OrderGearOverlays(plan, config);

        Assert.Equal(["low", "top"], ordered.Select(o => o.Overlay.Option).ToArray());
    }

    [Fact]
    public void SkinGrouping_KeepsOnlyActiveMaterials_AndBothModsOnTheSameBodyMaterial()
    {
        var cosmic = Entry("Cosmic", 0);
        var fishnet = Entry("Solona", 0);
        var plan = Plan([
            Planned(cosmic, Overlay("Bodysuit", "Black - 50%"), OverlayLayer.Gear),
            Planned(fishnet, Overlay("Style", "Fishnet"), OverlayLayer.Skin),
            Planned(fishnet, Overlay("Style", "Sheer", InactiveBody), OverlayLayer.Skin),
        ]);
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ActiveBody };

        var grouped = ActorHostOverlayLayout.GroupSkinByMaterial(plan, active);

        var pairs = Assert.Single(grouped);
        Assert.Equal(ActiveBody, pairs.Key);
        var only = Assert.Single(pairs.Value);
        Assert.Equal("Solona", only.Entry.ModDirectory);
        Assert.Equal("Fishnet", only.Overlay.Option);
        Assert.DoesNotContain(grouped.Values.SelectMany(v => v), p => p.Overlay.Option == "Sheer");
    }

    [Fact]
    public void SkinGrouping_PreservesPlanOrder_ForMultipleSkinModsOnOneMaterial()
    {
        var low = Entry("Low", 1);
        var high = Entry("High", 5);
        var plan = Plan([
            Planned(low, Overlay("G", "under"), OverlayLayer.Skin),
            Planned(high, Overlay("G", "over"), OverlayLayer.Skin),
        ]);
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ActiveBody };

        var pairs = Assert.Single(ActorHostOverlayLayout.GroupSkinByMaterial(plan, active)).Value;

        Assert.Equal(["Low", "High"], pairs.Select(p => p.Entry.ModDirectory).ToArray());
    }
}
