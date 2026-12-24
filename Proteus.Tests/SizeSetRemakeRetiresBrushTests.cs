using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>#182: a size saved again over a model the brush edited retires the brush's entry and keeps its backup outside
/// the mod, so the brush's Undo cannot bring the old model back.</summary>
public sealed class SizeSetRemakeRetiresBrushTests : IDisposable
{
    private const string GamePath = "chara/equipment/e6255/model/c0201e6255_top.mdl";
    private const string Group = "Body — c0201e6255_top";
    private readonly string temp = Path.Combine(Path.GetTempPath(), "proteus-remake-" + Guid.NewGuid().ToString("N"));
    private string Mod => Path.Combine(temp, "Outfit");
    private string Retired => Path.Combine(temp, "retired", "Outfit");

    public SizeSetRemakeRetiresBrushTests()
    {
        Directory.CreateDirectory(Mod);
        File.WriteAllText(Path.Combine(Mod, PenumbraModMeta.MetaFile), PenumbraModMeta.NewMetaJson("Test Outfit", "Someone", ""));
    }

    public void Dispose()
    {
        try { Directory.Delete(temp, true); } catch (IOException) { }
    }

    private BodyRetargetWriter.Outcome Save(byte model, string? retireTo, params string[] options)
        => BodyRetargetWriter.Save(Mod, Group, GamePath, "Rue", "M",
                                   options.Select(o => new BodyRetargetWriter.Refit(o, [model], o)).ToList(), retireBrushTo: retireTo);

    private string FileOf(string option) => PenumbraModMeta.TryReadFileOptions(Mod, Group)!.Single(o => o.Name == option).Files[GamePath];

    private byte[] Model(string option) => File.ReadAllBytes(Path.Combine(Mod, FileOf(option)));

    private string Backup(string rel, string subdir = MeshVolumeService.BackupSubdir)
    {
        Assert.True(ModPath.TryBackup(Mod, subdir, rel, out var backup));
        return backup;
    }

