using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services;

/// <summary>A size the player picked in the Studio stays as picked: the automatic refit leaves that mod's pieces alone.</summary>
public sealed partial class AutoRefitWatcher
{
    /// <summary>How long after a pick the pieces it puts on are taken as the player's choice: past the redraws and the equip
    /// it sets off.</summary>
    internal const int StudioPickMs = 15_000;

    /// <summary>Per mod folder, when the player last picked one of its sizes in the Studio, and until when what comes on is
    /// that pick's.</summary>
    private readonly ConcurrentDictionary<string, (long At, long Until)> studioPicks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When "Refit what I'm wearing now" was last asked for.</summary>
    private long forcedAt;

    /// <summary>
    /// The player picked a size of this mod in the Studio: nothing asked for before may switch another on, and what the pick
    /// brings onto the character — the mod's other pieces too, when it was off — is not refitted. "Refit what I'm wearing
    /// now", pressed afterwards, still is. Framework thread.
    /// </summary>
    internal void LeaveAsChosen(string modDir)
    {
        List<string> slots;
        lock (queueGate)
        {
            slots = queue.Where(q => ModMoveMigration.Same(q.Value.Worn.ModDir, modDir)).Select(q => q.Key).ToList();
            if (runningSlot != null && ModMoveMigration.Same(runningModDir, modDir)) slots.Add(runningSlot);
        }
        // First cancelled, then noted: a job already saving finishes its save, and its switch-on meets the note.
        CancelSlots(slots);
        long now = Environment.TickCount64;
        studioPicks[modDir] = (now, now + StudioPickMs);
    }

    /// <summary>Whether a refit gives way to a size picked in the Studio: one asked for before the pick always, one nobody
    /// asked for while the pick's pieces are still coming on.</summary>
    internal static bool GivesWayToPick((long At, long Until)? pick, bool forced, long asked, long now)
        => pick is { } p && (asked < p.At || (!forced && now < p.Until));

    private bool GivesWayToPick(string? modDir, bool forced, long asked)
        => modDir != null
           && GivesWayToPick(studioPicks.TryGetValue(modDir, out var pick) ? pick : null, forced, asked, Environment.TickCount64);
}
