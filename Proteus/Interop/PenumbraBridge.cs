using System;
using System.Collections.Generic;
using System.Threading;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Proteus.Interop.Ipc;

namespace Proteus.Interop;

public partial class PenumbraBridge : IDisposable
{
    private readonly IPluginLog log;
    private readonly IDalamudPluginInterface pluginInterface;

    private readonly PenumbraApiVersion apiVersion;
    private readonly PenumbraGetModList getModList;
    private readonly PenumbraGetModDirectory getModDirectory;
    private readonly PenumbraGetCollectionForObject getCollectionForObject;
    private readonly PenumbraGetCollections getCollections;
    private readonly PenumbraGetCurrentModSettingsWithTemp getCurrentModSettings;
    private readonly PenumbraGetAllModSettings getAllModSettings;
    private readonly PenumbraRemoveTemporaryModSettings removeTemporaryModSettings;
    private readonly PenumbraSetTemporaryModSettings setTemporaryModSettings;
    private readonly PenumbraRemoveAllTemporaryModSettings removeAllTemporaryModSettings;
    private readonly PenumbraQueryTemporaryModSettings queryTemporaryModSettings;
    private readonly PenumbraResolvePlayerPath resolvePlayerPath;
    private readonly PenumbraResolvePlayerPaths resolvePlayerPaths;
    private readonly PenumbraAddMod addMod;
    private readonly PenumbraReloadMod reloadMod;
    private readonly PenumbraDeleteMod deleteMod;
    private readonly PenumbraSetModPath setModPath;
    private readonly PenumbraTrySetMod trySetMod;
    private readonly PenumbraTrySetModPriority trySetModPriority;
    private readonly PenumbraTryInheritMod tryInheritMod;
    private readonly PenumbraTrySetModSetting trySetModSetting;
    private readonly PenumbraTrySetModSettings trySetModSettings;
    private readonly PenumbraRedrawObject redrawObject;
    private readonly PenumbraOpenMainWindow openMainWindow;
    private readonly PenumbraGetGameObjectResourcePaths getGameObjectResourcePaths;
    private readonly PenumbraAddTemporaryMod addTemporaryMod;
    private readonly PenumbraRemoveTemporaryMod removeTemporaryMod;
    private readonly PenumbraGetPlayerMetaManipulations getPlayerMetaManipulations;
    private readonly PenumbraGetMetaManipulations getMetaManipulations;
    private readonly PenumbraCreateTemporaryCollection createTemporaryCollection;
    private readonly PenumbraAssignTemporaryCollection assignTemporaryCollection;
    private readonly PenumbraDeleteTemporaryCollection deleteTemporaryCollection;
    private readonly PenumbraSetTemporaryModSettingsPlayer setTemporaryModSettingsPlayer;
    private readonly PenumbraRemoveAllTemporaryModSettingsPlayer removeAllTemporaryModSettingsPlayer;

    /// <summary>When this bridge last changed a temporary mod, so Penumbra's echo of it can be dropped.</summary>
    private long lastOwnTemporaryModTick;

    private readonly PenumbraModSettingChanged modSettingChangedSub;
    private readonly PenumbraModAdded modAddedSub;
    private readonly PenumbraModDeleted modDeletedSub;
    private readonly PenumbraModMoved modMovedSub;
    private readonly PenumbraGameObjectRedrawn gameObjectRedrawnSub;

    /// <summary>Renames Penumbra reported that <see cref="ModMoved"/> has not yet been raised for (see <see cref="MovePending"/>).</summary>
    private int pendingMoves;

    /// <summary>Cancels the deferred <see cref="ModMoved"/> raises still queued when the plugin unloads.</summary>
    private readonly CancellationTokenSource disposing = new();
    private readonly PenumbraInitialized initializedSub;
    private readonly PenumbraDisposed disposedSub;

    // Last collection GUID seen for the local player (object 0). Penumbra has no
    // "collection changed" event, so we detect reassignment on the player's redraw (and on the drawn-collection watch).
    private readonly PlayerCollectionChange collectionChanges = new();

    private readonly PenumbraGetDrawObjectInfo getDrawObjectInfo;
    private readonly IFramework? framework;
    private readonly IObjectTable? objects;

    /// <summary>The collection Penumbra drew the player with, for a player its lookup rejects; null without a framework.</summary>
    private readonly DrawnCollectionWatch? drawnWatch;

    public bool IsAvailable { get; private set; }

    /// <summary>Time Penumbra spent on the main thread reloading mods for us: the reload's own work and every
    /// listener's handler. Reset and reported by the compositor per run, on the refresh timeline.</summary>
    public readonly Services.PhaseCounter ReloadStats = new();

    /// <summary>The same for every other change to mods or their settings (enable, priority, options, temporary
    /// settings, temporary mods, add, delete).</summary>
    public readonly Services.PhaseCounter WriteStats = new();

    /// <summary>How long background callers waited for those changes, the hop to the main thread included.</summary>
    public readonly Services.PhaseCounter MainThreadWaitStats = new();

    public event Action<ModSettingChange, Guid, string, bool>? ModSettingChanged;
    public event Action<string>? ModAdded;
    public event Action<string>? ModDeleted;

    /// <summary>
    /// A mod renamed in Penumbra (old folder, new folder), raised on the framework thread one tick after Penumbra
    /// reports it — never inline, even when Penumbra reports it on the framework thread. Penumbra raises it from
    /// inside its own subscribers' loop, before its collections and caches are guaranteed to have caught up; a tick
    /// later every one of them has, and nothing written back into Penumbra lands inside its dispatch.
    /// </summary>
    public event Action<string, string>? ModMoved;

    /// <summary>
    /// A rename has been reported and <see cref="ModMoved"/> not yet raised for it. Anything that reads the worn mods
    /// against what it remembered by folder waits while this holds, or it would see a renamed piece as new.
    /// </summary>
    public bool MovePending => Volatile.Read(ref pendingMoves) > 0;

    /// <summary>Fired when the collection assigned to the local player changes.</summary>
    public event Action? PlayerCollectionChanged;
    /// <summary>Fired on the framework thread each time the local player's draw object is redrawn.</summary>
    public event Action? LocalPlayerRedrawn;
    /// <summary>Fired when Penumbra becomes available (including late initialization after plugin load).</summary>
    public event Action? PenumbraReady;

