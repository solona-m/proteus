using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The Studio panel's side of the test harness, read from the source (it needs Dalamud): the routes run the code each
/// control runs, never a second path, make no ImGui call between frames, and put back only what is the harness's.
/// </summary>
public class PartsPanelHarnessTests
{
    private static string Gui([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus", "Gui");

    private static string Main() => File.ReadAllText(Path.Combine(Gui(), "PartsPanel.cs"))
                                     + "\n" + File.ReadAllText(Path.Combine(Gui(), "PartsPanel.MoveAll.cs"));

    private static string Harness() => File.ReadAllText(Path.Combine(Gui(), "PartsPanel.Harness.cs"));

    private static string Method(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        int open = source.IndexOf('{', at), depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[open..(i + 1)];
        }
        Assert.Fail($"unbalanced {signature}");
        return "";
    }

    private static int Index(string text, string what)
    {
        int at = text.IndexOf(what, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {what}");
        return at;
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-13")]
    [Trait("Plan", "EDGE-move-all-parts-25")]
    public void SetUsesTheControlsCode()
    {
        var set = Method(Harness(), "StudioSetOutcome IStudioHarness.Set(");
        foreach (var call in new[] { "SwitchTool(", "SwitchMoveSelect(", "SwitchView(", "SetMoveSkin(", "UnlockAll()", "ToggleLock(", "SelectMovePart(",
                                     "SkinMovePolicy.LockAllowed(" })
            Assert.Contains(call, set);
        var src = Main();
        Assert.Contains("if (clicked) SwitchTool(value);", Method(src, "private void DrawToolPicker()"));
        foreach (var mode in new[] { "Parts", "Polygons", "All" })
            Assert.Contains($"SwitchMoveSelect(MoveSelectMode.{mode});", Method(src, "private void DrawMove()"));
        Assert.Contains("SwitchView(modelView)", src);
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-14")]
    [Trait("Plan", "EDGE-move-all-parts-22")]
    public void DragUsesTheGizmoPath()
    {
        var src = Main();
        var pump = Method(src, "private void PumpMove()");
        Assert.Contains("BeginPartDrag(", pump);
        Assert.Contains("PlacePartDrag(", pump);
        var begin = Method(src, "private bool BeginPartDrag(Vector3 dragPivot)");
        Assert.Contains("BeginMove(seeds, AdjacentNow,", begin);
        Assert.Contains("mirror: mirror)", begin);
        Assert.Contains("MoveAllNothingFree", begin);

        var drag = Method(Harness(), "StudioDragOutcome IStudioHarness.Drag(");
        int pivot = Index(drag, "MovePivot()"), b = Index(drag, "BeginPartDrag(pivot)"), p = Index(drag, "PlacePartDrag(");
        int finish = Index(drag, "FinishMove();"), flush = Index(drag, "FlushPending();");
        Assert.True(pivot < b && b < p && p < finish && finish < flush);
        Assert.Contains("HarnessStudio.DragTransform(", drag);
        Assert.Contains("vol.Undo(); AfterBrushEdit(); SaveBrush();", drag);
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-10")]
    public void Comb_uses_the_tools_own_code_and_records_files_for_put_back()
    {
        var src = File.ReadAllText(Path.Combine(Gui(), "PartsPanel.Harness.Flow.cs"));
        Assert.DoesNotContain("ImGui.", src);
        var comb = Method(src, "StudioCombOutcome IStudioHarness.Comb(");
        int touched = Index(comb, "Touched(session, root)");
        foreach (var act in new[] { "FlowFromUv(vol)", "CombStroke(vol, stroke, request)", "EndBrushStroke(vol);", "FlushPending();" })
            Assert.True(touched < Index(comb, act), act);
        Assert.Contains("liveBrush.AimStroke(request.Screen)", comb);
        Assert.Contains("SessionFiles(root, files, session)", comb);
        // A failed save is taken back at once, never left owed.
        Assert.True(Index(comb, "bool saved = brushChangedAt < 0;") < Index(comb, "vol.Undo();"));
        var stroke = Method(src, "private int CombStroke(");
        Assert.Contains("CombAlong(vol, p.Pixel, p.Cursor, p.ToViewer, p.RayAtHit, request.Smooth)", stroke);
        Assert.Contains("(flowRadiusMm, flowStrengthPercent) = (radius, strength);", stroke);   // the user's own, put back
        // The stroke on the character is aimed by the brush's own hit test.
        var aim = Method(File.ReadAllText(Path.Combine(Gui(), "LiveBrush.Harness.Flow.cs")), "AimStroke(IReadOnlyList<Vector2> points)");
        Assert.Contains("TargetHitOn(m, world, rule, origin, dir, hiddenTriangle)", aim);
        Assert.Contains("AimAt(m, h, projection.CameraPosition)", aim);
        Assert.Contains("[\"flow\"] = FlowView()", Harness());
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-17")]
    public void Shine_runs_the_tools_own_job_and_records_its_files()
    {
        var src = File.ReadAllText(Path.Combine(Gui(), "PartsPanel.Harness.Flow.cs"));
        var start = Method(src, "StudioShineStart IStudioHarness.StartShine(");
        Assert.True(Index(start, "Touched(session, root)") < Index(start, "StartShine(percent)"));
        Assert.DoesNotContain("SetShine(", src);
        // Recorded when the job ends, not when someone asks: a route that gave up waiting leaves nothing unrecorded.
        var done = Method(src, "partial void ShineDone(");
        Assert.Contains("SessionFiles(job.Root, started.Before, started.Session)", done);
        Assert.Contains("started.Session.Record(files, started.Session.EditVersion);", done);
        // The comb and the read wait for the directions.
        foreach (var route in new[] { "StudioCombOutcome IStudioHarness.Comb(", "StudioFlowOutcome IStudioHarness.Flow(" })
        {
            var method = Method(src, route);
            Assert.True(Index(method, "if (FlowReading") < Index(method, "!vol.FlowReady"));
        }

        // Textures are hashed afresh only at put-back, which waits for a running job.
        var h = Harness();
        Assert.Contains("if (atPutBack) harnessTextureHashes.Clear();", Method(h, "StudioFacts HarnessFacts("));
        Assert.Contains("ApplyingSizes: applySizesTask != null || shineJob != null", h);
        Assert.Single(Regex.Matches(h, @"HarnessFacts\(session, root, atPutBack: true\)"));
        Assert.Contains("HarnessFacts(session, root, atPutBack: true)", Method(h, "StudioPutBack IStudioHarness.EndSession("));
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-15")]
    [Trait("Plan", "EDGE-move-all-parts-36")]
    [Trait("Plan", "EDGE-move-all-parts-39")]
    public void EndSessionNeverSaves()
    {
        var h = Harness();
        var end = Method(h, "StudioPutBack IStudioHarness.EndSession(");
        // Gathered, planned and acted on in this one call.
        Assert.True(Index(end, "HarnessFacts(session, root, atPutBack: true)") < Index(end, "HarnessStudio.PlanPutBack("));
        Assert.Contains("ReloadAfterRevert(session.ModDir, root, plan.ReloadByName)", end);
        Assert.True(Index(end, "HarnessStudio.PlanPutBack(") < Index(end, "MeshVolumeService.Revert("));
        Assert.Contains("if (plan.Files == \"changed\")", end);
        Assert.Contains("if (plan.Panel == \"restore\") CloseModelWithoutSaving();", end);
        // Re-read after the revert: a success alone is never trusted.
        Assert.True(Index(end, "MeshVolumeService.Revert(") < Index(end, "var still = RecordFiles(root)"));
        Assert.Contains("\"still-patched\"", end);
        Assert.Contains("\"blocked:\" + later", end);
        // #146: ranked over every file of the session, an in-turns partner first.
        Assert.Contains("ModelBackupOrder.FirstBlocker(root, MeshVolumeService.BackupSubdir, patched.Keys)", end);
        var reload = Method(h, "private void ReloadAfterRevert(");
        // The panel's own refresh (which reselects its model) only when it holds nothing of the user's.
        Assert.True(Index(reload, "if (!byNameOnly && showsMod)") < Index(reload, "AfterModChange(root)"));
        Assert.Contains("penumbra.ReloadModDirectory(sessionMod)", reload);
        Assert.Contains("compositor.RedrawForChangedModel(", reload);

        var close = Method(h, "private void CloseModelWithoutSaving()");
        Assert.StartsWith("{\n        brushChangedAt = -1;", close.Replace("\r\n", "\n"));
        Assert.DoesNotContain("SaveBrush", close);
        Assert.DoesNotContain("FlushPending", close);

        var restore = Method(h, "private void RestoreSnapshot(");
        foreach (var call in new[] { "SwitchTool(snap.Tool)", "SwitchMoveSelect(snap.Mode)", "SwitchView(snap.ModelView)", "snap.Mirror", "snap.Adjacent",
                                     "SetMoveSkin(snap.MoveSkin)", "lockedParts[snap.LockKey]" })
            Assert.Contains(call, restore);
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-15")]
    [Trait("Plan", "EDGE-move-all-parts-21")]
    [Trait("Plan", "EDGE-move-all-parts-32")]
    public void SetAndDragActOnlyFromWhereTheHarnessLeftTheModel()
    {
        var h = Harness();
        foreach (var sig in new[] { "StudioSetOutcome IStudioHarness.Set(", "StudioDragOutcome IStudioHarness.Drag(" })
        {
            var body = Method(h, sig);
            int touched = Index(body, "Touched(session, root)");
            foreach (var act in new[] { "SwitchTool(", "SwitchView(", "ToggleLock(", "BeginPartDrag(", "vol.Undo()" })
                if (body.Contains(act, StringComparison.Ordinal)) Assert.True(touched < Index(body, act), $"{sig}: {act}");
        }
        // Touched is put-back's own judgement, so a drag that may go ahead is one put-back may revert.
        Assert.Contains("=> TestHarness.HarnessStudio.PlanPutBack(HarnessFacts(session, root)) is { Files: \"changed\" } plan ? plan.Code : null;", h);
        // Locks only under a part tool: Body size's holds are another set, which put-back does not keep.
        Assert.Contains("!IsPartTool(toolAfter)", Method(h, "StudioSetOutcome IStudioHarness.Set("));
        // A failed save is taken back at once, never left owed.
        var drag = Method(h, "StudioDragOutcome IStudioHarness.Drag(");
        int failed = Index(drag, "bool failed = brushChangedAt >= 0;");
        Assert.True(failed < drag.IndexOf("vol.Undo();", failed, StringComparison.Ordinal));
        Assert.True(failed < drag.IndexOf("brushChangedAt = -1;", failed, StringComparison.Ordinal));
        // An undo whose save failed is not left owed either.
        Assert.Contains("if (brushChangedAt >= 0) brushChangedAt = -1;", drag);
        // A refused drag records nothing.
        var changes = File.ReadAllText(Path.Combine(Gui(), "..", "TestHarness", "HarnessChanges.cs"));
        var studioDrag = Method(changes, "public ChangeResult StudioDrag(");
        Assert.True(Index(studioDrag, "if (o.Refused is { } r) return") < Index(studioDrag, "studio!.Record("));
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-11")]
    public void StudioViewAfterQaFixes()
    {
        // Found in game (build 1439): once put-back closed the model, /studio showed its edit; undo answered no pivot.
        var h = Harness();
        Assert.Contains("followReady = (parts != null ? volume : null)?.FollowReady == true", h);
        Assert.Contains("[\"edit\"] = parts != null && volume is { } v", h);
        Assert.Contains("return Done(\"undo\", was, PartTool ? MovePivot() : null, root, before, session);", h);
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-15")]
    public void NoImGuiBetweenFrames()
    {
        var src = Main();
        foreach (var sig in new[] { "private bool BeginPartDrag(Vector3 dragPivot)", "private void PlacePartDrag(", "private void SwitchTool(Tool value)",
                                    "private void SwitchMoveSelect(MoveSelectMode value)", "private void SwitchView(bool modelView)" })
            Assert.DoesNotContain("ImGui.", Method(src, sig));
        Assert.DoesNotContain("ImGui.", Harness());
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-15")]
    [Trait("Plan", "EDGE-move-all-parts-38")]
    public void SwitchToolKeepsGuard_OpenAlwaysSelects()
    {
        Assert.StartsWith("{\n        if (tool == value) return;", Method(Main(), "private void SwitchTool(Tool value)").Replace("\r\n", "\n"));
        var open = Method(Harness(), "StudioOpenOutcome IStudioHarness.Open(");
        Assert.True(Index(open, "SelectMod(modDir)") < Index(open, "SelectModel(at)"));
        Assert.True(Index(open, "SelectModel(at)") < Index(open, "return new StudioOpenOutcome(null"));
    }

    [Fact]
    [Trait("Plan", "EDGE-move-all-parts-18")]
    [Trait("Plan", "EDGE-move-all-parts-19")]
    public void OpenRefusesSavedEdits_AndNeverFlushes()
    {
        var open = Method(Harness(), "StudioOpenOutcome IStudioHarness.Open(");
        Assert.True(Index(open, "\"studio-busy\"") < Index(open, "SelectMod(modDir)"));
        Assert.True(Index(open, "MeshVolumeService.PatchedCount(root) > 0") < Index(open, "SelectMod(modDir)"));
        Assert.DoesNotContain("FlushPending", open);
        Assert.DoesNotContain("FinishMove", open);
    }

    [Fact]
    [Trait("Plan", "EDGE-move-all-parts-31")]
    [Trait("Plan", "EDGE-move-all-parts-33")]
    public void EveryMemberSyncs_AndShowOpensTheStudioTab()
    {
        var h = Harness();
        var sync = Method(h, "private void HarnessSync()");
        Assert.Contains("UpdateSkinMoves();", sync);
        Assert.Contains("if (tool == Tool.Flow) EnsureFlow();", sync);
        foreach (var sig in new[] { "public bool IsOpen(", "public IReadOnlyDictionary<string, object?> View()", "StudioOpenOutcome IStudioHarness.Open(",
                                    "StudioSetOutcome IStudioHarness.Set(", "StudioDragOutcome IStudioHarness.Drag(", "StudioPutBack IStudioHarness.EndSession(" })
            Assert.StartsWith("{\n        HarnessSync();", Method(h, sig).Replace("\r\n", "\n"));
        Assert.Contains("harnessShowWindow?.Invoke();", Method(h, "StudioOpenOutcome IStudioHarness.Open("));
        Assert.Contains("if (session.WindowOpened && plan.Panel == \"restore\") harnessCloseWindow?.Invoke();",
                        Method(h, "StudioPutBack IStudioHarness.EndSession("));
        var window = File.ReadAllText(Path.Combine(Gui(), "StatusWindow.cs"));
        Assert.Contains("_forceStudioTab = true;", Method(window, "internal void OpenToStudio()"));
        Assert.Contains("Show(forceExpand: true);", Method(window, "internal void OpenToStudio()"));
        Assert.Contains("_forceStudioTab ? ImGuiTabItemFlags.SetSelected", window);
    }

    [Fact]
    [Trait("Plan", "AC-move-all-parts-16")]
    public void HarnessPartialIsCompiledOut()
    {
        var harness = Directory.GetFiles(Gui(), "*.Harness*.cs");
        Assert.Contains(harness, f => f.EndsWith("PartsPanel.Harness.cs", StringComparison.Ordinal));
        foreach (var file in harness)
        {
            // One block around the whole file: nothing before it, after it, or in an #else.
            var h = File.ReadAllText(file).Replace("\r\n", "\n").Trim();
            Assert.StartsWith("#if PROTEUS_TEST_HARNESS\n", h);
            Assert.EndsWith("\n#endif", h);
            Assert.Single(Regex.Matches(h, @"(?m)^\s*#\s*(if|elif|else|endif)\b.*$").Where(m => m.Value.Contains("#endif")));
            Assert.DoesNotMatch(@"(?m)^\s*#\s*(elif|else)\b", h);
        }
        foreach (var file in Directory.GetFiles(Gui(), "*.cs").Except(harness))
            Assert.DoesNotContain("IStudioHarness", File.ReadAllText(file));
    }
}
