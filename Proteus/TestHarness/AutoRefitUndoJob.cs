using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Proteus.Services;

namespace Proteus.TestHarness;

/// <summary>
/// The worn-refit undo: auto refit's "Undo for what I'm wearing" for the pieces worn from ONE mod, for QA (ADR 0002,
/// amended 2026-12-01; #122). The request's framework hop has already checked auto refit is quiet, the folder, that it is
/// worn and not a mod Proteus made, and recorded the mod's collection setting and the collection's auto refit
/// preference. Then: quiet check; the whole mod backed up (restore by job); the undo started for that mod alone; a wait
/// until auto refit is quiet; what it left recorded for put-back. Never deletes a mod.
/// </summary>
internal static class AutoRefitUndoJob
{
    /// <param name="Slot">Only the piece worn in this slot, as one row's Undo; null for every piece of the mod.</param>
    internal sealed record Args(string ModDir, string ModRoot, Guid Collection, PermanentSetting Before, HarnessChanges Changes,
                                string? Slot = null);

    private static readonly TimeSpan Sample = TimeSpan.FromMilliseconds(250);
    private const int QuietLooks = 3;

    internal static async Task Run(HarnessJobs jobs, HarnessJob job, Args args)
    {
        try
        {
            await RunSteps(jobs, job, args).ConfigureAwait(false);
        }
        finally
        {
            args.Changes.AutoRefitPreference.EndIfRunning();
        }
    }

