using System;
using System.IO;
using System.Linq;
using Proteus.Services;
using Proteus.Services.OldBiboSkin;

using Xunit;
using static Proteus.Tests.OldBiboSkinKit;

namespace Proteus.Tests;

/// <summary>The old Bibo skin stage on a temp mods root, with every IPC and read faked and counted (plan old-bibo-skin).</summary>
[Collection(OldBiboSkinKit.WritesCollection)]
public class OldBiboSkinStageTests
{
    private static readonly Guid Other = Guid.Parse("00000000-0000-0000-0000-000000000002");

    [Fact] // [AC-old-bibo-skin-1]
    public void Changed_mods_are_reloaded_once_and_announced_once_per_session()
    {
        var (m, garment, _) = Scene();
        using (m)
        {
            var outcome = Stage(new FakeIo(), HopFor(m)).Run(InputsFor(m, garment), () => true, false);
            var (root, files) = Assert.Single(outcome.Changed);
            Assert.Equal(1, files);
            Assert.Equal(m.Mod("Old Top"), root);
            var row = Assert.Single(outcome.Renamed);
            var name = Assert.Single(row.Names);
            Assert.Equal(SkinBibo, name.To);
            Assert.Equal(BiboPath, name.Served!.GamePath);
            Assert.Equal("Bibo", name.Served.ModDir);
            Assert.Contains(SkinBibo, SecondSkinWriter.Parse(File.ReadAllBytes(garment)).MatNames);

            // The watcher reloads each changed mod once and announces it once per session.
            var watcher = File.ReadAllText(SourcePath("Proteus/Services/VariantRepoint/VariantRepointWatcher.cs"));
            Assert.Contains("ShouldAnnounce(oldBiboAnnounced, dir)", watcher);
            Assert.Contains("bibo?.Changed.Keys", watcher);
        }
    }

