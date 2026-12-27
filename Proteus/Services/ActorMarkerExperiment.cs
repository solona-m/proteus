using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Proteus.Interop;

namespace Proteus.Services;

/// <summary>
/// M2 marker experiment for the actor-host spike. Temporarily gives one non-local actor a private (empty) Penumbra
/// collection. Penumbra refuses temporary settings on temporary collections (TemporarySettingImpossible), so instead of
/// mirroring settings we freeze the actor's currently resolved modded resources into a temporary mod in that collection,
/// then add one magenta marker redirect. Nothing is written to Penumbra's persistent collections, gear bindings, config
/// or mod folders; the only file is a temporary marker texture under %TEMP%. Every run must be ended with
/// <see cref="Stop"/> (or unload, which calls it) so the actor falls back to its original collection.
/// </summary>
public sealed class ActorMarkerExperiment : IDisposable
{
    private const string Identity = "Proteus.ActorScope";
    private const int FreezePriority = 0;
    private const int MarkerPriority = 99;
    private const string FreezeTagPrefix = "ProteusActorScope freeze";
    private const string MarkerTagPrefix = "ProteusActorScope marker";

    private readonly IObjectTable objects;
    private readonly PenumbraBridge penumbra;
    private readonly GlamourerBridge glamourer;
    private readonly TextureLoader textureLoader;
    private readonly GearBindingService gearBindings;
    private readonly IPluginLog log;
    private readonly object gate = new();
    private Run? active;

    private sealed class Run
    {
        public int ActorIndex;
        public string ActorName = "?";
        public nint ActorAddress;
        public Guid OriginalCollection;
        public string OriginalCollectionName = "";
        public Guid TempCollection;
        public string FreezeTag = "";
        public int FrozenResources;
        public string MarkerTag = "";
        public string GamePath = "";
        public string MarkerFile = "";
        public bool MarkerRemoved;
        public bool FreezeRemoved;
        public bool TempDeleted;
    }

    public ActorMarkerExperiment(IObjectTable objects, PenumbraBridge penumbra, GlamourerBridge glamourer,
                                 TextureLoader textureLoader, GearBindingService gearBindings, IPluginLog log)
    {
        this.objects = objects;
        this.penumbra = penumbra;
        this.glamourer = glamourer;
        this.textureLoader = textureLoader;
        this.gearBindings = gearBindings;
        this.log = log;
    }

    public bool IsActive { get { lock (gate) return active != null; } }

    public List<string> Status()
    {
        lock (gate)
        {
            if (active is not { } run) return ["actormarker: off (no active run)"];
            return [$"actormarker: ON actor=#{run.ActorIndex} {run.ActorName}; tempCollection={run.TempCollection:D}; "
                  + $"frozenResources={run.FrozenResources}; markerGamePath={run.GamePath}; run '/proteus actormarker off' to clean up"];
        }
    }

