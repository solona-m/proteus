using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using Proteus.Interop;
using Proteus.Localization;
using Proteus.Services;
using Proteus.Services.HairFlow;

namespace Proteus.Gui;

/// <summary>
/// The Parts tab: pick geometry out of any installed mod's model and put it behind an on/off switch (an attribute
/// plus an IMC group written into the mod itself, so it works with Proteus turned off), or reshape it with a brush.
/// </summary>
public sealed partial class PartsPanel
{
    private readonly PenumbraBridge penumbra;
    private readonly CompositorService compositor;

    /// <summary>Makes the mod a refit of the game's own gear is saved into. Nothing else here owns a mod.</summary>
    private readonly RefitModService refitMods;
    private readonly PartViewport viewport;
    private readonly LiveBrush liveBrush;
    private readonly TextureLoader textureLoader;
    private readonly IPluginLog log;

    private Dictionary<string, string>? mods;
    private string modFilter = string.Empty;
    private string modelFilter = string.Empty;

    private string? modDir;

    /// <summary>
    /// The open garment is the GAME'S OWN, worn with no mod behind it. Null for an ordinary model.
    /// <para/>
    /// The tab still fills <see cref="models"/> with one synthesised row for it, so everything that reads
    /// <c>models[modelIndex]</c> — the viewer, the part list, the preview's game path — works unchanged. What this
    /// field decides is the three things that genuinely differ: there is no mod root to read, no redirects to clash
    /// with, and a save has to make a mod of its own.
    /// </summary>
    private VanillaPick? vanilla;

    /// <summary>
    /// The game's item names, read once and only if a piece of its gear is ever clicked. The sheet costs enough to
    /// matter and most sessions never touch it.
    /// </summary>
    private Func<int, int, string?>? itemNames;

    /// <summary>Every redirect the mod publishes, unfiltered: the writer reads the item's variant off the material paths.</summary>
    private List<PenumbraModMeta.Redirect> redirects = [];

    /// <summary>Just the models, for the picker.</summary>
    private List<PenumbraModMeta.Redirect> models = [];

    /// <summary>What the picker shows for each entry of <see cref="models"/>, resolved once when the list is built, not per frame.</summary>
    private List<string> modelLabels = [];
    private int modelIndex = -1;

    private ModelParts? parts;

    /// <summary>How many switch letters this model has left, resolved when the model is read rather than per frame.</summary>
    private int freeLetters;
    private bool modelUnreadable;

    /// <summary>The picked mod is in Penumbra's pre-v4 layout, which Proteus reads but will not write —
    /// see <see cref="PenumbraModMeta.IsLegacyFolder"/>. Nothing below the mod picker is drawn for one.</summary>
    private bool modIsLegacy;

    private readonly HashSet<string> ticked = new(StringComparer.Ordinal);
    /// <summary>Submeshes whose islands are listed out. See <see cref="DrawPartRows"/>.</summary>
    private readonly HashSet<(int Mesh, int Submesh)> expanded = [];

    /// <summary>
    /// Parts locked against the brush, by label, per model (keyed like <see cref="ViewportKey"/>). A submesh's label
    /// covers all its islands. Kept for the session and never written into the mod.
    /// </summary>
    private readonly Dictionary<string, HashSet<string>> lockedParts = [];

    /// <summary>
    /// Parts Body size holds where their author put them, keyed like <see cref="lockedParts"/> but a separate set.
    /// Holding a buckle still through a refit says nothing about whether it may be brushed or moved by hand, so the
    /// two never share: a hold made here must not lock the part against Move afterwards.
    /// </summary>
    private readonly Dictionary<string, HashSet<string>> heldParts = [];

    /// <summary>Parts Body size moves whole — turned and shifted onto the new body, never bent to it — keyed like
    /// <see cref="heldParts"/>. For metal: a ring, a buckle, a chain's links.</summary>
    private readonly Dictionary<string, HashSet<string>> keepShapeParts = [];

    /// <summary>For each vertex of <see cref="parts"/>, the index in its part list of the most specific part it
    /// belongs to (its island where the submesh lists islands, else the submesh); -1 for none.</summary>
    private int[] partOfVertex = [];

    /// <summary>The brush also paints its mirror image across the body's midline.</summary>
    private bool mirrorBrush;
    private string toggleName = string.Empty;
    private readonly List<(string Name, List<string> Parts)> pending = [];

    private MeshToggleRecord? existing;
    private string? status;
    private bool statusIsError;

    /// <summary>
    /// Why the last Write was refused, drawn under the Write button: the panel's status line sits above the model
    /// picker, out of sight of the button that was just pressed.
    /// </summary>
    private string? writeError;

    /// <summary>What a drag on the model does, and therefore which half of this tab is showing.</summary>
    internal enum Tool
    {
        /// <summary>Pick parts and stage switches — everything this tab did before there was a brush.</summary>
        Navigate,

        /// <summary>Push the surface out along its normals, to clear a body poking through a garment.</summary>
        Inflate,

        /// <summary>The same brush pulling in, for a garment that stands too far off.</summary>
        Deflate,

        /// <summary>Smooth the surface under the brush — lumps the garment shipped with, or a rough pull.</summary>
        Relax,

        /// <summary>Stretch cloth straight across a hollow — a cleft or crease — instead of into it.</summary>
        Bridge,

        /// <summary>Paint how much the wind sways the garment — the red of its second vertex colour.</summary>
        Wind,

        /// <summary>Pick one part and drag it through space with a gizmo, the way Blender and 3ds Max move a selection.</summary>
        Move,

        /// <summary>Pick one part and turn it about its centre by dragging it sideways.</summary>
        Rotate,

        /// <summary>Pick one part and grow or shrink it about its centre by dragging it sideways.</summary>
        Scale,

        /// <summary>Refit the whole model onto another size of the body it was made for — see <see cref="BodyRetargetPanel"/>.</summary>
        Retarget,

        /// <summary>Smooth the surface under the brush without the shrink <see cref="Relax"/> has — Blender's smooth.</summary>
        Smooth,

        /// <summary>Press on the surface and drag it like rubber — Blender's elastic grab.</summary>
        Grab,

        /// <summary>Tick parts and give them a matcap material of their own — see <see cref="MatcapPanel"/>.</summary>
        Matcap,

        /// <summary>Comb the direction strands of hair run in, which their highlight follows — see <see cref="PumpFlow"/>.</summary>
        Flow,
    }

    /// <summary>The tools whose part rows tick parts (rather than lock them or choose one to move).</summary>
    private static bool TicksParts(Tool t) => t is Tool.Navigate or Tool.Matcap;

    /// <summary>The tools that work on one chosen part rather than painting: Move, Rotate and Scale share its choice.</summary>
    private static bool IsPartTool(Tool t) => t is Tool.Move or Tool.Rotate or Tool.Scale;

    private bool PartTool => IsPartTool(tool);

    /// <summary>
    /// The tools that hold the character still while they work on it: everything that drags or paints on the surface.
    /// Toggle parts, Body size and Matcaps pick whole parts with a click, which a little sway does not spoil.
    /// </summary>
    internal static bool FreezesCharacter(Tool t)
        => t is Tool.Inflate or Tool.Deflate or Tool.Relax or Tool.Smooth or Tool.Bridge or Tool.Wind or Tool.Flow
             or Tool.Grab or Tool.Move or Tool.Rotate or Tool.Scale;

    /// <summary>Why a freezing tool's character is not frozen, under the snowflake toggle; null when there is nothing to say.</summary>
    internal static string? FreezeStatusLine(FreezeState s) => s switch
    {
        FreezeState.Settling    => Strings.Parts.FreezeMoving,
        FreezeState.Busy        => Strings.Parts.FreezeBusy,
        FreezeState.GPose       => Strings.Parts.FreezeGpose,
        FreezeState.Unavailable => Strings.Parts.FreezeUnavailable,
        _                       => null,
    };

    /// <summary>Holds the character still while a freezing tool works on it — see <see cref="CharacterFreeze"/>.</summary>
    private readonly CharacterFreeze freeze;

    /// <summary>
    /// The tools a drag on the model paints with. Written as its own predicate rather than "not Navigate", because
    /// Retarget is a third thing that is neither painting nor dragging, and every guard phrased as a single exclusion
    /// silently starts feeding strokes to the next tool added.
    /// </summary>
    private bool PaintTool => tool is Tool.Inflate or Tool.Deflate or Tool.Relax or Tool.Smooth or Tool.Bridge or Tool.Wind
                                   or Tool.Flow or Tool.Grab;

    /// <summary>The handle Scale drags — the part itself — shared by the model view and the character.</summary>
    private readonly PartScaleDrag scaleDrag = new();

    /// <summary>The rings Rotate drags, shared by the model view and the character.</summary>
    private readonly RotateGizmo rotateGizmo = new();

    /// <summary>Pull out to start with: clearing a body poking through a garment is what the tab is opened for most.</summary>
    private Tool tool = Tool.Inflate;

    /// <summary>The handle the Move tool drags, shared by the model view and the character.</summary>
    private readonly TranslateGizmo moveGizmo = new();

    /// <summary>The part the Move tool has chosen, by label; null for none. Cleared with the model or the tool.</summary>
    private string? movePart;

    /// <summary>Move carries the cloth joined to the part along, fading out over <see cref="moveFalloffMm"/>.</summary>
    private bool moveAdjacent = true;

    /// <summary>
    /// What Move, Rotate and Scale take hold of: one whole part, single polygons, or every ticked part as one piece.
    /// Kept across the three tools and the brushes for the session; never saved.
    /// </summary>
    private MoveSelectMode moveSelect = MoveSelectMode.Parts;

    /// <summary>
    /// Move, Rotate and Scale act on single polygons rather than whole parts. The selection is
    /// <see cref="movePolys"/>, and the soft falloff is measured along the surface through joined polygons.
    /// </summary>
    private bool movePolygons => moveSelect == MoveSelectMode.Polygons;

    /// <summary>The selected polygons in polygon mode, by their corners. Cleared with the model.</summary>
    private readonly HashSet<PolygonSelection.Key> movePolys = [];

    /// <summary>The open model's selectable polygons and which touch which; built on first use per model.</summary>
    private PolygonSelection? polySelection;

    /// <summary>Changes whenever <see cref="movePolys"/> does, for the live tint's cache.</summary>
    private int movePolysVersion;

    /// <summary>The polygon under the mouse in the model view this frame, in polygon mode; null when none.</summary>
    private PolygonSelection.Key? hoverPoly;

    /// <summary>How far along the surface the joined cloth follows a move, in millimetres.</summary>
    private float moveFalloffMm = 50f;

    /// <summary>
    /// The editable geometry of the model on screen, or null before one is picked. Rebuilt only when the model changes.
    /// </summary>
    private MeshVolumeSolve? volume;

    /// <summary>
    /// Brush radius, and how far pull and push move the middle of the brush per quarter second held, both in
    /// millimetres. Six is the 0.4 mm a dab that used to land once a frame, at 60 fps.
    /// </summary>
    private float brushRadiusMm = 200f, brushStrengthMm = 6f;

    /// <summary>Paces every painting brush's dabs by time, not frames — see <see cref="DabClock"/>.</summary>
    private readonly DabClock dabClock = new();

    /// <summary>The most bridge dabs one frame runs — see <see cref="PumpBrush"/>.</summary>
    private const int MaxBridgeDabsPerFrame = 2;

    /// <summary>The most relax or smooth dabs one frame runs: below 20 fps they paint a little slower in real time.</summary>
    private const int MaxSmoothDabsPerFrame = 3;

    /// <summary>The bridge brush's own size, smaller than the others': a wide bridge spans past the hollow onto the curves beside it.</summary>
    private float bridgeRadiusMm = 70f;

    /// <summary>The size the current tool paints with; the bridge, wind and grab brushes keep their own.</summary>
    private ref float ActiveRadiusMm
    {
        get
        {
            if (tool == Tool.Bridge) return ref bridgeRadiusMm;
            if (tool == Tool.Wind) return ref windRadiusMm;
            if (tool == Tool.Flow) return ref flowRadiusMm;
            if (tool == Tool.Grab) return ref grabRadiusMm;
            return ref brushRadiusMm;
        }
    }

    /// <summary>
    /// The grab brush's own size: what it drags is a handful of cloth, not the broad area the pull and relax brushes
    /// sweep.
    /// </summary>
    private float grabRadiusMm = 60f;

    /// <summary>The smooth brush's strength, as a percentage — see <see cref="MeshVolumeSolve.Smooth"/>.</summary>
    private float smoothRatePercent = 50f;

    /// <summary>Where the grab under way was taken, and the plane across the view it is dragged in; null between grabs.</summary>
    private (Vector3 Anchor, Vector3 Normal)? grabPlane;

    /// <summary>Where the mouse's ray first met <see cref="grabPlane"/>; the drag is measured from here. Null until then.</summary>
    private Vector3? grabFrom;

    /// <summary>The surface was painting last frame, so a press can be told from a button still held.</summary>
    private bool sawPainting;

    /// <summary>The grab under way has shown the views a moved cloth at least once.</summary>
    private bool grabShownMoved;

    /// <summary>Whether the character's preview was owed before the grab, and how many had been pushed by then.</summary>
    private bool previewDirtyBeforeGrab;
    private int previewPushesAtGrab;

    /// <summary>The same for the move, turn or scale drag under way, for one that ends having moved nothing.</summary>
    private bool previewDirtyBeforeMove;
    private int previewPushesAtMove;

    /// <summary>
    /// A grab ended having moved nothing. The character is owed a preview only if it was before the grab, or if one was
    /// pushed mid-drag — that one showed cloth since brought back, and must be put right.
    /// </summary>
    private void AfterGrabMovedNothing()
        => previewDirty = previewDirtyBeforeGrab || previewPushes != previewPushesAtGrab;

    /// <summary>The open model's wind lookup for the viewer's wash, made once per model rather than per frame.</summary>
    private Func<int, float>? windAt;
    private Func<int, Vector3>? flowShownFn;

    /// <summary>The wind brush's own size — see <see cref="windAmountPercent"/>.</summary>
    private float windRadiusMm = 15f;

    /// <summary>
    /// The wind being painted, as a percentage of full sway: each dab moves the surface toward it. Its own field so
    /// switching tools never reinterprets another brush's number.
    /// </summary>
    private float windAmountPercent = 5f;

    /// <summary>How much of the way to <see cref="windAmountPercent"/> each moment of painting goes.</summary>
    private float windRatePercent = 15f;

    /// <summary>
    /// The relax brush's strength, as a percentage moved toward the neighbours per moment of painting. Its own field:
    /// <see cref="brushStrengthMm"/> is a distance.
    /// </summary>
    private float relaxRatePercent = 30f;

    /// <summary>
    /// The bridge brush's rate, as a percentage of the remaining gap closed per moment of painting; far lower than
    /// relax's, since a bridge re-measures the gap each dab.
    /// </summary>
    private float bridgeRatePercent = 5f;

    /// <summary>How many models in this mod the brush has already written, so the way back can be offered
    /// only when there is something to go back from.</summary>
    private int brushSaved;

    /// <summary>
    /// The model's bytes as they were when the brush was opened on it. Every save is these plus the whole edit so far
    /// (see <see cref="MeshVolumeService.Apply"/>), so saving repeatedly never stacks.
    /// </summary>
    private byte[]? brushBase;

    /// <summary>When the brush last changed something not yet saved, as a tick count; -1 when nothing waits.</summary>
    private long brushChangedAt = -1;

    /// <summary>
    /// Paint in the model viewer in this window rather than on the character in the game world. Off by default.
    /// </summary>
    private bool showModelView;

    /// <summary>Where strokes come from this frame.</summary>
    private IBrushSurface Surface => showModelView ? viewport : liveBrush;

    /// <summary>Puts the edit on the character while painting on it — see <see cref="LiveBrushPreview"/>.</summary>
    private readonly LiveBrushPreview preview;

    /// <summary>The Body size tool's own half of the tab — see <see cref="BodyRetargetPanel"/>.</summary>
    private readonly BodyRetargetPanel retarget;

    /// <summary>The Body size tool's whole-mod "every size for other bodies" — see <see cref="SizeSetPanel"/>.</summary>
    private readonly SizeSetPanel sizeSet;
    private readonly HairPortPanel hairPort;

    /// <summary>Puts a model picked in the list on the character; null until the plugin is up.</summary>
    private StudioWear? wear;
    internal void UseWear(StudioWear shared) => wear = shared;

    /// <summary>What the last pick said, so the next one that has nothing to say takes it down.</summary>
    private string? wearSaid;

    /// <summary>
    /// Put the open model on the character: the player picked it in the list. Called for that click (and the test harness's
    /// stand-in for it) alone — never for a model the Studio opens by itself, which must not change what is worn. Does nothing
    /// while <see cref="Configuration.StudioWearPicks"/> is off.
    /// </summary>
    private StudioWear.Result? WearPicked(Func<string, ulong, string?>? equip = null)
    {
        if (wear == null || vanilla != null || modIsLegacy || modelUnreadable || modelIndex < 0 || ModRoot() is not { } root) return null;
        var result = wear.Put(root, models[modelIndex], equip);
        if (result.Message.Length > 0)
        {
            status = wearSaid = result.Message;
            statusIsError = !result.Showing;
        }
        else if (status != null && status == wearSaid) status = null;
        return result;
    }

    /// <summary>Share the automatic refit's index of body mods with "every size for other bodies".</summary>
    internal void UseBodyIndex(BodyModIndex shared) => sizeSet.UseBodyIndex(shared);

    /// <summary>The solve has changed since the character last showed it.</summary>
    private bool previewDirty;

    /// <summary>
    /// The open model's file as it was last saved, or as it was opened: what the character can be shown as and shared
    /// with sync pairs. Null when that is not known to be what is on screen.
    /// </summary>
    private SavedEdit? lastSave;

    /// <summary>
    /// The open model's file as Proteus last opened or wrote it; a file that differs was replaced by something else. Kept
    /// through a failed save, which clears <see cref="lastSave"/> (see <see cref="LivePreviewPolicy.KnownFileAfterSave"/>).
    /// </summary>
    private SavedEdit? knownFile;

    /// <summary>Which save a push tried to share, and whether locked parts are revealed — see <see cref="TickLockReveal"/>.</summary>
    private readonly LivePreviewShareState share = new();

    private long lastPreviewAt;

    /// <summary>
    /// Least time between previews while the brush is down; faster, the reloads queue and the character lags further behind.
    /// </summary>
    private const long PreviewIntervalMs = 150;

    internal PartsPanel(
        PenumbraBridge penumbra, CompositorService compositor, PartViewport viewport, LiveBrush liveBrush,
        TextureLoader textureLoader, UVRemapService uvRemap, Configuration config, CharacterFreeze freeze, IPluginLog log)
    {
        this.penumbra = penumbra;
        this.freeze = freeze;
        this.compositor = compositor;
        this.viewport = viewport;
        this.liveBrush = liveBrush;
        // A garment second skin draws smoothed out of our output is still the open model to the brush and Move tools.
        liveBrush.ManagedModelSource = compositor.GetManagedModelSource;
        preview = new LiveBrushPreview(penumbra, compositor, log);
        retarget = new BodyRetargetPanel(penumbra, uvRemap, path => textureLoader.LoadRawFile(null, path),
                                         config, log, GameFileExists);
        sizeSet = new SizeSetPanel(penumbra, uvRemap, path => textureLoader.LoadRawFile(null, path), config, log);
        hairPort = new HairPortPanel(path => textureLoader.LoadRawFile(null, path), log);
        refitMods = new RefitModService(penumbra, compositor, log);
        LiveBrushPreview.CleanUp(compositor.ManagedModFolder);
        // Last session's extracts of the game's body: a patch since then would make them stale, and the session is
        // the only clock that can outlast one.
        VanillaBodyCatalog.CleanUp();
        BakedBodyCatalog.CleanUp();
        partOfVertexFn = PartOfVertex;
        lockClickedFn = LockClickedOnCharacter;
        tickClickedFn = TickClickedOnCharacter;
        partTickedFn = PartTicked;
        partHeldFn = PartHeld;
        moveClickedFn = MoveClickedOnCharacter;
        polyClickedFn = PolygonClicked;
        polyPickableFn = PolygonPickable;
        moveTickedFn = MoveTicked;
        gizmoCaptureFn = () => tool switch
        {
            Tool.Move   => moveGizmo.Capturing,
            Tool.Rotate => rotateGizmo.Capturing,
            _           => scaleDrag.Capturing,
        };
        this.textureLoader = textureLoader;
        this.log = log;
        matcapConfig = config;
    }


    /// <summary>
    /// Drop the mod list so the next frame re-reads it — wired to the window's Refresh — and re-read the open mod: its
    /// switch record, switches deleted in Penumbra cleared (<see cref="ReconcileOpenMod"/>), its model if it changed.
    /// </summary>
    public void Refresh()
    {
        mods = null;
        ForgetShine(newModel: false);
        reconcilePending = true;
        userRefresh = true;
    }

    /// <summary>
    /// A mod renamed in Penumbra: the list is read again, and the open mod stays open under its new folder. Its files
    /// are relative to the mod root, which follows <see cref="modDir"/>, so the next save lands in the new folder.
    /// </summary>
    public void FollowMove(string oldDir, string newDir)
    {
        Refresh();
        modDir = ModMoveMigration.Follow(modDir, oldDir, newDir);
        lastRefitModDir = ModMoveMigration.Follow(lastRefitModDir, oldDir, newDir);
    }

    /// <summary>Every mod Penumbra knows, by folder → display name, less Proteus's own output mod.</summary>
    private Dictionary<string, string> LoadMods()
        => (penumbra.GetAllMods() ?? [])
            .Where(m => !string.Equals(m.Key, SidecarDiscoveryService.ManagedModDir,
                                       StringComparison.OrdinalIgnoreCase))
            .ToDictionary(m => m.Key, m => m.Value);

    /// <summary>Whether the last <see cref="Draw"/> drew the model viewer; the window grows itself when this turns on.</summary>
    public bool ShowingModel { get; private set; }

    /// <param name="fillHeight">Whether the model row may take all the height that is left. True only while
    /// the window is user-resizable.</param>
    /// <param name="reserveBelow">Height the window itself still needs under the tab content (its footer).</param>
    public void Draw(bool fillHeight, float reserveBelow)
    {
        frame.Begin();
        try
        {
            DrawCore(fillHeight, reserveBelow);
        }
        finally
        {
            frame.End(log, "Studio");
        }
    }

    /// <summary>Where the Studio's frame time goes — logged only for a frame slow enough to stall the game.</summary>
    private readonly FrameTimer frame = new();

    private void DrawCore(bool fillHeight, float reserveBelow)
    {
        var ps = Strings.Parts;
        ShowingModel = false;
        TickAutosave();
        frame.Mark("autosave");
        ConsumeApplySizes();
        // A mod made for a refit is switched on across frames; this is where it finishes and says so.
        if (refitMods.Pump() is { } madeMod) { status = PumpStatus(madeMod); statusIsError = false; }
        RedrawIfCopyEnabled();
        frame.Mark("apply sizes");

        // Asked for mid-frame by a refit's save or undo; done here, before anything this frame reads the model.
        if (refreshModelsPending)
        {
            refreshModelsPending = false;
            RefreshModels();
            frame.Mark("refresh models");
        }
        // The open model was replaced on disk (a size made again): read it again, once no stroke is under way.
        if (reopenModelPending && !Editing)
        {
            reopenModelPending = false;
            if (modelIndex >= 0 && ModRoot() is { } replacedIn)
            {
                EndLivePreview(refreshGame: true);
                ReopenKeepingStaged(replacedIn, null, reload: false);
            }
            frame.Mark("reopen model");
        }

        // Switches deleted in Penumbra: the open mod is checked when opened, on Refresh, and once Penumbra's edits settle.
        if (edits.TakeDue(modDir, Environment.TickCount64)) reconcilePending = true;
        RearmAfterBrush();
        if (reconcilePending)
        {
            ReconcileOpenMod();
            frame.Mark("reconcile");
        }

        // Asked for by Body size's "Open the … model"; opened here for the same reason as the refresh above.
        if (openModelPending is { } toOpen)
        {
            openModelPending = null;
            if (toOpen < models.Count && toOpen != modelIndex) SelectModel(toOpen);
        }

        // The game's own model of another race, asked for by Body size for the game's gear; opened here for the same reason.
        if (openGamePathPending is { } gamePathToOpen)
        {
            openGamePathPending = null;
            itemNames ??= ItemNames.Lookup(Plugin.DataManager, log);
            if (VanillaPick.From(gamePathToOpen, itemNames) is { } gameItem) OpenGameGear(gameItem);
        }

        ImGui.Spacing();
        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled(ps.Intro);
        ImGui.PopTextWrapPos();
        ImGui.Spacing();

        if (modDir == null && vanilla == null && !autoPicked)
        {
            autoPicked = true;
            AutoPickWorn();
            frame.Mark("auto-pick worn");
        }

        DrawLivePick();
        frame.Mark("live pick");

        // Always: the picker is how anything is opened, and it lists the game's own gear you are wearing as well as
        // your mods. Without it here, opening a piece of the game's gear would leave no way back to the mods.
        DrawModPicker();
        frame.Mark("mod picker");

        if (vanilla is { } item)
        {
            // No mod, so no model picker and nothing of the author's to warn about.
            DrawVanillaHeader(item);
            DrawStatus();
            frame.Mark("vanilla header");
        }
        else
        {
            if (modDir == null) return;

            if (modIsLegacy)
            {
                ImGui.Spacing();
                ImGui.PushTextWrapPos(0);
                ImGui.TextColored(ProteusStyle.Warn, ps.LegacyMod);
                ImGui.PopTextWrapPos();

                // Undo still offered: a legacy folder may carry switches an older Proteus wrote.
                DrawExisting();
                DrawStatus();
                return;
            }

            DrawExisting();
            frame.Mark("existing");
            DrawModelPicker();
            // Under the pickers: what a pick says must not move the list out from under the mouse.
            DrawStatus();
            frame.Mark("model picker + status");
            if (modelIndex < 0) return;
        }

        if (modelUnreadable)
        {
            ImGui.TextColored(ProteusStyle.Warn, ps.Unreadable);
            return;
        }
        if (parts == null) return;
        UpdateSkinMoves();

        ImGui.Separator();

        // Fill mode is stable only while the window is NOT auto-resizing; under AlwaysAutoResize the same expression grows
        // without bound, so non-fill frames keep a fixed height.
        // Fitting: the side panel's content measured last frame, plus the 4 px the fill branch takes off.
        float height = MathF.Max(ProteusStyle.S(360f), sidePanelContent + ProteusStyle.S(4f));
        if (fillHeight)
            height = MathF.Max(ImGui.GetContentRegionAvail().Y - reserveBelow - ProteusStyle.S(4f),
                               ProteusStyle.S(200f));

        // The window grows for the viewer only; controls alone fit the size it already is.
        ShowingModel = showModelView;
        HandleUndoShortcut();
        HandleBrushSizeKeys();

        // Three columns: the tools, the chosen tool's settings, then the model when it is shown.
        float toolsContent = 0f, settingsContent = 0f;
        using (var tools = ImRaii.Child("##partsTools", new Vector2(ToolColumnWidth(), height), true))
        {
            if (tools)
            {
                bool modelView = showModelView;
                if (ImGui.Checkbox(Strings.Parts.ShowModelView, ref modelView)) SwitchView(modelView);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Parts.ShowModelViewTip);
                if (!showModelView) DrawFreezeToggle();
                ImGui.Separator();

                DrawToolPicker();
                frame.Mark("tool picker");
                toolsContent = ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y + 2f;
            }
        }

