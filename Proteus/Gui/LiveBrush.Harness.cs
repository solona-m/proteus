#if PROTEUS_TEST_HARNESS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using Proteus.Interop;
using Proteus.Services;
using Proteus.TestHarness;
using XivLiveMesh;
using Model = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Model;

namespace Proteus.Gui;

/// <summary>
/// The test harness's pick probe (<c>GET /studio/pick-probe</c>): what a click would pick along a ray, computed by the
/// Studio's own <see cref="PickModel"/>, <see cref="NearestPick"/> and <see cref="TargetHitOn"/> from the state the last
/// drawn frame left. It brings nothing up to date and writes no frame state: its own pose, poser and buffers; only the
/// caches a frame fills (the pick cache, the smoothed-copy memo, the racial deformer) are filled.
/// </summary>
public sealed unsafe partial class LiveBrush
{
    private static StudioPickProbeOutcome ProbeRefused(int status, string code, string message)
        => new(new StudioRefusal(status, code, message), null);

    internal StudioPickProbeOutcome Probe(StudioPickProbeRequest request, string? probeModsRoot)
    {
        var clock = Stopwatch.StartNew();
        var cb = LiveCharacter.Player(objects);
        var probePose = new LivePose();
        var probePoser = new LiveMeshPoser();
        if (cb == null || probeModsRoot == null || !probePose.Read(cb) || !ScreenProjection.TryCapture(out var projection))
            return ProbeRefused(409, "not-ready", "no character, camera or mods folder to probe right now");
        if (!pbdTried) { pbdTried = true; pbd = LiveCharacter.LoadPbd(penumbra, data, log); }

        // ── the worn models ──
        var worn = new List<(nint Model, string Name, string File, string? GamePath)>();
        foreach (var modelPtr in cb->ModelsSpan)
        {
            var model = modelPtr.Value;
            if (model == null || model->ModelResourceHandle == null) continue;
            var name = model->ModelResourceHandle->FileName.ToString();
            if (string.IsNullOrEmpty(name)) continue;
            worn.Add(((nint)model, name, LiveCharacter.FilePath(name), LiveCharacter.GamePathOf(penumbra, name)));
        }

        // ── the ray ──
        var viewport = ImGui.GetMainViewport().Size;
        string rayKind;
        Vector3 origin, dir;
        Vector2? screen;
        object? aim = null;
        if (request.Screen is { } point)
        {
            if (point.X >= viewport.X || point.Y >= viewport.Y)
                return ProbeRefused(400, "invalid-field", $"x and y must lie inside the viewport ({viewport.X:0}×{viewport.Y:0})");
            if (!ScreenProjection.TryScreenRay(point, out origin, out dir))
                return ProbeRefused(409, "not-ready", "the game gave no ray through that point");
            rayKind = "screen";
            screen = point;
        }
        else
        {
            var (index, matchError) = MatchModel(worn.Select(w => (w.File, w.GamePath)).ToList(), request.Model!);
            if (matchError == "model-ambiguous")
                return ProbeRefused(409, matchError, "several worn models match: " + string.Join(", ", MatchList(worn, request.Model!)));
            if (index < 0)
                return ProbeRefused(404, "model-not-worn", "no worn model matches; worn: " + string.Join(", ", worn.Select(w => w.File)));
            var w = worn[index];
            var model = (Model*)w.Model;
            if (ProbeRead(model, w.Name, w.File, out var masks, out var names) is not { } aimMesh)
                return ProbeRefused(409, "not-ready", "the model's file could not be read");
            var (triangle, aimError) = AimTriangle(aimMesh.TriangleCount, masks, names, request.Attribute, request.Index);
            if (triangle is not { } t)
                return aimError!.StartsWith("attribute-not-on-model", StringComparison.Ordinal)
                    ? ProbeRefused(404, "attribute-not-on-model",
                                   $"no triangle of the model names {request.Attribute}; its attributes: {string.Join(", ", names)}")
                    : ProbeRefused(400, "invalid-field", aimError);
            var posed = new Vector3[aimMesh.VertexCount];
            probePoser.Pose(aimMesh, probePose, pbd, posed);
            var tris = aimMesh.Triangles;
            var centroid = (posed[tris[t * 3]] + posed[tris[t * 3 + 1]] + posed[tris[t * 3 + 2]]) / 3f;
            bool onScreen = projection.WorldToScreen(centroid, out var s) && s.X >= 0 && s.Y >= 0 && s.X < viewport.X && s.Y < viewport.Y;
            (Vector3, Vector3)? screenRay = onScreen && ScreenProjection.TryScreenRay(s, out var so, out var sd) ? (so, sd) : null;
            (rayKind, origin, dir) = AimRay(screenRay, projection.CameraPosition, centroid);
            screen = rayKind == "screen" ? s : null;
            var hiddenNow = ModelSkinReader.HiddenTriangles(masks, names, HiddenAttributes(model, model->ModelResourceHandle, includeVariants: true));
            aim = new
            {
                file = w.File, attribute = request.Attribute, triangle = t, read = "unfiltered",
                hiddenInGame = t < hiddenNow.Length && hiddenNow[t], world = Vec(centroid),
                distance = Vector3.Dot(centroid - origin, dir),
            };
        }

        // ── the frame's arming, as it left it ──
        int frame = ImGui.GetFrameCount();
        bool brushArmed = brushArmedFrame >= frame - 1, pickArmed = pickArmedFrame >= frame - 1;
        bool moveTools = moveGizmo != null || scaleDrag != null || rotateGizmo != null;
        bool gizmoCapturing = moveGizmo is { Capturing: true } || scaleDrag is { Capturing: true } || rotateGizmo is { Capturing: true };
        bool hideLocked = !pickParts && partLocked == null;
        var rule = RuleFor(moveTools, polygonClicked != null && polygonPickable != null, hideLocked);
        var exclude = PickExclude(brushArmed, targetKey);

        // ── pick, through the frame's own path ──
        var probePick = Array.Empty<Vector3>();
        var pickHits = new List<LiveMeshHit?>();
        var pickFiles = new List<string>();
        var withHiddenHits = new List<LiveMeshHit?>();
        var withHiddenFiles = new List<string>();
        var models = new List<object>();
        foreach (var w in worn)
        {
            var model = (Model*)w.Model;
            var hidden = HiddenAttributes(model, model->ModelResourceHandle, includeVariants: true);
            var c = PickModel(model, exclude, probeModsRoot, pbd, origin, dir, probePose, probePoser, ref probePick, out var excluded);
            LiveMeshHit? withHidden = null;
            if (ProbeRead(model, w.Name, w.File, out _, out _) is { } full)
            {
                var posed = new Vector3[full.VertexCount];
                probePoser.Pose(full, probePose, pbd, posed);
                withHidden = SeeThroughRaycast(posed, full.Triangles, origin, dir, [], null, SkinTriangles(full));
            }
            if (c is { } candidate) { pickHits.Add(candidate.Hit); pickFiles.Add(candidate.File); }
            if (excluded is null or "all-hidden") { withHiddenHits.Add(withHidden); withHiddenFiles.Add(w.File); }
            models.Add(new
            {
                file = w.File, gamePath = w.GamePath, excluded, hidden = hidden.Order(StringComparer.Ordinal).ToList(),
                hit = HitView(c?.Hit, "pick"), hitWithHidden = HitView(withHidden, "unfiltered"),
            });
        }
        int best = NearestPick(pickHits), bestWithHidden = NearestPick(withHiddenHits);
        string? winner = best >= 0 ? pickFiles[best] : null;

        // ── the target, as the brush last built it ──
        object? targetView = null;
        bool claims = false;
        if (targetKey != null && targetBytes != null && volume != null)
        {
            Model* drawn = null;
            foreach (var w in worn)
                if (IsTargetModel(w.Name)) { drawn = (Model*)w.Model; break; }
            bool grafted = drawn == null && graftedGamePath != null;
            string? expectedKey = drawn != null ? targetKey + "|" + string.Join(",", EnabledShapes(drawn, drawn->ModelResourceHandle))
                                : grafted ? targetKey + "|grafted" : null;
            var (ready, reason) = expectedKey == null ? (false, "not-worn")
                : TargetReadiness(target.Mesh, meshKey, expectedKey, grafted, volume.Positions().Length);
            LiveMeshHit? hit = null, hitWithHidden = null;
            IReadOnlySet<string> hiddenForBrush = new HashSet<string>();
            if (ready && target.Mesh is { } m)
            {
                bool[] flags = [];
                if (!grafted)
                {
                    hiddenForBrush = HiddenAttributes(drawn, drawn->ModelResourceHandle, includeVariants: false);
                    flags = ModelSkinReader.HiddenTriangles(target.Masks, target.AttrNames, hiddenForBrush);
                }
                var probeEdited = new Vector3[m.VertexCount];
                var probeWorld = new Vector3[m.VertexCount];
                FillEdited(m, probeEdited);
                probePoser.Pose(m, probePose, pbd, probeWorld, 0, probeEdited);
                hit = TargetHitOn(m, probeWorld, rule, origin, dir, flags);
                hitWithHidden = TargetHitOn(m, probeWorld, rule, origin, dir, []);
            }
            claims = brushArmed && ready && hit != null;
            targetView = new
            {
                file = targetKey, ready, reason, grafted, hiddenForBrush = hiddenForBrush.Order(StringComparer.Ordinal).ToList(),
                hit = HitView(hit, "target"), hitWithHidden = HitView(hitWithHidden, "target"), claims,
            };
        }

        var (pickRuns, picks) = ClickVerdict(pickArmed, brushArmed, Painting, gizmoCapturing, claims, winner);
        return new StudioPickProbeOutcome(null, new
        {
            elapsedMs = clock.Elapsed.TotalMilliseconds,
            ray = new { kind = rayKind, origin = Vec(origin), direction = Vec(dir), screen = screen is { } sc ? new[] { sc.X, sc.Y } : null },
            aim,
            armed = new { brush = brushArmed, pick = pickArmed, painting = Painting, gizmoCapturing, moveTools, hideLocked, skinMoves, rule = RuleName(rule) },
            models,
            pick = new
            {
                exclude, winner, distance = best >= 0 ? pickHits[best]!.Value.Distance : (float?)null,
                winnerWithHidden = bestWithHidden >= 0 ? withHiddenFiles[bestWithHidden] : null,
            },
            target = targetView,
            click = new { pickRuns, picks },
        });
    }

