using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.GearRig;

namespace Proteus.Tests;

/// <summary>Bind to All on the gear side: the bindings, a worn piece's put-back record and its published colours.</summary>
public class BindToAllGearTests
{
    /// <summary>The mod as it is in the collection now, with a priority-coloured look so records tell apart.</summary>
    private static ProteusModBinding Now(GearRig r, string mod = "M", int rows = 3)
    {
        var s = r.M(mod);
        var b = Mod(mod, s.Enabled, s.Priority, s.Options.Select(kv => (kv.Key, kv.Value.ToArray())).ToArray());
        b.Colors.Top = Enumerable.Range(0, rows).Select(_ => new ColorTableRowPreset()).ToList();
        return b;
    }

    private static int Rows(GearRig r, string mod = "M") => r.Bag.Colors![mod].Top!.Count;
    private static string Json<T>(T v) => JsonSerializer.Serialize(v);

    [Fact]
    [Trait("Plan", "AC-bind-to-all-2")]
    [Trait("Also", "AC-bind-to-all-3")]
    public void Only_listing_bindings_change()
    {
        var r = new GearRig().WithM().WithM("N");
        var shorts = r.Bind(Shorts, switchOffOthers: true, Mod("N", true, 4), Mod("m", false, 0));
        var boots  = r.Bind(Boots, Mod("N", true, 5));
        var (other, without, at) = (Json(shorts.Mods[0]), Json(boots), shorts.CapturedUtc);

        var put = r.Engine.RebindMod(Mod("M", true, 9, ("G1", ["b"])), live: true);

        Assert.Equal(new BindAllPut(1, true), put);
        Assert.Equal((true, 9), (shorts.Mods[1].Enabled, shorts.Mods[1].Priority));
        Assert.Equal(other, Json(shorts.Mods[0]));
        Assert.Equal((true, at), (shorts.SwitchOffOthers, shorts.CapturedUtc));
        Assert.Equal(without, Json(boots));
        Assert.Equal(0, r.StoreSaves);   // the caller saves
    }

    [Fact]
    [Trait("Plan", "AC-bind-to-all-4")]
    public void Rebind_makes_no_write()
    {
        var r = new GearRig().WithM();
        r.Port.Content.Add("M");
        r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
        r.On(Shorts);
        r.PlayerSets("M", s => s.Options["G1"] = ["c"]);
        r.Port.Pinned.Add("M");
        var (writes, unpinned, recomposites, redraws) = (r.Port.Writes.Count, r.Port.Unpinned.Count, r.Port.Recomposites, r.Port.Redraws.Count);

        r.Engine.RebindMod(Now(r), live: true);

        Assert.Equal((writes, unpinned, recomposites, redraws),
            (r.Port.Writes.Count, r.Port.Unpinned.Count, r.Port.Recomposites, r.Port.Redraws.Count));
    }

    [Fact]
    [Trait("Plan", "AC-bind-to-all-8")]
    public void Driven_mod_publishes_the_new_colours()
    {
        var r = new GearRig().WithM();
        r.Bind(Shorts, Mod("M", true, 5));
        r.On(Shorts);
        Assert.Equal(1, Rows(r));
        r.Engine.RebindMod(Now(r), live: true);
        Assert.Equal(3, Rows(r));
        r.AssertLedger();
    }

