using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// The invisible-carrier decisions, apart from the game and IPC so they can be tested (the pattern of
/// <c>GlassesRecord</c>). A user's log showed "asked: ril carrier on" every 5.25 s without end: each ask was taken on a
/// stale walk, raised a Glamourer equip, and that recomposite scheduled the next ask.
/// </summary>
internal static class CarrierDecisions
{
    /// <summary>At most this many asks in a row for a slot that stays undrawn.</summary>
    internal const int AskCap = 2;

    /// <summary>A walk taken this long after the slot's last ask counts as fresh evidence of what the game drew.</summary>
    internal const int SettleMs = 1500;

    /// <summary>A walk still showing our piece this soon after we took it off is our removal in flight, not a stranger's.</summary>
    internal const int RemovalGraceMs = 5000;

    internal enum EquipAction { None, Equip, RetryAfter, RewalkFirst, GaveUp }

    internal readonly record struct EquipDecision(EquipAction Action, int RetryMs = 0)
    {
        /// <summary>The slot is drawn: its consecutive-ask count resets.</summary>
        public bool Drawn { get; init; }
    }

    /// <summary>Should Proteus ask Glamourer for its carrier in this slot now?</summary>
    /// <param name="walkShowsOurs">The held walk shows our model in the slot, and no newer drawn-check read saw it gone (<see cref="Weigh"/>).</param>
    /// <param name="walkFresh">That walk was taken at least <see cref="SettleMs"/> after the slot's last ask.</param>
    /// <param name="probeConfirmed">The drawn check confirmed the current shell after the slot's last ask, the last redraw and the latest evidence that the slot is undrawn (<see cref="Weigh"/>).</param>
    /// <param name="snapshotKnown">A walk has happened at all.</param>
    /// <param name="slotOccupiedByOther">The walk shows another piece in the slot (the player's).</param>
    /// <param name="cooldownLeftMs">This slot's inject cooldown still to run.</param>
    /// <param name="consecutiveAsks">Asks since the slot was last seen drawn, this publish epoch.</param>
    public static EquipDecision Equip(bool walkShowsOurs, bool walkFresh, bool probeConfirmed, bool snapshotKnown,
                                      bool slotOccupiedByOther, long cooldownLeftMs, int consecutiveAsks)
    {
        if (probeConfirmed || walkShowsOurs) return new EquipDecision(EquipAction.None) { Drawn = true };
        if (!snapshotKnown || slotOccupiedByOther) return new EquipDecision(EquipAction.None);
        if (consecutiveAsks >= AskCap) return new EquipDecision(EquipAction.GaveUp);
        // The cooldown first: it outlasts the settle time, so a re-walk only ever happens at retry time and always
        // yields a fresh walk (a re-walk is a framework-thread resource-tree read, hundreds of ms on a user's machine).
        if (cooldownLeftMs > 0) return new EquipDecision(EquipAction.RetryAfter, (int)Math.Min(cooldownLeftMs, int.MaxValue));
        // A retry on a walk taken before the last ask could have loaded: look again before asking again.
        if (consecutiveAsks >= 1 && !walkFresh) return new EquipDecision(EquipAction.RewalkFirst);
        return new EquipDecision(EquipAction.Equip);
    }

    /// <summary>
    /// A drawn-check confirmation counts only when it is newer than the slot's last ask, the last observed redraw AND
    /// the latest evidence that the slot's carrier is not drawn (<paramref name="undrawnSeenTick"/>, 0 for none): a
    /// game redraw (a zone change) reverts carriers, and a carrier taken off in place (a Glamourer slot change, no
    /// redraw) leaves the shell's confirmation standing — a user's log showed it vetoing every re-ask of the earring.
    /// </summary>
    public static bool ConfirmationCounts(long confirmedAtTick, long lastAskTick, long lastRedrawTick, long undrawnSeenTick)
        => confirmedAtTick > Math.Max(Math.Max(lastAskTick, lastRedrawTick), undrawnSeenTick);

    /// <summary>
    /// The newest read-time evidence that a slot's carrier is not drawn: a walk that does not show our piece (only once
    /// a walk has happened at all), and the drawn check's last read that saw the published carrier host gone. 0 for none.
    /// </summary>
    public static long UndrawnSeenTick(bool walkShowsOurs, bool snapshotKnown, long walkTick, long hostGoneTick)
        => Math.Max(walkShowsOurs || !snapshotKnown ? 0 : walkTick, hostGoneTick);

