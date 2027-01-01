using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Proteus.Localization;
using Proteus.Services;
using Proteus.Services.HairFlow;

namespace Proteus.Gui;

/// <summary>The Hair flow tool: combing the direction strands run in, which hair.shpk draws its highlight across.</summary>
public sealed partial class PartsPanel
{
    /// <summary>The comb's own size: about a lock of hair.</summary>
    private float flowRadiusMm = 15f;

    private float flowStrengthPercent = 60f;
    private bool flowLines = true;

    private readonly CombStroke combStroke = new();

    /// <summary>Which of the open model's meshes can be combed; empty until <see cref="EnsureFlow"/> has read it.</summary>
    private IReadOnlyDictionary<int, HairFlowMeshes.Answer> flowAnswers = new Dictionary<int, HairFlowMeshes.Answer>();
    private IReadOnlySet<int> flowStored = new HashSet<int>();

    /// <summary>The solve the answers are for, and whether wind was in the edit when they were given.</summary>
    private (MeshVolumeSolve Solve, bool Wind)? flowReadFor;

    /// <summary>Why the open model's directions could not be read, or null.</summary>
    private string? flowError;

    /// <summary>The open model's directions are still being read: nothing can be combed yet.</summary>
    private bool FlowReading => volume is { FlowReady: false } && flowError == null;

    /// <summary>
    /// Read the open model's directions once, and judge its meshes again when wind comes into or out of the edit: both are
    /// stored in the same room. On a worker: the densest hair installed here (121,000 points) takes about a fifth of a second.
    /// </summary>
    private void EnsureFlow()
    {
        if (volume is not { } vol || parts is not { } model || brushBase is not { } bytes) return;
        bool wind = vol.WindEdited;
        if (flowReadFor is { } read && ReferenceEquals(read.Solve, vol) && read.Wind == wind) return;
        bool first = flowReadFor?.Solve != vol;
        flowReadFor = (vol, wind);   // set first: a model that can't be read is not tried again every frame
        if (first)
        {
            flowAnswers = new Dictionary<int, HairFlowMeshes.Answer>();
            flowStored = new HashSet<int>();
            flowError = null;
        }
        else if (flowError != null) return;

        var isHair = FlowMaterials();
        var file = models[modelIndex].File;
        bool ready = vol.FlowReady;   // then only the judging is due
        Task.Run(() => (Start: ready ? null : vol.PrepareFlow(HairFlowData.Read(bytes, model)),
                        Answers: HairFlowMeshes.Judge(bytes, model.MeshSpans, isHair, wind)))
            .ContinueWith(t => Plugin.Framework.RunOnFrameworkThread(() =>
            {
                // Another model since, or wind came or went: a reading for that is on its way.
                if (!FlowReadLands(vol, wind, volume, flowReadFor)) return;
                if (t.Exception is { } failed)
                {
                    flowError = failed.GetBaseException().Message;
                    log.Warning(failed, "[Proteus] hair flow: could not read the directions of {0}", file);
                    return;
                }
                flowAnswers = t.Result.Answers;
                if (t.Result.Start is { } start) vol.UseFlow(start, flowAnswers);
                else vol.JudgeFlow(flowAnswers);
                flowStored = vol.FlowData!.MeshesWithElement.ToHashSet();
                viewport.GeometryChanged();
            }));
    }

    /// <summary>Whether a finished reading is still the one wanted: for the model open now, with wind as it is now.</summary>
    internal static bool FlowReadLands(MeshVolumeSolve readFor, bool wind, MeshVolumeSolve? open, (MeshVolumeSolve Solve, bool Wind)? wanted)
        => ReferenceEquals(readFor, open) && wanted is { } w && ReferenceEquals(w.Solve, readFor) && w.Wind == wind;

    /// <summary>Which of the open model's materials are drawn with the hair shader.</summary>
    private Func<string, bool> FlowMaterials()
        => vanilla == null && ModRoot() is { } root && modelIndex >= 0 && modelIndex < models.Count
            ? HairFlowMeshes.HairShader(root, models[modelIndex].File, models[modelIndex].GamePath,
                                        path => textureLoader.LoadRawFile(null, path), null)
            : MeshVolumeSolve.IsHairMaterial;

    /// <summary>A direction to show at a vertex; none where the brush can't reach.</summary>
    private Vector3 FlowShownAt(int vertex)
        => volume is { FlowReady: true } vol && vol.FlowCombable(vertex) ? vol.FlowAt(vertex) : default;

    /// <summary>
    /// Turn the mouse's way over the hair into combing, or into blending while Ctrl is held. Combing is laid by distance;
    /// blending, which has no direction, by time as the other brushes are.
    /// </summary>
    private void PumpFlow(MeshVolumeSolve vol, IBrushSurface surface)
    {
        bool smooth = HairFlowPolicy.StrokeFor(ImGui.GetIO().KeyCtrl) == HairFlowPolicy.Stroke.Smooth;
        int changed = 0;
        if (!surface.Painting)
        {
            combStroke.Stop();
            dabClock.Stop();
        }
        else
        {
            changed = CombAlong(vol, ImGui.GetMousePos(), surface.Cursor, surface.ToViewer, surface.RayAtHit, smooth);
            if (!smooth) dabClock.Stop();
            else if (surface.Cursor is { } at && dabClock.Take(ImGui.GetIO().DeltaTime) is var dabs and > 0)
                for (int d = 0; d < Math.Min(dabs, MaxSmoothDabsPerFrame); d++)
                    changed += vol.SmoothFlow(at, flowRadiusMm / 1000f, HairFlowPolicy.DabRate(flowStrengthPercent), mirrorBrush);
        }
        if (changed > 0) FlowChanged();
        if (surface.StrokeEnded || (!surface.Painting && vol.StrokeOpen)) EndBrushStroke(vol);
    }

