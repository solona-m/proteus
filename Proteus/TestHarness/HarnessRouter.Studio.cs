using System.IO;
using System.Linq;
using Proteus.Services;
using System.Text.Json;
using System.Threading.Tasks;

namespace Proteus.TestHarness;

/// <summary>
/// The Studio routes, for QA of Move, Rotate and Scale in game: read the Studio, open a mod's model, set the controls,
/// run a drag (or undo). Bodies are checked off the framework thread; the gate, the session check and the panel call run
/// in one framework hop. Every write is undone at put-back (<see cref="HarnessChanges.PutBack"/>).
/// </summary>
internal sealed partial class HarnessRouter
{
    private async Task<HarnessResponse> StudioView()
    {
        var result = await OnFramework(() => Game.Studio is { } port
            ? ChangeResult.Ok(changes.WithSession(port.View()))
            : ChangeResult.Fail(503, "studio-unavailable", "the Studio is not available"));
        return StudioAnswer(result);
    }

    /// <summary>
    /// <c>GET /studio/pick-probe</c>: what a click would pick along a ray. Read-only, so not gated (as <c>GET /studio</c>)
    /// and nothing recorded for put-back.
    /// </summary>
    private async Task<HarnessResponse> StudioPickProbe(HarnessRequest request)
    {
        var (probe, error) = HarnessStudio.ParsePickProbe(request.Query);
        if (probe == null) return HarnessResponse.Error(400, "invalid-field", error!);
        var result = await OnFramework(() =>
        {
            if (Game.Studio is not { } port) return ChangeResult.Fail(503, "studio-unavailable", "the Studio is not available");
            var outcome = port.PickProbe(probe);
            return outcome.Refused is { } r ? ChangeResult.Fail(r.Status, r.Code, r.Message) : ChangeResult.Ok(outcome.Body!);
        });
        return StudioAnswer(result);
    }

    private async Task<HarnessResponse> StudioOpen(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "mod", "model", "show", "wear");
        if (bad != null) return bad;
        string? mod = OptionalString(body, "mod", out bad);
        if (bad != null) return bad;
        string? model = OptionalString(body, "model", out bad);
        if (bad != null) return bad;
        if (mod == null || model == null) return HarnessResponse.Error(400, "invalid-field", "mod and model are required");
        bool show = false, wear = false;
        if (body.TryGetProperty("show", out var s))
        {
            if (s.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "show must be true or false");
            show = s.GetBoolean();
        }
        if (body.TryGetProperty("wear", out var w))
        {
            if (w.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return HarnessResponse.Error(400, "invalid-field", "wear must be true or false");
            wear = w.GetBoolean();
        }
        if (!ModBackup.SafeModDir(mod)) return HarnessResponse.Error(400, "invalid-field", "the mod folder name is not a plain folder name");

        var result = await OnFramework(() =>
        {
            if (changes.Gate(jobs.Busy, Game.AutoRefit().Busy) is { } refused) return refused;
            var (dir, _, error) = FindMod(mod);
            if (error != null) return error;
            return changes.StudioOpen(dir!, model, show, wear);
        });
        return StudioAnswer(result);
    }

