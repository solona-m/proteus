using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Penumbra.Api.Enums;
using Proteus.Interop;

namespace Proteus.Services;

public partial class CompositorService
{
    private sealed partial class CompositeRun
    {
        private sealed class ShellPhase
        {
            private readonly CompositeRun run;
            private string? bodyType;
            private IReadOnlyDictionary<string, string> equippedModels = null!;
            private IReadOnlyDictionary<string, string> equippedAccessories = null!;
            private IReadOnlyList<string>? metModels;
            private IReadOnlyDictionary<string, string> bareBodyModels = null!;
            private int? invisibleGlassesSet;
            private IReadOnlyDictionary<string, HashSet<string>>? bodyShapes;
            private HashSet<string>? hostMtrl;
            private List<EquippedSlotVariants.Slot>? slotVariants;
            private HashSet<string>? hiddenParts;
            private SecondSkinService.Result? shells;

            public ShellPhase(CompositeRun run)
            {
                this.run = run;
            }

            public bool Run()
            {
                // ── Superseded: stop before the shell build ───────────────────────
                // A run superseded during the blend must not build a second skin and republish over its replacement. Here, before
                // shell state stops describing the published manifest, and before SecondSkinService.Build clears state shared with
                // the winner. The UI locators and every latch are set only at the publish below, so the previous values stand.
                if (run.compositor.Superseded(run.epoch))
                {
                    run.compositor.log.Information("[Proteus] recomposite superseded — a newer composite is running; dropping "
                                  + "this one before the shell build ({0:F0}ms in)",
                        PhaseCounter.MsSince(run.tRunStart));
                    return false;
                }

                run.compositor._channelContributions = run.nextChannelContributions;
                run.compositor._skinGlowTargets      = run.compositor.Ledgered(run.nextSkinGlowTargets);

                // ── Second skin: one gear shell per Layer:Gear overlay ────────────
                // Built from the body model the character is currently drawing (resolved live through Penumbra).
                run.manipulations = null;
                // Built into locals and published below the supersede check. _appendHostModelPaths is written through to config,
                // so a stale value would not self-correct.
                run.nextNeedFullRedraw = false;
                // The shell half of nextNeedFullRedraw: its model changed, or a forced run is redrawing to unstick it
                // (see SchedulePostRedrawShellCheck's reloadWithheld).
                run.shellNeedsReload = false;
                run.nextSecondSkinActive = false;
                run.nextShellHostPaths = null;
                run.nextShellRedirects = null;
                run.nextAppendHosts = null;
                // The three UI-facing locators are built into locals and published in one step after the gear phase, never cleared
                // mid-composite: the editor's Glow locator reads them every frame and would fire a warmup recomposite on an empty map.
                run.nextShellMaterials = null;
                run.nextShellLight = null;
                run.nextContentMaterials = null;
                run.nextContentModels = null;
                run.nextAppendHostSources = null;
                run.nextSmoothedBodySources = null;
                run.nextShellDrawnCheck = null;
                run.shellBuilt = false;   // a gear shell was produced this composite (drives glasses reconcile)
                // The shell was built for invisible glasses not yet equipped (ChooseHost's pending branch); the equip's redraw lands on it.
                run.glassesPreHosted = false;
                // Which host the shell was published onto; each reconcile below is driven by where the shell went.
                run.shellOnFacewear = false;
                run.facewearWriteFailed = false;
                    // The accessory slots the shell published a carrier onto (possibly several).
                run.shellCarrierSlots = [];
                run.tGear = PhaseCounter.Begin();
                // maskShellMods and content packs too: a mask promoted to Cloth/Glow on an all-skin mod has no gear overlay, and its
                // skin passes already skipped it. Build no-ops on an empty list.
                if (run.gearOverlays.Count > 0 || run.maskShellMods.Count > 0 || run.contentLayers.Count > 0)
                {
                    // Same stacking rules as the skin composite; SecondSkinService assigns shell letters in this order.
                    run.gearOverlays = run.gearOverlays
                        .OrderBy(p => p.Entry.Priority)
                        .ThenByDescending(p => run.ModStackIndexFor(p.Entry.ModDirectory, p.Overlay.OptionGroup ?? "", p.Overlay.Option ?? ""))
                        .ThenByDescending(p => p.Overlay.GroupOrder)
                        .ThenByDescending(p => run.compositor.config.StackIndexOf(p.Entry.ModDirectory, p.Overlay.OptionGroup ?? "", p.Overlay.Option ?? ""))
                        .ToList();

                    // ── Top mask shell ────────────────────────────────────────────
                    // Each mask-shell mod gets a dedicated shell, appended after the sort so it takes the highest letter (on top).
                    // Coverage, _id and relief come from the mod's active masks (IsMaskShell); its other shells skip the mask merge.
                    foreach (var mod in run.maskShellMods)
                    {
                        // Seed from a sibling gear overlay, else any of the mod's overlays; only SourceBodyType and GroupOrder are read off it.
                        var seed = run.gearOverlays.FirstOrDefault(g => g.Entry.ModDirectory == mod);
                        // Only a gear seed's colorset is worth inheriting; a skin overlay's rows would paint the mask in body tone.
                        bool seededFromGear = seed.Entry != null;
                        if (seed.Entry == null) seed = run.allOverlays.FirstOrDefault(g => g.Entry.ModDirectory == mod);
                        if (seed.Entry == null) continue;   // no overlay to source a body type from

                        // The mask's own render mode: Cloth by default, or its shader/scroll (Glow ⇒ characterscroll.shpk). Same instance
                        // as the promotion loop and fingerprint (maskDescByMod).
                        run.maskDescByMod.TryGetValue(mod, out var md);
                        var maskDesc = new OverlayDescriptor
                        {
                            Layer          = OverlayLayer.Gear,
                            IsMaskShell    = true,
                            SourceBodyType = seed.Overlay.Descriptor.SourceBodyType,
                            // On a man, a woman's art's paths, so its mask is carried into his layout (or held) like the art.
                            MaterialGamePaths = WomensArtOnMen.MaskShellPathsFor(seed.Overlay.Descriptor, run.wearerIsMan),
                            Shader         = md?.Shader,
                            Scroll         = md?.Scroll,
                            ScrollSpeedX   = md?.ScrollSpeedX,
                            ScrollSpeedY   = md?.ScrollSpeedY,
                            ScrollTilingX  = md?.ScrollTilingX,
                            ScrollTilingY  = md?.ScrollTilingY,
                        };
                        var maskResolved = seed.Overlay with
                        {
                            Descriptor     = maskDesc,
                            // Its own Masks colorset, else the gear fabric's; with neither, null gives the neutral-white baseline. (The skin
                            // fallback inherits from skin overlays too, which is correct on skin.)
                            ColorTableRows = run.MaskRowsFor(seed.Entry)
                                          ?? (seededFromGear ? seed.Overlay.ColorTableRows : null),
                            OptionGroup    = SidecarDiscoveryService.MaskGroupName,
                            Option         = "Masks",
                        };
                        run.gearOverlays.Add((seed.Entry, maskResolved));
                    }

                    // ── Gear-shell prefetch ──────────────────────────────────────
                    // This phase is decode-bound: fire its decodes now, next to their consumer (earlier warms get evicted by the skin
                    // composite). The size must be the one Build will ask for, so it is chosen once here and passed as shellTexSize.
                    int gs = SecondSkinService.ChooseTexSize(
                        SecondSkinService.ShellArtPaths(run.gearOverlays, run.compositor.discovery));
                    foreach (var (gEntry, gOverlay) in run.gearOverlays)
                    {
                        var gd = gOverlay.Descriptor;
                        if (gd.Diffuse != null) run.WarmBg(Path.Combine(gEntry.SidecarRoot, gd.Diffuse), gs, gs, ResampleFilter.AlphaWeighted);
                        if (gd.Normal  != null) run.WarmBg(Path.Combine(gEntry.SidecarRoot, gd.Normal),  gs, gs, ResampleFilter.AlphaWeighted);
                        if (gd.Index   != null) run.WarmBg(Path.Combine(gEntry.SidecarRoot, gd.Index),   gs, gs,
                                                       ResampleFilter.Nearest);
                        if (run.maskPathsByMod.TryGetValue(gEntry.ModDirectory, out var gMasks))
                            foreach (var mp in gMasks) run.WarmBg(mp, gs, gs);
                        if (run.maskAssetsByMod.TryGetValue(gEntry.ModDirectory, out var gAssets))
                            foreach (var a in gAssets)
                            {
                                if (a.NormalPath != null) run.WarmBg(a.NormalPath, gs, gs);
                                if (a.IndexPath  != null) run.WarmBg(a.IndexPath,  gs, gs, ResampleFilter.Nearest);
                            }
                    }

                    var charCode = (run.compositor._glamourerCharCode ?? run.compositor._lastCompositedCharCodes?.Split(',').FirstOrDefault())
                        ?.TrimStart('c', 'C');
                    if (string.IsNullOrEmpty(charCode))
                        run.compositor.log.Warning("[Proteus] {0} gear overlay(s) and {1} content piece(s) skipped: "
                                  + "no character code yet", run.gearOverlays.Count, run.contentLayers.Count);
                    else
                        try
                        {
                            GatherInputs(charCode);
                            BuildAndApply(gs, charCode);
                            ApplyShells();
                        }
                        catch (OutputWriteException ex)
                        {
                            // A write no site above counted (#91): no host known, but the latch still retries it.
                            run.shellWriteFailures++;
                            run.compositor.log.Error(ex, "[Proteus] second skin build failed");
                        }
                        catch (Exception ex) { run.compositor.log.Error(ex, "[Proteus] second skin build failed"); }
                }
                return true;
            }

