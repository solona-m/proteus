using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Penumbra.Api.Enums;
using Proteus.Gui;
using Proteus.Localization;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The Studio's side of the cleanup of switches deleted in Penumbra. Its pure helpers are tested as truth tables; the
/// panel cannot be built in a test, so its wiring is pinned by reading the source, as
/// <see cref="AutoRefitPreviewWiringTests"/> does. Textual on purpose: change these with the code.
/// </summary>
public class PartsPanelReconcileTests
{
    private static string Gui([CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus", "Gui");

    private static string Src(string file) => File.ReadAllText(Path.Combine(Gui(), file));

    private static string PluginSrc([CallerFilePath] string here = "")
        => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus", "Plugin.cs"));

    private static string Panel() => Src("PartsPanel.cs");
    private static string Reconcile() => Src("PartsPanel.Reconcile.cs");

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

    private static int At(string body, string what)
    {
        int i = body.IndexOf(what, StringComparison.Ordinal);
        Assert.True(i >= 0, $"no {what}");
        return i;
    }

    private static SavedEdit Save(long length, int second)
        => new("Mod", "m.mdl", "C:/m.mdl", length, new DateTime(2026, 12, 16, 10, 0, second, DateTimeKind.Utc));

    // ── truth tables ─────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-11")]
    [Trait("Plan", "EDGE-ghost-part-switches-29")]
    [Trait("Plan", "EDGE-hair-flow-brush-45")]
    public void ReconcileMayRun_and_JobsBlock_truth_tables()
    {
        Assert.False(PartsPanel.JobsBlock(false, false, false, false, false));
        Assert.True(PartsPanel.JobsBlock(true, false, false, false, false));
        Assert.True(PartsPanel.JobsBlock(false, true, false, false, false));
        Assert.True(PartsPanel.JobsBlock(false, false, true, false, false));
        Assert.True(PartsPanel.JobsBlock(false, false, false, true, false));
        Assert.True(PartsPanel.JobsBlock(false, false, false, false, true));

        Assert.True(PartsPanel.ReconcileMayRun(true, false, false, false, false, false));
        Assert.False(PartsPanel.ReconcileMayRun(false, false, false, false, false, false));   // no mod open
        Assert.False(PartsPanel.ReconcileMayRun(true, true, false, false, false, false));    // legacy folder
        Assert.False(PartsPanel.ReconcileMayRun(true, false, true, false, false, false));    // game's own gear open
        Assert.False(PartsPanel.ReconcileMayRun(true, false, false, true, false, false));    // copy still registering
        Assert.False(PartsPanel.ReconcileMayRun(true, false, false, false, true, false));    // a job running
        Assert.False(PartsPanel.ReconcileMayRun(true, false, false, false, false, true));    // harness session holds it
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-9")]
    [Trait("Plan", "EDGE-ghost-part-switches-31")]
    [Trait("Plan", "EDGE-ghost-part-switches-32")]
    [Trait("Plan", "EDGE-ghost-part-switches-39")]
    [Trait("Plan", "EDGE-ghost-part-switches-45")]
    public void ShouldReopen_truth_table()
    {
        var was = Save(100, 1);
        // The pass wrote the open file: always reopened, content or not, automatic or not.
        foreach (bool content in new[] { false, true })
            foreach (bool user in new[] { false, true })
                Assert.True(PartsPanel.ShouldReopen(true, content, user, was, was));

        // An automatic pass never reopens an imported piece for a change it did not make.
        Assert.False(PartsPanel.ShouldReopen(false, true, false, was, was));
        Assert.False(PartsPanel.ShouldReopen(false, true, false, was, Save(200, 1)));
        // The Refresh button does, when its file changed.
        Assert.True(PartsPanel.ShouldReopen(false, true, true, was, Save(200, 1)));

        Assert.False(PartsPanel.ShouldReopen(false, false, false, was, Save(100, 1)));
        Assert.True(PartsPanel.ShouldReopen(false, false, false, was, Save(101, 1)));
        Assert.True(PartsPanel.ShouldReopen(false, false, false, was, Save(100, 2)));
        Assert.False(PartsPanel.ShouldReopen(false, false, false, null, Save(100, 2)));
        Assert.False(PartsPanel.ShouldReopen(false, false, true, was, null));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-9")]
    [Trait("Plan", "AC-ghost-part-switches-8")]
    public void ReconciledStatus_names_cleared_switches_and_picks_the_Shown_or_Hidden_blocked_line()
    {
        var ps = Strings.Parts;
        var cleared = new MeshToggleService.ReconcileOutcome(true, ["Bow", "Belt"], ["items/top.mdl"], [], true, []);
        Assert.Equal(string.Format(ps.ReconciledFmt, 2, "Bow, Belt"), PartsPanel.ReconciledStatus(cleared));

        var shown = new MeshToggleService.ReconcileOutcome(true, ["Bow"], [],
            [new MeshToggleService.Blocked("items/top.mdl", "the brush", true)], true, []);
        var shownText = PartsPanel.ReconciledStatus(shown);
        Assert.Contains(string.Format(ps.ReconcileBlockedShownFmt, "the brush", "items/top.mdl"), shownText);
        Assert.DoesNotContain(string.Format(ps.ReconcileBlockedHiddenFmt, "the brush", "items/top.mdl"), shownText);

        var hidden = new MeshToggleService.ReconcileOutcome(true, [], [],
            [new MeshToggleService.Blocked("items/top.mdl", "the brush", false)], false, []);
        Assert.Equal(string.Format(ps.ReconcileBlockedHiddenFmt, "the brush", "items/top.mdl"),
                     PartsPanel.ReconciledStatus(hidden));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-33")]
    public void ExistingLines_skips_items_without_switches_and_ShowsUndo_while_files_remain()
    {
        var empty = new MeshToggleItem { GroupName = "Top", Files = ["items/top.mdl"] };
        var live = new MeshToggleItem { GroupName = "Legs", Files = ["items/legs.mdl"] };
        live.Toggles["Belt"] = "b";
        var record = new MeshToggleRecord { Items = [empty, live] };

        Assert.Equal(["Legs: Belt"], PartsPanel.ExistingLines(record));
        Assert.True(PartsPanel.ShowsUndo(record));

        var onlyFiles = new MeshToggleRecord { Items = [empty] };
        Assert.Empty(PartsPanel.ExistingLines(onlyFiles));
        Assert.True(PartsPanel.ShowsUndo(onlyFiles));

        Assert.False(PartsPanel.ShowsUndo(null));
        Assert.False(PartsPanel.ShowsUndo(new MeshToggleRecord { Items = [new MeshToggleItem { GroupName = "X" }] }));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-30")]
    public void Only_Penumbras_edited_event_is_noted()
    {
        Assert.True(PartsPanel.IsReconcileEvent(ModSettingChange.Edited));
        foreach (var other in Enum.GetValues<ModSettingChange>().Where(c => c != ModSettingChange.Edited))
            Assert.False(PartsPanel.IsReconcileEvent(other));
    }

    // ── source pins ──────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-11")]
    [Trait("Plan", "EDGE-ghost-part-switches-29")]
    public void The_pass_is_gated_by_jobs_vanilla_copies_and_the_harness_hold()
    {
        var src = Reconcile();
        int prop = At(src, "private bool JobsRunning");
        var jobs = src[prop..src.IndexOf(';', prop)];   // expression-bodied
        foreach (var input in new[] { "applySizesTask != null", "matcapJob != null", "accessoryJob != null",
                                      "refitMods.IsPendingFor(modDir)" })
            Assert.Contains(input, jobs);

        var pass = Method(src, "private ReconcilePass RunReconcilePass(");
        foreach (var input in new[] { "modIsLegacy", "vanilla != null", "copyAwaitingEnable", "JobsRunning", "harnessHeldMod" })
            Assert.Contains(input, pass);
        // Kept owed, so it runs once the job or session is over.
        Assert.Contains("if (!mayRun) { reconcilePending = true; return new ReconcilePass(\"held-back\", heldBy", pass);

        var harness = Src("PartsPanel.Harness.cs");
        var open = Method(harness, "StudioOpenOutcome IStudioHarness.Open(");
        Assert.True(At(open, "harnessHeldMod = modDir;") > At(open, "SelectMod(modDir);"));
        var end = Method(harness, "StudioPutBack IStudioHarness.EndSession(");
        // Let go only when the session is not kept after a failed put-back.
        Assert.Contains("if (!keep) harnessHeldMod = null;", end);
        Assert.Equal(1, end.Split("harnessHeldMod = null").Length - 1);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-11")]
    [Trait("Plan", "EDGE-ghost-part-switches-40")]
    public void Write_waits_for_a_running_job_before_saving_anything()
    {
        var commit = Method(Panel(), "private void Commit()");
        int busy = At(commit, "if (JobsRunning)");
        Assert.True(busy < At(commit, "FlushPending()"));
        var block = commit[busy..commit.IndexOf('}', busy)];
        Assert.Contains("writeError = ps.WriteBusy;", block);
        Assert.Contains("return;", block);
        Assert.DoesNotContain("pending.Clear", block);
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-41")]
    [Trait("Plan", "EDGE-ghost-part-switches-43")]
    public void The_pass_checks_cheaply_first_and_saves_the_brush_only_for_its_own_file()
    {
        var pass = Method(Reconcile(), "private ReconcilePass RunReconcilePass(");
        // The gate is in memory and comes first: a pass held back reads nothing from disk.
        int may = At(pass, "if (!mayRun) { reconcilePending = true; return new ReconcilePass(\"held-back\", heldBy");
        int has = At(pass, "MeshToggleService.HasWork(root)");
        int plan = At(pass, "MeshToggleService.PlanReconcile(root, waitIfHeld: false)");
        int empty = At(pass, "if (plan.IsEmpty)");
        int run = At(pass, "MeshToggleService.Reconcile(root, waitIfHeld: false)");
        Assert.True(may < has && has < plan && plan < empty && empty < run);

        // Nothing before the plan's verdict flushes, reopens or reloads.
        var head = pass[..run];
        int flush = At(head, "FlushPending()");
        int candidates = At(head, "plan.CandidateFiles.Any(");
        Assert.True(candidates < flush);
        Assert.True(At(head, "Editing") > candidates);
        foreach (var call in new[] { "AfterModChange", "ReloadMod(", "ReopenKeepingStaged" })
            Assert.DoesNotContain(call, pass[..empty]);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-1")]
    [Trait("Plan", "EDGE-ghost-part-switches-30")]
    public void The_pass_runs_on_open_refresh_and_settled_edits()
    {
        var panel = Panel();
        var refresh = Method(panel, "public void Refresh()");
        Assert.Contains("reconcilePending = true;", refresh);
        Assert.Contains("userRefresh = true;", refresh);
        Assert.Contains("reconcilePending = true;", Method(panel, "private void SelectMod(string dir)"));

        var draw = Method(panel, "private void DrawCore(");
        int due = At(draw, "edits.TakeDue(modDir, Environment.TickCount64)");
        int run = At(draw, "ReconcileOpenMod();");
        Assert.True(due < run && run < At(draw, "frame.Mark(\"reconcile\")"));

        Assert.Contains("edits.Note(dir, Environment.TickCount64)",
                        Method(Reconcile(), "internal void NoteModSettingPassed("));

        var plugin = PluginSrc();
        Assert.Contains("settingsFilter.Passed += partsPanel.NoteModSettingPassed;", plugin);
        Assert.True(At(plugin, "settingsFilter.Passed -= partsPanel.NoteModSettingPassed;")
                    < At(plugin, "settingsFilter.Dispose();"));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-5")]
    public void Write_cleans_up_first_and_catches_up_on_a_cleanup_even_when_it_refuses()
    {
        var commit = Method(Panel(), "private void Commit()");
        int pass = At(commit, "ReconcileOpenMod();");
        Assert.True(At(commit, "FlushPending()") < pass);
        Assert.True(pass < At(commit, "var plans = pending"));

        int refused = At(commit, "if (!result.Ok)");
        var failure = commit[refused..At(commit, "statusIsError = false;")];
        Assert.Contains("if (result.Reconciled is { Worth: true } tidied)", failure);
        Assert.Contains("ReopenKeepingStaged(root, result.Files, reload: true);", failure);
        Assert.Contains("ShowReconciled(tidied);", failure);
        // A successful Write also names what its own cleanup cleared (AC-9).
        Assert.Contains("ReconciledStatus(tidy)", commit[refused..]);
        // On success the written files (the cleanup's included) are reloaded as before.
        Assert.Contains("AfterModChange(root, result.Files);", commit[refused..]);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-9")]
    [Trait("Plan", "EDGE-ghost-part-switches-45")]
    public void A_record_or_manifest_only_cleanup_reloads_without_reopening()
    {
        var pass = Method(Reconcile(), "private ReconcilePass RunReconcilePass(");
        int els = At(pass, "else");
        var reloadOnly = pass[els..At(pass, "ShowReconciled(outcome);")];
        Assert.Contains("ReloadMod(root, outcome.Files);", reloadOnly);
        foreach (var call in new[] { "SelectModel", "AfterModChange", "ResetForNewModel", "EndLivePreview",
                                     "viewport.Clear", "FlushPending" })
            Assert.DoesNotContain(call, reloadOnly);

        var panel = Panel();
        var after = Method(panel, "private void AfterModChange(");
        Assert.EndsWith("ReloadMod(root, changedFiles, onlyContent);\n    }", after.Replace("\r\n", "\n"));
        var reload = Method(panel, "private void ReloadMod(");
        foreach (var call in new[] { "ReloadModDirectory", "TriggerRecomposite", "RedrawForChangedModel" })
            Assert.Contains(call, reload);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-5")]
    public void A_cleanup_that_reopens_still_reloads_the_mod_even_with_no_file_written()
    {
        var src = Reconcile();
        var pass = Method(src, "private ReconcilePass RunReconcilePass(");
        Assert.Contains("ReopenKeepingStaged(root, outcome.Files, reload: true);", pass);
        var reopen = Method(src, "private void ReopenKeepingStaged(");
        // The reload does not depend on the list being non-empty; AfterModChange with no list redraws.
        Assert.Contains("if (reload) AfterModChange(root,", reopen);
        // Only a reopen for a change from outside (nothing written) skips the reload.
        Assert.Contains("ReopenKeepingStaged(root, null, reload: false);", Method(src, "private ReconcilePass NothingToClean("));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-41")]
    public void A_brush_edit_that_will_not_save_is_waited_for_not_retried_every_frame()
    {
        var src = Reconcile();
        var pass = Method(src, "private ReconcilePass RunReconcilePass(");
        int wait = At(pass, "if (Editing || !FlushPending())");
        Assert.Contains("reconcileAfterBrush = true;", pass[wait..pass.IndexOf('}', pass.IndexOf('{', wait))]);
        Assert.DoesNotContain("FlushPending()) { reconcilePending = true", pass);

        var rearm = Method(src, "private void RearmAfterBrush()");
        Assert.Contains("reconcileAfterBrush && !Editing && brushChangedAt < 0", rearm);

        var draw = Method(Panel(), "private void DrawCore(");
        Assert.True(At(draw, "RearmAfterBrush();") < At(draw, "if (reconcilePending)"));
        Assert.Contains("reconcileAfterBrush = false;", Method(Panel(), "private void SelectMod(string dir)"));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-9")]
    public void A_heal_only_cleanup_leaves_the_status_line_alone()
    {
        var healed = new MeshToggleService.ReconcileOutcome(true, [], ["items/top.mdl"], [], false, []);
        Assert.Equal("", PartsPanel.ReconciledStatus(healed));
        var show = Method(Reconcile(), "private void ShowReconciled(");
        Assert.Contains("if (ReconciledStatus(outcome) is not { Length: > 0 } line)", show);
        // Only the line a cleanup itself left is taken down by a heal; anything else stays.
        Assert.Contains("if (StaleReconcileLine(status, lastReconcileLine)) { status = null; statusIsError = false; }", show);
        Assert.True(PartsPanel.StaleReconcileLine("held", "held"));
        Assert.False(PartsPanel.StaleReconcileLine("Wrote 1 switch", "held"));
        Assert.False(PartsPanel.StaleReconcileLine(null, "held"));
        Assert.False(PartsPanel.StaleReconcileLine("held", null));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-9")]
    [Trait("Plan", "AC-ghost-part-switches-14")]
    public void ReconciledStatus_adds_a_retry_line_and_marks_it_an_error()
    {
        var ps = Strings.Parts;
        var held = new MeshToggleService.ReconcileOutcome(false, [], [], [], false, ["items/top.mdl"]);
        Assert.True(held.Worth);
        Assert.Equal(string.Format(ps.ReconcileRetryFmt, "items/top.mdl"), PartsPanel.ReconciledStatus(held));
        Assert.True(PartsPanel.ReconciledIsError(held));
        Assert.False(PartsPanel.ReconciledIsError(new MeshToggleService.ReconcileOutcome(true, ["Bow"], [], [], false, [])));

        // Said on Retry alone; reloaded only on a change.
        var pass = Method(Reconcile(), "private ReconcilePass RunReconcilePass(");
        Assert.Contains("if (outcome.Worth) ShowReconciled(outcome);", pass);
        Assert.True(At(pass, "if (outcome.Changed)") < At(pass, "ReloadMod(root, outcome.Files);"));
        Assert.Contains("statusIsError = ReconciledIsError(outcome);", Method(Reconcile(), "private void ShowReconciled("));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-11")]
    [Trait("Plan", "EDGE-ghost-part-switches-59")]
    public void ReconcileHeldBy_truth_table()
    {
        Assert.Null(PartsPanel.ReconcileHeldBy(true, false, false, false, false, false));
        Assert.Equal("no-mod", PartsPanel.ReconcileHeldBy(false, true, true, true, true, true));
        Assert.Equal("legacy", PartsPanel.ReconcileHeldBy(true, true, true, true, true, true));
        Assert.Equal("vanilla", PartsPanel.ReconcileHeldBy(true, false, true, true, true, true));
        Assert.Equal("copy-registering", PartsPanel.ReconcileHeldBy(true, false, false, true, true, true));
        Assert.Equal("jobs", PartsPanel.ReconcileHeldBy(true, false, false, false, true, true));
        Assert.Equal("harness", PartsPanel.ReconcileHeldBy(true, false, false, false, false, true));
        for (int bits = 0; bits < 64; bits++)
        {
            bool[] b = [.. Enumerable.Range(0, 6).Select(i => (bits & (1 << i)) != 0)];
            Assert.Equal(PartsPanel.ReconcileHeldBy(b[0], b[1], b[2], b[3], b[4], b[5]) == null,
                         PartsPanel.ReconcileMayRun(b[0], b[1], b[2], b[3], b[4], b[5]));
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-60")]
    public void Only_the_harness_lifts_its_own_hold_and_only_for_one_call()
    {
        Assert.Contains("private void ReconcileOpenMod() => RunReconcilePass(ignoreHarnessHold: false);", Reconcile());
        Assert.DoesNotContain("ignoreHarnessHold: true", Reconcile());
        Assert.DoesNotContain("ignoreHarnessHold: true", Panel());
        var harness = Src("PartsPanel.Harness.cs");
        Assert.Equal(1, harness.Split("RunReconcilePass(ignoreHarnessHold: true)").Length - 1);
        // The hold itself is never cleared by the call.
        Assert.DoesNotContain("harnessHeldMod = null", Method(harness, "StudioReconcileOutcome IStudioHarness.Reconcile("));
    }
}
