using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services.ActorHost;

/// <summary>
/// Pure first stage of M3: classify the actor's resolved overlays with the same ShellSurface/RenderModeInference rules the
/// local route uses, and report whether the look needs a second-skin shell and whether a non-EQDP host is available.
/// This deliberately performs no I/O and no composition; readers/resolvers feed it. <see cref="ActorHostPlan.Go"/> is a
/// preflight gate, not proof that a shell builds or that a texture reaches the actor.
/// </summary>
public static class ActorHostPlanner
{
    /// <param name="resolved">Overlays resolved from the actor's ORIGINAL collection (not our temporary one).</param>
    /// <param name="hosts">Hosts selected for this actor by a caller/policy. Empty means no host has been verified yet.</param>
    /// <param name="allowEqdpCarriers">First slice is false: carrier/EQDP injection is not part of the append-host path.</param>
    public static ActorHostPlan Plan(
        ActorHostContext context,
        IReadOnlyList<ActorHostResolvedEntry> resolved,
        IReadOnlyList<ActorHostCandidate> hosts,
        bool allowEqdpCarriers = false)
    {
        var planned = new List<ActorHostPlannedOverlay>();
        var blockers = new List<string>();

        foreach (var entry in resolved)
        {
            if (!entry.Entry.Enabled) continue;

            var geometryWanted = RenderModeInference.WantsGeometry(entry.Entry.Metadata);
            for (var i = 0; i < entry.Overlays.Count; i++)
            {
                var overlay = entry.Overlays[i];
                var descriptor = overlay.Descriptor;
                var aboveGear = entry.AboveGearIndices?.Contains(i) == true;
                var canShell = CompositorService.CanRenderAsShell(descriptor);
                var promoted = RenderModeInference.ShouldPromoteToGear(
                    descriptor.Layer,
                    descriptor.ManualShaderLock,
                    overlay.ColorTableRows,
                    aboveGear,
                    canShell,
                    needsUnmirroredShell: false,
                    toeCapWanted: false,
                    geometryWanted: geometryWanted);
                // Same fallback as the local RouteOverlays: a Gear layer naming a surface no shell can be cut from is
                // demoted to skin paint instead of being silently dropped or blocking the whole look.
                var demoted = descriptor.Layer == OverlayLayer.Gear && !canShell;
                var rendered = promoted ? OverlayLayer.Gear : demoted ? OverlayLayer.Skin : descriptor.Layer;
                var shader = promoted
                    ? RenderModeInference.PromotedShader(descriptor, overlay.ColorTableRows)
                    : demoted ? OverlayDescriptor.SkinShader : descriptor.ShaderPackage;

                planned.Add(new ActorHostPlannedOverlay(
                    entry.Entry, overlay, descriptor.Layer, rendered, promoted, geometryWanted, canShell, shader, aboveGear));
            }
        }

        if (planned.Count == 0)
            blockers.Add("No enabled overlay resolved from the actor's original collection");

        var usableHosts = allowEqdpCarriers
            ? hosts.ToList()
            : hosts.Where(h => h.Append && !h.RequiresEqdp).ToList();
        var needsShell = planned.Any(o => o.RenderedLayer == OverlayLayer.Gear);
        if (needsShell && usableHosts.Count == 0)
        {
            blockers.Add(hosts.Count == 0
                ? "No host candidate selected for the required second-skin shell"
                : "Only non-append/EQDP carrier host candidate(s) exist; carrier/EQDP injection is not allowed in this slice");
        }

        return new ActorHostPlan
        {
            Context = context,
            Overlays = planned,
            Hosts = usableHosts,
            Blockers = blockers.Distinct(StringComparer.Ordinal).ToList(),
        };
    }
}
