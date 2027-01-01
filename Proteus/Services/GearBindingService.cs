using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using Newtonsoft.Json.Linq;
using Penumbra.Api.Enums;
using Proteus.Interop;

namespace Proteus.Services;

/// <summary>
/// Gear bindings: a worn piece brings the Proteus mods saved with it, unless a bound design takes over (D1–D31 of the
/// gear-bindings plan). The decisions are in <see cref="GearBindingEngine"/> and <see cref="GearBindingTick"/>; this wires
/// them to Penumbra, Glamourer and the game. Bindings are account-wide (<c>gear_bindings.json</c>).
/// </summary>
public sealed partial class GearBindingService : IDisposable, IGearTickHost
{
    private readonly PenumbraBridge penumbra;
    private readonly GlamourerBridge glamourer;
    private readonly SidecarDiscoveryService discovery;
    private readonly CompositorService compositor;
    private readonly DesignBindingService designs;
    private readonly PresetService presets;
    private readonly Configuration config;
    private readonly IFramework framework;
    private readonly IPluginLog log;

    private readonly GearBindingFile file;
    private readonly GearBindingStore store;
    private readonly OverlayOverrideBag overrides;
    private readonly GearBindingEngine engine;
    private readonly GearBindingTick tick;
    private readonly Port port;

    public GearBindingService(
        PenumbraBridge penumbra, GlamourerBridge glamourer, SidecarDiscoveryService discovery,
        CompositorService compositor, DesignBindingService designs, PresetService presets, Configuration config,
        IDalamudPluginInterface pluginInterface, IFramework framework, IPluginLog log)
    {
        this.penumbra   = penumbra;
        this.glamourer  = glamourer;
        this.discovery  = discovery;
        this.compositor = compositor;
        this.designs    = designs;
        this.presets    = presets;
        this.config     = config;
        this.framework  = framework;
        this.log        = log;

        file  = new GearBindingFile(Path.Combine(pluginInterface.ConfigDirectory.FullName, "gear_bindings.json"), log);
        store = file.Load();
        overrides = new OverlayOverrideBag(
            compositor.SetGearBindingColorOverride, compositor.SetGearBindingGearOverride,
            compositor.SetGearBindingStackOverride);
        Names  = ItemNames.ById(Plugin.DataManager, log);
        port   = new Port(this);
        engine = new GearBindingEngine(store, port, overrides, log, () => file.SaveDeferred(store));
        tick   = new GearBindingTick(engine, this, log, DesignBindingService.AutomationPairWindowMs);

        glamourer.LocalPlayerEquipmentChanged += OnTrigger;
        glamourer.LocalPlayerStateChanged     += OnTrigger;
        glamourer.LocalPlayerStateFinalized   += OnFinalized;
        penumbra.LocalPlayerRedrawn           += OnTrigger;
        designs.PresetsSuperseded             += OnPresetsSuperseded;
        Plugin.ClientState.Logout             += OnLogout;
        framework.Update                      += OnFrameworkUpdate;

        log.Debug("[Proteus] gear-binding: {0} binding(s) loaded, {1}", store.All.Count,
            config.GearBindingEnabled ? "on" : "off");
    }

    public void Dispose()
    {
        framework.Update                      -= OnFrameworkUpdate;
        Plugin.ClientState.Logout             -= OnLogout;
        designs.PresetsSuperseded             -= OnPresetsSuperseded;
        penumbra.LocalPlayerRedrawn           -= OnTrigger;
        glamourer.LocalPlayerStateFinalized   -= OnFinalized;
        glamourer.LocalPlayerStateChanged     -= OnTrigger;
        glamourer.LocalPlayerEquipmentChanged -= OnTrigger;
        // Only a save still owed: a refused (newer or unreadable) file is never rewritten just because Proteus unloaded.
        file.FlushPending();
    }

    private static long Now => Environment.TickCount64;

    // ── Events ──────────────────────────────────────────────────────────────────

    // Any thread: only the due time is touched.
    private void OnTrigger() => tick.Trigger(Now);
    private void OnFinalized(StateFinalizationType _) => tick.Trigger(Now);

    /// <summary>A bound design took over (D6): stand down with no write; absorb its own equips.</summary>
    private void OnPresetsSuperseded() => framework.RunOnFrameworkThread(() => tick.OnTakeover(Now));

