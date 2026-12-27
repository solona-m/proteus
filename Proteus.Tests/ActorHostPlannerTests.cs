using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus;
using Proteus.Gui;
using Proteus.Interop;
using Proteus.Localization;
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

    private static OverlayEntry Entry(ProteusMetadata metadata, bool enabled = true,
        string modDirectory = "Cosmic Explorer Casual Entourage ver.Proteus", int priority = 0)
        => new(modDirectory, "Cosmic Explorer", priority, enabled, metadata, "/unused/Proteus");

    private static ResolvedOverlay Overlay(OverlayLayer layer = OverlayLayer.Skin,
        string material = "chara/human/c1401/obj/body/b0001/material/v0001/mt_c1401b0001_bibo.mtrl") => new(
        new OverlayDescriptor
        {
            Layer = layer,
            MaterialGamePaths = [material],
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
    public void PlainSkin_WithoutGeometry_IsNotPromoted_NeedsNoShellHost_AndRemainsComposable()
    {
        var plan = ActorHostPlanner.Plan(Target,
            [new ActorHostResolvedEntry(Entry(new ProteusMetadata()), [Overlay()])],
            [TopAppendHost]);

        Assert.True(plan.Go);
        Assert.False(plan.RequiresShell);
        var p = Assert.Single(plan.Overlays);
        Assert.False(p.Promoted);
        Assert.False(p.GeometryWanted);
        Assert.Equal(OverlayLayer.Skin, p.RenderedLayer);
        Assert.Equal(OverlayDescriptor.SkinShader, p.Shader);
        Assert.Empty(plan.ShellOverlays);
        Assert.Single(plan.SkinOverlays);
        Assert.Empty(plan.Blockers);
    }

    [Fact]
    public void FishnetSkin_AndCosmicGear_StayOnTheirOwnOriginalRoutes_InOnePlan()
    {
        var cosmic = new ActorHostResolvedEntry(Entry(CosmicMetadata()), [Overlay()]);
        var fishnet = new ActorHostResolvedEntry(
            Entry(new ProteusMetadata(), modDirectory: "Solona's Stockings - for Proteus"),
            [Overlay()]);

        var plan = ActorHostPlanner.Plan(Target, [cosmic, fishnet], [TopAppendHost]);

        Assert.True(plan.Go);
        Assert.True(plan.RequiresShell);
        Assert.Empty(plan.Blockers);
        var shell = Assert.Single(plan.ShellOverlays);
        Assert.Equal("Cosmic Explorer Casual Entourage ver.Proteus", shell.Entry.ModDirectory);
        Assert.Equal(OverlayLayer.Gear, shell.RenderedLayer);
        var skin = Assert.Single(plan.SkinOverlays);
        Assert.Equal("Solona's Stockings - for Proteus", skin.Entry.ModDirectory);
        Assert.Equal(OverlayLayer.Skin, skin.RenderedLayer);
        Assert.False(skin.Promoted);
        Assert.Equal(2, plan.Overlays.Count);
    }

    [Fact]
    public void GearLayer_OnNonShellableSurface_IsDemotedToSkin_LikeTheLocalRoute()
    {
        const string weaponMaterial = "chara/weapon/w2501/obj/body/b0053/material/v0001/mt_w2501b0053_a.mtrl";
        var plan = ActorHostPlanner.Plan(Target,
            [new ActorHostResolvedEntry(Entry(new ProteusMetadata()), [Overlay(OverlayLayer.Gear, weaponMaterial)])],
            [TopAppendHost]);

        Assert.True(plan.Go);
        Assert.False(plan.RequiresShell);
        Assert.Empty(plan.ShellOverlays);
        Assert.Empty(plan.Blockers);
        var skin = Assert.Single(plan.SkinOverlays);
        Assert.Equal(OverlayLayer.Gear, skin.SourceLayer);
        Assert.Equal(OverlayLayer.Skin, skin.RenderedLayer);
        Assert.False(skin.Promoted);
        Assert.False(skin.CanShell);
        Assert.Equal(OverlayDescriptor.SkinShader, skin.Shader);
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

    [Fact]
    public void PlannedE6252Candidate_IsOnlyProposedForAnActualE6252Top()
    {
        var withCoat = Target with
        {
            Models = new ActorHostModelSet
            {
                EquippedParts = new Dictionary<string, string> { ["top"] = "chara/equipment/e6252/model/c0201e6252_top.mdl" },
            },
        };
        var withOther = Target with
        {
            Models = new ActorHostModelSet
            {
                EquippedParts = new Dictionary<string, string> { ["top"] = "chara/equipment/e6251/model/c0201e6251_top.mdl" },
            },
        };

        var one = Assert.Single(ActorHostPreflight.PlannedHostCandidates(withCoat));
        Assert.Equal("top", one.Slot);
        Assert.True(one.Append);
        Assert.False(one.RequiresEqdp);
        Assert.Equal("chara/equipment/e6252/model/c0201e6252_top.mdl", one.ModelPath);
        Assert.Empty(ActorHostPreflight.PlannedHostCandidates(withOther));
    }

    [Fact]
    public void ExistingHostCandidates_OnlyUseWornAccessoriesAndMet_NoCarrier()
    {
        var ctx = Target with
        {
            Models = new ActorHostModelSet
            {
                EquippedAccessories = new Dictionary<string, string> { ["wrs"] = "chara/equipment/e0001/model/c0201e0001_wrs.mdl" },
                MetModels = ["chara/equipment/e0002/model/c0201e0002_met.mdl"],
            },
        };

        var hosts = ActorHostPreflight.ExistingHostCandidates(ctx);

        Assert.Equal(2, hosts.Count);
        Assert.Contains(hosts, h => h.Kind == "Accessory" && h.Slot == "wrs");
        Assert.Contains(hosts, h => h.Kind == "Met" && h.Slot == "met");
        Assert.All(hosts, h => Assert.True(h.Append && !h.RequiresEqdp));
    }

    [Fact]
    public void EquipmentPartHostWhitelist_AcceptsOnlyTheE6252Top()
    {
        Assert.True(ShellHostPolicy.IsSupportedEquipmentPartHost("top", "chara/equipment/e6252/model/c0201e6252_top.mdl"));
        Assert.False(ShellHostPolicy.IsSupportedEquipmentPartHost("dwn", "chara/equipment/e6252/model/c0201e6252_dwn.mdl"));
        Assert.False(ShellHostPolicy.IsSupportedEquipmentPartHost("top", "chara/equipment/e6251/model/c0201e6251_top.mdl"));
        Assert.False(ShellHostPolicy.IsSupportedEquipmentPartHost("top", null));
    }

    [Fact]
    public void PromoteOverlays_DeepCopiesDescriptor_AndDoesNotMutateThePlan()
    {
        var plan = ActorHostPlanner.Plan(Target,
            [new ActorHostResolvedEntry(Entry(CosmicMetadata()), [Overlay()])],
            [TopAppendHost]);
        var originalDescriptor = plan.Overlays.Single().Overlay.Descriptor;

        var gear = ActorHostComposer.PromoteOverlays(plan);

        var pair = Assert.Single(gear);
        Assert.Equal(OverlayLayer.Gear, pair.Overlay.Descriptor.Layer);
        Assert.Equal(OverlayDescriptor.DefaultGearShader, pair.Overlay.Descriptor.Shader);
        Assert.NotSame(originalDescriptor, pair.Overlay.Descriptor);
        Assert.Equal(OverlayLayer.Skin, originalDescriptor.Layer);
    }

    [Fact]
    public void PublisherFreezePaths_ExcludesShellRedirectTargets_AndVanillaPaths()
    {
        var map = new Dictionary<string, HashSet<string>>
        {
            [@"C:\mods\a\coat.mdl"] = ["chara/equipment/e6252/model/c0201e6252_top.mdl"],
            [@"C:\mods\b\top_a.mtrl"] = ["chara/equipment/e6252/material/v0001/mt_c0201e6252_top_a.mtrl"],
            [@"C:\mods\c\face.tex"] = ["chara/human/c1401/obj/face/f0001/texture/c1401f0001_fac_base.tex"],
            ["chara/vanilla.tex"] = ["chara/vanilla.tex"],
        };

        var freeze = ActorHostPublisher.BuildFreezePaths(map,
            ["chara/equipment/e6252/model/c0201e6252_top.mdl", "chara/equipment/e6252/material/v0001/mt_c0201e6252_top_f.mtrl"]);

        Assert.Equal(2, freeze.Count);
        Assert.False(freeze.ContainsKey("chara/equipment/e6252/model/c0201e6252_top.mdl"));
        Assert.False(freeze.ContainsKey("chara/vanilla.tex"));
        Assert.Equal(@"C:\mods\b\top_a.mtrl", freeze["chara/equipment/e6252/material/v0001/mt_c0201e6252_top_a.mtrl"]);
        Assert.Equal(@"C:\mods\c\face.tex", freeze["chara/human/c1401/obj/face/f0001/texture/c1401f0001_fac_base.tex"]);
    }

    [Fact]
    public void PublisherVariantAliases_MapVanillaImcFolderToTheResolvedActualFile()
    {
        var actual = Path.Combine(Path.GetTempPath(), "ProteusActorScope-alias-" + Guid.NewGuid().ToString("N") + ".mtrl");
        File.WriteAllBytes(actual, [0]);
        try
        {
            var ctx = Target with
            {
                Models = new ActorHostModelSet
                {
                    EquippedParts = new Dictionary<string, string> { ["sho"] = "chara/equipment/e0038/model/c0201e0038_sho.mdl" },
                },
                SlotVariants = [new EquippedSlotVariants.Slot("sho", 38, 135)],
                Resources = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    [actual] = new(StringComparer.OrdinalIgnoreCase)
                    {
                        "chara/equipment/e0038/material/v0001/mt_c0201e0038_sho_a.mtrl",
                    },
                },
            };

            var aliases = ActorHostPublisher.BuildVariantAliases(ctx, (_, _) => new ImcEntry(32, 0, 0, 0, 0, 0));

            Assert.Equal(actual, Assert.Single(aliases, kv =>
                kv.Key == "chara/equipment/e0038/material/v0032/mt_c0201e0038_sho_a.mtrl").Value);
            Assert.Empty(ActorHostPublisher.BuildVariantAliases(ctx, (_, _) => null));
        }
        finally { File.Delete(actual); }
    }

    [Fact]
    public void PublisherValidation_RejectsLocalUnknownDrawOutsideRootWriteFailure_AndAcceptsCleanRequest()
    {
        var outputRoot = Path.Combine(Path.GetTempPath(), "ProteusActorScope", "out", "publisher-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputRoot);
        try
        {
            var modelFile = Path.Combine(outputRoot, "secondskin.mdl");
            File.WriteAllBytes(modelFile, [0]);
            var topPath = "chara/equipment/e6252/model/c0201e6252_top.mdl";
            var ctx = Target with
            {
                DrawCollectionId = Target.CollectionId,
                DrawCollectionVerified = true,
                Models = new ActorHostModelSet
                {
                    EquippedParts = new Dictionary<string, string> { ["top"] = topPath },
                },
                SlotVariants = [new EquippedSlotVariants.Slot("top", 6252, 1)],
                ActiveMaterialGamePaths = new HashSet<string>(["chara/equipment/e6252/material/v0001/mt_c0201e6252_top_a.mtrl"]),
                Resources = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    [modelFile] = new(StringComparer.OrdinalIgnoreCase) { topPath },
                },
            };
            var plan = ActorHostPlanner.Plan(ctx,
                [new ActorHostResolvedEntry(Entry(CosmicMetadata()), [Overlay()])], [TopAppendHost]);
            var composition = new ActorHostComposeResult(outputRoot,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [topPath] = modelFile },
                [], string.Empty, [modelFile], []);
            var request = new ActorHostPublishRequest { Context = ctx, Plan = plan, Composition = composition };

            Assert.Empty(ActorHostPreflight.EvidenceProblems(ctx));
            Assert.Empty(ActorHostPublisher.ValidationProblems(request, 10, currentValid: true, currentAddress: ctx.Identity.GameObjectAddress));

            var unknownDraw = request with { Context = ctx with { DrawCollectionVerified = false } };
            Assert.Contains(ActorHostPublisher.ValidationProblems(unknownDraw, 10, true, ctx.Identity.GameObjectAddress),
                e => e.Contains("draw collection could not be verified"));

            var local = request with { Context = ctx with { Identity = ctx.Identity with { ObjectIndex = 0 } } };
            Assert.Contains(ActorHostPublisher.ValidationProblems(local, 10, true, ctx.Identity.GameObjectAddress),
                e => e.Contains("refusing local player"));

            var outsideFile = Path.Combine(Path.GetTempPath(), "ProteusActorScope-publisher-outside-" + Guid.NewGuid().ToString("N") + ".mdl");
            File.WriteAllBytes(outsideFile, [0]);
            try
            {
                var outside = request with
                {
                    Composition = composition with
                    {
                        Redirects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [topPath] = outsideFile },
                        Files = [outsideFile],
                    },
                };
                Assert.Contains(ActorHostPublisher.ValidationProblems(outside, 10, true, ctx.Identity.GameObjectAddress),
                    e => e.Contains("outside the actor output root"));
            }
            finally { File.Delete(outsideFile); }

            var writeFailed = request with { Composition = composition with { Warnings = ["ShellWriteFailures=1"] } };
            Assert.Contains(ActorHostPublisher.ValidationProblems(writeFailed, 10, true, ctx.Identity.GameObjectAddress),
                e => e.Contains("ShellWriteFailures"));
            var skinWriteFailed = request with { Composition = composition with { Warnings = ["SkinWriteFailures=1"] } };
            Assert.Contains(ActorHostPublisher.ValidationProblems(skinWriteFailed, 10, true, ctx.Identity.GameObjectAddress),
                e => e.Contains("SkinWriteFailures"));
        }
        finally
        {
            try { Directory.Delete(outputRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    [Trait("Plan", "AC-actor-host-bibo")]
    public void Worn_body_type_prefers_bibo_over_vanilla_when_both_skin_materials_are_active()
    {
        const string bodyA = "chara/human/c1801/obj/body/b0001/material/v0001/mt_c1801b0001_a.mtrl";
        const string bodyBibo = "chara/human/c1801/obj/body/b0001/material/v0001/mt_c1801b0001_bibo.mtrl";
        const string bodyEve = "chara/human/c1801/obj/body/b0001/material/v0001/mt_c1801b0001_eve.mtrl";
        const string topA = "chara/equipment/e6252/material/v0001/mt_c0201e6252_top_a.mtrl";

        // The resource map can list the vanilla skin material before the bibo body's own material.
        Assert.Equal("bibo", ActorHostPreflight.InferWornBodyType([bodyA, topA, bodyBibo]));
        Assert.Equal("gen3", ActorHostPreflight.InferWornBodyType([bodyA, bodyEve]));
        Assert.Equal("gen2", ActorHostPreflight.InferWornBodyType([bodyA, topA]));
        Assert.Null(ActorHostPreflight.InferWornBodyType([topA]));
    }

    [Fact]
    [Trait("Plan", "AC-actor-host-bibo")]
    public void Bibo_with_vanilla_skin_material_beside_it_passes_the_evidence_gate()
    {
        var materials = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "chara/human/c1801/obj/body/b0001/material/v0001/mt_c1801b0001_a.mtrl",
            "chara/human/c1801/obj/body/b0001/material/v0001/mt_c1801b0001_bibo.mtrl",
            "chara/equipment/e6252/material/v0001/mt_c0201e6252_top_a.mtrl",
        };
        const string topPath = "chara/equipment/e6252/model/c0201e6252_top.mdl";
        var dir = Path.Combine(Path.GetTempPath(), "ProteusActorScope", "out", "bodytype-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var topFile = Path.Combine(dir, "top.mdl");
            File.WriteAllBytes(topFile, [0]);
            var ctx = Target with
            {
                BodyType = ActorHostPreflight.InferWornBodyType(materials),
                DrawCollectionId = Target.CollectionId,
                DrawCollectionVerified = true,
                Models = new ActorHostModelSet
                {
                    EquippedParts = new Dictionary<string, string> { ["top"] = topPath },
                },
                SlotVariants = [new EquippedSlotVariants.Slot("top", 6252, 1)],
                ActiveMaterialGamePaths = materials,
                Resources = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    [topFile] = new(StringComparer.OrdinalIgnoreCase) { topPath },
                },
            };

            Assert.Equal("bibo", ctx.BodyType);
            Assert.Empty(ActorHostPreflight.EvidenceProblems(ctx));
            // The rejection is about the body UV, not about the gear/option/binding evidence.
            Assert.Contains(ActorHostPreflight.EvidenceProblems(ctx with { BodyType = "gen2" }),
                e => e.Contains("body type is 'gen2'") && e.Contains("requires bibo"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    [Trait("Plan", "AC-actor-host-footer")]
    public void Actor_host_footer_text_keeps_the_original_composite_style_with_actor_and_outputs()
    {
        var f = new FooterStrings();
        var completed = new DateTime(2026, 12, 27, 1, 42, 3, DateTimeKind.Utc);
        var result = new ActorHostLocalResult(0, "Joel", true, 6, 12, null, completed);

        var seconds = StatusWindow.ActorHostResultText(result, f, completed.AddSeconds(2.5));
        Assert.Equal(string.Format(f.LastActorHostFmt, string.Format(f.SecondsAgoFmt, "2.5"), "#0 Joel", 12), seconds);

        var minutes = StatusWindow.ActorHostResultText(result, f, completed.AddMinutes(2));
        Assert.Equal(string.Format(f.LastActorHostFmt, string.Format(f.MinutesAgoFmt, "2"), "#0 Joel", 12), minutes);
    }
}