            private void GatherInputs(string? charCode)
            {
                // The shell inherits the body's UVs, so remap into this character's body material's space (not the accessory's,
                // and not whichever of several _lastCompositedBodyType entries sorts first).
                bodyType = run.activeMtrl?
                    .Where(m => m.Contains($"/c{charCode}/obj/body/", StringComparison.OrdinalIgnoreCase))
                    .Select(UVRemapService.InferBodyType)
                    .FirstOrDefault(t => t != null)
                    ?? run.compositor._lastCompositedBodyType?.Split(',').FirstOrDefault();

                // Each equipped slot's shell is cut from the model the character draws there (gear poses the skin it exposes).
                // Retry the walk if the trigger-time one found nothing, and pass maps through without coalescing null: null means
                // "unknown" to the host chooser, not "empty". Wrapped: a throw here must not cost the whole shell.
                // Our own removed pair's stale walk must not pass for a pair the player put on (it hides the facewear slot from
                // the chooser): look again first. Once per removal, so a pair the player really wears costs one extra walk.
                if (InvisibleGlasses.Resolve(Plugin.DataManager, run.compositor.log) is { } walkGlasses
                    && run.compositor.WalkMayHoldOurRemovedGlasses(walkGlasses, out var removedAt))
                {
                    try
                    {
                        run.compositor.RefreshEquippedModels();
                        // Spent once per removal, but not by a walk taken while that removal's own redraw still shows the
                        // pair (within the removal grace): the next composite looks again.
                        if (!run.compositor.IsOurGlassesWorn(walkGlasses.ModelSet)
                            || unchecked(Environment.TickCount64 - removedAt) > CarrierDecisions.RemovalGraceMs)
                            run.compositor.NoteGlassesRewalked(removedAt);
                        run.compositor.log.Information("[Proteus] invisible glasses: re-walked after our removal — "
                            + "e{0:D4} {1} in the walk now", walkGlasses.ModelSet,
                            run.compositor.IsOurGlassesWorn(walkGlasses.ModelSet) ? "is still" : "is no longer");
                    }
                    catch (Exception ex)
                    {
                        run.compositor.log.Debug("[Proteus] second skin: glasses re-walk could not run ({0})", ex.GetType().Name);
                    }
                }

                if (run.compositor._equippedPartModels == null)
                {
                    var known = false;
                    try { known = run.compositor.RefreshEquippedModels(); }
                    catch (Exception ex)
                    {
                        run.compositor.log.Debug("[Proteus] second skin: equipped-model retry could not run ({0})",
                            ex.GetType().Name);
                    }
                    if (!known)
                        run.compositor.log.Warning("[Proteus] second skin: no draw-object walk has succeeded yet — "
                                  + "host choice will avoid anything that replaces worn gear");
                }

                equippedModels = run.compositor._equippedPartModels
                    ?? new Dictionary<string, string>();
                equippedAccessories = run.compositor._equippedAccessoryModels
                    ?? new Dictionary<string, string>();
                metModels = run.compositor._equippedMetModels;
                // Bare slots come from the same walk; a slot missing from both lists has no geometry for the shell.
                bareBodyModels = run.compositor._bareBodyModels ?? new Dictionary<string, string>();
                run.compositor.log.Information("[Proteus] second skin: equipped part models [{0}], accessories [{1}], head/met [{2}], bare [{3}] ({4})",
                    string.Join(", ", equippedModels.Select(kv => $"{kv.Key}={kv.Value}")),
                    string.Join(", ", equippedAccessories.Select(kv => $"{kv.Key}={kv.Value}")),
                    metModels == null ? "unknown" : string.Join(", ", metModels),
                    string.Join(", ", bareBodyModels.Select(kv => $"{kv.Key}={kv.Value}")),
                    run.compositor._equippedPartModels == null ? "cache null" : "cached");
                // Shells are cut from these (SecondSkinService.ResolveHumanSurface); logged to show whether the walk reports them.
                run.compositor.log.Information("[Proteus] second skin: human part models [{0}]",
                    string.Join(", ", run.compositor._humanPartModels ?? []));

                // Our injected invisible-glasses set, so the shell replaces its model rather than appending (see ChooseHost).
                invisibleGlassesSet = run.compositor.config.AutoInvisibleGlasses
                    ? InvisibleGlasses.Resolve(Plugin.DataManager, run.compositor.log)?.ModelSet : null;
                // The chooser knows our pair only by model set, which real spectacles share: hide the set when the worn pair is
                // not ours. A stray carrier row was already taken over before the gate (AdoptStrayGlasses) while the option is
                // on, so what is hidden here is another row on our set, or a carrier the option did not take over.
                if (invisibleGlassesSet is int ourSet && run.compositor.IsOurGlassesWorn(ourSet)
                    && InvisibleGlasses.Resolve(Plugin.DataManager, run.compositor.log) is { } ourGlasses
                    && !run.compositor.OurGlassesAreOn(ourGlasses))
                    invisibleGlassesSet = null;
                // Resting after repeated failure removals (GlassesChurn): the facewear slot is not offered, so the shell goes
                // to other hosts, unless our pair is on right now. The run's one snapshot, which the fingerprint carries too.
                bool restedOut = invisibleGlassesSet is int && run.glassesResting
                    && !(InvisibleGlasses.Resolve(Plugin.DataManager, run.compositor.log) is { } restingGlasses
                         && run.compositor.OurGlassesAreOn(restingGlasses));
                if (restedOut) invisibleGlassesSet = null;
                // Another pair is worn there, its model not drawn: ours could not go on (#208).
                if (run.glassesHeld) invisibleGlassesSet = null;
                run.compositor.secondSkin.FacewearCarrierResting = restedOut;

                // Snapshot the volatile shape set once, so the bake and its signature see the same value.
                bodyShapes = run.compositor._bodyShapeSnapshot;

                // The host material folder, read now: activeMtrl is stamped before a freshly worn accessory's materials load.
                // Used only for the folder; the rest of the composite keeps keying off activeMtrl.
                hostMtrl = run.activeMtrl;
                slotVariants = null;
                string? metaBlob = null;
                bool liveRead = false;
                try
                {
                    var live = Plugin.Framework.RunOnFrameworkThread(() =>
                    {
                        var player = Plugin.ObjectTable.LocalPlayer;
                        return (Materials: run.compositor.penumbra.GetActivePlayerMaterialPaths(),
                                Slots: Interop.EquippedSlotVariants.Read(player?.Address ?? 0),
                                Meta: run.compositor.penumbra.GetPlayerMetaManipulations());
                    }).GetAwaiter().GetResult();
                    // Empty is a mid-teardown walk; the snapshot is the better answer then.
                    if (live.Materials is { Count: > 0 }) hostMtrl = live.Materials;
                    slotVariants = live.Slots;
                    metaBlob = live.Meta;
                    liveRead = true;
                }
                // Everything, cancellation included: this read has a fallback.
                catch (Exception ex)
                {
                    run.compositor.log.Debug("[Proteus] second skin: live host-variant and EQP read could not run ({0}) — "
                            + "treating every body slot as drawn", ex.GetType().Name);
                }
                if (!liveRead) EarringsShownBecause("the live read could not run");
                hiddenParts = liveRead ? ReadHiddenParts(metaBlob) : null;
            }

