using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Penumbra.Api.Enums;

namespace Proteus.Services;

public partial class CompositorService
{
    // ── Invisible auto-glasses (opt-in) ──────────────────────────────────────────
    // Ownership is remembered, not inferred: the carrier is a real item players wear by choice, so the injected glasses
    // are ours only when we recorded equipping them (Configuration.InjectedGlasses) and that item is still worn. The one
    // exception is a take-over (AdoptCarrierGlassesIfOurs): while the option is on, Glamourer reporting EXACTLY the
    // carrier's row with no record — a design or automation saved while our pair was on put it back — makes it ours.

    // Don't re-equip the invisible pair within this window: a recomposite before the model loads would loop inject → recomposite.
    private const int GlassesInjectCooldownMs = 5000;
    // Written by the composite, the retry timer and the redraw-hook task: Interlocked only.
    private long _lastGlassesInjectTick;

    // When Proteus last EQUIPPED the glasses carrier (the inject tick above also runs from a removal, for the cooldown):
    // the drawn check's "a carrier was equipped just now" deferral reads this one. Interlocked only.
    private long _lastGlassesEquipTick;

    // When Proteus last took the glasses carrier off (0 = never): a walk still showing it within
    // CarrierDecisions.RemovalGraceMs is that removal in flight, not a pair the player put on. Interlocked only.
    private long _glassesRemovedAt;

    // Live polls made this host decision before an equip (CarrierDecisions.GlassesLivePollCap). Interlocked only.
    private int _glassesLivePolls;

    // Failure removals of the glasses carrier, and the rest that bounds them (see GlassesChurn).
    private readonly GlassesChurn _glassesChurn = new();

    // The last glasses lines logged, so each logs once until it changes.
    private string? _lastGlassesStopLog, _lastGlassesRestLog, _lastGlassesGapLog;

    // Same guard for the Emperor's-ring injection, kept per slot: taking one host's carrier off must never delay
    // equipping the next host's (a host move rir->ril).
    private const int RingInjectCooldownMs = 5000;
    private readonly CarrierCooldowns _carrierCooldowns = new();

    // Consecutive asks per ring slot (CarrierDecisions.AskCap), counted per host-decision epoch and reset whenever the
    // slot is seen drawn. A user's log showed an unbounded ask loop, one every 5.25 s.
    private readonly CarrierAskCounter _carrierAsks = new();
    private long _hostDecisionEpoch;
    private readonly ConcurrentDictionary<string, byte> _carrierGaveUpLogged = new(StringComparer.OrdinalIgnoreCase);

    // When Proteus last took its carrier off a slot: a walk still showing it inside CarrierDecisions.RemovalGraceMs is
    // that removal in flight, not a piece the player put on (the log's false "no record" 0.9 s after a removal).
    private readonly ConcurrentDictionary<string, long> _carrierRemovedAt = new(StringComparer.OrdinalIgnoreCase);

    // When _equippedAccessoryModels was last assigned: a walk older than the slot's last ask + settle is stale evidence.
    private long _accessoryWalkTick;

    /// <summary>Stamp the accessory walk; called wherever <see cref="_equippedAccessoryModels"/> is assigned.</summary>
    /// <remarks>Stamped with the time the walk was READ (taken inside the framework call, before the read), not applied:
    /// a walk read before a drawn-check confirmation must never pass as newer than it.</remarks>
    private void NoteAccessoryWalk(long readAtTick) => Interlocked.Exchange(ref _accessoryWalkTick, readAtTick);

    /// <summary>The newest ring-carrier ask on any slot (for the drawn check's "equipped just now" deferral).</summary>
    private long LastRingAskTick
        => InvisibleRing.CarrierSlots.Max(c => _carrierAsks.LastAskTick(c.Slot));

