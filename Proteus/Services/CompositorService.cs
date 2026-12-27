using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CheapLoc;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Proteus.Interop;

namespace Proteus.Services;

using static Proteus.Services.InertModDiagnosis;

using static Proteus.Services.DrawnModelPaths;

using static Proteus.Services.IslandBlur;

using static Proteus.Services.OverlayBlend;

public partial class CompositorService : IDisposable
{
    private readonly PenumbraBridge penumbra;
    private readonly GlamourerBridge glamourer;
    private readonly SidecarDiscoveryService discovery;
    private readonly TextureLoader textureLoader;
    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly UVRemapService uvRemap;

    // Body-UV material suffixes (shared stem) and their UV body type, used by sibling
    // synthesis. _b/_a are body-UV only under /obj/body/, which InferBodyType enforces.
    /// <summary>
    /// How many overlays ahead of the blend to decode in the background. Deeper is not better: prefetch only pays
    /// when it completes before the blend reaches it. Must stay matched to TextureLoader's cache budget.
    /// </summary>
    private const int PrefetchDepth = 3;

    private static readonly (string Suffix, string BodyType)[] BodySuffixes =
    {
        ("_bibo.mtrl", "bibo"),
        ("_b.mtrl",    "gen3"),
        ("_eve.mtrl",  "gen3"),
        ("_a.mtrl",    "gen2"),
    };

    private string modsRoot;
    private string managedModDir;

    // Debounce slot for the recomposite trigger: cancels the pending run and issues the new one's token.
    private readonly DebounceGate recompositeGate = new();
    private readonly SecondSkinService secondSkin;

    /// <summary>
    /// What became of each overlay row matcap in the last composite that published (plan overlay-row-matcap D13). An
    /// immutable list swapped whole, read by the Colors window and the test harness.
    /// </summary>
    internal IReadOnlyList<Matcap.ShellMatcapOutcome> LastShellMatcaps { get; set; } = [];

    /// <summary>The user's matcap library, <c>&lt;mods&gt;\Proteus\Matcaps</c>; null before the mods folder is known.</summary>
    internal string? MatcapLibraryFolder
        => string.IsNullOrEmpty(managedModDir) ? null : Path.Combine(managedModDir, SidecarDiscoveryService.MatcapsSubdir);

    /// <summary>Proteus's own matcaps as far as downloaded; null before the plugin handed the pack over.</summary>
    internal IReadOnlyList<Matcap.MatcapImage>? MatcapPackImages => secondSkin.MatcapPack?.Available();

    /// <summary>Proteus's own matcaps, for the images an overlay's row may name.</summary>
    internal void UseMatcapPack(Matcap.IMatcapPack pack) => secondSkin.MatcapPack = pack;

    /// <summary>
    /// The bare body parts the published shell was cut from whose body mod draws one of several shapes by its options
    /// (NIRÆ's chests), with what each left out. Replaced whole, only when a composite publishes; a settings change is
    /// judged against it (<see cref="ShellBodyAtr.Moved"/>).
    /// </summary>
    private volatile IReadOnlyList<ShellBodyAtr.Use> _lastBodyAtrUses = [];

    /// <summary>At most one forced rebuild per shape change (see <see cref="ShellBodyAtr.ForceLatch"/>).</summary>
    private readonly ShellBodyAtr.ForceLatch _bodyAtrLatch = new();

    private readonly UvSeamMapService seamMaps;
    private readonly FaceUvDoublingService faceUv;

    private long _lastOwnRedrawTick = 0; // TickCount64 when we last called RedrawPlayer()
    private long _lastOwnReapplyTick = 0; // TickCount64 when we last called Glamourer ReapplyState()

    // Armed when we ask the game to rebuild the player's draw object, cleared by the first Gearset
    // finalization that follows. 0 = nothing outstanding. See ConsumeOwnRedrawEcho.
    private long _pendingRedrawEchoTick = 0;

    /// <summary>
    /// Whether the Gearset finalization now arriving is the echo of a redraw Proteus asked for; consumes that
    /// expectation either way, so it accounts for at most one Gearset. <paramref name="withinMs"/> bounds how
    /// long to wait for an echo that may never arrive. Not armed by the in-place reload, which produces no Gearset.
    /// </summary>
    public bool ConsumeOwnRedrawEcho(int withinMs)
    {
        var stamp = Interlocked.Exchange(ref _pendingRedrawEchoTick, 0);   // consume, expired or not
        if (stamp == 0) return false;
        var since = unchecked(Environment.TickCount64 - stamp);
        return since >= 0 && since < withinMs;
    }

    /// <summary>Record that we caused the redraw the game is about to perform (Glamourer echo suppression and
    /// the one-shot Gearset expectation).</summary>
    private void StampOwnRedraw()
    {
        var now = Environment.TickCount64;
        Interlocked.Exchange(ref _lastOwnRedrawTick, now);
        Interlocked.Exchange(ref _pendingRedrawEchoTick, now);
    }

    /// <summary>
    /// Withdraw the expectation <see cref="StampOwnRedraw"/> armed, for a redraw that never reached the game;
    /// otherwise it would swallow the player's next real gearset change.
    /// </summary>
    private void CancelOwnRedrawEcho()
        => Interlocked.Exchange(ref _pendingRedrawEchoTick, 0);

    /// <summary>Every redraw and in-place reload Proteus asks for, numbered with its cause in dalamud.log.</summary>
    private readonly RedrawLedger redrawLedger = new(() => Environment.TickCount64);

