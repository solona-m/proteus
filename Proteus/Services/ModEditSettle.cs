using System;
using System.Collections.Concurrent;

namespace Proteus.Services;

/// <summary>
/// Waits out a burst of Penumbra "mod edited" events before acting on them. Penumbra raises <c>Edited</c> when it
/// changes a mod in memory, and saves the mod's <c>meta.json</c> later (deleting an option queues the save for the next
/// framework tick and writes it on a task), so reading the file the moment the event arrives would read it stale. A mod
/// is due once <see cref="SettleMs"/> have passed since its LAST event, each new one re-arming the wait. Safe to call
/// from any thread: Penumbra's events fire on the caller's.
/// </summary>
internal sealed class ModEditSettle
{
    /// <summary>The quiet time before a mod counts as settled, as the auto refit's own index debounce.</summary>
    public const long SettleMs = 2000;

    private readonly ConcurrentDictionary<string, long> due = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A mod was edited at <paramref name="nowMs"/>; its wait starts again.</summary>
    public void Note(string modDir, long nowMs)
    {
        if (string.IsNullOrEmpty(modDir)) return;
        due[modDir] = nowMs + SettleMs;
    }

    /// <summary>
    /// Whether <paramref name="openDir"/> has settled since its last event, consuming it if so. Edits to other mods are
    /// forgotten once they settle, so they never pile up.
    /// </summary>
    public bool TakeDue(string? openDir, long nowMs)
    {
        bool hit = false;
        foreach (var (dir, at) in due)
        {
            if (at > nowMs) continue;
            if (!due.TryRemove(new(dir, at))) continue;   // re-armed meanwhile: still waiting
            if (openDir != null && string.Equals(dir, openDir, StringComparison.OrdinalIgnoreCase)) hit = true;
        }
        return hit;
    }
}
