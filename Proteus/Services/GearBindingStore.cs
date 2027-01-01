using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dalamud.Plugin.Services;

namespace Proteus.Services;

// ── Persisted model (gear_bindings.json) ────────────────────────────────────

/// <summary>One worn piece: the Glamourer slot name and the item id in it. A dye change is not a different key.</summary>
public readonly record struct GearKey(string Slot, ulong ItemId)
{
    public override string ToString() => $"{Slot}:{ItemId}";
}

/// <summary>The Proteus mods one gear piece brings along, captured when it was bound.</summary>
public class GearBinding
{
    /// <summary>Glamourer's slot name (<c>Head</c>, <c>Body</c>, … <c>RFinger</c>, <c>LFinger</c>).</summary>
    public string Slot { get; set; } = string.Empty;
    public ulong ItemId { get; set; }

    /// <summary>The item's name at capture, for the table when the game's sheet can't name it.</summary>
    public string? ItemName { get; set; }

    /// <summary>The item's model set at capture (<c>e####</c> / <c>a####</c>).</summary>
    public int? ModelSet { get; set; }

    public DateTime CapturedUtc { get; set; }

    /// <summary>While the piece is worn, every other discovered Proteus mod is switched off as well.</summary>
    public bool SwitchOffOthers { get; set; }

    public List<ProteusModBinding> Mods { get; set; } = new();

    /// <summary>A test-harness binding for this session only: never saved.</summary>
    [JsonIgnore] public bool Session { get; set; }

    [JsonIgnore] public GearKey Key => new(Slot, ItemId);
}

/// <summary>What <see cref="GearBindingStore.TryAddSession"/> did.</summary>
public enum SessionAdd { Added, Replaced, StoredExists }

/// <summary>
/// The gear bindings, account-wide (like <c>design_bindings.json</c>). Session bindings live beside the saved ones and
/// are filtered out before every save.
/// </summary>
public class GearBindingStore
{
    public const int CurrentVersion = 1;

    /// <summary>Checked at load: a newer version loads empty rather than half-understood.</summary>
    public int Version { get; set; } = CurrentVersion;

    public List<GearBinding> Bindings { get; set; } = new();

    // Unescaped encoder: item and option names are often non-ASCII (see ProteusJson).
    internal static readonly JsonSerializerOptions JsonOpts =
        new() { WriteIndented = true, PropertyNameCaseInsensitive = true, Encoder = ProteusJson.Encoder };

    private readonly object gate = new();

    // ── Reading ─────────────────────────────────────────────────────────────────

    // A read view of Bindings, never written: without this each saved binding would be written twice.
    [JsonIgnore] public IReadOnlyList<GearBinding> All { get { lock (gate) return Bindings.ToList(); } }

    public GearBinding? Find(GearKey key)
    {
        lock (gate) return Bindings.FirstOrDefault(b => b.Key == key);
    }

    public bool Has(GearKey key) => Find(key) != null;

    // ── Changing ────────────────────────────────────────────────────────────────

    /// <summary>Add or replace the binding for its key. Returns the binding it replaced, if any.</summary>
    public GearBinding? Set(GearBinding binding)
    {
        lock (gate)
        {
            var at = Bindings.FindIndex(b => b.Key == binding.Key);
            if (at < 0) { Bindings.Add(binding); return null; }
            var old = Bindings[at];
            Bindings[at] = binding;
            return old;
        }
    }

    public GearBinding? Remove(GearKey key)
    {
        lock (gate)
        {
            var at = Bindings.FindIndex(b => b.Key == key);
            if (at < 0) return null;
            var old = Bindings[at];
            Bindings.RemoveAt(at);
            return old;
        }
    }

    /// <summary>
    /// A session-only binding (the test harness). Refused when a saved binding has the key, so the harness can never
    /// replace, and then lose at put-back, something the user saved.
    /// </summary>
    public SessionAdd TryAddSession(GearBinding binding)
    {
        binding.Session = true;
        lock (gate)
        {
            var at = Bindings.FindIndex(b => b.Key == binding.Key);
            if (at < 0) { Bindings.Add(binding); return SessionAdd.Added; }
            if (!Bindings[at].Session) return SessionAdd.StoredExists;
            Bindings[at] = binding;
            return SessionAdd.Replaced;
        }
    }

    /// <summary>Drop every session binding. Returns how many there were.</summary>
    public int RemoveSessionBindings()
    {
        lock (gate) return Bindings.RemoveAll(b => b.Session);
    }

    /// <summary>
    /// The mod was renamed in Penumbra: every binding's record of it names the new folder. A stale record already naming
    /// the new folder in the same binding is dropped first. Returns how many records of SAVED bindings were rewritten
    /// (session bindings follow too, but never make the file be written).
    /// </summary>
    public int MoveMod(string oldDir, string newDir)
    {
        int n = 0;
        lock (gate)
        {
            foreach (var b in Bindings)
            {
                if (!b.Mods.Any(m => Same(m.ModDirectory, oldDir))) continue;
                b.Mods.RemoveAll(m => Same(m.ModDirectory, newDir) && !Same(m.ModDirectory, oldDir));
                foreach (var m in b.Mods.Where(m => Same(m.ModDirectory, oldDir)))
                {
                    m.ModDirectory = newDir;
                    if (!b.Session) n++;
                }
            }
        }
        return n;
    }

    /// <summary>Whether <see cref="ReplaceMod"/> would change a saved binding.</summary>
    internal bool ModDiffers(ProteusModBinding record)
    {
        lock (gate) return Bindings.Any(b => !b.Session && BindToAll.Replaced(b.Mods, record, addIfMissing: false) != null);
    }