    /// <summary>One step of a combing stroke: the mouse's pixel, and what it is over. Shared with the harness.</summary>
    private int CombAlong(MeshVolumeSolve vol, Vector2 pixel, Vector3? cursor, Vector3 toViewer,
                          Func<Vector2, (Vector3 Origin, Vector3 Dir)?> rayAtHit, bool smooth)
    {
        int changed = 0;
        float radius = flowRadiusMm / 1000f;
        foreach (var dab in combStroke.Move(pixel, cursor, toViewer, rayAtHit, radius, combing: !smooth))
            changed += vol.CombFlow(dab.At, radius, dab.Drag, toViewer, HairFlowPolicy.DabRate(flowStrengthPercent), mirrorBrush);
        return changed;
    }

    /// <summary>Bring the view in use up to date after directions changed.</summary>
    private void FlowChanged()
    {
        var refresh = HairFlowPolicy.AfterChange(showModelView);
        if (refresh.ModelView) viewport.GeometryChanged();
        if (refresh.InPlacePreview) previewDirty = true;
    }

    /// <summary>Give every unlocked hair part its UV direction, shown and saved as a stroke is. Shared with the harness.</summary>
    /// <returns>How many points changed.</returns>
    private int FlowFromUv(MeshVolumeSolve vol)
    {
        int changed = vol.FlowFromUv();
        if (changed == 0) return 0;
        FlowChanged();
        brushChangedAt = Environment.TickCount64;
        SaveBrush();
        return changed;
    }

    private void DrawFlowSettings()
    {
        var ps = Strings.Parts;
        ImGui.SliderFloat(ps.BrushStrength, ref flowStrengthPercent, 5f, 100f, "%.0f%%");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.FlowStrengthTip);

        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled(ps.FlowHelp);
        if (flowError is { } error) ImGui.TextColored(ProteusStyle.Warn, string.Format(ps.FlowUnreadableFmt, error));
        else if (FlowReading) ImGui.TextDisabled(ps.FlowReading);
        else if (volume is { FlowReady: true })
            foreach (var note in HairFlowPolicy.Notes(flowAnswers, flowStored))
            {
                var (text, warn) = note switch
                {
                    HairFlowPolicy.Note.NoHair => (ps.FlowNoHair, true),
                    HairFlowPolicy.Note.NoRoom => (ps.FlowNoRoom, true),
                    HairFlowPolicy.Note.SomePartsNotHair => (ps.FlowSomeNotHair, false),
                    HairFlowPolicy.Note.SomePartsNoRoom => (ps.FlowSomeNoRoom, true),
                    _ => (ps.FlowAddsDirections, false),
                };
                if (warn) ImGui.TextColored(ProteusStyle.Warn, text);
                else ImGui.TextDisabled(text);
            }
        ImGui.PopTextWrapPos();

        if (ImGui.Checkbox(ps.FlowLines, ref flowLines)) viewport.Recolour();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.FlowLinesTip);

        bool can = !UndoRunning && volume is { FlowReady: true, StrokeOpen: false } && flowAnswers.Values.Contains(HairFlowMeshes.Answer.Combable);
        using (ImRaii.Disabled(!can))
            if (ImGui.Button(ps.FlowFromUv, FullWidth()) && volume is { } vol) FlowFromUv(vol);
        ProteusStyle.ReasonTooltip(ps.FlowFromUvTip);

        DrawShine();
    }

    /// <summary>Another size's directions and answers, for carrying the combing to it. Any thread.</summary>
    private static (HairFlowData Data, IReadOnlyDictionary<int, HairFlowMeshes.Answer> Answers) FlowOf(
        byte[] bytes, ModelParts target, string root, string rel, string gamePath, Func<string, byte[]?> readGameFile, bool wind)
        => (HairFlowData.Read(bytes, target),
            HairFlowMeshes.Judge(bytes, target.MeshSpans, HairFlowMeshes.HairShader(root, rel, gamePath, readGameFile, null), wind));

    /// <summary>The parts of a size that could not take the combing for want of room, by label.</summary>
    private static string? FlowLeftOut(ModelParts target, IReadOnlyDictionary<int, HairFlowMeshes.Answer> answers)
    {
        var labels = target.Parts
            .Where(p => p.Island < 0 && answers.GetValueOrDefault(p.Mesh, HairFlowMeshes.Answer.NotHair)
                                            is HairFlowMeshes.Answer.NoRoom or HairFlowMeshes.Answer.UnwritableType)
            .Select(p => p.Label).ToList();
        return labels.Count == 0 ? null : string.Format(Strings.Parts.FlowSizeLeftOutFmt, string.Join(", ", labels));
    }
}
