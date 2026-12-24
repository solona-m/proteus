using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CheapLoc;

namespace Proteus.Services;

/// <summary>
/// Which of Proteus's in-place model edits has to be undone before another, so they are undone in the reverse
/// of the order they were made.
/// <para/>
/// Five features edit a mod's files in place — part switches, hat fitting, the brush, the gear shader upgrade and
/// matcaps — and each keeps its OWN backup of a file, taken the first time it edits it. So each feature's idea of
/// "the original" is whatever the feature before it left. Undoing out of order restores bytes from before a change
/// that has already been undone.
/// <para/>
/// <b>First edit.</b> A backup is <c>File.Copy</c>'d, which keeps the source's last-write time, and the source is
/// whatever the previous feature last wrote — so a later feature's backup carries a later time than an earlier one's.
/// <para/>
/// <b>Last edit (#146).</b> A feature's later saves leave no trace in its backup, so each in-place write that changes a
/// file's bytes also writes an edit stamp, <c>Proteus/edit-times/&lt;feature backup folder&gt;/&lt;rel&gt;.edit</c>,
/// one line <c>1 &lt;backupTicks&gt; &lt;writtenTicks&gt;</c>: the feature's backup time when stamped and the written
/// file's own time. A stamp counts only while its backup time still matches the backup on disk (exactly, or floored
/// to 2 s when the backup sits on a 2-second boundary, as an archiver leaves it). Penumbra's installer keeps no file
/// times, so after a reinstall every stamp is ignored and the first-edit rule decides — never a deadlock. The stamp
/// file's own time is never read. Names end in <c>.edit</c>, never a game-file extension (Penumbra migrates every
/// <c>.mdl</c> it imports).
/// <para/>
/// Y blocks X when Y's backup is newer than X's (the first-edit rule), or Y has a valid stamp written after X's backup.
/// When each blocks the other the two changed the file <b>in turns</b>: one backup per feature can't rebuild the file
/// minus one feature's edits, so both undos are refused, and the message names the copy from before both.
/// </summary>
internal static class ModelBackupOrder
{
    /// <summary>The edit stamps' folder under <c>Proteus/</c>, beside (never inside) the backup folders.</summary>
    internal const string EditTimesSubdir = "edit-times";
    internal const string StampExtension = ".edit";

    private const long TwoSeconds = 20_000_000;
    private const long OneSecond = 10_000_000;

    /// <summary>What blocks an undo: the later feature, whether the two edited the file in turns, the file, and (in
    /// turns) the mod-relative path of the copy from before both — the older of the two backups.</summary>
    internal readonly record struct Later(string Name, bool InTurns, string Rel, string OriginalAt);

    private readonly record struct Stamp(long Written, bool Coarse);

    /// <summary>Every feature that backs a model up before editing it, by backup folder and display name.</summary>
    /// <remarks>
    /// <c>Applies</c>, when given, says whether the feature's backup still stands for an edit in the file. A matcap the
    /// author's update replaced keeps its backup until forgotten, but must not block anything meanwhile.
    /// </remarks>
    private static IEnumerable<(string Subdir, string Name, Func<string, string, bool>? Applies)> Features()
    {
        yield return (MeshToggleService.BackupSubdir, ProteusLoc.Localize("MeshVolume.Feature.Toggles", "part switches"), null);
        yield return (HatCompatService.BackupSubdir, ProteusLoc.Localize("MeshVolume.Feature.HatCompat", "hat fitting"), null);
        yield return (MeshVolumeService.BackupSubdir, ProteusLoc.Localize("MeshVolume.Feature.Brush", "the brush"), null);
        yield return (ShaderUpgradeWriter.BackupSubdir,
                      ProteusLoc.Localize("MeshVolume.Feature.ShaderUpgrade", "gear shader upgrade"), null);
        yield return (Matcap.MatcapWriter.BackupSubdir, ProteusLoc.Localize("MeshVolume.Feature.Matcaps", "matcaps"),
                      Matcap.MatcapWriter.StillApplies);
        yield return (OldBiboSkin.OldBiboSkinWriter.BackupSubdir,
                      ProteusLoc.Localize("MeshVolume.Feature.OldBiboSkin", "the old Bibo skin fix"), null);
    }

