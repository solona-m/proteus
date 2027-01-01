using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Proteus.Services.HairFlow;

namespace Proteus.Services;

/// <summary>
/// The Shine slider's writes: a hair's mask textures, rewritten in place (<see cref="HairShineTexture"/>) under the
/// brush's own record and backups, so Undo saved changes covers them like the models and the wind's materials.
/// <para/>
/// Always made from the author's file. Which file that is rests on one answer, <see cref="JudgeShine"/>: a mask the author
/// updated since is the new original, and is never written over with the old one.
/// </summary>
internal static partial class MeshVolumeService
{
    /// <summary>Where the backup of a mask that has changed since goes: out of the undo's reach, and kept.</summary>
    internal const string SupersededSubdir = "meshvolume-backup-superseded";

    internal enum ShineState
    {
        /// <summary>The author's file.</summary>
        Original,
        /// <summary>What the slider wrote, at a known value.</summary>
        Ours,
        /// <summary>Recorded as changed without a Shine entry (an older Proteus dropped it): ours, value not known.</summary>
        Unknown,
        /// <summary>Neither: updated or edited since.</summary>
        Changed,
    }

    /// <param name="Percent">The value the file holds: 0 for the author's, null where it isn't known.</param>
    /// <param name="Hash">The file's own hash.</param>
    internal readonly record struct ShineJudged(ShineState State, int? Percent, string Hash, bool HasBackup);

    internal enum ShineProblem { None, Missing, Unreadable, Unsupported, BackupMissing, RecordUnreadable, ChangedMeanwhile, BackupStuck, NotWritten }

    /// <param name="Wrote">Whether the texture itself changed.</param>
    internal readonly record struct ShineResult(string Rel, bool Wrote, ShineProblem Problem);

    /// <summary>The moments a stop is tested at.</summary>
    internal enum ShineStep { Prepared, BackupSetAside, Recorded, Moved }