    /// <summary>
    /// Start the marker experiment. Call on the framework thread. Refuses actor 0, requires the actor to have a valid
    /// collection and an enabled bound mod, creates a private temporary collection, freezes the actor's currently resolved
    /// modded resources there, adds the magenta texture redirect, and redraws the actor. Any failure rolls the run back.
    /// </summary>
    public List<string> Start(int actorIndex, string? requestedGamePath = null)
    {
        lock (gate)
        {
            if (active is not null)
                return ["actormarker: already running; run '/proteus actormarker off' first", .. Status()];
            if (actorIndex <= 0)
                return ["actormarker: refusing local player index 0; choose a non-local actor index from /proteus actors"];
            if (actorIndex >= objects.Length)
                return [$"actormarker: object index {actorIndex} is out of range (0..{objects.Length - 1})"];
            if (objects[actorIndex] is not ICharacter character || !character.IsValid())
                return [$"actormarker: #{actorIndex} is not a valid ICharacter"];

            var name = "?";
            try { name = character.Name.TextValue; } catch { }
            var address = character.Address;
            var drawObject = DrawObjectOf(character);

            var coll = penumbra.GetCollectionForObject(actorIndex);
            if (coll is not { ObjectValid: true, Id: var originalId } || originalId == Guid.Empty)
                return [$"actormarker: #{actorIndex} ({name}) has no Penumbra-valid collection; refusing"];

            // Never replace an actor that is already drawn through a different collection (another plugin's temp
            // collection, or a P4/draw mismatch): our cleanup only deletes our own temp id.
            var existingDraw = drawObject != 0
                ? penumbra.GetDrawObjectCollection(drawObject, address)
                : null;
            if (existingDraw is { Id: var existingDrawId } existing && existingDrawId != Guid.Empty
                && existingDrawId != originalId)
                return [$"actormarker: #{actorIndex} ({name}) already draws with {existing.Name}({existingDrawId:D}); "
                      + "refusing to replace an existing temporary/different collection"];

            var state = glamourer.GetObjectState(actorIndex);
            if (state == null)
                return [$"actormarker: #{actorIndex} ({name}) has no Glamourer state; refusing"];
            var worn = GearBindingPlanner.ReadWorn(state, Array.Empty<string>(), Array.Empty<ulong>(), null);
            var boundMods = ActorScopeProbe.MatchingModDirectories(worn, gearBindings.Bindings);
            if (boundMods.Count == 0)
                return [$"actormarker: #{actorIndex} ({name}) is not wearing gear that matches a Proteus binding; refusing"];

            var originalSettings = penumbra.GetCollectionModSettings(originalId, ignoreTemporary: false);
            if (originalSettings == null)
                return [$"actormarker: could not read the mod settings of collection {originalId:D}; refusing"];
            if (!boundMods.Any(d => originalSettings.TryGetValue(d, out var s) && s.Enabled))
                return [$"actormarker: #{actorIndex} ({name}) has no enabled bound mod in {coll.Value.Name}; refusing"];

            var resources = penumbra.GetObjectResourceMap(actorIndex);
            if (resources == null)
                return [$"actormarker: could not read loaded resources for #{actorIndex}; refusing"];
            var gamePaths = resources.Values.SelectMany(v => v).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string? markerPath;
            if (!string.IsNullOrWhiteSpace(requestedGamePath))
            {
                if (!requestedGamePath.Trim().EndsWith(".tex", StringComparison.OrdinalIgnoreCase))
                    return [$"actormarker: only a loaded .tex game path can carry the marker; refusing '{requestedGamePath}'"];
                var wanted = requestedGamePath.Trim().Replace('\\', '/');
                markerPath = gamePaths.FirstOrDefault(p =>
                    string.Equals(p.Replace('\\', '/'), wanted, StringComparison.OrdinalIgnoreCase));
                if (markerPath == null)
                    return [$"actormarker: requested marker path is not in #{actorIndex}'s loaded resources: {requestedGamePath}; refusing"];
            }
            else
            {
                markerPath = ChooseMarkerGamePath(gamePaths);
            }
            if (markerPath == null)
                return [$"actormarker: no .tex resource found on #{actorIndex} to carry the marker; refusing"];
            if (!markerPath.EndsWith(".tex", StringComparison.OrdinalIgnoreCase))
                return [$"actormarker: chosen resource '{markerPath}' is not a .tex; refusing"];
            var freezePaths = BuildFreezePaths(resources, markerPath);

            var markerFile = Path.Combine(Path.GetTempPath(), "ProteusActorScope",
                $"marker-{actorIndex}-{Environment.ProcessId}.tex");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(markerFile)!);
                var rgba = new byte[16 * 16 * 4];
                for (var i = 0; i < rgba.Length; i += 4)
                {
                    rgba[i] = 255;       // R
                    rgba[i + 1] = 0;     // G
                    rgba[i + 2] = 255;   // B
                    rgba[i + 3] = 255;   // A
                }
                if (!textureLoader.WriteTex(rgba, 16, 16, markerFile))
                    return [$"actormarker: could not write marker texture {markerFile}; refusing"];
            }
            catch (Exception ex)
            {
                return [$"actormarker: could not prepare marker texture ({ex.GetType().Name}: {ex.Message}); refusing"];
            }

            var (createEc, tempId) = penumbra.CreateTemporaryCollection(Identity, $"ProteusActorScope #{actorIndex}");
            if (createEc != PenumbraApiEc.Success || tempId == Guid.Empty)
            {
                TryDelete(markerFile);
                return [$"actormarker: CreateTemporaryCollection -> {createEc}; rolled back, nothing changed"];
            }

            var run = new Run
            {
                ActorIndex = actorIndex,
                ActorName = name,
                ActorAddress = address,
                OriginalCollection = originalId,
                OriginalCollectionName = coll.Value.Name,
                TempCollection = tempId,
                GamePath = markerPath,
                MarkerFile = markerFile,
            };