    /// <summary>
    /// Bind to All: every binding that already lists the mod holds the record; the others are left alone, or each piece
    /// would wear the mod and switch it off when it comes off. Session bindings follow but are neither counted nor a change.
    /// </summary>
    internal BindAllPut ReplaceMod(ProteusModBinding record)
    {
        int count = 0;
        bool changed = false;
        lock (gate)
        {
            foreach (var b in Bindings)
            {
                if (!b.Mods.Any(m => Same(m.ModDirectory, record.ModDirectory))) continue;
                if (!b.Session) count++;
                if (BindToAll.Replaced(b.Mods, record, addIfMissing: false) is not { } mods) continue;
                b.Mods = mods;
                changed |= !b.Session;
            }
        }
        return new BindAllPut(count, changed);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ── Persistence ─────────────────────────────────────────────────────────────

    /// <summary>The saved bindings as JSON: session bindings are left out.</summary>
    public string Serialize()
    {
        GearBindingStore saved;
        lock (gate) saved = new GearBindingStore { Version = CurrentVersion, Bindings = Bindings.Where(b => !b.Session).ToList() };
        return JsonSerializer.Serialize(saved, JsonOpts);
    }

    /// <summary>
    /// Load <paramref name="path"/>. A missing file is an empty store; a newer version or an unreadable file loads empty
    /// with a warning, so a downgrade cannot silently rewrite it.
    /// </summary>
    public static GearBindingStore Load(string path, IPluginLog? log) => Load(path, log, out _);

    /// <inheritdoc cref="Load(string, IPluginLog?)"/>
    /// <param name="refused">The file exists but was not loaded (newer or unreadable): it must not be overwritten unkept.</param>
    public static GearBindingStore Load(string path, IPluginLog? log, out bool refused)
    {
        refused = false;
        try
        {
            if (!File.Exists(path)) return new GearBindingStore();
            var loaded = JsonSerializer.Deserialize<GearBindingStore>(File.ReadAllText(path), JsonOpts);
            if (loaded == null) { refused = true; return new GearBindingStore(); }

            if (loaded.Version > CurrentVersion)
            {
                log?.Warning("[Proteus] gear_bindings.json is version {0}, newer than this build understands ({1}); " +
                             "starting empty so a downgrade cannot silently rewrite it.", loaded.Version, CurrentVersion);
                refused = true;
                return new GearBindingStore();
            }

            loaded.Bindings.RemoveAll(b => string.IsNullOrEmpty(b.Slot) || b.ItemId == 0);
            foreach (var b in loaded.Bindings) b.Mods ??= new();
            return loaded;
        }
        catch (Exception ex)
        {
            log?.Warning(ex, "[Proteus] Failed to load gear bindings; starting empty.");
            refused = File.Exists(path);
            return new GearBindingStore();
        }
    }
}

/// <summary>The gear bindings' file (<see cref="PendingJsonFile"/>), which never replaces a file this build refused to
/// load without keeping it beside.</summary>
public sealed class GearBindingFile
{
    private readonly string path;
    private readonly IPluginLog? log;
    private readonly PendingJsonFile file;
    private volatile bool keepRefused;   // the loaded file was refused: copy it aside before the first write

    /// <summary>Names the kept copy of a refused file (tests pin it).</summary>
    internal Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    public GearBindingFile(string path, IPluginLog? log)
    {
        this.path = path;
        this.log  = log;
        file = new PendingJsonFile(path, (what, ex) => log?.Warning(ex, "[Proteus] gear bindings: the file's {0} failed.", what),
            KeepRefused);
    }

    public string Path => path;

    public GearBindingStore Load()
    {
        var store = GearBindingStore.Load(path, log, out var refused);
        keepRefused = file.Unread = refused;
        return store;
    }

    /// <summary>Write a save still waiting for its background task, or one that failed; nothing when none is (the last step
    /// on dispose).</summary>
    public void FlushPending() => file.Flush();

    /// <summary>Serialize now, write on a background task.</summary>
    public void SaveDeferred(GearBindingStore store)
    {
        file.Later(Serialized(store));
    }

    /// <summary>Serialize and write now. False when it isn't on disk.</summary>
    public bool SaveNow(GearBindingStore store) => file.Now(Serialized(store));

    /// <summary>The store has nothing new, but an earlier save may have failed: write what is owed, within the framework
    /// thread's wait. False when the disk is still behind.</summary>
    internal bool CatchUp(GearBindingStore store)
        => file.Missed ? SaveNow(store) : file.Flush(PendingJsonFile.FrameworkRetries);

    /// <summary>Copy the file as it is on disk aside (<see cref="BindToAll.CopySuffix"/>). False when that failed.</summary>
    internal bool KeepBindAllCopy() => file.KeepCopy(path + BindToAll.CopySuffix);

    private string? Serialized(GearBindingStore store)
    {
        try { return store.Serialize(); }
        catch (Exception ex) { log?.Warning(ex, "[Proteus] Failed to serialize gear bindings."); return null; }
    }

    /// <summary>A newer or unreadable file this build refused is kept beside it, never silently replaced. False when it can't
    /// be: the save stays owed, so the next flush or unload retries.</summary>
    private bool KeepRefused()
    {
        if (!keepRefused) return true;
        try
        {
            if (File.Exists(path))
            {
                string kept = path + $".refused-{Clock():yyyyMMdd-HHmmss}.bak";
                File.Copy(path, kept, overwrite: false);
                log?.Warning("[Proteus] gear bindings: kept the file this build could not read as {0}", System.IO.Path.GetFileName(kept));
            }
            keepRefused = false;
            return true;
        }
        catch (Exception ex)
        {
            log?.Warning(ex, "[Proteus] gear bindings: could not keep the unreadable file; not saving over it yet.");
            return false;
        }
    }
}
