using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Proteus.Localization;
using Proteus.Services;
using Proteus.Services.HairFlow;

namespace Proteus.Gui;

/// <summary>
/// The Hair flow tool's Shine slider, and Undo saved changes where the brush's record holds a hair texture: both rewrite
/// textures too large for the framework thread, so each is a job, one at a time.
/// </summary>
public sealed partial class PartsPanel
{
    internal enum ShineKind { Set, Undo }

    /// <summary>A job writing a mod's hair textures. It is running for as long as the panel holds it.</summary>
    /// <param name="ModelKey">The model it was started from: no other model's slider takes its value.</param>
    private sealed record HairShineJob(ShineKind Kind, string Root, string ModDir, string ModelKey, int Percent, int Run);

    private HairShineJob? shineJob;
    private int shineRun;
    private bool shineTornDown;

    /// <summary>Tell the test harness how a set ended; compiled away without it.</summary>
    partial void ShineDone(HairShineJob job, IReadOnlyList<MeshVolumeService.ShineResult> results, string? error);

    /// <summary>The open hair's masks, and the value they held when read.</summary>
    private sealed record ShineView(string ModelKey, HairShineFiles.Found Found, int? Percent);

    private ShineView? shineView;
    private (string ModelKey, int Id)? shineReading;
    private int shineReadId;

    /// <summary>The slider's value: the one being dragged, else the last set or read for this model.</summary>
    private int? shineDrag, shineShown;

    /// <summary>An undo is putting this mod's files back: nothing may be brushed or saved into it meanwhile.</summary>
    private bool UndoRunning
        => shineJob is { Kind: ShineKind.Undo } job && string.Equals(job.ModDir, modDir, StringComparison.OrdinalIgnoreCase);

    /// <summary>The masks and their value are read again. The slider keeps what it shows until they are.</summary>
    private void ForgetShine(bool newModel)
    {
        shineView = null;
        shineReading = null;
        shineDrag = null;
        if (newModel) shineShown = null;
    }

    /// <summary>Read the open hair's masks and their value once per model, off the framework thread.</summary>
    private void EnsureShine()
    {
        if (shineJob != null || shineTornDown || parts is not { } model || vanilla != null || modelIndex < 0
            || modelIndex >= models.Count || ModRoot() is not { } root) return;
        var key = ViewportKey;
        if (shineView?.ModelKey == key || shineReading?.ModelKey == key) return;

        int id = ++shineReadId;
        shineReading = (key, id);
        var row = models[modelIndex];
        var materials = model.Parts.Select(p => p.Material).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Task.Run(() =>
        {
            try
            {
                var found = HairShineFiles.Find(root, row.File, row.GamePath, materials, path => textureLoader.LoadRawFile(null, path),
                                                TextureLoader.NativeEncoderAvailable);
                return new ShineView(key, found, HairShineFiles.ValueOf(root, found.Files));
            }
            catch (Exception ex)
            {
                log.Warning(ex, "[Proteus] shine: could not look up the hair textures of {0}", row.File);
                return new ShineView(key, new HairShineFiles.Found([], [], HairShineFiles.Reason.NoMask), null);
            }
        }).ContinueWith(t => Plugin.Framework.RunOnFrameworkThread(() =>
        {
            if (shineReading?.Id != id) return;   // another model, or a job, since
            shineReading = null;
            shineView = t.Result;
            shineShown = t.Result.Percent;
        }));
    }

    /// <summary>Why Shine can't be set now, or that it can.</summary>
    private HairFlowPolicy.ShineBlock ShineBlockNow()
        => HairFlowPolicy.ShineBlockFor(
            gamesOwn: vanilla != null,
            shineJob: shineJob != null,
            otherJob: JobsRunning || sizeSet.RunningOn(modDir) || retarget.SavingInto(modDir)
                      || (copyAwaitingEnable != null && string.Equals(copyAwaitingEnable, modDir, StringComparison.OrdinalIgnoreCase)),
            found: shineView is { } view && view.ModelKey == ViewportKey ? view.Found : null);

    private void DrawShine()
    {
        var ps = Strings.Parts;
        var block = ShineBlockNow();
        int value = shineDrag ?? (shineJob is { Kind: ShineKind.Set } job && job.ModelKey == ViewportKey ? job.Percent : shineShown) ?? 0;
        bool unknown = shineDrag == null && block == HairFlowPolicy.ShineBlock.None && shineShown == null;

        ImGui.Spacing();
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.55f);
        using (ImRaii.Disabled(block != HairFlowPolicy.ShineBlock.None))
        {
            if (ImGui.SliderInt(ps.FlowShine, ref value, 0, 100, unknown ? "?" : "%d%%", ImGuiSliderFlags.AlwaysClamp)) shineDrag = value;
            // On release: each value is a texture to encode and the character to redraw.
            if (ImGui.IsItemDeactivatedAfterEdit() && shineDrag is { } chosen)
            {
                shineDrag = null;
                StartShine(chosen);
            }
            else if (!ImGui.IsItemActive()) shineDrag = null;
        }
        ProteusStyle.ReasonTooltip(ps.FlowShineTip);

