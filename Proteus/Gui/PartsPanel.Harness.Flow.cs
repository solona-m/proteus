#if PROTEUS_TEST_HARNESS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Proteus.Services.HairFlow;
using Proteus.TestHarness;

namespace Proteus.Gui;

/// <summary>
/// The Hair flow tool as the test harness drives it (harness builds only, ADR 0002): the tool's own combing, blending,
/// Set from UVs and save, between frames and without an ImGui call.
/// </summary>
public sealed partial class PartsPanel
{
    /// <summary>The Hair flow tool's state for <c>/studio</c>; null with no model open.</summary>
    private object? FlowView() => parts == null || volume is not { } vol ? null : new
    {
        ready = vol.FlowReady, error = flowError,
        hairMeshes = flowAnswers.Count(a => a.Value == HairFlowMeshes.Answer.Combable),
        otherMeshes = flowAnswers.Count(a => a.Value != HairFlowMeshes.Answer.Combable),
        withoutElement = flowAnswers.Count(a => a.Value == HairFlowMeshes.Answer.Combable && !flowStored.Contains(a.Key)),
        set = vol.FlowSetCount,
        shine = new
        {
            percent = shineShown, files = shineView?.Found.Files ?? [], busy = shineJob != null,
            note = ShineBlockNow() is var b && b == HairFlowPolicy.ShineBlock.None ? null : b.ToString(),
        },
    };

    private (int Run, int Percent, HashSet<string> Before, IReadOnlyList<HairShineFiles.Left> Left, StudioSession Session)? shineStarted;
    private (int Run, StudioShineResult Result)? shineDone;

    /// <summary>A set the harness started has ended: what it wrote is recorded for put-back here, in the frame it ended, so a
    /// route that stopped waiting leaves nothing unrecorded.</summary>
    partial void ShineDone(HairShineJob job, IReadOnlyList<MeshVolumeService.ShineResult> results, string? error)
    {
        if (shineStarted is not { } started || started.Run != job.Run) return;   // the player's own
        var files = SessionFiles(job.Root, started.Before, started.Session);
        started.Session.Record(files, started.Session.EditVersion);   // the model itself is as it was
        shineDone = (job.Run, new StudioShineResult(
            started.Percent, files,
            [.. started.Left.Select(l => new StudioShineSkip(l.Rel, l.Why.ToString()))],
            [.. results.Where(r => r.Problem != MeshVolumeService.ShineProblem.None)
                       .Select(r => new StudioShineSkip(r.Rel, r.Problem.ToString()))],
            error));
    }

    StudioShineStart IStudioHarness.StartShine(int percent, StudioSession session)
    {
        HarnessSync();
        static StudioShineStart Refuse(int status, string code, string message) => new(new StudioRefusal(status, code, message), 0);
        if (parts == null || HarnessRoot(session.ModDir) is not { } root) return Refuse(409, "studio-changed", "no model is open");
        if (shineJob != null) return Refuse(409, "studio-busy", "the Studio is still writing hair textures");
        if (Touched(session, root) is { } touched)
            return Refuse(409, "studio-changed", $"the model or its files changed since the harness last left them ({touched}); put back");
        if (EditPending()) return Refuse(409, "studio-busy", "the Studio has an edit under way or not saved yet");
        if (tool != Tool.Flow) return Refuse(409, "wrong-tool", $"the Studio's tool is {tool}; set the tool to flow first");

        var left = shineView?.Found.Left ?? [];
        var before = RecordFiles(root);
        var block = StartShine(percent);
        if (block != HairFlowPolicy.ShineBlock.None)
            return Refuse(409, block switch
            {
                HairFlowPolicy.ShineBlock.NotHair => "not-hair",
                HairFlowPolicy.ShineBlock.Reading or HairFlowPolicy.ShineBlock.Working or HairFlowPolicy.ShineBlock.Busy => "studio-busy",
                _ => "no-mask",
            }, HairFlowPolicy.ShineReason(block) ?? "the Studio is still writing hair textures");
        shineStarted = (shineRun, percent, before, left, session);
        return new StudioShineStart(null, shineRun);
    }

    StudioShineStatus? IStudioHarness.ShineStatus(int run, StudioSession session)
    {
        if (run == 0 || run != shineRun || shineStarted?.Run != run) return null;
        return shineDone is { } done && done.Run == run ? new StudioShineStatus(false, done.Result) : new StudioShineStatus(true, null);
    }