        // Beside the model or the open part drawer it keeps a fixed width; alone it takes the rest of the row.
        ImGui.SameLine();
        float spacing = ImGui.GetStyle().ItemSpacing.X;
        float rowWidth = ImGui.GetContentRegionAvail().X;
        float settingsFixed = ProteusStyle.S(SidePanelWidth);
        // Measured only beside the model: without it the drawer takes the rest of the row, whatever its rows want.
        float drawerWanted = drawerOpen && showModelView ? WantedDrawerWidth(parts) : 0f;
        var cols = LayoutColumns(rowWidth, spacing, showModelView, drawerOpen, settingsFixed, drawerWanted,
                                 ProteusStyle.S(MinDrawerWidth), ProteusStyle.S(MinViewerWidth));
        using (var side = ImRaii.Child("##partsSide", new Vector2(cols.Settings, height), true))
        {
            if (side)
            {
                // Matcaps: a part or a colour row is what the matcap goes on (the row picker sits in the pane below).
                if (tool == Tool.Matcap)
                {
                    ProteusStyle.DisabledWrapped(Strings.Matcap.PickHint);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Matcap.RowOnlyTip);
                }
                if (DrawPartHeader(parts))
                {
                    drawerOpen = !drawerOpen;
                    if (!drawerOpen) drawerRequest.Closed();
                    else if (showModelView && DrawerOpenGrow(true, WantedDrawerWidth(parts), spacing,
                                            viewerRoom: rowWidth - settingsFixed - spacing,
                                            viewerNatural: height * PartViewport.DefaultAspect,
                                            scale: ProteusStyle.S(1f)) is { } grow)
                        drawerRequest.Opened(grow);
                }
                ImGui.Separator();
                frame.Mark("part list");

                if (tool == Tool.Navigate) DrawStaging();
                else if (tool == Tool.Matcap) DrawMatcaps();
                else if (tool == Tool.Retarget) DrawRetarget();
                else if (PartTool) DrawMove();
                else DrawBrush();
                frame.Mark($"tool {tool}");

                // Window-local, so it already counts any scroll; plus the panel's bottom padding and border.
                settingsContent = ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y + 2f;
            }
        }
        sidePanelContent = ControlsHeightFor(toolsContent, settingsContent);

        // Before the model, as the dropdown was: a row's hover is lit on the model the same frame.
        if (cols.Drawer > 0f)
        {
            ImGui.SameLine();
            DrawPartDrawer(parts, cols.Drawer, height);
            frame.Mark("part drawer");
        }

        if (showModelView)
        {
            ImGui.SameLine();
            DrawParts(height, cols.Viewer);
            frame.Mark("model view");
        }
        else
        {

            // Under Toggle Parts a click on the open garment ticks the part under it; a click on another worn garment opens that one.
            bool pickParts = TicksParts(tool);
            bool moving = PartTool;
            if (volume != null && brushBase != null
                && ArmedModelFile(vanilla?.GamePath ?? CopyNotDrawnOpen(), ModRoot(), models[modelIndex].File) is { } armed)
            {
                liveBrush.ArmBrush(armed, brushBase, volume, ActiveRadiusMm / 1000f, showWind: tool == Tool.Wind,
                                   mirror: MirrorNow, partOf: partOfVertexFn,
                                   lockClicked: moving ? moveClickedFn : pickParts ? tickClickedFn : lockClickedFn,
                                   pickParts: pickParts,
                                   partTicked: moving ? moveTickedFn : partTickedFn,
                                   tickedVersion: moving ? (movePolygons ? movePolysVersion
                                                            : moveAll ? AllNow().Version ^ AllTintSalt
                                                            : MoveVersion()) : TickedVersion(),
                                   moveGizmo: tool == Tool.Move ? moveGizmo : null,
                                   movePivot: moving ? MovePivot() : null,
                                   graftedGamePath: GraftedGamePath(),
                                   scaleDrag: tool == Tool.Scale ? scaleDrag : null,
                                   rotateGizmo: tool == Tool.Rotate ? rotateGizmo : null,
                                   partLocked: tool == Tool.Retarget ? partHeldFn : null,
                                   lockedVersion: tool == Tool.Retarget ? VersionOf(RetargetHolds) : 0,
                                   polygons: moving && movePolygons ? movePolys : null,
                                   polygonClicked: moving && movePolygons ? polyClickedFn : null,
                                   polygonPickable: moving && movePolygons ? polyPickableFn : null,
                                   moveFalloff: MoveFalloffNow(), grabBrush: tool == Tool.Grab,
                                   skinMoves: SkinMovesNow, showFlow: tool == Tool.Flow && flowLines);
                // Only while the brush is armed on a drawn model. On the first armed frame Problem has not been worked
                // out yet (the next LiveBrush.Update does that); a single wanted frame is absorbed by the 250 ms lapse.
                if (FreezesCharacter(tool) && liveBrush.Problem == null) freeze.Want();
            }
        }

        if (tool == Tool.Flow)
        {
            EnsureFlow();
            EnsureShine();
        }
        frame.Mark("arm live brush");
        PumpMove();
        PumpBrush();
        frame.Mark("move + brush");
        LiveBrushPreview.RememberManagedRoot(compositor.ManagedModFolder);   // Penumbra may have come up since startup
        TickLockReveal();
        TickLivePreview();
        frame.Mark("live preview");
    }

    /// <summary>
    /// Put the edit on the character when it has changed: throttled while the brush is down, at once when it is
    /// not (the settled stroke, an undo). Painting in the viewer needs none of this — the viewer is its preview.
    /// </summary>
    private void TickLivePreview()
    {
        // A matcap click preview owns the character's redirect while requested, building or shown.
        if (matcapPreview.Active) return;
        RetryOwedShare();
        if (showModelView || !previewDirty || preview.Busy) return;
        if (volume == null || brushBase == null || modelIndex < 0) { NoPreview(); return; }
        bool customizePart = TargetIsCustomizePart;
        // An imported piece is drawn inside a Proteus shell, so there is no game path to preview on; the save shows it.
        if (TargetIsContent) { NoPreview(); return; }

        // A part that does not reload in place: show the finished stroke once the brush is up, preview taken down first.
        if (preview.UnsupportedFor(customizePart))
        {
            if (Editing) return;
            NoPreview();
            previewHides = 0;
            if (preview.Active) preview.End(redraw: true);
            else compositor.RedrawForChangedModel("Studio parts");
            return;
        }

        long now = Environment.TickCount64;
        if (Editing && now - lastPreviewAt < PreviewIntervalMs) return;

        // Nowhere to show it: Push would refuse every frame, and every frame rebuild the model first.
        var gamePaths = OpenModelGamePaths();
        if (gamePaths.Count == 0) { NoPreview(); return; }

        int hides = WantedHides();

        // Settled and saved: show the saved file itself, shared under the Penumbra root so sync pairs get the edit too.
        // Mid-edit previews stay private — a pair is sent finished saves, not every step of a stroke.
        if (LivePreviewPolicy.ShouldShare(Editing, brushChangedAt >= 0, hides != 0, savedMatches: true)
            && CurrentSave() is { } saved)
        {
            var token = ShareToken(saved);
            if (preview.PushShared(saved, gamePaths) == LiveBrushPreview.PushResult.Refused) return;
            share.SharePushed(saved.Stamp, token);
            previewDirty = false;
            previewHides = 0;
            lastPreviewAt = now;
            previewPushes++;
            return;
        }

        byte[] bytes;
        try
        {
            bytes = MeshVolumeService.Inflate(brushBase, volume).Model;
            if (hides != 0 && HiddenOnCharacter(hides) is { } hidden) ModelPartHider.Hide(bytes, volume.Spans, hidden);
        }
        catch (Exception ex)
        {
            log.Warning("[Proteus] live brush: preview could not build the model: {0}", ex.Message);
            NoPreview();
            return;
        }

        if (preview.Push(bytes, gamePaths, customizePart))
        {
            share.NotSharing();
            previewDirty = false;
            previewHides = hides;
            lastPreviewAt = now;
            previewPushes++;
        }
    }

    /// <summary>The preview owed is not going to be pushed: nothing owed, and no share either.</summary>
    private void NoPreview()
    {
        previewDirty = false;
        share.NotSharing();
    }

    /// <summary>
    /// <see cref="VersionOf"/> the brush locks the preview on the character leaves out; 0 when it hides nothing, or when
    /// there is no preview. Compared with <see cref="WantedHides"/> so a preview is pushed only when what it should
    /// hide has changed: a push reloads the gear, or redraws the character where that cannot be done in place.
    /// </summary>
    private int previewHides;

    /// <summary>What <see cref="previewHides"/> should be under the current tool and locks, unless they are revealed.</summary>
    private int WantedHides() => share.Revealed ? 0 : LockedHides();

    /// <summary>What the tool and locks would leave off the character, revealed or not.</summary>
    private int LockedHides()
    {
        if (!HidesLocked || parts == null || TargetIsContent || preview.UnsupportedFor(TargetIsCustomizePart)) return 0;
        var locks = BrushLocks;
        return locks.Count == 0 ? 0 : VersionOf(locks) | 1;   // never 0, which means "nothing hidden"
    }

    /// <summary>Queue a preview when the one on the character hides other parts than it should.</summary>
    private void SyncHiddenPreview()
    {
        if (WantedHides() != previewHides) previewDirty = true;
    }

    /// <summary>
    /// The character and a sync pair draw the same file, so while locked parts are hidden the pair can't be sent the
    /// saved model. Hiding only matters while the brush is on the garment: left idle off it for
    /// <see cref="LivePreviewPolicy.LockRevealIdleMs"/>, the parts come back and the saved model is shared; the brush
    /// back on the garment, or an edit, puts them away again.
    /// </summary>
    private void TickLockReveal()
    {
        if (showModelView) return;
        var step = share.Tick(Environment.TickCount64, Editing, liveBrush.Hovering, brushChangedAt >= 0, LockedHides(),
                              hidingOnCharacter: previewHides != 0, savedMatches: () => CurrentSave() != null);
        if (step == LivePreviewShareState.RevealStep.None) return;
        if (step == LivePreviewShareState.RevealStep.Reveal)
            log.Debug("[Proteus] live brush: locked parts shown again while idle, to share the saved model");
        SyncHiddenPreview();
    }

    /// <summary><see cref="lastSave"/> when the open model's file on disk is still exactly that save; otherwise null.</summary>
    private SavedEdit? CurrentSave()
    {
        if (lastSave is not { } save || modelIndex < 0 || modelIndex >= models.Count || TargetIsContent) return null;
        try
        {
            var fi = new FileInfo(save.FullPath);
            return fi.Exists && save.Matches(modDir, models[modelIndex].File, fi.Length, fi.LastWriteTimeUtc) ? save : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;   // asked several times a second: not knowing just means not sharing
        }
    }

    /// <summary>The open model's file as it stands now, to be shared; null when it can't be read.</summary>
    private SavedEdit? RecordSave(string root, string rel)
    {
        if (modDir == null) return null;
        try
        {
            var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            var fi = new FileInfo(full);
            return fi.Exists ? new SavedEdit(modDir, rel, full, fi.Length, fi.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                      or NotSupportedException)
        {
            log.Debug("[Proteus] live brush: could not stat {0} to share it: {1}", rel, ex.Message);
            return null;
        }
    }

    /// <summary>What a share depends on: the save, and whether the managed mod is there to share it in.</summary>
    private string ShareToken(SavedEdit? save)
    {
        bool managed = compositor.ManagedModFolder is { } dir && File.Exists(Path.Combine(dir, PenumbraModMeta.MetaFile));
        return $"{save?.Stamp}|{managed}";
    }

    /// <summary>
    /// A share that ended up private (no managed mod yet, a failed copy) is pushed again once what it waited on changes —
    /// checked about once a second, never retried on the same answer.
    /// </summary>
    private void RetryOwedShare()
    {
        if (previewDirty || preview.Busy || matcapPreview.Active) return;
        // Neither shows the saved file: a refit preview, or a part that is redrawn rather than previewed.
        if (tool == Tool.Retarget || preview.UnsupportedFor(TargetIsCustomizePart)) return;
        if (share.OwedShareDue(Environment.TickCount64, preview.SharedStamp, () => ShareToken(CurrentSave())))
            previewDirty = true;
    }

    // HiddenOnCharacter's last answer, for the locks and model it was worked out for.
    private HashSet<PolygonSelection.Key>? hiddenKeys;
    private int hiddenKeysVersion;
    private ModelParts? hiddenKeysModel;

    /// <summary>
    /// Under the brushes and the Move tools, the polygons of the locked parts, which the preview leaves off the character
    /// so what they cover can be seen, picked and brushed — as the model view leaves them out. Null when nothing is to
    /// be hidden. Only the preview: the save writes every part. Kept between pushes, which come every few frames
    /// during a stroke, until <paramref name="version"/> (<see cref="WantedHides"/>) or the model changes.
    /// </summary>
    private HashSet<PolygonSelection.Key>? HiddenOnCharacter(int version)
    {
        if (parts == null) return null;
        if (hiddenKeysVersion == version && ReferenceEquals(hiddenKeysModel, parts)) return hiddenKeys;

        var locks = BrushLocks;
        var hidden = new HashSet<PolygonSelection.Key>();
        foreach (var part in parts.Parts)
        {
            if (!locks.Contains(part.Label) || IsSkin(part)) continue;
            for (int t = 0; t + 2 < part.Triangles.Length; t += 3)
                hidden.Add(PolygonSelection.Key.Of(part.Triangles[t], part.Triangles[t + 1], part.Triangles[t + 2]));
        }
        hiddenKeys = hidden.Count > 0 ? hidden : null;
        hiddenKeysVersion = version;
        hiddenKeysModel = parts;
        return hiddenKeys;
    }

    /// <summary>
    /// The tool leaves the brush locks' parts undrawn: every tool that honours them. Not Toggle Parts, which locks
    /// nothing, nor Body size, whose holds are a set of their own and are refitted with the rest.
    /// </summary>
    private bool HidesLocked => tool is not (Tool.Navigate or Tool.Retarget or Tool.Matcap);

    /// <summary>Counts the previews pushed, so a grab can tell whether the character saw any of it mid-drag.</summary>
    private int previewPushes;

    /// <summary>
    /// A brush stroke, a move drag or a grab is under way — the edit is still changing under the user's hand. A grab
    /// counts until it is ended, even on a frame its surface has already stopped reporting the button. So does a stroke:
    /// on the character the button comes up a frame before the stroke is closed, and an undo in that gap would be
    /// recorded under the stroke still open.
    /// </summary>
    private bool Editing => Surface.Painting || volume is { Moving: true } or { Grabbing: true } or { StrokeOpen: true };

    /// <summary>The model being edited is hair, face, ears or tail rather than gear — reloaded a different way.</summary>
    private bool TargetIsCustomizePart
        => modelIndex >= 0 && modelIndex < models.Count && LiveBrushPreview.IsCustomizePart(models[modelIndex].GamePath);

    /// <summary>Take the preview off the character, so it draws the mod's own (saved) file again.</summary>
    /// <param name="keepMatcapWanted">A matcap click preview still follows the ticks (they just don't allow one now).</param>
    private void EndLivePreview(bool refreshGame, bool keepMatcapWanted = false)
    {
        previewDirty = false;
        previewHides = 0;
        share.Reset();
        matcapPending = null;
        // The glass line describes a shown preview (or, set after this by Finish, the Apply that just converted one).
        matcapRowGlass = false;
        matcapRowGlassTriangles = 0;
        matcapPreview.Ended(keepMatcapWanted);
        preview.End(redraw: refreshGame);
    }

    /// <summary>The tab is being left, closed or torn down: save anything waiting and take the preview down.</summary>
    /// <param name="refreshGame">False on teardown, when nothing should be poked beyond landing the file.</param>
    public void Leave(bool refreshGame = true)
    {
        // Torn down with an accessory still being written: its output is rolled back rather than registered later.
        if (!refreshGame && accessoryJob != null) accessoryCancelled = true;
        if (!refreshGame) shineTornDown = true;   // a texture being written is finished or not begun; nothing follows it
        FinishMove(refreshGame);   // a drag cut off by leaving still counts, and still undoes
        FlushPending(refreshGame);
        EndLivePreview(refreshGame);
        retarget.Clear();     // its preview has just been taken down, so its plan no longer matches what is drawn
        autoPicked = false;   // the next visit may find different gear on
    }

    /// <summary>
    /// What is open, when it is the game's own gear: which piece, and where a change will be saved — before anything
    /// is. Under Body size also what a refit of the game's gear costs, said BEFORE the refit runs, because for the
    /// game's own models these are near-certain rather than occasional — its gear carries shape keys and lower detail
    /// levels that no refit can carry over.
    /// </summary>
    private void DrawVanillaHeader(VanillaPick item)
    {
        var ps = Strings.Parts;
        ImGui.Spacing();
        ImGui.TextColored(ProteusStyle.Accent, ps.VanillaHeader);
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(string.Format(ps.VanillaOpenFmt, item.Label));
        foreach (var (note, warn) in VanillaNotes(tool == Tool.Retarget, item.Refittable, item.ItemName))
        {
            ImGui.Spacing();
            if (warn) ImGui.TextColored(ProteusStyle.Warn, note);
            else ImGui.TextDisabled(note);
        }
        ImGui.PopTextWrapPos();
        ImGui.Spacing();
    }

    /// <summary>
    /// Choosing a garment by clicking it on the character: on while painting on the character with Toggle Parts
    /// selected or nothing open to brush yet. Off under a brush with a model open, so a stroke cannot swap the model.
    /// </summary>
    private void DrawLivePick()
    {
        if (showModelView || penumbra.GetModDirectory() is not { } modsRoot) return;
        if (tool != Tool.Navigate && tool != Tool.Retarget && volume != null) return;
        liveBrush.ArmPick(modsRoot, OnLivePicked);
        ImGui.TextDisabled(Strings.Parts.LivePickGameTip);
        ImGui.Spacing();
    }

    /// <summary>
    /// Open the model of the chosen mod that the character is wearing, in <see cref="AutoPickWorn"/>'s slot order.
    /// Nothing is chosen when the mod is not being worn.
    /// </summary>
    private void SelectWornModel()
    {
        if (modDir == null || models.Count == 0) return;
        var worn = WornFiles()
            .Where(w => string.Equals(w.Mod, modDir, StringComparison.OrdinalIgnoreCase))
            .Select(w => w.Rel)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (worn.Count == 0) return;

        int best = -1, bestRank = int.MaxValue;
        for (int i = 0; i < models.Count; i++)
        {
            if (!worn.Contains(models[i].File.Replace('\\', '/'))) continue;
            int rank = Array.FindIndex(AutoPickSlots, s => models[i].GamePath.EndsWith(s, StringComparison.OrdinalIgnoreCase));
            if (rank < 0) rank = AutoPickSlots.Length;
            if (rank < bestRank) { best = i; bestRank = rank; }
        }
        if (best >= 0) SelectModel(best);
    }

    /// <summary>Tried once per visit to the tab, so a choice the user clears is not forced back on them.</summary>
    private bool autoPicked;

    /// <summary>Which worn slot to open first when the tab is entered with nothing chosen: body, then legs.</summary>
    private static readonly string[] AutoPickSlots = ["_top.mdl", "_dwn.mdl", "_glv.mdl", "_sho.mdl", "_met.mdl"];

    /// <summary>
    /// Open the garment most likely to need a fix: the worn chest piece if it comes from a mod, else legs, hands, feet
    /// and head, at the exact file the character is wearing.
    /// </summary>
    private void AutoPickWorn()
    {
        if (penumbra.GetModDirectory() is not { } root
            || penumbra.GetActivePlayerModelFiles() is not { } files
            || penumbra.GetActivePlayerModelGamePaths() is not { } gamePaths)
            return;

        string? best = null;
        int bestRank = int.MaxValue;
        foreach (var file in files)
        {
            if (!gamePaths.TryGetValue(BodyShapeReader.PathKey(file), out var gamePath)) continue;
            int rank = Array.FindIndex(AutoPickSlots, s => gamePath.EndsWith(s, StringComparison.OrdinalIgnoreCase));
            if (rank < 0 || rank >= bestRank) continue;
            if (!HatCompatService.InMods(file, root, out var modRoot, out _)) continue;
            if (string.Equals(Path.GetFileName(modRoot), SidecarDiscoveryService.ManagedModDir, StringComparison.OrdinalIgnoreCase))
                continue;
            best = file;
            bestRank = rank;
        }
        if (best != null) OnLivePicked(best);
    }

    /// <summary>A garment was clicked on the character (or chosen for them on entry): open its mod and model.</summary>
    private void OnLivePicked(string file)
    {
        // The garment being brushed, drawn from its preview: nothing new to open.
        if (LiveBrushPreview.IsPreviewFile(file)) return;
        if (penumbra.GetModDirectory() is not { } modsRoot) return;
        if (!HatCompatService.InMods(file, modsRoot, out var modRoot, out var rel))
        {
            // Not under the mods root: the game's own gear, whose resource name is the game path it is drawn from.
            string gamePath = BodyShapeReader.PathKey(file);
            itemNames ??= ItemNames.Lookup(Plugin.DataManager, log);
            if (VanillaPick.From(gamePath, itemNames) is { } item) OpenGameGear(item);
            // Horns and ears open only under Matcaps: no other tool knows what to do with a character part.
            else if (tool == Tool.Matcap && VanillaPick.FromCharacterPart(gamePath) is { } ear) OpenGameGear(ear);
            else if (tool == Tool.Retarget) OpenVanilla(gamePath);   // says why it can't be refitted
            return;
        }

        var dir = Path.GetFileName(modRoot);
        // Our own output mod is rebuilt on every composite, so edits there are thrown away; the clicked shell's garment is
        // edited in the mod it was imported from.
        if (string.Equals(dir, SidecarDiscoveryService.ManagedModDir, StringComparison.OrdinalIgnoreCase))
        {
            // Under Matcaps a face drawn through the face overlay's rewrite is not the face to edit: say how to reach it.
            status = tool == Tool.Matcap && MatcapPanelModel.IsManagedFaceRewrite(file)
                ? Strings.Matcap.FaceOverlayOn : Strings.Parts.LivePickedShell;
            statusIsError = false;
            return;
        }
        if (!string.Equals(dir, modDir, StringComparison.OrdinalIgnoreCase)) SelectMod(dir);

        var wanted = rel.Replace('\\', '/');
        int index = models.FindIndex(m => string.Equals(m.File.Replace('\\', '/'), wanted, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            status = string.Format(Strings.Parts.LivePickedNotListedFmt, Path.GetFileName(file));
            statusIsError = true;
            return;
        }
        if (index != modelIndex) SelectModel(index);
    }

    /// <summary>Width of the tool panel left of the model, before UI scaling.</summary>
    private const float SidePanelWidth = 250f;

    /// <summary>How tall the side panel's controls came out last frame, scaled.</summary>
    private float sidePanelContent;

    /// <summary>How tall the tab's controls need to be, so the window can fit itself again when they grow.</summary>
    public float ControlsHeight => sidePanelContent;

    /// <summary>The part drawer's width bounds, and the least the model keeps beside it, before UI scaling.</summary>
    private const float MinDrawerWidth = 240f, MaxDrawerWidth = 440f, MinViewerWidth = 200f;

    /// <summary>How far an island's row sits in from its submesh's, before UI scaling.</summary>
    private const float IslandIndent = 12f;

    /// <summary>
    /// Whether the part list is open beside the settings. For the session only: it starts closed, as the dropdown it
    /// replaced did, and is no setting to keep.
    /// </summary>
    private bool drawerOpen;

    private readonly DrawerRequest drawerRequest = new();

    /// <summary>The drawer opened or closed since last asked, so the window can widen for it or give the width back.</summary>
    internal DrawerRequest.Pending? TakeDrawerRequest() => drawerRequest.Take();

    /// <summary>Widths of the settings pane, the part drawer and the model in one Studio row; 0 for one not drawn.</summary>
    internal readonly record struct StudioColumns(float Settings, float Drawer, float Viewer);

    /// <summary>
    /// Lay the row out right of the tools: the settings at their fixed width, then the drawer when open, then the
    /// model when shown. The drawer is as wide as it wants up to what leaves the model <paramref name="minViewer"/>,
    /// and no narrower than <paramref name="minDrawer"/>. A drawn column never gets 0 or less, which ImGui would read
    /// as "fill the rest" and let it swallow the next.
    /// </summary>
    internal static StudioColumns LayoutColumns(float rowWidth, float itemSpacing, bool showModelView, bool drawerOpen,
                                                float settingsWidth, float drawerWanted, float minDrawer, float minViewer)
    {
        if (!showModelView)
            return drawerOpen
                ? new StudioColumns(settingsWidth, MathF.Max(rowWidth - settingsWidth - itemSpacing, 1f), 0f)
                : new StudioColumns(MathF.Max(rowWidth, 1f), 0f, 0f);
        if (!drawerOpen)
            return new StudioColumns(settingsWidth, 0f, MathF.Max(rowWidth - settingsWidth - itemSpacing, 1f));

        float room = rowWidth - settingsWidth - 2f * itemSpacing;
        float drawer = MathF.Max(MathF.Min(drawerWanted, room - minViewer), MathF.Min(minDrawer, drawerWanted));
        drawer = MathF.Max(MathF.Min(drawer, room - 1f), 1f);
        return new StudioColumns(settingsWidth, drawer, MathF.Max(room - drawer, 1f));
    }

    /// <summary>The drawer's width for its widest row and its padding, within the bounds.</summary>
    internal static float DrawerWidth(float widestRow, float horizontalPadding, float min, float max)
        => Math.Clamp(widestRow + horizontalPadding, min, max);

    /// <summary>
    /// The height the window fits itself to: the tools' and the settings', never the drawer's rows, which scroll
    /// inside it rather than stretching the window.
    /// </summary>
    internal static float ControlsHeightFor(float toolsContent, float settingsContent) => MathF.Max(toolsContent, settingsContent);

    /// <summary>
    /// How much wider the window should be, unscaled, for the drawer just opened: what it takes beyond the room already
    /// free beside a model its height holds narrower than its column. Null with the model view off, where the drawer
    /// takes the settings' spare width and the window has no model to keep the size of.
    /// </summary>
    internal static float? DrawerOpenGrow(bool showingModel, float drawerWanted, float itemSpacing,
                                          float viewerRoom, float viewerNatural, float scale)
    {
        if (!showingModel) return null;
        float free = MathF.Max(viewerRoom - viewerNatural, 0f);
        return MathF.Max(drawerWanted + itemSpacing - free, 0f) / scale;
    }

    /// <summary>
    /// Ctrl+Z takes back the last brush stroke, saving and redrawing at once. Only while this tab has the keyboard
    /// (see <see cref="ShortcutsHaveTheKeyboard"/>), never mid-stroke and never while picking parts.
    /// </summary>
    private void HandleUndoShortcut()
    {
        bool pressed = undoKey.Poll();   // every frame — see HeldKey
        if (!pressed || !PaintTool || volume is not { CanUndo: true } vol || Editing || UndoRunning) return;
        var io = ImGui.GetIO();
        if (!io.KeyCtrl || !ShortcutsHaveTheKeyboard()) return;

        vol.Undo();
        AfterBrushEdit();
        SaveBrush();
    }

    private readonly HeldKey undoKey = new(KeyPoll.VkZ, repeat: false);
    private readonly HeldKey growKey = new(KeyPoll.VkRightBracket, repeat: true);
    private readonly HeldKey shrinkKey = new(KeyPoll.VkLeftBracket, repeat: true);

    /// <summary>
    /// Whether a key pressed now is meant for this tab: the game is foreground, no text box has the keyboard, and
    /// this window is focused or hovered, or (painting on the character) no window is focused at all.
    /// </summary>
    private bool ShortcutsHaveTheKeyboard()
    {
        if (ImGui.GetIO().WantTextInput || !KeyPoll.GameHasFocus()) return false;
        return ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)
            || ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows)
            || (!showModelView && !ImGui.IsWindowFocused(ImGuiFocusedFlags.AnyWindow));
    }

    /// <summary>The brush size slider's range, in millimetres — down to a millimetre for sculpting a face.</summary>
    internal const float MinBrushMm = 1f, MaxBrushMm = 300f;

    /// <summary>
    /// <c>[</c> and <c>]</c> shrink and grow the current tool's brush by a proportion, Shift for fine steps; held,
    /// they repeat. Gated by <see cref="ShortcutsHaveTheKeyboard"/>.
    /// </summary>
    private void HandleBrushSizeKeys()
    {
        bool grow = growKey.Poll(), shrink = shrinkKey.Poll();   // every frame — see HeldKey
        if (!grow && !shrink) return;
        // Not mid-grab: the grab measured its reach when it took hold, and a ring drawn at a new size would lie.
        if (!PaintTool || volume == null || volume.Grabbing) return;
        var io = ImGui.GetIO();
        if (io.KeyCtrl || !ShortcutsHaveTheKeyboard()) return;

        float step = io.KeyShift ? 1.03f : 1.15f;
        float size = ActiveRadiusMm;
        if (grow) size *= step;
        if (shrink) size /= step;
        size = Math.Clamp(size, MinBrushMm, MaxBrushMm);
        if (size == ActiveRadiusMm) return;

        ActiveRadiusMm = size;
        viewport.Recolour();
    }

    /// <summary>A button size spanning the rest of the current row at the normal button height.</summary>
    private static Vector2 FullWidth() => new(ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight());

    // ── pickers ─────────────────────────────────────────────────────────────

    private void DrawModPicker()
    {
        var ps = Strings.Parts;
        // Proteus's own output mod is left out: it is rebuilt on every composite, so an edit written into it does not last.
        mods ??= LoadMods();

        var width = ProteusStyle.S(340f);
        ImGui.SetNextItemWidth(width);

        // BeginCombo applies its own row limit only when no size constraint is given, so the height cap must be explicit.
        var popupMaxH = ImGui.GetTextLineHeightWithSpacing() * 18 + ImGui.GetStyle().WindowPadding.Y * 2;
        ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0), new Vector2(width * 2.2f, popupMaxH));

        // A mod made a moment ago for the game's gear is not in Penumbra's list until it has loaded; its folder is
        // its name less punctuation, which is near enough for those few frames.
        var current = vanilla is { } open ? open.Label
                    : modDir != null && mods.TryGetValue(modDir, out var name) ? name
                    : modDir ?? ps.PickMod;
        if (!ImGui.BeginCombo(ps.Mod + "##partsMod", current)) return;

        // SetKeyboardFocusHere targets the NEXT item submitted, so it has to sit immediately before it.
        bool appearing = ImGui.IsWindowAppearing();
        if (appearing)
        {
            modFilter = "";
            // Once per open, not per frame: an IPC round trip over every loaded resource.
            equippedMods = EquippedModDirectories();
            equippedGameGear = EquippedGameGear();
            // The mod list too, so a mod installed since the tab was first drawn is listed.
            mods = LoadMods();
        }
        ImGui.SetNextItemWidth(-1);
        if (appearing) ImGui.SetKeyboardFocusHere();
        ImGui.InputTextWithHint("##partsFilter", Strings.Export.FilterHint, ref modFilter, 64);
        ImGui.Separator();

        // The game's own gear the character is wearing, first of all and in the green worn things are shown in.
        // It is not a mod, but it is the answer to "what am I wearing that I could change", which is what this list
        // is for.
        int shown = 0;
        bool anyGame = false;
        foreach (var item in equippedGameGear)
        {
            if (modFilter.Length > 0 && !item.Label.Contains(modFilter, StringComparison.OrdinalIgnoreCase)
                                     && !item.SetTag.Contains(modFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            anyGame = true;
            shown++;
            bool pickedGame;
            using (ImRaii.PushColor(ImGuiCol.Text, ProteusStyle.Ok))
                pickedGame = ImGui.Selectable($"{item.Label}  {ps.VanillaWornSuffix}##game_{item.GamePath}",
                                              vanilla?.GamePath == item.GamePath);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.VanillaWornTip);
            if (pickedGame && vanilla?.GamePath != item.GamePath) OpenGameGear(item);
        }
        if (anyGame) ImGui.Separator();

        // Worn mods first, then everything else, each alphabetical.
        bool anyEquippedShown = false, separated = false;
        foreach (var (dir, label) in mods
                     .OrderBy(m => equippedMods.Contains(m.Key) ? 0 : 1)
                     .ThenBy(m => m.Value, StringComparer.OrdinalIgnoreCase))
        {
            // Folder as well as name: the two routinely differ.
            if (modFilter.Length > 0
                && label?.Contains(modFilter, StringComparison.OrdinalIgnoreCase) != true
                && dir?.Contains(modFilter, StringComparison.OrdinalIgnoreCase) != true)
                continue;

            bool worn = equippedMods.Contains(dir);
            if (worn) anyEquippedShown = true;
            else if (anyEquippedShown && !separated) { ImGui.Separator(); separated = true; }

            shown++;
            // ##dir: two mods can share a display name, and duplicate ImGui ids would route the click to the wrong row.
            bool picked;
            using (ImRaii.PushColor(ImGuiCol.Text, ProteusStyle.Ok, worn))
                picked = ImGui.Selectable($"{label}##{dir}", dir == modDir);
            if (picked && dir != modDir)
            {
                SelectMod(dir);
                SelectWornModel();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(dir);
        }
        if (shown == 0)
            ImGui.TextDisabled(string.Format(Strings.Export.NoMatchFmt, modFilter));

        ImGui.EndCombo();
    }

    /// <summary>Mod folders supplying a model the character is drawing right now — see
    /// <see cref="EquippedModDirectories"/>. Refreshed each time the mod picker opens.</summary>
    private HashSet<string> equippedMods = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Equipment the character is wearing that no mod provides — the game's own. Refreshed each time the mod picker
    /// opens, for the same reason the worn mods are: it is an IPC round trip over every loaded resource.
    /// </summary>
    private List<VanillaPick> equippedGameGear = [];

    /// <summary>
    /// Which pieces of the game's own gear the character has on: every drawn equipment model that resolves to
    /// itself, which is Penumbra's way of saying nothing redirects it.
    /// </summary>
    private List<VanillaPick> EquippedGameGear()
    {
        var found = new List<VanillaPick>();
        if (penumbra.GetActivePlayerModelPaths() is not { } drawn) return found;
        itemNames ??= ItemNames.Lookup(Plugin.DataManager, log);

        foreach (string path in drawn.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if ((VanillaPick.From(path, itemNames) ?? (tool == Tool.Matcap ? VanillaPick.FromCharacterPart(path) : null)) is not { } pick)
                continue;

            // An unredirected path echoes back. A redirect to a file that is not there is not a redirect at all.
            var resolved = penumbra.ResolvePlayer(path);
            if (resolved != null && !string.Equals(resolved, path, StringComparison.OrdinalIgnoreCase)
                                 && File.Exists(resolved)) continue;

            found.Add(pick);
        }
        return found;
    }

    /// <summary>
    /// Which installed mods the character is wearing, by folder: every mod a loaded model file is read from.
    /// Empty rather than null when Penumbra cannot answer.
    /// </summary>
    private HashSet<string> EquippedModDirectories()
    {
        var worn = WornFiles().Select(w => w.Mod).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // An imported garment is drawn out of our output mod; the composite records which mods it cut content from.
        foreach (var dir in (IEnumerable<string>?)mods?.Keys ?? [])
            if (compositor.GetLiveContentModels(dir) is { Count: > 0 })
                worn.Add(dir);
        return worn;
    }

    /// <summary>Files inside this mod that the character is drawing, relative to the mod root with forward
    /// slashes — the spelling <see cref="PenumbraModMeta.Redirect.File"/> is compared in. Refreshed each
    /// time the model picker opens.</summary>
    private HashSet<string> wornModels = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every loaded model file that lives in a mod, as the mod's folder name and the file's path inside it — and, for a
    /// ring our second skin is appended into, the mod that supplies the ring (see <see cref="WornModelCredit"/>).
    /// Empty when Penumbra cannot answer, so both pickers fall back to plain lists.
    /// </summary>
    private List<(string Mod, string Rel)> WornFiles()
    {
        if (penumbra.GetModDirectory() is not { } root || penumbra.GetActivePlayerModelFiles() is not { } files)
            return [];

        // Fetched only if one of the drawn files is ours: a character Proteus draws nothing for pays no second walk.
        Dictionary<string, string>? gamePaths = null;
        bool asked = false;
        string? GamePathOf(string file)
        {
            if (!asked) { gamePaths = penumbra.GetActivePlayerModelGamePaths(); asked = true; }
            return gamePaths != null && gamePaths.TryGetValue(BodyShapeReader.PathKey(file), out var g) ? g : null;
        }

        // A ring we append into, or a garment we republish smoothed, is credited to the mod it really comes from.
        var found = WornModelCredit.Credit(files, root, GamePathOf, compositor.GetManagedModelSource);

        // Imported models worn through our shell, which the walk above cannot see. See CompositorService.GetLiveContentModels.
        if (modDir != null && compositor.GetLiveContentModels(modDir) is { } content)
            foreach (var rel in content)
                found.Add((modDir, rel));
        return found;
    }

    private void SelectMod(string dir)
    {
        FinishMove();
        FlushPending();   // before modDir changes, which the save needs to find the file
        reopenModelPending = false;
        EndLivePreview(refreshGame: true);
        brushChangedAt = -1;
        lastSave = null;
        knownFile = null;
        movePart = null;
        ClearPolygons(forgetModel: true);
        ReleaseHandles();
        ForgetMoveFalloff();
        retarget.Clear();
        modDir = dir;
        // Opening a mod's model ends whatever piece of the game's own gear was open, header, gating and all.
        vanilla = null;
        modelIndex = -1;
        parts = null;
        modelUnreadable = false;
        modIsLegacy = false;
        ticked.Clear();
        expanded.Clear();
        pending.Clear();
        writeError = null;

        models = [];
        modelLabels = [];
        redirects = [];
        status = null;
        var root = ModRoot();
        if (root == null) return;

        existing = MeshToggleService.ReadRecord(root);
        brushSaved = MeshVolumeService.PatchedCount(root);

        // A pre-v4 folder is read-only to Proteus, so nothing is listed. No wait on the draw thread; a write still checks.
        modIsLegacy = PenumbraModMeta.IsLegacyFolder(root, waitIfHeld: false);
        if (modIsLegacy) return;

        // Switches the user deleted in Penumbra since this mod was last open are cleared at the top of the next frame.
        reconcilePending = true;
        reconcileAfterBrush = false;

        // Models the mod PUBLISHES: a published model carries the game path its item's IMC identity is read from.
        redirects = PenumbraModMeta.ReadAllRedirects(root);

        models = PublishedModels(redirects);

        // An imported pack's garments publish nothing, so they are listed from the sidecar, after the published ones.
        models.AddRange(ContentModels(root, contentFiles));
        modelLabels = ModelLabels(models);
    }

    /// <summary>Set by a refit's save or undo; <see cref="Draw"/> re-reads the model list at the top of the next frame.</summary>
    private bool refreshModelsPending;

    /// <summary>
    /// A mod's models changed from outside the Studio (the QA test harness's refit or restore): if it is the open one,
    /// re-read the model list at the top of the next frame, as the Studio's own size set does. Framework thread.
    /// </summary>
    internal void NoteModelsChanged(string dir)
    {
        if (string.Equals(dir, modDir, StringComparison.OrdinalIgnoreCase)) refreshModelsPending = true;
    }

    /// <summary>The open model was replaced on disk: <see cref="Draw"/> reads it again at the top of a coming frame.</summary>
    private bool reopenModelPending;

    /// <summary>Whether the open model's file is no longer the one opened or last saved here. Never true of an imported
    /// piece, whose file is only re-read on Refresh.</summary>
    private bool OpenFileReplaced(string root, string rel)
        => ShouldReopen(false, TargetIsContent, false, knownFile, RecordSave(root, rel));

    /// <summary>
    /// The open model was replaced: an edit still waiting belongs to the old one, and saving it would write the old model
    /// back over the new (#182), so it is dropped, and said. Only noted for a reopen: this can run inside
    /// <see cref="SelectModel"/>.
    /// </summary>
    private void DropReplacedEdit(string rel)
    {
        reopenModelPending = true;
        if (brushChangedAt < 0) return;
        brushChangedAt = -1;
        status = Strings.Parts.BrushEditDropped;
        statusIsError = true;
        log.Warning("[Proteus] brush: {0} was replaced on disk; the unsaved edit was dropped", rel);
    }

    /// <summary>A brush edit was saved just before the refit's save now running, which may replace the file it went into.
    /// Good for that one save.</summary>
    private bool editBeforeRefitSave;

    /// <summary>
    /// Before a refit's save writes into the mod (#249): the waiting brush edit goes in first, so the save retires all of the
    /// brush's work on the file or none. False, and said, when the save must not run.
    /// </summary>
    private bool BeforeRefitSave()
    {
        editBeforeRefitSave = false;
        if (vanilla != null) return true;
        if (applySizesTask != null || shineJob != null)
        {
            status = applySizesTask != null ? Strings.Parts.BrushApplySizesRunning : Strings.Parts.FlowShineWorking;
            statusIsError = true;
            return false;
        }
        bool edited = brushChangedAt >= 0;
        if (!FlushPending()) return false;   // the brush save said why
        // Replaced on disk: what was previewed was made from a model that is gone.
        if (reopenModelPending || (modelIndex >= 0 && ModRoot() is { } root && OpenFileReplaced(root, models[modelIndex].File)))
        {
            if (!reopenModelPending || status != Strings.Parts.BrushEditDropped)
            {
                status = Strings.Parts.RetargetModelReplaced;
                statusIsError = true;
            }
            reopenModelPending = true;
            return false;
        }
        editBeforeRefitSave = edited;
        return true;
    }

    /// <summary>After a refit's save or undo: when it replaced the open model, a brush edit on it is gone. Added to the
    /// status, which holds the save's own message. <see cref="RefreshModels"/> opens the new model.</summary>
    private void SayEditReplaced()
    {
        bool edited = editBeforeRefitSave || brushChangedAt >= 0;
        editBeforeRefitSave = false;
        if (!edited || vanilla != null || modelIndex < 0 || ModRoot() is not { } root
            || !OpenFileReplaced(root, models[modelIndex].File)) return;
        brushChangedAt = -1;
        status = string.IsNullOrEmpty(status) ? Strings.Parts.BrushEditDropped : status + "\n" + Strings.Parts.BrushEditDropped;
        statusIsError = true;
        log.Warning("[Proteus] brush: {0} was replaced by a refit's save; the edit on it was dropped", models[modelIndex].File);
    }

    /// <summary>Forget the other sizes' bytes from before the brush where the brush no longer has an edit on record: the
    /// file was made again since, and applying from the old bytes would undo that.</summary>
    private void DropStaleSizeBases(string root)
    {
        // A running apply adds a size here before the record names it.
        if (applySizesTask != null || sizeBases.IsEmpty) return;
        var record = MeshVolumeService.ReadRecord(root);
        // Held or garbled: not knowing is no reason to forget them, or the next apply would add the edit a second time.
        if (record == null && MeshVolumeService.HasRecordFile(root)) return;
        var brushed = record?.Files.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        foreach (var rel in sizeBases.Keys)
            if (!brushed.Contains(rel)) sizeBases.TryRemove(rel, out _);
    }

    /// <summary>A model Body size asked to open; <see cref="Draw"/> opens it at the top of the next frame.</summary>
    private int? openModelPending;

    /// <summary>A game path of the game's own gear Body size asked to open; <see cref="Draw"/> opens it next frame.</summary>
    private string? openGamePathPending;

    /// <summary>Whether the game's own data ships a file at a game path, past any mod.</summary>
    internal static bool GameFileExists(string gamePath)
    {
        try { return Plugin.DataManager.FileExists(gamePath); }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// The row of <paramref name="models"/> that publishes <paramref name="gamePath"/> — the one in the open row's own
    /// option when there is one, as that is the model worn beside it — or -1 when none does.
    /// </summary>
    internal static int SiblingModelIndex(IReadOnlyList<PenumbraModMeta.Redirect> models, PenumbraModMeta.Redirect? open,
                                          string gamePath)
    {
        int first = -1;
        for (int i = 0; i < models.Count; i++)
        {
            if (!string.Equals(models[i].GamePath, gamePath, StringComparison.OrdinalIgnoreCase)) continue;
            if (open is { } o && models[i].Source == o.Source) return i;
            if (first < 0) first = i;
        }
        return first;
    }

    /// <summary>
    /// Re-read the open mod's model list after something added or removed a model — a saved or undone body refit —
    /// keeping the open model open. Unlike <see cref="SelectMod"/>, nothing else is reset: the model, its brush state
    /// and its locks all stay — unless the model itself was replaced, when it is read again (#182).
    /// </summary>
    private void RefreshModels()
    {
        if (ModRoot() is not { } root || modIsLegacy) return;
        var open = modelIndex >= 0 && modelIndex < models.Count ? models[modelIndex] : (PenumbraModMeta.Redirect?)null;

        redirects = PenumbraModMeta.ReadAllRedirects(root);
        models = PublishedModels(redirects);
        models.AddRange(ContentModels(root, contentFiles));
        modelLabels = ModelLabels(models);

        // The same row by file and game path; the list may have grown ahead of it. Gone (an undone refit that was
        // open) falls back to nothing open, as opening the mod afresh would.
        modelIndex = open is { } was
            ? models.FindIndex(m => string.Equals(m.File, was.File, StringComparison.OrdinalIgnoreCase)
                                    && string.Equals(m.GamePath, was.GamePath, StringComparison.OrdinalIgnoreCase)
                                    && m.Source == was.Source)
            : -1;
        if (modelIndex >= 0 && OpenFileReplaced(root, models[modelIndex].File)) DropReplacedEdit(models[modelIndex].File);
        brushSaved = MeshVolumeService.PatchedCount(root);
        DropStaleSizeBases(root);
        if (modelIndex < 0 && open != null)
        {
            // Everything tied to the model that went, as opening another model would drop it.
            FinishMove();
            EndLivePreview(refreshGame: true);
            parts = null;
            volume = null;
            brushBase = null;
            movePart = null;
            ClearPolygons(forgetModel: true);
            ReleaseHandles();
            retarget.Clear();
            viewport.Clear();
        }
    }

    /// <summary>
    /// The models among a mod's redirects, grouped by item, but within an item kept in declaration order (the author's
    /// option order); OrderBy is stable. The item ignores the race a model is built for: sorted by the whole path, a mod
    /// whose every option ships the ring at c0101 and sideburns at c1501 listed all its rings first, under the same
    /// option names as the sideburns, and the first "Face 1" opened was the ring.
    /// </summary>
    internal static List<PenumbraModMeta.Redirect> PublishedModels(IEnumerable<PenumbraModMeta.Redirect> redirects)
        => redirects
            .Where(r => r.GamePath.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
            .OrderBy(ItemKey, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>A model's game path with its race code taken out of the file name — the same for every race's model of
    /// one item and slot.</summary>
    private static string ItemKey(PenumbraModMeta.Redirect r)
    {
        if (ContentSlot.Parse(r.GamePath) is not { } p) return r.GamePath;
        var path = r.GamePath.Replace('\\', '/');
        int leaf = path.LastIndexOf('/') + 1;
        var race = "c" + p.RaceCode;
        return path.AsSpan(leaf).StartsWith(race, StringComparison.OrdinalIgnoreCase)
            ? path[..leaf] + path[(leaf + race.Length)..]
            : r.GamePath;
    }

    /// <summary>
    /// Files this mod's models come from that Penumbra does not publish (an imported pack's content pieces);
    /// <paramref name="files"/> is filled with them. The game path is derived from the file's own name.
    /// </summary>
    private static List<PenumbraModMeta.Redirect> ContentModels(string root, HashSet<string> files)
    {
        files.Clear();
        var rows = new List<PenumbraModMeta.Redirect>();
        if (SidecarDiscoveryService.TryReadMetadata(root) is not { } meta) return rows;

        void Add(ContentPiece piece, string source)
        {
            foreach (var rel in piece.ModelFiles())
            {
                if (!files.Add(rel)) continue;   // one piece shipped under several options
                if (ContentGamePath(rel) is not { } gamePath) continue;
                rows.Add(new PenumbraModMeta.Redirect(gamePath, rel.Replace('\\', '/'), source));
            }
        }

        foreach (var piece in meta.Content ?? []) Add(piece, "");
        foreach (var group in meta.ContentGroups ?? [])
            foreach (var option in group.Options)
                foreach (var piece in option.Pieces)
                    Add(piece, $"{group.PenumbraGroupName} / {option.Name}");
        return rows;
    }

    /// <summary>
    /// The game path a content model's file name names — <c>chara/equipment/e0041/model/c0201e0041_top.mdl</c>
    /// — or null when the name is not one the game could ask for.
    /// </summary>
    internal static string? ContentGamePath(string modelFile)
    {
        var leaf = Path.GetFileName(modelFile.Replace('\\', '/'));
        if (ContentSlot.Parse(leaf) is not { } p || p.SetTag.Length < 2) return null;
        var tree = p.SetTag[0] == 'a' ? "accessory" : "equipment";
        return $"chara/{tree}/{p.SetTag}/model/{leaf}";
    }

    /// <summary>Model files of this mod that Proteus grafts rather than Penumbra publishing them.</summary>
    private readonly HashSet<string> contentFiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The open model is an imported piece — worn through a Proteus shell, not as a file of its own.</summary>
    private bool TargetIsContent
        => modelIndex >= 0 && modelIndex < models.Count
        && contentFiles.Contains(models[modelIndex].File);

    /// <summary>
    /// The path to pose the open model at when the character is wearing it through a Proteus shell. Null for an ordinary
    /// model, and for an imported variant the character is NOT wearing (posing it would paint a surface nobody wears).
    /// </summary>
    private string? GraftedGamePath()
    {
        if (!TargetIsContent || modDir == null) return null;
        var file = models[modelIndex].File.Replace('\\', '/');
        return compositor.GetLiveContentModels(modDir) is { } live && live.Contains(file)
            ? models[modelIndex].GamePath
            : null;
    }

    private void DrawModelPicker()
    {
        var ps = Strings.Parts;
        if (models.Count == 0)
        {
            ImGui.TextDisabled(ps.NoModels);
            return;
        }

        ImGui.SetNextItemWidth(ProteusStyle.S(340f));
        var current = modelIndex >= 0 ? modelLabels[modelIndex] : ps.PickModel;
        if (ImGui.BeginCombo(ps.Model + "##partsModel", current))
        {
            // Once per open, for the same reason as the mod picker: an IPC walk of everything loaded.
            if (ImGui.IsWindowAppearing())
                wornModels = WornFiles().Where(w => string.Equals(w.Mod, modDir, StringComparison.OrdinalIgnoreCase))
                                        .Select(w => w.Rel)
                                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // A mod with a size group lists a model per size, and a mod with a size group per body lists dozens.
            ComboSearch.Box("##partsModel", ref modelFilter);
            bool any = false;
            for (int i = 0; i < models.Count; i++)
            {
                if (!ComboSearch.Matches(modelFilter, modelLabels[i] + " " + models[i].File)) continue;
                any = true;
                // Green for the file the character is drawing right now.
                bool worn = wornModels.Contains(models[i].File.Replace('\\', '/'));
                bool picked;
                using (ImRaii.PushColor(ImGuiCol.Text, ProteusStyle.Ok, worn))
                    picked = ImGui.Selectable(modelLabels[i] + "##m" + i, i == modelIndex);
                if (!picked) continue;
                // The one already open too: its waiting edit is saved, and it is put on (while the setting is on).
                if (i != modelIndex) SelectModel(i);
                else FlushPending();
                WearPicked();
            }
            if (!any) ImGui.TextDisabled(Strings.Parts.NoMatches);
            ImGui.EndCombo();
        }
    }

    /// <summary>
    /// What one model is called in the picker: the mod's own option label leads; the slot is appended only to break
    /// a tie (see <see cref="ModelLabels"/>).
    /// </summary>
    internal static string ModelLabel(PenumbraModMeta.Redirect r)
        => r.Source.Length > 0 ? r.Source : SlotOf(r);

    /// <summary>The slot and set a model path names — "Legs — e0488" — or its file name if it names neither.</summary>
    internal static string SlotOf(PenumbraModMeta.Redirect r)
        => ContentSlot.Parse(r.GamePath) is { } p ? $"{ContentSlot.DisplayLabel(p.Label)} — {p.SetTag}" : Path.GetFileName(r.GamePath);

    /// <summary>
    /// One label per model; the slot is appended to every member of a set sharing a label, and to nothing else. Rows
    /// the slot still leaves alike are one item built per race — a mod shipping the ring at c0101 and sideburns at c1501
    /// in one option — so those gain the race as well, or the ring and the sideburns read the same.
    /// </summary>
    internal static List<string> ModelLabels(IReadOnlyList<PenumbraModMeta.Redirect> models)
    {
        var labels = models.Select(ModelLabel).ToList();
        var qualifiers = models.Select(_ => new List<string>()).ToList();

        // A label that is already the slot gains nothing from repeating it.
        foreach (int i in Clashing(labels, qualifiers))
            if (models[i].Source.Length > 0) qualifiers[i].Add(SlotOf(models[i]));
        foreach (int i in Clashing(labels, qualifiers))
            if (ContentSlot.Parse(models[i].GamePath) is { } p) qualifiers[i].Add(ModelRace.Describe(p.RaceCode));

        return labels.Select((l, i) => qualifiers[i].Count == 0 ? l : $"{l}  ({string.Join(", ", qualifiers[i])})")
                     .ToList();
    }

    /// <summary>The rows whose label and qualifiers so far match another row's.</summary>
    private static List<int> Clashing(List<string> labels, List<List<string>> qualifiers)
        => Enumerable.Range(0, labels.Count)
            .GroupBy(i => labels[i] + "\0" + string.Join("\0", qualifiers[i]), StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g)
            .ToList();

    /// <param name="written">
    /// The bytes the caller has just written to this model's file, if it has. Penumbra compacts a new mod's files the
    /// moment it adds the mod, holding each one exclusively, so a read straight after can fail while these are known.
    /// </param>
    private void SelectModel(int index, byte[]? written = null)
    {
        ResetForNewModel();
        vanilla = null;
        modelIndex = index;

        var root = ModRoot();
        if (root == null) { modelUnreadable = true; return; }

        byte[]? bytes = null;
        // Before the read: a file made again while it is read or taken up then differs from this, and is opened again (#182).
        var opened = RecordSave(root, models[index].File);
        try
        {
            bytes = File.ReadAllBytes(Path.Combine(root, models[index].File.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (IOException ex) when (written != null)
        {
            log.Debug("[Proteus] parts: {0} is held ({1}); opening the bytes just written", models[index].File, ex.Message);
            bytes = written;
            opened = RecordSave(root, models[index].File);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Proteus] parts: could not read {0}", models[index].File);
        }
        AdoptModel(bytes);
        // Opened from the file and not yet changed: the file is what is on screen, so it can be shared as it is.
        if (bytes != null) lastSave = knownFile = opened;
    }

    /// <summary>
    /// Drop everything tied to the model on screen. Shared by <see cref="SelectMod"/>, <see cref="SelectModel"/> and
    /// <see cref="OpenVanilla"/>, because a half-reset tab is how one model's edits end up on another.
    /// </summary>
    private void ResetForNewModel()
    {
        // A pending edit belongs to the model being replaced, so the waiting flag is dropped even if its save fails.
        FinishMove();
        FlushPending();
        ForgetShine(newModel: true);
        reopenModelPending = false;
        EndLivePreview(refreshGame: true);
        brushChangedAt = -1;
        lastSave = null;
        knownFile = null;
        brushBase = null;
        movePart = null;
        ClearPolygons(forgetModel: true);
        ReleaseHandles();
        ForgetMoveFalloff();
        retarget.Clear();
        // A new solve starts from the file as it is now, so the other sizes must too. Replaced, not cleared — see sizeBases.
        sizeBases = new ConcurrentDictionary<string, BrushSizeBase>(StringComparer.OrdinalIgnoreCase);
        ticked.Clear();
        expanded.Clear();
        freeLetters = 0;
        // Staged switches name parts by label, and a label means something different on another model.
        pending.Clear();
        writeError = null;
        parts = null;
        modelUnreadable = false;
    }

    /// <summary>Take the model's bytes as the one on screen, whoever they came from. Null bytes read as unreadable.</summary>
    private void AdoptModel(byte[]? bytes)
    {
        parts = bytes != null ? ModelPartReader.Read(bytes) : null;
        brushBase = bytes;
        modelUnreadable = parts == null;
        freeLetters = parts == null ? 0 : ModelPartReader.FreeLetters(parts.AttributeNames).Count;

        // The brush state is per vertex, so it goes with the model.
        volume = parts != null ? new MeshVolumeSolve(parts) : null;
        windAt = volume != null ? volume.WindAt : null;
        viewport.PositionOverride = null;
        partOfVertex = parts != null ? BuildPartOfVertex(parts) : [];
        SkinMovesModelAdopted();
        ApplyLocks();

        if (parts != null) viewport.Show(ViewportKey, parts);
        else viewport.Clear();
    }

    /// <summary>
    /// Open a piece of the game's own gear, chosen in the picker or clicked on the character, as itself under every
    /// tool. Nothing is written: its "— Proteus edit" mod is made by the first change saved (see
    /// <see cref="CopyVanillaForEdit"/>), so a click never brings back a mod the player has deleted.
    /// </summary>
    private void OpenGameGear(VanillaPick item)
    {
        // The piece just copied, still drawn from the game until Penumbra switches its mod on: its copy is what opens.
        if (string.Equals(copyNotDrawnYet, item.GamePath, StringComparison.OrdinalIgnoreCase))
        {
            OpenCopyNotDrawn(item.GamePath);
            return;
        }
        OpenVanilla(item.GamePath);
    }

    /// <summary>
    /// Open a piece of the game's own gear as itself, for any tool. Nothing on disk backs it, so there is no mod and no
    /// redirect list: one synthesised row stands in for the model the rest of the tab reads.
    /// </summary>
    private void OpenVanilla(string gamePath)
    {
        itemNames ??= ItemNames.Lookup(Plugin.DataManager, log);
        if ((VanillaPick.From(gamePath, itemNames) ?? (tool == Tool.Matcap ? VanillaPick.FromCharacterPart(gamePath) : null)) is not { } pick)
        {
            status = string.Format(Strings.Parts.LivePickedNotGearFmt, Path.GetFileName(gamePath));
            statusIsError = true;
            return;
        }

        ResetForNewModel();
        vanilla = pick;
        modDir = null;
        modIsLegacy = false;
        existing = null;
        redirects = [];
        contentFiles.Clear();
        models = [new PenumbraModMeta.Redirect(gamePath, "", "")];
        modelLabels = [pick.Label];
        modelIndex = 0;
        status = "";
        statusIsError = false;

        AdoptModel(textureLoader.LoadRawFile(null, gamePath));
    }

    // ── locked parts ────────────────────────────────────────────────────────

    private static readonly HashSet<string> NoSelection = [];

    /// <summary>
    /// The open model's locked labels for the tool in use: Body size's holds under Body size, the brush locks under
    /// every other tool. Everything that draws, toggles or tests a lock goes through this, so the rows, the model view
    /// and a click on the character all follow the tool without knowing there are two sets.
    /// </summary>
    private HashSet<string> Locks => LockSet(tool == Tool.Retarget ? heldParts : lockedParts);

    /// <summary>The open model's brush locks whatever the tool — what the brush solve is always given.</summary>
    private HashSet<string> BrushLocks => LockSet(lockedParts);

    /// <summary>The open model's holds for Body size whatever the tool.</summary>
    private HashSet<string> RetargetHolds => LockSet(heldParts);

    /// <summary>
    /// The open model's "keep shape" parts for Body size. The first time a model is asked about, its pieces that look
    /// hard (<see cref="BodyRetarget.HardPieces"/>) start ticked — rings, bands, chain links — and the user unticks
    /// any that should bend after all; from then on the set is theirs.
    /// </summary>
    private HashSet<string> RetargetShapes
    {
        get
        {
            if (keepShapeParts.TryGetValue(ViewportKey, out var set)) return set;
            // Not remembered until there is a model to look at, or a model still loading would start with nothing.
            if (parts is not { } model) return new HashSet<string>(StringComparer.Ordinal);
            set = RefitCore.DefaultKeepShape(model);
            keepShapeParts[ViewportKey] = set;
            return set;
        }
    }

    private bool KeepsShape(ModelPart part)
        => RetargetShapes.Contains(part.Label) || (ParentOf(part) is { } parent && RetargetShapes.Contains(parent.Label));

    /// <summary>Mark or unmark one part to keep its shape; a submesh covers its islands, as a hold does.</summary>
    private void ToggleKeepShape(ModelPart part)
    {
        if (parts is not { } model) return;
        var set = RetargetShapes;
        var siblings = model.Parts.Where(p => p.Island >= 0 && p.Mesh == part.Mesh && p.Submesh == part.Submesh);
        if (!KeepsShape(part))
        {
            set.Add(part.Label);
            if (part.Island < 0)
                foreach (var island in siblings) set.Remove(island.Label);
        }
        else if (!set.Remove(part.Label) && ParentOf(part) is { } parent)
        {
            // One island of a marked submesh: the submesh gives way to every other island of it.
            set.Remove(parent.Label);
            foreach (var sibling in siblings.Where(p => p.Label != part.Label)) set.Add(sibling.Label);
        }
    }

    /// <summary>One set of labels for the open model, created on first use.</summary>
    private HashSet<string> LockSet(Dictionary<string, HashSet<string>> byModel)
    {
        if (!byModel.TryGetValue(ViewportKey, out var set))
            byModel[ViewportKey] = set = new HashSet<string>(StringComparer.Ordinal);
        return set;
    }

    internal static int[] BuildPartOfVertex(ModelParts model)
    {
        var result = new int[model.Positions.Length / 3];
        Array.Fill(result, -1);
        // Submeshes first, then islands over them: the finer part wins, as it does for a click in the viewer.
        foreach (bool islands in new[] { false, true })
            for (int p = 0; p < model.Parts.Count; p++)
            {
                if (model.Parts[p].Island >= 0 != islands) continue;
                foreach (int v in model.Parts[p].Triangles)
                    if (v >= 0 && v < result.Length) result[v] = p;
            }
        return result;
    }

    /// <summary>The submesh row an island belongs to, or null for a submesh (or an island without one).</summary>
    private ModelPart? ParentOf(ModelPart part)
        => part.Island < 0 ? null
         : parts?.Parts.FirstOrDefault(p => p.Island < 0 && p.Mesh == part.Mesh && p.Submesh == part.Submesh);

    private bool IsLocked(ModelPart part)
        => Locks.Contains(part.Label) || (ParentOf(part) is { } parent && Locks.Contains(parent.Label));

    private static bool IsSkin(ModelPart part) => SecondSkinWriter.IsBodySkinMaterial(part.Material);

    /// <summary>Lock or unlock one part, from the list, a Shift-click on the model or one on the character.</summary>
    private void ToggleLock(string label)
    {
        if (parts is not { } model || model.Parts.FirstOrDefault(p => p.Label == label) is not { } part) return;
        // A skin lock means nothing to a tool that does not move skin; the refit, and the brush and Move tools with
        // "Move skin too" on, do.
        if (!SkinMovePolicy.LockAllowed(IsSkin(part), tool == Tool.Retarget, SkinMovesNow)) return;
        var locks = Locks;

        if (!IsLocked(part))
        {
            locks.Add(label);
            // A whole submesh locked covers its islands; their own entries would only linger after it is unlocked.
            if (part.Island < 0)
                foreach (var island in model.Parts.Where(p => p.Island >= 0 && p.Mesh == part.Mesh && p.Submesh == part.Submesh))
                    locks.Remove(island.Label);
        }
        else if (!locks.Remove(label) && ParentOf(part) is { } parent)
        {
            // Unlocking one island of a locked submesh: the submesh gives way to every other island of it.
            locks.Remove(parent.Label);
            foreach (var sibling in model.Parts.Where(p => p.Island >= 0 && p.Mesh == part.Mesh
                                                        && p.Submesh == part.Submesh && p.Label != label))
                locks.Add(sibling.Label);
        }

        ApplyLocks();
        // A locked part is see-through to the pick, so polygons of it left selected could never be clicked back out.
        // Body size's holds are a different set and say nothing about the Move selection.
        if (tool != Tool.Retarget && movePolys.RemoveWhere(k => !PolygonPickable(k)) > 0) movePolysVersion++;
        // Nor can a locked part stay the one chosen to move — the Move list locks too.
        if (tool != Tool.Retarget && MovePart() is { } chosen && IsLocked(chosen))
        {
            movePart = null;
            viewport.Recolour();
        }
    }

    private void UnlockAll()
    {
        Locks.Clear();
        ApplyLocks();
    }

    /// <summary>Hand the locks to the solve and the viewer. Called again when the tool changes, since the viewer
    /// shows the active tool's set.</summary>
    private void ApplyLocks()
    {
        if (parts == null) return;
        viewport.Locked = Locks;
        viewport.GeometryChanged();   // under a brush or Move a locked part is not drawn at all
        // Nor on the character (see HiddenOnCharacter); and a preview that hid them shows them again under a tool that
        // does not hide. Only on a real change: a model opened with nothing locked pushes nothing.
        SyncHiddenPreview();
        if (volume == null) return;
        var locks = BrushLocks;
        // A submesh's triangles already include every island of it, so the labels alone are enough.
        volume.SetLocked(parts.Parts.Where(p => locks.Contains(p.Label)).SelectMany(p => p.Triangles));
    }

    /// <summary>A Shift-click on the character, with a vertex of the triangle it landed on.</summary>
    private void LockClickedOnCharacter(int vertex)
    {
        if (parts == null || vertex < 0 || vertex >= partOfVertex.Length || partOfVertex[vertex] < 0) return;
        ToggleLock(parts.Parts[partOfVertex[vertex]].Label);
    }

    private int PartOfVertex(int vertex) => vertex >= 0 && vertex < partOfVertex.Length ? partOfVertex[vertex] : -1;

    // Made once and handed to the live brush every frame, rather than a new delegate per frame per method group.
    private readonly Func<int, int> partOfVertexFn;
    private readonly Action<int> lockClickedFn;
    private readonly Action<int> tickClickedFn;
    private readonly Func<int, bool> partTickedFn;
    private readonly Func<int, bool> partHeldFn;

    /// <summary>Whether part <paramref name="index"/> is held by Body size — itself, or through its whole submesh.</summary>
    private bool PartHeld(int index)
    {
        if (parts == null || index < 0 || index >= parts.Parts.Count) return false;
        var part = parts.Parts[index];
        var holds = RetargetHolds;
        return holds.Contains(part.Label) || (ParentOf(part) is { } parent && holds.Contains(parent.Label));
    }

    /// <summary>A click on the character under Toggle Parts, with a vertex of the triangle it landed on.</summary>
    private void TickClickedOnCharacter(int vertex)
    {
        if (parts == null || vertex < 0 || vertex >= partOfVertex.Length || partOfVertex[vertex] < 0) return;
        Toggle(parts.Parts[partOfVertex[vertex]].Label);
    }

    /// <summary>Whether part <paramref name="index"/> is ticked — itself, or through its whole submesh — as the live brush
    /// tints it. Nothing is, while a matcap click preview is on its way to or on the character: the amber wash would
    /// cover the very parts the preview shows (the part list still shows the ticks).</summary>
    private bool PartTicked(int index)
    {
        if (MatcapPreviewHidesTicks || parts == null || index < 0 || index >= parts.Parts.Count) return false;
        var part = parts.Parts[index];
        return ticked.Contains(part.Label) || (ParentOf(part) is { } parent && ticked.Contains(parent.Label));
    }

    /// <summary>A matcap click preview is building or shown under Matcaps: the ticked parts aren't tinted on the character.</summary>
    private bool MatcapPreviewHidesTicks => tool == Tool.Matcap && matcapPreview.HidesTicks(matcapPending != null);

    /// <summary>A value that changes whenever the ticked set does, or the matcap preview hides or shows the tint, for the
    /// live tint's cache.</summary>
    private int TickedVersion() => VersionOf(ticked) ^ (MatcapPreviewHidesTicks ? 0x5A5A5A5A : 0);

    /// <summary>A value that changes whenever <paramref name="labels"/> does, for a live wash's cache.</summary>
    private static int VersionOf(HashSet<string> labels)
    {
        int h = labels.Count;
        foreach (var label in labels) h ^= StringComparer.Ordinal.GetHashCode(label) * 16777619;
        return h;
    }

    // ── move ────────────────────────────────────────────────────────────────

    private readonly Action<int> moveClickedFn;
    private readonly Func<int, bool> moveTickedFn;
    private readonly Func<bool> gizmoCaptureFn;

    /// <summary>The part the Move tool has chosen, or null.</summary>
    private ModelPart? MovePart()
        => movePart == null ? null : parts?.Parts.FirstOrDefault(p => p.Label == movePart);

    /// <summary>Choose the part to move, from the model, the list or the character. Locked parts cannot be, nor skin
    /// unless "Move skin too" is on. In polygon mode a part chosen from the list selects all its polygons, to grow or
    /// shrink from.</summary>
    private void SelectMovePart(string label)
    {
        if (!MoveAllSelection.ClickChooses(moveSelect)) return;   // under All the ticks decide; a click chooses nothing
        if (volume is { Moving: true }) return;
        if (parts?.Parts.FirstOrDefault(p => p.Label == label) is not { } part
            || !SkinMovePolicy.MovePickable(IsSkin(part), IsLocked(part), SkinMovesNow)) return;
        if (movePolygons)
        {
            var polys = Polygons();
            movePolys.Clear();
            for (int t = 0; polys != null && t + 2 < part.Triangles.Length; t += 3)
            {
                var key = PolygonSelection.Key.Of(part.Triangles[t], part.Triangles[t + 1], part.Triangles[t + 2]);
                if (polys.Contains(key)) movePolys.Add(key);
            }
            movePolysVersion++;
            return;
        }
        movePart = label;
        viewport.Recolour();
    }

    private readonly Action<PolygonSelection.Key> polyClickedFn;

    /// <summary>The open model's polygons, built on first use.</summary>
    private PolygonSelection? Polygons()
        => parts == null ? null : polySelection ??= new PolygonSelection(parts, includeSkin: SkinMovesNow);

    private readonly Func<PolygonSelection.Key, bool> polyPickableFn;

    /// <summary>
    /// Whether a click can take <paramref name="key"/>: cloth of a part that is not locked. Everything else — skin, and
    /// the parts unticked in the list — is see-through to the pick, so cloth clipped behind the skin, or hidden under
    /// another piece, can be reached by locking what is in front of it.
    /// </summary>
    private bool PolygonPickable(PolygonSelection.Key key)
        => parts != null && Polygons() is { } polys && polys.Contains(key)
           && PartOfVertex(key.A) is var p and >= 0 && !IsLocked(parts.Parts[p]);

    /// <summary>
    /// A click on a polygon, from the model view or the character: it alone is selected, or with Shift held it is added
    /// to the selection, or taken out of it if it was already in.
    /// </summary>
    private void PolygonClicked(PolygonSelection.Key key)
    {
        if (volume is { Moving: true } || !PolygonPickable(key)) return;
        if (ImGui.GetIO().KeyShift)
        {
            if (!movePolys.Remove(key)) movePolys.Add(key);
        }
        else
        {
            movePolys.Clear();
            movePolys.Add(key);
        }
        movePolysVersion++;
    }

    /// <summary>Empty the polygon selection; with <paramref name="forgetModel"/>, also the open model's polygons.</summary>
    private void ClearPolygons(bool forgetModel = false)
    {
        if (movePolys.Count > 0) movePolysVersion++;
        movePolys.Clear();
        hoverPoly = null;
        if (forgetModel) polySelection = null;
    }

    /// <summary>
    /// The selected polygons over the model view, and the one under the mouse — the view's own colouring is per part,
    /// too coarse to show a polygon. Also finds <see cref="hoverPoly"/> for this frame's click.
    /// </summary>
    private void DrawPolygonsOverModel()
    {
        hoverPoly = null;
        if (volume == null || Polygons() is not { } polys) return;
        var positions = volume.Positions();

        if (viewport.PointerOverModel && viewport.ScreenRay(ImGui.GetMousePos()) is { } ray)
            hoverPoly = polys.Pick(ray.Origin, ray.Dir, positions, polyPickableFn);

        var dl = ImGui.GetWindowDrawList();
        void Fill(PolygonSelection.Key key, uint colour)
        {
            if (key.C * 3 + 2 >= positions.Length) return;
            if (viewport.ModelToScreen(PolygonSelection.At(positions, key.A)) is not { } a) return;
            if (viewport.ModelToScreen(PolygonSelection.At(positions, key.B)) is not { } b) return;
            if (viewport.ModelToScreen(PolygonSelection.At(positions, key.C)) is not { } c) return;
            dl.AddTriangleFilled(a, b, c, colour);
        }
        foreach (var key in movePolys) Fill(key, 0x9040A0FFu);                  // ABGR: amber, like a ticked part
        if (hoverPoly is { } hot) Fill(hot, 0x90FFE0B0u);                        // ABGR: pale blue, what a click takes
    }

    private void MoveClickedOnCharacter(int vertex)
    {
        if (parts == null || vertex < 0 || vertex >= partOfVertex.Length || partOfVertex[vertex] < 0) return;
        SelectMovePart(parts.Parts[partOfVertex[vertex]].Label);
    }

    /// <summary>Whether part <paramref name="index"/> is the one being moved — itself, or an island of it. Under All,
    /// whether it is one of the ticked parts that move.</summary>
    private bool MoveTicked(int index)
    {
        if (moveAll)
            return parts != null && index >= 0 && index < parts.Parts.Count
                   && MoveAllSelection.Moves(IsSkin(parts.Parts[index]), IsLocked(parts.Parts[index]), SkinMovesNow);
        if (parts == null || movePart == null || index < 0 || index >= parts.Parts.Count) return false;
        var part = parts.Parts[index];
        return part.Label == movePart || (ParentOf(part) is { } parent && parent.Label == movePart);
    }

    /// <summary>Drop any drag under way on all three part handles — the model, mod or tool underneath has changed.</summary>
    private void ReleaseHandles()
    {
        moveGizmo.Release();
        rotateGizmo.Release();
        scaleDrag.Release();
    }

    /// <summary>Whether the part labelled <paramref name="label"/> is the chosen one — itself, or an island of it.</summary>
    private bool IsChosenPart(string label)
    {
        if (moveAll)
            return parts?.Parts.FirstOrDefault(p => p.Label == label) is { } part
                   && MoveAllSelection.Moves(IsSkin(part), IsLocked(part), SkinMovesNow);
        if (parts == null || movePart == null) return false;
        for (int i = 0; i < parts.Parts.Count; i++)
            if (parts.Parts[i].Label == label) return MoveTicked(i);
        return false;
    }

    /// <summary>The live tint's cache key for the chosen part — salted, so it never matches a ticked set's.</summary>
    private int MoveVersion() => StringComparer.Ordinal.GetHashCode(movePart ?? "") ^ 0x5BD1E995;

    private IReadOnlySet<string> MoveSelection()
    {
        if (moveAll) return AllNow().Labels;
        moveSelectionSet.Clear();
        if (movePart != null) moveSelectionSet.Add(movePart);
        return moveSelectionSet;
    }

    private readonly HashSet<string> moveSelectionSet = new(StringComparer.Ordinal);

    /// <summary>The middle of the chosen part's bounds as it now stands — where the gizmo sits. Null with no part.
    /// In polygon mode, the middle of the selected polygons'.</summary>
    private Vector3? MovePivot()
    {
        if (volume == null) return null;
        if (moveAll) return AllPivot();
        IEnumerable<int> corners;
        if (movePolygons)
        {
            if (movePolys.Count == 0) return null;
            corners = PolygonSelection.CornersOf(movePolys);
        }
        else if (MovePart() is { Triangles.Length: > 0 } part) corners = part.Triangles;
        else return null;

        var p = volume.Positions();
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (int v in corners)
        {
            if (v < 0 || v * 3 + 2 >= p.Length) continue;
            var at = new Vector3(p[v * 3], p[v * 3 + 1], p[v * 3 + 2]);
            min = Vector3.Min(min, at);
            max = Vector3.Max(max, at);
        }
        return min.X <= max.X ? (min + max) * 0.5f : null;
    }

    /// <summary>
    /// How much of a move each vertex would take, for the rainbow over the chosen part and the cloth it carries — only
    /// under Move, Rotate or Scale with "Move adjacent parts" on, or Mirror on and matching something, and something
    /// chosen; null otherwise (<see cref="ShowsMoveFalloff"/>). Measured again only when the selection, the falloff,
    /// the mirror or the cloth changes, and held while a drag is under way: the drag carries the weights it started with.
    /// With Mirror on it is measured even when not shown, for what the mirror would do (the status line).
    /// </summary>
    private float[]? MoveFalloffNow()
    {
        float[]? shown = null;
        if (PartTool && ((AdjacentNow && moveFalloffMm > 0f) || MirrorNow) && volume is { } vol)
        {
            // Mid-drag, exactly what the drag is carrying — not the last measure, which a throttled slider may have
            // left behind it.
            if (vol.DragFalloff() is { } dragging)
            {
                if (!moveFalloffDragShown)
                {
                    moveFalloffDragShown = true;
                    viewport.GeometryChanged();
                }
                if (ShowsMoveFalloff(PartTool, AdjacentNow, moveFalloffMm, MirrorNow, vol.DragMirror?.Mode))
                    shown = dragging;
            }
            else
            {
                if (moveFalloffDragShown)
                {
                    // The drag moved the cloth: measure again now, not on the throttle.
                    moveFalloffDragShown = false;
                    moveFalloffChoice = null;
                }
                // A new choice shows at once. A falloff being dragged on its slider, or cloth an edit has moved, is
                // measured again at most every MoveFalloffRefreshMs: each measure searches the mesh and re-projects
                // the viewer, and a slider changes every frame it is held.
                // The part by its name, not a hash of it: two names that hash alike must still count as a new choice.
                // Mirror and Move adjacent parts too: either changes what is measured (with the falloff off, a
                // mirrored measure is of the selection and its match alone). And whether skin moves.
                var choice = (vol, vol.LockVersion, moveSelect, movePolysVersion, movePolygons ? null : movePart,
                              SkinMovesNow, MirrorNow, AdjacentNow);
                bool chosen = moveFalloffChoice != choice;
                bool reshaped = vol.EditVersion != moveFalloffEdit || moveFalloffMm != moveFalloffMeasuredMm;
                long now = Environment.TickCount64;
                if (chosen || (reshaped && now - moveFalloffMeasuredAt >= MoveFalloffRefreshMs))
                {
                    moveFalloffChoice = choice;
                    moveFalloffEdit = vol.EditVersion;
                    moveFalloffMeasuredMm = moveFalloffMm;
                    moveFalloffMeasuredAt = now;
                    // Into the same buffer each time: a held slider would otherwise throw away an array a measure.
                    var measured = MoveSeeds() is { } seeds
                        ? vol.MoveFalloff(seeds, AdjacentNow ? moveFalloffMm / 1000f : 0f, movePolygons, movePreview,
                                          mirror: MirrorNow)
                        : null;
                    if (measured != null) movePreview = measured;
                    movePreviewEmpty = measured == null;
                    viewport.GeometryChanged();   // the viewer interpolates the weights when it projects
                }
                if (!movePreviewEmpty
                    && ShowsMoveFalloff(PartTool, AdjacentNow, moveFalloffMm, MirrorNow, vol.PreviewMirror?.Mode))
                    shown = movePreview;
            }
        }

        // Coming or going, the viewer's wash has to be projected again.
        if ((shown != null) != moveFalloffShown)
        {
            moveFalloffShown = shown != null;
            viewport.GeometryChanged();
        }
        return shown;
    }

    /// <summary>
    /// What a drag carries, as vertices: the selected polygons' corners, whose soft selection is measured along the
    /// surface; or the chosen part's. Null with nothing chosen. One answer for the drag and the rainbow shown before it.
    /// </summary>
    private IEnumerable<int>? MoveSeeds()
        => movePolygons
            ? movePolys.Count > 0 ? PolygonSelection.CornersOf(movePolys) : null
            : moveAll ? (AllNow().Seeds is { Length: > 0 } all ? all : null)
            : MovePart()?.Triangles;


    /// <summary>The last measured falloff before a drag, and whether that measure found nothing to move.</summary>
    private float[]? movePreview;
    private bool movePreviewEmpty = true;

    /// <summary>The views are showing a drag's own weights, not the measure.</summary>
    private bool moveFalloffDragShown;

    /// <summary>The model view is showing a held grab's cloth.</summary>
    private bool grabFalloffShown;

    /// <summary>
    /// Drop the falloff cache and what the views were shown of it, with the model or mod it was measured on: it keys on
    /// that model's solve and holds a buffer sized to its mesh.
    /// </summary>
    private void ForgetMoveFalloff()
    {
        movePreview = null;
        moveFalloffChoice = null;
        movePreviewEmpty = true;
        moveFalloffDragShown = moveFalloffShown = grabFalloffShown = false;
        viewport.GeometryChanged();
    }

    // What movePreview was measured for, and when.
    private (MeshVolumeSolve, int, MoveSelectMode, int, string?, bool, bool, bool)? moveFalloffChoice;
    private int moveFalloffEdit;
    private float moveFalloffMeasuredMm;
    private long moveFalloffMeasuredAt;

    /// <summary>Least time between measures of the falloff for a change of its size or of the cloth — see
    /// <see cref="MoveFalloffNow"/>.</summary>
    private const long MoveFalloffRefreshMs = 100;
    private bool moveFalloffShown;


    /// <summary>
    /// Turn the gizmo's drag into a move of the chosen part: the Move tool's <see cref="PumpBrush"/>.
    /// </summary>
    private void PumpMove()
    {
        if (volume == null || !PartTool || UndoRunning) return;
        int frame = tool switch
        {
            Tool.Move   => moveGizmo.Frame,
            Tool.Rotate => rotateGizmo.Frame,
            _           => scaleDrag.Frame,
        };
        if (frame != ImGui.GetFrameCount()) return;
        bool started = tool switch
        {
            Tool.Move   => moveGizmo.Started,
            Tool.Rotate => rotateGizmo.Started,
            _           => scaleDrag.Started,
        };
        bool ended = tool switch
        {
            Tool.Move   => moveGizmo.Ended,
            Tool.Rotate => rotateGizmo.Ended,
            _           => scaleDrag.Ended,
        };

        if (started)
            BeginPartDrag(tool switch
            {
                Tool.Move   => moveGizmo.DragPivot,
                Tool.Rotate => rotateGizmo.DragPivot,
                _           => scaleDrag.DragPivot,
            });

        if (!volume.Moving) return;

        if (tool == Tool.Move) PlacePartDrag(moveGizmo.Offset, null);
        else PlacePartDrag(null, tool == Tool.Rotate ? rotateGizmo.Transform : scaleDrag.Transform);

        if (ended) FinishMove();
    }

    /// <summary>
    /// Start a drag of what Move, Rotate or Scale has chosen, about <paramref name="dragPivot"/> — the gizmo's own
    /// pivot, so a mirror is about exactly the point its matrix is. The gizmo and the test harness both start drags
    /// here. Makes no ImGui call: the harness runs it between frames. True when a drag is under way.
    /// </summary>
    private bool BeginPartDrag(Vector3 dragPivot)
    {
        if (volume == null || MoveSeeds() is not { } seeds) return false;
        // A stroke still open is ended here, shown and saved as itself — not closed silently inside BeginMove.
        if (volume.StrokeOpen) EndBrushStroke(volume);
        previewDirtyBeforeMove = previewDirty;
        previewPushesAtMove = previewPushes;
        // Mirrored about exactly the pivot the gizmo's own matrix is about.
        MeshVolumeSolve.MoveMirror? mirror = MirrorNow
            ? new(tool switch
            {
                Tool.Move   => MeshVolumeSolve.MoveKind.Translate,
                Tool.Rotate => MeshVolumeSolve.MoveKind.Rotate,
                _           => MeshVolumeSolve.MoveKind.Scale,
            }, dragPivot)
            : null;
        if (volume.BeginMove(seeds, AdjacentNow, moveFalloffMm / 1000f, alongSurface: movePolygons, mirror: mirror) == 0)
        {
            status = moveAll ? Strings.Parts.MoveAllNothingFree : Strings.Parts.MoveNothingFree;
            statusIsError = true;
        }
        return volume.Moving;
    }

    /// <summary>
    /// Place the drag under way: a Move's <paramref name="offset"/>, or a Rotate's or Scale's model-space
    /// <paramref name="transform"/> about the pivot. Shared by the gizmo and the test harness; no ImGui call.
    /// </summary>
    private void PlacePartDrag(Vector3? offset, Matrix4x4? transform)
    {
        if (volume is not { Moving: true }) return;
        if (offset is { } by) volume.MoveTo(by);
        else if (transform is { } m) volume.TransformTo(m);
        viewport.PositionOverride = volume.Positions();
        viewport.GeometryChanged();
        previewDirty = !showModelView;
    }

    /// <summary>End a move drag or a grab if one is under way: record it, and save — at once on the character, which
    /// shows nothing until saved, or on the viewer's usual debounce. The one way every drag ends, released or cut off.</summary>
    /// <param name="refreshGame">Reload and redraw after the save. False only while the plugin is being torn down,
    /// which must land the file and touch nothing else — see <see cref="Leave"/>.</param>
    private void FinishMove(bool refreshGame = true)
    {
        // A brush stroke too: this is what runs when the tab closes, the plugin unloads, the model or the tool changes,
        // and a stroke cut off there would otherwise be saved unsettled, or lost with its undo when the model is swapped.
        if (volume is { StrokeOpen: true } painting) EndBrushStroke(painting, refreshGame);
        grabPlane = null;
        if (volume is not ({ Moving: true } or { Grabbing: true })) return;
        if (volume.Grabbing)
        {
            // A tap, or a drag brought back where it began: nothing moved, so no redraw and no save — on the character
            // a save rewrites the whole model and redraws the game.
            if (!volume.EndGrab())
            {
                AfterGrabMovedNothing();
                // The view may still hold an offset it was shown before the cloth came back; a tap showed it none,
                // and re-projecting the whole model for that would be a full pass for nothing.
                if (grabShownMoved)
                {
                    viewport.PositionOverride = volume.Positions();
                    viewport.GeometryChanged();
                }
                return;
            }
        }
        else if (!volume.EndMove())
        {
            // A tap on a handle: nothing moved, so no save, as for a grab — the handles are always showing, and a
            // save on the character rewrites the whole model and redraws the game.
            previewDirty = previewDirtyBeforeMove || previewPushes != previewPushesAtMove;
            return;
        }
        viewport.PositionOverride = volume.Positions();
        viewport.GeometryChanged();
        brushChangedAt = Environment.TickCount64;
        if (!showModelView) SaveBrush(refreshGame);
    }

    private void DrawMove()
    {
        var ps = Strings.Parts;

        ImGui.Spacing();
        ImGui.PushTextWrapPos(0);
        if (!showModelView && liveBrush.Problem is { } problem) ImGui.TextColored(ProteusStyle.Warn, problem);
        else ImGui.TextDisabled(HelpText(MoveAllSelection.HelpFor(
            tool switch { Tool.Rotate => MoveHelpTool.Rotate, Tool.Scale => MoveHelpTool.Scale, _ => MoveHelpTool.Move },
            showModelView, moveAll)));
        ImGui.PopTextWrapPos();
        ImGui.Spacing();

        // Whole parts, single polygons, or every ticked part at once — on one line when the three fit, else one a line.
        var style = ImGui.GetStyle();
        bool oneLine = MoveAllSelection.RadiosFit(
            [VisibleWidth(ps.MoveSelectParts), VisibleWidth(ps.MoveSelectPolygons), VisibleWidth(ps.MoveSelectAll)],
            ImGui.GetFrameHeight(), style.ItemInnerSpacing.X, style.ItemSpacing.X, ImGui.GetContentRegionAvail().X);
        if (ImGui.RadioButton(ps.MoveSelectParts, moveSelect == MoveSelectMode.Parts)
            && moveSelect != MoveSelectMode.Parts && volume is not { Moving: true })
            SwitchMoveSelect(MoveSelectMode.Parts);
        if (oneLine) ImGui.SameLine();
        if (ImGui.RadioButton(ps.MoveSelectPolygons, moveSelect == MoveSelectMode.Polygons)
            && moveSelect != MoveSelectMode.Polygons && volume is not { Moving: true })
            SwitchMoveSelect(MoveSelectMode.Polygons);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.MoveSelectPolygonsTip);
        if (oneLine) ImGui.SameLine();
        if (ImGui.RadioButton(ps.MoveSelectAll, moveSelect == MoveSelectMode.All)
            && moveSelect != MoveSelectMode.All && volume is not { Moving: true })
            SwitchMoveSelect(MoveSelectMode.All);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.MoveSelectAllTip);
        ImGui.Spacing();

        if (moveAll)
        {
            var all = AllNow();
            ImGui.PushTextWrapPos(0);
            if (all.Seeds.Length == 0) ImGui.TextColored(ProteusStyle.Warn, ps.MoveAllNone);
            else ImGui.TextUnformatted(string.Format(all.IncludesSkin ? ps.MoveAllSkinFmt : ps.MoveAllFmt,
                                                     all.MovingRows, all.Rows));
            ImGui.PopTextWrapPos();
        }
        else if (movePolygons)
        {
            ImGui.PushTextWrapPos(0);
            if (movePolys.Count == 0) ImGui.TextColored(ProteusStyle.Warn, ps.MoveNoPolygons);
            else ImGui.TextUnformatted(string.Format(ps.MovePolygonsFmt, movePolys.Count));
            ImGui.PopTextWrapPos();

            using (ImRaii.Disabled(movePolys.Count == 0 || volume is { Moving: true } || Polygons() == null))
            {
                if (ImGui.SmallButton(ps.MoveGrow)) SetPolygons(Polygons()!.Grow(movePolys));
                ImGui.SameLine();
                if (ImGui.SmallButton(ps.MoveShrink)) SetPolygons(Polygons()!.Shrink(movePolys));
                ImGui.SameLine();
                if (ImGui.SmallButton(ps.MoveClearPolygons)) ClearPolygons();
            }
        }
        else if (MovePart() is { } part)
        {
            ImGui.TextUnformatted(string.Format(ps.MovePartFmt, part.Label));
            ImGui.PushTextWrapPos(0);
            ImGui.TextDisabled(Path.GetFileName(part.Material.TrimStart('/')));
            ImGui.PopTextWrapPos();
        }
        else
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(ProteusStyle.Warn, ps.MoveNoPart);
            ImGui.PopTextWrapPos();
        }

        ImGui.Spacing();
        // Under All the ticked parts move as one rigid piece: nothing nearby follows, and nothing is mirrored. The
        // settings are kept as they are for the other modes and the brushes.
        using (ImRaii.Disabled(moveAll)) ImGui.Checkbox(ps.MoveAdjacent, ref moveAdjacent);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(moveAll ? ps.MoveAllOffTip : ps.MoveAdjacentTip);

        using (ImRaii.Disabled(!moveAdjacent || moveAll))
        {
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.55f);
            ImGui.SliderFloat(ps.MoveFalloff, ref moveFalloffMm, MinBrushMm, MaxBrushMm,
                              moveFalloffMm < 10f ? Strings.Common.Mm1 : Strings.Common.Mm0, ImGuiSliderFlags.Logarithmic);
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(moveAll ? ps.MoveAllOffTip : movePolygons ? ps.MoveFalloffSurfaceTip : ps.MoveFalloffTip);

        // A drag keeps the mirror it started with.
        using (ImRaii.Disabled(volume is { Moving: true } || moveAll)) DrawMirrorToggle(moveAll ? ps.MoveAllOffTip : null);
        bool moving = volume is { Moving: true };
        if (MirrorStatus(MirrorNow, moving, volume?.DragMirror, MoveSeeds() == null ? null : volume?.PreviewMirror)
            is { } mirrorSays)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextDisabled(mirrorSays);
            ImGui.PopTextWrapPos();
        }

        DrawSkinMoves();

        ImGui.Spacing();
        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled(ps.MoveBonesNote);
        ImGui.PopTextWrapPos();

        if (parts != null && Locks.Count > 0)
        {
            ImGui.TextDisabled(string.Format(ps.BrushLockCountFmt, Locks.Count));
            ImGui.SameLine();
            if (ImGui.SmallButton(ps.BrushUnlockAll)) UnlockAll();
        }

        DrawEditActions();
    }

    /// <summary>The one Mirror left/right checkbox, under the brushes and under Move, Rotate and Scale alike.</summary>
    /// <param name="tip">Its tooltip in place of the usual one — why it is greyed out; null for the usual.</param>
    private void DrawMirrorToggle(string? tip = null)
    {
        var ps = Strings.Parts;
        if (ImGui.Checkbox(ps.BrushMirror, ref mirrorBrush)) viewport.Recolour();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(tip ?? ps.MirrorTip);
    }

    /// <summary>How wide a label draws: its text up to any "###" id.</summary>
    private static float VisibleWidth(string label)
    {
        int id = label.IndexOf("###", StringComparison.Ordinal);
        return ImGui.CalcTextSize(id >= 0 ? label[..id] : label).X;
    }

    /// <summary>
    /// Whether the views show the move's rainbow: with the falloff on, as always; with Mirror on, whenever the mirror
    /// matched something — so a selection with nothing to mirror looks exactly as with Mirror off.
    /// </summary>
    internal static bool ShowsMoveFalloff(bool partTool, bool adjacent, float falloffMm, bool mirror,
                                          MeshVolumeSolve.MirrorMode? mode)
        => partTool && ((adjacent && falloffMm > 0f)
                        || (mirror && mode is MeshVolumeSolve.MirrorMode.Sides or MeshVolumeSolve.MirrorMode.Centred));

    /// <summary>
    /// What the line under the mirror says: the drag's own report while one is under way, else what the selection would
    /// do. Null — nothing drawn — with Mirror off or nothing chosen.
    /// </summary>
    internal static string? MirrorStatus(bool mirror, bool moving, MeshVolumeSolve.MirrorReport? drag,
                                         MeshVolumeSolve.MirrorReport? preview)
    {
        if (!mirror || (moving ? drag : preview) is not { Selected: > 0 } r) return null;
        var ps = Strings.Parts;
        return r.Mode switch
        {
            MeshVolumeSolve.MirrorMode.Off     => ps.MoveMirrorNone,
            MeshVolumeSolve.MirrorMode.Centred => ps.MoveMirrorCentred,
            _ => string.Format(ps.MoveMirrorPairedFmt, r.Paired, r.Selected)
                 + (r.Held > 0 ? "\n" + string.Format(ps.MoveMirrorHeldFmt, r.Held) : ""),
        };
    }

    /// <summary>Replace the polygon selection — a grow or a shrink. A grow stops at skin and locked parts.</summary>
    private void SetPolygons(HashSet<PolygonSelection.Key> next)
    {
        movePolys.Clear();
        movePolys.UnionWith(next.Where(PolygonPickable));
        movePolysVersion++;
    }

    private string ViewportKey => vanilla is { } v
        ? "::vanilla|" + v.GamePath                          // every vanilla item would otherwise key on "|"
        : modDir + "|" + (modelIndex >= 0 ? models[modelIndex].File : "");

    private string? ModRoot()
    {
        var root = penumbra.GetModDirectory();
        return root == null || modDir == null ? null : Path.Combine(root, modDir);
    }

    // ── the model, and the part list ────────────────────────────────────────

    /// <summary>
    /// The model, right of the settings pane and the part drawer, each driving the other. The list also shows parts
    /// hidden behind others, their materials, and parts the author already switches (a new switch stacks on those).
    /// </summary>
    /// <param name="columnWidth">The width the row leaves the model, which the image fills up to its own aspect.</param>
    private void DrawParts(float height, float columnWidth)
    {
        var ps = Strings.Parts;
        var model = parts!;

        viewport.Show(ViewportKey, model);
        var falloff = MoveFalloffNow();
        // A grab held shows the cloth it took hold of, as the character does, in place of the brush disc.
        var grabHeld = tool == Tool.Grab ? volume?.GrabFalloff() : null;
        if (grabHeld != null) falloff = grabHeld;
        if ((grabHeld != null) != grabFalloffShown)
        {
            grabFalloffShown = grabHeld != null;
            viewport.GeometryChanged();
        }
        // Under Body size nothing is being staged for a switch, so nothing shows as selected; the locks show as locks.
        // In polygon mode no whole part is selected; the polygons are drawn over the image instead. With the move's
        // falloff on, the rainbow shows the chosen part (red) instead of the plain tint.
        viewport.Selected = PartTool ? (movePolygons || falloff != null ? NoSelection : MoveSelection())
                          : tool == Tool.Retarget ? NoSelection : ticked;

        // Told every frame rather than on change: the mode also resets when a model is picked.
        viewport.Mode = tool is Tool.Navigate or Tool.Retarget or Tool.Matcap ? PartViewport.ViewportMode.Navigate
                      : PartTool ? PartViewport.ViewportMode.Move
                      : PartViewport.ViewportMode.Brush;
        viewport.GizmoCapture = gizmoCaptureFn;
        viewport.BrushRadius = !PaintTool || grabHeld != null ? 0f : ActiveRadiusMm / 1000f;
        viewport.VertexScalar = tool == Tool.Wind ? windAt : null;
        viewport.VertexDirection = tool == Tool.Flow ? flowShownFn ??= FlowShownAt : null;
        // The falloff is an array already: handed over as it is, not read back through a call per vertex.
        viewport.VertexScalarValues = tool == Tool.Wind ? null : falloff;
        viewport.ScalarRainbow = falloff != null;
        viewport.GrabBrush = tool == Tool.Grab;
        viewport.MirrorMinX = volume?.MirrorMinX ?? 1e-4f;
        viewport.MirrorBrush = MirrorNow;

        // The share cap is on the image's WIDTH, not the row's height: coupling the row to avail.X flickers as the
        // scrollbar comes and goes.
        // Under a brush a click on the model paints; it only reaches a part with Shift held.
        bool brushing = PaintTool;
        float width = MathF.Max(MathF.Min(height * PartViewport.DefaultAspect, columnWidth), 1f);
        if (viewport.Draw(model, new Vector2(width, height)) is { } clicked)
        {
            // Body size has nothing to paint, so a plain click on a part holds or frees it — and must never stage a
            // switch, which is what a click means only under Toggle Parts.
            if (PartTool && movePolygons) { if (hoverPoly is { } poly) PolygonClicked(poly); }
            else if (PartTool) SelectMovePart(clicked);
            else if (brushing || tool == Tool.Retarget) ToggleLock(clicked);
            else Toggle(clicked);
        }
        ApplyRowHover();

        if (tool == Tool.Flow && flowLines) viewport.DrawDirectionLines();
        if (PartTool && movePolygons) DrawPolygonsOverModel();

        // Right after the image, so the gizmo is drawn over it, in the same window's draw list.
        if (tool == Tool.Move && MovePivot() is { } pivot)
        {
            moveGizmo.Update(pivot, viewport.ModelToScreen, viewport.ScreenRay, ImGui.GetMousePos(),
                             mouseAllowed: viewport.PointerOverModel, pressed: viewport.Pressed, down: viewport.Held,
                             background: false);
            if (moveGizmo.Capturing) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        }
        else if (tool == Tool.Rotate && MovePivot() is { } ringsAt)
        {
            rotateGizmo.Update(ringsAt, viewport.ModelToScreen, viewport.ScreenRay, ImGui.GetMousePos(),
                               mouseAllowed: viewport.PointerOverModel, pressed: viewport.Pressed, down: viewport.Held,
                               background: false);
            if (rotateGizmo.Capturing) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }
        else if (tool == Tool.Scale && MovePivot() is { } growAbout)
        {
            bool overPart = viewport.PointerOverModel
                            && (movePolygons
                                    ? hoverPoly is { } underPoly && movePolys.Contains(underPoly)
                                    : viewport.Hovered is { } under && IsChosenPart(under));
            scaleDrag.Update(growAbout, viewport.ModelToScreen, viewport.ScreenRay, ImGui.GetMousePos(), overPart,
                             mouseAllowed: viewport.PointerOverModel, pressed: viewport.Pressed, down: viewport.Held,
                             background: false);
            if (scaleDrag.Capturing) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        }

        // A part the author already switches: the new switch stacks. A part with an unreadable tag cannot take one.
        if (tool == Tool.Navigate && viewport.PointerOverModel && viewport.Hovered is { } hot
            && model.Parts.FirstOrDefault(p => p.Label == hot) is { } hovered)
        {
            if (!hovered.Toggleable)          ImGui.SetTooltip(ps.UnreadableTagTip);
            else if (hovered.AuthorSwitched)  ImGui.SetTooltip(ps.StacksWithAuthorTip);
        }
    }

    /// <summary>
    /// One row per part, with a submesh's islands folded away behind an expander. Ticked islands always get a row.
    /// </summary>
    private void DrawPartRows(ModelParts model)
    {
        var ps = Strings.Parts;
        string? hoveredRow = null;

        // Under a brush the rows lock parts instead: ticked means the brush moves it. Under Move each row chooses the part to move.
        // Under Body size they are the same locks, and ticked means the refit moves it.
        bool moving = PartTool;
        bool brushing = PaintTool;
        bool refitting = tool == Tool.Retarget;
        bool locking = brushing || refitting;

        foreach (var (part, isIsland, pieces) in ListedRows(model))
        {
            var owner = (part.Mesh, part.Submesh);
            if (isIsland) ImGui.Indent(ProteusStyle.S(IslandIndent));

            if (moving && moveAll)
            {
                // Under All the tick box is the whole row: every ticked part moves together, an unticked one stays.
                // Skin moves only with "Move skin too" on; otherwise it has no box, and its label says why.
                if (!IsSkin(part) || SkinMovePolicy.SkinRow(SkinMovesNow, moving: true) == SkinMovePolicy.SkinRowKind.MovePickable)
                {
                    bool moves = !IsLocked(part);
                    using (ImRaii.Disabled(volume is { Moving: true }))
                        if (ImGui.Checkbox($"{part.Label}##mvl_{part.Label}", ref moves))
                            ToggleLock(part.Label);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(ps.MoveAllListTip);
                }
                else
                {
                    ImGui.TextDisabled(part.Label);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.MoveSkinTip);
                }
            }
            else if (moving)
            {
                // Untick to lock: the part is left out of the pick and the model view, so what it covers can be reached.
                // Skin is picked by a move only with "Move skin too" on; otherwise it has nothing to untick.
                var skinRow = SkinMovePolicy.SkinRow(SkinMovesNow, moving: true);
                if (!IsSkin(part) || skinRow == SkinMovePolicy.SkinRowKind.MovePickable)
                {
                    bool pickable = !IsLocked(part);
                    using (ImRaii.Disabled(volume is { Moving: true }))
                        if (ImGui.Checkbox($"##mvl_{part.Label}", ref pickable))
                            ToggleLock(part.Label);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(ps.MoveLockTip);
                    ImGui.SameLine();
                }
                bool movable = SkinMovePolicy.MovePickable(IsSkin(part), IsLocked(part), SkinMovesNow);
                using (ImRaii.Disabled(!movable))
                    if (ImGui.RadioButton($"{part.Label}##mv_{part.Label}", movePart == part.Label))
                        SelectMovePart(part.Label);
                if (!movable && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(IsSkin(part) && !SkinMovesNow ? ps.MoveSkinTip : ps.MoveLockedTip);
            }
            else if (locking)
            {
                // A brush moves skin only with "Move skin too" on; otherwise its skin rows are fixed at ticked. The refit
                // DOES move skin — the garment's own body mesh has to follow the body — so under Body size a skin row can
                // be held too.
                bool skin = IsSkin(part);
                bool fixedTicked = skin && brushing
                                   && SkinMovePolicy.SkinRow(SkinMovesNow, moving: false) == SkinMovePolicy.SkinRowKind.FixedTicked;
                bool moves = fixedTicked || !IsLocked(part);
                using (ImRaii.Disabled(fixedTicked))
                    if (ImGui.Checkbox($"{part.Label}##l_{part.Label}", ref moves))
                        ToggleLock(part.Label);
                if (fixedTicked && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(ps.BrushLockSkinTip);
                else if (refitting && skin && ImGui.IsItemHovered())
                    ImGui.SetTooltip(ps.RetargetLockSkinTip);

                // Moved whole, or bent to the body: only for cloth the refit moves at all.
                if (refitting && !skin)
                {
                    ImGui.SameLine();
                    // A shoe or glove made a men's refits its leg or arm as one: greyed, the ticks kept for the drawn race.
                    var box = RetargetInputs.KeepShapeBox(moves, KeepsShape(part), retarget.CrossSexEndOpen);
                    bool keep = box.Ticked;
                    using (ImRaii.Disabled(!box.Enabled))
                        if (ImGui.Checkbox($"{ps.RetargetKeepShape}##ks_{part.Label}", ref keep) && box.Enabled)
                            ToggleKeepShape(part);
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        ImGui.SetTooltip(box.CrossTip ? ps.RetargetKeepShapeCrossSexTip
                                                      : $"{ps.RetargetKeepShapeTip}\n{ps.RetargetKeepShapeSinkTip}");
                }
            }
            else
            {
                bool on = ticked.Contains(part.Label);
                using (ImRaii.Disabled(!CanTick(part)))
                    if (ImGui.Checkbox($"{part.Label}##p_{part.Label}", ref on))
                        Toggle(part.Label);
                if (tool == Tool.Matcap && !CanTick(part) && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(MatcapPanelModel.UntickableTip(part));
            }

            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) hoveredRow = part.Label;

            ImGui.SameLine();
            ImGui.TextDisabled(RowText(part));
            if (ImGui.IsItemHovered()) hoveredRow = part.Label;

            // Marked on the row: ticking a part the author already switches means both switches must be on.
            if (part.AuthorSwitched && !locking && !moving)
            {
                ImGui.SameLine();
                ImGui.TextDisabled(ps.AuthorSwitchedTag);
                if (ImGui.IsItemHovered()) hoveredRow = part.Label;
            }

            // The expander sits on the SUBMESH row, because that is the thing being broken up.
            if (pieces > 0)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton(PiecesText(owner, pieces) + $"##x_{part.Label}"))
                {
                    if (!expanded.Add(owner)) expanded.Remove(owner);
                }
            }

            if (isIsland) ImGui.Unindent(ProteusStyle.S(IslandIndent));

            if (hoveredRow == part.Label && !brushing && !moving && tool != Tool.Matcap)
            {
                if (!part.Toggleable)          ImGui.SetTooltip(ps.UnreadableTagTip);
                else if (part.AuthorSwitched)  ImGui.SetTooltip(ps.StacksWithAuthorTip);
            }
        }

        rowHovered = hoveredRow;
    }

    /// <summary>One row of the part list: the part, whether it is an island, and the pieces its expander offers (0: none).</summary>
    private readonly record struct PartRow(ModelPart Part, bool IsIsland, int Pieces);

    /// <summary>
    /// The rows the part list draws under the current tool, in order: every submesh, and an island only while its
    /// submesh is expanded or it is ticked, locked or chosen. Shared by the list and the drawer's width, so the two
    /// cannot disagree about which rows there are.
    /// </summary>
    private List<PartRow> ListedRows(ModelParts model)
    {
        bool moving = PartTool;
        bool locking = PaintTool || tool == Tool.Retarget;

        // Islands per submesh, so a submesh row can say how many it has and whether to draw them.
        var islands = model.Parts.Where(p => p.Island >= 0)
            .GroupBy(p => (p.Mesh, p.Submesh))
            .ToDictionary(g => g.Key, g => g.Count());

        var rows = new List<PartRow>(model.Parts.Count);
        foreach (var part in model.Parts)
        {
            bool isIsland = part.Island >= 0;
            var owner = (part.Mesh, part.Submesh);

            // A locked island always has a row under a brush, as a ticked one does for a switch.
            bool listed = moving ? (moveAll ? Locks.Contains(part.Label) : movePart == part.Label)
                        : locking ? Locks.Contains(part.Label) : ticked.Contains(part.Label);
            if (isIsland && !expanded.Contains(owner) && !listed) continue;
            rows.Add(new PartRow(part, isIsland, !isIsland && islands.TryGetValue(owner, out var count) ? count : 0));
        }
        return rows;
    }

    /// <summary>A row's material and triangle count.</summary>
    private static string RowText(ModelPart part)
        => string.Format(Strings.Parts.RowFmt, Path.GetFileName(part.Material.TrimStart('/')), part.TriangleCount);

    /// <summary>A submesh row's expander: show or hide its pieces.</summary>
    private string PiecesText((int Mesh, int Submesh) owner, int pieces)
        => string.Format(expanded.Contains(owner) ? Strings.Parts.HidePiecesFmt : Strings.Parts.ShowPiecesFmt, pieces);

    /// <summary>
    /// How wide the widest row of <see cref="DrawPartRows"/> comes out, measured the way ImGui lays it out: each
    /// checkbox or radio a frame-high box, its label after the inner spacing, items apart by the item spacing.
    /// </summary>
    private float WidestRow(ModelParts model)
    {
        var ps = Strings.Parts;
        var style = ImGui.GetStyle();
        float box = ImGui.GetFrameHeight(), inner = style.ItemInnerSpacing.X, gap = style.ItemSpacing.X;
        float Labelled(string label) => box + (label.Length > 0 ? inner + ImGui.CalcTextSize(label).X : 0f);

        bool moving = PartTool;
        bool refitting = tool == Tool.Retarget;
        bool locking = PaintTool || refitting;

        float widest = 0f;
        foreach (var (part, isIsland, pieces) in ListedRows(model))
        {
            float w = isIsland ? ProteusStyle.S(IslandIndent) : 0f;
            // Under All one tick box carrying the label (skin that cannot move: the label alone); else box, then radio.
            if (moving && moveAll) w += IsSkin(part) && !SkinMovesNow ? ImGui.CalcTextSize(part.Label).X : Labelled(part.Label);
            else if (moving) w += (IsSkin(part) && !SkinMovesNow ? 0f : box + gap) + Labelled(part.Label);
            else
            {
                w += Labelled(part.Label);
                if (refitting && !IsSkin(part)) w += gap + Labelled(ps.RetargetKeepShape);
            }
            w += gap + ImGui.CalcTextSize(RowText(part)).X;
            if (part.AuthorSwitched && !locking && !moving) w += gap + ImGui.CalcTextSize(ps.AuthorSwitchedTag).X;
            if (pieces > 0)
                w += gap + ImGui.CalcTextSize(PiecesText((part.Mesh, part.Submesh), pieces)).X + style.FramePadding.X * 2f;
            widest = MathF.Max(widest, w);
        }
        return widest;
    }

    /// <summary>The drawer's width for the rows it holds now, scaled.</summary>
    private float WantedDrawerWidth(ModelParts model)
    {
        var style = ImGui.GetStyle();
        return DrawerWidth(WidestRow(model), style.WindowPadding.X * 2f + style.ScrollbarSize,
                           ProteusStyle.S(MinDrawerWidth), ProteusStyle.S(MaxDrawerWidth));
    }

    /// <summary>The part whose row the pointer is on this frame, lit on the model once the viewport has drawn.</summary>
    private string? rowHovered;

    /// <summary>
    /// After the viewport has drawn, since it clears its own hover whenever the pointer is off the model. Only when
    /// the cursor is actually over a row; otherwise the model's hover highlight would be cleared by every idle frame.
    /// </summary>
    private void ApplyRowHover()
    {
        if (rowHovered != null && viewport.Hovered != rowHovered)
        {
            viewport.Hovered = rowHovered;
            viewport.Recolour();
        }
        rowHovered = null;
    }

    /// <summary>What the part list is for under the current tool: its tooltip, and the note at the top of the drawer.</summary>
    private string PartListTip()
    {
        var ps = Strings.Parts;
        return tool switch
        {
            Tool.Navigate => ps.ClickTip,
            Tool.Matcap   => Strings.Matcap.ListTip,
            Tool.Move or Tool.Rotate or Tool.Scale => moveAll ? ps.MoveAllListTip : ps.MoveListTip,
            Tool.Retarget => ps.RetargetLockListTip,
            _             => ps.BrushLockListTip,
        };
    }

    /// <summary>
    /// The part list's header at the top of the settings pane: what is ticked, and a click opens the list as a drawer
    /// beside the settings. A dropdown here covered the model, the one place that shows what the ticks are on. The
    /// header says what is ticked, so the common case needs no opening. True when clicked.
    /// </summary>
    private bool DrawPartHeader(ModelParts model)
    {
        var ps = Strings.Parts;
        string tip = PartListTip();

        // Counted over submesh rows: those are what the closed list would show.
        var rows = model.Parts.Where(p => p.Island < 0).ToList();
        string preview;
        if (moveAll) preview = string.Format(ps.PartsTickedFmt, AllNow().MovingRows, AllNow().Rows);
        else if (PartTool) preview = movePart ?? ps.PartsNoneChosen;
        else
        {
            bool locking = PaintTool || tool == Tool.Retarget;
            int on = rows.Count(p => locking ? !IsLocked(p) : ticked.Contains(p.Label));
            preview = string.Format(ps.PartsTickedFmt, on, rows.Count);
        }

        // IconButtonWithText takes its id from the text, which a tool button may share: the scope keeps this one apart.
        bool clicked;
        using (ImRaii.PushId("partDrawer"))
        using (ProteusStyle.Selected(drawerOpen))
            clicked = ImGuiComponents.IconButtonWithText(
                drawerOpen ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight, preview, FullWidth());
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip + "\n\n" + ps.DrawerToggleTip);
        return clicked;
    }

    /// <summary>
    /// The open part list, a column of its own between the settings and the model, so the model stays in view while
    /// parts are ticked. Rows wider than it scroll sideways, a long list scrolls down, and neither grows the window.
    /// </summary>
    private void DrawPartDrawer(ModelParts model, float width, float height)
    {
        var ps = Strings.Parts;
        using var drawer = ImRaii.Child("##partsDrawer", new Vector2(width, height), true, ImGuiWindowFlags.HorizontalScrollbar);
        if (!drawer) return;

        // The notes wrap at the drawer's width, never widening it as the rows can.
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - ImGui.GetStyle().WindowPadding.X * 2f - ImGui.GetStyle().ScrollbarSize);
        ImGui.TextDisabled(PartListTip());
        foreach (var (label, count) in model.ShatteredSubmeshes)
            ImGui.TextDisabled(string.Format(ps.ShatteredFmt, label, count));
        ImGui.PopTextWrapPos();

        ImGui.Spacing();
        DrawPartRows(model);
    }

    /// <summary>The tool buttons, in the order they are listed.</summary>
    private static (Tool Value, FontAwesomeIcon Icon, string Label, string Tip)[] ToolButtons()
    {
        var ps = Strings.Parts;
        return new[]
        {
            (Tool.Move,     FontAwesomeIcon.ArrowsAlt,         ps.ToolMove,     ps.ToolMoveTip),
            (Tool.Rotate,   FontAwesomeIcon.SyncAlt,           ps.ToolRotate,   ps.ToolRotateTip),
            (Tool.Scale,    FontAwesomeIcon.Expand,            ps.ToolScale,    ps.ToolScaleTip),
            (Tool.Inflate,  FontAwesomeIcon.ExpandArrowsAlt,   ps.ToolInflate,  ps.ToolInflateTip),
            (Tool.Deflate,  FontAwesomeIcon.CompressArrowsAlt, ps.ToolDeflate,  ps.ToolDeflateTip),
            (Tool.Relax,    FontAwesomeIcon.Feather,           ps.ToolRelax,    ps.ToolRelaxTip),
            (Tool.Smooth,   FontAwesomeIcon.Water,             ps.ToolSmooth,   ps.ToolSmoothTip),
            (Tool.Grab,     FontAwesomeIcon.HandRock,          ps.ToolGrab,     ps.ToolGrabTip),
            (Tool.Bridge,  FontAwesomeIcon.Archway,           ps.ToolBridge,   ps.ToolBridgeTip),
            (Tool.Wind,     FontAwesomeIcon.Wind,              ps.ToolWind,     ps.ToolWindTip),
            (Tool.Flow,     FontAwesomeIcon.Stream,            ps.ToolFlow,     ps.ToolFlowTip),
            (Tool.Matcap,   FontAwesomeIcon.Gem,               Strings.Matcap.Tool, Strings.Matcap.ToolTip),
            (Tool.Retarget, FontAwesomeIcon.PeopleArrows,      ps.ToolRetarget, ps.ToolRetargetTip),
            (Tool.Navigate, FontAwesomeIcon.MousePointer,      ps.ToolNavigate, ps.ToolNavigateTip),
        };
    }

    private static string ButtonText(string label) => label.Split("###")[0];

    /// <summary>
    /// Just wide enough for the longest tool name (and the model-view checkbox), measured so a longer translation
    /// still fits rather than being cut off.
    /// </summary>
    private static float ToolColumnWidth()
    {
        var style = ImGui.GetStyle();
        float text = ToolButtons().Max(b => ImGui.CalcTextSize(ButtonText(b.Label)).X);
        // IconButtonWithText: icon (about a frame high), spacing, text, frame padding both sides.
        float button = ImGui.GetFrameHeight() + style.ItemInnerSpacing.X + text + style.FramePadding.X * 4f;
        float check = ImGui.GetFrameHeight() + style.ItemInnerSpacing.X
                    + ImGui.CalcTextSize(ButtonText(Strings.Parts.ShowModelView)).X;
        float freezeButton = ImGui.GetFrameHeight() + style.ItemInnerSpacing.X
                           + ImGui.CalcTextSize(ButtonText(Strings.Parts.FreezeCharacter)).X + style.FramePadding.X * 4f;
        return MathF.Max(MathF.Max(button, check), freezeButton) + style.WindowPadding.X * 2f + style.ScrollbarSize;
    }

    /// <summary>
    /// The snowflake toggle (character view only): whether a freezing tool holds the character still. Drawn as the
    /// tool buttons are, so the ###id its label carries is cut off and pushed as an id instead. Under it, while a
    /// freezing tool is in use and the character is not frozen, a line saying why.
    /// </summary>
    private void DrawFreezeToggle()
    {
        bool on = freeze.Enabled;
        bool clicked;
        using (ImRaii.PushId("studioFreeze"))
        using (ProteusStyle.Selected(on))
            clicked = ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Snowflake, ButtonText(Strings.Parts.FreezeCharacter),
                                                         FullWidth());
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.Parts.FreezeTip);
        if (clicked)
        {
            // The user's own choice; the harness override (memory only) is never written here.
            matcapConfig.StudioFreezeCharacter = !matcapConfig.StudioFreezeCharacter;
            matcapConfig.Save();
        }
        if (on && FreezesCharacter(tool) && FreezeStatusLine(freeze.State) is { } line)
            ProteusStyle.DisabledWrapped(line);
    }

    /// <summary>Tick or untick one part, from wherever the click came from.</summary>
    private void Toggle(string label)
    {
        if (parts?.Parts.FirstOrDefault(p => p.Label == label) is not { } part || !CanTick(part)) return;

        if (!ticked.Add(label)) ticked.Remove(label);
        viewport.Recolour();
    }

    // ── the brush ───────────────────────────────────────────────────────────

    /// <summary>
    /// Which tool the drag belongs to. An explicit mode rather than a modifier key: every modifier is already spoken for.
    /// </summary>
    private void DrawToolPicker()
    {
        var ps = Strings.Parts;

        foreach (var (value, icon, label, tip) in ToolButtons())
        {
            // IconButtonWithText draws the text itself, so the ###id the label carries is cut off and pushed as an id instead.
            bool clicked;
            var text = ButtonText(label);
            using (ImRaii.PushId((int)value))
            using (ProteusStyle.Selected(tool == value))
                clicked = ImGuiComponents.IconButtonWithText(icon, text, FullWidth());

            // The game's own gear changes tool like anything else: it is copied into a mod by its first saved change,
            // never by choosing a tool.
            if (clicked) SwitchTool(value);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(ShowsBrushLockHint(value) is false
                                     ? tip
                                     : tip + "\n\n" + ps.BrushLockHint);
        }
        ImGui.Spacing();
    }

    /// <summary>
    /// Choose a tool, as its button does. Shared by the buttons and the test harness; no ImGui call (the harness runs
    /// it between frames). Choosing the tool already in use does nothing.
    /// </summary>
    private void SwitchTool(Tool value)
    {
        if (tool == value) return;
        // Before leaving the brush: a save rewrites the whole model, so a pending edit would land on top of a switch.
        FinishMove();
        FlushPending();
        // The chosen part carries between Move, Rotate and Scale — they work on the same choice.
        if (!(PartTool && IsPartTool(value)))
        {
            movePart = null;
            ClearPolygons();
        }
        // Horns, ears and tails are opened only under Matcaps: leaving it closes them.
        bool closeEar = tool == Tool.Matcap && vanilla is { } open && Services.Matcap.CustomizationMaterialPath.Parse(open.GamePath) != null;
        // Leaving Matcaps takes its click preview off the character.
        if (tool == Tool.Matcap && matcapPreview.Active) EndLivePreview(refreshGame: true);
        // Entering it: any brush preview comes down, so every part is drawn (and can be ticked) again, and the click
        // preview's drawn-file check resolves the mod's own files rather than the brush's redirect.
        if (value == Tool.Matcap)
        {
            if (preview.Active) EndLivePreview(refreshGame: true);
            else previewDirty = false;
        }
        tool = value;
        if (closeEar)
        {
            CloseVanillaEar();
            status = Strings.Matcap.MatcapsOnlyHere;
            statusIsError = false;
        }
        ApplyLocks();   // Body size shows its own holds, every other tool the brush locks; and syncs the hiding
        // Staged parts are a Pick-parts thing; a selection carried into the brush would sit there invisibly.
        ticked.Clear();
        ReleaseHandles();
        viewport.Recolour();
        viewport.GeometryChanged();   // the wind wash comes and goes with the wind tool
    }

    /// <summary>Show the model view or work on the character, as its checkbox does. Shared with the test harness.</summary>
    private void SwitchView(bool modelView)
    {
        if (showModelView == modelView) return;
        showModelView = modelView;
        FlushPending();   // a stroke's pending save belongs to the surface it was painted on
        EndLivePreview(refreshGame: true);
        viewport.Recolour();
    }

    /// <summary>
    /// Turn what the viewport reports into strokes on the geometry. Polled per frame while the button is held; the
    /// expensive passes run on the frame the stroke ends.
    /// </summary>
    private void PumpBrush()
    {
        // First, on every path: a stroke cut off by a model closing or a tool change must not leave the clock running,
        // or the next press is not owed the dab every press gets.
        if (volume == null || !PaintTool || tool == Tool.Grab || !Surface.Painting) dabClock.Stop();
        // Also on every path, whatever the tool: whether the button went down THIS frame. Kept only under Grab, it went
        // stale across a tool or view change and lost a press, or took a held button for one.
        bool pressed = Surface.Painting && !sawPainting;
        sawPainting = Surface.Painting;
        if (volume == null || !PaintTool || UndoRunning) return;
        var surface = Surface;

        if (tool == Tool.Grab)
        {
            // A stroke an earlier brush left open is ended here too, not left without its undo until the next grab.
            if (!surface.Painting && volume.StrokeOpen) EndBrushStroke(volume);
            PumpGrab(volume, surface, pressed);
            return;
        }
        if (tool == Tool.Flow)
        {
            // A stroke an earlier brush left open is ended as its own, not combed into.
            if (pressed && volume.StrokeOpen) EndBrushStroke(volume);
            PumpFlow(volume, surface);
            return;
        }

        // Off the model mid-stroke nothing is owed: coming back must not land the time away as a burst.
        if (surface.Painting && surface.Cursor is { } at && dabClock.Take(ImGui.GetIO().DeltaTime) is var dabs and > 0)
        {
            float radius = ActiveRadiusMm / 1000f;
            int moved = 0;
            // A slow frame's dabs go to the solve together, so it finds the brush once rather than once a dab.
            // Bridge re-measures its gap every dab, so it alone takes them one at a time — and at most
            // MaxBridgeDabsPerFrame of them: each is a full pass, and on a PC too slow for that the extra passes would
            // only slow the next frame further. Below 30 fps a held bridge closes the gap a little slower in real time.
            if (tool == Tool.Bridge)
                for (int d = 0; d < Math.Min(dabs, MaxBridgeDabsPerFrame); d++)
                    moved += volume.Bridge(at, radius, bridgeRatePercent / 100f, surface.ToViewer, mirrorBrush);
            else
                moved = tool switch
                {
                    // Relax and smooth are a full neighbour pass per dab, so they are held to a few a frame as bridge
                    // is: on a PC already too slow for them, more would only make the next frame owe more.
                    Tool.Relax  => volume.Relax(at, radius, relaxRatePercent / 100f, mirrorBrush,
                                                Math.Min(dabs, MaxSmoothDabsPerFrame)),
                    Tool.Smooth => volume.Smooth(at, radius, smoothRatePercent / 100f, mirrorBrush,
                                                 Math.Min(dabs, MaxSmoothDabsPerFrame)),
                    // Ctrl held paints toward none: the eraser, without a second tool or reaching for the slider.
                    Tool.Wind   => volume.PaintWind(at, radius, ImGui.GetIO().KeyCtrl ? 0f : windAmountPercent / 100f,
                                                    windRatePercent / 100f, mirrorBrush, dabs),
                    _           => volume.Paint(at, radius,
                                                brushStrengthMm / DabClock.DabsPerQuarterSecond / 1000f
                                                * (tool == Tool.Deflate ? -1f : 1f),
                                                surface.ToViewer, mirrorBrush, dabs),
                };
            if (moved > 0)
            {
                viewport.PositionOverride = volume.Positions();
                viewport.GeometryChanged();
                // Not for wind: the in-place preview does not show it.
                previewDirty = !showModelView && tool != Tool.Wind;
            }
        }

        // Released — or let go of without the surface saying so (the tab stopped drawing mid-stroke, or the view was
        // switched): left open, the stroke would lose its undo and its settle to whatever opened the next one.
        if (surface.StrokeEnded || (!surface.Painting && volume.StrokeOpen)) EndBrushStroke(volume);
    }

    /// <summary>End the brush stroke under way: settle it, show it, and save it.</summary>
    /// <param name="refreshGame">As <see cref="FinishMove"/>'s.</param>
    private void EndBrushStroke(MeshVolumeSolve vol, bool refreshGame = true)
    {
        // No flags from the tool: the stroke knows which brush painted it, and the tool may since have changed. One
        // that changed nothing (a tap, dabs only over locked cloth) is not shown again or saved: on the character a
        // save rewrites the whole model and redraws the game.
        if (!vol.EndStroke()) return;
        viewport.PositionOverride = vol.Positions();
        viewport.GeometryChanged();
        brushChangedAt = Environment.TickCount64;

        // On the character, the character IS the preview: save as soon as the stroke is done.
        if (!showModelView) SaveBrush(refreshGame);
    }

    /// <summary>
    /// The grab brush: the press takes hold of the surface under the mouse, and from then on the mouse drags it across a
    /// plane facing the view — on or off the model — until the button comes up. Released, it is recorded and saved
    /// the way a stroke is.
    /// </summary>
    /// <param name="pressed">The button went down this frame. Only the press itself takes hold: not a stroke that began
    /// off the cloth and later crossed it, and not a held button whose grab was ended under it.</param>
    private void PumpGrab(MeshVolumeSolve vol, IBrushSurface surface, bool pressed)
    {
        // The solve's grab ended without this knowing (a Reset, or a move begun): let go of its plane, or every later
        // press would skip taking hold and drive a grab that is not there.
        if (grabPlane != null && !vol.Grabbing) grabPlane = null;

        if (surface.Painting && grabPlane == null)
        {
            if (!pressed || vol.Grabbing || surface.Cursor is not { } at) return;
            // Taken hold of only with the mouse's ray in hand on the press itself — the drag is measured from where it
            // meets the plane NOW. Without it (a pose that would not invert, on the character) nothing is grabbed,
            // rather than a grab that does not follow the mouse and then jumps when it starts to.
            var normal0 = surface.ToViewer;
            if (surface.MouseRay is not { } ray0
                || !TranslateGizmo.RayPlane(ray0.Origin, ray0.Dir, at, normal0, out var from)) return;
            // A stroke still open is ended here, shown and saved as itself — not closed silently inside BeginGrab.
            if (vol.StrokeOpen) EndBrushStroke(vol);
            previewDirtyBeforeGrab = previewDirty;
            previewPushesAtGrab = previewPushes;
            grabShownMoved = false;
            vol.BeginGrab(at, ActiveRadiusMm / 1000f, mirrorBrush);
            grabPlane = (at, normal0);
            // Measured from where the mouse's own ray met the plane, not from the cursor: the two differ by the posing
            // of one vertex and the hit buffer's pixels, and the cloth would jump by that gap at once.
            grabFrom = from;
        }

        // Every held frame, and the release frame too, so the mouse's last movement before letting go still counts.
        if ((surface.Painting || surface.StrokeEnded) && grabPlane is { } plane && grabFrom is { } start
            && surface.MouseRay is { } ray
            && TranslateGizmo.RayPlane(ray.Origin, ray.Dir, plane.Anchor, plane.Normal, out var to)
            && vol.GrabTo(to - start) > 0)
        {
            viewport.PositionOverride = vol.Positions();
            viewport.GeometryChanged();
            previewDirty = !showModelView;
            grabShownMoved = true;
        }

        // Released — or let go of without this surface ever saying so: switched to the other view mid-grab, or the
        // character stopped being drawn. A grab left open would be carried on by the next press, from its old anchor.
        if (vol.Grabbing && (surface.StrokeEnded || !surface.Painting)) FinishMove();
    }

    /// <summary>How long after the last change the brush writes itself into the mod.</summary>
    private const long AutosaveMs = 1500;

    /// <summary>
    /// Save the brush once it has been left alone for <see cref="AutosaveMs"/>, then reload the mod and redraw the
    /// character. Debounced from the LAST change; never while the brush is held down.
    /// </summary>
    private void TickAutosave()
    {
        if (brushChangedAt < 0 || Editing) return;
        if (Environment.TickCount64 - brushChangedAt < AutosaveMs) return;
        SaveBrush();
    }

    /// <summary>
    /// Save now if anything is waiting. Called before anything that replaces the model on screen or writes to the
    /// same file, and by the window when the tab stops being drawn.
    /// </summary>
    /// <param name="refreshGame">Reload the mod in Penumbra and redraw the character afterwards. False only
    /// while the plugin is being torn down.</param>
    /// <returns>True when nothing is left waiting. False means a save failed, and the caller must not go on to
    /// write the same file.</returns>
    public bool FlushPending(bool refreshGame = true)
    {
        if (brushChangedAt >= 0) SaveBrush(refreshGame);
        return brushChangedAt < 0;
    }

    private void DrawBrush()
    {
        var ps = Strings.Parts;

        ImGui.Spacing();
        ImGui.PushTextWrapPos(0);
        if (showModelView) ImGui.TextDisabled(ps.BrushHelp);
        else if (liveBrush.Problem is { } problem) ImGui.TextColored(ProteusStyle.Warn, problem);
        else ImGui.TextDisabled(ps.LiveHint);
        // Why a stroke on an imported garment does not appear the instant it is painted.
        if (TargetIsContent && !showModelView) ImGui.TextDisabled(ps.ContentHint);
        ImGui.PopTextWrapPos();
        ImGui.Spacing();

        // A share of the side panel rather than a fixed width, so the label right of each slider fits.
        float w = ImGui.GetContentRegionAvail().X * 0.55f;
        ImGui.SetNextItemWidth(w);
        // Logarithmic, so the small end of the range is not squeezed into the first few pixels.
        if (ImGui.SliderFloat(ps.BrushSize, ref ActiveRadiusMm, MinBrushMm, MaxBrushMm,
                              ActiveRadiusMm < 10f ? Strings.Common.Mm1 : Strings.Common.Mm0, ImGuiSliderFlags.Logarithmic))
            viewport.Recolour();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.BrushSizeTip + "\n\n" + ps.BrushSizeKeysTip);

        // One Strength slider: a distance for pull and push, a rate for relax. Separate values underneath.
        ImGui.SetNextItemWidth(w);
        // Relax and bridge are both a rate, but each keeps its own value.
        if (tool == Tool.Relax)
        {
            ImGui.SliderFloat(ps.BrushStrength, ref relaxRatePercent, 5f, 100f, "%.0f%%");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.BrushRelaxRateTip);
        }
        else if (tool == Tool.Smooth)
        {
            ImGui.SliderFloat(ps.BrushStrength, ref smoothRatePercent, 5f, 100f, "%.0f%%");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.BrushSmoothRateTip);
        }
        else if (tool == Tool.Grab)
        {
            // Nothing to set: the drag itself is the strength.
            ImGui.PushTextWrapPos(0);
            ImGui.TextDisabled(ps.GrabHelp);
            ImGui.PopTextWrapPos();
        }
        else if (tool == Tool.Bridge)
        {
            ImGui.SliderFloat(ps.BrushStrength, ref bridgeRatePercent, 1f, 100f, "%.0f%%");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.BrushBridgeRateTip);
        }
        else if (tool == Tool.Wind)
        {
            ImGui.SliderFloat(ps.BrushWindAmount, ref windAmountPercent, 0f, 100f, "%.0f%%");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.BrushWindAmountTip);
            ImGui.SetNextItemWidth(w);
            ImGui.SliderFloat(ps.BrushWindRate, ref windRatePercent, 1f, 100f, "%.0f%%");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.BrushWindRateTip);

            // What saving will do to the file, said before it happens rather than discovered after.
            ImGui.PushTextWrapPos(0);
            if (volume is { HasWindChannel: false })
                ImGui.TextDisabled(ps.WindAddsChannel);
            if (parts is { FirstColorNotWhite: true })
                ImGui.TextColored(ProteusStyle.Warn, ps.WindFirstColorNotWhite);
            ImGui.PopTextWrapPos();
        }
        else if (tool == Tool.Flow) DrawFlowSettings();
        else
        {
            // The old 0.01–1 mm a dab, as time: 0.15–15 mm a quarter second. Logarithmic, as the range spans a hundredfold.
            // Not rounded to what it shows, and shown to two decimals: the low end is where strengths are chosen.
            ImGui.SliderFloat(ps.BrushStrength, ref brushStrengthMm, 0.15f, 15f, Strings.Common.MmPerQuarterSecond,
                              ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.NoRoundToFormat);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.BrushStrengthTip);
        }

        // Every brush the limit holds — all but wind, hair flow and grab, which goes where it is dragged, as Move does — so it is
        // never in force where it cannot be seen. On the solve, not the panel: each model opens at its own default,
        // hair further than cloth.
        if (tool is not (Tool.Wind or Tool.Flow or Tool.Grab) && volume != null)
        {
            float limitMm = volume.MaxDisplacement * 1000f;
            ImGui.SetNextItemWidth(w);
            if (ImGui.SliderFloat(ps.BrushLimit, ref limitMm, MeshVolumeSolve.MinMaxDisplacement * 1000f,
                                  MeshVolumeSolve.MaxMaxDisplacement * 1000f, Strings.Common.Mm0, ImGuiSliderFlags.Logarithmic))
                volume.MaxDisplacement = limitMm / 1000f;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.BrushLimitTip);
        }

        // A radius barely wider than one vertex moves a spike, not a surface; judged against the mesh's own resolution.
        if (volume is { MeanEdge: > 0f } v && ActiveRadiusMm / 1000f < v.MeanEdge * 1.5f)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(ProteusStyle.Warn,
                              string.Format(ps.BrushTooSmallFmt, v.MeanEdge * 1000f));
            ImGui.PopTextWrapPos();
        }

        ImGui.Spacing();
        DrawMirrorToggle();

        DrawSkinMoves();

        // Locks are made on the model, the character or the part list; this only says how many, and lets them all go.
        if (parts != null && Locks.Count > 0)
        {
            ImGui.TextDisabled(string.Format(ps.BrushLockCountFmt, Locks.Count));
            ImGui.SameLine();
            if (ImGui.SmallButton(ps.BrushUnlockAll)) UnlockAll();
        }

        DrawEditActions();
    }

    /// <summary>
    /// What the brushes and Move share under their own controls: how far the edit has gone, carry to other sizes,
    /// undo, start over, save and undo saved changes. One edit underneath both, so one set of actions over it.
    /// </summary>
    private void DrawEditActions()
    {
        var ps = Strings.Parts;
        if (volume is { } vol)
        {
            ImGui.Spacing();
            ImGui.TextDisabled(!vol.Dirty ? ps.BrushUntouched
                : tool == Tool.Flow ? string.Format(ps.FlowCombedFmt, vol.FlowSetCount)
                : PartTool || tool == Tool.Grab ? string.Format(ps.MoveMovedFmt, vol.Worst * 1000f)
                : string.Format(ps.BrushMovedFmt, vol.Worst * 1000f, vol.MaxDisplacement * 1000f));

            // Undo and start-over save and redraw at once rather than on the debounce.
            // Offered only where the mod has other sizes of this model to carry the edit to.
            if (OtherSizes().Count > 0)
            {
                bool applying = applySizesTask != null;
                using (ImRaii.Disabled(!vol.Dirty || applying || shineJob != null || sizeSet.RunningOn(modDir) || retarget.SavingInto(modDir)))
                    if (ImGui.Button(ps.BrushApplySizes, FullWidth())) ApplyToOtherSizes();
                ProteusStyle.ReasonTooltip(ps.BrushApplySizesTip);
                if (applying) ImGui.TextDisabled(ps.BrushApplySizesRunning);
            }

            // Not under an open drag or stroke, which holds snapshots from before the undo and would put back what it
            // took away; Ctrl+Z waits the same way (see Editing).
            bool open = vol.Moving || vol.Grabbing || vol.StrokeOpen || UndoRunning;
            using (ImRaii.Disabled(!vol.CanUndo || open))
                if (ImGui.Button(PartTool ? ps.MoveUndo : ps.BrushUndo, FullWidth()))
                { vol.Undo(); AfterBrushEdit(); SaveBrush(); }

            using (ImRaii.Disabled(!vol.Dirty || open))
                if (ImGui.Button(ps.BrushReset, FullWidth())) { vol.Reset(); AfterBrushEdit(); SaveBrush(); }

            // Saving happens on its own; on the character the button shows only while a save is still owed.
            if (showModelView || brushChangedAt >= 0)
            {
                ImGui.Spacing();
                using (ImRaii.Disabled(brushChangedAt < 0))
                    if (ImGui.Button(ps.BrushSave, FullWidth())) SaveBrush();
                ProteusStyle.ReasonTooltip(brushChangedAt < 0 ? ps.BrushSaveNothingTip : ps.BrushSaveTip);
            }

            if (brushChangedAt >= 0) ImGui.TextColored(ProteusStyle.Warn, ps.BrushNotSavedYet);

            // Ctrl- or Shift-armed, the house style for anything destructive (see PresetBar's delete).
            if (brushSaved > 0)
            {
                ImGui.Spacing();
                if (ProteusStyle.ArmedButton(ps.BrushRevert, ps.BrushRevertTip,
                                             blocked: shineJob != null || sizeSet.RunningOn(modDir) || retarget.SavingInto(modDir),
                                             blockedTip: UndoRunning ? ps.FlowShineUndoing : shineJob != null ? ps.FlowShineWorking : ps.RetargetWorking,
                                             size: FullWidth())) RevertBrush();
                if (UndoRunning) ImGui.TextDisabled(ps.FlowShineUndoing);
            }
        }
    }

    private void SaveBrush(bool refreshGame = true)
    {
        if (vanilla is { } piece)
        {
            SaveVanillaBrush(piece, refreshGame);
            return;
        }

        if (volume == null || brushBase == null || modelIndex < 0 || modDir == null
            || ModRoot() is not { } root)
        {
            brushChangedAt = -1;   // nothing on screen to save; there is no edit to keep waiting for
            return;
        }

        var rel = models[modelIndex].File;

        // A refit's save is writing this mod's files: the edit waits, and is saved or dropped by what the save leaves (#249).
        if (retarget.SavingInto(modDir))
        {
            brushChangedAt = Environment.TickCount64;
            log.Debug("[Proteus] brush: {0} not saved while a refit is being saved into the mod", rel);
            return;
        }
        // Nor onto files an undo is putting back.
        if (UndoRunning)
        {
            brushChangedAt = Environment.TickCount64;
            return;
        }

        // Undone back to nothing on a model never saved: there is nothing in the mod to put right.
        // A record that can't be read may name it: the save below then says so and is tried again.
        if (!volume.Dirty && !MeshVolumeService.MayBePatched(root, rel))
        {
            brushChangedAt = -1;
            lastSave = LivePreviewPolicy.RecordAfterSave(LivePreviewPolicy.SaveOutcome.NothingWritten, lastSave, () => null);
            return;
        }

        // Made again, or changed by another program, since it was opened: the edit is of a model that is gone.
        if (OpenFileReplaced(root, rel))
        {
            DropReplacedEdit(rel);
            return;
        }

        // From the bytes the brush was opened on, not the file on disk. Written even when the edit is now empty, so
        // undoing everything also takes the last save back out of the mod.
        var result = MeshVolumeService.Apply(root, rel, brushBase, volume, writeUntouched: true);
        AfterBrushWritten(root, rel, result, refreshGame, reload: true);
    }

    /// <summary>
    /// What follows a brush save's write: the status, the record of what was saved, the wind materials, and then the
    /// mod reloaded and the character redrawn.
    /// </summary>
    /// <param name="reload">False for a mod Penumbra is still registering: there is nothing loaded to reload yet, and
    /// the redraw waits for it to be switched on (<see cref="RedrawIfCopyEnabled"/>).</param>
    private void AfterBrushWritten(string root, string rel, MeshVolumeService.Outcome result, bool refreshGame,
                                   bool reload)
    {
        if (volume == null || modDir == null) return;
        statusIsError = !result.Ok;
        if (!result.Ok)
        {
            status = result.Message;
            log.Warning("[Proteus] brush: {0}", result.Message);

            // Still waiting: re-armed for another full debounce so a failed save is retried, not every frame.
            brushChangedAt = Environment.TickCount64;
            lastSave = LivePreviewPolicy.RecordAfterSave(LivePreviewPolicy.SaveOutcome.Failed, lastSave, () => null);
            knownFile = LivePreviewPolicy.KnownFileAfterSave(LivePreviewPolicy.SaveOutcome.Failed, result.FilesWritten > 0,
                                                             knownFile, () => RecordSave(root, rel));
            return;
        }
        brushChangedAt = -1;
        lastSave = LivePreviewPolicy.RecordAfterSave(LivePreviewPolicy.SaveOutcome.Written, lastSave,
                                                     () => RecordSave(root, rel));
        knownFile = LivePreviewPolicy.KnownFileAfterSave(LivePreviewPolicy.SaveOutcome.Written, true, knownFile, () => lastSave);

        status = Strings.Parts.BrushSaved;
        log.Information("[Proteus] brush: saved {0}, moved up to {1:F2} mm", rel, volume.Worst * 1000f);

        // Wind that could not land, said rather than left to look like the brush missing.
        if (result.WindMeshesRefused > 0)
        {
            status += "\n" + string.Format(Strings.Parts.WindRefusedFmt, result.WindMeshesRefused);
            log.Warning("[Proteus] brush: wind channel could not be added to {0} mesh(es) of {1}",
                        result.WindMeshesRefused, rel);
        }

        if (result.FlowMeshesRefused > 0)
        {
            status += "\n" + string.Format(Strings.Parts.FlowRefusedFmt, result.FlowMeshesRefused);
            log.Warning("[Proteus] brush: strand directions could not be added to {0} mesh(es) of {1}",
                        result.FlowMeshesRefused, rel);
        }

        // Counted, not silent: a spare left behind puts the author's slots back when that body slider is enabled.
        if (result.UnmappedSpares > 0)
        {
            status += "\n" + string.Format(Strings.Parts.BrushSparesFmt, result.UnmappedSpares);
            log.Warning("[Proteus] brush: {0} shape values could not be carried in {1}",
                        result.UnmappedSpares, rel);
        }
        // Painted wind sways nothing where the garment's materials hold vertex movement at 0, so they are set with it.
        int materialsChanged = 0;
        if (volume.WindEdited && parts != null)
        {
            try
            {
                var mats = MeshVolumeService.ApplyWindMaterials(
                    root, parts.Parts.Where(p => !IsSkin(p)).Select(p => p.Material), redirects);
                materialsChanged = mats.Changed;
                // Logged, not only shown: the status line is the one place a "won't sway" used to be said.
                log.Information("[Proteus] brush: wind materials of {0}: changed {1} (upgraded {2}), missing {3}, " +
                                "legacy {4}, not in mod {5}", rel, mats.Changed, mats.Upgraded, mats.Missing,
                                mats.Legacy, mats.NotInMod);
                if (mats.Changed > 0) status += "\n" + string.Format(Strings.Parts.WindMaterialsSetFmt, mats.Changed);
                if (mats.Upgraded > 0) status += " " + string.Format(Strings.Parts.WindMaterialsUpgradedFmt, mats.Upgraded);
                if (mats.Legacy > 0) status += "\n" + string.Format(Strings.Parts.WindMaterialsLegacyFmt, mats.Legacy);
                if (mats.Missing > 0) status += "\n" + string.Format(Strings.Parts.WindMaterialsMissingFmt, mats.Missing);
                if (mats.NotInMod > 0) status += "\n" + string.Format(Strings.Parts.WindMaterialsNotInModFmt, mats.NotInMod);
            }
            catch (Exception ex)
            {
                log.Warning(ex, "[Proteus] brush: could not set wind movement on the materials of {0}", rel);
                status += "\n" + string.Format(Strings.Parts.WindMaterialsFailedFmt, ex.Message);
            }
        }

        // A mod still being registered holds only this save, and its record is not read back while Penumbra compacts it.
        brushSaved = reload ? MeshVolumeService.PatchedCount(root) : 1;

        // NOT AfterModChange: that rebuilds the solve on the just-saved bytes and loses the undo history.
        // Reload BEFORE the redraw, or the redraw is handed the bytes Penumbra still has in memory.
        if (!refreshGame) return;

        // On the character, the preview shows the saved state reloaded in place, no redraw; elsewhere, and where Glamourer
        // cannot reload in place, a full redraw. A previewed reload is marked as our own so the compositor does not
        // recomposite. A material rewritten for wind is cached by the game, so wind always redraws.
        bool wind = tool == Tool.Wind;
        // An imported piece is never previewed: the composite rebuilds its shell from the file on reload.
        bool previewed = !showModelView && !preview.UnsupportedFor(TargetIsCustomizePart) && !TargetIsContent
                      && materialsChanged == 0 && !wind;

        // A mod still being registered: the preview, if up, already shows the saved file; the rest waits for it to be
        // switched on, which redraws (RedrawIfCopyEnabled).
        if (!reload)
        {
            if (previewed) previewDirty = true;
            return;
        }

        if (previewed || (wind && !showModelView)) compositor.ExpectOwnModEdit(modDir, "the live brush");
        penumbra.ReloadModDirectory(modDir);

        // The previewed push now shows the saved file itself, shared with sync pairs (see TickLivePreview).
        if (previewed) previewDirty = true;
        else if (preview.Active) EndLivePreview(refreshGame: true);
        else compositor.RedrawForChangedModel("Studio parts");
        // A preview taken down for the save took its hiding with it: put the locked parts away again.
        if (!previewed) SyncHiddenPreview();
    }

    private void RevertBrush()
    {
        // Not beside a size set or a refit's save making these files: the old backup could land on a model just made
        // again (#182, #249).
        if (shineJob != null || Editing || sizeSet.RunningOn(modDir) || retarget.SavingInto(modDir)
            || modDir is not { } dir || ModRoot() is not { } root) return;
        brushChangedAt = -1;   // an edit waiting to save must not land on top of the restore
        lastSave = null;
        knownFile = null;
        EndLivePreview(refreshGame: false);   // the redraw below replaces it with the restored file

        if (MeshVolumeService.HasTextures(root))
        {
            StartUndoJob(root, dir);
            return;
        }
        (status, statusIsError) = HairFlowPolicy.UndoStatus(MeshVolumeService.Revert(root));

        AfterModChange(root);   // redraws, so the character drops the cached brushed model
    }

    // ── other sizes ─────────────────────────────────────────────────────────

    /// <summary>
    /// Each other size's bytes as they were the first time the brush was applied to it for this model, so every apply
    /// replaces the last. Written from a worker thread; replaced, never cleared, when another model is opened.
    /// </summary>
    private ConcurrentDictionary<string, BrushSizeBase> sizeBases = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The apply running on a worker thread, or null; its result is taken up by <see cref="ConsumeApplySizes"/>.</summary>
    private Task<ApplySizesResult>? applySizesTask;

    /// <param name="Root">The mod root the task wrote into.</param>
    /// <param name="ModDir">The mod's Penumbra directory name, to reload.</param>
    private sealed record ApplySizesResult(string Root, string ModDir, int Applied, List<string> Problems, bool WornChanged);

    /// <summary>One size the apply writes: the file, its picker label, and whether the character is wearing it.</summary>
    private readonly record struct SizeTarget(string Rel, string Label, bool Worn);

    /// <summary><see cref="OtherSizes"/>' answer, and the model list and index it was worked out for.</summary>
    private List<int> otherSizesCache = [];
    private List<PenumbraModMeta.Redirect>? otherSizesModels;
    private int otherSizesIndex = -2;

    /// <summary>The mod's other files for the open model's game path, cached per model list and model.</summary>
    private List<int> OtherSizes()
    {
        if (ReferenceEquals(otherSizesModels, models) && otherSizesIndex == modelIndex) return otherSizesCache;
        otherSizesModels = models;
        otherSizesIndex = modelIndex;
        var result = otherSizesCache = [];
        if (modelIndex < 0 || modelIndex >= models.Count) return result;
        var current = models[modelIndex];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { MeshVolumeService.Rel(current.File) };
        for (int i = 0; i < models.Count; i++)
            if (string.Equals(models[i].GamePath, current.GamePath, StringComparison.OrdinalIgnoreCase)
                && seen.Add(MeshVolumeService.Rel(models[i].File)))
                result.Add(i);
        return result;
    }

    /// <summary>
    /// Carry the open model's brush edit onto every other size of it in the mod (see <see cref="BrushTransfer"/>),
    /// saving each through the brush's own backup. Runs on a worker thread with the edit snapshotted;
    /// <see cref="ConsumeApplySizes"/> does the framework-thread half.
    /// </summary>
    private void ApplyToOtherSizes()
    {
        // Nor while a size set or a refit's save is making the very files this would write.
        if (applySizesTask != null || shineJob != null || sizeSet.RunningOn(modDir) || retarget.SavingInto(modDir)) return;
        if (volume == null || parts == null || modDir == null || ModRoot() is not { } root) return;
        FlushPending();   // the open model is saved first, so every size in the mod agrees
        // The open model was made again: the edit on screen is of the old one, and has no business on the other sizes.
        if (reopenModelPending) return;
        if (modelIndex >= 0 && OpenFileReplaced(root, models[modelIndex].File))
        {
            DropReplacedEdit(models[modelIndex].File);
            return;
        }
        DropStaleSizeBases(root);

        var worn = WornFiles()
            .Where(w => string.Equals(w.Mod, modDir, StringComparison.OrdinalIgnoreCase))
            .Select(w => w.Rel)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = OtherSizes()
            .Select(i => new SizeTarget(MeshVolumeService.Rel(models[i].File), modelLabels[i],
                                        worn.Contains(MeshVolumeService.Rel(models[i].File))))
            .ToList();
        if (targets.Count == 0) return;

        var edit = BrushTransfer.Edit.From(volume, parts.Positions.Length / 3);
        var source = parts;
        var modRedirects = redirects;
        var bases = sizeBases;
        var gamePath = models[modelIndex].GamePath;
        var dir = modDir;
        var ps = Strings.Parts;

        applySizesTask = Task.Run(() =>
        {
            int applied = 0;
            bool wornChanged = false;
            var problems = new List<string>();
            foreach (var t in targets)
            {
                try
                {
                    var file = Path.Combine(root, t.Rel.Replace('/', Path.DirectorySeparatorChar));
                    var sizeBase = bases.GetOrAdd(t.Rel, _ => BrushSizeBase.Read(file));
                    // Made again or changed by something else since: these bytes would undo that.
                    if (sizeBase.Replaced(file))
                    {
                        problems.Add(string.Format(ps.BrushApplySizesProblemFmt, t.Label, ps.BrushApplySizesReplaced));
                        continue;
                    }
                    var bytes = sizeBase.Bytes;
                    if (ModelPartReader.Read(bytes) is not { } targetParts)
                    {
                        problems.Add(string.Format(ps.BrushApplySizesProblemFmt, t.Label, ps.Unreadable));
                        continue;
                    }

                    (HairFlowData Data, IReadOnlyDictionary<int, HairFlowMeshes.Answer> Answers)? flow = edit.Flow == null ? null
                        : FlowOf(bytes, targetParts, root, t.Rel, gamePath, path => textureLoader.LoadRawFile(null, path), edit.WindPainted);
                    var target = BrushTransfer.Transfer(edit, source, targetParts, flow);
                    if (target.SkinStillOutside > 0)
                        log.Information("[Proteus] brush: skin follow: {0} skin points still outside the cloth on {1}", target.SkinStillOutside, t.Rel);
                    var result = MeshVolumeService.Apply(root, t.Rel, bytes, target, writeUntouched: true);
                    if (result.FilesWritten > 0) sizeBase.NoteWritten(file);
                    if (!result.Ok)
                    {
                        problems.Add(string.Format(ps.BrushApplySizesProblemFmt, t.Label, result.Message));
                        continue;
                    }
                    if (target.WindEdited)
                        MeshVolumeService.ApplyWindMaterials(
                            root, targetParts.Parts.Where(p => !IsSkin(p)).Select(p => p.Material), modRedirects);
                    applied++;
                    wornChanged |= t.Worn;
                    if (flow is { } f && FlowLeftOut(targetParts, f.Answers) is { } leftOut)
                        problems.Add(string.Format(ps.BrushApplySizesProblemFmt, t.Label, leftOut));
                }
                catch (Exception ex)
                {
                    log.Warning(ex, "[Proteus] brush: could not apply to {0}", t.Rel);
                    problems.Add(string.Format(ps.BrushApplySizesProblemFmt, t.Label, ex.Message));
                }
            }
            return new ApplySizesResult(root, dir, applied, problems, wornChanged);
        });
    }

    /// <summary>
    /// Take up a finished <see cref="ApplyToOtherSizes"/> on the framework thread: say what happened, and tell
    /// Penumbra and the game. Called every frame the tab draws.
    /// </summary>
    private void ConsumeApplySizes()
    {
        if (applySizesTask is not { IsCompleted: true } task) return;
        applySizesTask = null;

        if (task.IsFaulted || task.IsCanceled)
        {
            log.Warning(task.Exception, "[Proteus] brush: applying to other sizes failed");
            statusIsError = true;
            status = task.Exception?.GetBaseException().Message ?? "";
            return;
        }

        var r = task.Result;
        statusIsError = r.Applied == 0 && r.Problems.Count > 0;
        status = string.Join("\n", new[] { string.Format(Strings.Parts.BrushAppliedSizesFmt, r.Applied) }.Concat(r.Problems));
        if (string.Equals(ModRoot(), r.Root, StringComparison.OrdinalIgnoreCase))
            brushSaved = MeshVolumeService.PatchedCount(r.Root);

        if (r.Applied == 0) return;
        // Sizes nobody is wearing need only Penumbra told; one the character IS wearing has to be redrawn to show.
        if (!r.WornChanged) compositor.ExpectOwnModEdit(r.ModDir, "the Studio");
        penumbra.ReloadModDirectory(r.ModDir);
        if (!r.WornChanged) return;
        if (preview.Active) EndLivePreview(refreshGame: true);
        else compositor.RedrawForChangedModel("Studio parts");
    }

    private void AfterBrushEdit()
    {
        if (volume == null) return;
        viewport.PositionOverride = volume.Positions();
        viewport.GeometryChanged();
        brushChangedAt = Environment.TickCount64;
    }

    // ── body retarget ───────────────────────────────────────────────────────

    /// <summary>
    /// Hand the Body size tool everything it needs for this frame. The panel reaches nothing of this class directly:
    /// what it may do arrives as a handful of callbacks, so the tab keeps sole ownership of the preview, the status
    /// line and the pending save.
    /// </summary>
    private void DrawRetarget()
    {
        var ps = Strings.Parts;
        // Every way this tool writes into the mod, its undo and the hair ports included, waits for a hair texture job.
        using var held = ImRaii.Disabled(shineJob != null);
        retarget.DrawGuide();
        bool vanillaOpen = vanilla != null;
        if (parts == null || brushBase == null || modelIndex < 0 || modelIndex >= models.Count
            || (!vanillaOpen && (ModRoot() == null || modDir == null)))
        {
            ImGui.TextWrapped(ps.RetargetNoModel);
            return;
        }

        // A hat or a ring of the game's own: nothing for a body to size. Said in the header too; nothing is made.
        if (vanilla is { Refittable: false })
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(ProteusStyle.Warn, ps.VanillaNotRefittable);
            ImGui.PopTextWrapPos();
            return;
        }

        // A hairstyle has no body to be sized for: its Body size tool ports it to the other races instead.
        if (!vanillaOpen && HairPortPanel.Shows(models[modelIndex].GamePath))
        {
            hairPort.Draw(ModRoot()!, modDir!, models[modelIndex].GamePath, models[modelIndex].File, changed =>
            {
                compositor.ExpectOwnModEdit(changed, "the Studio");
                penumbra.ReloadModDirectory(changed);
                compositor.RedrawForChangedModel("Studio parts");
                refreshModelsPending = true;   // the ports are models of the mod: list them
            });
            return;
        }

        // For the game's own gear both are null, which is what the panel reads as "no mod holds this yet".
        string? root = vanillaOpen ? null : ModRoot();
        string? dir = vanillaOpen ? null : modDir;
        // Its game path stands in for the file a mod's model would be keyed by; the panel only caches against it.
        string rel = vanillaOpen ? vanilla!.Value.GamePath : MeshVolumeService.Rel(models[modelIndex].File);

        // The whole mod at once, first: the easier way, and the one most pieces need. The game's own gear has no mod to add
        // sizes to.
        if (root != null && dir != null)
        {
            // For both sections below. Not for the game's own gear, which was made for no body mod.
            ProteusStyle.WarnWrapped(Strings.AutoRefit.OriginalBody);
            ImGui.Spacing();
            // A waiting brush edit goes in before the run reads the models; the run may then make them again.
            sizeSet.Draw(root, dir, () => applySizesTask == null && shineJob == null && FlushPending(), changed =>
            {
                compositor.ExpectOwnModEdit(changed, "the Studio");
                penumbra.ReloadModDirectory(changed);
                compositor.RedrawForChangedModel("Studio parts");
                refreshModelsPending = true;   // the new sizes are models of the mod: list them
            });
            ImGui.Spacing();
        }

        retarget.Draw(new BodyRetargetPanel.RetargetContext(
            root, dir, rel, models[modelIndex].GamePath,
            modelLabels[modelIndex], parts, brushBase, redirects,
            FlushPending: () => FlushPending(),
            PushPreview: PushRetargetPreview,
            EndPreview: () => EndLivePreview(refreshGame: true),
            SetStatus: (text, error) => { status = text.Length > 0 ? text : null; statusIsError = error; },
            BeforeSave: BeforeRefitSave,
            AfterModChange: (changed, afterReload) =>
            {
                SayEditReplaced();
                // Whichever mod the save actually wrote into: the garment's own, or one made to hold its refits.
                changed ??= modDir ?? lastRefitModDir;
                if (changed != null)
                {
                    compositor.ExpectOwnModEdit(changed, "the Studio");
                    penumbra.ReloadModDirectory(changed);
                    afterReload?.Invoke(changed);
                }
                compositor.RedrawForChangedModel("Studio parts");
                // The save added a model (or an undo took one away): list it, so the new size can be opened here.
                // Next frame, not now: this runs inside the side panel, and the model view drawn after it in this same
                // frame must not find the open model closed under it.
                refreshModelsPending = true;
            },
            Held: RetargetHolds,
            SaveMod: (bodyName, create) => RefitModFor(bodyName, create),
            KeepShape: RetargetShapes,
            Wearer: RetargetWearer,
            OpenModelAt: vanillaOpen ? path => () => openGamePathPending = path : path =>
                SiblingModelIndex(models, models[modelIndex], path) is var at and >= 0
                    ? () => openModelPending = at
                    : null));
    }

    /// <summary>The racial deformer, read once — the live brush reads its own the same way.</summary>
    private XivLiveMesh.PbdFile? retargetPbd;
    private bool retargetPbdTried;

    /// <summary>
    /// The character a garment is refitted for, for Body size to bake a model of their race from one drawn from
    /// another's. Null while there is no skeleton or no deformer to read.
    /// </summary>
    private RacialModelBake.Wearer? RetargetWearer()
    {
        if (LiveCharacter.PlayerSkeleton(Plugin.ObjectTable) is not { } skeleton) return null;
        if (!retargetPbdTried)
        {
            retargetPbdTried = true;
            retargetPbd = LiveCharacter.LoadPbd(penumbra, Plugin.DataManager, log);
        }
        return retargetPbd == null ? null : new RacialModelBake.Wearer(skeleton.GenderRace, skeleton.Parents, retargetPbd);
    }

    /// <summary>
    /// The mod this garment keeps its refits in when they are not going into the mod it came from: found, or made.
    /// Penumbra IPC, so it runs here on the framework thread where the panel hands the question over rather than
    /// inside its save task.
    /// </summary>
    private (string Root, string Dir)? RefitModFor(string bodyName, bool create)
    {
        if (penumbra.GetModDirectory() is not { Length: > 0 } modsRoot) return null;
        if (RefitSubject() is not { } subject) return null;

        if (!create)
            return RefitModService.Find(modsRoot, subject, bodyName) is { } found
                ? (found, Path.GetFileName(found))
                : null;

        var made = refitMods.Ensure(subject, bodyName, folder: RefitModService.OwnModsFolder);
        if (!made.Ok)
        {
            status = made.Message;
            statusIsError = true;
            return null;
        }
        lastRefitModDir = made.Dir;
        return (made.Root, made.Dir);
    }

    /// <summary>
    /// What a mod made for this garment's refits is named after: the mod it came from, or — for the game's own gear,
    /// which came from no mod — the item itself.
    /// <para/>
    /// The source mod and not the item, so an outfit whose top and skirt are different items still collects in one
    /// place. The game's gear has no such grouping to preserve and every piece is its own item.
    /// </summary>
    private string? RefitSubject()
    {
        if (vanilla is { } item) return item.ItemName;
        if (modDir == null) return null;
        return mods != null && mods.TryGetValue(modDir, out string? name) && name.Length > 0 ? name : modDir;
    }

    /// <summary>The mod last made for a refit — what to reload after the save writes into it.</summary>
    private string? lastRefitModDir;

    /// <summary>
    /// Put a refitted model on the character, through the same temporary redirect the brush previews with.
    /// <para/>
    /// The bytes are complete rather than an edit to tick towards, so this pushes once and does not set
    /// <see cref="previewDirty"/>: there is no stroke behind it to throttle.
    /// </summary>
    /// <returns>False only when the preview is busy and the push should be tried again next frame. A model that can
    /// never be previewed here answers true, so the caller stops retrying.</returns>
    private bool PushRetargetPreview(byte[] bytes)
    {
        if (modelIndex < 0 || modelIndex >= models.Count) return true;
        if (preview.UnsupportedFor(TargetIsCustomizePart) || TargetIsContent) return true;

        var gamePaths = OpenModelGamePaths();
        if (gamePaths.Count == 0) return true;

        if (!preview.Push(bytes, gamePaths, TargetIsCustomizePart)) return false;
        previewHides = 0;   // the refit's model, every part drawn
        share.NotSharing();   // an unsaved refit: no share is owed over it
        return true;
    }

    /// <summary>
    /// Every game path the open model is drawn as — what a preview has to be pushed on.
    /// <para/>
    /// For a mod's model that is every redirect pointing at its file, since one file often serves several races. The
    /// game's own gear publishes no redirect at all: the path it is drawn from is the answer, and the only one.
    /// </summary>
    private HashSet<string> OpenModelGamePaths()
    {
        if (vanilla is { } item) return new HashSet<string>(StringComparer.OrdinalIgnoreCase) { item.GamePath };
        if (modelIndex < 0 || modelIndex >= models.Count) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var file = models[modelIndex].File.Replace('\\', '/');
        return redirects
            .Where(r => string.Equals(r.File.Replace('\\', '/'), file, StringComparison.OrdinalIgnoreCase))
            .Select(r => r.GamePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    // ── staging ─────────────────────────────────────────────────────────────

    private void DrawStaging()
    {
        var ps = Strings.Parts;

        // An imported piece takes switches too: it is worn on a host item, so Proteus hides its parts itself from the
        // sidecar, which MeshToggleService.SyncContentAttributes keeps in step with the group written here.
        int free = freeLetters;

        ImGui.TextDisabled(string.Format(ps.SelectedFmt, ticked.Count));

        ImGui.Spacing();
        int left = free - pending.Count;
        if (left <= 0)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(ProteusStyle.Warn, ps.NoBudget);
            ImGui.PopTextWrapPos();
        }
        else
        {
            ImGui.TextDisabled(string.Format(ps.BudgetFmt, left));
        }

        // The Add button on its own line: in the side panel a name box and a button side by side do not fit.
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.6f);
        ImGui.InputText(ps.ToggleName, ref toggleName, 64);

        // A repeated name makes Write refuse the whole list, so it is stopped here where it is typed: against the
        // switches waiting here and the ones this item already has.
        string typed = toggleName.Trim();
        IReadOnlyCollection<string> written = modelIndex >= 0 && modelIndex < models.Count
            ? MeshToggleService.WrittenNames(existing, models[modelIndex].GamePath)
            : [];
        bool nameTaken = pending.Select(p => p.Name).Concat(written)
            .Any(n => string.Equals(n, typed, StringComparison.OrdinalIgnoreCase));
        bool canAdd = left > 0 && ticked.Count > 0 && !string.IsNullOrWhiteSpace(toggleName) && !nameTaken;
        using (ImRaii.Disabled(!canAdd))
            if (ImGui.Button(ps.AddBtn, FullWidth()))
            {
                pending.Add((toggleName.Trim(), [.. ticked]));
                ticked.Clear();
                toggleName = string.Empty;
                writeError = null;
                viewport.Recolour();
            }
        if (!canAdd && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(ticked.Count == 0 ? ps.NeedParts : nameTaken ? ps.NameTaken : ps.NeedName);

        // The other way to use the ticked parts: a new slotless accessory instead of a switch. Not limited by the budget.
        DrawAccessorySave();

        if (pending.Count == 0) return;

        ImGui.Spacing();
        ProteusStyle.SectionHeader(ps.PendingHeader);
        for (int i = 0; i < pending.Count; i++)
        {
            var (name, list) = pending[i];
            // Wrapped, since a switch's part list runs long and the side panel is narrow.
            ImGui.PushTextWrapPos(0);
            ImGui.TextUnformatted(string.Format(ps.PendingFmt, name, string.Join(", ", list)));
            ImGui.PopTextWrapPos();
            if (ImGui.Button($"{ps.RemoveBtn}##rm{i}", FullWidth())) { pending.RemoveAt(i); writeError = null; break; }
        }

        ImGui.Spacing();
        if (ImGui.Button(ps.WriteBtn, FullWidth())) Commit();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(ps.WriteTip);
        ImGui.TextColored(ProteusStyle.Warn, ps.NotWrittenYet);

        if (writeError != null)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(ProteusStyle.Bad, writeError);
            ImGui.PopTextWrapPos();
        }
    }

    /// <summary>What Proteus has already put into this mod, and the way back out.</summary>
    private void DrawExisting()
    {
        var ps = Strings.Parts;
        if (!ShowsUndo(existing)) return;

        ProteusStyle.SectionHeader(ps.ExistingHeader);
        // Listed per item, because that is how they are grouped in Penumbra; an item whose switches were all deleted in
        // Penumbra has no line, but Undo still puts its files back.
        foreach (var line in ExistingLines(existing!))
            ImGui.TextDisabled(line);
        if (ProteusStyle.ArmedButton(ps.RevertBtn)) Revert();
        ImGui.Separator();
    }

    private void DrawStatus()
    {
        if (status == null) return;
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(statusIsError ? ProteusStyle.Bad : ProteusStyle.Ok, status);
        ImGui.PopTextWrapPos();
        ImGui.Spacing();
    }

    // ── writing ─────────────────────────────────────────────────────────────

    /// <summary>
    /// The variant of <paramref name="gamePath"/>'s item the character is wearing, read off the draw object; null when
    /// they are not wearing it. See <see cref="MeshToggleService.Write"/>'s <c>wornVariant</c>.
    /// </summary>
    private static int? WornVariant(string gamePath)
    {
        if (ContentSlot.Parse(gamePath) is not { } p || ContentSlot.SetIdOf(p.SetTag) is not { } setId) return null;
        string leaf = Path.GetFileNameWithoutExtension(gamePath);
        string suffix = leaf[(leaf.LastIndexOf('_') + 1)..];
        var player = Plugin.ObjectTable.LocalPlayer;
        return EquippedSlotVariants.Read(player?.Address ?? 0)
            .FirstOrDefault(s => s.SetId == setId && string.Equals(s.Suffix, suffix, StringComparison.OrdinalIgnoreCase))
            is { SetId: > 0 } worn ? worn.Variant : null;
    }

    private void Commit()
    {
        var ps = Strings.Parts;
        // A size set, matcap or accessory save is writing into the mod: the switches wait for it. The staged list stays.
        if (JobsRunning)
        {
            writeError = ps.WriteBusy;
            return;
        }

        // A brush save rewrites the whole model from its opening bytes and would erase the switch, so save first;
        // if that fails the switch is not written.
        if (!FlushPending()) return;

        // Switches deleted in Penumbra are cleared before the plans are built, so they are built on the model as it is.
        if (vanilla == null) ReconcileOpenMod();
        if (parts == null || modelIndex < 0) return;

        // The flush has just copied the game's piece into a mod Penumbra is still registering, and compacting: the
        // switches wait for it rather than write into files it may be holding. The staged list stays.
        if (copyAwaitingEnable != null && string.Equals(copyAwaitingEnable, modDir, StringComparison.OrdinalIgnoreCase))
        {
            writeError = ps.VanillaCopyRegistering;
            return;
        }

        var byLabel = parts.Parts.ToDictionary(p => p.Label, StringComparer.Ordinal);
        var plans = pending
            .Select(t => new MeshToggleService.Plan(
                t.Name, t.Parts.Where(byLabel.ContainsKey).Select(l => byLabel[l]).ToList()))
            .Where(p => p.Parts.Count > 0)
            .ToList();

        // The game's own gear, with no brush edit before it to have copied it already: the switches are its first change.
        if (vanilla is { } piece)
        {
            CommitVanilla(piece, plans);
            return;
        }
        if (ModRoot() is not { } root) return;

        // An imported pack's pieces publish nothing, so its other copies at this game path (another size, say) are
        // offered as siblings from the sidecar rows.
        var siblings = redirects.Concat(models.Where(m => contentFiles.Contains(m.File))).ToList();
        var result = MeshToggleService.Write(
            root, models[modelIndex], parts, plans, siblings,
            gamePath => textureLoader.LoadRawFile(null, gamePath),
            WornVariant(models[modelIndex].GamePath));
#if PROTEUS_TEST_HARNESS
        lastWriteOutcome = result;
#endif

        if (!result.Ok)
        {
            // Shown under the Write button only; the pending list stays, so the user can fix it and press again.
            // The cleanup Write ran first may have changed the mod even so: Penumbra and the model catch up.
            if (result.Reconciled is { Worth: true } tidied)
            {
                if (tidied.Changed) ReopenKeepingStaged(root, result.Files, reload: true);
                ShowReconciled(tidied);
            }
            writeError = result.Message;
            log.Warning("[Proteus] parts: {0}", result.Message);
            return;
        }

        statusIsError = false;
        status = string.Format(ps.WrittenFmt, plans.Count, result.GroupName);
        if (result.Skipped.Count > 0) status += "\n" + string.Format(ps.SkippedFmt, result.Skipped.Count);
        // Switches deleted in Penumbra that this Write's own cleanup cleared, and any file it had to leave.
        if (result.Reconciled is { } tidy && ReconciledStatus(tidy) is { Length: > 0 } tidyLine)
        {
            status += "\n" + tidyLine;
            statusIsError = ReconciledIsError(tidy);
        }

        pending.Clear();
        writeError = null;
        ticked.Clear();
        AfterModChange(root, result.Files);
    }

    private void Revert()
    {
        if (ModRoot() is not { } root) return;
        if (shineJob != null)
        {
            status = Strings.Parts.WriteBusy;
            statusIsError = true;
            return;
        }

        // Same reason as Commit: a pending brush edit flushed after the restore would put the switches back.
        // If the save fails, nothing is restored.
        if (!FlushPending()) return;

        var result = MeshToggleService.Revert(root);
        statusIsError = !result.Ok;
        status = result.Ok ? string.Format(Strings.Parts.RevertedFmt, result.FilesPatched) : result.Message;

        pending.Clear();
        writeError = null;
        ticked.Clear();
        AfterModChange(root, result.Files);
    }

    /// <summary>
    /// Re-read everything the mod's files say, make Penumbra do the same, and redraw so the character shows it; a split
    /// renumbers parts.
    /// </summary>
    /// <param name="changedFiles">The model files written, mod-relative; null when not known, which always redraws.</param>
    /// <param name="copied">For a mod Penumbra is still registering (<see cref="CommitVanilla"/>): the open model's
    /// bytes and the switch record as written, read back from those rather than from files Penumbra may be holding.
    /// Nothing is reloaded or redrawn; switching the mod on does that (<see cref="RedrawIfCopyEnabled"/>).</param>
    private void AfterModChange(string root, IReadOnlyCollection<string>? changedFiles = null,
                                (byte[]? Model, MeshToggleRecord? Record)? copied = null)
    {
        // Read before SelectModel, against the redirect list the files were written under.
        bool onlyContent = changedFiles is { Count: > 0 } && changedFiles.All(IsContentOnly);

        existing = copied is { } c ? c.Record : MeshToggleService.ReadRecord(root);
        brushSaved = copied != null ? 0 : MeshVolumeService.PatchedCount(root);
        viewport.Clear();   // so it rebuilds its pickable set against the edited model
        // Down without a redraw: SelectModel's own would run before the reload and draw the mod as Penumbra still has it.
        EndLivePreview(refreshGame: false);
        if (modelIndex >= 0) SelectModel(modelIndex, copied?.Model);
        if (copied != null) return;
        ReloadMod(root, changedFiles, onlyContent);
    }

    /// <summary>
    /// The tail of <see cref="AfterModChange"/>: Penumbra reloads the mod, the composite is rebuilt and the character
    /// redrawn — without reopening the model, so the brush keeps its undo (a cleanup that changed only the record or
    /// the manifest).
    /// </summary>
    /// <param name="onlyContent">Worked out by the caller when it reopened the model first; otherwise here.</param>
    private void ReloadMod(string root, IReadOnlyCollection<string>? changedFiles, bool? onlyContent = null)
    {
        onlyContent ??= changedFiles is { Count: > 0 } && changedFiles.All(IsContentOnly);
        if (modDir != null) penumbra.ReloadModDirectory(modDir);
        compositor.TriggerRecomposite("parts-written");

        // A recomposite does not redraw gear: without this the character keeps the cached model, and a new switch hides
        // nothing until something else redraws it. Not for imported pieces alone: the recomposite rebuilds their shell and
        // a changed shell model fully redraws, so a second redraw here would only flicker.
        if (onlyContent != true) compositor.RedrawForChangedModel("Studio parts");
    }

    /// <summary>An imported piece's file that the mod does not also publish: only the composite ever draws it.</summary>
    private bool IsContentOnly(string file)
    {
        // Compared slash-normalised: contentFiles holds the sidecar's spelling, the written files the model rows'.
        var key = file.Replace('\\', '/');
        bool Same(string other) => string.Equals(other.Replace('\\', '/'), key, StringComparison.OrdinalIgnoreCase);
        return contentFiles.Any(Same) && !redirects.Any(r => Same(r.File));
    }

}
