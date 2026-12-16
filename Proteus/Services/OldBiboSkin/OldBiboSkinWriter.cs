using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Proteus.Services.OldBiboSkin;

/// <summary>
/// Renames a worn model's women's <c>_b</c> skin material to <c>_bibo</c> in place (plan old-bibo-skin, decisions
/// 10–13): backed up once in <c>Proteus/biboskin-backup</c>, recorded in <c>Proteus/biboskin.json</c>, ordered against
/// the other in-place model edits by <see cref="ModelBackupOrder"/>, and never written over bytes other than the ones the
/// vote judged. Every path goes through <see cref="ModPath"/>; the record's paths come from the mod's folder, which a
/// third party can ship, so a path that would land outside the mod is dropped. The manifest and groups are never touched.
/// </summary>
internal static class OldBiboSkinWriter
{
    public const string BackupSubdir = "biboskin-backup";
    public const string RecordFile = "biboskin.json";
    private const string Feature = "old Bibo skin";

    /// <summary>One file renamed: what it was called, what it is called now, and the bytes before and after.</summary>
    public sealed class FileEntry
    {
        public string Rel { get; set; } = "";
        public List<NameEntry> Names { get; set; } = [];
        public string Original { get; set; } = "";
        public string Written { get; set; } = "";
    }

    public sealed class NameEntry
    {
        public string From { get; set; } = "";
        public string To { get; set; } = "";
    }

    public sealed class Record
    {
        public int Version { get; set; } = 1;
        public List<FileEntry> Files { get; set; } = [];
        public List<string> Declined { get; set; } = [];

        public FileEntry? Find(string rel)
            => Files.FirstOrDefault(f => string.Equals(f.Rel, Rel(rel), StringComparison.OrdinalIgnoreCase));
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    internal static string Rel(string rel) => rel.Replace('\\', '/').TrimStart('/');

    internal static string Sha256(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string RecordPath(string modRoot)
        => Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile);

    /// <summary>The result of reading a mod's record.</summary>
    public enum RecordState { Missing, Ok, Unreadable }

    /// <summary>The mod's record, null when there is none or it cannot be read (<paramref name="state"/> says which).
    /// Entries naming a path outside the mod are dropped and noted once.</summary>
    public static Record? ReadRecord(string modRoot, out RecordState state)
    {
        state = RecordState.Missing;
        var path = RecordPath(modRoot);
        try
        {
            if (!File.Exists(path)) return null;
            var record = JsonSerializer.Deserialize<Record>(File.ReadAllText(path), Json);
            if (record == null || record.Version != 1) { state = RecordState.Unreadable; return null; }
            record.Files ??= [];
            record.Declined ??= [];
            int before = record.Files.Count + record.Declined.Count;
            record.Files = record.Files.Where(f => f != null && ModPath.TryResolve(modRoot, Rel(f.Rel ?? ""), out _)
                                                   && f.Names is { Count: > 0 })
                                       .Select(f => { f.Rel = Rel(f.Rel); return f; }).ToList();
            record.Declined = record.Declined.Where(d => d != null && ModPath.TryResolve(modRoot, Rel(d), out _))
                                             .Select(Rel).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            ModPath.NoteDropped(Feature, modRoot, before - record.Files.Count - record.Declined.Count);
            state = RecordState.Ok;
            return record;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or NotSupportedException or ArgumentException)
        {
            state = RecordState.Unreadable;
            return null;
        }
    }

    public static Record? ReadRecord(string modRoot) => ReadRecord(modRoot, out _);

    private static void WriteRecord(string modRoot, Record record)
    {
        var path = RecordPath(modRoot);
        if (record.Files.Count == 0 && record.Declined.Count == 0)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        PenumbraModMeta.AtomicWrite(path, JsonSerializer.Serialize(record, Json));
    }

    public static bool IsDeclined(string modRoot, string rel)
        => ReadRecord(modRoot)?.Declined.Contains(Rel(rel), StringComparer.OrdinalIgnoreCase) == true;

