using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Proteus.Gui;

namespace Proteus.TestHarness;

/// <summary>
/// The pure parts of the Studio routes: body validation, the drag's matrix, the model match and the put-back plan.
/// No game, no panel: tested headlessly.
/// </summary>
internal static class HarnessStudio
{
    internal static readonly string[] SetFields = ["tool", "mode", "view", "mirror", "adjacent", "falloffMm", "moveSkin", "unlockAll", "lock", "unlock", "part", "freeze"];
    internal static readonly string[] DragFields = ["offsetMm", "axis", "degrees", "factor", "factors", "undo"];

    internal static readonly string[] CombFields = ["points", "screen", "fromUv", "radiusMm", "strength", "toViewer", "smooth"];
    internal static readonly string[] FlowKeys = ["part", "count"];

    internal static readonly string[] PickProbeKeys = ["x", "y", "model", "attribute", "index"];

    // ── bodies ──────────────────────────────────────────────────────────────

    /// <summary>The longest accessory name the route takes (the mod name and its folder are built from it).</summary>
    internal const int MaxAccessoryName = 128;

    /// <summary>The longest switch name: the Studio's own Name box takes 64 characters.</summary>
    internal const int MaxSwitchName = 64;

    /// <summary>The most parts one harness switch names.</summary>
    internal const int MaxSwitchParts = 256;

    /// <summary><c>studio-reconcile</c>'s body: <c>{"reloadFirst": true|false}</c>, optional.</summary>
    internal static (StudioReconcileRequest? Request, string? Error) ParseReconcile(JsonElement body)
    {
        bool reload = false;
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("reloadFirst", out var r))
        {
            if (r.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return (null, "reloadFirst must be true or false");
            reload = r.GetBoolean();
        }
        return (new StudioReconcileRequest(reload), null);
    }

    /// <summary><c>studio-switch</c>'s body: <c>{"name": "…", "parts": ["1.2", …]}</c>.</summary>
    internal static (StudioSwitchRequest? Request, string? Error) ParseSwitch(JsonElement body)
    {
        if (!body.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String)
            return (null, "name is required and must be a string");
        var name = n.GetString()!.Trim();
        if (name.Length == 0) return (null, "name must not be empty");
        if (name.Length > MaxSwitchName) return (null, $"name must be at most {MaxSwitchName} characters");
        if (name.Any(char.IsControl)) return (null, "name must not contain control characters");
        var labels = new List<string>();
        if (!body.TryGetProperty("parts", out var parts) || !Labels(parts, labels))
            return (null, "parts must be a non-empty array of part labels");
        if (labels.Count > MaxSwitchParts) return (null, $"parts must name at most {MaxSwitchParts} labels");
        if (labels.Distinct(StringComparer.Ordinal).Count() != labels.Count) return (null, "parts must not repeat a label");
        return (new StudioSwitchRequest(name, labels), null);
    }

    /// <summary>
    /// Why the panel refuses <c>studio-switch</c>, checked in order before anything is staged; null when it may write.
    /// A Write after a saved harness drag would change a brush-patched file put-back hashes, so it is refused.
    /// </summary>
    internal static StudioRefusal? SwitchRefusal(string? touched, bool dragOpen, int sessionFiles, string? unknownLabel)
        => touched != null ? new StudioRefusal(409, "studio-changed", $"the model or its files changed since the harness last left them ({touched}); put back")
         : dragOpen ? new StudioRefusal(409, "dragging", "a drag, grab or stroke is under way")
         : sessionFiles > 0 ? new StudioRefusal(409, "studio-has-drags", "a harness drag is saved in this session; put back and open the model again first")
         : unknownLabel != null ? new StudioRefusal(404, "unknown-part", $"no part {unknownLabel} in the open model")
         : null;

    /// <summary>A <c>studio-shine</c> body: <c>percent</c>, a whole number from 0 to 100.</summary>
    internal static (int? Percent, string? Error) ParseShine(JsonElement body)
        => body.TryGetProperty("percent", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int percent)
           && percent is >= 0 and <= 100
            ? (percent, null) : (null, "percent must be a whole number from 0 to 100");