    /// <summary>
    /// The carrier slots whose published host model the read does not draw: a published model of the slot's carrier
    /// set ending <c>_{slot}.mdl</c> with no model of that set in the read's slot. Race codes are ignored (an EQDP
    /// fall-through draws another code's file), as in <c>IsOurRingWorn</c>. Only carrier sets count: the player's own
    /// accessories hosting the shell are never judged here.
    /// </summary>
    public static IReadOnlyList<string> UndrawnCarrierHosts(IEnumerable<string> publishedModels,
        IReadOnlyDictionary<string, string> drawnAccessories, IReadOnlyDictionary<string, int> carrierSetBySlot)
    {
        var models = publishedModels as IReadOnlyCollection<string> ?? [.. publishedModels];
        var result = new List<string>();
        foreach (var (slot, set) in carrierSetBySlot)
        {
            var tag = $"a{set:D4}";
            bool published = models.Any(m => m.Contains(tag, StringComparison.OrdinalIgnoreCase)
                                          && m.EndsWith($"_{slot}.mdl", StringComparison.OrdinalIgnoreCase));
            if (!published) continue;
            bool drawn = drawnAccessories.TryGetValue(slot, out var p) && p.Contains(tag, StringComparison.OrdinalIgnoreCase);
            if (!drawn) result.Add(slot);
        }
        return result;
    }

    internal enum CarrierEvidence { None, Walk, DrawnCheck }

    /// <summary>What <see cref="Weigh"/> made of a slot's evidence.</summary>
    /// <param name="WalkShowsOurs">For the Equip decision: the walk shows our piece and no newer read saw the host gone.</param>
    /// <param name="ProbeConfirmed">For the Equip decision: the confirmation counts against every piece of evidence.</param>
    /// <param name="Overridden">Fresher evidence overrode the confirmation or a walk showing our piece.</param>
    /// <param name="By">Which evidence is newest (the one that overrode, when <paramref name="Overridden"/>).</param>
    /// <param name="AtTick">That evidence's read time.</param>
    /// <param name="KeyTick">For log dedup: the overridden confirmation's tick, else the host-gone stamp.</param>
    /// <param name="RewalkFirst">A newer drawn-check read is what beats a walk showing our piece: one read can catch a
    /// passing gap, so walk once more before asking.</param>
    internal readonly record struct CarrierEvidenceView(bool WalkShowsOurs, bool ProbeConfirmed, bool Overridden,
                                                        CarrierEvidence By, long AtTick, long KeyTick, bool RewalkFirst);

    /// <summary>
    /// Weigh one carrier slot's evidence into the two inputs <see cref="Equip"/> takes. Every tick is a read time (the
    /// confirmation's too), so a read taken before another is never counted as newer than it. A walk that does not show
    /// our piece, read after the confirmation, overrides it; so does a drawn-check read that saw the carrier host gone.
    /// A drawn-check read newer than a walk showing our piece beats that walk too (only here, never in the sweep).
    /// </summary>
    /// <param name="confirmationCurrent">The shell confirmation exists and belongs to the shell worn now.</param>
    public static CarrierEvidenceView Weigh(bool walkShowsOurs, bool snapshotKnown, long walkTick, long hostGoneTick,
                                            bool confirmationCurrent, long confirmedAtTick, long lastAskTick, long lastRedrawTick)
    {
        bool stampBeatsWalk = walkShowsOurs && hostGoneTick > walkTick;
        bool effWalk = walkShowsOurs && !stampBeatsWalk;
        // A walk showing our piece is never evidence of absence, even when a newer read beats it.
        long undrawn = UndrawnSeenTick(walkShowsOurs, snapshotKnown, walkTick, hostGoneTick);
        bool baseConf = confirmationCurrent && ConfirmationCounts(confirmedAtTick, lastAskTick, lastRedrawTick, 0);
        bool probe = confirmationCurrent && ConfirmationCounts(confirmedAtTick, lastAskTick, lastRedrawTick, undrawn);
        bool overridden = (baseConf && !probe) || stampBeatsWalk;
        var by = undrawn == 0 ? CarrierEvidence.None
               : hostGoneTick > 0 && hostGoneTick == undrawn ? CarrierEvidence.DrawnCheck
               : CarrierEvidence.Walk;
        return new CarrierEvidenceView(effWalk, probe, overridden, by, undrawn,
                                       baseConf ? confirmedAtTick : hostGoneTick, RewalkFirst: stampBeatsWalk);
    }

    internal enum GlamourerSlotNote { CarrierOff, StillOnNotDrawn, Unreadable, AnotherPiece }

