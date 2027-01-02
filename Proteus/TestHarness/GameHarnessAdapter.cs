using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.Textures;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using Newtonsoft.Json.Linq;
using Penumbra.Api.Enums;
using Proteus.Interop;
using Proteus.Services;

namespace Proteus.TestHarness;

/// <summary>Local-player redraws: how many, and when the last one came. Thread-safe.</summary>
internal sealed class RedrawCounter
{
    private long count;
    private long lastTicks;

    public void Note()
    {
        Interlocked.Exchange(ref lastTicks, DateTime.UtcNow.Ticks);
        Interlocked.Increment(ref count);
    }

    public long Count => Interlocked.Read(ref count);

    public DateTime? LastUtc => Interlocked.Read(ref lastTicks) is var t and > 0 ? new DateTime(t, DateTimeKind.Utc) : null;
}

/// <summary>
/// The harness's one door into the game: Dalamud, Penumbra, the compositor, auto refit and the Studio. Kept thin —
/// it reads and forwards; every decision lives in the tested core. UNVERIFIED in game until adversarial QA runs it.
/// </summary>
internal sealed class GameHarnessAdapter : IHarnessGame, IDisposable
{
    private readonly PenumbraBridge penumbra;
    private readonly GlamourerBridge glamourer;
    private readonly CompositorService compositor;
    private readonly AutoRefitWatcher autoRefit;
    private readonly ShaderUpgradeWatcher shaderUpgrade;
    private readonly VariantRepointWatcher variantRepoint;
    private readonly HairPortWatcher hairPort;
    private readonly IObjectTable objects;
    private readonly IClientState clientState;
    private readonly IFramework framework;
    private readonly ITextureProvider textures;
    private readonly ITextureReadbackProvider readback;
    private readonly Configuration config;
    private readonly UVRemapService uvRemap;
    private readonly Func<string, byte[]?> readGameFile;
    private readonly Action<string> onModChanged;
    private readonly IPluginLog log;
    private readonly LiveModelDump models;
    private readonly DesignBindingService designBindings;
    private readonly GearBindingService gearBindings;
    private readonly OverlayEditRouter editRouter;
    private readonly PresetService presets;
    private readonly SidecarDiscoveryService discovery;
    private readonly GlamourerApplyDesign applyDesign;
    private readonly PenumbraInstallMod installMod;
    private readonly GlamourerApplyState applyState;
    private readonly ICondition? condition;
    private readonly CharacterFreeze? freeze;
    private readonly IDataManager? data;
    private long designApplied;

    private readonly RedrawCounter redraws = new();
    private long nextNameSample;

    /// <summary>Where the once-a-second character-name sample goes while the harness listens.</summary>
    public SessionNames? NameSink { get; set; }

    public GameHarnessAdapter(PenumbraBridge penumbra, GlamourerBridge glamourer, CompositorService compositor,
                              AutoRefitWatcher autoRefit, ShaderUpgradeWatcher shaderUpgrade,
                              VariantRepointWatcher variantRepoint, HairPortWatcher hairPort,
                              IObjectTable objects, IClientState clientState, IFramework framework,
                              ITextureProvider textures, ITextureReadbackProvider readback, Configuration config,
                              UVRemapService uvRemap, Func<string, byte[]?> readGameFile, Action<string> onModChanged,
                              IPluginLog log, IDalamudPluginInterface pluginInterface, DesignBindingService designBindings,
                              OverlayEditRouter editRouter, PresetService presets, SidecarDiscoveryService discovery,
                              GearBindingService gearBindings,
                              IStudioHarness? studio = null, ICondition? condition = null, IDataManager? data = null,
                              CharacterFreeze? freeze = null)
    {
        Studio = studio;
        this.freeze = freeze;
        this.condition = condition;
        this.data = data;
        this.discovery = discovery;
        this.penumbra = penumbra;
        this.glamourer = glamourer;
        this.compositor = compositor;
        this.autoRefit = autoRefit;
        this.shaderUpgrade = shaderUpgrade;
        this.variantRepoint = variantRepoint;
        this.hairPort = hairPort;
        this.objects = objects;
        this.clientState = clientState;
        this.framework = framework;
        this.textures = textures;
        this.readback = readback;
        this.config = config;
        this.uvRemap = uvRemap;
        this.readGameFile = readGameFile;
        this.onModChanged = onModChanged;
        this.log = log;
        models = new LiveModelDump(objects);
        this.designBindings = designBindings;
        this.gearBindings = gearBindings;
        this.editRouter = editRouter;
        this.presets = presets;
        // Created here, not in GlamourerBridge: apply and state-write IPC never ship outside a harness build.
        applyDesign = new GlamourerApplyDesign(pluginInterface);
        installMod = new PenumbraInstallMod(pluginInterface);
        applyState = new GlamourerApplyState(pluginInterface);
        glamourer.LocalPlayerStateFinalized += OnStateFinalized;
        penumbra.LocalPlayerRedrawn += redraws.Note;
        framework.Update += OnUpdate;
    }