            /// <summary>Earrings count as shown because EQP could not be read: said once per reason, not every composite.</summary>
            private void EarringsShownBecause(string reason)
            {
                if (SecondSkinService.LogLineChanged(ref run.compositor.lastEarringEqpLog, "unread:" + reason))
                    run.compositor.log.Information("[Proteus] second skin: EQP could not be read ({0}) — earrings count as "
                                  + "shown", reason);
            }

            /// <summary>
            /// Whether the drawn hat hides earrings for this wearer (see <see cref="EqpVisibility.EarringsHidden"/>), logged
            /// on its own line once per change. The head set is the drawn Head item, never facewear; an empty or
            /// /displayhead-hidden head slot draws set 0. The race is the drawn race or Glamourer's face code, never the body
            /// code.
            /// </summary>
            private bool EarringsHiddenByHat(IReadOnlyDictionary<(int Set, byte Slot), ulong> overrides, byte[]? vanilla)
            {
                int headSet = slotVariants?.FirstOrDefault(s => s.Suffix == "met" && !s.Glasses) is { SetId: > 0 } head
                    ? head.SetId : 0;
                var wearer = EqpVisibility.EarringWearerCode(run.compositor._drawnRaceCode, run.compositor._glamourerFaceCode);
                var race = wearer?.TrimStart('c', 'C') ?? "?";   // the face code carries a "c"; the drawn code does not
                bool earUnknown = false;
                bool earHidden = EqpVisibility.EarringsHidden(headSet, wearer, (set, slot) =>
                {
                    if (EqpVisibility.Entry(set, slot, overrides, vanilla) is { } e) return e;
                    earUnknown = true;
                    return ulong.MaxValue;   // unknown reads as "shows everything"
                });
                if (earUnknown)
                {
                    EarringsShownBecause("the vanilla EQP table is unreadable");
                    return false;
                }
                var now = earHidden ? $"hidden:{headSet}:{wearer}" : "shown";
                var before = System.Threading.Interlocked.Exchange(ref run.compositor.lastEarringEqpLog, now);
                if (earHidden && before != now)
                    run.compositor.log.Information("[Proteus] second skin: EQP hides earrings (head e{0:D4}, race c{1}) — "
                                  + "no earring host", headSet, race);
                else if (!earHidden && before != null && before.StartsWith("hidden:", StringComparison.Ordinal))
                    run.compositor.log.Information("[Proteus] second skin: earrings shown (head e{0:D4}, race c{1}) — the "
                                  + "earring can host again", headSet, race);
                return earHidden;
            }

