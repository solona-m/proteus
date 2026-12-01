using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using static Proteus.Services.ShellHostPolicy;

namespace Proteus.Tests;

/// <summary>
/// #160, #145, #163: the carrier never goes on over a real accessory (hidden by the worn gear's EQP, or missed by a stale
/// walk), the shell never lands on a hidden carrier slot, and no false "take it off" line follows a carrier move.
/// </summary>
public class CarrierRealSlotTests
{
    // Penumbra.GameData EqpEntry bits.
    private const ulong BodyShowHand = 0x0200, BodyShowHead = 0x0400, BodyShowNecklace = 0x0800, BodyShowBracelet = 0x1000;
    private const ulong HandShowBracelet = 0x10ul << 24, HandShowRingL = 0x20ul << 24, HandShowRingR = 0x40ul << 24;
    private const ulong HeadShowNecklace = 0x20ul << 40;
    private const ulong AllBody = 0xFFFF, AllHands = 0xFFul << 24, AllHead = 0xFFFFFFul << 40;

    private static Func<int, byte, ulong> Entries(ulong body = AllBody, ulong hands = AllHands, ulong head = AllHead,
                                                  Action<int, byte>? read = null)
        => (set, slot) =>
        {
            read?.Invoke(set, slot);
            return slot switch
            {
                EqpVisibility.SlotBody => body,
                EqpVisibility.SlotHands => hands,
                EqpVisibility.SlotHead => head,
                _ => 0,
            };
        };