    public PenumbraBridge(IDalamudPluginInterface pluginInterface, IPluginLog log,
                          IFramework? framework = null, IObjectTable? objects = null)
    {
        this.log = log;
        this.pluginInterface = pluginInterface;
        this.framework = framework;
        this.objects = objects;

        apiVersion = new PenumbraApiVersion(pluginInterface);
        getModList = new PenumbraGetModList(pluginInterface);
        getModDirectory = new PenumbraGetModDirectory(pluginInterface);
        getCollectionForObject = new PenumbraGetCollectionForObject(pluginInterface);
        getDrawObjectInfo = new PenumbraGetDrawObjectInfo(pluginInterface);
        getCollections = new PenumbraGetCollections(pluginInterface);
        getCurrentModSettings = new PenumbraGetCurrentModSettingsWithTemp(pluginInterface);
        getAllModSettings = new PenumbraGetAllModSettings(pluginInterface);
        removeTemporaryModSettings = new PenumbraRemoveTemporaryModSettings(pluginInterface);
        setTemporaryModSettings = new PenumbraSetTemporaryModSettings(pluginInterface);
        removeAllTemporaryModSettings = new PenumbraRemoveAllTemporaryModSettings(pluginInterface);
        queryTemporaryModSettings = new PenumbraQueryTemporaryModSettings(pluginInterface);
        resolvePlayerPath = new PenumbraResolvePlayerPath(pluginInterface);
        resolvePlayerPaths = new PenumbraResolvePlayerPaths(pluginInterface);
        addMod = new PenumbraAddMod(pluginInterface);
        reloadMod = new PenumbraReloadMod(pluginInterface);
        deleteMod = new PenumbraDeleteMod(pluginInterface);
        setModPath = new PenumbraSetModPath(pluginInterface);
        trySetMod = new PenumbraTrySetMod(pluginInterface);
        trySetModPriority = new PenumbraTrySetModPriority(pluginInterface);
        tryInheritMod = new PenumbraTryInheritMod(pluginInterface);
        trySetModSetting = new PenumbraTrySetModSetting(pluginInterface);
        trySetModSettings = new PenumbraTrySetModSettings(pluginInterface);
        redrawObject = new PenumbraRedrawObject(pluginInterface);
        openMainWindow = new PenumbraOpenMainWindow(pluginInterface);
        getGameObjectResourcePaths = new PenumbraGetGameObjectResourcePaths(pluginInterface);
        addTemporaryMod = new PenumbraAddTemporaryMod(pluginInterface);
        removeTemporaryMod = new PenumbraRemoveTemporaryMod(pluginInterface);
        getPlayerMetaManipulations = new PenumbraGetPlayerMetaManipulations(pluginInterface);
        getMetaManipulations = new PenumbraGetMetaManipulations(pluginInterface);
        createTemporaryCollection = new PenumbraCreateTemporaryCollection(pluginInterface);
        assignTemporaryCollection = new PenumbraAssignTemporaryCollection(pluginInterface);
        deleteTemporaryCollection = new PenumbraDeleteTemporaryCollection(pluginInterface);
        setTemporaryModSettingsPlayer = new PenumbraSetTemporaryModSettingsPlayer(pluginInterface);
        removeAllTemporaryModSettingsPlayer = new PenumbraRemoveAllTemporaryModSettingsPlayer(pluginInterface);

        modSettingChangedSub = new PenumbraModSettingChanged(pluginInterface,
            (change, collId, modDir, inherited) =>
            {
                // Our own temporary-mod change coming back. The live brush swaps its preview several times a
                // second, and every listener here — the compositor, the hat watcher — would otherwise treat each
                // swap as the player's mod setup changing. Penumbra reports a temporary mod with no directory.
                if (change == ModSettingChange.TemporaryMod && string.IsNullOrEmpty(modDir)
                    && unchecked(Environment.TickCount64 - Interlocked.Read(ref lastOwnTemporaryModTick)) < 1000)
                    return;
                ModSettingChanged?.Invoke(change, collId, modDir, inherited);
            });
        modAddedSub = new PenumbraModAdded(pluginInterface,
            modDir => ModAdded?.Invoke(modDir));
        modDeletedSub = new PenumbraModDeleted(pluginInterface,
            modDir => ModDeleted?.Invoke(modDir));
        modMovedSub = new PenumbraModMoved(pluginInterface, OnModMoved);
        gameObjectRedrawnSub = new PenumbraGameObjectRedrawn(pluginInterface, OnGameObjectRedrawn);
        initializedSub = new PenumbraInitialized(pluginInterface, OnPenumbraInitialized);
        disposedSub    = new PenumbraDisposed(pluginInterface, OnPenumbraDisposed);

        CheckAvailability();

        if (framework != null && objects != null)
        {
            drawnWatch = new DrawnCollectionWatch(
                () => framework.IsInFrameworkUpdateThread,
                AskPlayerObjectQuiet,
                draw => getDrawObjectInfo.Invoke(draw),
                line => log.Information(line));
            framework.Update += OnFrameworkUpdate;
        }
    }

    /// <summary>P4 for the watch: a failure is logged at Debug, since the watch asks again a second later.</summary>
    private (bool ObjectValid, bool IndividualSet, (Guid Id, string Name) Effective)? AskPlayerObjectQuiet()
    {
        try
        {
            var r = getCollectionForObject.Invoke(0);
            return (r.ObjectValid, r.IndividualSet, r.EffectiveCollection);
        }
        catch (Exception ex) { log.Debug("[Proteus] player collection watch: GetCollectionForObject: {0}", ex.Message); return null; }
    }

    private void OnPenumbraInitialized()
    {
        CheckAvailability();
        if (IsAvailable)
            PenumbraReady?.Invoke();
    }

    private void OnPenumbraDisposed()
    {
        IsAvailable = false;
    }

    // Any thread (Penumbra's caller's). Never blocks it: the raise is posted, not awaited.
    private void OnModMoved(string oldDir, string newDir)
    {
        if (disposing.IsCancellationRequested) return;
        PostCounted(
            raise: () => { if (!disposing.IsCancellationRequested) ModMoved?.Invoke(oldDir, newDir); },
            post: run => _ = Plugin.Framework.RunOnTick(run, delayTicks: 1, cancellationToken: disposing.Token),
            inc: () => Interlocked.Increment(ref pendingMoves),
            dec: () => Interlocked.Decrement(ref pendingMoves),
            onError: (ex, posted) => log.Error(ex, posted
                ? "[Proteus] handling the rename of {0} to {1} failed"
                : "[Proteus] could not queue the rename of {0} to {1}", oldDir, newDir));
    }