    /// <summary>A worn model's own file read whole (no hidden filter, not cached), with its triangle masks.</summary>
    private SkinnedMesh? ProbeRead(Model* model, string name, string file, out uint[] masks, out string[] names)
    {
        masks = [];
        names = [];
        byte[]? bytes = File.Exists(file) ? File.ReadAllBytes(file)
                      : file.StartsWith("chara/", StringComparison.OrdinalIgnoreCase) ? data.GetFile(file)?.Data
                      : null;
        if (bytes == null) return null;
        var shapes = EnabledShapes(model, model->ModelResourceHandle);
        return ModelSkinReader.Read(bytes, shapes, LiveCharacter.GamePathOf(penumbra, name) ?? name, null, out masks, out names);
    }

    private static IEnumerable<string> MatchList(List<(nint Model, string Name, string File, string? GamePath)> worn, string text)
        => worn.Where(w => Contains(w.File, text) || Contains(w.GamePath, text)).Select(w => w.File);

    private static bool Contains(string? s, string text) => s != null && s.Contains(text, StringComparison.OrdinalIgnoreCase);

    private static float[] Vec(Vector3 v) => [v.X, v.Y, v.Z];

    private static object? HitView(LiveMeshHit? hit, string read)
        => hit is { } h ? new { distance = h.Distance, triangle = h.Triangle, read } : null;

