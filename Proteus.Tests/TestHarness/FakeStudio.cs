using System;
using System.Collections.Generic;
using System.Numerics;
using Proteus.TestHarness;

namespace Proteus.Tests.TestHarness;

/// <summary>
/// The Studio as the harness sees it, scripted: what each member answers, and every call (with its arguments and the
/// thread it ran on, recorded through the game's <c>Fw</c>).
/// </summary>
internal sealed class FakeStudio(Action<string> fw) : IStudioHarness
{
    public string? OpenMod;
    public string? OpenFile;
    public string Tool = "move";
    public StudioRefusal? OpenRefusal;
    public StudioRefusal? SetRefusal;
    public StudioRefusal? DragRefusal;
    public List<(string Label, string Result)> LockResults = [];
    public bool? Chosen;
    public int EditVersion = 1;
    public string Status = "Saved.";
    public bool StatusIsError;
    public bool Saved = true;
    public List<StudioFile> DragFiles = [new("chara/model/top.mdl", "AA")];
    public Func<StudioSession, StudioPutBack>? EndAnswer;

    public List<(string Mod, string Model, bool Show)> Opens = [];
    public List<StudioSetRequest> Sets = [];
    public List<(StudioDragRequest Request, IReadOnlyCollection<string> HarnessFiles)> Drags = [];
    /// <summary>Set to a reason to answer set and drag as the panel does when the model was touched since the harness left it.</summary>
    public string? Touched;
    public List<StudioSession> Ended = [];

    public IReadOnlyDictionary<string, object?> View()
    {
        fw(nameof(View));
        return new Dictionary<string, object?>
        {
            ["open"] = OpenMod is { } m ? new { modDir = m, file = OpenFile, gamePath = "chara/x.mdl" } : null,
            ["tool"] = Tool, ["mode"] = "all", ["view"] = "character",
            ["settings"] = new { mirror = false, adjacent = true, falloffMm = 50f, moveSkin = false },
            ["effective"] = new { mirrorNow = false, adjacentNow = false, falloffMm = 0f, skinMovesNow = false, followReady = false },
            ["parts"] = new[] { new { label = "1.1", material = "mt_top.mtrl", island = -1, skin = false, locked = false, moves = true, authorSwitched = AuthorSwitched } },
            ["chosen"] = new { part = (string?)null, polygons = 0 },
            ["all"] = new { seeds = 4, movingRows = 1, rows = 1, includesSkin = false, pivot = new[] { 0f, 1f, 0f } },
            ["help"] = "MoveAllLiveHint",
            ["edit"] = new { dirty = false, canUndo = false, worstMm = 0f, saveOwed = false, editVersion = EditVersion },
            ["status"] = new StudioStatusLine(Status, StatusIsError),
            ["switches"] = SwitchesView,
        };
    }

    public bool IsOpen(string modDir, string file)
    {
        fw(nameof(IsOpen));
        return string.Equals(OpenMod, modDir, StringComparison.OrdinalIgnoreCase)
            && string.Equals(OpenFile, file, StringComparison.OrdinalIgnoreCase);
    }

    public bool Pending;
    public Func<MatcapHarnessPort>? MatcapPort;

    public bool EditPending()
    {
        fw(nameof(EditPending));
        return Pending;
    }

    public MatcapHarnessPort Matcaps()
    {
        fw(nameof(Matcaps));
        return MatcapPort?.Invoke() ?? throw new InvalidOperationException("no matcap port scripted");
    }

    public StudioOpenOutcome Open(string modDir, string model, bool show)
    {
        fw(nameof(Open));
        Opens.Add((modDir, model, show));
        if (OpenRefusal != null) return new StudioOpenOutcome(OpenRefusal, null, null, false, -1, null);
        OpenMod = modDir;
        OpenFile = model;
        return new StudioOpenOutcome(null, model, "snapshot", show, EditVersion, View());
    }

    /// <summary>What the pick does to the character: the item it equips, and anything else the test wants done.</summary>
    public (string Slot, ulong Item)? WearEquips;
    public Action? OnWear;
    public List<string?> WearAnswers = [];