    private void OnLogout(int type, int code) => framework.RunOnFrameworkThread(() => tick.OnLogout(Now));

    private void OnFrameworkUpdate(IFramework _)
    {
        try { tick.Tick(Now); }
        catch (Exception ex) { log.Error(ex, "[Proteus] gear-binding: settle failed"); }
    }

    // ── IGearTickHost ───────────────────────────────────────────────────────────

    // Set only by the harness's session override (GearBindingService.Harness.cs); null outside a session.
    private bool? harnessOverride = null;

    /// <summary>The design toggle plays no part (D3): only Proteus's master switch and this feature's own.</summary>
    public bool FeatureOn => config.PluginEnabled && (harnessOverride ?? config.GearBindingEnabled);

    bool IGearTickHost.PlayerPresent => (Plugin.ObjectTable.LocalPlayer?.Address ?? 0) != 0;

    unsafe bool IGearTickHost.PlayerDrawn
    {
        get
        {
            var address = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
            return address != 0
                && ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)address)->DrawObject != null;
        }
    }

    bool IGearTickHost.BootRestoreArmed => designs.BootRestoreArmed;
    bool IGearTickHost.DesignActive => designs.ActiveDesignId != null;
    JObject? IGearTickHost.ReadState() => glamourer.GetObjectState(0);
    long IGearTickHost.MsSinceForeignReapply => glamourer.MsSinceForeignReapply;
    IReadOnlyCollection<string> IGearTickHost.CarrierSlots => compositor.InjectedCarrierSlots;

    IReadOnlyCollection<ulong> IGearTickHost.CarrierItemIds
    {
        get
        {
            var ids = compositor.InjectedCarrierItemIds.ToList();
            if (compositor.InjectedGlassesItemId is { } g) ids.Add(g);
            return ids;
        }
    }

    // ── The Bindings tab ────────────────────────────────────────────────────────

    public IReadOnlyList<GearBinding> Bindings => store.All;
    public GearBinding? Find(GearKey key) => store.Find(key);

    /// <summary>What the last settle saw worn (empty while off or before the first settle).</summary>
    public IReadOnlyDictionary<string, ulong> WornNow => tick.Worn ?? new Dictionary<string, ulong>();

    public bool IsWorn(GearKey key) => FeatureOn && tick.IsWorn(key);

    /// <summary>The piece shows its colours, but its saved settings weren't applied (D7): "colours only".</summary>
    public bool IsOverridesOnly(GearKey key) => engine.ActiveFor(key)?.OverridesOnly == true;

    public bool IsActive(GearKey key) => engine.ActiveFor(key) != null;

    public GearDecision? LastDecision => engine.LastDecision;

    /// <summary>Item names by id (D27), filled in the background.</summary>
    public ItemNameIndex Names { get; }

    /// <summary>What is worn right now, read from Glamourer for the popup; null when Glamourer can't be read.</summary>
    public Dictionary<string, ulong>? ReadWornNow()
    {
        var host = (IGearTickHost)this;
        return glamourer.GetObjectState(0) is { } state
            ? GearBindingPlanner.ReadWorn(state, host.CarrierSlots, host.CarrierItemIds, null)
            : null;
    }

    public IReadOnlyCollection<string> CarrierSlots => ((IGearTickHost)this).CarrierSlots;
    public IReadOnlyCollection<ulong> CarrierItemIds => ((IGearTickHost)this).CarrierItemIds;

    /// <summary>The installed Proteus mods as the popup lists them.</summary>
    public List<PopupMod> PopupModsNow()
        => discovery.DiscoverAll()
            .Select(e => new PopupMod(e.ModDirectory, e.ModName, e.Enabled, e.Priority, GearBindingsView.MaterialPaths(e.Metadata)))
            .ToList();

    /// <summary>Capture one mod as it is now (the popup's ticks and Update).</summary>
    public ProteusModBinding? CaptureMod(string modDir)
    {
        var coll = penumbra.GetPlayerCollectionId();
        if (coll == null) return null;
        var entry = discovery.DiscoverAll().FirstOrDefault(e => string.Equals(e.ModDirectory, modDir, StringComparison.OrdinalIgnoreCase));
        return entry == null ? null : designs.CaptureMod(entry, coll.Value);
    }

    /// <summary>Bind or replace from the popup: while off only the store changes (D30).</summary>
    public void Bind(GearBinding binding)
    {
        GearBindingActions.Bind(engine, FeatureOn, tick.IsWorn(binding.Key), binding);
        log.Information("[Proteus] gear-binding: bound {0} ({1} mod(s){2})", engine.Describe(binding.Key),
            binding.Mods.Count, binding.SwitchOffOthers ? ", others off" : "");
    }

    /// <summary>Save the ticked mods' current state (D10): only while on and the piece is worn.</summary>
    public bool Update(GearKey key)
        => GearBindingActions.Update(engine, FeatureOn, tick.IsWorn(key), key, CaptureMod, DateTime.UtcNow);

    /// <summary>Apply the piece's binding now (D10): only while on and the piece is worn.</summary>
    public bool ApplyNow(GearKey key)
        => GearBindingActions.ApplyNow(engine, FeatureOn, tick.IsWorn(key), key);

    /// <summary>The worn pieces' colours are still being put back. Never without Glamourer, whose answer that waits for.</summary>
    internal bool Restoring => glamourer.IsAvailable && tick.Baselining;

    /// <summary>Whether <see cref="SetModInAll"/> would change a saved binding.</summary>
    internal bool BindAllChanges(ProteusModBinding record) => store.ModDiffers(record);

    /// <summary>Copy the bindings file as it is on disk aside. False when the copy failed.</summary>
    internal bool KeepBindAllCopy() => file.KeepBindAllCopy();

    /// <summary>Bind to All: put one mod's record into every gear binding that already brings it, and save, whether or not
    /// gear bindings are on. Writes nothing to Penumbra.</summary>
    internal BindAllPart SetModInAll(ProteusModBinding record)
    {
        var put = engine.RebindMod(record, live: FeatureOn);
        if (put.Count == 0) return new BindAllPart(0, true);
        bool saved = put.Changed ? file.SaveNow(store) : file.CatchUp(store);
        log.Information("[Proteus] bind to all: {0} put into {1} gear binding(s){2}", record.ModDirectory, put.Count,
            saved ? "" : "; not written to disk yet");
        return new BindAllPart(put.Count, saved);
    }

    /// <summary>Forget the binding; mod settings are left as they are.</summary>
    public void Unbind(GearKey key)
    {
        engine.Unbind(key);
        log.Information("[Proteus] gear-binding: unbound {0}", key);
    }

    // ── The colour editor and Mods tab ──────────────────────────────────────────

    /// <summary>The gear bag supplies this mod's look.</summary>
    public bool IsOverrideActiveFor(string modDir) => overrides.Governs(modDir);

    /// <summary>A worn piece's binding drives the mod's look, and no pinned preset is over it.</summary>
    public bool IsGearBindingDriven(string modDir) => overrides.Governs(modDir) && !presets.Overrides.Governs(modDir);

    /// <summary>The piece whose binding drives the mod's look, or null.</summary>
    public GearKey? PieceDriving(string modDir) => engine.BagOwnerOf(modDir);

    /// <summary>The piece whose binding drives this mod's colours, as the Bindings tab names it; null when none does.</summary>
    public string? PieceLabelDriving(string modDir)
        => PieceDriving(modDir) is { } key
            ? GearBindingsView.PieceLabel(key, store.Find(key)?.ItemName, Names,
                Localization.Strings.Common, Localization.Strings.GearBindings)
            : null;

    public OverlayOverrideBag Overrides => overrides;

    /// <summary>The mod was renamed in Penumbra: bindings, records and live overrides follow it.</summary>
    public void MoveMod(string oldDir, string newDir) => engine.MoveMod(oldDir, newDir);

    // ── The Penumbra port ───────────────────────────────────────────────────────

    private sealed class Port(GearBindingService s) : IGearBindingPort
    {
        public Guid? Collection() => s.penumbra.GetPlayerCollectionId();

        public IReadOnlyDictionary<string, ModSettingState>? PermanentSettings(Guid collection)
        {
            var all = s.penumbra.GetCollectionModSettings(collection, ignoreTemporary: true);
            if (all == null) return null;
            var result = new Dictionary<string, ModSettingState>(all.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (dir, m) in all) result[dir] = State(m);
            return result;
        }

        public ModSettingState? PermanentSetting(Guid collection, string mod)
        {
            var all = s.penumbra.GetCollectionModSettings(collection, ignoreTemporary: true);
            if (all == null) return null;
            return all.TryGetValue(mod, out var m) ? State(m) : ModSettingState.Unset;
        }

        private static ModSettingState State(PenumbraBridge.ModSettingsSnapshot m)
            => new(m.Enabled, m.Priority,
                ModSettingState.Groups(m.Options.Select(kv => new KeyValuePair<string, IReadOnlyList<string>>(kv.Key, kv.Value))),
                m.Inherited);

        public bool HeldTemporarily(Guid collection, string mod)
            => s.penumbra.GetCollectionModSettings(collection, ignoreTemporary: false) is { } all
               && all.TryGetValue(mod, out var m) && m.Temporary;

        public IReadOnlyList<string>? ProteusMods(bool strict = false)
        {
            var all = s.discovery.DiscoverAll(out bool complete);
            // Nothing found AND Penumbra didn't answer (its mod list failed): "not yet", never "no Proteus mods installed",
            // or every bound mod would be logged missing and the piece applied with no claims. One unreadable sidecar
            // among others doesn't hold gear bindings up, unless the caller is strict.
            return ProteusModsAnswer(all.Select(e => e.ModDirectory).ToList(), complete, strict);
        }

        public IReadOnlyCollection<string> ContentPublishing(IReadOnlyCollection<string> bound)
            => DesignBindingService.UnboundContentMods(bound.ToHashSet(StringComparer.OrdinalIgnoreCase),
                s.discovery.DiscoverAll(), stripImported: false);

        public IReadOnlyDictionary<string, HashSet<string>>? OptionCatalogue(string mod)
        {
            var entry = s.discovery.DiscoverAll()
                .FirstOrDefault(e => string.Equals(e.ModDirectory, mod, StringComparison.OrdinalIgnoreCase));
            return entry == null ? null : s.presets.ReadCatalogue(entry);
        }

        public PenumbraApiEc SetEnabled(Guid c, string mod, bool enabled) => s.penumbra.SetModEnabled(c, mod, enabled);
        public PenumbraApiEc SetPriority(Guid c, string mod, int priority) => s.penumbra.SetModPriority(c, mod, priority);
        public PenumbraApiEc SetOptions(Guid c, string mod, string group, IReadOnlyList<string> options)
            => s.penumbra.SetModOption(c, mod, group, options);
        public PenumbraApiEc SetInherited(Guid c, string mod) => s.penumbra.SetModInherited(c, mod);

        public bool UnpinPreset(string mod) => s.presets.AppliedIdFor(mod) != null && s.presets.ClearApplied(mod);

        public void Recomposite(string reason) => s.compositor.TriggerRecomposite(reason);

        // The rule a design restore spares unbound mods by, asked of this one mod.
        public bool ShipsContent(string mod)
            => DesignBindingService.UnboundContentMods([],
                s.discovery.DiscoverAll().Where(e => string.Equals(e.ModDirectory, mod, StringComparison.OrdinalIgnoreCase)).ToList(),
                stripImported: false).Count > 0;

        public void RedrawModels(string cause)
        {
            bool redraw = s.compositor.AutoRedrawOn;
            s.log.Information("[Proteus] {0}: these ship their own files{1}", cause,
                redraw ? "; redrawing" : "; a redraw is needed to show the change (auto redraw is off)");
            if (redraw) s.compositor.RedrawForChangedModel(cause);
        }

        public IDisposable SuppressModSettingEvents() => s.compositor.SuppressModSettingEvents();

        public IGearWriteObserver? Observer => s.observer;
    }

    /// <summary>Discovery's answer for the engine: null (unreadable, retry) when it found nothing and wasn't complete.</summary>
    internal static IReadOnlyList<string>? ProteusModsAnswer(IReadOnlyList<string> dirs, bool complete, bool strict = false)
        => !complete && (strict || dirs.Count == 0) ? null : dirs;

    // Installed by the harness (GearBindingService.Harness.cs); always null in builds without it.
    private IGearWriteObserver? observer = null;
}