    /// <summary>Whose bytes a mask holds. The only place that compares hashes: setting, 0, the undo and the slider's own
    /// value all ask here.</summary>
    internal static ShineJudged JudgeShine(MeshVolumeRecord? record, string rel, string file, string backup)
    {
        var hash = HashOf(file);
        bool hasBackup = File.Exists(backup);
        var entry = record?.ShineOf(rel);
        bool named = record?.Files.Contains(rel, StringComparer.OrdinalIgnoreCase) == true;

        bool original = hasBackup ? new FileInfo(file).Length == new FileInfo(backup).Length && HashOf(backup) == hash
                                  : entry == null && !named;
        if (original) return new ShineJudged(ShineState.Original, 0, hash, hasBackup);
        if (entry == null) return new ShineJudged(named ? ShineState.Unknown : ShineState.Changed, null, hash, hasBackup);
        var match = Same(entry.Hash, hash) ? entry : entry.Previous is { } p && Same(p.Hash, hash) ? p : null;
        return match == null ? new ShineJudged(ShineState.Changed, null, hash, hasBackup)
             : new ShineJudged(match.Percent == null ? ShineState.Unknown : ShineState.Ours, match.Percent, hash, hasBackup);

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The value a mask holds now; null where it isn't known or can't be read.</summary>
    internal static int? ShineOf(string modRoot, string rel)
    {
        rel = Rel(rel);
        if (!ModPath.TryResolve(modRoot, rel, out var file) || !ModPath.TryBackup(modRoot, BackupSubdir, rel, out var backup)) return null;
        try
        {
            var judged = JudgeShine(ReadRecord(modRoot), rel, file, backup);
            return judged.State == ShineState.Changed ? 0 : judged.Percent;   // the author's update, which has none of ours
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Set the shine of every listed mask, each from its own original; 0 puts the author's exact file back. A file that
    /// can't be done is reported and the others go on. Worker thread: the masks are large, and only the last moves are
    /// made under <see cref="WriteLock"/>.
    /// </summary>
    internal static IReadOnlyList<ShineResult> SetShine(string modRoot, IEnumerable<string> rels, int percent,
                                                        HairShineTexture.Codec codec, Action<ShineStep, string>? at = null)
    {
        percent = Math.Clamp(percent, 0, 100);
        var results = new List<ShineResult>();
        foreach (var rel in rels.Select(Rel).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ShineResult result;
            try { result = SetOneShine(modRoot, rel, percent, codec, at); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Plugin.Log?.Warning("[Proteus] shine: {0} was not written ({1})", rel, ex.Message);
                result = new ShineResult(rel, false, ShineProblem.NotWritten);
            }
            results.Add(result);
        }
        return results;
    }

    private static ShineResult SetOneShine(string modRoot, string rel, int percent, HairShineTexture.Codec codec,
                                           Action<ShineStep, string>? at)
    {
        ShineResult Stop(ShineProblem problem) => new(rel, false, problem);
        if (!ModPath.TryResolve(modRoot, rel, out var file) || !ModPath.TryBackup(modRoot, BackupSubdir, rel, out var backup)
            || !File.Exists(file))
            return Stop(ShineProblem.Missing);
        PenumbraModMeta.ClearTempsOf(file);
        PenumbraModMeta.ClearTempsOf(backup);

        var record = ReadRecord(modRoot);
        if (record == null && HasRecordFile(modRoot)) return Stop(ShineProblem.RecordUnreadable);
        var (entry, named, stat) = (record?.ShineOf(rel), record?.Names(rel) == true, StatOf(file));
        var judged = JudgeShine(record, rel, file, backup);
        bool ours = judged.State is ShineState.Ours or ShineState.Unknown;
        if (ours && !judged.HasBackup) return Stop(ShineProblem.BackupMissing);
        if (percent == 0 && judged.State == ShineState.Original && !named && !judged.HasBackup) return Stop(ShineProblem.None);

        // ── everything slow, before the lock ──
        string? newFile = null, newBackup = null, hash = null;
        try
        {
            if (percent > 0)
            {
                var original = File.ReadAllBytes(ours ? backup : file);
                HairShineTexture.Result made;
                try { made = HairShineTexture.Apply(original, percent, codec); }
                catch (Exception ex)   // the codec's own; the other textures still go on
                {
                    Plugin.Log?.Warning(ex, "[Proteus] shine: {0} could not be encoded", rel);
                    return Stop(ShineProblem.NotWritten);
                }
                if (made.Bytes == null)
                    return Stop(made.Refused == HairShineTexture.Refusal.UnsupportedFormat ? ShineProblem.Unsupported : ShineProblem.Unreadable);
                hash = Convert.ToHexString(SHA256.HashData(made.Bytes));
                newFile = PenumbraModMeta.WriteTemp(file, made.Bytes);
                if (judged.State == ShineState.Changed || !judged.HasBackup)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    newBackup = PenumbraModMeta.TempName(backup);
                    File.Copy(file, newBackup);   // keeps the write time, which the undo order reads
                }
            }
            else if (ours) newFile = PenumbraModMeta.WriteTemp(file, File.ReadAllBytes(backup));
            at?.Invoke(ShineStep.Prepared, rel);

            lock (WriteLock)
            {
                // Read again: a stroke may have been saved meanwhile, and its entry must survive.
                var now = ReadRecord(modRoot);
                if (now == null && HasRecordFile(modRoot)) return Stop(ShineProblem.RecordUnreadable);
                if (now?.ShineOf(rel) != entry || (now?.Names(rel) == true) != named || StatOf(file) != stat)
                    return Stop(ShineProblem.ChangedMeanwhile);
                now ??= new MeshVolumeRecord();

                if (judged.State == ShineState.Changed)
                {
                    if (!SetAside(modRoot, rel, backup)) return Stop(ShineProblem.BackupStuck);
                    at?.Invoke(ShineStep.BackupSetAside, rel);
                }
                return percent > 0
                    ? WriteShine(modRoot, rel, file, backup, now, new ShineEntry(percent, hash!, PreviousOf(judged)), newFile!, newBackup, at)
                    : DropShine(modRoot, rel, file, backup, now, ours ? newFile : null);
            }
        }
        finally
        {
            foreach (var tmp in new[] { newFile, newBackup })
                if (tmp != null) try { File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>What the file holds before a write, when that is ours: the pair that matched it, which after a stopped write
    /// need not be the entry's newest.</summary>
    private static ShineEntry? PreviousOf(ShineJudged judged)
        => judged.State is ShineState.Ours or ShineState.Unknown ? new ShineEntry(judged.Percent, judged.Hash) : null;

    /// <summary>Backup, record, texture, in that order, so a stop anywhere leaves a file the record still recognises.</summary>
    private static ShineResult WriteShine(string modRoot, string rel, string file, string backup, MeshVolumeRecord record,
                                          ShineEntry entry, string newFile, string? newBackup, Action<ShineStep, string>? at)
    {
        if (newBackup != null) File.Move(newBackup, backup, overwrite: false);
        var old = record.Take(rel);
        try
        {
            record.Files.Add(rel);
            record.Versions[rel] = MeshVolumeSolve.Version;
            record.SetShine(rel, entry);
            WriteRecord(modRoot, record);
            at?.Invoke(ShineStep.Recorded, rel);
            PenumbraModMeta.MoveTemp(newFile, file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The texture is as it was: so is the record. A backup placed just now is a copy of it, and goes again.
            record.Take(rel);
            if (newBackup == null) record.PutBack(rel, old);
            if (SaveRecord(modRoot, record) && newBackup != null) DeleteBackup(modRoot, backup);
            throw;
        }
        at?.Invoke(ShineStep.Moved, rel);
        ModelBackupOrder.NoteChanged(modRoot, BackupSubdir, rel);
        record.SetShine(rel, entry with { Previous = null });
        SaveRecord(modRoot, record);   // failing leaves the previous value beside the new one, which still reads right
        return new ShineResult(rel, true, ShineProblem.None);
    }

    /// <summary>The value 0: the author's file back where it is ours, then the entry, then its backup.</summary>
    private static ShineResult DropShine(string modRoot, string rel, string file, string backup, MeshVolumeRecord record, string? restored)
    {
        if (restored != null) PenumbraModMeta.MoveTemp(restored, file);
        record.Take(rel);
        if (SaveRecord(modRoot, record)) DeleteBackup(modRoot, backup);
        return new ShineResult(rel, restored != null, ShineProblem.None);
    }

    /// <summary>Move a backup that no longer is the file's original out of the undo's reach, under a name of its own.</summary>
    /// <returns>False when it couldn't be moved; true as well when there is none.</returns>
    private static bool SetAside(string modRoot, string rel, string backup)
    {
        if (!File.Exists(backup)) return true;
        if (!ModPath.TryBackup(modRoot, SupersededSubdir, rel, out var to)) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(backup, FreeName(to), overwrite: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Plugin.Log?.Warning("[Proteus] shine: the old backup of {0} could not be set aside ({1})", rel, ex.Message);
            return false;
        }
    }

    /// <summary>Write the record, or delete it when nothing is left in it. False when that failed.</summary>
    private static bool SaveRecord(string modRoot, MeshVolumeRecord record)
    {
        try
        {
            if (record.IsEmpty) File.Delete(Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile));
            else WriteRecord(modRoot, record);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Plugin.Log?.Warning("[Proteus] the brush's record could not be updated ({0})", ex.Message);
            return false;
        }
    }

    /// <summary>Delete one backup the record no longer names, and the backup folder once it holds none.</summary>
    private static void DeleteBackup(string modRoot, string backup)
    {
        var dir = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, BackupSubdir);
        try
        {
            File.Delete(backup);
            if (Directory.Exists(dir) && !Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any()) Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* equal to the file: read as its original */ }
        ModelBackupOrder.ForgetUndone(modRoot, BackupSubdir);
    }

    private static (long Length, DateTime Written) StatOf(string file)
    {
        var info = new FileInfo(file);
        return (info.Length, info.LastWriteTimeUtc);
    }

    private static string HashOf(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(s));
    }
}
