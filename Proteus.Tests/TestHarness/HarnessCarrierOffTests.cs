using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NSubstitute;
using Proteus.TestHarness;
using Xunit;

namespace Proteus.Tests.TestHarness;

/// <summary>
/// <c>/actions/equip {"slot","carrierOff":true}</c>: take Proteus's own invisible carrier off in place, as an outside
/// slot change does, so QA can watch Proteus put it back (a stale "drawn" verdict used to stop it). Records nothing.
/// </summary>
[Collection(HarnessTimingCollection.Name)]
public class HarnessCarrierOffTests : IDisposable
{
    private readonly HarnessFixture fx = new();
    private FakeGame Game => fx.Game;

    private const ulong EarsNothing = 4294967158;
    private const ulong EarringCarrier = 9293;     // The Emperor's New Earrings

    public HarnessCarrierOffTests()
    {
        Game.Normalise = (_, id) => id == 0 ? EarsNothing : id;
        Game.Gear["Ears"] = new Worn(EarringCarrier, 0, 0);
        Game.Carriers.Add("Ears");
        Game.CarrierItemIds["Ears"] = EarringCarrier;
    }

    public void Dispose() => fx.Dispose();

    private static string Code(JsonElement body) => body.GetProperty("error").GetProperty("code").GetString()!;
    private int Count(string member) => Game.Calls.Count(c => c.Member == member);

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-7")]
    public async Task CarrierOffTakesProteusCarrierOffInPlace()
    {
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"ears","carrierOff":true}""");
        Assert.Equal(200, status);
        Assert.True(body.GetProperty("carrierOff").GetBoolean());
        Assert.Equal(0UL, body.GetProperty("sent").GetUInt64());
        Assert.Equal(EarsNothing, body.GetProperty("item").GetUInt64());
        Assert.Equal(EarringCarrier, body.GetProperty("previous").GetProperty("item").GetUInt64());
        Assert.Equal(("Ears", 0UL), (Game.GearSets.Single().Slot, Game.GearSets.Single().Id));
        // Proteus's record stands: putting the carrier back is Proteus's job, and what is under test.
        Assert.Empty(Game.ForgottenCarriers);
        Assert.Equal(EarringCarrier, Game.RecordedCarrierItemId("Ears"));

        var (_, state) = await fx.Get("/state");
        Assert.Empty(state.GetProperty("harnessChanges").GetProperty("gear").EnumerateArray());
    }

    [Theory]
    [Trait("Plan", "EDGE-carrier-stale-confirm-15")]
    [InlineData("""{"slot":"Ears","carrierOff":false}""")]
    [InlineData("""{"slot":"Ears","carrierOff":"yes"}""")]
    [InlineData("""{"slot":"Ears","carrierOff":true,"item":123}""")]
    [InlineData("""{"slot":"Ears","carrierOff":true,"nothing":true}""")]
    [InlineData("""{"slot":"Ears","carrierOff":true,"set":1,"variant":1}""")]
    [InlineData("""{"slot":"Ears","carrierOff":true,"dyes":[0,0]}""")]
    public async Task CarrierOffMisused_400_NoWrite(string json)
    {
        var (status, body) = await fx.Post("/actions/equip", json);
        Assert.Equal((400, "invalid-field"), (status, Code(body)));
        Assert.Equal(0, Count(nameof(IHarnessGame.SetGear)));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-15")]
    public async Task CarrierOff_NonCarrierSlot_409()
    {
        Game.Gear["Neck"] = new Worn(4321, 0, 0);
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"Neck","carrierOff":true}""");
        Assert.Equal((409, "no-carrier"), (status, Code(body)));
        Assert.Equal(0, Count(nameof(IHarnessGame.SetGear)));
    }

    /// <summary>QA: right after Proteus equipped its carrier the held walk still shows the slot empty, so CarrierSlots()
    /// leaves it out — the record and the worn item still prove it is Proteus's, and carrierOff takes it off.</summary>
    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-7")]
    public async Task CarrierOff_StaleWalk_RecordAndWornItemSuffice()
    {
        Game.Carriers.Remove("Ears");   // the walk-filtered list misses it
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"Ears","carrierOff":true}""");
        Assert.Equal(200, status);
        Assert.True(body.GetProperty("carrierOff").GetBoolean());
        Assert.Equal(("Ears", 0UL), (Game.GearSets.Single().Slot, Game.GearSets.Single().Id));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-15")]
    public async Task CarrierOff_NoRecord_409()
    {
        Game.CarrierItemIds.Remove("Ears");
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"Ears","carrierOff":true}""");
        Assert.Equal((409, "no-carrier"), (status, Code(body)));
        Assert.Equal(0, Count(nameof(IHarnessGame.SetGear)));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-15")]
    public async Task CarrierOff_RecordedCarrierNotWorn_409()
    {
        Game.Gear["Ears"] = new Worn(4200, 0, 0);   // the player's own earring is there now
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"Ears","carrierOff":true}""");
        Assert.Equal((409, "no-carrier"), (status, Code(body)));
        Assert.Equal(0, Count(nameof(IHarnessGame.SetGear)));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-7")]
    public async Task CarrierOff_LogsItsLine_AndCarriesNothingFalse()
    {
        var (_, body) = await fx.Post("/actions/equip", """{"slot":"Ears","carrierOff":true}""");
        Assert.False(body.GetProperty("nothing").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("readBack").ValueKind);
        fx.Log.Received().Information(Arg.Is<string>(s => s.Contains("took Proteus's carrier off")), Arg.Any<object[]>());
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-15")]
    public async Task CarrierOff_NotLoggedIn_409_NoWrite()
    {
        Game.LoggedIn = false;
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"Ears","carrierOff":true}""");
        Assert.Equal((409, "not-logged-in"), (status, Code(body)));
        Assert.Equal(0, Count(nameof(IHarnessGame.SetGear)));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-15")]
    public async Task CarrierOff_GlamourerUnreadable_503_NoWrite()
    {
        Game.GlamourerUp = false;
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"Ears","carrierOff":true}""");
        Assert.Equal((503, "glamourer-unavailable"), (status, Code(body)));
        Assert.Equal(0, Count(nameof(IHarnessGame.SetGear)));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-15")]
    public async Task CarrierOff_SlotMissingFromState_503_NoWrite()
    {
        Game.Gear.Remove("Ears");
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"Ears","carrierOff":true}""");
        Assert.Equal((503, "glamourer-unavailable"), (status, Code(body)));
        Assert.Equal(0, Count(nameof(IHarnessGame.SetGear)));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-15")]
    public async Task CarrierOff_GlamourerRefuses_409()
    {
        Game.SetGearAnswer = (_, _) => "InvalidState";
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"Ears","carrierOff":true}""");
        Assert.Equal((409, "glamourer-refused"), (status, Code(body)));
        Assert.Equal(EarringCarrier, Game.Gear["Ears"].Item);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-15")]
    public async Task CarrierOff_ReadBackFails_ReadBackFalse()
    {
        Game.GearReadsBeforeFailure = 1;   // the check's read succeeds, the read back does not
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"Ears","carrierOff":true}""");
        Assert.Equal(200, status);
        Assert.False(body.GetProperty("readBack").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("item").ValueKind);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-15")]
    public async Task CarrierOff_GoesThroughTheGate()
    {
        Assert.True(fx.Jobs.TryReserve());
        var (s1, b1) = await fx.Post("/actions/equip", """{"slot":"Ears","carrierOff":true}""");
        Assert.Equal((409, "busy"), (s1, Code(b1)));
        fx.Jobs.Release();

        Game.Activity = new Proteus.Services.AutoRefitWatcher.ActivitySnapshot(false, 1, false, false);
        var (s2, b2) = await fx.Post("/actions/equip", """{"slot":"Ears","carrierOff":true}""");
        Assert.Equal((409, "auto-refit-busy"), (s2, Code(b2)));
        Game.Activity = new Proteus.Services.AutoRefitWatcher.ActivitySnapshot(false, 0, false, false);

        fx.Changes.BeginStop();
        var (s3, b3) = await fx.Post("/actions/equip", """{"slot":"Ears","carrierOff":true}""");
        Assert.Equal((503, "harness-stopping"), (s3, Code(b3)));
        Assert.Equal(0, Count(nameof(IHarnessGame.SetGear)));
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-16")]
    public async Task PutBackAfterCarrierOffWritesNothingThere()
    {
        await fx.Post("/actions/equip", """{"slot":"Ears","carrierOff":true}""");
        int writes = Count(nameof(IHarnessGame.SetGear));
        var (status, body) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal(200, status);
        Assert.Empty(body.GetProperty("gear").EnumerateArray());
        Assert.Equal(writes, Count(nameof(IHarnessGame.SetGear)));
        Assert.Equal(EarringCarrier, Game.RecordedCarrierItemId("Ears"));
    }
}
