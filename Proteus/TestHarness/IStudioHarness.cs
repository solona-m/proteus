using System.Collections.Generic;
using System.Numerics;

namespace Proteus.TestHarness;

/// <summary>A file a harness save wrote, mod-relative with forward slashes, and its SHA-256 as on disk after it.</summary>
internal sealed record StudioFile(string File, string Sha256);

/// <summary>The Studio's status line in <c>/studio</c>: free text the plugin wrote, scrubbed of the session's names by
/// the harness (and only it: keys, folders and labels are left as they are).</summary>
internal sealed record StudioStatusLine(string text, bool isError);

/// <summary>A refusal from the Studio: status, code and message, as the routes answer them.</summary>
internal sealed record StudioRefusal(int Status, string Code, string Message);

/// <summary>What <c>studio-open</c> did: refused, or opened <see cref="File"/> with the panel as it was kept to put back.</summary>
/// <param name="Snapshot">The panel as it was before the harness first changed it: the Studio's own, opaque here.</param>
/// <param name="WindowOpened">The harness opened the window (it was closed), so put-back closes it again.</param>
/// <param name="EditVersion">The new solve's edit counter as opened.</param>
internal sealed record StudioOpenOutcome(StudioRefusal? Refused, string? File, object? Snapshot, bool WindowOpened,
                                         int EditVersion, IReadOnlyDictionary<string, object?>? State);

/// <summary>The controls <c>studio-set</c> changes, already validated; null or empty for those not given.</summary>
/// <param name="FalloffMm">The Move tools' falloff ("adjacent" reach), in millimetres (#86: QA reproduces a Whole-parts
/// drag with the falloff it was made with).</param>
internal sealed record StudioSetRequest(string? Tool, string? Mode, string? View, bool? Mirror, bool? Adjacent, bool? MoveSkin,
                                        bool UnlockAll, IReadOnlyList<string> Lock, IReadOnlyList<string> Unlock, string? Part,
                                        float? FalloffMm = null, bool? Freeze = null);

/// <summary>What <c>studio-set</c> did: per lock label locked / unlocked / unchanged / refused, and whether the part was taken.</summary>
/// <param name="EditVersion">The solve's edit counter after the controls changed.</param>
internal sealed record StudioSetOutcome(StudioRefusal? Refused, IReadOnlyList<(string Label, string Result)> Locks, bool? Chosen,
                                        int EditVersion, IReadOnlyDictionary<string, object?>? State);

/// <summary>One drag, already validated: a Move by <see cref="Offset"/> (metres), a Rotate by <see cref="Degrees"/>
/// about <see cref="Axis"/>, a Scale by <see cref="Factors"/>, or <c>undo</c>.</summary>
internal sealed record StudioDragRequest(string Kind, Vector3 Offset, Vector3 Axis, float Degrees, Vector3 Factors);

/// <summary>What <c>studio-drag</c> did, and the files the harness has saved in the mod since the session began.</summary>
/// <param name="Nodes">How many vertices moved.</param>
/// <param name="Saved">The edit is on disk (no save owed).</param>
/// <param name="Files">Every file of the mod's Studio record this session's saves wrote, hashed after this one.</param>
/// <param name="EditVersion">The solve's edit counter after the drag.</param>
internal sealed record StudioDragOutcome(StudioRefusal? Refused, string Kind, bool Moved, int Nodes, float WorstMm, Vector3? Pivot,
                                         bool Saved, string? Status, bool StatusIsError, IReadOnlyList<StudioFile> Files,
                                         int EditVersion, IReadOnlyDictionary<string, object?>? State);

/// <summary>One stroke of the Hair flow tool, already validated: <c>points</c> in the model, <c>screen</c> pixels, or
/// <c>uv</c> for its Set from UVs.</summary>
internal sealed record StudioCombRequest(string Kind, IReadOnlyList<Vector3> Points, IReadOnlyList<Vector2> Screen, float RadiusMm,
                                         float Strength, Vector3 ToViewer, bool Smooth);

/// <summary>A vertex a stroke turned, and its stored direction (tip to root) before and after.</summary>
internal sealed record StudioCombSample(int Vertex, Vector3 Before, Vector3 After);