    public object? Wear(Func<string, ulong, string?> equip)
    {
        fw(nameof(Wear));
        OnWear?.Invoke();
        if (WearEquips is { } w) WearAnswers.Add(equip(w.Slot, w.Item));
        return new { showing = true, did = new[] { "option" }, message = "" };
    }

    public StudioSetOutcome Set(StudioSetRequest request, StudioSession session)
    {
        fw(nameof(Set));
        if (Touched != null) return new StudioSetOutcome(new StudioRefusal(409, "studio-changed", Touched), [], null, EditVersion + 100, null);
        Sets.Add(request);
        if (request.Tool is { } t) Tool = t;
        return SetRefusal != null ? new StudioSetOutcome(SetRefusal, [], null, EditVersion, null)
                                  : new StudioSetOutcome(null, LockResults, Chosen, EditVersion, View());
    }

    public StudioDragOutcome Drag(StudioDragRequest request, StudioSession session)
    {
        fw(nameof(Drag));
        if (Touched != null)
            return new StudioDragOutcome(new StudioRefusal(409, "studio-changed", Touched), request.Kind, false, 0, 0f, null, false, Status, true, [], EditVersion + 100, null);
        Drags.Add((request, [.. session.Files.Keys]));
        if (DragRefusal != null)
            return new StudioDragOutcome(DragRefusal, request.Kind, false, 0, 0f, null, false, Status, true, [], EditVersion, null);
        EditVersion++;
        return new StudioDragOutcome(null, request.Kind, true, 12, 30f, new Vector3(0f, 1f, 0f), Saved, Status, StatusIsError,
                                     DragFiles, EditVersion, View());
    }

    public List<StudioCombRequest> Combs = [];
    public StudioRefusal? CombRefusal;
    public List<StudioFlowRequest> FlowReads = [];
    public StudioRefusal? FlowRefusal;

    public StudioCombOutcome Comb(StudioCombRequest request, StudioSession session)
    {
        fw(nameof(Comb));
        var refused = Touched != null ? new StudioRefusal(409, "studio-changed", Touched) : CombRefusal;
        if (refused != null)
            return new StudioCombOutcome(refused, request.Kind, 0, 0, 0, false, null, false, [], null, [], EditVersion + 100, null);
        Combs.Add(request);
        EditVersion++;
        return new StudioCombOutcome(null, request.Kind, 40, 1, 0, Saved, Status, StatusIsError,
                                     [new StudioCombSample(7, Vector3.UnitX, Vector3.UnitY)], request.Kind == "screen" ? 21.5f : null,
                                     DragFiles, EditVersion, View());
    }

    public StudioFlowOutcome Flow(StudioFlowRequest request)
    {
        fw(nameof(Flow));
        FlowReads.Add(request);
        return FlowRefusal != null ? new StudioFlowOutcome(FlowRefusal, null)
             : new StudioFlowOutcome(null, new { part = request.Part, sample = new[] { new { vertex = 7, flow = new[] { 0f, 1f, 0f }, stored = true, set = true } } });
    }

    public List<int> Shines = [];
    public StudioRefusal? ShineRefusal;
    public int ShineRun;
    /// <summary>What <see cref="ShineStatus"/> answers for the latest run: null result while "running".</summary>
    public StudioShineResult? ShineResult;

    public StudioShineStart StartShine(int percent, StudioSession session)
    {
        fw(nameof(StartShine));
        if (ShineRefusal != null) return new StudioShineStart(ShineRefusal, 0);
        Shines.Add(percent);
        return new StudioShineStart(null, ++ShineRun);
    }

    public StudioShineStatus? ShineStatus(int run, StudioSession session)
    {
        fw(nameof(ShineStatus));
        if (ShineResult is { } done) session.Record(done.Files, session.EditVersion);   // as the panel does when its job ends
        return run != ShineRun || run == 0 ? null : new StudioShineStatus(ShineResult == null, ShineResult);
    }

    public StudioPutBack EndSession(StudioSession session, bool refreshGame)
    {
        fw(nameof(EndSession));
        Ended.Add(session);
        PreviewState = "none";
        return EndAnswer?.Invoke(session) ?? new StudioPutBack(session.ModDir, "reverted", "restored", null, false);
    }