    private static async Task RunSteps(HarnessJobs jobs, HarnessJob job, Args args)
    {
        var game = jobs.Game;
        var ct = job.Cancel.Token;

        job.Progress("checking auto refit");
        bool busy;
        try
        {
            busy = await jobs.Dispatcher.RunAsync(() => game.AutoRefit().Busy, jobs.Timings.FrameworkStart, ct).ConfigureAwait(false);
        }
        catch (FrameworkTimeoutException)
        {
            args.Changes.AutoRefitPreference.Drop();
            job.Fail(new JobError("framework-timeout", "the game's framework did not answer in time; nothing was written"));
            return;
        }
        if (busy)
        {
            args.Changes.AutoRefitPreference.Drop();
            job.Fail(new JobError("auto-refit-busy", "auto refit started working; nothing was written"));
            return;
        }

        job.Progress("backing up the mod");
        BackupInfo backup;
        try
        {
            backup = jobs.Backups.Create(args.ModRoot, args.ModDir, BackupKind.Refit, jobs.Session, jobs.NextSeq(), job.Id, ct);
        }
        catch (BackupException e)
        {
            args.Changes.AutoRefitPreference.Drop();
            job.Fail(new JobError(e.Code, e.Message));
            return;
        }
        jobs.RememberBackup(job.Id, backup);
        job.SetBackup(new BackupRef(backup.Id, backup.Path));
        var before = BodyRetargetWriter.ReadRecord(args.ModRoot)?.Options.ToList() ?? [];
        string? prefBefore = null;
        try { prefBefore = await jobs.Dispatcher.RunAsync(() => game.AutoRefitPreferenceJson(args.Collection), jobs.Timings.FrameworkStart, ct).ConfigureAwait(false); }
        catch (FrameworkTimeoutException) { /* the groups switched back are then not reported */ }

        job.Progress("undoing the refits worn from the mod");
        bool started;
        try
        {
            started = await jobs.Dispatcher.RunAsync(() => game.RunAutoRefitUndoFor(args.ModRoot, args.Slot), jobs.Timings.FrameworkStart, ct)
                                .ConfigureAwait(false);
        }
        catch (FrameworkTimeoutException)
        {
            args.Changes.AutoRefitPreference.Drop();
            job.Fail(new JobError("framework-timeout", "the game's framework did not start the undo in time; nothing was written"));
            return;
        }
        if (!started)
        {
            args.Changes.AutoRefitPreference.Drop();
            job.Fail(new JobError("auto-refit-undoing", "auto refit's undo could not start (busy or already undoing); nothing was written"));
            return;
        }
        args.Changes.NoteJobBackedMod(args.ModDir, job.Id);

        job.Progress("waiting for the undo");
        var clock = Stopwatch.StartNew();
        int quiet = 0;
        bool finished = false;
        try
        {
            while (clock.Elapsed < jobs.Timings.AutoRefitNowWait)
            {
                await Task.Delay(Sample, ct).ConfigureAwait(false);
                if (game.AutoRefit().Busy) quiet = 0;
                else if (++quiet >= QuietLooks)
                {
                    finished = true;
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            args.Changes.AutoRefitPreference.End(finished: false);
            job.Fail(new JobError("cancelled", "the harness stopped while the undo was running; restore by job, and check the auto refit preference"));
            return;
        }

        string? message = null, prefAfter = null;
        try
        {
            (message, prefAfter) = await jobs.Dispatcher.RunAsync(() =>
            {
                args.Changes.Bindings.NoteExternalPermanent(args.Collection, args.ModDir, args.Before);
                args.Changes.AutoRefitPreference.End(finished);
                return (game.AutoRefit().View.Message, game.AutoRefitPreferenceJson(args.Collection));
            }, jobs.Timings.FrameworkStart, ct).ConfigureAwait(false);
        }
        catch (FrameworkTimeoutException)
        {
            jobs.Log?.Warning("[Proteus] test harness: the settings after the worn-refit undo could not be recorded in time");
        }
        try { jobs.Backups.WriteAfter(backup, args.ModRoot); }
        catch (Exception e) { jobs.Log?.Warning(e, "[Proteus] test harness: could not record {0}'s state after the worn-refit undo", args.ModDir); }

        var after = BodyRetargetWriter.ReadRecord(args.ModRoot)?.Options ?? [];
        var removed = before.Where(b => !after.Any(a => string.Equals(a.Group, b.Group, StringComparison.OrdinalIgnoreCase)
                                                        && string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)
                                                        && string.Equals(a.GamePath, b.GamePath, StringComparison.OrdinalIgnoreCase)))
                            .ToList();
        // The groups the undo switched back (the preference's switched-on and author-size keys of this mod that are gone),
        // and the pieces it declined (keys of this mod that are new) — an undo that only switched an author's size back
        // removed nothing, but changed the mod's settings.
        var (switchedBefore, declinedBefore) = PreferenceKeys(prefBefore, args.ModDir);
        var (switchedAfter, declinedAfter) = PreferenceKeys(prefAfter, args.ModDir);
        var groupsBack = switchedBefore.Except(switchedAfter, StringComparer.OrdinalIgnoreCase).ToList();
        var declined = declinedAfter.Except(declinedBefore, StringComparer.OrdinalIgnoreCase).ToList();
        var paths = removed.Select(e => e.GamePath).Concat(declined.Select(k => k[..k.LastIndexOf('|')]))
                           .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var pieces = paths.Select(path =>
        {
            var mine = removed.Where(e => string.Equals(e.GamePath, path, StringComparison.OrdinalIgnoreCase)).ToList();
            return new
            {
                slot = SlotOf(path),
                gamePath = path,
                removed = mine.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                groupsBack = mine.Select(e => e.Group).Where(g => groupsBack.Contains(g, StringComparer.OrdinalIgnoreCase))
                                 .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                declined = declined.Any(k => k.StartsWith(path + "|", StringComparison.OrdinalIgnoreCase)),
            };
        }).ToList();
        if (removed.Count == 0 && groupsBack.Count == 0 && finished)
        {
            job.SetResult(new { finished, message, groupsBack, pieces });
            job.Fail(new JobError("nothing-undone", "no refit worn from the mod was undone and no group switched back (see result.message)"));
            return;
        }
        job.SetResult(new { finished, message, groupsBack, pieces });
        job.Progress("");
    }

    /// <summary>The slot a game path's model is for ("_top", "_dwn", …), or "" when its name says none.</summary>
    private static string SlotOf(string gamePath)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(gamePath);
        int at = name.LastIndexOf('_');
        return at < 0 ? "" : name[at..];
    }

    /// <summary>From the preference JSON: this mod's switched-on group names (SwitchedOn and AuthorSwitchedOn keys,
    /// "modDir|group") and its declined piece keys ("gamepath|moddir"). Empty when unreadable.</summary>
    private static (HashSet<string> Groups, HashSet<string> Declined) PreferenceKeys(string? json, string modDir)
    {
        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var declined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(json)) return (groups, declined);
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            void Group(string key)
            {
                if (key.StartsWith(modDir + "|", StringComparison.OrdinalIgnoreCase)) groups.Add(key[(modDir.Length + 1)..]);
            }
            if (root.TryGetProperty("SwitchedOn", out var on) && on.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var k in on.EnumerateArray()) if (k.GetString() is { } s) Group(s);
            if (root.TryGetProperty("AuthorSwitchedOn", out var author) && author.ValueKind == System.Text.Json.JsonValueKind.Object)
                foreach (var p in author.EnumerateObject()) Group(p.Name);
            if (root.TryGetProperty("Declined", out var dec) && dec.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var k in dec.EnumerateArray())
                    if (k.GetString() is { } s && s.EndsWith("|" + modDir, StringComparison.OrdinalIgnoreCase)) declined.Add(s);
        }
        catch (System.Text.Json.JsonException) { /* unreadable: nothing reported */ }
        return (groups, declined);
    }
}
