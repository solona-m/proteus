using System;
using System.Collections.Generic;
using System.Linq;
using Penumbra.Api.Enums;
using Proteus.Localization;
using Proteus.Services;

namespace Proteus.Gui;

/// <summary>
/// The Studio's side of the cleanup of switches deleted in Penumbra (<see cref="MeshToggleService.Reconcile"/>): when
/// the open mod is opened, on Refresh, once Penumbra's "mod edited" events have been quiet for
/// <see cref="ModEditSettle.SettleMs"/>, and before a Write. One pass per trigger, at the top of a frame.
/// </summary>
public sealed partial class PartsPanel
{
    /// <summary>A pass is owed for the open mod; kept set while something it must not run under is going on.</summary>
    private bool reconcilePending;

    /// <summary>
    /// The pass owed waits for the brush: a stroke or move under way, or an edit whose save failed. Re-armed by
    /// <see cref="RearmAfterBrush"/> once the edit is saved, so a save that keeps failing is not retried every frame.
    /// </summary>
    private bool reconcileAfterBrush;

    /// <summary>The pass owed was asked for by the Refresh button, which may also reopen an imported piece.</summary>
    private bool userRefresh;

    /// <summary>Penumbra "mod edited" events, waited out before a pass (Penumbra saves after it tells).</summary>
    private readonly ModEditSettle edits = new();

    /// <summary>The mod a test-harness Studio session holds; no automatic pass writes into it meanwhile. Assigned only in
    /// harness builds (ADR 0002).</summary>
    private string? harnessHeldMod = null;

    /// <summary>
    /// A mod setting change that passed the player's-collection filter. Only <c>Edited</c> — Penumbra's editor
    /// changed the mod — can delete a switch; it is noted and waited out. Any thread: only records the folder.
    /// </summary>
    internal void NoteModSettingPassed(ModSettingChange change, string dir)
    {
        if (IsReconcileEvent(change)) edits.Note(dir, Environment.TickCount64);
    }

    internal static bool IsReconcileEvent(ModSettingChange change) => change == ModSettingChange.Edited;

    /// <summary>A Studio job writing into the open mod in the background: a size set, a matcap, an accessory save, a refit
    /// Penumbra is still registering, or a hair's shine or its undo.</summary>
    internal static bool JobsBlock(bool sizes, bool matcap, bool accessory, bool refitPending, bool shine)
        => sizes || matcap || accessory || refitPending || shine;

    private bool JobsRunning
        => JobsBlock(applySizesTask != null, matcapJob != null, accessoryJob != null,
                     modDir != null && refitMods.IsPendingFor(modDir), shineJob != null);

    /// <summary>Whether an automatic pass may write into the open mod now.</summary>
    internal static bool ReconcileMayRun(bool modOpen, bool legacy, bool vanillaOpen, bool copyRegistering, bool jobs,
                                         bool harnessHeld)
        => ReconcileHeldBy(modOpen, legacy, vanillaOpen, copyRegistering, jobs, harnessHeld) == null;

    /// <summary>What holds a pass back now, the first reason in this order; null when it may run.</summary>
    internal static string? ReconcileHeldBy(bool modOpen, bool legacy, bool vanillaOpen, bool copyRegistering,
                                            bool jobs, bool harnessHeld)
        => !modOpen ? "no-mod"
         : legacy ? "legacy"
         : vanillaOpen ? "vanilla"
         : copyRegistering ? "copy-registering"
         : jobs ? "jobs"
         : harnessHeld ? "harness"
         : null;

    /// <summary>What one pass did.</summary>
    /// <param name="Kind"><c>changed</c> (it wrote, or has a file to retry), <c>nothing</c>, <c>held-back</c>
    /// (<paramref name="HeldBy"/> says why) or <c>waiting-for-brush</c>.</param>
    internal readonly record struct ReconcilePass(string Kind, string? HeldBy, MeshToggleService.ReconcileOutcome? Outcome,
                                                  bool Reopened, bool Reloaded);

    /// <summary>
    /// Whether the open model must be read again after a pass: always when the pass wrote its file; never on an
    /// automatic pass for an imported piece (only the Refresh button reopens one); otherwise when the file on disk is
    /// no longer the one opened (<paramref name="known"/> against <paramref name="now"/>).
    /// </summary>
    internal static bool ShouldReopen(bool wroteOpenFile, bool isContent, bool userRefresh, SavedEdit? known,
                                      SavedEdit? now)
    {
        if (wroteOpenFile) return true;
        if (isContent && !userRefresh) return false;
        if (known is not { } was || now is not { } is_) return false;
        return was.Length != is_.Length || was.WriteUtc != is_.WriteUtc;
    }

