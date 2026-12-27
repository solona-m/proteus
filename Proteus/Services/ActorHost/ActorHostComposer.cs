using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Dalamud.Plugin.Services;
using Proteus.Interop;

namespace Proteus.Services.ActorHost;

/// <summary>
/// B2 isolated composer for one actor context. Creates a fresh <see cref="SecondSkinService"/> with an actor-only path
/// resolver (never <see cref="PenumbraBridge.ResolvePlayer"/>), actor settings/collection, no carrier/EQDP hosts, and
/// the e6252 equipment-part append host enabled. Writes only under the supplied actor output root. No publish, redraw or
/// temporary collection is done here; the caller inspects <see cref="ActorHostComposeResult"/> first.
/// </summary>
public sealed class ActorHostComposer : IActorHostComposer
{
    private readonly PenumbraBridge penumbra;
    private readonly TextureLoader textureLoader;
    private readonly SidecarDiscoveryService discovery;
    private readonly UVRemapService uvRemap;
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly CompositorService compositor;

    public ActorHostComposer(PenumbraBridge penumbra, TextureLoader textureLoader, SidecarDiscoveryService discovery,
                             UVRemapService uvRemap, Configuration config, IPluginLog log,
                             CompositorService compositor)
    {
        this.penumbra = penumbra;
        this.textureLoader = textureLoader;
        this.discovery = discovery;
        this.uvRemap = uvRemap;
        this.config = config;
        this.log = log;
        this.compositor = compositor;
    }

    public ActorHostComposeResult Compose(ActorHostContext context, ActorHostPlan plan, string outputRoot)
    {
        if (!plan.Go)
            throw new InvalidOperationException("actor plan is not Go: " + string.Join(" | ", plan.Blockers));
        if (string.IsNullOrWhiteSpace(context.CharacterCode))
            throw new InvalidOperationException("actor context has no character code");
        if (!Path.IsPathRooted(outputRoot))
            throw new ArgumentException("actor output root must be absolute", nameof(outputRoot));

        var gearPlan = ActorHostOverlayLayout.OrderGearOverlays(plan, config);
        var gearOverlays = PromoteGearOverlays(gearPlan);
        var hasSkin = plan.SkinOverlays.Count > 0;
        if (gearOverlays.Count == 0 && !hasSkin)
            throw new InvalidOperationException("actor plan has no Skin or Gear overlays to compose");

        // Actor-only resolver over the captured resource map. Missing paths return null so the texture loader falls back
        // to the game's own data; an actor build never falls back to the local player's collection.
        var resolvedByGame = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (actual, gamePaths) in context.Resources)
            foreach (var gamePath in gamePaths)
                if (!string.IsNullOrWhiteSpace(gamePath)) resolvedByGame.TryAdd(gamePath.Replace('\\', '/'), actual);
        string? ResolveActor(string gamePath)
            => resolvedByGame.TryGetValue(gamePath.Replace('\\', '/'), out var actual) ? actual : null;

        var settingsMemo = new Dictionary<string, ShellBodyAtr.ModSettings?>(StringComparer.OrdinalIgnoreCase);
        ShellBodyAtr.ModSettings? ReadActorSettings(string modDir)
        {
            if (settingsMemo.TryGetValue(modDir, out var known)) return known;
            var s = penumbra.GetModSettings(context.CollectionId, modDir);
            ShellBodyAtr.ModSettings? value = s is { } v ? new ShellBodyAtr.ModSettings(v.Enabled, v.Options) : null;
            settingsMemo[modDir] = value;
            return value;
        }

        Directory.CreateDirectory(outputRoot);
        var redirects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var manipulations = new List<object>();
        var manipulationString = string.Empty;

        // Skin layers first, exactly like the local route's CompositeSkin before BuildShells. On an overlay-only look
        // there is no shell work at all; on a mixed look both sets of redirects land in the same actor temp collection.
        if (hasSkin)
        {
            var skin = compositor.ComposeActorSkin(plan, context.ActiveMaterialGamePaths, context.WearerIsMan,
                ResolveActor, context.CollectionId, outputRoot);
            foreach (var (gamePath, file) in skin.Redirects) redirects[gamePath] = file;
            if (skin.WriteFailures > 0) warnings.Add($"SkinWriteFailures={skin.WriteFailures}");
            if (skin.MaterialsComposited > 0)
                log.Information("[Proteus] actor skin composed for #{0}: {1} material(s), {2} redirect(s)",
                    context.Identity.ObjectIndex, skin.MaterialsComposited, skin.Redirects.Count);
        }

