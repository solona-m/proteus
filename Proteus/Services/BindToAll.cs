using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Proteus.Interop;

namespace Proteus.Services;

/// <summary>Why a Mods row's Bind to All can't be clicked.</summary>
internal enum BindAllBlock { None, NoCollection, Restoring, Nothing }

internal enum BindAllOutcome { Saved, Unreadable, CopyFailed, SaveFailed }

/// <summary>What putting a record into one store did: the saved bindings that now hold it, and whether any had to change.</summary>
internal readonly record struct BindAllPut(int Count, bool Changed);

/// <summary>One store's part: the saved bindings holding the record in memory, and whether that is on disk.</summary>
internal readonly record struct BindAllPart(int Count, bool Saved);

internal readonly record struct BindAllResult(BindAllOutcome Outcome, int Designs, int Gear);

/// <summary>
/// The Mods tab's Bind to All: one mod's state as it is now goes into every design binding, and into every gear binding that
/// already brings it. It only saves: no Penumbra setting is written and nothing on screen changes. Free of Dalamud so the
/// rules can be tested.
/// </summary>
internal static class BindToAll
{
    /// <summary>Added to a bindings file's name for the copy made before the last use. Proteus never reads it.</summary>
    internal const string CopySuffix = ".before-bind-to-all.bak";

    /// <param name="restoring">The login or reload restore hasn't decided yet: the design's colours aren't live, so a capture
    /// now would save the mod without them.</param>
    public static BindAllBlock Block(bool hasCollection, bool restoring, int designs, int gear)
        => !hasCollection ? BindAllBlock.NoCollection
         : restoring ? BindAllBlock.Restoring
         : designs + gear == 0 ? BindAllBlock.Nothing
         : BindAllBlock.None;

    /// <summary>The mod's settings from a read, or null when Penumbra didn't answer. A mod the collection never configured is
    /// off, as its row shows it.</summary>
    public static PenumbraBridge.ModSettingsSnapshot? LiveState(PenumbraBridge.SettingsRead read) => read.Kind switch
    {
        PenumbraBridge.SettingsReadKind.Ok   => read.Settings,
        PenumbraBridge.SettingsReadKind.None => new(false, 0, new Dictionary<string, List<string>>(), false, false),
        _                                    => null,
    };

