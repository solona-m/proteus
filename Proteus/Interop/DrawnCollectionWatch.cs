using System;
using System.Collections.Generic;

namespace Proteus.Interop;

/// <summary>
/// Publishes the collection Penumbra drew the local player with, for a player Penumbra's object lookup rejects (see
/// <see cref="PlayerCollectionResolver"/>). Driven from the framework thread; <see cref="Published"/> may be read from any.
/// <list type="bullet">
/// <item>A player address Penumbra's lookup has accepted once is never answered for again (sticky for the plugin load):
/// every Latin-named character keeps exactly the old behaviour.</item>
/// <item>An address is answered for only after two counted checks, at least <see cref="RefreshMs"/> apart, both found it
/// rejected. A check counts only when the character's name has loaded: a half-loaded character is rejected too.</item>
/// <item>Checks run when the address or draw object changes, or every <see cref="RefreshMs"/>; between redraws (no draw
/// object) the last answer is kept.</item>
/// <item>Once an answer is published, a worse outcome replaces it only when it still holds on a check at least
/// <see cref="RefreshMs"/> after the first, with no ok between, which absorbs the moments after redraws (however close
/// together) when Penumbra does not know the new draw object yet.</item>
/// </list>
/// Logs one line per change of its state, with no names and no ids.
/// </summary>
internal sealed class DrawnCollectionWatch
{
    public const long RefreshMs = 1000;

    private readonly Func<bool> onFrameworkThread;
    private readonly Func<(bool ObjectValid, bool IndividualSet, (Guid Id, string Name) Effective)?> askP4Quiet;
    private readonly Func<nint, (nint GameObject, (Guid Id, string Name) Collection)> askDrawn;
    private readonly Action<string> info;

    private volatile DrawnCollectionAnswer? published;

    // Framework thread only, below.
    private readonly HashSet<nint> validSeen = [];
    private nint current;
    private nint lastDraw;
    private bool checkedOnce;
    private long lastCheck;
    private long? firstInvalidAt;
    private bool confirmed;
    private long? pendingWorseAt;
    private bool lastIndividual;
    private string? lastKey;

    public DrawnCollectionWatch(Func<bool> onFrameworkThread,
                                Func<(bool ObjectValid, bool IndividualSet, (Guid Id, string Name) Effective)?> askP4Quiet,
                                Func<nint, (nint GameObject, (Guid Id, string Name) Collection)> askDrawn,
                                Action<string> info)
    {
        this.onFrameworkThread = onFrameworkThread;
        this.askP4Quiet = askP4Quiet;
        this.askDrawn = askDrawn;
        this.info = info;
    }

    /// <summary>The drawn collection for the current player, or null.</summary>
    public DrawnCollectionAnswer? Published => published;

    /// <summary>
    /// One framework tick. True when the published collection became a different, non-null id: the caller then raises
    /// its collection-changed event.
    /// </summary>
    public bool Tick(long nowMs, nint player, nint drawObject, bool nameReady)
    {
        if (!onFrameworkThread()) return false;
        var before = published?.Id;

        if (player == 0)
        {
            // Logged out, or a load screen: whatever comes next is confirmed afresh.
            published = null;
            current = 0;
            ForgetAddress();
            return false;
        }

        bool due = false;
        if (player != current)
        {
            published = null;
            current = player;
            ForgetAddress();
            due = true;
        }

        if (drawObject == 0) return false;   // mid-redraw: keep the answer, ask nothing
        if (drawObject != lastDraw) { lastDraw = drawObject; due = true; }
        if (!due && checkedOnce && nowMs - lastCheck < RefreshMs) return false;
        checkedOnce = true;
        lastCheck = nowMs;

        if (!nameReady) return false;                   // not counted: a half-loaded character is rejected too
        if (validSeen.Contains(player)) return false;   // Penumbra identifies this player: nothing to do, ever

        var p4 = askP4Quiet();
        if (p4 is not { } a)
        {
            // Neither confirms nor clears; once confirmed it counts as a worse outcome.
            if (confirmed) Apply(nowMs, DrawnOutcome.P4Failed, null, lastIndividual);   // P4 said nothing: the last it said
            return Changed(before);
        }
        if (a.ObjectValid)
        {
            validSeen.Add(player);
            published = null;
            firstInvalidAt = null;
            confirmed = false;
            pendingWorseAt = null;
            return false;
        }
        if (!confirmed)
        {
            if (firstInvalidAt is not { } first) { firstInvalidAt = nowMs; return false; }
            if (nowMs - first < RefreshMs) return false;
            confirmed = true;
        }

        lastIndividual = a.IndividualSet;
        var (outcome, answer) = PlayerCollectionResolver.Ask(player, drawObject, askDrawn);
        Apply(nowMs, outcome, answer, a.IndividualSet);
        return Changed(before);
    }

    /// <summary>Penumbra went away: no answer until it is back and the player is confirmed again.</summary>
    public void Reset()
    {
        published = null;
        current = 0;
        ForgetAddress();
    }

    private void ForgetAddress()
    {
        lastDraw = 0;
        checkedOnce = false;
        firstInvalidAt = null;
        confirmed = false;
        pendingWorseAt = null;
    }

    private void Apply(long nowMs, DrawnOutcome outcome, DrawnCollectionAnswer? answer, bool individual)
    {
        if (outcome == DrawnOutcome.Ok)
        {
            pendingWorseAt = null;
            published = answer;
        }
        else if (published == null)
        {
            pendingWorseAt = null;
        }
        else if (pendingWorseAt is not { } since)
        {
            pendingWorseAt = nowMs;   // may be the moment after a redraw: look again a refresh later
            return;
        }
        else if (nowMs - since < RefreshMs)
        {
            return;                   // another redraw inside the window: still not long enough
        }
        else
        {
            pendingWorseAt = null;
            published = null;
        }
        Diagnose(individual, outcome);
    }

    private void Diagnose(bool individual, DrawnOutcome outcome)
    {
        bool present = published != null;
        var key = $"{individual}|{outcome}|{present}";
        if (key == lastKey) return;
        lastKey = key;
        info(Line(individual, outcome, present));
    }

    /// <summary>The diagnostic line: yes/no and an outcome word, never a name or an id.</summary>
    internal static string Line(bool individual, DrawnOutcome outcome, bool published)
        => $"[Proteus] player collection: Penumbra did not identify the player (individual={YesNo(individual)}); "
         + $"drawn collection: answer={PlayerCollectionResolver.Word(outcome)} published={YesNo(published)}";

    private static string YesNo(bool b) => b ? "yes" : "no";

    private bool Changed(Guid? before) => published?.Id is { } now && now != before;
}
