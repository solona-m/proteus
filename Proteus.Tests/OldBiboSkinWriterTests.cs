using System;
using System.IO;
using System.Linq;
using Proteus.Services;
using Proteus.Services.OldBiboSkin;
using Xunit;
using static Proteus.Tests.OldBiboSkinKit;

namespace Proteus.Tests;

/// <summary>
/// The in-place rename (plan old-bibo-skin, decisions 10–13): a Sensitive Area writer's own tests, so quick-suite.
/// </summary>
[Collection(OldBiboSkinKit.WritesCollection)]
public partial class OldBiboSkinWriterTests : IDisposable
{
    private readonly Mods mods = new();
    private readonly string root;
    private readonly string file;
    private readonly byte[] original = OldBiboGarment();

    private static readonly (string, string)[] Rename = [(SkinB, SkinBibo)];

    public OldBiboSkinWriterTests()
    {
        root = mods.Add("Old Top", new System.Collections.Generic.Dictionary<string, byte[]> { [ModelRel] = original },
                        new System.Collections.Generic.Dictionary<string, string> { [ModelPath] = ModelRel });
        file = mods.File("Old Top", ModelRel);
    }

    public void Dispose() => mods.Dispose();

    private string Hash => OldBiboSkinWriter.Sha256(File.ReadAllBytes(file));

    private OldBiboSkinWriter.Applied Apply(Func<bool>? mayWrite = null)
        => OldBiboSkinWriter.Apply(root, ModelRel, Rename, Hash, mayWrite ?? (() => true), out _);

    private string BackupPath => Path.Combine(root, "Proteus", OldBiboSkinWriter.BackupSubdir,
                                              ModelRel.Replace('/', Path.DirectorySeparatorChar));

    [Fact] // [AC-old-bibo-skin-1]
    public void Apply_renames_and_validates_structurally()
    {
        Assert.Equal(OldBiboSkinWriter.Applied.Written, Apply());
        var after = File.ReadAllBytes(file);
        Assert.Null(OldBiboSkinWriter.Validate(original, after, Rename));

        var a = SecondSkinWriter.Parse(original);
        var b = SecondSkinWriter.Parse(after);
        Assert.Equal(a.MeshCount, b.MeshCount);
        Assert.Equal(a.SubmeshCount, b.SubmeshCount);
        Assert.Equal(a.MatNames.Select(n => n == SkinB ? SkinBibo : n), b.MatNames);
        Assert.Equal(a.BoneNames, b.BoneNames);

        int grow = (int)b.StrSize - (int)a.StrSize;
        Assert.Equal(after.Length - original.Length, grow);
        Assert.True(original.AsSpan(a.Vb).SequenceEqual(after.AsSpan(b.Vb)), "buffers equal at the shifted offsets");
        for (int i = 0; i < 3; i++)
        {
            uint x = BitConverter.ToUInt32(original, 16 + i * 4), y = BitConverter.ToUInt32(after, 16 + i * 4);
            Assert.Equal(x == 0 ? 0u : x + (uint)grow, y);
        }
        Assert.True(SecondSkinWriter.TryReadLod0Geometry(original, out var p0, out var u0, out _, keepMaterial: _ => true));
        Assert.True(SecondSkinWriter.TryReadLod0Geometry(after, out var p1, out var u1, out _, keepMaterial: _ => true));
        Assert.Equal(p0, p1);
        Assert.Equal(u0, u1);

        Assert.Equal(original, File.ReadAllBytes(BackupPath));
        var entry = OldBiboSkinWriter.ReadRecord(root)!.Find(ModelRel)!;
        Assert.Equal(OldBiboSkinWriter.Sha256(original), entry.Original);
        Assert.Equal(OldBiboSkinWriter.Sha256(after), entry.Written);
        Assert.Equal(SkinB, entry.Names.Single().From);
        Assert.Equal(SkinBibo, entry.Names.Single().To);
        Assert.True(Directory.Exists(Path.Combine(root, "Proteus", "edit-times", OldBiboSkinWriter.BackupSubdir)),
                    "the edit is stamped for the undo order");
    }

    [Fact] // [AC-old-bibo-skin-1]
    public void Renamed_skin_reads_as_bibo_everywhere()
    {
        Assert.Equal("gen3", SecondSkinWriter.SkinMaterialBodyType(SkinB));
        Apply();
        var after = File.ReadAllBytes(file);
        var name = SecondSkinWriter.Parse(after).MatNames.Single(SecondSkinWriter.IsBodySkinMaterial);
        Assert.Equal("bibo", SecondSkinWriter.SkinMaterialBodyType(name));
        Assert.Equal("bibo", UVRemapService.InferBodyType(BiboPath));
        Assert.Equal("bibo", BodyCorrespondence.LayoutOf(ModelPartReader.Read(after)!));
    }

