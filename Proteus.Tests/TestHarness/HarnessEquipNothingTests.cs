using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Proteus.TestHarness;
using Xunit;

namespace Proteus.Tests.TestHarness;

/// <summary>
/// <c>/actions/equip {"slot","nothing":true}</c>: empty a gear slot for the session so QA can watch Proteus put its
/// invisible carrier there (the earring carrier), and put-back that restores the original over that carrier.
/// </summary>
[Collection(HarnessTimingCollection.Name)]
public class HarnessEquipNothingTests : IDisposable
{
    private readonly HarnessFixture fx = new();
    private FakeGame Game => fx.Game;

    /// <summary>Glamourer's Nothing for the Ears slot (uint.MaxValue - 128 - 9), what it stores for item 0.</summary>
    private const ulong EarsNothing = 4294967158;
    private const ulong EarringCarrier = 9293;     // The Emperor's New Earrings
    private const ulong RealEarring = 4200;

    public HarnessEquipNothingTests()
    {
        Game.Normalise = (_, id) => id == 0 ? EarsNothing : id;
        Game.Gear["Ears"] = new Worn(RealEarring, 0, 0);
    }

    public void Dispose() => fx.Dispose();

    private static string Code(JsonElement body) => body.GetProperty("error").GetProperty("code").GetString()!;
    private int Count(string member) => Game.Calls.Count(c => c.Member == member);

