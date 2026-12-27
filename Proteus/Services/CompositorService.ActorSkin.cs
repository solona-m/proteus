using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Proteus.Services.ActorHost;

namespace Proteus.Services;

using static Proteus.Services.InertModDiagnosis;
using static Proteus.Services.OverlayBlend;

public partial class CompositorService
{
    internal sealed record ActorSkinOutcome(
        IReadOnlyDictionary<string, string> Redirects,
        int MaterialsComposited,
        int WriteFailures);

    private sealed record ActorSkinBaseScope(Func<string, string?> Resolve);
    private static readonly AsyncLocal<ActorSkinBaseScope?> _actorSkinBaseScope = new();

    /// <summary>
    /// Composite the plan's Skin layers onto the actor's own body materials, using the original local route's
    /// MaterialComposite / OverlayBlendPass (including its claims, prints, masks, skin-tone suppression and order) but
    /// resolving every base from the actor's captured resource map and writing into the actor's output root. The local
    /// player's upstream cache, composer state and publish pipeline are never touched. Gear AO is outside this first
    /// pass; Gear layers themselves are still built by SecondSkinService.Build.
    /// </summary>
    internal ActorSkinOutcome ComposeActorSkin(ActorHostPlan plan, IReadOnlySet<string> activeMaterials,
        bool wearerIsMan, Func<string, string?> resolveBase, Guid collectionId, string outputRoot)
    {
        var byMaterial = ActorHostOverlayLayout.GroupSkinByMaterial(plan, activeMaterials);
        if (byMaterial.Count == 0)
            return new ActorSkinOutcome(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), 0, 0);