            /// <summary>
            /// The necklace, bracelet and ring carrier slots the worn gear's EQP hides (<see cref="EqpVisibility.HiddenAccessories"/>):
            /// the game never loads a piece there, so the walk reads the slot empty and a carrier on it would draw nothing (#160).
            /// Logged once per change. An unreadable entry shows everything, and a slot whose piece is drawn is not hidden (#171),
            /// except when the two disagree and can't be read again (<see cref="EqpVisibility.DrawnToTrust"/>).
            /// </summary>
            private HashSet<string> AccessoriesHiddenByGear(IReadOnlyDictionary<(int Set, byte Slot), ulong> overrides,
                                                            byte[]? vanilla, int top)
            {
                var (glv, glvSource) = EqpVisibility.GloveSet(slotVariants, equippedModels.GetValueOrDefault("glv"));
                int headSet = slotVariants?.FirstOrDefault(s => s.Suffix == "met" && !s.Glasses) is { SetId: > 0 } head
                    ? head.SetId : 0;
                HashSet<string> Hidden() => EqpVisibility.HiddenAccessories(headSet, top, glv, (set, slot) =>
                    EqpVisibility.Entry(set, slot, overrides, vanilla) ?? ulong.MaxValue);   // unknown shows everything
                IReadOnlySet<string> drawn = EqpVisibility.DrawnAccessories(equippedAccessories, slotVariants);
                var hidden = Hidden();
                // The gear hides a slot whose piece the walk still lists: one of the two is from before a change, and nothing in
                // them says which. Both again, in one tick.
                if (hidden.Overlaps(drawn))
                {
                    var fresh = ReadAccessoriesNow();
                    drawn = EqpVisibility.DrawnToTrust(hidden, drawn,
                        fresh is { } both ? EqpVisibility.DrawnAccessories(both.Walked, both.Live) : null, glvSource == "live");
                    if (fresh is { } f)
                    {
                        (glv, glvSource) = EqpVisibility.GloveSet(f.Live, null);
                        headSet = f.Live.FirstOrDefault(s => s.Suffix == "met" && !s.Glasses).SetId;
                        if (f.Live.FirstOrDefault(s => s.Suffix == "top") is { SetId: > 0 } liveTop) top = liveTop.SetId;
                        hidden = Hidden();
                    }
                    run.compositor.log.Debug("[Proteus] second skin: the gear and the drawn accessories disagreed; read again{0}: "
                                  + "drawn [{1}], hands e{2:D4}", fresh == null ? " without an answer" : "", string.Join(", ", drawn), glv);
                }
                hidden.ExceptWith(drawn);
                var now = hidden.Count > 0
                    ? "hidden:" + string.Join(",", hidden.OrderBy(p => p, StringComparer.Ordinal)) + $":{headSet}:{top}:{glv}:{glvSource}"
                    : "shown";
                var before = System.Threading.Interlocked.Exchange(ref run.compositor.lastAccessoryEqpLog, now);
                if (hidden.Count > 0 && before != now)
                    run.compositor.log.Information("[Proteus] second skin: EQP hides accessories [{0}] (head e{1:D4}, top "
                                  + "e{2:D4}, hands e{3:D4} from {4}) — no host there",
                        string.Join(", ", hidden.OrderBy(p => p, StringComparer.Ordinal)), headSet, top, glv, glvSource);
                else if (hidden.Count == 0 && before != null && before.StartsWith("hidden:", StringComparison.Ordinal))
                    run.compositor.log.Information("[Proteus] second skin: accessories shown again (head e{0:D4}, top e{1:D4}, "
                                  + "hands e{2:D4} from {3}) — they can host again", headSet, top, glv, glvSource);
                return hidden;
            }