    [Fact] // [AC-old-bibo-skin-5]
    public void Undo_restores_bytes_and_declines()
    {
        Apply();
        Assert.Equal(OldBiboSkinWriter.Undone.Restored, OldBiboSkinWriter.RevertOrForget(root, ModelRel, decline: true, out _));
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.False(File.Exists(BackupPath));
        Assert.True(OldBiboSkinWriter.IsDeclined(root, ModelRel));
        Assert.Null(OldBiboSkinWriter.ReadRecord(root)!.Find(ModelRel));
    }

    [Fact] // [AC-old-bibo-skin-5]
    public void Undo_without_decline_leaves_nothing()
    {
        Apply();
        Assert.Equal(OldBiboSkinWriter.Undone.Restored, OldBiboSkinWriter.RevertOrForget(root, ModelRel, decline: false, out _));
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.False(File.Exists(Path.Combine(root, "Proteus", OldBiboSkinWriter.RecordFile)), "no record left");
        Assert.False(Directory.Exists(Path.Combine(root, "Proteus", OldBiboSkinWriter.BackupSubdir)), "no empty backup folders left");
        Assert.False(Directory.Exists(Path.Combine(root, "Proteus")), "the Proteus folder this fix made is gone with it");
    }

    [Fact] // [AC-old-bibo-skin-5]
    public void Undo_keeps_the_Proteus_folder_when_something_else_is_in_it()
    {
        var other = Path.Combine(root, "Proteus", "metadata.json");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllText(other, "{}");
        Apply();
        Assert.Equal(OldBiboSkinWriter.Undone.Restored, OldBiboSkinWriter.RevertOrForget(root, ModelRel, decline: false, out _));
        Assert.False(Directory.Exists(Path.Combine(root, "Proteus", OldBiboSkinWriter.BackupSubdir)));
        Assert.True(File.Exists(other));
    }

