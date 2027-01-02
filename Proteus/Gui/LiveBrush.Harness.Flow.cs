#if PROTEUS_TEST_HARNESS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Proteus.Interop;
using Proteus.TestHarness;
using XivLiveMesh;

namespace Proteus.Gui;

/// <summary>
/// The test harness's on-screen brush stroke (<c>studio-comb</c> with <c>screen</c>). Unlike the pick probe it brings the
/// brush's own pose up to date, as the next drawn frame does again.
/// </summary>
public sealed unsafe partial class LiveBrush
{
    /// <summary>One point of a stroke: its pixel, what it is over in the model's space (null off it), and its ray there.</summary>
    /// <param name="Skin">The bone transform at the hit.</param>
    internal readonly record struct StrokePoint(Vector2 Pixel, Vector3? Cursor, Vector3 ToViewer,
                                                Func<Vector2, (Vector3 Origin, Vector3 Dir)?> RayAtHit, Matrix4x4 Skin);

    /// <summary>
    /// Aim a brush stroke at pixels of the viewport, on the target as it is posed now, by the brush's own hit test and
    /// transforms. What the mouse has under it is left alone.
    /// </summary>
    internal (List<StrokePoint>? Points, StudioRefusal? Refused) AimStroke(IReadOnlyList<Vector2> points)
    {
        var size = ImGui.GetMainViewport().Size;
        if (points.Any(p => p.X >= size.X || p.Y >= size.Y))
            return (null, new StudioRefusal(400, "invalid-field", $"every point must lie inside the viewport ({size.X:0}×{size.Y:0})"));
        var cb = LiveCharacter.Player(objects);
        if (brushArmedFrame < ImGui.GetFrameCount() - 1 || cb == null || volume == null || targetBytes == null || !pose.Read(cb)
            || !EnsureTarget(cb) || mesh is not { } m || !ScreenProjection.TryCapture(out var projection))
            return (null, new StudioRefusal(409, "not-ready", "the brush is not on the character yet; keep the Studio window shown, the hair worn, and try again"));

        FillEdited(m, edited);
        if (!pbdTried) { pbdTried = true; pbd = LiveCharacter.LoadPbd(penumbra, data, log); }
        poser.Pose(m, pose, pbd, world, 0, edited);
        var rule = RuleFor(moveTools: false, polygonPick: false, hideLocked: !pickParts && partLocked == null);
        var corner = ImGui.GetMainViewport().Pos;
        var toViewer = Vector3.UnitZ;
        var stroke = new List<StrokePoint>();
        foreach (var point in points)
        {
            var hit = ScreenProjection.TryScreenRay(point, out var origin, out var dir)
                ? TargetHitOn(m, world, rule, origin, dir, hiddenTriangle) : null;
            if (hit is not { } h)
            {
                stroke.Add(new StrokePoint(point + corner, null, toViewer, _ => null, Matrix4x4.Identity));
                continue;
            }
            var aim = AimAt(m, h, projection.CameraPosition);
            toViewer = aim.ToViewer ?? toViewer;
            stroke.Add(new StrokePoint(point + corner, aim.Cursor, toViewer,
                                       pixel => aim.Unskin is { } unskin ? RayThrough(pixel, unskin) : null, aim.Skin));
        }
        return (stroke, null);
    }
}
#endif
