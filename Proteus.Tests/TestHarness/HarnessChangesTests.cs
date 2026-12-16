using System;
using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using Proteus.Interop;
using Proteus.Services;
using Proteus.TestHarness;
using Xunit;

namespace Proteus.Tests.TestHarness;

[Collection(HarnessTimingCollection.Name)]
public class HarnessChangesTests : IDisposable
{
    private readonly HarnessFixture fx = new();
    private FakeGame Game => fx.Game;
    private HarnessChanges C => fx.Changes;
    private Guid Coll => Game.Collection!.Value;

    public void Dispose() => fx.Dispose();

    private ChangeResult Equip(string slot, ulong id, (int, int)? requested = null) => fx.Dispatcher.Run(() => C.Equip(slot, id, requested));
    private ChangeResult Hold(string dir, bool? enabled, int? priority = null) => fx.Dispatcher.Run(() => C.Hold(Coll, dir, enabled, priority));
    private PutBackReport PutBack() => fx.Dispatcher.Run(C.PutBack);
    private GearRecord Record(string slot) => fx.Dispatcher.Run(() => RecordOf(slot));
    private GearRecord RecordOf(string slot)
    {
        var field = typeof(HarnessChanges).GetField("gear", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return ((Dictionary<string, GearRecord>)field.GetValue(C)!)[slot];
    }

    private static PenumbraBridge.SettingsRead Ok(bool enabled, int priority, Dictionary<string, List<string>>? options = null, bool temporary = false)
        => new(PenumbraBridge.SettingsReadKind.Ok,
               new PenumbraBridge.ModSettingsSnapshot(enabled, priority, options ?? new(), false, temporary));

    // [EDGE-harness-equip-10]
    [Fact]
    public void EquipTwice_PutBackBringsFirstOriginal()
    {
        Game.Gear["Body"] = new Worn(111, 3, 0);
        Assert.Equal(200, Equip("Body", 500).Status);
        Assert.Equal(200, Equip("Body", 600).Status);
        Assert.Equal(new Worn(111, 3, 0), Record("Body").Original);
        var r = PutBack();
        Assert.Equal("restored", Assert.Single(r.Gear).Result);
        Assert.Equal(new Worn(111, 3, 0), Game.Gear["Body"]);
    }

    // [AC-harness-equip-6] [EDGE-harness-equip-11]
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SlotChangedSince_Changed_NotWritten(bool itemChanged)
    {
        Equip("Body", 500);
        Game.Gear["Body"] = itemChanged ? new Worn(777, 0, 0) : new Worn(500, 4, 0);
        int sets = Game.GearSets.Count;
        var r = PutBack();
        Assert.Equal("changed", Assert.Single(r.Gear).Result);
        Assert.Equal(sets, Game.GearSets.Count);
        Assert.Empty(PutBack().Gear);
    }

    // [EDGE-harness-equip-13]
    [Fact]
    public void PutBack_GlamourerDown_FailedKept_RetrySucceeds()
    {
        Game.Gear["Legs"] = new Worn(42, 1, 2);
        Equip("Legs", 500);
        Game.GlamourerUp = false;
        var first = PutBack();
        Assert.Equal(new UndoEntry("Legs", "failed", "glamourer-unavailable"), Assert.Single(first.Gear));
        Game.GlamourerUp = true;
        Assert.Equal("restored", Assert.Single(PutBack().Gear).Result);
        Assert.Equal(new Worn(42, 1, 2), Game.Gear["Legs"]);
    }

    // [EDGE-harness-equip-16]
    [Fact]
    public void NothingId_RestoredVerbatim()
    {
        Game.Gear["Head"] = new Worn(4294967164, 0, 0);
        Equip("Head", 500);
        PutBack();
        Assert.Equal(("Head", 4294967164UL, (byte)0, (byte)0), Game.GearSets.Last());
    }

    // [EDGE-harness-equip-17]
    [Fact]
    public void Dyes_EquipZero_PutBackExact()
    {
        Game.Gear["Feet"] = new Worn(77, 3, 7);
        Equip("Feet", 500);
        Assert.Equal(("Feet", 500UL, (byte)0, (byte)0), Game.GearSets[0]);
        PutBack();
        Assert.Equal(("Feet", 77UL, (byte)3, (byte)7), Game.GearSets[1]);
    }

    // [EDGE-harness-equip-40]
    [Fact]
    public void Applied_IsReadBack_NormalisedIdNotChanged()
    {
        Game.Normalise = (_, _) => 40000;
        var id = HarnessGear.CustomId("Body", 317, 2);
        Equip("Body", id, (317, 2));
        Assert.Equal(40000UL, Record("Body").Applied.Item);
        Assert.True(Record("Body").Verified);
        Assert.Equal("restored", Assert.Single(PutBack().Gear).Result);

        Game.Normalise = (_, i) => i;
        Game.GearReadsBeforeFailure = 1;   // the gate read works, the read-back fails
        var r = Equip("Hands", 900);
        Game.GearReadsBeforeFailure = -1;
        var body = (Dictionary<string, object?>)r.Body!;
        Assert.Equal(false, body["readBack"]);
        Assert.False(Record("Hands").Verified);
        Assert.Equal(new Worn(900, 0, 0), Record("Hands").Applied);
    }

    // [EDGE-harness-equip-48]
    [Fact]
    public void Unverified_PutBackRestores_NotChanged()
    {
        Game.Gear["Body"] = new Worn(111, 3, 0);
        Game.GearReadsBeforeFailure = 1;
        Equip("Body", 500);
        Game.GearReadsBeforeFailure = -1;
        Assert.Equal(new Worn(500, 0, 0), Record("Body").Applied);
        Game.Gear["Body"] = new Worn(888, 5, 6);
        Assert.Equal("restored", Assert.Single(PutBack().Gear).Result);
        Assert.Equal(new Worn(111, 3, 0), Game.Gear["Body"]);
    }

    // [EDGE-harness-equip-48] approval guard: an unverified slot now holding a carrier is never overwritten.
    [Fact]
    public void Unverified_CarrierSinceEquip_Changed()
    {
        Game.GearReadsBeforeFailure = 1;
        Equip("RFinger", 500);
        Game.GearReadsBeforeFailure = -1;
        Game.Carriers.Add("RFinger");
        Game.Gear["RFinger"] = new Worn(9999, 0, 0);
        int sets = Game.GearSets.Count;
        Assert.Equal("changed", Assert.Single(PutBack().Gear).Result);
        Assert.Equal(sets, Game.GearSets.Count);
    }

    // [EDGE-harness-equip-49]
    [Fact]
    public void WornDecodesToRequested_Restored_OtherModel_Changed()
    {
        Game.Normalise = (_, _) => 40000;
        Equip("Body", HarnessGear.CustomId("Body", 317, 2), (317, 2));
        Game.Gear["Body"] = new Worn(0x102020000013D, 0, 0);
        Assert.Equal("restored", Assert.Single(PutBack().Gear).Result);

        Equip("Body", HarnessGear.CustomId("Body", 317, 2), (317, 2));
        Game.Gear["Body"] = new Worn(HarnessGear.CustomId("Body", 317, 3), 0, 0);
        int sets = Game.GearSets.Count;
        Assert.Equal("changed", Assert.Single(PutBack().Gear).Result);
        Assert.Equal(sets, Game.GearSets.Count);
    }

    // [EDGE-harness-equip-49] approval guard: the model matches but a dye changed: still changed.
    [Fact]
    public void WornDecodesToRequested_DyeChanged_Changed()
    {
        Game.Normalise = (_, _) => 40000;
        Equip("Body", HarnessGear.CustomId("Body", 317, 2), (317, 2));
        Game.Gear["Body"] = new Worn(0x102020000013D, 9, 0);
        Assert.Equal("changed", Assert.Single(PutBack().Gear).Result);
    }

    // [AC-harness-equip-9]
    [Fact]
    public void Equip_RecordKeepsRequested()
    {
        Equip("Body", HarnessGear.CustomId("Body", 317, 2), (317, 2));
        Equip("Legs", 12345);
        Assert.Equal((317, 2), Record("Body").Requested);
        Assert.Null(Record("Legs").Requested);
    }

    // [AC-harness-equip-4] [EDGE-harness-equip-20]
    [Fact]
    public void Hold_NoSettings_Base_PutBackClears()
    {
        var r = Hold("Equinox", null, 1000);
        Assert.Equal(200, r.Status);
        var set = Assert.Single(Game.HoldSets);
        Assert.False(set.Enabled);
        Assert.Equal(1000, set.Priority);
        Assert.Empty(set.Options);
        var put = PutBack();
        Assert.Equal("cleared", Assert.Single(put.Holds).Result);
        Assert.Empty(Game.Temporary);
        Assert.True(put.RedrawRequested);
    }

    // [AC-harness-equip-4]
    [Fact]
    public void Hold_KeepsOptions()
    {
        var options = new Dictionary<string, List<string>> { ["Colour"] = ["Red"], ["Parts"] = ["Top", "Skirt"] };
        Game.Settings["Equinox"] = Ok(true, 530, options);
        Hold("Equinox", false);
        var set = Assert.Single(Game.HoldSets);
        Assert.False(set.Enabled);
        Assert.Equal(530, set.Priority);
        Assert.Equal(options, set.Options);
        Assert.Equal(HarnessChanges.HoldSource, set.Source);
        Assert.Equal(HarnessChanges.HoldKey, set.Key);
        Assert.Equal(1, Game.RedrawRequests);
    }

    // [AC-harness-equip-5] [EDGE-harness-equip-18]
    [Fact]
    public void HeldByDesignBinding_Refused_SweepUsesOnlyHoldKey()
    {
        Game.Temporary[(Coll, "Equinox")] = new PenumbraBridge.TemporaryHold(true, false, DesignBindingService.TemporarySource, true, 5);
        Game.TemporaryKeys[(Coll, "Equinox")] = DesignBindingService.TemporaryKey;
        var r = Hold("Equinox", false);
        Assert.Equal((409, "held-elsewhere"), (r.Status, r.Code));
        Assert.Empty(Game.HoldSets);
        PutBack();
        Assert.All(Game.Sweeps, s => Assert.Equal(HarnessChanges.HoldKey, s.Key));
        Assert.True(Game.Temporary.ContainsKey((Coll, "Equinox")));
    }

    // [EDGE-harness-equip-19]
    [Fact]
    public void PositiveLock_HeldElsewhere_RealSource()
    {
        Game.Temporary[(Coll, "Equinox")] = new PenumbraBridge.TemporaryHold(true, true, "OtherPlugin", false, 0);
        var r = Hold("Equinox", false);
        Assert.Equal((409, "held-elsewhere"), (r.Status, r.Code));
        Assert.Contains("OtherPlugin", r.Message);
    }

    // [EDGE-harness-equip-21]
    [Fact]
    public void SecondHold_Merges_BeforeKept()
    {
        Game.Settings["Equinox"] = Ok(true, 530);
        Hold("Equinox", false);
        Game.Settings["Equinox"] = Ok(false, 530, temporary: true);
        Hold("Equinox", null, 2000);
        var last = Game.HoldSets.Last();
        Assert.False(last.Enabled);
        Assert.Equal(2000, last.Priority);
        var before = (Dictionary<string, object?>)Hold("Equinox", null, 2001).Body!;
        Assert.Contains("enabled = True", before["before"]!.ToString());
        Assert.Contains("priority = 530", before["before"]!.ToString());
    }

    // [EDGE-harness-equip-22]
    [Fact]
    public void HoldReplaced_Changed_NoClear()
    {
        Hold("Equinox", false);
        Game.Temporary[(Coll, "Equinox")] = new PenumbraBridge.TemporaryHold(true, false, "Glamourer", true, 1);
        Game.TemporaryKeys[(Coll, "Equinox")] = 12;   // Glamourer's own key: our sweep never reaches it
        var r = PutBack();
        Assert.Equal("changed", Assert.Single(r.Holds).Result);
        Assert.Equal("Glamourer", Game.Temporary[(Coll, "Equinox")].Source);
        Assert.DoesNotContain(Game.Calls, c => c.Member == nameof(IHarnessGame.ClearHold));
    }

    // [EDGE-harness-equip-23]
    [Fact]
    public void HoldRemoved_Gone()
    {
        Hold("Equinox", false);
        Game.Temporary.Clear();
        Assert.Equal("gone", Assert.Single(PutBack().Holds).Result);

        Hold("Other", false);
        Game.ClearHoldAnswer = "ModMissing";
        Assert.Equal("gone", Assert.Single(PutBack().Holds).Result);
    }

    // [EDGE-harness-equip-24]
    [Fact]
    public void CollectionSwitched_ClearRecorded_SweepBoth()
    {
        var first = Coll;
        Hold("Equinox", false);
        Game.Collection = Guid.Parse("99999999-2222-3333-4444-555555555555");
        var r = PutBack();
        Assert.Equal("cleared", Assert.Single(r.Holds).Result);
        Assert.Contains(Game.Sweeps, s => s.Collection == first);
        Assert.Contains(Game.Sweeps, s => s.Collection == Game.Collection);
    }

    // [AC-harness-equip-6] [EDGE-harness-equip-28]
    [Fact]
    public void PutBack_PartialFailure_RetriesOnlyFailed()
    {
        Equip("Body", 500);
        Equip("Legs", 600);
        Game.SetGearAnswer = (slot, _) => slot == "Legs" ? "ActorNotFound" : null;
        var r = PutBack();
        Assert.Equal(["restored", "failed"], r.Gear.Select(g => g.Result));
        Assert.Equal("ActorNotFound", r.Gear[1].Code);
        Game.SetGearAnswer = (_, _) => null;
        var again = PutBack();
        Assert.Equal(new UndoEntry("Legs", "restored"), Assert.Single(again.Gear));
        Assert.Empty(PutBack().Gear);
    }

    // [EDGE-harness-equip-29]
    [Fact]
    public void PutBack_EntryThrows_OthersUndone()
    {
        Equip("Body", 500);
        Equip("Legs", 600);
        Game.OnSetGear = slot => { if (slot == "Body") throw new InvalidOperationException("boom"); };
        var r = PutBack();
        Assert.Equal(new UndoEntry("Body", "failed", "internal"), r.Gear[0]);
        Assert.Equal("restored", r.Gear[1].Result);
    }

    // [EDGE-harness-equip-30]
    [Fact]
    public void LeftoverOwnHold_Ours_Swept()
    {
        Game.Temporary[(Coll, "Equinox")] = new PenumbraBridge.TemporaryHold(true, false, HarnessChanges.HoldSource, false, 0);
        Game.TemporaryKeys[(Coll, "Equinox")] = HarnessChanges.HoldKey;
        Game.Temporary[(Coll, "Leftover")] = new PenumbraBridge.TemporaryHold(true, false, HarnessChanges.HoldSource, false, 0);
        Game.TemporaryKeys[(Coll, "Leftover")] = HarnessChanges.HoldKey;
        var r = Hold("Equinox", true);
        Assert.Equal(200, r.Status);
        Assert.Contains("temporary = True", ((Dictionary<string, object?>)r.Body!)["before"]!.ToString());
        PutBack();
        Assert.Empty(Game.Temporary);
    }

    // [EDGE-harness-equip-44]
    [Fact]
    public void Sweep_Success_RequestsRedraw_NothingChanged_DoesNot()
    {
        Game.TemporaryKeys[(Coll, "Leftover")] = HarnessChanges.HoldKey;
        Game.Temporary[(Coll, "Leftover")] = new PenumbraBridge.TemporaryHold(true, false, HarnessChanges.HoldSource, false, 0);
        var r = PutBack();
        Assert.Equal("ok", r.Sweep);
        Assert.True(r.RedrawRequested);
        var quiet = PutBack();
        Assert.Equal("ok", quiet.Sweep);
        Assert.False(quiet.RedrawRequested);
        Game.PenumbraUp = false;
        Assert.Equal("skipped", PutBack().Sweep);
    }

    // [EDGE-harness-equip-36]
    [Fact]
    public void HoldKey_DistinctFromDesignBinding()
    {
        Assert.True(HarnessChanges.HoldKey < 0);
        Assert.NotEqual(DesignBindingService.TemporaryKey, HarnessChanges.HoldKey);
        Assert.NotEqual(DesignBindingService.LegacyTemporaryKey, HarnessChanges.HoldKey);
        Assert.NotEqual(DesignBindingService.TemporarySource, HarnessChanges.HoldSource);
    }

    // [AC-harness-equip-1]
    [Fact]
    public void ChangeMembers_RunOnFrameworkThread()
    {
        Equip("Body", 500);
        Hold("Equinox", false);
        PutBack();
        string[] members = [nameof(IHarnessGame.GearNow), nameof(IHarnessGame.SetGear), nameof(IHarnessGame.QueryHold),
                            nameof(IHarnessGame.ReadSettings), nameof(IHarnessGame.SetHold), nameof(IHarnessGame.ClearHold),
                            nameof(IHarnessGame.SweepHolds), nameof(IHarnessGame.RequestRedraw)];
        var calls = Game.Calls.Where(c => members.Contains(c.Member)).ToList();
        Assert.Equal(members.Length, calls.Select(c => c.Member).Distinct().Count());
        Assert.All(calls, c => Assert.Equal(fx.Dispatcher.ThreadId, c.Thread));
    }

    // [AC-harness-equip-6] [EDGE-harness-equip-28] holds: only failures stay recorded, and a retry clears them.
    [Fact]
    public void PutBack_HoldFailures_Kept_RetryClears()
    {
        Hold("Equinox", false);
        Game.SweepAnswer = (_, _) => "NothingChanged";   // keep the hold for the retries: the sweep is tested apart
        Game.QueryFails = true;
        Assert.Equal(new UndoEntry("Equinox", "failed", "penumbra-unavailable"), Assert.Single(PutBack().Holds));
        Game.QueryFails = false;
        Game.ClearHoldAnswer = "InvalidArgument";
        Assert.Equal(new UndoEntry("Equinox", "failed", "InvalidArgument"), Assert.Single(PutBack().Holds));
        Game.ClearHoldAnswer = null;
        Assert.Equal("cleared", Assert.Single(PutBack().Holds).Result);
        Assert.Empty(PutBack().Holds);
    }

    // [EDGE-harness-equip-29] a hold entry that throws: failed/internal, the gear is still put back.
    [Fact]
    public void PutBack_HoldThrows_GearStillRestored()
    {
        Equip("Body", 500);
        Hold("Equinox", false);
        Game.ClearHoldThrows = true;
        var r = PutBack();
        Assert.Equal(new UndoEntry("Equinox", "failed", "internal"), Assert.Single(r.Holds));
        Assert.Equal("restored", Assert.Single(r.Gear).Result);
    }

    // [AC-harness-equip-6] a sweep Penumbra refuses, or that throws, is reported failed.
    [Fact]
    public void Sweep_Refused_Or_Throws_Failed()
    {
        Game.SweepAnswer = (_, _) => "CollectionMissing";
        Assert.Equal("failed", PutBack().Sweep);
        Game.SweepAnswer = (_, _) => throw new InvalidOperationException("ipc gone");
        Assert.Equal("failed", PutBack().Sweep);
    }

    // [EDGE-harness-equip-13] a slot Glamourer's state leaves out is unknown: no equip, no made-up original.
    [Fact]
    public void Equip_SlotMissingFromState_503_NoRecord()
    {
        Game.Gear.Remove("Body");
        var r = Equip("Body", 500);
        Assert.Equal((503, "glamourer-unavailable"), (r.Status, r.Code));
        Assert.Empty(Game.GearSets);
        Assert.True(C.Empty);
    }

    // [EDGE-harness-equip-13] at put-back, a slot missing from the state is failed and kept, never set to Nothing.
    [Fact]
    public void PutBack_SlotMissingFromState_FailedKept()
    {
        Equip("Body", 500);
        Game.Gear.Remove("Body");
        int sets = Game.GearSets.Count;
        Assert.Equal(new UndoEntry("Body", "failed", "glamourer-unavailable"), Assert.Single(PutBack().Gear));
        Assert.Equal(sets, Game.GearSets.Count);
    }

    // ── gear bindings: the quiesce and the release (D16, D28, D31) ─────────

    private int Warnings(string fragment)
        => fx.Log.ReceivedCalls().Count(c => c.GetMethodInfo().Name == "Warning"
                                             && c.GetArguments().OfType<string>().Any(s => s.Contains(fragment)));

    /// <summary>A permanent write the gear-binding observer wrapped, with something else recorded first.</summary>
    private void GearWrite(string mod, PermanentSetting now, bool mark = true)
    {
        var obs = new HarnessGearWriteObserver(C);
        fx.Dispatcher.Run(() =>
        {
            Assert.Null(obs.Before(Coll, mod));
            Game.Permanent[mod] = now;
            if (mark) obs.After(Coll, mod);
            else C.Bindings.NoteExternalPermanent(Coll, mod, PermanentSetting.Inherits);
        });
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-51")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Put_back_releases_gear_in_finally_when_a_step_throws()
    {
        Equip("Body", 500);
        GearWrite("M", new PermanentSetting(true, 5));
        Game.SweepAnswer = (_, _) => "Success";
        Game.RequestRedrawThrows = true;
        Assert.Throws<InvalidOperationException>(PutBack);
        Assert.Equal(1, Game.GearQuiesces);
        Assert.Equal([false], Game.GearReleases);
        Assert.False(Game.GearHeldValue);
        Assert.True(C.Bindings.HasSession);
        Assert.Equal(1, Warnings("stopped part-way"));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-51")]
    [Trait("Plan", "EDGE-gear-bindings-32")]
    public void Put_back_with_throwing_quiesce_releases_and_answers_zero_counts()
    {
        Equip("Body", 500);
        Game.QuiesceThrows = QuiesceThrow.BeforeHeld;
        var r = PutBack();
        Assert.Equal(1, Warnings("quiesce failed"));
        Assert.Equal([true], Game.GearReleases);
        Assert.Equal(new GearBindingPutBack("none", 0, 0, 0, false, true, "armed"), r.GearBinding);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Plan", "EDGE-gear-bindings-51")]
    [Trait("Plan", "EDGE-gear-bindings-32")]
    [Trait("Plan", "AC-gear-bindings-10")]
    public void Put_back_with_quiesce_throwing_after_held_answers_unknown_counts(bool heldThrows)
    {
        Equip("Body", 500);
        if (heldThrows) { Game.QuiesceThrows = QuiesceThrow.BeforeHeld; Game.HeldThrows = true; }
        else Game.QuiesceThrows = QuiesceThrow.AfterHeld;
        var r = PutBack();
        Assert.Equal(1, Warnings("quiesce failed"));
        Assert.Single(Game.GearReleases);
        Assert.False(Game.GearHeldValue);
        Assert.Equal(new GearBindingPutBack(null, null, null, null, null, true, "armed"), r.GearBinding);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-51")]
    public void Put_back_completed_releases_with_true()
    {
        Equip("Body", 500);
        var r = PutBack();
        Assert.Equal(1, Game.GearQuiesces);
        Assert.Equal([true], Game.GearReleases);
        Assert.Equal("armed", r.GearBinding.Release);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-51")]
    public void Put_back_with_only_harness_state_quiesces_and_releases()
    {
        Game.GearHarnessStateValue = true;
        Assert.True(C.Empty);
        var r = PutBack();
        Assert.Equal(1, Game.GearQuiesces);
        Assert.Equal([true], Game.GearReleases);
        Assert.True(r.GearBinding.Quiesced);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-51")]
    [Trait("Plan", "EDGE-gear-bindings-32")]
    public void Put_back_with_nothing_recorded_and_no_harness_state_neither_quiesces_nor_releases()
    {
        var r = PutBack();
        Assert.Equal(0, Game.GearQuiesces);
        Assert.Empty(Game.GearReleases);
        Assert.Equal(GearBindingPutBack.None, r.GearBinding);
        Assert.Equal(("none", false), (r.GearBinding.Release, r.GearBinding.Quiesced));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-66")]
    public void Put_back_with_gear_write_still_recorded_releases_with_false()
    {
        // A gear-marked entry whose restore fails.
        Equip("Body", 500);
        GearWrite("M", new PermanentSetting(true, 5));
        Game.PermanentWriteAnswer = "failed-x";
        var r = PutBack();
        Assert.Equal("failed", Assert.Single(r.Binding!.Permanent).Result);
        Assert.Equal([false], Game.GearReleases);
        Assert.Equal("owed", r.GearBinding.Release);
        Assert.Equal(1, Warnings("waits for the next put-back"));
        Game.PermanentWriteAnswer = null;
        Assert.Equal("armed", PutBack().GearBinding.Release);
        Assert.Equal([false, true], Game.GearReleases);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-66")]
    public void Put_back_with_only_a_failing_non_gear_entry_releases_with_true()
    {
        Equip("Body", 500);
        GearWrite("Other", new PermanentSetting(true, 5), mark: false);
        Game.PermanentWriteAnswer = "failed-x";
        var r = PutBack();
        Assert.Equal("failed", Assert.Single(r.Binding!.Permanent).Result);
        Assert.Equal([true], Game.GearReleases);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-66")]
    public void Put_back_skipping_a_half_recorded_session_with_a_gear_write_releases_with_false()
    {
        Equip("Body", 500);
        GearWrite("M", new PermanentSetting(true, 5));
        var r = fx.Dispatcher.Run(() => C.PutBack(skipHalfRecordedBinding: true));
        Assert.Equal("skipped-settling", r.Binding!.Glamourer);
        Assert.Equal([false], Game.GearReleases);
        Assert.Equal("owed", r.GearBinding.Release);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-66")]
    public void Put_back_abandoning_a_changed_look_drops_gear_writes_and_releases_with_true()
    {
        var design = Guid.Parse("dddddddd-0000-0000-0000-000000000003");
        Game.DesignNames[design] = "Look";
        Game.ApplyEffects[design] = () => Game.GlamourerNow = FakeGame.GlamState(("Body", 100), ("Legs", 555));
        var (error, pending) = fx.Dispatcher.Run(() => C.Bindings.BeginApply(design, false, C.EquipsRecorded));
        Assert.Null(error);
        fx.Dispatcher.Run(() => C.Bindings.FinishApply(pending!, settled: true));
        GearWrite("M", new PermanentSetting(true, 5));
        Game.GlamourerNow = FakeGame.GlamState(("Body", 100), ("Legs", 777));   // the look changed since
        var r = PutBack();
        Assert.Equal("changed", r.Binding!.Glamourer);
        Assert.False(C.Bindings.GearWritesRecorded);
        Assert.Equal([true], Game.GearReleases);
        Assert.Equal("armed", r.GearBinding.Release);
    }
}