            /// <summary>The drawn accessories and the worn gear, read together on the framework thread; null when either has no
            /// answer (mid-redraw).</summary>
            private (IReadOnlyDictionary<string, string> Walked, List<EquippedSlotVariants.Slot> Live)? ReadAccessoriesNow()
            {
                try
                {
                    var (models, live) = Plugin.Framework.RunOnFrameworkThread(() =>
                        (run.compositor.penumbra.GetActivePlayerModelPaths(),
                         EquippedSlotVariants.Read(Plugin.ObjectTable.LocalPlayer?.Address ?? 0))).GetAwaiter().GetResult();
                    return live.Count > 0 && CarrierDecisions.IsValidWalk(models, m => DrawnModelPaths.HasBodySlotModel((HashSet<string>)m))
                        ? (DrawnModelPaths.EquippedAccessoryModelsFromModels(models), live) : null;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    run.compositor.log.Debug("[Proteus] second skin: the drawn accessories could not be read again ({0})", ex.GetType().Name);
                    return null;
                }
            }

            /// <summary>
            /// The body slots the worn gear's EQP hides (see <see cref="EqpVisibility"/>): a top shipping its own legs still
            /// has the pants model loaded, and a shell cut from it lies over the top's legs. Plus "ear" when the hat hides
            /// earrings, so no earring hosts pieces nobody would see. Null, hiding nothing, when the override blob cannot be
            /// read: a misread must never cost the character a limb (or a host).
            /// </summary>
            private HashSet<string>? ReadHiddenParts(string? metaBlob)
            {
                try
                {
                    if (metaBlob == null)
                    {
                        // PenumbraBridge has already logged why (unavailable, or the IPC threw).
                        run.compositor.log.Information("[Proteus] second skin: Penumbra returned no meta manipulations — "
                                      + "treating every body slot as drawn");
                        EarringsShownBecause("Penumbra returned no meta manipulations");
                        return null;
                    }
                    var overrides = EqpVisibility.ParsePenumbraEqp(metaBlob);
                    if (overrides == null)
                    {
                        run.compositor.log.Information("[Proteus] second skin: Penumbra's EQP overrides are in a form "
                                      + "Proteus does not read — treating every body slot as drawn");
                        EarringsShownBecause("Penumbra's EQP overrides are in a form Proteus does not read");
                        return null;
                    }
                    int SetOf(string part)
                    {
                        if (slotVariants?.FirstOrDefault(s => s.Suffix == part) is { SetId: > 0 } live) return live.SetId;
                        return equippedModels.TryGetValue(part, out var path)
                            ? PenumbraManipulations.ParseSetId(path, 'e') ?? 0 : 0;
                    }
                    int top = SetOf("top"), dwn = SetOf("dwn");
                    var vanilla = Plugin.DataManager.GetFile(EqpVisibility.VanillaEqpPath)?.Data;
                    bool unknown = false;
                    var hidden = EqpVisibility.HiddenParts(top, dwn, (set, slot) =>
                    {
                        if (EqpVisibility.Entry(set, slot, overrides, vanilla) is { } e) return e;
                        unknown = true;
                        return ulong.MaxValue;   // unknown reads as "shows everything"
                    });
                    if (unknown)
                        run.compositor.log.Information("[Proteus] second skin: vanilla EQP table unreadable — "
                                      + "treating uncovered body slots as drawn");
                    if (hidden.Count > 0)
                        run.compositor.log.Information("[Proteus] second skin: EQP hides [{0}] (top e{1:D4}, legs e{2:D4}) — "
                                      + "no shell is cut from those slots",
                            string.Join(", ", hidden.OrderBy(p => p, StringComparer.Ordinal)), top, dwn);
                    // Only now, after the body-slot line (which lists body slots only): the earring, on its own line.
                    if (EarringsHiddenByHat(overrides, vanilla)) hidden.Add("ear");
                    // Then the necklace, bracelet and rings the worn gear hides (#160), on their own line too.
                    hidden.UnionWith(AccessoriesHiddenByGear(overrides, vanilla, top));
                    return hidden;
                }
                catch (Exception ex)
                {
                    run.compositor.log.Warning(ex, "[Proteus] second skin: EQP visibility read failed — treating every body slot as drawn");
                    EarringsShownBecause("the EQP visibility read failed");
                    return null;
                }
            }

