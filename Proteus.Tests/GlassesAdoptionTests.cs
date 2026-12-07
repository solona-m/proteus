using System;
using System.Collections.Generic;
using Proteus.Services;
using Xunit;
using static Proteus.Services.CarrierDecisions;

namespace Proteus.Tests;

/// <summary>
/// Taking over a stray invisible-glasses carrier: a Glamourer design or automation saved while Proteus had its Gold
/// Eyepatch (Right) on puts it back with no record, and left alone it shows its real frames. While the option is on,
/// exactly the carrier's row is taken over; nothing else ever is. Pure decisions only — the wiring is
/// <see cref="GlassesAdoptionWiringTests"/>.
/// </summary>
public sealed class GlassesAdoptionTests
{
    private const ulong Ours = 30_517;
    private const ulong Sibling = 4242;

    private static GlassesDecision Decide(bool featureOn = true, bool gearWanted = true, bool shellBuilt = true,
                                          bool published = true, bool writeFailed = false, bool recorded = true,
                                          bool drawn = true, bool metKnown = true, bool anyMetWorn = true,
                                          long? sinceRemoval = null, bool resting = false)
        => Glasses(featureOn, gearWanted, shellBuilt, published, writeFailed, recorded, drawn, metKnown, anyMetWorn,
                   0, sinceRemoval, resting, () => true, 0);

