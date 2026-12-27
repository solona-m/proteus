using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services.ActorHost;

/// <summary>
/// The original local route's two overlay destinations, expressed for an actor plan. Gear layers take the same
/// bottom→top order as <c>CompositorService.ShellPhase</c>; Skin layers are grouped per material in the order the
/// original <c>PlanOverlays</c>/<c>RouteOverlays</c> produce them, then sorted by the shared <c>CompositeRun.SortStacks</c>
/// when the actor skin pass runs. No actor-specific stacking rules are introduced here.
/// </summary>
internal static class ActorHostOverlayLayout
{
    /// <summary>Gear layers in the original shell order: Penumbra priority, then the wearer's mod-wide tab stack, the
    /// group order, and the per-group stack. Stable for ties, so resolution order remains the fallback.</summary>
    internal static List<ActorHostPlannedOverlay> OrderGearOverlays(ActorHostPlan plan, Configuration config)
        => plan.ShellOverlays
            .OrderBy(p => p.Entry.Priority)
            .ThenByDescending(p => config.ModStackIndexOf(p.Entry.ModDirectory, p.Overlay.OptionGroup ?? "", p.Overlay.Option ?? ""))
            .ThenByDescending(p => p.Overlay.GroupOrder)
            .ThenByDescending(p => config.StackIndexOf(p.Entry.ModDirectory, p.Overlay.OptionGroup ?? "", p.Overlay.Option ?? ""))
            .ToList();

    /// <summary>Group Skin layers by the active material they paint, exactly as the local route flattens overlays into
    /// <c>byMaterial</c> after dropping materials the actor does not currently draw. Each list follows plan order:
    /// entries by priority, overlays in resolution order.</summary>
    internal static Dictionary<string, List<(OverlayEntry Entry, ResolvedOverlay Overlay)>> GroupSkinByMaterial(
        ActorHostPlan plan, IReadOnlySet<string> activeMaterials)
    {
        var result = new Dictionary<string, List<(OverlayEntry Entry, ResolvedOverlay Overlay)>>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var planned in plan.SkinOverlays)
        {
            foreach (var material in planned.Overlay.Descriptor.MaterialGamePaths)
            {
                if (string.IsNullOrWhiteSpace(material) || !activeMaterials.Contains(material)) continue;
                if (!result.TryGetValue(material, out var list))
                    result[material] = list = new();
                list.Add((planned.Entry, planned.Overlay));
            }
        }
        return result;
    }
}