    /// <summary>
    /// What Glamourer holds in a slot whose carrier is not drawn: null is unreadable, our item is "still on", Nothing is
    /// "carrier off", and any other item is noted as another piece (for the log only: a real piece is refused by the guarded write, SlotHeld).
    /// </summary>
    public static GlamourerSlotNote NoteGlamourerSlot(ulong? held, ulong ourItemId)
        => held is not { } h ? GlamourerSlotNote.Unreadable
         : h == ourItemId ? GlamourerSlotNote.StillOnNotDrawn
         : GlamourerItemIds.IsEmpty(h) ? GlamourerSlotNote.CarrierOff
         : GlamourerSlotNote.AnotherPiece;

    internal enum SweepAction { Leave, Remove, ForgetRecord, RemovalInFlight, Unclaimed }

    /// <summary>A whole-build removal is allowed: nothing hosted, or the shell built and went elsewhere; never a failed build.</summary>
    public static bool MayRelease(bool gearWanted, bool shellBuilt) => !(gearWanted && !shellBuilt);

    /// <summary>What to do with a carrier slot this composite does not host on.</summary>
    /// <param name="inUse">The build still hosts on it.</param>
    /// <param name="walkShowsOurs">The held walk shows our model there.</param>
    /// <param name="recorded">Proteus recorded equipping it.</param>
    /// <param name="glamourerSlot">Glamourer's item in the slot; null when unread or unreadable.</param>
    /// <param name="ourItemId">Our carrier item for the slot.</param>
    /// <param name="walkAfterReadShowsOurs">A valid walk taken after that read; null when there is none.</param>
    /// <param name="msSinceOurRemoval">Since Proteus last took its carrier off this slot; null when it has not.</param>
    /// <param name="walkSettledSinceRemoval">The walk was taken more than <see cref="SettleMs"/> after Proteus's last
    /// removal from this slot (true when there was none): an earlier walk can still show the piece we just took off (#163).</param>
    public static SweepAction Sweep(bool inUse, bool walkShowsOurs, bool recorded, ulong? glamourerSlot, ulong ourItemId,
                                    bool? walkAfterReadShowsOurs, long? msSinceOurRemoval, bool walkSettledSinceRemoval = true)
    {
        if (inUse) return SweepAction.Leave;
        if (recorded)
        {
            // The player's own piece is there now, whatever a (possibly stale) walk shows: never take it off (#145).
            if (glamourerSlot is { } g && !GlamourerItemIds.IsEmpty(g) && g != ourItemId) return SweepAction.ForgetRecord;
            if (walkShowsOurs) return SweepAction.Remove;
            if (glamourerSlot is not { } held) return SweepAction.Leave;          // unread or unreadable: keep the record
            if (held == ourItemId) return SweepAction.Remove;                     // undrawn but on: take it off
            if (GlamourerItemIds.IsEmpty(held))
                return walkAfterReadShowsOurs switch
                {
                    false => SweepAction.ForgetRecord,                            // gone, and a later walk agrees
                    true  => SweepAction.Remove,
                    null  => SweepAction.Leave,                                   // a mid-redraw reading: look again
                };
            return SweepAction.ForgetRecord;                                      // the player put their own on
        }
        if (!walkShowsOurs) return SweepAction.Leave;
        if (msSinceOurRemoval is { } since && since >= 0 && since <= RemovalGraceMs) return SweepAction.RemovalInFlight;
        if (!walkSettledSinceRemoval) return SweepAction.RemovalInFlight;
        return SweepAction.Unclaimed;
    }

    /// <summary>An unclaimed carrier is reported only when Glamourer confirms our item is in the slot (#163).</summary>
    public static bool UnclaimedConfirmed(ulong? glamourerSlot, ulong ourItemId) => glamourerSlot == ourItemId;

    // ── Who holds an accessory slot, beyond what the model walk shows (#145, #160) ─────────────────────────────

    /// <summary>
    /// The two readings of the accessory slots: Glamourer's items (by EQDP slot: Ears, Neck, Wrists, RFinger, LFinger) and
    /// the draw object's set ids (by carrier slot). Either is null when it could not be read. With them, the Glasses row
    /// Glamourer reports (0 = none; null when unread).
    /// </summary>
    internal readonly record struct AccessoryHolders(IReadOnlyDictionary<string, ulong?>? Glamourer,
                                                     IReadOnlyDictionary<string, int>? DrawObjectSets, double FrameMs = 0,
                                                     ulong? GlassesRow = null);

