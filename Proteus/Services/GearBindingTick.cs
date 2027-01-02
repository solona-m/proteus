using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;

namespace Proteus.Services;

/// <summary>What the tick needs from the game and the other services; the service implements it over Dalamud.</summary>
public interface IGearTickHost
{
    /// <summary><c>PluginEnabled && (session override ?? GearBindingEnabled)</c>.</summary>
    bool FeatureOn { get; }

    bool PlayerPresent { get; }

    /// <summary>The character has a draw object. Glamourer's automation has dressed it by then; before, the game's own gear
    /// could be read as worn, and the automation would look like a bound piece coming off.</summary>
    bool PlayerDrawn { get; }

    /// <summary>The design boot restore is still to resolve: the first baseline waits for it (D7).</summary>
    bool BootRestoreArmed { get; }

    bool DesignActive { get; }

    /// <summary>Glamourer's player state, or null when unreadable.</summary>
    JObject? ReadState();

    /// <summary>Milliseconds since Glamourer's last foreign reapply, or -1 when none was seen.</summary>
    long MsSinceForeignReapply { get; }

    IReadOnlyCollection<string> CarrierSlots { get; }
    IReadOnlyCollection<ulong> CarrierItemIds { get; }
}

public enum GearTickMode { FirstBaseline, Running, AwaitingDeparture, Held }

/// <summary>
/// The settle (D21, D22, D25), the toggle edges (D8), the absorb latch (D6), logout (D7) and the harness hold (D28),
/// driven by <see cref="Tick"/> on the framework thread. The engine does the work; this decides when.
/// </summary>
public sealed class GearBindingTick
{
    public const int SettleMs = 500;
    public const int RetryMs = 1000;
    public const int MaxRetries = 10;
    public const int DepartureTimeoutMs = 20000;

    private readonly GearBindingEngine engine;
    private readonly IGearTickHost host;
    private readonly IPluginLog log;
    private readonly int automationWindowMs;

    private long dueAt;                  // 0 = no settle due (Interlocked: triggers come from any thread)
    private long heldSince;
    private bool cappedLogged;
    private bool absorbArmed;
    private bool releasePending;
    private bool? lastFeatureOn;
    private GearTickMode heldFrom = GearTickMode.Running;
    private long departureDeadline;
    private int penumbraTries;
    private int releaseTries;
    private Dictionary<string, ulong>? baseline;

    // Off-thread requests, applied first on the next tick (D28).
    private int releaseRequest;          // 0 none, 1 Release(false), 2 Release(true)
    private int endRequest;

    public GearBindingTick(GearBindingEngine engine, IGearTickHost host, IPluginLog log, int automationWindowMs)
    {
        this.engine = engine;
        this.host = host;
        this.log = log;
        this.automationWindowMs = automationWindowMs;
    }

    public GearTickMode Mode { get; private set; } = GearTickMode.FirstBaseline;
    public long DueAt => System.Threading.Interlocked.Read(ref dueAt);
    public bool AbsorbArmed => absorbArmed;
    public bool ReleasePending => releasePending;
    public GearTickMode HeldFrom => heldFrom;
    public IReadOnlyDictionary<string, ulong>? Worn => baseline;

    /// <summary>A settle is due or waiting (D25).</summary>
    public bool Pending => host.FeatureOn && Mode != GearTickMode.Held && DueAt != 0;

    /// <summary>The bound pieces already worn don't show their colours yet: the first baseline hasn't run, and is still
    /// trying to.</summary>
    public bool Baselining => host.FeatureOn && Mode == GearTickMode.FirstBaseline && !gaveUpWaiting;

    public bool IsWorn(GearKey key)
        => baseline != null && baseline.TryGetValue(key.Slot, out var id) && id == key.ItemId && id != 0;

    /// <summary>An equip, redraw or finalization: settle once things are quiet. Any thread.</summary>
    public void Trigger(long now)
    {
        gaveUpWaiting = false;
        System.Threading.Interlocked.Exchange(ref dueAt, now + SettleMs);
    }

    // What the absorb latch's settle is reported as: a design's takeover or a put-back's release.
    private string absorbOutcome = "baseline";

    // The first baseline gave up on Penumbra: no self-trigger until a real event (EDGE-16: one log line, not one per 10 s).
    private volatile bool gaveUpWaiting;

    // The first baseline has waited for the character to be drawn: a full settle runs once it is.
    private bool awaitingDraw;

    private void ArmAbsorb(string outcome)
    {
        absorbArmed = true;
        absorbOutcome = outcome;
    }

    /// <summary>A bound design took over (D6). Framework thread.</summary>
    public void OnTakeover(long now)
    {
        engine.YieldToDesign();
        if (host.FeatureOn && Mode != GearTickMode.Held)
        {
            ArmAbsorb("absorbed-design");
            Trigger(now);
        }
    }