    /// <summary>The feature names in order, for tests.</summary>
    internal static IEnumerable<string> FeatureSubdirs()
    {
        foreach (var (subdir, _, _) in Features()) yield return subdir;
    }

    /// <summary>What a feature is called on screen, by its backup folder; the folder itself for one unknown.</summary>
    internal static string NameOf(string subdir)
        => Features().Where(f => string.Equals(f.Subdir, subdir, StringComparison.OrdinalIgnoreCase))
                     .Select(f => f.Name).FirstOrDefault() ?? subdir;

    /// <summary>
    /// The first feature (<see cref="Features"/> order) whose backup of <paramref name="rel"/> still stands — its edit of
    /// the file is still in it — or null when none. What a forced remake of an own refit must not write over (#122): the
    /// remake would wipe that edit, and that feature's Undo would later copy the old file back over the remake. An edit
    /// stamp alone never counts: stamps are written only while a backup exists, and one left after its backup is gone
    /// is inert. Never throws: an IO error answers the first feature checked — refusing rather than guessing.
    /// </summary>
    internal static string? EditedBy(string modRoot, string rel)
    {
        string? checking = null;
        try
        {
            foreach (var (subdir, name, applies) in Features())
            {
                checking = name;
                if (!ModPath.TryBackup(modRoot, subdir, rel, out var backup) || !File.Exists(backup)) continue;
                if (applies == null || applies(modRoot, rel)) return name;
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return checking ?? Features().First().Name;
        }
    }

    /// <summary>
    /// The feature that edited <paramref name="rel"/> AFTER the one owning <paramref name="ownSubdir"/>, and so
    /// must be undone first — or null when nothing stands in the way.
    /// </summary>
    public static string? LaterFeature(string modRoot, string ownSubdir, string rel)
        => LaterEdit(modRoot, ownSubdir, rel)?.Name;

    /// <summary>
    /// What stands in the way of undoing <paramref name="ownSubdir"/>'s edit of one file: the first feature in turns
    /// with it, else the first ordinary later feature (<see cref="Features"/> order), else null.
    /// </summary>
    public static Later? LaterEdit(string modRoot, string ownSubdir, string rel)
    {
        rel = rel.Replace('\\', '/');
        var mine = BackupTime(modRoot, ownSubdir, rel);
        if (mine == null) return null;
        Func<string, string, bool>? ownApplies = null;
        foreach (var (subdir, _, applies) in Features())
            if (string.Equals(subdir, ownSubdir, StringComparison.OrdinalIgnoreCase)) ownApplies = applies;
        var ownStamp = ValidStamp(modRoot, ownSubdir, rel, mine.Value);

        Later? first = null;
        foreach (var (subdir, name, applies) in Features())
        {
            if (string.Equals(subdir, ownSubdir, StringComparison.OrdinalIgnoreCase)) continue;
            var theirs = BackupTime(modRoot, subdir, rel);
            if (theirs == null) continue;
            if (!Blocks(theirs.Value, ValidStamp(modRoot, subdir, rel, theirs.Value), mine.Value)) continue;
            if (applies != null && !applies(modRoot, rel)) continue;
            var inTurns = Blocks(mine.Value, ownStamp, theirs.Value) && (ownApplies == null || ownApplies(modRoot, rel));
            var older = theirs.Value < mine.Value ? subdir : ownSubdir;
            var later = new Later(name, inTurns, rel, $"{SidecarDiscoveryService.SidecarSubdir}/{older}/{rel}");
            if (inTurns) return later;
            first ??= later;
        }
        return first;
    }

    /// <summary>
    /// What stands in the way of a whole-mod undo over <paramref name="rels"/>: the first file in turns with another
    /// feature (the final answer — that undo can never succeed), else the first ordinary later feature, else null.
    /// </summary>
    public static Later? FirstBlocker(string modRoot, string ownSubdir, IEnumerable<string> rels)
    {
        Later? first = null;
        foreach (var rel in rels)
        {
            if (LaterEdit(modRoot, ownSubdir, rel) is not { } later) continue;
            if (later.InTurns) return later;
            first ??= later;
        }
        return first;
    }

    /// <summary>The refusal a revert returns when <see cref="LaterFeature"/> names something.</summary>
    public static string BlockedMessage(string later)
        => string.Format(ProteusLoc.Localize("ModelBackups.Blocked.Fmt",
            "Undo {0} first: it changed the same model after this did, so undoing this now would also undo it."),
            later);

    /// <summary>The refusal for a <see cref="Later"/>: the in-turns text, else <see cref="BlockedMessage(string)"/>.</summary>
    public static string BlockedMessage(Later later) => later.InTurns ? InTurnsMessage(later) : BlockedMessage(later.Name);

    /// <summary>The refusal when two features changed the file in turns.</summary>
    public static string InTurnsMessage(Later later)
        => Capitalised(string.Format(ProteusLoc.Localize("ModelBackups.InTurns.Fmt",
            "{0} and this changed {1} in turns, so neither can be undone on its own without also undoing part of the other. Nothing was changed. For reference, the file as it was before both is kept at {2}."),
            later.Name, later.Rel, later.OriginalAt));

    /// <summary>The feature name ("the brush") can open the sentence: its first letter capitalised (a no-op in scripts
    /// without case).</summary>
    private static string Capitalised(string s)
        => s.Length == 0 ? s : char.ToUpper(s[0], CultureInfo.CurrentUICulture) + s[1..];

    /// <summary>
    /// Record that <paramref name="subdir"/>'s feature just wrote <paramref name="rel"/> in place — only when the bytes
    /// changed (an identical rewrite, such as a watcher's re-apply, is no edit). Never throws: a stamp that can't be
    /// written leaves the old stamp (or none), which can only under-report.
    /// </summary>
    internal static void NoteEdit(string modRoot, string subdir, string rel, ReadOnlySpan<byte> before, ReadOnlySpan<byte> after)
    {
        if (before.SequenceEqual(after)) return;
        NoteChanged(modRoot, subdir, rel);
    }

    /// <summary><see cref="NoteEdit"/> for a write already known to have changed the file.</summary>
    internal static void NoteChanged(string modRoot, string subdir, string rel)
    {
        rel = rel.Replace('\\', '/');
        try
        {
            if (!ModPath.TryResolve(modRoot, rel, out var target) || !File.Exists(target)) return;
            if (!ModPath.TryBackup(modRoot, subdir, rel, out var backup) || !File.Exists(backup)) return;
            if (!StampPath(modRoot, subdir, rel, out var at)) return;
            var text = string.Create(CultureInfo.InvariantCulture,
                $"1 {File.GetLastWriteTimeUtc(backup).Ticks} {File.GetLastWriteTimeUtc(target).Ticks}\n");
            Directory.CreateDirectory(Path.GetDirectoryName(at)!);
            PenumbraModMeta.AtomicWrite(at, text, maxRetries: 1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Plugin.Log?.Warning("[Proteus] edit stamp for {0} not written ({1}); undo order falls back to the backups", rel, ex.Message);
        }
    }

    /// <summary>
    /// After an undo: delete <paramref name="subdir"/>'s stamps whose backup is gone (and empty stamp folders), so an
    /// undo leaves the mod as it was. Only files under <c>Proteus/edit-times/&lt;subdir&gt;</c> are ever touched. Never
    /// throws; a stamp left behind is inert (its backup time no longer matches anything).
    /// </summary>
    internal static void ForgetUndone(string modRoot, string subdir)
    {
        var root = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, EditTimesSubdir);
        var dir = Path.Combine(root, subdir);
        try
        {
            // Never through a junction or link — the stamp folder, edit-times or Proteus/ being one included: only what
            // physically sits under the mod's own stamp folder.
            var sidecar = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir);
            if (!Directory.Exists(dir) || IsLink(sidecar) || IsLink(root) || IsLink(dir)) return;
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var stamp in Directory.EnumerateFiles(dir, "*" + StampExtension, options))
            {
                var rel = Path.GetRelativePath(dir, stamp).Replace('\\', '/');
                rel = rel[..^StampExtension.Length];
                if (ModPath.TryBackup(modRoot, subdir, rel, out var backup) && File.Exists(backup)) continue;
                File.Delete(stamp);
            }
            PruneEmpty(dir);
            // The edit-times folder itself only when it is now empty: other features' folders are theirs.
            if (Directory.Exists(root) && !IsLink(root) && !Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* inert leftovers */ }
    }