    /// <summary>The record's lines for the "already in this mod" list: items that still have switches.</summary>
    internal static IEnumerable<string> ExistingLines(MeshToggleRecord record)
        => record.Items.Where(i => i.Toggles.Count > 0).Select(i => $"{i.GroupName}: {string.Join(", ", i.Toggles.Keys)}");

    /// <summary>Whether Undo is offered: anything Proteus wrote is still recorded, even with no switch left.</summary>
    internal static bool ShowsUndo(MeshToggleRecord? record)
        => record is { } r && r.Items.Any(i => i.Toggles.Count > 0 || i.Files.Count > 0);

    /// <summary>The status line after a pass that changed something, or has a file still to clean.</summary>
    internal static string ReconciledStatus(MeshToggleService.ReconcileOutcome outcome)
    {
        var ps = Strings.Parts;
        var lines = new List<string>();
        if (outcome.Dropped.Count > 0)
            lines.Add(string.Format(ps.ReconciledFmt, outcome.Dropped.Count, string.Join(", ", outcome.Dropped)));
        foreach (var b in outcome.Blocked)
            lines.Add(string.Format(b.Shown ? ps.ReconcileBlockedShownFmt : ps.ReconcileBlockedHiddenFmt, b.Feature, b.Rel));
        foreach (var rel in outcome.Retry)
            lines.Add(string.Format(ps.ReconcileRetryFmt, rel));
        return string.Join("\n", lines);
    }

    /// <summary>Whether that status line is a warning: a file left tagged, held by a later edit or in use.</summary>
    internal static bool ReconciledIsError(MeshToggleService.ReconcileOutcome outcome)
        => outcome.Blocked.Count > 0 || outcome.Retry.Count > 0;

    /// <summary>
    /// One pass for the open mod, in a fixed order so a pass held back reads nothing and a pass with nothing to do
    /// costs a file probe and never touches the brush: may it run (in memory); anything recorded at all; what would it
    /// do (no model read); only when it would write the open model's own file is a brush edit saved first — and not
    /// mid-stroke.
    /// </summary>
    private void ReconcileOpenMod() => RunReconcilePass(ignoreHarnessHold: false);

    /// <param name="ignoreHarnessHold">Run even though a test-harness session holds the mod. Only the harness's own
    /// explicit cleanup call passes true (harness builds); every automatic trigger and Write pass false.</param>
    private ReconcilePass RunReconcilePass(bool ignoreHarnessHold)
    {
        reconcilePending = false;
        if (vanilla != null || ModRoot() is not { } root)
        {
            userRefresh = false;
            return new ReconcilePass("held-back", vanilla != null ? "vanilla" : "no-mod", null, false, false);
        }
        string? openFile = modelIndex >= 0 && modelIndex < models.Count ? models[modelIndex].File : null;
        string? heldBy = ReconcileHeldBy(modDir != null, modIsLegacy, vanilla != null,
                                         copyAwaitingEnable != null
                                         && string.Equals(copyAwaitingEnable, modDir, StringComparison.OrdinalIgnoreCase),
                                         JobsRunning, !ignoreHarnessHold && harnessHeldMod != null
                                         && string.Equals(harnessHeldMod, modDir, StringComparison.OrdinalIgnoreCase));
        bool mayRun = heldBy == null;

        // Held back: owed again next frame, from memory alone — nothing is read from disk until it may run.
        if (!mayRun) { reconcilePending = true; return new ReconcilePass("held-back", heldBy, null, false, false); }

        if (!MeshToggleService.HasWork(root)) return NothingToClean(root, openFile);

        var plan = MeshToggleService.PlanReconcile(root, waitIfHeld: false);
        if (plan.IsEmpty) return NothingToClean(root, openFile);

        if (openFile != null && plan.CandidateFiles.Any(f => MeshToggleService.SameRel(f, openFile)))
        {
            // The pass will rewrite the model on screen: an unsaved brush edit goes first, or it would put the tag back.
            // Mid-stroke, or when that save fails, it waits for the brush's own save (RearmAfterBrush), not every frame.
            if (Editing || !FlushPending())
            {
                reconcileAfterBrush = true;
                return new ReconcilePass("waiting-for-brush", null, null, false, false);
            }
        }

        var outcome = MeshToggleService.Reconcile(root, waitIfHeld: false);
        existing = MeshToggleService.ReadRecord(root);
        bool reopened = false, reloaded = false;
        if (outcome.Changed)
        {
            bool wrote = openFile != null && outcome.Files.Any(f => MeshToggleService.SameRel(f, openFile));
            if (openFile != null
                && ShouldReopen(wrote, TargetIsContent, userRefresh, knownFile, RecordSave(root, openFile)))
            {
                ReopenKeepingStaged(root, outcome.Files, reload: true);
                reopened = true;
            }
            else
                // Only the record or the manifest changed: Penumbra and the character catch up, the brush keeps its undo.
                ReloadMod(root, outcome.Files);
            reloaded = true;
        }
        // A file still in use is said every pass until it is cleaned; nothing is reloaded for it alone.
        if (outcome.Worth) ShowReconciled(outcome);
        userRefresh = false;
        return new ReconcilePass(outcome.Worth ? "changed" : "nothing", null, outcome, reopened, reloaded);
    }

