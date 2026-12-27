using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using static Proteus.Services.ShellHostPolicy;

namespace Proteus.Tests;

/// <summary>
/// The host policy: which worn accessory may carry what, the fill order (earring included), the earring gate, the
/// last-resort fallback and the claim-probe codes. Candidates are in slot order rir, ril, wrs, nek, ear, as the
/// chooser builds them.
/// </summary>
public sealed class ShellHostPolicyTests
{
    private static Candidate Worn(string slot, WornRole role = WornRole.CutSpace) => new(slot, Kind.Worn, role);
    private static Candidate Carrier(string slot) => new(slot, Kind.Carrier);
    private static Candidate Claimed(string slot) => new(slot, Kind.ClaimedCarrier);

    private static string[] Slots(IReadOnlyList<Candidate> c, List<Placed> order) => order.Select(p => c[p.Candidate].Slot).ToArray();

    // ── roles ────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-1")]
    public void ClassifyOwnRaceIsWearerRaceOnly()
        => Assert.Equal(WornRole.WearerRaceOnly, Classify("0801", "0201", "0801"));

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-1")]
    public void ClassifyCutEqualsWearerIsCutSpace()
    {
        Assert.Equal(WornRole.CutSpace, Classify("0201", "0201", "0201"));
        Assert.Equal(WornRole.HeldBack, Classify("0101", "0201", "0201"));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-2")]
    public void ClassifyThirdCodeIsHeldBack()
        => Assert.Equal(WornRole.HeldBack, Classify("0101", "0201", "0801"));

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-14")]
    public void ClassifyUnparsedIsCutSpace()
        => Assert.Equal(WornRole.CutSpace, Classify(null, "0201", "0801"));

    // ── order ────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-5")]
    public void OrderKeepsTodaysPrefixAndPutsEarLast()
    {
        var c = new List<Candidate>
        {
            Worn("rir"), Worn("ril", WornRole.WearerRaceOnly), Carrier("wrs"), Worn("nek"), Carrier("ear"),
        };
        var order = Order(c, facewearHost: true, earringsShown: true);
        Assert.Equal(["rir", "nek", "wrs", "ear", "ril"], Slots(c, order));
        Assert.Equal([false, false, false, false, true], order.Select(p => p.NativeOnly));
        Assert.DoesNotContain(order, p => p.Fallback);

        // Without the earring and the wearer-race ring: exactly the order before this change (worn, then carriers).
        var today = new List<Candidate> { Worn("rir"), Carrier("wrs"), Worn("nek") };
        Assert.Equal(["rir", "nek", "wrs"], Slots(today, Order(today, true, true)));
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-1")]
    public void ReportedCaseOrder()
    {
        // nek c0201 worn, rir/ril c0801 worn, wrs free (carrier), earring carrier unresolved.
        var c = new List<Candidate>
        {
            Worn("rir", WornRole.WearerRaceOnly), Worn("ril", WornRole.WearerRaceOnly), Worn("nek"), Carrier("wrs"),
        };
        var order = Order(c, facewearHost: true, earringsShown: true);
        Assert.Equal(["nek", "wrs", "rir", "ril"], Slots(c, order));
        Assert.Equal([false, false, true, true], order.Select(p => p.NativeOnly));
        Assert.DoesNotContain(order, p => p.Fallback);
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-2")]
    public void FallbackPromotesFirstHeldBackOnceAndOnlyWhenNoBodyCapableHost()
    {
        var c = new List<Candidate> { Worn("rir", WornRole.HeldBack), Worn("ril", WornRole.HeldBack) };
        var order = Order(c, facewearHost: false, earringsShown: true);
        Assert.Single(order);
        Assert.Equal(new Placed(0, NativeOnly: false, Fallback: true), order[0]);

        // Any body-capable host (here the facewear carrier) means no fallback at all.
        Assert.Empty(Order(c, facewearHost: true, earringsShown: true));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-3")]
    public void PromotedFallbackIsListedOnce_RestStayNativeOnly()
    {
        var c = new List<Candidate>
        {
            Worn("rir", WornRole.WearerRaceOnly), Worn("ril", WornRole.WearerRaceOnly), Worn("wrs", WornRole.HeldBack),
        };
        var order = Order(c, facewearHost: false, earringsShown: true);
        Assert.Equal(["rir", "ril"], Slots(c, order));
        Assert.Equal(new Placed(0, NativeOnly: false, Fallback: true), order[0]);
        Assert.Equal(new Placed(1, NativeOnly: true, Fallback: false), order[1]);
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-4")]
    public void FreeEarringCarrierPreventsTheRaceSizeFallback()
    {
        var c = new List<Candidate>
        {
            Worn("rir", WornRole.WearerRaceOnly), Worn("ril", WornRole.WearerRaceOnly),
            Worn("wrs", WornRole.WearerRaceOnly), Worn("nek", WornRole.WearerRaceOnly), Carrier("ear"),
        };
        var order = Order(c, facewearHost: false, earringsShown: true);
        Assert.Equal(["ear", "rir", "ril", "wrs", "nek"], Slots(c, order));
        Assert.DoesNotContain(order, p => p.Fallback);
        Assert.False(order[0].NativeOnly);
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-5")]
    public void ClaimedCarriersTakenOnlyWhenNothingBodyCapable_NativeOnlyDoesNotCount()
    {
        // Only claimed carriers left: they are the last resort.
        var only = new List<Candidate> { Claimed("ear") };
        Assert.Equal(["ear"], Slots(only, Order(only, facewearHost: false, earringsShown: true)));
        Assert.Empty(Order(only, facewearHost: true, earringsShown: true));

        // A native-only ring does not count as a body host: the claimed carrier is still spared only because the
        // step-4 fallback (that same ring, promoted) comes first, as it always did.
        var c = new List<Candidate> { Worn("rir", WornRole.WearerRaceOnly), Claimed("ear") };
        var order = Order(c, facewearHost: false, earringsShown: true);
        Assert.Equal(["rir"], Slots(c, order));
        Assert.True(order[0].Fallback);
        Assert.Equal(["rir"], Slots(c, Order(c, facewearHost: true, earringsShown: true)));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-16")]
    public void WornWearerRaceEarringExcludesTheEarringCarrier()
    {
        // The chooser never offers a carrier on a worn slot, so the worn earring is the only ear candidate.
        var c = new List<Candidate> { Carrier("rir"), Worn("ear", WornRole.WearerRaceOnly) };
        var order = Order(c, facewearHost: true, earringsShown: true);
        Assert.Equal(["rir", "ear"], Slots(c, order));
        Assert.True(order[1].NativeOnly);
    }

    // ── the earring gate ─────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-8")]
    public void HiddenEarringsOfferNoEarHost()
    {
        foreach (var ear in new[] { Carrier("ear"), Worn("ear"), Worn("ear", WornRole.WearerRaceOnly), Claimed("ear") })
        {
            var c = new List<Candidate> { Carrier("rir"), ear };
            Assert.Equal(["rir"], Slots(c, Order(c, facewearHost: false, earringsShown: false)));
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-17")]
    public void HiddenEarringIsNeverTheFallback()
    {
        var c = new List<Candidate> { Worn("ear", WornRole.HeldBack) };
        Assert.Empty(Order(c, facewearHost: false, earringsShown: false));
        Assert.Equal(new Placed(0, false, true), Order(c, facewearHost: false, earringsShown: true).Single());

        var withRing = new List<Candidate> { Worn("rir", WornRole.HeldBack), Worn("ear", WornRole.HeldBack) };
        Assert.Equal(["rir"], Slots(withRing, Order(withRing, false, earringsShown: false)));
    }

    // ── claim probes ─────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-21")]
    [Trait("Plan", "AC-issue-sweep-e-13")]
    public void ClaimProbeCodes_EverySlotFollowsFallback()
    {
        // No slot is asked for: the rings, bracelet and necklace follow the chain the earring always did (#162).
        Assert.Equal(["0201", "0801", "0101"], ClaimProbeCodes("0201", "0201", "0801"));
        Assert.Equal(["0201", "1401", "0101"], ClaimProbeCodes("0201", "0201", "1401"));
        Assert.Equal(["0101", "1501", "0901"], ClaimProbeCodes("0101", "0101", "1501"));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-19")]
    public void ClaimedRingCarrier_LastResort()
    {
        // Any other host: the claimed ring is left to its mod.
        var spare = new List<Candidate> { Claimed("rir"), Carrier("wrs") };
        Assert.Equal(["wrs"], Slots(spare, Order(spare, facewearHost: false, earringsShown: true)));

        // Nothing else can carry the body: it is still used, rather than losing the shell.
        var only = new List<Candidate> { Claimed("rir") };
        Assert.Equal(["rir"], Slots(only, Order(only, facewearHost: false, earringsShown: true)));
    }

    // ── the carrier table ────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-3")]
    public void InvisibleRingOffersAnEarCarrierLast()
    {
        Assert.Equal(("ear", "Ears", 9u), InvisibleRing.CarrierSlots[^1]);
        Assert.Equal([("rir", "RFinger", 12u), ("ril", "LFinger", 12u), ("wrs", "Wrists", 11u), ("nek", "Neck", 10u)],
            InvisibleRing.CarrierSlots[..4]);
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-3")]
    public void CarrierSlotsAgreeWithContentSlot()
    {
        foreach (var (slot, eqdp, category) in InvisibleRing.CarrierSlots)
        {
            var parsed = ContentSlot.Parse($"chara/accessory/a0053/model/c0201a0053_{slot}.mdl");
            Assert.NotNull(parsed);
            Assert.Equal((int)category, parsed!.Value.Category);
            Assert.Equal(eqdp, ContentSlot.EquipSlotForLabel(parsed.Value.Label));
        }
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-10")]
    [Trait("Plan", "EDGE-earring-native-hosts-32")]
    public void RecordedCarrierSlotNeedsTheRecordForThatSlot()
    {
        Assert.Equal("ear", InvisibleRing.RecordedCarrierSlot("Ears", ["ear"]));
        Assert.Null(InvisibleRing.RecordedCarrierSlot("Ears", ["rir"]));          // unrecorded
        Assert.Null(InvisibleRing.RecordedCarrierSlot("RFinger", ["ril"]));       // the other hand's record
        Assert.Equal("ril", InvisibleRing.RecordedCarrierSlot("LFinger", ["ril"]));
        Assert.Null(InvisibleRing.RecordedCarrierSlot("Head", ["ear"]));          // not a carrier slot
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-3")]
    public void AccessorySlotForMapsEarToEars()
    {
        Assert.Equal(Glamourer.Api.Enums.ApiEquipSlot.Ears, Proteus.Interop.GlamourerBridge.AccessorySlotFor("ear"));
        Assert.Equal(Glamourer.Api.Enums.ApiEquipSlot.RFinger, Proteus.Interop.GlamourerBridge.AccessorySlotFor("rir"));
        Assert.Equal(Glamourer.Api.Enums.ApiEquipSlot.LFinger, Proteus.Interop.GlamourerBridge.AccessorySlotFor("ril"));
        Assert.Equal(Glamourer.Api.Enums.ApiEquipSlot.Wrists, Proteus.Interop.GlamourerBridge.AccessorySlotFor("wrs"));
        Assert.Equal(Glamourer.Api.Enums.ApiEquipSlot.Neck, Proteus.Interop.GlamourerBridge.AccessorySlotFor("nek"));
        Assert.Equal(Glamourer.Api.Enums.ApiEquipSlot.Unknown, Proteus.Interop.GlamourerBridge.AccessorySlotFor("met"));
    }
}
