using System;
using System.Linq;
using System.Threading.Tasks;

namespace Proteus.TestHarness;

/// <summary>
/// The <c>studio-shine</c> job (plan hair-flow-brush): waits for the Hair flow tool's own Shine job the route started
/// and reports it. The panel records the textures with the session when its job ends, so giving up here loses nothing.
/// </summary>
internal static class StudioShineJob
{
    /// <param name="Run">The panel's job number the route started.</param>
    internal sealed record Args(int Run, HarnessChanges Changes);

    internal static async Task Run(HarnessJobs jobs, HarnessJob job, Args args)
    {
        var ct = job.Cancel.Token;
        var deadline = DateTime.UtcNow + jobs.Timings.InstallWait;
        job.Progress("writing the hair's textures");
        while (true)
        {
            StudioShineStatus? status;
            try
            {
                status = await jobs.Dispatcher.RunAsync(() => args.Changes.StudioShineStatus(args.Run),
                                                        jobs.Timings.FrameworkStart, ct).ConfigureAwait(false);
            }
            catch (FrameworkTimeoutException) { status = new StudioShineStatus(true, null); }
            catch (OperationCanceledException) { job.Fail(new JobError("cancelled", "the shine wait was cancelled")); return; }

            if (status == null)
            {
                job.Fail(new JobError("studio-changed", "the Studio started another texture job, or closed, before this one reported"));
                return;
            }
            if (status.Result is { } r)
            {
                job.SetResult(new
                {
                    percent = r.Percent, files = r.Files,
                    left = r.Left.Select(l => new { file = l.File, reason = l.Reason }).ToList(),
                    failed = r.Failed.Select(l => new { file = l.File, reason = l.Reason }).ToList(),
                });
                if (r.Error is { } error) job.Fail(new JobError("write-failed", error));
                else if (r.Failed.Count > 0) job.Fail(new JobError("write-failed", "not every texture could be set; see failed"));
                job.Progress("");
                return;
            }
            if (DateTime.UtcNow >= deadline)
            {
                job.Fail(new JobError("timeout", "setting the shine did not finish in time; look in /studio before trying again"));
                return;
            }
            try { await Task.Delay(jobs.Timings.InstallPoll, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { job.Fail(new JobError("cancelled", "the shine wait was cancelled")); return; }
        }
    }
}