/// <summary>What <c>studio-comb</c> did.</summary>
/// <param name="Changed">Vertices changed, counted once per dab.</param>
/// <param name="MeshesAdded">Combed meshes whose file stored no directions.</param>
/// <param name="MeshesRefused">Hair meshes that can't be combed: no room, or a type that can't be written.</param>
/// <param name="BoneTurnDeg">A screen stroke's: the turn between the bones under its first and last points.</param>
internal sealed record StudioCombOutcome(StudioRefusal? Refused, string Kind, int Changed, int MeshesAdded, int MeshesRefused,
                                         bool Saved, string? Status, bool StatusIsError, IReadOnlyList<StudioCombSample> Sample,
                                         float? BoneTurnDeg, IReadOnlyList<StudioFile> Files, int EditVersion,
                                         IReadOnlyDictionary<string, object?>? State);

/// <summary><c>GET /studio/flow</c>, already validated.</summary>
internal sealed record StudioFlowRequest(string Part, int Count);

/// <summary>What <c>GET /studio/flow</c> found: refused, or its answer body.</summary>
internal sealed record StudioFlowOutcome(StudioRefusal? Refused, object? Body);

/// <summary>What starting <c>studio-shine</c> did: refused, or started the panel's job <see cref="Run"/>.</summary>
internal sealed record StudioShineStart(StudioRefusal? Refused, int Run);

/// <summary>That job's state: still writing, or done with <see cref="Result"/>.</summary>
internal sealed record StudioShineStatus(bool Running, StudioShineResult? Result);

/// <summary>A texture <c>studio-shine</c> did not set, mod-relative, and why.</summary>
internal sealed record StudioShineSkip(string File, string Reason);

/// <summary>A finished set.</summary>
/// <param name="Files">The textures the session has changed and the record still names, hashed after this set.</param>
/// <param name="Left">The hair's textures the tool leaves alone.</param>
/// <param name="Failed">The textures this set could not write.</param>
internal sealed record StudioShineResult(int Percent, IReadOnlyList<StudioFile> Files, IReadOnlyList<StudioShineSkip> Left,
                                         IReadOnlyList<StudioShineSkip> Failed, string? Error);

/// <summary>The Matcaps tool's click preview, already validated: tick <see cref="Parts"/> and click an image or a library
/// option, or <see cref="End"/> the preview.</summary>
internal sealed record StudioMatcapPreviewRequest(IReadOnlyList<string> Parts, string? Image, bool Pack, string? Library,
                                                  string? Group, string? Option, bool End,
                                                  int Row = 0, Services.SubRowPick Sub = Services.SubRowPick.Both,
                                                  string? Material = null);

/// <summary>What <c>matcap-preview</c> did: refused, or the preview's state (see <c>/studio</c>'s <c>matcapPreview</c>).</summary>
internal sealed record StudioMatcapPreviewOutcome(StudioRefusal? Refused, object? Preview, IReadOnlyDictionary<string, object?>? State);

/// <summary><c>GET /studio/pick-probe</c>'s aim, already validated: a screen point (viewport pixels, top-left origin), or a
/// worn model (file, game path or one unique substring) with an optional attribute and triangle index.</summary>
internal sealed record StudioPickProbeRequest(Vector2? Screen, string? Model, string? Attribute, int? Index);

/// <summary>What the pick probe found: refused, or its answer body (see <c>adversarial-qa.md</c>).</summary>
internal sealed record StudioPickProbeOutcome(StudioRefusal? Refused, object? Body);

/// <summary><c>studio-accessory</c>, already validated: the parts to save as a new accessory mod, and its name (the
/// Name box's text; null or empty for the default).</summary>
internal sealed record StudioAccessoryRequest(IReadOnlyList<string> Parts, string? Name);

/// <summary>What starting <c>studio-accessory</c> did: refused, or started save number <see cref="Run"/>.</summary>
internal sealed record StudioAccessoryStart(StudioRefusal? Refused, int Run);

/// <summary>Save <see cref="Run"/>'s state: still writing, or done with <see cref="Result"/>.</summary>
/// <param name="Result">Null while running. The new mod is named by folder only; every path is mod-relative.</param>
internal sealed record StudioAccessoryStatus(int Run, bool Running, StudioAccessoryResult? Result);

/// <summary>One material the accessory copied: the name the model draws it by, its file in the new mod, and whether it
/// came from the source mod or the game.</summary>
internal sealed record StudioAccessoryMaterial(string Name, string File, string From);