    StudioCombOutcome IStudioHarness.Comb(StudioCombRequest request, StudioSession session)
    {
        HarnessSync();
        StudioCombOutcome Refuse(int status, string code, string message)
            => new(new StudioRefusal(status, code, message), request.Kind, 0, 0, 0, false, null, false, [], null, [],
                   volume?.EditVersion ?? -1, null);
        if (volume is not { } vol || parts is not { } model || HarnessRoot(session.ModDir) is not { } root)
            return Refuse(409, "studio-changed", "no model is open");
        if (HarnessDragOpen) return Refuse(409, "dragging", "a drag, grab or stroke is under way");
        if (Touched(session, root) is { } touched)
            return Refuse(409, "studio-changed", $"the model or its files changed since the harness last left them ({touched}); put back");
        if (tool != Tool.Flow) return Refuse(409, "wrong-tool", $"the Studio's tool is {tool}; set the tool to flow first");
        if (FlowReading) return Refuse(409, "studio-busy", "the hair's directions are still being read; wait for flow.ready");
        if (!vol.FlowReady || !flowAnswers.Values.Contains(HairFlowMeshes.Answer.Combable))
            return Refuse(409, "not-hair", flowError ?? "no part of the open model can be combed");
        if (request.Kind == "screen" && showModelView)
            return Refuse(409, "wrong-tool", "a screen stroke is the character view's; set the view to character first");

        var files = RecordFiles(root);
        var was = Enumerable.Range(0, model.Positions.Length / 3).Select(vol.FlowAt).ToArray();
        int changed;
        float? boneTurn = null;
        if (request.Kind == "uv") changed = FlowFromUv(vol);
        else
        {
            List<LiveBrush.StrokePoint> stroke;
            if (request.Kind == "screen")
            {
                var (aimed, refused) = liveBrush.AimStroke(request.Screen);
                if (refused is { } r) return Refuse(r.Status, r.Code, r.Message);
                stroke = aimed!;
                var hits = stroke.Where(p => p.Cursor != null).ToList();
                if (hits.Count == 0) return Refuse(409, "off-model", "no point of the stroke lands on the open model");
                boneTurn = TestHarness.HarnessStudio.TurnDegrees(hits[0].Skin, hits[^1].Skin);
            }
            else
            {
                var (pixel, ray) = TestHarness.HarnessStudio.FlatView(request.ToViewer);
                stroke = [.. request.Points.Select(p => new LiveBrush.StrokePoint(pixel(p), p, request.ToViewer, ray, Matrix4x4.Identity))];
            }
            changed = CombStroke(vol, stroke, request);
            if (changed > 0) FlowChanged();
            EndBrushStroke(vol);
        }
        if (changed == 0) return Refuse(409, "nothing-combed", "nothing under the stroke could be combed (locked, skin, or too short a stroke)");

        FlushPending();
        bool saved = brushChangedAt < 0;
        if (!saved)
        {
            // As a drag's failed save: taken back at once, never left owed outside the session.
            vol.Undo();
            brushChangedAt = -1;
            viewport.GeometryChanged();
        }

        var turned = Enumerable.Range(0, was.Length).Where(v => was[v] != vol.FlowAt(v)).ToList();
        var combed = model.MeshSpans.Where(s => Enumerable.Range(s.BaseVertex, s.Count).Any(vol.FlowSetAt)).ToList();
        return new StudioCombOutcome(
            null, request.Kind, changed,
            MeshesAdded: combed.Count(s => !flowStored.Contains(s.Mesh)),
            MeshesRefused: flowAnswers.Count(a => a.Value is HairFlowMeshes.Answer.NoRoom or HairFlowMeshes.Answer.UnwritableType),
            saved, status, statusIsError,
            [.. TestHarness.HarnessStudio.Spread(turned, 16).Select(v => new StudioCombSample(v, was[v], vol.FlowAt(v)))],
            boneTurn, SessionFiles(root, files, session), vol.EditVersion, View());
    }

    /// <summary>The stroke through the tool's own combing, at the request's size and strength; the tool's own are put back.</summary>
    private int CombStroke(MeshVolumeSolve vol, List<LiveBrush.StrokePoint> stroke, StudioCombRequest request)
    {
        var (radius, strength) = (flowRadiusMm, flowStrengthPercent);
        (flowRadiusMm, flowStrengthPercent) = (request.RadiusMm, request.Strength);
        int changed = 0;
        try
        {
            combStroke.Stop();
            foreach (var p in stroke)
            {
                changed += CombAlong(vol, p.Pixel, p.Cursor, p.ToViewer, p.RayAtHit, request.Smooth);
                if (request.Smooth && p.Cursor is { } at)
                    changed += vol.SmoothFlow(at, request.RadiusMm / 1000f, HairFlowPolicy.DabRate(request.Strength), mirrorBrush);
            }
        }
        finally
        {
            combStroke.Stop();
            (flowRadiusMm, flowStrengthPercent) = (radius, strength);
        }
        return changed;
    }

    StudioFlowOutcome IStudioHarness.Flow(StudioFlowRequest request)
    {
        HarnessSync();
        static StudioFlowOutcome Refuse(int status, string code, string message) => new(new StudioRefusal(status, code, message), null);
        if (parts is not { } model || volume is not { } vol) return Refuse(409, "studio-changed", "no model is open");
        if (FlowReading && tool == Tool.Flow) return Refuse(409, "studio-busy", "the hair's directions are still being read; wait for flow.ready");
        if (!vol.FlowReady) return Refuse(409, "wrong-tool", flowError ?? "the directions are read when the tool is set to flow");
        if (model.Parts.FirstOrDefault(p => p.Label == request.Part) is not { } part)
            return Refuse(404, "unknown-part", $"no part {request.Part} in the open model");

        static float[] Xyz(Vector3 v) => [v.X, v.Y, v.Z];
        static float[] At(IReadOnlyList<float> a, int v) => [a[v * 3], a[v * 3 + 1], a[v * 3 + 2]];
        var span = model.MeshSpans.First(s => s.Mesh == part.Mesh);
        var vertices = part.Triangles.Distinct().Order().ToList();
        return new StudioFlowOutcome(null, new
        {
            part = part.Label,
            answer = flowAnswers.GetValueOrDefault(part.Mesh, HairFlowMeshes.Answer.NotHair).ToString(),
            vertices = vertices.Count,
            sample = TestHarness.HarnessStudio.Spread(vertices, request.Count).Select(v => new
            {
                vertex = v, meshVertex = v - span.BaseVertex, position = At(model.Positions, v), normal = At(model.Normals, v),
                flow = Xyz(vol.FlowAt(v)), stored = flowStored.Contains(part.Mesh), set = vol.FlowSetAt(v),
            }).ToList(),
        });
    }
}
#endif
