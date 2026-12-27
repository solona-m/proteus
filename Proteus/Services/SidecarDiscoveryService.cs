using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Dalamud.Plugin.Services;
using Proteus.Interop;

namespace Proteus.Services;

/// <summary>
/// A mod's own toe cap (<see cref="SidecarDiscoveryService.FindToeCapOption"/>): its Masks group and the option to
/// select, as the manifest names them, and every toe-cap option there with a map (manifest order; Option is the first).
/// <paramref name="Writable"/>: the group is multi-select, so the Colors tick can select the cap without dropping the
/// other masks; a single-select cap is left to Penumbra.
/// </summary>
public sealed record ToeCapOptionRef(string Group, string Option, IReadOnlyList<string> CappedOptions, bool Writable);

/// <summary>
/// The toe-cap map one mod contributes to a composite: its own <c>Masks/</c> map (<paramref name="OwnPath"/>), or
/// Proteus's built-in mask (null) when only its "Cap the toes" setting asks for one. The map only says a cap is WANTED;
/// the authored cap's own footprint decides where the toes are cut.
/// </summary>
public sealed record ToeCapMap(string? OwnPath)
{
    public bool BuiltIn => OwnPath is null;

    /// <summary>The built-in cap: no file, nothing to remap.</summary>
    public static readonly ToeCapMap Default = new((string?)null);
}

