using System;
using System.Linq;
using System.Threading.Tasks;

namespace Proteus.TestHarness;

/// <summary>
/// The <c>studio-accessory</c> job (plan parts-accessory): waits for the Studio's own accessory save it started to finish
/// and reports it. The mod it makes is new and kept — never put back, like install-mod's — and named by folder only:
/// every path in the answer is mod-relative.
/// </summary>
internal static class StudioAccessoryJob
{
    /// <param name="Run">The panel's save number the route started.</param>
    internal sealed record Args(int Run);

    internal static async Task Run(HarnessJobs jobs, HarnessJob job, Args args)
    {
        var ct = job.Cancel.Token;
        var deadline = DateTime.UtcNow + jobs.Timings.InstallWait;
        job.Progress("writing the accessory mod");
        while (true)
        {
            StudioAccessoryStatus? status;
            try
            {
                status = await jobs.Dispatcher.RunAsync(() => jobs.Game.Studio?.AccessoryStatus(args.Run),
                                                        jobs.Timings.FrameworkStart, ct).ConfigureAwait(false);
            }
            catch (FrameworkTimeoutException) { status = new StudioAccessoryStatus(args.Run, true, null); }
            catch (OperationCanceledException) { job.Fail(new JobError("cancelled", "the accessory wait was cancelled")); return; }

            if (status == null)
            {
                job.Fail(new JobError("studio-changed", "the Studio started another accessory save, or closed, before this one reported"));
                return;
            }
            if (status.Result is { } r)
            {
                if (r.ModDir.Length > 0) job.SetModDir(r.ModDir);
                job.SetResult(new
                {
                    summary = r.Code.Length == 0 ? "saved" : "refused", code = r.Code.Length > 0 ? r.Code : null,
                    modDir = r.ModDir.Length > 0 ? r.ModDir : null, modName = r.ModName.Length > 0 ? r.ModName : null,
                    // Filed but never switched on by the harness (ADR 0002): hold it on with mod-settings.
                    registered = r.Registered, enabled = false, kept = r.Registered,
                    parts = r.Parts ?? [], skinLeftOut = r.SkinLeftOut, races = r.Races,
                    materials = (r.Materials ?? []).Select(m => new { name = m.Name, file = m.File, from = m.From }).ToList(),
                    textures = (r.OwnedTextures ?? []).Select(t => new { file = t, owned = true }).ToList(),
                    textureCounts = new { copied = r.OwnedTextures?.Count ?? 0, game = r.TexturesFromGame, missing = r.TexturesMissing },
                    files = r.Files, skeletons = r.Skeletons, extraBoneWithoutSkeleton = r.ExtraBoneWithoutSkeleton,
                    resultLine = r.ResultLine,
                });
                if (r.Code.Length > 0) job.Fail(new JobError(r.Code, r.Message));
                job.Progress("");
                return;
            }
            if (DateTime.UtcNow >= deadline)
            {
                job.Fail(new JobError("timeout", "the accessory save did not finish in time; look in /studio and Penumbra before trying again"));
                return;
            }
            try { await Task.Delay(jobs.Timings.InstallPoll, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { job.Fail(new JobError("cancelled", "the accessory wait was cancelled")); return; }
        }
    }
}
