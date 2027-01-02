using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Proteus.Services;

/// <summary>
/// Reads and writes Penumbra's root <c>meta.json</c> mod manifest. From FileVersion 4 it holds the <c>Groups</c>
/// array (array order = priority, lower = higher) and the <c>DefaultData</c> object.
/// Reads fall back to the v3 layout (per-group files, <c>default_mod.json</c>). Writes are v4 only: Proteus never
/// authors v3 and never edits a v3 folder (see <see cref="IsLegacyFolder"/> and <see cref="LegacyFolderException"/>);
/// a current Penumbra migrates such a folder on load. The one exception is a work copy outside Penumbra's mod folder,
/// converted whole by <see cref="MigrateWorkCopy"/> before the headless size set edits it.
/// </summary>
internal static class PenumbraModMeta
{
    public const string MetaFile         = "meta.json";
    public const string LegacyDefaultMod = "default_mod.json";

    /// <summary>The version that moved groups and the default option into meta.json.</summary>
    public const int SingleFileVersion = 4;
    /// <summary>
    /// The format Proteus reads but will not write, and what <see cref="FileVersionOf"/> reports for a manifest with
    /// no version; hence <see cref="IsLegacyFolder"/> asks <see cref="HasReadableManifest"/> first.
    /// </summary>
    public const int LegacyFileVersion = 3;

    // Encoder: Penumbra writes non-ASCII names as themselves, so a rewrite here must not escape them. See ProteusJson.
    private static readonly JsonSerializerOptions WriteOptions =
        new() { WriteIndented = true, Encoder = ProteusJson.Encoder };

