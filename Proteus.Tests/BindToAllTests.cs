using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Proteus.Interop;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>Bind to All's rules over the design store, the live copy and the run itself.</summary>
public class BindToAllTests
{
    private static ProteusModBinding Record(string dir = "M", bool on = true, int prio = 7)
    {
        var r = GearRig.Mod(dir, on, prio, ("G1", ["b", "c"]));
        r.Gear.Top = new GearSettingsPreset();
        r.StackOrder = ["G1/b"];
        return r;
    }

    private static PenumbraModSetting Setting(string dir, bool on, int prio) => new()
    {
        ModDirectory = dir, ModName = dir + " name", Enabled = on, Priority = prio, Options = { ["G1"] = ["a"] },
    };

    /// <summary>One whole-character binding that has M, one Proteus-only binding without it, one snapshot without it.</summary>
    private static DesignBindingStore Store()
    {
        var store = new DesignBindingStore();
        void Add(string name, int day, List<ProteusModBinding> mods, List<PenumbraModSetting> character)
        {
            var id = Guid.NewGuid();
            store.Bindings[id] = new DesignBinding
            {
                DesignId = id, DesignName = name, CapturedUtc = new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc),
                Mods = mods, CharacterMods = character,
            };
        }
        Add("whole", 1, [GearRig.Mod("A", true, 1), GearRig.Mod("M", false, 0), GearRig.Mod("Z", true, 2)],
            [Setting("A", true, 1), Setting("M", false, 0), Setting("Hair", true, 9)]);
        Add("proteus", 2, [GearRig.Mod("A", false, 3)], []);
        Add("snapshot", 3, [], [Setting("Hair", true, 9)]);
        return store;
    }

    private static DesignBinding Named(DesignBindingStore s, string name) => s.Bindings.Values.Single(b => b.DesignName == name);
    private static string Json<T>(T v) => JsonSerializer.Serialize(v);

    [Fact]
    [Trait("Plan", "AC-bind-to-all-1")]
    public void PutInDesigns_replaces_and_adds()
    {
        var store = Store();
        var record = Record();
        Assert.Equal(new BindAllPut(3, true), BindToAll.PutInDesigns(store, record, "M name"));
        foreach (var b in store.Bindings.Values)
            Assert.Equal(Json(record), Json(Assert.Single(b.Mods, m => m.ModDirectory == "M")));
        Assert.Equal(["A", "M", "Z"], Named(store, "whole").Mods.Select(m => m.ModDirectory));
    }

    [Fact]
    [Trait("Plan", "AC-bind-to-all-3")]
    public void PutInDesigns_leaves_everything_else_identical()
    {
        static string Rest(DesignBindingStore s) => Json(s.Bindings.Values.Select(b => new
        {
            b.DesignId, b.DesignName, b.CapturedUtc,
            Mods = b.Mods.Where(m => m.ModDirectory != "M"), Character = b.CharacterMods.Where(m => m.ModDirectory != "M"),
        }));
        var store = Store();
        var before = Rest(store);
        BindToAll.PutInDesigns(store, Record(), "M name");
        Assert.Equal(before, Rest(store));
        Assert.False(Named(store, "proteus").HasCharacterSnapshot);
        Assert.Equal(2, store.Version);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-3")]
    public void Both_lists_get_the_same_enabled_priority_and_options()
    {
        var store = Store();
        BindToAll.PutInDesigns(store, Record(), "M name");
        foreach (var name in new[] { "whole", "snapshot" })
        {
            var s = Assert.Single(Named(store, name).CharacterMods, m => m.ModDirectory == "M");
            Assert.Equal((true, 7, "M name"), (s.Enabled, s.Priority, s.ModName));
            Assert.Equal(["b", "c"], s.Options["G1"]);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-2")]
    public void Off_state_is_saved_as_off()
    {
        var store = Store();
        BindToAll.PutInDesigns(store, Record(on: false), "M name");
        Assert.All(store.Bindings.Values, b => Assert.False(b.Mods.Single(m => m.ModDirectory == "M").Enabled));
        Assert.False(Named(store, "snapshot").CharacterMods.Single(m => m.ModDirectory == "M").Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-4")]
    public void Case_and_duplicates_collapse_to_one_record()
    {
        List<ProteusModBinding> mods = [GearRig.Mod("A", true, 1), GearRig.Mod("m", true, 7), GearRig.Mod("Z", true, 1), GearRig.Mod("M", false, 0)];
        var next = BindToAll.Replaced(mods, Record(), addIfMissing: true);
        Assert.Equal(["A", "M", "Z"], next!.Select(m => m.ModDirectory));
        Assert.Equal(7, next![1].Priority);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-5")]
    public void Records_are_not_shared()
    {
        var store = Store();
        var record = Record();
        BindToAll.PutInDesigns(store, record, "M name");
        var held = store.Bindings.Values.Select(b => b.Mods.Single(m => m.ModDirectory == "M")).Append(record).ToList();
        Assert.Equal(4, held.Distinct(ReferenceEqualityComparer.Instance).Count());

        ModMoveMigration.Bindings(store, "M", "M2");
        Assert.All(store.Bindings.Values, b => Assert.Single(b.Mods, m => m.ModDirectory == "M2"));
        Assert.Equal("M", record.ModDirectory);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-18")]
    public void Old_lists_are_not_mutated()
    {
        var store = Store();
        var (mods, character) = (Named(store, "whole").Mods, Named(store, "whole").CharacterMods);
        var (wasMods, wasCharacter) = (Json(mods), Json(character));
        BindToAll.PutInDesigns(store, Record(), "M name");
        Assert.Equal((wasMods, wasCharacter), (Json(mods), Json(character)));
        Assert.NotSame(mods, Named(store, "whole").Mods);

        var gear = new GearBindingStore();
        gear.Set(new GearBinding { Slot = "Legs", ItemId = 1, Mods = [GearRig.Mod("M", false, 0)] });
        var old = gear.All[0].Mods;
        gear.ReplaceMod(Record());
        Assert.False(Assert.Single(old).Enabled);
        Assert.True(Assert.Single(gear.All[0].Mods).Enabled);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-20")]
    public void PutInDesigns_on_an_empty_store_reports_zero()
    {
        var store = new DesignBindingStore();
        Assert.False(BindToAll.DesignsDiffer(store, Record(), "M name"));
        Assert.Equal(new BindAllPut(0, false), BindToAll.PutInDesigns(store, Record(), "M name"));
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-28")]
    public void The_same_record_again_changes_nothing()
    {
        var store = Store();
        Assert.True(BindToAll.DesignsDiffer(store, Record(), "M name"));
        BindToAll.PutInDesigns(store, Record(), "M name");
        var after = Json(store);
        Assert.False(BindToAll.DesignsDiffer(store, Record(), "M name"));
        Assert.Equal(new BindAllPut(3, false), BindToAll.PutInDesigns(store, Record(), "M name"));
        Assert.Equal(after, Json(store));
        Assert.True(BindToAll.DesignsDiffer(store, Record(prio: 8), "M name"));
    }

    [Theory]
    [InlineData(false, false, 5, 5, BindAllBlock.NoCollection)]
    [InlineData(false, true, 0, 0, BindAllBlock.NoCollection)]
    [InlineData(true, true, 5, 5, BindAllBlock.Restoring)]
    [InlineData(true, false, 0, 0, BindAllBlock.Nothing)]
    [InlineData(true, false, 1, 0, BindAllBlock.None)]
    [InlineData(true, false, 0, 1, BindAllBlock.None)]
    [Trait("Plan", "AC-bind-to-all-6")]
    [Trait("Edge", "EDGE-bind-to-all-19")]
    public void Block_matrix(bool collection, bool restoring, int designs, int gear, object expected)
        => Assert.Equal((BindAllBlock)expected, BindToAll.Block(collection, restoring, designs, gear));

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-1")]
    public void A_mod_never_configured_is_off_and_only_a_failed_read_is_no_answer()
    {
        var ok = new PenumbraBridge.ModSettingsSnapshot(true, 4, new() { ["G1"] = ["a"] }, false, false);
        Assert.Equal(ok, BindToAll.LiveState(new(PenumbraBridge.SettingsReadKind.Ok, ok)));
        Assert.Null(BindToAll.LiveState(new(PenumbraBridge.SettingsReadKind.Failed, null)));
        var none = BindToAll.LiveState(new(PenumbraBridge.SettingsReadKind.None, null));
        Assert.Equal((false, 0), (none!.Value.Enabled, none.Value.Priority));
        Assert.Empty(none.Value.Options);
    }

    [Fact]
    [Trait("Plan", "AC-bind-to-all-5")]
    public void GearCounts_counts_saved_bindings_ignoring_case()
    {
        var counts = BindToAll.GearCounts(
        [
            new GearBinding { Slot = "Legs", ItemId = 1, Mods = [GearRig.Mod("M", true, 0), GearRig.Mod("m", true, 0)] },
            new GearBinding { Slot = "Feet", ItemId = 2, Mods = [GearRig.Mod("m", true, 0), GearRig.Mod("N", true, 0)] },
            new GearBinding { Slot = "Body", ItemId = 3, Mods = [GearRig.Mod("M", true, 0)], Session = true },
        ]);
        Assert.Equal((2, 1), (counts["M"], counts["N"]));
    }

    [Fact]
    [Trait("Plan", "AC-bind-to-all-8")]
    [Trait("Edge", "EDGE-bind-to-all-7")]
    public void PutLive_replaces_and_adds()
    {
        var bag = OverlayOverrideBag.Detached();
        var (other, otherGear) = (new OverlayColorOverride(), new OverlayGearOverride());
        bag.Adopt(new(StringComparer.OrdinalIgnoreCase) { ["Other"] = other }, new(StringComparer.OrdinalIgnoreCase) { ["Other"] = otherGear }, []);
        var record = Record();

        BindToAll.PutLive(bag, record);   // not covered before: covered now
        Assert.True(bag.Governs("M"));
        Assert.Equal(Json(record.Colors), Json(bag.Colors!["M"]));
        Assert.Equal(Json(record.Gear), Json(bag.Gear!["M"]));
        Assert.NotSame(record.Colors, bag.Colors!["M"]);
        Assert.Equal(record.StackOrder, bag.StackOrderFor("M"));
        Assert.Same(other, bag.Colors!["Other"]);
        Assert.Same(otherGear, bag.Gear!["Other"]);

        record.StackOrder = [];
        BindToAll.PutLive(bag, record);
        Assert.Null(bag.StackOrderFor("M"));
    }

    // ── The run ─────────────────────────────────────────────────────────────────

    private sealed class RunRig
    {
        public readonly List<string> Calls = [];
        public int Errors;
        public Func<ProteusModBinding?> Capture = () => Record();
        public Func<bool> Changes = () => true;
        public Func<bool> Copy = () => true;
        public Func<BindAllPart> Designs = () => new(3, true);
        public Func<BindAllPart> Gear = () => new(2, true);

        public BindAllResult Run() => BindToAll.Run(
            () => { Calls.Add("capture"); return Capture(); }, _ => Changes(), () => { Calls.Add("copy"); return Copy(); },
            _ => { Calls.Add("designs"); return Designs(); }, _ => { Calls.Add("gear"); return Gear(); }, _ => Errors++);
    }

    [Fact]
    [Trait("Plan", "AC-bind-to-all-7")]
    public void Run_reports_counts_and_outcomes()
    {
        Assert.Equal(new BindAllResult(BindAllOutcome.Saved, 3, 2), new RunRig().Run());
        Assert.Equal(new BindAllResult(BindAllOutcome.SaveFailed, 3, 2), new RunRig { Gear = () => new(2, false) }.Run());
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-1")]
    public void Run_with_no_capture_copies_and_writes_nothing()
    {
        foreach (var capture in new Func<ProteusModBinding?>[] { () => null, () => throw new InvalidOperationException() })
        {
            var r = new RunRig { Capture = capture };
            Assert.Equal(new BindAllResult(BindAllOutcome.Unreadable, 0, 0), r.Run());
            Assert.Equal(["capture"], r.Calls);
        }
    }

    [Fact]
    [Trait("Plan", "AC-bind-to-all-10")]
    [Trait("Edge", "EDGE-bind-to-all-21")]
    public void Run_makes_copies_first_and_stops_when_one_fails()
    {
        var ok = new RunRig();
        ok.Run();
        Assert.Equal(["capture", "copy", "designs", "gear"], ok.Calls);

        var same = new RunRig { Changes = () => false };   // nothing would change: the copies from the last real one stay
        Assert.Equal(BindAllOutcome.Saved, same.Run().Outcome);
        Assert.Equal(["capture", "designs", "gear"], same.Calls);

        foreach (var copy in new Func<bool>[] { () => false, () => throw new IOException() })
        {
            var r = new RunRig { Copy = copy };
            Assert.Equal(BindAllOutcome.CopyFailed, r.Run().Outcome);
            Assert.Equal(["capture", "copy"], r.Calls);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-23")]
    public void Gear_runs_after_a_design_failure_or_throw()
    {
        Assert.Equal(new BindAllResult(BindAllOutcome.SaveFailed, 3, 2), new RunRig { Designs = () => new(3, false) }.Run());
        var thrown = new RunRig { Designs = () => throw new InvalidOperationException() };
        Assert.Equal(new BindAllResult(BindAllOutcome.SaveFailed, 0, 2), thrown.Run());
        Assert.Equal(1, thrown.Errors);
    }

    // ── A repeat click, over the real gear file ─────────────────────────────────

    /// <summary>What the gear half of <c>GearBindingService</c> does, without the service.</summary>
    private static BindAllResult Click(GearBindingStore store, GearBindingFile file, ProteusModBinding record) => BindToAll.Run(
        () => record, store.ModDiffers, file.KeepBindAllCopy, _ => new(0, true),
        r =>
        {
            var put = store.ReplaceMod(r);
            return new(put.Count, put.Changed ? file.SaveNow(store) : file.CatchUp(store));
        }, _ => { });

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-28")]
    public void A_second_click_keeps_the_good_copy_and_retries_a_failed_save()
    {
        using var dir = TempDir.New();
        var path = Path.Combine(dir.Path, "gear_bindings.json");
        var file = new GearBindingFile(path, null);
        var store = file.Load();
        store.Set(new GearBinding { Slot = "Legs", ItemId = 1, Mods = [GearRig.Mod("M", false, 0)] });
        file.SaveNow(store);
        var original = File.ReadAllText(path);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))   // readable, not replaceable
            Assert.Equal(new BindAllResult(BindAllOutcome.SaveFailed, 0, 1), Click(store, file, Record()));
        Assert.Equal(original, File.ReadAllText(path));

        Assert.Equal(new BindAllResult(BindAllOutcome.Saved, 0, 1), Click(store, file, Record()));   // the owed save is written
        Assert.True(Assert.Single(GearBindingStore.Load(path, null).All[0].Mods).Enabled);

        Assert.Equal(BindAllOutcome.Saved, Click(store, file, Record()).Outcome);
        Assert.Equal(original, File.ReadAllText(path + BindToAll.CopySuffix));
    }
}
