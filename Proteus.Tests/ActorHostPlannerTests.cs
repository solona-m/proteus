using System;
using System.Collections.Generic;
using Proteus;
using Proteus.Services;
using Proteus.Services.ActorHost;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// C-stage actor planner: the same promotion rules as the local route, an explicit host gate, and no local fallbacks.
/// No live I/O is involved.
/// </summary>
public class ActorHostPlannerTests
{
    private static readonly ActorHostContext Target = new()
    {
        Identity = new ActorHostIdentity(2, (nint)0x111, (nint)0x222, "房屋佣人", "EventNpc"),
        CollectionId = Guid.Parse("814c1761-83c7-4938-868a-4d73bf9b581f"),
        CollectionName = "Default",
        IndividualSet = true,
        CharacterCode = "c1401",
        BodyType = "bibo",
        Worn = new Dictionary<string, ulong> { ["Body"] = 52419, ["Feet"] = 9285, ["Legs"] = 9287 },
        BoundModDirectories = ["Cosmic Explorer Casual Entourage ver.Proteus"],
    };

    private static readonly ActorHostCandidate TopAppendHost = new(
        "EquipmentPart", "Body", "chara/equipment/e6252/model/c0201e6252_top.mdl",
        Append: true, RequiresEqdp: false, Source: "planned e6252 top append host");

    private static readonly ActorHostCandidate CarrierHost = new(
        "Carrier", "Glasses", "chara/equipment/e5521/model/c0201e5521_met.mdl",
        Append: false, RequiresEqdp: true, Source: "invisible carrier");

    private static OverlayEntry Entry(ProteusMetadata metadata, bool enabled = true)
        => new("Cosmic Explorer Casual Entourage ver.Proteus", "Cosmic Explorer", 0, enabled, metadata, "/unused/Proteus");

    private static ResolvedOverlay Overlay(OverlayLayer layer = OverlayLayer.Skin) => new(
        new OverlayDescriptor
        {
            Layer = layer,
            MaterialGamePaths = ["chara/human/c1401/obj/body/b0001/material/v0001/mt_c1401b0001_bibo.mtrl"],
        },
        [new ColorTableRowPreset { Row = 16, SubRowA = new ColorTableSubRowPreset { Blend = RowBlend.Paint, Opacity = -50 } }],
        "Bodysuit",
        "Black - 50%");

    private static ProteusMetadata CosmicMetadata() => new() { BustBridge = true, NavelBridge = true };

    [Fact]
    public void CosmicGeometry_PromotesToGearShell_WithAppendHost()
    {
        var plan = ActorHostPlanner.Plan(Target,
            [new ActorHostResolvedEntry(Entry(CosmicMetadata()), [Overlay()])],
            [TopAppendHost]);

        Assert.True(plan.Go);
        Assert.True(plan.RequiresShell);
        var p = Assert.Single(plan.Overlays);
        Assert.Equal(OverlayLayer.Skin, p.SourceLayer);
        Assert.Equal(OverlayLayer.Gear, p.RenderedLayer);
        Assert.True(p.Promoted);
        Assert.True(p.GeometryWanted);
        Assert.True(p.CanShell);
        Assert.False(p.AboveGear);
        Assert.Equal(OverlayDescriptor.DefaultGearShader, p.Shader);
        Assert.Single(plan.ShellOverlays);
        Assert.Single(plan.UsableHosts);
        Assert.Empty(plan.Blockers);
    }

    [Fact]
    public void PlainSkin_WithoutGeometry_IsNotPromoted_AndHasNoShellWork()
    {
        var plan = ActorHostPlanner.Plan(Target,
            [new ActorHostResolvedEntry(Entry(new ProteusMetadata()), [Overlay()])],
            [TopAppendHost]);

        Assert.False(plan.Go);
        Assert.False(plan.RequiresShell);
        var p = Assert.Single(plan.Overlays);
        Assert.False(p.Promoted);
        Assert.False(p.GeometryWanted);
        Assert.Equal(OverlayLayer.Skin, p.RenderedLayer);
        Assert.Equal(OverlayDescriptor.SkinShader, p.Shader);
        Assert.Empty(plan.ShellOverlays);
        Assert.Empty(plan.Blockers);
    }

    [Fact]
    public void GearOverlay_WithoutHost_BlocksGo_AndIsNotSilentlySkipped()
    {
        var plan = ActorHostPlanner.Plan(Target,
            [new ActorHostResolvedEntry(Entry(new ProteusMetadata()), [Overlay(OverlayLayer.Gear)])],
            []);

        Assert.False(plan.Go);
        Assert.True(plan.RequiresShell);
        var p = Assert.Single(plan.Overlays);
        Assert.False(p.Promoted);
        Assert.Equal(OverlayLayer.Gear, p.RenderedLayer);
        Assert.Contains(plan.Blockers, b => b.Contains("No host candidate"));
        Assert.Empty(plan.Hosts);
    }

    [Fact]
    public void CarrierOnlyHost_IsRejectedForFirstSlice_UnlessPolicyExplicitlyAllowsEqdp()
    {
        var entries = new[] { new ActorHostResolvedEntry(Entry(CosmicMetadata()), [Overlay()]) };

        var strict = ActorHostPlanner.Plan(Target, entries, [CarrierHost]);
        Assert.False(strict.Go);
        Assert.Empty(strict.Hosts);
        Assert.Empty(strict.UsableHosts);
        Assert.Contains(strict.Blockers, b => b.Contains("carrier/EQDP injection is not allowed"));

        var allowed = ActorHostPlanner.Plan(Target, entries, [CarrierHost], allowEqdpCarriers: true);
        Assert.True(allowed.Go);
        Assert.Single(allowed.Hosts);
        Assert.Empty(allowed.Blockers);
    }

    [Fact]
    public void DisabledEntry_IsIgnored_AndLeavesAnExplicitBlocker()
    {
        var plan = ActorHostPlanner.Plan(Target,
            [new ActorHostResolvedEntry(Entry(CosmicMetadata(), enabled: false), [Overlay()])],
            [TopAppendHost]);

        Assert.False(plan.Go);
        Assert.Empty(plan.Overlays);
        Assert.Contains(plan.Blockers, b => b.Contains("No enabled overlay resolved"));
    }

    [Fact]
    public void AboveGear_IsPassedThroughToPromotion_ForStackedSkinOverlays()
    {
        var rows = new List<ColorTableRowPreset>();
        var overlay = new ResolvedOverlay(new OverlayDescriptor
        {
            Layer = OverlayLayer.Skin,
            MaterialGamePaths = ["chara/human/c1401/obj/body/b0001/material/v0001/mt_c1401b0001_bibo.mtrl"],
        }, rows, "Bodysuit", "Black - 50%");
        var entries = new[]
        {
            new ActorHostResolvedEntry(Entry(new ProteusMetadata()), [overlay], new HashSet<int> { 0 }),
        };

        var plan = ActorHostPlanner.Plan(Target, entries, [TopAppendHost]);

        var p = Assert.Single(plan.Overlays);
        Assert.True(p.AboveGear);
        Assert.True(p.Promoted);
        Assert.Equal(OverlayLayer.Gear, p.RenderedLayer);
    }
}
