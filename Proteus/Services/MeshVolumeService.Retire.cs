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
    /// resolves outside the mod, "backups-inside-mod" when <c>backupsTo</c> is in it, or "io" when the record could not be
    /// written (then nothing was moved).</param>
    /// <param name="Retired">The record entries retired (or that would be).</param>
    internal sealed record RetireOutcome(bool Done, string Code, int Retired);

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
    /// <paramref name="backupsTo"/>/&lt;rel&gt;. The record is written first and the backups moved last, so a failure in
    /// between leaves backups the record no longer names — never a record naming a backup that is gone. Refuses, touching
    /// nothing, when a rel resolves outside the mod, when <paramref name="backupsTo"/> lies inside it, or when any other
    /// feature holds a backup of a rel (<see cref="BackedUpByOther"/>). Rels match the record whatever their case or slash.
    /// </summary>
    /// <param name="check">Run every check and say what would happen, writing nothing.</param>
    internal static RetireOutcome Retire(string modRoot, IReadOnlyCollection<string> rels, string backupsTo, bool check = false)
    {
        lock (WriteLock)
        {
            if (PenumbraModMeta.IsAtOrUnder(backupsTo, modRoot)) return new RetireOutcome(false, "backups-inside-mod", 0);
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
            var named = record == null
                ? []
                : wanted.Where(r => record.Files.Contains(r, StringComparer.OrdinalIgnoreCase)
                                    || record.Versions.ContainsKey(r) || record.Worst.ContainsKey(r)).ToList();
            if (record == null || named.Count == 0) return new RetireOutcome(true, "nothing", 0);
            if (check) return new RetireOutcome(true, "would-retire", named.Count);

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

            // The backups last, moved out of the mod and kept: the record no longer names them.
            foreach (var rel in named)
            {
                var (backup, to) = at[rel];
                if (!File.Exists(backup)) continue;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Move(backup, to, overwrite: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Left in the mod but no longer recorded: inert (only a record entry makes Undo use it). A file
                    // already kept at that path is never written over.
                }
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