    /// <summary>Once a second, no IPC: the local character's name, for the log scrub.</summary>
    private void OnUpdate(IFramework _)
    {
        if (NameSink is not { } sink) return;
        long now = Environment.TickCount64;
        if (now < nextNameSample) return;
        nextNameSample = now + 1000;
        try { sink.Add(objects.LocalPlayer?.Name.TextValue, NameKind.Character); }
        catch (Exception) { /* mid-zone: next second */ }
    }

    public long RedrawCount => redraws.Count;

    public DateTime? LastRedrawUtc => redraws.LastUtc;

    public string ManagedModDir => SidecarDiscoveryService.ManagedModDir;

    public ShaderUpgradeWatcher.View ShaderUpgrade() => shaderUpgrade.Current;

    public (bool Enabled, string MaskGloss) SetShaderUpgrade(bool? enabled, string? maskGloss)
    {
        if (maskGloss != null && ShaderUpgradeWatcher.ParseGloss(maskGloss) is { } g) shaderUpgrade.Gloss = g;
        if (enabled is { } on) shaderUpgrade.SetEnabled(on);
        return (config.AutoUpgradeLegacyShaders, ShaderUpgradeWatcher.GlossName(shaderUpgrade.Gloss));
    }

    public bool StartShaderUpgradeRun(bool undoWorn, bool decline)
        => undoWorn ? shaderUpgrade.UndoWorn(decline) : shaderUpgrade.UpgradeWornNow();

    public VariantRepointWatcher.View VariantRepoint() => variantRepoint.Current;

    public bool SetVariantRepoint(bool enabled)
    {
        variantRepoint.SetEnabled(enabled);
        return config.AutoRepointVariants;
    }

    public bool VariantRepointBlocked() => variantRepoint.OthersBusy();

    public bool StartVariantRepointRun(bool undoWorn, bool decline)
        => undoWorn ? variantRepoint.UndoWorn(decline) : variantRepoint.RepointWornNow();

    public VariantRepointWatcher.ShowView ShowAccessories() => variantRepoint.ShowAccessoriesCurrent;

    public bool SetShowAccessories(bool enabled)
    {
        variantRepoint.SetShowAccessoriesEnabled(enabled);
        return config.AutoShowAccessories;
    }

    public bool StartShowAccessoriesRun(bool undoWorn, bool decline)
        => undoWorn ? variantRepoint.UndoShowAccessoriesWorn(decline) : variantRepoint.ShowAccessoriesWornNow();

    public VariantRepointWatcher.OldBiboView OldBiboSkin() => variantRepoint.OldBiboSkinCurrent;

    public bool SetOldBiboSkin(bool enabled)
    {
        variantRepoint.SetOldBiboSkinEnabled(enabled);
        return config.AutoOldBiboSkin;
    }

    public bool StartOldBiboSkinRun(bool undoWorn, bool decline)
        => undoWorn ? variantRepoint.UndoOldBiboSkinWorn(decline) : variantRepoint.FixOldBiboSkinWornNow();

    public HairPortInfo HairPort()
        => new(hairPort.Current, hairPort.Scan, hairPort.CheckOwed, config.AutoHairPort, config.EarlessMiqoteHair);

    public byte[]? ReadGameFile(string gamePath) => readGameFile(gamePath);

    public bool IsHairMod(string modRoot) => HairPortJob.IsHairMod(modRoot);

    public HealthInfo Health() => new(penumbra.IsAvailable, clientState.IsLoggedIn, config.PluginEnabled);