    /// <summary>Logout (D7): forget everything with no write, then wait for the leaving character to go.</summary>
    public void OnLogout(long now)
    {
        engine.ForgetAll("logout");
        engine.Note("forgotten-logout");
        baseline = null;
        absorbArmed = false;
        releasePending = false;
        System.Threading.Interlocked.Exchange(ref dueAt, 0);
        heldSince = 0;
        if (Mode == GearTickMode.Held) heldFrom = GearTickMode.AwaitingDeparture;
        else Mode = GearTickMode.AwaitingDeparture;
        departureDeadline = now + DepartureTimeoutMs;
    }

    // ── The harness hold (D28) ──────────────────────────────────────────────────

    /// <summary>Cancel the settle and hold. The caller then runs the engine's quiesce.</summary>
    public void EnterHeld()
    {
        System.Threading.Interlocked.Exchange(ref dueAt, 0);
        heldSince = 0;
        if (Mode == GearTickMode.Held) return;
        heldFrom = Mode;
        Mode = GearTickMode.Held;
    }

    public void Release(bool putBackCompleted, long now)
    {
        if (Mode != GearTickMode.Held) return;
        Mode = heldFrom;
        if (host.FeatureOn)
        {
            ArmAbsorb("absorbed-put-back");
            if (putBackCompleted) { releasePending = true; releaseTries = 0; }
            Trigger(now);
        }
        else if (putBackCompleted)
            engine.ClearHarnessState("released while off");
    }

    public void EndHarness(long now)
    {
        if (Mode == GearTickMode.Held) Release(false, now);
        engine.EndHarness(releasePending);
    }

    /// <summary>Off the framework thread only a request is set; the next tick applies it first.</summary>
    public void RequestRelease(bool putBackCompleted)
        => System.Threading.Interlocked.Exchange(ref releaseRequest, putBackCompleted ? 2 : 1);

    public void RequestEnd() => System.Threading.Interlocked.Exchange(ref endRequest, 1);

    // ── The tick ────────────────────────────────────────────────────────────────

    public void Tick(long now)
    {
        // 0. Off-thread requests.
        switch (System.Threading.Interlocked.Exchange(ref releaseRequest, 0))
        {
            case 1: Release(false, now); break;
            case 2: Release(true, now); break;
        }
        if (System.Threading.Interlocked.Exchange(ref endRequest, 0) == 1) EndHarness(now);

        // 1. The toggle and its edges.
        bool on = host.FeatureOn;
        if (!on)
        {
            System.Threading.Interlocked.Exchange(ref dueAt, 0);
            absorbArmed = false;
            heldSince = 0;
            if (releasePending)
            {
                releasePending = false;
                engine.ClearHarnessState("off before release");
            }
            if (lastFeatureOn == true)
            {
                engine.ForgetAll("off");
                engine.Note("skipped-off");
                baseline = null;
            }
            lastFeatureOn = false;
            return;
        }
        if (lastFeatureOn == false)
        {
            if (Mode == GearTickMode.Held)
            {
                if (heldFrom == GearTickMode.FirstBaseline) heldFrom = GearTickMode.Running;
            }
            else
            {
                // As at load: the bound pieces worn now show their colours, and their mods go off with them.
                if (Mode == GearTickMode.Running) Mode = GearTickMode.FirstBaseline;
                Trigger(now);
            }
        }
        lastFeatureOn = true;

        // 2. Held.
        if (Mode == GearTickMode.Held) return;

        // 3. Waiting for the leaving character.
        if (Mode == GearTickMode.AwaitingDeparture)
        {
            if (host.PlayerPresent && now < departureDeadline) return;
            Mode = GearTickMode.FirstBaseline;
            Trigger(now);
            return;
        }

        // 4. Boot restore, no player, or (for the first baseline) one not drawn yet.
        bool undrawn = Mode == GearTickMode.FirstBaseline && !host.PlayerDrawn;
        if (undrawn) awaitingDraw = true;
        if (host.BootRestoreArmed || !host.PlayerPresent) return;
        if (undrawn) return;
        if (awaitingDraw)
        {
            awaitingDraw = false;
            Trigger(now);
        }
        if (Mode == GearTickMode.FirstBaseline && DueAt == 0 && !gaveUpWaiting) Trigger(now);

        // 5. Due, and not inside Glamourer automation's pairing window.
        var due = GearBindingPlanner.SettleDue(now, DueAt, host.MsSinceForeignReapply, heldSince, automationWindowMs);
        if (!due.Run)
        {
            if (DueAt != 0 && now >= DueAt) System.Threading.Interlocked.Exchange(ref dueAt, due.NewDueAt);
            if (heldSince == 0 && due.HeldSince != 0) engine.Note("held-automation");
            heldSince = due.HeldSince;
            if (due.HeldSince == 0) cappedLogged = false;
            return;
        }
        heldSince = 0;
        if (due.Capped && !cappedLogged)
        {
            log.Information("[Proteus] gear-binding: automation hold capped at 5 s; settling");
            cappedLogged = true;
        }
        else if (!due.Capped) cappedLogged = false;

        var before = engine.LastDecision;
        Settle(now);
        if (due.Capped && engine.LastDecision is { } decided && !ReferenceEquals(decided, before))
            decided.AutomationHoldCapped = true;
    }