    private static GlassesRecord.Adoption Evaluate(bool featureOn = true, bool recorded = false, bool drawn = true,
                                                   long? sinceRemoval = null, ulong? worn = Ours, ulong ours = Ours)
        => GlassesRecord.EvaluateAdoption(featureOn, recorded, drawn, sinceRemoval, worn, ours);

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-1")]
    public void OurExactRowIsAdoptedWhenTheOptionIsOn() // [AC-glasses-adopt-carrier-1]
        => Assert.Equal(GlassesRecord.Adoption.Adopt, Evaluate());

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-1")]
    public void AnAdoptedPairHostedOnFacewearIsTheSteadyState() // [AC-glasses-adopt-carrier-1]
        => Assert.Equal(GlassesAction.None, Decide(recorded: true, drawn: true, published: true, anyMetWorn: true).Action);

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-2")]
    public void AnAdoptedPairWithNothingToHostComesOff() // [AC-glasses-adopt-carrier-2]
    {
        var noGear = Decide(gearWanted: false, shellBuilt: false, published: false);
        Assert.Equal(GlassesAction.Remove, noGear.Action);
        Assert.False(noGear.ChargeCooldown);
        Assert.False(noGear.FailureRemoval);

        // The empty-manifest path's call: nothing wanted, nothing built, nothing published.
        Assert.Equal(GlassesAction.Remove, Decide(gearWanted: false, shellBuilt: false, published: false,
                                                  recorded: true, drawn: true).Action);
    }

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-3")]
    public void SiblingRowsAndOtherGlassesAreNotOurs() // [AC-glasses-adopt-carrier-3]
    {
        Assert.Equal(GlassesRecord.Adoption.NotOurs, Evaluate(worn: Sibling));
        Assert.Equal(GlassesRecord.Adoption.NotOurs, Evaluate(worn: 0));
    }

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-3")]
    public void WithoutAdoptionTheOldDecisionStands() // [AC-glasses-adopt-carrier-3]
    {
        foreach (bool built in new[] { false, true })
        foreach (bool published in new[] { false, true })
        foreach (bool gear in new[] { false, true })
        {
            if (published && built) continue;   // the hosted branch is the Equip path, not about an unowned pair
            var a = Decide(gearWanted: gear, shellBuilt: built, published: published, recorded: false, drawn: true).Action;
            Assert.NotEqual(GlassesAction.Remove, a);
            Assert.NotEqual(GlassesAction.Equip, a);
        }
    }

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-4")]
    public void OptionOffNeverAdopts() // [AC-glasses-adopt-carrier-4]
    {
        foreach (bool drawn in new[] { false, true })
        foreach (long? since in new long?[] { null, 800, CarrierDecisions.RemovalGraceMs + 1 })
        {
            Assert.False(GlassesRecord.MayAdopt(false, false, drawn, since));
            Assert.Equal(GlassesRecord.Adoption.NotEligible, Evaluate(featureOn: false, drawn: drawn, sinceRemoval: since));
            Assert.Null(GlassesRecord.GraceRecheckDelayMs(false, false, drawn, since));
        }
    }

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-6")]
    public void BudgetLatchesAfterThreeAdoptionsWithNothingElseChanging() // [AC-glasses-adopt-carrier-6]
    {
        var b = new GlassesAdoptBudget();
        for (int i = 0; i < GlassesAdoptBudget.Cap; i++) Assert.True(b.TryTake(5));
        Assert.False(b.TryTake(5));
        Assert.True(b.Exhausted(5));

        // A foreign Glamourer change starts a new run.
        Assert.False(b.Exhausted(6));
        Assert.True(b.TryTake(6));

        // Proteus equipping its own pair settles it.
        var c = new GlassesAdoptBudget();
        for (int i = 0; i < GlassesAdoptBudget.Cap; i++) c.TryTake(5);
        c.Reset();
        Assert.True(c.TryTake(5));
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-11")]
    public void ExhaustedDoesNotConsume() // [EDGE-glasses-adopt-carrier-11]
    {
        var b = new GlassesAdoptBudget();
        for (int i = 0; i < 10; i++) Assert.False(b.Exhausted(1));
        for (int i = 0; i < GlassesAdoptBudget.Cap; i++) Assert.True(b.TryTake(1));
        for (int i = 0; i < 10; i++) Assert.True(b.Exhausted(1));
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-1")]
    public void UnreadableStateIsUnreadable() // [EDGE-glasses-adopt-carrier-1]
        => Assert.Equal(GlassesRecord.Adoption.Unreadable, Evaluate(worn: null));

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-3")]
    public void GlamourersNothingReadsAsNoRow() // [EDGE-glasses-adopt-carrier-3]
    {
        // Real values from the owner's Glamourer: row 243 (the carrier), row 1, and "Nothing" (CustomItemId(0,0,Glasses)).
        Assert.Equal(243UL, GlassesRecord.RowOfBonusId(562949953421555));
        Assert.Equal(1UL, GlassesRecord.RowOfBonusId(562949953421313));
        Assert.Equal(0UL, GlassesRecord.RowOfBonusId(844424946909184));
        Assert.Equal(0UL, GlassesRecord.RowOfBonusId(0));
        // A custom model (e5521 v3 as a raw model, no sheet row): never our row, never "none".
        ulong custom = 5521UL | (3UL << 16) | (1UL << 24) | (1UL << 48) | (1UL << 49);
        Assert.Equal(GlassesRecord.CustomGlassesRow, GlassesRecord.RowOfBonusId(custom));

        // So a "Nothing" reading while our model is still drawn holds the record (the redraw race), as designed.
        Assert.Equal(GlassesRecord.Decision.Hold,
            GlassesRecord.Evaluate(true, GlassesRecord.RowOfBonusId(844424946909184), 243, ourModelDrawn: true));
        Assert.Equal(GlassesRecord.Adoption.NotOurs, Evaluate(worn: GlassesRecord.RowOfBonusId(844424946909184)));
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-2")]
    public void OurRowWithoutTheModelDrawnIsNotEligible() // [EDGE-glasses-adopt-carrier-2]
    {
        Assert.False(GlassesRecord.MayAdopt(true, false, false, null));
        Assert.Equal(GlassesRecord.Adoption.NotEligible, Evaluate(drawn: false));
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-3")]
    public void NoneWornWhileTheSetIsDrawnIsNotOurs() // [EDGE-glasses-adopt-carrier-3]
        => Assert.Equal(GlassesRecord.Adoption.NotOurs, Evaluate(drawn: true, worn: 0));

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-4")]
    public void OurOwnRemovalInFlightIsNotEligible() // [EDGE-glasses-adopt-carrier-4]
    {
        Assert.False(GlassesRecord.MayAdopt(true, false, true, 800));
        Assert.Equal(GlassesRecord.Adoption.Adopt, Evaluate(sinceRemoval: CarrierDecisions.RemovalGraceMs + 1));
        Assert.Equal(GlassesRecord.Adoption.Adopt, Evaluate(sinceRemoval: -50));   // clock skew: no recent removal
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-5")]
    public void AlreadyRecordedIsNotEligible() // [EDGE-glasses-adopt-carrier-5]
        => Assert.Equal(GlassesRecord.Adoption.NotEligible, Evaluate(recorded: true));

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-6")]
    public void MemoSkipsTheReadUntilTheKeyMoves() // [EDGE-glasses-adopt-carrier-6]
    {
        string[] walk = ["chara/equipment/e5521/model/c0201e5521_met.mdl"];
        var memo = new GlassesAdoptMemo();
        var k = GlassesAdoptKey(1, walk, 7);
        Assert.True(memo.ReadDue(k));
        memo.NoteNotOurs(k);
        Assert.False(memo.ReadDue(k));
        Assert.True(memo.ReadDue(GlassesAdoptKey(2, walk, 7)));
        Assert.True(memo.ReadDue(GlassesAdoptKey(1, ["chara/equipment/e5501/model/c0201e5501_met.mdl"], 7)));
        Assert.True(memo.ReadDue(GlassesAdoptKey(1, walk, 8)));
        Assert.NotEqual(GlassesAdoptKey(1, null, 7), GlassesAdoptKey(1, [], 7));
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-7")]
    public void AForeignChangeAtTheSamePathMakesAReadDue() // [EDGE-glasses-adopt-carrier-7]
    {
        string[] walk = ["chara/equipment/e5521/model/c0201e5521_met.mdl"];
        var memo = new GlassesAdoptMemo();
        memo.NoteNotOurs(GlassesAdoptKey(3, walk, 10));
        Assert.True(memo.ReadDue(GlassesAdoptKey(3, walk, 11)));
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-9")]
    public void JustAdoptedRemovalBecomesRehostWhenFacewearCanHost() // [EDGE-glasses-adopt-carrier-9]
    {
        var remove = new GlassesDecision(GlassesAction.Remove, ChargeCooldown: true);
        Assert.Equal(GlassesAction.Rehost, GlassesAfterAdoption(remove, true, true, true, true, false, false).Action);

        Assert.Equal(GlassesAction.Remove, GlassesAfterAdoption(remove, false, true, true, true, false, false).Action);
        Assert.Equal(GlassesAction.Remove, GlassesAfterAdoption(remove, true, false, true, true, false, false).Action);
        Assert.Equal(GlassesAction.Remove, GlassesAfterAdoption(remove, true, true, false, true, false, false).Action);
        Assert.Equal(GlassesAction.Remove, GlassesAfterAdoption(remove, true, true, true, false, false, false).Action);
        Assert.Equal(GlassesAction.Remove, GlassesAfterAdoption(remove, true, true, true, true, true, false).Action);
        Assert.Equal(GlassesAction.Remove, GlassesAfterAdoption(remove, true, true, true, true, false, true).Action);

        foreach (var other in new[] { GlassesAction.None, GlassesAction.Equip, GlassesAction.Unclaimed,
                                      GlassesAction.RetryAfter, GlassesAction.RemovalInFlight })
            Assert.Equal(other, GlassesAfterAdoption(new GlassesDecision(other), true, true, true, true, false, false).Action);

        // What a reconcile with the stale "hosted elsewhere" decision would have done: a move removal, not a failure.
        var stale = Decide(recorded: true, drawn: true, shellBuilt: true, published: false, writeFailed: false);
        Assert.Equal(GlassesAction.Remove, stale.Action);
        Assert.True(stale.ChargeCooldown);
        Assert.False(stale.FailureRemoval);
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-10")]
    public void OurCarrierIsLeftOutOfTheEquipSignature() // [EDGE-glasses-adopt-carrier-10]
    {
        string[] met = ["chara/equipment/e5521/model/c0201e5521_met.mdl"];
        var ours = CompositorService.EquipSignatureOf(null, null, met, null, null, null, p => p.Contains("e5521"));
        var notOurs = CompositorService.EquipSignatureOf(null, null, met, null, null, null, _ => false);
        Assert.DoesNotContain("e5521", ours);
        Assert.Contains("e5521", notOurs);
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-12")]
    public void OptionOffRemovesARecordedPairOnce() // [EDGE-glasses-adopt-carrier-12]
    {
        Assert.Equal(GlassesAction.Remove, Decide(featureOn: false, recorded: true, drawn: true).Action);
        Assert.False(GlassesRecord.MayAdopt(false, false, true, null));
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-17")]
    public void AdoptionComparesTheResolvedItemId() // [EDGE-glasses-adopt-carrier-17]
    {
        Assert.Equal(GlassesRecord.Adoption.Adopt, Evaluate(worn: 1234, ours: 1234));
        Assert.Equal(GlassesRecord.Adoption.NotOurs, Evaluate(worn: 5521, ours: 1234));
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-17")]
    public void OnlyThePreferredPairIsEverTakenOver() // [EDGE-glasses-adopt-carrier-17]
    {
        // A patch dropping e5521 v3 leaves the lowest-row fallback (a widely worn real pair): never taken over.
        Assert.True(InvisibleGlasses.IsPreferred(new InvisibleGlasses.Identity(Ours, InvisibleGlasses.PreferredModelSet,
                                                                               InvisibleGlasses.PreferredVariant)));
        Assert.False(InvisibleGlasses.IsPreferred(new InvisibleGlasses.Identity(1, 5501, 1)));
        Assert.False(InvisibleGlasses.IsPreferred(new InvisibleGlasses.Identity(Ours, InvisibleGlasses.PreferredModelSet, 1)));
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-18")]
    public void IdleSkipStopsForAnAdoptableCarrier() // [EDGE-glasses-adopt-carrier-18]
    {
        bool asked = false;
        Assert.False(RedrawHold.IdleNothingToDo(["glamourer-equip"], false, true, false, false,
            () => { asked = true; return false; }, adoptableCarrier: true));
        Assert.False(asked);
        Assert.True(RedrawHold.IdleNothingToDo(["glamourer-equip"], false, true, false, false, () => false,
            adoptableCarrier: false));
        Assert.True(RedrawHold.IdleNothingToDo(["glamourer-equip"], false, true, false, false, () => false));
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-19")]
    public void GraceRecheckOnlyWhenTheGraceIsTheSoleBlocker() // [EDGE-glasses-adopt-carrier-19]
    {
        Assert.Equal(CarrierDecisions.RemovalGraceMs - 800 + GlassesRecord.GraceRecheckMarginMs,
                     GlassesRecord.GraceRecheckDelayMs(true, false, true, 800));
        Assert.Null(GlassesRecord.GraceRecheckDelayMs(true, false, false, 800));   // not drawn
        Assert.Null(GlassesRecord.GraceRecheckDelayMs(true, true, true, 800));     // recorded
        Assert.Null(GlassesRecord.GraceRecheckDelayMs(false, false, true, 800));   // option off
        Assert.Null(GlassesRecord.GraceRecheckDelayMs(true, false, true, CarrierDecisions.RemovalGraceMs + 1));
        Assert.Null(GlassesRecord.GraceRecheckDelayMs(true, false, true, null));   // no removal
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-16")]
    public void CarrierNameFallsBackToEnglish() // [EDGE-glasses-adopt-carrier-16]
    {
        Assert.Equal(InvisibleGlasses.PreferredName, InvisibleGlasses.CarrierNameOr(null));
        Assert.Equal(InvisibleGlasses.PreferredName, InvisibleGlasses.CarrierNameOr("  "));
        Assert.Equal("Goldene Augenklappe (rechts)", InvisibleGlasses.CarrierNameOr("Goldene Augenklappe (rechts)"));
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-22")]
    public void OwnWriteDepthIsSetOnlyInsideTheWrite() // [EDGE-glasses-adopt-carrier-22]
    {
        static T Inline<T>(Func<T> f) => f();
        bool seen = false;

        Assert.False(CarrierWrites.InOwnWrite);
        Assert.True(CarrierWrites.Guarded(Inline, () => false, () => seen = CarrierWrites.InOwnWrite));
        Assert.True(seen);
        Assert.False(CarrierWrites.InOwnWrite);

        seen = false;
        var eq = CarrierWrites.GuardedEquip(Inline, () => false, () => null, () => seen = CarrierWrites.InOwnWrite);
        Assert.Equal(CarrierWrites.EquipResult.Written, eq.Result);
        Assert.True(seen);
        Assert.False(CarrierWrites.InOwnWrite);

        Assert.True(CarrierWrites.AsOwnWrite(() => CarrierWrites.InOwnWrite));
        Assert.False(CarrierWrites.InOwnWrite);

        // Gone, or the slot held: no write, never marked.
        bool wrote = false;
        Assert.False(CarrierWrites.Guarded(Inline, () => true, () => wrote = true));
        Assert.Equal(CarrierWrites.EquipResult.SlotHeld,
            CarrierWrites.GuardedEquip(Inline, () => false, () => "g:1", () => wrote = true).Result);
        Assert.False(wrote);
        Assert.False(CarrierWrites.InOwnWrite);

        // A throwing write unwinds; nested calls unwind to false.
        Assert.Throws<InvalidOperationException>(() =>
            CarrierWrites.AsOwnWrite<bool>(() => throw new InvalidOperationException()));
        Assert.False(CarrierWrites.InOwnWrite);
        Assert.True(CarrierWrites.AsOwnWrite(() => CarrierWrites.AsOwnWrite(() => CarrierWrites.InOwnWrite)));
        Assert.False(CarrierWrites.InOwnWrite);
    }
}