    /// <summary>The readings, each in its own try/catch: a failure in one keeps the others (the AC-6 fallback).</summary>
    public static AccessoryHolders ReadHoldersSafely(Func<IReadOnlyDictionary<string, ulong?>?> glamourer,
                                                     Func<IReadOnlyDictionary<string, int>?> drawObject,
                                                     Action<string, Exception>? onError = null,
                                                     Func<ulong?>? glasses = null)
    {
        IReadOnlyDictionary<string, ulong?>? g = null;
        IReadOnlyDictionary<string, int>? d = null;
        try { g = glamourer(); } catch (Exception ex) { onError?.Invoke("Glamourer", ex); }
        try { d = drawObject(); } catch (Exception ex) { onError?.Invoke("draw object", ex); }
        ulong? row = null;
        try { row = glasses?.Invoke(); } catch (Exception ex) { onError?.Invoke("glasses", ex); }
        return new AccessoryHolders(g, d, GlassesRow: row);
    }

    /// <summary>
    /// Whether the glasses slot holds a pair that is not our carrier, a custom one included: never written over (#208).
    /// Unread says nothing, and is not held.
    /// </summary>
    public static bool GlassesHeld(ulong? row, ulong ourRow) => row is { } r && r != 0 && r != ourRow;

    /// <summary>
    /// Whether the facewear slot must not be offered: a pair is worn there that the walk shows no model for (still
    /// loading, or drawing none). One with a model is hosted on instead, as ever.
    /// </summary>
    public static bool GlassesUnseenHeld(ulong? row, ulong ourRow, bool metKnown, bool anyMetWorn)
        => metKnown && !anyMetWorn && GlassesHeld(row, ourRow);

    /// <summary>
    /// Whether a real piece (not empty, not an Emperor's New piece) is in a carrier slot: Glamourer decides when it can be
    /// read; else the draw object (a set that is neither 0 nor 53); else unknown (null). Glamourer wins over a draw object
    /// that still names the old set after a Nothing or carrier equip.
    /// </summary>
    public static bool? HeldReal(string slot, AccessoryHolders? holders, Func<ulong, bool> isEmperorItem)
    {
        if (holders is not { } h) return null;
        if (h.Glamourer != null && EqdpOf(slot) is { } eqdp && h.Glamourer.TryGetValue(eqdp, out var item) && item is { } id)
            return !GlamourerItemIds.IsEmpty(id) && !isEmperorItem(id);
        if (h.DrawObjectSets != null)
            return h.DrawObjectSets.TryGetValue(slot, out var set) && set > 0 && set != EmperorSet;
        return null;
    }

    private const int EmperorSet = 53;

    /// <summary>The EQDP (Glamourer) slot name of a carrier slot.</summary>
    internal static string? EqdpOf(string slot) => slot switch
    {
        "ear" => "Ears", "nek" => "Neck", "wrs" => "Wrists", "rir" => "RFinger", "ril" => "LFinger", _ => null,
    };

