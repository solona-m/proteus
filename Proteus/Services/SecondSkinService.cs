using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CheapLoc;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using Proteus.Interop;
using Proteus.Localization;

namespace Proteus.Services;

using static Proteus.Services.ContentPieceResolver;

using static Proteus.Services.PenumbraManipulations;

using static Proteus.Services.ShellColorRows;

/// <summary>
/// Builds the "second skin": every <see cref="OverlayLayer.Gear"/> overlay becomes a copy of the skin mesh,
/// pushed out along its normals and drawn as gear so it can run a gear shader (color table, sphere maps, emissive).
/// </summary>
public sealed partial class SecondSkinService
{
    private readonly PenumbraBridge penumbra;
    private readonly TextureLoader textureLoader;
    private readonly SidecarDiscoveryService discovery;
    private readonly UVRemapService uvRemap;
    private readonly Configuration config;
    private readonly IPluginLog log;

    /// <summary>
    /// Resolve a game path to the file to read as a BASE: never our own previous output, never past a mod the
    /// player installed (see CompositorService.ResolveUpstream). Null falls back to a plain resolve plus the own-output guard.
    /// </summary>
    private readonly Func<string, string?>? resolveUpstream;

    /// <summary>
    /// The upstream the compositor's prime settled for a path this composite, or null (see
    /// CompositorService.SettledUpstream). Used for body models only.
    /// </summary>
    private readonly Func<string, string?>? settledUpstream;
    private readonly Func<string, string?>? resolveActorPath;
    private readonly bool allowEquipmentPartHosts;
    private readonly Guid? maskCollectionId;

    /// <summary>The smallest sheet a shell is ever baked at, and what it stays at unless the art asks for more.</summary>
    internal const int TexSizeFloor = 2048;

    /// <summary>
    /// The largest sheet a shell is baked at, the same ceiling as the skin path (<see cref="TextureLoader.BaseTargetSize"/>).
    /// A ceiling, not a target: <see cref="ChooseTexSize"/> only reaches it for art that carries the detail.
    /// </summary>
    internal const int TexSizeCap = 4096;

    // The sheet a build bakes at is a LOCAL of Build, passed down by parameter — never a field: layers index each
    // other's buffers at one size per build, and builds overlap on this shared instance.

    /// <summary>Coverage only decides whether a whole triangle survives, so it can be coarse.</summary>
    private const int CoverageSize = 256;

    /// <summary>
    /// The toe-cap mask is sampled per VERTEX, so it needs more resolution than coverage but far less than the art.
    /// </summary>
    private const int ToeCapSize = 512;

    /// <summary>
    /// How much of the capped area a shell must paint before it gets a toe cap. Deliberately low: every shell with
    /// geometry over the toes must be capped, or its sleeved toes show through the capped shell.
    /// </summary>
    private const float MinToeCoverage = 0.02f;

    /// <summary>
    /// Every body-UV image a shell build will load, across all layers: the input to <see cref="ChooseTexSize"/> and to
    /// the compositor's prefetch, so they cannot drift. Masks are included; scroll maps are not.
    /// </summary>
    internal static IEnumerable<string?> ShellArtPaths(
        IReadOnlyList<(OverlayEntry Entry, ResolvedOverlay Overlay)> gearOverlays,
        SidecarDiscoveryService discovery,
        Guid? maskCollectionId = null)
    {
        foreach (var (entry, overlay) in gearOverlays)
        {
            var d = overlay.Descriptor;
            if (d.Diffuse != null) yield return Path.Combine(entry.SidecarRoot, d.Diffuse);
            if (d.Normal  != null) yield return Path.Combine(entry.SidecarRoot, d.Normal);
            if (d.Mask    != null) yield return Path.Combine(entry.SidecarRoot, d.Mask);
            if (d.Index   != null) yield return Path.Combine(entry.SidecarRoot, d.Index);

            // Already absolute — ResolveActiveMaskAssets resolves against the mod folder itself.
            var maskAssets = maskCollectionId is { } id
                ? discovery.ResolveActiveMaskAssets(entry, id)
                : discovery.ResolveActiveMaskAssets(entry);
            foreach (var (maskPath, normalPath, indexPath) in maskAssets)
            {
                yield return maskPath;
                yield return normalPath;
                yield return indexPath;
            }
        }
    }

    /// <summary>
    /// The sheet size a build should bake at: the largest dimension any of the art carries, rounded up to a power of
    /// two and clamped to [<see cref="TexSizeFloor"/>, <see cref="TexSizeCap"/>]. Sized by header probe, before loading.
    /// Scroll maps must stay excluded: they tile through uv1 and say nothing about the sheet.
    /// </summary>
    internal static int ChooseTexSize(IEnumerable<string?> artPaths) => ChooseTexSize(artPaths, out _);

    /// <inheritdoc cref="ChooseTexSize(IEnumerable{string})"/>
    /// <param name="largestArt">
    /// The largest dimension found before floor and cap, 0 when nothing could be probed. The scan stops at the cap,
    /// so this is "at least this big", for logging only.
    /// </param>
    internal static int ChooseTexSize(IEnumerable<string?> artPaths, out int largestArt)
    {
        largestArt = 0;
        foreach (var p in artPaths)
        {
            if (string.IsNullOrEmpty(p)) continue;
            if (TextureLoader.ProbeSize(p) is not { } s) continue;
            largestArt = Math.Max(largestArt, Math.Max(s.Width, s.Height));
            // Nothing further can raise the answer; stop probing.
            if (largestArt >= TexSizeCap) break;
        }
        if (largestArt <= TexSizeFloor) return TexSizeFloor;
        if (largestArt >= TexSizeCap) return TexSizeCap;

        // Round up to a power of two: block compression and the coverage grid need power-of-two sheets.
        int pow = TexSizeFloor;
        while (pow < largestArt) pow <<= 1;
        return Math.Min(pow, TexSizeCap);
    }

    /// <summary>Number of single-char base-36 shell disk ids (0-9a-z) — the ceiling on placeable layers,
    /// so an id never runs past 'z'.</summary>
    private const int DiskIdSpace = 36;

    /// <summary>Encode a layer's global index as a base-36 disk id char (0-9 then a-z). Digits-first keeps it
    /// ASCII-monotonic ('0'&lt;'9'&lt;'a'&lt;'z'), so the ghost/highlighter's char comparison still orders the stack.</summary>
    private static char DiskId(int d) => (char)(d < 10 ? '0' + d : 'a' + (d - 10));

    // A head/facewear "_met" model smaller than this is treated as an invisible/degenerate item: the shell
    // REPLACES it instead of appending, since a merge into a near-empty model won't render.
    private const int DegenerateModelBytes = 3000;

    /// <summary>
    /// The Emperor's New Ring, invisible. One source of truth with the resolver: this set id ties the published path,
    /// the EQDP entry and the Glamourer item together.
    /// </summary>
    private const int EmperorSetId = InvisibleRing.EmperorSetId;

    /// <summary>
    /// Every skin part is MERGED into the one ring model; a part × layer group carries that layer's material.
    /// Parts the character isn't drawing are skipped.
    /// </summary>
    private static readonly string[] Parts = ["top", "dwn", "glv", "sho"];

    /// <summary>Body ids tried by the whole-body fallback, in preference order. b0001 is the standard
    /// body; a few race/gender combos ship b0101 instead.</summary>
    private static readonly string[] WholeBodyIds = ["b0001", "b0101"];