/// <summary>A finished accessory save. <see cref="Code"/> is empty on success, else a writer or registration code.</summary>
/// <param name="Registered">Penumbra accepted the folder (AddMod); filing it follows across frames, and it is never
/// switched on by the harness.</param>
/// <param name="OwnedTextures">The textures copied under paths only the accessory owns, mod-relative.</param>
/// <param name="ResultLine">The Studio's status line for the save (mod names only).</param>
internal sealed record StudioAccessoryResult(string Code, string Message, string ModDir, string ModName,
                                             IReadOnlyList<StudioFile> Files, IReadOnlyList<string> Races,
                                             IReadOnlyList<string> SkinLeftOut, int TexturesFromGame, int TexturesMissing,
                                             int Skeletons, bool ExtraBoneWithoutSkeleton, bool Registered,
                                             IReadOnlyList<string>? Parts = null,
                                             IReadOnlyList<StudioAccessoryMaterial>? Materials = null,
                                             IReadOnlyList<string>? OwnedTextures = null, string? ResultLine = null);

/// <summary>One recorded part switch in <c>/studio</c>'s <c>switches</c> block.</summary>
/// <param name="LiveBy">Why the mod still drives its letter: <c>imc</c>, <c>varies</c>, <c>clear-beside-unknown</c>;
/// empty when the next cleanup finds it dead; null when the manifest could not be read.</param>
internal sealed record StudioSwitchLine(string Name, string Letter, IReadOnlyList<string>? LiveBy);

/// <summary>One item of the open mod's part-switch record.</summary>
internal sealed record StudioSwitchItem(string Group, int SetId, string Slot, bool Adopted, IReadOnlyList<StudioSwitchLine> Switches,
                                        IReadOnlyList<string> Retired, IReadOnlyList<string> Unhealed, IReadOnlyList<string> Files);

/// <summary>The open mod's part switches and the cleanup's state, for <c>/studio</c>.</summary>
/// <param name="Pending">A cleanup pass is owed.</param>
/// <param name="AfterBrush">A pass waits for the brush's own save.</param>
/// <param name="HarnessHeld">The harness session holds the mod: no automatic pass writes into it.</param>
internal sealed record StudioSwitchesView(IReadOnlyList<StudioSwitchItem> Items, bool Pending, bool AfterBrush, bool HarnessHeld);

/// <summary>A file the cleanup left because a later edit of <see cref="Feature"/> holds it.</summary>
internal sealed record StudioBlockedFile(string File, string Feature, bool Shown);

/// <summary>What a cleanup changed (switch names and the status line scrubbed by the harness).</summary>
internal sealed record StudioReconciled(IReadOnlyList<string> Dropped, IReadOnlyList<string> Files,
                                        IReadOnlyList<StudioBlockedFile> Blocked, IReadOnlyList<string> Retry,
                                        bool ManifestChanged);

/// <summary><c>studio-reconcile</c>, already validated: reload the mod in Penumbra first, as its "Reload mod" does.</summary>
internal sealed record StudioReconcileRequest(bool ReloadFirst);

/// <summary>One cleanup pass the harness ran on the session's mod.</summary>
/// <param name="Summary"><c>changed</c>, <c>nothing</c>, <c>held-back</c> (see <paramref name="HeldBy"/>) or
/// <c>waiting-for-brush</c>.</param>
internal sealed record StudioReconcileResult(string Summary, string? HeldBy, StudioReconciled? Done, bool Reopened, bool Reloaded,
                                             string? Status, bool StatusIsError, StudioSwitchesView? Switches);

/// <summary>What <c>studio-reconcile</c>'s panel call did: refused, or the pass.</summary>
internal sealed record StudioReconcileOutcome(StudioRefusal? Refused, StudioReconcileResult? Result);

/// <summary><c>studio-switch</c>, already validated: one switch to stage and write.</summary>
internal sealed record StudioSwitchRequest(string Name, IReadOnlyList<string> Parts);

/// <summary>What the Studio's Write did with the one staged switch.</summary>
/// <param name="Message">The text under the Write button when it refused (null on success).</param>
internal sealed record StudioSwitchResult(bool Ok, string? Message, string? Status, bool StatusIsError, string? GroupName,
                                          int FilesPatched, IReadOnlyList<string> Files, IReadOnlyList<string> Skipped,
                                          StudioReconciled? Reconciled, StudioSwitchesView? Switches);