        ImGui.PushTextWrapPos(0);
        if (shineJob != null)
            ImGui.TextDisabled(shineJob.Kind == ShineKind.Undo ? ps.FlowShineUndoing : ps.FlowShineWorking);
        else if (HairFlowPolicy.ShineReason(block) is { } reason) ImGui.TextDisabled(reason);
        else if (shineView is { Found.Left.Count: > 0 } some)
            ImGui.TextDisabled(string.Format(ps.FlowShineSomeLeftFmt, some.Found.Left.Count));
        ImGui.PopTextWrapPos();
    }

    /// <summary>Set the open hair's shine, on a worker. Framework thread.</summary>
    /// <returns>Why it did not start; none when it did.</returns>
    private HairFlowPolicy.ShineBlock StartShine(int percent)
    {
        var block = ShineBlockNow();
        if (block != HairFlowPolicy.ShineBlock.None) return block;
        if (shineView is not { } view || modDir is not { } dir || ModRoot() is not { } root) return HairFlowPolicy.ShineBlock.Reading;

        percent = HairFlowPolicy.ClampShine(percent);
        var job = shineJob = new HairShineJob(ShineKind.Set, root, dir, view.ModelKey, percent, ++shineRun);
        ForgetShine(newModel: false);
        var files = view.Found.Files;
        var codec = HairShineTexture.CodecOf(textureLoader);
        Task.Run(() => MeshVolumeService.SetShine(root, files, percent, codec))
            .ContinueWith(t => Plugin.Framework.RunOnFrameworkThread(() => FinishShine(job, t)));
        return HairFlowPolicy.ShineBlock.None;
    }

    /// <summary>Put a mod's saved changes back on a worker, textures among them. The caller has checked it may run.</summary>
    private void StartUndoJob(string root, string dir)
    {
        var job = shineJob = new HairShineJob(ShineKind.Undo, root, dir, ViewportKey, 0, ++shineRun);
        ForgetShine(newModel: false);
        Task.Run(() => MeshVolumeService.Revert(root))
            .ContinueWith(t => Plugin.Framework.RunOnFrameworkThread(() => FinishUndoJob(job, t)));
    }

    /// <summary>What a finished job owes Penumbra and the panel.</summary>
    /// <param name="Reopen">The open mod is the job's: everything about it is read again (<see cref="AfterModChange"/>).</param>
    /// <param name="ReloadByName">The job's own mod is reloaded and the character redrawn, whatever the panel shows.</param>
    /// <param name="CountAgain">The open mod is the job's, and only its count of changed files is stale.</param>
    internal readonly record struct ShineAfter(bool Reopen, bool ReloadByName, bool CountAgain);

    /// <param name="wrote">A file was changed.</param>
    /// <param name="sameMod">The mod open now is the job's.</param>
    internal static ShineAfter AfterShineJob(ShineKind kind, bool wrote, bool sameMod) => kind == ShineKind.Undo
        ? new ShineAfter(Reopen: sameMod, ReloadByName: wrote && !sameMod, CountAgain: false)
        : new ShineAfter(Reopen: false, ReloadByName: wrote, CountAgain: sameMod);

    private bool JobsModOpen(HairShineJob job)
        => vanilla == null && string.Equals(ModRoot(), job.Root, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A set is done. As <see cref="ConsumeApplySizes"/>, it leaves the open model and its edit alone: a stroke waiting to
    /// be saved is still waiting afterwards.
    /// </summary>
    private void FinishShine(HairShineJob job, Task<IReadOnlyList<MeshVolumeService.ShineResult>> task)
    {
        shineJob = null;
        if (shineTornDown) return;
        ForgetShine(newModel: false);
        if (task.IsFaulted || task.IsCanceled)
        {
            log.Warning(task.Exception, "[Proteus] shine: setting it failed");
            status = task.Exception?.GetBaseException().Message ?? "";
            statusIsError = true;
            ShineDone(job, [], status);
            return;
        }

        var results = task.Result;
        (status, statusIsError) = HairFlowPolicy.ShineStatus(job.Percent, results);
        ShineDone(job, results, null);
        foreach (var r in results.Where(r => r.Problem != MeshVolumeService.ShineProblem.None))
            log.Warning("[Proteus] shine: {0} was left as it is ({1})", r.Rel, r.Problem);
        log.Information("[Proteus] shine: {0}% on {1} texture(s), {2} written", job.Percent, results.Count, results.Count(r => r.Wrote));

        if (job.ModelKey == ViewportKey && !statusIsError) shineShown = job.Percent;
        var after = AfterShineJob(job.Kind, results.Any(r => r.Wrote), JobsModOpen(job));
        if (after.CountAgain) brushSaved = MeshVolumeService.PatchedCount(job.Root);
        if (!after.ReloadByName) return;
        penumbra.ReloadModDirectory(job.ModDir);
        if (preview.Active) EndLivePreview(refreshGame: true);
        else compositor.RedrawForChangedModel("Studio parts");
    }

    private void FinishUndoJob(HairShineJob job, Task<MeshVolumeService.Outcome> task)
    {
        shineJob = null;
        if (shineTornDown) return;
        ForgetShine(newModel: false);
        bool wrote = true;   // a fault may have come after some of the files
        if (task.IsFaulted || task.IsCanceled)
        {
            log.Warning(task.Exception, "[Proteus] brush: undoing the saved changes failed");
            status = task.Exception?.GetBaseException().Message ?? "";
            statusIsError = true;
        }
        else
        {
            wrote = task.Result.FilesWritten > 0;
            (status, statusIsError) = HairFlowPolicy.UndoStatus(task.Result);
        }

        var after = AfterShineJob(job.Kind, wrote, JobsModOpen(job));
        if (after.Reopen)
        {
            brushChangedAt = -1;   // nothing made while it ran lands on the restored files
            AfterModChange(job.Root);
        }
        if (!after.ReloadByName) return;
        penumbra.ReloadModDirectory(job.ModDir);
        compositor.TriggerRecomposite("parts-written");
        compositor.RedrawForChangedModel("Studio parts");
    }
}