    /// <summary>
    /// Redraw the player through <paramref name="redraw"/>, stamped as our own (<see cref="StampOwnRedraw"/>) and logged
    /// with <paramref name="cause"/>. The one way Proteus redraws the player, so the log counts every one.
    /// A throw from <paramref name="redraw"/> (only while the plugin unloads) leaves its number without a line and its
    /// claim standing for the echo window; accepted, as the log ends there.
    /// </summary>
    private bool RedrawPlayerLogged(string cause, Func<bool> redraw)
    {
        int n = redrawLedger.Asking();
        StampOwnRedraw();
        bool reached = redraw();
        if (!reached) CancelOwnRedrawEcho();
        log.Information("{0}", redrawLedger.Answered(n, cause, reached));
        return reached;
    }

    /// <summary>
    /// Proteus is about to ask another plugin for something that may redraw the character (see
    /// <see cref="RedrawLedger.Expecting"/>): a redraw that follows is logged as ours. Any thread.
    /// </summary>
    /// <returns>The claim's id, for <see cref="WithdrawIndirectRedraw"/> when the request fails.</returns>
    public int ExpectIndirectRedraw(string cause)
    {
        var (id, line) = redrawLedger.Expecting(cause);
        log.Information("{0}", line);
        return id;
    }

    /// <summary>The request <see cref="ExpectIndirectRedraw"/> announced failed: no redraw of ours follows it.</summary>
    public void WithdrawIndirectRedraw(int id) => redrawLedger.Withdraw(id);

    // Non-persistent per-mod color override pushed by the design-binding system. When set, the
    // compositor uses these colors in place of each mod's metadata.json colors for the run; null
    // means "use metadata as authored". Reference assignment is atomic; read on the recomposite task.
    private volatile IReadOnlyDictionary<string, OverlayColorOverride>? _colorOverride;
    // Snapshot of the player's active material game paths, captured on the main thread at trigger
    // time so the background recomposite can filter without touching main-thread-only IPCs.
    private volatile HashSet<string>? _activeMtrlSnapshot;
    // Set when a body mod or the player collection changes — anything that could make _activeMtrlSnapshot
    // wrong without a redraw. The resource-tree walk is only paid for when this is set or the snapshot is cold.
    private volatile bool _activeMtrlSnapshotDirty;
    // The snapshot needs a fresh walk, but no body mod changed: nothing to reload (a post-settle correction).
    private volatile bool _activeMtrlSnapshotRewalk;
    // Every game path the last composite read as a base (PrimeUpstreamCache's return value): a mod that
    // redirects none of these cannot change our output. Not _upstreamByGamePath, which is renewed after
    // every settings change. Set and hash share one immutable record so they can never disagree.
    // Hash is content-derived because verdicts keyed on it persist across sessions. Signature hashes the
    // material paths the composite targets; paths are dropped when it changes. See RecordCompositeBaseKeys.
    private sealed record BaseKeySet(HashSet<string> Paths, int Hash, int Signature);
    private volatile BaseKeySet? _compositeBaseKeys;

    /// <summary>
    /// Which file each base path resolved to at the end of the last composite; a copy of
    /// <see cref="_upstreamByGamePath"/> that <see cref="RenewUpstreams"/> does not touch, so
    /// <see cref="ModSettingMovedABase"/> can ask whether a settings change moved anything we read.
    /// </summary>
    private volatile IReadOnlyDictionary<string, string>? _lastBaseUpstreams;

    /// <summary>
    /// Mods with a deferred <see cref="ModSettingMovedABase"/> re-check in flight, so a user dragging a
    /// slider or clicking through a group does not queue one per event. Each holds the materials reload it owes.
    /// </summary>
    private readonly ConcurrentDictionary<string, RecheckDebt> _pendingMoveRecheck = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When the last redraw refreshed the active-material snapshot (<see cref="Environment.TickCount64"/>): a
    /// materials debt older than this was answered by it.</summary>
    private long _lastSnapshotRefreshTick;

    /// <summary>
    /// How long after a settings change the deferred re-check re-asks whether a base moved. Penumbra recomputes
    /// the collection cache asynchronously, so the immediate answer can still be the pre-change winner.
    /// </summary>
    private const int MovedBaseRecheckMs = 1200;

    /// <summary>How long that re-check waits for a pending or running composite before it judges beside it.</summary>
    private const int MovedBaseIdleCapMs = 10_000;

    /// <summary>The same wait for a mod that provided none of our bases when it changed: only the composite then pending or
    /// running can say whether it does.</summary>
    private const int UnknownModIdleCapMs = 60_000;

    /// <summary>1 when something may have moved a remembered source since the last renewal
    /// (<see cref="InvalidateUpstreamCache"/>, <see cref="RenewUpstreams"/>).</summary>
    private int _upstreamsStale;
    // Signature of the equipped gear models the second skin cuts its shells from (feet/legs/hands/body).
    // Equipping fires no mod or design event, so this redraw-time diff is the only signal. Null until the first redraw.
    private string? _lastEquipSignature;
    // Per gear-overlay shell material file names (ss_{letter}_{hash}.mtrl), keyed by (mod, group, option), from
    // the last shell build. Built on the composite thread, read on the UI thread; immutable once assigned.
    private volatile Dictionary<(string ModDir, string? Group, string? Option), List<string>> _shellMaterials = new();

    /// <summary>
    /// The shell material file names (ss_{letter}_{hash}.mtrl) for a gear overlay, or null if none were built. Match
    /// them against live handles by stem (<see cref="ShellOutputNames.ShellKeyOf"/>): the hash changes with every edit.
    /// </summary>
    public IReadOnlyList<string>? GetShellMaterials(string modDir, string? group, string? option)
        => _shellMaterials.TryGetValue((modDir, group, option), out var leaves) ? leaves : null;