    private static readonly Func<int, byte, ulong> Throwing = (_, _) => throw new InvalidOperationException("read");

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-1")]
    [Trait("Plan", "EDGE-carrier-real-slot-5")]
    public void HatHidingTheNecklaceHidesNek()
        => Assert.Equal(["nek"], EqpVisibility.HiddenAccessories(626, 100, 100, Entries(head: AllHead & ~HeadShowNecklace)));

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-1")]
    [Trait("Plan", "AC-carrier-real-slot-2")]
    public void ReportedCaseNecklaceNoLongerAheadOfEar()
    {
        var cands = new List<Candidate>
        {
            new("nek", Kind.Carrier), new("ear", Kind.Carrier),
        };
        var order = Order(cands, false, new HashSet<string> { "nek" });
        Assert.Equal("ear", cands[order[0].Candidate].Slot);
        Assert.DoesNotContain(order, p => cands[p.Candidate].Slot == "nek");
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-2")]
    [Trait("Plan", "EDGE-carrier-real-slot-6")]
    public void HiddenSlotsAreUnusableInOrder()
    {
        var cands = new[] { "rir", "ril", "wrs", "nek", "ear" }.Select(s => new Candidate(s, Kind.Carrier)).ToList();
        var order = Order(cands, false, new HashSet<string> { "ear", "nek" });
        Assert.Equal(["rir", "ril", "wrs"], order.Select(p => cands[p.Candidate].Slot));
        // The bool form is the set form for {ear} / {}.
        Assert.Equal(Order(cands, false, earringsShown: false), Order(cands, false, new HashSet<string> { "ear" }));
        Assert.Equal(Order(cands, false, earringsShown: true), Order(cands, false, new HashSet<string>()));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-2")]
    public void HiddenCarrierIsNeverOffered()
    {
        foreach (var walk in new[] { null, "chara/accessory/a0053/model/c0201a0053_nek.mdl", "chara/accessory/a0121/model/c0201a0121_nek.mdl" })
        foreach (var emperor in new[] { false, true })
        foreach (bool? held in new bool?[] { null, false, true })
            Assert.Equal(Offer.Hidden, CarrierOffer(true, walk, emperor, held));
    }

    [Theory]
    [Trait("Plan", "AC-carrier-real-slot-2")]
    [InlineData("body-bracelet", "wrs")]
    [InlineData("hand-bracelet", "wrs")]
    [InlineData("ring-r", "rir")]
    [InlineData("ring-l", "ril")]
    [InlineData("body-necklace", "nek")]
    public void BodyAndHandBitsHideBraceletAndRings(string clear, string hidden)
    {
        var entries = clear switch
        {
            "body-bracelet" => Entries(body: AllBody & ~BodyShowBracelet),
            "hand-bracelet" => Entries(hands: AllHands & ~HandShowBracelet),
            "ring-r" => Entries(hands: AllHands & ~HandShowRingR),
            "ring-l" => Entries(hands: AllHands & ~HandShowRingL),
            _ => Entries(body: AllBody & ~BodyShowNecklace),
        };
        Assert.Equal([hidden], EqpVisibility.HiddenAccessories(1, 100, 100, entries));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-3")]
    public void WalkEmptyButHeldIsNotOffered()
        => Assert.Equal(Offer.HeldUnseen, CarrierOffer(false, null, false, heldReal: true));

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-3")]
    [Trait("Plan", "EDGE-carrier-real-slot-11")]
    public void GuardedEquipRefusesAHeldSlotWithoutWriting()
    {
        var calls = new List<string>();
        CarrierWrites.EquipOutcome Run(bool gone, string? held)
            => CarrierWrites.GuardedEquip(f => f(),
                () => { calls.Add("gone"); return gone; },
                () => { calls.Add("held"); return held; },
                () => { calls.Add("write"); return true; });

        Assert.Equal(new CarrierWrites.EquipOutcome(CarrierWrites.EquipResult.SlotHeld, "g:6139"), Run(false, "g:6139"));
        Assert.Equal(["gone", "held"], calls);
        calls.Clear();
        Assert.Equal(CarrierWrites.EquipResult.Gone, Run(true, "g:6139").Result);
        Assert.Equal(["gone"], calls);
        calls.Clear();
        Assert.Equal(CarrierWrites.EquipResult.Written, Run(false, null).Result);
        Assert.Equal(["gone", "held", "write"], calls);
    }

    private static CarrierDecisions.AccessoryHolders Holders(Dictionary<string, ulong?>? glam, Dictionary<string, int>? draw)
        => new(glam, draw);

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-3")]
    public void HeldRealFromGlamourer()
    {
        var h = Holders(new() { ["RFinger"] = 6139, ["Neck"] = 32341 }, null);
        Assert.True(CarrierDecisions.HeldReal("rir", h, _ => false));
        Assert.True(CarrierDecisions.HeldReal("nek", h, _ => false));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-4")]
    [Trait("Plan", "EDGE-carrier-real-slot-14")]
    public void WalkNotSettledSinceRemovalIsInFlight()
        => Assert.Equal(CarrierDecisions.SweepAction.RemovalInFlight,
            CarrierDecisions.Sweep(false, true, false, null, 9293, null, msSinceOurRemoval: 6000, walkSettledSinceRemoval: false));

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-4")]
    [Trait("Plan", "EDGE-carrier-real-slot-15")]
    public void UnclaimedNeedsGlamourerToConfirmOurItem()
    {
        Assert.False(CarrierDecisions.UnclaimedConfirmed(GlamourerItemIds.NothingIdHigh, 9293));
        Assert.False(CarrierDecisions.UnclaimedConfirmed(null, 9293));
        Assert.False(CarrierDecisions.UnclaimedConfirmed(4200, 9293));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-5")]
    [Trait("Plan", "EDGE-carrier-real-slot-16")]
    public void GenuineUnclaimedStillReported()
    {
        Assert.Equal(CarrierDecisions.SweepAction.Unclaimed, CarrierDecisions.Sweep(false, true, false, null, 9293, null, null));
        Assert.Equal(CarrierDecisions.SweepAction.Unclaimed,
            CarrierDecisions.Sweep(false, true, false, null, 9293, null, 6000, walkSettledSinceRemoval: true));
        Assert.True(CarrierDecisions.UnclaimedConfirmed(9293, 9293));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-6")]
    [Trait("Plan", "EDGE-carrier-real-slot-1")]
    public void DrawObjectDecidesWhenGlamourerUnread()
    {
        Assert.True(CarrierDecisions.HeldReal("nek", Holders(null, new() { ["nek"] = 121 }), _ => false));
        Assert.False(CarrierDecisions.HeldReal("nek", Holders(null, new() { ["nek"] = 53 }), _ => false));
        Assert.False(CarrierDecisions.HeldReal("nek", Holders(null, new() { ["nek"] = 0 }), _ => false));
        Assert.Null(CarrierDecisions.HeldReal("nek", Holders(null, null), _ => false));
        Assert.Null(CarrierDecisions.HeldReal("nek", null, _ => false));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-6")]
    [Trait("Plan", "EDGE-carrier-real-slot-28")]
    public void OneSourceFailingKeepsTheOther()
    {
        var errors = new List<string>();
        var a = CarrierDecisions.ReadHoldersSafely(() => throw new FormatException(), () => new Dictionary<string, int> { ["nek"] = 121 },
                                                   (s, _) => errors.Add(s));
        Assert.Null(a.Glamourer);
        Assert.Equal(121, a.DrawObjectSets!["nek"]);
        Assert.Single(errors);
        var b = CarrierDecisions.ReadHoldersSafely(() => new Dictionary<string, ulong?> { ["Neck"] = 1 }, () => throw new AccessViolationException());
        Assert.NotNull(b.Glamourer);
        Assert.Null(b.DrawObjectSets);
        var c = CarrierDecisions.ReadHoldersSafely(() => throw new Exception(), () => throw new Exception());
        Assert.Null(c.Glamourer);
        Assert.Null(c.DrawObjectSets);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-6")]
    [Trait("Plan", "EDGE-carrier-real-slot-9")]
    public void UnreadableEqpEntryShowsEveryAccessory()
    {
        Assert.Empty(EqpVisibility.HiddenAccessories(1, 1, 1, (_, _) => ulong.MaxValue));
        Assert.Null(EqpVisibility.Entry(5, EqpVisibility.SlotHands, null, null));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-6")]
    [Trait("Plan", "EDGE-carrier-real-slot-12")]
    public void GuardedEquipWritesWhenHeldUnknown()
    {
        bool wrote = false;
        var o = CarrierWrites.GuardedEquip(f => f(), () => false, () => null, () => wrote = true);
        Assert.True(wrote);
        Assert.Equal(CarrierWrites.EquipResult.Written, o.Result);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-7")]
    [Trait("Plan", "EDGE-carrier-real-slot-2")]
    public void NothingAndZeroAreNotHeld()
    {
        foreach (var id in new[] { GlamourerItemIds.NothingIdLow, GlamourerItemIds.NothingIdHigh, 0UL })
            Assert.False(CarrierDecisions.HeldReal("rir", Holders(new() { ["RFinger"] = id }, null), _ => false));
        Assert.Equal(Offer.Offer, CarrierOffer(false, null, false, false));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-8")]
    [Trait("Plan", "EDGE-carrier-real-slot-18")]
    public void HeadSetZeroHidesNothing()
    {
        Assert.Empty(EqpVisibility.HiddenAccessories(0, 0, 0, Throwing));
        // Hat off, top still worn and showing the head: the head entry is never read (set 0 would throw).
        Assert.Empty(EqpVisibility.HiddenAccessories(0, 100, 0, (set, slot) =>
            set == 100 && slot == EqpVisibility.SlotBody ? AllBody : throw new InvalidOperationException($"read {set}/{slot}")));
    }

    /// <summary>A top that keeps BodyShowHead / BodyShowHand: the head and hands bits come from the hat's and gloves' own
    /// sets, never the top's (set-discriminating: reading the head or hands off the top throws).</summary>
    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-1")]
    [Trait("Plan", "AC-carrier-real-slot-2")]
    [Trait("Plan", "EDGE-carrier-real-slot-7")]
    [Trait("Plan", "EDGE-carrier-real-slot-23")]
    public void A_top_showing_head_and_hands_reads_them_off_the_hat_and_gloves()
    {
        ulong Entry(int set, byte slot) => (set, slot) switch
        {
            (100, EqpVisibility.SlotBody) => AllBody,
            (626, EqpVisibility.SlotHead) => AllHead & ~HeadShowNecklace,
            (200, EqpVisibility.SlotHands) => AllHands & ~HandShowRingR,
            _ => throw new InvalidOperationException($"read {set}/{slot}"),
        };
        Assert.Equal(["nek", "rir"], EqpVisibility.HiddenAccessories(626, 100, 200, Entry).Order().ToList());

        // The top's own head/hands entries would show everything: the hat and gloves still decide.
        ulong TopShows(int set, byte slot) => (set, slot) switch
        {
            (100, EqpVisibility.SlotBody) => AllBody,
            (100, _) => ulong.MaxValue,
            (626, EqpVisibility.SlotHead) => AllHead & ~HeadShowNecklace,
            (200, EqpVisibility.SlotHands) => AllHands,
            _ => throw new InvalidOperationException($"read {set}/{slot}"),
        };
        Assert.Equal(["nek"], EqpVisibility.HiddenAccessories(626, 100, 200, TopShows).ToList());
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-9")]
    [Trait("Plan", "EDGE-carrier-real-slot-24")]
    public void RecordedStaleWalkPlayersRingNeverRemoved()
    {
        foreach (bool? after in new bool?[] { null, false, true })
        foreach (long? since in new long?[] { null, 100, 6000 })
        foreach (var walk in new[] { true, false })
            Assert.Equal(CarrierDecisions.SweepAction.ForgetRecord,
                CarrierDecisions.Sweep(false, walk, recorded: true, glamourerSlot: 6139, 9295, after, since));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-3")]
    public void EmperorItemsAreNotHeld()
    {
        Assert.False(CarrierDecisions.HeldReal("nek", Holders(new() { ["Neck"] = 9292 }, null), id => id == 9292));
        Assert.False(CarrierDecisions.HeldReal("nek", Holders(new() { ["Neck"] = 9300 }, null), _ => true));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-4")]
    public void StaleEmperorWalkUnderRealItemIsHeldUnseen()
    {
        const string ours = "chara/accessory/a0053/model/c0201a0053_nek.mdl";
        Assert.Equal(Offer.HeldUnseen, CarrierOffer(false, ours, true, true));
        Assert.Equal(Offer.Offer, CarrierOffer(false, ours, true, false));
        Assert.Equal(Offer.Offer, CarrierOffer(false, ours, true, null));
        Assert.Equal(Offer.Worn, CarrierOffer(false, "chara/accessory/a0121/model/c0201a0121_nek.mdl", false, true));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-7")]
    public void BodyHidingHandsSuppliesTheHandBits()
    {
        var reads = new List<(int, byte)>();
        var hidden = EqpVisibility.HiddenAccessories(0, 100, 200, (set, slot) =>
        {
            reads.Add((set, slot));
            return slot == EqpVisibility.SlotBody ? AllBody & ~BodyShowHand
                 : slot == EqpVisibility.SlotHands && set == 100 ? AllHands & ~HandShowRingR
                 : throw new InvalidOperationException("glove read");
        });
        Assert.Equal(["rir"], hidden);
        Assert.DoesNotContain(reads, r => r.Item1 == 200);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-8")]
    public void EmptySlotsNeverReadTheirEntry()
        => Assert.Empty(EqpVisibility.HiddenAccessories(0, 0, 0, Throwing));

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-10")]
    public void HandsOverrideWinsAndIsMasked()
    {
        var overrides = new Dictionary<(int Set, byte Slot), ulong> { [(7, EqpVisibility.SlotHands)] = ulong.MaxValue & ~HandShowRingL };
        var vanilla = new byte[16];
        Assert.Equal(AllHands & ~HandShowRingL, EqpVisibility.Entry(7, EqpVisibility.SlotHands, overrides, vanilla));

        // And a hands (slot 5) record in Penumbra's META0002 blob survives the parse.
        var blob = new List<byte> { 2 };
        blob.AddRange(System.Text.Encoding.ASCII.GetBytes("META0002"));
        blob.AddRange(BitConverter.GetBytes(((uint)'E' << 24) | ((uint)'Q' << 16) | ((uint)'P' << 8)));
        blob.AddRange(BitConverter.GetBytes(1));
        blob.AddRange(BitConverter.GetBytes((ushort)7));
        blob.Add(EqpVisibility.SlotHands);
        blob.Add(0);
        blob.AddRange(BitConverter.GetBytes(ulong.MaxValue & ~HandShowRingR));
        var parsed = EqpVisibility.ParseDecompressed(blob.ToArray())!;
        Assert.Equal(AllHands & ~HandShowRingR, EqpVisibility.Entry(7, EqpVisibility.SlotHands, parsed, vanilla));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-13")]
    public void AllHiddenOrHeldNamesTheCauses()
    {
        var cands = new[] { "rir", "nek" }.Select(s => new Candidate(s, Kind.Carrier)).ToList();
        Assert.Empty(Order(cands, false, new HashSet<string> { "rir", "nek" }));
        var cause = NoHostCause(["nek"], ["rir"]);
        Assert.Contains("nek", cause);
        Assert.Contains("rir", cause);
        Assert.Equal("", NoHostCause([], []));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-19")]
    public void PlayersPieceOverOurRecordIsForgotten()
        => Assert.Equal(CarrierDecisions.SweepAction.ForgetRecord,
            CarrierDecisions.Sweep(false, false, true, 6139, 9295, null, null));

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-20")]
    [Trait("Plan", "EDGE-carrier-real-slot-22")]
    public void GateStuckUnknownWithSucceedingGuardTriggersOnce()
    {
        var latch = new CarrierDecisions.HeldRecomposeLatch();
        Assert.True(latch.TryClaim("rir", "g:6139"));
        for (int i = 0; i < 5; i++) Assert.False(latch.TryClaim("rir", "g:6139"));
        latch.ResetSlot("rir");
        Assert.True(latch.TryClaim("rir", "g:6139"));
        Assert.True(latch.TryClaim("rir", "g:7000"));

        // The kept cooldown: a second reconcile inside the window retries later instead of reading the slot again.
        var cooldowns = new CarrierCooldowns();
        cooldowns.Charge("rir", 10_000);
        Assert.True(cooldowns.LeftMs("rir", 11_000, 5000) > 0);
        Assert.Equal(CarrierDecisions.EquipAction.RetryAfter,
            CarrierDecisions.Equip(false, true, false, true, false, cooldowns.LeftMs("rir", 11_000, 5000), 0).Action);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-21")]
    public void RingSidesPinned()
    {
        Assert.Equal(["rir"], EqpVisibility.HiddenAccessories(0, 0, 1, Entries(hands: AllHands & ~(0x40ul << 24))));
        Assert.Equal(["ril"], EqpVisibility.HiddenAccessories(0, 0, 1, Entries(hands: AllHands & ~(0x20ul << 24))));
        const ulong defaultEntry = 0x3fe00070603f00;
        Assert.Empty(EqpVisibility.HiddenAccessories(1, 1, 1, (_, slot) => defaultEntry & slot switch
        {
            EqpVisibility.SlotBody => AllBody, EqpVisibility.SlotHands => AllHands, _ => AllHead,
        }));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-23")]
    public void BodyHidingHeadSuppliesTheNecklaceBit()
    {
        var reads = new List<(int, byte)>();
        var hidden = EqpVisibility.HiddenAccessories(300, 100, 0, (set, slot) =>
        {
            reads.Add((set, slot));
            return slot == EqpVisibility.SlotBody ? AllBody & ~BodyShowHead
                 : slot == EqpVisibility.SlotHead && set == 100 ? AllHead & ~HeadShowNecklace
                 : throw new InvalidOperationException("hat read");
        });
        Assert.Equal(["nek"], hidden);
        Assert.DoesNotContain(reads, r => r.Item1 == 300);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-25")]
    public void GlamourerEmptyBeatsLaggingDrawObject()
        => Assert.False(CarrierDecisions.HeldReal("rir",
            Holders(new() { ["RFinger"] = GlamourerItemIds.NothingIdHigh }, new() { ["rir"] = 121 }), _ => false));

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-26")]
    public void UnknownItemRowCountsAsReal()
        => Assert.True(CarrierDecisions.HeldReal("rir", Holders(new() { ["RFinger"] = 0x1_0000_0001 }, null), _ => false));

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-27")]
    public void UnseenOutcomeIgnoresWalkedHeldPieces()
    {
        static bool Emperor(string p) => p.Contains("a0053");
        var walk = new Dictionary<string, string> { ["rir"] = "chara/accessory/a0121/model/c0201a0121_rir.mdl" };
        Assert.Equal(["nek"], CarrierDecisions.UnseenHeld(new Dictionary<string, bool?> { ["rir"] = true, ["nek"] = true }, walk, Emperor)!);
        Assert.Empty(CarrierDecisions.UnseenHeld(new Dictionary<string, bool?> { ["rir"] = false, ["nek"] = false }, null, Emperor)!);
        Assert.Null(CarrierDecisions.UnseenHeld(new Dictionary<string, bool?> { ["rir"] = null, ["nek"] = null }, walk, Emperor));
    }
}