    /// <summary>
    /// Post <paramref name="raise"/> to a later tick (<see cref="Dispatch"/>), counted as pending from now until it has
    /// run — whether it throws or not — or until posting it fails. <paramref name="onError"/> is told which.
    /// </summary>
    internal static void PostCounted(Action raise, Action<Action> post, Action inc, Action dec,
                                     Action<Exception, bool> onError)
    {
        inc();
        try
        {
            Dispatch(() =>
            {
                try { raise(); }
                catch (Exception ex) { onError(ex, true); }
                finally { dec(); }
            }, post);
        }
        catch (Exception ex)
        {
            dec();
            onError(ex, false);
        }
    }

    /// <summary>How a Penumbra event is handed on: always posted to a later framework tick, never run inline.</summary>
    internal static void Dispatch(Action run, Action<Action> postNextTick) => postNextTick(run);

    // Penumbra redraws a character when its assigned collection changes. There is no dedicated
    // collection-changed event, so on the local player's redraw we compare the effective
    // collection GUID against the last seen one and fire PlayerCollectionChanged when it differs.
    private void OnGameObjectRedrawn(nint _, int objectTableIndex)
    {
        if (objectTableIndex != 0) return; // local player only

        LocalPlayerRedrawn?.Invoke();
        NoteCollection(fromWatch: false);
    }

    private void CheckAvailability()
    {
        try
        {
            var version = apiVersion.Invoke();
            IsAvailable = true;
            log.Information("Penumbra IPC available (v{0}.{1}).", version.Breaking, version.Features);
        }
        catch
        {
            IsAvailable = false;
            log.Warning("Penumbra IPC not available.");
        }
    }

    /// <summary>Returns all mods known to Penumbra as modDirectory → modName.</summary>
    public Dictionary<string, string>? GetAllMods()
    {
        if (!IsAvailable) return null;
        try { return getModList.Invoke(); }
        catch (Exception ex) { LogModListFailure(log, ex, quiet: false); return null; }
    }

    /// <summary>
    /// <see cref="GetAllMods"/> for a poll: a failure is logged at Debug, since the same call repeats seconds later.
    /// </summary>
    public Dictionary<string, string>? GetAllModsQuiet()
    {
        if (!IsAvailable) return null;
        try { return getModList.Invoke(); }
        catch (Exception ex) { LogModListFailure(log, ex, quiet: true); return null; }
    }

    internal static void LogModListFailure(IPluginLog log, Exception ex, bool quiet)
    {
        if (quiet) log.Debug("GetModList failed: {0}", ex.Message);
        else log.Error(ex, "GetModList failed");
    }

    public string? GetModDirectory()
    {
        if (!IsAvailable) return null;
        try
        {
            var dir = getModDirectory.Invoke();
            return string.IsNullOrEmpty(dir) ? null : dir;
        }
        catch (Exception ex) { log.Error(ex, "GetModDirectory failed"); return null; }
    }

    /// <summary>Every collection Penumbra has, id to name, or null when unavailable.</summary>
    public Dictionary<Guid, string>? GetCollections()
    {
        if (!IsAvailable) return null;
        try { return getCollections.Invoke(); }
        catch (Exception ex) { log.Error(ex, "GetCollections failed"); return null; }
    }

    /// <summary>Returns the effective collection GUID for the local player (object index 0).</summary>
    public Guid? GetPlayerCollectionId()
        => GetPlayerCollection()?.Id;

