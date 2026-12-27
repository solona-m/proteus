using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;
using Proteus.Interop;

namespace Proteus.Services;

/// <summary>One worn gear slot as Glamourer reports it for an actor.</summary>
public readonly record struct ActorScopeWorn(string Slot, ulong ItemId);

/// <summary>One mod brought by an actor's worn gear, with the actor's own collection's current state.</summary>
public sealed record ActorScopeBoundMod(
    string ModDirectory,
    bool SettingsKnown,
    bool Enabled,
    bool HasActiveOverlay,
    string SelectedOptions);

/// <summary>One character observation from the M0 read-only roster probe. No state is written.</summary>
public sealed record ActorScopeObservation(
    int Index,
    string Name,
    string Kind,
    bool ObjectValid,
    bool IndividualSet,
    Guid CollectionId,
    string CollectionName,
    bool HasDrawCollection,
    Guid DrawCollectionId,
    string DrawCollectionName,
    bool GearKnown,
    IReadOnlyList<ActorScopeWorn> Worn,
    IReadOnlyList<ActorScopeBoundMod> BoundMods,
    string? Error);

/// <summary>
/// M0 read-only probe for the actor-host spike. Walks the object table's valid <see cref="ICharacter"/>s on the framework
/// thread, reads each actor's effective Penumbra collection, worn gear from Glamourer, the gear bindings that match, and
/// (for bound mods) the collection's current enabled/option state plus whether the selected options resolve an overlay.
/// It writes nothing to Penumbra, Glamourer, config, bindings or mod files.
/// </summary>
public sealed class ActorScopeProbe
{
    private readonly IObjectTable objects;
    private readonly PenumbraBridge penumbra;
    private readonly GlamourerBridge glamourer;
    private readonly SidecarDiscoveryService discovery;
    private readonly GearBindingService gearBindings;

    public ActorScopeProbe(IObjectTable objects, PenumbraBridge penumbra, GlamourerBridge glamourer,
                           SidecarDiscoveryService discovery, GearBindingService gearBindings)
    {
        this.objects = objects;
        this.penumbra = penumbra;
        this.glamourer = glamourer;
        this.discovery = discovery;
        this.gearBindings = gearBindings;
    }

    /// <summary>Read-only scan; call on the framework thread. Returns display/log lines, never throws to the caller.</summary>
    public List<string> Describe()
    {
        var actors = new List<ActorScopeObservation>();
        int length;
        try { length = objects.Length; }
        catch (Exception ex)
        {
            return [$"actor-scope: roster unavailable ({ex.GetType().Name}: {ex.Message})"];
        }

        var bindings = gearBindings.Bindings.ToList();
        var settingsCache = new Dictionary<Guid, Dictionary<string, PenumbraBridge.ModSettingsSnapshot>?>();
        var entriesCache = new Dictionary<Guid, List<OverlayEntry>?>();

        for (var i = 0; i < length; i++)
        {
            try
            {
                if (objects[i] is not ICharacter character) continue;
                bool valid;
                try { valid = character.IsValid(); }
                catch { valid = false; }
                if (!valid) continue;

                string name;
                try { name = character.Name.TextValue; }
                catch { name = "?"; }
                string kind;
                try { kind = character.ObjectKind.ToString(); }
                catch { kind = "?"; }

                var collection = penumbra.GetCollectionForObject(i);
                var objectValid = collection?.ObjectValid ?? false;
                var individualSet = collection?.IndividualSet ?? false;
                var collectionId = collection?.Id ?? Guid.Empty;
                var collectionName = collection?.Name ?? string.Empty;

                nint drawObject = 0;
                try
                {
                    unsafe
                    {
                        var go = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)character.Address;
                        drawObject = (nint)go->DrawObject;
                    }
                }
                catch { drawObject = 0; }
                var drawCollection = drawObject != 0
                    ? penumbra.GetDrawObjectCollection(drawObject, character.Address)
                    : null;

                string? gearError = null;
                Dictionary<string, ulong>? wornMap = null;
                IReadOnlyList<ActorScopeWorn> worn = [];
                var state = glamourer.GetObjectState(i);
                if (state == null)
                    gearError = "Glamourer.GetState returned no state";
                else
                {
                    wornMap = GearBindingPlanner.ReadWorn(state, Array.Empty<string>(), Array.Empty<ulong>(), null);
                    worn = wornMap
                        .Where(kv => kv.Value != 0)
                        .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                        .Select(kv => new ActorScopeWorn(kv.Key, kv.Value))
                        .ToList();
                }

                IReadOnlyList<string> boundDirs = wornMap == null
                    ? Array.Empty<string>()
                    : MatchingModDirectories(wornMap, bindings);
                var bound = ReadBoundMods(boundDirs, collectionId, settingsCache, entriesCache);

                actors.Add(new ActorScopeObservation(i, name, kind, objectValid, individualSet,
                    collectionId, collectionName,
                    drawCollection.HasValue, drawCollection?.Id ?? Guid.Empty, drawCollection?.Name ?? string.Empty,
                    wornMap != null, worn, bound, gearError));
            }
            catch (Exception ex)
            {
                actors.Add(new ActorScopeObservation(i, "?", "?", false, false, Guid.Empty, string.Empty,
                    false, Guid.Empty, string.Empty, false, [], [], ex.GetType().Name + ": " + ex.Message));
            }
        }

