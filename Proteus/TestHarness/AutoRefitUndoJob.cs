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
    internal sealed record Args(string ModDir, string ModRoot, Guid Collection, PermanentSetting Before, HarnessChanges Changes);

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

        job.Progress("undoing the refits worn from the mod");
        bool started;
        try
        {
            started = await jobs.Dispatcher.RunAsync(() => game.RunAutoRefitUndoFor(args.ModRoot), jobs.Timings.FrameworkStart, ct)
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

        string? message = null;
        try
        {
            message = await jobs.Dispatcher.RunAsync(() =>
            {
                args.Changes.Bindings.NoteExternalPermanent(args.Collection, args.ModDir, args.Before);
                args.Changes.AutoRefitPreference.End(finished);
                return game.AutoRefit().View.Message;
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
        if (removed.Count == 0 && finished)
        {
            job.SetResult(new { finished, message, pieces = Array.Empty<object>() });
            job.Fail(new JobError("nothing-undone", "no refit worn from the mod was undone (see result.message)"));
            return;
        }
        job.SetResult(new
        {
            finished,
            message,
            pieces = removed.GroupBy(e => e.GamePath, StringComparer.OrdinalIgnoreCase).Select(g => new
            {
                gamePath = g.Key,
                removed = g.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                groups = g.Select(e => e.Group).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            }).ToList(),
        });
        job.Progress("");
    }
}
