#if PROTEUS_TEST_HARNESS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using Proteus.Localization;
using Proteus.Services;
using Proteus.TestHarness;

namespace Proteus.Gui;

/// <summary>
/// The Studio as the test harness drives it (harness builds only, ADR 0002): each route runs the code its control runs —
/// <see cref="SwitchTool"/>, <see cref="SwitchMoveSelect"/>, <see cref="ToggleLock"/>, the gizmo's
/// <see cref="BeginPartDrag"/> and <see cref="PlacePartDrag"/>, <see cref="FinishMove"/> and the save — on the framework
/// thread between frames, so nothing here makes an ImGui call. Put-back reverts only what is provably the harness's.
/// </summary>
public sealed partial class PartsPanel : IStudioHarness
{
    private Action? harnessShowWindow;
    private Func<bool>? harnessWindowOpen;
    private Action? harnessCloseWindow;

    /// <summary>The panel as the harness's Studio port, with the window's hooks (open on the Studio tab, is open, close).</summary>
    internal IStudioHarness AsHarnessStudio(Action showWindow, Func<bool> windowOpen, Action closeWindow)
    {
        harnessShowWindow = showWindow;
        harnessWindowOpen = windowOpen;
        harnessCloseWindow = closeWindow;
        return this;
    }

    /// <summary>The panel as it was before the harness first changed it, to put back.</summary>
    private sealed record HarnessSnapshot(string? ModDir, string? ModelFile, Tool Tool, MoveSelectMode Mode, bool ModelView,
                                          bool Mirror, bool Adjacent, bool MoveSkin, string LockKey, string[]? Locks,
                                          float FalloffMm);

    /// <summary>The per-frame state a route depends on, brought up to date: the window may be closed, and Draw not running.</summary>
    private void HarnessSync()
    {
        UpdateSkinMoves();
        if (tool == Tool.Flow) EnsureFlow();
        if (tool == Tool.Flow) EnsureShine();
    }

    private bool HarnessDragOpen => volume is { Moving: true } or { Grabbing: true } or { StrokeOpen: true };

    private string? HarnessRoot(string dir) => penumbra.GetModDirectory() is { } root ? Path.Combine(root, dir) : null;

    /// <summary>A Studio edit is under way or not saved yet: a matcap job refuses (studio-busy) rather than flush it.</summary>
    public bool EditPending() => HarnessDragOpen || brushChangedAt >= 0;

    MatcapHarnessPort IStudioHarness.Matcaps()
    {
        matcapIndex ??= new Services.Matcap.MatcapIndex(null);
        return new MatcapHarnessPort(matcapIndex, MatcapImageFolder(), new Services.Matcap.PenumbraMatcapAdapter(penumbra),
                                     MatcapEnv(), penumbra.GetModDirectory(), penumbra.GetAllModsQuiet(),
                                     gamePath => compositor.ForgetFaceUpstream(gamePath),
                                     (root, gamePath, written) => DrawnElsewhere(root, gamePath, written),
                                     matcapPack,
                                     () => { if (matcapPreview.Active) EndLivePreview(refreshGame: true); },
                                     dir =>
                                     {
                                         // The open model is that mod's: read it again, as the panel's own Apply does.
                                         if (vanilla != null || modelIndex < 0 || modelIndex >= models.Count
                                             || !string.Equals(modDir, dir, StringComparison.OrdinalIgnoreCase)) return;
                                         matcapRecordFor = null;
                                         SelectModel(modelIndex);
                                     },
                                     HasColours);
    }