    internal static string SourcePath(string rel)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "Proteus.sln")) && !Directory.Exists(Path.Combine(dir, "Proteus.Tests")))
            dir = Path.GetDirectoryName(dir);
        return Path.Combine(dir!, rel.Replace('/', Path.DirectorySeparatorChar));
    }

    [Fact] // [EDGE-old-bibo-skin-3]
    public void Missing_map_leaves_maps_missing_and_writes_nothing()
    {
        var (m, garment, _) = Scene();
        using (m)
        {
            var io = new FakeIo { Converter = null };
            var stage = Stage(io, HopFor(m));
            var outcome = stage.Run(InputsFor(m, garment), () => true, false);
            Assert.Equal("maps-missing", Assert.Single(outcome.Left).Reason);
            Assert.Empty(outcome.Changed);
            Assert.Equal(OldBiboGarment(), File.ReadAllBytes(garment));

            // Retried on the next walk: the maps are back.
            io.Converter = ToGen3;
            Assert.Single(stage.Run(InputsFor(m, garment), () => true, false).Changed);
        }
    }

    [Fact] // [EDGE-old-bibo-skin-12]
    public void MayWalk_waits_on_refit_and_shader()
    {
        Assert.True(VariantRepointPlan.MayWalk(false, 0, false, false, false));
        Assert.False(VariantRepointPlan.MayWalk(true, 0, false, false, false));
        Assert.False(VariantRepointPlan.MayWalk(false, 1, false, false, false));
        Assert.False(VariantRepointPlan.MayWalk(false, 0, true, false, false));
        Assert.False(VariantRepointPlan.MayWalk(false, 0, false, true, false));
        Assert.False(VariantRepointPlan.MayWalk(false, 0, false, false, true));
    }

    [Fact] // [EDGE-old-bibo-skin-14]
    public void Waiting_for_penumbra()
    {
        // The walk reads nothing while Penumbra is not up or the character is not drawn, and the buttons wait for it.
        var watcher = File.ReadAllText(SourcePath("Proteus/Services/VariantRepoint/VariantRepointWatcher.cs"));
        Assert.Contains("Strings.Settings.OldBiboSkinWaiting", watcher);
        Assert.Contains("worn == null && kind != RunKind.Repoint", watcher);

        var (m, garment, _) = Scene();
        using (m)
        {
            var hop = HopFor(m);
            hop.FailResolve = true;   // Penumbra gone mid-walk: nothing written, nothing memoised
            var stage = Stage(new FakeIo(), hop);
            var outcome = stage.Run(InputsFor(m, garment), () => true, false);
            Assert.Equal("bibo-not-served", Assert.Single(outcome.Left).Reason);
            Assert.Empty(outcome.Changed);
            hop.FailResolve = false;
            Assert.Single(stage.Run(InputsFor(m, garment), () => true, false).Changed);
        }
    }

    [Fact] // [EDGE-old-bibo-skin-20]
    public void Second_unchanged_walk_makes_no_ipc_settings_or_model_reads()
    {
        // A gen3 garment: judged once, left, and the next walks cost nothing.
        var (m, garment, _) = Scene(Gen3Garment());
        using (m)
        {
            var io = new FakeIo();
            var hop = HopFor(m);
            hop.CollectionList![Other] = "Other";
            hop.Settings[(Other, "Old Top")] = FakeHop.On();
            hop.Settings[(Other, "Bibo")] = FakeHop.On();
            var stage = Stage(io, hop);
            var first = stage.Run(InputsFor(m, garment), () => true, false);
            Assert.Equal("not-bibo-layout", Assert.Single(first.Left).Reason);
            Assert.True(hop.Resolves > 0 && hop.SettingsReads > 0 && io.ModelReads > 0);

            int resolves = hop.Resolves, settings = hop.SettingsReads, models = io.ModelReads, maps = io.MapLoads;
            stage.Run(InputsFor(m, garment), () => true, false);
            Assert.Equal(resolves, hop.Resolves);
            Assert.Equal(settings, hop.SettingsReads);
            Assert.Equal(models, io.ModelReads);
            Assert.Equal(maps, io.MapLoads);

            // A redraw clears nothing (it has no hook into the memo); an equip, collection, setting or move clears the gates.
            stage.Memo.ClearGates();
            stage.Run(InputsFor(m, garment), () => true, false);
            Assert.True(hop.Resolves > resolves, "the hop runs again after a clear");
            Assert.Equal(models, io.ModelReads);   // the vote is still memoised: stamps unchanged
        }
        var watcher = File.ReadAllText(SourcePath("Proteus/Services/VariantRepoint/VariantRepointWatcher.cs"));
        var onRedrawn = watcher[watcher.IndexOf("private void OnRedrawn()", StringComparison.Ordinal)..];
        onRedrawn = onRedrawn[..onRedrawn.IndexOf("Request(ShaderUpgradePlan.Signal.Redraw)", StringComparison.Ordinal)];
        Assert.DoesNotContain("Memo.Clear", onRedrawn);
        foreach (var handler in new[] { "private void OnEquip()", "private void OnCollectionChanged()", "private void OnModSettingChanged(", "private void OnModMoved(" })
        {
            var body = watcher[watcher.IndexOf(handler, StringComparison.Ordinal)..];
            body = body[..body.IndexOf("Request(", StringComparison.Ordinal)];
            Assert.Contains("oldBiboStage.Memo.Clear", body);
        }
    }

    [Fact] // [EDGE-old-bibo-skin-31]
    public void Failed_cheap_gate_reads_no_ipc_body_map_or_settings()
    {
        var mixed = SyntheticModel.BuildSurface([], Plane(SkinB, BiboUv), Plane(SkinBibo, BiboUv, 4, 0.1f, 0.05f));
        var (m, garment, _) = Scene(mixed);
        using (m)
        {
            var io = new FakeIo();
            var hop = HopFor(m);
            var outcome = Stage(io, hop).Run(InputsFor(m, garment), () => true, false);
            Assert.Equal("mixed-names", Assert.Single(outcome.Left).Reason);
            Assert.Equal(0, hop.Resolves);
            Assert.Equal(0, hop.SettingsReads);
            Assert.Equal(0, hop.CollectionReads);
            Assert.Equal(0, io.MapLoads);
            Assert.Equal(1, io.ModelReads);   // the garment's own parse, nothing else
        }
    }

    [Fact] // [EDGE-old-bibo-skin-23]
    public void Collection_hop_reads_only_garment_and_owner_snapshots()
    {
        var (m, garment, _) = Scene();
        using (m)
        {
            var hop = HopFor(m);
            var third = Guid.Parse("00000000-0000-0000-0000-000000000003");
            hop.CollectionList![Other] = "Other";
            hop.CollectionList[third] = "Third";
            hop.Settings[(Other, "Old Top")] = FakeHop.On();
            hop.Settings[(Other, "Bibo")] = FakeHop.On();
            hop.Settings[(third, "Old Top")] = FakeHop.Off();
            Stage(new FakeIo(), hop).Run(InputsFor(m, garment), () => true, false);
            // Other: garment + owner; Third: garment only (off there); the player's collection: none.
            Assert.Equal(3, hop.SettingsReads);
        }
    }

    [Fact] // [EDGE-old-bibo-skin-35]
    public void Memoised_pass_rehops_before_write()
    {
        var (m, garment, _) = Scene();
        using (m)
        {
            var io = new FakeIo();
            var hop = HopFor(m);
            hop.CollectionList![Other] = "Other";
            hop.Settings[(Other, "Old Top")] = FakeHop.On();
            hop.Settings[(Other, "Bibo")] = FakeHop.On();
            var stage = Stage(io, hop);

            // Walk 1: a pass and a rename vote, but the write is stopped.
            int calls = 0;
            var first = stage.Run(InputsFor(m, garment), () => ++calls < 2, false);
            Assert.Empty(first.Changed);

            // Meanwhile another collection drops the owner; the player filter never tells the memo.
            hop.Settings[(Other, "Bibo")] = FakeHop.Off();
            int resolves = hop.Resolves, settings = hop.SettingsReads;
            var second = stage.Run(InputsFor(m, garment), () => true, false);
            Assert.True(hop.Resolves > resolves, "the hop runs again before the write");
            Assert.True(hop.SettingsReads > settings);
            Assert.Equal("other-collections", Assert.Single(second.Left).Reason);
            Assert.Empty(second.Changed);
            Assert.Equal(OldBiboGarment(), File.ReadAllBytes(garment));

            // Control: put back (the setting-changed event clears the gate memo), the fresh pass writes.
            hop.Settings[(Other, "Bibo")] = FakeHop.On();
            stage.Memo.ClearGates();
            Assert.Single(stage.Run(InputsFor(m, garment), () => true, false).Changed);
        }
    }

    [Fact] // [EDGE-old-bibo-skin-36]
    public void Settings_unreadable_is_not_memoised()
    {
        var (m, garment, _) = Scene();
        using (m)
        {
            var hop = HopFor(m);
            hop.CollectionList![Other] = "Other";
            hop.Settings[(Other, "Old Top")] = FakeHop.Failed();
            var stage = Stage(new FakeIo(), hop);
            Assert.Equal("settings-unreadable", Assert.Single(stage.Run(InputsFor(m, garment), () => true, false).Left).Reason);
            int resolves = hop.Resolves;
            hop.Settings[(Other, "Old Top")] = FakeHop.Off();
            Assert.Single(stage.Run(InputsFor(m, garment), () => true, false).Changed);
            Assert.True(hop.Resolves > resolves, "the next walk ran the hop again");
        }
    }

    [Fact] // [AC-old-bibo-skin-5] [EDGE-old-bibo-skin-37]
    public void Fix_now_clears_gate_and_verdict_memos_and_declines()
    {
        var (m, garment, _) = Scene();
        using (m)
        {
            var io = new FakeIo();
            var hop = HopFor(m);
            hop.CollectionList![Other] = "Other";
            hop.Settings[(Other, "Old Top")] = FakeHop.On();
            hop.Settings[(Other, "Bibo")] = FakeHop.Off();
            var stage = Stage(io, hop);
            Assert.Equal("other-collections", Assert.Single(stage.Run(InputsFor(m, garment), () => true, false).Left).Reason);

            // Fixed in that collection, but no event the memo hears: an automatic walk still says no.
            hop.Settings[(Other, "Bibo")] = FakeHop.On();
            int resolves = hop.Resolves;
            Assert.Equal("other-collections", Assert.Single(stage.Run(InputsFor(m, garment), () => true, false).Left).Reason);
            Assert.Equal(resolves, hop.Resolves);

            int models = io.ModelReads;
            var fixedNow = stage.Run(InputsFor(m, garment), () => true, fixNow: true);
            Assert.True(hop.Resolves > resolves, "the hop ran afresh");
            Assert.True(io.ModelReads > models, "the vote ran afresh");
            Assert.Single(fixedNow.Changed);
        }
    }

    [Fact] // [AC-old-bibo-skin-5]
    public void Undo_for_worn_puts_back_and_declines()
    {
        var (m, garment, _) = Scene();
        using (m)
        {
            var stage = Stage(new FakeIo(), HopFor(m));
            stage.Run(InputsFor(m, garment), () => true, false);
            var undone = stage.Undo(InputsFor(m, garment), decline: false, () => true);
            Assert.Equal(1, undone.Restored);
            Assert.Equal(OldBiboGarment(), File.ReadAllBytes(garment));
            Assert.False(OldBiboSkinWriter.IsDeclined(m.Mod("Old Top"), ModelRel));
            Assert.True(Stage(new FakeIo(), HopFor(m)).Undo(InputsFor(m, garment), true, () => true).NothingRecorded);
        }
    }
}