    /// <summary>Steps 6–11: a due settle, outside the automation hold.</summary>
    private void Settle(long now)
    {
        // 6. Glamourer.
        var state = host.ReadState();
        if (state == null)
        {
            bool keep = absorbArmed || releasePending || Mode == GearTickMode.FirstBaseline;
            System.Threading.Interlocked.Exchange(ref dueAt, keep ? now + RetryMs : 0);
            return;
        }

        // 7. What is worn.
        var worn = GearBindingPlanner.ReadWorn(state, host.CarrierSlots, host.CarrierItemIds, baseline);

        // 8. The absorb latch: take what is worn as it is, apply nothing.
        if (absorbArmed)
        {
            baseline = worn;
            absorbArmed = false;
            engine.Note(absorbOutcome);
            System.Threading.Interlocked.Exchange(ref dueAt, Mode == GearTickMode.FirstBaseline ? now + SettleMs : 0);
            if (!releasePending) return;
        }

        // 8b. The release work after a completed put-back.
        if (releasePending)
        {
            var report = engine.SettleRelease(worn, host.DesignActive);
            if (report.NeedsPenumbra)
            {
                if (++releaseTries < MaxRetries)
                {
                    System.Threading.Interlocked.Exchange(ref dueAt, now + RetryMs);
                    return;
                }
                log.Warning("[Proteus] gear-binding: release work gave up, Penumbra isn't answering");
                engine.ReleaseGaveUp(worn);
            }
            releasePending = false;
            releaseTries = 0;
            if (Mode != GearTickMode.FirstBaseline) System.Threading.Interlocked.Exchange(ref dueAt, 0);
            return;
        }

        // 9. Nothing changed.
        var before = baseline ?? new Dictionary<string, ulong>();
        var changed = GearBindingPlanner.Diff(before, worn);
        if (changed.Count == 0 && Mode != GearTickMode.FirstBaseline)
        {
            System.Threading.Interlocked.Exchange(ref dueAt, 0);
            return;
        }

        // 11. First baseline: colours only for the bound pieces worn now, and their mods go off with them.
        if (Mode == GearTickMode.FirstBaseline)
        {
            var wornBound = worn.Where(kv => kv.Value != 0)
                .Select(kv => new GearKey(kv.Key, kv.Value)).Where(engine.Store.Has).ToList();
            if (!host.DesignActive && wornBound.Count > 0)
            {
                if (!PenumbraReadable(now)) return;
                if (engine.Republish(wornBound) is not { } keys) { RetryPenumbra(now); return; }
                if (keys.Count > 0)
                    log.Information("[Proteus] gear-binding: {0} already worn; their colours are shown, and taking them off switches their mods off",
                        string.Join(", ", keys.Select(engine.Describe)));
                engine.Note(keys.Count > 0 ? "republished" : "baseline", keys.Select(k => k.Slot));
            }
            else engine.Note("baseline");
            penumbraTries = 0;
            baseline = worn;
            Mode = GearTickMode.Running;
            System.Threading.Interlocked.Exchange(ref dueAt, 0);
            return;
        }

        var plan = GearBindingPlanner.PlanGearApply(before, worn, engine.Store.Has,
            engine.Active.Select(a => a.Key).ToList(), absorb: false);
        if (!plan.IsEmpty)
        {
            // 10. Penumbra and discovery are read only now.
            if (!PenumbraReadable(now)) return;
            if (!engine.ApplyPlan(plan, plan.Apply.Count == 0 ? "put-back" : "applied")) { RetryPenumbra(now); return; }
        }
        penumbraTries = 0;
        baseline = worn;
        System.Threading.Interlocked.Exchange(ref dueAt, 0);
    }

    private bool PenumbraReadable(long now)
    {
        if (engine.PenumbraReadable()) return true;
        RetryPenumbra(now);
        return false;
    }

    private void RetryPenumbra(long now)
    {
        if (++penumbraTries < MaxRetries)
        {
            System.Threading.Interlocked.Exchange(ref dueAt, now + RetryMs);
            return;
        }
        log.Warning("[Proteus] gear-binding: Penumbra isn't answering; this change is skipped");
        engine.Note("skipped-unreadable");
        penumbraTries = 0;
        if (Mode == GearTickMode.FirstBaseline) gaveUpWaiting = true;
        System.Threading.Interlocked.Exchange(ref dueAt, 0);
    }

    /// <summary>The toggle went off and the harness asks whether a settle is armed for the next on (tests).</summary>
    internal void ForceBaseline(Dictionary<string, ulong>? worn) => baseline = worn;
}