public record OverlayEntry(
    string ModDirectory,
    string ModName,
    int Priority,
    bool Enabled,        // enabled state in the Penumbra collection this entry was discovered for
    ProteusMetadata Metadata,
    string SidecarRoot   // absolute path to the Proteus/ subfolder
)
{
    /// <summary>
    /// The Penumbra mod folder this entry lives in: the parent of its <c>Proteus/</c> sidecar, and what every path a
    /// content pack stores is relative to. Null only for a sidecar path with no parent.
    /// </summary>
    public string? ModRoot => Path.GetDirectoryName(
        SidecarRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
}

/// <summary>
/// A single overlay descriptor paired with the color table rows that apply to it.
/// ColorTableRows comes from the option that owns the descriptor (if any), falling
/// back to the top-level metadata ColorTableRows.
/// </summary>
public record ResolvedOverlay(
    OverlayDescriptor Descriptor,
    List<ColorTableRowPreset>? ColorTableRows,
    string? OptionGroup,
    string? Option,
    /// <summary>
    /// Where the owning group sits in the mod's <c>meta.json</c> group list, numbered as Penumbra numbers it. Lower
    /// outranks higher: the compositor hides an outranked group's overlays beneath wherever an outranking group draws.
    /// Overlays that belong to no group carry <see cref="int.MaxValue"/>.
    /// </summary>
    int GroupOrder = int.MaxValue,
    /// <summary>
    /// The row matcap these rows carried (plan overlay-row-matcap D18), split off by the composite after binding resolution:
    /// <see cref="ColorTableRows"/> then holds only the colour cells. Null when there is none, or before the split.
    /// </summary>
    Proteus.Services.Matcap.ShellMatcapPick? MatcapPick = null
);

/// <summary>
/// One geometry piece an imported content pack currently contributes, paired with the colour rows that
/// apply to it. Mirrors <see cref="ResolvedOverlay"/> field for field so the compositor, the design
/// bindings and the editor can key both on the same <c>(mod, group, option)</c> triple.
/// </summary>
public record ResolvedContent(
    ContentPiece Piece,
    List<ColorTableRowPreset>? ColorTableRows,
    string? OptionGroup,
    string? Option,
    int GroupOrder = int.MaxValue,
    /// <summary>
    /// The animated glow this piece's material takes, resolved with the same option-then-mod fallback the
    /// colour rows use. Null — the usual case — publishes the pack's own material untouched.
    /// </summary>
    GearSettingsPreset? Glow = null,
    /// <summary>
    /// A live override's rows per material (<see cref="OverlayColorOverride.Materials"/>), filled by the composite
    /// when a design binding or pinned preset governs the mod. They outrank both the mod's own per-material rows
    /// and <see cref="ColorTableRows"/> — see <see cref="ContentSettingLevels"/>.
    /// </summary>
    IReadOnlyDictionary<string, List<ColorTableRowPreset>>? MaterialRows = null,
    /// <summary>The same for the animated glow (<see cref="OverlayGearOverride.Materials"/>).</summary>
    IReadOnlyDictionary<string, GearSettingsPreset>? MaterialGlow = null
);

/// <summary>
/// Whether Penumbra was asked which of a mod's options are on, and what came back. Three states because "never
/// needed to ask" is not "asked and got nothing", and only the latter makes a <see cref="ResolutionDiagnostic"/> untrustworthy.
/// </summary>
public enum SettingsRead
{
    /// <summary>No IPC hop was needed: nothing about this mod depends on the selection.</summary>
    NotAsked,
    /// <summary>Penumbra answered.</summary>
    Ok,
    /// <summary>Penumbra was asked and did not answer — no collection, or the call failed. Nothing else
    /// in the diagnostic can be trusted, because none of it could be determined.</summary>
    Unavailable,
}

/// <summary>
/// Why <see cref="SidecarDiscoveryService.ResolveActiveOverlays(OverlayEntry, out ResolutionDiagnostic)"/>
/// or <see cref="SidecarDiscoveryService.ResolveActiveContent(OverlayEntry, out ResolutionDiagnostic)"/>
/// resolved what it did. One type for overlays and content, which callers <see cref="Merge"/>; carried out rather
/// than logged, since only <see cref="CompositorService"/> knows whether an empty resolve matters.
/// </summary>
public readonly record struct ResolutionDiagnostic(
    /// <summary>Whether the selection could be read at all. See <see cref="SettingsRead"/>.</summary>
    SettingsRead Settings,
    /// <summary>Groups in metadata.json that declare at least one option.</summary>
    int GroupCount,
    /// <summary>Groups Penumbra knows about where the user has ticked nothing.</summary>
    IReadOnlyList<string> EmptyGroups,
    /// <summary>Groups named in metadata.json that Penumbra's copy of the mod has no group for: an authoring
    /// error, since nothing in them can ever be selected.</summary>
    IReadOnlyList<string> MissingGroups,
    /// <summary>The mod declares pieces or overlays that no option gates, so "tick something" is never the advice.</summary>
    bool Unconditional,
    /// <summary>Every group name in Penumbra's own copy of the mod, from its meta.json; empty when the manifest was
    /// never read. Lets a caller check for another group without re-parsing.</summary>
    IReadOnlyCollection<string> PenumbraGroups)
{
    /// <summary>The all-clear: what a resolve that had nothing to explain returns.</summary>
    public static ResolutionDiagnostic None => new(SettingsRead.NotAsked, 0, [], [], false, []);

    /// <summary>
    /// The two halves of one pack as a single picture. Counts and lists add; <see cref="Unconditional"/> is true if
    /// either half is; the worst <see cref="Settings"/> wins.
    /// </summary>
    public ResolutionDiagnostic Merge(ResolutionDiagnostic other) => new(
        Settings  == SettingsRead.Unavailable || other.Settings == SettingsRead.Unavailable
            ? SettingsRead.Unavailable
            : Settings == SettingsRead.Ok || other.Settings == SettingsRead.Ok
                ? SettingsRead.Ok
                : SettingsRead.NotAsked,
        GroupCount + other.GroupCount,
        [.. EmptyGroups,   .. other.EmptyGroups],
        [.. MissingGroups, .. other.MissingGroups],
        Unconditional || other.Unconditional,
        PenumbraGroups.Count > 0 ? PenumbraGroups : other.PenumbraGroups);
}

public partial class SidecarDiscoveryService
{
    private readonly PenumbraBridge penumbra;
    private readonly IPluginLog log;

    // Public so PenumbraModMeta.CleanLegacyFiles can sweep AtomicWrite's temp files from this folder too.
    public const string SidecarSubdir = "Proteus";
    internal const string MetadataFile = "metadata.json";
    // The mod's settings as Proteus first found them, copied aside before our first write for "Reset to defaults".
    private const string DefaultsFile  = "metadata.default.json";
    public  const string ManagedModDir = "Proteus";  // directory name of the managed output mod

    // Convention-based "Masks": a Penumbra multi-select group named exactly "Masks" whose selected options each map
    // to Proteus/Masks/<OptionName>.png, reducing the coverage of every other overlay in the mod.
    public  const string MaskGroupName = "Masks";
    private const string MaskSubdir    = "Masks";

    /// <summary>
    /// Where the starter scroll-effect library is cached (<see cref="DefaultEffectsDownloadService.EffectsDir"/>, set
    /// at startup). Null until then, which <see cref="SeedDefaultEffects"/> treats as nothing to seed.
    /// </summary>
    public string? DefaultEffectsDir { get; set; }

    /// <summary>
    /// Plugin assembly directory, for files that ship with the build (the authored toe caps under <c>Meshes</c>).
    /// </summary>
    public string? AssemblyDir { get; set; }

    /// <summary>
    /// Reserved option name inside the <see cref="MaskGroupName"/> group. <c>Masks/Toe Cap.png</c> is not a
    /// transparency mask: it marks where the second-skin shell webs into a toe cap, so every mask consumer skips it.
    /// </summary>
    public const string ToeCapOptionName = "Toe Cap";

    /// <summary>
    /// Is this the reserved toe-cap option? Matched on letters and digits only, case-insensitively: an unmatched
    /// name would silently fall through as an ordinary mask.
    /// </summary>
    internal static bool IsToeCapOption(string? option) =>
        option != null && Squash(option) == Squash(ToeCapOptionName);

    /// <summary>
    /// The toe-cap option the compositor uses from a Masks selection: the first one selected. Shared with the Colors
    /// window's tick so the two cannot disagree about whether the cap is on.
    /// </summary>
    internal static string? FirstSelectedToeCap(IEnumerable<string>? selected) =>
        selected?.FirstOrDefault(IsToeCapOption);

    private static string Squash(string s) =>
        new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public SidecarDiscoveryService(PenumbraBridge penumbra, IPluginLog log)
        : this(penumbra, log, null) { }

    /// <summary>For tests: the cache to read through (with its own clock and drive), and the settings reads used by the
    /// read-only overlay/content/mask resolvers in place of the bridge (null: read the bridge's player collection and
    /// settings).</summary>
    internal SidecarDiscoveryService(PenumbraBridge penumbra, IPluginLog log, SidecarCache? cache,
                                     ResolutionInputs? resolution = null)
    {
        this.penumbra = penumbra;
        this.log = log;
        resolutionInputs = resolution;
        Cache = cache ?? new SidecarCache(count: (key, n) => Io?.Count(key, n));
    }

    private readonly ResolutionInputs? resolutionInputs;

    /// <summary>Which mod folders have a sidecar, and each sidecar's text: what saves discovery asking the drive again.</summary>
    internal SidecarCache Cache { get; }

    /// <summary>Counts discoveries, stats and reads for the idle I/O summary; null counts nothing.</summary>
    public IoCounters? Io { get; set; }

    // ── Keeping the cache current ────────────────────────────────────────────

    private PenumbraBridge? attached;

    /// <summary>
    /// Forget what the cache holds about a mod whenever Penumbra says it changed. Called right after construction,
    /// before anything else subscribes to the bridge, so a discovery made by any other handler of the same event already
    /// sees the change (events run their handlers in subscription order). The handlers never throw.
    /// </summary>
    public void AttachTo(PenumbraBridge bridge)
    {
        attached = bridge;
        bridge.ModAdded          += OnPenumbraModAdded;
        bridge.ModDeleted        += OnPenumbraModDeleted;
        bridge.ModMoved          += OnPenumbraModMoved;
        bridge.ModSettingChanged += OnPenumbraModSettingChanged;
        bridge.PenumbraReady     += OnPenumbraReady;
    }

    public void Detach()
    {
        if (attached is not { } bridge) return;
        bridge.ModAdded          -= OnPenumbraModAdded;
        bridge.ModDeleted        -= OnPenumbraModDeleted;
        bridge.ModMoved          -= OnPenumbraModMoved;
        bridge.ModSettingChanged -= OnPenumbraModSettingChanged;
        bridge.PenumbraReady     -= OnPenumbraReady;
        attached = null;
    }

    internal void OnPenumbraModAdded(string? modDir) => ForgetQuietly(modDir, "added");

    internal void OnPenumbraModDeleted(string? modDir) => ForgetQuietly(modDir, "deleted");

    internal void OnPenumbraModMoved(string? oldDir, string? newDir)
    {
        ForgetQuietly(oldDir, "renamed");
        ForgetQuietly(newDir, "renamed");
    }

    internal void OnPenumbraModSettingChanged(Penumbra.Api.Enums.ModSettingChange change, Guid collection,
                                              string? modDir, bool inherited)
    {
        // Only an edit changes the mod's files; a setting change leaves the sidecar as it was.
        if (change == Penumbra.Api.Enums.ModSettingChange.Edited) ForgetQuietly(modDir, "edited");
    }

    internal void OnPenumbraReady()
    {
        try { Cache.ForgetAll(); }
        catch (Exception ex) { DebugQuietly("[Proteus] discovery: could not clear its cache: {0}", ex.Message); }
    }

    /// <summary>Forget one mod folder. A null or empty folder (Penumbra's temporary mods have none) is ignored, and a
    /// fault is logged at Debug: first in line, a throw here would cost every later subscriber the event.</summary>
    private void ForgetQuietly(string? modDir, string why)
    {
        if (string.IsNullOrEmpty(modDir)) return;
        try { Cache.Forget(modDir); }
        catch (Exception ex) { DebugQuietly("[Proteus] discovery: could not forget " + why + " mod {0}: " + ex.Message, modDir); }
    }

    private void DebugQuietly(string message, object arg)
    {
        try { log.Debug(message, arg); } catch { /* logging must not fail the event either */ }
    }

    /// <summary>Forget what is cached about one mod folder.</summary>
    public void Forget(string modDir) => Cache.Forget(modDir);

    /// <summary>Forget everything cached: the user asked for a refresh.</summary>
    public void ForgetAll() => Cache.ForgetAll();

    /// <summary>
    /// Discover all Penumbra mods with a Proteus/ sidecar, with each mod's enabled state and priority from the
    /// player's collection, ordered by priority ascending. The managed Proteus mod is excluded.
    /// </summary>
    public List<OverlayEntry> DiscoverAll() => Discover(enabledOnly: false, out _);

    /// <summary><see cref="DiscoverAll()"/>, handing over each mod's settings as they were read (null: the collection has
    /// none for it), at no extra IPC. A read that failed is not handed over.</summary>
    internal List<OverlayEntry> DiscoverAll(Action<Guid, string, PenumbraBridge.ModSettingsSnapshot?> onSettings)
        => Discover(enabledOnly: false, out _, onSettings);

    /// <summary><see cref="DiscoverAll()"/>, also saying whether Penumbra answered every question it was asked.</summary>
    public List<OverlayEntry> DiscoverAll(out bool complete) => Discover(enabledOnly: false, out complete);

    /// <summary>
    /// <see cref="DiscoverAll()"/> for an explicit Penumbra collection: each entry's enabled state and priority belong
    /// to <paramref name="collectionId"/>, and the player's collection is never consulted. The caller must pass the
    /// same collection to <c>Resolve*</c>, since the entry's discovery fields stay as discovered. A sidecar mod whose
    /// settings cannot be read in that collection is left out and makes the answer incomplete; completeness otherwise
    /// keeps its existing meaning.
    /// </summary>
    public List<OverlayEntry> DiscoverAll(Guid collectionId)
        => Discover(enabledOnly: false, out _, collectionId: collectionId);

    /// <summary><see cref="DiscoverAll(Guid)"/>, handing over each mod's settings as they were read from that collection
    /// (null: the collection has none for it), at no extra IPC. A read that failed is not handed over.</summary>
    internal List<OverlayEntry> DiscoverAll(Guid collectionId,
        Action<Guid, string, PenumbraBridge.ModSettingsSnapshot?> onSettings)
        => Discover(enabledOnly: false, out _, onSettings, collectionId);

    /// <summary><see cref="DiscoverAll(Guid)"/>, also saying whether Penumbra answered every question it was asked.</summary>
    public List<OverlayEntry> DiscoverAll(Guid collectionId, out bool complete)
        => Discover(enabledOnly: false, out complete, collectionId: collectionId);

    /// <summary>
    /// Like <see cref="DiscoverAll"/> but only mods currently enabled in Penumbra — the set the
    /// compositor actually composites.
    /// </summary>
    public List<OverlayEntry> DiscoverEnabled() => Discover(enabledOnly: true, out _);

    /// <summary>
    /// <see cref="DiscoverEnabled()"/>, also saying whether the answer is <paramref name="complete"/>: Penumbra answered
    /// every question it was asked, so an empty list means nothing is enabled rather than "not yet".
    /// </summary>
    public List<OverlayEntry> DiscoverEnabled(out bool complete) => Discover(enabledOnly: true, out complete);

    /// <summary>
    /// <see cref="DiscoverEnabled()"/> for an explicit Penumbra collection: only mods enabled there, and the player's
    /// collection is never consulted. Discover and resolve with the same collection.
    /// </summary>
    public List<OverlayEntry> DiscoverEnabled(Guid collectionId)
        => Discover(enabledOnly: true, out _, collectionId: collectionId);

    /// <summary>
    /// <see cref="DiscoverEnabled(Guid)"/>, also saying whether the answer for that collection is
    /// <paramref name="complete"/>: Penumbra answered every question it was asked.
    /// </summary>
    public List<OverlayEntry> DiscoverEnabled(Guid collectionId, out bool complete)
        => Discover(enabledOnly: true, out complete, collectionId: collectionId);

    /// <summary>A mod's settings in the player's collection: unreadable (the answer is incomplete), never configured there
    /// (simply not enabled), or its enabled state and priority.</summary>
    internal readonly record struct SettingsAnswer(bool Failed, bool Configured, bool Enabled, int Priority)
    {
        public static readonly SettingsAnswer Unreadable = new(true, false, false, 0);
        public static readonly SettingsAnswer NotConfigured = new(false, false, false, 0);
        public static SettingsAnswer Of(bool enabled, int priority) => new(false, true, enabled, priority);
    }

    /// <summary>What <see cref="DiscoverCore"/> needs, as delegates so it can be tested without Penumbra.</summary>
    internal sealed record DiscoveryInputs(
        string? ModsRoot,
        IReadOnlyDictionary<string, string>? AllMods,
        Guid? CollectionId,
        Func<Guid, string, SettingsAnswer> GetSettings,
        SidecarCache Cache,
        Func<string, string, DiscoveryRead> Read,
        Action<string, string, ProteusMetadata, long>? OnFound = null);

    /// <summary>
    /// What the read-only resolvers read: which collection to ask about (lazy; null when there is none), and one mod's
    /// settings in it. Immutable and built per call so tests can prove collection routing without a PenumbraBridge.
    /// The collection is not read until a resolver has passed its metadata fast paths.
    /// </summary>
    internal sealed record ResolutionInputs(
        Func<Guid?> GetCollectionId,
        Func<Guid, string, (bool Enabled, int Priority, Dictionary<string, List<string>> Options)?> GetModSettings)
    {
        /// <summary>The player's collection, read lazily, as the original player-facing entry points have always done.</summary>
        public static ResolutionInputs ForPlayer(PenumbraBridge penumbra) => new(
            () => penumbra.GetPlayerCollectionId(),
            (collectionId, modDirectory) => penumbra.GetModSettings(collectionId, modDirectory));

        /// <summary>One explicit collection and nothing else: there is no fallback to the player's collection.</summary>
        public static ResolutionInputs ForCollection(Guid collectionId,
            Func<Guid, string, (bool Enabled, int Priority, Dictionary<string, List<string>> Options)?> getModSettings)
            => new(() => collectionId, getModSettings);
    }

    private ResolutionInputs PlayerInputs() => resolutionInputs ?? ResolutionInputs.ForPlayer(penumbra);

    private ResolutionInputs CollectionInputs(Guid collectionId) => ResolutionInputs.ForCollection(
        collectionId,
        resolutionInputs?.GetModSettings ?? ((collection, modDirectory) => penumbra.GetModSettings(collection, modDirectory)));

    /// <summary>One sidecar as discovery read it: its metadata (null when absent or unparsable), whether the drive
    /// failed it, and the file's write time.</summary>
    internal readonly record struct DiscoveryRead(ProteusMetadata? Meta, bool IoFailed, long StampTicks);

    private List<OverlayEntry> Discover(bool enabledOnly, out bool complete,
                                        Action<Guid, string, PenumbraBridge.ModSettingsSnapshot?>? onSettings = null,
                                        Guid? collectionId = null)
    {
        Io?.Count(IoCounters.DiscoveryCalls);
        var allMods = penumbra.GetAllMods();
        var inputs = new DiscoveryInputs(
            penumbra.GetModDirectory(),
            allMods,
            collectionId ?? (allMods == null ? null : penumbra.GetPlayerCollectionId()),
            // A mod the collection never configured is "not enabled", not "Penumbra could not answer": only a failed read
            // leaves the answer incomplete.
            (coll, dir) =>
            {
                var read = penumbra.ReadModSettings(coll, dir);
                if (read.Kind != PenumbraBridge.SettingsReadKind.Failed) onSettings?.Invoke(coll, dir, read.Settings);
                return read switch
                {
                    { Kind: PenumbraBridge.SettingsReadKind.Ok, Settings: { } s } => SettingsAnswer.Of(s.Enabled, s.Priority),
                    { Kind: PenumbraBridge.SettingsReadKind.Failed } => SettingsAnswer.Unreadable,
                    _ => SettingsAnswer.NotConfigured,
                };
            },
            Cache,
            (modDir, metaPath) => ReadForDiscoveryDetailed(modDir, metaPath),
            (modDir, modRoot, metadata, stamp) => CheckStaleEffect(modDir, modRoot, metadata, stamp));
        return DiscoverCore(inputs, enabledOnly, out complete);
    }

    /// <summary>
    /// The discovery loop. Only folders the cache says may have a sidecar are asked about, so a repeated discovery stats
    /// the Proteus mods' metadata alone (and every other folder at most once per the cache's TTL). <paramref name="complete"/>
    /// is false when the mods root, a non-empty mod list or the collection could not be read, when a sidecar mod's
    /// settings could not be read, or when an enabled sidecar could not be read off the drive.
    /// </summary>
    internal static List<OverlayEntry> DiscoverCore(DiscoveryInputs inp, bool enabledOnly, out bool complete)
    {
        complete = false;
        if (inp.ModsRoot is not { } modsRoot || inp.AllMods is not { } allMods || inp.CollectionId is not { } collId)
            return [];
        // An empty list while Penumbra is still loading is "not yet", not "nothing".
        complete = allMods.Count > 0;

        var results = new List<OverlayEntry>();

        foreach (var (modDir, modName) in allMods)
        {
            if (string.Equals(modDir, ManagedModDir, StringComparison.OrdinalIgnoreCase))
                continue;

            // Ask the cache before GetModSettings: a cached answer is cheaper than an IPC hop, and a stat cheaper still.
            if (!inp.Cache.MayHaveSidecar(modsRoot, modDir)) continue;
            var sidecarDir = Path.Combine(modsRoot, modDir, SidecarSubdir);
            var metaPath   = Path.Combine(sidecarDir, MetadataFile);

            var settings = inp.GetSettings(collId, modDir);
            if (settings.Failed)
            {
                complete = false;
                continue;
            }
            // Never configured in this collection: not enabled, and (as before) not listed.
            if (!settings.Configured) continue;
            if (enabledOnly && !settings.Enabled) continue;

            var read = inp.Read(modDir, metaPath);
            if (read.Meta is not { } metadata)
            {
                if (read.IoFailed && settings.Enabled) complete = false;
                continue;
            }

            inp.OnFound?.Invoke(modDir, Path.Combine(modsRoot, modDir), metadata, read.StampTicks);

            results.Add(new OverlayEntry(modDir, modName, settings.Priority,
                settings.Enabled, metadata, sidecarDir));
        }

        results.Sort((a, b) => a.Priority.CompareTo(b.Priority));
        return results;
    }

    /// <summary>
    /// Mod folder → what to tell the user about an item effect an earlier import left behind (null: nothing). Checked
    /// once per session, and worded then, since the Mods panel reads it every frame.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> staleEffects =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The sidecar write time each mod was last checked against.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> staleStamps =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What to tell the user about a mod imported before item effects were carried, or null. See
    /// <see cref="StaleEffectImport"/>.
    /// </summary>
    public string? StaleEffectNotice(string modDir)
        => staleEffects.TryGetValue(modDir, out var notice) ? notice : null;

    /// <summary>
    /// Read the mod's manifest once per sidecar for an item effect its sidecar does not carry. Only for mods with
    /// pieces and no recorded effect, so a mod imported by this build is never read. Never throws.
    /// </summary>
    private void CheckStaleEffect(string modDir, string modRoot, ProteusMetadata metadata, long stamp)
    {
        // Re-checked when the sidecar changes: a re-import under the same folder name writes a new one. The stamp is
        // the write time discovery's own stat saw.
        if (staleStamps.TryGetValue(modDir, out var seen) && seen == stamp) return;
        staleStamps[modDir] = stamp;
        string? piece = null, notice = null;
        try
        {
            var pieces = (metadata.Content ?? [])
                .Concat((metadata.ContentGroups ?? []).SelectMany(g => g.Options).SelectMany(o => o.Pieces))
                .ToList();
            if (pieces.Count > 0 && pieces.All(p => p.Effect == null))
            {
                var (imc, redirected) = PenumbraPackage.ReadManifestImc(modRoot);
                piece = StaleEffectImport.Detect(metadata, imc, redirected);
                if (piece != null)
                {
                    log.Warning("[Proteus] {0}: \"{1}\" was imported before item effects were carried — its effect "
                              + "still sits on the vanilla item; re-import the pack", modDir, piece);
                    notice = string.Format(ProteusLoc.Localize("Content.StaleEffectImport.Fmt",
                        "\"{0}\" has an animated effect that this import left on the vanilla item, so it only plays "
                      + "when that item is worn. Delete this mod and import the pack again to wear the effect "
                      + "without it."), piece);
                }
            }
        }
        catch (Exception ex)
        {
            log.Debug("[Proteus] {0}: could not check for an effect left behind: {1}", modDir, ex.Message);
        }
        staleEffects[modDir] = notice;
    }

    /// <summary>
    /// Resolve the active overlays for an entry, paired with their colour table rows. Top-level Overlays are all
    /// active; otherwise every selected option contributes, its ColorTableRows overriding the top-level rows.
    /// </summary>
    public List<ResolvedOverlay> ResolveActiveOverlays(OverlayEntry entry)
        => ResolveActiveOverlays(entry, out _);

    /// <summary>
    /// <see cref="ResolveActiveOverlays(OverlayEntry)"/>, also reporting why it resolved what it did — see
    /// <see cref="ResolutionDiagnostic"/>.
    /// </summary>
    public List<ResolvedOverlay> ResolveActiveOverlays(OverlayEntry entry, out ResolutionDiagnostic diag)
        => ResolveActiveOverlays(entry, PlayerInputs(), out diag);

    /// <summary>
    /// <see cref="ResolveActiveOverlays(OverlayEntry)"/> for an explicit Penumbra collection: selections come only from
    /// <paramref name="collectionId"/>, never from the player's collection as a fallback. An absent or unreadable
    /// collection resolves to nothing with <see cref="SettingsRead.Unavailable"/> when the metadata needs a selection;
    /// flat overlays and null OptionGroups still return before any collection read. The caller must pair this with
    /// entries from <see cref="DiscoverAll(Guid)"/> or <see cref="DiscoverEnabled(Guid)"/> for the same collection;
    /// this does not change the entry's <see cref="OverlayEntry.Enabled"/> or <see cref="OverlayEntry.Priority"/>.
    /// </summary>
    public List<ResolvedOverlay> ResolveActiveOverlays(OverlayEntry entry, Guid collectionId)
        => ResolveActiveOverlays(entry, collectionId, out _);

    /// <summary>
    /// <see cref="ResolveActiveOverlays(OverlayEntry, Guid)"/>, also reporting why it resolved what it did.
    /// </summary>
    public List<ResolvedOverlay> ResolveActiveOverlays(OverlayEntry entry, Guid collectionId,
                                                       out ResolutionDiagnostic diag)
        => ResolveActiveOverlays(entry, CollectionInputs(collectionId), out diag);

    private List<ResolvedOverlay> ResolveActiveOverlays(OverlayEntry entry, ResolutionInputs inputs,
                                                        out ResolutionDiagnostic diag)
    {
        if (entry.Metadata.Overlays is { Count: > 0 })
        {
            diag = ResolutionDiagnostic.None with { Unconditional = true };
            return entry.Metadata.Overlays
                .Select(d => new ResolvedOverlay(d, entry.Metadata.ColorTableRows, null, null))
                .ToList();
        }

        if (entry.Metadata.OptionGroups == null)
        {
            diag = ResolutionDiagnostic.None;
            return [];
        }

        // Only after the metadata fast paths: a flat or ungrouped mod never asks about any collection.
        var collId   = inputs.GetCollectionId();
        var settings = collId.HasValue ? inputs.GetModSettings(collId.Value, entry.ModDirectory) : null;

        // Priority comes from Penumbra's group numbering, not the order of groups in metadata.json.
        var modRoot = Path.GetDirectoryName(
            entry.SidecarRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var groupOrder = modRoot != null ? ReadGroupOrder(modRoot) : [];

        // A group Penumbra has with nothing ticked is the user's to fix; one Penumbra has never heard of is the
        // author's.
        var emptyGroups   = new List<string>();
        var missingGroups = new List<string>();
        int groupCount    = 0;

        var resolved = new List<ResolvedOverlay>();
        foreach (var group in entry.Metadata.OptionGroups)
        {
            if (group.Options.Count == 0) continue;
            groupCount++;

            bool known = groupOrder.TryGetValue(group.PenumbraGroupName, out var n);
            int order  = known ? n : int.MaxValue;

            // Only meaningful when the group order was read: an unreadable meta.json must not make every group "missing".
            if (!known && groupOrder.Count > 0) missingGroups.Add(group.PenumbraGroupName);

            List<string>? selected = null;
            if (settings.HasValue)
                selected = settings.Value.Options
                    .FirstOrDefault(kv => string.Equals(kv.Key, group.PenumbraGroupName, StringComparison.OrdinalIgnoreCase))
                    .Value;

            IEnumerable<OverlayOption> active;
            if (selected is { Count: > 0 })
                active = group.Options.Where(o => selected.Any(s =>
                    string.Equals(o.Name, s, StringComparison.OrdinalIgnoreCase)));
            else
            {
                if (known || groupOrder.Count == 0) emptyGroups.Add(group.PenumbraGroupName);
                // Nothing selected (or Penumbra's settings unreadable): the group adds nothing, single- or
                // multi-select alike. No first-option fallback.
                continue;
            }

            foreach (var opt in active)
            {
                var rows = opt.ColorTableRows ?? entry.Metadata.ColorTableRows;
                foreach (var desc in opt.Overlays)
                    resolved.Add(new ResolvedOverlay(desc, rows, group.PenumbraGroupName, opt.Name, order));
            }
        }

        if (missingGroups.Count > 0) AnnounceGroupMismatch(entry, missingGroups, groupOrder.Keys);

        diag = new ResolutionDiagnostic(
            settings.HasValue ? SettingsRead.Ok : SettingsRead.Unavailable,
            groupCount, emptyGroups, missingGroups, false, groupOrder.Keys.ToList());
        return resolved;
    }

    /// <summary>
    /// Warn once per mod and group that metadata.json names an option group Penumbra's copy of the mod lacks; Debug
    /// after that, since this runs for every mod on every composite.
    /// </summary>
    private void AnnounceGroupMismatch(OverlayEntry entry, List<string> missing, IEnumerable<string> penumbraGroups)
    {
        var have = string.Join(", ", penumbraGroups);
        foreach (var group in missing)
        {
            if (_groupNameMismatch.TryAdd($"{entry.ModDirectory}\0{group}", 0))
                log.Warning("[Proteus] {0}: its Proteus data names the option group \"{1}\", but Penumbra's "
                          + "copy of this mod has no group by that name (it has [{2}]) — renamed or dropped "
                          + "on re-export, so nothing in that group can ever be selected",
                    entry.ModDirectory, group, have);
            else
                log.Debug("[Proteus] {0}: option group \"{1}\" is not in Penumbra's copy of this mod",
                    entry.ModDirectory, group);
        }
    }

    /// <summary>
    /// Which (mod, group) pairs have had their mismatch announced this session. Concurrent: composites can overlap.
    /// The key is collection-agnostic, so resolving one collection can consume the one-time Warning for another; the
    /// resolved results are unaffected. Kept unchanged by the collection-scoped read-only overloads.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _groupNameMismatch =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Resolve the geometry an imported content pack currently contributes: its unconditional
    /// <see cref="ProteusMetadata.Content"/> pieces plus the pieces of whichever options are selected in Penumbra.
    /// </summary>
    public List<ResolvedContent> ResolveActiveContent(OverlayEntry entry)
        => ResolveActiveContent(entry, out _);

    /// <summary>
    /// <see cref="ResolveActiveContent(OverlayEntry)"/>, also reporting why it resolved what it did — the content-side
    /// twin of <see cref="ResolveActiveOverlays(OverlayEntry, out ResolutionDiagnostic)"/>, so a caller can merge them.
    /// </summary>
    public List<ResolvedContent> ResolveActiveContent(OverlayEntry entry, out ResolutionDiagnostic diag)
        => ResolveActiveContent(entry, PlayerInputs(), out diag);

    /// <summary>
    /// <see cref="ResolveActiveContent(OverlayEntry)"/> for an explicit Penumbra collection: selections come only from
    /// <paramref name="collectionId"/>, never from the player's collection as a fallback. An absent or unreadable
    /// collection keeps unconditional pieces and resolves no gated ones, reporting <see cref="SettingsRead.Unavailable"/>
    /// when a selection has to be read; all-unconditional content still reports <see cref="SettingsRead.NotAsked"/>
    /// without a read. The caller must pair this with entries discovered for the same collection; the entry's
    /// <see cref="OverlayEntry.Enabled"/> and <see cref="OverlayEntry.Priority"/> are left as discovered.
    /// </summary>
    public List<ResolvedContent> ResolveActiveContent(OverlayEntry entry, Guid collectionId)
        => ResolveActiveContent(entry, collectionId, out _);

    /// <summary>
    /// <see cref="ResolveActiveContent(OverlayEntry, Guid)"/>, also reporting why it resolved what it did.
    /// </summary>
    public List<ResolvedContent> ResolveActiveContent(OverlayEntry entry, Guid collectionId,
                                                      out ResolutionDiagnostic diag)
        => ResolveActiveContent(entry, CollectionInputs(collectionId), out diag);

    private List<ResolvedContent> ResolveActiveContent(OverlayEntry entry, ResolutionInputs inputs,
                                                       out ResolutionDiagnostic diag)
    {
        var meta = entry.Metadata;
        if (!meta.HasContent)
        {
            diag = ResolutionDiagnostic.None;
            return [];
        }

        // Counted from metadata rather than the walk below, which is skipped when the selection cannot be read.
        int groupCount = meta.ContentGroups?.Count(g => g.Options.Count > 0) ?? 0;
        var emptyGroups   = new List<string>();
        var missingGroups = new List<string>();

        // Ask Penumbra only when something is gated, so an all-unconditional pack costs no IPC hop.
        bool needsSettings = meta.PieceGroupName is { Length: > 0 } || meta.ContentGroups is { Count: > 0 };
        (bool Enabled, int Priority, Dictionary<string, List<string>> Options)? settings = null;
        if (needsSettings)
        {
            var collId = inputs.GetCollectionId();
            settings = collId.HasValue ? inputs.GetModSettings(collId.Value, entry.ModDirectory) : null;
        }

        List<string>? Selection(string group)
            => settings?.Options
                .FirstOrDefault(kv => string.Equals(kv.Key, group, StringComparison.OrdinalIgnoreCase))
                .Value;

        // The synthesized piece group, if the importer added one. An unreadable selection wears nothing gated.
        var gateOn = meta.PieceGroupName is { Length: > 0 } gateGroup ? Selection(gateGroup) : null;

        bool Ungated(ContentPiece p) => PieceIsOn(p, gateOn);

        var resolved = new List<ResolvedContent>();

        // Unconditional pieces, additive with the groups below.
        foreach (var piece in meta.Content ?? [])
            if (Ungated(piece))
                resolved.Add(new ResolvedContent(piece, meta.ColorTableRows, null, null, Glow: meta.ContentGlow));

        // How the read went. Unconditional pieces are recorded regardless: ticking something cannot fix them.
        var settingsRead = !needsSettings ? SettingsRead.NotAsked
                         : settings.HasValue ? SettingsRead.Ok
                         : SettingsRead.Unavailable;
        bool unconditional = meta.Content is { Count: > 0 };

        if (meta.ContentGroups == null || !settings.HasValue)
        {
            diag = new ResolutionDiagnostic(
                settingsRead, groupCount, emptyGroups, missingGroups, unconditional, []);
            return resolved;
        }

        var modRoot = entry.ModRoot;
        var groupOrder = modRoot != null ? ReadGroupOrder(modRoot) : [];

        foreach (var group in meta.ContentGroups)
        {
            if (group.Options.Count == 0) continue;

            bool known = groupOrder.TryGetValue(group.PenumbraGroupName, out var n);
            int order  = known ? n : int.MaxValue;

            // Same rule as the overlay resolver: an unreadable manifest must not make every group look renamed.
            if (!known && groupOrder.Count > 0) missingGroups.Add(group.PenumbraGroupName);

            var selected = Selection(group.PenumbraGroupName);
            if (selected is not { Count: > 0 })
            {
                if (known || groupOrder.Count == 0) emptyGroups.Add(group.PenumbraGroupName);
                continue;
            }

            foreach (var opt in group.Options.Where(o => selected.Any(sel =>
                         string.Equals(o.Name, sel, StringComparison.OrdinalIgnoreCase))))
            {
                var rows = opt.ColorTableRows ?? meta.ColorTableRows;
                // Same option-then-mod fallback the rows take.
                var glow = opt.Glow ?? meta.ContentGlow;
                foreach (var piece in opt.Pieces)
                    if (Ungated(piece))
                        resolved.Add(new ResolvedContent(
                            piece, rows, group.PenumbraGroupName, opt.Name, order, glow));
            }
        }

        if (missingGroups.Count > 0) AnnounceGroupMismatch(entry, missingGroups, groupOrder.Keys);

        diag = new ResolutionDiagnostic(
            settingsRead, groupCount, emptyGroups, missingGroups, unconditional, groupOrder.Keys.ToList());
        return resolved;
    }

    /// <summary>
    /// Whether a piece's gate is open: it has none, or its option is among <paramref name="selection"/>. A null
    /// selection (unreadable) keeps everything gated off.
    /// </summary>
    internal static bool PieceIsOn(ContentPiece piece, IReadOnlyList<string>? selection)
        => piece.GateOption == null
        || (selection != null
            && selection.Any(sel => string.Equals(sel, piece.GateOption, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Resolve the transparency-mask images currently selected in the <see cref="MaskGroupName"/> group: each
    /// selected option <c>Foo</c> maps to <c>Proteus/Masks/Foo.png</c>. Returns existing files' absolute paths in the
    /// group's option order (highest priority first); empty when none are selected.
    /// </summary>
    public List<string> ResolveActiveMasks(OverlayEntry entry)
        => ResolveActiveMasks(entry, PlayerInputs());

    /// <summary>
    /// <see cref="ResolveActiveMasks(OverlayEntry)"/> for an explicit Penumbra collection: selections come only from
    /// <paramref name="collectionId"/>, never from the player's collection as a fallback. An absent or unreadable
    /// collection returns empty; there is no diagnostic on this path. Discover and resolve with the same collection.
    /// </summary>
    public List<string> ResolveActiveMasks(OverlayEntry entry, Guid collectionId)
        => ResolveActiveMasks(entry, CollectionInputs(collectionId));

    private List<string> ResolveActiveMasks(OverlayEntry entry, ResolutionInputs inputs)
    {
        var collId = inputs.GetCollectionId();
        if (collId == null) return [];

        var settings = inputs.GetModSettings(collId.Value, entry.ModDirectory);
        if (settings == null) return [];

        var selected = settings.Value.Options
            .FirstOrDefault(kv => string.Equals(kv.Key, MaskGroupName, StringComparison.OrdinalIgnoreCase))
            .Value;
        if (selected is not { Count: > 0 }) return [];

        // Penumbra gives the selection as a set; the top-to-bottom order lives in the mod's group JSON.
        var modRoot = Path.GetDirectoryName(
            entry.SidecarRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var order   = modRoot != null ? ReadMaskGroupOptionOrder(modRoot) : [];

        return ResolveMaskPaths(entry.SidecarRoot, OrderByGroup(selected, order));
    }

    /// <summary>
    /// Like <see cref="ResolveActiveMasks"/>, but also resolves each mask's optional relief normal
    /// (<c>Masks/&lt;Option&gt;_n.png</c>) and colour-row index (<c>Masks/&lt;Option&gt;_id.png</c>). Null when absent.
    /// </summary>
    public List<(string MaskPath, string? NormalPath, string? IndexPath)> ResolveActiveMaskAssets(OverlayEntry entry)
        => ResolveActiveMaskAssets(entry, PlayerInputs());

    /// <summary>
    /// <see cref="ResolveActiveMaskAssets(OverlayEntry)"/> for an explicit Penumbra collection: selections come only
    /// from <paramref name="collectionId"/>, never from the player's collection as a fallback. An absent or unreadable
    /// collection, or one with no masks selected, returns empty. Discover and resolve with the same collection.
    /// </summary>
    public List<(string MaskPath, string? NormalPath, string? IndexPath)> ResolveActiveMaskAssets(
        OverlayEntry entry, Guid collectionId)
        => ResolveActiveMaskAssets(entry, CollectionInputs(collectionId));

    private List<(string MaskPath, string? NormalPath, string? IndexPath)> ResolveActiveMaskAssets(
        OverlayEntry entry, ResolutionInputs inputs)
    {
        var collId = inputs.GetCollectionId();
        if (collId == null) return [];

        var settings = inputs.GetModSettings(collId.Value, entry.ModDirectory);
        if (settings == null) return [];

        var selected = settings.Value.Options
            .FirstOrDefault(kv => string.Equals(kv.Key, MaskGroupName, StringComparison.OrdinalIgnoreCase))
            .Value;
        if (selected is not { Count: > 0 }) return [];

        var modRoot = Path.GetDirectoryName(
            entry.SidecarRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var order = modRoot != null ? ReadMaskGroupOptionOrder(modRoot) : [];

        var result = new List<(string, string?, string?)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in OrderByGroup(selected, order))
        {
            if (string.IsNullOrWhiteSpace(option) || IsToeCapOption(option)) continue;   // caps aren't masks
            var maskPath = ResolveMaskAsset(Path.Combine(entry.SidecarRoot, MaskSubdir, option));
            if (maskPath == null || !seen.Add(maskPath)) continue;

            var normalPath = ResolveMaskAsset(Path.Combine(entry.SidecarRoot, MaskSubdir, option + "_n"));
            var indexPath  = ResolveMaskAsset(Path.Combine(entry.SidecarRoot, MaskSubdir, option + "_id"));
            result.Add((maskPath, normalPath, indexPath));
        }
        return result;
    }

    /// <summary>
    /// How the <see cref="MaskGroupName"/> group stands for this mod: whether the pack ships one, and how many of its
    /// options are ticked (toe cap excluded). Kept separable: "no masks" is the pack, "none ticked" is the user.
    /// Presence is read from the manifest, since an untouched group may be absent from Penumbra's settings.
    /// </summary>
    /// <param name="penumbraGroups">
    /// The mod's group names if the caller already has them (<see cref="ResolutionDiagnostic.PenumbraGroups"/>),
    /// skipping a re-parse; null or empty reads the manifest.
    /// </param>
    public (bool GroupPresent, int Selected) MaskSelectionState(
        OverlayEntry entry, Guid collId, IReadOnlyCollection<string>? penumbraGroups = null)
    {
        bool present;
        if (penumbraGroups is { Count: > 0 })
        {
            present = penumbraGroups.Contains(MaskGroupName, StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            var modRoot = Path.GetDirectoryName(
                entry.SidecarRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            present = modRoot != null && ReadMaskGroupOptionOrder(modRoot).Count > 0;
        }

        var settings = penumbra.GetModSettings(collId, entry.ModDirectory);
        var selected = settings?.Options
            .FirstOrDefault(kv => string.Equals(kv.Key, MaskGroupName, StringComparison.OrdinalIgnoreCase))
            .Value;

        int count = selected?.Count(o => !string.IsNullOrWhiteSpace(o) && !IsToeCapOption(o)) ?? 0;
        return (present || count > 0, count);
    }

    /// <summary>
    /// Which toe-cap map a mod contributes: its own map when the reserved <see cref="ToeCapOptionName"/> option is
    /// selected in the <see cref="MaskGroupName"/> group and the file exists, otherwise Proteus's built-in cap when
    /// its "Cap the toes" setting (<see cref="ProteusMetadata.CapToes"/>) is on, otherwise none.
    /// <c>MissingOption</c> names a selected option whose map is missing (it falls through to the setting).
    /// </summary>
    internal static (ToeCapMap? Map, string? MissingOption) ChooseToeCap(
        IReadOnlyList<string>? maskSelection, string sidecarRoot, bool capToes)
    {
        string? missing = null;
        if (FirstSelectedToeCap(maskSelection) is { } option)
        {
            if (ResolveMaskAsset(Path.Combine(sidecarRoot, MaskSubdir, option.Trim())) is { } path)
                return (new ToeCapMap(path), null);
            missing = option;
        }
        return (capToes ? ToeCapMap.Default : null, missing);
    }

    /// <summary>
    /// This mod's toe-cap map in collection <paramref name="collId"/> (<see cref="ChooseToeCap"/>); null when it asks
    /// for none. Read once per composite (<c>CompositorService.ToeCapWanted</c>), which every later step shares.
    /// </summary>
    public ToeCapMap? ResolveActiveToeCap(OverlayEntry entry, Guid collId)
    {
        bool capToes = entry.Metadata?.CapToes == true;
        var settings = penumbra.GetModSettings(collId, entry.ModDirectory);
        if (settings == null && !capToes) return null;

        var selected = settings?.Options
            .FirstOrDefault(kv => string.Equals(kv.Key, MaskGroupName, StringComparison.OrdinalIgnoreCase))
            .Value;

        var (map, missing) = ChooseToeCap(selected, entry.SidecarRoot, capToes);
        if (missing != null)
            log.Warning("[Proteus] toe cap \"{0}\" is selected but {1}\\{2}\\{0}.png is missing — {3}",
                missing, entry.SidecarRoot, MaskSubdir,
                map != null ? "using Proteus's built-in toe cap (Cap the toes is on)" : "no cap");

        if (map is { BuiltIn: false })
        {
            var option = FirstSelectedToeCap(selected)!;
            // Announced once per mod and option, then Debug: the cap is absent from every mask list, so it needs
            // saying, but this runs for every mod on every composite.
            if (_toeCapAnnounced.TryAdd($"{entry.ModDirectory}\0{option}", 0))
                log.Information("[Proteus] toe cap \"{0}\" is selected in \"{1}\" — if you did not tick it, the "
                              + "mod's option ORDER changed since the selection was saved (Penumbra stores it by "
                              + "index); re-tick the group to re-sync it",
                    option, entry.ModDirectory);
            else
                log.Debug("[Proteus] toe cap \"{0}\" is selected in \"{1}\"", option, entry.ModDirectory);
        }
        else if (map != null && _toeCapAnnounced.TryAdd($"{entry.ModDirectory}\0<built-in>", 0))
            log.Information("[Proteus] toe cap for \"{0}\" uses Proteus's built-in toe cap (Cap the toes is on in "
                          + "the mod's Proteus settings)", entry.ModDirectory);
        return map;
    }

    /// <summary>
    /// Which (mod, option) pairs have already had their toe cap announced at Information this session.
    /// Concurrent because composites resolve this off the framework thread and two can overlap.
    /// Like the group-mismatch keys this is collection-agnostic: resolving another collection can consume the one-time
    /// Information, but not change any resolved result.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _toeCapAnnounced =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Pure mapping from selected mask-option names to existing <c>Masks/&lt;name&gt;.png</c> files under
    /// <paramref name="sidecarRoot"/>, in input order, deduped case-insensitively.
    /// </summary>
    internal static List<string> ResolveMaskPaths(string sidecarRoot, IEnumerable<string>? selectedOptions)
    {
        var result = new List<string>();
        if (selectedOptions == null) return result;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in selectedOptions)
        {
            if (string.IsNullOrWhiteSpace(option) || IsToeCapOption(option)) continue;   // caps aren't masks
            var stem = Path.Combine(sidecarRoot, MaskSubdir, option);
            var path = ResolveMaskAsset(stem);
            if (path != null && seen.Add(path))
                result.Add(path);
        }
        return result;
    }

    // Resolve a Masks/ asset given its path without extension: .png, then .dds, then .tex. Null if none exist.
    internal static string? ResolveMaskAsset(string basePathNoExt)
    {
        foreach (var ext in MaskAssetExtensions)
        {
            var path = basePathNoExt + ext;
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private static readonly string[] MaskAssetExtensions = [".png", ".dds", ".tex"];

    // ── Effects (characterscroll `_o` / `catc` scroll maps) ──────────────────

    /// <summary>Where a mod keeps its own scroll maps. Importers must write here, where
    /// <see cref="ResolveEffectPath"/> looks.</summary>
    internal const string EffectsSubdir = "Effects";

    /// <summary>
    /// Image types listed as effects. Not a decoding constraint: StbImageSharp reads all of these.
    /// </summary>
    private static readonly string[] EffectExtensions =
        [".png", ".dds", ".tex", ".jpg", ".jpeg", ".bmp", ".tga", ".psd", ".gif"];

    /// <summary>
    /// The global effects library, <c>&lt;penumbra mods&gt;\Proteus\Effects\</c>, inside the managed mod folder.
    /// Created on demand.
    /// </summary>
    public string? EffectsLibraryPath()
    {
        var root = penumbra.GetModDirectory();
        if (string.IsNullOrWhiteSpace(root)) return null;

        var dir = Path.Combine(root, ManagedModDir, EffectsSubdir);
        try { Directory.CreateDirectory(dir); } catch { return null; }
        return dir;
    }

    /// <summary>Where matcap images live: <c>Matcaps</c> beside <see cref="EffectsSubdir"/> in the managed mod, and in a
    /// mod's own <c>Proteus</c> folder.</summary>
    internal const string MatcapsSubdir = "Matcaps";

    /// <summary>
    /// The global matcap image library, <c>&lt;penumbra mods&gt;\Proteus\Matcaps\</c>, beside the effects library.
    /// Created on demand. Nothing is seeded into it: it is the user's own. Proteus's own matcaps stay in the plugin's
    /// config directory (<see cref="DefaultMatcapsDownloadService"/>) and are listed beside it.
    /// </summary>
    public string? MatcapsLibraryPath()
    {
        var root = penumbra.GetModDirectory();
        if (string.IsNullOrWhiteSpace(root)) return null;

        var dir = Path.Combine(root, ManagedModDir, MatcapsSubdir);
        try { Directory.CreateDirectory(dir); } catch { return null; }
        return dir;
    }

    /// <summary>
    /// Copy the starter effects from <see cref="DefaultEffectsDir"/> into the global effects library, skipping any
    /// file already there. Never overwrites a user's copy.
    /// </summary>
    public void SeedDefaultEffects()
    {
        if (DefaultEffectsDir == null) return;
        var src = DefaultEffectsDir;
        var dst = EffectsLibraryPath();
        if (dst == null || !Directory.Exists(src)) return;

        try
        {
            foreach (var f in Directory.EnumerateFiles(src))
            {
                var target = Path.Combine(dst, Path.GetFileName(f));
                if (File.Exists(target)) continue;
                try { File.Copy(f, target); }
                catch (Exception ex) { log.Warning(ex, "[Proteus] could not seed effect {0}", Path.GetFileName(f)); }
            }
        }
        catch (Exception ex) { log.Warning(ex, "[Proteus] SeedDefaultEffects failed"); }
    }

    /// <summary>
    /// The scroll maps an overlay can choose from: the mod's own <c>Proteus/Effects/</c> first, then the global
    /// library. Deduped by file name; the mod's copy wins.
    /// </summary>
    public List<(string Name, string Path, bool FromMod)> ResolveAvailableEffects(
        OverlayEntry entry, string? globalFolder)
    {
        var result = new List<(string, string, bool)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Scan(string? dir, bool fromMod)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (!EffectExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                    continue;
                var name = Path.GetFileName(f);
                if (seen.Add(name))
                    result.Add((name, f, fromMod));
            }
        }

        Scan(Path.Combine(entry.SidecarRoot, EffectsSubdir), true);
        Scan(globalFolder, false);
        return result;
    }

    /// <summary>
    /// Resolve an overlay's stored <c>Scroll</c> value to a file: a bare file name is looked up in the mod's Effects/
    /// then the global folder; a relative path is sidecar-relative. Null when nothing matches.
    /// </summary>
    public static string? ResolveEffectPath(OverlayEntry entry, string? globalFolder, string scroll)
    {
        if (string.IsNullOrWhiteSpace(scroll)) return null;

        // Bare file name → the effects folders.
        if (!scroll.Contains('/') && !scroll.Contains('\\'))
        {
            var inMod = Path.Combine(entry.SidecarRoot, EffectsSubdir, scroll);
            if (File.Exists(inMod)) return inMod;

            if (!string.IsNullOrWhiteSpace(globalFolder))
            {
                var inLib = Path.Combine(globalFolder, scroll);
                if (File.Exists(inLib)) return inLib;
            }
            return null;
        }

        // Otherwise a sidecar-relative path (back-compat with metadata written by hand).
        var rel = Path.Combine(entry.SidecarRoot, scroll);
        return File.Exists(rel) ? rel : null;
    }

    /// <summary>
    /// The mod's own toe cap, for the Colors window's tick: its <see cref="MaskGroupName"/> group and every toe-cap
    /// option in it whose map exists (<c>Masks/&lt;name&gt;</c>, as <see cref="ResolveActiveToeCap(OverlayEntry, Guid)"/>
    /// finds it), names as the manifest writes them; <see cref="ToeCapOptionRef.Writable"/> only for a multi-select
    /// group. Null when the mod has no mapped toe-cap option.
    /// </summary>
    internal static ToeCapOptionRef? FindToeCapOption(string? modRoot, string sidecarRoot)
    {
        if (modRoot == null) return null;
        if (ReadMaskGroup(modRoot) is not { } g) return null;

        var capped = g.Options
            .Where(o => IsToeCapOption(o) && ResolveMaskAsset(Path.Combine(sidecarRoot, MaskSubdir, o.Trim())) != null)
            .ToList();
        bool writable = string.Equals(g.Type, "Multi", StringComparison.OrdinalIgnoreCase);
        return capped.Count == 0 ? null : new ToeCapOptionRef(g.Name, capped[0], capped, writable);
    }

    /// <summary>The <see cref="MaskGroupName"/> group's name, type and option names (v4 <c>meta.json</c>, else legacy <c>group_*.json</c>).</summary>
    private static (string Name, string Type, List<string> Options)? ReadMaskGroup(string modRoot)
    {
        if (PenumbraModMeta.TryReadGroups(modRoot) is { } groups)
        {
            foreach (var (name, group) in groups)
                if (string.Equals(name, MaskGroupName, StringComparison.OrdinalIgnoreCase))
                    return (name, PenumbraModMeta.TypeOf(group), PenumbraModMeta.ReadOptionNames(group));
            return null;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(modRoot, "group_*.json"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("Name", out var nameEl) || nameEl.GetString() is not { } name
                        || !string.Equals(name, MaskGroupName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!root.TryGetProperty("Options", out var opts) || opts.ValueKind != JsonValueKind.Array)
                        continue;
                    return (name, PenumbraModMeta.TypeOf(root), PenumbraModMeta.ReadOptionNames(root));
                }
                catch { /* skip a malformed group file, keep scanning */ }
            }
        }
        catch { /* modRoot missing/unreadable */ }
        return null;
    }

    /// <summary>
    /// Reads the option-name order of the <see cref="MaskGroupName"/> group from the manifest in
    /// <paramref name="modRoot"/> (v4 <c>meta.json</c>, else legacy <c>group_*.json</c>), top to bottom; empty if absent.
    /// </summary>
    internal static List<string> ReadMaskGroupOptionOrder(string modRoot)
        => ReadMaskGroup(modRoot)?.Options ?? [];

    /// <summary>
    /// Penumbra group name → its ordinal: the index in <c>meta.json</c>'s <c>Groups</c> array, or the legacy filename
    /// number (<c>group_002_fabric.json</c> → 2). Lower is higher priority, and this decides which group wins.
    /// </summary>
    internal static Dictionary<string, int> ReadGroupOrder(string modRoot)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        if (PenumbraModMeta.TryReadGroups(modRoot) is { } groups)
        {
            for (int i = 0; i < groups.Count; i++)
                result[groups[i].Name] = i;
            return result;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(modRoot, "group_*.json"))
            {
                try
                {
                    // group_002_fabric.json -> 2
                    var stem = Path.GetFileNameWithoutExtension(file);
                    var parts = stem.Split('_');
                    if (parts.Length < 2 || !int.TryParse(parts[1], out var number)) continue;

                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    if (doc.RootElement.TryGetProperty("Name", out var nameEl)
                        && nameEl.GetString() is { Length: > 0 } name)
                        result[name] = number;
                }
                catch { /* skip a malformed group file, keep scanning */ }
            }
        }
        catch { /* modRoot missing/unreadable */ }
        return result;
    }

    /// <summary>
    /// Orders <paramref name="selected"/> option names by their index in <paramref name="order"/>. Unknown names
    /// follow all known ones. Stable.
    /// </summary>
    internal static List<string> OrderByGroup(IEnumerable<string> selected, List<string> order)
        => selected
            .OrderBy(s =>
            {
                int i = order.FindIndex(o => string.Equals(o, s, StringComparison.OrdinalIgnoreCase));
                return i < 0 ? int.MaxValue : i;
            })
            .ToList();

    /// <summary>
    /// Returns the merged color table rows across all active options in all groups — the same
    /// view the compositor uses. For display only; do not write to this list.
    /// </summary>
    public List<ColorTableRowPreset> GetMergedColorRows(OverlayEntry entry)
    {
        if (entry.Metadata.Overlays is { Count: > 0 } || entry.Metadata.OptionGroups == null)
            return entry.Metadata.ColorTableRows ?? [];

        var collId   = penumbra.GetPlayerCollectionId();
        var settings = collId.HasValue ? penumbra.GetModSettings(collId.Value, entry.ModDirectory) : null;

        var merged = new Dictionary<int, ColorTableRowPreset>();
        if (entry.Metadata.ColorTableRows != null)
            foreach (var row in entry.Metadata.ColorTableRows)
                merged[row.Row] = row;

        foreach (var group in entry.Metadata.OptionGroups)
        {
            if (group.Options.Count == 0) continue;
            List<string>? selected = null;
            settings?.Options.TryGetValue(group.PenumbraGroupName, out selected);
            var opt = (selected is { Count: > 0 }
                ? group.Options.FirstOrDefault(o => string.Equals(o.Name, selected[0], StringComparison.OrdinalIgnoreCase))
                : null) ?? group.Options[0];
            if (opt.ColorTableRows != null)
                foreach (var row in opt.ColorTableRows)
                    merged[row.Row] = row;
        }

        return merged.Values.ToList();
    }

    /// <summary>
    /// The ColorTableRows list of the highest-priority active option (last group): the colour picker's edit target.
    /// Creates an empty list in the right place if absent.
    /// </summary>
    public List<ColorTableRowPreset> GetEditableColorRows(OverlayEntry entry)
    {
        if (entry.Metadata.Overlays is { Count: > 0 } || entry.Metadata.OptionGroups == null)
        {
            entry.Metadata.ColorTableRows ??= [];
            return entry.Metadata.ColorTableRows;
        }

        var collId   = penumbra.GetPlayerCollectionId();
        var settings = collId.HasValue ? penumbra.GetModSettings(collId.Value, entry.ModDirectory) : null;

        OverlayOption? lastOpt = null;
        foreach (var group in entry.Metadata.OptionGroups)
        {
            if (group.Options.Count == 0) continue;
            List<string>? selected = null;
            settings?.Options.TryGetValue(group.PenumbraGroupName, out selected);
            lastOpt = (selected is { Count: > 0 }
                ? group.Options.FirstOrDefault(o => string.Equals(o.Name, selected[0], StringComparison.OrdinalIgnoreCase))
                : null) ?? group.Options[0];
        }

        if (lastOpt == null)
        {
            entry.Metadata.ColorTableRows ??= [];
            return entry.Metadata.ColorTableRows;
        }

        lastOpt.ColorTableRows ??= [];
        return lastOpt.ColorTableRows;
    }

    /// <summary>Backward-compat alias for <see cref="GetEditableColorRows"/>.</summary>
    public List<ColorTableRowPreset> GetActiveColorRows(OverlayEntry entry)
        => GetEditableColorRows(entry);

    /// <summary>
    /// The colour editor's edits waiting to be written; see <see cref="MetadataWriteBehind"/>.
    /// </summary>
    private readonly MetadataWriteBehind staged = new();

    /// <summary>One metadata write at a time: the editor's flush on the framework thread, IPC saves on their callers'.</summary>
    private readonly object writeGate = new();

    /// <summary>Sidecar folders written since <see cref="TakeWrittenRoots"/> last drained them.</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> writtenRoots = new();

    /// <summary>
    /// Hold the entry's metadata to be written by the next <see cref="FlushStaged"/> that finds no control held, instead of
    /// writing it now. A drag changes it every frame; discovery reads what is held, so the live preview still follows.
    /// </summary>
    public void StageMetadata(OverlayEntry entry)
        => staged.Stage(entry.ModDirectory, entry.SidecarRoot,
                        JsonSerializer.Serialize(entry.Metadata, ProteusJson.MetadataWrite));

    /// <summary>
    /// Hold the reinforced-toe density of <paramref name="edited"/>, and nothing else, for the next flush. For edits under
    /// a preset or design, where the in-memory metadata holds previews: the density is copied onto what is held, else onto
    /// the file read back. False, with a warning, when it could not.
    /// </summary>
    public bool StageToeCapDensity(OverlayEntry entry, IReadOnlyList<OverlayDescriptor> edited)
    {
        try
        {
            var path = Path.Combine(entry.SidecarRoot, MetadataFile);
            var onDisk = staged.Peek(entry.ModDirectory) is { } held
                ? JsonSerializer.Deserialize<ProteusMetadata>(held.Json, ProteusJson.MetadataRead)
                : File.Exists(path) ? TryParseMetadata(path) : null;
            if (onDisk == null)
            {
                log.Warning("[Proteus] reinforced toe not saved for {0}: its metadata could not be read back",
                    entry.ModDirectory);
                return false;
            }

            int applied = 0;
            foreach (var mem in edited)
            {
                if (TwinOnDisk(entry.Metadata, onDisk, mem) is not { } twin) continue;
                twin.ToeCapDensity = mem.ToeCapDensity;
                applied++;
            }
            if (applied == 0)
            {
                log.Warning("[Proteus] reinforced toe not saved for {0}: the edited option is no longer where "
                          + "the editor found it in the metadata", entry.ModDirectory);
                return false;
            }

            staged.Stage(entry.ModDirectory, entry.SidecarRoot,
                         JsonSerializer.Serialize(onDisk, ProteusJson.MetadataWrite));
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to save the reinforced toe for {0}", entry.ModDirectory);
            return false;
        }
    }

    /// <summary>
    /// A mod's metadata as discovery should see it: what the editor holds unwritten, else the file. Null when the file
    /// is gone, so a deleted mod is never brought back by an edit still held for it.
    /// </summary>
    internal ProteusMetadata? ReadForDiscovery(string modDir, string metaPath)
        => ReadForDiscoveryDetailed(modDir, metaPath).Meta;

    /// <summary>
    /// <see cref="ReadForDiscovery"/>, also saying whether the drive failed the read and the file's write time. The file
    /// comes through <see cref="Cache"/>, so an unchanged one is not read again; it is parsed afresh every time, so each
    /// caller owns the graph it gets. An unparsable file is warned about once per version of it.
    /// </summary>
    internal DiscoveryRead ReadForDiscoveryDetailed(string modDir, string metaPath)
    {
        var read = Cache.ReadMetadata(modDir, metaPath);
        switch (read.Kind)
        {
            case MetaReadKind.Missing:
                return new DiscoveryRead(null, false, 0);
            case MetaReadKind.IoError:
                // The editor's held edit needs no file: a lock taken while the write-behind writes must not drop the mod.
                if (staged.Peek(modDir) is { } heldOnIo && ParseHeld(modDir, heldOnIo.Json) is { } fromHeld)
                    return new DiscoveryRead(fromHeld, false, 0);
                if (ioWarned.TryAdd(metaPath, 0))
                    log.Warning("[Proteus] could not read Proteus metadata {0} (locked or access denied) — will try again",
                                metaPath);
                else
                    log.Debug("[Proteus] still could not read Proteus metadata {0}", metaPath);
                return new DiscoveryRead(null, true, 0);
        }
        ioWarned.TryRemove(metaPath, out _);
        long stamp = read.Stamp.LastWriteTicksUtc;

        if (staged.Peek(modDir) is { } held && ParseHeld(modDir, held.Json) is { } fromHeldEdit)
            return new DiscoveryRead(fromHeldEdit, false, stamp);

        if (read.Kind == MetaReadKind.Unparsable) return new DiscoveryRead(null, false, stamp);
        try
        {
            return new DiscoveryRead(JsonSerializer.Deserialize<ProteusMetadata>(read.Text!, ProteusJson.MetadataRead),
                                     false, stamp);
        }
        catch (Exception ex)
        {
            if (unparsableWarned.TryAdd($"{metaPath}\0{stamp}\0{read.Stamp.Length}", 0))
                log.Warning(ex, "Failed to parse Proteus metadata: {0}", metaPath);
            Cache.NoteUnparsable(metaPath, read.Stamp, read.Text);
            return new DiscoveryRead(null, false, stamp);
        }
    }

    /// <summary>The editor's held edit as metadata; null, with a warning, when it will not parse (the file then decides).</summary>
    private ProteusMetadata? ParseHeld(string modDir, string json)
    {
        try { return JsonSerializer.Deserialize<ProteusMetadata>(json, ProteusJson.MetadataRead); }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to parse held Proteus metadata for {0}", modDir);
            return null;
        }
    }

    /// <summary>Metadata files whose IO failure has been warned about, until one reads again.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> ioWarned =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Versions of metadata files already warned about as unparsable.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> unparsableWarned =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Write what is held, unless a control is still held (<paramref name="editing"/>). Once a frame, after the windows.
    /// </summary>
    public void FlushStaged(bool editing)
    {
        foreach (var s in staged.Due(editing, Environment.TickCount64)) WriteStaged(s);
    }

    /// <summary>
    /// Write everything held, held control and retry wait or not: the window closing, or the plugin
    /// <paramref name="unloading"/>, when a write that fails gets no retry.
    /// </summary>
    public void FlushAllStaged(bool unloading = false)
    {
        foreach (var s in staged.All()) WriteStaged(s, unloading);
    }

    /// <summary>
    /// Sidecar folders written since the last call, so the editor can forget what it cached about them (whether "Reset to
    /// defaults" has a snapshot) on its own thread. A write may land on an IPC caller's thread.
    /// </summary>
    public IReadOnlyList<string> TakeWrittenRoots()
    {
        if (writtenRoots.IsEmpty) return [];   // asked every frame
        var roots = new List<string>();
        while (writtenRoots.TryDequeue(out var r)) roots.Add(r);
        return roots;
    }

    /// <summary>A mod renamed in Penumbra: an edit held for it is written into its new folder.</summary>
    public void FollowStaged(string oldDir, string newDir) => staged.Follow(oldDir, newDir);

    /// <summary>
    /// Write one held edit as <see cref="SaveMetadata"/> would. A failure keeps it held and tries again a second later;
    /// warned on the first failure and when it is given up. <paramref name="unloading"/>: no later try is coming, so a
    /// failure is said to lose the edit.
    /// </summary>
    private void WriteStaged(StagedMetadata s, bool unloading = false)
    {
        lock (writeGate)
        {
            // Superseded or already written while this waited for the gate.
            if (staged.Peek(s.ModDirectory) is not { } current || current.Version != s.Version) return;
            try
            {
                var path = Path.Combine(s.SidecarRoot, MetadataFile);
                var metadata = JsonSerializer.Deserialize<ProteusMetadata>(s.Json, ProteusJson.MetadataRead)
                    ?? throw new InvalidDataException("held metadata is empty");
                // As in SaveMetadata: the file owns ContentAttributes.
                if (File.Exists(path) && TryParseMetadata(path) is { } onDisk)
                    metadata.ContentAttributes = onDisk.ContentAttributes;

                SnapshotDefaults(s.SidecarRoot, s.ModDirectory, path);
                PenumbraModMeta.AtomicWrite(path, JsonSerializer.Serialize(metadata, ProteusJson.MetadataWrite),
                                            maxRetries: 2);
                // Even a rewrite that keeps the stamp (coarse timestamps) must be read again.
                Cache.ForgetPath(path);
                staged.Complete(s);
                writtenRoots.Enqueue(s.SidecarRoot);
            }
            catch (Exception ex)
            {
                if (unloading)
                {
                    log.Warning(ex, "[Proteus] colour edits for {0} not saved: the plugin unloaded before they could be written",
                        s.ModDirectory);
                    return;
                }
                switch (staged.Failed(s, Environment.TickCount64))
                {
                    case StagedFailure.GaveUp:
                        log.Warning(ex, "[Proteus] gave up saving Proteus metadata for {0} after {1} tries",
                            s.ModDirectory, MetadataWriteBehind.MaxFailures);
                        break;
                    case StagedFailure.Retrying when s.Failures == 0:
                        log.Warning(ex, "[Proteus] could not save Proteus metadata for {0}; trying again", s.ModDirectory);
                        break;
                }
            }
        }
    }

    /// <summary>Write the mod's metadata now. False, with a Warning logged, when the write failed.</summary>
    public bool SaveMetadata(OverlayEntry entry)
    {
        // Whatever the editor holds for this mod goes first, so nothing held is lost and this save is the last word.
        var held = staged.Peek(entry.ModDirectory);
        if (held != null) WriteStaged(held);

        lock (writeGate)
        try
        {
            var path = Path.Combine(entry.SidecarRoot, MetadataFile);
            SnapshotDefaults(entry.SidecarRoot, entry.ModDirectory, path);

            // The file owns ContentAttributes: no editor changes it, and the Parts tab rewrites it on disk when it adds a
            // switch to an imported mod. An entry loaded before that would otherwise save the old list back.
            if (File.Exists(path) && TryParseMetadata(path) is { } onDisk)
                entry.Metadata.ContentAttributes = onDisk.ContentAttributes;

            var json = JsonSerializer.Serialize(entry.Metadata, ProteusJson.MetadataWrite);
            // AtomicWrite: this is the authored descriptor and nothing can rebuild it. Interactive retry budget, since
            // callers run on threads the user feels. Synchronous: the editor recomposites straight after and
            // Discover re-reads this file.
            PenumbraModMeta.AtomicWrite(path, json, maxRetries: 2);
            // Even a rewrite that keeps the stamp (coarse timestamps) must be read again.
            Cache.ForgetPath(path);
            // A held edit whose own write failed above must not be retried over this newer save. One staged since is kept.
            if (held != null) staged.Complete(held);
            writtenRoots.Enqueue(entry.SidecarRoot);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to save Proteus metadata for {0}", entry.ModDirectory);
            return false;
        }
    }

    /// <summary>
    /// The descriptor in <paramref name="onDisk"/> at the position <paramref name="d"/> occupies in
    /// <paramref name="inMemory"/>, found by reference. See <see cref="StageToeCapDensity"/>.
    /// </summary>
    internal static OverlayDescriptor? TwinOnDisk(ProteusMetadata inMemory, ProteusMetadata onDisk, OverlayDescriptor d)
    {
        if (inMemory.Overlays is { } memTop)
        {
            int i = memTop.FindIndex(x => ReferenceEquals(x, d));
            if (i >= 0) return onDisk.Overlays is { } diskTop && i < diskTop.Count ? diskTop[i] : null;
        }

        if (inMemory.OptionGroups is not { } memGroups || onDisk.OptionGroups is not { } diskGroups) return null;
        for (int g = 0; g < memGroups.Count; g++)
            for (int o = 0; o < memGroups[g].Options.Count; o++)
            {
                var memOpt = memGroups[g].Options[o];
                int i = memOpt.Overlays.FindIndex(x => ReferenceEquals(x, d));
                if (i < 0) continue;

                if (g >= diskGroups.Count || o >= diskGroups[g].Options.Count) return null;
                var diskOpt = diskGroups[g].Options[o];
                if (!string.Equals(memOpt.Name, diskOpt.Name, StringComparison.OrdinalIgnoreCase)) return null;
                return i < diskOpt.Overlays.Count ? diskOpt.Overlays[i] : null;
            }
        return null;
    }

    /// <summary>
    /// Preserve the mod's settings as they were before Proteus first wrote to them, for "Reset to defaults". Called
    /// before the save overwrites the file. Best-effort: a failed snapshot never stops the save.
    /// </summary>
    private void SnapshotDefaults(string sidecarRoot, string modDirectory, string metaPath)
    {
        try
        {
            var defaults = Path.Combine(sidecarRoot, DefaultsFile);
            if (File.Exists(defaults) || !File.Exists(metaPath)) return;
            File.Copy(metaPath, defaults);
            log.Information("[Proteus] captured original settings for {0} -> {1}", modDirectory, DefaultsFile);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to snapshot original Proteus metadata for {0}", modDirectory);
        }
    }

    /// <summary>True when this mod has a recorded pre-edit snapshot to reset back to.</summary>
    public bool HasDefaults(OverlayEntry entry)
        => File.Exists(Path.Combine(entry.SidecarRoot, DefaultsFile));

    /// <summary>
    /// The mod's settings as first seen by Proteus, or null when none were recorded / the file is broken.
    /// Each call re-parses, so the returned graph is freshly owned and can be assigned into the live
    /// metadata without cloning.
    /// </summary>
    public ProteusMetadata? TryLoadDefaults(OverlayEntry entry)
    {
        var defaults = Path.Combine(entry.SidecarRoot, DefaultsFile);
        return File.Exists(defaults) ? TryParseMetadata(defaults) : null;
    }

    private ProteusMetadata? TryParseMetadata(string metaPath)
    {
        try
        {
            var json = File.ReadAllText(metaPath);
            return JsonSerializer.Deserialize<ProteusMetadata>(json, ProteusJson.MetadataRead);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to parse Proteus metadata: {0}", metaPath);
            return null;
        }
    }

    /// <summary>
    /// One mod's sidecar metadata, read straight from its folder; null when it has none or it will not parse. For
    /// callers holding a mod root rather than a discovered entry.
    /// </summary>
    public static ProteusMetadata? TryReadMetadata(string modRoot)
    {
        try
        {
            var path = Path.Combine(modRoot, SidecarSubdir, MetadataFile);
            return File.Exists(path)
                ? JsonSerializer.Deserialize<ProteusMetadata>(File.ReadAllText(path), ProteusJson.MetadataRead)
                : null;
        }
        catch { return null; }
    }
}