    public bool IsOpen(string modDir, string file)
    {
        HarnessSync();
        return vanilla == null && modelIndex >= 0 && modelIndex < models.Count && parts != null
            && string.Equals(this.modDir, modDir, StringComparison.OrdinalIgnoreCase)
            && string.Equals(models[modelIndex].File, file, StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyDictionary<string, object?> View()
    {
        HarnessSync();
        var all = moveAll ? AllNow() : null;
        var pivot = PartTool ? MovePivot() : null;
        var open = vanilla == null && modelIndex >= 0 && modelIndex < models.Count && modDir != null
            ? new { modDir, file = models[modelIndex].File, gamePath = models[modelIndex].GamePath }
            : null;
        return new Dictionary<string, object?>
        {
            ["open"] = open,
            ["window"] = new { shown = harnessWindowOpen?.Invoke() ?? false },
            ["tool"] = tool switch
            {
                Tool.Move => "move", Tool.Rotate => "rotate", Tool.Scale => "scale", Tool.Matcap => "matcap",
                Tool.Inflate => "inflate", Tool.Deflate => "deflate", Tool.Navigate => "navigate", Tool.Flow => "flow", _ => "other",
            },
            ["mode"] = moveSelect switch { MoveSelectMode.Polygons => "polygons", MoveSelectMode.All => "all", _ => "parts" },
            ["view"] = showModelView ? "model" : "character",
            ["settings"] = new { mirror = mirrorBrush, adjacent = moveAdjacent, falloffMm = moveFalloffMm, moveSkin },
            ["effective"] = new { mirrorNow = MirrorNow, adjacentNow = AdjacentNow, falloffMm = AdjacentNow ? moveFalloffMm : 0f,
                                  skinMovesNow = SkinMovesNow, followReady = (parts != null ? volume : null)?.FollowReady == true },
            ["parts"] = parts?.Parts.Select(p => new
            {
                label = p.Label, material = Path.GetFileName(p.Material.TrimStart('/')), island = p.Island, skin = IsSkin(p),
                locked = IsLocked(p), moves = MoveAllSelection.Moves(IsSkin(p), IsLocked(p), SkinMovesNow),
                authorSwitched = p.AuthorSwitched,
            }).ToList(),
            ["chosen"] = new { part = movePart, polygons = movePolys.Count },
            ["all"] = all is { } a
                ? new { seeds = a.Seeds.Length, movingRows = a.MovingRows, rows = a.Rows, includesSkin = a.IncludesSkin,
                        pivot = pivot is { } c ? new[] { c.X, c.Y, c.Z } : null }
                : null,
            ["pivot"] = pivot is { } at ? new[] { at.X, at.Y, at.Z } : null,
            ["help"] = MoveAllSelection.HelpFor(tool switch { Tool.Rotate => MoveHelpTool.Rotate, Tool.Scale => MoveHelpTool.Scale, _ => MoveHelpTool.Move },
                                                showModelView, moveAll).ToString(),
            ["edit"] = parts != null && volume is { } v   // the model closed (put-back, no mod open): no edit to show
                ? new { dirty = v.Dirty, canUndo = v.CanUndo, worstMm = v.Worst * 1000f, saveOwed = brushChangedAt >= 0, editVersion = v.EditVersion }
                : null,
            ["status"] = status is { } text ? new StudioStatusLine(text, statusIsError) : null,
            ["matcapPreview"] = MatcapPreviewView(),
            ["freeze"] = FreezeView(),
            ["flow"] = FlowView(),
            ["switches"] = SwitchesView(),
        };
    }

    /// <summary>The last result of the Studio's Write, for <c>studio-switch</c> (harness builds only).</summary>
    private MeshToggleService.Outcome? lastWriteOutcome;

    /// <summary>
    /// The open mod's part-switch record and the cleanup's state, for <c>/studio</c>. <c>liveBy</c> says which rule keeps
    /// each letter driven, read from the manifest as the cleanup reads it; null when the manifest can't be read.
    /// Reads the manifest: framework thread, small file.
    /// </summary>
    private StudioSwitchesView? SwitchesView()
    {
        if (vanilla != null || ModRoot() is not { } root || existing is not { } record) return null;
        var manifest = ImcEntrySource.TryReadManifestImc(root, waitIfHeld: false);
        var items = record.Items.Select(item =>
        {
            ImcEntrySource.DrivenDetail? detail = manifest != null && item.SetId >= 0 && item.Slot.Length > 0
                ? ImcEntrySource.DrivenDetailFor(manifest, item.SetId, item.Slot)
                : null;
            return new StudioSwitchItem(
                item.GroupName, item.SetId, item.Slot, item.AdoptedGroup is true,
                [.. item.Toggles.Select(t => new StudioSwitchLine(t.Key, t.Value, detail is { } d ? LiveBy(d, t.Value) : null))],
                [.. item.Retired ?? []], [.. item.Unhealed ?? []], [.. item.Files]);
        }).ToList();
        return new StudioSwitchesView(items, reconcilePending, reconcileAfterBrush,
                                      harnessHeldMod != null && string.Equals(harnessHeldMod, modDir, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The rules that drive one letter's bit; empty when none does (the next cleanup takes it out).</summary>
    internal static IReadOnlyList<string> LiveBy(ImcEntrySource.DrivenDetail detail, string letter)
    {
        if (letter.Length != 1 || letter[0] < 'a' || letter[0] > 'j') return [];
        ushort bit = (ushort)(1 << (letter[0] - 'a'));
        var why = new List<string>();
        if ((detail.Imc & bit) != 0) why.Add("imc");
        if ((detail.Varies & bit) != 0) why.Add("varies");
        if ((detail.ClearBesideUnknown & bit) != 0) why.Add("clear-beside-unknown");
        return why;
    }

    StudioReconcileOutcome IStudioHarness.Reconcile(StudioReconcileRequest request, StudioSession session)
    {
        static StudioReconcileOutcome Refuse(int status, string code, string message) => new(new StudioRefusal(status, code, message), null);
        HarnessSync();
        if (penumbra.GetModDirectory() is null) return Refuse(503, "penumbra-unavailable", "Penumbra is not available");
        if (parts is null || HarnessRoot(session.ModDir) is not { } root)
            return Refuse(409, "studio-changed", "no model is open");
        if (Touched(session, root) is { } touched)
            return Refuse(409, "studio-changed", $"the model or its files changed since the harness last left them ({touched}); put back");
        if (HarnessDragOpen) return Refuse(409, "dragging", "a drag, grab or stroke is under way");

        // As the user's "Reload mod" in Penumbra before the Refresh, when QA asks: the mod as Penumbra now reads it.
        if (request.ReloadFirst) penumbra.ReloadModDirectory(session.ModDir);
        userRefresh = true;
        var pass = RunReconcilePass(ignoreHarnessHold: true);
        session.Record([], volume?.EditVersion ?? -1);
        var o = pass.Outcome;
        return new StudioReconcileOutcome(null, new StudioReconcileResult(
            pass.Kind, pass.HeldBy, o is null ? null : Done(o), pass.Reopened, pass.Reloaded,
            status, statusIsError, SwitchesView()));
    }

    StudioSwitchOutcome IStudioHarness.WriteSwitch(StudioSwitchRequest request, StudioSession session)
    {
        static StudioSwitchOutcome Refuse(int status, string code, string message) => new(new StudioRefusal(status, code, message), null);
        HarnessSync();
        if (parts is not { } model || HarnessRoot(session.ModDir) is not { } root)
            return Refuse(409, "studio-changed", "no model is open");
        string? unknown = request.Parts.FirstOrDefault(l => !model.Parts.Any(p => p.Label == l));
        if (TestHarness.HarnessStudio.SwitchRefusal(Touched(session, root), HarnessDragOpen, session.Files.Count, unknown) is { } r)
            return new StudioSwitchOutcome(r, null);

        // As the user would: the switch staged on its own, then Write. Whatever the user had staged is put back after.
        var userStaged = pending.Select(t => (t.Name, new List<string>(t.Parts))).ToList();
        pending.Clear();
        pending.Add((request.Name, [.. request.Parts]));
        writeError = null;
        lastWriteOutcome = null;
        Commit();
        var w = lastWriteOutcome;
        lastWriteOutcome = null;
        session.Record([], volume?.EditVersion ?? -1);
        // Write refused (or never ran): the staged switch is left as Commit leaves it, and the text under the button said.
        bool ok = w is { Ok: true } && writeError == null;
        var result = new StudioSwitchResult(
            ok, ok ? null : writeError ?? w?.Message, status, statusIsError, w?.GroupName is { Length: > 0 } g ? g : null,
            w?.FilesPatched ?? 0, w?.Files ?? [], w?.Skipped ?? [], w?.Reconciled is { } rc ? Done(rc) : null, SwitchesView());
        pending.Clear();
        pending.AddRange(userStaged);
        return new StudioSwitchOutcome(null, result);
    }

    private static StudioReconciled Done(MeshToggleService.ReconcileOutcome o)
        => new([.. o.Dropped], [.. o.Files], [.. o.Blocked.Select(b => new StudioBlockedFile(b.Rel, b.Feature, b.Shown))], [.. o.Retry],
               o.ManifestChanged);

    /// <summary>The character freeze as <c>/studio</c> reports it (ADR 0002 amendment, studio freeze).</summary>
    private object FreezeView()
    {
        var s = freeze.Snapshot();
        var pose = freeze.PoseSample();
        return new
        {
            setting = freeze.Enabled, @override = freeze.SessionOverride,
            state = s.State switch
            {
                FreezeState.Off => "off", FreezeState.Idle => "idle", FreezeState.Unavailable => "unavailable",
                FreezeState.NoCharacter => "no-character", FreezeState.GPose => "gpose", FreezeState.Busy => "busy",
                FreezeState.Settling => "settling", _ => "frozen",
            },
            busyReason = s.BusyReason, available = s.Available, faulted = s.Faulted,
            slotSpeeds = s.SlotSpeeds, slotTimelines = s.SlotTimelines,
            held = s.Held.Select(h => new { slot = h.Slot, speed = h.Speed, timeline = (int)h.Timeline }).ToList(),
            learned = s.Learned.OrderBy(kv => kv.Key)
                               .Select(kv => new { slot = kv.Key, timelines = kv.Value.Order().Select(t => (int)t).ToList() }).ToList(),
            unknownReleases = s.UnknownReleases, writes = s.Writes, restores = s.Restores, restoreSkipped = s.RestoreSkipped,
            lastRelease = s.LastRelease is { } lr ? new { restored = lr.Restored, skipped = lr.Skipped } : null,
            awaitingIdleTimeline = s.AwaitingIdleTimeline,
            timelineIds = s.TimelineIds, drawObjectChanged = s.DrawObjectChanged, releases = s.Releases,
            pose = pose is { } p ? new { kosi = p.Kosi, seboB = p.SeboB, kao = p.Kao } : null,
        };
    }

    StudioOpenOutcome IStudioHarness.Open(string modDir, string model, bool show)
    {
        HarnessSync();
        static StudioOpenOutcome Refuse(int status, string code, string message) => new(new StudioRefusal(status, code, message), null, null, false, -1, null);
        if (HarnessRoot(modDir) is not { } root) return Refuse(503, "penumbra-unavailable", "Penumbra is not available");
        // Never takes the user's work: an open drag, stroke or an unsaved edit is theirs, not flushed here.
        if (HarnessDragOpen || brushChangedAt >= 0 || shineJob != null)
            return Refuse(409, "studio-busy", "the Studio has an edit under way or not saved yet");
        if (PenumbraModMeta.IsLegacyFolder(root, waitIfHeld: false))
            return Refuse(409, "legacy-mod", "the mod is a pre-v4 Penumbra mod");
        // A revert at put-back undoes every saved Studio edit in the mod: only a mod with none is opened.
        if (MeshVolumeService.PatchedCount(root) > 0)
            return Refuse(409, "studio-has-edits", "the mod already has saved Studio edits; the harness only opens a mod with none");

        var listed = PublishedModels(PenumbraModMeta.ReadAllRedirects(root));
        listed.AddRange(ContentModels(root, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
        var (index, error) = StudioModelMatch.Match(listed, model);
        if (error != null)
            return Refuse(error == "model-ambiguous" ? 409 : 404, error,
                          (error == "model-ambiguous" ? "two models have that game path; give the file. " : "no such model. ")
                          + "The mod's models: " + string.Join("; ", listed.Select(m => $"{m.File} ({m.GamePath})")));

        var snapshot = new HarnessSnapshot(vanilla == null ? this.modDir : null,
                                           vanilla == null && modelIndex >= 0 && modelIndex < models.Count ? models[modelIndex].File : null,
                                           tool, moveSelect, showModelView, mirrorBrush, moveAdjacent, moveSkin,
                                           modDir + "|" + listed[index].File,
                                           lockedParts.TryGetValue(modDir + "|" + listed[index].File, out var had) ? had.ToArray() : null,
                                           moveFalloffMm);

        SelectMod(modDir);
        int at = models.FindIndex(m => string.Equals(m.File, listed[index].File, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return Refuse(404, "model-not-in-mod", "the model was not listed when the mod was opened");
        // No automatic cleanup of deleted switches writes into the mod while the session holds it (its put-back
        // would read that as a change it did not make).
        harnessHeldMod = modDir;
        // Always a fresh solve, so the undo stack holds the harness's actions alone.
        SelectModel(at);
        HarnessSync();

        bool windowOpened = false;
        if (show)
        {
            windowOpened = harnessWindowOpen?.Invoke() == false;
            harnessShowWindow?.Invoke();
        }
        return new StudioOpenOutcome(null, models[at].File, snapshot, windowOpened, volume?.EditVersion ?? -1, View());
    }

    object? IStudioHarness.Wear(Func<string, ulong, string?> equip)
        => WearPicked(equip) is { } r ? new { showing = r.Showing, did = r.Codes, message = r.Message } : null;

    StudioSetOutcome IStudioHarness.Set(StudioSetRequest request, StudioSession session)
    {
        HarnessSync();
        StudioSetOutcome Refuse(int status, string code, string message)
            => new(new StudioRefusal(status, code, message), [], null, volume?.EditVersion ?? -1, null);
        if (HarnessDragOpen) return Refuse(409, "dragging", "a drag, grab or stroke is under way");
        if (parts is not { } model || HarnessRoot(session.ModDir) is not { } root) return Refuse(409, "studio-changed", "no model is open");
        // A tool or view switch flushes a save owed: only ever the harness's, never one the user left.
        if (Touched(session, root) is { } touched)
            return Refuse(409, "studio-changed", $"the model or its files changed since the harness last left them ({touched}); put back");
        foreach (var label in request.Lock.Concat(request.Unlock).Select(l => (string?)l).Append(request.Part).OfType<string>())
            if (model.Parts.All(p => p.Label != label)) return Refuse(400, "invalid-field", $"no part {label} in the open model");
        // Locks are the Move tools' (Body size's holds are another set, which put-back does not keep).
        Tool? named = request.Tool is { } n ? TestHarness.HarnessStudio.HarnessTool(n) : null;
        if (request.Tool != null && named == null) return Refuse(400, "invalid-field", "tool must be move, rotate, scale, inflate, deflate, flow or navigate");
        var toolAfter = named ?? tool;
        if ((request.UnlockAll || request.Lock.Count > 0 || request.Unlock.Count > 0) && !IsPartTool(toolAfter))
            return Refuse(409, "wrong-tool", "locks are set under Move, Rotate or Scale; set the tool first");

        if (named is { } t) SwitchTool(t);
        if (request.Mode is { } m) SwitchMoveSelect(m switch { "polygons" => MoveSelectMode.Polygons, "all" => MoveSelectMode.All, _ => MoveSelectMode.Parts });
        if (request.View is { } v) SwitchView(v == "model");
        if (request.Mirror is { } mirror && mirror != mirrorBrush) { mirrorBrush = mirror; viewport.Recolour(); }
        if (request.Adjacent is { } adjacent) moveAdjacent = adjacent;
        if (request.FalloffMm is { } falloff && falloff != moveFalloffMm) { moveFalloffMm = falloff; ForgetMoveFalloff(); }
        if (request.MoveSkin is { } skin && skin != moveSkin) SetMoveSkin(skin);
        HarnessSync();
        if (request.UnlockAll) UnlockAll();

        var locks = new List<(string, string)>();
        foreach (var (label, wantLocked) in request.Lock.Select(l => (l, true)).Concat(request.Unlock.Select(l => (l, false))))
        {
            var part = model.Parts.First(p => p.Label == label);
            if (IsLocked(part) == wantLocked) { locks.Add((label, "unchanged")); continue; }
            if (!SkinMovePolicy.LockAllowed(IsSkin(part), tool == Tool.Retarget, SkinMovesNow)) { locks.Add((label, "refused")); continue; }
            ToggleLock(label);
            locks.Add((label, IsLocked(part) == wantLocked ? (wantLocked ? "locked" : "unlocked") : "refused"));
        }

        bool? chosen = null;
        if (request.Part is { } chosenLabel)
        {
            int polysBefore = movePolysVersion;
            SelectMovePart(chosenLabel);
            // Taken only if this call changed the choice to this part: a refused pick leaves the old selection standing.
            chosen = !moveAll && (movePolygons ? movePolysVersion != polysBefore && movePolys.Count > 0 : movePart == chosenLabel);
        }
        return new StudioSetOutcome(null, locks, chosen, volume?.EditVersion ?? -1, View());
    }

    StudioDragOutcome IStudioHarness.Drag(StudioDragRequest request, StudioSession session)
    {
        HarnessSync();
        string? root = HarnessRoot(session.ModDir);
        StudioDragOutcome Refuse(int status, string code, string message)
            => new(new StudioRefusal(status, code, message), request.Kind, false, 0, 0f, null, false, status == 409 ? this.status : null,
                   statusIsError, [], volume?.EditVersion ?? -1, null);
        if (volume is not { } vol || root == null || parts == null) return Refuse(409, "studio-changed", "no model is open");
        if (HarnessDragOpen) return Refuse(409, "dragging", "a drag, grab or stroke is under way");
        // Only from exactly where the harness left the model: an edit of the user's (or a save they owe) would
        // otherwise be folded into the session, and put-back would take it for the harness's and revert it.
        if (Touched(session, root) is { } touched)
            return Refuse(409, "studio-changed", $"the model or its files changed since the harness last left them ({touched}); put back");
        var before = RecordFiles(root);

        if (request.Kind == "undo")
        {
            if (!vol.CanUndo) return Refuse(409, "nothing-to-undo", "the Studio has nothing to undo");
            var was = vol.Positions().ToArray();
            // The Undo move button's own body.
            vol.Undo(); AfterBrushEdit(); SaveBrush();
            // A save that failed is not left owed: it would land in the mod later, outside the session.
            if (brushChangedAt >= 0) brushChangedAt = -1;
            return Done("undo", was, PartTool ? MovePivot() : null, root, before, session);
        }

        var wanted = request.Kind switch { "rotate" => Tool.Rotate, "scale" => Tool.Scale, _ => Tool.Move };
        if (tool != wanted)
            return Refuse(409, "wrong-tool", $"the body is a {request.Kind}, but the Studio's tool is {tool}; set the tool first");
        if (MovePivot() is not { } pivot)
            return Refuse(409, "nothing-to-move", moveAll ? Strings.Parts.MoveAllNone : Strings.Parts.MoveNoPart);
        var start = vol.Positions().ToArray();
        // The gizmo's own begin, place and finish, about the gizmo's pivot; then saved at once, in either view.
        if (!BeginPartDrag(pivot)) return Refuse(409, "nothing-to-move", status ?? Strings.Parts.MoveNothingFree);
        if (request.Kind == "move") PlacePartDrag(request.Offset, null);
        else PlacePartDrag(null, TestHarness.HarnessStudio.DragTransform(request, pivot));
        FinishMove();
        FlushPending();
        bool failed = brushChangedAt >= 0;
        if (failed && vol.CanUndo)
        {
            // The save failed: the drag is taken back at once rather than left owed, which would write it into the mod
            // later (a retry, leaving the tab, unload), outside the session.
            vol.Undo();
            brushChangedAt = -1;
            viewport.PositionOverride = vol.Positions();
            viewport.GeometryChanged();
        }
        else if (failed) brushChangedAt = -1;
        return Done(request.Kind, start, pivot, root, before, session, savedOverride: failed ? false : null);
    }

    /// <summary>A finished drag's answer: what moved, whether it is on disk, and the session's files hashed now.</summary>
    private StudioDragOutcome Done(string kind, float[] was, Vector3? pivot, string root, HashSet<string> before,
                                   StudioSession session, bool? savedOverride = null)
    {
        var now = volume!.Positions();
        int moved = 0;
        for (int v = 0; v * 3 + 2 < was.Length && v * 3 + 2 < now.Length; v++)
            if (was[v * 3] != now[v * 3] || was[v * 3 + 1] != now[v * 3 + 1] || was[v * 3 + 2] != now[v * 3 + 2]) moved++;
        bool saved = savedOverride ?? (brushChangedAt < 0 && !statusIsError);
        return new StudioDragOutcome(null, kind, moved > 0, moved, volume.Worst * 1000f, pivot, saved, status, statusIsError,
                                     SessionFiles(root, before, session), volume.EditVersion, View());
    }

    /// <summary>The record's files this session's saves wrote, hashed now: not those listed <paramref name="before"/> it began.</summary>
    private List<StudioFile> SessionFiles(string root, HashSet<string> before, StudioSession session)
        => [.. RecordFiles(root)
            .Where(f => !before.Contains(f) || session.Files.ContainsKey(f))
            .Select(f => new StudioFile(f, Sha256Of(root, f) ?? ""))];

    /// <summary>The click preview as <c>/studio</c> and <c>matcap-preview</c> report it.</summary>
    private object MatcapPreviewView() => new
    {
        // Shown only once the redirect is actually on (a push that starts can still be refused by Penumbra), and only
        // for what is ticked and chosen now: a new click's build reads "building", not the last preview's "shown".
        state = matcapPreview.ShownKey != null && preview.Active && MatcapPreviewNow()?.Key == matcapPreview.ShownKey ? "shown"
              : matcapPreview.ShownKey != null || matcapPreview.BuildingKey != null || matcapPending != null ? "building"
              : matcapPreview.Wanted && matcapPreview.Note != null ? "note" : matcapPreview.Wanted ? "building" : "none",
        note = matcapPreview.Wanted ? matcapPreview.Note : null,
        drawnNote = matcapPreview.DrawnNote,
        gamePaths = matcapPreview.ShownKey != null ? matcapShownPaths : [],
        row = matcapRowOnly,
        sub = matcapRowSub.ToString(),
        rowMaterial = matcapRowOnly > 0 ? MatcapRowMaterial() : null,
        resolvedFrom = matcapRowOnly > 0 ? matcapPreviewResolvedFrom : null,
        rowHoles = matcapRowOnly > 0 && matcapRowHoles,
        rowGlass = matcapRowOnly > 0 && matcapRowGlass,
        rowGlassTriangles = matcapRowOnly > 0 && matcapRowGlass ? matcapRowGlassTriangles : 0,
    };

    // No HarnessSync: the probe reads the live brush as the last drawn frame left it and changes no panel state.
    StudioPickProbeOutcome IStudioHarness.PickProbe(StudioPickProbeRequest request)
        => liveBrush.Probe(request, penumbra.GetModDirectory());

    StudioMatcapPreviewOutcome IStudioHarness.MatcapPreview(StudioMatcapPreviewRequest request, StudioSession session)
    {
        HarnessSync();
        static StudioMatcapPreviewOutcome Refuse(int status, string code, string message) => new(new StudioRefusal(status, code, message), null, null);
        if (HarnessDragOpen) return Refuse(409, "dragging", "a drag, grab or stroke is under way");
        if (parts is not { } model || HarnessRoot(session.ModDir) is not { } root) return Refuse(409, "studio-changed", "no model is open");
        if (Touched(session, root) is { } touched)
            return Refuse(409, "studio-changed", $"the model or its files changed since the harness last left them ({touched}); put back");
        if (request.End)
        {
            if (matcapPreview.Active) EndLivePreview(refreshGame: true);
            return new StudioMatcapPreviewOutcome(null, MatcapPreviewView(), View());
        }

        // Everything checked before anything changes: the parts, as the Matcaps part list allows them, and the matcap.
        var kind = MatcapTargetKind();
        foreach (var label in request.Parts)
        {
            if (model.Parts.FirstOrDefault(p => p.Label == label) is not { } part)
                return Refuse(404, "unknown-part", $"no part {label} in the open model");
            if (!Services.Matcap.MatcapPlan.Tickable(part, kind, model.AttributeNames))
                return Refuse(409, "untickable-part", $"{label} can't take a matcap ({MatcapPanelModel.UntickableTip(part)})");
        }
        var port = ((IStudioHarness)this).Matcaps();
        var (choice, error) = MatcapJob.ResolveChoice(port, root, request.Image, request.Pack, request.Library, request.Group, request.Option);
        if (error != null) return Refuse(404, error.Code, error.Message);

        if (tool != Tool.Matcap) SwitchTool(Tool.Matcap);
        ticked.Clear();
        foreach (var label in request.Parts) ticked.Add(label);
        // What the pane reads each frame, brought up to date: the window may be closed.
        matcapRecord = Services.Matcap.MatcapRecord.Read(root);
        matcapRecordFor = null;
        try { matcapRoom = brushBase != null ? ModelMaterialWriter.MaterialRoom(brushBase) : 0; } catch { matcapRoom = 0; }
        matcapRowMaterial = request.Material;
        SetMatcapRow(request.Row, request.Sub);
        RequestMatcapPreview(choice!);
        return new StudioMatcapPreviewOutcome(null, MatcapPreviewView(), View());
    }

    StudioPutBack IStudioHarness.EndSession(StudioSession session, bool refreshGame)
    {
        HarnessSync();
        freeze.SessionOverride = null;   // backup to PutBackOutput's clear, before any early return
        // The click preview is the harness's for the session: taken off the character first.
        if (matcapPreview.Active) EndLivePreview(refreshGame);
        if (HarnessRoot(session.ModDir) is not { } root)
            return new StudioPutBack(session.ModDir, "failed", "none", "penumbra-unavailable", true);

        // Gathered, planned and acted on in this one framework call: nothing can change in between.
        var facts = HarnessFacts(session, root, atPutBack: true);
        var patched = facts.Patched;
        var plan = TestHarness.HarnessStudio.PlanPutBack(facts);

        if (plan.Files == "changed")
            return new StudioPutBack(session.ModDir, "changed", "changed", plan.Code, true);

        if (plan.Panel == "restore") CloseModelWithoutSaving();

        string files = plan.Files;
        string? code = null;
        bool keep = false;
        if (plan.Files == "revert")
        {
            if (ModelBackupOrder.FirstBlocker(root, MeshVolumeService.BackupSubdir, patched.Keys)?.Name is { } later)
            {
                files = "failed";
                code = "blocked:" + later;
                keep = true;
            }
            else
            {
                var result = MeshVolumeService.Revert(root);
                var still = RecordFiles(root).Where(session.Files.ContainsKey).ToList();
                if (still.Count > 0 || !result.Ok)
                {
                    files = "failed";
                    code = "still-patched";
                    keep = true;
                }
                else files = "reverted";
                if (refreshGame && result.Ok) ReloadAfterRevert(session.ModDir, root, plan.ReloadByName);
            }
        }

        string panel = "changed";
        if (plan.Panel == "restore")
        {
            RestoreSnapshot((HarnessSnapshot)session.Snapshot);
            panel = "restored";
        }
        if (session.WindowOpened && plan.Panel == "restore") harnessCloseWindow?.Invoke();
        // The cleanup of deleted switches may write into the mod again once the harness lets it go; a session kept
        // after a failed put-back still holds it (the early returns above keep theirs too).
        if (!keep) harnessHeldMod = null;
        return new StudioPutBack(session.ModDir, files, panel, code, keep);
    }

    /// <summary>
    /// After a revert, reload the session's own mod by name and redraw. The panel's own refresh (which reselects its
    /// model) only when the harness closed its model and the panel holds nothing of the user's
    /// (<paramref name="byNameOnly"/> false); otherwise the panel is the user's — another model, perhaps of the same
    /// mod — and only its saved-edits count is brought up to date.
    /// </summary>
    private void ReloadAfterRevert(string sessionMod, string root, bool byNameOnly)
    {
        bool showsMod = string.Equals(modDir, sessionMod, StringComparison.OrdinalIgnoreCase) && vanilla == null;
        if (!byNameOnly && showsMod)
        {
            AfterModChange(root);
            return;
        }
        penumbra.ReloadModDirectory(sessionMod);
        compositor.TriggerRecomposite("parts-written");
        compositor.RedrawForChangedModel("Studio parts");
        if (showsMod)
        {
            existing = MeshToggleService.ReadRecord(root);
            brushSaved = MeshVolumeService.PatchedCount(root);
        }
    }

    /// <summary>What put-back (and every drag or set first) judges: the record's files and hashes now, and the model.</summary>
    /// <param name="atPutBack">Hash every file afresh. Otherwise a texture whose size and write time are as they were last
    /// time keeps the hash it had then: a drag must not read a hundred megabytes of them.</param>
    private TestHarness.HarnessStudio.StudioFacts HarnessFacts(StudioSession session, string root, bool atPutBack = false)
    {
        if (atPutBack) harnessTextureHashes.Clear();
        var patched = RecordFiles(root).ToDictionary(f => f, f => Sha256Of(root, f), StringComparer.OrdinalIgnoreCase);
        bool harnessModel = IsOpen(session.ModDir, session.File);
        return new TestHarness.HarnessStudio.StudioFacts(
            patched, session.Files, harnessModel, volume?.EditVersion ?? -1, session.EditVersion,
            SaveOwed: harnessModel && brushChangedAt >= 0, DragOpen: harnessModel && HarnessDragOpen,
            ApplyingSizes: applySizesTask != null || shineJob != null);
    }

    /// <summary>Why the session's model or files are not as the harness left them, or null when they are.</summary>
    private string? Touched(StudioSession session, string root)
        => TestHarness.HarnessStudio.PlanPutBack(HarnessFacts(session, root)) is { Files: "changed" } plan ? plan.Code : null;

    /// <summary>Drop the open model without saving it: the save owed is cleared before anything that could flush it.</summary>
    private void CloseModelWithoutSaving()
    {
        brushChangedAt = -1;
        if (modDir is { } dir) SelectMod(dir);
    }

    /// <summary>The panel as the snapshot had it: settings, the harness model's locks, and the model open before.</summary>
    private void RestoreSnapshot(HarnessSnapshot snap)
    {
        if (snap.Locks is { } locks) lockedParts[snap.LockKey] = new HashSet<string>(locks, StringComparer.Ordinal);
        else lockedParts.Remove(snap.LockKey);

        if (snap.ModDir is { } dir && penumbra.GetModDirectory() is { } mods && Directory.Exists(Path.Combine(mods, dir)))
        {
            SelectMod(dir);
            int at = snap.ModelFile == null ? -1
                   : models.FindIndex(m => string.Equals(m.File, snap.ModelFile, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) SelectModel(at);
        }
        else if (snap.ModDir == null)
        {
            if (modDir is { } open) SelectMod(open);
            modDir = null;
            models = []; modelLabels = []; redirects = [];
            brushSaved = 0;
        }

        SwitchTool(snap.Tool);
        SwitchMoveSelect(snap.Mode);
        SwitchView(snap.ModelView);
        if (mirrorBrush != snap.Mirror) { mirrorBrush = snap.Mirror; viewport.Recolour(); }
        moveAdjacent = snap.Adjacent;
        if (moveFalloffMm != snap.FalloffMm) { moveFalloffMm = snap.FalloffMm; ForgetMoveFalloff(); }
        if (moveSkin != snap.MoveSkin) SetMoveSkin(snap.MoveSkin);
        HarnessSync();
    }

    /// <summary>The files the mod's Studio record lists now.</summary>
    private static HashSet<string> RecordFiles(string root)
        => new(MeshVolumeService.ReadRecord(root)?.Files ?? [], StringComparer.OrdinalIgnoreCase);

    /// <summary>A texture's hash, with the size and write time it was taken at, by full path.</summary>
    private readonly Dictionary<string, (long Length, DateTime Written, string Hash)> harnessTextureHashes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A mod file's SHA-256 as on disk, hex; null when it cannot be read. A texture's is kept while its size and
    /// write time stand.</summary>
    private string? Sha256Of(string root, string rel)
    {
        try
        {
            var file = new FileInfo(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
            bool texture = rel.EndsWith(".tex", StringComparison.OrdinalIgnoreCase);
            if (texture && harnessTextureHashes.TryGetValue(file.FullName, out var had)
                && had.Length == file.Length && had.Written == file.LastWriteTimeUtc) return had.Hash;
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.FullName)));
            if (texture) harnessTextureHashes[file.FullName] = (file.Length, file.LastWriteTimeUtc, hash);
            return hash;
        }
        catch (Exception) { return null; }
    }
}

/// <summary>The Studio's model list as the harness's matcher takes it.</summary>
internal static class StudioModelMatch
{
    internal static (int Index, string? Error) Match(List<PenumbraModMeta.Redirect> models, string wanted)
        => TestHarness.HarnessStudio.MatchModel(models.Select(m => (m.File, m.GamePath)).ToList(), wanted);
}

/// <summary>
/// "Save the selected parts to an accessory mod" as the test harness drives it (harness builds only, ADR 0002): the
/// panel's own button path on the session's model. The mod it makes is new and is kept, like install-mod's.
/// </summary>
public sealed partial class PartsPanel
{
    StudioAccessoryStart IStudioHarness.StartAccessory(StudioAccessoryRequest request, StudioSession session)
    {
        static StudioAccessoryStart Refuse(int status, string code, string message) => new(new StudioRefusal(status, code, message), 0);
        HarnessSync();
        if (parts is not { } model || HarnessRoot(session.ModDir) is not { } root)
            return Refuse(409, "studio-changed", "no model is open");
        if (Touched(session, root) is { } touched)
            return Refuse(409, "studio-changed", $"the model or its files changed since the harness last left them ({touched}); put back");

        // Everything checked before anything changes.
        foreach (var label in request.Parts)
            if (!model.Parts.Any(p => p.Label == label))
                return Refuse(404, "unknown-part", $"no part {label} in the open model");
        var skin = request.Parts.Count(l => model.Parts.Any(p => p.Label == l && Services.Matcap.MatcapPlan.IsSkin(p)));
        var block = GateFor(request.Parts.Count, request.Parts.Count - skin, TargetIsContent, AccessoryGearModel,
                            AccessoryEditUnsaved, accessoryJob != null || shineJob != null,
                            copyAwaitingEnable != null && string.Equals(copyAwaitingEnable, modDir, System.StringComparison.OrdinalIgnoreCase));
        if (HarnessCode(block) is { } refusal) return Refuse(refusal.Status, refusal.Code, AccessoryReason(block));

        if (tool != Tool.Navigate) SwitchTool(Tool.Navigate);
        ticked.Clear();
        foreach (var label in request.Parts) ticked.Add(label);
        toggleName = request.Name ?? string.Empty;
        // Filed but left off: the harness never switches a mod on for good (ADR 0002); QA holds it on with mod-settings.
        if (StartAccessorySave(enable: false) is { } failed)
            return Refuse(409, failed.Code, failed.Message);
        return new StudioAccessoryStart(null, accessoryRun);
    }

    /// <summary>The harness's answer for a disabled button; null when it is enabled.</summary>
    internal static (int Status, string Code)? HarnessCode(AccessoryBlock block) => block switch
    {
        AccessoryBlock.None          => null,
        AccessoryBlock.Busy          => (409, "studio-busy"),
        AccessoryBlock.EditPending   => (409, "studio-busy"),
        AccessoryBlock.ImportedPiece => (409, "imported-piece"),
        AccessoryBlock.NotGear       => (409, "not-gear"),
        AccessoryBlock.NeedParts     => (400, "invalid-field"),
        AccessoryBlock.OnlySkin      => (409, "only-skin"),
        _                            => (409, "studio-busy"),
    };

    StudioAccessoryStatus? IStudioHarness.AccessoryStatus(int run)
    {
        if (run != accessoryRun || run == 0) return null;
        if (accessoryJob != null || accessoryLast is not { } last || last.Run != run)
            return new StudioAccessoryStatus(run, true, null);
        var w = last.Written;
        string code = w.Code, message = w.Message;
        bool registered = w.Ok && last.RegisterError == null;
        if (w.Ok && last.RegisterError != null)
        {
            code = last.RegisterError == "cancelled" ? "cancelled" : "register-failed";
            message = last.RegisterError;
        }
        return new StudioAccessoryStatus(run, false, new StudioAccessoryResult(
            code, message, w.DirName, w.ModName,
            [.. w.Files.OrderBy(f => f.Key, System.StringComparer.OrdinalIgnoreCase).Select(f => new StudioFile(f.Key, f.Value))],
            w.Races, last.SkinLeftOut, w.TexturesFromGame, w.TexturesMissing.Count, w.Skeletons, w.ExtraBoneWithoutSkeleton,
            registered, last.Parts,
            [.. w.Materials.Select(m => new StudioAccessoryMaterial(m.Name, m.File, m.From == Services.PartsAccessory.PartsAccessoryPlan.From.Mod ? "mod" : "game"))],
            w.OwnedTextures, w.Ok ? AccessoryResultLine(w, last.SkinLeftOut) : null));
    }
}
#endif
