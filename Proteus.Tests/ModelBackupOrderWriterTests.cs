using System;
using System.IO;
using System.Linq;
using System.Threading;
using Proteus.Services;
using Proteus.Services.Matcap;
using Xunit;
using Kit = Proteus.Tests.ShaderUpgradeTestKit;

namespace Proteus.Tests;

/// <summary>#146 at the writers: which writes stamp, which never do, and the in-turns text on the row-matcap path.</summary>
public class ModelBackupOrderWriterTests
{
    private static string StampOf(string root, string subdir, string rel) => Path.Combine(root, "Proteus",
        ModelBackupOrder.EditTimesSubdir, subdir, rel.Replace('/', Path.DirectorySeparatorChar) + ".edit");

    private static void AssertStamp(string root, string subdir, string rel)
    {
        Assert.True(ModelBackupOrder.TryParse(File.ReadAllText(StampOf(root, subdir, rel)), out var b, out var w));
        var backup = Path.Combine(root, "Proteus", subdir, rel.Replace('/', Path.DirectorySeparatorChar));
        Assert.Equal(File.GetLastWriteTimeUtc(backup).Ticks, b);
        Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))).Ticks, w);
    }

    private const string Red = "red/top.mtrl";

    private static MeshVolumeService.MaterialOutcome Wind(string mod, string rel)
        => MeshVolumeService.ApplyWindMaterials(mod, ["/mt_c0201e6024_top_b.mtrl"],
               [new PenumbraModMeta.Redirect(Kit.TopPath, rel.Replace('/', '\\'), "")]);

    [Fact]
    [Trait("Plan", "AC-146-backup-order-4")]
    public void Upgrade_and_wind_save_stamp_the_written_file()
    {
        using var kit = new Kit();
        var mod = kit.Dress("D", Kit.FormA());
        Assert.True(kit.Upgrade(mod, [Kit.Worn(Kit.TopPath, mod, Red)]).ChangedAny);
        AssertStamp(mod, ShaderUpgradeWriter.BackupSubdir, Red);
        Thread.Sleep(20);
        Assert.Equal(1, Wind(mod, Red).Changed);
        AssertStamp(mod, MeshVolumeService.BackupSubdir, Red);
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-6")]
    [Trait("Plan", "EDGE-146-backup-order-16")]
    public void Rewalk_of_an_upgraded_material_makes_no_in_turns()
    {
        using var kit = new Kit();
        var mod = kit.Dress("D", Kit.FormA());
        Assert.True(kit.Upgrade(mod, [Kit.Worn(Kit.TopPath, mod, Red)]).ChangedAny);
        var stamp = File.ReadAllText(StampOf(mod, ShaderUpgradeWriter.BackupSubdir, Red));
        Thread.Sleep(20);
        Assert.Equal(1, Wind(mod, Red).Changed);
        var before = ModelBackupOrder.LaterEdit(mod, MeshVolumeService.BackupSubdir, Red);

        kit.Upgrade(mod, [Kit.Worn(Kit.TopPath, mod, Red)]);   // the walk again: already upgraded, nothing written

        Assert.Equal(stamp, File.ReadAllText(StampOf(mod, ShaderUpgradeWriter.BackupSubdir, Red)));
        Assert.Equal(before, ModelBackupOrder.LaterEdit(mod, MeshVolumeService.BackupSubdir, Red));
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-4")]
    [Trait("Plan", "EDGE-146-backup-order-11")]
    public void Upgrade_and_wind_in_turns_refuse_both()
    {
        using var kit = new Kit();
        var mod = kit.Dress("D", Kit.FormA());
        Assert.True(kit.Upgrade(mod, [Kit.Worn(Kit.TopPath, mod, Red)]).ChangedAny);
        Thread.Sleep(20);
        Assert.Equal(1, Wind(mod, Red).Changed);
        // The upgrade wrote the material again after the brush (as a re-plan after an author's update would).
        var file = Path.Combine(mod, "red", "top.mtrl");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(5));
        ModelBackupOrder.NoteChanged(mod, ShaderUpgradeWriter.BackupSubdir, Red);
        var bytes = Kit.Get(mod, Red);

        Assert.Equal(ShaderUpgradeWriter.Undone.Refused, ShaderUpgradeWriter.RevertOrForget(mod, Red, false, out var why));
        Assert.Contains("in turns", why);
        Assert.False(MeshVolumeService.Revert(mod).Ok);
        Assert.Equal(bytes, Kit.Get(mod, Red));
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-4")]
    public void Matcap_apply_stamps_only_written_models()
    {
        using var f = new MatcapFixture();
        f.Apply(MatcapChoice.OfImage(f.Image("gem.tex")), "1.2");
        AssertStamp(f.ModRoot, MatcapWriter.BackupSubdir, MatcapFixture.ModelRel);
        var stamps = Directory.GetFiles(Path.Combine(f.ModRoot, "Proteus", ModelBackupOrder.EditTimesSubdir), "*", SearchOption.AllDirectories);
        Assert.Single(stamps);
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-9")]
    public void Rolled_back_matcap_apply_leaves_no_new_stamp()
    {
        using var f = new MatcapFixture();
        MatcapWriter.AfterStep = s => { if (s == "model") throw new IOException("disk full"); };
        try { f.Apply(MatcapChoice.OfImage(f.Image("gem.tex")), "1.2"); }
        catch (IOException) { }
        finally { MatcapWriter.AfterStep = null; }
        Assert.False(File.Exists(StampOf(f.ModRoot, MatcapWriter.BackupSubdir, MatcapFixture.ModelRel)));
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-8")]
    public void Superseded_matcap_with_valid_stamp_blocks_nobody()
    {
        using var f = new MatcapFixture();
        var original = f.Current();
        MatcapWriterTests.Brush(f);
        var brushBackup = MatcapWriter.BackupPath(f.ModRoot, MeshVolumeService.BackupSubdir, MatcapFixture.ModelRel);
        File.SetLastWriteTimeUtc(brushBackup, DateTime.UtcNow.AddMinutes(-30));
        File.SetLastWriteTimeUtc(MatcapWriter.Full(f.ModRoot, MatcapFixture.ModelRel), DateTime.UtcNow.AddMinutes(-20));
        f.Apply(MatcapChoice.OfImage(f.Image("gem.tex")), "1.2");
        Assert.True(File.Exists(StampOf(f.ModRoot, MatcapWriter.BackupSubdir, MatcapFixture.ModelRel)));
        Assert.NotNull(ModelBackupOrder.LaterEdit(f.ModRoot, MeshVolumeService.BackupSubdir, MatcapFixture.ModelRel));

        File.WriteAllBytes(MatcapWriter.Full(f.ModRoot, MatcapFixture.ModelRel), original);   // the author's update
        Assert.Null(ModelBackupOrder.LaterEdit(f.ModRoot, MeshVolumeService.BackupSubdir, MatcapFixture.ModelRel));
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-4")]
    public void Matcap_undo_leaves_no_stamp_behind()
    {
        using var f = new MatcapFixture();
        f.Apply(MatcapChoice.OfImage(f.Image("gem.tex")), "1.2");
        Assert.True(Directory.Exists(Path.Combine(f.ModRoot, "Proteus", ModelBackupOrder.EditTimesSubdir)));
        Assert.True(MatcapWriter.Undo(f.ModRoot, MatcapFixture.ModelRel).Ok);
        Assert.False(Directory.Exists(Path.Combine(f.ModRoot, "Proteus", ModelBackupOrder.EditTimesSubdir)));
    }

    [Fact]
    [Trait("Plan", "EDGE-146-backup-order-12")]
    public void In_turns_row_hold_ranks_first()
    {
        var plain = new MatcapRowCut.RowEntryDeps(["mat/a.mtrl"], [], ["model/a.mdl"]);
        var inTurns = new MatcapRowCut.RowEntryDeps(["mat/a.mtrl"], [], ["model/b.mdl"]);
        foreach (var order in new[] { new[] { plain, inTurns }, new[] { inTurns, plain } })
        {
            var deps = new MatcapRowCut.RowDependencies(false, order, e => e == plain
                ? new MatcapRowCut.RowHold(MatcapRowCut.RowHoldKind.LaterFeature, "model/a.mdl", "hat fitting")
                : new MatcapRowCut.RowHold(MatcapRowCut.RowHoldKind.LaterFeature, "model/b.mdl", "the brush", true, "Proteus/x"));
            var hold = deps.HoldOf("mat/a.mtrl", null, null)!;
            Assert.True(hold.InTurns);
            Assert.Equal("model/b.mdl", hold.Model);
        }
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-4")]
    public void Matcap_and_brush_in_turns_refuse_both()
    {
        using var f = new MatcapFixture();
        var full = MatcapWriter.Full(f.ModRoot, MatcapFixture.ModelRel);
        File.SetLastWriteTimeUtc(full, DateTime.UtcNow.AddMinutes(-30));
        MatcapWriterTests.Brush(f);                                      // the brush first (older backup)
        File.SetLastWriteTimeUtc(MatcapWriter.BackupPath(f.ModRoot, MeshVolumeService.BackupSubdir, MatcapFixture.ModelRel),
                                 DateTime.UtcNow.AddMinutes(-30));
        File.SetLastWriteTimeUtc(full, DateTime.UtcNow.AddMinutes(-20));
        ModelBackupOrder.NoteChanged(f.ModRoot, MeshVolumeService.BackupSubdir, MatcapFixture.ModelRel);
        f.Apply(MatcapChoice.OfImage(f.Image("gem.tex")), "1.2");          // then the matcap (stamped by Apply)
        File.SetLastWriteTimeUtc(full, DateTime.UtcNow.AddMinutes(10));   // then the brush saves again
        ModelBackupOrder.NoteChanged(f.ModRoot, MeshVolumeService.BackupSubdir, MatcapFixture.ModelRel);
        var bytes = File.ReadAllBytes(full);

        var undo = MatcapWriter.Undo(f.ModRoot, MatcapFixture.ModelRel);

        Assert.False(undo.Ok);
        Assert.Contains("in turns", undo.Message);
        Assert.False(MeshVolumeService.Revert(f.ModRoot).Ok);
        Assert.Equal(bytes, File.ReadAllBytes(full));
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-4")]
    public void Row_hold_in_turns_gives_the_in_turns_text()
    {
        var hold = new MatcapRowCut.RowHold(MatcapRowCut.RowHoldKind.LaterFeature, "model/top.mdl", "the brush", true,
                                            "Proteus/matcap-backup/model/top.mdl");
        var text = ShaderUpgradeWriter.RowMatcapMessage("mat/a.mtrl", hold);
        Assert.Contains("in turns", text);
        Assert.Contains("Proteus/matcap-backup/model/top.mdl", text);
        Assert.Contains("the brush", text);
        var plain = ShaderUpgradeWriter.RowMatcapMessage("mat/a.mtrl", hold with { InTurns = false, OriginalAt = null });
        Assert.Contains("Undo the brush first", plain);
    }
}