    public RawState State()
    {
        CharacterInfo? character = null;
        var (loaded, _) = models.LoadedModels();
        var resourceMap = penumbra.GetActivePlayerResourceMap();
        if (objects.LocalPlayer is ICharacter c && c.Customize is { Length: > 4 } cz)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (resourceMap != null) foreach (var gamePaths in resourceMap.Values) paths.UnionWith(gamePaths);
            foreach (var (_, file) in loaded) if (file != null) paths.Add(LiveCharacter.FilePath(file));
            string? code = DrawnModelPaths.DrawnRaceCodeFromModels(paths);
            character = new CharacterInfo(cz[0], cz[4], cz[1], cz[2], code == null ? null : "c" + code);
        }
        var view = autoRefit.Current;
        return new RawState(character, penumbra.GetPlayerCollectionId(), loaded, resourceMap, penumbra.GetModDirectory(),
                            compositor.Activity(), compositor.LastResult, compositor.LastRefresh,
                            new AutoRefitInfo(view, autoRefit.Activity()))
        {
            Gear = GearNow(),
            CollectionProbe = penumbra.ProbeDrawnCollection(),
        };
    }

    // ── equip and hold ──────────────────────────────────────────────────────

    public IReadOnlyDictionary<string, Worn>? GearNow()
        => objects.LocalPlayer == null ? null : HarnessGear.Parse(glamourer.GetObjectState(0));

    public bool PlayerPresent() => objects.LocalPlayer != null;

    public string? SetGear(string slot, ulong id, byte dye1, byte dye2)
        => glamourer.SetGearItem(slot, id, dye1, dye2) is { } ec
            ? ec == Glamourer.Api.Enums.GlamourerApiEc.Success ? null : ec.ToString()
            : "unavailable";

    public IReadOnlyCollection<string> CarrierSlots() => compositor.InjectedCarrierSlots;

    public ulong? RecordedCarrierItemId(string glamourerSlot) => compositor.RecordedCarrierItemId(glamourerSlot);

    public bool CarrierRetryPending() => compositor.CarrierRetryPending;

    public void ForgetCarrierRecord(string glamourerSlot) => compositor.ForgetCarrierRecord(glamourerSlot);

    public Guid? PlayerCollection() => penumbra.GetPlayerCollectionId();

    public PenumbraBridge.TemporaryHold? QueryHold(Guid collection, string modDir)
        => penumbra.QueryTemporaryModSettings(collection, modDir);

    public PenumbraBridge.SettingsRead ReadSettings(Guid collection, string modDir)
        => penumbra.ReadModSettings(collection, modDir);

    public string? SetHold(Guid collection, string modDir, bool enabled, int priority,
                           IReadOnlyDictionary<string, List<string>> options, string source, int key)
        => penumbra.SetTemporaryModSettings(collection, modDir, enabled, priority, options, source, key) is var ec
           && ec == PenumbraApiEc.Success ? null : ec.ToString();

    public string? ClearHold(Guid collection, string modDir)
        => penumbra.ClearTemporaryModSettings(collection, modDir) is var ec && ec == PenumbraApiEc.Success ? null : ec.ToString();

    public string SweepHolds(Guid collection, int key) => penumbra.RemoveAllTemporaryModSettings(collection, key).ToString();

    public void RequestRedraw() => compositor.RedrawForChangedModel("test harness");

    /// <summary>The Studio panel, in harness builds; its members run on the framework thread.</summary>
    public IStudioHarness? Studio { get; }

    public (IReadOnlyCollection<string> Collections, string? Character) NamesNow()
        => ((IReadOnlyCollection<string>?)penumbra.GetCollections()?.Values.ToList() ?? [],
            objects.LocalPlayer?.Name.TextValue);

    public ModList? Mods()
        => penumbra.GetAllMods() is { } mods && penumbra.GetModDirectory() is { } root ? new ModList(mods, root) : null;

    public PenumbraApiEc InstallMod(string pmpPath)
    {
        if (!penumbra.IsAvailable) return PenumbraApiEc.SystemDisposed;
        try { return installMod.Invoke(pmpPath); }
        catch (Exception ex) { log.Error(ex, "[Proteus] harness: Penumbra's InstallMod failed"); return PenumbraApiEc.UnknownError; }
    }

    public AutoRefitInfo AutoRefit() => new(autoRefit.Current, autoRefit.Activity());

    public bool IsLegacyFolder(string modRoot) => PenumbraModMeta.IsLegacyFolder(modRoot);

    public IReadOnlyList<(string Key, string Body)> OfferedKeys(string modRoot, ModList mods, IReadOnlyList<string> asked,
                                                                bool ends)
    {
        var (pieces, _, _) = SizeSetRefit.ReadPieces(modRoot, readGameFile, ends);
        // The body index only when a body without a table is asked for: a run of known bodies reads nothing more.
        IReadOnlyList<BodyModIndex.Entry> bodies = asked.Any(DerivedBodies.IsKey)
            ? autoRefit.Index.RefreshState(mods.Mods, mods.ModsRoot).List : [];
        return SizeSetRefit.Offered(SizeSetRefit.Basis(pieces, modRoot, readGameFile), SizeSetBatch.AskedListed(asked, bodies),
                                    excludeDir: System.IO.Path.GetFileName(modRoot.TrimEnd('\\', '/')), installed: bodies)
                           .Select(c => (c.Key, c.Body)).ToList();
    }

    public JobError? CheckMadeOn(ModList mods, string madeOn, string? size)
    {
        var body = autoRefit.Index.RefreshState(mods.Mods, mods.ModsRoot).List
                            .FirstOrDefault(b => string.Equals(b.Dir, madeOn, StringComparison.OrdinalIgnoreCase));
        if (body == null) return new JobError("made-on-not-a-body", $"{madeOn} is not an installed body mod");
        return size != null && SizeSetBatch.MadeOnSize(size, body, out var error, "madeOnSize") == null
            ? new JobError("made-on-size-unknown", error!) : null;
    }

    public IReadOnlySet<string> InstalledKeys(ModList mods, IReadOnlyList<string> asked)
    {
        var bodies = autoRefit.Index.RefreshState(mods.Mods, mods.ModsRoot).List;
        return SupportedBodies.Choices.Select(c => c.Key)
                              .Concat(asked.Where(DerivedBodies.IsKey).Distinct(StringComparer.Ordinal))
                              .Where(k => SupportedBodies.Installed(k, bodies))
                              .ToHashSet(StringComparer.Ordinal);
    }

    public RefitOptions Options(bool remake) => new(config.SizeSetYas, config.SizeSetEnds, config.SizeSetPiercings, remake,
                                                    config.SizeSetKeepHiddenSkin, config.SizeSetPubes);

    public SizeSetLaunch.Prepared PrepareSizeSet(string modRoot, IReadOnlyList<string> keys, RefitOptions options, ModList mods)
        => SizeSetLaunch.Prepare(mods.Mods, mods.ModsRoot, penumbra.ResolvePlayerPaths, modRoot, keys, options.Yas,
                                 options.Remake, options.Ends, options.Piercings, options.KeepHiddenSkin, options.MadeOn,
                                 SizeSetLaunch.RetiredBrushFolder(Plugin.PluginInterface.ConfigDirectory.FullName, modRoot),
                                 readGameFile, log, pubes: options.Pubes, madeOnSize: options.MadeOnSize);

    public Task<SizeSetLaunch.Outcome> RunSizeSet(SizeSetLaunch.Prepared prepared, Action<string> progress, Action afterChange,
                                                  Action<string> notReloaded, Action<Action> postToFramework, CancellationToken ct)
        => SizeSetLaunch.Start(prepared, autoRefit.Index, uvRemap, log, progress, afterChange, notReloaded, postToFramework, ct);

    public AfterChangeResult AfterModChange(string modDir)
    {
        compositor.ExpectOwnModEdit(modDir, "the test harness");
        bool reloaded = penumbra.ReloadModDirectory(modDir) == PenumbraApiEc.Success;
        long baseline = RedrawCount;
        compositor.RedrawForChangedModel("test harness");
        try { onModChanged(modDir); }
        catch (Exception e) { log.Warning(e, "[Proteus] test harness: the Studio could not refresh {0}", modDir); }
        return new AfterChangeResult(reloaded, true, baseline);
    }

    public uint ViewportId() => ImGui.GetMainViewport().ID;

    public async Task<RawFrame> CaptureRaw(uint viewportId, bool includeUi, CancellationToken ct)
    {
        // Disposed here, however the readback ends (a cancelled token included), rather than trusting the readback to.
        using var frame = await ViewportCapture.Take(textures, readback, viewportId, includeUi, ct).ConfigureAwait(false);
        return await frame.Read(null, ct).ConfigureAwait(false);
    }

    // ── design binding ──────────────────────────────────────────────────────

    public IReadOnlyDictionary<Guid, string>? Designs() => glamourer.IsAvailable ? glamourer.GetDesigns() : null;

    public JObject? DesignJson(Guid id) => glamourer.GetDesign(id);

    public JObject? GlamourerState() => objects.LocalPlayer == null ? null : glamourer.GetObjectState(0);

    public string? ApplyDesign(Guid id)
    {
        try
        {
            var ec = applyDesign.Invoke(id, 0, 0, ApplyFlagEx.DesignDefault);
            return ec == GlamourerApiEc.Success ? null : ec.ToString();
        }
        catch (Exception e)
        {
            log.Warning(e, "[Proteus] test harness: Glamourer's ApplyDesign failed");
            return "unavailable";
        }
    }

    public long DesignAppliedCount => Interlocked.Read(ref designApplied);

    public string? RestoreGlamourerState(JObject state, IReadOnlyCollection<string> skipSlots, bool skipGlasses)
    {
        var copy = (JObject)state.DeepClone();
        if (copy["Equipment"] is JObject equip)
            foreach (var slot in skipSlots)
                if (equip[slot] is JObject s) { s["Apply"] = false; s["ApplyStain"] = false; }
        if (skipGlasses && copy["Bonus"]?["Glasses"] is JObject g) g["Apply"] = false;

        designBindings.HarnessSuppressApplySignals();   // the restore raises DesignApplied: never read as an apply
        try
        {
            var ec = applyState.Invoke(copy, 0, 0, ApplyFlag.Once | ApplyFlag.Equipment | ApplyFlag.Customization);
            return ec == GlamourerApiEc.Success ? null : ec.ToString();
        }
        catch (Exception e)
        {
            log.Warning(e, "[Proteus] test harness: Glamourer's ApplyState failed");
            return "unavailable";
        }
    }

    public DesignBindingService.Carriers CarriersNow()
    {
        var glasses = compositor.InjectedGlassesItemId;
        return new DesignBindingService.Carriers(glasses, compositor.InjectedCarrierItemIds, compositor.InjectedCarrierSlots,
                                                 GlassesSlotOwned: glasses != null);
    }

    public long EchoMsLeft() => designBindings.HarnessEchoMsLeft();

    public void QuiesceBinding() => designBindings.HarnessQuiesce();

    public HarnessBindingView BindingView(string? mod, string? group, string? option) => designBindings.HarnessView(mod, group, option);

    public IReadOnlyList<string>? DesignFields(Guid id) => designBindings.HarnessDesignFields(id);

    public bool IsBound(Guid id) => designBindings.HarnessIsBound(id);

    public bool PresetsPinned() => presets.Overrides.Active;

    public BindingEditState EditState(string modDir)
        => new(config.PluginEnabled && config.DesignBindingEnabled, designBindings.ActiveDesignId != null,
               designBindings.IsOverrideActiveFor(modDir), editRouter.IsPresetDriven(modDir),
               editRouter.IsGearBindingDriven(modDir));

    // ── gear bindings (D16) ─────────────────────────────────────────────────

    public object GearBindingView(bool names, Func<string, string> scrub)
        => gearBindings.Harness.View(names, scrub, gearBindings.HarnessItemName);

    public bool GearBindingSet(bool enabled) => gearBindings.Harness.SetOverride(enabled);
    public bool? GearBindingOverride => gearBindings.Harness.Override;
    public int GearBindingSessionCount => gearBindings.Harness.SessionBindings;
    public bool GearBindingRecordsEquips => gearBindings.Harness.RecordsEquips;

    public GearHarnessResult GearBindingBind(string slot, ulong item, IReadOnlyList<string> mods, bool switchOffOthers)
        => gearBindings.HarnessBind(new GearKey(slot, item), mods, switchOffOthers);

    public GearHarnessResult GearBindingUnbind(string slot, ulong? wornItem) => gearBindings.Harness.UnbindSlot(slot, wornItem);

    public bool GearBindingPending => gearBindings.Harness.Pending;
    public bool GearBindingHarnessState => gearBindings.Harness.State;
    public bool GearBindingHeld => gearBindings.Harness.Held;
    public GearQuiesceReport GearBindingQuiesce() => gearBindings.Harness.Quiesce();
    public void GearBindingRelease(bool putBackCompleted) => gearBindings.HarnessRelease(putBackCompleted);
    public void GearBindingEndHarness() => gearBindings.HarnessEnd();
    public IGearWriteObserver? GearWriteObserver { set => gearBindings.HarnessObserver = value; }

    public List<ColorTableRowPreset>? LiveRows(string modDir, string? group, string? option)
        => editRouter.PeekOverrideRows(modDir, group, option);

    public bool SetLiveRows(string modDir, string? group, string? option, List<ColorTableRowPreset> rows)
    {
        if (!editRouter.SetOverrideRows(modDir, group, option, rows)) return false;
        compositor.TriggerRecomposite("test harness: binding edit");
        return true;
    }

    public bool ClearLiveOption(string modDir, string? group, string? option)
    {
        if (!editRouter.ClearOptionOverride(modDir, group, option)) return false;
        compositor.TriggerRecomposite("test harness: binding clear");
        return true;
    }

    public HarnessLiveSnapshot LiveSnapshot() => designBindings.HarnessSnapshotLive();

    public void RestoreLive(HarnessLiveSnapshot snapshot) => designBindings.HarnessRestoreLive(snapshot);

    public IReadOnlySet<string> ProteusDirs() => designBindings.HarnessProteusDirs();

    public IReadOnlyDictionary<string, PermanentSetting>? PermanentSettings(Guid collection)
    {
        if (penumbra.GetCollectionModSettings(collection, ignoreTemporary: true) is not { } all) return null;
        return all.ToDictionary(kv => kv.Key,
            // An inherited mod keeps the values it inherits (a partial write starts from them), with Own false.
            kv => new PermanentSetting(kv.Value.Enabled, kv.Value.Priority, kv.Value.Options, Own: !kv.Value.Inherited),
            StringComparer.OrdinalIgnoreCase);
    }

    public string? WritePermanent(Guid collection, string modDir, PermanentSetting setting)
    {
        var codes = new List<PenumbraApiEc>();
        using (compositor.SuppressModSettingEvents())
        {
            if (!setting.Own)
                codes.Add(penumbra.SetModInherited(collection, modDir));   // back to no setting of its own
            else
            {
                codes.Add(penumbra.SetModEnabled(collection, modDir, setting.Enabled));
                codes.Add(penumbra.SetModPriority(collection, modDir, setting.Priority));
                foreach (var (group, options) in setting.Options)
                    codes.Add(penumbra.SetModOption(collection, modDir, group, options));
            }
        }
        var bad = codes.Where(ec => ec is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged)).ToList();
        // Also when only some were written: the batch's own events were held back, so nothing else would ask.
        if (bad.Count == 0 || codes.Contains(PenumbraApiEc.Success))
            compositor.TriggerRecomposite("test harness: permanent mod setting");
        return bad.Count == 0 ? null : bad[0].ToString();
    }

    public bool CompositorIdle() => CompositorPhase.Of(compositor.Activity()) == "idle";

    public IReadOnlyList<string> AutoWritersOn()
    {
        var on = new List<string>();
        // The effective switch: the harness's session override counts.
        if (autoRefit.EffectivelyEnabled) on.Add("auto refit");
        if (config.AutoUpgradeLegacyShaders) on.Add("gear shader upgrade");
        if (config.AutoRepointVariants) on.Add("Gear variants");
        if (config.AutoOldBiboSkin) on.Add("old Bibo skin");
        if (config.AutoShowAccessories) on.Add("show accessories");
        if (config.AutoHairPort) on.Add("auto hair port");
        if (config.AutoHatCompat) on.Add("auto hat compat");
        return on;
    }

    // ── idle disk I/O checks ────────────────────────────────────────────────

    public (bool Latched, int Step, long NextDueInMs) Boot() => compositor.HarnessBootState();

    public void RearmBoot() => compositor.HarnessRearmBoot();

    public IReadOnlyList<(Guid Id, bool Player)>? Collections()
    {
        if (penumbra.GetCollections() is not { } all) return null;
        var player = penumbra.GetPlayerCollectionId();
        return all.Keys.Select(id => (id, id == player)).ToList();
    }

    public (bool Config, bool? Override, bool Effective) AutoRefitEnabled()
        => (config.AutoRefitEnabled, autoRefit.HarnessOverride, autoRefit.EffectivelyEnabled);

    public void SetAutoRefitOverride(bool? enabled) => autoRefit.HarnessOverride = enabled;

    public IReadOnlyList<string> TakeRefitsWhileOverridden() => autoRefit.HarnessTakeRefitsWhileOverridden();

    public bool CanRunAutoRefitNow()
        => autoRefit.EffectivelyEnabled && !AutoRefit().Busy
           && PlayerCollection() is { } coll
           && config.AutoRefitByCollection.TryGetValue(coll.ToString("D"), out var pref) && pref.HasAnyBody();

    public bool IsWornFrom(string modRoot)
    {
        string? modsRoot = penumbra.GetModDirectory();
        var models = penumbra.GetActivePlayerModelPaths();
        if (modsRoot == null || models == null) return false;
        string want = System.IO.Path.GetFullPath(modRoot).TrimEnd(System.IO.Path.DirectorySeparatorChar);
        foreach (var (_, gamePath) in DrawnModelPaths.EquippedPartModelsFromModels(models)
                                                    .Concat(DrawnModelPaths.EquippedAccessoryGarmentModelsFromModels(models)))
            if (penumbra.ResolvePlayer(gamePath) is { } resolved && System.IO.Path.IsPathRooted(resolved)
                && HatCompatService.InMods(resolved, modsRoot, out string root, out _)
                && string.Equals(System.IO.Path.GetFullPath(root).TrimEnd(System.IO.Path.DirectorySeparatorChar), want, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public IReadOnlyList<(string Slot, string GamePath, string Outcome)>? RunAutoRefitNowFor(string modRoot)
        => autoRefit.RunNowFor(modRoot);

    public bool RunAutoRefitUndoFor(string modRoot, string? slot) => autoRefit.RunUndoFor(modRoot, slot);

    public bool IsMadeByProteus(string modRoot) => RefitModService.IsMadeByProteus(modRoot);

    public string? AutoRefitPreferenceJson(Guid collection)
    {
        try
        {
            return config.AutoRefitByCollection.TryGetValue(collection.ToString("D"), out var pref)
                ? Newtonsoft.Json.JsonConvert.SerializeObject(pref, ConfigJson.Settings)
                : "";
        }
        catch (Exception e)
        {
            log.Warning(e, "[Proteus] test harness: the auto refit preference could not be read");
            return null;
        }
    }

    public bool RestoreAutoRefitPreference(Guid collection, string json)
    {
        try
        {
            string key = collection.ToString("D");
            if (json.Length == 0) config.AutoRefitByCollection.Remove(key);
            else if (ConfigJson.Read<AutoRefitPreference>(json) is { } pref)
                config.AutoRefitByCollection[key] = pref;
            else return false;
            config.Save();
            return true;
        }
        catch (Exception e)
        {
            log.Warning(e, "[Proteus] test harness: the auto refit preference could not be put back");
            return false;
        }
    }

    public (bool Config, bool? Override, bool Effective) AutoRefitPubes()
        => (config.AutoRefitPubes, autoRefit.HarnessPubesOverride, autoRefit.CarryPubesNow);

    public void SetAutoRefitPubesOverride(bool? pubes) => autoRefit.HarnessPubesOverride = pubes;

    public (bool Built, bool Stale, bool Refreshing, long Generation) BodyIndex() => autoRefit.HarnessBodyIndexState();

    public (long WindowAgeMs, IReadOnlyDictionary<string, long> Counts)? Io() => compositor.Io?.Snapshot();

    public OverlayEntry? DiscoverEntry(string modDir)
        => discovery.DiscoverAll().FirstOrDefault(e => string.Equals(e.ModDirectory, modDir, StringComparison.OrdinalIgnoreCase));

    public bool SaveSidecar(OverlayEntry entry) => discovery.SaveMetadata(entry);

    public bool HasStaged(string modDir) => discovery.HarnessHasStaged(modDir);

    public void ForgetSidecar(string modDir) => discovery.Forget(modDir);

    public void Recomposite(string reason) => compositor.TriggerRecomposite(reason);

    public string ManagedOutputDir() => compositor.ManagedOutputDir;

    public bool ArmShellFault(string shell, string slot, string until) => compositor.HarnessArmShellFault(shell, slot, until);

    public bool ClearShellFault() => compositor.HarnessClearShellFault();

    public (bool Config, bool? Override, bool Effective) AutoRedrawEnabled()
        => (config.AutoRedraw, compositor.HarnessAutoRedrawOverride, compositor.AutoRedrawOn);

    public void SetAutoRedrawOverride(bool? enabled) => compositor.HarnessAutoRedrawOverride = enabled;

    public (bool Setting, bool? Override) FreezeSetting() => (config.StudioFreezeCharacter, freeze?.SessionOverride);

    public void SetFreezeOverride(bool? enabled)
    {
        if (freeze != null) freeze.SessionOverride = enabled;
    }

    public object RecoveryState() => compositor.HarnessRecoveryState();

    public IReadOnlyList<Services.Matcap.ShellMatcapOutcome> ShellMatcaps() => compositor.LastShellMatcaps;

    // ── poses and the camera (knee standoff QA): typed ClientStructs members only, no raw offsets ──

    public unsafe EmoteNow? EmoteState()
    {
        // The local character's game object: Mode (CharacterModes) and its EmoteController's current emote row.
        var player = objects.LocalPlayer;
        if (player == null) return null;
        var chara = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address;
        if (chara == null) return null;
        return new EmoteNow(chara->Mode.ToString(), chara->EmoteController.EmoteId);
    }

    public string? EmoteBlocked()
    {
        if (condition == null) return "conditions-unreadable";
        foreach (var (flag, name) in EmoteBlockers)
            if (condition[flag]) return name;
        return null;
    }

    private static readonly (Dalamud.Game.ClientState.Conditions.ConditionFlag Flag, string Name)[] EmoteBlockers =
    [
        (Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat, "InCombat"),
        (Dalamud.Game.ClientState.Conditions.ConditionFlag.BoundByDuty, "BoundByDuty"),
        (Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounted, "Mounted"),
        (Dalamud.Game.ClientState.Conditions.ConditionFlag.Casting, "Casting"),
        (Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied, "Occupied"),
        (Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene, "WatchingCutscene"),
        (Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInCutSceneEvent, "OccupiedInCutSceneEvent"),
    ];

    public IReadOnlyDictionary<ushort, string>? EmoteRows(IEnumerable<ushort> ids)
    {
        try
        {
            var sheet = data?.GetExcelSheet<Lumina.Excel.Sheets.Emote>();
            if (sheet == null) return null;
            var rows = new Dictionary<ushort, string>();
            foreach (var id in ids)
            {
                if (sheet.GetRowOrDefault(id) is not { } row || row.TextCommand.ValueNullable is not { } t) continue;
                // Every form the row answers to: "Sit" is /lounge with /sit as its alias.
                rows[id] = HarnessPose.JoinCommands(t.Command.ExtractText(), t.ShortCommand.ExtractText(),
                                                    t.Alias.ExtractText(), t.ShortAlias.ExtractText());
            }
            return rows;
        }
        catch (Exception e)
        {
            log.Warning(e, "[Proteus] test harness: reading the Emote sheet failed");
            return null;
        }
    }

    public unsafe bool CanUseEmote(ushort id)
    {
        // AgentEmote's own check (unlocked and usable here), the one the emote window uses.
        var agent = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentEmote.Instance();
        return agent != null && agent->CanUseEmote(id);
    }

    public unsafe bool PlayEmote(ushort id)
    {
        // As the emote window plays it: untargeted, not added to the history.
        var agent = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentEmote.Instance();
        if (agent == null) return false;
        agent->ExecuteEmote(id, null, false, false);
        return true;
    }

    public unsafe CameraNow? Camera()
    {
        if (clientState.IsGPosing) return null;
        if (condition != null && (condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene]
                                  || condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInCutSceneEvent])) return null;
        var manager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager.Instance();
        if (manager == null) return null;
        var camera = manager->GetActiveCamera();
        if (camera == null) return null;
        return new CameraNow(camera->DirH, camera->DirV, camera->Distance, camera->MinDistance, camera->MaxDistance,
                             camera->DirVMin, camera->DirVMax);
    }

    public unsafe bool SetCamera(CameraPose pose)
    {
        var manager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager.Instance();
        if (manager == null) return false;
        var camera = manager->GetActiveCamera();
        if (camera == null) return false;
        camera->DirH = pose.DirH;
        camera->DirV = pose.DirV;
        // Both: the game eases Distance toward InterpDistance, so writing one alone is undone by the next frame.
        camera->Distance = pose.Distance;
        camera->InterpDistance = pose.Distance;
        return true;
    }

    public float? PlayerRotation() => objects.LocalPlayer?.Rotation;

    public (int Bones, int Models)? PoseDump(string dir)
    {
        if (data == null) return null;
        var r = LivePoseDump.DumpCounted(objects, penumbra, data, log, dir, logFolder: false);
        return r.Written ? (r.Bones, r.Models) : null;
    }

    private void OnStateFinalized(StateFinalizationType type)
    {
        if (type == StateFinalizationType.DesignApplied) Interlocked.Increment(ref designApplied);
    }

    public void Dispose()
    {
        glamourer.LocalPlayerStateFinalized -= OnStateFinalized;
        penumbra.LocalPlayerRedrawn -= redraws.Note;
        framework.Update -= OnUpdate;
        NameSink = null;
    }
}
