using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Settings = Proteus.Interop.PenumbraBridge.ModSettingsSnapshot;

namespace Proteus.Services;

/// <summary>
/// The settings the last composite used, per collection and mod, so a temporary setting Glamourer writes again after one
/// of our redraws can be told from one that changed (#198). Null settings are an answer too: the collection has none for
/// the mod. Thread-safe: Penumbra's events arrive on whatever thread wrote the setting.
/// </summary>
internal sealed class SettingEchoMemory
{
    private readonly ConcurrentDictionary<(Guid Collection, string Mod), Settings?> seen = new();

    /// <summary>What a composite, or a change just acted on, has read for one mod.</summary>
    internal void Note(Guid collection, string modDir, Settings? settings)
        => seen[(collection, modDir.ToLowerInvariant())] = settings;

    /// <summary>What one discovery read, taken over whole once its composite goes ahead.</summary>
    internal void Seed(IEnumerable<(Guid Collection, string Mod, Settings? Settings)> read)
    {
        foreach (var (collection, mod, settings) in read) Note(collection, mod, settings);
    }

    /// <summary>Whether <paramref name="now"/> is what was already used. A mod nothing is known of is never an echo.</summary>
    internal bool IsEcho(Guid collection, string modDir, Settings? now)
        => seen.TryGetValue((collection, modDir.ToLowerInvariant()), out var was) && Same(was, now);

    /// <summary>On or off, priority, and the options chosen in each group whatever their order; a group with nothing
    /// chosen is the same as one not listed. Whether a temporary setting holds it says nothing about what it draws.</summary>
    internal static bool Same(Settings? a, Settings? b)
    {
        if (a is not { } x || b is not { } y) return a == null && b == null;
        if (x.Enabled != y.Enabled || x.Priority != y.Priority) return false;
        static Dictionary<string, HashSet<string>> Chosen(Settings s)
            => (s.Options ?? []).Where(g => g.Value is { Count: > 0 })
                                .ToDictionary(g => g.Key, g => g.Value.ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        var (p, q) = (Chosen(x), Chosen(y));
        return p.Count == q.Count && p.All(g => q.TryGetValue(g.Key, out var other) && g.Value.SetEquals(other));
    }
}

/// <summary>
/// A temporary setting written inside our own redraw's echo window is judged once the window has closed: one look per mod
/// however many events came, against <see cref="SettingEchoMemory"/>. Glamourer writes every temporary setting again after
/// each redraw, so acting on them all would loop; ignoring them all lost real changes (#198).
/// </summary>
internal sealed class SettingRechecks(SettingEchoMemory memory, SettingRechecks.IPort port)
{
    /// <summary>What a re-check asks of the plugin; a stand-in in tests.</summary>
    internal interface IPort
    {
        long Now { get; }

        /// <summary>When the echo window of our newest redraw closes, on <see cref="Now"/>'s clock.</summary>
        long WindowEnds { get; }

        /// <summary>False once the plugin is disposed or switched off.</summary>
        bool Alive { get; }

        Guid? PlayerCollection { get; }

        /// <summary>The mod's settings now, null when the collection has none; false when they could not be read.</summary>
        bool TryRead(Guid collection, string modDir, out Settings? settings);

        /// <summary>Run <paramref name="action"/> on the framework thread after a delay.</summary>
        void After(long delayMs, Action action);

        /// <summary>The setting really changed.</summary>
        void Act(Guid collection, string modDir, bool own);
    }

    /// <summary>How often a re-check moves on to the end of a newer redraw's window before it judges anyway.</summary>
    internal const int MaxRearms = 4;

    private sealed class Pending(Guid collection, bool own)
    {
        public readonly Guid Collection = collection;

        /// <summary>Every change merged here was the auto refit's own write: only then does what follows wait for its
        /// batch.</summary>
        public bool Own = own;
        public int Rearms;
    }

    private readonly Dictionary<string, Pending> pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock gate = new();

    /// <summary>Look at this mod again when the window has closed. Any thread.</summary>
    internal void Schedule(Guid collection, string modDir, bool own)
    {
        var mine = new Pending(collection, own);
        lock (gate)
        {
            if (pending.TryGetValue(modDir, out var there) && there.Collection == collection)
            {
                there.Own &= own;
                return;
            }
            pending[modDir] = mine;
        }
        Arm(modDir, mine);
    }

    private void Arm(string modDir, Pending mine)
        => port.After(Math.Max(0, port.WindowEnds - port.Now) + 1, () => Run(modDir, mine));

    /// <summary>Framework thread.</summary>
    private void Run(string modDir, Pending mine)
    {
        bool rearm;
        lock (gate)
        {
            // Replaced meanwhile by a change in another collection.
            if (!pending.TryGetValue(modDir, out var there) || !ReferenceEquals(there, mine)) return;
            rearm = port.Alive && port.Now < port.WindowEnds && mine.Rearms < MaxRearms;
            if (rearm) mine.Rearms++;
            // Out before the read below: a change from here on gets a look of its own.
            else pending.Remove(modDir);
        }
        if (rearm)
        {
            Arm(modDir, mine);
            return;
        }

        if (!port.Alive || port.PlayerCollection != mine.Collection) return;
        if (!port.TryRead(mine.Collection, modDir, out var now) || memory.IsEcho(mine.Collection, modDir, now)) return;
        memory.Note(mine.Collection, modDir, now);
        port.Act(mine.Collection, modDir, mine.Own);
    }
}