    private static string RuleName(TargetRule rule) => rule switch
    {
        TargetRule.BrushPastLocked => "brush-past-locked",
        TargetRule.BrushSkinStop => "brush-skin-stop",
        TargetRule.MovePolygon => "move-polygon",
        _ => "move-part",
    };

    // ── the pure parts, tested headlessly ──

    /// <summary>The garment pick leaves to the brush: the target, exactly while the brush is armed (as <c>Update</c>).</summary>
    internal static string? PickExclude(bool brushArmed, string? targetKey) => brushArmed ? targetKey : null;

    /// <summary>
    /// Whether a left click would reach pick, and what it would open, as <c>Update</c> orders it: the brush first (a
    /// target hit or a capturing gizmo holds the mouse), pick only when armed and no stroke is under way.
    /// </summary>
    internal static (bool PickRuns, string? Picks) ClickVerdict(bool pickArmed, bool brushArmed, bool painting,
                                                                 bool gizmoCapturing, bool targetClaims, string? winner)
    {
        bool runs = pickArmed && !painting && !(brushArmed && (gizmoCapturing || targetClaims));
        return (runs, runs ? winner : null);
    }

    /// <summary>
    /// The triangle to aim through: the <paramref name="index"/>-th (middle by default) of those whose submesh names
    /// <paramref name="attribute"/> (every triangle when none is given). Errors: <c>attribute-not-on-model</c>, or an
    /// index out of range naming the count.
    /// </summary>
    internal static (int? Triangle, string? Error) AimTriangle(int triangleCount, uint[] masks, IReadOnlyList<string> names,
                                                               string? attribute, int? index)
    {
        var among = new List<int>();
        if (attribute == null) for (int t = 0; t < triangleCount; t++) among.Add(t);
        else
        {
            var only = new HashSet<string>(StringComparer.Ordinal) { attribute };
            for (int t = 0; t < triangleCount && t < masks.Length; t++)
                if (SecondSkinWriter.IsHidden(names, masks[t], only)) among.Add(t);
            if (among.Count == 0) return (null, "attribute-not-on-model");
        }
        if (among.Count == 0) return (null, "the model has no triangles");
        int i = index ?? among.Count / 2;
        if (i < 0 || i >= among.Count) return (null, $"index must be 0 to {among.Count - 1} ({among.Count} triangles)");
        return (among[i], null);
    }