    /// <summary>Lift the declines on <paramref name="rels"/> ("Fix what I'm wearing now"). Never throws.</summary>
    public static void ClearDeclines(string modRoot, IEnumerable<string> rels)
    {
        try
        {
            var record = ReadRecord(modRoot, out var state);
            if (record == null || state != RecordState.Ok) return;
            var drop = rels.Select(Rel).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (record.Declined.RemoveAll(drop.Contains) > 0) WriteRecord(modRoot, record);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What a rename did.</summary>
    public enum Applied { Written, Changed, WriteFailed, RecordUnreadable, Stopped }

    /// <summary>Test hook: runs after the backup is taken and before the file is replaced; a throw is a failed write.</summary>
    internal static Action<string>? BeforeReplace;

    /// <summary>Test hook: runs before the record is written; a throw is a failed record write.</summary>
    internal static Action<string>? BeforeRecord;

    /// <summary>Test hook: runs before a failed record write's rollback puts the original back; a throw fails it.</summary>
    internal static Action<string>? BeforeRestore;

    /// <summary>
    /// Rename <paramref name="names"/> in <paramref name="rel"/>, but only while the file still hashes to
    /// <paramref name="expectedHash"/> (the bytes the vote judged) and <paramref name="mayWrite"/> holds. The renamed bytes
    /// are validated structurally (<see cref="Validate"/>) before anything is written. Any failure leaves the file and the
    /// record as they were and removes a backup this attempt created.
    /// </summary>
    public static Applied Apply(string modRoot, string rel, IReadOnlyList<(string From, string To)> names,
                                string expectedHash, Func<bool> mayWrite, out string message)
    {
        message = "";
        rel = Rel(rel);
        if (!ModPath.TryResolve(modRoot, rel, out var target) || !ModPath.TryBackup(modRoot, BackupSubdir, rel, out var backup))
        {
            message = "the path is outside the mod";
            return Applied.WriteFailed;
        }
        var record = ReadRecord(modRoot, out var state);
        if (state == RecordState.Unreadable) { message = "the record cannot be read"; return Applied.RecordUnreadable; }
        record ??= new Record();

        byte[] before;
        try { before = File.ReadAllBytes(target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            message = ex.Message;
            return Applied.WriteFailed;
        }
        if (!string.Equals(Sha256(before), expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            message = "the file changed since it was judged";
            return Applied.Changed;
        }

        byte[] after;
        try
        {
            after = before;
            foreach (var (from, to) in names) after = ModelAttributeWriter.RenameMaterial(after, from, to);
        }
        catch (Exception ex) { message = "the rename failed: " + ex.Message; return Applied.WriteFailed; }
        string? invalid;
        // A malformed but parseable file must not throw out of the walk after an earlier mod was already written.
        try { invalid = Validate(before, after, names); }
        catch (Exception ex) { invalid = "the renamed model could not be checked: " + ex.Message; }
        if (invalid != null) { message = invalid; return Applied.WriteFailed; }
        if (!mayWrite()) return Applied.Stopped;

        bool createdBackup = false;
        try
        {
            if (!File.Exists(backup))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.Copy(target, backup);
                createdBackup = true;
            }
            BeforeReplace?.Invoke(target);
            PenumbraModMeta.AtomicWrite(target, after);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (createdBackup) TryDelete(backup);
            message = ex.Message;
            return Applied.WriteFailed;
        }

        try
        {
            ModelBackupOrder.NoteEdit(modRoot, BackupSubdir, rel, before, after);
            var entry = record.Find(rel);
            if (entry == null)
            {
                entry = new FileEntry { Rel = rel, Original = Sha256(before) };
                record.Files.Add(entry);
            }
            foreach (var (from, to) in names)
                if (!entry.Names.Any(n => string.Equals(n.From, from, StringComparison.OrdinalIgnoreCase)))
                    entry.Names.Add(new NameEntry { From = from, To = to });
            entry.Written = Sha256(after);
            record.Declined.RemoveAll(d => string.Equals(d, rel, StringComparison.OrdinalIgnoreCase));
            BeforeRecord?.Invoke(modRoot);
            WriteRecord(modRoot, record);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The rename is on disk but not recorded: put the original back so nothing untracked is left. The backup goes
            // only once the original is back; while the renamed file stands, the backup is the only copy of the original.
            message = "the record could not be written: " + ex.Message;
            try
            {
                BeforeRestore?.Invoke(target);
                PenumbraModMeta.AtomicWrite(target, before);
                if (createdBackup) TryDelete(backup);
            }
            catch (Exception rex) when (rex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                message += $"; the original could not be put back either ({rex.Message}) — it is kept at "
                         + $"{SidecarDiscoveryService.SidecarSubdir}/{BackupSubdir}/{rel}";
            }
            return Applied.WriteFailed;
        }
        return Applied.Written;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        PruneBackupFolders(path);
    }

    /// <summary>Remove the folders a deleted backup leaves empty, from its own folder up to <c>biboskin-backup</c> and
    /// the mod's <c>Proteus</c> folder (only when nothing else is in it), never above it and never through a link: Undo
    /// leaves the mod's folders as it found them.</summary>
    private static void PruneBackupFolders(string backup)
    {
        if (string.IsNullOrEmpty(backup)) return;   // TryBackup refused: there is no backup folder to tidy
        var top = Path.DirectorySeparatorChar + SidecarDiscoveryService.SidecarSubdir + Path.DirectorySeparatorChar + BackupSubdir;
        try
        {
            var full = Path.GetFullPath(backup);
            int at = full.IndexOf(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return;
            var stop = full[..(at + 1 + SidecarDiscoveryService.SidecarSubdir.Length)];   // <mod>/Proteus
            for (var dir = Path.GetDirectoryName(full); dir != null && dir.Length >= stop.Length; dir = Path.GetDirectoryName(dir))
            {
                var info = new DirectoryInfo(dir);
                if (!info.Exists || info.LinkTarget != null || info.EnumerateFileSystemInfos().Any()) return;
                info.Delete();
                if (dir.Length == stop.Length) return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }

    /// <summary>
    /// Null when <paramref name="after"/> is <paramref name="before"/> with only <paramref name="names"/> renamed — the
    /// string block grown or shrunk, the offsets past it moved by exactly that, every buffer byte and LOD0 vertex the
    /// same — else why not. A malformed .mdl crashes the game, so nothing short of this is written.
    /// </summary>
    internal static string? Validate(byte[] before, byte[] after, IReadOnlyList<(string From, string To)> names)
    {
        SecondSkinWriter.Source a, b;
        try { a = SecondSkinWriter.Parse(before); b = SecondSkinWriter.Parse(after); }
        catch (Exception ex) { return "the renamed model does not parse: " + ex.Message; }

        if (a.MeshCount != b.MeshCount || a.SubmeshCount != b.SubmeshCount || a.BoneCount != b.BoneCount
            || a.MatCount != b.MatCount || a.AttrNames.Length != b.AttrNames.Length
            || a.Lod0MeshIndex != b.Lod0MeshIndex || a.Lod0MeshCount != b.Lod0MeshCount
            || a.Shapes.Count != b.Shapes.Count)
            return "a count changed";

        var renamed = names.ToDictionary(n => n.From, n => n.To, StringComparer.Ordinal);
        for (int i = 0; i < a.MatNames.Count; i++)
        {
            var want = renamed.TryGetValue(a.MatNames[i], out var to) ? to : a.MatNames[i];
            if (!string.Equals(b.MatNames[i], want, StringComparison.Ordinal)) return $"material {i} reads {b.MatNames[i]}";
        }
        if (!a.BoneNames.SequenceEqual(b.BoneNames) || !a.AttrNames.SequenceEqual(b.AttrNames)
            || !a.Shapes.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(b.Shapes.Keys.OrderBy(k => k, StringComparer.Ordinal)))
            return "a bone, attribute or shape name changed";

        int grow = (int)b.StrSize - (int)a.StrSize;
        if (after.Length - before.Length != grow) return "the file grew by more than the string block";
        if (b.StrBlock != a.StrBlock) return "the string block moved";
        if (b.Vb - a.Vb != grow || b.Ib - a.Ib != grow) return "the buffers did not move with the string block";
        if (!before.AsSpan(a.Vb).SequenceEqual(after.AsSpan(b.Vb))) return "the vertex or index data changed";
        if (!before.AsSpan(0, a.StrBlock).SequenceEqual(after.AsSpan(0, b.StrBlock)))
        {
            // Only RuntimeSize (8), the vertex/index offsets (16..40) and the string block size may differ before it.
            if (BitConverter.ToUInt32(after, 8) != BitConverter.ToUInt32(before, 8) + (uint)grow) return "the runtime size is wrong";
            for (int at = 16; at < 40; at += 4)
            {
                uint x = BitConverter.ToUInt32(before, at), y = BitConverter.ToUInt32(after, at);
                if (x == 0 ? y != 0 : y != x + (uint)grow) return "a header offset moved wrongly";
            }
            var ha = before.AsSpan(0, a.StrBlock).ToArray();
            var hb = after.AsSpan(0, b.StrBlock).ToArray();
            for (int at = 8; at < 12; at++) hb[at] = ha[at];
            for (int at = 16; at < 40; at++) hb[at] = ha[at];
            for (int at = a.DeclEnd + 4; at < a.DeclEnd + 8 && at < ha.Length; at++) hb[at] = ha[at];
            if (!ha.AsSpan().SequenceEqual(hb)) return "the header changed";
        }
        for (int l = 0; l < 3; l++)
            foreach (int field in new[] { 52, 56 })
            {
                uint x = BitConverter.ToUInt32(before, a.LodStart + l * 60 + field);
                uint y = BitConverter.ToUInt32(after, b.LodStart + l * 60 + field);
                if (x == 0 ? y != 0 : y != x + (uint)grow) return "a LOD offset moved wrongly";
            }

        if (!SecondSkinWriter.TryReadLod0Geometry(before, out var pa, out var ua, out var ta, keepMaterial: _ => true)
            || !SecondSkinWriter.TryReadLod0Geometry(after, out var pb, out var ub, out var tb, keepMaterial: _ => true)
            || !pa.AsSpan().SequenceEqual(pb) || !ua.AsSpan().SequenceEqual(ub) || !ta.AsSpan().SequenceEqual(tb))
            return "the LOD0 geometry changed";
        return null;
    }

    /// <summary>What <see cref="RevertOrForget"/> did with one file.</summary>
    public enum Undone { Nothing, Restored, Forgotten, Refused, Failed }

    /// <summary>
    /// Undo one renamed file: restore the backup when the file is still what Proteus wrote and no later feature edited
    /// it; forget the entry (keeping the file) when the author's update replaced it; refuse, naming the feature, when
    /// another Proteus feature edited it since. With <paramref name="decline"/> the file is not renamed again.
    /// </summary>
    public static Undone RevertOrForget(string modRoot, string rel, bool decline, out string message)
    {
        message = "";
        rel = Rel(rel);
        var record = ReadRecord(modRoot, out var state);
        if (state != RecordState.Ok || record?.Find(rel) is not { } entry) return Undone.Nothing;
        if (!ModPath.TryResolve(modRoot, rel, out var target) || !ModPath.TryBackup(modRoot, BackupSubdir, rel, out var backup))
            return Undone.Nothing;

        string? now = null;
        try { if (File.Exists(target)) now = Sha256(File.ReadAllBytes(target)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { message = ex.Message; return Undone.Failed; }

        if (ModelBackupOrder.LaterEdit(modRoot, BackupSubdir, rel) is { } later)
        {
            message = ModelBackupOrder.BlockedMessage(later);
            return Undone.Refused;
        }

        try
        {
            if (!string.Equals(now, entry.Written, StringComparison.OrdinalIgnoreCase))
            {
                // Changed since, while another Proteus feature's backup of it stands: as Reconcile does, that is not
                // taken for the author's update — refuse rather than let our backup go.
                if (OtherFeatureStands(modRoot, rel))
                {
                    message = ProteusLoc.Localize("OldBiboSkin.Undo.OtherEditStands",
                        "the file changed since the rename while another Proteus edit of it still stands; undo that edit first");
                    return Undone.Refused;
                }
                // Replaced since — the author's update — and no other Proteus edit stands: keep it, let the backup go.
                TryDelete(backup);
                record.Files.Remove(entry);
                if (decline) AddDecline(record, rel);
                WriteRecord(modRoot, record);
                ModelBackupOrder.ForgetUndone(modRoot, BackupSubdir);
                PruneBackupFolders(backup);
                return Undone.Forgotten;
            }
            if (!File.Exists(backup))
            {
                message = ProteusLoc.Localize("OldBiboSkin.Undo.BackupMissing",
                                              "the backup of this file is missing, so it can't be put back");
                return Undone.Refused;
            }
            PenumbraModMeta.AtomicWrite(target, File.ReadAllBytes(backup));
            File.Delete(backup);
            record.Files.Remove(entry);
            if (decline) AddDecline(record, rel);
            WriteRecord(modRoot, record);
            ModelBackupOrder.ForgetUndone(modRoot, BackupSubdir);
            PruneBackupFolders(backup);   // last: the record and stamps may have left the Proteus folder empty too
            return Undone.Restored;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            message = ex.Message;
            return Undone.Failed;
        }
    }

    private static void AddDecline(Record record, string rel)
    {
        if (!record.Declined.Contains(rel, StringComparer.OrdinalIgnoreCase)) record.Declined.Add(rel);
    }

    /// <summary>How a recorded file stands against its record before a walk plans it (decision 13).</summary>
    public enum Standing { NotRecorded, Ours, Original, AuthorUpdate, LaterEdit }

    /// <summary>
    /// Whether a recorded file is still Proteus's rename, back to the original, replaced by the author (forgotten here,
    /// so a walk plans it afresh), or edited since by another Proteus feature (left alone: record and backup stay).
    /// </summary>
    /// <param name="hash">The file's SHA-256 as it stands (<see cref="Sha256"/>).</param>
    public static Standing Reconcile(string modRoot, string rel, string hash)
    {
        rel = Rel(rel);
        var record = ReadRecord(modRoot, out var state);
        if (state != RecordState.Ok || record?.Find(rel) is not { } entry) return Standing.NotRecorded;
        if (string.Equals(hash, entry.Written, StringComparison.OrdinalIgnoreCase)) return Standing.Ours;
        if (string.Equals(hash, entry.Original, StringComparison.OrdinalIgnoreCase)) return Standing.Original;
        if (ModelBackupOrder.LaterEdit(modRoot, BackupSubdir, rel) != null
            || OtherFeatureStands(modRoot, rel))
            return Standing.LaterEdit;
        try
        {
            if (ModPath.TryBackup(modRoot, BackupSubdir, rel, out var backup)) TryDelete(backup);
            record.Files.Remove(entry);
            WriteRecord(modRoot, record);
            ModelBackupOrder.ForgetUndone(modRoot, BackupSubdir);
            PruneBackupFolders(backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Standing.LaterEdit; }
        return Standing.AuthorUpdate;
    }

    /// <summary>Another feature's backup of the file stands (any of them but ours).</summary>
    private static bool OtherFeatureStands(string modRoot, string rel)
    {
        foreach (var subdir in ModelBackupOrder.FeatureSubdirs())
        {
            if (string.Equals(subdir, BackupSubdir, StringComparison.OrdinalIgnoreCase)) continue;
            if (ModPath.TryBackup(modRoot, subdir, rel, out var b) && File.Exists(b)) return true;
        }
        return false;
    }
}
