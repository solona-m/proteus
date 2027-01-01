using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>How both binding stores reach the disk: owed until written, newest wins, one rolling copy.</summary>
public class PendingJsonFileTests
{
    private sealed class Rig : IDisposable
    {
        private readonly TempDir dir = TempDir.New();
        public readonly List<string> Failures = [];
        public readonly PendingJsonFile File;
        public string Path => System.IO.Path.Combine(dir.Path, "store.json");
        public string Copy => Path + ".before.bak";
        public string Folder => dir.Path;

        public Rig() => File = new PendingJsonFile(Path, (what, _) => { lock (Failures) Failures.Add(what); });

        public string Text => System.IO.File.ReadAllText(Path);

        /// <summary>Hold the file so it can be read but not replaced.</summary>
        public FileStream Lock() => new(Path, FileMode.Open, FileAccess.Read, FileShare.Read);

        public void Dispose() => dir.Dispose();
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-16")]
    public void Failed_write_reports_false_and_stays_owed()
    {
        using var r = new Rig();
        Assert.True(r.File.Now("old"));
        using (r.Lock())
        {
            Assert.False(r.File.Now("new"));
            Assert.Equal("old", r.Text);
        }
        Assert.Equal(["save"], r.Failures);
        Assert.Equal(["store.json"], Array.ConvertAll(Directory.GetFiles(r.Folder), Path.GetFileName));   // no temp left

        Assert.True(r.File.Flush());
        Assert.Equal("new", r.Text);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-17")]
    public void Older_snapshot_never_lands_last()
    {
        using var r = new Rig();
        r.File.Later("one");
        Assert.True(r.File.Now("two"));
        Assert.True(r.File.Flush());   // waits for the background flush, which has nothing older left to write
        Assert.Equal("two", r.Text);

        using (r.Lock()) Assert.False(r.File.Now("three"));
        r.File.Later("four");
        Assert.True(SpinWait.SpinUntil(() => r.File.Flush() && r.Text == "four", 5000));
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-17")]
    public void A_snapshot_set_during_a_write_stays_owed()
    {
        using var dir = TempDir.New();
        var path = Path.Combine(dir.Path, "store.json");
        PendingJsonFile? file = null;
        int writes = 0;
        // Called once "one" has been read and before it is written: "two" is set then, and its own write (the second) is
        // refused, so "two" is owed while "one" goes to disk.
        file = new PendingJsonFile(path, (_, _) => { }, () =>
        {
            int write = ++writes;
            if (write == 1) Assert.False(file!.Now("two"));
            return write != 2;
        });
        Assert.True(file.Now("one"));
        Assert.Equal("one", File.ReadAllText(path));
        Assert.True(file.Flush());
        Assert.Equal("two", File.ReadAllText(path));
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-16")]
    public void A_store_that_could_not_be_serialized_is_missed_until_the_next_snapshot()
    {
        using var r = new Rig();
        r.File.Now("old");
        Assert.False(r.File.Now(null));
        Assert.True(r.File.Missed);
        Assert.Equal("old", r.Text);
        Assert.True(r.File.Now("new"));
        Assert.False(r.File.Missed);
        r.File.Later(null);
        Assert.True(r.File.Missed);
        Assert.Equal("new", r.Text);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-16")]
    [Trait("Edge", "EDGE-bind-to-all-28")]
    public void A_gear_store_that_could_not_be_serialized_is_saved_by_the_next_click()
    {
        using var dir = TempDir.New();
        var file = new GearBindingFile(Path.Combine(dir.Path, "gear_bindings.json"), null);
        var store = new GearBindingStore();
        store.Set(new GearBinding { Slot = "Legs", ItemId = 1, Mods = [GearRig.Mod("M", true, 1)] });
        store.All[0].Mods[0].Gear.Top = new GearSettingsPreset { ScrollSpeedX = float.NaN };   // JSON has no NaN: it throws
        Assert.False(file.SaveNow(store));
        Assert.False(file.CatchUp(store));             // still can't: never reported as saved
        store.All[0].Mods[0].Gear.Top = null;
        Assert.True(file.CatchUp(store));
        Assert.Single(GearBindingStore.Load(file.Path, null).All[0].Mods);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-16")]
    public void Refusing_before_write_keeps_the_save_owed()
    {
        using var dir = TempDir.New();
        var path = Path.Combine(dir.Path, "store.json");
        bool allow = false;
        var file = new PendingJsonFile(path, (_, _) => { }, () => allow);
        Assert.False(file.Now("x"));
        Assert.False(File.Exists(path));
        allow = true;
        Assert.True(file.Flush());
        Assert.Equal("x", File.ReadAllText(path));
    }

    [Fact]
    [Trait("Plan", "AC-bind-to-all-10")]
    public void KeepCopy_keeps_one_rolling_copy()
    {
        using var r = new Rig();
        Assert.True(r.File.KeepCopy(r.Copy));   // no file yet: nothing to keep
        Assert.False(File.Exists(r.Copy));

        r.File.Now("one");
        Assert.True(r.File.KeepCopy(r.Copy));
        r.File.Now("two");
        Assert.Equal("one", File.ReadAllText(r.Copy));
        Assert.True(r.File.KeepCopy(r.Copy));
        Assert.Equal("two", File.ReadAllText(r.Copy));
        Assert.Equal(2, Directory.GetFiles(r.Folder).Length);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-21")]
    public void Failed_copy_reports_false_and_keeps_the_previous_copy()
    {
        using var r = new Rig();
        r.File.Now("one");
        Assert.True(r.File.KeepCopy(r.Copy));
        r.File.Now("two");
        using (new FileStream(r.Copy, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(r.File.KeepCopy(r.Copy));
        Assert.Equal("one", File.ReadAllText(r.Copy));
        Assert.Equal(["copy"], r.Failures);
        Assert.Equal(2, Directory.GetFiles(r.Folder).Length);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-20")]
    public void A_file_that_could_not_be_loaded_never_replaces_the_good_copy()
    {
        using var r = new Rig();
        r.File.Now("good");
        Assert.True(r.File.KeepCopy(r.Copy));
        File.WriteAllText(r.Path, "damaged");
        r.File.Unread = true;
        Assert.True(r.File.KeepCopy(r.Copy));
        Assert.Equal(("good", "damaged"), (File.ReadAllText(r.Copy), r.Text));

        Assert.True(r.File.Now("new"));   // the file is this store again
        Assert.False(r.File.Unread);
        Assert.True(r.File.KeepCopy(r.Copy));
        Assert.Equal("new", File.ReadAllText(r.Copy));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"Version\": 9999, \"Bindings\": []}")]
    [Trait("Plan", "EDGE-bind-to-all-20")]
    public void A_refused_gear_file_never_replaces_the_good_copy(string onDisk)
    {
        using var dir = TempDir.New();
        var path = Path.Combine(dir.Path, "gear_bindings.json");
        File.WriteAllText(path, onDisk);
        File.WriteAllText(path + BindToAll.CopySuffix, "good");
        var file = new GearBindingFile(path, null);
        file.Load();
        Assert.True(file.KeepBindAllCopy());
        Assert.Equal(("good", onDisk), (File.ReadAllText(path + BindToAll.CopySuffix), File.ReadAllText(path)));
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-27")]
    public void KeepCopy_after_a_failed_save_copies_the_disk_not_the_owed_text()
    {
        using var r = new Rig();
        r.File.Now("good");
        using (r.Lock()) Assert.False(r.File.Now("new"));
        Assert.True(r.File.KeepCopy(r.Copy));
        Assert.Equal("good", File.ReadAllText(r.Copy));
        Assert.Equal("good", r.Text);
    }
}