    /// <summary>
    /// The worn model <paramref name="text"/> names: an exact file or game path first (case ignored), else exactly one
    /// that contains it. -1 with <c>model-not-worn</c> or <c>model-ambiguous</c> otherwise.
    /// </summary>
    internal static (int Index, string? Error) MatchModel(IReadOnlyList<(string File, string? GamePath)> worn, string text)
    {
        for (int i = 0; i < worn.Count; i++)
            if (string.Equals(worn[i].File, text, StringComparison.OrdinalIgnoreCase)
                || string.Equals(worn[i].GamePath, text, StringComparison.OrdinalIgnoreCase))
                return (i, null);
        var hits = Enumerable.Range(0, worn.Count).Where(i => Contains(worn[i].File, text) || Contains(worn[i].GamePath, text)).ToList();
        return hits.Count switch
        {
            1 => (hits[0], null),
            0 => (-1, "model-not-worn"),
            _ => (-1, "model-ambiguous"),
        };
    }

    /// <summary>The probe's ray at an aim point: the mouse ray at its screen point when it has one, else from the camera.</summary>
    internal static (string Kind, Vector3 Origin, Vector3 Dir) AimRay((Vector3 Origin, Vector3 Dir)? screenRay, Vector3 camera, Vector3 point)
    {
        if (screenRay is { } r) return ("screen", r.Origin, r.Dir);
        var d = point - camera;
        return ("camera-fallback", camera, d.LengthSquared() > 1e-12f ? Vector3.Normalize(d) : Vector3.UnitZ);
    }

    /// <summary>
    /// Whether the brush's target is built for the drawn model: a mesh read under <paramref name="expectedKey"/> (the
    /// drawn model's shapes, or <c>|grafted</c> when worn through a shell) whose vertex count matches the solve.
    /// </summary>
    internal static (bool Ready, string? Reason) TargetReadiness(SkinnedMesh? mesh, string? meshKey, string expectedKey,
                                                                 bool grafted, int positionsLength)
    {
        if (mesh == null || meshKey != expectedKey) return (false, "not-built");
        if (positionsLength != mesh.VertexCount * 3) return (false, "unreadable");
        return (true, null);
    }
}
#endif