    /// <summary>
    /// The fingerprinted outcome: slots holding a real piece the walk shows no model for (or only an Emperor's New
    /// model for, a stale walk). Null when every reading is unknown (the fingerprint writes "?").
    /// </summary>
    public static IReadOnlySet<string>? UnseenHeld(IReadOnlyDictionary<string, bool?>? held,
                                                   IReadOnlyDictionary<string, string>? walk,
                                                   Func<string, bool> isEmperorModel)
    {
        if (held == null || held.Count == 0 || held.Values.All(v => v == null)) return null;
        var unseen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (slot, h) in held)
        {
            if (h != true) continue;
            var walked = walk != null && walk.TryGetValue(slot, out var p) ? p : null;
            if (walked == null || isEmperorModel(walked)) unseen.Add(slot);
        }
        return unseen;
    }

    /// <summary>
    /// One recomposite per (slot, held item) after the equip guard refuses a held slot: a gate that can't read the holders
    /// would otherwise let every reconcile trigger again. Reset when the gate reads that slot again.
    /// </summary>
    internal sealed class HeldRecomposeLatch
    {
        private readonly Dictionary<string, string> claimed = new(StringComparer.OrdinalIgnoreCase);

        public bool TryClaim(string slot, string heldKey)
        {
            lock (claimed)
            {
                if (claimed.TryGetValue(slot, out var k) && k == heldKey) return false;
                claimed[slot] = heldKey;
                return true;
            }
        }

        public void ResetSlot(string slot)
        {
            lock (claimed) claimed.Remove(slot);
        }
    }

    /// <summary>
    /// A post-read walk counts only if it is a real walk: the same rule <c>ApplyEquippedModels</c> uses — null, empty, or
    /// with no body-slot model is a mid-redraw teardown and says nothing.
    /// </summary>
    public static bool IsValidWalk(IReadOnlyCollection<string>? models, Func<IReadOnlyCollection<string>, bool> hasBodySlotModel)
        => models is { Count: > 0 } m && hasBodySlotModel(m);

    // ── The invisible-glasses carrier ────────────────────────────────────────────────────────────────
    // Unlike the Emperor's New pieces, the facewear carrier (Gold Eyepatch, Right) has a visible model of its own: worn
    // without our redirect it shows its real gold frames. So it is worn only while the shell is published on it AND
    // Penumbra serves that redirect, and comes off whenever the shell is not on it, failed builds included.

    /// <summary>Between polls for our facewear redirect to go live before an equip.</summary>
    internal const int GlassesLivePollMs = 500;

    /// <summary>Polls per host decision before giving up on the live check (a later reconcile may still equip).</summary>
    internal const int GlassesLivePollCap = 6;

    internal enum GlassesAction { None, Equip, RetryAfter, Remove, Unclaimed, RemovalInFlight, Rest, StopPolling, Rehost }

    /// <param name="RetryMs">For <see cref="GlassesAction.RetryAfter"/>: when to look again.</param>
    /// <param name="ChargeCooldown">A removal that can oscillate with an equip: charge the inject cooldown.</param>
    /// <param name="FailureRemoval">Taken off because the build failed (counted toward <see cref="GlassesChurn"/>).</param>
    /// <param name="LivePoll">A retry waiting for the redirect to go live (counted toward <see cref="GlassesLivePollCap"/>).</param>
    internal readonly record struct GlassesDecision(GlassesAction Action, int RetryMs = 0, bool ChargeCooldown = false,
                                                    bool FailureRemoval = false, bool LivePoll = false);

    /// <summary>What to do with the invisible-glasses carrier after a composite (or on a redraw or retry).</summary>
    /// <param name="featureOn">The invisible-glasses option is on.</param>
    /// <param name="gearWanted">Gear overlays or content want a host.</param>
    /// <param name="shellBuilt">A shell was built this composite.</param>
    /// <param name="publishedOnFacewear">Its model was PUBLISHED on a facewear "_met" path (a failed write does not count).</param>
    /// <param name="facewearWriteFailed">The facewear host's model could not be written (#91).</param>
    /// <param name="recorded">Proteus recorded equipping the carrier.</param>
    /// <param name="ourModelDrawn">The walk shows the carrier's model set drawn.</param>
    /// <param name="metKnown">A walk has populated the facewear list at all.</param>
    /// <param name="anyMetWorn">Some facewear is drawn (ours or another).</param>
    /// <param name="cooldownLeftMs">The inject cooldown still to run.</param>
    /// <param name="msSinceOurRemoval">Since Proteus last took the carrier off; null when it has not.</param>
    /// <param name="resting">Too many failure removals lately (<see cref="GlassesChurn"/>): no equip.</param>
    /// <param name="redirectLive">Penumbra resolves the carrier's model to our file. Called only on the would-equip path.</param>
    /// <param name="livePolls">Live polls already made this host decision.</param>
    public static GlassesDecision Glasses(bool featureOn, bool gearWanted, bool shellBuilt, bool publishedOnFacewear,
                                          bool facewearWriteFailed, bool recorded, bool ourModelDrawn, bool metKnown,
                                          bool anyMetWorn, long cooldownLeftMs, long? msSinceOurRemoval, bool resting,
                                          Func<bool> redirectLive, int livePolls)
    {
        if (featureOn && shellBuilt && publishedOnFacewear)
        {
            if (!metKnown || anyMetWorn) return new GlassesDecision(GlassesAction.None);
            if (resting) return new GlassesDecision(GlassesAction.Rest);
            if (cooldownLeftMs > 0)
                return new GlassesDecision(GlassesAction.RetryAfter, (int)Math.Min(cooldownLeftMs, int.MaxValue));
            // Equip only into a live redirect: equipped early, the game loads the carrier's own model (the gold frames)
            // and, with auto redraw off, nothing redraws it afterwards. Stopping the polls never stops a later equip.
            if (redirectLive()) return new GlassesDecision(GlassesAction.Equip);
            return livePolls < GlassesLivePollCap
                ? new GlassesDecision(GlassesAction.RetryAfter, GlassesLivePollMs, LivePoll: true)
                : new GlassesDecision(GlassesAction.StopPolling);
        }

        if (!ourModelDrawn) return new GlassesDecision(GlassesAction.None);
        if (!recorded)
            return msSinceOurRemoval is { } since && since >= 0 && since <= RemovalGraceMs
                ? new GlassesDecision(GlassesAction.RemovalInFlight)
                : new GlassesDecision(GlassesAction.Unclaimed);
        bool wanted = featureOn && gearWanted;
        return new GlassesDecision(GlassesAction.Remove, ChargeCooldown: wanted,
                                   FailureRemoval: wanted && (!shellBuilt || facewearWriteFailed));
    }

    /// <summary>
    /// A reconcile that acts on the LAST host decision (redraw hook, retry, grace re-check, the gate's skip path) and
    /// has just taken the pair over must not trust a decision made while the pair was unowned: that decision put the
    /// shell elsewhere only because the facewear slot was not offered. When the slot could host, recomposite onto it
    /// (<see cref="GlassesAction.Rehost"/>) rather than take off a pair the shell would have used.
    /// </summary>
    public static GlassesDecision GlassesAfterAdoption(GlassesDecision d, bool adoptedNow, bool featureOn, bool gearWanted,
                                                       bool shellBuilt, bool resting, bool facewearWriteFailed)
        => adoptedNow && d.Action == GlassesAction.Remove && featureOn && gearWanted && shellBuilt && !resting
           && !facewearWriteFailed
            ? new GlassesDecision(GlassesAction.Rehost)
            : d;

    /// <summary>
    /// The take-over memo's key: a "not ours" verdict holds until the record, the facewear walk or a Glamourer state
    /// change Proteus did not cause moves it.
    /// </summary>
    public static string GlassesAdoptKey(int generation, IReadOnlyList<string>? metWalk, long foreignChanges)
        => $"{generation}|{(metWalk == null ? "?" : string.Join(",", metWalk))}|{foreignChanges}";

    /// <summary>
    /// Our recorded pair is drawn at <paramref name="ourWalkedMetPath"/> but the newest published manifest has no redirect
    /// for that exact path, so the game draws the carrier's own model.
    /// </summary>
    public static bool GlassesRedirectGap(string? ourWalkedMetPath, Func<string, string?> publishedTarget)
        => ourWalkedMetPath != null && publishedTarget(ourWalkedMetPath) == null;

    /// <summary>The gap Warning's dedup key: once per path and published manifest.</summary>
    public static string GlassesGapLogKey(string path, long publishSeq) => $"{path}|{publishSeq}";

    /// <summary>
    /// A walk taken while the character reloads can miss our pair that is still on. With our record standing and the
    /// shell NOT on the facewear slot, the walk not showing ours is not evidence: Glamourer decides.
    /// </summary>
    public static bool GlassesWalkMayMissOurs(bool recorded, bool hostedOnFacewearNow, bool walkShowsOurs)
        => recorded && !hostedOnFacewearNow && !walkShowsOurs;

    /// <summary>Glamourer reports our own carrier row while our record stands (re-checked after the read).</summary>
    public static bool GlassesConfirmedOurs(bool recordedAfterRead, ulong? wornRow, ulong ourItemId)
        => recordedAfterRead && wornRow is { } worn && worn == ourItemId;

    /// <summary>How long after our own removal a walk showing our set may be that removal's stale reading.</summary>
    internal const int GlassesRewalkWindowMs = 300_000;

    /// <summary>
    /// Re-walk before believing a walk that shows our carrier's set with no record: Proteus took its own pair off
    /// within <see cref="GlassesRewalkWindowMs"/> and has not re-walked for that removal yet. Once per removal, so a
    /// player who really wears a pair on that set costs one extra walk, not one per composite.
    /// </summary>
    /// <param name="removedAtTick">When Proteus last took its pair off (0 = never).</param>
    /// <param name="rewalkedForTick">The removal stamp a re-walk was already made for.</param>
    public static bool GlassesRewalkDue(bool recorded, bool walkShowsOurs, long removedAtTick, long rewalkedForTick, long nowTick)
    {
        if (recorded || !walkShowsOurs || removedAtTick == 0 || removedAtTick == rewalkedForTick) return false;
        long since = unchecked(nowTick - removedAtTick);
        return since >= 0 && since < GlassesRewalkWindowMs;
    }

    /// <summary>Penumbra resolves the carrier's model to our file (both canonicalised by the caller).</summary>
    public static bool GlassesRedirectLive(string? expectedCanonical, string? resolvedCanonical)
        => expectedCanonical != null && resolvedCanonical != null
           && string.Equals(expectedCanonical, resolvedCanonical, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Failure removals of the invisible-glasses carrier. A build that alternates between failing and succeeding would take
/// the pair off and put it back every few seconds; after <see cref="Cap"/> failure removals within <see cref="WindowMs"/>
/// the carrier RESTS (stays off, and the shell is offered other hosts) until the window has passed since the last one
/// or a facewear shell is confirmed drawn. The resting state is always "carrier off", never a visible eyepatch.
/// </summary>
internal sealed class GlassesChurn
{
    internal const int Cap = 2;
    internal const int WindowMs = 60_000;

    private readonly object sync = new();
    private readonly Queue<long> removals = new();
    private long restUntil = long.MinValue;

    /// <summary>Count a failure removal. True when this one starts a rest.</summary>
    public bool NoteFailureRemoval(long nowTick)
    {
        lock (sync)
        {
            while (removals.Count > 0 && nowTick - removals.Peek() >= WindowMs) removals.Dequeue();
            removals.Enqueue(nowTick);
            if (removals.Count < Cap || nowTick < restUntil) return false;
            removals.Clear();               // the rest answers these; the next rest needs Cap new failures
            restUntil = nowTick + WindowMs;
            return true;
        }
    }

    /// <summary>
    /// A facewear shell was confirmed drawn: an active rest ends. The failure removals stay counted for their window,
    /// since a build that alternates failing and succeeding confirms a draw between every two failures (QA: the
    /// count was cleared each time and rest never started, 7 carrier writes in 60 s).
    /// </summary>
    public void NoteConfirmedOnFacewear()
    {
        lock (sync) restUntil = long.MinValue;
    }

    public bool Resting(long nowTick)
    {
        lock (sync) return nowTick < restUntil;
    }

    public long RestEndsAt
    {
        get { lock (sync) return restUntil; }
    }
}

/// <summary>
/// Remembers the last "not ours" take-over verdict, so a player steadily wearing another row on the carrier's model set
/// costs one Glamourer read, not one per redraw.
/// </summary>
internal sealed class GlassesAdoptMemo
{
    private volatile string? notOursKey;

    /// <summary>A Glamourer read is due unless this exact key was last judged "not ours".</summary>
    public bool ReadDue(string key) => !string.Equals(notOursKey, key, StringComparison.Ordinal);

    public void NoteNotOurs(string key) => notOursKey = key;
}

/// <summary>
/// Bounds take-overs of a stray carrier: something that keeps putting the eyepatch back (a design re-applied on every
/// redraw) would otherwise drive take-over → removal → put back forever. <see cref="Cap"/> take-overs in a row with
/// no foreign Glamourer change between them LATCH it: no more until Glamourer's state changes for a reason other than
/// Proteus, or Proteus equips its own pair (<see cref="Reset"/>). Deliberately not a time window — one re-arms on time
/// alone, so a loop would flicker <see cref="Cap"/> times per window forever.
/// </summary>
internal sealed class GlassesAdoptBudget
{
    internal const int Cap = 3;

    private readonly object sync = new();
    private long runForeign = long.MinValue;
    private int run;

    /// <summary>Latched: <see cref="Cap"/> take-overs already made with the foreign-change count unmoved. Consumes nothing.</summary>
    public bool Exhausted(long foreignChanges)
    {
        lock (sync) return runForeign == foreignChanges && run >= Cap;
    }

    /// <summary>Count a take-over if the latch allows it; a moved foreign-change count starts a new run.</summary>
    public bool TryTake(long foreignChanges)
    {
        lock (sync)
        {
            if (runForeign != foreignChanges) { runForeign = foreignChanges; run = 0; }
            if (run >= Cap) return false;
            run++;
            return true;
        }
    }

    /// <summary>Proteus equipped its own pair: whatever came before is settled.</summary>
    public void Reset()
    {
        lock (sync) { runForeign = long.MinValue; run = 0; }
    }
}

/// <summary>Consecutive asks per carrier slot, counted atomically: two reconciles can run at once.</summary>
internal sealed class CarrierAskCounter
{
    private sealed class Entry { public long Epoch; public int Count; public long LastAskTick; }
    private readonly ConcurrentDictionary<string, Entry> slots = new(StringComparer.OrdinalIgnoreCase);

    private Entry For(string slot) => slots.GetOrAdd(slot, _ => new Entry());

    /// <summary>Count an ask if the cap allows it; a new epoch starts the count again. Atomic per slot.</summary>
    public bool TryBeginAsk(string slot, long epoch, int cap, long nowTick)
    {
        var e = For(slot);
        lock (e)
        {
            if (e.Epoch != epoch) { e.Epoch = epoch; e.Count = 0; }
            if (e.Count >= cap) return false;
            e.Count++;
            e.LastAskTick = nowTick;
            return true;
        }
    }

    public int Count(string slot, long epoch)
    {
        var e = For(slot);
        lock (e) return e.Epoch == epoch ? e.Count : 0;
    }

    /// <summary>The tick of the slot's last ask; 0 when never asked.</summary>
    public long LastAskTick(string slot)
    {
        var e = For(slot);
        lock (e) return e.LastAskTick;
    }

    /// <summary>The ask never reached the player (the write failed): it does not count against the cap.</summary>
    public void Undo(string slot)
    {
        var e = For(slot);
        lock (e) if (e.Count > 0) e.Count--;
    }

    /// <summary>The slot was seen drawn.</summary>
    public void Reset(string slot)
    {
        var e = For(slot);
        lock (e) e.Count = 0;
    }
}

/// <summary>An inject cooldown per carrier slot, so taking one host's carrier off never delays the next host's.</summary>
internal sealed class CarrierCooldowns
{
    private readonly ConcurrentDictionary<string, long> ticks = new(StringComparer.OrdinalIgnoreCase);

    public void Charge(string slot, long nowTick) => ticks[slot] = nowTick;

    public long LeftMs(string slot, long nowTick, int windowMs)
    {
        if (!ticks.TryGetValue(slot, out var at)) return 0;
        var since = unchecked(nowTick - at);
        return since < 0 || since > windowMs ? 0 : windowMs - since;
    }
}

/// <summary>
/// One pending retry for all carriers, coalesced to the EARLIEST deadline asked for (per-slot cooldowns end at
/// different times). An earlier request re-arms; a later one is absorbed; a superseded timer fires as a no-op.
/// </summary>
internal sealed class CoalescingRetry
{
    private readonly object sync = new();
    private long deadline = long.MaxValue;
    private int generation;
    private readonly HashSet<string> slots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ask for a retry at <paramref name="atTick"/>. True (with the generation to arm) when a timer must be armed.</summary>
    public bool Request(string slot, long atTick, out int armGeneration)
    {
        lock (sync)
        {
            slots.Add(slot);
            if (atTick >= deadline) { armGeneration = generation; return false; }
            deadline = atTick;
            armGeneration = ++generation;
            return true;
        }
    }

    /// <summary>A timer fired. True when it is the current one; the pending state is cleared then.</summary>
    public bool Fire(int armGeneration, out IReadOnlyCollection<string> firedSlots)
    {
        lock (sync)
        {
            if (armGeneration != generation || deadline == long.MaxValue) { firedSlots = []; return false; }
            firedSlots = [.. slots];
            slots.Clear();
            deadline = long.MaxValue;
            return true;
        }
    }

    public bool PendingFor(string slot)
    {
        lock (sync) return deadline != long.MaxValue && slots.Contains(slot);
    }

    public long Deadline { get { lock (sync) return deadline; } }
}

/// <summary>
/// The drawn check's own re-check for a shell whose carrier host is not drawn, now that no echo composite re-checks it.
/// Timed from the slot's last ask; the deferral is decided before any warning, so a retry still owed or still loading
/// never reads as a failure.
/// </summary>
internal static class ShellRecheck
{
    internal enum Verdict { Done, Schedule, Warn, Info }

    /// <summary>How long until the slot's last ask has had its cooldown and settle time.</summary>
    public static long DelayMs(long nowTick, long lastAskTick, int cooldownMs, int settleMs)
        => Math.Max(0, lastAskTick + cooldownMs + settleMs - nowTick);

    /// <summary>
    /// When to run the next re-check after a deferral. A pending retry asks only after it fires AND, on a stale walk,
    /// re-walks the character (hundreds of ms on a slow machine), so its ask lands after the deadline: wait a full
    /// cooldown + settle past the deadline plus one more settle of margin. A retry owed but not pending: at least a
    /// full cooldown + settle from now. Otherwise from the slot's last ask.
    /// </summary>
    public static long NextDelayMs(long nowTick, long lastAskTick, long retryDeadlineTick, bool retryOwedNotPending,
                                   int cooldownMs, int settleMs)
    {
        long delay = DelayMs(nowTick, lastAskTick, cooldownMs, settleMs);
        if (retryDeadlineTick != long.MaxValue)
            delay = Math.Max(delay, retryDeadlineTick - nowTick + cooldownMs + settleMs + settleMs);
        if (retryOwedNotPending) delay = Math.Max(delay, cooldownMs + settleMs);
        return delay;
    }

    /// <param name="recheck">1 for the first re-check, 2 for the second (the last).</param>
    public static Verdict Next(int recheck, long msSinceSlotLastAsk, bool retryPendingForSlot, bool asksBelowCap,
                               bool hostGone, int cooldownMs, int settleMs)
    {
        if (!hostGone) return Verdict.Done;
        bool defer = msSinceSlotLastAsk < cooldownMs + settleMs || retryPendingForSlot || asksBelowCap;
        if (defer) return recheck <= 1 ? Verdict.Schedule : Verdict.Info;
        return Verdict.Warn;
    }
}
