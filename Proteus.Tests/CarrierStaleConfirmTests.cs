using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using static Proteus.Services.CarrierDecisions;

namespace Proteus.Tests;

/// <summary>
/// A stale "shell confirmed drawn" no longer stops Proteus from putting a carrier back. A user's log (build 1512, a
/// Viera) showed the drawn check asking twice for the earring carrier and nothing following: the shell had been
/// confirmed drawn earlier, the carrier came off without a full redraw, and that old confirmation vetoed every ask.
/// </summary>
public class CarrierStaleConfirmTests
{
    private const string EarHost = "chara/accessory/a0053/model/c1801a0053_ear.mdl";
    private const string GlassesHost = "chara/equipment/e5521/model/c0201e5521_met.mdl";

    private static readonly IReadOnlyDictionary<string, int> AllSets =
        InvisibleRing.CarrierSlots.ToDictionary(c => c.Slot, _ => InvisibleRing.EmperorSetId);

    /// <summary>The log's walk: a necklace and a bracelet of the player's, nothing in the ears.</summary>
    private static readonly Dictionary<string, string> LogWalk = new()
    {
        ["nek"] = "chara/accessory/a0142/model/c0201a0142_nek.mdl",
        ["wrs"] = "chara/accessory/a0088/model/c0201a0088_wrs.mdl",
    };

    private static EquipDecision Ask(CarrierEvidenceView ev, bool walkFresh = true, bool occupied = false,
                                     long cooldownLeft = 0, int asks = 0)
        => Equip(ev.WalkShowsOurs, walkFresh, ev.ProbeConfirmed, snapshotKnown: true, occupied, cooldownLeft, asks);

