using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Proteus.Services;

public partial class CompositorService
{
    // ── Color override (design bindings) ───────────────────────────────────────

    /// <summary>
    /// Gear-layer settings pushed by a design binding. Applied at composite time onto a copy of the descriptor,
    /// so metadata.json is never mutated.
    /// </summary>
    private volatile IReadOnlyDictionary<string, OverlayGearOverride>? _gearOverride;

    public void SetActiveGearOverride(IReadOnlyDictionary<string, OverlayGearOverride>? overrideByMod)
        => _gearOverride = overrideByMod;

    public void SetActiveColorOverride(IReadOnlyDictionary<string, OverlayColorOverride>? overrideByMod)
        => _colorOverride = overrideByMod;

    /// <summary>
    /// Mod-wide overlay stack order pushed by a design binding: modDir → option keys
    /// (<see cref="Configuration.ModStackEntry"/>) top-first, used in place of <see cref="Configuration.ModStackIndexOf"/>.
    /// Null ⇒ fall back to the config order.
    /// </summary>
    private volatile IReadOnlyDictionary<string, List<string>>? _stackOverride;

    public void SetActiveStackOverride(IReadOnlyDictionary<string, List<string>>? overrideByMod)
        => _stackOverride = overrideByMod;

    // ── Color override (presets) ───────────────────────────────────────────────
    // A second channel of the same shape, pushed by PresetService, kept separate because its lifetime differs.
    // Precedence is per mod: a preset pinned on a mod wins for that mod (MergeByMod, applied at the snapshot).

    private volatile IReadOnlyDictionary<string, OverlayColorOverride>? _presetColorOverride;
    private volatile IReadOnlyDictionary<string, OverlayGearOverride>?  _presetGearOverride;
    private volatile IReadOnlyDictionary<string, List<string>>?         _presetStackOverride;

    public void SetPresetColorOverride(IReadOnlyDictionary<string, OverlayColorOverride>? overrideByMod)
        => _presetColorOverride = overrideByMod;

    public void SetPresetGearOverride(IReadOnlyDictionary<string, OverlayGearOverride>? overrideByMod)
        => _presetGearOverride = overrideByMod;

    public void SetPresetStackOverride(IReadOnlyDictionary<string, List<string>>? overrideByMod)
        => _presetStackOverride = overrideByMod;

    // ── Color override (gear bindings) ─────────────────────────────────────────
    // A third channel, pushed by GearBindingService for the pieces worn now: below a pinned preset, above the
    // design binding, per mod.

    private volatile IReadOnlyDictionary<string, OverlayColorOverride>? _gearBindingColorOverride;
    private volatile IReadOnlyDictionary<string, OverlayGearOverride>?  _gearBindingGearOverride;
    private volatile IReadOnlyDictionary<string, List<string>>?         _gearBindingStackOverride;

    public void SetGearBindingColorOverride(IReadOnlyDictionary<string, OverlayColorOverride>? overrideByMod)
        => _gearBindingColorOverride = overrideByMod;

    public void SetGearBindingGearOverride(IReadOnlyDictionary<string, OverlayGearOverride>? overrideByMod)
        => _gearBindingGearOverride = overrideByMod;

    public void SetGearBindingStackOverride(IReadOnlyDictionary<string, List<string>>? overrideByMod)
        => _gearBindingStackOverride = overrideByMod;

    /// <summary>One mod's value from the first layer that has it: preset, then gear binding, then design binding.</summary>
    internal static T? EffectiveOf<T>(IReadOnlyDictionary<string, T>? preset, IReadOnlyDictionary<string, T>? gear,
        IReadOnlyDictionary<string, T>? design, string modDir) where T : class
    {
        if (preset is { } p && p.TryGetValue(modDir, out var a)) return a;
        if (gear is { } g && g.TryGetValue(modDir, out var b)) return b;
        return design is { } d && d.TryGetValue(modDir, out var c) ? c : null;
    }

    /// <summary>The three layers merged per mod for one composite run: preset over gear binding over design.</summary>
    internal static IReadOnlyDictionary<string, T>? MergeLayers<T>(IReadOnlyDictionary<string, T>? preset,
        IReadOnlyDictionary<string, T>? gear, IReadOnlyDictionary<string, T>? design)
        => MergeByMod(preset, MergeByMod(gear, design));