    // Shell stem (ss_{letter}) → what its rows want from the scene light, from the last shell build. Same
    // publish contract as _shellMaterials, so the framework thread reads it every frame with no lock.
    private volatile Dictionary<string, ShellLightProfile> _shellLight = new();

    /// <summary>
    /// The light response of a shell material, or null when it asks for none (the common, fast path). Looked up by
    /// stem, so any revision of the material's name (or the legacy <c>ss_{letter}.mtrl</c>) finds it.
    /// </summary>
    public ShellLightProfile? GetShellLight(string materialLeaf)
        => _shellLight.TryGetValue(ShellOutputNames.ShellKeyOf(materialLeaf), out var p) ? p : null;

    /// <summary>Whether any live shell asks for a light response; lets the per-frame applier skip its pass.</summary>
    public bool AnyShellLight => _shellLight.Count > 0;

    // Mod directory → the content materials of that mod backing a drawn mesh in the last composite, as
    // paths relative to the mod root. Same publish contract as _shellMaterials: assembled on the composite
    // thread, swapped in as one reference, never mutated afterwards.
    private volatile Dictionary<string, HashSet<string>> _contentMaterials = new();

    /// <summary>
    /// The content materials of <paramref name="modDir"/> that the last composite found backing a drawn
    /// mesh, or null when none; callers must treat null as "no information". Includes unhosted materials.
    /// </summary>
    public IReadOnlySet<string>? GetLiveContentMaterials(string modDir)
        => _contentMaterials.TryGetValue(modDir, out var mats) ? mats : null;

    // Mod directory → the content MODEL files of that mod that went into the last composite's shell, relative
    // to the mod root with forward slashes. Published on the same terms as _contentMaterials beside it.
    private volatile Dictionary<string, HashSet<string>> _contentModels = new();

    /// <summary>
    /// The imported models of <paramref name="modDir"/> the character wears through our shell, or null when none
    /// (or not yet composited). Our grafted geometry never appears in the character's loaded-file walk.
    /// </summary>
    public IReadOnlySet<string>? GetLiveContentModels(string modDir)
        => _contentModels.TryGetValue(modDir, out var models) ? models : null;

    // Append host model game path → the disk file the last composite read that host's model from, before merging the
    // shell into it. Published on the same terms as _contentModels beside it. Deliberately not the upstream cache,
    // which every mod setting change clears: this changes only when a composite lands, and says what was merged.
    private volatile Dictionary<string, string> _appendHostSources = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The file a worn item's model was read from before the shell was appended into it — which mod supplies the ring
    /// the game now draws out of our output — or null when <paramref name="modelGamePath"/> is not an append host (or
    /// not yet composited).
    /// </summary>
    public string? GetAppendHostSource(string modelGamePath)
        => _appendHostSources.TryGetValue(modelGamePath, out var source) ? source : null;

    // Game path second skin republished (or held) smoothed → the mod file its bytes came from. Published on the same
    // terms as _appendHostSources: the only record of which mod supplies a garment the game draws out of our output.
    private volatile Dictionary<string, string> _smoothedBodySources = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The mod file a part the game draws smoothed out of our output was read from, or null.</summary>
    public string? GetSmoothedBodySource(string modelGamePath)
        => _smoothedBodySources.TryGetValue(modelGamePath, out var source) ? source : null;

    /// <summary>The mod file behind a model the game draws out of our output: an append host's first, then a smoothed part's.</summary>
    internal static string? ManagedModelSource(Func<string, string?> appendHost, Func<string, string?> smoothed, string gamePath)
        => appendHost(gamePath) ?? smoothed(gamePath);

    /// <summary><see cref="ManagedModelSource"/> from the last composite's records.</summary>
    public string? GetManagedModelSource(string modelGamePath)
        => ManagedModelSource(GetAppendHostSource, GetSmoothedBodySource, modelGamePath);

    /// <summary>
    /// Why none of <paramref name="modDir"/>'s content pieces can be worn by this character, or null when
    /// they can. Recorded by the shell builder even on runs that host nothing.
    /// </summary>
    public string? GetUnwearableContentReason(string modDir)
        => secondSkin.UnwearableContent.TryGetValue(modDir, out var why) ? why : null;

    /// <summary>
    /// Why <paramref name="modDir"/> is enabled yet contributed nothing to the last composite, or null when it
    /// contributed something. The tier above <see cref="GetUnwearableContentReason"/>.
    /// </summary>
    public InertReason? GetInertReason(string modDir)
        => _inertMods.TryGetValue(modDir, out var r) ? r : null;

    /// <summary>
    /// What the last shell build published, for the drawn check after the redraw (<see cref="SchedulePostRedrawShellCheck"/>).
    /// <paramref name="Materials"/> is the test (only drawn meshes load them); <paramref name="Models"/> is the
    /// anchor that separates "our mesh didn't load" from "the redraw hasn't finished".
    /// </summary>
    private sealed record ShellDrawnProbe(IReadOnlyList<string> Materials, IReadOnlyList<string> Models)
    {
        /// <summary>The run that published this shell had output writes it could not put in place (#91): the retry
        /// composite owns recovery, so the drawn check defers rather than redraws. Not part of <see cref="ShellProbeKey"/>.</summary>
        public bool PublishedWithWriteFailures { get; init; }
    }

    /// <summary>
    /// The last shell build's probe, or null when no shell was built. Same publish contract as
    /// <see cref="_shellMaterials"/>: assembled on the composite thread, swapped in as one reference.
    /// </summary>
    private volatile ShellDrawnProbe? _shellDrawnCheck;