    // Weigh(walkShowsOurs, snapshotKnown, walkTick, hostGoneTick, confirmationCurrent, confirmedAt, lastAsk, lastRedraw)

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-1")]
    public void WalkReadAfterConfirmationWithoutOurPieceOverridesIt()
    {
        var ev = Weigh(false, true, walkTick: 500, hostGoneTick: 0, true, confirmedAtTick: 300, lastAskTick: 100, lastRedrawTick: 0);
        Assert.False(ev.ProbeConfirmed);
        Assert.True(ev.Overridden);
        Assert.Equal(CarrierEvidence.Walk, ev.By);
        Assert.Equal(500, ev.AtTick);
        Assert.Equal(EquipAction.Equip, Ask(ev).Action);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-2")]
    public void DrawnCheckReadWithHostGoneOverridesIt()
    {
        Assert.Equal(["ear"], UndrawnCarrierHosts([EarHost, GlassesHost], LogWalk, AllSets));
        var ev = Weigh(false, true, walkTick: 250, hostGoneTick: 400, true, confirmedAtTick: 300, lastAskTick: 100, lastRedrawTick: 0);
        Assert.Equal(CarrierEvidence.DrawnCheck, ev.By);
        Assert.True(ev.Overridden);
        Assert.Equal(EquipAction.Equip, Ask(ev).Action);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-2")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-12")]
    public void DrawnCheckStampAloneOverridesWhenTheWalkIsOld()
    {
        // The walk (250) is older than the confirmation (300) — on its own it would not override — the stamp (400) does.
        Assert.True(Weigh(false, true, 250, 0, true, 300, 100, 0).ProbeConfirmed);
        Assert.False(Weigh(false, true, 250, 400, true, 300, 100, 0).ProbeConfirmed);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-2")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-17")]
    public void NewerHostGoneBeatsAWalkShowingOursAfterARewalk()
    {
        var ev = Weigh(true, true, walkTick: 200, hostGoneTick: 400, false, 0, lastAskTick: 100, lastRedrawTick: 0);
        Assert.False(ev.WalkShowsOurs);
        Assert.True(ev.Overridden);
        Assert.Equal(CarrierEvidence.DrawnCheck, ev.By);
        // One read can catch a passing gap: walk again before believing it over a walk that shows our piece.
        Assert.True(ev.RewalkFirst);
        Assert.Equal(EquipAction.Equip, Ask(ev).Action);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-18")]
    public void WalkShowingOursNewerThanTheStampStands()
    {
        var ev = Weigh(true, true, walkTick: 500, hostGoneTick: 400, false, 0, 100, 0);
        Assert.True(ev.WalkShowsOurs);
        Assert.False(ev.Overridden);
        Assert.False(ev.RewalkFirst);
        var d = Ask(ev);
        Assert.Equal(EquipAction.None, d.Action);
        Assert.True(d.Drawn);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-24")]
    public void RewalkShowingOursEndsDrawn()
    {
        var ev = Weigh(true, true, walkTick: 600, hostGoneTick: 400, false, 0, 100, 0);
        Assert.True(ev.WalkShowsOurs);
        Assert.False(ev.Overridden);
        Assert.False(ev.RewalkFirst);
        Assert.True(Ask(ev).Drawn);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-25")]
    public void RewalkStillLackingOursAsks()
    {
        var ev = Weigh(false, true, walkTick: 600, hostGoneTick: 400, true, 300, 100, 0);
        Assert.False(ev.RewalkFirst);
        Assert.False(ev.ProbeConfirmed);
        Assert.Equal(EquipAction.Equip, Ask(ev).Action);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-27")]
    public void ConfirmationOverriddenByTheWalkNeedsNoRewalk()
    {
        Assert.False(Weigh(false, true, 500, 0, true, 300, 100, 0).RewalkFirst);
        foreach (var stamp in new long[] { 0, 100, 400, 900 })
            Assert.False(Weigh(false, true, 500, stamp, true, 300, 100, 0).RewalkFirst);
        // Ours in the walk, a newer stamp, and a confirmation the stamp also overrides: the stamp beats both, re-walk first.
        Assert.True(Weigh(true, true, 200, 400, true, 300, 100, 0).RewalkFirst);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-3")]
    public void EveryCarrierSlotIsJudged()
    {
        Assert.Equal(["rir", "ril", "wrs", "nek", "ear"], InvisibleRing.CarrierSlots.Select(c => c.Slot));
        foreach (var (slot, _, _) in InvisibleRing.CarrierSlots)
        {
            var host = $"chara/accessory/a0053/model/c0201a0053_{slot}.mdl";
            Assert.Equal([slot], UndrawnCarrierHosts([host], new Dictionary<string, string>(), AllSets));
            var drawn = new Dictionary<string, string> { [slot] = host };
            Assert.Empty(UndrawnCarrierHosts([host], drawn, AllSets));
        }
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-3")]
    public void PerSlotSetIsUsed()
    {
        var sets = new Dictionary<string, int> { ["ear"] = 77 };
        // The ear's carrier is set 77 here, so a published a0053 ear host is not a carrier host.
        Assert.Empty(UndrawnCarrierHosts([EarHost], new Dictionary<string, string>(), sets));
        // A slot missing from the map is never judged.
        Assert.Empty(UndrawnCarrierHosts(["chara/accessory/a0053/model/c0201a0053_rir.mdl"], new Dictionary<string, string>(), sets));
        Assert.Equal(["ear"], UndrawnCarrierHosts(["chara/accessory/a0077/model/c1801a0077_ear.mdl"],
                                                  new Dictionary<string, string>(), sets));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-4")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-11")]
    public void OverrideKeepsTheBounds()
    {
        var ev = Weigh(false, true, 500, 0, true, 300, 100, 0);
        Assert.True(ev.Overridden);
        // The first ask after an override goes out on the held walk: the newer evidence is the fresh evidence.
        Assert.Equal(EquipAction.Equip, Ask(ev, walkFresh: false, asks: 0).Action);
        Assert.Equal(EquipAction.RewalkFirst, Ask(ev, walkFresh: false, asks: 1).Action);
        Assert.Equal(EquipAction.GaveUp, Ask(ev, asks: AskCap).Action);
        var cooling = Ask(ev, cooldownLeft: 1200);
        Assert.Equal(EquipAction.RetryAfter, cooling.Action);
        Assert.Equal(1200, cooling.RetryMs);
        Assert.Equal(2, AskCap);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-5")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-1")]
    public void ConfirmationNewerThanTheWalkStillWins()
    {
        var ev = Weigh(false, true, walkTick: 250, hostGoneTick: 0, true, confirmedAtTick: 300, lastAskTick: 100, lastRedrawTick: 0);
        Assert.True(ev.ProbeConfirmed);
        Assert.False(ev.Overridden);
        Assert.Equal(EquipAction.None, Ask(ev).Action);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-5")]
    public void NoConfirmationNoOverride()
    {
        // Without a current confirmation there is nothing to override: an empty walk asks as it always did.
        var ev = Weigh(false, true, 500, 0, false, 300, 100, 0);
        Assert.False(ev.ProbeConfirmed);
        Assert.False(ev.Overridden);
        Assert.Equal(EquipAction.Equip, Ask(ev).Action);
        // A stale confirmation (a redraw after it) is not overridden either: it already does not count.
        Assert.False(Weigh(false, true, 500, 0, true, 300, 100, 400).Overridden);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-2")]
    public void WalkShowingOursIsNoEvidence() => Assert.Equal(0, UndrawnSeenTick(true, true, 500, 0));

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-3")]
    public void UnknownSnapshotIsNoEvidence()
    {
        Assert.Equal(0, UndrawnSeenTick(false, false, 500, 0));
        var ev = Weigh(false, false, 500, 0, true, 300, 100, 0);
        Assert.True(ev.ProbeConfirmed);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-4")]
    public void ConfirmationAfterALoadingReadCounts() => Assert.True(ConfirmationCounts(400, 100, 0, 350));

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-5")]
    public void EqualTicksDoNotCount() => Assert.False(ConfirmationCounts(300, 100, 0, 300));

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-6")]
    public void OtherRaceCodeOfTheCarrierIsDrawn()
    {
        var drawn = new Dictionary<string, string> { ["ear"] = "chara/accessory/a0053/model/c0201a0053_ear.mdl" };
        Assert.Empty(UndrawnCarrierHosts([EarHost], drawn, AllSets));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-7")]
    public void NonCarrierHostsAreNeverStamped()
        => Assert.Empty(UndrawnCarrierHosts(
            ["chara/accessory/a0088/model/c0201a0088_wrs.mdl", "chara/accessory/a0142/model/c0201a0142_nek.mdl", GlassesHost],
            new Dictionary<string, string>(), AllSets));

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-10")]
    public void PlayersPieceAfterConfirmationIsNotEquippedOver()
    {
        var ev = Weigh(false, true, 500, 0, true, 300, 100, 0);
        Assert.True(ev.Overridden);
        var d = Ask(ev, occupied: true);
        Assert.Equal(EquipAction.None, d.Action);
        Assert.False(d.Drawn);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-8")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-19")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-20")]
    public void GlamourerSlotNoteTellsOffFromOnButUndrawn()
    {
        const ulong carrier = 9293, earsNothing = 4294967158;
        Assert.Equal(GlamourerSlotNote.StillOnNotDrawn, NoteGlamourerSlot(carrier, carrier));
        Assert.Equal(GlamourerSlotNote.CarrierOff, NoteGlamourerSlot(earsNothing, carrier));
        Assert.Equal(GlamourerSlotNote.Unreadable, NoteGlamourerSlot(null, carrier));
        Assert.Equal(GlamourerSlotNote.CarrierOff, NoteGlamourerSlot(0, carrier));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-10")]
    public void OtherGlamourerItemIsNotedAsAnotherPiece()
    {
        // Another item in Glamourer is not "carrier off" (the guarded write refuses a real piece; this only labels the log).
        Assert.Equal(GlamourerSlotNote.AnotherPiece, NoteGlamourerSlot(4200, 9293));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-8")]
    public void OverrideReportsItsEvidenceAndKey()
    {
        var byWalk = Weigh(false, true, 500, 0, true, 300, 100, 0);
        Assert.Equal((CarrierEvidence.Walk, 300L), (byWalk.By, byWalk.KeyTick));
        var byRead = Weigh(true, true, 200, 400, false, 0, 100, 0);
        Assert.Equal((CarrierEvidence.DrawnCheck, 400L), (byRead.By, byRead.KeyTick));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-21")]
    public void TugOfWarIsBoundedPerHostDecisionOnly()
    {
        // Today's behaviour, which the deferred churn-cap task will change: a new host decision starts the count again.
        var ev = Weigh(false, true, 500, 0, true, 300, 100, 0);
        Assert.Equal(EquipAction.GaveUp, Ask(ev, asks: AskCap).Action);
        Assert.Equal(EquipAction.Equip, Ask(ev, asks: 0).Action);
    }
}
