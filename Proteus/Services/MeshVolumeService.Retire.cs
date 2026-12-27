using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// Retiring brush entries for models that have been replaced as a whole — a refit remade from scratch — so the brush's
/// Undo can never copy the old model back over the new one. The edits themselves are gone with the file they were in:
/// what is retired is only the brush's memory of them, and its backup of the file from before, which is moved OUT of the
/// mod (kept, never deleted) to a folder of the caller's choosing.
/// </summary>
internal static partial class MeshVolumeService
{
    /// <summary>What <see cref="Retire"/> did, or would do.</summary>
    /// <param name="Code">"retired" (or "would-retire" on a check), "nothing" when no rel is in the record,
    /// "blocked:&lt;feature folder&gt;" when another feature holds a backup of one of them, "outside-mod" when a rel
    /// resolves outside the mod, "backups-inside-mod" when <c>backupsTo</c> is in it, "backups-around-mod" when it holds the
    /// mod (the backups would land in the mods folder, or beside the mod in its parent), "io" when the record could not be
    /// written (then nothing was moved), "backup-not-moved:&lt;rel&gt;[;&lt;rel&gt;…]" when backups could not be moved out
    /// of the mod — their record entries are put back (a backup left in the mod is never inert: the brush's next stroke
    /// would keep it as the original, and other features read its presence as an edit) and the others are retired — or
    /// "record-not-restored:&lt;rel&gt;[;…]" when, on top of that, the record could not be written back: those backups are
    /// in the mod with no record naming them, for the caller to put right by hand.</param>
    /// <param name="Retired">The record entries retired (or that would be).</param>
    internal sealed record RetireOutcome(bool Done, string Code, int Retired);

    /// <summary><see cref="Retire"/>'s code when the record is there but cannot be read, and the brush holds a backup of one
    /// of the files: nothing is touched.</summary>
    internal const string RecordUnreadable = "record-unreadable";