    public List<StudioMatcapPreviewRequest> Previews = [];
    public StudioRefusal? PreviewRefusal;
    public string PreviewState = "none";

    public StudioMatcapPreviewOutcome MatcapPreview(StudioMatcapPreviewRequest request, StudioSession session)
    {
        fw(nameof(MatcapPreview));
        if (PreviewRefusal != null) return new StudioMatcapPreviewOutcome(PreviewRefusal, null, null);
        Previews.Add(request);
        PreviewState = request.End ? "none" : "building";
        if (!request.End) Tool = "matcap";
        return new StudioMatcapPreviewOutcome(null, new { state = PreviewState, note = (string?)null, drawnNote = (string?)null, gamePaths = Array.Empty<string>() }, View());
    }

    public List<StudioPickProbeRequest> Probes = [];
    public StudioRefusal? ProbeRefusal;
    public object ProbeBody = new { pick = new { winner = (string?)null } };

    public StudioPickProbeOutcome PickProbe(StudioPickProbeRequest request)
    {
        fw(nameof(PickProbe));
        Probes.Add(request);
        return ProbeRefusal != null ? new StudioPickProbeOutcome(ProbeRefusal, null) : new StudioPickProbeOutcome(null, ProbeBody);
    }

    public StudioRefusal? AccessoryRefusal;
    public List<(StudioAccessoryRequest Request, StudioSession Session)> Accessories = [];
    public int AccessoryRun;
    /// <summary>What <see cref="AccessoryStatus"/> answers for the latest run: null result while "running".</summary>
    public StudioAccessoryResult? AccessoryResult;

    public StudioAccessoryStart StartAccessory(StudioAccessoryRequest request, StudioSession session)
    {
        fw(nameof(StartAccessory));
        Accessories.Add((request, session));
        if (AccessoryRefusal != null) return new StudioAccessoryStart(AccessoryRefusal, 0);
        return new StudioAccessoryStart(null, ++AccessoryRun);
    }

    public StudioAccessoryStatus? AccessoryStatus(int run)
    {
        fw(nameof(AccessoryStatus));
        if (run != AccessoryRun || run == 0) return null;
        return new StudioAccessoryStatus(run, AccessoryResult == null, AccessoryResult);
    }

    public StudioRefusal? PartsRefusal;
    /// <summary>The <c>switches</c> block <see cref="View"/> shows.</summary>
    public StudioSwitchesView? SwitchesView;
    public bool AuthorSwitched;
    public List<(StudioReconcileRequest Request, StudioSession Session)> Reconciles = [];
    public List<(StudioSwitchRequest Request, StudioSession Session)> Switches = [];
    /// <summary>What <see cref="Reconcile"/> answers when not refused.</summary>
    public StudioReconcileResult ReconcileResult = new("nothing", null, null, false, false, null, false, null);
    /// <summary>What <see cref="WriteSwitch"/> answers when not refused.</summary>
    public StudioSwitchResult SwitchResult = new(true, null, null, false, "Toggles", 1, ["m.mdl"], [], null, null);
    /// <summary>Run inside the panel call (on the "framework thread"), e.g. to write into the mod as the panel would.</summary>
    public Action? OnPartsCall;

    public StudioReconcileOutcome Reconcile(StudioReconcileRequest request, StudioSession session)
    {
        fw(nameof(Reconcile));
        Reconciles.Add((request, session));
        if (PartsRefusal != null) return new StudioReconcileOutcome(PartsRefusal, null);
        OnPartsCall?.Invoke();
        return new StudioReconcileOutcome(null, ReconcileResult);
    }

    public StudioSwitchOutcome WriteSwitch(StudioSwitchRequest request, StudioSession session)
    {
        fw(nameof(WriteSwitch));
        Switches.Add((request, session));
        if (PartsRefusal != null) return new StudioSwitchOutcome(PartsRefusal, null);
        OnPartsCall?.Invoke();
        return new StudioSwitchOutcome(null, SwitchResult);
    }
}
