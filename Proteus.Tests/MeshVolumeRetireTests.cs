extern alias RefitCli;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// <see cref="MeshVolumeService.Retire"/>: the brush's record of a model replaced as a whole is retired, and its backup of
/// the old file moved out of the mod (kept), so the brush's Undo can never put the old model back over the new one.
/// </summary>
public sealed class MeshVolumeRetireTests : IDisposable
{
    private const string Top = "chara/equipment/e0231/model/c0201e0231_top.mdl";
    private const string Other = "chara/equipment/e0231/model/c0201e0231_dwn.mdl";

    private readonly string root = Path.Combine(Path.GetTempPath(), "proteus-retire-" + Guid.NewGuid().ToString("N"));
    private string Mod => Path.Combine(root, "Mod");
    private string Out => Path.Combine(root, "kept");

    public MeshVolumeRetireTests() => Directory.CreateDirectory(Mod);

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    private string RecordPath => Path.Combine(Mod, "Proteus", MeshVolumeService.RecordFile);

    /// <summary>The model in the mod, the brush's record of <paramref name="rels"/> and its backup of each.</summary>
    private void Brushed(params string[] rels)
    {
        foreach (var rel in rels)
        {
            var file = Path.Combine(Mod, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "new " + rel);
            Assert.True(ModPath.TryBackup(Mod, MeshVolumeService.BackupSubdir, rel, out var backup));
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.WriteAllText(backup, "old " + rel);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(RecordPath)!);
        File.WriteAllText(RecordPath, JsonSerializer.Serialize(new
        {
            Files = rels.ToList(),
            Versions = rels.ToDictionary(r => r, _ => 2),
            Worst = rels.ToDictionary(r => r, _ => 0.001f),
        }));
    }

    private string Backup(string rel)
    {
        Assert.True(ModPath.TryBackup(Mod, MeshVolumeService.BackupSubdir, rel, out var backup));
        return backup;
    }