    public SecondSkinService(
        PenumbraBridge penumbra, TextureLoader textureLoader, SidecarDiscoveryService discovery,
        UVRemapService uvRemap, Configuration config, IPluginLog log,
        Func<string, string?>? resolveUpstream = null, Func<string, string?>? settledUpstream = null,
        Func<string?>? modsRoot = null, Func<string, string?>? resolveActorPath = null,
        bool allowEquipmentPartHosts = false, Guid? maskCollectionId = null)
    {
        this.penumbra = penumbra;
        this.textureLoader = textureLoader;
        this.discovery = discovery;
        this.uvRemap = uvRemap;
        this.config = config;
        this.log = log;
        this.resolveUpstream = resolveUpstream;
        this.settledUpstream = settledUpstream;
        this.modsRootOf = modsRoot;
        this.resolveActorPath = resolveActorPath;
        this.allowEquipmentPartHosts = allowEquipmentPartHosts;
        this.maskCollectionId = maskCollectionId;
        // Read on first use (AssemblyDir is set after construction), then shared: overlapping shell builds all see one
        // fully loaded list, never a half-filled one.
        authoredCaps = new(() => LoadAuthoredCaps(discovery.AssemblyDir, log),
                           LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>Penumbra's mods folder, as the compositor already knows it: no IPC per build.</summary>
    private readonly Func<string?>? modsRootOf;

    /// <summary>
    /// The on-disk file a game path resolves to for this service's scope: an injected actor resolver for an actor-scoped
    /// instance, otherwise Penumbra's local-player lookup (unchanged local behaviour). An actor instance must never fall
    /// back to <see cref="PenumbraBridge.ResolvePlayer"/>: that would read the local player's collection.
    /// </summary>
    internal string? ResolveGamePath(string gamePath)
        => resolveActorPath != null ? resolveActorPath(gamePath) : penumbra.ResolvePlayer(gamePath);

    /// <summary>Mask selections for this service's scope: the injected actor collection when present, otherwise the
    /// local player's collection (unchanged local behaviour). Never let an actor instance fall back to the player.</summary>
    internal List<string> ActiveMasksFor(OverlayEntry entry)
        => maskCollectionId is { } id ? discovery.ResolveActiveMasks(entry, id) : discovery.ResolveActiveMasks(entry);

    internal List<(string MaskPath, string? NormalPath, string? IndexPath)> ActiveMaskAssetsFor(OverlayEntry entry)
        => maskCollectionId is { } id ? discovery.ResolveActiveMaskAssets(entry, id) : discovery.ResolveActiveMaskAssets(entry);

    internal Guid? MaskCollectionId => maskCollectionId;

    /// <summary>
    /// A mod's settings in the player's collection, temporary ones included (what Glamourer sets), for
    /// <see cref="ShellBodyAtr"/>. Null when they cannot be read. Marshals onto the framework thread and blocks, so it
    /// must only be called from a pool thread.
    /// </summary>
    internal ShellBodyAtr.ModSettings? PlayerModSettings(string modDir)
    {
        try
        {
            return Plugin.Framework.RunOnFrameworkThread(() =>
                    penumbra.GetPlayerCollectionId() is { } id && penumbra.GetModSettings(id, modDir) is { } s
                        ? new ShellBodyAtr.ModSettings(s.Enabled, s.Options)
                        : (ShellBodyAtr.ModSettings?)null)
                .GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            log.Warning("[Proteus] second skin: could not read {0}'s Penumbra settings ({1}) — every shape its "
                        + "options switch is covered", modDir, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// The hand-modelled toe boxes shipped beside the plugin, read once. Empty when missing or unparseable; additive.
    /// </summary>
    private readonly Lazy<IReadOnlyList<SecondSkinWriter.AuthoredCapSet>> authoredCaps;

    internal IReadOnlyList<SecondSkinWriter.AuthoredCapSet> AuthoredCaps() => authoredCaps.Value;

    /// <summary>The toe caps in <c>&lt;assemblyDir&gt;/Meshes</c>, each with its binding. Never throws.</summary>
    internal static IReadOnlyList<SecondSkinWriter.AuthoredCapSet> LoadAuthoredCaps(string? assemblyDir, IPluginLog log)
    {
        var caps = new List<SecondSkinWriter.AuthoredCapSet>();
        try
        {
            if (assemblyDir == null) return [];
            // One cap per body (toecap.mdl / toecap.<body>.mdl), each with its binding; a binding carries a cap across foot
            // models of its body, not to another body. The writer picks by which binding places best.
            var meshDir = Path.Combine(assemblyDir, "Meshes");
            if (Directory.Exists(meshDir))
                foreach (var mp in Directory.GetFiles(meshDir, "toecap*.mdl").OrderBy(x => x))
                {
                    var bindPath = Path.ChangeExtension(mp, ".bind");
                    caps.Add(new SecondSkinWriter.AuthoredCapSet(
                        File.ReadAllBytes(mp),
                        File.Exists(bindPath) ? File.ReadAllBytes(bindPath) : null,
                        Path.GetFileNameWithoutExtension(mp)));
                    log.Information("[Proteus] second skin: toe cap {0} loaded{1}",
                        Path.GetFileName(mp),
                        File.Exists(bindPath) ? "" : " (no binding — fits one foot only)");
                }
            if (caps.Count == 0)
                log.Debug("[Proteus] second skin: no authored toe cap in {0}", meshDir);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Proteus] second skin: could not load the authored toe cap");
        }
        return caps.ToArray();
    }

    /// <summary>
    /// The last cap outcome logged per host ("used:…", "declined:…" or "none"), so a recomposite doesn't repeat it and
    /// a feet host and a legs host in one look don't take turns re-logging. Touched once per host per build.
    /// </summary>
    private readonly Dictionary<string, string> capOutcomeByHost = new(StringComparer.Ordinal);
    private readonly object capLogGate = new();

    /// <summary>The Meshes folder last warned about as missing every toe cap.</summary>
    private string? lastCapsMissing;

    /// <summary>
    /// This composite withheld the facewear carrier because it is resting (repeated failed builds): an unhosted face is
    /// that rest, not a missing slot, so the "free a ring or your facewear slot" chat line is not printed. Set per build.
    /// </summary>
    internal volatile bool FacewearCarrierResting;

    /// <summary>The last facewear-carrier lines logged (face held / body displaced / guard / unbuilt), so each logs once.</summary>
    private string? lastFacewearHoldLog, lastFacewearDisplacedLog, lastFacewearGuardLog, lastFacewearUnbuiltLog,
                    lastFacewearRestWaitLog;

    /// <summary>The last "the hat hides earrings, no earring host" line, so it logs once per change.</summary>
    private string? lastEarringHiddenLog;
    private string? lastAccessoryHiddenLog;

    /// <summary>Store <paramref name="outcome"/> for <paramref name="hostKey"/>; true when it differs from the last one.</summary>
    internal static bool OutcomeChanged(Dictionary<string, string> byHost, object gate, string hostKey, string outcome)
    {
        lock (gate)
        {
            if (byHost.TryGetValue(hostKey, out var last) && string.Equals(last, outcome, StringComparison.Ordinal))
                return false;
            byHost[hostKey] = outcome;
            return true;
        }
    }

    /// <summary>Whether a changed cap outcome is worth a log line: a placed or declined cap is; "none" is not.</summary>
    internal static bool ShouldLog(string outcome) => !string.Equals(outcome, "none", StringComparison.Ordinal);

    /// <summary>Atomically set <paramref name="last"/> to <paramref name="now"/>; true when that changed it.</summary>
    internal static bool LogLineChanged(ref string? last, string? now)
        => !string.Equals(Interlocked.Exchange(ref last, now), now, StringComparison.Ordinal);

    /// <summary>What the built-in toe cap paints: the same flat value as the first toe-cap map that shipped.</summary>
    internal const byte BuiltInToeCapValue = 187;

    /// <summary>
    /// The built-in toe cap, a fresh array per call (a build may hand it on to code that edits it). Uniform, so no UV
    /// layout applies: it only says a cap is WANTED; the authored cap's own footprint decides where the toes are cut.
    /// </summary>
    internal static byte[] NewBuiltInToeCapMask()
    {
        var mask = new byte[ToeCapSize * ToeCapSize];
        Array.Fill(mask, BuiltInToeCapValue);
        return mask;
    }

    /// <summary>The shared cap mask for <paramref name="map"/>: the built-in one, or the own map read by <paramref name="readOwn"/>.</summary>
    internal static byte[]? SharedCapMask(ToeCapMap map, Func<string, byte[]?> readOwn)
        => map.BuiltIn ? NewBuiltInToeCapMask() : readOwn(map.OwnPath!);

    /// <summary>
    /// The mods whose map may become the shared cap, in priority order (<paramref name="priorityOrderedMods"/>, never the
    /// dictionary's order), deduped, mods with their own map first: an author's map beats the built-in one.
    /// </summary>
    internal static List<(string Mod, ToeCapMap Map)> CapCandidates(
        IEnumerable<string> priorityOrderedMods, IReadOnlyDictionary<string, ToeCapMap>? caps)
    {
        var found = new List<(string, ToeCapMap)>();
        if (caps == null) return found;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in priorityOrderedMods)
            if (seen.Add(mod) && caps.TryGetValue(mod, out var map))
                found.Add((mod, map));
        return OrderCapCandidates(found).ToList();
    }

    /// <summary>Own maps first, then built-in; order kept within each.</summary>
    internal static IEnumerable<(string Mod, ToeCapMap Map)> OrderCapCandidates(IEnumerable<(string Mod, ToeCapMap Map)> candidates)
    {
        var list = candidates.ToList();
        return list.Where(c => !c.Map.BuiltIn).Concat(list.Where(c => c.Map.BuiltIn));
    }

    /// <summary>
    /// The toe cap a layer carries: only on a body surface, and only when an authored cap loaded — without one the writer
    /// would fall back to generating a cap from the mask, which a whole-sheet mask must never reach.
    /// </summary>
    internal static byte[]? LayerToeCap(bool isBody, bool capsAvailable, Func<byte[]?> toeCapFor)
        => isBody && capsAvailable ? toeCapFor() : null;

    /// <summary>
    /// The last redundancy tally reported, so the line is not repeated on every rebuild.
    /// </summary>
    private string? lastRedundant;

    /// <summary>
    /// Files to redirect, plus the metadata edits that make the shells load.
    /// <paramref name="ShellChanged"/> is true when the model, a material or a texture differs from disk.
    /// <paramref name="ModelChanged"/> narrows that to the .mdl, the only change that forces a full redraw.
    /// </summary>
    public sealed record Result(
        Dictionary<string, string> Redirects, List<object> Manipulations, bool ShellChanged,
        Dictionary<(string ModDir, string? Group, string? Option), List<string>> ShellMaterials,
        bool ModelChanged,
        // The game model paths hosting a shell this composite. When this set shrinks, the vacated accessory needs a
        // full redraw to reload its real model.
        List<string> HostModelPaths,
        // The subset of HostModelPaths we APPEND into (a worn item whose model is the merge base). Only these have an
        // upstream worth recovering, so only these may be unpublished by PrimeUpstreamCache.
        List<string> AppendHostModelPaths,
        // Mod directory → the content materials (mod-relative) that back at least one DRAWN mesh this composite: what
        // the colour editor offers a grid for. Drawn, not declared, and not "placed on a host".
        Dictionary<string, HashSet<string>> ContentMaterials,
        // Shell stem (ss_{letter}; the disk leaf's hash changes with every edit) → what its rows want from the scene
        // light. Only materials that ask for something appear.
        Dictionary<string, ShellLightProfile> ShellLight,
        // Per mod, the content MODEL files (mod-relative, forward slashes) whose meshes went into this build; the only
        // record that an imported garment is worn.
        Dictionary<string, HashSet<string>> ContentModels,
        // Append host game path (one of AppendHostModelPaths) → the disk file its base model was read from, when that
        // was a file rather than the game's own data: the only record of which mod supplies a ring the game now draws
        // out of our output.
        Dictionary<string, string> AppendHostSources)
    {
        /// <summary>The bare body parts this shell was cut from whose body mod switches shapes by option (NIRÆ's
        /// chests), with what each left out: what a later settings change is compared against.</summary>
        internal IReadOnlyList<ShellBodyAtr.Use> BodyAtrUses { get; init; } = [];

        /// <summary>Game path republished (or held) smoothed → the mod file its bytes came from: what credits a part the
        /// game draws out of our output to its own mod (Studio's picker, worn mods).</summary>
        internal IReadOnlyDictionary<string, string> SmoothedBodySources { get; init; } =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// One surface, resolved: the geometry a shell is cut from, sharing one UV layout and one race code.
    /// The race code decides the host's EQDP: a body (cut from c0201 space) needs the wearer's entry emptied so the
    /// game deforms it; a face (authored at the character's race) needs it set so it loads natively.
    /// </summary>
    private sealed record ResolvedSurface(
        ShellSurfaceKey Key,
        IReadOnlyList<SecondSkinWriter.SourceSpec> Sources,
        IReadOnlyList<string> SourcePaths,
        string CutCode,
        string? UvSpace);

    /// <summary>
    /// One MATERIAL an imported content pack publishes, and every mesh drawn with it; the allocation unit, since a
    /// material costs a host slot. <paramref name="Owners"/> is every (mod, group, option) it serves; each needs the
    /// material registered under its own key.
    /// </summary>
    private sealed record ContentUnit(
        byte[] Mtrl,
        /// <summary>The source .mtrl, relative to the mod root: what the colour editor knows this material by.</summary>
        string MtrlRel,
        Dictionary<int, GearColorRow>? Rows,
        /// <summary>The animated glow, or null to publish the pack's material as authored. Set means the material is
        /// rebuilt onto characterscroll.</summary>
        GearSettingsPreset? Glow,
        ShellSurfaceKey Surface,
        List<ContentGeometry> Geometries,
        List<(OverlayEntry Entry, ResolvedContent Content)> Owners,
        /// <summary>Texture game path → the file this pack's selection supplies for it, republished under Proteus's mod.
        /// Empty leaves every texture to Penumbra.</summary>
        Dictionary<string, string> TexFiles)
    {
        /// <summary>The entry any per-mod lookup should use; merged owners are all one mod.</summary>
        public OverlayEntry Entry => Owners[0].Entry;

        /// <summary>Only invisible placeholders: placed on an accessory carrier, for the effect it then carries.</summary>
        public bool EffectOnly => Owners.Count > 0 && Owners.All(o => o.Content.Piece.EffectOnly);
    }

    /// <summary>
    /// The body models as the user installed them, by game path, remembered before the nipple smooth republishes any,
    /// so later composites never read our own output. Known limit: a body mod swapped while smoothing is on is not seen.
    /// </summary>
    private readonly ConcurrentDictionary<string, byte[]> _upstreamBodies = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The mod file each of <see cref="_upstreamBodies"/> was read from, by game path, which decides whether
    /// smoothing may touch it. Concurrent because composites overlap.
    /// </summary>
    private readonly ConcurrentDictionary<string, string> _upstreamBodyDisks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The source file's stamp recorded for exactly the bytes in <see cref="_upstreamBodies"/>, by game path: the entry
    /// holds the array it describes, so an overlapping composite's stamp for other bytes never vouches for these (a
    /// mismatch costs one content comparison, never a hidden change).
    /// </summary>
    private readonly ConcurrentDictionary<string, (byte[] Bytes, SourceStamp Stamp)> _upstreamBodyStamps =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The last stamp of each game path's source warned about as not reading as a model, so it warns once per change.</summary>
    private readonly ConcurrentDictionary<string, SourceStamp> _upstreamRejectedWarned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The stamp recorded for <paramref name="bytes"/> (the same array), or null.</summary>
    internal SourceStamp? StampFor(string gamePath, byte[] bytes)
        => _upstreamBodyStamps.TryGetValue(gamePath, out var e) && ReferenceEquals(e.Bytes, bytes) ? e.Stamp : null;

    /// <summary>Record the source stamp of the bytes now remembered for a path; null forgets it.</summary>
    internal void NoteStamp(string gamePath, byte[] bytes, SourceStamp? stamp)
    {
        if (stamp is { } s) _upstreamBodyStamps[gamePath] = (bytes, s);
        else _upstreamBodyStamps.TryRemove(gamePath, out _);
    }

    /// <summary>Whether a rejected source's warning is new for this stamp (and remember it).</summary>
    internal bool FirstRejection(string gamePath, SourceStamp stamp)
    {
        if (_upstreamRejectedWarned.TryGetValue(gamePath, out var had) && had == stamp) return false;
        _upstreamRejectedWarned[gamePath] = stamp;
        return true;
    }

    /// <summary>Point each remembered upstream file under a moved mod into its new folder.</summary>
    internal void RemapUpstreamDisks(IReadOnlyDictionary<string, ModMoveLedger.MoveRecord> moves, string modsRoot)
        => RemapUpstreamDisks(_upstreamBodyDisks, moves, modsRoot);

    /// <summary>
    /// The body of <see cref="RemapUpstreamDisks(IReadOnlyDictionary{string, ModMoveLedger.MoveRecord}, string)"/>: a
    /// snapshot remapped, each change applied only if the entry is still what was read, so a composite's newer write
    /// wins. A composite already running when the move lands can still write the old path back; the composite the move
    /// triggers re-primes the path (its cache is invalidated) and reads it as Settled from the new folder.
    /// </summary>
    internal static void RemapUpstreamDisks(ConcurrentDictionary<string, string> disks,
                                            IReadOnlyDictionary<string, ModMoveLedger.MoveRecord> moves, string modsRoot)
    {
        var snapshot = new Dictionary<string, string>(disks, StringComparer.OrdinalIgnoreCase);
        var moved = ModMoveLedger.RemapPathValues(snapshot, moves, modsRoot);
        if (ReferenceEquals(moved, snapshot)) return;
        foreach (var (k, v) in moved)
            if (snapshot.TryGetValue(k, out var old) && !string.Equals(old, v, StringComparison.Ordinal))
                disks.TryUpdate(k, v, old);
    }

    /// <summary>Garments already reported as left unsmoothed, so a recomposite doesn't repeat the line.</summary>
    private readonly ConcurrentDictionary<string, byte> _smoothSkippedLogged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Each body part's redundancy measurement, against the exact bytes it was measured from. Validated by
    /// reference, then by content hash. Session-lifetime, bounded by body paths; concurrent because composites overlap.
    /// </summary>
    private readonly ConcurrentDictionary<string, (byte[] Src, ulong Hash, SecondSkinWriter.ConnectorProfile P)>
        _connectorProfiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// This part's redundancy measurement, taken once. Null when the model cannot be read ("measure it yourself").
    /// </summary>
    private SecondSkinWriter.ConnectorProfile? ConnectorProfileFor(string path, byte[] bytes)
        => CachedConnectorProfile(_connectorProfiles, path, bytes, b => SecondSkinWriter.ReadConnectorProfile(b));

    /// <summary>
    /// The cache's behaviour as a function of its store, for testing. <paramref name="read"/> is the measurement.
    /// </summary>
    internal static SecondSkinWriter.ConnectorProfile? CachedConnectorProfile(
        ConcurrentDictionary<string, (byte[] Src, ulong Hash, SecondSkinWriter.ConnectorProfile P)> store,
        string path, byte[] bytes, Func<byte[], SecondSkinWriter.ConnectorProfile?> read)
    {
        if (store.TryGetValue(path, out var e))
        {
            if (ReferenceEquals(e.Src, bytes)) return e.P;
            ulong h = Hash(bytes);
            if (h == e.Hash)
            {
                // Same content through a new array: adopt it so the reference check wins next time.
                store[path] = (bytes, h, e.P);
                return e.P;
            }
        }

        var profile = read(bytes);
        if (profile == null) return null;
        store[path] = (bytes, Hash(bytes), profile);
        return profile;
    }

    /// <summary>
    /// Write only when the bytes differ, atomically (temp file and move), since a live redirect may point at the file.
    /// Internal because <see cref="FaceUvDoublingService"/> publishes under the same rules.
    /// </summary>
    internal static bool WriteIfChanged(string path, byte[] data)
    {
        try
        {
            if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(data))
                return false;
        }
        catch { /* unreadable — fall through and rewrite */ }

        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(tmp, data); }
        catch (Exception ex)
        {
            try { File.Delete(tmp); } catch { }
            if (OutputWriteException.IsTransient(ex)) throw new OutputWriteException(path, ex);
            throw;
        }
        // The game may hold the old file open mid-load: retried, then thrown as an OutputWriteException (#91), which is
        // what counts the layer as dropped for the retry composite. The temp never stays behind.
        TextureLoader.MoveIntoPlace(tmp, path);
        return true;
    }

    /// <summary>
    /// Source stamp of each pack file last copied, for <see cref="CopyPackFile(string,string)"/>. Generated shell
    /// textures no longer use it: they are content-addressed, so an existing file is the same bytes. Concurrent because
    /// content units republish while shell layers bake in parallel.
    /// </summary>
    private readonly ConcurrentDictionary<string, ulong> _texHashes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Copy a pack file into the output, doing nothing when the same source is already there (memoised on a source
    /// stamp, not by reading both files). Returns true when the bytes on disk changed.
    /// The destination is content-addressed by the caller (<see cref="PackCopyStamp"/>), so the memo only saves a
    /// re-read within a session. An unstat-able source falls through to the copy.
    /// </summary>
    private bool CopyPackFile(string srcDisk, string dstDisk)
        => CopyPackFile(_texHashes, srcDisk, dstDisk);

    /// <summary>The body of <see cref="CopyPackFile(string,string)"/> with its memo passed in, for testing.</summary>
    internal static bool CopyPackFile(IDictionary<string, ulong> memo, string srcDisk, string dstDisk)
    {
        ulong? stamp = null;
        try
        {
            var info = new FileInfo(srcDisk);
            if (info.Exists) stamp = StampHash(srcDisk, info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch { /* unreadable — fall through and copy, which reports properly */ }

        if (stamp is { } s && memo.TryGetValue(dstDisk, out var prev) && prev == s && File.Exists(dstDisk))
            return false;

        var wrote = WriteIfChanged(dstDisk, File.ReadAllBytes(srcDisk));
        // Recorded only once the copy is through, or a failed copy would be skipped next time.
        if (stamp is { } ok) memo[dstDisk] = ok;
        return wrote;
    }

    /// <summary>
    /// Where a smoothed body is published: content-addressed, because the game caches models by resolved path.
    /// </summary>
    internal static string SmoothedBodyPath(string modelsDir, string gamePath, byte[] content)
        => Path.Combine(modelsDir,
                        $"smoothed_{CompositorService.SanitizeName(gamePath)}_{Hash(content):x16}.mdl");

    private static ulong StampHash(string src, long ticks, long length)
    {
        ulong h = 14695981039346656037;   // FNV-1a, as Hash
        foreach (var c in src) { h ^= char.ToLowerInvariant(c); h *= 1099511628211; }
        h ^= (ulong)ticks;  h *= 1099511628211;
        h ^= (ulong)length; h *= 1099511628211;
        return h ^ 0x5350414D_5354414Dul;   // "STAMP" salt
    }

    // Layer count last warned about as over the host's material budget, so the notice prints once per change.
    // -1 = not over budget.
    private int _lastOverBudgetLayers = -1;

    // Content pieces last warned about as unplaceable, printed once per change. -1 = everything fits.
    private int _lastUnhostedContent = -1;

    // The item effects the last build published (host, variant, id, file), so a change forces the redraw an IMC entry
    // needs to take effect, and only a change. Empty = none.
    private string _lastEffectKey = string.Empty;

    // The mods whose effect was last reported in chat as not shown, printed once per change. Null = none dropped.
    private string? _lastEffectDrops;

    /// <summary>
    /// Mod directory → why none of that pack's content pieces can be worn by this character, as the panel shows it.
    /// Instance state because <see cref="Build"/> returns null when no host took anything. Swapped in as one reference.
    /// </summary>
    public volatile IReadOnlyDictionary<string, string> UnwearableContent =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // Surfaces last warned about as unhostable, joined, keyed on the set rather than a count. Null = none.
    private string? _lastUnhostedSurfaces;

    /// <summary>Surfaces last reported as not drawn at all, joined, printed once per change. Null = none.
    /// Only a composite that could see the character writes here, so a mid-redraw composite cannot re-arm it.</summary>
    private string? _lastUnresolvedSurfaces;

    /// <summary>Carrier slots last reported as belonging to another mod, joined, so the notice prints once
    /// per changed situation. Null = none currently claimed.</summary>
    private string? _lastClaimedCarriers;

    /// <summary>
    /// Say once, in chat, that a mod is on an Emperor's New accessory Proteus would have used, and that Proteus left
    /// it alone; otherwise the user's content vanishes with nothing pointing at the fix.
    /// </summary>
    private void NotifyCarriersClaimed(IReadOnlyList<(HostAccessory Host, string By)> claimed)
    {
        // The mod FOLDER, not the file inside it: that is what the user sees in Penumbra.
        string Owner(string disk)
        {
            var root = penumbra.GetModDirectory();
            try
            {
                if (root != null)
                {
                    var rel = Path.GetRelativePath(root, disk);
                    if (!rel.StartsWith("..", StringComparison.Ordinal))
                        return rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                }
            }
            catch { /* fall through to the file name */ }
            return Path.GetFileName(disk);
        }

        var owners = claimed.Select(c => Owner(c.By)).Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var slots  = claimed.Select(c => c.Host.Slot).Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var key = string.Join("|", owners) + "#" + string.Join("|", slots);
        if (string.Equals(_lastClaimedCarriers, key, StringComparison.Ordinal)) return;
        _lastClaimedCarriers = key;

        var msg = string.Format(ProteusLoc.Localize("Chat.CarrierClaimed.Fmt",
            "[Proteus] \"{0}\" puts its own model on an Emperor's New accessory ({1}), so Proteus left that "
          + "slot alone rather than replacing it. Free a different ring or bracelet slot if you want Proteus "
          + "to have one to build on."), string.Join("\", \"", owners), string.Join(", ", slots));
        _ = Plugin.Framework.RunOnFrameworkThread(
            () => Plugin.ChatGui.Print(new SeStringBuilder().AddUiForeground(msg, 25).Build()));
    }

    /// <summary>Content hash for a published file's name. Every publisher must hash the same way (see
    /// <see cref="SmoothedBodyPath"/>).</summary>
    internal static ulong Hash(byte[] data)
    {
        ulong h = 14695981039346656037;   // FNV-1a
        foreach (var b in data) { h ^= b; h *= 1099511628211; }
        return h;
    }

    /// <summary>
    /// Content hash for a buffer: change detection, and the hash shell output is named by
    /// (<see cref="ShellOutputNames.ContentHash"/>). Chunked and parallel; the chunk size, not the thread count, decides
    /// the answer, so it is stable across runs. Changing the algorithm renames every shell file once (harmless: the old
    /// ones are pruned).
    /// </summary>
    internal static ulong SlotHash(byte[] data)
    {
        const int Chunk = 4 << 20;
        const ulong P1 = 0x9E3779B185EBCA87ul, P2 = 0xC2B2AE3D27D4EB4Ful, P3 = 0x165667B19E3779F9ul;
        int chunks = Math.Max(1, (data.Length + Chunk - 1) / Chunk);
        var parts = new ulong[chunks];
        Parallel.For(0, chunks, c =>
        {
            int from = c * Chunk, len = Math.Min(Chunk, data.Length - from);
            var span = data.AsSpan(from, Math.Max(0, len));
            ulong h = P3 ^ (ulong)c;
            var words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(span);
            foreach (var w in words)
                h = System.Numerics.BitOperations.RotateLeft(h ^ (w * P2), 31) * P1;
            for (int i = words.Length * 8; i < span.Length; i++)
                h = System.Numerics.BitOperations.RotateLeft(h ^ (span[i] * P3), 11) * P1;
            parts[c] = h;
        });
        ulong acc = (ulong)data.Length * P1;
        foreach (var p in parts)
        {
            acc ^= p;
            acc = System.Numerics.BitOperations.RotateLeft(acc, 27) * P1 + P2;
        }
        acc ^= acc >> 33; acc *= P2; acc ^= acc >> 29;
        return acc;
    }

    /// <summary>The colour-table index slot, whose texels name rows rather than carrying colour.</summary>
    private static bool IsIndexSlot(string slot) => string.Equals(slot, "id", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// How each index texture is published, keyed by the content hash of the buffer handed in. The verdict is needed on
    /// every composite (it goes into the skip-check hash, which is read before the write is skipped), but the trial
    /// encodes behind it are worth running only once per distinct index texture. The snapped BUFFER is not cached — it
    /// is the size of the texture, and it is only needed on the composites that actually write.
    /// </summary>
    private readonly ConcurrentDictionary<ulong, TextureLoader.IndexPlan> _indexPlans = new();

    /// <summary>
    /// How an index texture is published: BC5 when a trial encode decodes back to the same row pair and sub-row side
    /// for every texel, BC5 over a snapped buffer when that is what it takes (see
    /// <see cref="TextureLoader.SnapIndexForBc5"/>), uncompressed when neither holds. BC5 is the vanilla index format
    /// and quarters the file — which matters most for the sync plugins, whose own "compress uncompressed textures" pass
    /// would otherwise make the same conversion unchecked, and who count what they transfer against a VRAM budget.
    /// The plan is decided here and reported once. <paramref name="snapped"/> comes back non-null only on the pass
    /// that computed it — a memo hit carries the verdict, not the buffer, which would be the size of the texture.
    /// A caller that still has to write then snaps for itself, which only happens when the output went missing.
    /// </summary>
    private TextureLoader.IndexPlan IndexPlanFor(
        ulong content, byte[] data, int w, int h, string label, out byte[]? snapped)
    {
        snapped = null;
        if (_indexPlans.TryGetValue(content, out var cached)) return cached;

        var decided = textureLoader.PlanIndexBc5(data, w, h);
        _indexPlans[content] = decided.Plan;
        snapped = decided.Snapped;

        // A log label: the file name, or the shell slot before its content-addressed name exists.
        var name = Path.GetFileName(label);
        switch (decided.Plan)
        {
            case TextureLoader.IndexPlan.Bc5:
                log.Debug("[Proteus] index BC5: {0} verified lossless for row selection", name);
                break;
            case TextureLoader.IndexPlan.Bc5AfterSnap:
                log.Information("[Proteus] index BC5: {0} snapped {1} texel(s) ({2} to another row) so its blocks "
                              + "encode exactly", name, decided.SnappedTexels, decided.SnappedRows);
                break;
            default:
                log.Information("[Proteus] index BC5: {0} still moves {1} texel(s) to another colour-table row "
                              + "after snapping — writing it uncompressed", name, decided.Flipped);
                break;
        }

        return decided.Plan;
    }

    /// <summary>
    /// Republish one of a content pack's own textures RE-ENCODED, for art the author shipped uncompressed. Index art
    /// goes through the same verified BC5 path as our own (row selection has to survive, and an author's index is no
    /// different from ours in that respect); every other slot takes BC7, as our own do.
    /// <para/>
    /// Returns null when the file cannot be converted — undecodable, or an index that fails the trial — and the caller
    /// then republishes the author's bytes unchanged. Otherwise whether the output on disk changed.
    /// Named by the SOURCE file's stamp (<see cref="PackCopyStamp"/>) with its own marker, so toggling compression
    /// publishes a different file rather than reusing a byte copy, and an unchanged source is never read again.
    /// <paramref name="dstDisk"/> is the published file (<paramref name="dstStemPath"/> plus the stamp).
    /// </summary>
    internal bool? RepublishCompressed(bool isIndex, string srcFile, string dstStemPath, out string dstDisk)
    {
        dstDisk = "";
        try
        {
            if (!File.Exists(srcFile)) return null;
        }
        catch { return null; }
        // Re-encoded here, so the encoder in use is part of the name (PackCopyStamp adds the writer version).
        dstDisk = ShellOutputNames.PackCopy(dstStemPath, PackCopyStamp(srcFile,
            PackCopyReencoded ^ ShellOutputNames.EncoderSalt(TextureLoader.NativeEncoderAvailable)));
        if (File.Exists(dstDisk)) return false;

        if (textureLoader.LoadTexAsRgba(srcFile) is not { } decoded) return null;
        var (rgba, w, h) = decoded;

        var encoding = TexEncoding.Bc7;
        if (isIndex)
        {
            var plan = IndexPlanFor(SlotHash(rgba), rgba, w, h, dstDisk, out var snapped);
            // An index that cannot survive the trial stays exactly as the author wrote it: a wrong row is worse than
            // a big file, and re-encoding it ourselves would only move the damage from their machine to ours.
            if (plan == TextureLoader.IndexPlan.Uncompressed) return null;
            if (plan == TextureLoader.IndexPlan.Bc5AfterSnap)
                rgba = snapped ?? TextureLoader.SnapIndexForBc5(rgba, w, h, out _, out _);
            encoding = TexEncoding.Bc5;
        }

        if (!textureLoader.WriteTex(rgba, w, h, dstDisk, encoding))
        {
            log.Warning("[Proteus] content: could not re-encode {0} — republishing the author's bytes",
                        Path.GetFileName(srcFile));
            return null;
        }

        log.Debug("[Proteus] content: re-encoded {0} as {1}", Path.GetFileName(srcFile), encoding);
        return true;
    }

    // Route markers folded into a pack copy's stamp: the same source published by a different route is a different file.
    internal const ulong PackCopyBytes = 0x4259544553_000001ul;
    internal const ulong PackCopySidecar = 0x5349444543_000002ul;
    internal const ulong PackCopyReencoded = 0x9E3779B97F4A7C15ul;

    /// <summary>
    /// The stamp a republished pack texture is named by: the copied file's path, write time and length (stat only, so
    /// an unchanged source is never re-read), XOR the route <paramref name="marker"/> and the texture writer version
    /// (<see cref="ShellOutputNames.TextureWriterVersion"/>). A file that cannot be stat'ed gets the markers alone; its
    /// copy then fails and reports properly.
    /// </summary>
    internal static ulong PackCopyStamp(string file, ulong marker)
    {
        marker ^= ShellOutputNames.TextureWriterSalt(compressing: false, nativeEncoder: false);
        try
        {
            var info = new FileInfo(file);
            if (info.Exists) return StampHash(file, info.LastWriteTimeUtc.Ticks, info.Length) ^ marker;
        }
        catch { /* fall through */ }
        return marker;
    }

    /// <summary>
    /// Whether a texture path names an index map. Deliberately the SAME token set a sync plugin's own classifier
    /// uses (<c>_id.</c>, <c>_id_</c>, <c>_idx</c>, <c>_index</c>, <c>index_</c>), so anything one of them would
    /// re-encode as an index goes through our verified path instead of taking an unchecked BC7.
    /// </summary>
    private static readonly string[] IndexPathTokens = ["_id.", "_id_", "_idx", "_index", "index_"];

    internal static bool IsIndexTexturePath(string path)
    {
        var leaf = Path.GetFileName(path.Replace('\\', '/'));
        if (string.IsNullOrEmpty(leaf)) return false;
        foreach (var token in IndexPathTokens)
            if (leaf.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>
    /// Republish <paramref name="srcDisk"/> under <paramref name="dstStemPath"/> (a path without extension), re-encoded
    /// when we are compressing and the author left it in a format a viewer's sync client would convert on their
    /// machine. Falls back to copying the bytes. <paramref name="dstDisk"/> is the published file, named by the copied
    /// file's stamp and route (<see cref="PackCopyStamp"/>), so a changed source never reuses a name the game may still
    /// hold. Returns whether a file was written. The one door every pack texture goes through.
    /// </summary>
    internal bool RepublishPackTexture(string? modRoot, string texGamePath, string srcDisk, string dstStemPath,
                                       out string dstDisk)
    {
        if (config.EnableCompression && textureLoader.CompressionAffordable()
         && TextureLoader.IsSyncRecompressible(srcDisk))
        {
            var isIndex = IsIndexTexturePath(texGamePath);

            // The sidecar copy first: built at import, and built here when it is missing — which is the check on
            // composition for a pack imported before compression was on, or one whose art has changed since.
            if (PackTextureCompressionCache.TryEnsure(modRoot, srcDisk, isIndex, textureLoader, log, out var cached))
            {
                dstDisk = ShellOutputNames.PackCopy(dstStemPath, PackCopyStamp(cached, PackCopySidecar));
                return !File.Exists(dstDisk) && CopyPackFile(cached, dstDisk);
            }

            // No sidecar to keep it in (a pack with no mod root): convert straight into the output instead.
            if (RepublishCompressed(isIndex, srcDisk, dstStemPath, out var converted) is { } wrote)
            {
                dstDisk = converted;
                return wrote;
            }
        }

        dstDisk = ShellOutputNames.PackCopy(dstStemPath, PackCopyStamp(srcDisk, PackCopyBytes));
        // The name is the source's stamp: an existing file is this source already copied (placed whole, temp then move).
        return !File.Exists(dstDisk) && CopyPackFile(srcDisk, dstDisk);
    }

    /// <summary>True when the blue channel (byte 2 of each RGBA quad) is 255 across the whole buffer — i.e.
    /// the normal carries no transparency gate, so BC5 (which drops blue) is lossless for it.</summary>
    private static bool IsBlueAllWhite(byte[] rgba)
    {
        for (int i = 2; i < rgba.Length; i += 4)
            if (rgba[i] != 255) return false;
        return true;
    }

    /// <summary>The mirrored vanilla layout, compared the way every other body-type string in here is.</summary>
    private static bool IsGen2(string? uv) => string.Equals(uv, "gen2", StringComparison.OrdinalIgnoreCase);

    /// <summary>The men's layout a part's skin is drawn in on a man (see <see cref="UVRemapService.LayoutOfPartMaterial"/>), or null.</summary>
    internal static string? PartMenLayout(byte[] model)
    {
        try
        {
            return SecondSkinWriter.DrawnMaterialNames(model)
                .Where(n => SecondSkinWriter.SkinMaterialBodyType(n) != null)
                .Select(n => UVRemapService.LayoutOfPartMaterial(n, wearerIsMan: true))
                .FirstOrDefault();
        }
        catch { return null; }
    }

    internal static string? SkinBodyType(byte[] model)
    {
        try
        {
            // DRAWN materials, not declared ones: an emptied mesh still bound to _a.mtrl must not make a bibo part read as vanilla.
            return SecondSkinWriter.DrawnMaterialNames(model)
                .Select(SecondSkinWriter.SkinMaterialBodyType)
                .FirstOrDefault(t => t != null);
        }
        catch { return null; }
    }

    /// <summary>
    /// The source type a body layer's art is remapped from. A woman's art on a man's shell left in his own space is
    /// carried into his layout as ART (a <see cref="UVRemapService.MensKey"/>), the shell's vertices untouched, so his
    /// own layers on the same shell see it exactly as today; every other layer has today's type.
    /// </summary>
    /// <param name="menOwnSpace">The shell's space when the man's layout was read; a surface since moved out of it (an
    /// un-mirror into a woman's asymmetric art's space) takes no men's route.</param>
    internal static string? BodyLayerSource(OverlayDescriptor d, string? menLayout, bool menUnmirror, string? surfaceUv,
                                            string? menOwnSpace, Func<OverlayDescriptor, MensRoute?> routeOf)
    {
        var legacy = d.SourceBodyType ?? InferOverlayBodyType(d);
        if (!menUnmirror && menLayout != null && menOwnSpace != null
            && string.Equals(surfaceUv, menOwnSpace, StringComparison.OrdinalIgnoreCase)
            && routeOf(d) is { } route)
            return UVRemapService.MensKey(route, legacy);
        return legacy;
    }

    /// <summary>
    /// The men's layout and the space it was read in, once the shell has (or has not) been un-mirrored: kept when nothing
    /// was un-mirrored or the men's maps did it, dropped when the shell was un-mirrored the women's way (a layer of his own
    /// is on it) — the shell has then left his layout, and no woman's layer may be carried into it.
    /// </summary>
    internal static (string? Layout, string? OwnSpace) MenAfterUnmirror(string? menLayout, string? spaceBefore, bool unmirror,
                                                                        bool menUnmirror)
        => menLayout == null || (unmirror && !menUnmirror) ? (null, null) : (menLayout, spaceBefore);

    /// <summary>
    /// The space a man's vanilla parts are un-mirrored into for a woman's asymmetric art — only when EVERY body layer of
    /// the shell is a woman's art taking a men's route (vertices are the whole shell's, and a man's own layer must see
    /// them as today) — or null.
    /// </summary>
    internal static string? MenUnmirrorInto(IReadOnlyList<OverlayDescriptor> bodyLayers, Func<OverlayDescriptor, MensRoute?> routeOf)
    {
        if (bodyLayers.Count == 0 || !bodyLayers.All(d => routeOf(d) != null)) return null;
        var asym = bodyLayers.FirstOrDefault(d => d.AsymmetricArt == true);
        return asym != null ? routeOf(asym)?.Src : null;
    }

    /// <summary>The source layout the shell reads off a layer: declared, else the one layout all its paths agree on.</summary>
    internal static string? ShellLegacySourceOf(OverlayDescriptor d) => d.SourceBodyType ?? InferOverlayBodyType(d);

    private static string? InferOverlayBodyType(OverlayDescriptor d)
    {
        string? found = null;
        foreach (var p in d.MaterialGamePaths)
        {
            var t = UVRemapService.InferBodyType(p);
            if (t == null) continue;
            if (found == null) found = t;
            else if (!string.Equals(found, t, StringComparison.OrdinalIgnoreCase)) return null;   // mixed
        }
        return found;
    }

    /// <summary>
    /// Load an overlay image and remap it into the body's UV space (the shell inherits the body's UVs).
    /// Mirrors CompositorService.RemapIfNeeded; keep them in step.
    /// </summary>
    private byte[]? LoadRemapped(string? rel, string sidecarRoot, string? srcType, string? dstType, int w, int h,
                                 ResampleFilter filter = ResampleFilter.Auto)
    {
        if (rel == null) return null;
        // Extension tolerance is handled in TextureLoader.LoadPngAsRgba, so skin and gear resolve identically.
        var path = Path.Combine(sidecarRoot, rel);
        return RemapPath(path, srcType, dstType, w, h, filter);
    }

    /// <summary>
    /// Remapped buffers for the composite in flight, keyed by every input the result depends on. Cleared at each
    /// build's start and when the last overlapping build leaves (<see cref="Build"/>'s scope), so a build's buffers
    /// never outlive it. Consumers clone before mutating. Concurrent because builds overlap on this instance.
    /// RemapPath/LoadRemapped must only be called inside Build's scope; an out-of-scope caller would leave entries
    /// behind (AC-cache-memory-8).
    /// </summary>
    // The filter is part of the key: an index map and a mask can be the same file.
    private readonly BuildScopedMemo<(string Path, string? Src, string? Dst, int W, int H, ResampleFilter F), byte[]?> remapCache = new();

    /// <summary>Men's routes this build found unavailable and said so; logged once per build each. Cleared with <see cref="remapCache"/>.</summary>
    private readonly ConcurrentDictionary<MensRoute, byte> mensRoutesLogged = new();

    private byte[]? RemapPath(string path, string? srcType, string? dstType, int w, int h,
                              ResampleFilter filter = ResampleFilter.Auto)
    {
        var png = textureLoader.LoadPngAsRgba(path, w, h, filter);
        if (png == null || srcType == null || dstType == null) return png;
        if (string.Equals(srcType, dstType, StringComparison.OrdinalIgnoreCase)) return png;

        // Only the remapping path is memoized; the returns above are already cached by the decoder.
        var key = (path, srcType, dstType, w, h, filter);
        if (remapCache.TryGetValue(key, out var hit)) return hit;
        var result = RemapPathCore(path, png, srcType, dstType, w, h, filter);
        remapCache[key] = result;
        return result;
    }

    private byte[]? RemapPathCore(string path, byte[] png, string srcType, string dstType, int w, int h,
                                  ResampleFilter filter = ResampleFilter.Auto)
    {
        // A woman's layer on a man's shell (ShellSetBuild.UvFor): through the bibo↔TBSE maps, or — a map that would not
        // load — on today's path with the type it would have had.
        if (UVRemapService.ParseMensKey(srcType) is { } men)
        {
            var sheetSrc = textureLoader.LoadPngAsRgba(path, 4096, 4096, filter);
            if (sheetSrc != null && uvRemap.ConvertSheet(sheetSrc, 4096, 4096, men.Route.Src, men.Route.Dst) is { } sheet)
                return TextureLoader.Resample(sheet.Rgba, sheet.W, sheet.H, w, h, filter);
            // Only a map that failed says anything about the route; an overlay that would not decode does not.
            if (sheetSrc != null)
            {
                uvRemap.MarkRouteMissing(men.Route);
                if (mensRoutesLogged.TryAdd(men.Route, 0))
                    log.Information("[Proteus] men's route {0}→{1} unavailable ({2}); drawn in the old layout this once, "
                                  + "held until the maps load",
                        men.Route.Src, men.Route.Dst, UVRemapService.MapFilesOf(men.Route));
            }
            if (men.Legacy == null || string.Equals(men.Legacy, dstType, StringComparison.OrdinalIgnoreCase)) return png;
            srcType = men.Legacy;
        }

        // Bring a 4096² intermediate back to (w, h) with the caller's filter, so index maps are never interpolated.
        byte[] ToTarget(byte[] src, int sw, int sh)
            => TextureLoader.Resample(src, sw, sh, w, h, filter);

        // Any source -> gen2 (vanilla): vanilla UV is the RIGHT HALF of bibo UV space, so convert to
        // bibo first (via transfer map when needed), crop, then resize.
        if (string.Equals(dstType, "gen2", StringComparison.OrdinalIgnoreCase))
        {
            var native = textureLoader.LoadPngAsRgba(path, 4096, 4096, filter);
            if (native == null) return png;
            byte[] biboSpace;
            if (string.Equals(srcType, "bibo", StringComparison.OrdinalIgnoreCase))
            {
                biboSpace = native;
            }
            else
            {
                var converted = uvRemap.Remap(native, 4096, 4096, srcType, "bibo");
                if (ReferenceEquals(converted, native)) return png;   // no transfer map — leave it alone
                biboSpace = converted;
            }
            var rightHalf = UVRemapService.CropRightHalf(biboSpace, 4096, 4096);
            return ToTarget(rightHalf, 2048, 4096);
        }

        // gen2 -> an asymmetric space: the inverse of the crop above. Vanilla art describes both sides with one layout,
        // so it is spread over both halves; uvRemap.Remap has no gen2_to_* map.
        if (UVRemapService.DoubledSpaceOf(srcType) is { } srcDoubled)
        {
            // Landing in the doubled space itself needs no transfer map, so it runs straight at the requested size.
            if (string.Equals(dstType, srcDoubled, StringComparison.OrdinalIgnoreCase))
                return UVRemapService.ExpandMirrored(png, w, h, w, h);

            var expanded = UVRemapService.ExpandMirrored(png, w, h, 4096, 4096);
            var moved = uvRemap.Remap(expanded, 4096, 4096, srcDoubled, dstType);
            if (ReferenceEquals(moved, expanded)) return png;   // no transfer map — leave it alone
            return ToTarget(moved, 4096, 4096);
        }

        // Transfer maps operate at 4096x4096: remap at full res, then resize (a no-op at the cap).
        if (w != 4096 || h != 4096)
        {
            var native4k = textureLoader.LoadPngAsRgba(path, 4096, 4096, filter);
            if (native4k == null) return png;
            var remapped = uvRemap.Remap(native4k, 4096, 4096, srcType, dstType);
            if (ReferenceEquals(remapped, native4k)) return png;
            return ToTarget(remapped, 4096, 4096);
        }
        return uvRemap.Remap(png, w, h, srcType, dstType);
    }

    // ── Build instrumentation ──────────────────────────────────────────────────────────────────────────
    // Where the shell build's time goes. Reset at the top of Build and read back by the compositor.
    private readonly PhaseCounter statsCoverage       = new();   // coverage + sibling relief pre-pass
    private readonly PhaseCounter statsLayerTextures  = new();   // per layer: WriteTextures
    private readonly PhaseCounter statsLayerMaterial  = new();   // per layer: material build + write
    private readonly PhaseCounter statsBodySmooth     = new();   // body relax republish
    private readonly PhaseCounter statsWriter         = new();   // per host: SecondSkinWriter.Build
    private readonly PhaseCounter statsDump           = new();   // per host: the opt-in shell dumps
    private readonly PhaseCounter statsModelWrite     = new();   // per host: write + read-back
    private readonly PhaseCounter statsDeferredNormals = new();
    private readonly SecondSkinWriter.BuildTimings writerTimings = new();
    private readonly PhaseCounter statsWriterReused = new();   // hosts whose shell came from _shellMemo

    // ── Built shell memo ───────────────────────────────────────────────────────────────────────────────
    // The last shell built per host index, with the key of everything it was built from, so a colour edit does not
    // re-run the writer. Keyed by host index because that names the file; the key includes every layer's material name.
    // A build with row-matcap companions keeps their footprints too, so a reused shell still says where to cut.
    private readonly Dictionary<int, (string Key, byte[] Shell, SecondSkinWriter.Stats Stats, SecondSkinWriter.MatcapReport? Matcap)> _shellMemo = new();

    /// <summary>The first line of two <see cref="ShellGeometryKey"/>s that differs, old and new, each cut short.</summary>
    internal static string FirstKeyDifference(string was, string now)
    {
        var a = was.Split('\n');
        var b = now.Split('\n');
        static string Cut(string s) => s.Length <= 200 ? s : s[..200] + "…";
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var la = i < a.Length ? a[i] : "(none)";
            var lb = i < b.Length ? b[i] : "(none)";
            if (!string.Equals(la, lb, StringComparison.Ordinal))
                return $"line {i}: was [{Cut(la)}] now [{Cut(lb)}]";
        }
        return "keys identical";
    }

    /// <summary>
    /// Everything <see cref="SecondSkinWriter.Build"/> reads, as one comparable string, or null when some input cannot
    /// be described (in which case the build is not cached). Authored caps are omitted: they load once per session.
    /// </summary>
    internal static string? ShellGeometryKey(IReadOnlyList<SecondSkinWriter.SourceSpec> sources,
                                             IReadOnlyList<SecondSkinLayer> layers, byte[]? baseModel)
    {
        var sb = new System.Text.StringBuilder();
        static string Set(IEnumerable<string>? s)
            => s == null ? "-" : string.Join(",", s.OrderBy(x => x, StringComparer.Ordinal));
        static string Bytes(byte[]? b) => b == null ? "-" : $"{b.Length}:{SlotHash(b):x16}";

        sb.Append("base=").Append(Bytes(baseModel)).Append('\n');
        foreach (var s in sources)
        {
            if (s.DelegateKey == null) return null;
            // The key must agree with the delegates actually present, in both directions, or trust neither.
            bool keyHasKeep = !s.DelegateKey.StartsWith("keep:-|", StringComparison.Ordinal);
            bool keyHasUv   = !s.DelegateKey.EndsWith("|uv:-", StringComparison.Ordinal);
            if (keyHasKeep != (s.KeepMaterial != null) || keyHasUv != (s.UvConv != null)) return null;
            sb.Append("src=").Append(Bytes(s.Model)).Append('|').Append(s.DelegateKey)
              .Append("|shapes=").Append(Set(s.EnabledShapes)).Append("|hidden=").Append(Set(s.HiddenAttributes))
              .Append("|drop=").Append(s.DropConnectors).Append("|unmirror=").Append(s.UnmirrorSides)
              .Append("|nails=").Append(s.CoverNails)
              .Append("|profile=").Append(s.Profile != null).Append('\n');
            // A profile is not an extra input: it is derived from the model bytes already in the key.
        }
        foreach (var l in layers)
        {
            if (l.Geometry.Count > 0) return null;
            sb.Append("layer=").Append(l.MaterialName)
              .Append("|cov=").Append(l.CoverageWidth).Append('x').Append(l.CoverageHeight).Append(':').Append(Bytes(l.Coverage))
              .Append("|cap=").Append(l.ToeCapWidth).Append('x').Append(l.ToeCapHeight).Append(':').Append(Bytes(l.ToeCap))
              .Append("|capS=").Append(l.ToeCapStrength.ToString("R"))
              .Append("|reinforce=").Append(l.ToeReinforceSize)
              .Append("|bust=").Append(l.BustBridgeStrength.ToString("R"))
              .Append("|nipple=").Append(l.NippleSmoothStrength.ToString("R"))
              .Append("|cleft=").Append(l.CleftBridgeStrength.ToString("R"))
              .Append("|navel=").Append(l.NavelBridgeStrength.ToString("R"))
              .Append("|fold=").Append(l.FoldSmoothStrength.ToString("R"))
              .Append("|push=").Append(l.PushScale.ToString("R"));
            // A row-matcap companion (plan overlay-row-matcap): the shell it lies beneath and the masks it is judged by.
            // Only on a companion, so a look without one keys exactly as before.
            if (l.MatcapFor != null)
                sb.Append("|mcapFor=").Append(l.MatcapFor)
                  .Append("|mcapRow=").Append(l.MatcapRow?.Size ?? 0).Append(':').Append((l.MatcapRow?.Hash() ?? 0).ToString("x16"))
                  .Append("|mcapSee=").Append((l.MatcapSeeThrough?.Hash() ?? 0).ToString("x16"))
                  .Append("|mcapToe=").Append((l.MatcapToeRegion?.Hash() ?? 0).ToString("x16"));
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// How strongly a mod's geometry tick applies: 0 unless ticked, else its authored strength clamped to 0–1, full
    /// when it has none. The one reading of every <c>…Bridge</c>/<c>Smooth…</c> pair in the sidecar.
    /// </summary>
    internal static float GeometryStrength(bool? on, float? strength)
        => on == true ? Math.Clamp(strength ?? 1f, 0f, 1f) : 0f;

    /// <summary>
    /// A geometry pass's strength on one shell: the mod's, from <paramref name="byMod"/>, and only on a body surface —
    /// a face or a tail has none of the bones any pass is seeded from.
    /// </summary>
    internal static float SurfaceStrength(bool isBody, IReadOnlyDictionary<string, float> byMod, string modDirectory)
        => isBody && byMod.TryGetValue(modDirectory, out var s) ? s : 0f;

    private void ResetBuildStats()
    {
        statsCoverage.Reset(); statsLayerTextures.Reset(); statsLayerMaterial.Reset(); statsBodySmooth.Reset();
        statsWriter.Reset(); statsDump.Reset(); statsModelWrite.Reset(); statsDeferredNormals.Reset();
        statsWriterReused.Reset();
        statsMatcapMasks.Reset(); statsMatcapBake.Reset(); statsMatcapCut.Reset(); statsMatcapRebuild.Reset();
        writerTimings.Reset();
    }

    /// <summary>
    /// "coverage 0/6 | textures 3150/7 | …" for the last <see cref="Build"/>. "rest" is the total less everything measured.
    /// </summary>
    internal string DescribeBuildStats(double totalMs)
    {
        double measured = statsCoverage.Ms + statsLayerTextures.Ms + statsLayerMaterial.Ms + statsBodySmooth.Ms
                        + statsWriter.Ms + statsDump.Ms + statsModelWrite.Ms + statsDeferredNormals.Ms;
        static string C(PhaseCounter c) => $"{c.Ms:F0}/{c.Calls}";
        return $"coverage {C(statsCoverage)} | textures {C(statsLayerTextures)} | material {C(statsLayerMaterial)} | "
             + $"body smooth {C(statsBodySmooth)} | writer {C(statsWriter)}, {statsWriterReused.Calls} reused "
             + $"[{writerTimings.Describe()}] | "
             + $"dump {C(statsDump)} | model write {C(statsModelWrite)} | deferred normals {C(statsDeferredNormals)} | "
             + (statsMatcapMasks.Calls + statsMatcapBake.Calls + statsMatcapRebuild.Calls > 0
                 ? $"row matcap masks {C(statsMatcapMasks)}, bake {C(statsMatcapBake)}, cut {C(statsMatcapCut)}, rebuild {C(statsMatcapRebuild)} | "
                 : "")
             + $"rest {Math.Max(0, totalMs - measured):F0}";
    }

    internal Result? Build(
        string charCode,
        IReadOnlyList<(OverlayEntry Entry, ResolvedOverlay Overlay)> gearOverlays,
        string outputRoot,
        string? bodyType,
        string? effectsFolder,
        // Output files that could not be put in place (#91), and the hosts whose layer or model that dropped: handed back
        // on every return path, so the compositor's retry latch never mistakes a dropped layer for a published one.
        out ShellWriteFailures writes,
        IReadOnlyDictionary<string, string>? equippedPartModels = null,
        IReadOnlyDictionary<string, string>? equippedAccessories = null,
        Func<string, bool>? gen2Allowed = null,
        int? invisibleGlassesSet = null,
        IReadOnlyList<string>? metModels = null,
        // Shape keys the game has enabled per body-model stem (see BodyShapeReader), baked into the shell.
        IReadOnlyDictionary<string, HashSet<string>>? enabledBodyShapes = null,
        // Mods carrying a dedicated top mask shell (OverlayDescriptor.IsMaskShell); their other shells must not merge the masks.
        IReadOnlySet<string>? maskShellMods = null,
        // The bare-body e0000 models the game is drawing, per slot (DrawnModelPaths.BareBodyModelsFromModels). Null/absent slots fall back to the model code.
        IReadOnlyDictionary<string, string>? bareBodyModels = null,
        // The character's real race code, off a drawn chara/human model; null falls back to charCode (the shared body code).
        string? drawnRaceCode = null,
        // The .mtrl game paths the character is drawing, read for the material variant folder a host loads under (see VariantFolderFor).
        IReadOnlySet<string>? activeMaterials = null,
        // The Emperor's New carriers' material variants, off their sheets (see HostAccessory.KnownVariant).
        int? emperorRingVariant = null,
        int? invisibleGlassesVariant = null,
        // The character's own face/hair/tail/ear models from the live walk; the only source of non-body geometry.
        IReadOnlyList<string>? humanPartModels = null,
        // Imported content geometry this composite, appended verbatim; allocated to hosts after the gear shells.
        IReadOnlyList<(OverlayEntry Entry, ResolvedContent Content)>? contentLayers = null,
        // Every mod in the look, not just those contributing a shell (a toe cap belongs to the foot).
        IReadOnlyList<OverlayEntry>? allEntries = null,
        // Pristine bytes of human part models Proteus republished this composite (faces rewritten by FaceUvDoublingService).
        IReadOnlyDictionary<string, byte[]>? pristineHumanModels = null,
        // The sheet size to bake at, as already chosen by the caller's prefetch; null recomputes.
        int? shellTexSize = null,
        // The item variant of every drawn gear slot, for the material folder of a worn host not yet in activeMaterials (see VariantFolderFor).
        IReadOnlyList<Interop.EquippedSlotVariants.Slot>? equippedSlotVariants = null,
        // Body slots ("dwn", "glv", "sho") the worn gear's EQP hides: loaded, never drawn, so never cut (see EqpVisibility).
        IReadOnlySet<string>? hiddenParts = null,
        // Whether the character wears a man's body in TBSE's layout group, and whether the bibo↔TBSE maps were on disk
        // when the composite began (see CompositeRun): a woman's layer is carried into his layout only when both hold.
        bool wearerIsMan = false, bool menMapsReady = false,
        // Whether a mod's women's art may be painted on a man ("Overlay on men"); null allows every mod.
        Func<string, bool>? menAllowed = null,
        // This composite's toe-cap map per mod (CompositorService.ToeCapWanted); null = no cap anywhere.
        IReadOnlyDictionary<string, ToeCapMap>? toeCaps = null,
        // The run's shared settings reads (#55), so the shell and the skin's bust standoff judge one reading.
        Func<string, ShellBodyAtr.ModSettings?>? settingsOf = null,
        // Per carrier slot, whether a real piece is held there (Glamourer, else the draw object), read once at the
        // composite's gate (CarrierDecisions.HeldReal); null = unknown, and the walk decides as before (#145, #160).
        IReadOnlyDictionary<string, bool?>? accessoryHeld = null,
        // Actor-host spike: false disables carrier/EQDP hosts for an actor-scoped build. The local compositor omits it.
        bool allowCarriers = true)
    {
        var build = new ShellSetBuild(this, charCode, gearOverlays, outputRoot, bodyType, effectsFolder, equippedPartModels, equippedAccessories, gen2Allowed, invisibleGlassesSet, metModels, enabledBodyShapes, maskShellMods, bareBodyModels, drawnRaceCode, activeMaterials, emperorRingVariant, invisibleGlassesVariant, humanPartModels, contentLayers, allEntries, pristineHumanModels, shellTexSize, equippedSlotVariants, hiddenParts, accessoryHeld, allowCarriers)
        {
            WearerIsMan = wearerIsMan, MenMapsReady = menMapsReady, MenAllowed = menAllowed, ToeCaps = toeCaps,
            SettingsReader = settingsOf,
        };
        // The last build out empties the remap memo, on every path (an abandoned or throwing build included).
        using (remapCache.Enter())
        {
            try { return build.Run(); }
            finally
            {
                writes = build.WriteFailures();
                LastShellMatcaps = build.MatcapOutcomes();
            }
        }
    }

    /// <summary>
    /// The output writes a shell build could not put in place (#91): how many, and the game paths of the host models
    /// whose layer, material or model was dropped for it (empty when the failure was not tied to one host).
    /// </summary>
    internal sealed record ShellWriteFailures(int Count, IReadOnlyList<string> HostModelPaths)
    {
        public static readonly ShellWriteFailures None = new(0, Array.Empty<string>());
    }

    /// <summary>
    /// Whether the last <see cref="Build"/> held every one of its layers off a man (women's art he cannot have in his
    /// layout yet, or switched off): the shell then wants no carrier at all.
    /// </summary>
    internal bool LastBuildHeldAll { get; private set; }

    private static string Rel(string root, string full) => Path.GetRelativePath(root, full).Replace('/', '\\');

    /// <summary>
    /// The overlay's coverage, exactly as the skin layer computes it: the art's alpha shaped by the mod's selected
    /// "Masks" options (W *= (1-a), T += gray*a, result baseAlpha*W/255 + T). One byte per texel, or null when nothing
    /// bounds it. Mirrors CompositorService.CombinedMaskAt / ApplyCoverageMask; keep them in step.
    /// </summary>
    private byte[]? BuildAlpha(
        OverlayDescriptor d, OverlayEntry entry, string? srcType, string? dstType, int w, int h,
        bool maskAdds = true)
    {
        var artPath = d.Diffuse ?? d.Normal ?? d.Mask;
        var masks = ActiveMasksFor(entry);
        if (artPath == null && masks.Count == 0)
            return null;   // empty overlay (no art, no masks) — caller drops the shell

        int n = w * h;
        var alpha = new byte[n];

        if (artPath != null)
        {
            var art = LoadRemapped(artPath, entry.SidecarRoot, srcType, dstType, w, h, ResampleFilter.AlphaWeighted);
            if (art == null)
            {
                log.Warning("[Proteus] gear art failed to load: {0} (mod {1}) — dropping this shell",
                    artPath, entry.ModDirectory);
                return null;
            }
            // Every pass below is per-texel with no carried state, so partitioning cannot change a byte.
            var al = alpha; var ar = art;
            OverlayBlend.ParallelPixels(0, n, 1, (from, to) =>
            { for (int i = from; i < to; i++) al[i] = ar[i * 4 + 3]; });
        }
        else
        {
            Array.Fill(alpha, (byte)255);
        }

        // Combine the selected masks into weight/target, then apply.
        byte[]? wArr = null, tArr = null;
        for (int p = masks.Count - 1; p >= 0; p--)
        {
            var m = RemapPath(masks[p], srcType, dstType, w, h);   // masks share the overlay's UV space
            if (m == null) continue;
            if (wArr == null)
            {
                var w0 = wArr = new byte[n];
                var t0 = tArr = new byte[n];
                OverlayBlend.ParallelPixels(0, n, 1, (from, to) =>
                {
                    for (int i = from; i < to; i++)
                    {
                        int o = i * 4, a = m[o + 3];
                        int g = (m[o] * 77 + m[o + 1] * 150 + m[o + 2] * 29) >> 8;   // luminance
                        w0[i] = (byte)(255 - a);
                        t0[i] = (byte)(g * a / 255);
                    }
                });
            }
            else
            {
                var w0 = wArr; var t0 = tArr!;
                OverlayBlend.ParallelPixels(0, n, 1, (from, to) =>
                {
                    for (int i = from; i < to; i++)
                    {
                        int o = i * 4, a = m[o + 3];
                        int g = (m[o] * 77 + m[o + 1] * 150 + m[o + 2] * 29) >> 8;
                        int inv = 255 - a;
                        t0[i] = (byte)(t0[i] * inv / 255 + g * a / 255);
                        w0[i] = (byte)(w0[i] * inv / 255);
                    }
                });
            }
        }

        if (wArr != null)
        {
            var al = alpha; var w0 = wArr; var t0 = tArr;
            OverlayBlend.ParallelPixels(0, n, 1, (from, to) =>
            {
                for (int i = from; i < to; i++)
                {
                    if (al[i] == 0) continue;                      // no base coverage -> mask has no say
                    int v = al[i] * w0[i] / 255 + (maskAdds ? t0![i] : 0);
                    al[i] = (byte)(v > 255 ? 255 : v);
                }
            });
        }

        long opaque = 0, clear = 0;
        foreach (var a in alpha) { if (a == 0) clear++; else if (a == 255) opaque++; }
        log.Information(
            "[Proteus] gear coverage: art={0} masks={1} [{2}] -> {3:F1}% clear, {4:F1}% opaque, {5:F1}% partial",
            artPath ?? "none", masks.Count,
            string.Join(", ", masks.Select(Path.GetFileNameWithoutExtension)),
            clear * 100.0 / n, opaque * 100.0 / n, (n - clear - opaque) * 100.0 / n);

        return alpha;
    }

    /// <summary>
    /// Coverage for a dedicated mask shell: the mod's active masks combined and remapped into body UV. Unlike
    /// <see cref="BuildAlpha"/>, the mask IS the shape (absent mask ⇒ nothing renders). Null when no mask resolves,
    /// in which case the shell would cover the whole body, so callers gate on mask assets first.
    /// </summary>
    private byte[]? BuildMaskCoverage(OverlayEntry entry, string? srcType, string? dstType, int w, int h)
    {
        int n = w * h;
        byte[]? cov = null;
        // Combine TOP-TERRITORY-WINS, matching CombinedMaskAt: at each pixel the topmost mask with alpha decides the
        // coverage (its grayscale). Bottom masks first so the top one lands last; a black mask in its territory is a hole.
        var assets = ActiveMaskAssetsFor(entry);
        for (int mi = assets.Count - 1; mi >= 0; mi--)
        {
            var m = RemapPath(assets[mi].MaskPath, srcType, dstType, w, h);   // masks share the overlay's UV space
            if (m == null) continue;
            cov ??= new byte[n];
            for (int i = 0; i < n; i++)
            {
                int o = i * 4, a = m[o + 3];
                if (a == 0) continue;                                          // outside this mask's territory
                int g = (m[o] * 77 + m[o + 1] * 150 + m[o + 2] * 29) >> 8;     // luminance
                cov[i] = (byte)(cov[i] * (255 - a) / 255 + g * a / 255);       // territory alpha-over
            }
        }
        return cov;
    }

    /// <summary>
    /// Write out exactly what the writer is handed, so the offline harness can rebuild the same shell.
    /// Enabled by creating %TEMP%\proteus-shell-dump; delete the folder to turn it off.
    /// </summary>
    private void DumpShellInputs(int host, IReadOnlyList<SecondSkinWriter.SourceSpec> sources,
                                 IReadOnlyList<SecondSkinLayer> layers, byte[]? baseModel)
    {
        var dir = Path.Combine(Path.GetTempPath(), "proteus-shell-dump");
        if (!Directory.Exists(dir)) return;
        try
        {
            var pre = Path.Combine(dir, $"host{host}_");
            for (int i = 0; i < sources.Count; i++) File.WriteAllBytes($"{pre}body{i}.mdl", sources[i].Model);
            if (baseModel != null) File.WriteAllBytes($"{pre}base.mdl", baseModel);

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"bodies={sources.Count}");
            // The folder is never cleaned; this line says whether a base.mdl there belongs to this dump.
            sb.AppendLine($"base={(baseModel != null ? "yes" : "no")}");
            for (int i = 0; i < sources.Count; i++)
            {
                var sp = sources[i];
                sb.AppendLine($"source[{i}] dropRedundant={sp.DropConnectors} uvConv={(sp.UvConv == null ? "none" : "yes")} "
                            + $"shapes={(sp.EnabledShapes is { } sk ? string.Join(',', sk) : "")} "
                            + $"hiddenAttrs={(sp.HiddenAttributes is { } ha ? string.Join(',', ha) : "")} "
                            + $"coverNails={sp.CoverNails}");
            }
            for (int i = 0; i < layers.Count; i++)
            {
                var l = layers[i];
                sb.AppendLine($"layer[{i}] material={l.MaterialName} "
                            + $"coverage={(l.Coverage == null ? "none" : $"{l.CoverageWidth}x{l.CoverageHeight}")} "
                            + $"toeCap={(l.ToeCap == null ? "none" : $"{l.ToeCapWidth}x{l.ToeCapHeight}")} strength={l.ToeCapStrength} "
                            + $"bustBridge={l.BustBridgeStrength} nippleSmooth={l.NippleSmoothStrength} "
                            // The body passes are recorded so a dump shows whether they ran.
                            + $"cleftBridge={l.CleftBridgeStrength} navelBridge={l.NavelBridgeStrength} "
                            + $"smoothFold={l.FoldSmoothStrength}");
                if (l.ToeCap != null) File.WriteAllBytes($"{pre}layer{i}_toecap.raw", l.ToeCap);
                if (l.Coverage != null) File.WriteAllBytes($"{pre}layer{i}_coverage.raw", l.Coverage);
            }
            File.WriteAllText($"{pre}inputs.txt", sb.ToString());
            log.Information("[Proteus] second skin: dumped build inputs for host {0} to {1}", host, dir);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Proteus] second skin: could not dump build inputs");
        }
    }

    /// <summary>
    /// The push sweep ladder, when <c>%TEMP%\proteus-push-sweep.txt</c> exists. Announced at Information and in chat,
    /// because a sweep left on looks like a regression.
    /// </summary>
    private PushSweep? LoadPushSweep()
    {
        try
        {
            var problems = new List<string>();
            var sweep = PushSweep.LoadFromTemp(problems);
            foreach (var p in problems)
                log.Warning("[Proteus] second skin: push sweep {0}", p);
            if (sweep == null) return null;

            log.Information("[Proteus] second skin: PUSH SWEEP ON — {0}. Delete %TEMP%\\{1} to turn it off.",
                sweep.DescribeLadder(), PushSweep.FileName);
            return sweep;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Proteus] second skin: could not read the push sweep");
            return null;
        }
    }

    /// <summary>
    /// The finished shell, beside the inputs that produced it: the mesh the game actually published. Same opt-in as
    /// <see cref="DumpShellInputs"/>.
    /// </summary>
    private void DumpShellOutput(int host, byte[] shell)
    {
        var dir = Path.Combine(Path.GetTempPath(), "proteus-shell-dump");
        if (!Directory.Exists(dir)) return;
        try
        {
            File.WriteAllBytes(Path.Combine(dir, $"host{host}_shell.mdl"), shell);
            log.Information("[Proteus] second skin: dumped built shell for host {0} to {1}", host, dir);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[Proteus] second skin: could not dump built shell");
        }
    }

    /// <summary>
    /// Load this shell's toe-cap map as a single-channel mask in the BODY's UV space (red channel). Null, and no cap,
    /// when the file won't load or the map is all black.
    /// </summary>
    private byte[]? ReadToeCap(string path, string? srcType, string? dstType) => ReadToeCap(path, srcType, dstType, out _);

    /// <param name="sourceUniform">The map is one value everywhere IN ITS OWN FILE (<see cref="IsUniformCap"/>) — judged
    /// before the remap, which zeroes texels outside the islands of another UV layout (#62).</param>
    private byte[]? ReadToeCap(string path, string? srcType, string? dstType, out bool sourceUniform)
    {
        sourceUniform = false;
        if (srcType != dstType && RemapPath(path, srcType, srcType, ToeCapSize, ToeCapSize) is { } source)
            sourceUniform = IsUniformCap(RedOf(source));
        var rgba = RemapPath(path, srcType, dstType, ToeCapSize, ToeCapSize);
        if (rgba == null)
        {
            log.Warning("[Proteus] second skin: toe cap map {0} failed to load — shells built without a cap", path);
            return null;
        }

        var mask = new byte[ToeCapSize * ToeCapSize];
        bool any = false;
        for (int p = 0; p < mask.Length; p++)
        {
            mask[p] = rgba[p * 4];
            if (mask[p] != 0) any = true;
        }
        if (srcType == dstType) sourceUniform = any && IsUniformCap(mask);
        return any ? mask : null;   // all black = untouched everywhere; keep the build byte-identical
    }

    private static byte[] RedOf(byte[] rgba)
    {
        var red = new byte[rgba.Length / 4];
        for (int p = 0; p < red.Length; p++) red[p] = rgba[p * 4];
        return red;
    }

    /// <summary>A toe-cap map that is one non-zero value everywhere: it only says a cap is wanted, not where the toes
    /// are (the built-in cap, the Stockings' flat map).</summary>
    internal static bool IsUniformCap(byte[] mask)
    {
        if (mask.Length == 0 || mask[0] == 0) return false;
        byte v = mask[0];
        foreach (var b in mask) if (b != v) return false;
        return true;
    }

    /// <summary>The region the coverage gate measures: for a uniform map, the toes (when the body has a toe region);
    /// otherwise the map itself, as authored (#62).</summary>
    internal static byte[] ToeGateRegion(byte[] mask, bool sourceUniform, byte[]? toeRegion)
        => sourceUniform && toeRegion != null ? toeRegion : mask;

    /// <summary>
    /// Where a row matcap must keep off for a placed cap: the gate's region, except a uniform map whose UV has no toe region
    /// (the gate fell back to the map itself), which says nothing about where the toes are — null then, rather than the whole
    /// sheet. The cap's own geometry is denied to the cut either way (CapDrawn, cap plans, CapReached).
    /// </summary>
    internal static byte[]? MatcapToeWhere(byte[] mask, bool uniform, byte[] region)
        => uniform && ReferenceEquals(region, mask) ? null : region;

    /// <summary>How much of <paramref name="region"/> (texels ≥ 128, at ToeCapSize²) the shell's coverage paints.</summary>
    internal static float ToeShare(byte[] region, byte[] alpha, int texSize)
    {
        int over = 0, painted = 0;
        int step = Math.Max(1, texSize / ToeCapSize);
        for (int y = 0; y < ToeCapSize; y++)
            for (int x = 0; x < ToeCapSize; x++)
            {
                if (region[y * ToeCapSize + x] < 128) continue;
                over++;
                int at = (y * step) * texSize + x * step;
                if (at < alpha.Length && alpha[at] >= 32) painted++;
            }
        return over == 0 ? 0f : (float)painted / over;
    }

    /// <summary>The last toe-gate outcome logged per mod and UV ("placed:N" / "uncapped:N"), so a recomposite doesn't
    /// repeat it.</summary>
    private readonly Dictionary<string, string> toeGateByLayer = new(StringComparer.Ordinal);

    /// <summary>
    /// The toe cap for one shell: its option's own map, otherwise the shared map. Returned only when this shell's art
    /// reaches the toes, or the cap would carve a hole and fill it with fabric.
    /// </summary>
    // texSize is the build's sheet size (what `alpha` is square at); the cap map stays at ToeCapSize.
    /// <param name="sharedUniform">The shared map is uniform in its own file (the built-in cap, a flat map).</param>
    /// <param name="toeRegion">Where the toes are in this UV (<see cref="SecondSkinWriter.ToeRegionMask"/>), or null;
    /// asked only for a uniform map.</param>
    /// <param name="where">Where the cap lies in this UV: <see cref="ToeGateRegion"/> (the toes for a uniform map, which says
    /// only that a cap is wanted; the map itself when authored). Null when no cap is returned. A row matcap keeps its
    /// companion off this region; the raw uniform map would rule out the whole sheet.</param>
    private byte[]? ToeCapFor(OverlayDescriptor d, OverlayEntry entry, string? srcType, string? dstType,
                              byte[]? shared, byte[]? alpha, int texSize, bool sharedUniform, Func<byte[]?> toeRegion,
                              out byte[]? where)
    {
        where = null;
        if ((d.ToeCapStrength ?? 1f) <= 0f) return null;

        bool uniform = sharedUniform;
        var mask = d.ToeCap != null
            ? ReadToeCap(Path.Combine(entry.SidecarRoot, d.ToeCap), srcType, dstType, out uniform)
            : shared;
        if (mask == null || alpha == null) return null;

        // How much of the toes this shell actually paints. A uniform map says only that a cap is wanted, so it is measured
        // over the toes; an authored map over itself (#62).
        // The toe region is read only when a uniform map is gated (#62 review): parsing the bodies' skin costs.
        var region = ToeGateRegion(mask, uniform, uniform ? toeRegion() : null);
        bool overToes = !ReferenceEquals(region, mask);
        float share = ToeShare(region, alpha, texSize);
        string key = $"{entry.ModDirectory}|{dstType}|{d.ToeCap ?? "built-in"}";
        if (share < MinToeCoverage)
        {
            if (OutcomeChanged(toeGateByLayer, capLogGate, key, $"uncapped:{share:P0}"))
            {
                if (overToes)
                    log.Information("[Proteus] second skin: {0}: toe cap left off — its art covers {1:P0} of the toes "
                                  + "(below {2:P0})", entry.ModDirectory, share, MinToeCoverage);
                else
                    log.Debug("[Proteus] second skin: shell covers {0:P0} of the toe cap map — below {1:P0}, left uncapped",
                              share, MinToeCoverage);
            }
            return null;
        }

        if (OutcomeChanged(toeGateByLayer, capLogGate, key, $"placed:{share:P0}"))
            log.Information("[Proteus] second skin: toe cap at strength {0:0.##}, shell covers {1:P0} of {2}",
                d.ToeCapStrength ?? 1f, share, overToes ? "the toes" : "the toe cap map");
        where = MatcapToeWhere(mask, uniform, region);
        return mask;
    }

    /// <summary>
    /// A REINFORCED TOE: push the capped area toward opaque, for the denser toe box of real hosiery. Returns a new
    /// alpha plane (<paramref name="alpha"/> is the shell's coverage, the normal's BLUE gate); the input is not mutated.
    /// It cannot create coverage; the boost is density × feathered cap weight; at 100 it reaches fully opaque on the
    /// same curve as a positive row Opacity.
    /// </summary>
    internal static byte[] ReinforceToeCap(byte[] alpha, byte[] cap, int texSize, int capSize,
                                           int density, int feather)
    {
        var dst = (byte[])alpha.Clone();
        if (density <= 0 || texSize <= 0 || capSize <= 0) return dst;
        if (cap.Length < capSize * capSize || alpha.Length < texSize * texSize) return dst;

        // Feathered here, on the small map, OUTWARD ONLY: the larger of the map and its blur, so the footprint keeps full
        // strength and the ramp lies outside it.
        byte[] soft;
        if (feather > 0)
        {
            soft = OverlayBlend.BlurCoverage(cap, capSize, capSize, feather);
            for (int i = 0; i < soft.Length && i < cap.Length; i++)
                if (cap[i] > soft[i]) soft[i] = cap[i];
        }
        else soft = cap;

        // Map proportionally, not by an integer stride: a stride is wrong whenever the sheet is smaller than the map.
        float amount = Math.Clamp(density, 0, 100) / 100f;

        OverlayBlend.ParallelPixels(0, texSize * texSize, 1, (from, to) =>
        {
            for (int i = from; i < to; i++)
            {
                float a = dst[i] / 255f;
                if (a <= 0f) continue;                      // no fabric here; nothing to reinforce

                int cx = (int)((long)(i % texSize) * capSize / texSize);
                int cy = (int)((long)(i / texSize) * capSize / texSize);
                if (cx >= capSize || cy >= capSize) continue;

                float w = soft[cy * capSize + cx] / 255f;
                if (w <= 0f) continue;                      // outside the cap and its fade

                float op = amount * w;
                float newA = a + (1f - a) * op;             // the positive branch of the row-opacity curve
                dst[i] = (byte)(Math.Clamp(newA, 0f, 1f) * 255f + 0.5f);
            }
        });
        return dst;
    }

    /// <summary>Box-downsample the coverage for triangle trimming; it only decides keep/drop.</summary>
    private static byte[]? Downsample(byte[]? src, int w, int h, int size)
    {
        if (src == null) return null;
        var dst = new byte[size * size];
        int sx = w / size, sy = h / size;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int max = 0;   // keep a texel if ANY source texel under it is visible
                for (int j = 0; j < sy; j++)
                    for (int i = 0; i < sx; i++)
                        max = Math.Max(max, src[(y * sy + j) * w + x * sx + i]);
                dst[y * size + x] = (byte)max;
            }
        return dst;
    }

    /// <summary>
    /// The shared skin mask every vanilla body material points at, used verbatim when a skin shell's overlay ships no
    /// mask of its own.
    /// </summary>
    private const string VanillaSkinMask = "chara/common/texture/skin_mask.tex";

    /// <summary>A flat RGBA texture at <paramref name="size"/> square: the fallback for a slot the source doesn't
    /// fill.</summary>
    // The size is a parameter: some of these become buffers later passes write into, so they must match the sheet.
    private static byte[] Solid(byte r, byte g, byte b, byte a, int size)
    {
        var t = new byte[size * size * 4];
        for (int i = 0; i < t.Length; i += 4) { t[i] = r; t[i + 1] = g; t[i + 2] = b; t[i + 3] = a; }
        return t;
    }

    private List<string>? WriteTextures(
        OverlayEntry entry, OverlayDescriptor d, string shader, string texPrefix,
        string texturesDir, Dictionary<string, string> redirects, char letter, byte[]? alpha,
        string? srcType, string? dstType, List<ColorTableRowPreset>? rows, string? effectsFolder,
        // The build's sheet size (see Build); every buffer here, and the caller's `alpha`/`siblingReliefs`, is square at it.
        int texSize,
        ref bool texturesChanged,
        // Whether a null result is a file that could not be put in place (#91), as opposed to art that failed.
        out bool outputWriteFailed,
        bool mergeMasks = true,
        IReadOnlyList<byte[]>? siblingReliefs = null,   // each: a normal RGBA with coverage in its alpha lane
        // The template's own texture paths, in slot order; a slot that cannot be fabricated inherits the template's.
        IReadOnlyList<string>? templateTextures = null,
        // Non-null for a reinforced toe: the normal's bytes are handed back instead of written, since the region exists
        // only after the model writer places the cap.
        DeferredShellNormal? deferNormal = null,
        // The mod's active mask assets, when already resolved; the parallel texture build must not ask Penumbra from several threads.
        List<(string MaskPath, string? NormalPath, string? IndexPath)>? maskAssets = null)
    {
        var write = new ShellTextureWrite(this, entry, d, shader, texPrefix, texturesDir, redirects, letter, alpha, srcType, dstType, rows, effectsFolder, texSize, mergeMasks, siblingReliefs, templateTextures, deferNormal, maskAssets);
        try { return write.Run(ref texturesChanged); }
        finally { outputWriteFailed = write.OutputWriteFailed; }
    }

    /// <summary>
    /// A shell normal whose write was held back for the reinforced toe; filled in WriteTextures, written by
    /// <see cref="WriteDeferredNormals"/>.
    /// </summary>
    internal sealed class DeferredShellNormal
    {
        public byte[]? Norm;
        public string GamePath = "";
        public string TexturesDir = "";
        public string OutputRoot = "";
        public char Letter;
        public int Size;

        // ── Row matcaps (plan overlay-row-matcap) ──
        /// <summary>The row and sub-row whose masks WriteTextures computes for a companion; null for none.</summary>
        public (int Row, bool IsA)? MatcapWant;
        /// <summary>The shell's toe-cap map and its side: see-through for the companion (D4).</summary>
        public byte[]? MatcapToeCap;
        public int MatcapToeCapSize;
        /// <summary>Filled by WriteTextures: the masks at the sheet's size, and the row's texel count.</summary>
        public Matcap.BitMask? MatcapRow, MatcapSee, MatcapToe;
        public int MatcapRowTexels;
        /// <summary>Filled by WriteTextures: the companion's normal (this one's relief, blue and alpha full).</summary>
        public byte[]? CompanionNorm;
        /// <summary>Set once every host is built: where the shell may be cut open, and the row it opens on.</summary>
        public Matcap.BitMask? MatcapCut, MatcapRowForCut;
    }

    /// <summary>
    /// Write one shell texture slot under its content-addressed name (<see cref="ShellOutputNames.Texture"/>), skipping
    /// the write when that file already exists. Shared by WriteTextures and the held-back normal so they agree on
    /// compression and on "unchanged". <paramref name="disk"/> is the file the slot is published at.
    /// </summary>
    private WriteOutcome WriteShellSlot(string slot, byte[] data, int w, int h, string texturesDir, char letter,
                                        bool compress, ref bool texturesChanged, out string disk)
    {
        // Compression (opt-in). "id" is compressed only when the trial encode proves it keeps every texel's row
        // (see IndexPlanFor): lossy error there picks the wrong row. The normal uses BC5 only when its blue (the
        // transparency gate) is uniformly 255, else BC7. Everything else is BC7.
        var content = SlotHash(data);
        var plan = TextureLoader.IndexPlan.Uncompressed;
        byte[]? snapped = null;
        var encoding = TexEncoding.Uncompressed;
        if (compress)
        {
            if (IsIndexSlot(slot))
            {
                plan = IndexPlanFor(content, data, w, h, $"ss_{letter}_{slot}", out snapped);
                encoding = plan == TextureLoader.IndexPlan.Uncompressed ? TexEncoding.Uncompressed : TexEncoding.Bc5;
            }
            else
            {
                encoding = string.Equals(slot, "norm", StringComparison.OrdinalIgnoreCase)
                    ? (IsBlueAllWhite(data) ? TexEncoding.Bc5 : TexEncoding.Bc7)
                    : TexEncoding.Bc7;
            }
        }

        // The name is the content, encoding and size: the same three always give the same file, so an existing file
        // is this slot already written (files are placed whole, temp then move). Hashed on the buffer handed in,
        // before any snap: the snap is a function of it, so identical input still means identical output.
        // The writer salt (version and BC7 encoder) too: an existing file is trusted across sessions, so only a new name
        // carries a writer change to disk.
        var hash = content
                 ^ ((ulong)((int)encoding + 1) * 0x9E3779B97F4A7C15ul)
                 ^ ((ulong)w * 0xBF58476D1CE4E5B9ul)
                 ^ ((ulong)h * 0x94D049BB133111EBul)
                 ^ ShellOutputNames.TextureWriterSalt(compress, TextureLoader.NativeEncoderAvailable);
        disk = Path.Combine(texturesDir, ShellOutputNames.Texture(letter, slot, hash));
        if (!File.Exists(disk))
        {
            // The plan already built the snapped buffer to verify it. Only a memo hit arrives here without one, and
            // then the sheet has to be snapped again — which costs a pass, but only when the output went missing.
            if (plan == TextureLoader.IndexPlan.Bc5AfterSnap)
                data = snapped ?? TextureLoader.SnapIndexForBc5(data, w, h, out _, out _);

            var outcome = textureLoader.TryWriteTex(data, w, h, disk, encoding);
            if (outcome != WriteOutcome.Written)
            {
                log.Error("[Proteus] second skin: failed to write {0}", disk);
                return outcome;
            }
            texturesChanged = true;
        }
        return WriteOutcome.Written;
    }

    /// <summary>
    /// Write every normal WriteTextures held back, reinforcing the toe over the cap's actual footprint. EVERY pending
    /// normal is written, since its material already names the path. Published content-addressed (see
    /// <see cref="ShellTextureNames"/>), because the game caches a texture by the file it resolved to.
    /// </summary>
    internal void WriteDeferredNormals(
        List<(string Material, int Density, DeferredShellNormal Normal)> pending,
        Dictionary<string, (byte[] Mask, int Size)> regions, Dictionary<string, string> redirects,
        ref bool texturesChanged,
        // Called once per normal that could not be put in place (#91).
        Action? onOutputWriteFailed = null)
    {
        bool compress = config.EnableCompression && textureLoader.CompressionAffordable();
        foreach (var (material, density, pn) in pending)
        {
            if (pn.Norm == null || pn.Size <= 0) continue;
            var norm = pn.Norm;
            int n = pn.Size * pn.Size;

            // Held for a row matcap alone: no toe to reinforce (density 0), and nothing to say about one.
            if (density > 0 && regions.TryGetValue(material, out var fp) && norm.Length >= n * 4)
            {
                var plane = new byte[n];
                for (int i = 0; i < n; i++) plane[i] = norm[i * 4 + 2];
                // No feather: the region already carries its own soft band, in the foot's units (see ToeLine).
                var boosted = ReinforceToeCap(plane, fp.Mask, pn.Size, fp.Size, density, feather: 0);

                // Logged: how much of the sheet the region marks, and how much painted area it moved. Near 100 means the region is wrong.
                int lit = 0;
                foreach (byte px in fp.Mask) if (px >= 128) lit++;
                int painted = 0, moved = 0;
                for (int i = 0; i < n; i++)
                {
                    if (plane[i] != 0)
                    {
                        painted++;
                        if (boosted[i] != plane[i]) moved++;
                    }
                    norm[i * 4 + 2] = boosted[i];
                }
                log.Information("[Proteus] second skin: reinforced toe at {0}% up to the line across the cap's rim — "
                              + "region is {1:P1} of the sheet, moved {2:P1} of this shell's painted texels ({3}/{4})",
                    density, fp.Mask.Length == 0 ? 0f : (float)lit / fp.Mask.Length,
                    painted == 0 ? 0f : (float)moved / painted, moved, painted);
            }
            else if (density > 0)
            {
                log.Information("[Proteus] second skin: reinforced toe at {0}% found no placed cap on {1} — the cap "
                              + "was not emitted for this shell, so its toe keeps the fabric's own density",
                    density, material);
            }

            // A row matcap: the shell opens on its row where the companion lies beneath (plan overlay-row-matcap D15), on a
            // copy, so a failed write can still serve the uncut normal and never an old one (D17).
            if (pn.MatcapCut is { } cut && pn.MatcapRowForCut is { } cutRow && norm.Length >= n * 4)
            {
                var tCut = PhaseCounter.Begin();
                var opened = (byte[])norm.Clone();
                int cutTexels = Matcap.ShellMatcap.ApplyCut(opened, pn.Size, cutRow, cut);
                statsMatcapCut.Stop(tCut);
                log.Debug("[Proteus] second skin: row matcap opened {0} texel(s) of {1}", cutTexels, material);
                var cutOutcome = WriteShellSlot("norm", opened, pn.Size, pn.Size, pn.TexturesDir, pn.Letter, compress,
                                                ref texturesChanged, out var cutDisk);
                if (cutOutcome == WriteOutcome.Written)
                {
                    redirects[pn.GamePath] = Rel(pn.OutputRoot, cutDisk);
                    continue;
                }
                if (cutOutcome == WriteOutcome.OutputWriteFailed) onOutputWriteFailed?.Invoke();
                log.Error("[Proteus] second skin: could not write the row matcap's cut normal for {0} — serving it uncut", material);
            }

            // Named by WriteShellSlot from the bytes, encoding and size, like every other shell texture.
            var outcome = WriteShellSlot("norm", norm, pn.Size, pn.Size, pn.TexturesDir, pn.Letter, compress,
                                         ref texturesChanged, out var disk);
            if (outcome == WriteOutcome.Written)
            {
                redirects[pn.GamePath] = Rel(pn.OutputRoot, disk);
                continue;
            }
            if (outcome == WriteOutcome.OutputWriteFailed) onOutputWriteFailed?.Invoke();

            // A shell held for a row matcap is never served an old normal (D17): an old one may be cut where nothing lies
            // beneath now. Its material fails to load until the next composite, which retries.
            if (pn.MatcapWant != null)
            {
                log.Error("[Proteus] second skin: could not write the normal for {0} — this shell's material will fail to "
                        + "load until the next composite", material);
                continue;
            }

            // The write failed, but the material already names this path and a missing resource fails the whole material:
            // serve the shell's last normal instead (wrong density for one composite rather than no shell).
            if (LastNormalFor(pn.TexturesDir, pn.Letter, except: disk) is { } previous)
            {
                redirects[pn.GamePath] = Rel(pn.OutputRoot, previous);
                log.Error("[Proteus] second skin: could not write the reinforced-toe normal for {0} — serving the "
                        + "last one written for it ({1}) until the next composite", material, Path.GetFileName(previous));
            }
            else
            {
                log.Error("[Proteus] second skin: could not write the reinforced-toe normal for {0}, and no earlier "
                        + "one exists — this shell's material will fail to load until the next composite", material);
            }
        }
    }

    /// <summary>
    /// The newest normal already on disk for shell <paramref name="letter"/>, in either name form, or null; for
    /// recovering from a failed write. <paramref name="except"/> is the file whose write just failed (possibly partial).
    /// </summary>
    private static string? LastNormalFor(string texturesDir, char letter, string except)
    {
        try
        {
            var stem = $"ss_{letter}";
            return Directory.EnumerateFiles(texturesDir, $"ss_{letter}_norm*.tex")
                .Where(f => !string.Equals(Path.GetFullPath(f), Path.GetFullPath(except), StringComparison.OrdinalIgnoreCase))
                .Where(f => ShellTextureNames.TryNormalStem(Path.GetFileName(f), out var s)
                         && string.Equals(s, stem, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Rebuild an imported pack's material onto <c>characterscroll.shpk</c> so its meshes can carry the animated glow.
    /// Null when it cannot be done; the caller then publishes the pack's own material. A base texture is lost:
    /// characterscroll has no slot for it (see <see cref="GearMaterialWriter.TextureOrder"/>).
    /// </summary>
    private byte[]? BuildContentGlowMaterial(
        ContentUnit unit, string texPrefix, string texturesDir, char letter, string? effectsFolder,
        // The build's sheet size (see Build); only the flat fallbacks use it.
        int texSize,
        Dictionary<string, string> redirects, ref bool texturesChanged,
        // Called once per texture that could not be put in place (#91).
        Action? onOutputWriteFailed = null)
    {
        var glow = unit.Glow;
        // ToScrollSettings returns null exactly when Scroll is empty, so a non-null result also pins the effect name.
        if (glow?.ToScrollSettings() is not { } scrollSettings || glow.Scroll is not { } effectName) return null;

        // The scroll map, from the mod's own Effects/ folder then the user's library, as a shell's glow looks it up.
        var effectPath = SidecarDiscoveryService.ResolveEffectPath(unit.Entry, effectsFolder, effectName);
        if (effectPath == null)
        {
            // Name the library folder too: it is null while Penumbra's IPC is unavailable, which looks like a missing file.
            log.Warning("[Proteus] content: {0} wants effect \"{1}\", which is in neither its own Effects "
                      + "folder nor the library ({2}) — publishing the pack's own material instead",
                unit.Entry.ModDirectory, effectName, effectsFolder ?? "(library unavailable)");
            return null;
        }
        // At its own resolution, like the shell's scroll map (see WriteTextures).
        var scrollNative = TextureLoader.ProbeSize(effectPath);
        int scrollW = scrollNative?.Width ?? texSize, scrollH = scrollNative?.Height ?? texSize;
        var scroll = textureLoader.LoadPngAsRgba(effectPath, scrollW, scrollH);
        if (scroll == null)
        {
            log.Warning("[Proteus] content: effect \"{0}\" could not be decoded ({1})", effectName, effectPath);
            return null;
        }

        var template = textureLoader.LoadRawMtrl(null, GearMaterialWriter.TemplateFor(RenderModeInference.GlowShader));
        if (template == null)
        {
            log.Error("[Proteus] content: missing the {0} template material", RenderModeInference.GlowShader);
            return null;
        }

        // The pack's own texture paths; a slot the pack doesn't name gets WriteTextures' fallback.
        var packTex = TextureLoader.ParseMtrlBytes(unit.Mtrl);
        var outputRoot = Directory.GetParent(texturesDir)!.FullName;
        // A ref parameter can't be captured by a local function; folded back into the caller's flag below.
        bool wroteAnything = false;

        string? Publish(string slot, byte[] rgba, int w, int h)
        {
            var gamePath = texPrefix + slot + ".tex";
            // Its own encoding rule, not the shell slot writer's: "id" only when the trial encode proves it, BC7 for
            // every other slot, the flat-normal fallback included.
            var content = Hash(rgba);
            var plan = TextureLoader.IndexPlan.Uncompressed;
            byte[]? snapped = null;
            var encoding = TexEncoding.Uncompressed;
            bool compressing = config.EnableCompression && textureLoader.CompressionAffordable();
            if (compressing)
            {
                if (IsIndexSlot(slot))
                {
                    plan = IndexPlanFor(content, rgba, w, h, $"ss_{letter}_{slot}", out snapped);
                    encoding = plan == TextureLoader.IndexPlan.Uncompressed
                        ? TexEncoding.Uncompressed
                        : TexEncoding.Bc5;
                }
                else
                {
                    encoding = TexEncoding.Bc7;
                }
            }

            var hash = content
                     ^ ((ulong)((int)encoding + 1) * 0x9E3779B97F4A7C15ul)
                     ^ ((ulong)w * 0xBF58476D1CE4E5B9ul)
                     ^ ((ulong)h * 0x94D049BB133111EBul)
                     ^ ShellOutputNames.TextureWriterSalt(compressing, TextureLoader.NativeEncoderAvailable);
            // Content-addressed like every shell texture: an existing file is these bytes already written.
            var disk = Path.Combine(texturesDir, ShellOutputNames.Texture(letter, slot, hash));
            if (!File.Exists(disk))
            {
                // Only on a real write — see WriteShellSlot.
                if (plan == TextureLoader.IndexPlan.Bc5AfterSnap)
                    rgba = snapped ?? TextureLoader.SnapIndexForBc5(rgba, w, h, out _, out _);

                var outcome = textureLoader.TryWriteTex(rgba, w, h, disk, encoding);
                if (outcome != WriteOutcome.Written)
                {
                    if (outcome == WriteOutcome.OutputWriteFailed) onOutputWriteFailed?.Invoke();
                    log.Error("[Proteus] content: failed to write {0}", disk);
                    return null;
                }
                wroteAnything = true;
            }
            redirects[gamePath] = Rel(outputRoot, disk);
            return gamePath;
        }

        // Republish the pack's own textures under paths Proteus owns: a pack's invented texture paths are not unique, and
        // another mod can win them. Copied by BYTES, not re-encoded.
        var packRoot = unit.Entry.ModRoot;
        string? Republish(string slot, string? packPath, byte[] fallback)
        {
            // Nothing named at all: the shell's own fallback for an empty slot.
            if (packPath == null) return Publish(slot, fallback, texSize, texSize);

            // The pack's own selection first (see SelectedTextureFiles), before Penumbra or a folder name search.
            var file = unit.TexFiles.TryGetValue(packPath, out var chosen) ? chosen
                     : packRoot == null ? null
                     : ContentTextureFile(packRoot, packPath);

            // Named but not shipped by the pack: it may be a vanilla texture, so keep the author's path.
            if (file == null) return packPath;

            try
            {
                var gamePath = texPrefix + slot + ".tex";
                // Named by the source's stamp, like the non-glow path: re-reading the pack's art is what dominates a composite.
                if (RepublishPackTexture(packRoot, gamePath, file,
                                         Path.Combine(texturesDir, $"ss_{letter}_{slot}"), out var disk))
                    wroteAnything = true;

                redirects[gamePath] = Rel(outputRoot, disk);
                return gamePath;
            }
            catch (Exception ex)
            {
                // Only a file that could not be put in place is worth a retry (#91); a missing source is not.
                if (ex is OutputWriteException) onOutputWriteFailed?.Invoke();
                log.Warning("[Proteus] content: could not republish {0} ({1}) — naming the pack's own path "
                          + "instead: {2}", slot, file, ex.Message);
                return packPath;
            }
        }

        // Fallbacks match the shell path exactly: a white mask and a row-16-A index.
        var norm = Republish("norm", packTex.Normal, Solid(128, 128, 255, 255, texSize));
        var mask = Republish("mask", packTex.Mask,   Solid(255, 255, 255, 255, texSize));
        var id   = Republish("id",   packTex.Index,  Solid(255, 255, 0, 255, texSize));
        var catc = Publish("catc", scroll, scrollW, scrollH);
        texturesChanged |= wroteAnything;
        if (norm == null || mask == null || id == null || catc == null) return null;

        // Built with no rows, then the pack's colour table grafted on, then the user's rows over that. Grafting after Build
        // keeps the author's table and restores the tile alpha Build zeroes.
        var built = GearMaterialWriter.Build(template, [norm, mask, id, catc], rows: null, scroll: scrollSettings);
        var grafted = GearMaterialWriter.CopyColorTable(built, unit.Mtrl);
        return GearMaterialWriter.PatchColorTable(grafted, unit.Rows, isScroll: true);
    }

    /// <summary>
    /// The material file this piece should publish now, out of the game paths its pack redirects the leaf under, or
    /// null to fall back on the importer's record. Asked after <see cref="SelectedMaterialFile"/>, for layouts the option
    /// map cannot describe. Only answers from inside the mod's own folder are accepted.
    /// </summary>
    /// <param name="cache">
    /// Per-build memo keyed by mod root and game path; the answer cannot change within a build.
    /// </param>
    private string? ContentMaterialFile(
        string modRoot, IReadOnlyList<string> gamePaths, Dictionary<string, string?> cache)
    {
        foreach (var gamePath in gamePaths)
        {
            var key = modRoot + '\u0000' + gamePath;
            if (!cache.TryGetValue(key, out var hit))
            {
                var viaPenumbra = ResolveGamePath(gamePath);
                // ResolvePlayer echoes the request back when nothing redirects it, which is not a file.
                cache[key] = hit =
                    viaPenumbra != null
                 && !string.Equals(viaPenumbra, gamePath, StringComparison.OrdinalIgnoreCase)
                 && File.Exists(viaPenumbra)
                 && IsUnder(modRoot, viaPenumbra)
                        ? viaPenumbra
                        : null;
            }
            if (hit != null) return hit;
        }
        return null;
    }

    /// <summary>
    /// The file inside a pack that backs one of the textures its material names. A fallback after <c>unit.TexFiles</c>.
    /// Penumbra's answer is only accepted from inside THIS pack. Null when the pack ships nothing by that name,
    /// which is normal for a vanilla texture.
    /// </summary>
    private string? ContentTextureFile(string modRoot, string gamePath)
    {
        var viaPenumbra = ResolveGamePath(gamePath);
        // ResolvePlayer echoes the request back when nothing redirects it, which is not a file.
        if (viaPenumbra != null
            && !string.Equals(viaPenumbra, gamePath, StringComparison.OrdinalIgnoreCase)
            && File.Exists(viaPenumbra)
            && IsUnder(modRoot, viaPenumbra))
            return viaPenumbra;

        try
        {
            var leaf = Path.GetFileName(gamePath.Replace('\\', '/'));
            return leaf.Length == 0
                ? null
                : Directory.EnumerateFiles(modRoot, leaf, SearchOption.AllDirectories).FirstOrDefault();
        }
        catch { return null; }
    }

    /// <summary>
    /// The accessory a second skin rides on. For an already-equipped item <see cref="BaseModel"/> holds its model bytes
    /// (the shell is appended) and <see cref="BaseMatCount"/> its material count; for a carrier both are 0/null.
    /// </summary>
    // ModelPath is the ACTUAL loaded game path for an equipped host, used as the redirect key so the char code matches
    // what the game requested. Null for the Emperor fallback, whose EQDP edit makes the rebuilt path correct.
    private readonly record struct HostAccessory(
        int SetId, string Slot, string EqdpSlot, byte[]? BaseModel, int BaseMatCount, string Tree, char Prefix,
        string? ModelPath = null,
        // The ITEM variant, off the item sheet, for a CARRIER (equipped after the shell is built, so nothing drawn can
        // answer). Null for the player's own items (VariantFolderFor reads the draw object). The IMC entry maps it to a folder.
        int? KnownVariant = null,
        // Where BaseModel was read from on disk, for an APPEND host: the file of the mod that supplies the worn item, so
        // Studio can say that mod is worn although the game draws our merged copy. Null for carriers and for an item
        // read from the game's own data.
        string? BaseDisk = null,
        // A worn item loading at the wearer's own race but not in the cut code: it carries that race's native pieces
        // only, never the body (see ShellHostAllocation.MayCarry).
        bool NativeOnly = false);

    /// <summary>
    /// The model paths the model-code vote counts: worn parts, accessories and head models. NEVER the Emperor's pieces
    /// (our hosts resolve to our own output, so reading their race code is a feedback loop), and never the earring,
    /// which was never in the vote: counting it could flip a tie and so the cut code of the whole body shell.
    /// </summary>
    internal static IEnumerable<string> ModelVotePaths(IReadOnlyDictionary<string, string>? parts,
        IReadOnlyDictionary<string, string>? accessories, IReadOnlyList<string>? metModels)
        => (parts?.Values ?? Enumerable.Empty<string>())
            .Concat(accessories?.Where(kv => kv.Key != "ear").Select(kv => kv.Value) ?? Enumerable.Empty<string>())
            .Concat(metModels ?? Enumerable.Empty<string>())
            .Where(pth => !pth.Contains($"a{InvisibleRing.EmperorSetId:D4}", StringComparison.OrdinalIgnoreCase));

    /// <summary>The surfaces of the pieces no host could take, counted, for the log ("Body ×1, Native:0801 ×2").</summary>
    internal static string UnplacedSummary(IEnumerable<ShellSurfaceKey> keys)
        => string.Join(", ", keys.GroupBy(k => k.ToString(), StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key} ×{g.Count()}"));

    /// <summary>
    /// Every model the shell can be hosted on, in FILL priority (see <see cref="ShellHostPolicy.Order"/>); a host holds
    /// up to <c>MaxMaterials - BaseMatCount</c> layers. <paramref name="cutCode"/> is the race code the shell geometry is
    /// in; a CARRIER may load under another code, a worn item carries the body only in the cut code and native pieces
    /// only at the wearer's own race. <paramref name="equipCode"/> predicts where our not-yet-loaded injected glasses
    /// will appear. <paramref name="earringsShown"/> false (the hat hides earrings) offers no earring host at all.
    /// </summary>
    private List<HostAccessory> ChooseHosts(string cutCode, string equipCode, string wearerCode,
        IReadOnlyDictionary<string, string>? equipped,
        IReadOnlyList<string>? metModels, int? invisibleGlassesSet, string outputRoot,
        IReadOnlySet<string> hostedPackRoots,
        int? emperorRingVariant, int? invisibleGlassesVariant, bool earringsShown,
        out List<(HostAccessory Host, string By)> claimedCarriersOut,
        IReadOnlySet<string>? hiddenAccessories = null, IReadOnlyDictionary<string, bool?>? heldSlots = null,
        IReadOnlyDictionary<string, string>? equippedParts = null, bool allowCarriers = true)
    {
        return new HostChooser(this, cutCode, equipCode, wearerCode, equipped, metModels, invisibleGlassesSet, outputRoot, hostedPackRoots, emperorRingVariant, invisibleGlassesVariant, earringsShown, hiddenAccessories, heldSlots, equippedParts, allowCarriers, allowEquipmentPartHosts).Run(out claimedCarriersOut);
    }

}