/// <summary>What <c>studio-switch</c>'s panel call did: refused, or Write's result.</summary>
internal sealed record StudioSwitchOutcome(StudioRefusal? Refused, StudioSwitchResult? Result);

/// <summary>The harness's Studio session: what it opened, what it saved, and the panel to put back.</summary>
internal sealed class StudioSession(string modDir, string file, object snapshot, bool windowOpened)
{
    public string ModDir { get; } = modDir;
    public string File { get; } = file;
    public object Snapshot { get; } = snapshot;
    public bool WindowOpened { get; } = windowOpened;

    /// <summary>The files this session's saves wrote, by file, with the hash each last had on disk after a harness save.</summary>
    public Dictionary<string, string> Files { get; } = new(System.StringComparer.OrdinalIgnoreCase);

    /// <summary>The solve's edit counter after the harness's last drag; -1 before any.</summary>
    public int EditVersion { get; set; } = -1;

    /// <summary>Record a harness save: the files it wrote with their hashes now, and the edit counter.</summary>
    public void Record(IReadOnlyList<StudioFile> files, int editVersion)
    {
        foreach (var f in files) Files[f.File] = f.Sha256;
        EditVersion = editVersion;
    }
}

/// <summary>What put-back did to the Studio session.</summary>
/// <param name="Files">reverted / changed / none / failed.</param>
/// <param name="Panel">restored / changed / none.</param>
/// <param name="Keep">The session stays recorded: a failure to retry, or something else touched it.</param>
internal sealed record StudioPutBack(string Mod, string Files, string Panel, string? Code, bool Keep);

/// <summary>The Matcaps tool's dependencies, as the harness's matcap routes reach them.</summary>
/// <param name="Index">The shared library index (null before the plugin hands it over).</param>
/// <param name="ImageFolder">The global matcap image folder, or null without Penumbra.</param>
/// <param name="Penumbra">The library-selection seam (framework thread).</param>
/// <param name="Env">The environment <see cref="Services.Matcap.MatcapStudio.Prepare"/> runs in.</param>
/// <param name="ModsRoot">Penumbra's mods folder, or null.</param>
/// <param name="Mods">Penumbra's mod list (folder → name), or null.</param>
internal sealed record MatcapHarnessPort(
    Services.Matcap.MatcapIndex? Index, string? ImageFolder, Services.Matcap.IMatcapPenumbra Penumbra,
    Services.Matcap.MatcapStudio.Environment Env, string? ModsRoot, IReadOnlyDictionary<string, string>? Mods,
    System.Action<string>? ForgetFaceUpstream = null,
    // (mod root, game path, written files) -> the panel's drawn-file line after an Apply; framework thread.
    System.Func<string, string, IReadOnlyList<string>, string?>? DrawnStatus = null,
    // Proteus's own matcaps (downloaded into the plugin's config directory; nothing to put back).
    Services.Matcap.IMatcapPack? Pack = null,
    // Takes the Studio's matcap click preview off the character before a job writes, as the panel's Apply does; framework thread.
    System.Action? EndClickPreview = null,
    // After a job changed the mod (by folder): the Studio re-reads the open model if it is that mod's, as the panel's own
    // Apply does through its AfterModChange; framework thread.
    System.Action<string>? StudioModChanged = null,
    // (mod folder, mod-relative material file) -> the material has Colors-window colour rows in Proteus for that mod;
    // read from the last composite's entries (a snapshot, safe off the framework thread).
    System.Func<string, string, bool>? HasColours = null);

/// <summary>
/// The Studio as the test harness drives it: the panel's own code for each control, run on the framework thread between
/// frames. Implemented by the Studio panel in harness builds only.
/// </summary>
internal interface IStudioHarness
{
    /// <summary>The Studio's state, for <c>GET /studio</c>. Framework thread.</summary>
    IReadOnlyDictionary<string, object?> View();

    /// <summary>Whether <paramref name="file"/> of <paramref name="modDir"/> is the model open. Framework thread.</summary>
    bool IsOpen(string modDir, string file);

    /// <summary>A Studio edit is under way or not saved yet (a matcap job refuses rather than flush it). Framework thread.</summary>
    bool EditPending();