    /// <summary>Every file under the mod and the kept folder, with its bytes: what a refusal must leave as it was.</summary>
    private Dictionary<string, string> Snapshot()
        => new[] { Mod, Out }.Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            .ToDictionary(f => f, File.ReadAllText);

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-17")]
    public void Retiring_the_last_entry_removes_record_then_backups()
    {
        // [EDGE-slay-ride-bust-clip-17] The only entry retired: the record goes, the backup leaves the mod for the kept
        // folder at the same relative path, and the empty backup folder goes with it. The model itself is untouched.
        Brushed(Top);
        var outcome = MeshVolumeService.Retire(Mod, [Top], Out);
        Assert.Equal(new MeshVolumeService.RetireOutcome(true, "retired", 1), outcome);
        Assert.False(File.Exists(RecordPath));
        Assert.False(File.Exists(Backup(Top)));
        Assert.Equal("old " + Top, File.ReadAllText(Path.Combine(Out, Top)));
        Assert.False(Directory.Exists(Path.Combine(Mod, "Proteus", MeshVolumeService.BackupSubdir)));
        Assert.Equal("new " + Top, File.ReadAllText(Path.Combine(Mod, Top)));
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-17")]
    public void Other_entries_are_kept()
    {
        // [EDGE-slay-ride-bust-clip-17] One of two retired: the other's record entries and backup stay as they were.
        Brushed(Top, Other);
        Assert.Equal("retired", MeshVolumeService.Retire(Mod, [Top], Out).Code);
        var record = MeshVolumeService.ReadRecord(Mod)!;
        Assert.Equal([Other], record.Files);
        Assert.Equal([Other], record.Versions.Keys);
        Assert.Equal([Other], record.Worst.Keys);
        Assert.Equal("old " + Other, File.ReadAllText(Backup(Other)));
        Assert.False(File.Exists(Backup(Top)));
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-17")]
    public void Nothing_to_retire()
    {
        // [EDGE-slay-ride-bust-clip-17] No record, or a rel the record does not name: "nothing", and nothing changes.
        Assert.Equal(new MeshVolumeService.RetireOutcome(true, "nothing", 0), MeshVolumeService.Retire(Mod, [Top], Out));
        Brushed(Other);
        var before = Snapshot();
        Assert.Equal(new MeshVolumeService.RetireOutcome(true, "nothing", 0), MeshVolumeService.Retire(Mod, [Top], Out));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-25")]
    public void Matches_a_rel_differing_in_case_from_the_record()
    {
        // [EDGE-slay-ride-bust-clip-25] Penumbra paths are case-insensitive: the record's entry is retired whatever case
        // (or slash) the caller names it in.
        Brushed(Top);
        Assert.Equal("retired", MeshVolumeService.Retire(Mod, [Top.ToUpperInvariant().Replace('/', '\\')], Out).Code);
        Assert.False(File.Exists(RecordPath));
        Assert.False(File.Exists(Backup(Top)));
    }

    /// <summary>Each refusal: its code, and the setup that provokes it.</summary>
    public static TheoryData<string> Refusals => new() { "blocked", "outside-mod", "backups-inside-mod", "backups-around-mod" };

    private (string[] Rels, string BackupsTo, string Code) Refusal(string kind)
    {
        Brushed(Top);
        switch (kind)
        {
            case "blocked":
            {
                // Any other feature holding a backup of the file: its Undo would put its older copy back.
                string feature = ModelBackupOrder.FeatureSubdirs().First(s => s != MeshVolumeService.BackupSubdir);
                Assert.True(ModPath.TryBackup(Mod, feature, Top, out var theirs));
                Directory.CreateDirectory(Path.GetDirectoryName(theirs)!);
                File.WriteAllText(theirs, "theirs");
                return ([Top], Out, "blocked:" + feature);
            }
            case "outside-mod":
                return ([Top, "../../escape.mdl"], Out, "outside-mod");
            case "backups-around-mod":
                return ([Top], root, "backups-around-mod");
            default:
                return ([Top], Path.Combine(Mod, "Proteus", "kept"), "backups-inside-mod");
        }
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-16")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-26")]
    public void Check_mode_writes_nothing_and_reports_the_same_refusal(string kind)
    {
        // [EDGE-slay-ride-bust-clip-16] [EDGE-slay-ride-bust-clip-26] Each refusal, checked and for real: the same code,
        // and not a byte of the mod or the kept folder changed either way.
        var (rels, to, code) = Refusal(kind);
        var before = Snapshot();
        var checkedOutcome = MeshVolumeService.Retire(Mod, rels, to, check: true);
        Assert.Equal(before, Snapshot());
        var real = MeshVolumeService.Retire(Mod, rels, to);
        Assert.Equal(before, Snapshot());
        Assert.Equal(new MeshVolumeService.RetireOutcome(false, code, 0), checkedOutcome);
        Assert.Equal(checkedOutcome, real);
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-16")]
    public void Refuses_when_a_later_feature_holds_a_backup()
    {
        // [EDGE-slay-ride-bust-clip-16] Every other feature's folder, one at a time.
        foreach (var feature in ModelBackupOrder.FeatureSubdirs().Where(s => s != MeshVolumeService.BackupSubdir))
        {
            Brushed(Top);
            Assert.True(ModPath.TryBackup(Mod, feature, Top, out var theirs));
            Directory.CreateDirectory(Path.GetDirectoryName(theirs)!);
            File.WriteAllText(theirs, "theirs");
            Assert.Equal("blocked:" + feature, MeshVolumeService.Retire(Mod, [Top], Out).Code);
            Assert.True(File.Exists(Backup(Top)));
            File.Delete(theirs);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-16")]
    public void Refuses_a_path_outside_the_mod()
    {
        // [EDGE-slay-ride-bust-clip-16] An absolute path or a climb out of the mod: refused before anything is touched.
        using var kit = new HostilePathKit();
        foreach (var rel in new[] { kit.AbsoluteVictim, kit.ClimbToVictim() })
        {
            Assert.Equal("outside-mod", MeshVolumeService.Retire(kit.ModRoot, [rel], Out).Code);
            kit.AssertVictimUntouched();
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-16")]
    public void Refuses_backups_inside_the_mod()
    {
        // [EDGE-slay-ride-bust-clip-16] The mod's own folder, or anything under it, is no place to keep them.
        Brushed(Top);
        foreach (var to in new[] { Mod, Path.Combine(Mod, "Proteus"), Path.Combine(Mod, "x", "..", "Proteus", "kept") })
            Assert.Equal("backups-inside-mod", MeshVolumeService.Retire(Mod, [Top], to).Code);
        Assert.True(File.Exists(RecordPath));
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-16")]
    public void Refuses_backups_in_a_folder_holding_the_mod()
    {
        // [EDGE-slay-ride-bust-clip-16] The folder the mod sits in (the mods folder, where a backup's chara/ would read as
        // a mod of its own), or any further up, is no place to keep them either.
        Brushed(Top);
        foreach (var to in new[] { root, Path.GetDirectoryName(root)!, Path.Combine(Mod, "..") })
            Assert.Equal("backups-around-mod", MeshVolumeService.Retire(Mod, [Top], to).Code);
        Assert.True(File.Exists(RecordPath));
        Assert.True(File.Exists(Backup(Top)));
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-20")]
    public void A_record_that_cannot_be_removed_moves_nothing()
    {
        // [EDGE-slay-ride-bust-clip-20] The record is dealt with first: retiring its last entry deletes it, and when that
        // fails (here the file is read-only) Retire says "io" and the backup stays where it was, the record as it was.
        Brushed(Top);
        var before = File.ReadAllBytes(RecordPath);
        File.SetAttributes(RecordPath, FileAttributes.ReadOnly);
        try
        {
            var outcome = MeshVolumeService.Retire(Mod, [Top], Out);
            Assert.False(outcome.Done);
            Assert.Equal("io", outcome.Code);
        }
        finally { File.SetAttributes(RecordPath, FileAttributes.Normal); }
        Assert.Equal(before, File.ReadAllBytes(RecordPath));
        Assert.True(File.Exists(Backup(Top)));
        Assert.False(Directory.Exists(Out) && Directory.EnumerateFiles(Out, "*", SearchOption.AllDirectories).Any());
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-20")]
    public void A_failed_move_leaves_the_record_consistent()
    {
        // [EDGE-slay-ride-bust-clip-20] The kept folder unwritable where the backup goes (a FILE stands where its folder
        // must be): the backup stays in the mod, so its record entry is put back — never a backup in the mod the record
        // does not name (the brush's next stroke would keep it as the original) — and the retire says it failed.
        Brushed(Top);
        var blocker = Path.Combine(Out, "chara");
        Directory.CreateDirectory(Out);
        File.WriteAllText(blocker, "in the way");
        var outcome = MeshVolumeService.Retire(Mod, [Top], Out);
        Assert.Equal("backup-not-moved:" + Top, outcome.Code);
        Assert.Equal(0, outcome.Retired);
        Assert.False(outcome.Done);
        Assert.True(File.Exists(Backup(Top)));
        Assert.True(File.Exists(RecordPath));
        Assert.Contains(Path.GetFileName(Top), File.ReadAllText(RecordPath));
        Assert.Equal("in the way", File.ReadAllText(blocker));
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-20")]
    public void A_backup_already_kept_is_never_written_over()
    {
        // [EDGE-slay-ride-bust-clip-20] A second retire of the same file (after a rollback put it back) finds the first
        // run's backup in the kept folder: that one stays, and the new one is kept beside it under the next free name —
        // nothing left in the mod.
        Brushed(Top);
        var kept = Path.Combine(Out, Top);
        Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
        File.WriteAllText(kept, "first run");
        Assert.Equal("retired", MeshVolumeService.Retire(Mod, [Top], Out).Code);
        Assert.Equal("first run", File.ReadAllText(kept));
        Assert.False(File.Exists(Backup(Top)));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(kept)!,
                                             Path.GetFileNameWithoutExtension(kept) + " (2)" + Path.GetExtension(kept))));
        Assert.False(File.Exists(RecordPath));
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-20")]
    public void One_backup_that_will_not_move_leaves_the_others_retired()
    {
        // [EDGE-slay-ride-bust-clip-20] Two files, only one of whose kept folders is blocked: the other is retired and its
        // backup kept outside; the blocked one's entries (Files, Versions, Worst) are back in the record, and the retire
        // names it and says it failed.
        const string Items = "items/top/c0201e0231_top.mdl";
        Brushed(Top, Items);
        Directory.CreateDirectory(Out);
        File.WriteAllText(Path.Combine(Out, "chara"), "in the way");
        var outcome = MeshVolumeService.Retire(Mod, [Top, Items], Out);
        Assert.False(outcome.Done);
        Assert.Equal("backup-not-moved:" + Top, outcome.Code);
        Assert.Equal(1, outcome.Retired);
        Assert.False(File.Exists(Backup(Items)));
        Assert.True(File.Exists(Path.Combine(Out, Items)));
        Assert.True(File.Exists(Backup(Top)));
        var record = JsonDocument.Parse(File.ReadAllText(RecordPath)).RootElement;
        Assert.Equal([Top], record.GetProperty("Files").EnumerateArray().Select(f => f.GetString()).ToArray());
        Assert.Equal(2, record.GetProperty("Versions").GetProperty(Top).GetInt32());
        Assert.True(record.GetProperty("Worst").TryGetProperty(Top, out _));
        Assert.False(record.GetProperty("Versions").TryGetProperty(Items, out _));
    }

    private static (int Exit, string Out) Cli(params string[] args)
    {
        var stdout = new StringWriter();
        int exit = RefitCli::Proteus.Refit.Program.Dispatch(args, stdout, new StringWriter());
        return (exit, stdout.ToString());
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-20")]
    public void The_cli_says_what_it_did_and_exits_by_it()
    {
        // [EDGE-slay-ride-bust-clip-20] --retire-brush prints {code, retired, files, check} and exits 0 only when it
        // retired (or with --check would): a check first, writing nothing; then the retire; then nothing left to retire
        // (exit 1). A folder that is not there is a usage error.
        Brushed(Top);
        var (exit, json) = Cli("--retire-brush", Mod, "--file", Top, "--backups-to", Out, "--check");
        var o = JsonDocument.Parse(json).RootElement;
        Assert.Equal(0, exit);
        Assert.Equal("would-retire", o.GetProperty("code").GetString());
        Assert.Equal(1, o.GetProperty("retired").GetInt32());
        Assert.Equal(Top, o.GetProperty("files")[0].GetString());
        Assert.True(o.GetProperty("check").GetBoolean());
        Assert.True(File.Exists(RecordPath) && File.Exists(Backup(Top)));

        (exit, json) = Cli("--retire-brush", Mod, "--file", Top, "--backups-to", Out);
        o = JsonDocument.Parse(json).RootElement;
        Assert.Equal(0, exit);
        Assert.Equal("retired", o.GetProperty("code").GetString());
        Assert.False(o.GetProperty("check").GetBoolean());
        Assert.False(File.Exists(Backup(Top)));

        (exit, json) = Cli("--retire-brush", Mod, "--file", Top, "--backups-to", Out);
        Assert.Equal(1, exit);
        Assert.Equal("nothing", JsonDocument.Parse(json).RootElement.GetProperty("code").GetString());

        Assert.NotEqual(0, Cli("--retire-brush", Path.Combine(root, "no such mod"), "--file", Top, "--backups-to", Out).Exit);
    }
}