            var assignEc = penumbra.AssignTemporaryCollection(tempId, actorIndex, forceAssignment: true);
            if (assignEc != PenumbraApiEc.Success)
            {
                var deleteEc = penumbra.DeleteTemporaryCollection(tempId);
                TryDelete(markerFile);
                return [$"actormarker: AssignTemporaryCollection -> {assignEc}; cleanup delete temporary collection -> {deleteEc}"];
            }
            // From here on a private temporary collection exists: keep the run visible to Stop() so a failed delete can
            // be retried instead of leaving the actor on an empty collection with no way back through our command.
            active = run;

            var lines = new List<string>
            {
                $"actormarker: actor=#{actorIndex} {name}; originalCollection={coll.Value.Name}({originalId:D}); "
              + $"tempCollection={tempId:D}; drawObject=0x{drawObject:X} address=0x{address:X}",
            };

            if (freezePaths.Count > 0)
            {
                run.FreezeTag = $"{FreezeTagPrefix} #{actorIndex}";
                if (!penumbra.SetTemporaryMod(run.FreezeTag, tempId, freezePaths, FreezePriority))
                {
                    lines.Add("actormarker: AddTemporaryMod(freeze appearance) into the temporary collection was refused");
                    return AbortStart(run, lines);
                }
                run.FrozenResources = freezePaths.Count;
                lines.Add($"actormarker: froze {freezePaths.Count} resolved modded resource(s) of {gamePaths.Count} loaded game path(s) "
                        + $"into the temporary collection at priority {FreezePriority}");
            }
            else
            {
                lines.Add("actormarker: no modded resources needed freezing (target appears vanilla from the resource map)");
            }

            run.MarkerTag = $"{MarkerTagPrefix} #{actorIndex}";
            var markerPaths = new Dictionary<string, string> { [markerPath] = markerFile };
            if (!penumbra.SetTemporaryMod(run.MarkerTag, tempId, markerPaths, MarkerPriority))
            {
                lines.Add("actormarker: AddTemporaryMod(marker) into the temporary collection was refused");
                return AbortStart(run, lines);
            }