    /// <summary>What the Matcaps tool works with — its library index, image folder, Penumbra seam and environment — so the
    /// harness's matcap routes run the panel's own entry points. Framework thread.</summary>
    MatcapHarnessPort Matcaps();

    /// <summary>Open a mod's model as picking it does, keeping the panel as it was. Framework thread.</summary>
    StudioOpenOutcome Open(string modDir, string model, bool show);

    /// <summary>Put the open model on the character, as picking it in the list does. Framework thread.</summary>
    /// <param name="equip">Equips a slot's item: the session's, which records what was worn; null when it is on, else why not.</param>
    /// <returns>What it did; null when there was nothing to put on.</returns>
    object? Wear(System.Func<string, ulong, string?> equip);

    /// <summary>Set the controls as each one does — refused (studio-changed) unless the session's model is exactly as the
    /// harness left it. Framework thread.</summary>
    StudioSetOutcome Set(StudioSetRequest request, StudioSession session);

    /// <summary>Run one drag through the gizmo's own code, and save it — refused (studio-changed) unless the session's
    /// model and files are exactly as the harness left them, so a later put-back can never take the user's work for
    /// the harness's. Framework thread.</summary>
    StudioDragOutcome Drag(StudioDragRequest request, StudioSession session);

    /// <summary>Run one stroke of the Hair flow tool (or its Set from UVs) through the tool's own code, and save it —
    /// refused (studio-changed) as <see cref="Drag"/> is. Framework thread.</summary>
    StudioCombOutcome Comb(StudioCombRequest request, StudioSession session);

    /// <summary>Set the Hair flow tool's Shine through the tool's own job, as letting go of the slider does — refused
    /// (studio-changed) as <see cref="Drag"/> is. What it wrote is recorded in <paramref name="session"/> when it ends, whether
    /// or not anyone asks for its status. Framework thread.</summary>
    StudioShineStart StartShine(int percent, StudioSession session);

    /// <summary>The state of Shine job <paramref name="run"/>; null when it is not this panel's latest. Framework thread.</summary>
    StudioShineStatus? ShineStatus(int run, StudioSession session);

    /// <summary>A part's strand directions as the open edit has them. Framework thread. Reads only.</summary>
    StudioFlowOutcome Flow(StudioFlowRequest request);

    /// <summary>End the session at put-back: check, revert and restore in one call. Framework thread.</summary>
    StudioPutBack EndSession(StudioSession session, bool refreshGame);

    /// <summary>The Matcaps tool's click preview on the session's model, as a thumbnail click runs it: switch to Matcaps,
    /// tick the parts, pick and request. Writes nothing into any mod. Framework thread.</summary>
    StudioMatcapPreviewOutcome MatcapPreview(StudioMatcapPreviewRequest request, StudioSession session);

    /// <summary>What a click would pick on the live character along the probe's ray, as the Studio's own picking and
    /// target hit tests compute it, from the state the last drawn frame left. Framework thread. Reads only: no session,
    /// nothing to put back.</summary>
    StudioPickProbeOutcome PickProbe(StudioPickProbeRequest request);

    /// <summary>"Save the selected parts to an accessory mod" on the session's model: tick the parts, fill the Name box and
    /// press the button, refused as the button is disabled. The new mod is kept, never put back (as install-mod's).
    /// Framework thread.</summary>
    StudioAccessoryStart StartAccessory(StudioAccessoryRequest request, StudioSession session);

    /// <summary>The state of accessory save <paramref name="run"/>; null when that save is not this panel's latest.
    /// Framework thread.</summary>
    StudioAccessoryStatus? AccessoryStatus(int run);

    /// <summary>Run the Studio's cleanup of part switches deleted in Penumbra on the session's mod, as Refresh does,
    /// lifting the harness's own hold for this one call. Refused (studio-changed) unless the session's model and files
    /// are as the harness left them. The route has backed the mod up first. Framework thread.</summary>
    StudioReconcileOutcome Reconcile(StudioReconcileRequest request, StudioSession session);

    /// <summary>Stage one switch and press Write (the panel's own Commit, so Write and its own cleanup run). Refused
    /// (studio-changed, studio-has-drags, unknown-part) before anything is staged. The route has backed the mod up
    /// first. Framework thread.</summary>
    StudioSwitchOutcome WriteSwitch(StudioSwitchRequest request, StudioSession session);
}