    /// <summary>
    /// The material set the drawn check last reported on the character, joined; paths are logged only when it
    /// changes. Null after a failure or rebuild. Touched only from the drawn check's own task.
    /// </summary>
    private string? _lastDrawnMaterials;

    /// <summary>
    /// <see cref="ShellProbeKey"/> of the last shell the drawn check positively confirmed on the character, or null.
    /// Bounds the gear phase's "forced composite redraws anyway" net to shells whose state is unknown. A content
    /// key, not a flag, so it cannot race the async check. Only conclusive success sets it; only conclusive failure clears it.
    /// </summary>
    private volatile string? _shellConfirmedDrawnKey;

    /// <summary>The shell the "redraw to see it" chat notice last went out for.</summary>
    private volatile string? _redrawWithheldNoticeKey;

    /// <summary>Content identity of a shell probe — the published material and model paths. Two probes
    /// with the same key describe the same shell on the character, however many times it was rebuilt.</summary>
    private static string ShellProbeKey(ShellDrawnProbe p)
        => string.Join('\n', p.Materials) + '\u0000' + string.Join('\n', p.Models);

    /// <summary>
    /// Drop every shell locator together, for tear-down paths that never reach the gear phase (plugin
    /// disabled, "no enabled mods" early return). The composite does not call this on entry.
    /// </summary>
    private void ClearShellLocators()
    {
        _shellMaterials   = new();
        _contentMaterials = new(StringComparer.OrdinalIgnoreCase);
        _contentModels    = new(StringComparer.OrdinalIgnoreCase);
        _appendHostSources = new(StringComparer.OrdinalIgnoreCase);
        _smoothedBodySources = new(StringComparer.OrdinalIgnoreCase);
        _shellLight       = new(StringComparer.OrdinalIgnoreCase);
        _shellDrawnCheck  = null;
        // The shell is gone, so the next one to be drawn is news even if it lands on the same materials.
        _lastDrawnMaterials = null;
    }

    // Per skin-overlay glow recipe (composited-diffuse pixels per colour-table row), keyed by (mod, group,
    // option), from the last composite. Same publish contract as _shellMaterials.
    private volatile Dictionary<(string ModDir, string? Group, string? Option), List<Proteus.Interop.SkinGlowTarget>> _skinGlowTargets = new();

    /// <summary>Glow recipes for a skin overlay (one per composited body material), or null if none.</summary>
    public IReadOnlyList<Proteus.Interop.SkinGlowTarget>? GetSkinGlowTargets(string modDir, string? group, string? option)
        => _skinGlowTargets.TryGetValue((modDir, group, option), out var t) ? t : null;
    // Which gear model the second skin sources each slot's shell from (part -> .mdl game path), captured
    // on the framework thread from the draw object's loaded models so the background build can read it
    // without an IPC. Refreshed wherever the material snapshot is.
    private volatile IReadOnlyDictionary<string, string>? _equippedPartModels;
    // The bare-body e0000 models drawn in the slots gear does NOT cover (part -> .mdl game path), captured
    // in the same walk. Names the race the game resolved each bare slot to, which is not always the
    // character's own. See BareBodyModelsFromModels.
    private volatile IReadOnlyDictionary<string, string>? _bareBodyModels;
    // The character's real race code ("0801"), from the same walk. Distinct from charCode, which is the
    // shared BODY code. See DrawnRaceCodeFromModels.
    private volatile string? _drawnRaceCode;
    // Who _drawnRaceCode was read off. The cache is sticky, so without an owner the previous character's race
    // would survive a character switch and feed a wrong hostRace into SecondSkinService.Build.
    private volatile string? _drawnRaceOwner;
    // Serializes the _drawnRaceCode/_drawnRaceOwner pair, written from the framework thread and the composite.
    // Readers read _drawnRaceCode unlocked: they only ever see one whole value.
    private readonly object _drawnRaceLock = new();
    // Enabled shape keys per drawn body model (normalized filename -> shape names), captured on the
    // framework thread each redraw. Used to bake body morphs (e.g. "Remove Hip Dips") into the second-skin
    // shell so it follows the body instead of diverging. See BodyShapeReader.
    private volatile IReadOnlyDictionary<string, HashSet<string>>? _bodyShapeSnapshot;
    // Signature of the enabled body shapes at the last composite, so a change forces a full redraw
    // (an in-place reload can't pick up the rebaked geometry). Null until the first composite. Volatile:
    // written by the composite task, read by the post-settle task (matching its _lastComposited* siblings).
    private volatile string? _lastCompositedBodyShapeSig;
    // Which ring/bracelet the second skin appends its shell into (slot rir|ril|wrs -> .mdl game path),
    // captured the same way as _equippedPartModels. Empty when no accessory is worn, in which case the
    // shell falls back to replacing the invisible Emperor's New Ring.
    private volatile IReadOnlyDictionary<string, string>? _equippedAccessoryModels;
    // Every loaded FACEWEAR/glasses "_met" model, sorted. Head equipment (helmets/hats) shares the "_met"
    // path but is a different slot and is filtered OUT (see EquippedMetModelsFromModels) — only facewear can
    // host the shell. A list because real glasses + our injected pair are both facewear and could coexist.
    private volatile IReadOnlyList<string>? _equippedMetModels;
    // The drawn HAT models, sorted (see HeadGearModelsFromModels): the head item's EQP decides whether earrings show, so
    // a hat change must recomposite. Set wherever _equippedMetModels is.
    private volatile IReadOnlyList<string>? _equippedHeadModels;
    // The character's own face/hair/tail/ear models, sorted (see HumanPartModelsFromModels). Captured by the
    // same walk as the maps above. Currently observed only — logged, and folded into the equip signature so
    // a face or hairstyle change triggers a recomposite the way an equipment change does.
    private volatile IReadOnlyList<string>? _humanPartModels;
    // modDir -> (ships an obj/body/ material, fingerprint it was computed at). Fingerprint = summed size+mtime of
    // the mod's manifests. AffectsComposite (provides a path this composite reads) gates a recomposite; IsSurfaceMod
    // drives cache invalidation. BaseKeysHash records the base set AffectsComposite was computed against.
    private readonly ConcurrentDictionary<string,
        (bool IsSurfaceMod, bool AffectsComposite, int BaseKeysHash, long Fingerprint)> _bodyModCache =
        new(StringComparer.OrdinalIgnoreCase);
    // Mods already reacted to while disabled; lets OnModSettingChanged skip further changes on them.
    // Absence is the safe default ("don't skip"). Only OnModSettingChanged adds, on the framework thread.
    private readonly ConcurrentDictionary<string, byte> _knownDisabled =
        new(StringComparer.OrdinalIgnoreCase);

