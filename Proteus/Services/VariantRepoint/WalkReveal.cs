using System;
using System.Collections.Generic;
using static Proteus.Services.VariantRepointPlan;

namespace Proteus.Services;

/// <summary>What came of a walk's changes.</summary>
/// <param name="EntrySeen">Penumbra served the edit before the reveal (true when nothing was waited for).</param>
internal readonly record struct Brought(bool Reloaded, Reveal Revealed, bool EntrySeen)
{
    public bool Redrew => Revealed == Reveal.Redraw;
}

/// <summary>The order in which a walk's changes are brought onto the character, apart from the game it happens in.</summary>
internal static class WalkReveal
{
    internal const int TakenPollMs = 150, TakenTimeoutMs = 1500, RedrawLandsMs = 5000, LandsPollMs = 50;

    internal interface ISteps
    {
        bool Stopped { get; }
        long NowMs { get; }
        void Sleep(int ms);
        /// <summary>Reload the mods, and redraw in the same framework hop when <paramref name="redrawCause"/> is given.</summary>
        bool Reload(IReadOnlyList<RootReload> roots, string? redrawCause);
        string? MetaBlob();
        /// <summary>Ask for one in-place gear reload; false when Glamourer is missing or refuses.</summary>
        bool ReloadInPlace();
        void Redraw();
    }

    /// <summary>
    /// Reload the changed mods, then bring the change on. A redraw Gear variants or the old Bibo skin asks for goes out in
    /// the hop that reloads, as ever. What only the show accessories stage asks for waits until Penumbra serves the edit
    /// (<paramref name="taken"/>), since ReloadMod returns before it does: on a timeout the automatic walk leaves it to the
    /// next load, and a <paramref name="button"/> goes ahead.
    /// </summary>
    internal static Brought BringOn(ReloadPlan plan, Func<string?, bool>? taken, bool button, ISteps s)
    {
        if (s.Stopped || (plan.Roots.Count == 0 && plan.Reveal == Reveal.None)) return new Brought(false, Reveal.None, true);
        bool waits = plan.Cause == ShowLabel && plan.Reveal != Reveal.None;
        bool reloaded = plan.Roots.Count > 0
                        && s.Reload(plan.Roots, !waits && plan.Reveal == Reveal.Redraw ? plan.Cause : null);
        if (!waits) return new Brought(reloaded, plan.Reveal, true);

        bool seen = taken == null || WaitUntilTaken(taken, s);
        if (s.Stopped || (!seen && !button)) return new Brought(reloaded, Reveal.None, seen);
        if (plan.Reveal == Reveal.InPlace)
            return new Brought(reloaded, s.ReloadInPlace() ? Reveal.InPlace : Reveal.None, seen);
        s.Redraw();
        return new Brought(reloaded, Reveal.Redraw, seen);
    }

    private static bool WaitUntilTaken(Func<string?, bool> taken, ISteps s)
    {
        long until = s.NowMs + TakenTimeoutMs;
        while (!s.Stopped)
        {
            if (taken(s.MetaBlob())) return true;
            if (s.NowMs >= until) break;
            s.Sleep(TakenPollMs);
        }
        return false;
    }

    /// <summary>
    /// After an undo's redraw: once it has landed (or 5 s on), <paramref name="rehost"/> moves the overlay to another slot.
    /// "done" or "timed-out"; null when the plugin unloads meanwhile.
    /// </summary>
    internal static string? Rehost(Func<bool> landed, Func<bool> rehost, ISteps s)
    {
        long until = s.NowMs + RedrawLandsMs;
        while (!s.Stopped && !landed() && s.NowMs < until) s.Sleep(LandsPollMs);
        if (s.Stopped) return null;
        bool done = rehost();
        return s.Stopped ? null : done ? "done" : "timed-out";
    }
}