    /// <summary>How many saved gear bindings bring each mod. A test-harness session binding isn't saved, so isn't counted.</summary>
    public static Dictionary<string, int> GearCounts(IEnumerable<GearBinding> bindings)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in bindings.Where(b => !b.Session))
            foreach (var dir in b.Mods.Select(m => m.ModDirectory).Distinct(StringComparer.OrdinalIgnoreCase))
                counts[dir] = counts.GetValueOrDefault(dir) + 1;
        return counts;
    }

    // ── Putting the record into a list ──────────────────────────────────────────

    /// <summary>
    /// The list with the record in the first matching entry's place and any duplicate dropped, or null when it already holds
    /// exactly that (or doesn't list the mod, without <paramref name="addIfMissing"/>). Always a new list: the UI reads the
    /// old one without a lock. The entry is a clone, since a rename rewrites each binding's record in place.
    /// </summary>
    public static List<ProteusModBinding>? Replaced(List<ProteusModBinding> mods, ProteusModBinding record, bool addIfMissing)
        => Replaced(mods, record, m => m.ModDirectory, addIfMissing);

    private static List<T>? Replaced<T>(List<T> list, T record, Func<T, string> dir, bool addIfMissing)
    {
        bool Matches(T m) => string.Equals(dir(m), dir(record), StringComparison.OrdinalIgnoreCase);

        int at = list.FindIndex(Matches), count = list.Count(Matches);
        if (at < 0 && !addIfMissing) return null;
        var json = JsonSerializer.Serialize(record);
        if (count == 1 && JsonSerializer.Serialize(list[at]) == json) return null;

        var next = list.Where(m => !Matches(m)).ToList();
        next.Insert(at < 0 ? next.Count : at, JsonSerializer.Deserialize<T>(json)!);
        return next;
    }

    // ── The design store ────────────────────────────────────────────────────────

    /// <summary>Whether <see cref="PutInDesigns"/> would change any binding.</summary>
    public static bool DesignsDiffer(DesignBindingStore store, ProteusModBinding record, string? modName)
    {
        var setting = Setting(record, modName);
        return store.Bindings.Values.Any(b => Replaced(b.Mods, record, addIfMissing: true) != null
                                           || NewSnapshot(b, setting) != null);
    }

    /// <summary>
    /// Every design binding gets the record. A whole-character binding gets it in its snapshot too, which is what its restore
    /// reads; a Proteus-only one is never given a snapshot. Nothing else changes, the capture time included: it breaks ties
    /// between designs that match the character equally.
    /// </summary>
    public static BindAllPut PutInDesigns(DesignBindingStore store, ProteusModBinding record, string? modName)
    {
        var setting = Setting(record, modName);
        bool changed = false;
        foreach (var b in store.Bindings.Values)
        {
            if (Replaced(b.Mods, record, addIfMissing: true) is { } mods) { b.Mods = mods; changed = true; }
            if (NewSnapshot(b, setting) is { } snapshot) { b.CharacterMods = snapshot; changed = true; }
        }
        return new BindAllPut(store.Bindings.Count, changed);
    }

    private static List<PenumbraModSetting>? NewSnapshot(DesignBinding b, PenumbraModSetting setting)
        => b.HasCharacterSnapshot ? Replaced(b.CharacterMods, setting, m => m.ModDirectory, addIfMissing: true) : null;

    private static PenumbraModSetting Setting(ProteusModBinding r, string? modName) => new()
    {
        ModDirectory = r.ModDirectory, ModName = modName, Enabled = r.Enabled, Priority = r.Priority, Options = r.Options,
    };

    // ── The live copy ───────────────────────────────────────────────────────────

    /// <summary>
    /// The look a design holds live takes the record too. It is what the player already sees, so nothing changes now; but
    /// with a preset or a gear piece over it, the design's old copy would come back later and be saved by the next Update.
    /// </summary>
    public static void PutLive(OverlayOverrideBag bag, ProteusModBinding record)
        => bag.SetMod(record.ModDirectory, Clone(record.Colors), Clone(record.Gear), new List<string>(record.StackOrder));

    private static T Clone<T>(T value) where T : new()
        => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value)) ?? new T();

    // ── The run ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Capture, copy the files aside, then write both stores. Nothing is written without a capture or a copy; once writing
    /// starts the two stores are independent, and one that throws counts as holding nothing and not saved.
    /// </summary>
    /// <param name="changes">Whether either store would change. Both files are copied when one would, so the two copies are
    /// always from the same moment and can be put back together; neither is when the click changes nothing.</param>
    public static BindAllResult Run(Func<ProteusModBinding?> capture, Func<ProteusModBinding, bool> changes, Func<bool> keepCopies,
        Func<ProteusModBinding, BindAllPart> designs, Func<ProteusModBinding, BindAllPart> gear, Action<Exception> log)
    {
        T Try<T>(Func<T> f, T failed)
        {
            try { return f(); }
            catch (Exception ex) { log(ex); return failed; }
        }

        if (Try(capture, null) is not { } record) return new(BindAllOutcome.Unreadable, 0, 0);
        if (!Try(() => !changes(record) || keepCopies(), false)) return new(BindAllOutcome.CopyFailed, 0, 0);

        var d = Try(() => designs(record), new BindAllPart(0, false));
        var g = Try(() => gear(record), new BindAllPart(0, false));
        return new(d.Saved && g.Saved ? BindAllOutcome.Saved : BindAllOutcome.SaveFailed, d.Count, g.Count);
    }
}