    // The settings the last composite used, and the changes waiting to be compared with them (#198).
    private readonly SettingEchoMemory _settingEchoes = new();
    private readonly SettingRechecks _settingRechecks;

    // Depth of SuppressModSettingEvents scopes. Framework thread only, like the handler it gates.
    private int _modSettingEventSuppression;

    /// <summary>
    /// Swallow Penumbra's ModSettingChanged events for the life of the returned scope, and settle up once when
    /// it closes. Covers only writes made on the framework thread; the caller still owns the recomposite.
    /// </summary>
    public IDisposable SuppressModSettingEvents()
    {
        _modSettingEventSuppression++;
        return new ModSettingSuppression(this);
    }

    private sealed class ModSettingSuppression(CompositorService owner) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (--owner._modSettingEventSuppression > 0) return;
            owner._knownDisabled.Clear();
            owner.InvalidateUpstreamCache("mod-setting batch");
        }
    }

    // Mods already told (this session) that their skin Glow now renders as a cloth layer.
    // Concurrent because two composites can overlap and both walk the promotion loop.
    private readonly ConcurrentDictionary<string, byte> _glowPromotedMods = new(StringComparer.OrdinalIgnoreCase);
    // Same, for mods whose skin overlay WANTED a shell but has no body surface to put one on (a face
    // overlay). Separate set so the two notices don't suppress each other on a mod that does both.
    private readonly ConcurrentDictionary<string, byte> _noShellMods = new(StringComparer.OrdinalIgnoreCase);
    // Overlay/material pairs already reported (this session) as painting nothing, keyed by reason too so a
    // different cause still gets said; a composite runs on every gear change, so this stops log spam.
    private readonly ConcurrentDictionary<string, byte> _erasureReported = new(StringComparer.Ordinal);
    // Mods already reported (this session) as contributing nothing, keyed by the whole reason so a new
    // reason for the same mod is still reported.
    private readonly ConcurrentDictionary<string, byte> _inertReported = new(StringComparer.Ordinal);
    // Why each enabled mod contributed nothing to the last composite (see ExplainInertMods). Published as
    // one whole-dictionary swap so the UI never reads a half-built map.
    private volatile IReadOnlyDictionary<string, InertReason> _inertMods =
        new Dictionary<string, InertReason>(StringComparer.OrdinalIgnoreCase);
    // Body type and char codes that the last completed Recomposite() actually composited for.
    // Used by the post-redraw check to detect switches and trigger a corrective composite.
    private volatile string? _lastCompositedBodyType;
    private volatile string? _lastCompositedCharCodes;
    // Set to 1 when a Glamourer customization change (race/body) is pending a recomposite.
    // Cleared by OnLocalPlayerRedrawn (preferred — snapshot is fresh) or a 2s timeout fallback.
    private int _pendingCustomizationRecomposite = 0;
    // Glamourer's currently-displayed char code (e.g. "c1801"), updated on the framework thread.
    // Null when Glamourer isn't available or hasn't overridden the race.
    private volatile string? _glamourerCharCode;
    // The last "women's art on a man" summary logged, so an unchanged one is not repeated every composite.
    private string? _lastWomensArtSummary;

    // The same customization read as the wearer's HEAD code (e.g. "c0801" for a Miqo'te female, whose body
    // code above is "c0201"). Face, hair, tail and ears are published under this one, not the body's.
    private volatile string? _glamourerFaceCode;

    // The last earring-EQP state logged ("hidden:…", "shown", or "unread:<reason>"), so each change logs once. Plain, not
    // volatile: it is only ever swapped through Interlocked.
    private string? lastEarringEqpLog;
    private string? lastAccessoryEqpLog;

    /// <summary>A "displayed race|snapshot races" pair, and the tick after which the observation goes stale.</summary>
    private sealed record UnsettledRace(string Pair, long ExpiresAtTick);

    /// <summary>
    /// The pair <see cref="WaitForRaceToSettle"/> waited out without the snapshot catching up, so the wait can
    /// be skipped next time. Expires, since a slow load looks identical to a permanent Glamourer override.
    /// </summary>
    private volatile UnsettledRace? _unsettledRace;
    private const int UnsettledRaceMemoMs = 60_000;

    public CompositorResult? LastResult { get; private set; }
    /// <summary>
    /// The Proteus mods found last, for the UI and IPC. Every write is remapped through the recent renames (see
    /// <see cref="_moveLedger"/>), so a list read before a rename never brings the old folder back.
    /// </summary>
    public List<OverlayEntry> LastDiscovered
    {
        get => Volatile.Read(ref _lastDiscovered);
        private set => Volatile.Write(ref _lastDiscovered, Ledgered(value));
    }
    public event Action? ResultChanged;

    // Guards for EnsureDiscovered's background probe: one at a time, and not more often than this.
    private const int DiscoverProbeIntervalMs = 2000;
    private int _discoverProbeRunning;
    private long _lastDiscoverProbeTick;

    // Boot composite: no event reliably fires once both Penumbra's mod list is readable and the local player's
    // draw object exists, so a framework poll waits for both and fires once per login (re-armed on logout).
    // When the boot probe looks: latched once the boot composite has fired this login, re-armed when the character goes
    // away, backing off while there is nothing to composite.
    private readonly BootBackoff _boot = new(Environment.TickCount64);
    private int _bootProbeRunning;    // one off-thread discovery check at a time
    private int _bootIdleLogged;      // the "nothing enabled" line, once per arm

    /// <summary>Counts boot probes for the idle I/O summary, and is flushed by the idle timer; null counts nothing.</summary>
    public IoCounters? Io { get; set; }

    /// <summary>
    /// Withholds the boot composite while <c>DesignBindingService</c> decides whether a bound design is still
    /// worn, so the first composite already sees its overrides. Defaults to true because that service is
    /// constructed after this one; every release path in DesignBindingService.FinishBootRestore is unconditional.
    /// Set again at each logout (DesignBindingService.RearmForNextLogin), for the next login's composite.
    /// </summary>
    public volatile bool BootCompositeHold = true;
    private volatile bool _disposed;  // set in Dispose so an in-flight probe task bails

    /// <summary>
    /// Populate <see cref="LastDiscovered"/> for the UI without compositing: discovery only, no write, reload
    /// or redraw. Safe to call every frame; no-ops once populated, while a probe runs, or within the retry interval.
    /// </summary>
    public void EnsureDiscovered()
    {
        if (LastDiscovered.Count > 0 || !config.PluginEnabled || !penumbra.IsAvailable) return;
        if (unchecked(Environment.TickCount64 - _lastDiscoverProbeTick) < DiscoverProbeIntervalMs) return;
        if (Interlocked.Exchange(ref _discoverProbeRunning, 1) == 1) return;

        _lastDiscoverProbeTick = Environment.TickCount64;
        Task.Run(() =>
        {
            try
            {
                // Discovery returns empty while Penumbra's mod list isn't readable yet (early boot); leave
                // LastDiscovered alone in that case so the retry interval picks it up a moment later.
                var found = discovery.DiscoverAll();
                if (found.Count > 0 && LastDiscovered.Count == 0)
                {
                    LastDiscovered = found;
                    log.Debug("[Proteus] mod list populated by discovery probe ({0} mod(s)) — no composite run", found.Count);
                }
            }
            catch (Exception ex) { log.Debug("[Proteus] discovery probe failed: {0}", ex.Message); }
            finally { Interlocked.Exchange(ref _discoverProbeRunning, 0); }
        });
    }

    public CompositorService(
        PenumbraBridge penumbra,
        GlamourerBridge glamourer,
        SidecarDiscoveryService discovery,
        TextureLoader textureLoader,
        Configuration config,
        IPluginLog log,
        UVRemapService uvRemap)
    {
        this.penumbra  = penumbra;
        this.glamourer = glamourer;
        this.discovery = discovery;
        this.textureLoader = textureLoader;
        this.config = config;
        this.log = log;
        this.uvRemap = uvRemap;
        _settingRechecks = new SettingRechecks(_settingEchoes, new SettingRecheckPort(this));
        // ResolveUpstream, not a bare resolver: the append host may be modded, so SecondSkinService must read the
        // player's file even where our own redirect masks the path. Only invoked during a composite, after managedModDir is set.
        this.secondSkin = new SecondSkinService(penumbra, textureLoader, discovery, uvRemap, config, log,
                                                ResolveUpstream, SettledUpstream, () => modsRoot);
        this.seamMaps  = new UvSeamMapService(log);
        this.faceUv    = new FaceUvDoublingService(log, textureLoader, uvRemap);

        // Seeded before the first composite: the manifest on disk already masks last session's append
        // hosts, so PrimeUpstreamCache needs to know which they are before any shell has been rebuilt.
        if (config.AppendHostModelPaths is { Count: > 0 } appendHosts)
            _appendHostModelPaths = new HashSet<string>(appendHosts, StringComparer.OrdinalIgnoreCase);

        modsRoot      = penumbra.GetModDirectory() ?? string.Empty;
        managedModDir = Path.Combine(modsRoot, SidecarDiscoveryService.ManagedModDir);

        // Before the classifications, so a restored verdict is checked against the base set it was
        // computed against rather than being retired wholesale on the first classify of the session.
        if (config.CachedCompositeBaseKeys is { Count: > 0 } baseKeys)
            _compositeBaseKeys = new BaseKeySet(
                new HashSet<string>(baseKeys, StringComparer.OrdinalIgnoreCase),
                ComputeBaseKeysHash(baseKeys),
                config.CachedCompositeBaseSignature);

        foreach (var (modDir, entry) in config.KnownBodyMods)
            _bodyModCache[modDir] =
                (entry.IsBodyMod, entry.AffectsComposite, entry.BaseKeysHash, entry.Fingerprint);

        // Seed from the last session's snapshot instead of a Penumbra walk at boot; trusted until proven stale.
        if (config.CachedActiveMaterialPaths is { Count: > 0 } cached)
            _activeMtrlSnapshot = new HashSet<string>(cached, StringComparer.OrdinalIgnoreCase);
        else
            _activeMtrlSnapshotDirty = true;

        penumbra.ModSettingChanged += OnModSettingChanged;
        penumbra.ModAdded          += OnModAdded;
        penumbra.ModDeleted        += OnModDeleted;
        penumbra.PenumbraReady     += OnPenumbraReady;
        penumbra.PlayerCollectionChanged += OnPlayerCollectionChanged;
        penumbra.LocalPlayerRedrawn            += OnLocalPlayerRedrawn;
        glamourer.LocalPlayerStateChanged      += OnGlamourerStateChanged;
        glamourer.LocalPlayerCustomizationChanged += OnGlamourerCustomizationChanged;
        // Glamourer state changes Proteus did not make: the stray-carrier take-over's latch and memo count them.
        glamourer.LocalPlayerStateChangedAny += OnGlamourerAnyChange;
        glamourer.LocalPlayerStateFinalized += OnGlamourerFinalized;
        glamourer.LocalPlayerEquipmentChanged  += OnGlamourerEquipmentChanged;
        Plugin.Framework.Update += OnBootPoll;
        Plugin.Framework.Update += OnRedrawHoldPoll;

        // The decode cache is only trimmed when over budget, so release it on an idle timer (30s cadence, any thread),
        // with the AO blur and bust standoff caches beside it.
        idleCacheTimer = new Timer(_ =>
        {
            try
            {
                Io?.MaybeSummarise();   // a quiet tail of counts is written within a minute too
                int dropped = textureLoader.ReleaseIfIdle(DecodeCacheIdleRelease);
                if (dropped > 0)
                    log.Debug("[Proteus] decode cache: released {0} entries after {1:F0}s idle ({2})",
                              dropped, DecodeCacheIdleRelease.TotalSeconds, MemoryFootprint.Describe());
                // Free memory moves while the game sits idle (other apps), so the cap follows it between composites too.
                textureLoader.RefreshMemoryBudget();
                int aoDropped = aoBlurCache.ReleaseIfIdle(DecodeCacheIdleRelease);
                int standoffDropped = _bustStandoff.ReleaseIfIdle(DecodeCacheIdleRelease);
                if (aoDropped > 0 || standoffDropped > 0)
                    log.Debug("[Proteus] AO caches: released {0} blur and {1} bust standoff entries after {2:F0}s idle ({3})",
                              aoDropped, standoffDropped, DecodeCacheIdleRelease.TotalSeconds, MemoryFootprint.Describe());
            }
            catch (Exception ex) { log.Warning(ex, "[Proteus] decode cache idle release failed"); }
        }, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// How long the decode cache may sit untouched before it is dropped; editing is bursty at a scale of minutes.
    /// </summary>
    private static readonly TimeSpan DecodeCacheIdleRelease = TimeSpan.FromMinutes(5);
    private readonly Timer idleCacheTimer;

    // No "settle redraw" after edits: sync plugins pick up our output from loaded resources, and the in-place
    // reload loads them. A redraw per edit is costly and must not be reintroduced without evidence.

    /// <summary>Push the configured decode-cache budget onto the loader (called by the Settings slider).
    /// Takes effect at once: the loader trims on assignment.</summary>
    public void ApplyDecodeCacheBudget()
        => textureLoader.DecodeCacheBudgetBytes = Math.Max(256, config.DecodeCacheBudgetMb) * 1024L * 1024;

    // Framework-thread poll that fires the boot composite once the player and Penumbra are both ready.
    // Only cheap checks run on the framework thread; discovery runs off-thread, throttled and single-flighted.
    private void OnBootPoll(IFramework fw)
    {
        // Re-arm across logout: with no draw object there's nothing to composite, and clearing the flag
        // lets the next login run its own boot composite (character swaps don't otherwise reach here).
        if ((Plugin.ObjectTable.LocalPlayer?.Address ?? 0) == 0)
        {
            _boot.Rearm(Environment.TickCount64);
            Volatile.Write(ref _bootIdleLogged, 0);
            return;
        }
        // After the logout re-arm and before the latch: the design-binding boot restore owes us its overrides first.
        if (BootCompositeHold) return;
        var now = Environment.TickCount64;
        if (!_boot.Due(now)) return;                                // composited this login, or backing off
        if (!config.PluginEnabled || !penumbra.IsAvailable || _actorHostLocalOwned) return; // wait for Penumbra IPC / actor-host local ownership
        if (Interlocked.Exchange(ref _bootProbeRunning, 1) == 1) return;

        Task.Run(() =>
        {
            try
            {
                if (_disposed) return;
                Io?.Count(IoCounters.BootProbes);
                // Penumbra's mod list can still be unreadable for a moment after the player draws: an incomplete answer
                // is "not yet". A complete one with nothing enabled backs off instead of asking twice a second.
                int enabled = discovery.DiscoverEnabled(out bool complete).Count;
                var outcome = BootBackoff.Classify(enabled, complete);
                long at = Environment.TickCount64;
                if (!_boot.Report(outcome, at))
                {
                    if (outcome == BootProbeOutcome.Idle && Interlocked.Exchange(ref _bootIdleLogged, 1) == 0)
                        log.Debug("[Proteus] boot composite: no Proteus overlay mod enabled in this collection — "
                                + "looking again in {0} s", _boot.DelayFrom(at) / 1000);
                    return;
                }
                log.Debug("[Proteus] boot composite: player + discovery ready");
                // Ambient: the boot poll re-arms whenever the local player goes away, so every zone
                // transition queues one of these on arrival.
                TriggerRecomposite("boot-ready", force: false);
                // Only latch AFTER the trigger, so a throw above leaves the poll armed to retry.
                _boot.Latch();
            }
            catch (Exception ex)
            {
                log.Debug("[Proteus] boot composite probe failed: {0}", ex.Message);
                // Paced like an incomplete answer, not retried every frame.
                _boot.Report(BootProbeOutcome.Retry, Environment.TickCount64);
            }
            finally { Interlocked.Exchange(ref _bootProbeRunning, 0); }
        });
    }

    public void Dispose()
    {
        // Pull our injected host items off the player before giving up the right to write to it (Glamourer is
        // disposed after us), or a reload leaves a phantom bonus item and ring. The order is load-bearing and lives
        // in CarrierWrites.Teardown, which is where it is tested.
        CarrierWrites.Teardown(
            removeCarriers: () =>
            {
                RemoveInjectedGlasses();
                RemoveInjectedRing();
            },
            // An in-flight boot-probe task bails instead of touching torn-down bridges, and a composite that
            // outlives this instance stops writing to the player's gear.
            markGone: () => _disposed = true);

        idleCacheTimer.Dispose();

        penumbra.ModSettingChanged -= OnModSettingChanged;
        penumbra.ModAdded          -= OnModAdded;
        penumbra.ModDeleted        -= OnModDeleted;
        penumbra.PenumbraReady     -= OnPenumbraReady;
        penumbra.PlayerCollectionChanged -= OnPlayerCollectionChanged;
        penumbra.LocalPlayerRedrawn              -= OnLocalPlayerRedrawn;
        glamourer.LocalPlayerStateChanged        -= OnGlamourerStateChanged;
        glamourer.LocalPlayerCustomizationChanged -= OnGlamourerCustomizationChanged;
        glamourer.LocalPlayerStateChangedAny -= OnGlamourerAnyChange;
        glamourer.LocalPlayerStateFinalized -= OnGlamourerFinalized;
        glamourer.LocalPlayerEquipmentChanged   -= OnGlamourerEquipmentChanged;
        Plugin.Framework.Update -= OnBootPoll;
        Plugin.Framework.Update -= OnRedrawHoldPoll;

        recompositeGate.Stop();
    }

    // ── Core compositor ──────────────────────────────────────────────────────

    /// <summary>
    /// How many <see cref="Recomposite"/> bodies are executing right now. Cancellation is cooperative and the last
    /// <c>ct</c> check is far before the writes, so superseded runs overlap and still publish; the pruner must know.
    /// </summary>
    private int _compositesInFlight;

    /// <summary>
    /// Which composite is the newest one running, stamped beside the in-flight increment. The gate token cannot
    /// answer this (cancelled at trigger time, even for triggers that never composite); the highest-epoch started
    /// run never bails, so exactly one run reaches the manifest. Only needed below the last <c>ct</c> check.
    /// </summary>
    private long _recompositeEpoch;

    /// <summary>
    /// True once a composite that started after this one exists. Read only below the last <c>ct</c> check;
    /// see <see cref="_recompositeEpoch"/>.
    /// </summary>
    private bool Superseded(long epoch) => Volatile.Read(ref _recompositeEpoch) != epoch;

    // Neither bool is defaulted: they are one decision, and a default would let a caller opt into skin reuse by omission.
    private void Recomposite(CancellationToken ct, bool force, bool skinFingerprintAuthoritative,
                             RefreshPreamble preamble)
    {
        // Stamped here, not at trigger time: a trigger that never composites must not orphan a run that did work.
        var epoch = Interlocked.Increment(ref _recompositeEpoch);
        Interlocked.Increment(ref _compositesInFlight);
        var timeline = ClaimRefresh();
        // "burst" spans the first trigger to the one this run answers.
        timeline.MarkAt("burst", preamble.Triggered);
        timeline.MarkAt("debounce", preamble.Debounced);
        timeline.MarkAt("race-settle", preamble.RaceSettled);
        timeline.MarkAt("draw-settle", preamble.DrawSettled);
        timeline.MarkAt("snapshot", preamble.SnapshotReady);
        timeline.Mark("queue");
        try
        {
            RecompositeBody(ct, epoch, force, skinFingerprintAuthoritative, timeline);
        }
        finally
        {
            Interlocked.Decrement(ref _compositesInFlight);
            if (!timeline.Completed) ReturnRefresh(timeline);
        }
    }

    private void RecompositeBody(CancellationToken ct, long epoch, bool force,
                                 bool skinFingerprintAuthoritative, RefreshTimeline timeline)
    {
        new CompositeRun(this, ct, epoch, force, skinFingerprintAuthoritative, timeline).Run();
    }

    // int.MaxValue (unset stack index) prints as "-" so the log is readable.
    private static string FmtIdx(int i) => i == int.MaxValue ? "-" : i.ToString();

    // Order-independent signature of the enabled body shapes, for change detection; empty when none.
    /// <remarks>
    /// Shape sets only, not model stems: Proteus's own relaxed bodies rename the stem, which would read as a shape change.
    /// Which model is drawn is hashed elsewhere in the fingerprint.
    /// </remarks>
    private static string BodyShapeSignature(IReadOnlyDictionary<string, HashSet<string>>? shapes)
    {
        if (shapes == null || shapes.Count == 0) return string.Empty;
        // Keys are not part of it: each set's names in ordinal order, then the sets themselves in ordinal order.
        var sets = shapes.Values
            .Select(set => string.Join(",", set.OrderBy(s => s, StringComparer.Ordinal)))
            .OrderBy(s => s, StringComparer.Ordinal);
        return string.Join("|", sets);
    }
}