            var redrawn = penumbra.RedrawObject(actorIndex);
            lines.Add($"actormarker: marker ON -> {markerPath} <- {markerFile} (priority {MarkerPriority}); redrawn={redrawn}");
            lines.Add("actormarker: expect the magenta marker on this actor only; run '/proteus actormarker off' to restore");
            return lines;
        }
    }

    private List<string> AbortStart(Run run, List<string> lines)
    {
        lines.AddRange(CleanupCore(run, redraw: true));
        if (run.TempDeleted)
        {
            active = null;
            lines.Add("actormarker: rolled back; the actor is back on its original collection");
        }
        else
        {
            lines.Add("actormarker: WARNING — rollback incomplete; run '/proteus actormarker off' to retry cleanup");
        }
        return lines;
    }

    /// <summary>Remove the marker and freeze redirects, delete the temporary collection, then redraw the actor.</summary>
    public List<string> Stop()
    {
        lock (gate)
        {
            if (active is not { } run) return ["actormarker: off (no active run)"];
            var lines = new List<string> { $"actormarker: cleaning up actor #{run.ActorIndex} ({run.ActorName})..." };
            lines.AddRange(CleanupCore(run, redraw: true));
            if (run.TempDeleted)
            {
                active = null;
                lines.Add($"actormarker: OFF — actor #{run.ActorIndex} returned to its original collection; marker file removed");
            }
            else
            {
                lines.Add("actormarker: WARNING — temporary collection deletion was not confirmed; keeping state — retry '/proteus actormarker off'");
            }
            return lines;
        }
    }

    private List<string> CleanupCore(Run run, bool redraw)
    {
        var lines = new List<string>();
        try
        {
            if (run.MarkerTag.Length > 0)
            {
                run.MarkerRemoved = penumbra.RemoveTemporaryMod(run.MarkerTag, run.TempCollection, MarkerPriority);
                lines.Add($"actormarker: remove marker temporary mod -> {run.MarkerRemoved}");
            }
            if (run.FreezeTag.Length > 0)
            {
                run.FreezeRemoved = penumbra.RemoveTemporaryMod(run.FreezeTag, run.TempCollection, FreezePriority);
                lines.Add($"actormarker: remove freeze temporary mod -> {run.FreezeRemoved}");
            }
            var deleteEc = penumbra.DeleteTemporaryCollection(run.TempCollection);
            lines.Add($"actormarker: delete temporary collection {run.TempCollection:D} -> {deleteEc}");
            run.TempDeleted = deleteEc is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged or PenumbraApiEc.CollectionMissing;
            if (redraw)
            {
                var redrawActor = CanRedrawActor(run);
                var redrawn = redrawActor && penumbra.RedrawObject(run.ActorIndex);
                lines.Add($"actormarker: redraw actor #{run.ActorIndex} -> {redrawn}");
            }
        }
        catch (Exception ex)
        {
            log.Error(ex, "[Proteus] actor marker cleanup failed");
            lines.Add($"actormarker: cleanup threw {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            // A live redirect must never point at a deleted file. The marker file can go only once the marker mod is
            // gone, the temporary collection is gone, or no marker mod was ever registered.
            if (run.MarkerTag.Length == 0 || run.MarkerRemoved || run.TempDeleted)
                TryDelete(run.MarkerFile);
            else
                lines.Add("actormarker: keeping marker file because a live redirect may still reference it");
        }
        return lines;
    }

    private bool CanRedrawActor(Run run)
    {
        try
        {
            return run.ActorIndex >= 0 && run.ActorIndex < objects.Length
                && objects[run.ActorIndex] is ICharacter c && c.IsValid() && c.Address == run.ActorAddress;
        }
        catch { return false; }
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

    /// <summary>
    /// Pick a texture from the actor's own loaded resource map for the marker, preferring the body's base/diffuse texture
    /// (largest visible surface) over equipment or other textures. Deterministic, ordinal order.
    /// </summary>
    public static string? ChooseMarkerGamePath(IEnumerable<string> gamePaths)
    {
        var textures = gamePaths
            .Where(p => p.EndsWith(".tex", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (textures.Count == 0) return null;
        return textures
            .OrderByDescending(Score)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .First();
    }

    private static int Score(string gamePath)
    {
        var p = gamePath.Replace('\\', '/');
        var score = 0;
        if (p.Contains("/obj/body/", StringComparison.OrdinalIgnoreCase)) score += 100;
        if (p.EndsWith("_base.tex", StringComparison.OrdinalIgnoreCase)) score += 50;
        else if (p.EndsWith("_d.tex", StringComparison.OrdinalIgnoreCase)) score += 40;
        if (p.Contains("/texture/", StringComparison.OrdinalIgnoreCase)) score += 10;
        if (p.Contains("_norm", StringComparison.OrdinalIgnoreCase) || p.Contains("_mask", StringComparison.OrdinalIgnoreCase))
            score -= 30;
        return score;
    }

    /// <summary>
    /// Build the appearance-freeze map: game path → the already-resolved on-disk file for every anchored modded resource,
    /// excluding the marker's own game path. Vanilla entries (resolved path equals the game path) need no redirect; an
    /// empty temporary collection serves the game's own files. Pure and read-only for tests.
    /// </summary>
    public static Dictionary<string, string> BuildFreezePaths(
        IReadOnlyDictionary<string, HashSet<string>> resourceMap, string? excludeGamePath)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (resolved, gamePaths) in resourceMap)
        {
            if (!Path.IsPathRooted(resolved)) continue;
            foreach (var gamePath in gamePaths)
            {
                if (string.IsNullOrWhiteSpace(gamePath)) continue;
                var normalizedGame = gamePath.Replace('\\', '/');
                if (excludeGamePath != null
                    && string.Equals(normalizedGame, excludeGamePath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(resolved.Replace('\\', '/'), normalizedGame, StringComparison.OrdinalIgnoreCase))
                    continue;
                result[normalizedGame] = resolved;
            }
        }
        return result;
    }

    private void TryDelete(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { log.Debug("[Proteus] actor marker temp cleanup: {0}", ex.Message); }
    }

    public void Dispose()
    {
        Run? run;
        lock (gate) { run = active; }
        if (run is null) return;
        try
        {
            var lines = CleanupCore(run, redraw: true);
            foreach (var l in lines) log.Information("[Proteus] {0}", l);
            lock (gate) { if (run.TempDeleted && ReferenceEquals(active, run)) active = null; }
            if (!run.TempDeleted)
                log.Warning("[Proteus] actor marker cleanup on unload was incomplete; temporary collection {0:D} may remain until Penumbra restarts", run.TempCollection);
        }
        catch (Exception ex) { log.Error(ex, "[Proteus] actor marker dispose cleanup failed"); }
    }
}