    [Fact]
    [Trait("Plan", "AC-bind-to-all-8")]
    public void Colours_follow_when_the_record_has_just_changed_hands()
    {
        // The boots switch the others off; the shorts tick M but have it off, seen first already worn, so own no record.
        var r = new GearRig().WithM();
        r.Port.Mod("B", ("G1", ["a"], ["a"]));
        r.Bind(Boots, switchOffOthers: true, Mod("B", true, 1));
        r.On(Boots);
        r.Bind(Shorts, Mod("M", false, 1));
        r.Engine.Republish([Shorts]);
        r.PlayerSets("M", s => s.Enabled = true);

        r.Engine.RebindMod(Now(r), live: true);

        Assert.Equal(Shorts, r.Engine.Ledger["M"].Owner);
        Assert.Equal(Shorts, r.Engine.BagOwnerOf("M"));
        Assert.Equal(3, Rows(r));
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-9")]
    public void Mod_on_before_the_piece()
    {
        foreach (bool changed in new[] { true, false })
        {
            var r = new GearRig().WithM().WithM("N");
            r.Port.Set("M", true, 1, ("G1", ["a"]), ("G2", ["x"]));
            r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])), Mod("N", true, 5));
            r.On(Shorts);
            if (changed) r.PlayerSets("M", s => s.Options["G1"] = ["c"]);
            var others = r.Engine.Ledger["N"];

            r.Engine.RebindMod(Now(r), live: true);
            Assert.Equal(others, r.Engine.Ledger["N"]);
            r.Off(Shorts);

            Assert.Equal((true, changed ? 5 : 1), (r.M().Enabled, r.M().Priority));
            Assert.Equal([changed ? "c" : "a"], Opt(r.M(), "G1"));
            Assert.False(r.M("N").Enabled);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-9")]
    public void Mod_on_before_a_piece_that_had_it_off_stays_as_set()
    {
        var r = new GearRig().WithM();
        r.Port.Set("M", true, 1, ("G1", ["a"]));
        r.Bind(Shorts, Mod("M", false, 1));
        r.On(Shorts);
        r.PlayerSets("M", s => { s.Enabled = true; s.Options["G1"] = ["c"]; });
        r.Engine.RebindMod(Now(r), live: true);
        r.Off(Shorts);
        Assert.True(r.M().Enabled);
        Assert.Equal(["c"], Opt(r.M(), "G1"));
    }

    [Theory]
    [InlineData(false)]   // the piece had it saved as off
    [InlineData(true)]    // the piece switched it on
    [Trait("Plan", "EDGE-bind-to-all-10")]
    public void Mod_off_before_the_piece(bool savedOn)
    {
        var r = new GearRig().WithM();
        r.Bind(Shorts, Mod("M", savedOn, 5, ("G1", ["b"])));
        r.On(Shorts);
        r.PlayerSets("M", s => { s.Enabled = true; s.Priority = 8; s.Options["G1"] = ["c"]; });

        r.Engine.RebindMod(Now(r), live: true);
        r.Off(Shorts);

        Assert.Equal((false, 8), (r.M().Enabled, r.M().Priority));   // off, and the player's settings are not written over
        Assert.Equal(["c"], Opt(r.M(), "G1"));
    }

    [Theory]
    //          kind                  written original turnsOff bringsOn live   adopts
    [InlineData(ClaimKind.Explicit,   false,  false,   false,   true,    true,  true)]
    [InlineData(ClaimKind.Explicit,   false,  true,    true,    true,    true,  true)]    // first seen on, already worn: origin unknown
    [InlineData(ClaimKind.Explicit,   false,  true,    false,   true,    true,  false)]   // known to be on before the piece
    [InlineData(ClaimKind.Explicit,   true,   false,   false,   true,    true,  false)]   // already goes off with it
    [InlineData(ClaimKind.Explicit,   false,  false,   false,   false,   true,  false)]
    [InlineData(ClaimKind.Explicit,   false,  false,   false,   true,    false, false)]
    [InlineData(ClaimKind.Implicit,   false,  false,   false,   true,    true,  false)]
    [Trait("Plan", "EDGE-bind-to-all-10")]
    public void RebindAdopts_truth_table(ClaimKind kind, bool written, bool original, bool turnsOff, bool bringsOn, bool liveOn, bool adopts)
    {
        static ModSettingState State(bool on) => ModSettingState.Unset with { Enabled = on };
        var entry = new LedgerEntry(State(original), State(written), new HashSet<string>(), Shorts, kind, Guid.Empty, turnsOff);
        Assert.Equal(adopts, GearBindingPlanner.RebindAdopts(entry, bringsOn, State(liveOn)));
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-10")]
    public void Seen_on_at_load_then_off_by_another_piece_ends_off()
    {
        var r = new GearRig().WithM();
        r.Port.Set("M", true, 1, ("G1", ["a"]));
        r.Bind(Shorts, Mod("M", true, 1, ("G1", ["a"])));
        r.Engine.Republish([Shorts]);          // worn at load, M already on
        r.Bind(Boots, Mod("M", false, 1));
        r.On(Boots);                           // the boots have it off
        var e = r.Engine.Ledger["M"];
        Assert.Equal((Boots, true, true, false), (e.Owner, e.TurnsOff, e.Original.Enabled, e.Written.Enabled));
        r.PlayerSets("M", s => s.Enabled = true);

        r.Engine.RebindMod(Now(r), live: true);
        r.Off(Boots);
        r.Off(Shorts);
        Assert.False(r.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-10")]
    public void A_record_from_another_collection_is_not_adopted()
    {
        var r = new GearRig().WithM();
        r.Bind(Shorts, Mod("M", false, 5));
        r.On(Shorts);
        var old = r.Engine.Ledger["M"];
        r.Port.Coll = Guid.NewGuid();
        r.PlayerSets("M", s => s.Enabled = true);

        r.Engine.RebindMod(Now(r), live: true);

        // A fresh record for the collection in use, which knows nothing of the old one's "before".
        var e = r.Engine.Ledger["M"];
        Assert.NotEqual(old.Collection, e.Collection);
        Assert.Equal((r.Port.Coll, true), (e.Collection, e.Original.Enabled));
        r.Off(Shorts);
        Assert.False(r.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-11")]
    public void Held_back_colours_stay_held_back()
    {
        var r = new GearRig().WithM();
        r.Port.Set("M", true, 1);
        var b = new GearBinding { Slot = Shorts.Slot, ItemId = Shorts.ItemId, Mods = [Mod("M", true, 1)] };
        r.Engine.Recapture(Shorts, b, wornNow: true);
        Assert.Null(r.Engine.BagOwnerOf("M"));
        r.Engine.RebindMod(Now(r), live: true);
        Assert.Null(r.Engine.BagOwnerOf("M"));
        Assert.False(r.Bag.Governs("M"));
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-12")]
    public void Remaining_piece_keeps_the_new_state()
    {
        var r = new GearRig().WithM();
        r.Bind(Boots, Mod("M", true, 2, ("G1", ["a"])));
        r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
        r.On(Boots);
        r.On(Shorts);
        r.PlayerSets("M", s => s.Options["G1"] = ["c"]);
        r.Engine.RebindMod(Now(r), live: true);
        r.Off(Shorts);
        Assert.Equal((true, 5), (r.M().Enabled, r.M().Priority));
        Assert.Equal(["c"], Opt(r.M(), "G1"));
        Assert.Equal(3, Rows(r));
        r.Off(Boots);
        Assert.False(r.M().Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-13")]
    public void Unreadable_settings_save_the_store_and_keep_the_ledger()
    {
        var r = new GearRig().WithM();
        var b = r.Bind(Shorts, Mod("M", false, 5));
        r.On(Shorts);
        r.PlayerSets("M", s => s.Enabled = true);
        var (record, entry) = (Now(r), r.Engine.Ledger["M"]);
        r.Port.SettingsUnreadable = true;
        Assert.Equal(new BindAllPut(1, true), r.Engine.RebindMod(record, live: true));
        Assert.True(b.Mods[0].Enabled);
        Assert.Equal(entry, r.Engine.Ledger["M"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-14")]
    public void While_off_only_the_bindings_change()
    {
        var r = new GearRig().WithM();
        var b = r.Bind(Shorts, Mod("M", false, 5));
        r.On(Shorts);
        r.PlayerSets("M", s => s.Enabled = true);
        var (entry, publishes, reads) = (r.Engine.Ledger["M"], r.ColorPublishes, r.Port.SettingsReads);
        Assert.Equal(new BindAllPut(1, true), r.Engine.RebindMod(Now(r), live: false));
        Assert.True(b.Mods[0].Enabled);
        Assert.Equal(entry, r.Engine.Ledger["M"]);
        Assert.Equal((publishes, reads), (r.ColorPublishes, r.Port.SettingsReads));
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-15")]
    public void Session_binding_follows_and_is_not_counted()
    {
        var r = new GearRig().WithM();
        r.Port.FakeObserver = new FakeGearObserver { Recording = true };
        var b = new GearBinding { Slot = Shorts.Slot, ItemId = Shorts.ItemId, Mods = [Mod("M", false, 5)] };
        Assert.Equal(SessionAdd.Added, r.Store.TryAddSession(b));
        r.On(Shorts);
        Assert.False(r.Store.ModDiffers(Mod("M", true, 9)));

        Assert.Equal(new BindAllPut(0, false), r.Engine.RebindMod(Mod("M", true, 9), live: true));
        Assert.Equal(9, b.Mods[0].Priority);
        Assert.Equal(0, r.StoreSaves);
        r.Engine.QuiesceHarness(featureOn: true);
        Assert.Empty(r.Engine.InvariantViolations());
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-20")]
    public void No_listing_binding_counts_zero()
    {
        var r = new GearRig().WithM().WithM("N");
        r.Bind(Shorts, Mod("N", true, 5));
        Assert.False(r.Store.ModDiffers(Mod("M", true, 9)));
        Assert.Equal(new BindAllPut(0, false), r.Engine.RebindMod(Mod("M", true, 9), live: true));
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-22")]
    public void After_a_failed_update_the_worn_piece_uses_the_new_record()
    {
        var r = new GearRig().WithM();
        r.Bind(Boots, Mod("M", true, 2, ("G1", ["a"])));
        r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
        r.On(Boots);
        r.On(Shorts);

        // An Update of the boots while Penumbra doesn't answer: the store has a new binding, the worn piece the old one.
        r.Port.SettingsUnreadable = true;
        Assert.False(r.Engine.Recapture(Boots, new GearBinding { Slot = Boots.Slot, ItemId = Boots.ItemId, Mods = [Mod("M", true, 2, ("G1", ["a"]))] }));
        r.Port.SettingsUnreadable = false;
        Assert.NotSame(r.Store.Find(Boots), r.Engine.ActiveFor(Boots)!.Binding);

        var record = Mod("M", true, 9, ("G1", ["c"]));
        record.Colors.Top = [new(), new(), new()];
        r.Engine.RebindMod(record, live: true);
        r.Off(Shorts);   // handed over to the boots, in the new state

        Assert.Equal((true, 9), (r.M().Enabled, r.M().Priority));
        Assert.Equal(["c"], Opt(r.M(), "G1"));
        Assert.Equal(3, Rows(r));
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-22")]
    public void A_harness_snapshot_from_before_an_update_gets_the_record_too()
    {
        var r = new GearRig().WithM();
        var old = r.Bind(Shorts, Mod("M", true, 5));
        r.On(Shorts);
        r.Port.FakeObserver = new FakeGearObserver { Recording = true };
        r.Engine.Recapture(Shorts, new GearBinding { Slot = Shorts.Slot, ItemId = Shorts.ItemId, Mods = [Mod("M", true, 5)] });
        Assert.NotSame(old, r.Store.Find(Shorts));   // only the snapshot still holds the old one
        r.Engine.RebindMod(Mod("M", true, 9), live: true);
        Assert.Equal(9, old.Mods[0].Priority);
    }
}
