using System;
using System.Collections.Generic;
using System.Linq;
using CheapLoc;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Proteus.Gui;
using Proteus.Interop;
using Proteus.Services;
using Proteus.Services.ActorHost;

namespace Proteus;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] public static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] public static IPluginLog Log { get; private set; } = null!;
    [PluginService] public static IFramework Framework { get; private set; } = null!;
    [PluginService] public static IDataManager DataManager { get; private set; } = null!;
    [PluginService] public static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] public static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] public static IClientState ClientState { get; private set; } = null!;
    [PluginService] public static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] public static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] public static IReliableFileStorage ReliableStorage { get; private set; } = null!;

    /// <summary>Which conditions the character is in: the character freeze lets go while busy, and the QA test
    /// harness's emote route refuses an emote under some.</summary>
    [PluginService] public static ICondition Condition { get; private set; } = null!;
#if PROTEUS_TEST_HARNESS
    /// <summary>The QA test harness's screenshot readback (dev builds only).</summary>
    [PluginService] public static ITextureReadbackProvider TextureReadback { get; private set; } = null!;
#endif

    /// <summary>Hand-maintained; bump it for in-game testing. <see cref="BuildStamp"/> is the one that can't go stale.</summary>
    public const int BuildNumber = 1602;   // actor-host: original Skin+Gear composite paths and live binding-set watch

    /// <summary>
    /// Which set of release notes is current. Raise it when a release has something new to say: the window
    /// then opens once more for everyone whose <see cref="Configuration.WhatsNewShown"/> is below it.
    /// </summary>
    public const int CurrentWhatsNew = 5;

    /// <summary>
    /// When this assembly was compiled, as MM-dd HH:mm:ss, baked in by the csproj: Dalamud loads plugins from a stream,
    /// so there is no DLL path to stat. The value to trust for "did my rebuild load?".
    /// </summary>
    public static string BuildStamp { get; } =
        System.Reflection.Assembly.GetExecutingAssembly()
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "BuildStamp")?.Value ?? "?";

    private const string CommandName = "/proteus";

    private readonly Configuration config;
    private readonly PenumbraBridge penumbra;
    private readonly GlamourerBridge glamourer;
    private readonly TextureLoader textureLoader;
    private readonly SidecarDiscoveryService discovery;
    private readonly UVRemapService uvRemap;
    private readonly UVMapDownloadService uvMapDl;
    private readonly UvMapsCoordinator uvMaps;
    private readonly DefaultEffectsDownloadService effectsDl;
    /// <summary>Proteus's own matcaps: constructed here, but only fetched when the Studio's Matcaps pane is first shown.</summary>
    private readonly DefaultMatcapsDownloadService matcapPackDl;
    private readonly CompositorService compositor;
    private volatile bool _disposed;
    private readonly DesignBindingService designBindings;
    private readonly GlamourerDesignWatcher designWatcher;
    private readonly PresetService presets;
    private readonly GearBindingService gearBindings;
    private readonly ActorScopeProbe actorScopeProbe;
    private readonly ActorMarkerExperiment actorMarker;
    private readonly ActorHostPreflight actorHostPreflight;
    private readonly ActorHostComposer actorHostComposer;
    private readonly ActorHostPublisher actorHostPublisher;
    private readonly ActorHostAutoManager actorHostAutoManager;
    private readonly OverlayEditRouter editRouter;
    private readonly WindowSystem windowSystem;
    private readonly StatusWindow statusWindow;
    private readonly Gui.WhatsNewWindow whatsNewWindow;
    private readonly IpcProvider ipcProvider;
    private readonly SphereMapPreview spherePreview;
    private readonly TilePreview tilePreview;
    private readonly Gui.PartViewport partViewport;
    private readonly Gui.PartsPanel partsPanel;
    private readonly CharacterFreeze characterFreeze;
    private readonly HatCompatWatcher hatCompat;
    private readonly HairPortWatcher hairPort;
    private readonly ShaderUpgradeWatcher shaderUpgrade;
    private readonly VariantRepointWatcher variantRepoint;
    private readonly PlayerSettingsFilter settingsFilter;
    private readonly IoCounters ioCounters;
    private readonly AutoRefitWatcher autoRefit;
    private readonly ModMoveService modMoves;
    private readonly Gui.ProteusFonts fonts;
    private readonly Localization.LocSetup loc;
    private readonly ColorTableHighlighter highlighter;
    private readonly SkinDiffuseGlow skinGlow;
    private readonly ShellNormalGhost shellGhost;
    private readonly ShellColorsetApplier shellColorset;
    private readonly SceneLightService sceneLight;
    private readonly ShellCoverageFade shellCoverageFade;
    private readonly Gui.LiveMeshOverlay liveMesh;
    private readonly Gui.LiveBrush liveBrush;
#if PROTEUS_TEST_HARNESS
    /// <summary>The QA test harness (docs/agent-rules/adversarial-qa.md): compiled into local builds only, off until
    /// <c>/proteus harness on</c>.</summary>
    private readonly TestHarness.HarnessHost harness;