    // What we equipped, remembered rather than inferred, so teardown works before the first successful walk; never
    // acted on when the walk says another item is there. Persisted (Configuration.InjectedRingSlot), since the ring
    // is an ordinary item and ownership must survive a reload. Comma-joined so the single-slot field carries a set.
    private IReadOnlyList<string> _injectedCarrierSlots
    {
        get => config.InjectedRingSlot is { Length: > 0 } s
            ? s.Split(',', StringSplitOptions.RemoveEmptyEntries)
            : [];
        set
        {
            var joined = value.Count == 0
                ? null
                : string.Join(",", value.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal));
            if (config.InjectedRingSlot == joined) return;
            config.InjectedRingSlot = joined;
            config.Save();
        }
    }

    // The record is read, changed and written back; reconciles run on several threads (the composite, the redraw hook,
    // the retry timer), so the two changes are serialised: an interleaving could drop a slot and strand its carrier.
    private readonly object _carrierRecordLock = new();

    private void MarkCarrierInjected(string slot)
    {
        lock (_carrierRecordLock)
        {
            if (_injectedCarrierSlots.Contains(slot, StringComparer.Ordinal)) return;
            _injectedCarrierSlots = [.. _injectedCarrierSlots, slot];
        }
    }

    private void MarkCarrierRemoved(string slot)
    {
        lock (_carrierRecordLock)
        {
            if (!_injectedCarrierSlots.Contains(slot, StringComparer.Ordinal)) return;
            _injectedCarrierSlots = _injectedCarrierSlots.Where(s => s != slot).ToList();
        }
    }

    // Persisted like the ring slots: removing the pair is only safe when we put it there, and that must survive a reload.
    private bool _injectedGlasses
    {
        get => config.InjectedGlasses;
        set
        {
            if (config.InjectedGlasses == value) return;
            config.InjectedGlasses = value;
            // Before the save, so a reader that captured the old generation sees the bump however the write races.
            Interlocked.Increment(ref _glassesRecordGeneration);
            config.Save();
        }
    }

    // Bumped on every change to the record above. ReconcileInvisibleGlasses can run on two threads at once — the
    // redraw hook checks _compositesInFlight when it SCHEDULES its Task.Run and never again — and deciding the
    // record's fate means blocking on a Glamourer read first. Capturing this across that read catches a record that
    // moved underneath the decision, including away and back, so a stale reading cannot clear a record for a pair
    // that is on the character right now.
    private int _glassesRecordGeneration;

    // Our carrier item worn with no record of equipping it; reported once per session.
    private int _unclaimedGlassesLogged;

    // ── Taking over a stray carrier (a design or automation put it back) ─────────────────────────────
    // Take-overs in a row with no foreign Glamourer change between them (see GlassesAdoptBudget).
    private readonly GlassesAdoptBudget _glassesAdoptBudget = new();

    // The last "not ours" verdict, so a sibling row on the carrier's set costs one Glamourer read, not one per redraw.
    private readonly GlassesAdoptMemo _glassesAdoptMemo = new();

    // Glamourer state changes for the local player that Proteus did not make (CarrierWrites.InOwnWrite). Interlocked only.
    private long _glamourerForeignChanges;

    // The latch line, logged once per latch.
    private string? _glassesAdoptLatchLog;

    // The removal stamp a grace-end re-check was scheduled for (once per removal). Interlocked only.
    private long _glassesAdoptRecheckFor;

    // Serialises the last step of a take-over (re-check, budget, record).
    private readonly object _glassesAdoptLock = new();

    private string GlassesAdoptKeyNow()
        => CarrierDecisions.GlassesAdoptKey(Volatile.Read(ref _glassesRecordGeneration), _equippedMetModels,
                                            Interlocked.Read(ref _glamourerForeignChanges));

    private long? MsSinceOurGlassesRemoval()
    {
        long removedAt = Interlocked.Read(ref _glassesRemovedAt);
        return removedAt == 0 ? null : unchecked(Environment.TickCount64 - removedAt);
    }

    /// <summary>
    /// Whether a take-over of a stray carrier could be due right now — every gate before the Glamourer read: the option
    /// on, no record, our set in the walk, outside our own removal's grace, the budget not latched, and the memo not
    /// holding a "not ours" verdict for this state. No IPC: the idle early-out asks it.
    /// </summary>
    private bool AdoptionMayBeDue(InvisibleGlasses.Identity g)
        => InvisibleGlasses.IsPreferred(g)
           && GlassesRecord.MayAdopt(config.AutoInvisibleGlasses, _injectedGlasses, IsOurGlassesWorn(g.ModelSet),
                                  MsSinceOurGlassesRemoval())
           && !_glassesAdoptBudget.Exhausted(Interlocked.Read(ref _glamourerForeignChanges))
           && _glassesAdoptMemo.ReadDue(GlassesAdoptKeyNow());

    /// <summary>
    /// Take over a carrier Proteus has no record of equipping, when Glamourer reports EXACTLY our carrier's row and the
    /// invisible-glasses option is on: a Glamourer design or automation saved while our pair was on puts it back with
    /// no record, and left alone it shows its real gold frames. Only sets the record; the existing host and removal
    /// paths act on it. Never another row on the same model set. Off the framework thread (a Glamourer read).
    /// </summary>
    /// <returns>True when the record was set by this call.</returns>
    private bool AdoptCarrierGlassesIfOurs(InvisibleGlasses.Identity g, string where)
    {
        long? since = MsSinceOurGlassesRemoval();
        bool drawn = IsOurGlassesWorn(g.ModelSet);
        // Refused only by our own removal's grace: the walk may be that removal's, so look again once it has ended,
        // whether or not a shell is active (nothing else may come along to ask).
        if (!InvisibleGlasses.IsPreferred(g)) return false;   // never the fallback row: a widely worn real item
        if (GlassesRecord.GraceRecheckDelayMs(config.AutoInvisibleGlasses, _injectedGlasses, drawn, since) is { } delay)
        {
            long removedAt = Interlocked.Read(ref _glassesRemovedAt);
            if (Interlocked.Exchange(ref _glassesAdoptRecheckFor, removedAt) != removedAt)
                _ = Task.Delay(delay).ContinueWith(_ => RecheckGlassesAdoption(rearmed: false));
            return false;
        }

        if (!AdoptionMayBeDue(g))
        {
            long foreign = Interlocked.Read(ref _glamourerForeignChanges);
            if (GlassesRecord.MayAdopt(config.AutoInvisibleGlasses, _injectedGlasses, drawn, since)
                && _glassesAdoptBudget.Exhausted(foreign)
                && SecondSkinService.LogLineChanged(ref _glassesAdoptLatchLog, foreign.ToString()))
                log.Information("[Proteus] invisible glasses: not taking the carrier over again — taken over {0} times in "
                              + "a row with nothing else changing; leaving it alone until Glamourer's state changes",
                    GlassesAdoptBudget.Cap);
            return false;
        }

        string key = GlassesAdoptKeyNow();
        // Captured before the read, checked after (see _glassesRecordGeneration).
        var generation = Volatile.Read(ref _glassesRecordGeneration);
        var worn = WornGlassesRow();
        switch (GlassesRecord.EvaluateAdoption(config.AutoInvisibleGlasses, _injectedGlasses, IsOurGlassesWorn(g.ModelSet),
                                               since, worn, g.ItemId))
        {
            case GlassesRecord.Adoption.Unreadable:
                return false;   // not memoised: the next call reads again
            case GlassesRecord.Adoption.NotOurs:
                _glassesAdoptMemo.NoteNotOurs(key);
                log.Debug("[Proteus] invisible glasses: e{0:D4} is worn as {1}, not our carrier item #{2} — not ours to take over",
                    g.ModelSet, worn == 0 ? "no glasses row" : $"item #{worn}", g.ItemId);
                return false;
            case GlassesRecord.Adoption.Adopt:
                break;
            default:
                return false;
        }

        // One take-over at a time: the composite and the redraw-hook reconcile can both get here, and two passing the
        // generation check would each spend a budget slot and log. The record setter only saves the config.
        lock (_glassesAdoptLock)
        {
            if (Volatile.Read(ref _glassesRecordGeneration) != generation || _injectedGlasses)
            {
                log.Debug("[Proteus] invisible glasses: the record changed while we read Glamourer's state — dropping this take-over");
                return false;
            }
            if (!_glassesAdoptBudget.TryTake(Interlocked.Read(ref _glamourerForeignChanges))) return false;
            _injectedGlasses = true;
        }
        log.Information("[Proteus] invisible glasses: item #{0} (e{1:D4}) is worn with no record of Proteus equipping it — "
                      + "taking it over as our carrier (a Glamourer design or automation put it back) [{2}]",
            g.ItemId, g.ModelSet, where);
        return true;
    }

    /// <summary>
    /// The grace-end look at a stray carrier (see <see cref="AdoptCarrierGlassesIfOurs"/>). Not gated on a second skin
    /// being active, unlike <see cref="OnCarrierRetry"/>: with no shell nothing else may come along to take it off.
    /// </summary>
    private void RecheckGlassesAdoption(bool rearmed)
    {
        try
        {
            if (_disposed || !config.PluginEnabled)
            {
                log.Debug("[Proteus] glasses adoption re-check skipped — {0}", _disposed ? "disposed" : "plugin disabled");
                return;
            }
            // A composite in flight runs its own reconcile first, with fresher arguments; come back once after it.
            if (Volatile.Read(ref _compositesInFlight) > 0)
            {
                if (!rearmed) _ = Task.Delay(CarrierRetryRearmMs).ContinueWith(_ => RecheckGlassesAdoption(rearmed: true));
                return;
            }
            ReconcileInvisibleGlasses(_lastGearWanted, _lastShellBuilt, _lastShellOnFacewear,
                                      alreadyHosted: true, facewearWriteFailed: LastFacewearWriteFailed);
        }
        catch (Exception ex) { log.Debug("[Proteus] glasses adoption re-check failed: {0}", ex.Message); }
    }

    /// <summary>A Glamourer state change for the local player: counted unless Proteus made it (the take-over latch and memo).</summary>
    private void NoteGlamourerStateChange()
    {
        if (!CarrierWrites.InOwnWrite) Interlocked.Increment(ref _glamourerForeignChanges);
    }

    // The first "held our record" reading is worth an Information line; the rest are per-redraw noise.
    private int _glassesHoldLogged;

    // Ring slots holding an Emperor's ring we have no record of equipping; reported once per slot per session.
    private readonly ConcurrentDictionary<string, byte> _unclaimedRingSlots = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The walk tick an unclaimed slot was last checked against Glamourer at: one read per walk per slot (#163).</summary>
    private readonly ConcurrentDictionary<string, long> _unclaimedReadForWalk = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>One recomposite per (slot, held piece) after the equip guard refuses a held slot.</summary>
    private readonly CarrierDecisions.HeldRecomposeLatch _heldRecompose = new();
    private string? _lastHoldersLog;

    // The last composite's hosting decision, so the redraw hook can re-run the reconciles without one: carriers are
    // equipped with ApplyFlag.Once and any game redraw reverts them.
    private volatile bool _lastGearWanted;
    private volatile bool _lastShellBuilt;
    private volatile bool _lastShellOnFacewear;
    // The facewear host's model could not be written (#91); 0/1, Volatile only.
    private int _lastFacewearWriteFailed;
    private bool LastFacewearWriteFailed => Volatile.Read(ref _lastFacewearWriteFailed) != 0;
    // An array, never mutated after assignment; volatile publishes the reference.
    private volatile string[] _lastShellCarrierSlots = [];

    /// <summary>Remember this composite's hosting decision for the cheap reconciles above.</summary>
    private void RememberHostDecision(bool gearWanted, bool shellBuilt, bool onFacewear,
        IReadOnlyList<string> carrierSlots, bool facewearWriteFailed = false)
    {
        _lastGearWanted         = gearWanted;
        _lastShellBuilt         = shellBuilt;
        _lastShellOnFacewear    = onFacewear;
        Volatile.Write(ref _lastFacewearWriteFailed, facewearWriteFailed ? 1 : 0);
        Interlocked.Exchange(ref _glassesLivePolls, 0);
        _lastShellCarrierSlots  = [.. carrierSlots];
        // A new decision is a new epoch: every slot's consecutive-ask count starts again.
        Interlocked.Increment(ref _hostDecisionEpoch);
        _carrierGaveUpLogged.Clear();
    }

    /// <summary>One pending carrier retry, coalesced to the earliest deadline any slot asked for.</summary>
    private readonly CoalescingRetry _carrierRetry = new();

    /// <summary>A retry that fires while a composite runs is re-armed this much later, not dropped.</summary>
    private const int CarrierRetryRearmMs = 1000;

    /// <summary>
    /// Re-run the carrier reconciles once <paramref name="cooldownRemainingMs"/> has elapsed (for
    /// <paramref name="slot"/>: a ring slot, or "glasses"). Coalesced to the earliest deadline asked for; goes through
    /// the same guards; does not touch any cooldown.
    /// </summary>
    private void ScheduleCarrierRetry(int cooldownRemainingMs, string slot = "glasses")
    {
        // A margin past the window: TickCount64 and the timer are different clocks.
        int delay = Math.Clamp(cooldownRemainingMs, 0, RingInjectCooldownMs + CarrierDecisions.SettleMs) + 250;
        if (!_carrierRetry.Request(slot, Environment.TickCount64 + delay, out var generation)) return;
        _ = Task.Delay(delay).ContinueWith(_ => OnCarrierRetry(generation));
    }

    private void OnCarrierRetry(int generation)
    {
        if (!_carrierRetry.Fire(generation, out var slots)) return;   // superseded by an earlier deadline
        try
        {
            if (_disposed || !config.PluginEnabled || !_secondSkinActive)
            {
                log.Debug("[Proteus] carrier retry for {0} skipped — {1}", string.Join(",", slots),
                    _disposed ? "disposed" : !config.PluginEnabled ? "plugin disabled" : "no second skin active");
                return;
            }
            // A composite in flight runs its own reconcile first, with fresher arguments; come back after it, re-armed.
            if (Volatile.Read(ref _compositesInFlight) > 0)
            {
                foreach (var slot in slots) ScheduleCarrierRetry(CarrierRetryRearmMs - 250, slot);
                return;
            }
            // Only the carriers that asked: a ring's retry must not re-ask a drawn pair of glasses (QA: an extra
            // Glamourer write 6.8 s after every boot composite).
            if (slots.Contains("glasses"))
                ReconcileInvisibleGlasses(_lastGearWanted, _lastShellBuilt, _lastShellOnFacewear,
                                          alreadyHosted: true, facewearWriteFailed: LastFacewearWriteFailed);
            if (slots.Any(s => !string.Equals(s, "glasses", StringComparison.OrdinalIgnoreCase)))
                ReconcileEmperorRing(_lastGearWanted, _lastShellBuilt, _lastShellCarrierSlots);
        }
        catch (Exception ex) { log.Debug("[Proteus] carrier retry failed: {0}", ex.Message); }
    }

    /// <summary>The equipment set number from a head "_met" model path, e.g. "…/e5524/model/…_met.mdl" → 5524.</summary>
    private static int? ParseMetSet(string metGamePath)
    {
        var m = System.Text.RegularExpressions.Regex.Match(metGamePath, @"/e(\d+)/");
        return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : (int?)null;
    }

    /// <summary>Every head "_met" set currently loaded (a helmet and glasses can both be worn).</summary>
    private IEnumerable<int> CurrentMetSets()
        => (_equippedMetModels ?? []).Select(ParseMetSet).Where(s => s != null).Select(s => s!.Value);

    private bool AnyMetWorn() => (_equippedMetModels?.Count ?? 0) > 0;

    /// <summary>Has a draw-object walk ever populated the "_met" list? Until it has, <see cref="AnyMetWorn"/>
    /// reads "unknown" as "nothing worn" (see <see cref="AccessorySnapshotKnown"/>).</summary>
    private bool MetSnapshotKnown => _equippedMetModels != null;

    private bool IsOurGlassesWorn(int ourSet) => CurrentMetSets().Contains(ourSet);

    /// <summary>
    /// Whether the pair on the player's face is ours to act on: we recorded equipping it (or took it over — see
    /// <see cref="AdoptCarrierGlassesIfOurs"/>), and our carrier's model is among the ones being drawn. Any thread, and
    /// no IPC.
    /// <para/>
    /// Deliberately NOT gated on the row Glamourer reports. That reading's job is to REVOKE the record — see
    /// <see cref="GlassesRecord"/>, which runs first in every reconcile and clears it the moment another item answers
    /// — and it is not sound as a precondition in its own right: mid-redraw it reports no pair while ours is still
    /// drawn, and requiring it to match there left Proteus holding a record it could not act on, with the carrier
    /// showing its real frames and no way to take it off.
    /// </summary>
    private bool OurGlassesAreOn(InvisibleGlasses.Identity g) => _injectedGlasses && IsOurGlassesWorn(g.ModelSet);

    /// <summary>The Glasses row Glamourer says is worn (0 = none), or null when its state could not be read.</summary>
    private ulong? WornGlassesRow()
    {
        try
        {
            return Plugin.Framework.RunOnFrameworkThread(GlassesRowNow).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Debug("[Proteus] invisible glasses: Glamourer state read failed ({0})", ex.GetType().Name);
            return null;
        }
    }

    /// <summary><see cref="WornGlassesRow"/>, already on the framework thread; may throw.</summary>
    private ulong? GlassesRowNow() => GlassesRowOf(glamourer.GetObjectState(0));

    private static ulong? GlassesRowOf(Newtonsoft.Json.Linq.JObject? state)
        => state?["Bonus"]?["Glasses"]?["BonusId"]?.ToObject<ulong?>() is { } id ? GlassesRecord.RowOfBonusId(id) : null;

    /// <summary>
    /// Act on what Glamourer's state says about the pair we recorded equipping. Every outcome is logged: losing this
    /// record silently is what strands the carrier on a player's face, and the only way that came to light was a user
    /// sending in a log with no trace of it in them.
    /// </summary>
    /// <returns>The Glasses row Glamourer reported (null when unread or unreadable).</returns>
    private ulong? JudgeGlassesRecord(InvisibleGlasses.Identity g)
    {
        // Captured before the read, checked after: see _glassesRecordGeneration. This narrows the window from the
        // whole Glamourer round-trip — tens of milliseconds, going by the "carriers" figure in the refresh timeline —
        // to the few instructions below. It does not close it; doing that would mean holding a lock across a
        // dispatch to the framework thread, which is how this deadlocks.
        var generation = Volatile.Read(ref _glassesRecordGeneration);
        var worn = WornGlassesRow();
        var drawn = IsOurGlassesWorn(g.ModelSet);
        var decision = GlassesRecord.Evaluate(recorded: true, worn, g.ItemId, drawn);

        if (decision is not GlassesRecord.Decision.Keep
            && Volatile.Read(ref _glassesRecordGeneration) != generation)
        {
            log.Debug("[Proteus] invisible glasses: the record changed while we read Glamourer's state — "
                    + "dropping this reading rather than acting on it");
            return null;
        }

        switch (decision)
        {
            case GlassesRecord.Decision.Keep:
                break;

            case GlassesRecord.Decision.Hold:
                var why = worn is null
                    ? "Glamourer's state could not be read"
                    : "Glamourer reports no pair while its model is still drawn (a redraw in flight)";
                // The first one at Information. This branch suppresses an action, and a suppression nobody can see is
                // exactly what cost a user's log to diagnose; after that it is per-redraw noise.
                if (Interlocked.Exchange(ref _glassesHoldLogged, 1) == 0)
                    log.Information("[Proteus] invisible glasses: keeping our record of e{0:D4} — {1}", g.ModelSet, why);
                else
                    log.Debug("[Proteus] invisible glasses: keeping our record of e{0:D4} — {1}", g.ModelSet, why);
                break;

            case GlassesRecord.Decision.Forget:
                _injectedGlasses = false;
                log.Information("[Proteus] invisible glasses: forgetting our pair (e{0:D4}) — Glamourer reports {1}",
                    g.ModelSet, worn is { } now && now != 0 ? GlassesRecord.Describe(now) : "no glasses worn");
                break;

            // Matched with the reading it needs: the decision implies one, and binding it here keeps that a fact of
            // the code rather than of GlassesRecord's current shape.
            case GlassesRecord.Decision.ForgetAndRelease when worn is { } theirs:
                _injectedGlasses = false;
                // A pair of the player's now draws our carrier's model, which the shell may still be redirected onto. The
                // redraw that got us here already took its equip signature (which skipped this set while it was ours), so
                // nothing else will recomposite: do it now, so the shell moves off their pair.
                log.Information("[Proteus] invisible glasses: {0} replaced our pair on the same model (e{1:D4}) — "
                              + "forgetting it and recompositing to move the shell off it",
                    GlassesRecord.Describe(theirs), g.ModelSet);
                TriggerRecomposite("invisible-glasses-released");
                break;
        }
        return worn;
    }

    /// <summary>
    /// Keep the invisible-glasses carrier in line with the current composite: equip our pair when the shell is published on
    /// the facewear slot, no facewear is worn and Penumbra already serves our model there; take ours off whenever the shell
    /// is not on it (the feature off, nothing hosted, the shell moved, or the build or its facewear write failed), since
    /// the carrier's own model is a visible gold eyepatch. Never touches a pair we have no record of equipping, unless it
    /// is exactly our carrier's row with the option on — then it is taken over first (<see cref="AdoptCarrierGlassesIfOurs"/>,
    /// not in remove-only mode) and treated as ours. Writes only
    /// when the slot's occupant must change. Framework-thread game write. The rules are <see cref="CarrierDecisions.Glasses"/>.
    /// </summary>
    /// <param name="gearWanted">Gear overlays are active, so a shell is supposed to exist.</param>
    /// <param name="shellBuilt">A shell actually built this composite.</param>
    /// <param name="hostedOnFacewear">That shell was PUBLISHED onto a "_met" path, so the pair is its host.</param>
    /// <param name="alreadyHosted">
    /// The shell is already hosted on the pair about to be equipped, so no follow-up recomposite is needed.
    /// </param>
    /// <param name="facewearWriteFailed">The facewear host's model could not be written (#91).</param>
    /// <param name="removeOnly">
    /// Before the manifest is written (<see cref="ReleaseVacatedGlasses"/>): act only on a removal, and read Glamourer
    /// only when one is due, so the steady state costs no IPC.
    /// </param>
    private void ReconcileInvisibleGlasses(bool gearWanted, bool shellBuilt, bool hostedOnFacewear,
        bool alreadyHosted = false, bool facewearWriteFailed = false, bool removeOnly = false)
    {
        if (_actorHostLocalOwned) return;   // M6/P2: actor-host owns the local player; old carrier reconcilers must not write.
        if (InvisibleGlasses.Resolve(Plugin.DataManager, log) is not { } g) return;

        // A stray carrier (a design or automation put it back) becomes ours here when it is exactly our row. Never in
        // remove-only mode, which stays free of IPC; the full reconcile follows it in the same composite.
        bool adopted = !removeOnly && AdoptCarrierGlassesIfOurs(g, "reconcile");

        // A walk taken while the character reloads (a redraw just before this composite) can miss our pair that is still
        // on: with our record standing and the shell NOT on the facewear slot, Glamourer decides whether it is on (QA:
        // the walk said "pending injection" while the gold eyepatch was being drawn, so nothing took it off).
        bool hostedNow = config.AutoInvisibleGlasses && shellBuilt && hostedOnFacewear;
        bool walkMayMissOurs = CarrierDecisions.GlassesWalkMayMissOurs(_injectedGlasses, hostedNow, IsOurGlassesWorn(g.ModelSet));

        if (removeOnly && !walkMayMissOurs
            && DecideGlasses(g, gearWanted, shellBuilt, hostedOnFacewear, facewearWriteFailed, liveCheck: false,
                             glamourerSaysOurs: false, out _, out _).Action
               != CarrierDecisions.GlassesAction.Remove)
            return;

        // Glamourer says another pair (or none) is worn: ours is gone, so forget it, or a pair the player puts on later
        // would be taken for it. Guarded on holding a record at all, since the state read is IPC and this runs on every
        // redraw. What the reading means is decided in GlassesRecord — see there for why a wrong clear is permanent.
        // Just read when it was taken over: no second Glamourer read.
        ulong? worn = adopted ? g.ItemId : _injectedGlasses ? JudgeGlassesRecord(g) : null;
        bool glamourerSaysOurs = walkMayMissOurs && CarrierDecisions.GlassesConfirmedOurs(_injectedGlasses, worn, g.ItemId);

        // The live check is Penumbra IPC: never in remove-only mode, whose only outcome is a removal.
        var d = DecideGlasses(g, gearWanted, shellBuilt, hostedOnFacewear, facewearWriteFailed, liveCheck: !removeOnly,
                              glamourerSaysOurs, out var liveExpected, out var liveResolved);
        // Taken over just now: the decision this call acts on may predate it (the shell went elsewhere because the
        // slot was not offered), so recomposite onto the pair rather than take it off.
        d = CarrierDecisions.GlassesAfterAdoption(d, adopted, config.AutoInvisibleGlasses, gearWanted, shellBuilt,
                                                  _glassesChurn.Resting(Environment.TickCount64), facewearWriteFailed);
        if (removeOnly && d.Action != CarrierDecisions.GlassesAction.Remove) return;

        switch (d.Action)
        {
            case CarrierDecisions.GlassesAction.RetryAfter:
                // Refused by the cooldown, or the redirect not live yet: schedule a retry, since fast callers would
                // otherwise leave the shell hostless.
                if (d.LivePoll) Interlocked.Increment(ref _glassesLivePolls);
                ScheduleCarrierRetry(d.RetryMs, "glasses");
                break;

            case CarrierDecisions.GlassesAction.StopPolling:
                if (SecondSkinService.LogLineChanged(ref _lastGlassesStopLog, $"{liveExpected}|{liveResolved}"))
                    log.Information("[Proteus] invisible glasses: not equipping e{0:D4} — Penumbra still resolves its model "
                                  + "to {1} instead of our {2}, so the carrier would show its own frames. Stopped "
                                  + "polling; the next redraw or composite that finds the redirect live equips it",
                        g.ModelSet, liveResolved ?? "(nothing)", liveExpected ?? "(no published redirect)");
                break;

            case CarrierDecisions.GlassesAction.Rest:
                if (SecondSkinService.LogLineChanged(ref _lastGlassesRestLog, $"rest|{_glassesChurn.RestEndsAt}"))
                    log.Information("[Proteus] invisible glasses: resting — the carrier came off for {0} failed builds "
                                  + "within {1} s, so it stays off for now", GlassesChurn.Cap, GlassesChurn.WindowMs / 1000);
                break;

            case CarrierDecisions.GlassesAction.Equip:
            {
                var outcome = EquipGlassesOnFramework(g.ItemId);
                // The cooldown runs from the attempt, not from a success: a slot another plugin has locked refuses
                // every equip, and must not be asked again on every redraw.
                Interlocked.Exchange(ref _lastGlassesInjectTick, Environment.TickCount64);
                if (outcome.Result == CarrierWrites.EquipResult.SlotHeld)
                {
                    // A pair is there that the walk read as none (#208): never written over. Once per pair.
                    if (_heldRecompose.TryClaim(GlassesHeldSlot, outcome.HeldKey ?? "?"))
                    {
                        log.Information("[Proteus] invisible glasses: not equipping — {0} is worn (the walk shows no model for "
                                      + "it: still loading, or it draws none); recompositing so the shell moves",
                            DescribeHeld(outcome.HeldKey));
                        TriggerRecomposite("carrier-slot-held", force: false, autoRedrawExempt: true);
                    }
                    return;
                }
                if (outcome.Result != CarrierWrites.EquipResult.Written) return;
                Interlocked.Exchange(ref _lastGlassesEquipTick, Environment.TickCount64);
                _injectedGlasses = true;
                _glassesAdoptBudget.Reset();
                SecondSkinService.LogLineChanged(ref _lastGlassesStopLog, null);
                if (alreadyHosted)
                {
                    // The shell is already redirected onto this pair, so its redraw lands on it; no recomposite.
                    log.Information("[Proteus] invisible glasses: equipped item #{0} (model e{1:D4}) — shell already hosted on it",
                        g.ItemId, g.ModelSet);
                }
                else
                {
                    log.Information("[Proteus] invisible glasses: equipped item #{0} (model e{1:D4}) — recompositing to host on it",
                        g.ItemId, g.ModelSet);
                    TriggerRecomposite("invisible-glasses-equipped", delayMs: 600);
                }
                break;
            }

            case CarrierDecisions.GlassesAction.Unclaimed:
                // Our carrier's model is drawn with no record of us equipping it: the player's own pair, so leave it and say
                // so once. Confirmed against Glamourer's row, since other rows share the model set and naming the wrong item
                // sends them looking for something they are not wearing. The flag is taken BEFORE the read, not after a
                // match: this branch is reached on every redraw for as long as they wear it, and a read gated on matching
                // would repeat the IPC forever against a pair that never matches.
                if (Interlocked.Exchange(ref _unclaimedGlassesLogged, 1) == 0
                    && WornGlassesRow() == g.ItemId)
                    log.Information("[Proteus] invisible glasses: item #{0} (e{1:D4}) is worn but Proteus has no record "
                                  + "of equipping it and is not taking it over (the invisible-glasses option is off, or "
                                  + "it was taken over repeatedly just now) — leaving it alone.", g.ItemId, g.ModelSet);
                break;

            case CarrierDecisions.GlassesAction.Rehost:
                log.Information("[Proteus] invisible glasses: took item #{0} (e{1:D4}) over while the shell was hosted "
                              + "elsewhere — recompositing to host on it", g.ItemId, g.ModelSet);
                TriggerRecomposite("invisible-glasses-adopted", force: true, skinFingerprintAuthoritative: true,
                                   autoRedrawExempt: true);
                break;

            case CarrierDecisions.GlassesAction.Remove:
            {
                if (!SetGlassesOnFramework(0)) return;
                long now = Environment.TickCount64;
                // Charged for the removals that can oscillate with an equip (the shell moved, or the build failed).
                if (d.ChargeCooldown) Interlocked.Exchange(ref _lastGlassesInjectTick, now);
                Interlocked.Exchange(ref _glassesRemovedAt, now);
                _injectedGlasses = false;
                string why = !config.AutoInvisibleGlasses || !gearWanted ? ""
                    : !shellBuilt ? " — this composite built no shell, so nothing hides its model"
                    : facewearWriteFailed ? " — its shell model could not be written, so nothing hides its model"
                    : " — the shell hosts elsewhere now";
                log.Information("[Proteus] invisible glasses: removed our injected glasses (e{0:D4}){1}", g.ModelSet, why);
                if (d.FailureRemoval && _glassesChurn.NoteFailureRemoval(now))
                {
                    log.Information("[Proteus] invisible glasses: taken off for {0} failed builds within {1} s — resting the "
                                  + "carrier (the shell uses other hosts) for {1} s", GlassesChurn.Cap, GlassesChurn.WindowMs / 1000);
                    // The rest is part of the composite fingerprint, so this trigger is not skipped as "inputs unchanged".
                    _ = Task.Delay(GlassesChurn.WindowMs + 250).ContinueWith(_ =>
                    {
                        // Exempt from the manual-mode gate (as an equipment change is while a shell stands): it re-offers
                        // the facewear slot, which the rest took away.
                        if (!_disposed && config.PluginEnabled)
                            TriggerRecomposite("glasses-rest-over", force: false, autoRedrawExempt: true);
                    });
                }
                break;
            }
        }
    }

    /// <summary>The glasses decision for the current state; <paramref name="liveExpected"/>/<paramref name="liveResolved"/> are
    /// set only when the live check ran.</summary>
    private CarrierDecisions.GlassesDecision DecideGlasses(InvisibleGlasses.Identity g, bool gearWanted, bool shellBuilt,
        bool hostedOnFacewear, bool facewearWriteFailed, bool liveCheck, bool glamourerSaysOurs,
        out string? liveExpected, out string? liveResolved)
    {
        long now = Environment.TickCount64;
        long since = unchecked(now - Interlocked.Read(ref _lastGlassesInjectTick));
        long cooldownLeft = since >= 0 && since <= GlassesInjectCooldownMs ? GlassesInjectCooldownMs - since : 0;
        long removedAt = Interlocked.Read(ref _glassesRemovedAt);
        string? exp = null, res = null;
        var d = CarrierDecisions.Glasses(
            featureOn: config.AutoInvisibleGlasses, gearWanted, shellBuilt, publishedOnFacewear: hostedOnFacewear,
            facewearWriteFailed, recorded: _injectedGlasses,
            ourModelDrawn: IsOurGlassesWorn(g.ModelSet) || glamourerSaysOurs,
            metKnown: MetSnapshotKnown, anyMetWorn: AnyMetWorn(), cooldownLeftMs: cooldownLeft,
            msSinceOurRemoval: removedAt == 0 ? null : unchecked(now - removedAt),
            resting: _glassesChurn.Resting(now),
            redirectLive: () => liveCheck && GlassesRedirectIsLive(g.ModelSet, out exp, out res),
            livePolls: Interlocked.CompareExchange(ref _glassesLivePolls, 0, 0));
        liveExpected = exp;
        liveResolved = res;
        return d;
    }

    /// <summary>
    /// Whether Penumbra resolves every facewear model key of our set in the newest published manifest to the file we wrote
    /// for it, compared as <see cref="WaitForManifestLive"/> does. False with no such key. Penumbra IPC; only on the
    /// would-equip path.
    /// </summary>
    private bool GlassesRedirectIsLive(int modelSet, out string? expected, out string? resolved)
    {
        expected = resolved = null;
        var keys = PublishedMetKeys(modelSet);
        if (keys.Count == 0) return false;
        foreach (var (key, rel) in keys)
        {
            expected = TryCanonicalise(System.IO.Path.Combine(managedModDir, rel));
            resolved = TryCanonicalise(penumbra.ResolvePlayer(key));
            if (!CarrierDecisions.GlassesRedirectLive(expected, resolved)) return false;
        }
        return true;
    }

    /// <summary>
    /// The walk shows our carrier's model set with no record, and Proteus took its own pair off within the last five
    /// minutes: possibly that pair's stale walk, not a pair the player put on (QA: three composites in a row left the
    /// face off the glasses while nothing was drawn there). The shell phase re-walks before believing it.
    /// </summary>
    private bool WalkMayHoldOurRemovedGlasses(InvisibleGlasses.Identity g, out long removedAt)
    {
        removedAt = Interlocked.Read(ref _glassesRemovedAt);
        return CarrierDecisions.GlassesRewalkDue(_injectedGlasses, IsOurGlassesWorn(g.ModelSet), removedAt,
                                                Interlocked.Read(ref _glassesRewalkedFor), Environment.TickCount64);
    }

    /// <summary>The removal stamp a stale-walk re-walk was made for (once per removal). Interlocked only.</summary>
    private long _glassesRewalkedFor;

    private void NoteGlassesRewalked(long removedAt) => Interlocked.Exchange(ref _glassesRewalkedFor, removedAt);

    /// <summary>
    /// The composite's own redraw skips the redraw hook's reconciles (a composite is in flight then), so the gap check
    /// also runs once shortly after a publish, on whatever walk that redraw left.
    /// </summary>
    private void ScheduleGlassesGapCheck()
        => _ = Task.Delay(2500).ContinueWith(_ =>
        {
            try
            {
                if (!_disposed && config.PluginEnabled && Volatile.Read(ref _compositesInFlight) == 0)
                    CheckGlassesRedirectGap();
            }
            catch (Exception ex) { log.Debug("[Proteus] glasses gap check failed: {0}", ex.Message); }
        });

    /// <summary>
    /// The glasses carrier comes off BEFORE the manifest that withdraws its redirect is written and reloaded, as the ring
    /// carriers do (<see cref="ReleaseVacatedCarriers"/>): otherwise the reload shows its real frames until the removal.
    /// Outside the config gate (it blocks on the framework thread).
    /// </summary>
    private void ReleaseVacatedGlasses(bool gearWanted, bool shellBuilt, bool onFacewear, bool facewearWriteFailed)
        => ReconcileInvisibleGlasses(gearWanted, shellBuilt, onFacewear, facewearWriteFailed: facewearWriteFailed,
                                     removeOnly: true);

    /// <summary>
    /// After a redraw: our recorded pair drawn at a "_met" path the newest manifest does not redirect means the game is
    /// drawing the carrier's own model. Log-only (the drawn check owns the chat line), once per path and manifest.
    /// </summary>
    private void CheckGlassesRedirectGap()
    {
        if (InvisibleGlasses.Resolve(Plugin.DataManager, log) is not { } g) return;
        if (!OurGlassesAreOn(g)) { SecondSkinService.LogLineChanged(ref _lastGlassesGapLog, null); return; }
        var walked = (_equippedMetModels ?? []).FirstOrDefault(p => ParseMetSet(p) == g.ModelSet);
        long seq = 0;
        if (!CarrierDecisions.GlassesRedirectGap(walked, k => PublishedTarget(k, out seq)))
        {
            SecondSkinService.LogLineChanged(ref _lastGlassesGapLog, null);
            return;
        }
        if (SecondSkinService.LogLineChanged(ref _lastGlassesGapLog, CarrierDecisions.GlassesGapLogKey(walked!, seq)))
            log.Warning("[Proteus] invisible glasses: our pair (e{0:D4}) is drawn at {1}, which the published shell does "
                      + "not redirect — the game is drawing the carrier's own model", g.ModelSet, walked!);
    }

    /// <summary>The glasses slot's name in <see cref="_heldRecompose"/>.</summary>
    private const string GlassesHeldSlot = "glasses";

    /// <summary>
    /// Equip our pair, with the worn row checked in the SAME framework tick as the write
    /// (<see cref="CarrierWrites.GuardedEquip"/>): a design's own pair whose model the walk has not seen is never written
    /// over (#208). A row that can't be read refuses nothing.
    /// </summary>
    private CarrierWrites.EquipOutcome EquipGlassesOnFramework(ulong itemId)
    {
        int claim = ExpectIndirectRedraw("glasses carrier on");
        try
        {
            var outcome = CarrierWrites.GuardedEquip(
                write => Plugin.Framework.RunOnFrameworkThread(write).GetAwaiter().GetResult(),
                () => GoneAway("invisible glasses"),
                () => GlassesHeldKey(itemId),
                () => glamourer.SetGlasses(itemId));
            if (outcome.Result != CarrierWrites.EquipResult.Written) WithdrawIndirectRedraw(claim);
            return outcome;
        }
        catch (Exception ex)
        {
            WithdrawIndirectRedraw(claim);
            log.Warning(ex, "[Proteus] invisible glasses: SetGlasses({0}) failed", itemId);
            return new CarrierWrites.EquipOutcome(CarrierWrites.EquipResult.Failed);
        }
    }

    /// <summary>The pair worn right now that is not ours ("b:row"), or null when none is, or unknown. Already on the
    /// framework thread (called inside the write lambda).</summary>
    private string? GlassesHeldKey(ulong ourRow)
    {
        ulong? row = null;
        try { row = GlassesRowNow(); }
        catch (Exception ex) { log.Debug("[Proteus] invisible glasses: Glamourer state read failed ({0})", ex.GetType().Name); }
        return CarrierDecisions.GlassesHeld(row, ourRow) ? "b:" + row : null;
    }

    /// <summary>
    /// The gate's one reading of the glasses slot: a pair not ours that the walk shows no model for, so the chooser is not
    /// offered the slot. Seen free or ours, the slot may cause a recomposite again.
    /// </summary>
    internal bool GlassesHeldUnseen(CarrierDecisions.AccessoryHolders? holders)
    {
        if (!config.AutoInvisibleGlasses || holders?.GlassesRow is not { } row
            || InvisibleGlasses.Resolve(Plugin.DataManager, log) is not { } g) return false;
        if (!CarrierDecisions.GlassesHeld(row, g.ItemId)) _heldRecompose.ResetSlot(GlassesHeldSlot);
        return CarrierDecisions.GlassesUnseenHeld(row, g.ItemId, MetSnapshotKnown, AnyMetWorn());
    }

    private bool SetGlassesOnFramework(ulong itemId)
    {
        int claim = ExpectIndirectRedraw(itemId == 0 ? "glasses carrier off" : "glasses carrier on");
        try
        {
            bool ok = CarrierWrites.Guarded(OnFramework, () => GoneAway("invisible glasses"),
                                            () => glamourer.SetGlasses(itemId));
            if (!ok) WithdrawIndirectRedraw(claim);
            return ok;
        }
        catch (Exception ex)
        {
            WithdrawIndirectRedraw(claim);
            log.Warning(ex, "[Proteus] invisible glasses: SetGlasses({0}) failed", itemId);
            return false;
        }
    }

    /// <summary>The model the game draws in a ring slot ("rir"/"ril"), or null when empty. Only meaningful once
    /// <see cref="AccessorySnapshotKnown"/>.</summary>
    private string? RingModel(string slot)
        => _equippedAccessoryModels != null && _equippedAccessoryModels.TryGetValue(slot, out var p) ? p : null;

    /// <summary>Has a draw-object walk ever populated the accessory map? Until it has, an absent slot means
    /// "unknown", not "empty"; never confuse the two before writing to the player's equipment.</summary>
    private bool AccessorySnapshotKnown => _equippedAccessoryModels != null;

    /// <summary>
    /// The item ids of the hosts Proteus put on the player, or null for each we did not; design matching retires
    /// them (<see cref="DesignBindingService.StripCarriers"/>). Keyed on what we actually injected, not the feature
    /// toggle, since players wear these items by choice.
    /// </summary>
    public ulong? InjectedGlassesItemId
        => _injectedGlasses ? InvisibleGlasses.Resolve(Plugin.DataManager, log)?.ItemId : null;

    /// <summary>
    /// The carrier item Proteus RECORDED equipping in one Glamourer slot ("Ears", "RFinger", …), whatever the (possibly
    /// stale) walk says, or null: for a caller comparing against a fresh Glamourer read of that slot, where the record and
    /// the item agreeing is the proof.
    /// </summary>
    internal ulong? RecordedCarrierItemId(string glamourerSlot)
        => InvisibleRing.RecordedCarrierSlot(glamourerSlot, _injectedCarrierSlots) is { } slot
            ? InvisibleRing.ResolveFor(Plugin.DataManager, log, slot)?.ItemId
            : null;

    /// <summary>
    /// Forget the carrier recorded in one Glamourer slot, with no gear write: the harness put-back has put the player's own
    /// piece back over it, so a teardown must not take that piece off on the strength of a walk from before the write.
    /// </summary>
    internal void ForgetCarrierRecord(string glamourerSlot)
    {
        if (InvisibleRing.RecordedCarrierSlot(glamourerSlot, _injectedCarrierSlots) is { } slot)
        {
            MarkCarrierRemoved(slot);
            log.Information("[Proteus] invisible carrier: \"{0}\" record dropped — the test harness put the player's piece back over it", slot);
        }
    }

    /// <summary>A carrier re-ask is scheduled for some slot (glasses included): Proteus may still equip a carrier.</summary>
    internal bool CarrierRetryPending
        => InvisibleRing.CarrierSlots.Any(c => _carrierRetry.PendingFor(c.Slot)) || _carrierRetry.PendingFor("glasses");

    /// <inheritdoc cref="InjectedGlassesItemId"/>
    /// <remarks>A list: each carrier slot is a different item row, so one id could not cover them all.</remarks>
    public IReadOnlyList<ulong> InjectedCarrierItemIds
        => _injectedCarrierSlots.Where(OurCarrierStillWorn)
            .Select(s => InvisibleRing.ResolveFor(Plugin.DataManager, log, s)?.ItemId)
            .Where(id => id != null).Select(id => id!.Value).ToList();

    /// <summary>
    /// The Glamourer slot names ("RFinger", "Wrists", …) we are currently borrowing for a carrier. Design matching
    /// ignores the player's choice for a borrowed slot (<see cref="DesignBindingService.StripCarriers"/>).
    /// Config-backed, so it answers correctly at boot.
    /// </summary>
    public IReadOnlyList<string> InjectedCarrierSlots
        => _injectedCarrierSlots.Where(OurCarrierStillWorn)
            .Select(s => Array.Find(InvisibleRing.CarrierSlots, c => c.Slot == s).EqdpSlot)
            .Where(s => s != null).ToList();

    /// <summary>
    /// Is the carrier we recorded equipping in this slot still on the player? The record can outlive the piece,
    /// which would retire the slot from design matching forever, so check the live slot and trust the record only
    /// while the walk has nothing to say.
    /// </summary>
    private bool OurCarrierStillWorn(string slot)
        => InvisibleRing.ResolveFor(Plugin.DataManager, log, slot) is { } r
        && (IsOurRingWorn(slot, r.ModelSet) || !AccessorySnapshotKnown);

    /// <summary>Does this ring slot hold the Emperor's ring we equipped?</summary>
    private bool IsOurRingWorn(string slot, int modelSet)
        => RingModel(slot) is { } p && p.Contains($"a{modelSet:D4}", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Keep the invisible-carrier injections in line with the current composite, mirroring
    /// <see cref="ReconcileInvisibleGlasses"/>. A carrier renders only while worn, so equip it into the slot
    /// ChooseHosts established is free. Idempotent; framework-thread game write.
    /// </summary>
    /// <param name="gearWanted">Gear overlays are active, so a shell is supposed to exist.</param>
    /// <param name="shellBuilt">A shell actually built this composite.</param>
    /// <param name="carrierSlots">The accessory slots the shell published a carrier onto; empty for none.</param>
    /// <param name="selfScheduleRetry">True only from a publishing composite's ReconcileAndVerify, where the drawn
    /// check follows: a successful ask then schedules its own checked retry.</param>
    private void ReconcileEmperorRing(bool gearWanted, bool shellBuilt, IReadOnlyList<string>? carrierSlots,
                                      bool selfScheduleRetry = false)
    {
        if (_actorHostLocalOwned) return;   // M6/P2: never (re)inject or remove old carriers while actor-host owns the player.
        // One pass per carrier slot, then one removal sweep. Each slot resolves its own item id (same model set, different items).
        foreach (var slot in carrierSlots ?? [])
            ReconcileOneCarrier(slot, selfScheduleRetry);

        SweepUnusedCarriers(gearWanted, shellBuilt, carrierSlots ?? []);
    }

    /// <summary>
    /// Equip the invisible piece for one slot the shell published a carrier onto. Idempotent. Asks only on fresh
    /// evidence that the slot is undrawn, at most <see cref="CarrierDecisions.AskCap"/> times in a row.
    /// </summary>
    private void ReconcileOneCarrier(string ringSlot, bool selfScheduleRetry = false)
    {
        if (InvisibleRing.ResolveFor(Plugin.DataManager, log, ringSlot) is not { } r) return;
        long epoch = Interlocked.Read(ref _hostDecisionEpoch);
        bool rewalked = false;   // at most one framework walk per reconcile

        for (int pass = 0; pass < 2; pass++)
        {
            long now = Environment.TickCount64;
            long lastAsk = _carrierAsks.LastAskTick(ringSlot);
            // The tick before the map. Not airtight: a settled sample read earlier can be applied after the redraw hook's
            // newer walk, pairing a newer tick with an older map for a moment — at worst one ask, still bounded by
            // AskCap, the cooldown and the guarded write (which refuses a real piece).
            long walkTick = Interlocked.Read(ref _accessoryWalkTick);
            // Players wear these by choice: an invisible piece of that set already in the slot is not claimed.
            bool walkShowsOurs = IsOurRingWorn(ringSlot, r.ModelSet);
            bool walkFresh = walkTick > lastAsk + CarrierDecisions.SettleMs;
            var ev = WeighCarrierEvidence(ringSlot, lastAsk, walkTick, walkShowsOurs);

            // Only a newer drawn-check read beats a walk that shows our piece: one read can catch a passing gap, so walk
            // once more first. At most once per reconcile (pass 0); a failed re-walk goes on with what is weighed.
            if (ev.RewalkFirst && pass == 0)
            {
                if (_carrierRewalkLogged.TryGetValue(ringSlot, out var seen) is false || seen != ev.AtTick)
                {
                    _carrierRewalkLogged[ringSlot] = ev.AtTick;
                    log.Debug("[Proteus] invisible carrier: {0} — drawn-check read at {1} saw the host gone after the walk "
                            + "at {2} that shows our piece — re-walking before asking", ringSlot, ev.AtTick, walkTick);
                }
                rewalked = true;
                if (RefreshEquippedModels()) continue;
            }

            // Raw walk for "occupied": our own piece is never another's.
            bool occupied = RingModel(ringSlot) != null && !walkShowsOurs;
            var d = CarrierDecisions.Equip(ev.WalkShowsOurs, walkFresh, ev.ProbeConfirmed,
                                           AccessorySnapshotKnown, occupied,
                                           _carrierCooldowns.LeftMs(ringSlot, now, RingInjectCooldownMs),
                                           _carrierAsks.Count(ringSlot, epoch));
            if (!occupied) _carrierOccupiedLogged.TryRemove(ringSlot, out _);
            if (ev.Overridden && d.Action != CarrierDecisions.EquipAction.None
                && (_carrierOverrideLogged.TryGetValue(ringSlot, out var key) is false || key != ev.KeyTick))
            {
                _carrierOverrideLogged[ringSlot] = ev.KeyTick;
                log.Debug("[Proteus] invisible carrier: {0} — {1} — not trusting the {2}", ringSlot,
                    ev.By == CarrierDecisions.CarrierEvidence.DrawnCheck
                        ? $"drawn-check read at {ev.AtTick} saw the host gone"
                        : $"walk read at {ev.AtTick} newer than the confirmation at {Interlocked.Read(ref _shellConfirmedDrawnAtTick)}",
                    walkShowsOurs ? "walk showing our piece" : "confirmation");
            }
            switch (d.Action)
            {
                case CarrierDecisions.EquipAction.None:
                    if (d.Drawn)
                    {
                        _carrierAsks.Reset(ringSlot);
                        _carrierGaveUpLogged.TryRemove(ringSlot, out _);
                        // Drawn on the confirmation's word alone, the walk not showing our piece: say so (once per
                        // confirmation) — a user's log had this veto silently refuse every re-ask.
                        if (!ev.WalkShowsOurs && (_carrierConfirmTrustLogged.TryGetValue(ringSlot, out var conf) is false
                                                  || conf != Interlocked.Read(ref _shellConfirmedDrawnAtTick)))
                        {
                            _carrierConfirmTrustLogged[ringSlot] = Interlocked.Read(ref _shellConfirmedDrawnAtTick);
                            log.Debug("[Proteus] invisible carrier: {0} not asked — the drawn check confirmed the shell drawn "
                                    + "after the last walk and no newer read says otherwise", ringSlot);
                        }
                    }
                    else if (!AccessorySnapshotKnown)
                        log.Debug("[Proteus] invisible carrier: no accessory snapshot yet — not equipping into {0} until "
                                + "a walk confirms it is empty", ringSlot);
                    else if (occupied && RingModel(ringSlot) is { } other
                             && (_carrierOccupiedLogged.TryGetValue(ringSlot, out var was) is false || was != other))
                    {
                        _carrierOccupiedLogged[ringSlot] = other;
                        log.Information("[Proteus] invisible carrier: {0} holds {1}, which is not Proteus's — not equipping "
                                      + "over it; what Proteus hosts there shows once it is taken off", ringSlot, other);
                    }
                    return;
                case CarrierDecisions.EquipAction.GaveUp:
                    if (_carrierGaveUpLogged.TryAdd(ringSlot, 0))
                        log.Information("[Proteus] invisible carrier: asked twice for {0} but the game is not drawing it — "
                                      + "not asking again until it is drawn or the next composite", ringSlot);
                    return;
                case CarrierDecisions.EquipAction.RewalkFirst:
                    // The held walk predates the last ask's load: look again (a framework-thread resource walk) once.
                    // Never a second walk in one reconcile (the evidence re-walk above may have tried already).
                    if (pass == 0 && !rewalked && RefreshEquippedModels()) continue;
                    log.Debug("[Proteus] invisible carrier: {0} — the walk still predates the last ask; not asking now "
                            + "(the retry or the next composite looks again)", ringSlot);
                    return;
                case CarrierDecisions.EquipAction.RetryAfter:
                    // Once per ask: a log cut off inside the cooldown must not read as "carrier off, then nothing".
                    if (_carrierDeferLogged.TryGetValue(ringSlot, out var deferredFor) is false || deferredFor != lastAsk)
                    {
                        _carrierDeferLogged[ringSlot] = lastAsk;
                        log.Debug("[Proteus] invisible carrier: {0} not drawn — inside the ask cooldown, retrying in {1}ms",
                                  ringSlot, d.RetryMs);
                    }
                    ScheduleCarrierRetry(d.RetryMs, ringSlot);
                    return;
            }

            // Equip. Counted atomically first: two reconciles can race on one slot.
            if (!_carrierAsks.TryBeginAsk(ringSlot, epoch, CarrierDecisions.AskCap, now))
            {
                log.Debug("[Proteus] invisible carrier: {0} — another reconcile took this ask", ringSlot);
                return;
            }
            // The cooldown starts at the attempt, whatever it returns: a slot another plugin has locked refuses every
            // equip, and is then asked at most once per window instead of on every redraw (kept on SlotHeld too).
            _carrierCooldowns.Charge(ringSlot, now);
            // An overridden verdict: what Glamourer held there, read inside the guarded write (the one framework visit
            // that also refuses a real piece), so a log tells "came off" from "on but not drawn".
            ulong? heldBefore = null;
            var outcome = EquipCarrierOnFramework(r.ItemId, ringSlot, ev.Overridden ? held => heldBefore = held : null);
            if (ev.Overridden && outcome.Result == CarrierWrites.EquipResult.Written)
                log.Information("[Proteus] invisible carrier: {0} — {1}", ringSlot,
                    CarrierDecisions.NoteGlamourerSlot(heldBefore, r.ItemId) switch
                    {
                        CarrierDecisions.GlamourerSlotNote.CarrierOff => "carrier was off — asked",
                        CarrierDecisions.GlamourerSlotNote.StillOnNotDrawn
                            => "carrier still on in Glamourer but not drawn — asked anyway (bounded by AskCap)",
                        CarrierDecisions.GlamourerSlotNote.AnotherPiece => $"Glamourer held item #{heldBefore} — asked",
                        _ => "Glamourer state unreadable — asked",
                    });
            if (outcome.Result == CarrierWrites.EquipResult.SlotHeld)
            {
                // A real piece is there that the walk read as empty or stale (#145, #160): never written over. Not an ask.
                _carrierAsks.Undo(ringSlot);
                if (_heldRecompose.TryClaim(ringSlot, outcome.HeldKey ?? "?"))
                {
                    log.Information("[Proteus] invisible carrier: not equipping into {0} — {1} is there (the walk read it "
                                  + "empty or stale: still loading, or hidden by the worn gear's EQP); recompositing so the "
                                  + "shell moves", ringSlot, DescribeHeld(outcome.HeldKey));
                    TriggerRecomposite("carrier-slot-held", force: false, autoRedrawExempt: true);
                }
                return;
            }
            if (outcome.Result == CarrierWrites.EquipResult.Written)
            {
                MarkCarrierInjected(ringSlot);
                _carrierRemovedAt.TryRemove(ringSlot, out _);
                // No follow-up recomposite: the shell is already published at the path this piece loads.
                log.Information("[Proteus] invisible carrier: equipped item #{0} (model a{1:D4}) in {2} — shell already hosted on it",
                    r.ItemId, r.ModelSet, ringSlot);
                // The checked retry, which no longer rides on the echo composite or the racing redraw hook.
                if (selfScheduleRetry) ScheduleCarrierRetry(RingInjectCooldownMs + CarrierDecisions.SettleMs, ringSlot);
            }
            else _carrierAsks.Undo(ringSlot);   // never reached the player (gone, locked, IPC failed): not an ask
            return;
        }
    }

    /// <summary>
    /// One carrier slot's evidence, weighed (<see cref="CarrierDecisions.Weigh"/>): the drawn check's confirmation of the
    /// current shell counts only when newer than the slot's last ask, the last observed redraw (a zone change reverts
    /// carriers) and the newest read that saw the slot without our piece — a walk, or the drawn check's own read. A
    /// carrier taken off in place (no redraw) used to leave the confirmation standing and every re-ask refused.
    /// </summary>
    private CarrierDecisions.CarrierEvidenceView WeighCarrierEvidence(string slot, long lastAskTick, long walkTick,
                                                                      bool walkShowsOurs)
    {
        var probe = _shellDrawnCheck;
        bool current = probe != null && _shellConfirmedDrawnKey is { } key
                    && string.Equals(key, ShellProbeKey(probe), StringComparison.Ordinal);
        return CarrierDecisions.Weigh(walkShowsOurs, AccessorySnapshotKnown, walkTick,
                                      _carrierUndrawnSeenAt.GetValueOrDefault(slot), current,
                                      Interlocked.Read(ref _shellConfirmedDrawnAtTick), lastAskTick,
                                      Interlocked.Read(ref _lastObservedRedrawTick));
    }

    /// <summary>Per carrier slot: the read time of the drawn check's last real read that saw its published host undrawn.</summary>
    private readonly ConcurrentDictionary<string, long> _carrierUndrawnSeenAt = new(StringComparer.OrdinalIgnoreCase);

    // Dedup for the carrier lines above: keyed per slot by the tick (or model) that line was last logged for.
    private readonly ConcurrentDictionary<string, long> _carrierOverrideLogged = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _carrierConfirmTrustLogged = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _carrierRewalkLogged = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _carrierDeferLogged = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _carrierOccupiedLogged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each carrier slot's model set, from <see cref="InvisibleRing.ResolveFor"/> (memoised); slots with no
    /// carrier item are left out.</summary>
    private IReadOnlyDictionary<string, int> CarrierSetBySlot()
    {
        var sets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (slot, _, _) in InvisibleRing.CarrierSlots)
            if (InvisibleRing.ResolveFor(Plugin.DataManager, log, slot) is { } r) sets[slot] = r.ModelSet;
        return sets;
    }

    /// <summary>
    /// The drawn check's read (taken at <paramref name="readAtTick"/>) draws no carrier model in a slot the shell published
    /// a carrier host for: stamp it, so an older confirmation stops vetoing that slot's ask. Any thread.
    /// </summary>
    private void NoteCarrierHostsUndrawn(ShellDrawnProbe expected, HashSet<string> models, long readAtTick,
                                         IReadOnlyDictionary<string, int> setBySlot)
    {
        if (setBySlot.Count == 0) return;
        foreach (var slot in CarrierDecisions.UndrawnCarrierHosts(expected.Models,
                     DrawnModelPaths.EquippedAccessoryModelsFromModels(models), setBySlot))
            _carrierUndrawnSeenAt.AddOrUpdate(slot, readAtTick, (_, old) => Math.Max(old, readAtTick));
    }

    /// <summary>
    /// Take back every carrier we equipped that this composite no longer hosts on. A whole-build decision, and it
    /// must sweep slots the current build never mentioned.
    /// </summary>
    private void SweepUnusedCarriers(bool gearWanted, bool shellBuilt, IReadOnlyList<string> inUse)
        => SweepCarriers(gearWanted, shellBuilt, inUse, localWalk: false);

    /// <summary>
    /// Take off the ring carriers a composite stops hosting on BEFORE its manifest withdraws their redirects (called in
    /// CommitLocators after the supersede check). The removal used to run after the reload and redraw, so the game
    /// reloaded a still-worn carrier whose redirects were gone (a SqPack load of the ring model). Local walks only.
    /// </summary>
    private void ReleaseVacatedCarriers(bool hostWanted, bool shellBuilt, IReadOnlyList<string> shellCarrierSlots)
        => SweepCarriers(hostWanted, shellBuilt, shellCarrierSlots, localWalk: true);

    private void SweepCarriers(bool gearWanted, bool shellBuilt, IReadOnlyList<string> inUse, bool localWalk)
    {
        // Remove our piece when nothing is hosted or the shell built and went elsewhere; not on a merely failed build.
        if (!CarrierDecisions.MayRelease(gearWanted, shellBuilt)) return;
        bool hostMoved = gearWanted && shellBuilt;
        // One Glamourer snapshot per sweep, read the first time a slot needs it (#163 / AC-9).
        IReadOnlyDictionary<string, ulong?>? snap = null;
        bool snapRead = false;
        ulong? Glamourer(string eqdp)
        {
            if (!snapRead) { snapRead = true; snap = GlamourerAccessoryItems(); }
            return snap != null && snap.TryGetValue(eqdp, out var v) ? v : null;
        }
        long walkTick = Interlocked.Read(ref _accessoryWalkTick);

        foreach (var (slot, eqdpSlot, _) in InvisibleRing.CarrierSlots)
        {
            if (inUse.Contains(slot, StringComparer.Ordinal)) continue;   // still hosting on it — leave it on
            if (InvisibleRing.ResolveFor(Plugin.DataManager, log, slot) is not { } r) continue;
            bool walkShowsOurs = IsOurRingWorn(slot, r.ModelSet);
            bool recorded = _injectedCarrierSlots.Contains(slot, StringComparer.Ordinal);
            // The walk shows the slot without our piece: a removal of ours has landed.
            if (!walkShowsOurs && AccessorySnapshotKnown) _carrierRemovedAt.TryRemove(slot, out _);
            if (!walkShowsOurs && !recorded) continue;

            // For a recorded slot, what Glamourer holds there whatever the walk shows (a stale walk can still show our
            // piece over the player's own, #145); and a valid walk taken after, when Glamourer reads it empty.
            ulong? held = null;
            bool? after = null;
            if (recorded)
            {
                held = Glamourer(eqdpSlot);
                if (!walkShowsOurs && held is { } h && GlamourerItemIds.IsEmpty(h)) after = PostReadWalkShowsOurs(slot, r.ModelSet);
            }
            long? sinceRemoval = _carrierRemovedAt.TryGetValue(slot, out var at) ? Environment.TickCount64 - at : null;
            bool walkSettledSinceRemoval = sinceRemoval == null || walkTick > at + CarrierDecisions.SettleMs;

            switch (CarrierDecisions.Sweep(false, walkShowsOurs, recorded, held, r.ItemId, after, sinceRemoval,
                                           walkSettledSinceRemoval))
            {
                case CarrierDecisions.SweepAction.Unclaimed:
                    // Worn but not recorded as ours: could be the player's own, so do nothing and say so once — but only
                    // when Glamourer confirms our item is there, not on a walk that predates our own removal (#163).
                    if (_unclaimedRingSlots.ContainsKey(slot)) break;
                    if (_unclaimedReadForWalk.TryGetValue(slot, out var readAt) && readAt == walkTick) break;
                    _unclaimedReadForWalk[slot] = walkTick;
                    var there = Glamourer(eqdpSlot);
                    if (!CarrierDecisions.UnclaimedConfirmed(there, r.ItemId))
                    {
                        log.Debug("[Proteus] invisible carrier: a{0:D4} in {1} per a walk Glamourer does not confirm (it "
                                + "reports {2}) — a stale walk, not reported", r.ModelSet, slot, there?.ToString() ?? "nothing readable");
                        break;
                    }
                    if (_unclaimedRingSlots.TryAdd(slot, 0))
                        log.Information("[Proteus] invisible carrier: a{0:D4} is worn in {1} but Proteus has no "
                                      + "record of equipping it — leaving it alone. If you did not put it "
                                      + "there yourself (an older build could equip one and forget), take "
                                      + "it off manually.", r.ModelSet, slot);
                    break;
                case CarrierDecisions.SweepAction.ForgetRecord:
                    MarkCarrierRemoved(slot);
                    log.Information("[Proteus] invisible carrier: {0} no longer holds our piece — record dropped", slot);
                    break;
                case CarrierDecisions.SweepAction.Remove:
                    if (SetAccessoryOnFramework(0, slot))
                    {
                        // Only this slot's cooldown: the next host's equip is not held back.
                        if (hostMoved) _carrierCooldowns.Charge(slot, Environment.TickCount64);
                        _carrierRemovedAt[slot] = Environment.TickCount64;
                        MarkCarrierRemoved(slot);
                        log.Information(localWalk
                            ? "[Proteus] invisible carrier: removed our injected piece (a{0:D4}) from {1} before withdrawing its host"
                            : "[Proteus] invisible carrier: removed our injected piece (a{0:D4}) from {1}", r.ModelSet, slot);
                    }
                    break;
            }
        }
    }

    /// <summary>Glamourer's accessory items (one state read), or null when the state cannot be read.</summary>
    private IReadOnlyDictionary<string, ulong?>? GlamourerAccessoryItems()
    {
        try { return Plugin.Framework.RunOnFrameworkThread(GlamourerAccessoriesNow).GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Debug("[Proteus] invisible carrier: Glamourer state read failed ({0})", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Glamourer's item in an equipment slot ("RFinger"/"LFinger"), or null when its state cannot be read.</summary>
    private ulong? GlamourerSlotItem(string eqdpSlot)
    {
        try
        {
            return Plugin.Framework.RunOnFrameworkThread(
                () => glamourer.GetObjectState(0)?["Equipment"]?[eqdpSlot]?["ItemId"]?.ToObject<ulong?>())
                .GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Debug("[Proteus] invisible carrier: Glamourer state read failed ({0})", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// A walk taken after the Glamourer read, kept local: it publishes nothing to the shared walk maps and raises no
    /// hair event (it can run mid-composite). Null when it is not a real walk (null, empty, or no body-slot model —
    /// the rule ApplyEquippedModels uses), so a mid-redraw teardown never drops a record.
    /// </summary>
    private bool? PostReadWalkShowsOurs(string slot, int modelSet)
    {
        try
        {
            var models = Plugin.Framework.RunOnFrameworkThread(penumbra.GetActivePlayerModelPaths).GetAwaiter().GetResult();
            if (!CarrierDecisions.IsValidWalk(models, m => DrawnModelPaths.HasBodySlotModel((HashSet<string>)m))) return null;
            var accessories = DrawnModelPaths.EquippedAccessoryModelsFromModels(models!);
            return accessories.TryGetValue(slot, out var p) && p.Contains($"a{modelSet:D4}", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Debug("[Proteus] invisible carrier: walk after the Glamourer read failed ({0})", ex.GetType().Name);
            return null;
        }
    }

    private static string DescribeHeld(string? key) => key switch
    {
        { } k when k.StartsWith("g:", StringComparison.Ordinal) => "Glamourer item #" + k[2..],
        { } k when k.StartsWith("b:", StringComparison.Ordinal) && ulong.TryParse(k.AsSpan(2), out var row)
            => GlassesRecord.Describe(row),
        { } k when k.StartsWith("d:", StringComparison.Ordinal) => "the draw object's set a" + k[2..].PadLeft(4, '0'),
        _ => "a real piece",
    };

    private static bool IsEmperorItem(ulong itemId) => InvisibleRing.IsEmperorItem(Plugin.DataManager, itemId);

    /// <summary>Glamourer's accessory items by EQDP slot. Framework thread only. Null when the state can't be read.</summary>
    private IReadOnlyDictionary<string, ulong?>? GlamourerAccessoriesNow()
    {
        return AccessoriesOf(glamourer.GetObjectState(0));
    }

    private static IReadOnlyDictionary<string, ulong?>? AccessoriesOf(Newtonsoft.Json.Linq.JObject? state)
    {
        if (state == null) return null;
        var items = new Dictionary<string, ulong?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, eqdp, _) in InvisibleRing.CarrierSlots)
            items[eqdp] = state["Equipment"]?[eqdp]?["ItemId"]?.ToObject<ulong?>();
        return items;
    }

    /// <summary>The draw object's accessory set ids by carrier slot. Framework thread only. Null when it can't be read.</summary>
    private static IReadOnlyDictionary<string, int>? DrawObjectAccessoriesNow()
    {
        var slots = Interop.EquippedSlotVariants.Read(Plugin.ObjectTable.LocalPlayer?.Address ?? 0);
        if (slots.Count == 0) return null;   // no player, or not a human draw object: unknown, not empty
        var sets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (slot, _, _) in InvisibleRing.CarrierSlots) sets[slot] = 0;
        foreach (var s in slots)
            if (!s.Glasses && sets.ContainsKey(s.Suffix)) sets[s.Suffix] = s.SetId;
        return sets;
    }

    /// <summary>
    /// Who holds the accessory slots beyond what the walk shows: Glamourer and the draw object, read in ONE framework
    /// call, each failing on its own (<see cref="CarrierDecisions.ReadHoldersSafely"/>). Null when the call itself fails.
    /// Never logs the state object, only item and set ids. Holds no lock across the dispatch.
    /// </summary>
    internal CarrierDecisions.AccessoryHolders? ReadAccessoryHolders()
    {
        try
        {
            var round = System.Diagnostics.Stopwatch.StartNew();
            var h = Plugin.Framework.RunOnFrameworkThread(() =>
            {
                var frame = System.Diagnostics.Stopwatch.StartNew();
                var state = new Lazy<Newtonsoft.Json.Linq.JObject?>(() => glamourer.GetObjectState(0));   // one IPC for both
                ulong? Glasses() => GlassesRowOf(state.Value);
                var r = CarrierDecisions.ReadHoldersSafely(() => AccessoriesOf(state.Value), DrawObjectAccessoriesNow,
                    (source, ex) => log.Debug("[Proteus] invisible carrier: {0} accessory read failed ({1})", source, ex.GetType().Name),
                    Glasses);
                return r with { FrameMs = frame.Elapsed.TotalMilliseconds };
            }).GetAwaiter().GetResult();
            log.Debug("[Proteus] invisible carrier: accessory holders read in {0:F1} ms on the frame ({1:F1} ms round trip)",
                h.FrameMs, round.Elapsed.TotalMilliseconds);
            // What each source says per slot, once per change (also for hidden slots): the probe for whether an EQP-hidden
            // piece keeps its draw-object id (QA S8). Ids only, never the state object.
            var line = string.Join(", ", InvisibleRing.CarrierSlots.Select(c =>
            {
                var g = h.Glamourer == null ? "unread"
                      : h.Glamourer.TryGetValue(c.EqdpSlot, out var id) && id is { } v ? "#" + v : "none";
                var d = h.DrawObjectSets == null ? "unread"
                      : h.DrawObjectSets.TryGetValue(c.Slot, out var s) && s > 0 ? $"a{s:D4}" : "empty";
                return $"{c.Slot}: Glamourer {g}, draw object {d}";
            }));
            if (SecondSkinService.LogLineChanged(ref _lastHoldersLog, line))
                log.Information("[Proteus] invisible carrier: accessory holders — {0}", line);
            if (h.FrameMs > 20)
                log.Information("[Proteus] invisible carrier: slow accessory holders read — {0:F1} ms on the frame", h.FrameMs);
            return h;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Debug("[Proteus] invisible carrier: accessory holders read failed ({0})", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Per carrier slot, whether a real piece is held there (<see cref="CarrierDecisions.HeldReal"/>).</summary>
    internal static IReadOnlyDictionary<string, bool?> HeldSlots(CarrierDecisions.AccessoryHolders? holders)
    {
        var held = new Dictionary<string, bool?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (slot, _, _) in InvisibleRing.CarrierSlots) held[slot] = CarrierDecisions.HeldReal(slot, holders, IsEmperorItem);
        return held;
    }

    /// <summary>The gate read the holders: a slot it could read is free to trigger one recomposite again later.</summary>
    internal void NoteGateHolders(IReadOnlyDictionary<string, bool?> held)
    {
        foreach (var (slot, h) in held)
            if (h != null) _heldRecompose.ResetSlot(slot);
    }

    /// <summary>
    /// Equip our carrier, with the slot checked in the SAME framework tick as the write
    /// (<see cref="CarrierWrites.GuardedEquip"/>): gone, then held by a real piece, then the write.
    /// </summary>
    /// <param name="glamourerItemBefore">When set, told Glamourer's item in the slot as the guard read it (null when
    /// unreadable), before any write.</param>
    private CarrierWrites.EquipOutcome EquipCarrierOnFramework(ulong itemId, string slot,
                                                               Action<ulong?>? glamourerItemBefore = null)
    {
        int claim = ExpectIndirectRedraw($"{slot} carrier on");
        try
        {
            var outcome = CarrierWrites.GuardedEquip(
                write => Plugin.Framework.RunOnFrameworkThread(write).GetAwaiter().GetResult(),
                () => GoneAway("invisible carrier"),
                () => SlotHeldKey(slot, glamourerItemBefore),
                () => glamourer.SetAccessory(itemId, slot));
            if (outcome.Result != CarrierWrites.EquipResult.Written) WithdrawIndirectRedraw(claim);
            return outcome;
        }
        catch (Exception ex)
        {
            WithdrawIndirectRedraw(claim);
            log.Warning(ex, "[Proteus] invisible carrier: SetItem({0},{1}) failed", slot, itemId);
            return new CarrierWrites.EquipOutcome(CarrierWrites.EquipResult.Failed);
        }
    }

    /// <summary>What holds <paramref name="slot"/> right now ("g:item" / "d:set"), or null when free or unknown. Already on
    /// the framework thread (called inside the write lambda): direct reads, no dispatch.</summary>
    private string? SlotHeldKey(string slot, Action<ulong?>? glamourerItem = null)
    {
        var h = CarrierDecisions.ReadHoldersSafely(GlamourerAccessoriesNow, DrawObjectAccessoriesNow);
        if (glamourerItem != null)
            glamourerItem(h.Glamourer != null && CarrierDecisions.EqdpOf(slot) is { } e && h.Glamourer.TryGetValue(e, out var g) ? g : null);
        if (CarrierDecisions.HeldReal(slot, h, IsEmperorItem) != true) return null;
        if (h.Glamourer != null && CarrierDecisions.EqdpOf(slot) is { } eqdp && h.Glamourer.TryGetValue(eqdp, out var id) && id is { } item)
            return "g:" + item;
        return h.DrawObjectSets != null && h.DrawObjectSets.TryGetValue(slot, out var set) ? "d:" + set : "?";
    }

    private bool SetAccessoryOnFramework(ulong itemId, string slot)
    {
        int claim = ExpectIndirectRedraw($"{slot} carrier {(itemId == 0 ? "off" : "on")}");
        try
        {
            bool ok = CarrierWrites.Guarded(OnFramework, () => GoneAway("invisible carrier"),
                                            () => glamourer.SetAccessory(itemId, slot));
            if (!ok) WithdrawIndirectRedraw(claim);
            return ok;
        }
        catch (Exception ex)
        {
            WithdrawIndirectRedraw(claim);
            log.Warning(ex, "[Proteus] invisible carrier: SetItem({0},{1}) failed", slot, itemId);
            return false;
        }
    }

    /// <summary>The framework thread, as <see cref="CarrierWrites.Guarded"/> takes it.</summary>
    private static bool OnFramework(Func<bool> write)
        => Plugin.Framework.RunOnFrameworkThread(write).GetAwaiter().GetResult();

    /// <summary>
    /// This instance has been torn down, so it may not put anything on the player.
    /// <para/>
    /// Asked INSIDE the framework-thread write, not before it — see <see cref="CarrierWrites.Guarded"/>, which is
    /// where that ordering lives and is tested. Asked at the call site there is a window between deciding and
    /// writing, and it is wide: deciding to equip a carrier means a Glamourer read first.
    /// <para/>
    /// It matters because a composite outlives the instance that started it: it is a Task and nothing waits for it.
    /// Measured on a reload, where one ran 9.5 seconds and equipped the facewear carrier 2.2 seconds AFTER its
    /// instance was disposed. The item went on the player with the record that owns it in a config that died with
    /// that instance, so the live one had no record of equipping it, would not take it off, and left the player
    /// wearing an eyepatch nothing claimed. Refusing the write leaves the equipping to the instance that is still
    /// there to remember it.
    /// </summary>
    /// <param name="what">Which carrier is being refused, for the log line.</param>
    private bool GoneAway(string what)
    {
        if (!_disposed) return false;
        // Once per kind: a torn-down composite can reach this for every carrier slot it was going to write, and
        // which kinds were refused is the whole content of the line.
        if (_goneAwayLogged.TryAdd(what, 0))
            log.Information("[Proteus] {0}: not touching the player's gear — this Proteus was unloaded while a "
                          + "composite was still running, and the one that replaced it owns the carriers now.", what);
        return true;
    }

    private readonly ConcurrentDictionary<string, byte> _goneAwayLogged = new(StringComparer.Ordinal);

    /// <summary>
    /// Remove our injected ring immediately (plugin disable/unload). Falls back to what we remember equipping only
    /// where the walk is silent; an item the walk names in that slot is the player's.
    /// </summary>
    public void RemoveInjectedRing()
    {
        foreach (var (slot, eqdpSlot, _) in InvisibleRing.CarrierSlots)
        {
            if (InvisibleRing.ResolveFor(Plugin.DataManager, log, slot) is not { } r) continue;
            // Teardown takes back only what we equipped; the model is not ownership.
            bool recorded = _injectedCarrierSlots.Contains(slot, StringComparer.Ordinal);
            bool ours = recorded && (IsOurRingWorn(slot, r.ModelSet) || !AccessorySnapshotKnown);
            // The walk can predate the carrier being drawn (a walk taken just before the ask): then Glamourer decides,
            // as in the sweep. QA saw a recorded rir carrier survive an unload that took the glasses off.
            if (recorded && !ours && GlamourerSlotItem(eqdpSlot) == r.ItemId) ours = true;
            if (ours && SetAccessoryOnFramework(0, slot))
            {
                _carrierRemovedAt[slot] = Environment.TickCount64;
                MarkCarrierRemoved(slot);
            }
        }
    }

    /// <summary>Remove our injected glasses immediately (plugin disable/unload), if we recorded equipping the worn pair
    /// (see <see cref="RemoveInjectedRing"/>). Best-effort, framework thread.</summary>
    public void RemoveInjectedGlasses()
    {
        if (InvisibleGlasses.Resolve(Plugin.DataManager, log) is not { } g) return;
        // Teardown takes back only what we equipped; the item is not ownership. An unknown walk is not evidence that
        // the pair is gone, so the record alone carries it there.
        bool ours = OurGlassesAreOn(g) || (_injectedGlasses && !MetSnapshotKnown);
        if (ours && SetGlassesOnFramework(0))
            _injectedGlasses = false;
    }

    // Stable string of the equipped part + accessory + head("_met") + bare-body ("bare:") models, for change
    // detection on redraw: each can change the shell's host or source. Our own carriers are excluded: they are
    // hosts, never sources (tracked by _lastShellHostPaths), and their reverts would defeat the unchanged-inputs gate.
    private string EquipSignature(
        IReadOnlyDictionary<string, string>? models, IReadOnlyDictionary<string, string>? accessories = null,
        IReadOnlyList<string>? metModels = null, IReadOnlyDictionary<string, string>? bareBody = null,
        // The character's own face/hair/tail/ear models: a shell can be cut from them, so a change must invalidate it.
        IReadOnlyList<string>? humanParts = null,
        // The drawn hat(s): a hat's EQP decides whether earrings show, and so whether the earring may host.
        IReadOnlyList<string>? headGear = null)
    {
        // Only while we equipped the pair: the carrier's model file is shared by every variant of its set, so a player's
        // own pair of that set must count as a change, or the shell stays redirected onto it and it renders invisible.
        var glassesSet = _injectedGlasses ? InvisibleGlasses.Resolve(Plugin.DataManager, log)?.ModelSet : null;
        bool IsOurCarrier(string modelPath)
            => modelPath.Contains($"a{InvisibleRing.EmperorSetId:D4}", StringComparison.OrdinalIgnoreCase)
            || (glassesSet is int gs && modelPath.Contains($"e{gs:D4}", StringComparison.OrdinalIgnoreCase));

        return EquipSignatureOf(models, accessories, metModels, bareBody, humanParts, headGear, IsOurCarrier);
    }

    /// <summary>
    /// The equip signature from its parts (see <see cref="EquipSignature"/>), static so it can be tested. Our own carriers
    /// (<paramref name="isOurCarrier"/>) never count: injecting one must not recomposite.
    /// </summary>
    internal static string EquipSignatureOf(
        IReadOnlyDictionary<string, string>? models, IReadOnlyDictionary<string, string>? accessories,
        IReadOnlyList<string>? metModels, IReadOnlyDictionary<string, string>? bareBody,
        IReadOnlyList<string>? humanParts, IReadOnlyList<string>? headGear, Func<string, bool> isOurCarrier)
    {
        bool IsOurCarrier(string modelPath) => isOurCarrier(modelPath);
        return string.Join("|",
            (models ?? new Dictionary<string, string>()).Concat(accessories ?? new Dictionary<string, string>())
            .Where(kv => !IsOurCarrier(kv.Value))
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{kv.Key}={kv.Value}")
            .Concat((metModels ?? []).Where(p => !IsOurCarrier(p)).Select(p => $"met={p}"))
            .Concat((bareBody ?? new Dictionary<string, string>())
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"bare:{kv.Key}={kv.Value}"))
            .Concat((humanParts ?? []).Select(p => $"human={p}"))
            .Concat((headGear ?? []).Where(p => !IsOurCarrier(p)).Select(p => $"head={p}")));
    }

    private static string? BodyTypeKey(HashSet<string> snapshot)
    {
        var types = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in snapshot)
        {
            var bt = UVRemapService.InferBodyType(m);
            if (bt != null) types.Add(bt);
        }
        return types.Count > 0 ? string.Join(",", types) : null;
    }

    /// <summary>The character codes (e.g. "c1401") of the body materials in a snapshot.</summary>
    private static HashSet<string> CharCodeSet(HashSet<string> snapshot)
    {
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in snapshot)
        {
            if (UVRemapService.InferBodyType(m) == null) continue;
            var code = ExtractHumanCharCode(m);
            if (code != null) codes.Add(code);
        }
        return codes;
    }

    /// <summary>
    /// The character codes of the wearer's HEAD — face, eyes, hair, tail and ears. The counterpart of
    /// <see cref="CharCodeSet"/>, which answers for the body, and deliberately not a superset of it.
    /// <para/>
    /// The two are NOT the same code. Elezen, Miqo'te, Roegadyn and Lalafell females all wear the Midlander
    /// female body (c0201) under their own face (c0601, c0801, c1001, c1201), and the males the Midlander male
    /// one. Measured against <see cref="CharCodeSet"/>, a Miqo'te's own face material reads as another race's
    /// and is thrown away — which is how a face pack for the character being worn came out inert. Pooling the
    /// two is just as wrong in the other direction: a Midlander face pack would then match her body's code and
    /// pass for hers.
    /// <para/>
    /// Models as well as materials: a face's material can be missing from a materials snapshot the model walk
    /// still names, and the model is the sturdier signal of the two.
    /// </summary>
    internal static HashSet<string> HeadCodeSet(IEnumerable<string>? materials, IEnumerable<string>? models)
    {
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in new[] { materials, models })
        {
            if (source == null) continue;
            foreach (var p in source)
                if (ShellSurface.KeyFor(p) is { IsBody: false } && ExtractHumanCharCode(p) is { } code)
                    codes.Add(code);
        }
        return codes;
    }

    /// <summary>
    /// <paramref name="codes"/> as one comparable key, or null when there are none. Every "which races is the
    /// character drawn as" check must use this, or WaitForRaceToSettle and SchedulePostRedrawBodyTypeCheck disagree.
    /// </summary>
    private static string? CharCodeKey(HashSet<string> codes)
        => codes.Count > 0 ? string.Join(",", codes.OrderBy(x => x)) : null;

    /// <summary>
    /// True when <paramref name="candidate"/> is a strict, non-empty subset of <paramref name="baseline"/> (both
    /// <see cref="BodyTypeKey"/> values). A pure shrink is a half-loaded walk, not a body swap; a genuine removal
    /// arrives through OnModSettingChanged instead.
    /// </summary>
    private static bool IsStrictSubsetKey(string? candidate, string? baseline)
    {
        if (candidate == null || baseline == null) return false;
        var have = candidate.Split(',');
        var had = new HashSet<string>(baseline.Split(','), StringComparer.OrdinalIgnoreCase);
        if (have.Length >= had.Count) return false;                       // not strictly smaller
        foreach (var t in have) if (!had.Contains(t)) return false;       // brings something new → real
        return true;
    }
}