    /// <summary>Proteus puts its earring carrier into the emptied slot and records it.</summary>
    private void CarrierLands()
    {
        Game.Gear["Ears"] = new Worn(EarringCarrier, 0, 0);
        Game.Carriers.Add("Ears");
        Game.CarrierItemIds["Ears"] = EarringCarrier;
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-10")]
    public async Task Equip_Nothing_EmptiesTheSlot_ResponseAndStateAgree()
    {
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"ears","nothing":true}""");
        Assert.Equal(200, status);
        Assert.True(body.GetProperty("nothing").GetBoolean());
        Assert.Equal(0UL, body.GetProperty("sent").GetUInt64());
        Assert.Equal(EarsNothing, body.GetProperty("item").GetUInt64());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("set").ValueKind);
        Assert.Equal("[0,0]", body.GetProperty("dyes").GetRawText());
        Assert.Equal(RealEarring, body.GetProperty("original").GetProperty("item").GetUInt64());
        Assert.Equal(("Ears", 0UL), (Game.GearSets.Single().Slot, Game.GearSets.Single().Id));

        var (_, state) = await fx.Get("/state");
        var rec = state.GetProperty("harnessChanges").GetProperty("gear").EnumerateArray().Single();
        Assert.True(rec.GetProperty("nothing").GetBoolean());
        Assert.Equal(RealEarring, rec.GetProperty("original").GetProperty("item").GetUInt64());
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-10")]
    public async Task Equip_ByItem_ReportsNothingFalse()
    {
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"Body","item":12345}""");
        Assert.Equal(200, status);
        Assert.False(body.GetProperty("nothing").GetBoolean());
        Assert.Equal(12345UL, body.GetProperty("item").GetUInt64());
    }

    [Theory]
    [Trait("Plan", "EDGE-earring-native-hosts-29")]
    [InlineData("""{"slot":"Ears","nothing":true,"item":123}""")]
    [InlineData("""{"slot":"Ears","nothing":true,"set":1,"variant":1}""")]
    [InlineData("""{"slot":"Ears","nothing":true,"dyes":[0,0]}""")]
    public async Task Equip_NothingWithItemOrModelOrDyes_400_NoWrite(string json)
    {
        var (status, body) = await fx.Post("/actions/equip", json);
        Assert.Equal((400, "invalid-field"), (status, Code(body)));
        Assert.Equal(0, Count(nameof(IHarnessGame.SetGear)));
        Assert.True(fx.Dispatcher.Run(() => fx.Changes.Empty));
    }

    [Theory]
    [Trait("Plan", "EDGE-earring-native-hosts-30")]
    [InlineData("""{"slot":"Ears","nothing":false}""")]
    [InlineData("""{"slot":"Ears","nothing":1}""")]
    [InlineData("""{"slot":"Ears","nothing":"true"}""")]
    public async Task Equip_NothingFalseOrNotBool_400_NoWrite(string json)
    {
        var (status, body) = await fx.Post("/actions/equip", json);
        Assert.Equal((400, "invalid-field"), (status, Code(body)));
        Assert.Equal(0, Count(nameof(IHarnessGame.SetGear)));
        Assert.True(fx.Dispatcher.Run(() => fx.Changes.Empty));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-31")]
    public async Task Equip_Nothing_CarrierSlot_409()
    {
        Game.Carriers.Add("Ears");
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"Ears","nothing":true}""");
        Assert.Equal((409, "carrier-slot"), (status, Code(body)));
        Assert.Equal(0, Count(nameof(IHarnessGame.SetGear)));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-32")]
    [Trait("Plan", "AC-earring-native-hosts-10")]
    public async Task PutBack_NothingRecord_RestoresOriginal_EvenAfterOurCarrierLands()
    {
        await fx.Post("/actions/equip", """{"slot":"Ears","nothing":true}""");
        CarrierLands();
        var (status, body) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal(200, status);
        Assert.Equal("restored", body.GetProperty("gear")[0].GetProperty("result").GetString());
        Assert.Equal(new Worn(RealEarring, 0, 0), Game.Gear["Ears"]);
        Assert.Equal(("Ears", RealEarring), (Game.GearSets[^1].Slot, Game.GearSets[^1].Id));
        // Proteus's record of that carrier is dropped, so its teardown on unload won't take the earring off again.
        Assert.Equal(["Ears"], Game.ForgottenCarriers);
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-32")]
    public void UnloadPutBack_OverOurCarrier_DropsTheRecordBeforeTeardown()
    {
        fx.Dispatcher.Run(() => fx.Changes.Equip("Ears", 0, null, 0, 0, nothing: true));
        CarrierLands();
        var report = fx.Dispatcher.Run(() => fx.Changes.PutBack());
        Assert.Equal("restored", report.Gear.Single().Result);
        Assert.Equal(["Ears"], Game.ForgottenCarriers);
        Assert.Null(Game.RecordedCarrierItemId("Ears"));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-34")]
    public async Task Equip_NothingThenItem_ClearsTheEmptiedMark_PutBackNotHeldBack()
    {
        await fx.Post("/actions/equip", """{"slot":"Ears","nothing":true}""");
        await fx.Post("/actions/equip", """{"slot":"Ears","item":777}""");
        Game.Idle = false;
        Game.RetryPending = true;
        var (status, _) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal(200, status);
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-34")]
    public async Task Equip_NothingThenItem_SlotFoundEmpty_IsChanged_NoWrite()
    {
        await fx.Post("/actions/equip", """{"slot":"Ears","nothing":true}""");
        await fx.Post("/actions/equip", """{"slot":"Ears","item":777}""");
        Game.Gear["Ears"] = new Worn(EarsNothing, 0, 0);   // the item was taken off since: not the harness's to restore
        int writes = Count(nameof(IHarnessGame.SetGear));
        var (_, body) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal("changed", body.GetProperty("gear")[0].GetProperty("result").GetString());
        Assert.Equal(writes, Count(nameof(IHarnessGame.SetGear)));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-32")]
    public async Task PutBack_NothingRecord_PlayerChangedSlot_Changed()
    {
        await fx.Post("/actions/equip", """{"slot":"Ears","nothing":true}""");
        Game.Gear["Ears"] = new Worn(5555, 0, 0);
        int writes = Count(nameof(IHarnessGame.SetGear));
        var (_, body) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal("changed", body.GetProperty("gear")[0].GetProperty("result").GetString());
        Assert.Equal(writes, Count(nameof(IHarnessGame.SetGear)));
        Assert.Equal(new Worn(5555, 0, 0), Game.Gear["Ears"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-32")]
    public async Task PutBack_NothingRecord_UnrecordedEmperorsPieceIsChanged()
    {
        // The Emperor's earring in the slot, but Proteus has no record of putting it there: the player's.
        await fx.Post("/actions/equip", """{"slot":"Ears","nothing":true}""");
        Game.Gear["Ears"] = new Worn(EarringCarrier, 0, 0);
        Game.Carriers.Add("Ears");                     // a carrier slot alone never counts
        var (_, body) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal("changed", body.GetProperty("gear")[0].GetProperty("result").GetString());
        Assert.Equal(new Worn(EarringCarrier, 0, 0), Game.Gear["Ears"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-33")]
    public async Task Equip_Nothing_OnEmptySlot_Accepted()
    {
        Game.Gear["Ears"] = new Worn(EarsNothing, 0, 0);
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"Ears","nothing":true}""");
        Assert.Equal(200, status);
        Assert.Equal(EarsNothing, body.GetProperty("previous").GetProperty("item").GetUInt64());
        var (_, pb) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal("restored", pb.GetProperty("gear")[0].GetProperty("result").GetString());
        Assert.Equal(new Worn(EarsNothing, 0, 0), Game.Gear["Ears"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-36")]
    public async Task PutBack_OriginalEmpty_OurCarrierThere_NoWrite()
    {
        Game.Gear["Ears"] = new Worn(EarsNothing, 0, 0);
        await fx.Post("/actions/equip", """{"slot":"Ears","nothing":true}""");
        CarrierLands();
        int writes = Count(nameof(IHarnessGame.SetGear));
        var (_, body) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal("restored", body.GetProperty("gear")[0].GetProperty("result").GetString());
        Assert.Equal(writes, Count(nameof(IHarnessGame.SetGear)));    // the hosted carrier is left on
        Assert.Equal(new Worn(EarringCarrier, 0, 0), Game.Gear["Ears"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-34")]
    public async Task Equip_NothingThenItem_PutBackBringsFirstOriginal()
    {
        await fx.Post("/actions/equip", """{"slot":"Ears","nothing":true}""");
        await fx.Post("/actions/equip", """{"slot":"Ears","item":777}""");
        await fx.Post("/actions/put-back", "{}");
        Assert.Equal(new Worn(RealEarring, 0, 0), Game.Gear["Ears"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-34")]
    public async Task Equip_NothingThenItem_OnEmptyOriginal_PutBackEmptiesItAgain()
    {
        Game.Gear["Ears"] = new Worn(EarsNothing, 0, 0);
        await fx.Post("/actions/equip", """{"slot":"Ears","nothing":true}""");
        await fx.Post("/actions/equip", """{"slot":"Ears","item":777}""");
        int writes = Count(nameof(IHarnessGame.SetGear));
        var (_, body) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal("restored", body.GetProperty("gear")[0].GetProperty("result").GetString());
        Assert.Equal(writes + 1, Count(nameof(IHarnessGame.SetGear)));   // the QA item is taken off
        Assert.Equal(new Worn(EarsNothing, 0, 0), Game.Gear["Ears"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-32")]
    public async Task PutBack_NothingRecord_OtherSlotsCarrierDoesNotCount()
    {
        // Both rings share one item id: a carrier recorded in the LEFT hand never vouches for the right.
        Game.Gear["RFinger"] = new Worn(6139, 0, 0);
        await fx.Post("/actions/equip", """{"slot":"RFinger","nothing":true}""");
        Game.Gear["RFinger"] = new Worn(9295, 0, 0);
        Game.CarrierItemIds["LFinger"] = 9295;
        var (_, body) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal("changed", body.GetProperty("gear")[0].GetProperty("result").GetString());
        Assert.Equal(new Worn(9295, 0, 0), Game.Gear["RFinger"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-35")]
    public async Task Equip_Nothing_UnreadableSlot_503_NoRecord()
    {
        Game.Gear.Remove("Ears");
        var (status, body) = await fx.Post("/actions/equip", """{"slot":"Ears","nothing":true}""");
        Assert.Equal((503, "glamourer-unavailable"), (status, Code(body)));
        Assert.Equal(0, Count(nameof(IHarnessGame.SetGear)));
        Assert.True(fx.Dispatcher.Run(() => fx.Changes.Empty));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-37")]
    public async Task PutBack_WaitsForTheCompositorWhileASlotIsEmptied()
    {
        await fx.Post("/actions/equip", """{"slot":"Ears","nothing":true}""");
        Game.Idle = false;
        var (s1, b1) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal((409, "busy"), (s1, Code(b1)));
        Game.Idle = true;
        Game.RetryPending = true;
        var (s2, b2) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal((409, "busy"), (s2, Code(b2)));
        Game.RetryPending = false;
        var (s3, b3) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal(200, s3);
        Assert.Equal("restored", b3.GetProperty("gear")[0].GetProperty("result").GetString());
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-37")]
    public async Task PutBack_NotHeldBackWithoutAnEmptiedSlot()
    {
        await fx.Post("/actions/equip", """{"slot":"Body","item":500}""");
        Game.Idle = false;
        Game.RetryPending = true;
        var (status, _) = await fx.Post("/actions/put-back", "{}");
        Assert.Equal(200, status);
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-37")]
    public async Task UnloadPutBack_NeverRefused()
    {
        await fx.Post("/actions/equip", """{"slot":"Ears","nothing":true}""");
        Game.Idle = false;
        Game.RetryPending = true;
        var report = fx.Dispatcher.Run(() => fx.Changes.PutBack());
        Assert.Equal("restored", report.Gear.Single().Result);
        Assert.Equal(new Worn(RealEarring, 0, 0), Game.Gear["Ears"]);
    }
}