    /// <summary><paramref name="path"/>, or the first "name (n).ext" beside it that is free.</summary>
    private static string FreeName(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int n = 2; ; n++)
        {
            string next = Path.Combine(dir, $"{stem} ({n}){ext}");
            if (!File.Exists(next) && !Directory.Exists(next)) return next;
        }
    }

    /// <summary>
    /// The first feature folder other than <paramref name="except"/> holding a backup of <paramref name="rel"/>, or null.
    /// Any such backup, earlier or later than the brush's: replacing the file outright leaves that feature's Undo able to
    /// put its own older copy back (<see cref="ModelBackupOrder"/>), so the replacement must not happen.
    /// </summary>
    internal static string? BackedUpByOther(string modRoot, string rel, string? except)
    {
        foreach (var subdir in ModelBackupOrder.FeatureSubdirs())
        {
            if (except != null && string.Equals(subdir, except, StringComparison.OrdinalIgnoreCase)) continue;
            if (ModPath.TryBackup(modRoot, subdir, Rel(rel), out var backup) && File.Exists(backup)) return subdir;
        }
        return null;
    }

    /// <summary>
    /// Retire the brush's record entries for <paramref name="rels"/> and move their backups to
    /// <paramref name="backupsTo"/>/&lt;rel&gt;. The record is written first and the backups moved last; a backup that will
    /// not move has its record entry put back (see <see cref="RetireOutcome"/>'s codes), so the record never names a backup
    /// that is gone, nor leaves one in the mod unnamed but where even that write fails. Refuses, touching
    /// nothing, when a rel resolves outside the mod, when <paramref name="backupsTo"/> lies inside it or holds it, or when any other
    /// feature holds a backup of a rel (<see cref="BackedUpByOther"/>). Rels match the record whatever their case or slash.
    /// </summary>
    /// <param name="check">Run every check and say what would happen, writing nothing.</param>
    internal static RetireOutcome Retire(string modRoot, IReadOnlyCollection<string> rels, string backupsTo, bool check = false)
    {
        lock (WriteLock)
        {
            if (PenumbraModMeta.IsAtOrUnder(backupsTo, modRoot)) return new RetireOutcome(false, "backups-inside-mod", 0);
            if (PenumbraModMeta.IsAtOrUnder(modRoot, backupsTo)) return new RetireOutcome(false, "backups-around-mod", 0);
            var wanted = rels.Select(Rel).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            // Each backup with where it goes: under backupsTo by its path RESOLVED inside the mod, so a rel's own ".." can
            // never carry a move out of backupsTo.
            var at = new Dictionary<string, (string Backup, string To)>(StringComparer.OrdinalIgnoreCase);
            foreach (var rel in wanted)
            {
                if (!ModPath.TryResolve(modRoot, rel, out var file) || !ModPath.TryBackup(modRoot, BackupSubdir, rel, out var backup))
                    return new RetireOutcome(false, "outside-mod", 0);
                at[rel] = (backup, Path.Combine(Path.GetFullPath(backupsTo), Path.GetRelativePath(Path.GetFullPath(modRoot), file)));
            }
            foreach (var rel in wanted)
                if (BackedUpByOther(modRoot, rel, BackupSubdir) is { } other) return new RetireOutcome(false, "blocked:" + other, 0);

            var record = ReadRecord(modRoot);
            // There but held or garbled, with a backup of one of these: whether the brush edited it cannot be told.
            if (record == null && wanted.Any(r => MayBePatched(modRoot, r)))
                return new RetireOutcome(false, RecordUnreadable, 0);
            var named = record == null
                ? []
                : wanted.Where(r => record.Files.Contains(r, StringComparer.OrdinalIgnoreCase)
                                    || record.Versions.ContainsKey(r) || record.Worst.ContainsKey(r)).ToList();
            if (record == null || named.Count == 0) return new RetireOutcome(true, "nothing", 0);
            if (check) return new RetireOutcome(true, "would-retire", named.Count);

            // What each entry was, to put back for a backup that cannot be moved out.
            var saved = named.ToDictionary(r => r,
                r => (Files: record.Files.Where(f => f.Equals(r, StringComparison.OrdinalIgnoreCase)).ToList(),
                      Version: record.Versions.TryGetValue(r, out var v) ? v : (int?)null,
                      Worst: record.Worst.TryGetValue(r, out var w) ? w : (float?)null),
                StringComparer.OrdinalIgnoreCase);
            foreach (var rel in named)
            {
                record.Files.RemoveAll(f => f.Equals(rel, StringComparison.OrdinalIgnoreCase));
                record.Versions.Remove(rel);
                record.Worst.Remove(rel);
            }
            var recordPath = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile);
            try
            {
                if (record.Files.Count == 0 && record.Versions.Count == 0 && record.Worst.Count == 0) File.Delete(recordPath);
                else WriteRecord(modRoot, record);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new RetireOutcome(false, "io", 0);
            }

            // The backups last, moved out of the mod and kept: the record no longer names them. A file already kept at that
            // path (an earlier retire of the same model) is never written over: this one takes the next free name.
            var notMoved = new List<string>();
            foreach (var rel in named)
            {
                var (backup, to) = at[rel];
                if (!File.Exists(backup)) continue;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Move(backup, FreeName(to), overwrite: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    notMoved.Add(rel);
                }
            }
            if (notMoved.Count > 0)
            {
                // Still in the mod: recorded again, so the record and the backups agree.
                foreach (var rel in notMoved)
                {
                    var (files, version, worst) = saved[rel];
                    record.Files.AddRange(files);
                    if (version is { } v) record.Versions[rel] = v;
                    if (worst is { } w) record.Worst[rel] = w;
                }
                string which = string.Join(";", notMoved);
                try { WriteRecord(modRoot, record); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return new RetireOutcome(false, "record-not-restored:" + which, named.Count - notMoved.Count);
                }
                ModelBackupOrder.ForgetUndone(modRoot, BackupSubdir);
                return new RetireOutcome(false, "backup-not-moved:" + which, named.Count - notMoved.Count);
            }
            var backupDir = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, BackupSubdir);
            try
            {
                if (Directory.Exists(backupDir) && !Directory.EnumerateFiles(backupDir, "*", SearchOption.AllDirectories).Any())
                    Directory.Delete(backupDir, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* an empty folder is harmless */ }
            ModelBackupOrder.ForgetUndone(modRoot, BackupSubdir);
            return new RetireOutcome(true, "retired", named.Count);
        }
    }
}