        return Format(actors, bindings.Count);
    }

    /// <summary>
    /// Read-only M1 preparation: list one actor's loaded resources (actual file → game paths) so a marker redirect can
    /// target a material/texture the draw object really uses. Writes nothing. Call on the framework thread.
    /// </summary>
    public List<string> DescribeResources(int index)
    {
        var lines = new List<string>();
        try
        {
            if (index < 0 || index >= objects.Length)
                return [$"actor-res: object index {index} is out of range (0..{objects.Length - 1})"];
            if (objects[index] is not ICharacter character || !character.IsValid())
                return [$"actor-res: #{index} is not a valid ICharacter"];

            var name = "?";
            var kind = "?";
            try { name = character.Name.TextValue; } catch { }
            try { kind = character.ObjectKind.ToString(); } catch { }

            nint drawObject = 0;
            try
            {
                unsafe
                {
                    var go = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)character.Address;
                    drawObject = (nint)go->DrawObject;
                }
            }
            catch { drawObject = 0; }

            var collection = penumbra.GetCollectionForObject(index);
            var drawCollection = drawObject != 0
                ? penumbra.GetDrawObjectCollection(drawObject, character.Address)
                : null;
            lines.Add($"actor-res: #{index} | name={Clean(name)} | kind={Clean(kind)} | objectValid={collection?.ObjectValid} "
                    + $"| coll={Clean(collection?.Name ?? "?")}({collection?.Id}) "
                    + $"| drawColl={(drawCollection is { } d ? $"{Clean(d.Name)}({d.Id})" : "none")} "
                    + $"| drawObject=0x{drawObject:X}");

            var map = penumbra.GetObjectResourceMap(index);
            if (map == null)
            {
                lines.Add("actor-res: Penumbra.GetGameObjectResourcePaths returned nothing for this actor");
                return lines;
            }

            var rows = new List<(string Game, string Actual)>();
            foreach (var (actual, gamePaths) in map)
                foreach (var game in gamePaths)
                    if (!string.IsNullOrWhiteSpace(game)) rows.Add((game, actual));

            var byExt = rows.GroupBy(r => Path.GetExtension(r.Game), StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
            lines.Add($"actor-res: mapEntries={map.Count} resourceLinks={rows.Count}; "
                    + string.Join("; ", byExt.Select(g => $"{g.Key}={g.Count()}")));

            foreach (var r in rows
                .Where(r => r.Game.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)
                         || r.Game.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase)
                         || r.Game.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r.Game, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Actual, StringComparer.OrdinalIgnoreCase))
            {
                lines.Add($"actor-res: {Path.GetExtension(r.Game).ToLowerInvariant()} | game={Clean(r.Game)} | actual={Clean(r.Actual)}");
            }
        }
        catch (Exception ex)
        {
            lines.Add($"actor-res: failed ({ex.GetType().Name}: {ex.Message})");
        }
        return lines;
    }

    private List<ActorScopeBoundMod> ReadBoundMods(
        IReadOnlyList<string> boundDirs, Guid collectionId,
        Dictionary<Guid, Dictionary<string, PenumbraBridge.ModSettingsSnapshot>?> settingsCache,
        Dictionary<Guid, List<OverlayEntry>?> entriesCache)
    {
        var result = new List<ActorScopeBoundMod>();
        if (boundDirs.Count == 0) return result;

        Dictionary<string, PenumbraBridge.ModSettingsSnapshot>? settings = null;
        List<OverlayEntry>? entries = null;
        if (collectionId != Guid.Empty)
        {
            if (!settingsCache.TryGetValue(collectionId, out settings))
            {
                settings = penumbra.GetCollectionModSettings(collectionId, ignoreTemporary: false);
                settingsCache[collectionId] = settings;
            }
            if (!entriesCache.TryGetValue(collectionId, out entries))
            {
                try { entries = discovery.DiscoverAll(collectionId); }
                catch { entries = null; }
                entriesCache[collectionId] = entries;
            }
        }

        foreach (var dir in boundDirs)
        {
            var settingsKnown = settings != null;
            var enabled = false;
            var selected = "-";
            if (settings != null && settings.TryGetValue(dir, out var snapshot))
            {
                enabled = snapshot.Enabled;
                selected = FormatOptions(snapshot.Options);
            }

            var hasOverlay = false;
            if (entries != null && enabled)
            {
                var entry = entries.FirstOrDefault(e =>
                    string.Equals(e.ModDirectory, dir, StringComparison.OrdinalIgnoreCase));
                if (entry is { Enabled: true })
                {
                    try { hasOverlay = discovery.ResolveActiveOverlays(entry, collectionId).Count > 0; }
                    catch { hasOverlay = false; }
                }
            }

            result.Add(new ActorScopeBoundMod(dir, settingsKnown, enabled, hasOverlay, selected));
        }

        return result;
    }

    /// <summary>Distinct mod directories brought by worn gear whose bound slot+item matches; case-insensitive, ordinal order.</summary>
    public static IReadOnlyList<string> MatchingModDirectories(
        IReadOnlyDictionary<string, ulong> worn, IEnumerable<GearBinding> bindings)
    {
        var mods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var binding in bindings)
        {
            if (string.IsNullOrEmpty(binding.Slot) || binding.ItemId == 0) continue;
            if (!worn.TryGetValue(binding.Slot, out var itemId) || itemId == 0 || itemId != binding.ItemId) continue;
            foreach (var mod in binding.Mods)
            {
                var dir = mod.ModDirectory?.Trim();
                if (!string.IsNullOrEmpty(dir)) mods.Add(dir);
            }
        }
        return mods.OrderBy(m => m, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>How many observed characters map to each non-empty collection.</summary>
    public static IReadOnlyDictionary<Guid, int> CollectionCounts(IEnumerable<ActorScopeObservation> actors)
        => actors.Where(a => a.CollectionId != Guid.Empty)
            .GroupBy(a => a.CollectionId)
            .ToDictionary(g => g.Key, g => g.Count());

    /// <summary>
    /// A candidate for the first publishing-channel experiment: a non-local valid actor whose collection is unique among
    /// observed characters and whose worn gear brings an enabled mod with at least one active overlay.
    /// </summary>
    public static bool IsCandidate(ActorScopeObservation actor, IReadOnlyDictionary<Guid, int> collectionCounts)
        => actor.Index != 0
        && actor.ObjectValid
        && actor.GearKnown
        && actor.CollectionId != Guid.Empty
        && collectionCounts.TryGetValue(actor.CollectionId, out var count) && count == 1
        && actor.BoundMods.Any(m => m.SettingsKnown && m.Enabled && m.HasActiveOverlay);

    /// <summary>Render the observations as stable, one-line records for logs/chat and tests.</summary>
    public static List<string> Format(IReadOnlyList<ActorScopeObservation> actors, int bindingCount)
    {
        var counts = CollectionCounts(actors);
        var lines = new List<string>
        {
            $"actor-scope: characters={actors.Count} bindings={bindingCount}",
        };

        var collections = actors.Where(a => a.CollectionId != Guid.Empty)
            .GroupBy(a => a.CollectionId)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key)
            .Select(g => $"{Clean(g.First().CollectionName)}({g.Key:D}) x{g.Count()}")
            .ToList();
        lines.Add("actor-scope: collections " + (collections.Count > 0 ? string.Join("; ", collections) : "(none)"));

        foreach (var a in actors.OrderBy(x => x.Index))
        {
            var collection = a.CollectionId == Guid.Empty
                ? "none"
                : $"{Clean(a.CollectionName)}({a.CollectionId:D}) shared={counts.GetValueOrDefault(a.CollectionId)}";
            var draw = !a.HasDrawCollection
                ? "none"
                : a.DrawCollectionId == a.CollectionId
                    ? "same"
                    : $"{Clean(a.DrawCollectionName)}({a.DrawCollectionId:D})";
            var gear = a.Worn.Count == 0 ? "-" : string.Join(",", a.Worn.Select(w => $"{Clean(w.Slot)}:{w.ItemId}"));
            var bound = a.BoundMods.Count == 0
                ? "-"
                : string.Join(";", a.BoundMods.Select(m =>
                    $"{Clean(m.ModDirectory)}[{(m.SettingsKnown ? (m.Enabled ? "on" : "off") : "?")}"
                  + $",overlay={(m.HasActiveOverlay ? "yes" : "no")},opts={Clean(m.SelectedOptions)}]"));
            var candidate = IsCandidate(a, counts) ? "yes" : "no";
            var error = string.IsNullOrEmpty(a.Error) ? "" : $" | error={Clean(a.Error)}";
            lines.Add($"actor-scope: #{a.Index} | name={Clean(a.Name)} | kind={Clean(a.Kind)} | coll={collection} "
                    + $"| valid={a.ObjectValid} individual={a.IndividualSet} | drawColl={draw} | gear={gear} "
                    + $"| bound={bound} | candidate={candidate}{error}");
        }

        return lines;
    }

    private static string FormatOptions(Dictionary<string, List<string>> options)
    {
        var parts = new List<string>();
        foreach (var (group, selected) in options.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var chosen = selected.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            if (chosen.Count == 0) continue;
            parts.Add($"{group}={string.Join("+", chosen)}");
            if (parts.Count == 3) break;
        }
        if (parts.Count == 0) return "-";
        var text = string.Join(", ", parts);
        return text.Length <= 100 ? text : text[..97] + "...";
    }

    private static string Clean(string? value)
        => (value ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Replace('|', '/');
}