    /// <summary>
    /// A <c>studio-accessory</c> body: <c>parts</c> a non-empty array of distinct part labels, <c>name</c> an optional
    /// string up to <see cref="MaxAccessoryName"/> characters. Fields outside those are refused by the router before this.
    /// </summary>
    internal static (StudioAccessoryRequest? Request, string? Error) ParseAccessory(JsonElement body)
    {
        var labels = new List<string>();
        if (!body.TryGetProperty("parts", out var parts) || !Labels(parts, labels))
            return (null, "parts must be a non-empty array of part labels");
        if (labels.Distinct(StringComparer.Ordinal).Count() != labels.Count) return (null, "parts must not repeat a label");
        string? name = null;
        if (body.TryGetProperty("name", out var n))
        {
            if (n.ValueKind != JsonValueKind.String) return (null, "name must be a string");
            name = n.GetString()!;
            if (name.Length > MaxAccessoryName) return (null, $"name must be at most {MaxAccessoryName} characters");
        }
        return (new StudioAccessoryRequest(labels, name), null);
    }

    /// <summary>
    /// <c>GET /studio/pick-probe</c>'s query: exactly one aim — <c>x</c> and <c>y</c> (finite pixels; the viewport bound
    /// is checked on the framework thread), or <c>model</c> with optional <c>attribute</c> and <c>index</c> (≥ 0).
    /// </summary>
    internal static (StudioPickProbeRequest? Request, string? Error) ParsePickProbe(IReadOnlyDictionary<string, string> query)
    {
        if (query.Keys.FirstOrDefault(k => !PickProbeKeys.Contains(k, StringComparer.Ordinal)) is { } unknown)
            return (null, $"unknown query field {unknown}; give x and y, or model[, attribute][, index]");
        bool hasX = query.ContainsKey("x"), hasY = query.ContainsKey("y");
        bool modelForm = query.ContainsKey("model") || query.ContainsKey("attribute") || query.ContainsKey("index");
        if ((hasX || hasY) && modelForm) return (null, "give x and y, or model[, attribute][, index] — not both");
        if (hasX || hasY)
        {
            if (!hasX || !hasY) return (null, "x and y go together");
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var style = System.Globalization.NumberStyles.Float;
            if (!float.TryParse(query["x"], style, inv, out var x) || !float.TryParse(query["y"], style, inv, out var y)
                || !float.IsFinite(x) || !float.IsFinite(y) || x < 0 || y < 0)
                return (null, "x and y must be numbers, 0 or more, inside the game's viewport (pixels, top-left origin)");
            return (new StudioPickProbeRequest(new Vector2(x, y), null, null, null), null);
        }
        string? model = query.TryGetValue("model", out var m) && m.Length > 0 ? m : null;
        if (model == null)
            return (null, query.ContainsKey("attribute") || query.ContainsKey("index")
                ? "attribute and index need model" : "give x and y, or model");
        string? attribute = query.TryGetValue("attribute", out var a) ? a : null;
        if (attribute is { Length: 0 }) return (null, "attribute must not be empty");
        int? index = null;
        if (query.TryGetValue("index", out var it))
        {
            if (!int.TryParse(it, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var i))
                return (null, $"index must be a whole number from 0 to {int.MaxValue}");
            index = i;
        }
        return (new StudioPickProbeRequest(null, model, attribute, index), null);
    }

