using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;
using Proteus.Interop;

namespace Proteus.Services.ActorHost;

/// <summary>
/// B1 read-only preflight for one non-local actor. Reads the actor's own collection, gear, resources, body shapes and
/// slot variants, resolves only the mods its worn gear binds, and runs <see cref="ActorHostPlanner"/> against both
/// existing host candidates and the planned e6252 equipment-part append host. It creates no temporary collection, adds
/// no mod, writes no files and does not redraw. Glamourer.GetState may create its internal actor state entry.
/// </summary>
public sealed class ActorHostPreflight
{
    private static readonly Regex E6252TopRe = new(
        @"^chara/equipment/e6252/model/c(\d{4})e6252_top\.mdl$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly IObjectTable objects;
    private readonly PenumbraBridge penumbra;
    private readonly GlamourerBridge glamourer;
    private readonly GearBindingService gearBindings;
    private readonly SidecarDiscoveryService discovery;
    private readonly Configuration config;

    public ActorHostPreflight(IObjectTable objects, PenumbraBridge penumbra, GlamourerBridge glamourer,
                              GearBindingService gearBindings, SidecarDiscoveryService discovery,
                              Configuration config)
    {
        this.objects = objects;
        this.penumbra = penumbra;
        this.glamourer = glamourer;
        this.gearBindings = gearBindings;
        this.discovery = discovery;
        this.config = config;
    }

    /// <summary>
    /// The worn body's UV space from its active materials. A bibo body can still have a vanilla (gen2) material beside
    /// it (gear and shared body-mod files both ship vanilla skin), and the resource map has no stable order; choosing
    /// the first material would flip between bibo and gen2. Prefer bibo, then gen3, over gen2, matching the shell's
    /// "asymmetric space wins over gen2" rule.
    /// </summary>
    public static string? InferWornBodyType(IEnumerable<string>? activeMaterials)
    {
        var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (activeMaterials != null)
        {
            foreach (var material in activeMaterials)
            {
                if (UVRemapService.InferBodyType(material) is { } type) types.Add(type);
            }
        }
        if (types.Contains("bibo")) return "bibo";
        if (types.Contains("gen3")) return "gen3";
        if (types.Contains("gen2")) return "gen2";
        return null;
    }

    /// <summary>Capture the immutable actor context from read-only live data; returns null with an error when a
    /// required input is missing. Framework thread only.</summary>
    public ActorHostContext? Capture(int actorIndex, out string? error)
    {
        error = null;
        try
        {
            if (actorIndex < 0 || actorIndex >= objects.Length)
            {
                error = $"object index {actorIndex} is out of range";
                return null;
            }
            if (objects[actorIndex] is not ICharacter character || !character.IsValid())
            {
                error = $"#{actorIndex} is not a valid ICharacter";
                return null;
            }

            var name = "?";
            var kind = "?";
            try { name = character.Name.TextValue; } catch { }
            try { kind = character.ObjectKind.ToString(); } catch { }
            var address = character.Address;
            var drawObject = DrawObjectOf(character);

            var coll = penumbra.GetCollectionForObject(actorIndex);
            if (coll is not { ObjectValid: true, Id: var originalId } || originalId == Guid.Empty)
            {
                error = $"#{actorIndex} ({name}) has no Penumbra-valid collection";
                return null;
            }

            var drawColl = drawObject != 0
                ? penumbra.GetDrawObjectCollection(drawObject, address)
                : null;
            var drawVerified = drawColl is { } verifiedDraw && verifiedDraw.Id != Guid.Empty;
            var state = glamourer.GetObjectState(actorIndex);
            if (state == null)
            {
                error = $"#{actorIndex} ({name}) has no Glamourer state";
                return null;
            }

            var worn = GearBindingPlanner.ReadWorn(state, Array.Empty<string>(), Array.Empty<ulong>(), null);
            var bound = ActorScopeProbe.MatchingModDirectories(worn, gearBindings.Bindings);
            var resources = penumbra.GetObjectResourceMap(actorIndex);
            if (resources == null)
            {
                error = $"#{actorIndex} ({name}) has no readable resource map";
                return null;
            }

            var gamePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var paths in resources.Values)
                foreach (var p in paths)
                    if (!string.IsNullOrWhiteSpace(p)) gamePaths.Add(p);
            var activeMaterials = gamePaths
                .Where(p => p.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var equippedParts = DrawnModelPaths.EquippedPartModelsFromModels(gamePaths);
            var equippedAccessories = DrawnModelPaths.EquippedAccessoryModelsFromModels(gamePaths);
            var metModels = DrawnModelPaths.EquippedMetModelsFromModels(gamePaths, facewearSets: null);
            var bareBody = DrawnModelPaths.BareBodyModelsFromModels(gamePaths);
            var humanParts = DrawnModelPaths.HumanPartModelsFromModels(gamePaths);
            var drawnRace = DrawnModelPaths.DrawnRaceCodeFromModels(gamePaths);

            string? charCode = null;
            var wearerIsMan = false;
            try
            {
                var cust = state["Customize"];
                var race = cust?["Race"]?["Value"]?.ToObject<byte>();
                var tribe = cust?["Clan"]?["Value"]?.ToObject<byte>();
                var sex = cust?["Gender"]?["Value"]?.ToObject<byte>();
                if (race is { } r && tribe is { } t && sex is { } s)
                {
                    charCode = CompositorService.BodyCodeFromCustomize(r, t, s);
                    wearerIsMan = s == 0;
                }
            }
            catch { /* missing customize is left to the drawn-code fallback below */ }
            if (charCode == null && drawnRace is { Length: 4 })
                charCode = "c" + drawnRace;

            var bodyType = InferWornBodyType(activeMaterials);

            Dictionary<string, HashSet<string>> shapes;
            try { shapes = BodyShapeReader.ReadEnabledShapes(address); }
            catch { shapes = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase); }
            List<EquippedSlotVariants.Slot> variants;
            try { variants = EquippedSlotVariants.Read(address); }
            catch { variants = []; }

            return new ActorHostContext
            {
                Identity = new ActorHostIdentity(actorIndex, address, drawObject, name, kind),
                CollectionId = originalId,
                CollectionName = coll.Value.Name,
                IndividualSet = coll.Value.IndividualSet,
                DrawCollectionId = drawVerified ? drawColl!.Value.Id : Guid.Empty,
                DrawCollectionName = drawVerified ? drawColl!.Value.Name : "unknown",
                DrawCollectionVerified = drawVerified,
                CharacterCode = charCode,
                DrawnRaceCode = drawnRace,
                BodyType = bodyType,
                WearerIsMan = wearerIsMan,
                ActiveMaterialGamePaths = activeMaterials,
                Models = new ActorHostModelSet
                {
                    EquippedParts = equippedParts,
                    EquippedAccessories = equippedAccessories,
                    MetModels = metModels,
                    BareBodyModels = bareBody,
                    HumanParts = humanParts,
                },
                BodyShapes = shapes,
                SlotVariants = variants,
                Worn = worn,
                BoundModDirectories = bound,
                Resources = resources,
            };
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }

    /// <summary>Existing host candidates that today's HostChooser could consider: worn accessories and _met models.
    /// It never proposes a carrier/EQDP host, and never proposes equipment parts (they are not accepted yet).</summary>
    public static List<ActorHostCandidate> ExistingHostCandidates(ActorHostContext ctx)
    {
        var result = new List<ActorHostCandidate>();
        foreach (var (slot, model) in ctx.Models.EquippedAccessories.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            result.Add(new ActorHostCandidate("Accessory", slot, model, Append: true, RequiresEqdp: false, Source: "existing worn accessory"));
        foreach (var model in ctx.Models.MetModels)
            result.Add(new ActorHostCandidate("Met", "met", model, Append: true, RequiresEqdp: false, Source: "existing worn _met model"));
        return result;
    }

    /// <summary>Planned first-slice host candidate: the actor's actual worn e6252 top model. This host kind is NOT
    /// accepted by today's HostChooser; B2 must add it before this candidate is real.</summary>
    public static List<ActorHostCandidate> PlannedHostCandidates(ActorHostContext ctx)
    {
        var result = new List<ActorHostCandidate>();
        if (ctx.Models.EquippedParts.TryGetValue("top", out var top) && E6252TopRe.IsMatch(top))
            result.Add(new ActorHostCandidate("EquipmentPart", "top", top, Append: true, RequiresEqdp: false,
                Source: "planned e6252 equipment-part append host; HostChooser does not accept equipment parts yet"));
        return result;
    }

    /// <summary>
    /// The B1 evidence gate shared by the plan diagnostic, dry-run and publish: the actor must actually wear the e6252
    /// top whose real resolved file exists, have its top slot variant and e6252 material(s), be the Bibo body, and have
    /// a verified, unchanged original draw collection. Pure over the captured context; no live calls.
    /// </summary>
    public static List<string> EvidenceProblems(ActorHostContext ctx)
    {
        var errors = new List<string>();
        if (!ctx.Models.EquippedParts.TryGetValue("top", out var topPath) || !E6252TopRe.IsMatch(topPath))
        {
            errors.Add("actor is not wearing an e6252 top model");
            return errors;
        }
        var topActual = ctx.Resources.FirstOrDefault(kv => kv.Value.Contains(topPath, StringComparer.OrdinalIgnoreCase)).Key;
        if (string.IsNullOrEmpty(topActual) || !File.Exists(topActual))
            errors.Add("e6252 top model resolved file is missing");
        if (!ctx.SlotVariants.Any(v => v.Suffix.Equals("top", StringComparison.OrdinalIgnoreCase) && v.SetId == 6252))
            errors.Add("top slot variant is not set 6252");
        if (!ctx.ActiveMaterialGamePaths.Any(p => p.Contains("/e6252/material/", StringComparison.OrdinalIgnoreCase)))
            errors.Add("no active e6252 material path");
        if (!string.Equals(ctx.BodyType, "bibo", StringComparison.OrdinalIgnoreCase))
            errors.Add($"body type is '{ctx.BodyType ?? "?"}', first slice requires bibo");
        if (!ctx.DrawCollectionVerified)
            errors.Add("draw collection could not be verified");
        else if (ctx.DrawCollectionId != ctx.CollectionId)
            errors.Add("actor already draws with a different/temporary collection");
        return errors;
    }

    /// <summary>Stack rank of one overlay in the original local route's bottom→top order: mod-wide stack index, group
    /// order, then the per-group stack index (configuration defaults when the wearer has not restacked it).</summary>
    private (int ModStack, int GroupOrder, int Stack) Rank(OverlayEntry entry, ResolvedOverlay overlay) => (
        config.ModStackIndexOf(entry.ModDirectory, overlay.OptionGroup ?? "", overlay.Option ?? ""),
        overlay.GroupOrder,
        config.StackIndexOf(entry.ModDirectory, overlay.OptionGroup ?? "", overlay.Option ?? ""));

    /// <summary>
    /// Resolve the actor's bound mods from its own collection in the same order and with the same per-mod AboveGear rule
    /// as the original local route: entries by Penumbra priority, then each overlay in its resolved order; a Skin layer
    /// stacked above the deepest Gear overlay of the same mod is marked for promotion. Read-only; one definition shared
    /// by the diagnostic plan and the real composer.
    /// </summary>
    private List<ActorHostResolvedEntry> ResolveBoundEntries(ActorHostContext ctx, out List<OverlayEntry> entries,
        out List<OverlayEntry> boundEntries, out string? error)
    {
        entries = [];
        boundEntries = [];
        var resolved = new List<ActorHostResolvedEntry>();
        error = null;
        try { entries = discovery.DiscoverAll(ctx.CollectionId); }
        catch (Exception ex)
        {
            error = $"DiscoverAll({ctx.CollectionId:D}) failed: {ex.GetType().Name}: {ex.Message}";
            return resolved;
        }

        var boundSet = ctx.BoundModDirectories.ToHashSet(StringComparer.OrdinalIgnoreCase);
        boundEntries = entries.Where(e => boundSet.Contains(e.ModDirectory))
            .OrderBy(e => e.Priority)
            .ToList();
        foreach (var entry in boundEntries)
        {
            try
            {
                var overlays = discovery.ResolveActiveOverlays(entry, ctx.CollectionId);
                if (!entry.Enabled || overlays.Count == 0) continue;

                var ranks = overlays.Select(o => Rank(entry, o)).ToList();
                (int, int, int)? lowestGear = null;
                for (var i = 0; i < overlays.Count; i++)
                {
                    if (overlays[i].Descriptor.Layer != OverlayLayer.Gear) continue;
                    if (lowestGear == null || ranks[i].CompareTo(lowestGear.Value) > 0) lowestGear = ranks[i];
                }
                HashSet<int>? aboveGear = null;
                if (lowestGear is { } lowest)
                {
                    aboveGear = new HashSet<int>();
                    for (var i = 0; i < overlays.Count; i++)
                        if (ranks[i].CompareTo(lowest) < 0) aboveGear.Add(i);
                }
                resolved.Add(new ActorHostResolvedEntry(entry, overlays, aboveGear));
            }
            catch (Exception ex)
            {
                error = $"ResolveActiveOverlays failed for {entry.ModDirectory}: {ex.GetType().Name}: {ex.Message}";
                return resolved;
            }
        }
        return resolved;
    }

    /// <summary>
    /// Resolve only the actor's bound mods from its original collection and run the planner with existing + planned
    /// hosts. Read-only; shared by the diagnostic plan and the B2 dry-run composer.
    /// </summary>
    public ActorHostPlan? BuildPlannedPlan(ActorHostContext ctx, out List<OverlayEntry> entries,
        out List<ActorHostResolvedEntry> resolved, out string? error)
    {
        resolved = ResolveBoundEntries(ctx, out entries, out _, out error);
        if (error != null) return null;
        var hosts = ExistingHostCandidates(ctx).Concat(PlannedHostCandidates(ctx)).ToList();
        return ActorHostPlanner.Plan(ctx, resolved, hosts);
    }

    /// <summary>Read-only actor plan. Returns display/log lines; performs no state change.</summary>
    public List<string> Run(int actorIndex)
    {
        var lines = new List<string>();
        var ctx = Capture(actorIndex, out var error);
        if (ctx == null)
            return [$"actorplan: #{actorIndex} refused: {error}"];

        lines.Add($"actorplan: #{actorIndex} | name={ctx.Identity.Name} | kind={ctx.Identity.Kind} | "
                + $"collection={ctx.CollectionName}({ctx.CollectionId:D}) | drawCollection={ctx.DrawCollectionName}({ctx.DrawCollectionId:D}) | "
                + $"charCode={ctx.CharacterCode ?? "?"} drawnRace={ctx.DrawnRaceCode ?? "?"} bodyType={ctx.BodyType ?? "?"} man={ctx.WearerIsMan}");
        lines.Add($"actorplan: worn={string.Join(",", ctx.Worn.Where(kv => kv.Value != 0).Select(kv => $"{kv.Key}:{kv.Value}"))} | "
                + $"bound=[{string.Join(";", ctx.BoundModDirectories)}] | resources={ctx.Resources.Count} gamePaths={ctx.Resources.Values.Sum(v => v.Count)} activeMaterials={ctx.ActiveMaterialGamePaths.Count}");
        lines.Add($"actorplan: equippedParts=[{string.Join(", ", ctx.Models.EquippedParts.Select(kv => $"{kv.Key}={kv.Value}"))}]");
        lines.Add($"actorplan: accessories=[{string.Join(", ", ctx.Models.EquippedAccessories.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value}"))}] "
                + $"met=[{string.Join(", ", ctx.Models.MetModels)}] bareBody=[{string.Join(", ", ctx.Models.BareBodyModels.Select(kv => $"{kv.Key}={kv.Value}"))}]");
        lines.Add($"actorplan: humanParts={ctx.Models.HumanParts.Count} bodyShapes={ctx.BodyShapes.Count} slotVariants=[{string.Join(", ", ctx.SlotVariants.Select(v => $"{v.Suffix}:{v.SetId}/v{v.Variant}"))}] hiddenParts=not-read");

        if (!ctx.Models.EquippedParts.TryGetValue("top", out var topPath) || !E6252TopRe.IsMatch(topPath))
        {
            lines.Add("actorplan: B1 blocker — the actor is not wearing an e6252 top model; planned append host unavailable");
            return lines;
        }

        var topActual = ctx.Resources.FirstOrDefault(kv => kv.Value.Contains(topPath, StringComparer.OrdinalIgnoreCase)).Key;
        var topVariant = ctx.SlotVariants.Where(v => v.Suffix.Equals("top", StringComparison.OrdinalIgnoreCase)).ToList();
        var e6252Materials = ctx.ActiveMaterialGamePaths
            .Where(p => p.Contains("/e6252/material/", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        lines.Add($"actorplan: e6252-top={topPath} actual={topActual ?? "<none>"} exists={(topActual != null && File.Exists(topActual))} "
                + $"topVariants=[{string.Join(", ", topVariant.Select(v => $"{v.SetId}/v{v.Variant}"))}] e6252Materials={e6252Materials.Count}");
        foreach (var m in e6252Materials) lines.Add($"actorplan: e6252-material={m}");

        var resolved = ResolveBoundEntries(ctx, out _, out var boundEntries, out var resolveError);
        if (resolveError != null)
        {
            lines.Add($"actorplan: {resolveError}");
            return lines;
        }
        foreach (var entry in boundEntries)
        {
            var active = resolved.FirstOrDefault(r => ReferenceEquals(r.Entry, entry));
            lines.Add($"actorplan: bound-mod={entry.ModDirectory} enabled={entry.Enabled} overlays={active?.Overlays.Count ?? 0} "
                    + $"options=[{string.Join("; ", (active?.Overlays ?? []).Select(o => $"{o.OptionGroup}/{o.Option}"))}]");
        }

        var existingHosts = ExistingHostCandidates(ctx);
        var plannedHosts = PlannedHostCandidates(ctx);
        var existingPlan = ActorHostPlanner.Plan(ctx, resolved, existingHosts);
        var plannedPlan = ActorHostPlanner.Plan(ctx, resolved, existingHosts.Concat(plannedHosts).ToList());

        foreach (var p in plannedPlan.Overlays)
            lines.Add($"actorplan: overlay {p.Entry.ModDirectory}/{p.Overlay.OptionGroup}/{p.Overlay.Option}: "
                    + $"{p.SourceLayer}->{p.RenderedLayer} promoted={p.Promoted} geometry={p.GeometryWanted} canShell={p.CanShell} shader={p.Shader} aboveGear={p.AboveGear}");

        lines.Add($"actorplan: existing-host-candidates=[{string.Join(", ", existingHosts.Select(h => $"{h.Kind}:{h.Slot}={h.ModelPath}"))}] "
                + $"planned-e6252-hosts=[{string.Join(", ", plannedHosts.Select(h => $"{h.Kind}:{h.Slot}={h.ModelPath}"))}]");
        lines.Add($"actorplan: existing-HostChooser-path Go={existingPlan.Go} blockers=[{string.Join(" | ", existingPlan.Blockers)}]");
        lines.Add($"actorplan: planned-e6252-append-path Go={plannedPlan.Go} blockers=[{string.Join(" | ", plannedPlan.Blockers)}]");

        var evidence = EvidenceProblems(ctx);
        var go = plannedPlan.Go && evidence.Count == 0;
        if (evidence.Count > 0)
            lines.Add($"actorplan: evidence blockers=[{string.Join(" | ", evidence)}]");
        lines.Add($"actorplan: B1 GO={go} (planned path requires B2's HostChooser equipment-part addition; free of Manipulations is checked only in B2 dry-run; HostChooser currently does not accept e6252)");
        lines.Add("actorplan: read-only — no temporary collection, no temp mod, no redraw, no files written");
        return lines;
    }

    private static nint DrawObjectOf(ICharacter character)
    {
        try
        {
            unsafe
            {
                var go = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)character.Address;
                return (nint)go->DrawObject;
            }
        }
        catch { return 0; }
    }
}