    /// <summary>A pass that waited for the brush is owed again once nothing is being edited or left unsaved.</summary>
    private void RearmAfterBrush()
    {
        if (reconcileAfterBrush && !Editing && brushChangedAt < 0)
        {
            reconcileAfterBrush = false;
            reconcilePending = true;
        }
    }

    /// <summary>Say what a cleanup did; a cleanup that only healed silently leaves the last status line alone.</summary>
    private void ShowReconciled(MeshToggleService.ReconcileOutcome outcome)
    {
        if (ReconciledStatus(outcome) is not { Length: > 0 } line)
        {
            // A heal-only pass: the line a cleanup itself left (a file in use, now cleaned) is taken down; any other
            // status line stays.
            if (StaleReconcileLine(status, lastReconcileLine)) { status = null; statusIsError = false; }
            lastReconcileLine = null;
            return;
        }
        status = line;
        statusIsError = ReconciledIsError(outcome);
        lastReconcileLine = line;
    }

    /// <summary>The status line a cleanup last showed; null once something else replaced it or a heal took it down.</summary>
    private string? lastReconcileLine;

    /// <summary>Whether the status on screen is still the one a cleanup left, so a later heal may take it down.</summary>
    internal static bool StaleReconcileLine(string? onScreen, string? lastReconcile)
        => onScreen != null && lastReconcile != null && string.Equals(onScreen, lastReconcile, StringComparison.Ordinal);

    /// <summary>
    /// A pass with nothing to clean still re-reads the record, and reopens the open model if its file changed on disk
    /// (a reinstall, Penumbra's own editor) — not mid-stroke, and not while a job or the harness holds the mod.
    /// </summary>
    private ReconcilePass NothingToClean(string root, string? openFile)
    {
        existing = MeshToggleService.ReadRecord(root);
        bool reopened = false;
        if (openFile != null
            && ShouldReopen(false, TargetIsContent, userRefresh, knownFile, RecordSave(root, openFile)))
        {
            if (Editing)
            {
                reconcileAfterBrush = true;
                return new ReconcilePass("waiting-for-brush", null, null, false, false);
            }
            ReopenKeepingStaged(root, null, reload: false);
            reopened = true;
        }
        userRefresh = false;
        return new ReconcilePass("nothing", null, null, reopened, false);
    }

    /// <summary>
    /// Read the open model again — and, when files were written, make Penumbra and the character catch up — keeping
    /// the switches the user staged: a part's label never depends on its attribute mask.
    /// </summary>
    /// <param name="reload">The cleanup changed the mod (its files, record or manifest): Penumbra reloads it and the
    /// character is redrawn, as after any write. False when the file changed from outside and Proteus wrote nothing.</param>
    private void ReopenKeepingStaged(string root, IReadOnlyCollection<string>? changedFiles, bool reload)
    {
        var staged = pending.Select(p => (p.Name, new List<string>(p.Parts))).ToList();
        if (reload) AfterModChange(root, changedFiles is { Count: > 0 } ? changedFiles : null);
        else if (modelIndex >= 0) SelectModel(modelIndex);
        pending.Clear();
        pending.AddRange(staged);
    }
}