    private async Task<HarnessResponse> StudioSet(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, HarnessStudio.SetFields);
        if (bad != null) return bad;
        var (set, error) = HarnessStudio.ParseSet(body);
        if (set == null) return HarnessResponse.Error(400, "invalid-field", error!);
        var result = await OnFramework(() => changes.Gate(jobs.Busy, Game.AutoRefit().Busy) ?? changes.StudioSet(set));
        return StudioAnswer(result);
    }

    private async Task<HarnessResponse> StudioDrag(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, HarnessStudio.DragFields);
        if (bad != null) return bad;
        var (drag, error) = HarnessStudio.ParseDrag(body);
        if (drag == null) return HarnessResponse.Error(400, "invalid-field", error!);
        var result = await OnFramework(() => changes.Gate(jobs.Busy, Game.AutoRefit().Busy) ?? changes.StudioDrag(drag));
        return StudioAnswer(result);
    }

    /// <summary><c>POST /actions/studio-comb</c>: a stroke of the Hair flow tool, saved; undone as a drag is.</summary>
    private async Task<HarnessResponse> StudioComb(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, HarnessStudio.CombFields);
        if (bad != null) return bad;
        var (comb, error) = HarnessStudio.ParseComb(body);
        if (comb == null) return HarnessResponse.Error(400, "invalid-field", error!);
        var result = await OnFramework(() => changes.Gate(jobs.Busy, Game.AutoRefit().Busy) ?? changes.StudioComb(comb));
        return StudioAnswer(result);
    }

    /// <summary><c>GET /studio/flow</c>: a part's strand directions. Read-only, so not gated.</summary>
    private async Task<HarnessResponse> StudioFlow(HarnessRequest request)
    {
        var (flow, error) = HarnessStudio.ParseFlow(request.Query);
        if (flow == null) return HarnessResponse.Error(400, "invalid-field", error!);
        var result = await OnFramework(() =>
        {
            if (Game.Studio is not { } port) return ChangeResult.Fail(503, "studio-unavailable", "the Studio is not available");
            var outcome = port.Flow(flow);
            return outcome.Refused is { } r ? ChangeResult.Fail(r.Status, r.Code, r.Message) : ChangeResult.Ok(outcome.Body!);
        });
        return StudioAnswer(result);
    }

    /// <summary>
    /// <c>POST /actions/studio-shine</c> <c>{percent}</c>: the Hair flow tool's Shine slider, as a job. The textures it
    /// writes are recorded with the session and put back with it.
    /// </summary>
    private async Task<HarnessResponse> StudioShine(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "percent");
        if (bad != null) return bad;
        var (percent, error) = HarnessStudio.ParseShine(body);
        if (percent is not { } wanted) return HarnessResponse.Error(400, "invalid-field", error!);
        if (changes.Stopping) return HarnessResponse.Error(503, "harness-stopping", "the test harness is stopping");

        if (!jobs.TryReserve()) return HarnessResponse.Error(409, "busy", "a job is already running");
        bool started = false;
        try
        {
            var (refused, run, dir) = await OnFramework(() =>
            {
                if (Game.AutoRefit().Busy)
                    return (ChangeResult.Fail(409, "auto-refit-busy", "auto refit is working; wait for /state autoRefit.busy == false"), 0, (string?)null);
                var (r, n) = changes.StudioShine(wanted);
                return (r, n, changes.StudioSessionNow?.ModDir);
            });
            if (refused != null) return StudioAnswer(refused);
            var job = new HarnessJob(HarnessJobs.NewJobId(), "studio-shine", dir ?? "");
            _ = jobs.Start(job, j => StudioShineJob.Run(jobs, j, new StudioShineJob.Args(run, changes)));
            started = true;
            return HarnessResponse.Json(202, new { job = job.Id, state = "queued" });
        }
        finally
        {
            if (!started) jobs.Release();
        }
    }

    /// <summary>
    /// <c>POST /actions/studio-accessory</c> <c>{parts, name?}</c>: "Save the selected parts to an accessory mod" on the
    /// session's model, as a job. The source mod is never written; the new mod is kept, never put back (as install-mod's).
    /// </summary>
    private async Task<HarnessResponse> StudioAccessoryAction(HarnessRequest request)
    {
        var (body, bad) = JsonBody(request, "parts", "name");
        if (bad != null) return bad;
        var (accessory, error) = HarnessStudio.ParseAccessory(body);
        if (accessory == null) return HarnessResponse.Error(400, "invalid-field", error!);
        if (changes.Stopping) return HarnessResponse.Error(503, "harness-stopping", "the test harness is stopping");

        if (!jobs.TryReserve()) return HarnessResponse.Error(409, "busy", "a job is already running");
        bool started = false;
        try
        {
            var (refused, run, dir) = await OnFramework(() =>
            {
                if (Game.AutoRefit().Busy)
                    return (ChangeResult.Fail(409, "auto-refit-busy", "auto refit is working; wait for /state autoRefit.busy == false"), 0, (string?)null);
                var (r, n) = changes.StudioAccessory(accessory);
                return (r, n, changes.StudioSessionNow?.ModDir);
            });
            if (refused != null) return StudioAnswer(refused);
            var job = new HarnessJob(HarnessJobs.NewJobId(), "studio-accessory", dir ?? "");
            var args = new StudioAccessoryJob.Args(run);
            _ = jobs.Start(job, j => StudioAccessoryJob.Run(jobs, j, args));
            started = true;
            return HarnessResponse.Json(202, new { job = job.Id, state = "queued" });
        }
        finally
        {
            if (!started) jobs.Release();
        }
    }

    /// <summary>
    /// <c>POST /actions/studio-reconcile</c> <c>{reloadFirst?}</c> and <c>POST /actions/studio-switch</c>
    /// <c>{name, parts}</c>: the Studio's cleanup of switches deleted in Penumbra, or one switch written, on the
    /// SESSION's mod (never one named in the body), as a job that backs the mod up whole first. Undone by
    /// <c>POST /actions/restore {"job":"&lt;id&gt;"}</c>, not by put-back.
    /// </summary>
    private async Task<HarnessResponse> StudioPartsAction(HarnessRequest request, StudioPartsJob.Kind kind)
    {
        StudioReconcileRequest? reconcile = null;
        StudioSwitchRequest? @switch = null;
        if (kind == StudioPartsJob.Kind.Reconcile)
        {
            var (body, bad) = JsonBody(request, "reloadFirst");
            if (bad != null) return bad;
            var (r, error) = HarnessStudio.ParseReconcile(body);
            if (r == null) return HarnessResponse.Error(400, "invalid-field", error!);
            reconcile = r;
        }
        else
        {
            var (body, bad) = JsonBody(request, "name", "parts");
            if (bad != null) return bad;
            var (s, error) = HarnessStudio.ParseSwitch(body);
            if (s == null) return HarnessResponse.Error(400, "invalid-field", error!);
            @switch = s;
        }
        if (changes.Stopping) return HarnessResponse.Error(503, "harness-stopping", "the test harness is stopping");

        if (!jobs.TryReserve()) return HarnessResponse.Error(409, "busy", "a job is already running");
        bool started = false;
        try
        {
            var (dir, mods, error) = await OnFramework<(string?, ModList?, HarnessResponse?)>(() =>
            {
                if (changes.StudioSessionNow is not { } session)
                    return (null, null, HarnessResponse.Error(409, "no-studio-session", "open a model with /actions/studio-open first"));
                return CheckOnFramework(session.ModDir);
            });
            if (error != null) return error;
            string modRoot = Path.Combine(mods!.ModsRoot, dir!);
            var job = new HarnessJob(HarnessJobs.NewJobId(),
                                     kind == StudioPartsJob.Kind.Reconcile ? "studio-reconcile" : "studio-switch", dir!);
            var args = new StudioPartsJob.Args(kind, dir!, modRoot, reconcile, @switch, changes);
            _ = jobs.Start(job, j => StudioPartsJob.Run(jobs, j, args));
            started = true;
            return HarnessResponse.Json(202, new { job = job.Id, modDir = dir, state = "queued" });
        }
        finally
        {
            if (!started) jobs.Release();
        }
    }

    /// <summary>
    /// A Studio answer, scrubbed as <c>/state</c> is: the session's names (the Studio's status line is free text the
    /// plugin wrote) and every path's Windows user name.
    /// </summary>
    private HarnessResponse StudioAnswer(ChangeResult r)
        // The body's free text (the status lines) is name-scrubbed where it is built; the whole body only of paths, so
        // keys, folders and part labels that happen to match a collection name come back intact.
        => r.Status == 200 ? Scrubbed(200, r.Body)
         : HarnessResponse.Error(r.Status, r.Code!, LogAnonymizer.Scrub(names.Scrub(r.Message ?? "")));

    /// <summary>The put-back answer's Studio entries.</summary>
    internal static object StudioPutBackBlock(PutBackReport report)
        => report.Studio.Select(s => new { mod = s.Mod, files = s.Files, panel = s.Panel, code = s.Code, kept = s.Keep }).ToList();
}