    /// <summary>
    /// One dictionary with <paramref name="top"/>'s entries winning per mod. Returns the other side outright when
    /// either is empty, allocating nothing.
    /// </summary>
    internal static IReadOnlyDictionary<string, T>? MergeByMod<T>(
        IReadOnlyDictionary<string, T>? top, IReadOnlyDictionary<string, T>? bottom)
    {
        if (top == null || top.Count == 0) return bottom;
        if (bottom == null || bottom.Count == 0) return top;

        var merged = new Dictionary<string, T>(bottom, StringComparer.OrdinalIgnoreCase);
        foreach (var (mod, value) in top) merged[mod] = value;
        return merged;
    }

    /// <summary>
    /// The colour override the composite would actually use for this mod: a pinned preset's, else a worn piece's
    /// gear binding's, else the design binding's, else null. Anything capturing the current look must read through here.
    /// </summary>
    public OverlayColorOverride? EffectiveColorOverrideFor(string modDir)
        => EffectiveOf(_presetColorOverride, _gearBindingColorOverride, _colorOverride, modDir);

    /// <inheritdoc cref="EffectiveColorOverrideFor"/>
    public OverlayGearOverride? EffectiveGearOverrideFor(string modDir)
        => EffectiveOf(_presetGearOverride, _gearBindingGearOverride, _gearOverride, modDir);

    /// <inheritdoc cref="EffectiveColorOverrideFor"/>
    public IReadOnlyList<string>? EffectiveStackOverrideFor(string modDir)
        => EffectiveOf(_presetStackOverride, _gearBindingStackOverride, _stackOverride, modDir);

    /// <summary>
    /// Apply the plugin's enabled state, both visually and in Penumbra. Off: clear the managed mod's redirects,
    /// redraw, then disable the mod (order matters). On: enable the mod, then recomposite.
    /// </summary>
    public void SetEnabled(bool enabled)
    {
        // M6/P2: while actor-host owns the local player, turning the master switch on must not re-enable the old path;
        // ReleaseActorHostSuppression re-enables it once actor-host has rolled back.
        if (enabled && _actorHostLocalOwned) return;
        var collId = penumbra.GetPlayerCollectionId();

        // Either direction changes what is published out from under the gate.
        _lastCompositeFingerprint = null;

        if (enabled)
        {
            // Off the framework thread: EnsureManagedModExists does file I/O and may wait on _manifestLock.
            Task.Run(() =>
            {
                try
                {
                    EnsureManagedModExists();
                    if (collId.HasValue)
                        penumbra.SetModEnabled(collId.Value, SidecarDiscoveryService.ManagedModDir, true);
                    TriggerRecomposite("enabled");
                }
                catch (Exception ex) { log.Error(ex, "[Proteus] failed to enable cleanly"); }
            });
            return;
        }

        // Disabling stops all hosting, so pull our injected host items off the player's Glamourer state.
        RemoveInjectedGlasses();
        RemoveInjectedRing();

        // A hosted accessory's redirect — or a rewritten skin material's, or anything published on the head —
        // won't be undone by an in-place reload, so force a full redraw.
        bool restoreAccessory = _secondSkinActive || _lastSkinMaterialRedirects.Count > 0
                             || _lastHeadRedirects.Count > 0;

        Task.Run(() =>
        {
            try
            {
                WriteManagedModJson(new Dictionary<string, string>());
                penumbra.ReloadModDirectory(SidecarDiscoveryService.ManagedModDir);
                // Nothing is hosted, so the redraw hook must not re-equip a carrier.
                RememberHostDecision(gearWanted: false, shellBuilt: false, onFacewear: false, carrierSlots: []);
                if (restoreAccessory) _needFullRedraw = true;
                // userRequested: the output is already withdrawn, so a suppressed redraw would leave the character
                // rendering textures nothing points at.
                ReloadAndRedraw("Proteus output withdrawn", userRequested: true);   // character reverts to un-composited
                _secondSkinActive = false;
                _lastSkinMaterialRedirects = new(StringComparer.OrdinalIgnoreCase);
                _lastHeadRedirects = new(StringComparer.OrdinalIgnoreCase);
                // The shell's manifest is withdrawn: the next enable diffs against nothing, never a map no longer live.
                _lastShellRedirects = new(StringComparer.OrdinalIgnoreCase);
                _lastShellHostPaths = new(StringComparer.OrdinalIgnoreCase);
                ClearShellLocators();   // the shell is off the character; nothing left for them to describe

                if (collId.HasValue)
                    penumbra.SetModEnabled(collId.Value, SidecarDiscoveryService.ManagedModDir, false);

                log.Debug("[Proteus] disabled: output cleared, redrawn ({0}), Penumbra mod off",
                    restoreAccessory ? "full — accessory restored" : "in-place");
            }
            catch (Exception ex) { log.Error(ex, "[Proteus] failed to disable cleanly"); }
        });
    }
}