        if (gearOverlays.Count > 0)
        {
            // Fresh instance per compose: no _upstreamBodies/_shellMemo/output history shared with the local compositor.
            var actorSkin = new SecondSkinService(penumbra, textureLoader, discovery, uvRemap, config, log,
                resolveUpstream: ResolveActor, settledUpstream: null, modsRoot: () => penumbra.GetModDirectory(),
                resolveActorPath: ResolveActor, allowEquipmentPartHosts: true, maskCollectionId: context.CollectionId);

            // Keep the `sho` skin part in the shell. Earlier tests without the actor's original meta manipulations made the
            // shoe model disappear (lost IMC/EQP) and the shell's foot skin looked like bare feet; with meta carried into the
            // freeze temp mod the shoe model/material draws again, so the shell can cover the foot/ankle skin normally.
            // hiddenParts stays null here (no EQP hiding in this first slice).
            var built = actorSkin.Build(
                context.CharacterCode!,
                gearOverlays,
                outputRoot,
                context.BodyType ?? "bibo",
                discovery.EffectsLibraryPath(),
                out var writeFailures,
                equippedPartModels: context.Models.EquippedParts,
                equippedAccessories: context.Models.EquippedAccessories,
                gen2Allowed: modDir => config.OverlaysVanillaFor(modDir),
                invisibleGlassesSet: null,
                metModels: context.Models.MetModels,
                enabledBodyShapes: context.BodyShapes,
                maskShellMods: null,
                bareBodyModels: context.Models.BareBodyModels,
                drawnRaceCode: context.DrawnRaceCode,
                activeMaterials: context.ActiveMaterialGamePaths,
                emperorRingVariant: null,
                invisibleGlassesVariant: null,
                humanPartModels: context.Models.HumanParts,
                contentLayers: null,
                allEntries: null,
                pristineHumanModels: null,
                shellTexSize: null,
                equippedSlotVariants: context.SlotVariants,
                hiddenParts: null,
                wearerIsMan: context.WearerIsMan,
                menMapsReady: false,
                menAllowed: null,
                toeCaps: null,
                settingsOf: ReadActorSettings,
                accessoryHeld: null,
                allowCarriers: false);
            if (built == null)
                throw new InvalidOperationException("SecondSkinService.Build returned null for the actor context");

            foreach (var (gamePath, rel) in built.Redirects)
                redirects[gamePath] = Path.IsPathRooted(rel) ? rel : Path.GetFullPath(Path.Combine(outputRoot, rel));
            if (writeFailures.Count > 0) warnings.Add($"ShellWriteFailures={writeFailures.Count}");
            manipulations = built.Manipulations.ToList();
            manipulationString = string.Empty;
        }

        var files = Directory.Exists(outputRoot)
            ? Directory.GetFiles(outputRoot, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        if (manipulations.Count > 0)
            warnings.Add($"Manipulations={manipulations.Count}; no encoder in this slice");
        return new ActorHostComposeResult(outputRoot, redirects, manipulations, manipulationString, files, warnings);
    }

    /// <summary>
    /// Turn planner outputs into the Gear-layer overlays the shell builder expects: deep-copy each descriptor (so the
    /// metadata object is never mutated), set Layer=Gear and the planned promoted shader. Pure/testable.
    /// </summary>
    public static List<(OverlayEntry Entry, ResolvedOverlay Overlay)> PromoteOverlays(ActorHostPlan plan)
        => PromoteGearOverlays(plan.ShellOverlays);

    /// <summary>Promote an already shell-ordered list of planned Gear overlays into deep-copied Gear descriptors.</summary>
    public static List<(OverlayEntry Entry, ResolvedOverlay Overlay)> PromoteGearOverlays(
        IReadOnlyList<ActorHostPlannedOverlay> gearPlan)
    {
        var result = new List<(OverlayEntry Entry, ResolvedOverlay Overlay)>();
        foreach (var p in gearPlan)
        {
            var descriptor = JsonSerializer.Deserialize<OverlayDescriptor>(JsonSerializer.Serialize(p.Overlay.Descriptor))!;
            descriptor.Layer = OverlayLayer.Gear;
            descriptor.Shader = p.Shader;
            result.Add((p.Entry, p.Overlay with { Descriptor = descriptor }));
        }
        return result;
    }
}
