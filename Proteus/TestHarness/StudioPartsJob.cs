using System;
using System.Threading.Tasks;

namespace Proteus.TestHarness;

/// <summary>
/// The Studio's part switches for QA (plan ghost-part-switches D4): <c>studio-reconcile</c> runs the Studio's cleanup
/// of switches deleted in Penumbra on the session's mod, as Refresh does; <c>studio-switch</c> stages one switch and
/// presses Write. Both through the panel's own code, on the framework thread, after a whole-mod backup — and both are
/// undone by <c>POST /actions/restore {"job":"&lt;id&gt;"}</c>, not by put-back. Only ever the session's mod.
/// </summary>
internal static class StudioPartsJob
{
    internal enum Kind { Reconcile, Switch }

    internal sealed record Args(Kind What, string ModDir, string ModRoot, StudioReconcileRequest? Reconcile,
                                StudioSwitchRequest? Switch, HarnessChanges Changes);

    internal static async Task Run(HarnessJobs jobs, HarnessJob job, Args args)
    {
        var ct = job.Cancel.Token;
        job.Progress("checking the mod");
        if (jobs.Game.IsLegacyFolder(args.ModRoot))
        {
            job.Fail(new JobError("legacy-mod", "the mod is an old (v3) Penumbra mod; part switches are never written into those"));
            return;
        }

        job.Progress("backing up the mod");
        BackupInfo backup;
        try { backup = jobs.Backups.Create(args.ModRoot, args.ModDir, BackupKind.PartSwitch, jobs.Session, jobs.NextSeq(), job.Id, ct); }
        catch (BackupException e) { job.Fail(new JobError(e.Code, e.Message)); return; }
        catch (OperationCanceledException) { job.Fail(new JobError("cancelled", "the part-switch job was cancelled")); return; }
        jobs.RememberBackup(job.Id, backup);
        job.SetBackup(new BackupRef(backup.Id, backup.Path));

        job.Progress(args.What == Kind.Reconcile ? "cleaning up" : "writing");
        ChangeResult? refused;
        object? result;
        try
        {
            (refused, result) = await jobs.Dispatcher.RunAsync<(ChangeResult?, object?)>(() =>
            {
                // The session is checked again here, in the same hop as the panel call.
                if (args.Changes.StudioSessionNow is not { } s
                    || !string.Equals(s.ModDir, args.ModDir, StringComparison.OrdinalIgnoreCase))
                    return (ChangeResult.Fail(409, "studio-changed", "the harness's Studio session ended or moved to another mod"), null);
                if (args.What == Kind.Reconcile)
                {
                    var (r, x) = args.Changes.StudioReconcile(args.Reconcile!);
                    return (r, x);
                }
                var (rs, xs) = args.Changes.StudioSwitch(args.Switch!);
                return (rs, xs);
            }, jobs.Timings.FrameworkStart, ct).ConfigureAwait(false);
        }
        catch (FrameworkTimeoutException) { refused = ChangeResult.Fail(504, "framework-timeout", "the game did not run the Studio call in time"); result = null; }
        catch (OperationCanceledException) { refused = ChangeResult.Fail(499, "cancelled", "the part-switch job was cancelled"); result = null; }

        // What the backup's "after" side is, whatever the panel call did (a refusal after the backup writes nothing).
        try { jobs.Backups.WriteAfter(backup, args.ModRoot); }
        catch (Exception e) { jobs.Log?.Warning("[Proteus] test harness: could not record the mod after {0}: {1}", job.Id, e.Message); }

        if (refused != null)
        {
            job.Fail(new JobError(refused.Code!, refused.Message ?? ""));
            return;
        }
        job.SetResult(result!);
        job.Progress("");
    }
}