    /// <summary>A <c>studio-set</c> body; every field optional, at least one given. Fields outside <see cref="SetFields"/>
    /// are refused by the router before this.</summary>
    internal static (StudioSetRequest? Request, string? Error) ParseSet(JsonElement body)
    {
        string? tool = null, mode = null, view = null, part = null;
        bool? mirror = null, adjacent = null, moveSkin = null, freeze = null;
        float? falloffMm = null;
        bool unlockAll = false;
        var lockList = new List<string>();
        var unlockList = new List<string>();
        int given = 0;

        foreach (var p in body.EnumerateObject())
        {
            given++;
            switch (p.Name)
            {
                case "tool":
                    if (!OneOf(p.Value, out tool, "move", "rotate", "scale", "inflate", "deflate", "flow", "navigate"))
                        return (null, "tool must be move, rotate, scale, inflate, deflate, flow or navigate");
                    break;
                case "mode":
                    if (!OneOf(p.Value, out mode, "parts", "polygons", "all")) return (null, "mode must be parts, polygons or all");
                    break;
                case "view":
                    if (!OneOf(p.Value, out view, "character", "model")) return (null, "view must be character or model");
                    break;
                case "mirror":
                    if (!Bool(p.Value, out var m)) return (null, "mirror must be true or false");
                    mirror = m;
                    break;
                case "adjacent":
                    if (!Bool(p.Value, out var a)) return (null, "adjacent must be true or false");
                    adjacent = a;
                    break;
                case "falloffMm":
                    if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetDouble(out var f)
                        || !double.IsFinite(f) || f < PartsPanel.MinBrushMm || f > PartsPanel.MaxBrushMm)
                        return (null, $"falloffMm must be a number from {PartsPanel.MinBrushMm} to {PartsPanel.MaxBrushMm}");
                    falloffMm = (float)f;
                    break;
                case "moveSkin":
                    if (!Bool(p.Value, out var s)) return (null, "moveSkin must be true or false");
                    moveSkin = s;
                    break;
                case "unlockAll":
                    if (p.Value.ValueKind != JsonValueKind.True) return (null, "unlockAll must be true");
                    unlockAll = true;
                    break;
                case "lock":
                    if (!Labels(p.Value, lockList)) return (null, "lock must be a non-empty array of part labels");
                    break;
                case "unlock":
                    if (!Labels(p.Value, unlockList)) return (null, "unlock must be a non-empty array of part labels");
                    break;
                case "freeze":
                    if (!Bool(p.Value, out var fz)) return (null, "freeze must be true or false");
                    freeze = fz;
                    break;
                case "part":
                    if (p.Value.ValueKind != JsonValueKind.String || p.Value.GetString() is not { Length: > 0 } label)
                        return (null, "part must be a part label");
                    part = label;
                    break;
                default:
                    return (null, $"unknown field {p.Name}");
            }
        }
        if (given == 0) return (null, "give at least one of " + string.Join(", ", SetFields));
        if (lockList.Intersect(unlockList, StringComparer.Ordinal).FirstOrDefault() is { } both)
            return (null, $"{both} is in both lock and unlock");
        return (new StudioSetRequest(tool, mode, view, mirror, adjacent, moveSkin, unlockAll, lockList, unlockList, part, falloffMm, freeze), null);
    }

    /// <summary>
    /// The one name → tool map for <c>studio-set</c>: exactly the names <see cref="ParseSet"/> accepts, null for any other.
    /// A brush or Toggle parts never falls through to Move (a lock request under them is refused <c>wrong-tool</c>).
    /// </summary>
    internal static PartsPanel.Tool? HarnessTool(string name) => name switch
    {
        "move"     => PartsPanel.Tool.Move,
        "rotate"   => PartsPanel.Tool.Rotate,
        "scale"    => PartsPanel.Tool.Scale,
        "inflate"  => PartsPanel.Tool.Inflate,
        "deflate"  => PartsPanel.Tool.Deflate,
        "flow"     => PartsPanel.Tool.Flow,
        "navigate" => PartsPanel.Tool.Navigate,
        _          => null,
    };

    /// <summary>A <c>studio-drag</c> body: exactly one kind of drag, or <c>undo</c> alone.</summary>
    internal static (StudioDragRequest? Request, string? Error) ParseDrag(JsonElement body)
    {
        bool has(string name) => body.TryGetProperty(name, out _);
        foreach (var p in body.EnumerateObject())
            if (!DragFields.Contains(p.Name, StringComparer.Ordinal)) return (null, $"unknown field {p.Name}");

        int kinds = (has("offsetMm") ? 1 : 0) + (has("axis") || has("degrees") ? 1 : 0)
                  + (has("factor") || has("factors") ? 1 : 0) + (has("undo") ? 1 : 0);
        if (kinds == 0) return (null, "give offsetMm, axis and degrees, factor or factors, or undo");
        if (kinds > 1) return (null, "give one kind of drag: offsetMm, axis and degrees, factor or factors, or undo");

        if (body.TryGetProperty("undo", out var undo))
        {
            if (undo.ValueKind != JsonValueKind.True) return (null, "undo must be true");
            return (new StudioDragRequest("undo", default, default, 0f, default), null);
        }
        if (body.TryGetProperty("offsetMm", out var off))
        {
            if (!Vector(off, out var mm) || !Within(mm, 1000f)) return (null, "offsetMm must be [x, y, z], each within ±1000");
            return (new StudioDragRequest("move", mm / 1000f, default, 0f, default), null);
        }
        if (has("axis") || has("degrees"))
        {
            if (!body.TryGetProperty("axis", out var axisEl) || !body.TryGetProperty("degrees", out var degEl))
                return (null, "axis and degrees go together");
            Vector3 axis;
            if (axisEl.ValueKind == JsonValueKind.String)
            {
                axis = axisEl.GetString() switch { "x" => Vector3.UnitX, "y" => Vector3.UnitY, "z" => Vector3.UnitZ, _ => default };
                if (axis == default) return (null, "axis must be \"x\", \"y\", \"z\" or [x, y, z]");
            }
            else if (!Vector(axisEl, out axis) || axis.LengthSquared() < 1e-12f || !float.IsFinite(axis.LengthSquared()))
                return (null, "axis must be \"x\", \"y\", \"z\" or a non-zero [x, y, z]");
            if (!Number(degEl, out var degrees) || MathF.Abs(degrees) > 360f) return (null, "degrees must be a number within ±360");
            return (new StudioDragRequest("rotate", default, Vector3.Normalize(axis), degrees, default), null);
        }
        if (has("factor") && has("factors")) return (null, "give factor or factors, not both");
        Vector3 factors;
        if (body.TryGetProperty("factor", out var f))
        {
            if (!Number(f, out var one) || one < 0.1f || one > 10f) return (null, "factor must be a number from 0.1 to 10");
            factors = new Vector3(one);
        }
        else if (!Vector(body.GetProperty("factors"), out factors)
                 || factors.X < 0.1f || factors.Y < 0.1f || factors.Z < 0.1f || factors.X > 10f || factors.Y > 10f || factors.Z > 10f)
            return (null, "factors must be [x, y, z], each from 0.1 to 10");
        return (new StudioDragRequest("scale", default, default, 0f, factors), null);
    }

    /// <summary>The most points in one stroke, and vertices in one read.</summary>
    internal const int MaxCombPoints = 256;

    /// <summary>
    /// A <c>studio-comb</c> body: <c>points</c> in the model with <c>toViewer</c>, <c>screen</c> pixels, or <c>fromUv</c>
    /// alone. A stroke needs <c>radiusMm</c> and <c>strength</c>; combing needs two points, <c>smooth</c> one.
    /// </summary>
    internal static (StudioCombRequest? Request, string? Error) ParseComb(JsonElement body)
    {
        bool has(string name) => body.TryGetProperty(name, out _);
        foreach (var p in body.EnumerateObject())
            if (!CombFields.Contains(p.Name, StringComparer.Ordinal)) return (null, $"unknown field {p.Name}");
        if ((has("points") ? 1 : 0) + (has("screen") ? 1 : 0) + (has("fromUv") ? 1 : 0) != 1)
            return (null, "give exactly one of points, screen or fromUv");
        if (body.TryGetProperty("fromUv", out var uv))
        {
            if (uv.ValueKind != JsonValueKind.True) return (null, "fromUv must be true");
            if (body.EnumerateObject().Count() > 1) return (null, "fromUv takes no other field");
            return (new StudioCombRequest("uv", [], [], 0f, 0f, default, false), null);
        }

        bool smooth = false;
        if (body.TryGetProperty("smooth", out var s) && !Bool(s, out smooth)) return (null, "smooth must be true or false");
        if (!body.TryGetProperty("radiusMm", out var r) || !Number(r, out var radius)
            || radius < PartsPanel.MinBrushMm || radius > PartsPanel.MaxBrushMm)
            return (null, $"radiusMm must be a number from {PartsPanel.MinBrushMm} to {PartsPanel.MaxBrushMm}");
        if (!body.TryGetProperty("strength", out var st) || !Number(st, out var strength) || strength < 1f || strength > 100f)
            return (null, "strength must be a number from 1 to 100");

        int least = smooth ? 1 : 2;
        bool onScreen = body.TryGetProperty("screen", out var list);
        if (!onScreen) list = body.GetProperty("points");
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() < least || list.GetArrayLength() > MaxCombPoints)
            return (null, $"give {least} to {MaxCombPoints} points");
        if (onScreen)
        {
            if (has("toViewer")) return (null, "toViewer goes with points, not screen");
            var pixels = new List<Vector2>();
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != 2 || !Number(item[0], out var x)
                    || !Number(item[1], out var y) || x < 0f || y < 0f)
                    return (null, "each screen point must be [x, y], 0 or more (viewport pixels, top-left origin)");
                pixels.Add(new Vector2(x, y));
            }
            return (new StudioCombRequest("screen", [], pixels, radius, strength, default, smooth), null);
        }

        var points = new List<Vector3>();
        foreach (var item in list.EnumerateArray())
        {
            if (!Vector(item, out var at) || !Within(at, 10f)) return (null, "each point must be [x, y, z] in metres, each within ±10");
            points.Add(at);
        }
        if (!body.TryGetProperty("toViewer", out var v) || !Vector(v, out var eye) || !Within(eye, 1000f) || eye.LengthSquared() < 1e-12f)
            return (null, "toViewer must be a non-zero [x, y, z]");
        return (new StudioCombRequest("points", points, [], radius, strength, Vector3.Normalize(eye), smooth), null);
    }

    /// <summary><c>GET /studio/flow</c>'s query: <c>part</c>, and <c>count</c> (64 by default).</summary>
    internal static (StudioFlowRequest? Request, string? Error) ParseFlow(IReadOnlyDictionary<string, string> query)
    {
        if (query.Keys.FirstOrDefault(k => !FlowKeys.Contains(k, StringComparer.Ordinal)) is { } unknown)
            return (null, $"unknown query field {unknown}; give part[, count]");
        if (!query.TryGetValue("part", out var part) || part.Length == 0) return (null, "part is required");
        int count = 64;
        if (query.TryGetValue("count", out var c)
            && (!int.TryParse(c, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out count)
                || count < 1 || count > MaxCombPoints))
            return (null, $"count must be a whole number from 1 to {MaxCombPoints}");
        return (new StudioFlowRequest(part, count), null);
    }

    /// <summary>A flat view from <paramref name="toViewer"/>, two pixels to the millimetre: how a stroke given in the model
    /// reaches the tool's own combing, which measures its direction in pixels.</summary>
    internal static (Func<Vector3, Vector2> Pixel, Func<Vector2, (Vector3 Origin, Vector3 Dir)?> Ray) FlatView(Vector3 toViewer)
    {
        const float scale = 2000f;
        var n = Vector3.Normalize(toViewer);
        var x = Vector3.Normalize(Vector3.Cross(MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, n));
        var y = Vector3.Cross(n, x);
        return (p => new Vector2(Vector3.Dot(p, x), Vector3.Dot(p, y)) * scale,
                px => (x * (px.X / scale) + y * (px.Y / scale) + n * 10f, -n));
    }

    /// <summary>The rotation between two bone transforms, in degrees; 0 where either can't be taken apart.</summary>
    internal static float TurnDegrees(Matrix4x4 a, Matrix4x4 b)
        => Matrix4x4.Decompose(a, out _, out var p, out _) && Matrix4x4.Decompose(b, out _, out var q, out _)
            ? 2f * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(p, q)), 0f, 1f)) * 180f / MathF.PI : 0f;

    /// <summary>At most <paramref name="count"/> of <paramref name="all"/>, evenly spaced.</summary>
    internal static IEnumerable<int> Spread(IReadOnlyList<int> all, int count)
        => all.Count <= count ? all : Enumerable.Range(0, count).Select(i => all[(int)((long)i * all.Count / count)]);

    /// <summary>The model-space matrix of a Rotate or Scale drag about <paramref name="pivot"/>: the gizmos' own builders.</summary>
    internal static Matrix4x4 DragTransform(StudioDragRequest drag, Vector3 pivot)
        => drag.Kind == "rotate"
            ? RotateGizmo.About(pivot, drag.Axis, drag.Degrees * MathF.PI / 180f)
            : PartScaleDrag.Build(pivot, drag.Factors);

    /// <summary>
    /// The model a request names, among the Studio's list (file, game path): by file or game path, either slash, any
    /// case. A game path two files share is ambiguous; give the file.
    /// </summary>
    internal static (int Index, string? Error) MatchModel(IReadOnlyList<(string File, string GamePath)> models, string wanted)
    {
        static string Norm(string s) => s.Replace('\\', '/').Trim('/');
        string w = Norm(wanted);
        for (int i = 0; i < models.Count; i++)
            if (string.Equals(Norm(models[i].File), w, StringComparison.OrdinalIgnoreCase)) return (i, null);
        var byPath = Enumerable.Range(0, models.Count)
            .Where(i => string.Equals(Norm(models[i].GamePath), w, StringComparison.OrdinalIgnoreCase)).ToList();
        return byPath.Count switch
        {
            1 => (byPath[0], null),
            0 => (-1, "model-not-in-mod"),
            _ => (-1, "model-ambiguous"),
        };
    }

    // ── put back ────────────────────────────────────────────────────────────

    /// <summary>What put-back finds, gathered in the same framework call that acts on it.</summary>
    /// <param name="Patched">Every file the mod's Studio record lists now, with its SHA-256 now (null: unreadable).</param>
    /// <param name="Saved">The files the session's saves wrote, with the hash each had after the harness's last save.</param>
    /// <param name="ModelIsHarness">The panel still has the session's model open.</param>
    internal sealed record StudioFacts(IReadOnlyDictionary<string, string?> Patched, IReadOnlyDictionary<string, string> Saved,
                                       bool ModelIsHarness, int EditVersionNow, int EditVersionLast, bool SaveOwed,
                                       bool DragOpen, bool ApplyingSizes);

    /// <summary>The put-back plan.</summary>
    /// <param name="Files">revert / changed / none.</param>
    /// <param name="Panel">restore (close the model, restore the snapshot) / changed (leave the panel as it is).</param>
    /// <param name="ReloadByName">After a revert, reload the session mod by name only: the panel shows something else.</param>
    internal sealed record StudioPlan(string Files, string Panel, string? Code, bool ReloadByName);

    /// <summary>
    /// Revert only what is provably the harness's: every patched file one it saved and still hashing as it wrote it, and
    /// — while the panel shows the harness's model — that model untouched since its last drag, nothing owed or open.
    /// Anything else is reported <c>changed</c>, and neither reverted nor closed.
    /// </summary>
    internal static StudioPlan PlanPutBack(StudioFacts f)
    {
        string? fileCode = null;
        if (f.ApplyingSizes) fileCode = "applying-sizes";
        else if (f.Patched.Keys.FirstOrDefault(p => !f.Saved.ContainsKey(p)) != null) fileCode = "not-harness-saved";
        else if (f.Patched.Any(p => p.Value == null || !string.Equals(p.Value, f.Saved[p.Key], StringComparison.OrdinalIgnoreCase)))
            fileCode = "hash-changed";

        if (!f.ModelIsHarness)
        {
            // The user has opened something else: the panel is theirs; the files are judged on their own.
            if (fileCode != null) return new StudioPlan("changed", "changed", fileCode, false);
            return f.Patched.Count == 0 ? new StudioPlan("none", "changed", null, false)
                                        : new StudioPlan("revert", "changed", null, true);
        }

        string? modelCode = f.DragOpen ? "drag-open"
                          : f.SaveOwed ? "save-owed"
                          : f.EditVersionNow != f.EditVersionLast ? "model-edited"
                          : null;
        if (fileCode != null || modelCode != null)
            return new StudioPlan("changed", "changed", fileCode ?? modelCode, false);
        return new StudioPlan(f.Patched.Count == 0 ? "none" : "revert", "restore", null, false);
    }

    // ── json helpers ────────────────────────────────────────────────────────

    private static bool OneOf(JsonElement v, out string? value, params string[] allowed)
    {
        value = v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return value != null && allowed.Contains(value, StringComparer.Ordinal);
    }

    private static bool Bool(JsonElement v, out bool value)
    {
        value = v.ValueKind == JsonValueKind.True;
        return v.ValueKind is JsonValueKind.True or JsonValueKind.False;
    }

    private static bool Number(JsonElement v, out float value)
    {
        value = 0f;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out var d) || !double.IsFinite(d)) return false;
        value = (float)d;
        return float.IsFinite(value);
    }

    private static bool Vector(JsonElement v, out Vector3 value)
    {
        value = default;
        if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != 3) return false;
        var xyz = new float[3];
        int i = 0;
        foreach (var item in v.EnumerateArray())
            if (!Number(item, out xyz[i++])) return false;
        value = new Vector3(xyz[0], xyz[1], xyz[2]);
        return true;
    }

    private static bool Within(Vector3 v, float limit) => MathF.Abs(v.X) <= limit && MathF.Abs(v.Y) <= limit && MathF.Abs(v.Z) <= limit;

    private static bool Labels(JsonElement v, List<string> into)
    {
        if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() == 0) return false;
        foreach (var item in v.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: > 0 } label) return false;
            into.Add(label);
        }
        return true;
    }
}