            private void BuildAndApply(int gs, string? charCode)
            {
                // gen2 shell parts follow the per-mod gen2 checkbox, except for a mod whose art must be un-mirrored (vanilla is the worn body).
                shells = run.compositor.secondSkin.Build(charCode!, run.gearOverlays, run.compositor.managedModDir, bodyType,
                    run.compositor.discovery.EffectsLibraryPath(), out var writes, equippedModels, equippedAccessories,
                    modDir => run.unmirrorMods.Contains(modDir) || run.compositor.config.OverlaysVanillaFor(modDir),
                    invisibleGlassesSet, metModels, bodyShapes, run.maskShellMods, bareBodyModels,
                    run.compositor._drawnRaceCode, hostMtrl,
                    InvisibleRing.Resolve(Plugin.DataManager, run.compositor.log)?.Variant,
                    InvisibleGlasses.Resolve(Plugin.DataManager, run.compositor.log)?.Variant,
                    run.compositor._humanPartModels, run.contentLayers,
                    // Skin-layer mods count too: a toe cap map is about the foot.
                    run.entries.Concat(run.gearOverlays.Select(g => g.Entry))
                           .GroupBy(e => e.ModDirectory, StringComparer.OrdinalIgnoreCase)
                           .Select(g => g.First()).ToList(),
                    // The faces we rewrote, as installed, so a shell cut from the same face doesn't read our doubled model.
                    run.facePlan.UpstreamModels,
                    // The size the prefetch above warmed at — see `gs`.
                    shellTexSize: gs,
                    equippedSlotVariants: slotVariants,
                    hiddenParts: hiddenParts,
                    wearerIsMan: run.wearerIsMan, menMapsReady: run.menMapsReady, menAllowed: run.OverlaysMenFor,
                    // The caps this composite resolved before promotion: the build caps exactly what was promoted for it.
                    toeCaps: run.ToeCapMaps,
                    // One settings read per run, shared with the skin phase's bust standoff (#55).
                    settingsOf: run.RunModSettings,
                    accessoryHeld: run.accessoryHeld);
                run.shellAllHeld = run.compositor.secondSkin.LastBuildHeldAll;
                run.shellMatcaps = run.compositor.secondSkin.LastShellMatcaps;
                // Handed to the retry latch at publish (#91).
                run.shellWriteFailures += writes.Count;
                foreach (var host in writes.HostModelPaths)
                    if (!run.failedShellHosts.Contains(host, StringComparer.OrdinalIgnoreCase)) run.failedShellHosts.Add(host);
                // Before the null-build check: with the facewear host the only one, a failed write leaves no shell at all.
                run.facewearWriteFailed = run.failedShellHosts.Any(
                    p => p.EndsWith("_met.mdl", StringComparison.OrdinalIgnoreCase));
            }