    /// <summary>
    /// Whether the folder has a manifest that actually parses; false when missing or corrupt. Unlike
    /// <see cref="ReadFileVersion"/>, separates those from readable, which matters because from
    /// <see cref="SingleFileVersion"/> on the manifest also holds the live redirects.
    /// </summary>
    public static bool HasReadableManifest(string modRoot)
    {
        try
        {
            var path = Path.Combine(modRoot, MetaFile);
            if (!File.Exists(path)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch { return false; }
    }

    /// <summary>
    /// Thrown when a write is asked for against a mod folder still in Penumbra's pre-v4 layout. An exception rather
    /// than a no-op, so a write that cannot happen is never mistaken for success.
    /// </summary>
    public sealed class LegacyFolderException(string modRoot)
        : InvalidOperationException(string.Format(ProteusLoc.Localize("Service.ModMeta.LegacyFolder.Fmt",
            "{0} is a pre-v{1} Penumbra mod folder, which Proteus does not write to."), modRoot, SingleFileVersion));

    /// <summary>
    /// Whether this folder is one Proteus will read but not edit. <see cref="HasReadableManifest"/> is checked
    /// first, so a folder still being created (no manifest yet) doesn't refuse its own first write.
    /// </summary>
    /// <param name="waitIfHeld">Wait out a manifest someone else holds open, as the writers do. False for display-only
    /// callers on the draw or framework thread.</param>
    public static bool IsLegacyFolder(string modRoot, bool waitIfHeld = true)
    {
        var manifest = ReadManifest(modRoot, out bool readable, waitIfHeld: waitIfHeld);
        return readable && FileVersionOf(manifest) < SingleFileVersion;
    }

    /// <summary>
    /// Read the manifest in one parse, throwing <see cref="LegacyFolderException"/> if Proteus will not write to the
    /// folder; the manifest is returned so the write can preserve keys it does not own. Call it where a writer commits
    /// to a format, so a write of nothing stays a no-op.
    /// </summary>
    private static Dictionary<string, JsonElement> ReadManifestForWrite(string modRoot)
    {
        // throwIfHeld: a manifest held open must not read as absent, or the write would replace it. See ManifestInUseException.
        var manifest = ReadManifest(modRoot, out bool readable, waitIfHeld: true, throwIfHeld: true);
        // Readable first: FileVersionOf reports missing and version-less manifests alike.
        if (readable && FileVersionOf(manifest) < SingleFileVersion)
            throw new LegacyFolderException(modRoot);
        return manifest;
    }

    /// <summary>
    /// Bring a folder Proteus owns up to <see cref="SingleFileVersion"/>, folding its <c>default_mod.json</c> into
    /// <c>DefaultData</c> and preserving every other key. A no-op on a v4 folder or one with no manifest. Never used on
    /// someone else's mod (Penumbra migrates those on load). Groups are not folded: Proteus-owned v3 folders have none.
    /// </summary>
    public static void MigrateToCurrent(string modRoot)
    {
        if (!IsLegacyFolder(modRoot)) return;

        // Rewrites the whole manifest from what it read, so a held-open one must not read as empty.
        var manifest = ReadManifest(modRoot, out _, waitIfHeld: true, throwIfHeld: true);
        var (files, manips) = TryReadDefaultData(modRoot)
                           ?? (new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), []);

        // Swaps, under its v3 name; WriteDefaultData writes it back as FileSwaps.
        var swaps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var legacy = Path.Combine(modRoot, LegacyDefaultMod);
            if (File.Exists(legacy))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(legacy));
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("Swaps", out var s)
                    && s.ValueKind == JsonValueKind.Object)
                    foreach (var p in s.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { } to)
                            swaps[p.Name] = to;
            }
        }
        catch { /* unreadable — the redirects above are still worth carrying over */ }

        var name = manifest.TryGetValue("Name", out var n) && n.ValueKind == JsonValueKind.String
            ? n.GetString() ?? Path.GetFileName(modRoot)
            : Path.GetFileName(modRoot);

        // WriteDefaultData stamps SingleFileVersion and preserves unowned keys; CleanLegacyFiles drops default_mod.json.
        WriteDefaultData(modRoot, name, manifest, files, swaps, manips);
        CleanLegacyFiles(modRoot);
    }

    /// <summary>What <see cref="MigrateWorkCopy"/> converted.</summary>
    /// <param name="FromVersion">The FileVersion it had.</param>
    /// <param name="Groups">Group files folded into the manifest.</param>
    /// <param name="Leftover">v3 files left behind because they could not be deleted; the manifest no longer reads them.</param>
    internal sealed record MigrationOutcome(int FromVersion, int Groups, IReadOnlyList<string> Leftover);

    /// <summary>Thrown when <see cref="MigrateWorkCopy"/> will not convert a folder; nothing in it was written.</summary>
    /// <param name="code">"forbidden-root", "manifest-unreadable", "version-too-old" or "migration-failed".</param>
    internal sealed class MigrationRefusedException(string code, string message) : InvalidOperationException(message)
    {
        public string Code { get; } = code;
    }

    /// <summary>
    /// Convert a copy of a v3 mod — the user's own pack, unpacked into a work folder Penumbra never sees — to
    /// <see cref="SingleFileVersion"/> in place, so it can be edited: every <c>group_*.json</c> folded into <c>Groups</c>
    /// in the order Penumbra loads them — by file name, as the folder lists them, so "group_010_" after "group_002_" and
    /// "group_1_a" after both (Penumbra renumbers only FileVersion 1 mods) — and <c>default_mod.json</c> into
    /// <c>DefaultData</c>, its swaps under either name. Each group is kept key for key but its v3 <c>Version</c>, which
    /// Penumbra drops too; every other key of the manifest is kept. Everything is read before anything is written, and
    /// the manifest is written once; only then are the v3 files deleted.
    /// <para/>
    /// Never on an installed mod: a folder at or under <paramref name="forbiddenRoot"/> (Penumbra's mod folder) is
    /// refused, and that rule (<see cref="IsLegacyFolder"/>) stands for every other caller — this is the one way a v3
    /// folder is ever written.
    /// </summary>
    /// <returns>What was converted; null for a folder already at <see cref="SingleFileVersion"/>.</returns>
    /// <exception cref="MigrationRefusedException">Refused, with the folder untouched.</exception>
    internal static MigrationOutcome? MigrateWorkCopy(string modRoot, string forbiddenRoot)
    {
        if (IsAtOrUnder(modRoot, forbiddenRoot))
            throw new MigrationRefusedException("forbidden-root", $"{modRoot} is inside {forbiddenRoot}: only a work copy is converted");
        var manifest = ReadManifest(modRoot, out bool readable, waitIfHeld: true, throwIfHeld: true);
        if (!readable) throw new MigrationRefusedException("manifest-unreadable", $"{MetaFile} could not be read");
        int from = FileVersionOf(manifest);
        if (from >= SingleFileVersion) return null;
        if (from < LegacyFileVersion)
            throw new MigrationRefusedException("version-too-old", $"FileVersion {from} is older than {LegacyFileVersion}");

        // ── read everything first ──
        var groupFiles = Directory.GetFiles(modRoot, "group_*.json")
                                  .Select(f => (Path: f, Name: Path.GetFileName(f)))
                                  .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                                  .ToList();
        var groups = new System.Text.Json.Nodes.JsonArray();
        foreach (var (path, name) in groupFiles)
        {
            if (ParseObject(path) is not { } group)
                throw new MigrationRefusedException("migration-failed", $"{name} is not a group");
            group.Remove("Version");
            groups.Add(group);
        }
        var defaultData = new System.Text.Json.Nodes.JsonObject
        {
            ["Files"] = new System.Text.Json.Nodes.JsonObject(),
            ["FileSwaps"] = new System.Text.Json.Nodes.JsonObject(),
            ["Manipulations"] = new System.Text.Json.Nodes.JsonArray(),
        };
        string legacy = Path.Combine(modRoot, LegacyDefaultMod);
        if (File.Exists(legacy))
        {
            if (ParseObject(legacy) is not { } old)
                throw new MigrationRefusedException("migration-failed", $"{LegacyDefaultMod} could not be read");
            if (old["Files"] is System.Text.Json.Nodes.JsonObject files) defaultData["Files"] = files.DeepClone();
            if ((old["FileSwaps"] ?? old["Swaps"]) is System.Text.Json.Nodes.JsonObject swaps)
                defaultData["FileSwaps"] = swaps.DeepClone();
            if (old["Manipulations"] is System.Text.Json.Nodes.JsonArray manipulations)
                defaultData["Manipulations"] = manipulations.DeepClone();
        }

        // ── one write ──
        var root = new System.Text.Json.Nodes.JsonObject { ["FileVersion"] = SingleFileVersion };
        root["Identifier"] = manifest.TryGetValue("Identifier", out var id) && id.ValueKind == JsonValueKind.String
            ? id.GetString()
            : Guid.NewGuid().ToString();
        foreach (var (key, value) in manifest)
            if (key is not ("FileVersion" or "Identifier" or "Groups" or "DefaultData"))
                root[key] = System.Text.Json.Nodes.JsonNode.Parse(value.GetRawText());
        root["Groups"] = groups;
        root["DefaultData"] = defaultData;
        AtomicWrite(Path.Combine(modRoot, MetaFile), root.ToJsonString(WriteOptions));

        // ── only then the v3 files ──
        var leftover = new List<string>();
        foreach (string path in groupFiles.Select(f => f.Path).Append(legacy).Where(File.Exists))
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { leftover.Add(Path.GetFileName(path)); }
        SweepAtomicTemps(modRoot);
        return new MigrationOutcome(from, groupFiles.Count, leftover);
    }

    private static System.Text.Json.Nodes.JsonObject? ParseObject(string path)
    {
        try { return System.Text.Json.Nodes.JsonNode.Parse(ReadSharedText(path, ReadRetries)) as System.Text.Json.Nodes.JsonObject; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="root"/> or inside it, ignoring case.</summary>
    internal static bool IsAtOrUnder(string path, string root)
    {
        string p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        // A drive or share root keeps its separator ("E:\"): everything on it starts with that, not with "E:\\".
        string prefix = r.EndsWith(Path.DirectorySeparatorChar) ? r : r + Path.DirectorySeparatorChar;
        return string.Equals(p, r, StringComparison.OrdinalIgnoreCase)
            || p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The mod's option groups in <c>Groups</c> array order, as (name, raw element) pairs. Null when there is no v4
    /// <c>Groups</c> array (fall back to v3); empty means v4 with no groups.
    /// </summary>
    public static List<(string Name, JsonElement Group)>? TryReadGroups(string modRoot)
    {
        try
        {
            var path = Path.Combine(modRoot, MetaFile);
            if (!File.Exists(path)) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("Groups", out var groups)
                || groups.ValueKind != JsonValueKind.Array)
                return null;

            var result = new List<(string, JsonElement)>();
            foreach (var g in groups.EnumerateArray())
                if (g.TryGetProperty("Name", out var n) && n.GetString() is { Length: > 0 } name)
                    // Clone: the JsonDocument is disposed when this method returns.
                    result.Add((name, g.Clone()));
            return result;
        }
        catch { return null; /* missing or malformed — fall back to v3 */ }
    }

    /// <summary>
    /// Every element of the mod's v4 <c>Groups</c> array, in array order, nameless ones included — the positions
    /// Penumbra breaks a priority tie by (see <see cref="BodyRetargetWriter.Outranking"/>), which
    /// <see cref="TryReadGroups"/>' named list would shift. Read only. Null when there is no v4 <c>Groups</c> array.
    /// </summary>
    public static List<JsonElement>? TryReadRawGroups(string modRoot)
    {
        try
        {
            var path = Path.Combine(modRoot, MetaFile);
            if (!File.Exists(path)) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("Groups", out var groups)
                || groups.ValueKind != JsonValueKind.Array)
                return null;
            // Clone: the JsonDocument is disposed when this method returns.
            return groups.EnumerateArray().Select(g => g.Clone()).ToList();
        }
        catch { return null; }
    }

    /// <summary>
    /// The mod's always-applied redirects and metadata edits as on disk, in either format — the inverse of
    /// <see cref="WriteRedirects"/>. Null when missing or unparseable, which means "unknown", never "empty".
    /// Manipulations are boxed <see cref="JsonElement"/>s so a read→write cycle preserves them verbatim.
    /// </summary>
    public static (Dictionary<string, string> Files, List<object> Manipulations)? TryReadDefaultData(string modRoot)
    {
        try
        {
            var manifest = ReadManifest(modRoot);
            if (FileVersionOf(manifest) >= SingleFileVersion)
            {
                if (!manifest.TryGetValue("DefaultData", out var dd) || dd.ValueKind != JsonValueKind.Object)
                    return null;
                return ReadFilesAndManipulations(dd);
            }

            var legacy = Path.Combine(modRoot, LegacyDefaultMod);
            if (!File.Exists(legacy)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(legacy));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            return ReadFilesAndManipulations(doc.RootElement);
        }
        catch { return null; /* missing or malformed — "unknown", and the caller must not guess */ }
    }

    /// <summary>Shared shape of the v3 root object and the v4 <c>DefaultData</c> object.</summary>
    private static (Dictionary<string, string> Files, List<object> Manipulations) ReadFilesAndManipulations(
        JsonElement root)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("Files", out var f) && f.ValueKind == JsonValueKind.Object)
            foreach (var p in f.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { } rel)
                    files[p.Name] = rel;

        var manips = new List<object>();
        if (root.TryGetProperty("Manipulations", out var m) && m.ValueKind == JsonValueKind.Array)
            foreach (var e in m.EnumerateArray())
                manips.Add(e.Clone());   // the JsonDocument is disposed when the caller returns

        return (files, manips);
    }

    /// <summary>
    /// Whether the mod puts anything of its own into the game (a redirect, manipulation, IMC group, or non-identity
    /// file swap) in its default data or any option, in either format. Separates pure overlay packs from mods that
    /// also ship content. True when the manifest is missing or unreadable, since false justifies disabling the mod.
    /// </summary>
    public static bool PublishesGameContent(string modRoot)
    {
        try
        {
            var manifest = ReadManifest(modRoot);
            if (manifest.Count == 0) return true;   // unreadable — see the remarks

            if (FileVersionOf(manifest) >= SingleFileVersion)
            {
                if (manifest.TryGetValue("DefaultData", out var dd) && HasGameContent(dd)) return true;
                if (manifest.TryGetValue("Groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
                    foreach (var g in groups.EnumerateArray())
                        if (GroupHasGameContent(g))
                            return true;
                return false;
            }

            var legacy = Path.Combine(modRoot, LegacyDefaultMod);
            if (File.Exists(legacy))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(legacy));
                if (HasGameContent(doc.RootElement)) return true;
            }

            foreach (var file in Directory.EnumerateFiles(modRoot, "group_*.json"))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (GroupHasGameContent(doc.RootElement)) return true;
            }

            return false;
        }
        catch { return true; /* see the remarks — an unreadable folder is not one to disable */ }
    }

    /// <summary>
    /// One group, in either format: an <c>Imc</c> group edits the game by existing; a <c>Combining</c> group keeps its
    /// redirects in a parallel <c>Containers</c> array; every other kind keeps them on the options.
    /// </summary>
    private static bool GroupHasGameContent(JsonElement group)
    {
        if (group.ValueKind != JsonValueKind.Object) return false;

        if (group.TryGetProperty("Type", out var t) && t.ValueKind == JsonValueKind.String
            && string.Equals(t.GetString(), "Imc", StringComparison.OrdinalIgnoreCase))
            return true;

        if (group.TryGetProperty("Containers", out var containers) && containers.ValueKind == JsonValueKind.Array)
            foreach (var c in containers.EnumerateArray())
                if (HasGameContent(c))
                    return true;

        if (!group.TryGetProperty("Options", out var opts) || opts.ValueKind != JsonValueKind.Array)
            return false;
        foreach (var o in opts.EnumerateArray())
            if (HasGameContent(o))
                return true;
        return false;
    }

    /// <summary>Shared shape of one option, the v3 root object and the v4 <c>DefaultData</c> object.</summary>
    private static bool HasGameContent(JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object) return false;

        if (o.TryGetProperty("Files", out var f) && f.ValueKind == JsonValueKind.Object
            && f.EnumerateObject().Any())
            return true;

        if (o.TryGetProperty("Manipulations", out var m) && m.ValueKind == JsonValueKind.Array
            && m.EnumerateArray().Any())
            return true;

        if (o.TryGetProperty("FileSwaps", out var s) && s.ValueKind == JsonValueKind.Object)
            foreach (var p in s.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String
                    && !string.Equals(p.Value.GetString(), p.Name, StringComparison.OrdinalIgnoreCase))
                    return true;

        return false;
    }

    /// <summary>
    /// One file the mod publishes: the game path it claims, the file backing it (relative to the mod root),
    /// and where in the mod that claim is made.
    /// </summary>
    /// <param name="Source">"" for the mod's default data, else "Group" or "Group / Option": shown to the user, and used
    /// as the place's identity where only which place matters (the matcap tool's own-option material lookup).</param>
    public readonly record struct Redirect(string GamePath, string File, string Source);

    /// <summary>
    /// Every file redirect in the mod — default data, every option and Combining container — in either format.
    /// Not deduplicated by game path: an edit must reach every option's file. Empty (not null) when unreadable.
    /// </summary>
    public static List<Redirect> ReadAllRedirects(string modRoot) => ReadAllRedirectsCore(modRoot, strict: false, out _);

    /// <summary>
    /// <see cref="ReadAllRedirects"/> for a caller that must not mistake an unreadable mod for one with no files: null
    /// when the manifest is missing, held open past a short wait, malformed, structurally wrong, or a legacy group file
    /// fails to parse. Waits briefly on a held manifest, so not for the framework thread.
    /// </summary>
    public static List<Redirect>? TryReadAllRedirects(string modRoot)
    {
        var found = ReadAllRedirectsCore(modRoot, strict: true, out bool failed);
        return failed ? null : found;
    }

    /// <summary>
    /// <see cref="TryReadAllRedirects"/> that never waits: null at once on a held, malformed or half-read manifest or
    /// group file. Safe on the framework thread (#122's forced trace of a worn own refit).
    /// </summary>
    public static List<Redirect>? TryReadAllRedirectsNow(string modRoot)
    {
        var found = ReadAllRedirectsCore(modRoot, strict: true, out bool failed, waitIfHeld: false);
        return failed ? null : found;
    }

    /// <param name="strict">False is <see cref="ReadAllRedirects"/>' path exactly: no wait on a held manifest, and a
    /// failure part-way returns what was read so far. True waits on a held manifest (unless
    /// <paramref name="waitIfHeld"/> is false) and reports every failure.</param>
    private static List<Redirect> ReadAllRedirectsCore(string modRoot, bool strict, out bool failed, bool waitIfHeld = true)
    {
        failed = false;
        var found = new List<Redirect>();
        try
        {
            Dictionary<string, JsonElement> manifest;
            if (strict)
            {
                manifest = ReadManifest(modRoot, out bool readable, waitIfHeld: waitIfHeld);
                if (!readable) { failed = true; return found; }
            }
            else manifest = ReadManifest(modRoot);

            if (FileVersionOf(manifest) >= SingleFileVersion)
            {
                if (manifest.TryGetValue("DefaultData", out var dd))
                {
                    if (strict && dd.ValueKind != JsonValueKind.Object) { failed = true; return found; }
                    AddFiles(dd, "", found);
                }
                if (manifest.TryGetValue("Groups", out var groups))
                {
                    if (groups.ValueKind == JsonValueKind.Array)
                        foreach (var g in groups.EnumerateArray())
                            AddGroup(g, found);
                    else if (strict) { failed = true; return found; }
                }
                return found;
            }

            var legacy = Path.Combine(modRoot, LegacyDefaultMod);
            if (File.Exists(legacy))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(legacy));
                AddFiles(doc.RootElement, "", found);
            }
            foreach (var file in Directory.EnumerateFiles(modRoot, "group_*.json"))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                AddGroup(doc.RootElement, found);
            }
        }
        catch { failed = true; /* missing or malformed — ReadAllRedirects' caller shows what was read */ }
        return found;
    }

    private static void AddGroup(JsonElement group, List<Redirect> into)
    {
        if (group.ValueKind != JsonValueKind.Object) return;
        var name = group.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "";

        // A Combining group's files hang off a parallel Containers array, one per flag combination, named by ordinal.
        if (group.TryGetProperty("Containers", out var containers)
            && containers.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (var c in containers.EnumerateArray())
                AddFiles(c, $"{name} / #{++i}", into);
        }

        if (!group.TryGetProperty("Options", out var opts) || opts.ValueKind != JsonValueKind.Array) return;
        foreach (var o in opts.EnumerateArray())
        {
            var option = o.ValueKind == JsonValueKind.Object && o.TryGetProperty("Name", out var on)
                ? on.GetString() ?? "" : "";
            AddFiles(o, option.Length > 0 ? $"{name} / {option}" : name, into);
        }
    }

    private static void AddFiles(JsonElement owner, string source, List<Redirect> into)
    {
        if (owner.ValueKind != JsonValueKind.Object) return;
        if (!owner.TryGetProperty("Files", out var f) || f.ValueKind != JsonValueKind.Object) return;
        foreach (var p in f.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } rel)
                into.Add(new Redirect(p.Name, rel, source));
    }

    /// <summary>The <c>Options[].Name</c> values of <paramref name="group"/>, in order.</summary>
    public static List<string> ReadOptionNames(JsonElement group)
    {
        var names = new List<string>();
        if (!group.TryGetProperty("Options", out var opts) || opts.ValueKind != JsonValueKind.Array)
            return names;
        foreach (var o in opts.EnumerateArray())
            if (o.TryGetProperty("Name", out var n) && n.GetString() is { } s)
                names.Add(s);
        return names;
    }

    /// <summary>
    /// The manifest's top-level keys, cloned so they outlive the parse. Empty when there is no manifest or it can't
    /// be read.
    /// </summary>
    private static Dictionary<string, JsonElement> ReadManifest(string modRoot)
        => ReadManifest(modRoot, out _);

    /// <inheritdoc cref="ReadManifest(string)"/>
    /// <param name="readable">Whether a manifest was there and parsed as an object; an empty dictionary alone can't
    /// tell no manifest from <c>{}</c>.</param>
    /// <param name="waitIfHeld">Retry for a moment while the manifest is held open by someone else.</param>
    /// <param name="throwIfHeld">Throw <see cref="ManifestInUseException"/> when the manifest exists but stays held
    /// open, instead of answering "no manifest". Every writer passes it.</param>
    private static Dictionary<string, JsonElement> ReadManifest(
        string modRoot, out bool readable, bool waitIfHeld = false, bool throwIfHeld = false)
    {
        readable = false;
        var preserved = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var path = Path.Combine(modRoot, MetaFile);

        string text;
        try
        {
            if (!File.Exists(path)) return preserved;
            text = ReadSharedText(path, waitIfHeld ? ReadRetries : 0);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return preserved;   // gone between the check and the read: genuinely no manifest
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (throwIfHeld) throw new ManifestInUseException(path, ex);
            return preserved;
        }
        catch { return preserved; }

        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return preserved;

            readable = true;
            foreach (var p in doc.RootElement.EnumerateObject())
                preserved[p.Name] = p.Value.Clone();
        }
        // Read but unparseable: treated as no manifest, so the managed mod's next write rebuilds it.
        catch { }
        return preserved;
    }

    /// <summary>
    /// Thrown when a writer finds <c>meta.json</c> present but held open past every retry. Refusing costs one write;
    /// overwriting with a fresh manifest would lose the mod.
    /// </summary>
    public sealed class ManifestInUseException(string path, Exception inner)
        : IOException(string.Format(ProteusLoc.Localize("Service.ModMeta.InUse.Fmt",
            "{0} is in use by another program and could not be read, so it was not rewritten."), path), inner);

    /// <summary>
    /// Throw <see cref="ManifestInUseException"/> when the manifest is there but stays held open past the retries: for a
    /// caller whose own read is lenient and would take a held file for an empty mod, or that is about to have Penumbra
    /// reload the mod (#173). A mod with no manifest does not throw. Waits up to about 1.5 s: never on the framework thread.
    /// </summary>
    internal static void ThrowIfHeld(string modRoot) => ReadManifest(modRoot, out _, waitIfHeld: true, throwIfHeld: true);

    /// <summary>How many times a held manifest is re-read, backing off from 50 ms (about 1.5 s, matching
    /// <see cref="AtomicWrite"/>).</summary>
    private const int ReadRetries = 5;

    /// <summary>
    /// The file's text, retrying while another program holds it. Shared read and write/delete, so Penumbra's
    /// own saves and a replace can proceed while this reads.
    /// </summary>
    private static string ReadSharedText(string path, int retries)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                                              FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(fs);
                return reader.ReadToEnd();
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { throw; }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && i < retries)
            {
                Thread.Sleep(50 << i);
            }
        }
    }

    /// <summary>The <c>FileVersion</c> in an already-read manifest, defaulting to <see cref="LegacyFileVersion"/>.</summary>
    private static int FileVersionOf(Dictionary<string, JsonElement> manifest)
        => manifest.TryGetValue("FileVersion", out var v) && v.ValueKind == JsonValueKind.Number
        && v.TryGetInt32(out var n) ? n : LegacyFileVersion;

    /// <summary>
    /// The folder's declared <c>FileVersion</c>, or <see cref="LegacyFileVersion"/> when there is no manifest or it
    /// can't be read. Penumbra rewrites this field when it migrates a mod on load.
    /// </summary>
    public static int ReadFileVersion(string modRoot)
        => FileVersionOf(ReadManifest(modRoot));

    /// <summary>
    /// A fresh manifest at <see cref="SingleFileVersion"/>, written by every importer before its first
    /// <see cref="WriteRedirects"/>, so those folders never read as <see cref="IsLegacyFolder"/>.
    /// </summary>
    /// <param name="version">The mod's own version string, when the source carries one (an imported pack).</param>
    /// <param name="website">The mod's home page, when the source carries one.</param>
    public static string NewMetaJson(string name, string author, string description,
        string? version = null, string? website = null)
        => JsonSerializer.Serialize(new
        {
            FileVersion = SingleFileVersion,
            Name        = name,
            Author      = author,
            Description = description,
            Version     = version ?? "",
            Website     = website ?? "",
            ModTags     = Array.Empty<string>(),
        }, WriteOptions);

    /// <summary>
    /// Writes one single-select option group whose options carry no redirects: it exists so Penumbra shows a
    /// selector, which Proteus reads back through <c>OverlayOptionGroup.PenumbraGroupName</c>.
    /// <paramref name="index"/> is the group's 0-based ordinal (lower = higher priority); it is spliced at exactly
    /// that array position, and past the end appends. A same-named group is replaced.
    /// </summary>
    public static void WriteSingleSelectGroup(
        string modRoot, int index, string name, IReadOnlyList<string> optionNames, int defaultIndex)
    {
        if (optionNames.Count == 0) return;
        if (defaultIndex < 0 || defaultIndex >= optionNames.Count) defaultIndex = 0;
        Write(modRoot, index, name, optionNames, "Single", defaultIndex);
    }

    /// <summary>
    /// The multi-select counterpart: <paramref name="defaultSettings"/> is a bitmask over the options (bit 0 = first),
    /// not an index. Ordinals and replacement work as in <see cref="WriteSingleSelectGroup"/>.
    /// </summary>
    public static void WriteMultiSelectGroup(
        string modRoot, int index, string name, IReadOnlyList<string> optionNames, ulong defaultSettings = 0)
    {
        if (optionNames.Count == 0) return;
        Write(modRoot, index, name, optionNames, "Multi", (long)defaultSettings);
    }

    /// <summary>
    /// Writes an <c>Imc</c> group: checkboxes over one item's attribute bits, editing the game directly (it works with
    /// Proteus off). <paramref name="entry"/> must be the item's real entry (see <see cref="ImcEntrySource"/>) with the
    /// new bits cleared, since Penumbra replaces the whole entry. Each option's bit must lie outside the entry's mask,
    /// so the meaning is the same whether Penumbra combines by OR or XOR.
    /// </summary>
    /// <param name="defaultSettings">Bitmask over the options (bit 0 = first). Ship with every bit set so the mod looks
    /// unchanged until one is unticked.</param>
    /// <param name="priority">
    /// Must beat any other <c>Imc</c> group in the mod for the same identifier: Penumbra applies only the highest.
    /// See <see cref="ImcEntrySource.MaxPriorityFor"/>.
    /// </param>
    public static void WriteImcGroup(
        string modRoot, int index, string name, ImcIdentifier identifier, ImcEntry entry,
        IReadOnlyList<(string Name, ushort Mask)> options, ulong defaultSettings, int priority = 0)
    {
        if (options.Count == 0) return;

        var group = new Dictionary<string, object>
        {
            ["Type"] = "Imc",
            ["Name"] = name,
            ["Description"] = "",
            ["Priority"] = priority,
            ["DefaultSettings"] = defaultSettings,

            // AllVariants: the worn variant can't be known from a mod folder. OnlyAttributes: Penumbra then sources
            // each variant's own entry and replaces only the attribute mask. DefaultEntry is the fallback for a
            // variant the game has no entry for.
            ["AllVariants"] = true,
            ["OnlyAttributes"] = true,
            ["Identifier"] = new Dictionary<string, object>
            {
                ["ObjectType"] = identifier.ObjectType,
                ["PrimaryId"] = identifier.PrimaryId,
                ["Variant"] = identifier.Variant,
                ["EquipSlot"] = identifier.EquipSlot,
            },
            ["DefaultEntry"] = new Dictionary<string, object>
            {
                ["MaterialId"] = entry.MaterialId,
                ["DecalId"] = entry.DecalId,
                ["VfxId"] = entry.VfxId,
                ["MaterialAnimationId"] = entry.MaterialAnimationId,
                ["AttributeMask"] = entry.AttributeMask,
                ["SoundId"] = entry.SoundId,
            },
            ["Options"] = options
                .Select(o => new Dictionary<string, object> { ["Name"] = o.Name, ["AttributeMask"] = o.Mask })
                .ToList(),
        };

        if (index < 0) index = 0;

        WriteGroupIntoManifest(modRoot, ReadManifestForWrite(modRoot), index, name, _ => group);
    }

    /// <summary>
    /// Put <paramref name="ours"/> into an IMC group the mod already has, since Penumbra keeps only one group per IMC
    /// identifier (see <see cref="ImcEntrySource.AppliedGroupFor"/>). Every property is carried over raw; only
    /// <c>Options</c>, <c>DefaultSettings</c> and <c>DefaultEntry.AttributeMask</c> are rewritten.
    /// </summary>
    /// <param name="target">The group as read. Rewritten in place, at its own ordinal and under its own name.</param>
    /// <param name="ours">Our options, in the order they should appear, each carrying a single bit.</param>
    /// <param name="ownedNames">Option names Proteus owns, dropped before <paramref name="ours"/> is appended, so a
    /// rewrite replaces rather than duplicates.</param>
    /// <param name="entryMask">What <c>DefaultEntry</c>'s <c>AttributeMask</c> becomes: our bits cleared on
    /// a write, the author's original restored on a revert. Null leaves it as it is.</param>
    /// <param name="entryIfAbsent">Used only when the group has no <c>DefaultEntry</c>; one must exist so our bit sits
    /// outside the default mask (see <see cref="WriteImcGroup"/>).</param>
    /// <returns>False when the merge would leave the group with no options; nothing is written and the caller deletes
    /// the group.</returns>
    internal static bool MergeImcGroup(
        string modRoot, GroupRef target,
        IReadOnlyList<(string Name, ushort Mask)> ours,
        IReadOnlySet<string> ownedNames,
        ushort? entryMask,
        ImcEntry entryIfAbsent)
    {
        // Read and refuse up front, before any option work, then reuse the same manifest for the write.
        var manifest = ReadManifestForWrite(modRoot);

        // Kept options, each with the index it USED to sit at, so DefaultSettings can follow them.
        var kept = new List<(JsonElement Option, int OldIndex)>();
        if (target.Group.TryGetProperty("Options", out var opts) && opts.ValueKind == JsonValueKind.Array)
        {
            int at = 0;
            foreach (var o in opts.EnumerateArray())
            {
                int old = at++;
                var name = o.TryGetProperty("Name", out var n) ? n.GetString() : null;
                if (name != null && ownedNames.Contains(name)) continue;
                kept.Add((o, old));
            }
        }
        if (kept.Count == 0 && ours.Count == 0) return false;

        // DefaultSettings is a bitmask over option index: rebuilt so each survivor keeps its bit at its new position,
        // and every option of ours ships ticked.
        ulong oldDefaults = target.Group.TryGetProperty("DefaultSettings", out var ds)
                         && ds.ValueKind == JsonValueKind.Number && ds.TryGetUInt64(out var v) ? v : 0;
        ulong defaults = 0;
        for (int i = 0; i < kept.Count; i++)
            if (kept[i].OldIndex < 64 && (oldDefaults & (1UL << kept[i].OldIndex)) != 0)
                defaults |= 1UL << i;
        for (int i = 0; i < ours.Count; i++)
        {
            int at = kept.Count + i;
            if (at < 64) defaults |= 1UL << at;
        }

        var options = new List<object>(kept.Count + ours.Count);
        foreach (var (o, _) in kept) options.Add(o);
        foreach (var (name, mask) in ours)
            options.Add(new Dictionary<string, object> { ["Name"] = name, ["AttributeMask"] = mask });

        var merged = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var p in target.Group.EnumerateObject())
            if (p.Name is not ("Options" or "DefaultSettings" or "DefaultEntry"))
                merged[p.Name] = p.Value;

        merged["DefaultSettings"] = defaults;
        merged["Options"] = options;
        if (MergedEntry(target.Group, entryMask, entryIfAbsent) is { } defaultEntry)
            merged["DefaultEntry"] = defaultEntry;

        // Replaced by name and spliced at its own ordinal, so the group keeps its position.
        WriteGroupIntoManifest(modRoot, manifest, target.Index, target.Name, _ => merged);
        return true;
    }

    /// <summary>
    /// The group's own <c>DefaultEntry</c> with its attribute mask replaced, or a fresh one from
    /// <paramref name="fallback"/> when it has none. Other fields are carried over untouched.
    /// </summary>
    private static object? MergedEntry(JsonElement group, ushort? mask, ImcEntry fallback)
    {
        // No entry and no mask (a revert): synthesising one would hand the item MaterialId 0.
        if (mask is null
            && (!group.TryGetProperty("DefaultEntry", out var none) || none.ValueKind != JsonValueKind.Object))
            return null;

        if (!group.TryGetProperty("DefaultEntry", out var e) || e.ValueKind != JsonValueKind.Object)
            return new Dictionary<string, object>
            {
                ["MaterialId"] = fallback.MaterialId,
                ["DecalId"] = fallback.DecalId,
                ["VfxId"] = fallback.VfxId,
                ["MaterialAnimationId"] = fallback.MaterialAnimationId,
                ["AttributeMask"] = (ushort)((mask ?? fallback.AttributeMask) & 0x3FF),
                ["SoundId"] = fallback.SoundId,
            };

        var entry = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var p in e.EnumerateObject())
            if (p.Name != "AttributeMask")
                entry[p.Name] = p.Value;

        entry["AttributeMask"] = mask is { } m
            ? (ushort)(m & 0x3FF)
            : (ushort)((e.TryGetProperty("AttributeMask", out var a) && a.TryGetInt32(out var cur) ? cur : 0)
                       & 0x3FF);
        return entry;
    }

    /// <summary>
    /// Set one <c>Imc</c> group's <c>DefaultEntry.AttributeMask</c> and change nothing else: every other property,
    /// option and <c>DefaultSettings</c> is carried over raw, and the group stays where it is. The group is looked up
    /// by name in a manifest read NOW, never from an earlier read, so a group Penumbra deleted or changed meanwhile is
    /// neither brought back nor written over with a stale copy. Nothing is written — false — when no group, or more
    /// than one, has the name, when it is not <c>Imc</c>, when it edits another item than set
    /// <paramref name="setId"/>'s <paramref name="equipSlot"/> (<see cref="ImcEntrySource.Matches"/>), when it has no
    /// <c>DefaultEntry</c> object, or when the mask is already <paramref name="mask"/>. Never inserts a group.
    /// </summary>
    internal static bool SetImcDefaultMask(string modRoot, string groupName, int setId, string equipSlot, ushort mask)
    {
        var manifest = ReadManifestForWrite(modRoot);
        if (!manifest.TryGetValue("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array) return false;

        JsonElement? found = null;
        int at = -1, index = 0, matches = 0;
        foreach (var g in groups.EnumerateArray())
        {
            int i = index++;
            if (g.ValueKind != JsonValueKind.Object
                || !g.TryGetProperty("Name", out var n) || n.ValueKind != JsonValueKind.String
                || !string.Equals(n.GetString(), groupName, StringComparison.OrdinalIgnoreCase)) continue;
            matches++;
            found = g;
            at = i;
        }
        // A duplicate name would be dropped by the rewrite (WriteGroupIntoManifest replaces by name): never.
        if (matches != 1 || found is not { } group) return false;
        if (!group.TryGetProperty("Type", out var t) || !string.Equals(t.GetString(), "Imc", StringComparison.OrdinalIgnoreCase))
            return false;
        // A same-named group for another item is never ours to write.
        if (!ImcEntrySource.Matches(group, setId, equipSlot)) return false;
        if (!group.TryGetProperty("DefaultEntry", out var e) || e.ValueKind != JsonValueKind.Object) return false;
        int current = e.TryGetProperty("AttributeMask", out var a) && a.TryGetInt32(out var c) ? c & 0x3FF : 0;
        if (current == (mask & 0x3FF)) return false;

        var rewritten = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var p in group.EnumerateObject())
            rewritten[p.Name] = p.Value;
        rewritten["DefaultEntry"] = MergedEntry(group, mask, default)!;

        var name = group.GetProperty("Name").GetString()!;
        WriteGroupIntoManifest(modRoot, manifest, at, name, _ => rewritten);
        return true;
    }

    /// <summary>
    /// The manifest's text, or null when it is missing or could not be read (held open past
    /// <paramref name="waitIfHeld"/>'s retries, or any IO error). Read-only; for callers that must tell "unreadable"
    /// from "no groups" (<see cref="ImcEntrySource.TryReadManifestImc"/>).
    /// </summary>
    internal static string? TryReadManifestText(string modRoot, bool waitIfHeld)
    {
        try
        {
            var path = Path.Combine(modRoot, MetaFile);
            if (!File.Exists(path)) return null;
            return ReadSharedText(path, waitIfHeld ? ReadRetries : 0);
        }
        catch { return null; }
    }

    /// <summary>
    /// How many option groups the mod has: the ordinal that appends one at the end. Zero when there is no readable
    /// <c>Groups</c> array.
    /// </summary>
    public static int GroupCount(string modRoot) => TryReadGroups(modRoot)?.Count ?? 0;

    /// <summary>Which item an IMC edit names. Equipment and accessories only — see <see cref="ImcEntrySource.ImcPathFor"/>.</summary>
    public readonly record struct ImcIdentifier(string ObjectType, int PrimaryId, int Variant, string EquipSlot);

    /// <summary>
    /// One option group as it sits in the manifest, with what a rewrite needs to put it back where it was.
    /// </summary>
    /// <param name="Index">Its position in the whole <c>Groups</c> array, not among groups of its kind.</param>
    /// <param name="Group">The raw element, so a rewrite can preserve fields it doesn't own — see <see cref="MergeImcGroup"/>.</param>
    public readonly record struct GroupRef(string Name, int Index, JsonElement Group);

    /// <summary>
    /// Remove the group of this name; a missing name is not an error.
    /// </summary>
    public static void DeleteGroup(string modRoot, string name)
    {
        var manifest = ReadManifestForWrite(modRoot);
        if (!manifest.TryGetValue("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return;
        var others = groups.EnumerateArray()
            .Where(g => !(g.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String
                          && string.Equals(n.GetString(), name, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, ProteusJson.WriterOptions))
        {
            w.WriteStartObject();
            foreach (var (key, value) in manifest)
            {
                if (key == "Groups") continue;
                w.WritePropertyName(key);
                value.WriteTo(w);
            }
            w.WritePropertyName("Groups");
            w.WriteStartArray();
            foreach (var g in others) g.WriteTo(w);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        AtomicWrite(Path.Combine(modRoot, MetaFile), System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }

    private static void Write(
        string modRoot, int index, string name, IReadOnlyList<string> optionNames, string type, long defaultSettings)
    {
        if (index < 0) index = 0;

        WriteGroupIntoManifest(modRoot, ReadManifestForWrite(modRoot), index, name,
            slot => BuildGroup(slot, name, optionNames, type, defaultSettings));
    }

    /// <summary>One option of a group that publishes files.</summary>
    /// <param name="Files">Game path to mod-root-relative file. Empty means "this option contributes nothing", which
    /// is a useful thing for an option to do: it lets the group be switched off without deleting it.</param>
    /// <param name="Manipulations">The option's metadata edits, written verbatim; null for none. Read back as boxed
    /// <see cref="JsonElement"/>s, so an option rewritten from what was read keeps them — dropping them silently is how
    /// a second save into a group would switch off the first one's EQDP entry.</param>
    public readonly record struct FileOption(string Name, IReadOnlyDictionary<string, string> Files,
                                             IReadOnlyList<object>? Manipulations = null);

    /// <summary>
    /// Write one single-select group whose options CARRY redirects — which
    /// <see cref="WriteSingleSelectGroup"/> deliberately does not do, its options existing only to make Penumbra show
    /// a selector.
    /// <para/>
    /// The whole option list is passed every time: a caller adding one option reads the group back, appends to it and
    /// rewrites. A same-named group is replaced, so that is also how an option is removed.
    /// </summary>
    /// <param name="priority">
    /// Which group wins a game path two groups both claim. Passed rather than derived from
    /// <paramref name="index"/>, because a group that has to beat the author's own needs to say so explicitly.
    /// </param>
    public static void WriteFileOptionGroup(string modRoot, int index, string name, int priority,
                                            IReadOnlyList<FileOption> options, int defaultIndex)
    {
        if (options.Count == 0) return;
        if (index < 0) index = 0;
        if (defaultIndex < 0 || defaultIndex >= options.Count) defaultIndex = 0;

        var manifest = ReadManifestForWriteOrRefuse(modRoot);
        WriteMergedFileGroup(modRoot, manifest, RawGroupsOf(manifest), index, name, priority, options, defaultIndex);
    }

    /// <summary>
    /// <see cref="WriteFileOptionGroup(string, int, string, int, IReadOnlyList{FileOption}, int)"/> with the group's place
    /// and priority taken from the SAME manifest read the write is made from (#142): where the group already is in the raw
    /// <c>Groups</c> array, else appended — NEVER in front of the author's groups, since Penumbra carries a mod's settings
    /// across a reload by group POSITION and an inserted group would shift every selection (on "Seaside" the multi-select
    /// group switching the halter and tanga on inherited the size group's 0 and the character was left naked); appending,
    /// or keeping an existing group where it is in the RAW array (nameless groups count, as Penumbra counts them), shifts
    /// nothing — and the priority
    /// <paramref name="priorityFor"/> computes from that snapshot. A manifest held past every retry, or one that can't be
    /// read, refuses the write: a priority is never computed from an unknown maximum.
    /// </summary>
    public static void WriteFileOptionGroup(string modRoot, string name, Func<IReadOnlyList<JsonElement>, int> priorityFor,
                                            IReadOnlyList<FileOption> options, int defaultIndex)
    {
        if (options.Count == 0) return;
        if (defaultIndex < 0 || defaultIndex >= options.Count) defaultIndex = 0;
        var manifest = ReadManifestForWriteOrRefuse(modRoot);
        var raw = RawGroupsOf(manifest);
        int index = raw.FindIndex(g => NameIs(g, name));
        if (index < 0) index = raw.Count;
        WriteMergedFileGroup(modRoot, manifest, raw, index, name, priorityFor(raw), options, defaultIndex);
    }

    /// <summary>
    /// The mod's raw <c>Groups</c> array read the way a write reads it — shared, retried, refusing a manifest held past
    /// the retries (<see cref="ManifestInUseException"/>) or one that exists and can't be read — for a writer's first read,
    /// so a transient lock refuses the write instead of reading as "no such group". Empty when there is no array.
    /// </summary>
    public static List<JsonElement> ReadRawGroupsForWrite(string modRoot) => RawGroupsOf(ReadManifestForWriteOrRefuse(modRoot));

    private static Dictionary<string, JsonElement> ReadManifestForWriteOrRefuse(string modRoot)
    {
        var manifest = ReadManifestForWrite(modRoot);
        if (manifest.Count == 0 && File.Exists(Path.Combine(modRoot, MetaFile)))
            throw new InvalidOperationException(string.Format(ProteusLoc.Localize("Service.ModMeta.Unreadable.Fmt",
                "The manifest of {0} could not be read, so it was not changed."), modRoot));
        return manifest;
    }

    private static List<JsonElement> RawGroupsOf(Dictionary<string, JsonElement> manifest)
        => manifest.TryGetValue("Groups", out var g) && g.ValueKind == JsonValueKind.Array
            ? g.EnumerateArray().Select(x => x.Clone()).ToList() : [];

    private static bool NameIs(JsonElement group, string name)
        => group.ValueKind == JsonValueKind.Object && group.TryGetProperty("Name", out var n)
           && n.ValueKind == JsonValueKind.String && string.Equals(n.GetString(), name, StringComparison.OrdinalIgnoreCase);

    private static void WriteMergedFileGroup(string modRoot, Dictionary<string, JsonElement> manifest, List<JsonElement> raw,
                                             int index, string name, int priority, IReadOnlyList<FileOption> options,
                                             int defaultIndex)
    {
        JsonElement? existing = raw.FindIndex(g => NameIs(g, name)) is var at and >= 0 ? raw[at] : null;
        var group = BuildFileGroup(name, priority, options, defaultIndex, existing);
        // Every object of the group is ours: each gets a valid Id no other object of the mod holds (#142).
        var own = new List<System.Text.Json.Nodes.JsonObject> { group };
        own.AddRange(((System.Text.Json.Nodes.JsonArray)group["Options"]!).OfType<System.Text.Json.Nodes.JsonObject>());
        EnsureIds(own, TakenIds(raw, excludingGroup: name));
        WriteGroupIntoManifest(modRoot, manifest, index, name, _ => group);
    }

    /// <summary>
    /// One of our groups, merged into the same-named group already in the mod (#142): a Single or Multi group keeps every
    /// key Proteus does not set (Id, Description, Image, Page, …), and each option matched by name (case-insensitive, the
    /// first unused match) keeps its own keys and Id with Name, Files and Manipulations set — never rebuilt, never
    /// re-parented. A group of another type (Combining, Imc) is rebuilt in today's shape keeping only its identity
    /// (Id, Description, Image, Page) and its matched options' Ids. No existing group: today's shape.
    /// </summary>
    private static System.Text.Json.Nodes.JsonObject BuildFileGroup(string name, int priority, IReadOnlyList<FileOption> options,
                                                                    int defaultIndex, JsonElement? existing)
    {
        var type = existing is { } e ? TypeOf(e) : "";
        bool merge = existing != null && (string.Equals(type, "Single", StringComparison.OrdinalIgnoreCase)
                                          || string.Equals(type, "Multi", StringComparison.OrdinalIgnoreCase));
        var oldOptions = new List<System.Text.Json.Nodes.JsonObject?>();
        if (existing is { } ex && ex.TryGetProperty("Options", out var opts) && opts.ValueKind == JsonValueKind.Array)
            foreach (var o in opts.EnumerateArray())
                oldOptions.Add(System.Text.Json.Nodes.JsonNode.Parse(o.GetRawText()) as System.Text.Json.Nodes.JsonObject);

        System.Text.Json.Nodes.JsonObject group;
        if (merge)
        {
            group = System.Text.Json.Nodes.JsonNode.Parse(existing!.Value.GetRawText())!.AsObject();
            group["Name"] = name;
            group["Type"] = "Single";
            group["Priority"] = priority;
            group["DefaultSettings"] = (long)defaultIndex;
        }
        else
        {
            group = new System.Text.Json.Nodes.JsonObject
            {
                ["Version"] = 0, ["Name"] = name, ["Description"] = "", ["Image"] = "", ["Page"] = 0,
                ["Priority"] = priority, ["Type"] = "Single", ["DefaultSettings"] = (long)defaultIndex,
            };
            if (existing is { } old)
                foreach (var key in new[] { "Id", "Description", "Image", "Page" })
                    if (old.TryGetProperty(key, out var v))
                    {
                        var node = System.Text.Json.Nodes.JsonNode.Parse(v.GetRawText());
                        if (group.ContainsKey(key)) group[key] = node; else group.Insert(0, key, node);
                    }
        }

        var used = new bool[oldOptions.Count];
        var list = new System.Text.Json.Nodes.JsonArray();
        foreach (var o in options)
        {
            int k = -1;
            for (int i = 0; i < oldOptions.Count && k < 0; i++)
                if (!used[i] && oldOptions[i]?["Name"] is { } n && n.GetValueKind() == JsonValueKind.String
                    && string.Equals(n.GetValue<string>(), o.Name, StringComparison.OrdinalIgnoreCase))
                    k = i;
            System.Text.Json.Nodes.JsonObject node;
            if (k >= 0 && merge) { used[k] = true; node = FileOptionNode(o, oldOptions[k]); }
            else
            {
                node = FileOptionNode(o, null);
                if (k >= 0)
                {
                    used[k] = true;
                    if (oldOptions[k]?["Id"] is { } id) node.Insert(0, "Id", id.DeepClone());
                }
            }
            list.Add(node);
        }
        group["Options"] = list;
        return group;
    }

    /// <summary>An option of ours: <paramref name="existing"/> with Name, Files and Manipulations set (every other key
    /// kept where it stands), or today's shape when there is none. Shared by both writers so they can't drift.</summary>
    private static System.Text.Json.Nodes.JsonObject FileOptionNode(FileOption o, System.Text.Json.Nodes.JsonObject? existing)
    {
        var files = new System.Text.Json.Nodes.JsonObject();
        foreach (var (key, value) in o.Files) files[key] = value;
        var manipulations = JsonSerializer.SerializeToNode((o.Manipulations ?? []).ToArray());
        if (existing == null)
            return new System.Text.Json.Nodes.JsonObject
            {
                ["Name"] = o.Name, ["Description"] = "", ["Files"] = files,
                ["FileSwaps"] = new System.Text.Json.Nodes.JsonObject(), ["Manipulations"] = manipulations,
            };
        existing["Name"] = o.Name;
        existing["Files"] = files;
        existing["Manipulations"] = manipulations;
        return existing;
    }

    /// <summary>A valid Penumbra Id: a "D"-format Guid, not empty — as Penumbra reads one.</summary>
    private static Guid? IdOf(System.Text.Json.Nodes.JsonNode? node)
        => node?["Id"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s)
           && Guid.TryParseExact(s, "D", out var g) && g != Guid.Empty ? g : null;

    private static Guid? IdOf(JsonElement e)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("Id", out var v) && v.ValueKind == JsonValueKind.String
           && Guid.TryParseExact(v.GetString(), "D", out var g) && g != Guid.Empty ? g : null;

    /// <summary>Every valid Id held by the mod's groups and their options, but the group <paramref name="excludingGroup"/>.</summary>
    private static HashSet<Guid> TakenIds(IReadOnlyList<JsonElement> raw, string? excludingGroup)
    {
        var taken = new HashSet<Guid>();
        foreach (var g in raw)
        {
            if (excludingGroup != null && NameIs(g, excludingGroup)) continue;
            if (IdOf(g) is { } gid) taken.Add(gid);
            if (g.ValueKind == JsonValueKind.Object && g.TryGetProperty("Options", out var opts) && opts.ValueKind == JsonValueKind.Array)
                foreach (var o in opts.EnumerateArray())
                    if (IdOf(o) is { } oid) taken.Add(oid);
        }
        return taken;
    }

    /// <summary>
    /// Give each of OUR objects a valid Id no other object holds (#142): Penumbra gives a missing Id a random one on every
    /// load (saved only when the last group needed one), and refuses a mod where two objects share one. An Id that is
    /// missing, malformed, empty or already held is replaced (inserted first, as Penumbra writes it); a valid one is kept.
    /// </summary>
    private static void EnsureIds(IEnumerable<System.Text.Json.Nodes.JsonObject> own, HashSet<Guid> taken)
    {
        foreach (var o in own)
        {
            if (IdOf(o) is { } g && taken.Add(g)) continue;
            Guid fresh;
            do fresh = Guid.NewGuid(); while (!taken.Add(fresh));
            if (o.ContainsKey("Id")) o["Id"] = fresh.ToString("D");
            else o.Insert(0, "Id", fresh.ToString("D"));
        }
    }

    /// <summary>A group's <c>Type</c> ("Single", "Multi", "Imc", …), or "" when it has none.</summary>
    public static string TypeOf(JsonElement group)
        => group.TryGetProperty("Type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";

    /// <summary>Whether the mod's group of that name is a multi-choice one (<c>Type</c> "Multi", in any case).</summary>
    public static bool IsMulti(string modRoot, string groupName)
        => (TryReadGroups(modRoot) ?? [])
            .Any(g => string.Equals(g.Name, groupName, StringComparison.OrdinalIgnoreCase)
                      && string.Equals(TypeOf(g.Group), "Multi", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Add options that carry files to a group somebody else wrote, or replace same-named ones, leaving every other
    /// field of the group and every other option exactly as it was — its description, priority, default, and the
    /// options' own swaps and manipulations. New options go at the END, so no option the author wrote changes index:
    /// Penumbra keeps a Single group's selection as an index and a Multi group's as a bitmask, and either would
    /// otherwise land on the wrong option.
    /// </summary>
    public static void AddFileOptions(string modRoot, string groupName, IReadOnlyList<FileOption> options)
        => EditGroup(modRoot, groupName, (group, list, raw) =>
        {
            // A re-saved option of ours is edited in place, keeping its Id and other keys (#142).
            var written = new List<System.Text.Json.Nodes.JsonObject>();
            foreach (var option in options)
            {
                int at = IndexOfOption(list, option.Name);
                if (at >= 0 && list[at] is System.Text.Json.Nodes.JsonObject obj) written.Add(FileOptionNode(option, obj));
                else
                {
                    var built = FileOptionNode(option, null);
                    if (at >= 0) list[at] = built; else list.Add(built);
                    written.Add(built);
                }
            }
            // Only the options this call writes get Ids; the author's group and options are never given or changed one.
            var taken = TakenIds(raw, excludingGroup: groupName);
            if (IdOf(group) is { } gid) taken.Add(gid);
            foreach (var node in list)
                if (node is System.Text.Json.Nodes.JsonObject o && !written.Contains(o) && IdOf(o) is { } oid) taken.Add(oid);
            EnsureIds(written, taken);
        });

    /// <summary>The option a Single group selects by default, by name; null when there is no such group or option.</summary>
    public static string? SingleDefault(string modRoot, string groupName)
    {
        var group = (TryReadGroups(modRoot) ?? [])
                    .FirstOrDefault(g => string.Equals(g.Name, groupName, StringComparison.OrdinalIgnoreCase)).Group;
        if (group.ValueKind != JsonValueKind.Object || FileOptionsOf(group) is not { } options) return null;
        long at = group.TryGetProperty("DefaultSettings", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : 0;
        return at >= 0 && at < options.Count ? options[(int)at].Name : null;
    }

    /// <summary>
    /// Make <paramref name="optionName"/> a Single group's default, by name — after a rewrite that may have moved the
    /// options about. The first option when it is not there.
    /// </summary>
    public static void SetSingleDefault(string modRoot, string groupName, string optionName)
        => EditGroup(modRoot, groupName, (group, list) => group["DefaultSettings"] = (long)Math.Max(IndexOfOption(list, optionName), 0));

    /// <summary>
    /// Take one option out of a group somebody else wrote, leaving the rest as it was. The group's default is
    /// corrected for the options that move up a place. Returns the files the option published, or null when there was
    /// no such option.
    /// </summary>
    public static Dictionary<string, string>? RemoveOption(string modRoot, string groupName, string optionName)
    {
        Dictionary<string, string>? removed = null;
        EditGroup(modRoot, groupName, (group, list) =>
        {
            int at = IndexOfOption(list, optionName);
            if (at < 0) return;

            removed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (list[at]?["Files"] is System.Text.Json.Nodes.JsonObject files)
                foreach (var (path, rel) in files)
                    if (rel?.GetValueKind() == JsonValueKind.String) removed[path] = rel.GetValue<string>();
            list.RemoveAt(at);

            long settings = group["DefaultSettings"]?.GetValueKind() == JsonValueKind.Number
                                ? group["DefaultSettings"]!.GetValue<long>()
                                : 0;
            bool multi = string.Equals(group["Type"]?.GetValue<string>(), "Multi", StringComparison.OrdinalIgnoreCase);
            settings = multi
                ? (settings & ((1L << at) - 1)) | ((settings >> (at + 1)) << at)   // the bit goes, the higher ones drop
                : settings > at ? settings - 1 : settings == at ? 0 : settings;
            group["DefaultSettings"] = settings;
        });
        return removed;
    }

    /// <summary>
    /// Add redirects to one option somebody else wrote — or to the default data, for an empty
    /// <paramref name="groupName"/> — replacing the file of a game path it already names, and leaving every other field,
    /// option and group exactly as it was. Throws for a group or option that is not there, and for a Combining group,
    /// whose files live on its containers.
    /// </summary>
    /// <param name="manipulations">Metadata edits to add beside them, each only when the option has no equal one
    /// already; written in the same manifest write.</param>
    /// <param name="replacing">Metadata edits of the option to take out first, in the same write — the ones the new
    /// ones replace, however they are spelled; null for none.</param>
    public static void MergeOptionRedirects(string modRoot, string groupName, string optionName,
                                            IReadOnlyDictionary<string, string> add,
                                            IReadOnlyList<object>? manipulations = null,
                                            Func<JsonElement, bool>? replacing = null)
        => EditOptionFiles(modRoot, groupName, optionName, (files, manips) =>
        {
            foreach (var (path, rel) in add)
                files[KeyOf(files, path) ?? path] = rel;
            if (replacing != null)
                for (int i = manips.Count - 1; i >= 0; i--)
                    if (manips[i] is { } old && replacing(JsonSerializer.SerializeToElement(old))) manips.RemoveAt(i);
            foreach (var m in manipulations ?? [])
            {
                var node = JsonSerializer.SerializeToNode(m, m.GetType())!;
                if (!manips.Any(x => System.Text.Json.Nodes.JsonNode.DeepEquals(x, node))) manips.Add(node);
            }
        });

    /// <summary>
    /// Take redirects out of one option (or the default data) — each only while it still names the file given, so a
    /// redirect the author has pointed elsewhere since is left alone. Paths and files are compared without regard to case
    /// or slash direction, since Penumbra rewrites a manifest in its own spelling. Returns how many were removed.
    /// </summary>
    /// <param name="dropManipulation">Which of the option's metadata edits to take out too, by what they are rather
    /// than how they are spelled (Penumbra may rewrite a number as a string); null for none.</param>
    public static int RemoveOptionRedirects(string modRoot, string groupName, string optionName,
                                            IReadOnlyDictionary<string, string> remove,
                                            Func<JsonElement, bool>? dropManipulation = null)
    {
        int removed = 0;
        EditOptionFiles(modRoot, groupName, optionName, (files, manips) =>
        {
            foreach (var (path, rel) in remove)
                if (KeyOf(files, path) is { } key && files[key]?.GetValueKind() == JsonValueKind.String
                    && SameFile(files[key]!.GetValue<string>(), rel))
                {
                    files.Remove(key);
                    removed++;
                }
            if (dropManipulation != null)
                for (int i = manips.Count - 1; i >= 0; i--)
                    if (manips[i] is { } node && dropManipulation(JsonSerializer.SerializeToElement(node))) manips.RemoveAt(i);
        });
        return removed;
    }

    /// <summary>
    /// Point redirects of one option (or the default data) at other files — each only while it still names the file it
    /// is swapped from, so a redirect the author has pointed elsewhere since is left alone. The game path keeps its
    /// spelling; every other field, option and group is left exactly as it was. Throws for a group or option that is not
    /// there, and for a Combining group. Returns how many were swapped.
    /// </summary>
    public static int SwapOptionRedirects(string modRoot, string groupName, string optionName,
                                          IReadOnlyDictionary<string, (string From, string To)> swaps)
    {
        int swapped = 0;
        EditOptionFiles(modRoot, groupName, optionName, (files, _) =>
        {
            foreach (var (path, (from, to)) in swaps)
                if (KeyOf(files, path) is { } key && files[key]?.GetValueKind() == JsonValueKind.String
                    && SameFile(files[key]!.GetValue<string>(), from))
                {
                    files[key] = to;
                    swapped++;
                }
        });
        return swapped;
    }

    // ── containers: default data, an option, or a combining container ──────────────────────────────

    /// <summary>
    /// Where a redirect lives: the default data (<see cref="Group"/> ""), an option of a Single/Multi group
    /// (<see cref="Group"/> + <see cref="Option"/>), or a container of a Combining group (<see cref="Group"/> +
    /// <see cref="Index"/>, its position in <c>Containers</c>).
    /// </summary>
    public readonly record struct ContainerRef(string Group, string? Option = null, int? Index = null)
    {
        public bool IsDefault => Group.Length == 0;

        public bool SameAs(ContainerRef o)
            => string.Equals(Group, o.Group, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Option ?? "", o.Option ?? "", StringComparison.OrdinalIgnoreCase) && Index == o.Index;
    }

    /// <summary>One file redirect with the container it sits in.</summary>
    public readonly record struct ContainerRedirect(ContainerRef Container, string GamePath, string File);

    /// <summary>Redirects to add to and take out of one container (a removal only while it still names that file).</summary>
    public sealed record ContainerEdit(ContainerRef Container, IReadOnlyDictionary<string, string> Add,
                                       IReadOnlyDictionary<string, string> Remove);

    /// <summary>
    /// Every file redirect of a v4 mod with its container: default data, every option, every Combining container
    /// (active or not). Empty for an unreadable or v3 folder.
    /// </summary>
    public static List<ContainerRedirect> ReadContainerRedirects(string modRoot) => TryReadContainerRedirects(modRoot) ?? [];

    /// <summary>
    /// <see cref="ReadContainerRedirects"/>, but null when the manifest is there and cannot be read (held open past the
    /// retries, or malformed) — never mistaken for a mod with no redirects. Empty for a missing manifest or a v3 folder.
    /// </summary>
    public static List<ContainerRedirect>? TryReadContainerRedirects(string modRoot) => TryReadContainerEntries(modRoot, "Files");

    /// <summary>
    /// Every file swap of a v4 mod with its container, shaped like <see cref="ReadContainerRedirects"/>: the swapped game
    /// path as <see cref="ContainerRedirect.GamePath"/> and the game path it is served from as <see cref="ContainerRedirect.File"/>.
    /// Read only. Null when the manifest is there and cannot be read.
    /// </summary>
    public static List<ContainerRedirect>? TryReadContainerFileSwaps(string modRoot) => TryReadContainerEntries(modRoot, "FileSwaps");

    private static List<ContainerRedirect>? TryReadContainerEntries(string modRoot, string property)
    {
        var found = new List<ContainerRedirect>();
        return TryWalkContainers(modRoot, Add) ? found : null;

        void Add(JsonElement owner, ContainerRef at)
        {
            if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty(property, out var f)
                || f.ValueKind != JsonValueKind.Object)
                return;
            foreach (var p in f.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } file)
                    found.Add(new ContainerRedirect(at, p.Name, file));
        }
    }

    /// <summary>
    /// Visit every container of a v4 mod in manifest order: default data, every option, every Combining container. False
    /// when the manifest is there and cannot be read; true with nothing visited for a missing manifest or a v3 folder.
    /// </summary>
    private static bool TryWalkContainers(string modRoot, Action<JsonElement, ContainerRef> visit)
    {
        try
        {
            var manifest = ReadManifest(modRoot, out bool readable, waitIfHeld: true);
            if (!readable) return !File.Exists(Path.Combine(modRoot, MetaFile));
            if (FileVersionOf(manifest) < SingleFileVersion) return true;
            if (manifest.TryGetValue("DefaultData", out var dd)) visit(dd, new ContainerRef(""));
            if (manifest.TryGetValue("Groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
                foreach (var g in groups.EnumerateArray())
                {
                    if (g.ValueKind != JsonValueKind.Object) continue;
                    var name = g.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                    if (g.TryGetProperty("Containers", out var cs) && cs.ValueKind == JsonValueKind.Array)
                    {
                        int i = 0;
                        foreach (var c in cs.EnumerateArray()) visit(c, new ContainerRef(name, null, i++));
                        continue;
                    }
                    if (g.TryGetProperty("Options", out var opts) && opts.ValueKind == JsonValueKind.Array)
                        foreach (var o in opts.EnumerateArray())
                            if (o.ValueKind == JsonValueKind.Object && o.TryGetProperty("Name", out var on)
                                && on.ValueKind == JsonValueKind.String)
                                visit(o, new ContainerRef(name, on.GetString() ?? ""));
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or InvalidOperationException)
        {
            return false;   // unreadable: unknown, never "nothing there"
        }
        return true;
    }

    // ── EQP entries: what a piece lets show of the others ───────────────────────────────────────────

    /// <summary>One EQP entry with the container it sits in. <see cref="Entry"/> is the slot's whole value.</summary>
    public readonly record struct ContainerEqp(ContainerRef Container, int SetId, string Slot, ulong Entry);

    /// <summary>A mod's containers, and every EQP entry in them (active or not), from one read.</summary>
    public sealed record EqpSnapshot(IReadOnlyList<ContainerRef> Containers, IReadOnlyList<ContainerEqp> Entries);

    /// <summary>
    /// The EQP entries of a v4 mod with their containers. Null when the manifest is there and cannot be read; empty for a
    /// missing manifest or a v3 folder.
    /// </summary>
    public static EqpSnapshot? TryReadContainerEqp(string modRoot)
    {
        var containers = new List<ContainerRef>();
        var entries = new List<ContainerEqp>();
        return TryWalkContainers(modRoot, (owner, at) =>
        {
            if (owner.ValueKind != JsonValueKind.Object) return;
            containers.Add(at);
            if (!owner.TryGetProperty("Manipulations", out var ms) || ms.ValueKind != JsonValueKind.Array) return;
            foreach (var m in ms.EnumerateArray())
                if (ParseEqp(m) is { } e) entries.Add(new ContainerEqp(at, e.SetId, e.Slot, e.Entry));
        }) ? new EqpSnapshot(containers, entries) : null;
    }

    /// <summary>A manipulation as an EQP entry, or null when it is another kind. The set id may be a number or a string.</summary>
    internal static (int SetId, string Slot, ulong Entry)? ParseEqp(JsonElement manipulation)
    {
        if (manipulation.ValueKind != JsonValueKind.Object
            || !manipulation.TryGetProperty("Type", out var t) || t.ValueKind != JsonValueKind.String
            || !string.Equals(t.GetString(), "Eqp", StringComparison.OrdinalIgnoreCase)
            || !manipulation.TryGetProperty("Manipulation", out var m) || m.ValueKind != JsonValueKind.Object
            || !m.TryGetProperty("SetId", out var s) || !m.TryGetProperty("Entry", out var e)
            || !m.TryGetProperty("Slot", out var slot) || slot.ValueKind != JsonValueKind.String)
            return null;
        int set = 0;
        ulong entry = 0;
        bool ok = s.ValueKind switch
        {
            JsonValueKind.Number => s.TryGetInt32(out set),
            JsonValueKind.String => int.TryParse(s.GetString(), out set),
            _ => false,
        } && e.ValueKind switch
        {
            JsonValueKind.Number => e.TryGetUInt64(out entry),
            JsonValueKind.String => ulong.TryParse(e.GetString(), out entry),
            _ => false,
        };
        return ok ? (set, slot.GetString() ?? "", entry) : null;
    }

    /// <summary>
    /// One EQP entry to add (<see cref="Before"/> null), change, or take out (<see cref="After"/> null) in one container.
    /// </summary>
    public sealed record EqpEdit(ContainerRef Container, int SetId, string Slot, ulong? Before, ulong? After);

    /// <summary>
    /// Edit EQP entries in ONE manifest write, all or nothing: false, with nothing written, unless every container is there
    /// and holds exactly what its edit expects (one entry for that set and slot with the value <see cref="EqpEdit.Before"/>,
    /// or none when that is null). Every other key keeps its value and place, and no group is added or moved. Throws for a v3
    /// folder or a manifest that cannot be read.
    /// </summary>
    public static bool EditEqp(string modRoot, IReadOnlyList<EqpEdit> edits)
    {
        var manifest = ReadManifestForWrite(modRoot);
        if (manifest.Count == 0)
            throw new InvalidOperationException(string.Format(ProteusLoc.Localize("Service.ModMeta.Unreadable.Fmt",
                "The manifest of {0} could not be read, so it was not changed."), modRoot));
        if (edits.Count == 0) return true;

        var dd = manifest.TryGetValue("DefaultData", out var d) && d.ValueKind == JsonValueKind.Object
            ? System.Text.Json.Nodes.JsonNode.Parse(d.GetRawText())!.AsObject()
            : null;
        var groups = manifest.TryGetValue("Groups", out var g) && g.ValueKind == JsonValueKind.Array
            ? System.Text.Json.Nodes.JsonNode.Parse(g.GetRawText())!.AsArray()
            : null;
        bool ddChanged = false, groupsChanged = false;
        foreach (var e in edits)
        {
            if (e.Before == e.After) return false;
            System.Text.Json.Nodes.JsonObject? owner;
            if (e.Container.IsDefault)
            {
                if (dd == null && e.Before == null)
                    dd = new System.Text.Json.Nodes.JsonObject
                    {
                        ["Files"] = new System.Text.Json.Nodes.JsonObject(),
                        ["FileSwaps"] = new System.Text.Json.Nodes.JsonObject(),
                        ["Manipulations"] = new System.Text.Json.Nodes.JsonArray(),
                    };
                owner = dd;
                ddChanged = true;
            }
            else
            {
                owner = FindContainer(groups, e.Container);
                groupsChanged = true;
            }
            if (owner == null) return false;

            var manips = owner["Manipulations"] as System.Text.Json.Nodes.JsonArray;
            int at = -1, matches = 0;
            for (int i = 0; manips != null && i < manips.Count; i++)
                if (manips[i] is { } node && ParseEqp(JsonSerializer.SerializeToElement(node)) is { } have
                    && have.SetId == e.SetId && string.Equals(have.Slot, e.Slot, StringComparison.OrdinalIgnoreCase))
                {
                    matches++;
                    at = have.Entry == e.Before ? i : -1;
                }
            if (e.Before == null)
            {
                if (matches != 0) return false;
                if (manips == null) owner["Manipulations"] = manips = [];
                manips.Add(new System.Text.Json.Nodes.JsonObject
                {
                    ["Type"] = "Eqp",
                    ["Manipulation"] = new System.Text.Json.Nodes.JsonObject
                    {
                        ["Entry"] = e.After!.Value, ["SetId"] = e.SetId, ["Slot"] = e.Slot,
                    },
                });
                continue;
            }
            if (matches != 1 || at < 0) return false;
            if (e.After is { } after) manips![at]!["Manipulation"]!["Entry"] = after;
            else manips!.RemoveAt(at);
        }

        var replace = new Dictionary<string, System.Text.Json.Nodes.JsonNode>();
        if (ddChanged && dd != null) replace["DefaultData"] = dd;
        if (groupsChanged && groups != null) replace["Groups"] = groups;
        WriteManifestKeys(modRoot, manifest, replace);
        return true;
    }

    /// <summary>
    /// Edit the redirects of any number of containers — default data, options, Combining containers — and optionally
    /// drop default-data manipulations, in ONE manifest write. An add never replaces a key the container already
    /// holds; a removal takes a key out only while it still names the file given. No group is added, moved or
    /// reordered; every other key keeps its place. Throws (writing nothing) for a v3 folder, an unreadable manifest, or a
    /// group, option or container that is not there.
    /// </summary>
    public static void EditContainers(string modRoot, IReadOnlyList<ContainerEdit> edits,
                                      Func<JsonElement, bool>? dropManipulation = null)
    {
        var manifest = ReadManifestForWrite(modRoot);
        if (manifest.Count == 0)
            throw new InvalidOperationException(string.Format(ProteusLoc.Localize("Service.ModMeta.Unreadable.Fmt",
                "The manifest of {0} could not be read, so it was not changed."), modRoot));

        var dd = manifest.TryGetValue("DefaultData", out var d) && d.ValueKind == JsonValueKind.Object
            ? System.Text.Json.Nodes.JsonNode.Parse(d.GetRawText())!.AsObject()
            : null;
        var groups = manifest.TryGetValue("Groups", out var g) && g.ValueKind == JsonValueKind.Array
            ? System.Text.Json.Nodes.JsonNode.Parse(g.GetRawText())!.AsArray()
            : null;
        bool ddChanged = false, groupsChanged = false;

        foreach (var e in edits)
        {
            System.Text.Json.Nodes.JsonObject owner;
            if (e.Container.IsDefault)
            {
                dd ??= new System.Text.Json.Nodes.JsonObject
                {
                    ["Files"] = new System.Text.Json.Nodes.JsonObject(),
                    ["FileSwaps"] = new System.Text.Json.Nodes.JsonObject(),
                    ["Manipulations"] = new System.Text.Json.Nodes.JsonArray(),
                };
                owner = dd;
                ddChanged = true;
            }
            else
            {
                owner = FindContainer(groups, e.Container)
                        ?? throw new InvalidOperationException(string.Format(ProteusLoc.Localize(
                            "Service.ModMeta.NoOption.Fmt", "The group \"{0}\" has no option called \"{1}\"."),
                            e.Container.Group, e.Container.Option ?? "#" + (e.Container.Index + 1)));
                groupsChanged = true;
            }
            if (owner["Files"] is not System.Text.Json.Nodes.JsonObject files) owner["Files"] = files = [];
            foreach (var (path, file) in e.Remove)
                if (KeyOf(files, path) is { } key && files[key]?.GetValueKind() == JsonValueKind.String
                    && SameFile(files[key]!.GetValue<string>(), file))
                    files.Remove(key);
            foreach (var (path, file) in e.Add)
                if (KeyOf(files, path) == null) files[path] = file;
        }

        if (dropManipulation != null && dd?["Manipulations"] is System.Text.Json.Nodes.JsonArray manips)
            for (int i = manips.Count - 1; i >= 0; i--)
                if (manips[i] is { } node && dropManipulation(JsonSerializer.SerializeToElement(node)))
                {
                    manips.RemoveAt(i);
                    ddChanged = true;
                }

        var replace = new Dictionary<string, System.Text.Json.Nodes.JsonNode>();
        if (ddChanged && dd != null) replace["DefaultData"] = dd;
        if (groupsChanged && groups != null) replace["Groups"] = groups;
        if (replace.Count == 0) return;
        WriteManifestKeys(modRoot, manifest, replace);
    }

    private static System.Text.Json.Nodes.JsonObject? FindContainer(System.Text.Json.Nodes.JsonArray? groups, ContainerRef at)
    {
        if (groups == null) return null;
        foreach (var node in groups)
        {
            if (node is not System.Text.Json.Nodes.JsonObject group) continue;
            if (group["Name"] is not { } n || n.GetValueKind() != JsonValueKind.String
                || !SameContainerName(n.GetValue<string>(), at.Group))
                continue;
            if (at.Index is { } index)
                return group["Containers"] is System.Text.Json.Nodes.JsonArray cs && index >= 0 && index < cs.Count
                    ? cs[index] as System.Text.Json.Nodes.JsonObject : null;
            if (group["Containers"] is System.Text.Json.Nodes.JsonArray) return null;   // a Combining group's options hold no files
            if (group["Options"] is not System.Text.Json.Nodes.JsonArray list) return null;
            int at2 = IndexOfOption(list, at.Option ?? "");
            return at2 >= 0 ? list[at2] as System.Text.Json.Nodes.JsonObject : null;
        }
        return null;
    }

    /// <summary>The manifest with some top-level keys replaced, every other key kept in place and order.</summary>
    private static void WriteManifestKeys(string modRoot, Dictionary<string, JsonElement> manifest,
                                          IReadOnlyDictionary<string, System.Text.Json.Nodes.JsonNode> replace)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, ProteusJson.WriterOptions))
        {
            w.WriteStartObject();
            var written = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (k, v) in manifest)
            {
                w.WritePropertyName(k);
                if (replace.TryGetValue(k, out var node)) { node.WriteTo(w); written.Add(k); }
                else v.WriteTo(w);
            }
            foreach (var (k, node) in replace)
                if (!written.Contains(k))
                {
                    w.WritePropertyName(k);
                    node.WriteTo(w);
                }
            w.WriteEndObject();
        }
        AtomicWrite(Path.Combine(modRoot, MetaFile), System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }

    /// <summary>Two files (or game paths) are the same: case- and slash-insensitive, as Penumbra re-spells them.</summary>
    internal static bool SameFile(string a, string b)
        => string.Equals(a.Replace('\\', '/'), b.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    internal static string? KeyOf(System.Text.Json.Nodes.JsonObject files, string gamePath)
    {
        foreach (var (key, _) in files)
            if (SameFile(key, gamePath)) return key;
        return null;
    }

    private static void EditOptionFiles(string modRoot, string groupName, string optionName,
                                        Action<System.Text.Json.Nodes.JsonObject, System.Text.Json.Nodes.JsonArray> edit)
    {
        if (groupName.Length == 0)
        {
            var manifest = ReadManifestForWrite(modRoot);
            // Never a manifest made up from nothing: this edits somebody else's mod.
            if (manifest.Count == 0)
                throw new InvalidOperationException(string.Format(ProteusLoc.Localize("Service.ModMeta.Unreadable.Fmt",
                    "The manifest of {0} could not be read, so it was not changed."), modRoot));
            var dd = manifest.TryGetValue("DefaultData", out var d) && d.ValueKind == JsonValueKind.Object
                ? System.Text.Json.Nodes.JsonNode.Parse(d.GetRawText())!.AsObject()
                : new System.Text.Json.Nodes.JsonObject
                  {
                      ["Files"] = new System.Text.Json.Nodes.JsonObject(),
                      ["FileSwaps"] = new System.Text.Json.Nodes.JsonObject(),
                      ["Manipulations"] = new System.Text.Json.Nodes.JsonArray(),
                  };
            if (dd["Files"] is not System.Text.Json.Nodes.JsonObject files) dd["Files"] = files = [];
            var manips = dd["Manipulations"] as System.Text.Json.Nodes.JsonArray;
            bool had = manips != null;
            manips ??= [];
            edit(files, manips);
            // Only an edit that adds one gives the default data a manipulation list it did not have.
            if (!had && manips.Count > 0) dd["Manipulations"] = manips;
            WriteManifestKey(modRoot, manifest, "DefaultData", dd);
            return;
        }

        string combiningFmt = ProteusLoc.Localize("Service.ModMeta.Combining.Fmt",
            "\"{0}\" is a combining group, whose files Proteus does not edit.");
        string noOptionFmt = ProteusLoc.Localize("Service.ModMeta.NoOption.Fmt",
            "The group \"{0}\" has no option called \"{1}\".");
        EditGroup(modRoot, groupName, (group, list) =>
        {
            if (group["Containers"] is System.Text.Json.Nodes.JsonArray)
                throw new InvalidOperationException(string.Format(combiningFmt, groupName));
            int at = IndexOfOption(list, optionName);
            if (at < 0 || list[at] is not System.Text.Json.Nodes.JsonObject option)
                throw new InvalidOperationException(string.Format(noOptionFmt, groupName, optionName));
            if (option["Files"] is not System.Text.Json.Nodes.JsonObject files) option["Files"] = files = [];
            var manips = option["Manipulations"] as System.Text.Json.Nodes.JsonArray;
            bool had = manips != null;
            manips ??= [];
            edit(files, manips);
            // Only an edit that adds one gives the option a manipulation list it did not have.
            if (!had && manips.Count > 0) option["Manipulations"] = manips;
        });
    }

    /// <summary>The manifest with one top-level key replaced, every other key kept in place and order.</summary>
    private static void WriteManifestKey(string modRoot, Dictionary<string, JsonElement> manifest, string key,
                                         System.Text.Json.Nodes.JsonNode value)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, ProteusJson.WriterOptions))
        {
            w.WriteStartObject();
            bool written = false;
            foreach (var (k, v) in manifest)
            {
                w.WritePropertyName(k);
                if (k == key) { value.WriteTo(w); written = true; }
                else v.WriteTo(w);
            }
            if (!written)
            {
                w.WritePropertyName(key);
                value.WriteTo(w);
            }
            w.WriteEndObject();
        }
        AtomicWrite(Path.Combine(modRoot, MetaFile), System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }

    private static int IndexOfOption(System.Text.Json.Nodes.JsonArray list, string name)
    {
        for (int i = 0; i < list.Count; i++)
            if (list[i]?["Name"] is { } n && n.GetValueKind() == JsonValueKind.String
                && SameContainerName(n.GetValue<string>(), name))
                return i;
        return -1;
    }

    /// <summary>
    /// How the writers match a group or option by name (<see cref="FindContainer"/>, <see cref="IndexOfOption"/>): the
    /// first whose name equals it, case-insensitively. <see cref="AmbiguousContainers"/> uses the same rule, so it names
    /// exactly the containers a write could not tell apart.
    /// </summary>
    private static bool SameContainerName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The containers of a v4 mod that a write by name cannot address uniquely: every option or Combining container of a
    /// group whose name another group shares, and every option whose name another option of its group shares (matched as
    /// <see cref="FindContainer"/> matches them). A copy meant for one of them could land in another. Empty for a v3 or
    /// unreadable folder.
    /// </summary>
    internal static HashSet<ContainerRef> AmbiguousContainers(string modRoot)
    {
        var found = new HashSet<ContainerRef>();
        try
        {
            var manifest = ReadManifest(modRoot, out bool readable, waitIfHeld: true);
            if (!readable || FileVersionOf(manifest) < SingleFileVersion) return found;
            if (!manifest.TryGetValue("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array) return found;
            static string NameOf(JsonElement o)
                => o.ValueKind == JsonValueKind.Object && o.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String
                    ? n.GetString() ?? "" : "";
            var all = groups.EnumerateArray().Where(g => g.ValueKind == JsonValueKind.Object).ToList();
            foreach (var g in all)
            {
                var name = NameOf(g);
                bool groupShared = all.Count(o => SameContainerName(NameOf(o), name)) > 1;
                if (g.TryGetProperty("Containers", out var cs) && cs.ValueKind == JsonValueKind.Array)
                {
                    if (groupShared)
                        for (int i = 0; i < cs.GetArrayLength(); i++) found.Add(new ContainerRef(name, null, i));
                    continue;
                }
                if (!g.TryGetProperty("Options", out var opts) || opts.ValueKind != JsonValueKind.Array) continue;
                var options = opts.EnumerateArray().Where(o => o.ValueKind == JsonValueKind.Object).Select(NameOf).ToList();
                foreach (var o in options)
                    if (groupShared || options.Count(x => SameContainerName(x, o)) > 1)
                        found.Add(new ContainerRef(name, o));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or InvalidOperationException) { }
        return found;
    }

    /// <summary>Rewrite one existing group in place, keeping its position. Throws when there is no such group.</summary>
    private static void EditGroup(string modRoot, string groupName,
                                  Action<System.Text.Json.Nodes.JsonObject, System.Text.Json.Nodes.JsonArray> edit)
        => EditGroup(modRoot, groupName, (group, list, _) => edit(group, list));

    /// <inheritdoc cref="EditGroup(string, string, Action{System.Text.Json.Nodes.JsonObject, System.Text.Json.Nodes.JsonArray})"/>
    /// <remarks>The edit also sees the snapshot's raw <c>Groups</c> array (the Ids every other group holds).</remarks>
    private static void EditGroup(string modRoot, string groupName,
                                  Action<System.Text.Json.Nodes.JsonObject, System.Text.Json.Nodes.JsonArray, IReadOnlyList<JsonElement>> edit)
    {
        var manifest = ReadManifestForWrite(modRoot);
        int index = -1, i = 0;
        JsonElement found = default;
        if (manifest.TryGetValue("Groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
            foreach (var g in groups.EnumerateArray())
            {
                if (g.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String
                    && string.Equals(n.GetString(), groupName, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    found = g;
                    break;
                }
                i++;
            }
        if (index < 0) throw new InvalidOperationException(string.Format(
            ProteusLoc.Localize("Service.ModMeta.NoGroup.Fmt", "This mod has no group called \"{0}\"."), groupName));

        var group = System.Text.Json.Nodes.JsonNode.Parse(found.GetRawText())!.AsObject();
        if (group["Options"] is not System.Text.Json.Nodes.JsonArray list)
            group["Options"] = list = [];
        edit(group, list, RawGroupsOf(manifest));

        // Written back under its own name, so the splice drops the old copy and puts this one in the same slot.
        string name = group["Name"]?.GetValue<string>() ?? groupName;
        WriteGroupIntoManifest(modRoot, manifest, index, name, _ => group);
    }

    /// <summary>
    /// The named group's options, each with the files it publishes, or null when there is no such group. What a caller
    /// appending an option to its own group reads first.
    /// </summary>
    public static List<FileOption>? TryReadFileOptions(string modRoot, string name)
    {
        var group = (TryReadGroups(modRoot) ?? [])
            .FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
        return group.Name == null ? null : FileOptionsOf(group.Group);
    }

    /// <summary>
    /// One group's options and the files each publishes, from a group already read. Reading a group at a time through
    /// <see cref="TryReadFileOptions"/> re-parses the whole manifest for each, and a manifest here can be 400 KB.
    /// </summary>
    public static List<FileOption>? FileOptionsOf(JsonElement group)
    {
        if (!group.TryGetProperty("Options", out var options) || options.ValueKind != JsonValueKind.Array)
            return null;

        var result = new List<FileOption>();
        foreach (var o in options.EnumerateArray())
        {
            if (o.ValueKind != JsonValueKind.Object) continue;
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (o.TryGetProperty("Files", out var f) && f.ValueKind == JsonValueKind.Object)
                foreach (var p in f.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } rel)
                        files[p.Name] = rel;

            List<object>? manips = null;
            if (o.TryGetProperty("Manipulations", out var m) && m.ValueKind == JsonValueKind.Array)
                foreach (var e in m.EnumerateArray())
                    (manips ??= []).Add(e.Clone());   // the document is disposed when the caller returns

            result.Add(new FileOption(o.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "", files, manips));
        }
        return result;
    }

    /// <summary>
    /// The shape a group has on disk. <c>DefaultSettings</c> is the selected INDEX for Single and a bitmask for Multi;
    /// options carry no redirects.
    /// </summary>
    private static object BuildGroup(
        int index, string name, IReadOnlyList<string> optionNames, string type, long defaultSettings)
        => new
        {
            Version         = 0,
            Name            = name,
            Description     = "",
            Image           = "",
            Page            = 0,
            Priority        = index,
            Type            = type,
            DefaultSettings = defaultSettings,
            Options         = optionNames.Select(o => new
            {
                Name          = o,
                Description   = "",
                Files         = new Dictionary<string, string>(),
                FileSwaps     = new Dictionary<string, string>(),
                Manipulations = Array.Empty<object>(),
            }).ToArray(),
        };

    /// <summary>
    /// Splices the group into a v4 manifest's <c>Groups</c> array at <paramref name="index"/>, replacing any group of
    /// the same name and preserving every other key (<c>Identifier</c> is how Penumbra keys the mod).
    /// </summary>
    /// <param name="build">Builds the group object from its final array slot.</param>
    private static void WriteGroupIntoManifest(
        string modRoot, Dictionary<string, JsonElement> preserved,
        int index, string name, Func<int, object> build)
    {
        // Surviving groups in order; a same-named group is dropped, so names and ordinals stay unambiguous.
        var others = new List<JsonElement>();
        if (preserved.TryGetValue("Groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
            foreach (var g in groups.EnumerateArray())
                if (!(g.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String
                      && string.Equals(n.GetString(), name, StringComparison.OrdinalIgnoreCase)))
                    others.Add(g);

        // Clamped, not rejected: past the end means "put it last".
        var slot = Math.Clamp(index, 0, others.Count);

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, ProteusJson.WriterOptions))
        {
            w.WriteStartObject();
            w.WriteNumber("FileVersion", SingleFileVersion);
            w.WriteString("Identifier",
                preserved.TryGetValue("Identifier", out var id) && id.ValueKind == JsonValueKind.String
                    ? id.GetString()!
                    : Guid.NewGuid().ToString());

            foreach (var (key, value) in preserved)
            {
                if (key is "FileVersion" or "Identifier" or "Groups") continue;
                w.WritePropertyName(key);
                value.WriteTo(w);
            }

            w.WritePropertyName("Groups");
            w.WriteStartArray();
            for (int i = 0; i < others.Count; i++)
            {
                if (i == slot) JsonSerializer.Serialize(w, build(slot));
                others[i].WriteTo(w);
            }
            if (slot >= others.Count)
                JsonSerializer.Serialize(w, build(slot));
            w.WriteEndArray();

            w.WriteEndObject();
        }

        AtomicWrite(Path.Combine(modRoot, MetaFile), System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }

    /// <summary>
    /// Writes the mod's always-applied redirects into the manifest's <c>DefaultData</c> object. The only entry point
    /// for redirects: <see cref="WriteDefaultData"/> is private because it skips the legacy refusal.
    /// </summary>
    public static void WriteRedirects(
        string modRoot, string modName,
        IDictionary<string, string> files,
        IDictionary<string, string>? swaps = null,
        IReadOnlyList<object>? manipulations = null)
    {
        WriteDefaultData(modRoot, modName, ReadManifestForWrite(modRoot), files, swaps, manipulations);
        // A folder Penumbra migrated keeps its old default_mod.json; drop it so a stale copy isn't mistaken for live.
        CleanLegacyFiles(modRoot);
    }

    /// <summary>
    /// Replaces the manifest's <c>DefaultData</c>, preserving every other key (notably <c>Identifier</c>). Creates the
    /// manifest if missing. <paramref name="preserved"/> is the already-read manifest.
    /// </summary>
    private static void WriteDefaultData(
        string modRoot, string modName,
        Dictionary<string, JsonElement> preserved,
        IDictionary<string, string> files,
        IDictionary<string, string>? swaps = null,
        IReadOnlyList<object>? manipulations = null)
        => AtomicWrite(Path.Combine(modRoot, MetaFile), ManifestWithDefaultData(modName, preserved, files, swaps, manipulations));

    /// <summary>
    /// A complete new v4 manifest (<see cref="NewMetaJson"/>) with its <c>DefaultData</c> already in it, as one string,
    /// so a writer filling a fresh folder can put the manifest down last in a single atomic write. Pure.
    /// </summary>
    public static string NewMetaJsonWithDefaultData(string name, string author, string description,
        IDictionary<string, string> files, IDictionary<string, string>? swaps = null)
    {
        using var doc = JsonDocument.Parse(NewMetaJson(name, author, description));
        var preserved = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var p in doc.RootElement.EnumerateObject()) preserved[p.Name] = p.Value.Clone();
        return ManifestWithDefaultData(name, preserved, files, swaps, null);
    }

    /// <summary>The manifest JSON <see cref="WriteDefaultData"/> writes: <paramref name="preserved"/> with
    /// <c>DefaultData</c> replaced. Pure.</summary>
    private static string ManifestWithDefaultData(
        string modName,
        Dictionary<string, JsonElement> preserved,
        IDictionary<string, string> files,
        IDictionary<string, string>? swaps,
        IReadOnlyList<object>? manipulations)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, ProteusJson.WriterOptions))
        {
            w.WriteStartObject();
            w.WriteNumber("FileVersion", SingleFileVersion);
            w.WriteString("Identifier",
                preserved.TryGetValue("Identifier", out var id) && id.ValueKind == JsonValueKind.String
                    ? id.GetString()!
                    : Guid.NewGuid().ToString());

            foreach (var (key, value) in preserved)
            {
                // Rewritten below or above; everything else passes through untouched.
                if (key is "FileVersion" or "Identifier" or "DefaultData") continue;
                w.WritePropertyName(key);
                value.WriteTo(w);
            }
            if (!preserved.ContainsKey("Name")) w.WriteString("Name", modName);

            w.WritePropertyName("DefaultData");
            w.WriteStartObject();
            w.WritePropertyName("Files");
            w.WriteStartObject();
            foreach (var (gamePath, relPath) in files) w.WriteString(gamePath, relPath);
            w.WriteEndObject();
            w.WritePropertyName("FileSwaps");
            w.WriteStartObject();
            if (swaps != null) foreach (var (from, to) in swaps) w.WriteString(from, to);
            w.WriteEndObject();
            w.WritePropertyName("Manipulations");
            w.WriteStartArray();
            if (manipulations != null)
                foreach (var m in manipulations)
                    JsonSerializer.Serialize(w, m, m.GetType());
            w.WriteEndArray();
            w.WriteEndObject();

            w.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Writes via a sibling temp file + atomic move, retrying with backoff while Penumbra's watcher holds the target.
    /// The temp file is flushed to the device before the move, or a crash can leave a zero-filled file.
    /// </summary>
    /// <param name="maxRetries">
    /// How many times to retry the move, sleeping from 50 ms and doubling (default ≈1.55 s). Callers on the draw or
    /// framework thread must pass a small budget: those sleeps are frozen frames.
    /// </param>
    public static void AtomicWrite(string target, string contents, int maxRetries = 5)
        // UTF-8 without a BOM, matching what File.WriteAllText would have produced.
        => AtomicWrite(target, new System.Text.UTF8Encoding(false).GetBytes(contents), maxRetries);

    /// <summary>
    /// The binary form, for a mod's own files rewritten while Penumbra may be serving them.
    /// </summary>
    public static void AtomicWrite(string target, byte[] bytes, int maxRetries = 5)
        => MoveTemp(WriteTemp(target, bytes), target, maxRetries);

    /// <summary>The name of a new temp file beside <paramref name="target"/>.</summary>
    internal static string TempName(string target) => target + "." + Guid.NewGuid().ToString("N") + TempSuffix;

    /// <summary><see cref="AtomicWrite(string, byte[], int)"/>'s first half, for a large file whose bytes are written
    /// before a lock is taken: the temp file, flushed to the device. The caller moves it or deletes it.</summary>
    internal static string WriteTemp(string target, byte[] bytes)
    {
        var tmp = TempName(target);
        try
        {
            using var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 4096, FileOptions.WriteThrough);
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }
        catch { try { File.Delete(tmp); } catch { } throw; }          // a full disk: each retry would leave another
        return tmp;
    }

    /// <summary><see cref="AtomicWrite(string, byte[], int)"/>'s second half: the temp file into place, or deleted.</summary>
    internal static void MoveTemp(string tmp, string target, int maxRetries = 5)
    {
        for (int i = 0; ; i++)
        {
            try { File.Move(tmp, target, overwrite: true); return; }
            // Shift clamped at 5 so an oversized budget never overflows.
            catch (Exception) when (i < maxRetries) { Thread.Sleep(50 << Math.Min(i, 5)); }
            catch { try { File.Delete(tmp); } catch { } throw; }      // don't leave the temp behind
        }
    }

    /// <summary>Extension <see cref="AtomicWrite"/> gives its sibling temp file, which is named
    /// <c>&lt;target&gt;.&lt;32 hex&gt;.tmp</c>. Shared with the sweep so the two can't drift.</summary>
    private const string TempSuffix = ".tmp";

    /// <summary>
    /// Removes a v3 <c>default_mod.json</c> now superseded by <c>DefaultData</c>, plus any orphaned temp
    /// files left by an interrupted <see cref="AtomicWrite"/>.
    /// </summary>
    public static void CleanLegacyFiles(string modRoot)
    {
        try
        {
            var legacy = Path.Combine(modRoot, LegacyDefaultMod);
            if (File.Exists(legacy)) File.Delete(legacy);
        }
        catch { /* best effort — a locked legacy file must not skip the sweep below */ }

        // Every AtomicWrite target: meta.json in the mod root, metadata.json in the sidecar folder.
        SweepAtomicTemps(modRoot);
        SweepAtomicTemps(Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir));
    }

    /// <summary>
    /// Deletes <see cref="AtomicWrite"/> temp files orphaned in <paramref name="dir"/> (non-recursive).
    /// Matched on the full <c>&lt;name&gt;.&lt;32 hex&gt;.tmp</c> shape rather than a bare <c>*.tmp</c>,
    /// so a mod that ships a .tmp of its own is never touched.
    /// </summary>
    /// <param name="leaf">Only the temp files of the target with this file name; null for every target's.</param>
    private static void SweepAtomicTemps(string dir, string? leaf = null)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var tmp in Directory.EnumerateFiles(dir, "*" + TempSuffix))
            {
                var stem = Path.GetFileNameWithoutExtension(tmp);   // drops ".tmp"
                int dot = stem.LastIndexOf('.');
                if (dot < 1 || stem.Length - dot - 1 != 32) continue;
                bool hex = true;
                for (int i = dot + 1; i < stem.Length && hex; i++) hex = Uri.IsHexDigit(stem[i]);
                if (!hex) continue;
                if (leaf != null && !Path.GetFileName(stem)[..^33].Equals(leaf, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(tmp); } catch { }
            }
        }
        catch { /* best effort — leftovers are inert */ }
    }

    /// <summary>Delete the temp files an interrupted write of exactly <paramref name="target"/> left beside it.</summary>
    internal static void ClearTempsOf(string target)
        => SweepAtomicTemps(Path.GetDirectoryName(target)!, Path.GetFileName(target));
}