        var run = new CompositeRun(this, CancellationToken.None, 0, force: true, skinFingerprintAuthoritative: false,
            new RefreshTimeline(Environment.TickCount64, 0, "actor-skin"));
        var previous = _actorSkinBaseScope.Value;
        _actorSkinBaseScope.Value = new ActorSkinBaseScope(renderer => resolveBase(renderer));
        try { return run.RunActorSkin(plan, byMaterial, activeMaterials, wearerIsMan, collectionId, outputRoot); }
        finally { _actorSkinBaseScope.Value = previous; }
    }

    private sealed partial class CompositeRun
    {
        private bool actorSkinOnly;

        /// <summary>
        /// Actor-scoped entry into the original MaterialComposite pass. It fills only the run state the material pass
        /// reads, resolves masks from the actor's collection, applies the original SortStacks / InheritMaskColorsets rules,
        /// and returns the redirects rooted in the actor output directory. No local publish gate, redraw, shell, AO or
        /// player-scoped state is involved.
        /// </summary>
        internal ActorSkinOutcome RunActorSkin(ActorHostPlan plan,
            Dictionary<string, List<(OverlayEntry Entry, ResolvedOverlay Overlay)>> byMaterial,
            IReadOnlySet<string> activeMaterials, bool wearerIsMan, Guid collectionId, string outputRoot)
        {
            actorSkinOnly = true;
            this.byMaterial = byMaterial;
            this.entries = plan.Overlays.Select(o => o.Entry)
                .DistinctBy(e => e.ModDirectory, StringComparer.OrdinalIgnoreCase)
                .OrderBy(e => e.Priority)
                .ThenBy(e => e.ModDirectory, StringComparer.OrdinalIgnoreCase)
                .ToList();
            this.allOverlays = plan.Overlays.Select(p => (p.Entry, p.Overlay)).ToList();
            this.gearOverlays = plan.ShellOverlays.Select(p => (p.Entry, p.Overlay)).ToList();
            this.colorOverride = null;
            this.gearOverride = null;
            this.stackOverride = null;
            this.activeMtrl = activeMaterials.ToHashSet(StringComparer.OrdinalIgnoreCase);
            this.activeBodyTypes = this.activeMtrl
                .Select(UVRemapService.InferBodyType)
                .Where(t => t != null)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)!;
            this.wearerIsMan = wearerIsMan;
            this.menMapsReady = false;
            this.mensRoutesLogged = new HashSet<MensRoute>();
            this.menOffMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            this.menAoExcluded = new HashSet<string>();
            this.facePlan = FaceUvPlan.Empty;
            this.faceDoubledMaterials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            this.toeCaps = ToeCapSnapshot.Empty;
            this.toeCapMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            this.wearingMirroredBody = false;
            this.unmirrorMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            this.asymmetricNotWorn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            this.capNarrowedMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            this.womensPlan = WomensArtOnMen.SkinPlan.Empty;
            this.texturesDir = Path.Combine(outputRoot, "textures");
            this.skinMaterialsDir = Path.Combine(outputRoot, "materials");
            Directory.CreateDirectory(texturesDir);
            Directory.CreateDirectory(skinMaterialsDir);
            this.redirects = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            this.skinGlow = new ConcurrentDictionary<(string, string?, string?), List<Proteus.Interop.SkinGlowTarget>>();
            this.contributions = new ConcurrentDictionary<string, ChannelContribution>(StringComparer.OrdinalIgnoreCase);
            this.texturesPatched = 0;
            this.skinWriteFailures = 0;
            this.prefetchIssued = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            this.prefetchGate = new SemaphoreSlim(1, 1);

            this.maskPathsByMod = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            this.maskAssetsByMod = new Dictionary<string, List<(string MaskPath, string? NormalPath, string? IndexPath)>>(
                StringComparer.OrdinalIgnoreCase);
            this.maskRowsByMod = new Dictionary<string, Dictionary<int, ColorTableRowOverride>>(StringComparer.OrdinalIgnoreCase);
            this.maskDescByMod = new Dictionary<string, OverlayDescriptor>(StringComparer.OrdinalIgnoreCase);
            this.maskFallbackRows = new Dictionary<string, Dictionary<int, ColorTableRowOverride>>(StringComparer.OrdinalIgnoreCase);
            this.maskShellMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            this.combinedMaskCache = new ConcurrentDictionary<(string mod, int w, int h, string bodyType), (byte[] W, byte[] T)?>();

            foreach (var entry in entries)
            {
                var masks = compositor.discovery.ResolveActiveMasks(entry, collectionId);
                if (masks.Count > 0) maskPathsByMod[entry.ModDirectory] = masks;
                var assets = compositor.discovery.ResolveActiveMaskAssets(entry, collectionId)
                    .Where(a => a.NormalPath != null || a.IndexPath != null).ToList();
                if (assets.Count > 0) maskAssetsByMod[entry.ModDirectory] = assets;
                if (MaskRowsFor(entry) is { Count: > 0 } rows)
                    maskRowsByMod[entry.ModDirectory] = BuildRowDict(rows);
                if (MaskDescriptorFor(entry) is { } desc)
                    maskDescByMod[entry.ModDirectory] = desc;
            }

            // Reproduce the local stack order before the material pass, and inherit a mask colourset from the topmost
            // painter of the same mod exactly as the local route does. maskShellMods stays empty on this first pass: the
            // actor shell build does not yet carry dedicated mask shells, so masks are handled on the skin material
            // rather than being skipped.
            SortStacks();
            InheritMaskColorsets();

            var compress = compositor.config.EnableCompression && compositor.textureLoader.CompressionAffordable();
            var encSalt = compress ? (TextureLoader.NativeEncoderAvailable ? 1 : 2) : 0;
            Parallel.ForEach(byMaterial, new ParallelOptions { MaxDegreeOfParallelism = 4 },
                kvp => new MaterialComposite(this, kvp, compress, encSalt).Run());

            var absolute = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (gamePath, rel) in redirects)
                absolute[gamePath] = Path.IsPathRooted(rel) ? rel : Path.GetFullPath(Path.Combine(outputRoot, rel));

            compositor.log.Information("[Proteus] actor skin: {0} material(s), {1} redirect(s), write failures={2}",
                byMaterial.Count, absolute.Count, skinWriteFailures);
            return new ActorSkinOutcome(absolute, byMaterial.Count, skinWriteFailures);
        }
    }
}