            private void ApplyShells()
            {
                if (shells != null)
                {
                    run.shellBuilt = true;
                    // A ring host dropped only because its model could not be written (#91) is still wanted: its carrier stays
                    // on for the retry. Not the facewear host: the glasses carrier has a visible model of its own, so it is on
                    // only while its model is PUBLISHED (a failed write takes it off; the retry puts it back).
                    var hostsInUse = shells.HostModelPaths.Concat(run.failedShellHosts).ToList();
                    // Where the shell landed, read off its published paths: this decides which item must be equipped for it to render.
                    run.shellOnFacewear = shells.HostModelPaths.Any(
                        p => p.EndsWith("_met.mdl", StringComparison.OrdinalIgnoreCase));
                    // ...and in which slots: a carrier only loads from the slot it published for.
                    run.shellCarrierSlots = InvisibleRing.CarrierSlots
                        .Where(c => hostsInUse.Any(p =>
                            p.Contains($"a{InvisibleRing.EmperorSetId:D4}", StringComparison.OrdinalIgnoreCase)
                         && p.EndsWith($"_{c.Slot}.mdl", StringComparison.OrdinalIgnoreCase)))
                        .Select(c => c.Slot).ToList();
                    // Mirrors ChooseHost's pending-injection branch: feature on and "_met" known empty. Unknown (null) is not empty.
                    run.glassesPreHosted = invisibleGlassesSet is int && metModels is { Count: 0 };
                    // Verified after publishing along with everything else (see VerifyRedirectsLive).
                    foreach (var (gamePath, relPath) in shells.Redirects)
                        run.redirects[gamePath] = relPath;
                    run.manipulations = shells.Manipulations;
                    run.nextSecondSkinActive = true;   // an accessory model was redirected — disable must full-redraw
                    run.nextBodyAtrUses = shells.BodyAtrUses;

                    // Only new geometry forces the heavy path: a material/texture-only change takes the in-place reload (whether
                    // that re-requests an accessory host's materials is settled in game QA). An enabled shape-key change is a
                    // redraw trigger in its own right (ModelChanged can miss it).
                    var shapeSig = BodyShapeSignature(bodyShapes);
                    // Compared, not stored: the publish below records the signature.
                    bool shapesChanged = !string.Equals(shapeSig, run.compositor._lastCompositedBodyShapeSig, StringComparison.Ordinal);

                    // A host dropped from the set needs a full redraw so the vacated accessory reloads its real model.
                    var hostPaths = new HashSet<string>(shells.HostModelPaths, StringComparer.OrdinalIgnoreCase);
                    bool hostsChanged = !hostPaths.SetEquals(run.compositor._lastShellHostPaths);
                    run.nextShellHostPaths = hostPaths;

                    // Shell output is content-addressed, so a revert to files still on disk writes nothing yet retargets
                    // redirects: diff against the map last PUBLISHED, ORed with the write flags (which also carry the effect
                    // IMC key and smoothed-body writes). It can only add a reload, never lose one. Committed at publish.
                    var diff = ShellRedirectDiff.Compare(run.compositor._lastShellRedirects, shells.Redirects);
                    run.nextShellRedirects = new Dictionary<string, string>(shells.Redirects, StringComparer.OrdinalIgnoreCase);
                    bool modelChanged = shells.ModelChanged || diff.ModelChanged;
                    bool shellChanged = shells.ShellChanged || diff.AnyChanged;

                    // A forced trigger producing no change: the in-place reload cannot repair a shell whose host the game never
                    // reloaded, so redraw. Gated on "nothing changed" (colour edits are forced too), and skipped once the drawn check
                    // has confirmed this shell is on the character.
                    bool nothingChanged = !modelChanged && !shapesChanged && !hostsChanged
                                       && !shellChanged;
                    // Read against the probe still standing (the shell worn now); a changed shell no longer matches its key.
                    var standing = run.compositor._shellDrawnCheck;
                    bool confirmedDrawn = standing != null
                        && string.Equals(run.compositor._shellConfirmedDrawnKey, ShellProbeKey(standing), StringComparison.Ordinal);
                    bool unstickShell = run.force && nothingChanged && !confirmedDrawn;
                    run.nextNeedFullRedraw = modelChanged || shapesChanged || hostsChanged
                                      || unstickShell;
                    run.shellNeedsReload = run.nextNeedFullRedraw;
                    if (unstickShell)
                        run.compositor.log.Debug("[Proteus] second skin unchanged on a forced composite and not yet "
                                + "confirmed drawn — redrawing anyway, since an in-place reload "
                                + "can't reload a host accessory");
                    else if (run.force && nothingChanged)
                        run.compositor.log.Debug("[Proteus] second skin unchanged on a forced composite and already "
                                + "confirmed drawn — no redraw needed");
                    if (modelChanged)
                        run.compositor.log.Debug("[Proteus] second skin model changed — forcing a full redraw{0}",
                            diff.ModelChanged && diff.FirstChange != null ? $" ({diff.FirstChange})" : "");
                    else if (shapesChanged)
                        run.compositor.log.Debug("[Proteus] second skin body shapes changed — forcing a full redraw");
                    else if (hostsChanged)
                        run.compositor.log.Debug("[Proteus] second skin host set changed — forcing a full redraw");
                    else if (shellChanged)
                        run.compositor.log.Debug("[Proteus] second skin material/textures changed — in-place reload");
                    run.nextShellMaterials = shells.ShellMaterials;
                    run.nextContentMaterials = shells.ContentMaterials;
                    run.nextContentModels = shells.ContentModels;
                    run.nextAppendHostSources = shells.AppendHostSources;
                    run.nextSmoothedBodySources = new Dictionary<string, string>(shells.SmoothedBodySources,
                                                                                 StringComparer.OrdinalIgnoreCase);
                    run.nextShellLight = shells.ShellLight;

                    // Materials to test, models to anchor the test against (see ShellDrawnProbe).
                    run.nextShellDrawnCheck = new ShellDrawnProbe(
                        [.. shells.Redirects.Keys.Where(k => k.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase))],
                        [.. shells.Redirects.Keys.Where(k => k.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))])
                    {
                        PublishedWithWriteFailures = run.shellWriteFailures + System.Threading.Volatile.Read(ref run.skinWriteFailures) > 0,
                    };

                    // Which hosts we appended into, for PrimeUpstreamCache. Persisted, since the manifest masks them after a restart.
                    // Captured here, compared and saved below the supersede check.
                    run.nextAppendHosts =
                        new HashSet<string>(shells.AppendHostModelPaths, StringComparer.OrdinalIgnoreCase);
                }
            }
        }
    }
}