    /// <summary>A later Proteus edit of the renamed file: a brush save, with its own backup and stamp.</summary>
    private void BrushSave()
    {
        var brushBackup = Path.Combine(root, "Proteus", MeshVolumeService.BackupSubdir, ModelRel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(brushBackup)!);
        var before = File.ReadAllBytes(file);
        File.Copy(file, brushBackup);
        File.SetLastWriteTimeUtc(brushBackup, DateTime.UtcNow.AddMinutes(1));
        var edited = before.ToArray();
        edited[^1] ^= 0xFF;
        File.WriteAllBytes(file, edited);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(2));
        ModelBackupOrder.NoteEdit(root, MeshVolumeService.BackupSubdir, ModelRel, before, edited);
    }

    [Fact] // [AC-old-bibo-skin-6]
    public void Undo_refused_after_a_later_feature_edit()
    {
        Apply();
        BrushSave();
        var edited = File.ReadAllBytes(file);
        Assert.Equal(OldBiboSkinWriter.Undone.Refused, OldBiboSkinWriter.RevertOrForget(root, ModelRel, true, out var why));
        Assert.Contains(ModelBackupOrder.LaterFeature(root, OldBiboSkinWriter.BackupSubdir, ModelRel)!, why);
        Assert.Equal(edited, File.ReadAllBytes(file));
        Assert.True(File.Exists(BackupPath));
    }

    [Fact] // [EDGE-old-bibo-skin-24]
    public void Brush_save_over_renamed_file_keeps_record_and_backup()
    {
        Apply();
        BrushSave();
        Assert.Equal(OldBiboSkinWriter.Standing.LaterEdit, OldBiboSkinWriter.Reconcile(root, ModelRel, Hash));
        Assert.NotNull(OldBiboSkinWriter.ReadRecord(root)!.Find(ModelRel));
        Assert.True(File.Exists(BackupPath));
    }

    [Fact] // [EDGE-old-bibo-skin-8]
    public void In_turns_refusal_names_the_original_copy()
    {
        // The brush first, then the rename, then the brush again: in turns, so the refusal points at the oldest copy.
        var brushBackup = Path.Combine(root, "Proteus", MeshVolumeService.BackupSubdir, ModelRel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(brushBackup)!);
        File.Copy(file, brushBackup);
        File.SetLastWriteTimeUtc(brushBackup, DateTime.UtcNow.AddMinutes(-10));
        ModelBackupOrder.NoteChanged(root, MeshVolumeService.BackupSubdir, ModelRel);
        Apply();
        File.SetLastWriteTimeUtc(BackupPath, DateTime.UtcNow.AddMinutes(-5));
        ModelBackupOrder.NoteChanged(root, OldBiboSkinWriter.BackupSubdir, ModelRel);
        File.SetLastWriteTimeUtc(brushBackup, DateTime.UtcNow.AddMinutes(-1));
        ModelBackupOrder.NoteChanged(root, MeshVolumeService.BackupSubdir, ModelRel);

        var later = ModelBackupOrder.LaterEdit(root, OldBiboSkinWriter.BackupSubdir, ModelRel);
        Assert.NotNull(later);
        Assert.Equal(OldBiboSkinWriter.Undone.Refused, OldBiboSkinWriter.RevertOrForget(root, ModelRel, true, out var why));
        Assert.Equal(ModelBackupOrder.BlockedMessage(later!.Value), why);
    }

    [Fact] // [AC-old-bibo-skin-6]
    public void Undo_keeps_an_author_update()
    {
        Apply();
        var update = Gen3Garment();
        File.WriteAllBytes(file, update);   // the author's new version: no Proteus backup of it
        Assert.Equal(OldBiboSkinWriter.Undone.Forgotten, OldBiboSkinWriter.RevertOrForget(root, ModelRel, true, out _));
        Assert.Equal(update, File.ReadAllBytes(file));
        Assert.False(File.Exists(BackupPath));
        Assert.False(Directory.Exists(Path.Combine(root, "Proteus", OldBiboSkinWriter.BackupSubdir)), "no empty backup folders left");
    }

    [Fact] // [EDGE-old-bibo-skin-7]
    public void Reconcile_forgets_author_update_and_replans()
    {
        Apply();
        File.WriteAllBytes(file, Gen3Garment());
        Assert.Equal(OldBiboSkinWriter.Standing.AuthorUpdate, OldBiboSkinWriter.Reconcile(root, ModelRel, Hash));
        Assert.Null(OldBiboSkinWriter.ReadRecord(root)?.Find(ModelRel));
        Assert.False(File.Exists(BackupPath));
        Assert.False(Directory.Exists(Path.Combine(root, "Proteus", OldBiboSkinWriter.BackupSubdir)), "no empty backup folders left");
        // Planned afresh: the writer takes the new file as its original.
        Assert.Equal(OldBiboSkinWriter.Applied.Written, Apply());
        Assert.Equal(OldBiboSkinWriter.Sha256(Gen3Garment()), OldBiboSkinWriter.ReadRecord(root)!.Find(ModelRel)!.Original);
    }

    [Fact] // [EDGE-old-bibo-skin-5]
    public void Hash_mismatch_writes_nothing()
    {
        var applied = OldBiboSkinWriter.Apply(root, ModelRel, Rename, new string('0', 64), () => true, out _);
        Assert.Equal(OldBiboSkinWriter.Applied.Changed, applied);
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.False(File.Exists(BackupPath));
        Assert.Null(OldBiboSkinWriter.ReadRecord(root));
    }

    [Fact] // [EDGE-old-bibo-skin-6]
    public void Failed_write_leaves_file_record_and_no_backup()
    {
        OldBiboSkinWriter.BeforeReplace = _ => throw new IOException("locked");
        try
        {
            Assert.Equal(OldBiboSkinWriter.Applied.WriteFailed, Apply());
        }
        finally { OldBiboSkinWriter.BeforeReplace = null; }
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.False(File.Exists(BackupPath), "the backup this attempt made is gone");
        Assert.Null(OldBiboSkinWriter.ReadRecord(root));
    }

    [Fact] // [EDGE-old-bibo-skin-19]
    public void Validation_failure_writes_nothing()
    {
        // A rename the bytes do not bear out: validation compares against the names asked for.
        var after = ModelAttributeWriter.RenameMaterial(original, SkinB, SkinBibo);
        Assert.NotNull(OldBiboSkinWriter.Validate(original, after, [(SkinB, "/mt_c0201b0001_xx.mtrl")]));
        var corrupt = after.ToArray();
        Array.Clear(corrupt, corrupt.Length - 64, 64);   // index data changed
        Assert.NotNull(OldBiboSkinWriter.Validate(original, corrupt, Rename));
        Assert.NotNull(OldBiboSkinWriter.Validate(original, [1, 2, 3], Rename));

        // A model the rename cannot even parse: nothing written.
        File.WriteAllBytes(file, [1, 2, 3, 4]);
        Assert.Equal(OldBiboSkinWriter.Applied.WriteFailed, Apply());
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(file));
        Assert.False(File.Exists(BackupPath));
    }

    [Fact] // [EDGE-old-bibo-skin-13]
    public void MayWrite_false_writes_nothing()
    {
        Assert.Equal(OldBiboSkinWriter.Applied.Stopped, Apply(() => false));
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.False(File.Exists(BackupPath));
    }

    [Fact] // [EDGE-old-bibo-skin-21]
    public void Corrupt_record_blocks_write_and_undo_reports_nothing()
    {
        Directory.CreateDirectory(Path.Combine(root, "Proteus"));
        File.WriteAllText(Path.Combine(root, "Proteus", OldBiboSkinWriter.RecordFile), "{ not json");
        Assert.Equal(OldBiboSkinWriter.Applied.RecordUnreadable, Apply());
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.Equal(OldBiboSkinWriter.Undone.Nothing, OldBiboSkinWriter.RevertOrForget(root, ModelRel, true, out _));
    }

    [Fact] // [EDGE-old-bibo-skin-6]
    public void Failed_record_write_puts_the_original_back_and_drops_the_new_backup()
    {
        OldBiboSkinWriter.BeforeRecord = _ => throw new IOException("record locked");
        try { Assert.Equal(OldBiboSkinWriter.Applied.WriteFailed, Apply()); }
        finally { OldBiboSkinWriter.BeforeRecord = null; }
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.False(File.Exists(BackupPath));
        Assert.Null(OldBiboSkinWriter.ReadRecord(root));
    }

    [Fact] // [EDGE-old-bibo-skin-6]
    public void Failed_rollback_keeps_the_only_backup_and_says_where()
    {
        OldBiboSkinWriter.BeforeRecord = _ => throw new IOException("record locked");
        OldBiboSkinWriter.BeforeRestore = _ => throw new IOException("file locked");
        string message;
        try
        {
            Assert.Equal(OldBiboSkinWriter.Applied.WriteFailed,
                         OldBiboSkinWriter.Apply(root, ModelRel, Rename, Hash, () => true, out message));
        }
        finally
        {
            OldBiboSkinWriter.BeforeRecord = null;
            OldBiboSkinWriter.BeforeRestore = null;
        }
        Assert.NotEqual(original, File.ReadAllBytes(file));        // the rename still stands
        Assert.Equal(original, File.ReadAllBytes(BackupPath));     // and the original is kept
        Assert.Contains("could not be put back", message);
        Assert.Contains(OldBiboSkinWriter.BackupSubdir + "/" + ModelRel, message);
    }

    [Fact] // [AC-old-bibo-skin-6]
    public void Undo_refuses_when_the_backup_is_missing()
    {
        Apply();
        File.Delete(BackupPath);
        Assert.Equal(OldBiboSkinWriter.Undone.Refused, OldBiboSkinWriter.RevertOrForget(root, ModelRel, true, out var why));
        Assert.Contains("missing", why);
        Assert.NotNull(OldBiboSkinWriter.ReadRecord(root)!.Find(ModelRel));
    }

    [Fact] // [AC-old-bibo-skin-6]
    public void Undo_fails_without_changing_anything_when_the_file_cannot_be_read()
    {
        Apply();
        var renamed = File.ReadAllBytes(file);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(OldBiboSkinWriter.Undone.Failed, OldBiboSkinWriter.RevertOrForget(root, ModelRel, true, out _));
        Assert.Equal(renamed, File.ReadAllBytes(file));
        Assert.True(File.Exists(BackupPath));
        Assert.NotNull(OldBiboSkinWriter.ReadRecord(root)!.Find(ModelRel));
    }

    [Fact] // [EDGE-old-bibo-skin-7] [EDGE-old-bibo-skin-24]
    public void Another_features_older_backup_is_not_taken_for_an_author_update()
    {
        // The brush edited first (its backup older), the rename after; then the file changed with no newer stamp.
        var brushBackup = Path.Combine(root, "Proteus", MeshVolumeService.BackupSubdir, ModelRel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(brushBackup)!);
        File.Copy(file, brushBackup);
        File.SetLastWriteTimeUtc(brushBackup, DateTime.UtcNow.AddHours(-1));
        Apply();
        File.WriteAllBytes(file, Gen3Garment());

        Assert.Null(ModelBackupOrder.LaterEdit(root, OldBiboSkinWriter.BackupSubdir, ModelRel));
        Assert.Equal(OldBiboSkinWriter.Standing.LaterEdit, OldBiboSkinWriter.Reconcile(root, ModelRel, Hash));
        Assert.Equal(OldBiboSkinWriter.Undone.Refused, OldBiboSkinWriter.RevertOrForget(root, ModelRel, true, out var why));
        Assert.Contains("another Proteus edit", why);
        Assert.True(File.Exists(BackupPath));
        Assert.NotNull(OldBiboSkinWriter.ReadRecord(root)!.Find(ModelRel));
    }
}