    private static bool IsLink(string dir) => (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0;

    private static void PruneEmpty(string dir)
    {
        if (!Directory.Exists(dir) || IsLink(dir)) return;
        foreach (var sub in Directory.GetDirectories(dir)) PruneEmpty(sub);
        if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
    }

    /// <summary>Y (backup <paramref name="fy"/>, stamp <paramref name="sy"/>) edited the file after X's backup.</summary>
    private static bool Blocks(DateTime fy, Stamp? sy, DateTime fx)
    {
        if (fy > fx) return true;
        if (sy is not { } s) return false;
        var coarse = s.Coarse || fx.Ticks % OneSecond == 0;
        return coarse ? Floor2(s.Written) > Floor2(fx.Ticks) : s.Written > fx.Ticks;
    }

    private static long Floor2(long ticks) => ticks - ticks % TwoSeconds;

    /// <summary>The stamp path of <paramref name="rel"/>, contained: the rel itself must resolve inside the mod, and
    /// the stamp (<c>.edit</c> appended first) inside <c>Proteus/edit-times/&lt;subdir&gt;</c>.</summary>
    private static bool StampPath(string modRoot, string subdir, string rel, out string at)
    {
        at = "";
        return ModPath.TryResolve(modRoot, rel, out _)
            && ModPath.TryBackup(modRoot, Path.Combine(EditTimesSubdir, subdir), rel + StampExtension, out at);
    }

    private static Stamp? ValidStamp(string modRoot, string subdir, string rel, DateTime backupTime)
    {
        if (!StampPath(modRoot, subdir, rel, out var at)) return null;
        string text;
        try
        {
            if (!File.Exists(at)) return null;
            text = File.ReadAllText(at);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        if (!TryParse(text, out var backupTicks, out var written)) return null;
        if (backupTicks == backupTime.Ticks) return new Stamp(written, false);
        if (backupTime.Ticks % TwoSeconds == 0 && Floor2(backupTicks) == backupTime.Ticks) return new Stamp(written, true);
        return null;
    }

    /// <summary>Exactly <c>1 &lt;digits&gt; &lt;digits&gt;</c> (an optional trailing newline), invariant.</summary>
    internal static bool TryParse(string text, out long backupTicks, out long written)
    {
        backupTicks = written = 0;
        if (text.EndsWith('\n')) text = text[..^1];
        if (text.EndsWith('\r')) text = text[..^1];
        var f = text.Split(' ');
        return f.Length == 3 && f[0] == "1"
            && long.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out backupTicks)
            && long.TryParse(f[2], NumberStyles.None, CultureInfo.InvariantCulture, out written);
    }

    private static DateTime? BackupTime(string modRoot, string subdir, string rel)
    {
        // Never a probe outside the feature's backup folder: rel can come from a record the mod shipped (ModPath).
        if (!ModPath.TryBackup(modRoot, subdir, rel.Replace('\\', '/'), out var at)) return null;
        try { return File.Exists(at) ? File.GetLastWriteTimeUtc(at) : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}
