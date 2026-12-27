using System.Threading;

namespace Proteus.Services;

/// <summary>
/// The materials reload one pending moved-base re-check owes (#154): a body mod's settings change that moved nothing
/// at its first check waits for the re-check, which pays it only when something did move, nothing was held by a live
/// preview, or the change was deliberate — and drops it when a snapshot-refreshing redraw came since. Thread-safe. A
/// plain sealed class on purpose: the pending map removes a holder by reference
/// (<c>TryRemove(KeyValuePair)</c>), so a newer holder with equal contents is never taken for this one.
/// </summary>
/// <param name="changedAt">When the change that scheduled it happened; a later one that joins moves it
/// (<see cref="Touch"/>, <see cref="TryMerge"/>), so each gets the whole wait.</param>
internal sealed class RecheckDebt(long changedAt = 0)
{
    /// <param name="Tick">When the newest change behind the debt happened (<see cref="System.Environment.TickCount64"/>).</param>
    /// <param name="OwedWhileHeld">From an auto refit batch's own write: owed to the batch's end.</param>
    /// <param name="Ambient">Every change behind it was an ambient re-assert (Penumbra's TemporarySetting).</param>
    internal readonly record struct Debt(long Tick, bool OwedWhileHeld, bool Ambient);

    private readonly Lock gate = new();
    private Debt? debt;
    private bool closed;
    private long lastChange = changedAt;

    /// <summary>Adds a change's debt: the newest tick, owed while held if any was, ambient only if all were. False once
    /// closed — the re-check is finishing, and the caller schedules its own.</summary>
    internal bool TryMerge(long tick, bool owedWhileHeld, bool ambient)
    {
        lock (gate)
        {
            if (closed) return false;
            lastChange = System.Math.Max(lastChange, tick);
            debt = debt is { } d
                ? new Debt(System.Math.Max(d.Tick, tick), d.OwedWhileHeld || owedWhileHeld, d.Ambient && ambient)
                : new Debt(tick, owedWhileHeld, ambient);
            return true;
        }
    }

    /// <summary>A change that owes nothing joins: the wait starts over for it. False once closed, as <see cref="TryMerge"/>.</summary>
    internal bool Touch(long tick)
    {
        lock (gate)
        {
            if (closed) return false;
            lastChange = System.Math.Max(lastChange, tick);
            return true;
        }
    }

    /// <summary>Ends the wait when <paramref name="due"/> says so of the newest change. In one step: a change either joins
    /// before the verdict's reads or is refused, never accepted and left unjudged.</summary>
    internal bool TrySeal(System.Func<long, bool> due)
    {
        lock (gate)
        {
            if (!due(lastChange)) return false;
            closed = true;
            return true;
        }
    }

    /// <summary>The debt so far, cleared: what the re-check's verdict judges.</summary>
    internal Debt? Take()
    {
        lock (gate)
        {
            var d = debt;
            debt = null;
            return d;
        }
    }

    /// <summary>Closes the holder and returns any debt merged after <see cref="Take"/>, unjudged.</summary>
    internal Debt? Close()
    {
        lock (gate)
        {
            closed = true;
            var d = debt;
            debt = null;
            return d;
        }
    }
}