    /// <summary>As the brush leaves a model it saved: the edit in the file, the original in its backup, both on record.</summary>
    private void Brush(params string[] rels)
    {
        foreach (var rel in rels)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Backup(rel))!);
            File.Copy(Path.Combine(Mod, rel), Backup(rel));
            File.WriteAllBytes(Path.Combine(Mod, rel), [99]);
        }
        File.WriteAllText(Path.Combine(Mod, "Proteus", MeshVolumeService.RecordFile), JsonSerializer.Serialize(new
        {
            Files = rels,
            Versions = rels.ToDictionary(r => r, _ => MeshVolumeSolve.Version),
            Worst = rels.ToDictionary(r => r, _ => 0.001f),
        }));
    }

    private string[] Kept() => Directory.Exists(Retired) ? Directory.GetFiles(Retired, "*", SearchOption.AllDirectories) : [];

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-3")]
    public void Remake_RetiresEntry_BackupOutsideMod()
    {
        // [AC-issue-sweep-e-3]
        Assert.True(Save(1, Retired, "Rue M", "Rue L").Ok);
        string m = FileOf("Rue M"), l = FileOf("Rue L");
        Brush(m, l);

        var again = Save(2, Retired, "Rue M");
        Assert.True(again.Ok, again.Message);
        Assert.Null(again.Warning);
        Assert.Equal([2], Model("Rue M"));
        // The size not made again keeps its brush edit, and its way back.
        Assert.Equal([l], MeshVolumeService.ReadRecord(Mod)!.Files);
        Assert.False(File.Exists(Backup(m)));
        Assert.True(File.Exists(Backup(l)));
        Assert.Equal([1], File.ReadAllBytes(Assert.Single(Kept())));
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-3")]
    public void UndoAfterRemake_KeepsRemake()
    {
        // [AC-issue-sweep-e-3]
        Assert.True(Save(1, Retired, "Rue M", "Rue L").Ok);
        Brush(FileOf("Rue M"), FileOf("Rue L"));
        Assert.True(Save(2, Retired, "Rue M").Ok);
        Assert.True(MeshVolumeService.Revert(Mod).Ok);
        Assert.Equal([2], Model("Rue M"));
        Assert.Equal([1], Model("Rue L"));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-4")]
    public void BlockedByOther_NothingWritten()
    {
        // [EDGE-issue-sweep-e-4] Hat fitting backed the model up too: its Undo would bring the old one back.
        Assert.True(Save(1, Retired, "Rue M").Ok);
        string rel = FileOf("Rue M");
        Brush(rel);
        string other = Backup(rel, HatCompatService.BackupSubdir);
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllBytes(other, [1]);
        string manifest = File.ReadAllText(Path.Combine(Mod, PenumbraModMeta.MetaFile));

        // A new size beside it in the same save: all or nothing.
        bool told = false;
        var refused = BodyRetargetWriter.Save(Mod, Group, GamePath, "Rue", "M",
            [new BodyRetargetWriter.Refit("Rue XL", [2], "XL"), new BodyRetargetWriter.Refit("Rue M", [2], "M")],
            onFirstWrite: () => told = true, retireBrushTo: Retired);
        Assert.False(refused.Ok);
        Assert.Contains(ModelBackupOrder.NameOf(HatCompatService.BackupSubdir), refused.Message);
        Assert.False(told);
        Assert.Equal([99], Model("Rue M"));
        Assert.Equal(manifest, File.ReadAllText(Path.Combine(Mod, PenumbraModMeta.MetaFile)));
        Assert.True(File.Exists(Backup(rel)));
        Assert.Empty(Kept());
    }

    [Theory]
    [Trait("Plan", "EDGE-issue-sweep-e-4")]
    [InlineData(true)]
    [InlineData(false)]
    public void RecordUnreadable_NothingWritten(bool held)
    {
        // [EDGE-issue-sweep-e-4] Held by another program, or garbled: whether the brush edited the size cannot be told.
        Assert.True(Save(1, Retired, "Rue M", "Rue L").Ok);
        string rel = FileOf("Rue M");
        Brush(rel);
        string record = Path.Combine(Mod, "Proteus", MeshVolumeService.RecordFile);
        if (!held) File.WriteAllText(record, "{ not json");
        using (held ? new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        {
            var refused = Save(2, Retired, "Rue M");
            Assert.False(refused.Ok);
            Assert.Contains(MeshVolumeService.RecordFile, refused.Message);
            Assert.Equal([99], Model("Rue M"));
            Assert.True(File.Exists(Backup(rel)));
            Assert.Empty(Kept());
            Assert.Equal(MeshVolumeService.RecordUnreadable, MeshVolumeService.Retire(Mod, [rel], Retired).Code);
            // A size the brush holds no backup of is not in question.
            Assert.True(Save(3, Retired, "Rue L").Ok);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-5")]
    public void BackupLocked_Warns()
    {
        // [EDGE-issue-sweep-e-5] The size is made; the backup that would not move is said.
        Assert.True(Save(1, Retired, "Rue M").Ok);
        string rel = FileOf("Rue M");
        Brush(rel);
        using var held = new FileStream(Backup(rel), FileMode.Open, FileAccess.Read, FileShare.Read);
        var again = Save(2, Retired, "Rue M");
        Assert.True(again.Ok);
        Assert.Contains("Rue M", again.Warning);
        Assert.DoesNotContain("backup-not-moved", again.Warning);   // the code is for the log
        Assert.Equal([2], Model("Rue M"));
        Assert.True(MeshVolumeService.IsPatched(Mod, rel));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-6")]
    public void NeverBrushed_Unchanged()
    {
        // [EDGE-issue-sweep-e-6] No brush, no retire; and another feature's backup alone refuses nothing it did not before.
        Assert.True(Save(1, Retired, "Rue M").Ok);
        string other = Backup(FileOf("Rue M"), HatCompatService.BackupSubdir);
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllBytes(other, [1]);
        var again = Save(2, Retired, "Rue M");
        Assert.True(again.Ok);
        Assert.Null(again.Warning);
        Assert.Equal([2], Model("Rue M"));
        Assert.Empty(Kept());
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-21")]
    public void ManifestNotReplaceable_StillRetired()
    {
        // [EDGE-issue-sweep-e-21] The model is overwritten before the manifest is: the save fails, the old model is gone.
        Assert.True(Save(1, Retired, "Rue M").Ok);
        string rel = FileOf("Rue M");
        Brush(rel);
        using (new FileStream(Path.Combine(Mod, PenumbraModMeta.MetaFile), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(Save(2, Retired, "Rue M").Ok);
        Assert.Equal([2], File.ReadAllBytes(Path.Combine(Mod, rel)));
        Assert.False(MeshVolumeService.IsPatched(Mod, rel));
        Assert.Equal([1], File.ReadAllBytes(Assert.Single(Kept())));
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-3")]
    public void RetiredFolder_IsPerMod_OutsideIt()
        => Assert.Equal(Path.Combine("cfg", "retired-brush", "Outfit"), SizeSetLaunch.RetiredBrushFolder("cfg", Mod + "\\"));
}
