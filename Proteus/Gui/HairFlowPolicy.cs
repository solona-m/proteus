using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Localization;
using Proteus.Services;
using Proteus.Services.HairFlow;

namespace Proteus.Gui;

/// <summary>What the Hair flow tool does and says, decided without any UI so it can be tested; the panel carries it out.</summary>
internal static class HairFlowPolicy
{
    internal enum Stroke { Comb, Smooth }

    /// <summary>A line under the tool's settings.</summary>
    internal enum Note
    {
        /// <summary>Nothing of the model is drawn with the hair shader.</summary>
        NoHair,
        /// <summary>It is hair, but no part of it can store directions.</summary>
        NoRoom,
        SomePartsNotHair,
        SomePartsNoRoom,
        /// <summary>A part stores none yet; combing it adds them.</summary>
        AddsDirections,
    }

    /// <summary>What a change must bring up to date in the view in use. The lines on the character are read live.</summary>
    internal readonly record struct Refresh(bool ModelView, bool InPlacePreview);

    /// <summary>The most one dab of the comb turns the middle of the brush: a pass over a lock is about a dozen dabs.</summary>
    private const float MaxDab = 0.4f;

    internal static Stroke StrokeFor(bool ctrl) => ctrl ? Stroke.Smooth : Stroke.Comb;

    /// <summary>The Strength slider as what one dab does.</summary>
    internal static float DabRate(float strengthPercent) => Math.Clamp(strengthPercent / 100f, 0f, 1f) * MaxDab;

    /// <param name="withDirections">The meshes whose file stores directions.</param>
    internal static List<Note> Notes(IReadOnlyDictionary<int, HairFlowMeshes.Answer> answers, IReadOnlySet<int> withDirections)
    {
        bool Any(params HairFlowMeshes.Answer[] of) => answers.Values.Any(of.Contains);
        bool full = Any(HairFlowMeshes.Answer.NoRoom, HairFlowMeshes.Answer.UnwritableType);
        if (!Any(HairFlowMeshes.Answer.Combable)) return [full ? Note.NoRoom : Note.NoHair];

        var notes = new List<Note>();
        if (Any(HairFlowMeshes.Answer.NotHair)) notes.Add(Note.SomePartsNotHair);
        if (full) notes.Add(Note.SomePartsNoRoom);
        if (answers.Any(a => a.Value == HairFlowMeshes.Answer.Combable && !withDirections.Contains(a.Key))) notes.Add(Note.AddsDirections);
        return notes;
    }

    internal static Refresh AfterChange(bool modelView) => new(ModelView: modelView, InPlacePreview: !modelView);

    // ── Shine ───────────────────────────────────────────────────────────────

    /// <summary>Why the Shine slider is off.</summary>
    internal enum ShineBlock
    {
        None,
        /// <summary>The hair's textures are still being looked up.</summary>
        Reading,
        /// <summary>A Shine or undo job is running.</summary>
        Working,
        /// <summary>Another Studio job is writing into the mod.</summary>
        Busy,
        NotHair,
        NoMask,
        NotInMod,
        /// <summary>Another material uses the texture in a way more shine would spoil.</summary>
        OtherUse,
        Unsupported,
        NoEncoder,
    }

    /// <param name="found">The open hair's masks; null while they are not known.</param>
    internal static ShineBlock ShineBlockFor(bool gamesOwn, bool shineJob, bool otherJob, HairShineFiles.Found? found)
    {
        if (gamesOwn) return ShineBlock.NotInMod;
        if (shineJob) return ShineBlock.Working;
        if (found == null) return ShineBlock.Reading;
        return found.Why switch
        {
            HairShineFiles.Reason.NotHair => ShineBlock.NotHair,
            HairShineFiles.Reason.NoMask => ShineBlock.NoMask,
            HairShineFiles.Reason.NotInMod => ShineBlock.NotInMod,
            HairShineFiles.Reason.AllLeft => found.Left[0].Why switch
            {
                HairShineFiles.LeftWhy.Unsupported => ShineBlock.Unsupported,
                HairShineFiles.LeftWhy.NoEncoder => ShineBlock.NoEncoder,
                _ => ShineBlock.OtherUse,
            },
            _ => otherJob ? ShineBlock.Busy : ShineBlock.None,
        };
    }

    /// <summary>The line under the slider; null where it is on, or a job's own line stands there.</summary>
    internal static string? ShineReason(ShineBlock block)
    {
        var ps = Strings.Parts;
        return block switch
        {
            ShineBlock.None or ShineBlock.Working => null,
            ShineBlock.Reading => ps.FlowShineReading,
            ShineBlock.Busy => ps.FlowShineBusy,
            ShineBlock.NotHair => ps.FlowShineNotHair,
            ShineBlock.NoMask => ps.FlowShineNoMask,
            ShineBlock.NotInMod => ps.FlowShineNotInMod,
            ShineBlock.Unsupported => ps.FlowShineUnsupported,
            ShineBlock.NoEncoder => ps.FlowShineNoEncoder,
            _ => ps.FlowShineOtherUse,
        };
    }

    internal static int ClampShine(int percent) => Math.Clamp(percent, 0, 100);

    /// <summary>The status line after a set: what was done, and a line for each texture that was not.</summary>
    internal static (string Text, bool IsError) ShineStatus(int percent, IReadOnlyList<MeshVolumeService.ShineResult> results)
    {
        var ps = Strings.Parts;
        var lines = new List<string>();
        var failed = results.Where(r => r.Problem != MeshVolumeService.ShineProblem.None).ToList();
        if (failed.Count < results.Count)
            lines.Add(percent == 0 ? ps.FlowShineRestored : string.Format(ps.FlowShineSetFmt, percent));
        foreach (var r in failed)
            lines.Add(string.Format(r.Problem switch
            {
                MeshVolumeService.ShineProblem.BackupMissing => ps.FlowShineNoBackupFmt,
                MeshVolumeService.ShineProblem.ChangedMeanwhile => ps.FlowShineChangedFmt,
                MeshVolumeService.ShineProblem.BackupStuck => ps.FlowShineStuckFmt,
                _ => ps.FlowShineFailedFmt,
            }, r.Rel));
        return (string.Join("\n", lines), failed.Count > 0);
    }

    /// <summary>The status line after Undo saved changes, hair textures that were left alone included.</summary>
    internal static (string Text, bool IsError) UndoStatus(MeshVolumeService.Outcome result)
    {
        if (!result.Ok) return (result.Message, true);
        var ps = Strings.Parts;
        var lines = new List<string>();
        if (result.FilesWritten > 0 || result.TexturesKept == 0) lines.Add(string.Format(ps.BrushRevertedFmt, result.FilesWritten));
        if (result.TexturesKept > 0) lines.Add(string.Format(ps.BrushRevertKeptFmt, result.TexturesKept));
        if (result.TexturesStuck > 0) lines.Add(string.Format(ps.BrushRevertStuckFmt, result.TexturesStuck));
        return (string.Join("\n", lines), result.TexturesStuck > 0);
    }
}
