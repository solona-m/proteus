using System;
using System.IO;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>#146: hat fitting stamps its in-place writes and is refused when the brush edited the model in turns.</summary>
public partial class HatCompatServiceTests
{
    private static string StampOf(string root, string subdir, string rel) => Path.Combine(root, "Proteus",
        ModelBackupOrder.EditTimesSubdir, subdir, rel.Replace('/', Path.DirectorySeparatorChar) + ".edit");

    [Fact]
    [Trait("Plan", "AC-146-backup-order-4")]
    public void Apply_stamps_the_fitted_model()
    {
        using var mod = new Mod(Hair());
        var mdl = mod.Model();
        var parts = ModelPartReader.Read(mdl)!;
        Assert.True(HatCompatService.Apply(mod.Root, mdl, Proposal(mdl, parts), [PartOf(parts, 1)]).Ok);

        var stamp = StampOf(mod.Root, HatCompatService.BackupSubdir, ModelRel);
        Assert.True(ModelBackupOrder.TryParse(File.ReadAllText(stamp), out var b, out var w));
        Assert.Equal(File.GetLastWriteTimeUtc(mod.Backup).Ticks, b);
        Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(mod.Root, ModelRel)).Ticks, w);
    }

    /// <summary>Brush (older backup), hat fitting, brush again: both undos refuse, nothing changes.</summary>
    [Fact]
    [Trait("Plan", "AC-146-backup-order-4")]
    public void Hat_undo_refused_in_turns_with_the_brush()
    {
        using var mod = new Mod(Hair());
        var model = Path.Combine(mod.Root, ModelRel.Replace('/', Path.DirectorySeparatorChar));
        File.SetLastWriteTimeUtc(model, DateTime.UtcNow.AddMinutes(-30));
        var brushBackup = Path.Combine(mod.Root, "Proteus", MeshVolumeService.BackupSubdir, ModelRel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(brushBackup)!);
        File.Copy(model, brushBackup);                            // the brush's first edit
        File.SetLastWriteTimeUtc(model, DateTime.UtcNow.AddMinutes(-20));

        var mdl = mod.Model();
        var parts = ModelPartReader.Read(mdl)!;
        Assert.True(HatCompatService.Apply(mod.Root, mdl, Proposal(mdl, parts), [PartOf(parts, 1)]).Ok);

        File.SetLastWriteTimeUtc(model, DateTime.UtcNow.AddMinutes(10));   // the brush saves again
        ModelBackupOrder.NoteChanged(mod.Root, MeshVolumeService.BackupSubdir, ModelRel);
        var before = mod.Model();

        var revert = HatCompatService.Revert(mod.Root);
        Assert.False(revert.Ok);
        Assert.Contains($"Proteus/{MeshVolumeService.BackupSubdir}/{ModelRel}", revert.Message);
        var whole = HatCompatService.RevertOrForgetAll(mod.Root);
        Assert.False(whole.Ok);
        Assert.Equal(before, mod.Model());
        Assert.True(File.Exists(mod.Backup));
    }

    /// <summary>A watcher-style re-fit that writes identical bytes is no edit: no new stamp, no in-turns state.</summary>
    [Fact]
    [Trait("Plan", "AC-146-backup-order-6")]
    [Trait("Plan", "EDGE-146-backup-order-16")]
    public void Identical_rewrite_makes_no_stamp_or_in_turns()
    {
        using var mod = new Mod(Hair());
        var mdl = mod.Model();
        var parts = ModelPartReader.Read(mdl)!;
        Assert.True(HatCompatService.Apply(mod.Root, mdl, Proposal(mdl, parts), [PartOf(parts, 1)]).Ok);
        var fitted = mod.Model();
        Assert.True(HatCompatService.Revert(mod.Root).Ok);
        Assert.False(File.Exists(StampOf(mod.Root, HatCompatService.BackupSubdir, ModelRel)));

        // The file already holds exactly what the fit writes (a watcher's re-fit over its own output): Apply writes the
        // same bytes, which is no edit — no stamp.
        File.WriteAllBytes(Path.Combine(mod.Root, ModelRel.Replace('/', Path.DirectorySeparatorChar)), fitted);
        Assert.True(HatCompatService.Apply(mod.Root, mdl, Proposal(mdl, parts), [PartOf(parts, 1)]).Ok);
        Assert.Equal(fitted, mod.Model());
        Assert.False(File.Exists(StampOf(mod.Root, HatCompatService.BackupSubdir, ModelRel)));
    }
}