    /// <summary>Penumbra's answer for one object-table slot. <see cref="ObjectCollectionInfo.ObjectValid"/> is Penumbra's
    /// own actor-identification result; an invalid NPC can still name Default, so callers must not treat that as
    /// authoritative. A read on the framework thread; null when Penumbra is unavailable or the call fails.</summary>
    public ObjectCollectionInfo? GetCollectionForObject(int objectIndex)
    {
        if (!IsAvailable) return null;
        try
        {
            var (valid, individual, effective) = getCollectionForObject.Invoke(objectIndex);
            return new ObjectCollectionInfo(valid, individual, effective.Id, effective.Name ?? string.Empty);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "GetCollectionForObject({0}) failed", objectIndex);
            return null;
        }
    }

    /// <summary>The collection Penumbra actually drew a character's draw object with, for the cases where
    /// <see cref="GetCollectionForObject"/> reports an invalid actor and therefore Default. Framework thread only.
    /// Only trusted when Penumbra attributes the draw object to <paramref name="expectedGameObject"/> itself: for an
    /// unknown draw object it answers for the last game object it saw (<see cref="PlayerCollectionResolver.Ask"/>).</summary>
    public (Guid Id, string Name)? GetDrawObjectCollection(nint drawObject, nint expectedGameObject)
    {
        if (!IsAvailable || drawObject == 0 || expectedGameObject == 0) return null;
        try
        {
            var info = getDrawObjectInfo.Invoke(drawObject);
            if (info.GameObject != expectedGameObject)
            {
                log.Debug("[Proteus] GetDrawObjectInfo did not attribute the draw object to this actor; ignored");
                return null;
            }
            return info.Collection.Id == Guid.Empty ? null : info.Collection;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "GetDrawObjectInfo failed");
            return null;
        }
    }

    /// <summary>
    /// The local player's effective collection, id and display name. The name is only useful for logging
    /// and UI — everything else keys off the GUID, which is what Penumbra's API takes. When Penumbra's object lookup
    /// rejects the player (a name that is not two parts starting A–Z: the Chinese, Korean and Traditional-Chinese
    /// clients), this is the collection Penumbra drew the player with, as <see cref="DrawnCollectionWatch"/> published it.
    /// </summary>
    public (Guid Id, string Name)? GetPlayerCollection()
    {
        if (!IsAvailable) return null;
        try
        {
            var result = getCollectionForObject.Invoke(0);
            return PlayerCollectionResolver.Resolve(result, drawnWatch?.Published);
        }
        catch (Exception ex) { log.Error(ex, "GetCollectionForObject failed"); return null; }
    }

    /// <summary>One object-table slot's collection answer from Penumbra. See <see cref="GetCollectionForObject(int)"/>.</summary>
    public readonly record struct ObjectCollectionInfo(bool ObjectValid, bool IndividualSet, Guid Id, string Name);

    // Framework thread. Keeps the drawn-collection answer for a player Penumbra's lookup rejects.
    private void OnFrameworkUpdate(IFramework _)
    {
        if (drawnWatch == null) return;
        if (!IsAvailable)
        {
            // Only a player the watch answered for: a Latin player's redraw path stays exactly as it was.
            if (drawnWatch.Published != null) collectionChanges.Forget();
            drawnWatch.Reset();
            return;
        }
        bool changed;
        try
        {
            var (player, draw, nameReady) = ReadLocalPlayerDraw();
            changed = drawnWatch.Tick(Environment.TickCount64, player, draw, nameReady);
        }
        catch (Exception ex) { log.Debug("[Proteus] player collection watch: {0}", ex.Message); return; }
        if (!changed) return;
        // Outside the quiet catch: a subscriber that throws is an error, logged with its stack.
        try { NoteCollection(fromWatch: true); }
        catch (Exception ex) { log.Error(ex, "[Proteus] player collection changed: a handler failed"); }
    }

    /// <summary>
    /// The local player's address, draw object, and whether its name has loaded — read on the framework thread only
    /// (nothing elsewhere). The name is tested by its first byte; it never leaves here.
    /// </summary>
    private unsafe (nint Player, nint DrawObject, bool NameReady) ReadLocalPlayerDraw()
    {
        if (framework == null || objects == null || !framework.IsInFrameworkUpdateThread) return (0, 0, false);
        var addr = objects.LocalPlayer?.Address ?? 0;
        if (addr == 0) return (0, 0, false);
        var go = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)addr;
        return (addr, (nint)go->DrawObject, go->Name[0] != 0);
    }

    // Framework thread: the redraw handler (Penumbra raises it from its own framework update) and the watch.
    private void NoteCollection(bool fromWatch)
    {
        if (collectionChanges.Note(GetPlayerCollectionId(), fromWatch)) PlayerCollectionChanged?.Invoke();
    }

    /// <summary>
    /// Returns (enabled, priority, optionSelections) for a mod in the player's effective collection,
    /// or null if the mod is not found / Penumbra unavailable.
    /// optionSelections: groupName → list of selected option names.
    /// </summary>
    public (bool Enabled, int Priority, Dictionary<string, List<string>> Options)? GetModSettings(
        Guid collectionId, string modDirectory)
    {
        if (!IsAvailable) return null;
        try
        {
            var (ec, t) = getCurrentModSettings.Invoke(collectionId, modDirectory);
            if (ec != PenumbraApiEc.Success || t == null) return null;
            var (enabled, priority, options, _, _) = t.Value;
            return (enabled, priority, options);
        }
        catch (Exception ex) { log.Error(ex, "GetCurrentModSettingsWithTemp failed for {0}", modDirectory); return null; }
    }

    /// <summary>
    /// <see cref="GetModSettings"/> with whether the settings are inherited from a parent collection and whether a
    /// temporary setting (Glamourer's, typically) is what produced them. Null when the mod is not found or Penumbra is
    /// unavailable. A read on the caller's thread, as <see cref="GetModSettings"/>.
    /// </summary>
    public ModSettingsSnapshot? GetModSettingsSnapshot(Guid collectionId, string modDirectory)
    {
        if (!IsAvailable) return null;
        try
        {
            var (ec, t) = getCurrentModSettings.Invoke(collectionId, modDirectory);
            if (ec != PenumbraApiEc.Success || t == null) return null;
            var (enabled, priority, options, inherited, temporary) = t.Value;
            return new ModSettingsSnapshot(enabled, priority, options, inherited, temporary);
        }
        catch (Exception ex) { log.Error(ex, "GetCurrentModSettingsWithTemp failed for {0}", modDirectory); return null; }
    }

    /// <summary>
    /// One mod's settings as <see cref="GetCollectionModSettings"/> reports them. <paramref name="Temporary"/> is
    /// whether a temporary setting (Glamourer's, typically) is what produced them.
    /// </summary>
    public readonly record struct ModSettingsSnapshot(
        bool Enabled, int Priority, Dictionary<string, List<string>> Options, bool Inherited, bool Temporary);

    /// <summary>
    /// Every configured mod's settings in a collection, in ONE call — keyed by mod directory. Mods the
    /// collection has never configured are absent (they are off). Null when Penumbra is unavailable or the
    /// collection is gone.
    /// </summary>
    /// <param name="ignoreTemporary">True to read the collection's own settings underneath any temporary
    /// ones, which is what a snapshot meant to be written back permanently wants.</param>
    /// <param name="key">The lock whose temporary settings to see. Penumbra hides a temporary setting locked with a
    /// POSITIVE key from every reader but that key's owner, so a caller that locks its own must pass its key to
    /// read them back.</param>
    public Dictionary<string, ModSettingsSnapshot>? GetCollectionModSettings(Guid collectionId, bool ignoreTemporary, int key = 0)
    {
        if (!IsAvailable) return null;
        try
        {
            var (ec, all) = getAllModSettings.Invoke(collectionId, ignoreInheritance: false, ignoreTemporary: ignoreTemporary, key: key);
            if (ec != PenumbraApiEc.Success || all == null) return null;
            var result = new Dictionary<string, ModSettingsSnapshot>(all.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (dir, (enabled, priority, options, inherited, temporary)) in all)
                result[dir] = new ModSettingsSnapshot(enabled, priority, options, inherited, temporary);
            return result;
        }
        catch (Exception ex) { log.Error(ex, "GetAllModSettings failed"); return null; }
    }

    /// <summary>
    /// Drop whatever temporary setting holds a mod in a collection, so its permanent settings show again.
    /// Key 0: Penumbra only refuses a removal when the lock is POSITIVE and not ours, and both Glamourer's
    /// locks and Proteus's own are negative.
    /// </summary>
    public PenumbraApiEc ClearTemporaryModSettings(Guid collectionId, string modDirectory)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try { return OnMainThread(() => removeTemporaryModSettings.Invoke(collectionId, modDirectory), WriteStats); }
        catch (Exception ex) { log.Error(ex, "RemoveTemporaryModSettings failed for {0}", modDirectory); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>
    /// Hold a mod in a temporary state — on/off, priority and options together, since a temporary setting replaces
    /// the whole of it (a group missing from <paramref name="options"/> falls back to its default). The collection's
    /// own settings are untouched and show again when it is removed, and Penumbra forgets it on restart.
    /// <para/>
    /// A positive <paramref name="key"/> locks it: no one else — the player in Penumbra's UI included — can
    /// overwrite or remove it, and only a reader passing that key sees it. A negative one only identifies the
    /// holder, so <see cref="RemoveAllTemporaryModSettings"/> can single it out while anyone may still clear it.
    /// </summary>
    public PenumbraApiEc SetTemporaryModSettings(Guid collectionId, string modDirectory, bool enabled, int priority,
        IReadOnlyDictionary<string, List<string>> options, string source, int key)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try
        {
            var settings = new Dictionary<string, IReadOnlyList<string>>(options.Count);
            foreach (var (group, selected) in options) settings[group] = selected;
            return OnMainThread(() => setTemporaryModSettings.Invoke(collectionId, modDirectory, inherit: false, enabled,
                                                                    priority, settings, source, key), WriteStats);
        }
        catch (Exception ex) { log.Error(ex, "SetTemporaryModSettings failed for {0}", modDirectory); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>A temporary setting on a mod, as Penumbra reports it: who placed it, whether it is locked against us.</summary>
    public readonly record struct TemporaryHold(bool Present, bool Locked, string Source, bool Enabled, int Priority);

    /// <summary>
    /// Whether a temporary setting holds a mod in a collection, and whose it is. Null when Penumbra could not answer
    /// (unavailable, a throw, or an error code other than the ones below). A read on the caller's thread.
    /// </summary>
    public TemporaryHold? QueryTemporaryModSettings(Guid collectionId, string modDirectory)
    {
        if (!IsAvailable) return null;
        try
        {
            var ec = queryTemporaryModSettings.Invoke(collectionId, modDirectory, out var settings, out var source);
            return ToTemporaryHold(ec, settings is { } t ? (t.Enabled, t.Priority) : null, source);
        }
        catch (Exception ex) { log.Error(ex, "QueryTemporaryModSettings failed for {0}", modDirectory); return null; }
    }

    /// <summary>
    /// <see cref="QueryTemporaryModSettings"/>'s answer: Success with settings is a hold (its source); Success with none,
    /// ModMissing or CollectionMissing is no hold; TemporarySettingDisallowed is a positive lock not ours (its source
    /// still named); anything else is unknown (null).
    /// </summary>
    internal static TemporaryHold? ToTemporaryHold(PenumbraApiEc ec, (bool Enabled, int Priority)? settings, string? source)
        => ec switch
        {
            PenumbraApiEc.Success when settings is { } s => new TemporaryHold(true, false, source ?? "", s.Enabled, s.Priority),
            PenumbraApiEc.Success or PenumbraApiEc.ModMissing or PenumbraApiEc.CollectionMissing
                => new TemporaryHold(false, false, "", false, 0),
            PenumbraApiEc.TemporarySettingDisallowed
                => new TemporaryHold(true, true, string.IsNullOrEmpty(source) ? "unknown" : source, false, 0),
            _ => null,
        };

    public enum SettingsReadKind { Ok, None, Failed }

    /// <summary>A settings read that tells "no settings" (the collection never configured the mod) from a failed read.</summary>
    public readonly record struct SettingsRead(SettingsReadKind Kind, ModSettingsSnapshot? Settings);

    /// <summary>
    /// <see cref="GetModSettingsSnapshot"/>, but a failed read (unavailable, a throw, any code but Success) is
    /// <see cref="SettingsReadKind.Failed"/>, never mistaken for <see cref="SettingsReadKind.None"/>.
    /// </summary>
    public SettingsRead ReadModSettings(Guid collectionId, string modDirectory)
    {
        if (!IsAvailable) return new SettingsRead(SettingsReadKind.Failed, null);
        try
        {
            var (ec, t) = getCurrentModSettings.Invoke(collectionId, modDirectory);
            return ToSettingsRead(ec, t is { } v ? new ModSettingsSnapshot(v.Item1, v.Item2, v.Item3, v.Item4, v.Item5) : null);
        }
        catch (Exception ex)
        {
            log.Error(ex, "GetCurrentModSettingsWithTemp failed for {0}", modDirectory);
            return new SettingsRead(SettingsReadKind.Failed, null);
        }
    }

    internal static SettingsRead ToSettingsRead(PenumbraApiEc ec, ModSettingsSnapshot? settings)
        => ec != PenumbraApiEc.Success ? new SettingsRead(SettingsReadKind.Failed, null)
         : settings is { } s ? new SettingsRead(SettingsReadKind.Ok, s)
         : new SettingsRead(SettingsReadKind.None, null);

    /// <summary>Drop every temporary setting in a collection locked with <paramref name="key"/> — and only those.</summary>
    public PenumbraApiEc RemoveAllTemporaryModSettings(Guid collectionId, int key)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try { return OnMainThread(() => removeAllTemporaryModSettings.Invoke(collectionId, key), WriteStats); }
        catch (Exception ex) { log.Error(ex, "RemoveAllTemporaryModSettings failed"); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>Create an empty temporary collection owned by <paramref name="identity"/>; the id is its handle for
    /// assignment, temporary settings and cleanup. Actor-host spike.</summary>
    public (PenumbraApiEc Error, Guid Id) CreateTemporaryCollection(string identity, string name)
    {
        if (!IsAvailable) return (PenumbraApiEc.SystemDisposed, Guid.Empty);
        try { return OnMainThread(() => createTemporaryCollection.Invoke(identity, name), WriteStats); }
        catch (Exception ex) { log.Error(ex, "CreateTemporaryCollection failed"); return (PenumbraApiEc.UnknownError, Guid.Empty); }
    }

    /// <summary>Assign a temporary collection to the actor at <paramref name="actorIndex"/>. Actor-host spike.</summary>
    public PenumbraApiEc AssignTemporaryCollection(Guid collectionId, int actorIndex, bool forceAssignment = true)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try { return OnMainThread(() => assignTemporaryCollection.Invoke(collectionId, actorIndex, forceAssignment), WriteStats); }
        catch (Exception ex) { log.Error(ex, "AssignTemporaryCollection failed"); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>Delete a temporary collection; this unassigns it from any actor using it. Actor-host spike.</summary>
    public PenumbraApiEc DeleteTemporaryCollection(Guid collectionId)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try { return OnMainThread(() => deleteTemporaryCollection.Invoke(collectionId), WriteStats); }
        catch (Exception ex) { log.Error(ex, "DeleteTemporaryCollection failed"); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>
    /// Write one mod's temporary settings into the effective collection of <paramref name="actorIndex"/> (the actor-host
    /// spike assigns our temporary collection first). The key identifies all settings this experiment may remove.
    /// </summary>
    public PenumbraApiEc SetTemporaryModSettingsPlayer(int actorIndex, string modDirectory, bool enabled, int priority,
        IReadOnlyDictionary<string, List<string>> options, string source, int key)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try
        {
            var settings = new Dictionary<string, IReadOnlyList<string>>(options.Count);
            foreach (var (group, selected) in options) settings[group] = selected;
            return OnMainThread(() => setTemporaryModSettingsPlayer.Invoke(actorIndex, modDirectory, inherit: false, enabled,
                priority, settings, source, key), WriteStats);
        }
        catch (Exception ex)
        {
            log.Error(ex, "SetTemporaryModSettingsPlayer failed for {0}", modDirectory);
            return PenumbraApiEc.UnknownError;
        }
    }

    /// <summary>Remove every temporary setting placed on an actor's effective collection with <paramref name="key"/>.</summary>
    public PenumbraApiEc RemoveAllTemporaryModSettingsPlayer(int actorIndex, int key)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try { return OnMainThread(() => removeAllTemporaryModSettingsPlayer.Invoke(actorIndex, key), WriteStats); }
        catch (Exception ex) { log.Error(ex, "RemoveAllTemporaryModSettingsPlayer failed"); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>Redraw one object-table actor. Actor-host spike (the existing helper only redraws index 0).</summary>
    public bool RedrawObject(int actorIndex)
    {
        if (!IsAvailable) return false;
        try { redrawObject.Invoke(actorIndex, RedrawType.Redraw); return true; }
        catch (Exception ex) { log.Error(ex, "RedrawObject failed for {0}", actorIndex); return false; }
    }

    /// <summary>
    /// The local player's whole resource tree as resolved file → the game paths it stands in for, or null
    /// when unavailable. Every file type — the design binding needs skeletons and textures as much as models.
    /// </summary>
    public Dictionary<string, HashSet<string>>? GetActivePlayerResourceMap()
    {
        if (!IsAvailable) return null;
        try
        {
            var results = getGameObjectResourcePaths.Invoke(0);
            var dict = results[0];
            if (dict == null || dict.Count == 0) return null;
            var map = new Dictionary<string, HashSet<string>>(dict.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (resolved, gamePaths) in dict)
                map[resolved] = new HashSet<string>(gamePaths, StringComparer.OrdinalIgnoreCase);
            return map;
        }
        catch (Exception ex) { log.Warning(ex, "GetGameObjectResourcePaths failed (resource map)"); return null; }
    }

    /// <summary>
    /// One actor's loaded resource map: resolved file → the game paths it stands in for. Read-only; framework thread.
    /// Unlike <see cref="GetActivePlayerResourceMap"/> this takes the object-table index, so it can inspect a
    /// non-local character's resources before any actor-specific experiment.
    /// </summary>
    public Dictionary<string, HashSet<string>>? GetObjectResourceMap(int objectIndex)
    {
        if (!IsAvailable || objectIndex < 0 || objectIndex > ushort.MaxValue) return null;
        try
        {
            var results = getGameObjectResourcePaths.Invoke((ushort)objectIndex);
            if (results == null || results.Length == 0 || results[0] is not { Count: > 0 } dict) return null;
            var map = new Dictionary<string, HashSet<string>>(dict.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (resolved, gamePaths) in dict)
                map[resolved] = new HashSet<string>(gamePaths ?? [], StringComparer.OrdinalIgnoreCase);
            return map;
        }
        catch (Exception ex)
        {
            log.Error(ex, "GetGameObjectResourcePaths failed for object {0}", objectIndex);
            return null;
        }
    }

    /// <summary>Resolve a game path to the player's current on-disk file (respects all active mods).</summary>
    public string? ResolvePlayer(string gamePath)
    {
        if (!IsAvailable) return null;
        try
        {
            var resolved = resolvePlayerPath.Invoke(gamePath);
            return string.IsNullOrEmpty(resolved) ? null : resolved;
        }
        catch (Exception ex) { log.Error(ex, "ResolvePlayerPath failed for {0}", gamePath); return null; }
    }

    /// <summary>
    /// <see cref="ResolvePlayer"/> for many paths in one call — each game path to the player's current file, null where
    /// Penumbra gave none. Call on the framework thread: Penumbra resolves the player's collection off the object table.
    /// Null when unavailable or the call failed — not the same as nothing resolving.
    /// </summary>
    public IReadOnlyDictionary<string, string?>? ResolvePlayerPaths(IReadOnlyList<string> gamePaths)
    {
        var map = new Dictionary<string, string?>(gamePaths.Count, StringComparer.OrdinalIgnoreCase);
        if (!IsAvailable) return null;
        if (gamePaths.Count == 0) return map;
        try
        {
            var asked = new string[gamePaths.Count];
            for (int i = 0; i < asked.Length; i++) asked[i] = gamePaths[i];
            var (forward, _) = resolvePlayerPaths.Invoke(asked, []);
            if (forward == null || forward.Length != asked.Length) return null;
            for (int i = 0; i < asked.Length; i++)
                map[asked[i]] = string.IsNullOrEmpty(forward[i]) ? null : forward[i];
            return map;
        }
        catch (Exception ex) { log.Error(ex, "ResolvePlayerPaths failed for {0} path(s)", gamePaths.Count); return null; }
    }

    /// <summary>
    /// Returns the set of material game paths currently loaded by the local player's draw object,
    /// or null when unavailable or the player is not in game.
    /// </summary>
    public HashSet<string>? GetActivePlayerMaterialPaths()
    {
        if (!IsAvailable) return null;
        try
        {
            var results = getGameObjectResourcePaths.Invoke(0);
            var dict = results[0];
            if (dict == null) return null;
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var gamePaths in dict.Values)
                foreach (var p in gamePaths)
                    if (p.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase))
                        paths.Add(p);
            return paths.Count > 0 ? paths : null;
        }
        catch (Exception ex) { log.Warning(ex, "GetGameObjectResourcePaths failed; compositing all materials"); return null; }
    }

    /// <summary>
    /// The set of MODEL (.mdl) game paths currently loaded by the local player's draw object, or null
    /// when unavailable. The second skin uses this to find which gear model is drawn on each slot — the
    /// model loads reliably even when a gear piece's own materials fail or resolve to odd paths, so this
    /// is a sturdier signal than the material snapshot.
    /// </summary>
    public HashSet<string>? GetActivePlayerModelPaths()
    {
        if (!IsAvailable) return null;
        try
        {
            var results = getGameObjectResourcePaths.Invoke(0);
            var dict = results[0];
            if (dict == null) return null;
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var gamePaths in dict.Values)
                foreach (var p in gamePaths)
                    if (p.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
                        paths.Add(p);
            return paths.Count > 0 ? paths : null;
        }
        catch (Exception ex) { log.Warning(ex, "GetGameObjectResourcePaths failed (models)"); return null; }
    }

    /// <summary>
    /// Every meta manipulation active in the local player's collection, in Penumbra's own encoding (base64 of a
    /// gzipped, version-prefixed blob; see <see cref="Services.EqpVisibility.ParsePenumbraEqp"/>), or null when
    /// unavailable. Call on the framework thread: Penumbra resolves the player's collection off the object table.
    /// </summary>
    public string? GetPlayerMetaManipulations()
    {
        if (!IsAvailable) return null;
        try { return getPlayerMetaManipulations.Invoke(); }
        catch (Exception ex) { log.Warning(ex, "GetPlayerMetaManipulations failed"); return null; }
    }

    /// <summary>
    /// The meta manipulations (IMC/EQP/etc.) in the collection applying to one object-table index, in Penumbra's own
    /// encoding, or null when unavailable. Used by the actor publisher to carry the actor's original IMC/EQP state into
    /// its temporary collection; call on the framework thread before assigning the temporary collection.
    /// </summary>
    public string? GetMetaManipulations(int objectIndex)
    {
        if (!IsAvailable) return null;
        try { return getMetaManipulations.Invoke(objectIndex); }
        catch (Exception ex) { log.Warning(ex, "GetMetaManipulations({0}) failed", objectIndex); return null; }
    }

    /// <summary>
    /// The FILES the local player's models are actually loaded from, or null when unavailable — the
    /// resolved side of the same map the getters above read the game-path side of.
    /// <para/>
    /// A file under Penumbra's mods folder names the mod supplying it, which is how the Toggles tab knows
    /// which mods are being worn right now. Resolved paths rather than game paths because a game path says
    /// what is drawn, not who provides it: the same <c>e6116_met.mdl</c> comes from the game or from any one
    /// of several mods depending on the collection.
    /// </summary>
    public HashSet<string>? GetActivePlayerModelFiles()
    {
        if (!IsAvailable) return null;
        try
        {
            var results = getGameObjectResourcePaths.Invoke(0);
            var dict = results[0];
            if (dict == null) return null;
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (resolved, gamePaths) in dict)
                foreach (var p in gamePaths)
                    if (p.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) { files.Add(resolved); break; }
            return files;
        }
        catch (Exception ex) { log.Warning(ex, "GetGameObjectResourcePaths failed (model files)"); return null; }
    }

    /// <summary>
    /// Each file the local player's models are loaded from, keyed by <see cref="BodyShapeReader.PathKey"/>, with
    /// the model game path it stands in for — or null when unavailable. A modded file's own name need not say
    /// which race the model was authored for; the game path it replaces always does.
    /// </summary>
    public Dictionary<string, string>? GetActivePlayerModelGamePaths()
    {
        if (!IsAvailable) return null;
        try
        {
            var results = getGameObjectResourcePaths.Invoke(0);
            var dict = results[0];
            if (dict == null) return null;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (resolved, gamePaths) in dict)
                foreach (var p in gamePaths)
                    if (p.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
                    {
                        map.TryAdd(BodyShapeReader.PathKey(resolved), p);
                        break;
                    }
            return map;
        }
        catch (Exception ex) { log.Warning(ex, "GetGameObjectResourcePaths failed (model game paths)"); return null; }
    }

    /// <summary>
    /// Both path sets from ONE GetGameObjectResourcePaths call.
    /// <para/>
    /// The two getters above make the same IPC call and differ only in which extension they keep, so asking
    /// for both separately pays it twice — and, worse, the two answers can straddle two frames. A caller
    /// deciding "has the draw object stopped changing" must compare readings of the SAME frame or it is
    /// diffing noise, so that caller needs this rather than the pair.
    /// <para/>
    /// Each set is null when empty, matching the getters above: a character that exists always draws
    /// something, so empty means the walk caught the draw object mid-teardown.
    /// </summary>
    public (HashSet<string>? Models, HashSet<string>? Materials) GetActivePlayerResourcePaths()
    {
        if (!IsAvailable) return (null, null);
        try
        {
            var results = getGameObjectResourcePaths.Invoke(0);
            var dict = results[0];
            if (dict == null) return (null, null);
            var models = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var materials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var gamePaths in dict.Values)
                foreach (var p in gamePaths)
                {
                    if (p.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) models.Add(p);
                    else if (p.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase)) materials.Add(p);
                }
            return (models.Count > 0 ? models : null, materials.Count > 0 ? materials : null);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "GetGameObjectResourcePaths failed (combined)");
            return (null, null);
        }
    }

    /// <summary>
    /// Run a change to Penumbra's mods on the main thread, waiting for it from anywhere else.
    /// <para/>
    /// Penumbra does such a change on the calling thread and raises its events there, inline — a reload of an enabled
    /// mod raises <c>ModSettingChanged(Edited)</c> for the player's collection. Every other plugin's handler then runs on
    /// our thread. Glamourer's Unlocks table rewrites the list it is drawing from in that handler, so a composite's
    /// reload from the composite thread crashed its window ("Collection was modified") whenever gear was applied from
    /// it. Penumbra's own UI makes these changes on the main thread, which is what every listener expects.
    /// <para/>
    /// Callers already on the main thread (the UI, event handlers, the import pumps) run straight through. Only the IPC
    /// call moves: the work around it — the composite, the settle polling after a reload — stays where it was.
    /// </summary>
    private T OnMainThread<T>(Func<T> change, Services.PhaseCounter stats)
    {
        var framework = Plugin.Framework;
        if (framework == null || framework.IsInFrameworkUpdateThread) return Timed(change, stats);

        var waited = Services.PhaseCounter.Begin();
        try { return framework.RunOnFrameworkThread(() => Timed(change, stats)).GetAwaiter().GetResult(); }
        finally { MainThreadWaitStats.Stop(waited); }
    }

    private static T Timed<T>(Func<T> change, Services.PhaseCounter stats)
    {
        var t0 = Services.PhaseCounter.Begin();
        try { return change(); }
        finally { stats.Stop(t0); }
    }

    /// <summary>Register a new mod directory with Penumbra.</summary>
    public PenumbraApiEc AddModDirectory(string modDirectory)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try { return OnMainThread(() => addMod.Invoke(modDirectory), WriteStats); }
        catch (Exception ex) { log.Error(ex, "AddMod failed"); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>Remove a mod from Penumbra and delete its folder. Success means the call went through, not that
    /// the folder is gone — Penumbra's own caveat.</summary>
    public PenumbraApiEc DeleteModDirectory(string modDirectory)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try { return OnMainThread(() => deleteMod.Invoke(modDirectory), WriteStats); }
        catch (Exception ex) { log.Error(ex, "DeleteMod failed"); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>File a mod in Penumbra's mod list: <paramref name="path"/> is folders and the mod's name joined by
    /// '/'. ModMissing while Penumbra is still loading a mod just added.</summary>
    public PenumbraApiEc SetModListPath(string modDirectory, string path)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try { return OnMainThread(() => setModPath.Invoke(modDirectory, path), WriteStats); }
        catch (Exception ex) { log.Error(ex, "SetModPath failed"); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>Tell Penumbra to reload a mod from disk. On the main thread — see <see cref="OnMainThread{T}"/>.</summary>
    public PenumbraApiEc ReloadModDirectory(string modDirectory)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try { return OnMainThread(() => reloadMod.Invoke(modDirectory), ReloadStats); }
        catch (Exception ex) { log.Error(ex, "ReloadMod failed"); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>Enable or disable a mod in a collection.</summary>
    public PenumbraApiEc SetModEnabled(Guid collectionId, string modDirectory, bool enabled)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try { return OnMainThread(() => trySetMod.Invoke(collectionId, modDirectory, enabled), WriteStats); }
        catch (Exception ex) { log.Error(ex, "TrySetMod failed"); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>Set a mod's priority in a collection.</summary>
    public PenumbraApiEc SetModPriority(Guid collectionId, string modDirectory, int priority)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try { return OnMainThread(() => trySetModPriority.Invoke(collectionId, modDirectory, priority), WriteStats); }
        catch (Exception ex) { log.Error(ex, "TrySetModPriority failed"); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>
    /// Drop a collection's own setting for a mod, so it takes the setting from the collections it inherits from again
    /// (or none, and is off) — the state it was in before anything wrote a setting of its own there.
    /// </summary>
    public PenumbraApiEc SetModInherited(Guid collectionId, string modDirectory)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try { return OnMainThread(() => tryInheritMod.Invoke(collectionId, modDirectory, inherit: true), WriteStats); }
        catch (Exception ex) { log.Error(ex, "TryInheritMod failed for {0}", modDirectory); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>
    /// Set the selected option(s) for one of a mod's option groups in a collection.
    /// An empty list clears the selection. Uses the single-option API for exactly one selection.
    /// </summary>
    public PenumbraApiEc SetModOption(Guid collectionId, string modDirectory, string groupName, IReadOnlyList<string> options)
    {
        if (!IsAvailable) return PenumbraApiEc.SystemDisposed;
        try
        {
            return OnMainThread(() => options.Count == 1
                ? trySetModSetting.Invoke(collectionId, modDirectory, groupName, options[0])
                : trySetModSettings.Invoke(collectionId, modDirectory, groupName, options), WriteStats);
        }
        catch (Exception ex) { log.Error(ex, "TrySetModSetting(s) failed for {0}/{1}", modDirectory, groupName); return PenumbraApiEc.UnknownError; }
    }

    /// <summary>
    /// Ask Penumbra to redraw the local player. Returns false when the request never reached the game —
    /// Penumbra absent, or the IPC threw — which callers need in order to know whether to expect the
    /// redraw's downstream echoes (see <c>CompositorService.StampOwnRedraw</c>).
    /// </summary>
    /// <summary>
    /// Add or replace a temporary mod in the local player's collection: <paramref name="paths"/> maps game paths
    /// to files on disk. Re-adding the same tag and priority swaps its redirects in place. Nothing is written to
    /// any mod, and Penumbra forgets it on its own restart.
    /// </summary>
    public bool SetPlayerTemporaryMod(string tag, Dictionary<string, string> paths, int priority)
        => GetPlayerCollectionId() is { } collection && SetTemporaryMod(tag, collection, paths, priority);

    /// <summary>
    /// <see cref="SetPlayerTemporaryMod"/> into a named collection. A caller that will take the mod down later keeps
    /// the collection: the player's can change in between, and removing from the new one leaves the mod on the old.
    /// </summary>
    public bool SetTemporaryMod(string tag, Guid collection, Dictionary<string, string> paths, int priority,
        string manipString = "")
    {
        if (!IsAvailable) return false;
        try
        {
            Interlocked.Exchange(ref lastOwnTemporaryModTick, Environment.TickCount64);   // before: the echo can be synchronous
            var ec = OnMainThread(() => addTemporaryMod.Invoke(tag, collection, paths, manipString ?? string.Empty, priority), WriteStats);
            if (ec == PenumbraApiEc.Success) return true;
            log.Warning("[Proteus] AddTemporaryMod {0} -> {1}", tag, ec);
            return false;
        }
        catch (Exception ex) { log.Error(ex, "AddTemporaryMod failed"); return false; }
    }

    /// <summary>Remove a temporary mod from the player's collection as it is NOW — see <see cref="RemoveTemporaryMod"/>.</summary>
    public bool RemovePlayerTemporaryMod(string tag, int priority)
        => GetPlayerCollectionId() is { } collection && RemoveTemporaryMod(tag, collection, priority);

    /// <summary>
    /// Remove a temporary mod from the collection <see cref="SetTemporaryMod"/> put it in. True when it is gone, which
    /// includes a collection deleted since: a caller that kept the collection would otherwise retry it forever.
    /// </summary>
    public bool RemoveTemporaryMod(string tag, Guid collection, int priority)
    {
        if (!IsAvailable) return false;
        try
        {
            Interlocked.Exchange(ref lastOwnTemporaryModTick, Environment.TickCount64);
            var ec = OnMainThread(() => removeTemporaryMod.Invoke(tag, collection, priority), WriteStats);
            return ec is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged or PenumbraApiEc.CollectionMissing;
        }
        catch (Exception ex) { log.Error(ex, "RemoveTemporaryMod failed"); return false; }
    }

    public bool RedrawPlayer()
    {
        if (!IsAvailable) return false;
        try { redrawObject.Invoke(0, RedrawType.Redraw); return true; }
        catch (Exception ex) { log.Error(ex, "RedrawObject failed"); return false; }
    }

    /// <summary>
    /// Bring up Penumbra's window on its Mods tab with <paramref name="modDirectory"/> selected. Runs on the caller's
    /// thread; Penumbra's answer is not checked, and an unknown folder is Penumbra's to handle. Never throws.
    /// </summary>
    public void OpenToMod(string modDirectory)
    {
        if (!IsAvailable) return;
        try { openMainWindow.Invoke(TabType.Mods, modDirectory); }
        catch (Exception ex) { log.Error(ex, "[Proteus] Penumbra's OpenMainWindow call failed"); }
    }

    public void Dispose()
    {
        if (framework != null && drawnWatch != null) framework.Update -= OnFrameworkUpdate;
        modSettingChangedSub.Dispose();
        modAddedSub.Dispose();
        modDeletedSub.Dispose();
        modMovedSub.Dispose();
        disposing.Cancel();
        gameObjectRedrawnSub.Dispose();
        initializedSub.Dispose();
        disposedSub.Dispose();
    }
}
