using System;
using System.Diagnostics;
using System.IO;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// #146: the stamp sweep after an undo deletes only its own feature's stamps whose backup is gone — a stamp whose
/// backup still stands, another feature's stamps, and anything behind a link are kept.
/// </summary>
public partial class ModelBackupOrderTests
{
    private const string RelB = "chara/equipment/e0002/model/c0201e0002_top.mdl";

    private string PathOf(string rel) => Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
    private string StampOf(string subdir, string rel) => Path.Combine(root, SidecarDiscoveryService.SidecarSubdir,
        ModelBackupOrder.EditTimesSubdir, subdir, rel.Replace('/', Path.DirectorySeparatorChar) + ".edit");
    private string BackupOf(string subdir, string rel) => Path.Combine(root, SidecarDiscoveryService.SidecarSubdir, subdir,
        rel.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>A feature's first edit of <paramref name="rel"/>: backup taken, model written, stamp noted.</summary>
    private void FirstEdit(string subdir, string rel, DateTime at)
    {
        var model = PathOf(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(model)!);
        if (!File.Exists(model)) { File.WriteAllBytes(model, [1]); File.SetLastWriteTimeUtc(model, at.AddMinutes(-5)); }
        var backup = BackupOf(subdir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.Copy(model, backup, overwrite: true);
        File.WriteAllBytes(model, [2, (byte)rel.Length]);
        File.SetLastWriteTimeUtc(model, at);
        ModelBackupOrder.NoteChanged(root, subdir, rel);
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-2")]
    public void Sweep_keeps_a_stamp_whose_backup_still_stands()
    {
        FirstEdit(Toggles, Rel, T0);
        FirstEdit(Toggles, RelB, T0);
        var keep = File.ReadAllBytes(StampOf(Toggles, RelB));

        File.Delete(BackupOf(Toggles, Rel));   // one of two files undone
        ModelBackupOrder.ForgetUndone(root, Toggles);

        Assert.False(File.Exists(StampOf(Toggles, Rel)));
        Assert.Equal(keep, File.ReadAllBytes(StampOf(Toggles, RelB)));
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-2")]
    public void Sweep_keeps_another_feature_s_stamps_and_the_edit_times_folder()
    {
        FirstEdit(Brush, Rel, T0);
        FirstEdit(Toggles, RelB, T0.AddMinutes(1));
        var brush = File.ReadAllBytes(StampOf(Brush, Rel));

        File.Delete(BackupOf(Toggles, RelB));
        ModelBackupOrder.ForgetUndone(root, Toggles);

        Assert.False(File.Exists(StampOf(Toggles, RelB)));
        Assert.Equal(brush, File.ReadAllBytes(StampOf(Brush, Rel)));
        Assert.True(Directory.Exists(Path.Combine(root, SidecarDiscoveryService.SidecarSubdir, ModelBackupOrder.EditTimesSubdir)));
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-2")]
    public void Sweep_of_the_last_stamp_removes_the_edit_times_folder()
    {
        FirstEdit(Toggles, Rel, T0);
        File.Delete(BackupOf(Toggles, Rel));
        ModelBackupOrder.ForgetUndone(root, Toggles);
        Assert.False(Directory.Exists(Path.Combine(root, SidecarDiscoveryService.SidecarSubdir, ModelBackupOrder.EditTimesSubdir)));
    }

    [Theory]
    [Trait("Plan", "EDGE-146-backup-order-6")]
    [InlineData("leaf")]
    [InlineData("edit-times")]
    public void Sweep_never_deletes_through_a_junction(string where)
    {
        if (!OperatingSystem.IsWindows()) return;
        var outside = Path.Combine(Path.GetTempPath(), "proteus-sweep-outside-" + Guid.NewGuid().ToString("N"));
        var victimDir = where == "leaf" ? outside : Path.Combine(outside, Toggles);
        Directory.CreateDirectory(victimDir);
        var victim = Path.Combine(victimDir, "victim.mdl.edit");
        File.WriteAllText(victim, "1 0 0");
        try
        {
            var editTimes = Path.Combine(root, SidecarDiscoveryService.SidecarSubdir, ModelBackupOrder.EditTimesSubdir);
            var link = where == "leaf" ? Path.Combine(editTimes, Toggles) : editTimes;
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"")
                   { CreateNoWindow = true, UseShellExecute = false }))
                p!.WaitForExit();
            if (!Directory.Exists(link)) return;   // junctions unavailable here

            ModelBackupOrder.ForgetUndone(root, Toggles);

            Assert.True(File.Exists(victim));
            Assert.True(Directory.Exists(victimDir));
        }
        finally
        {
            try { Directory.Delete(outside, recursive: true); } catch { /* best effort */ }
        }
    }
}