#endif

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IPluginLog log,
        IFramework framework)
    {
        // FIRST, before anything that can put a string on screen or in chat: an early call silently renders English.
        loc = new Localization.LocSetup(pluginInterface);

        // Every service logs through this, so Copy Logs can record all levels; Log is re-pointed for the static users.
        var capture = new CapturingPluginLog(log);
        log = capture;
        Log = capture;

        config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        config.Initialize(pluginInterface);
        // From here on a save from a worker is written on the framework thread, a quarter second later: a burst of
        // body-mod classifications is then a few writes, not one a frame.
        // The text is made on the framework thread inside the gate; the disk write goes through Dalamud's reliable storage
        // (same file and container as SavePluginConfig, under its lock) off the framework thread. Unload writes last.
        var configPath = pluginInterface.ConfigFile.FullName;
        config.AttachSaver(new ConfigSaveScheduler(config.Gate,
                                                   () => ConfigJson.Serialize(config),
                                                   json => ReliableStorage.WriteAllTextAsync(configPath, json),
                                                   () => pluginInterface.SavePluginConfig(config),
                                                   () => framework.IsInFrameworkUpdateThread,
                                                   a => _ = framework.RunOnTick(a, TimeSpan.FromMilliseconds(250)),
                                                   log));
        // M6 UI consolidation: the old "Actor publish" and "Take over local player (P2)" checkboxes are merged into the
        // single unified ActorHostAutoPublish switch. Migrate existing preferences once: old P2 ON implies unified ON;
        // both ON stays ON; the retired flag is cleared.
        var migratedUi = false;
        if (config.ActorHostTakeOverLocal)
        {
            config.ActorHostAutoPublish = true;
            config.ActorHostTakeOverLocal = false;
            migratedUi = true;
        }
        if (migratedUi) config.Save();

        Interop.Ipc.IpcLog.Attach(log);
        penumbra = new PenumbraBridge(pluginInterface, log, framework, ObjectTable);
        glamourer = new GlamourerBridge(pluginInterface, ObjectTable, log);
        textureLoader = new TextureLoader(DataManager, log)
        {
            DecodeCacheBudgetBytes = Math.Max(256, config.DecodeCacheBudgetMb) * 1024L * 1024,
        };
        // Data lives in ConfigDirectory, which survives updates (the assembly folder is per version); the assembly
        // directory is passed only so an older install's copies can be reclaimed.
        var dataDir     = pluginInterface.ConfigDirectory.FullName;
        var assemblyDir = pluginInterface.AssemblyLocation.DirectoryName;

        effectsDl = new DefaultEffectsDownloadService(log, dataDir, assemblyDir);
        matcapPackDl = new DefaultMatcapsDownloadService(log, dataDir);
        discovery = new SidecarDiscoveryService(penumbra, log)
        {
            DefaultEffectsDir = effectsDl.EffectsDir,
            AssemblyDir       = assemblyDir,
        };
        // Order is load-bearing: discovery subscribes to the bridge's mod events before anything else does, so its cache
        // forgets a changed mod before any other handler of the same event discovers (IdleDiskIoWiringTests).
        ioCounters = new IoCounters(line => log.Debug(line));
        discovery.Io = ioCounters;
        discovery.AttachTo(penumbra);
        // Seed the global effects library with the starter set. No-ops until Penumbra's mod directory resolves;
        // OnPenumbraReady and each finished starter download call it again.
        discovery.SeedDefaultEffects();
        effectsDl.EnsureAsync(onProgress: () => { if (!_disposed) discovery.SeedDefaultEffects(); });
        uvRemap = new UVRemapService(log, dataDir);
        // Nothing may read a UV map before this: the download service swaps an upgraded men's pair into place as it is
        // made, and a map read (or cached) first would be the old one, or a file mid-move.
        uvMapDl = new UVMapDownloadService(log, dataDir, assemblyDir);
        compositor = new CompositorService(penumbra, glamourer, discovery, textureLoader, config, log, uvRemap)
        {
            Io = ioCounters,
        };

        // Subscribed before the first download starts, so its arrival is never missed.
        uvMaps = new UvMapsCoordinator(uvRemap, uvMapDl,
            () => !_disposed && config.PluginEnabled && penumbra.IsAvailable,
            () => compositor.TriggerRecomposite("uvmaps-downloaded"));
        uvMapDl.EnsureMapsAsync();
        designBindings = new DesignBindingService(penumbra, glamourer, discovery, compositor, config, pluginInterface, framework, log);
        // Told to the bridge too: GetDesign's on-disk fallback must read the same folder as the watcher.
        glamourer.DesignsDirectoryOverride = config.GlamourerDesignDirOverride;
        designWatcher = new GlamourerDesignWatcher(designBindings, glamourer.EffectiveDesignsDirectory, log);

        // After the bindings, which presets capture through (CaptureMod); the reverse link is an event to avoid a construction cycle.
        presets = new PresetService(penumbra, discovery, compositor, designBindings, pluginInterface, log);
        designBindings.PresetsSuperseded += presets.ClearAllApplied;
        // After the presets, which a gear binding's write unpins; a bound design's takeover stands it down (an event).
        gearBindings = new GearBindingService(penumbra, glamourer, discovery, compositor, designBindings, presets, config,
                                              pluginInterface, framework, log);
        actorScopeProbe = new ActorScopeProbe(ObjectTable, penumbra, glamourer, discovery, gearBindings);
        actorMarker = new ActorMarkerExperiment(ObjectTable, penumbra, glamourer, textureLoader, gearBindings, log);
        actorHostPreflight = new ActorHostPreflight(ObjectTable, penumbra, glamourer, gearBindings, discovery, config);
        actorHostComposer = new ActorHostComposer(penumbra, textureLoader, discovery, uvRemap, config, log, compositor);
        actorHostPublisher = new ActorHostPublisher(ObjectTable, penumbra, actorHostPreflight, actorHostComposer, log, glamourer,
            gearBindings);
        actorHostAutoManager = new ActorHostAutoManager(ObjectTable, penumbra, glamourer, gearBindings, actorHostPreflight,
            actorHostPublisher, compositor, config, log);
        editRouter = new OverlayEditRouter(presets, designBindings, gearBindings);

        // Proteus's public IPC (docs/contrib-clean-room-spec.md §2, §3).
        ipcProvider = new IpcProvider(pluginInterface, compositor, discovery, config, log);

        // Sphere-map thumbnails for the colour table editor.
        spherePreview = new SphereMapPreview(TextureProvider, log);
        Gui.ColorTableEditor.Spheres = spherePreview;
        tilePreview = new TilePreview(TextureProvider, log);
        Gui.ColorTableEditor.Tiles = tilePreview;

        // Display typography (the game's Jupiter); the atlas builds asynchronously and falls back to the default font.
        fonts = new Gui.ProteusFonts(pluginInterface);
        Gui.ProteusStyle.Fonts = fonts;

        // Glow-effect thumbnails (loaded per-file, cached by Dalamud's texture provider).
        Gui.ColorTableEditor.EffectThumbs = new Gui.EffectPreview(TextureProvider);

        // Ghosts the gear shells stacked above a highlighted layer so an occluded colorset Glow shows through; driven by both highlighters below.
        shellGhost = new ShellNormalGhost(Framework, ObjectTable, textureLoader, Log);

        // Live colorset "glow / target" highlighter (framework-thread material editing).
        highlighter = new ColorTableHighlighter(Framework, ObjectTable) { Ghost = shellGhost };
        Gui.ColorTableEditor.Highlighter = highlighter;
        compositor.Highlighter = highlighter;   // so a recomposite (shell may rebuild) clears a stale glow

        // Live skin (body diffuse) glow via render-material texture rebind.
        skinGlow = new SkinDiffuseGlow(Framework, ObjectTable, textureLoader, Log) { Ghost = shellGhost };
        Gui.ColorTableEditor.SkinGlow = skinGlow;

        // How lit the wearer actually is, for light-sensitive glow: the zone's placed lights plus a sky term outdoors.
        sceneLight = new SceneLightService(Framework, ObjectTable, config, Log);
        Gui.StatusWindow.SceneLight = sceneLight;

        // Re-asserts each shell's colorset onto the live material after the game rebuilds it, and scales a light-sensitive
        // row's emissive. Takes the highlighter so it leaves a glow-highlighted slot alone.
        shellColorset = new ShellColorsetApplier(Framework, ObjectTable, highlighter, sceneLight, config)
        {
            // Read through the compositor rather than a snapshot, which would go stale on the next composite.
            LightFor = compositor.GetShellLight,
        };

        // A dark-only glow's hiding row fades its coverage (the shell normal's blue) with its glow.
        shellCoverageFade = new ShellCoverageFade(Framework, ObjectTable, sceneLight, textureLoader, config, Log)
        {
            LightFor = compositor.GetShellLight,
            // Skips the whole per-frame character walk when nothing asks for a fade.
            AnyLight = () => compositor.AnyShellLight,
            // Both swap the shell normal's Texture** slot, so the fade stands aside while the ghost holds one.
            Ghost = shellGhost,
        };

        // Body catalogue for imports and the Create tab: probes the game data for the human bodies that exist.
        var bodyCatalog = new BodyMaterialCatalog(DataManager.FileExists);
        var modCreation = new ModCreationService(penumbra, compositor, config, textureLoader, bodyCatalog, log);
        var onionImport = new OnionImportService(
            penumbra, compositor, modCreation, textureLoader, bodyCatalog, config, log);
        var contentImport = new ContentImportService(penumbra, compositor, log);
        // Atramentum Luminis .ttmp2 glow-tattoo packs.
        var luminisImport = new LuminisImportService(
            penumbra, compositor, modCreation, textureLoader, bodyCatalog, log);
        // Emissive-skin .pmp packs; shares the body catalogue.
        var emissiveImport = new EmissiveSkinImportService(
            penumbra, compositor, modCreation, textureLoader, bodyCatalog, log);
        // Loose eye-texture zips. Its own catalogue: faces are not shared between races the way bodies are.
        var irisCatalog = new IrisMaterialCatalog(DataManager.FileExists);
        var eyeImport = new EyeImportService(penumbra, compositor, textureLoader, irisCatalog, log);
        var modExport = new ModExportService(penumbra, log);

        // The clickable model view, and the panel that turns a mod's geometry into on/off switches.
        partViewport = new Gui.PartViewport(TextureProvider, log);
        liveBrush = new Gui.LiveBrush(ObjectTable, DataManager, penumbra, log);
        // Holds the character still while a Studio tool works on it; lets go by itself when the Studio stops asking.
        characterFreeze = new CharacterFreeze(framework, ObjectTable, ClientState, Condition,
                                              () => config.StudioFreezeCharacter, log);
        partsPanel = new Gui.PartsPanel(penumbra, compositor, partViewport, liveBrush, textureLoader, uvRemap,
                                        config, characterFreeze, log);

        // A service, not part of the panel: it subscribes to the hairstyle change so it works with the window shut.
        hatCompat = new HatCompatWatcher(compositor, penumbra, glamourer, config, log);
        // The same: a hair mod made for another race is fitted when it is put on, window shut or open.
        hairPort = new HairPortWatcher(compositor, penumbra, glamourer, config, log);

        // The same: gear put on is refitted onto the collection's body whether or not any window is open.
        autoRefit = new AutoRefitWatcher(compositor, penumbra, glamourer, designBindings, uvRemap,
                                         path => textureLoader.LoadRawFile(null, path), config, log, dataDir)
        {
            Io = ioCounters,
        };
        partsPanel.UseBodyIndex(autoRefit.Index);
        // The matcap libraries among the installed mods, cached under the config folder across sessions.
        partsPanel.UseMatcapIndex(new Services.Matcap.MatcapIndex(dataDir));
        partsPanel.UseMatcapPack(matcapPackDl);
        compositor.UseMatcapPack(matcapPackDl);

        // The same: old gear is moved to Dawntrail's shader in its own mod as it is put on, window shut or open.
        // Both see only the setting changes that can reach what the player wears, not sync plugins' collections.
        settingsFilter = PlayerSettingsFilter.Attach(penumbra);
        // The Studio clears switches deleted in Penumbra once the open mod's edits settle.
        settingsFilter.Passed += partsPanel.NoteModSettingPassed;
        shaderUpgrade = new ShaderUpgradeWatcher(compositor, penumbra, glamourer, autoRefit, textureLoader, config, log,
                                                 settingsFilter)
        {
            Io = ioCounters,
        };

        // The same: a piece worn in a variant its mod does not dress has its variants pointed at the mod's material.
        variantRepoint = new VariantRepointWatcher(compositor, penumbra, glamourer, autoRefit, shaderUpgrade,
                                                   path => textureLoader.LoadRawFile(null, path), config, log,
                                                   settingsFilter, uvRemap)
        {
            Io = ioCounters,
        };

        // A mod renamed in Penumbra: every owner of per-mod state follows it, in one fixed order.
        modMoves = new ModMoveService(penumbra, config, presets, designBindings, gearBindings, compositor, hatCompat, hairPort,
                                      autoRefit, log);

        statusWindow = new StatusWindow(compositor, actorHostPublisher, discovery, penumbra, config, designBindings, gearBindings,
            presets, editRouter, uvMapDl, uvRemap,
            modCreation, onionImport, contentImport, luminisImport, emissiveImport, eyeImport, modExport,
            textureLoader, partsPanel, hatCompat, hairPort, autoRefit, shaderUpgrade, variantRepoint, modMoves,
            new LogExportService(capture, compositor, penumbra, config, dataDir,
                // The names Copy Logs must keep out of the file, read where ObjectTable may be read.
                () => Framework.RunOnFrameworkThread(() => (
                    (IReadOnlyCollection<string>?)penumbra.GetCollections()?.Values.ToList() ?? [],
                    ObjectTable.LocalPlayer?.Name.TextValue))));

        liveMesh = new Gui.LiveMeshOverlay(ObjectTable, DataManager, penumbra, ChatGui, log);

        whatsNewWindow = new Gui.WhatsNewWindow(config, statusWindow);

#if PROTEUS_TEST_HARNESS
        harness = new TestHarness.HarnessHost(dataDir, pluginInterface.IsDev,
            new TestHarness.GameHarnessAdapter(penumbra, glamourer, compositor, autoRefit, shaderUpgrade, variantRepoint, hairPort, ObjectTable, ClientState, framework,
                                               TextureProvider, TextureReadback, config, uvRemap,
                                               path => textureLoader.LoadRawFile(null, path),
                                               dir => partsPanel.NoteModelsChanged(dir), log,
                                               pluginInterface, designBindings, editRouter, presets, discovery,
                                               gearBindings,
                                               partsPanel.AsHarnessStudio(statusWindow.OpenToStudio,
                                                                        () => statusWindow.IsOpen,
                                                                        () => statusWindow.IsOpen = false),
                                               Condition, DataManager, characterFreeze),
            new TestHarness.DalamudFrameworkDispatcher(framework), observer => capture.LineObserver = observer, log,
            BuildNumber, BuildStamp);
#endif

        windowSystem = new WindowSystem("Proteus");
        windowSystem.AddWindow(statusWindow);
        windowSystem.AddWindow(whatsNewWindow);

        pluginInterface.UiBuilder.DisableGposeUiHide = true;
        pluginInterface.UiBuilder.Draw += DrawUi;
        pluginInterface.UiBuilder.OpenMainUi += OpenMainUi;
        pluginInterface.UiBuilder.OpenConfigUi += OpenConfigUi;

        commandManager.AddHandler(CommandName, new Dalamud.Game.Command.CommandInfo(OnCommand)
        {
            // Read once, at registration: Dalamud caches the help line, so it keeps the load-time language.
            HelpMessage = ProteusLoc.Localize("Command.Help",
                "Toggle the Proteus overlay compositor status window. \"/proteus config\" opens it on Settings,\n"
              + "\"/proteus refresh\" recomposites now, and \"/proteus refresh full\" rebuilds everything first."),
        });

        // The boot composite is held (see BootCompositeHold) for the design-binding restore; with nothing armed, release it now.
        if (!designBindings.BootRestoreArmed)
            compositor.BootCompositeHold = false;

        // Recomposite on startup (plugin reload) only if Penumbra's mod list is readable and nothing holds the boot
        // composite; an early discovery returns empty and would wipe the output. OnPenumbraReady covers the normal boot.
        if (config.PluginEnabled && penumbra.IsAvailable && !compositor.BootCompositeHold
            && discovery.DiscoverEnabled().Count > 0)
            compositor.TriggerRecomposite("startup");

        log.Information("Proteus loaded. Penumbra={0} [build: equipped-model second-skin]", penumbra.IsAvailable);
        ChatGui.Print(string.Format(ProteusLoc.Localize("Chat.Loaded.Fmt", "[Proteus] loaded — build #{0} ({1})"),
                                    BuildNumber, BuildStamp));

        SuggestMirrorRepo(pluginInterface);
        ShowWhatsNew();
#if PROTEUS_TEST_HARNESS
        try
        {
            if (harness.TryAutostart() is { } harnessLine) ChatGui.Print(harnessLine);
        }
        catch (Exception ex) { log.Error(ex, "[Proteus] test harness: autostart failed"); }
#endif
    }

    /// <summary>How many times <see cref="SuggestMirrorRepo"/> may speak before it gives up.</summary>
    private const int MirrorNoticeLimit = 3;

    /// <summary>The plugin repo URL this notice asks people to move away from.</summary>
    private const string LegacyRepoHost = "raw.githubusercontent.com/solona-m/plugins";

    /// <summary>
    /// Nudges anyone still installed from the raw.githubusercontent.com manifest towards the mirrored one, at most
    /// <see cref="MirrorNoticeLimit"/> times ever. Matched positively against the legacy host, so anything else stays silent.
    /// </summary>
    private void SuggestMirrorRepo(IDalamudPluginInterface pluginInterface)
    {
        var source = pluginInterface.SourceRepository;

        // Logged unconditionally, before the early-outs: a dev-loaded plugin can never trigger the notice.
        Log.Information("[Proteus] SourceRepository={0} (mirror notice shown {1}/{2})",
                        string.IsNullOrEmpty(source) ? "<none, dev install>" : source,
                        config.MirrorNoticeShown, MirrorNoticeLimit);

        if (config.MirrorNoticeShown >= MirrorNoticeLimit) return;
        if (string.IsNullOrEmpty(source) ||
            !source.Contains(LegacyRepoHost, StringComparison.OrdinalIgnoreCase))
            return;

        config.MirrorNoticeShown++;
        config.Save();

        // No count of remaining reminders: plural agreement across machine-translated locales is not worth it.
        ChatGui.Print(new Dalamud.Game.Text.SeStringHandling.SeStringBuilder()
            .AddUiForeground(
                ProteusLoc.Localize("Chat.MirrorRepo",
                    "[Proteus] You installed from the old plugin repo URL. Switching it to " +
                    "https://dl.solona.info/repo.json under /xlplugins > Experimental makes updates " +
                    "faster and takes load off GitHub. Your install keeps working either way. " +
                    "This reminder shows a few times, then stops."), 45)
            .Build());
    }

    /// <summary>
    /// Opens the release notes if this install has not read the current set. The window records the read when it
    /// is closed, not here, so a session that ends before anyone looks will offer them again.
    /// </summary>
    private void ShowWhatsNew()
    {
        // Logged before the early-out, as SuggestMirrorRepo is, so "why did it not appear" is answerable from a log.
        Log.Information("[Proteus] What's new: read={0}, current={1}", config.WhatsNewShown, CurrentWhatsNew);

        if (config.WantsWhatsNew(CurrentWhatsNew))
            whatsNewWindow.IsOpen = true;
    }

    private void DrawUi()
    {
        // Before the window system, and unconditionally: Dalamud stops calling a CLOSED window's Draw, which would strand an import.
        statusWindow.TickImport();
        PollDevCommand();
        if (config.PluginEnabled)
        {
            try { actorHostPublisher.AutoRefreshTick(); }
            catch (Exception ex) { Log.Error(ex, "[Proteus] actor-host auto-refresh tick failed"); }
        }
        // Always called, even when the main switch is OFF or the marker is active: when disabled this is what rolls
        // back active actor publishes/watches; while the marker is active scanning is suppressed but cleanup still runs.
        try { actorHostAutoManager.Tick(scanAllowed: !actorMarker.IsActive); }
        catch (Exception ex) { Log.Error(ex, "[Proteus] actor-host auto-manager tick failed"); }
        liveMesh.Draw();
        // Before the windows: the Studio tab reads this frame's stroke from it.
        liveBrush.Update();
        windowSystem.Draw();
        // After the windows, so a control let go this frame is written this frame; unconditionally, as the window may be closed.
        statusWindow.TickMetadataSaves();
    }

    /// <summary>
    /// Dev builds only: a <c>/proteus</c> command left in <c>%TEMP%\proteus-dev-command.txt</c> is run and the file
    /// deleted, one line per command — so a tool outside the game can ask for a pose dump without typing into chat.
    /// Polled at most twice a second from the draw, which is the main thread the commands expect.
    /// </summary>
    private void PollDevCommand()
    {
        if (!PluginInterface.IsDev) return;
        long now = Environment.TickCount64;
        if (now < nextDevPoll) return;
        nextDevPoll = now + 500;
        var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "proteus-dev-command.txt");
        if (!System.IO.File.Exists(file)) return;
        string[] lines;
        try
        {
            lines = System.IO.File.ReadAllLines(file);
            System.IO.File.Delete(file);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // Still being written, or a file this process may not delete: never out of Draw, which would stop every
            // window drawing. A file that stays stuck is said once every ten seconds rather than twice a second.
            Log.Warning("[Proteus] dev command file unreadable: {0}", ex.Message);
            nextDevPoll = now + 10_000;
            return;
        }
        foreach (var line in lines)
            if (line.Trim() is { Length: > 0 } command)
            {
#if PROTEUS_TEST_HARNESS
                // The harness's opt-in is the user's: it is never turned on (or off) from this file.
                if (TestHarness.HarnessHost.IsTypedOnly(command))
                {
                    Log.Warning("[Proteus] dev command refused: \"{0}\" can only be typed in chat", command);
                    continue;
                }
#endif
                Log.Information("[Proteus] dev command: {0}", command);
                try { OnCommand(CommandName, command); }
                catch (Exception ex) { Log.Error(ex, "[Proteus] dev command failed: {0}", command); }
            }
    }

    private long nextDevPoll;

    private void OpenMainUi() => statusWindow.Show();

    // The gear icon in the plugin installer — settings live in the status window's Settings tab.
    private void OpenConfigUi() => statusWindow.OpenToSettings();

    /// <summary>
    /// The words after <c>/proteus refresh</c> (docs/contrib-clean-room-spec.md §4). <paramref name="args"/> is the
    /// command's whole trimmed argument string, starting with the word refresh. Whatever follows that word is trimmed
    /// and split on single spaces; <c>full</c>, <c>-full</c> or <c>all</c> asks for a full rebuild, <c>silent</c> or
    /// <c>-silent</c> for no chat line. Any order, repeats allowed, unknown words ignored. Never throws.
    /// </summary>
    internal static (bool Full, bool Silent) ParseRefreshArguments(string args)
    {
        const int wordLength = 7;   // "refresh"
        if (string.IsNullOrEmpty(args) || args.Length <= wordLength)
            return (false, false);

        bool full = false, silent = false;
        foreach (var token in args[wordLength..].Trim().Split(' '))
        {
            if (token.Equals("full", StringComparison.OrdinalIgnoreCase)
                || token.Equals("-full", StringComparison.OrdinalIgnoreCase)
                || token.Equals("all", StringComparison.OrdinalIgnoreCase))
                full = true;
            else if (token.Equals("silent", StringComparison.OrdinalIgnoreCase)
                     || token.Equals("-silent", StringComparison.OrdinalIgnoreCase))
                silent = true;
        }
        return (full, silent);
    }

    private void OnCommand(string command, string args)
    {
        // "/proteus models [filter]": what the RENDERER loaded, not what we wrote.
        var a = args.Trim();

        // "/proteus livemesh [filter|off|nodeform|deform]" — draw a worn model posed on the CPU over the character.
        if (a.StartsWith("livemesh", StringComparison.OrdinalIgnoreCase))
        {
            ChatGui.Print($"[Proteus] {liveMesh.Command(a[8..])}");
            return;
        }

        // "/proteus posedump [dir]": the skeleton as it stands, the deformer and every drawn model, for posing offline.
        if (a.StartsWith("posedump", StringComparison.OrdinalIgnoreCase))
        {
            var dir = a.Length > 8 && a[8..].Trim() is { Length: > 0 } given
                ? given
                : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "proteus-pose");
            ChatGui.Print($"[Proteus] {LivePoseDump.Dump(ObjectTable, penumbra, DataManager, Log, dir)}");
            return;
        }

        // "/proteus tempmodel <game path> <file>" draws a model file in place of a game path through a Penumbra
        // temporary mod (nothing written to any mod); "/proteus tempmodel off" takes it away. Both redraw.
        if (a.StartsWith("tempmodel", StringComparison.OrdinalIgnoreCase))
        {
            const string tag = "Proteus dev model";
            var rest = a[9..].Trim();
            string said;
            if (rest.Equals("off", StringComparison.OrdinalIgnoreCase))
                said = penumbra.RemovePlayerTemporaryMod(tag, 99) ? "tempmodel removed" : "tempmodel: nothing to remove";
            else if (rest.IndexOf(' ') is var space and > 0 && System.IO.File.Exists(rest[(space + 1)..].Trim()))
                said = penumbra.SetPlayerTemporaryMod(tag, new() { [rest[..space]] = rest[(space + 1)..].Trim() }, 99)
                    ? $"tempmodel: {rest[..space]} <- {rest[(space + 1)..].Trim()}"
                    : "tempmodel: Penumbra refused it";
            else
                said = "tempmodel: /proteus tempmodel <game path> <file>, or off";
            penumbra.RedrawPlayer();
            Log.Information("[Proteus] {0}", said);
            ChatGui.Print($"[Proteus] {said}");
            return;
        }

        if (a.StartsWith("models", StringComparison.OrdinalIgnoreCase))
        {
            var filter = a.Length > 6 ? a[6..].Trim() : "";
            var dump = new LiveModelDump(ObjectTable);
            var lines = filter.Length > 0
                ? dump.DumpMatching(filter, System.IO.Path.Combine(
                      System.IO.Path.GetTempPath(), "proteus-live-models"))
                : dump.DescribeLocalPlayer();
            foreach (var l in lines)
            {
                Log.Information("[Proteus] {0}", l);
                ChatGui.Print($"[Proteus] {l}");
            }
            return;
        }

        // "/proteus actors": M0 read-only actor-host probe. Logs every character, collection, worn gear, matching
        // binding and bound-overlay state; chat shows the summary and any unique-collection candidates.
        if (a.Equals("actors", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("actors ", StringComparison.OrdinalIgnoreCase))
        {
            var lines = actorScopeProbe.Describe();
            foreach (var l in lines) Log.Information("[Proteus] {0}", l);
            var shown = lines.Where(l => l.StartsWith("actor-scope: characters", StringComparison.Ordinal)
                                      || l.StartsWith("actor-scope: collections", StringComparison.Ordinal)
                                      || l.Contains("candidate=yes", StringComparison.Ordinal)
                                      || l.Contains("roster unavailable", StringComparison.Ordinal)).ToList();
            if (shown.Count == 2 && !shown.Any(l => l.Contains("candidate=yes", StringComparison.Ordinal)))
                shown.Add("actor-scope: no unique-collection candidate found; full details are in the log");
            foreach (var l in shown) ChatGui.Print($"[Proteus] {l}");
            return;
        }

        // "/proteus actorres <index>": read-only resource list for one actor, used to pick a marker target.
        if (a.Equals("actorres", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("actorres ", StringComparison.OrdinalIgnoreCase))
        {
            var arg = a.Length > 8 ? a[8..].Trim() : "";
            if (!int.TryParse(arg, out var objectIndex))
            {
                ChatGui.Print("[Proteus] actorres: /proteus actorres <objectIndex>");
                return;
            }
            var lines = actorScopeProbe.DescribeResources(objectIndex);
            foreach (var l in lines) Log.Information("[Proteus] {0}", l);
            foreach (var l in lines.Take(8)) ChatGui.Print($"[Proteus] {l}");
            if (lines.Count > 8) ChatGui.Print($"[Proteus] actor-res: {lines.Count - 8} more line(s) are in the log");
            return;
        }

        // "/proteus actormarker on <index> | off | status": M2 memory-only marker experiment, authorized for one target.
        if (a.Equals("actormarker", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("actormarker ", StringComparison.OrdinalIgnoreCase))
        {
            var rest = a.Length > 11 ? a[11..].Trim() : "";
            List<string> lines;
            if (rest.Equals("on", StringComparison.OrdinalIgnoreCase)
                || rest.StartsWith("on ", StringComparison.OrdinalIgnoreCase))
            {
                if (actorHostPublisher.IsActive)
                {
                    ChatGui.Print("[Proteus] actormarker: actorpublish is active; run '/proteus actorpublish off' first");
                    return;
                }
                var arg = rest.Length > 2 ? rest[2..].Trim() : "";
                var parts = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                lines = parts.Length > 0 && int.TryParse(parts[0], out var objectIndex)
                    ? actorMarker.Start(objectIndex, parts.Length > 1 ? parts[1].Trim() : null)
                    : ["actormarker: /proteus actormarker on <objectIndex> [gamePath]"];
            }
            else if (rest.Equals("off", StringComparison.OrdinalIgnoreCase))
                lines = actorMarker.Stop();
            else if (rest.Equals("status", StringComparison.OrdinalIgnoreCase))
                lines = actorMarker.Status();
            else
                lines = ["actormarker: /proteus actormarker on <objectIndex> [gamePath] | off | status"];

            foreach (var l in lines)
            {
                Log.Information("[Proteus] {0}", l);
                ChatGui.Print($"[Proteus] {l}");
            }
            return;
        }

        // "/proteus actorplan <index>": B1 read-only preflight for one non-local actor. No temp state, no redraw, no files.
        if (a.Equals("actorplan", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("actorplan ", StringComparison.OrdinalIgnoreCase))
        {
            var arg = a.Length > 9 ? a[9..].Trim() : "";
            if (!int.TryParse(arg, out var actorIndex))
            {
                ChatGui.Print("[Proteus] actorplan: /proteus actorplan <objectIndex>");
                return;
            }
            var lines = actorHostPreflight.Run(actorIndex);
            foreach (var l in lines)
            {
                Log.Information("[Proteus] {0}", l);
                ChatGui.Print($"[Proteus] {l}");
            }
            return;
        }

        // "/proteus actorcompose <index>": B2 dry-run — compose the actor's real shell into an isolated %TEMP% root.
        // No temporary collection, no temp mod, no redraw, no publish.
        if (a.Equals("actorcompose", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("actorcompose ", StringComparison.OrdinalIgnoreCase))
        {
            var arg = a.Length > 12 ? a[12..].Trim() : "";
            if (!int.TryParse(arg, out var actorIndex))
            {
                ChatGui.Print("[Proteus] actorcompose: /proteus actorcompose <objectIndex>");
                return;
            }
            var context = actorHostPreflight.Capture(actorIndex, out var captureError);
            if (context == null)
            {
                ChatGui.Print($"[Proteus] actorcompose: capture refused: {captureError}");
                return;
            }
            var plan = actorHostPreflight.BuildPlannedPlan(context, out _, out _, out var planError);
            if (plan == null || !plan.Go)
            {
                var why = planError ?? string.Join(" | ", plan?.Blockers ?? ["no plan"]);
                Log.Information("[Proteus] actorcompose: plan not Go: {0}", why);
                ChatGui.Print($"[Proteus] actorcompose: plan not Go: {why}");
                return;
            }

            var outputRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ProteusActorScope", "out",
                $"actor-{actorIndex}-{DateTime.Now:yyyyMMdd-HHmmss}");
            try
            {
                var result = actorHostComposer.Compose(context, plan, outputRoot);
                Log.Information("[Proteus] actorcompose: DRY-RUN ONLY — no temp collection, no temp mod, no redraw, no publish");
                Log.Information("[Proteus] actorcompose: outputRoot={0}; redirects={1}; manipulations={2}; files={3}; warnings=[{4}]",
                    result.OutputRoot, result.Redirects.Count, result.Manipulations.Count, result.Files.Count,
                    string.Join(" | ", result.Warnings));
                var shown = 0;
                foreach (var (gamePath, file) in result.Redirects.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
                {
                    Log.Information("[Proteus] actorcompose: redirect {0} -> {1}", gamePath, file);
                    if (shown++ < 10) ChatGui.Print($"[Proteus] actorcompose: {gamePath} -> {file}");
                }
                ChatGui.Print($"[Proteus] actorcompose: dry-run {result.Redirects.Count} redirect(s), "
                            + $"{result.Manipulations.Count} manipulation(s), {result.Files.Count} file(s); root={result.OutputRoot}");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[Proteus] actorcompose failed");
                ChatGui.Print($"[Proteus] actorcompose failed: {ex.GetType().Name}: {ex.Message} (see log)");
            }
            return;
        }

        // "/proteus actorpublish on <index> | off | status": B3 — compose the real actor look and publish via the
        // memory-only temp collection (freeze + shell temp mod), or remove exactly those changes again.
        if (a.Equals("actorpublish", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("actorpublish ", StringComparison.OrdinalIgnoreCase))
        {
            var rest = a.Length > 12 ? a[12..].Trim() : "";
            List<string> lines;
            if (rest.Equals("on", StringComparison.OrdinalIgnoreCase)
                || rest.StartsWith("on ", StringComparison.OrdinalIgnoreCase))
            {
                if (actorMarker.IsActive)
                {
                    ChatGui.Print("[Proteus] actorpublish: actormarker is active; run '/proteus actormarker off' first");
                    return;
                }
                var arg = rest.Length > 2 ? rest[2..].Trim() : "";
                lines = int.TryParse(arg, out var actorIndex)
                    ? actorHostPublisher.Begin(actorIndex)
                    : ["actorpublish: /proteus actorpublish on <objectIndex>"];
            }
            else if (rest.Equals("off", StringComparison.OrdinalIgnoreCase)
                  || rest.StartsWith("off ", StringComparison.OrdinalIgnoreCase))
            {
                var offArg = rest.Length > 3 ? rest[3..].Trim() : "";
                if (offArg.Length == 0) lines = actorHostPublisher.End();
                else if (int.TryParse(offArg, out var offIndex)) lines = actorHostPublisher.End(offIndex);
                else lines = ["actorpublish: /proteus actorpublish off [objectIndex]"];
            }
            else if (rest.Equals("status", StringComparison.OrdinalIgnoreCase))
                lines = actorHostPublisher.Status();
            else
                lines = ["actorpublish: /proteus actorpublish on <objectIndex> | off [objectIndex] | status"];

            foreach (var l in lines)
            {
                Log.Information("[Proteus] {0}", l);
                ChatGui.Print($"[Proteus] {l}");
            }
            return;
        }

#if PROTEUS_TEST_HARNESS
        // "/proteus harness on|off|status": the QA test harness (dev builds only; English, compiled out of every
        // published build).
        if (a.StartsWith("harness", StringComparison.OrdinalIgnoreCase))
        {
            string said;
            try { said = harness.Command(a[7..]); }
            catch (Exception ex)
            {
                Log.Error(ex, "[Proteus] test harness command failed");
                said = $"[Proteus] Test harness: {ex.Message}";
            }
            ChatGui.Print(said);
            return;
        }
#endif

        // "/proteus refresh [full] [silent]": the tab bar's Refresh button, and its shift-click, from a macro.
        if (a.StartsWith("refresh", StringComparison.OrdinalIgnoreCase))
        {
            var (full, silent) = ParseRefreshArguments(a);
            compositor.RefreshAndRecomposite(full);
            // The Studio lists every Penumbra mod, so refresh that too: a recomposite alone would miss a new one.
            partsPanel.Refresh();
            // "silent" (for macros): do the work, say nothing in chat.
            if (silent)
                return;
            ChatGui.Print("[Proteus] " + (full
                ? ProteusLoc.Localize("Command.Refreshing.Full", "Rebuilding everything and recompositing. This takes longer than a plain refresh.")
                : ProteusLoc.Localize("Command.Refreshing", "Recompositing now.")));
            return;
        }

        // "/proteus config" opens rather than toggles.
        switch (a)
        {
            case "config":
            case "settings":
                statusWindow.OpenToSettings();
                break;
            default:
                if (statusWindow.IsOpen)
                    statusWindow.IsOpen = false;
                else
                    statusWindow.Show();
                break;
        }
    }

    public void Dispose()
    {
        try { DisposeServices(); }
        finally
        {
            // After the compositor (its teardown records the carriers it took off, and that save must reach disk), and
            // whatever above threw: a save posted by this instance must never land over a reloaded one's settings.
            try { config.FlushAndCloseSaves(); } catch { /* tearing down — never block the unload */ }
        }
    }

    private void DisposeServices()
    {
        _disposed = true;
#if PROTEUS_TEST_HARNESS
        // First, before the compositor and the bridges it calls: a queued after-change then skips.
        try { harness.Dispose(); } catch { /* tearing down — never block the unload */ }
#endif

        // Remove any actor-marker temporary collection/redirect before the bridges it calls are disposed.
        try { actorHostAutoManager.Dispose(); } catch { /* tearing down — never block the unload */ }
        try { actorHostPublisher.Dispose(); } catch { /* tearing down — never block the unload */ }
        try { actorMarker.Dispose(); } catch { /* tearing down — never block the unload */ }

        // After the harness (which may still read it), before anything else: the character's own speed is handed back.
        try { characterFreeze.Dispose(); } catch { /* tearing down — never block the unload */ }

        // Last chance for an import whose disk work landed after the final frame, registration only: no window, no recomposite.
        try { statusWindow.TickImport(unloading: true); } catch { /* tearing down — never block the unload */ }

        // A window resize still inside the save debounce.
        try { statusWindow.FlushPendingSize(); } catch { /* tearing down — never block the unload */ }

        // A brush stroke still inside its autosave debounce: written, without the reload and redraw.
        try { statusWindow.FlushPendingBrush(); } catch { /* tearing down — never block the unload */ }

        // A colour edit held for the mouse to be let go.
        try { statusWindow.FlushMetadataSaves(unloading: true); } catch { /* tearing down — never block the unload */ }

        CommandManager.RemoveHandler(CommandName);
        PluginInterface.UiBuilder.Draw -= DrawUi;
        PluginInterface.UiBuilder.OpenMainUi -= OpenMainUi;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenConfigUi;

        windowSystem.RemoveAllWindows();
        Gui.ColorTableEditor.Spheres = null;
        Gui.ColorTableEditor.Tiles = null;
        Gui.ColorTableEditor.EffectThumbs = null;
        Gui.ColorTableEditor.Highlighter = null;
        Gui.ColorTableEditor.SkinGlow = null;
        Gui.StatusWindow.SceneLight = null;
        Gui.ProteusStyle.Fonts = null;   // before the dispose below, matching the null-then-dispose order above
        skinGlow.Dispose();
        shellCoverageFade.Dispose();   // restores the shell normals it faded
        shellColorset.Dispose();   // before the highlighter and the light probe it references
        sceneLight.Dispose();
        highlighter.Dispose();
        shellGhost.Dispose();   // after the highlighters (they may still be calling it) — restores ghosted normals
        spherePreview.Dispose();
        tilePreview.Dispose();

        partViewport.Dispose();
        fonts.Dispose();
        ipcProvider.Dispose();
        designWatcher.Dispose();
        modMoves.Dispose();   // before every service it calls
        gearBindings.Dispose();   // before the services it subscribes to
        designBindings.PresetsSuperseded -= presets.ClearAllApplied;
        presets.Dispose();
        designBindings.Dispose();
        uvMaps.Dispose();      // before the downloads: no recomposite after this
        uvMapDl.Dispose();
        effectsDl.Dispose();
        matcapPackDl.Dispose();
        variantRepoint.Dispose();  // before the shader upgrade and auto refit, which it asks
        shaderUpgrade.Dispose();   // before auto refit, which it asks, and the bridges it unsubscribes from
        settingsFilter.Passed -= partsPanel.NoteModSettingPassed;
        settingsFilter.Dispose();  // after both watchers that listen to it
        autoRefit.Dispose();   // before the compositor and the bridges, whose events it unsubscribes from
        hatCompat.Dispose();   // before the compositor: it unsubscribes from that object's event
        hairPort.Dispose();    // the same
        compositor.Dispose();
        discovery.Detach();    // its cache's subscriptions, before the bridge goes
        glamourer.Dispose();
        penumbra.Dispose();
        Interop.Ipc.IpcLog.Detach();
        loc.Dispose();   // last: unhooks LanguageChanged, which anything above could still be drawing under
    }
}
