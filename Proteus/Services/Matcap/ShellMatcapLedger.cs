using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services.Matcap;

/// <summary>
/// One shell build's row-matcap companions (plan overlay-row-matcap D16, D17, D19, D20): staged beside their shells,
/// taken out of a host they come out empty or unsafe on (remembered), published only from a final model, and once every
/// host is built, the cut each shell's held normal opens on. Pure bookkeeping over the hosts' layer lists: the file writes
/// and the verdict keys come in as callbacks, so every decision here is testable without a game.
/// </summary>
internal sealed class ShellMatcapLedger
{
    /// <summary>A staged companion whose host has not been built yet.</summary>
    internal const string Pending = "pending";

    /// <summary>A companion staged beside its shell: everything it needs, nothing written until its host's model is final.</summary>
    internal sealed class Staged
    {
        public required int MainLayerIdx { get; init; }
        public required int Host { get; init; }
        public required ShellMatcapPick Pick { get; init; }
        public required (string Mod, string? Group, string? Option) Owner { get; init; }
        /// <summary>The companion's material as the model stores it (leading slash).</summary>
        public required string Material { get; init; }
        public string MatGamePath { get; init; } = "";
        public char Disk { get; init; }
        public string TexPrefix { get; init; } = "";
        public byte[] Norm { get; init; } = [];
        public required int Size { get; init; }
        public byte[] Mcap { get; init; } = [];
        public int McapSide { get; init; }
        public byte[] Mtrl { get; init; } = [];
        public required BitMask Row { get; init; }
        public required BitMask SeeThrough { get; init; }
        public BitMask? ToeRegion { get; init; }
        public int RowTexels { get; init; }
        /// <summary>The shell it lies beneath, as the model stores it; set once the shell is named.</summary>
        public string MainMaterial { get; set; } = "";
        public string MainMatGamePath { get; set; } = "";
        /// <summary>The shell's held normal, which the cut is handed to.</summary>
        public SecondSkinService.DeferredShellNormal? MainNormal { get; set; }
        /// <summary>The shell's material with the cut's threshold, for cutout alpha (D14); null when not needed.</summary>
        public byte[]? MainMtrlCut { get; set; }
        /// <summary>In the host's final model and written: the shell may be cut.</summary>
        public bool Published { get; set; }
        /// <summary>What each redirect its publish set held before (null: none), so a later fallback can put it back.</summary>
        public Dictionary<string, string?>? Replaced { get; set; }
        /// <summary><see cref="Pending"/> until its host is built; then a <see cref="ShellMatcapStatus"/>.</summary>
        public string Status { get; set; } = Pending;
        public int Kept { get; set; }
        /// <summary>The footprint this companion's host build reported, as kept for the combine (replaced on a rebuild).</summary>
        public MatcapFootprint? Footprint { get; set; }
    }

    private readonly List<Staged> staged = new();
    private readonly List<ShellMatcapOutcome> outcomes = new();
    /// <summary>Per main material: every host's footprint, built or from a cached verdict (D20); never unioned early.</summary>
    private readonly Dictionary<string, List<MatcapFootprint>> footprints = new(StringComparer.Ordinal);

    public IReadOnlyList<Staged> Companions => staged;
    public IReadOnlyList<ShellMatcapOutcome> Outcomes => outcomes;
    public IReadOnlyList<MatcapFootprint> FootprintsOf(string mainMaterial)
        => footprints.TryGetValue(mainMaterial, out var l) ? l : [];

    public void Report((string Mod, string? Group, string? Option) owner, ShellMatcapPick pick, string status,
                       int rowTexels = 0, int cut = 0, int triangles = 0)
        => outcomes.Add(new ShellMatcapOutcome(owner.Mod, owner.Group, owner.Option, pick.Row, pick.Sub, pick.Image,
                                               status, rowTexels, cut, triangles));

    public void Add(Staged s) => staged.Add(s);

    /// <summary>
    /// Which placed shells ask for a companion (D6, D10, D12): one group per main material, and the placed shells whose
    /// matcap can't draw, with why. A mask shell, or a shell with no pick, is never read; an unplaced shell is not reported
    /// (its own drop is).
    /// </summary>
    public static (List<IReadOnlyList<int>> Groups, List<(int Layer, string Status)> Refused) PlanGroups(
        IReadOnlyList<ResolvedOverlay> overlays, IReadOnlySet<int> placed)
    {
        var groups = new List<IReadOnlyList<int>>();
        var refused = new List<(int, string)>();
        for (int i = 0; i < overlays.Count; i++)
        {
            var ov = overlays[i];
            if (ov.MatcapPick is not { } pick || ov.Descriptor.IsMaskShell || !placed.Contains(i)) continue;
            if (ShellMatcap.Applies(ov.Descriptor, pick) is { } why) { refused.Add((i, why)); continue; }
            // One layer's material lives on one host, so a material group is that one layer.
            groups.Add([i]);
        }
        return (groups, refused);
    }

    /// <summary>Why a shell's textures leave nothing to stage (D17), or null when they do.</summary>
    public static string? StageRefusal(SecondSkinService.DeferredShellNormal n)
    {
        if (n.MatcapRow == null || n.MatcapSee == null || n.CompanionNorm == null)
            return n.MatcapRow != null && n.MatcapRowTexels == 0 ? ShellMatcapStatus.RowEmpty : ShellMatcapStatus.Failed;
        return n.MatcapRowTexels == 0 ? ShellMatcapStatus.RowEmpty : null;
    }

    private static int RemoveFrom(List<SecondSkinLayer> layers, Staged c)
        => layers.RemoveAll(l => string.Equals(l.MaterialName, c.Material, StringComparison.Ordinal));

    private void AddFootprint(string mainMaterial, MatcapFootprint f)
    {
        if (!footprints.TryGetValue(mainMaterial, out var list)) footprints[mainMaterial] = list = new();
        list.Add(f);
    }

    /// <summary>
    /// Before host <paramref name="h"/> is built (D19): a companion a remembered verdict says comes out empty or unsafe is
    /// taken out of <paramref name="layers"/> — so the host builds, or reuses, its no-companion model — and its Denied
    /// still counts towards the cut. Returns how many were taken out.
    /// </summary>
    public int ApplyCachedVerdicts(int h, List<SecondSkinLayer> layers, CompanionVerdictCache cache, Func<Staged, string?> key)
    {
        int n = 0;
        foreach (var c in staged.Where(c => c.Host == h && c.Status == Pending))
        {
            if (key(c) is not { } k || !cache.TryGet(k, out var v)) continue;
            RemoveFrom(layers, c);
            c.Status = v.Status;
            AddFootprint(c.MainMaterial, new MatcapFootprint(null, v.Denied, v.Size, 0, v.Rejected,
                                                             v.Status == ShellMatcapStatus.UvUnsafe));
            n++;
        }
        return n;
    }

    /// <summary>
    /// After host <paramref name="h"/>'s build (D16): every footprint is kept for the combine; a companion that came out
    /// empty or unsafe is remembered and taken out of <paramref name="layers"/>, and the caller rebuilds. Returns whether
    /// any was taken out.
    /// </summary>
    public bool DropEmpty(int h, List<SecondSkinLayer> layers, SecondSkinWriter.MatcapReport report,
                          CompanionVerdictCache cache, Func<Staged, string?> key)
    {
        bool dropped = false;
        foreach (var c in staged.Where(c => c.Host == h && c.Status == Pending))
        {
            if (!layers.Any(l => string.Equals(l.MaterialName, c.Material, StringComparison.Ordinal))) continue;
            if (!report.Footprints.TryGetValue(c.MainMaterial, out var fp))
            {
                // The shell it lies beneath drew nothing on this host: nothing to lie under.
                RemoveFrom(layers, c);
                c.Status = ShellMatcapStatus.NothingDrawable;
                dropped = true;
                continue;
            }
            AddFootprint(c.MainMaterial, fp);
            c.Footprint = fp;
            if (fp.Unsafe || fp.Kept == 0)
            {
                var status = fp.Unsafe ? ShellMatcapStatus.UvUnsafe : ShellMatcapStatus.NothingDrawable;
                if (key(c) is { } k)
                    cache.Put(k, new CompanionVerdictCache.Verdict(status, fp.Unsafe ? null : fp.Denied, fp.Size, fp.Rejected));
                RemoveFrom(layers, c);
                c.Status = status;
                dropped = true;
            }
            else
            {
                c.Kept = fp.Kept;
                c.Status = ShellMatcapStatus.Drawn;
            }
        }
        return dropped;
    }

    /// <summary>
    /// Host <paramref name="h"/> was built again (a companion taken out moves the layers above it, and with them the shell's
    /// push and toe-cap rim): each surviving companion's footprint is replaced by the one the rebuilt model — the model that
    /// is served — reports, so the cut never opens where the rebuilt companion no longer lies. A survivor not yet published
    /// that now comes out empty or unsafe is taken out like any other (returns true: the caller rebuilds again); a
    /// published one keeps its place and its new footprint decides the cut.
    /// </summary>
    public bool Refresh(int h, List<SecondSkinLayer> layers, SecondSkinWriter.MatcapReport report,
                        CompanionVerdictCache cache, Func<Staged, string?> key)
    {
        bool dropped = false;
        foreach (var c in staged.Where(c => c.Host == h && c.Status == ShellMatcapStatus.Drawn))
        {
            if (!layers.Any(l => string.Equals(l.MaterialName, c.Material, StringComparison.Ordinal))) continue;
            if (footprints.TryGetValue(c.MainMaterial, out var list) && c.Footprint != null)
                list.RemoveAll(f => ReferenceEquals(f, c.Footprint));
            c.Footprint = null;
            report.Footprints.TryGetValue(c.MainMaterial, out var fp);
            if (fp != null)
            {
                AddFootprint(c.MainMaterial, fp);
                c.Footprint = fp;
            }
            if (fp != null && !fp.Unsafe && fp.Kept > 0)
            {
                c.Kept = fp.Kept;
                continue;
            }
            c.Kept = 0;
            if (c.Published) continue;   // its cut comes out empty (Finish reports it) — its files are already out
            var status = fp?.Unsafe == true ? ShellMatcapStatus.UvUnsafe : ShellMatcapStatus.NothingDrawable;
            if (fp != null && key(c) is { } k)
                cache.Put(k, new CompanionVerdictCache.Verdict(status, fp.Unsafe ? null : fp.Denied, fp.Size, fp.Rejected));
            RemoveFrom(layers, c);
            c.Status = status;
            dropped = true;
        }
        return dropped;
    }

    /// <summary>
    /// Host <paramref name="h"/>'s model is final: write each companion it draws through <paramref name="write"/> (files
    /// and redirects, all or nothing). One that can't be written is taken out of <paramref name="layers"/> and the caller
    /// rebuilds without it (D17). Returns whether any was taken out.
    /// </summary>
    public bool Publish(int h, List<SecondSkinLayer> layers, Func<Staged, bool> write)
        => PublishCore(h, layers, write);

    /// <summary>
    /// Put back every redirect host <paramref name="h"/>'s published companions set (theirs removed, the shell's own
    /// material back on its uncut file), before <see cref="FailAll"/> builds the host as if it had no matcap (AC-7).
    /// </summary>
    public void RestoreRedirects(int h, IDictionary<string, string> redirects)
    {
        foreach (var c in staged.Where(c => c.Host == h && c.Published && c.Replaced != null))
        {
            foreach (var (key, was) in c.Replaced!)
            {
                if (was == null) redirects.Remove(key);
                else redirects[key] = was;
            }
            c.Replaced = null;
        }
    }

    /// <summary>
    /// Building host <paramref name="h"/> with its companions threw: every companion still in <paramref name="layers"/> is
    /// taken out and reported failed (a published one too: its shell is then not cut), so the caller can build the host as
    /// it would be with no matcap at all (AC-7). Returns whether any was taken out; false means the failure is not theirs.
    /// </summary>
    public bool FailAll(int h, List<SecondSkinLayer> layers)
    {
        bool dropped = false;
        foreach (var c in staged.Where(c => c.Host == h))
        {
            if (!layers.Any(l => l.MaterialName == c.Material)) continue;
            RemoveFrom(layers, c);
            c.Published = false;
            c.Status = ShellMatcapStatus.Failed;
            dropped = true;
        }
        return dropped;
    }

    private bool PublishCore(int h, List<SecondSkinLayer> layers, Func<Staged, bool> write)
    {
        bool dropped = false;
        foreach (var c in staged.Where(c => c.Host == h && c.Status == ShellMatcapStatus.Drawn && !c.Published))
        {
            bool ok;
            try { ok = write(c); }
            catch (Exception) { ok = false; }
            if (ok) { c.Published = true; continue; }
            RemoveFrom(layers, c);
            c.Status = ShellMatcapStatus.Failed;
            dropped = true;
        }
        return dropped;
    }

    /// <summary>
    /// The cut for one companion's shell (D15, D20): only for a companion in a built host's final model, and only from a
    /// usable combined footprint at the shell's own size. Null = the shell stays whole.
    /// </summary>
    public static BitMask? CutFor(Staged c, bool hostBuilt, IReadOnlyList<MatcapFootprint> fps)
    {
        if (!c.Published || !hostBuilt || fps.Count == 0) return null;
        var cut = ShellMatcap.CombineFootprints(fps);
        return cut != null && cut.Size == c.Size && !cut.IsEmpty() ? cut : null;
    }

    /// <summary>
    /// After <see cref="Finish"/>: a published companion whose shell ends up uncut (nothing left to open, or its host never
    /// built) puts the shell's own material back on its uncut file, so the overlay is as it was (AC-7) — the cutout-alpha
    /// threshold the cut material carries only belongs over an opened normal. The companion's own redirects stay: its mesh is
    /// in the served model.
    /// </summary>
    public void RestoreUncutMains(IDictionary<string, string> redirects)
    {
        foreach (var c in staged.Where(c => c.Published && c.Status != ShellMatcapStatus.Drawn && c.Replaced != null))
        {
            if (c.MainMtrlCut == null || !c.Replaced!.TryGetValue(c.MainMatGamePath, out var was)) continue;
            // Only while the shell is still redirected: a host whose model could not be written has had its materials'
            // redirects taken out, and none comes back for a model the game doesn't have.
            if (!redirects.ContainsKey(c.MainMatGamePath)) continue;
            if (was == null) redirects.Remove(c.MainMatGamePath);
            else redirects[c.MainMatGamePath] = was;
            c.Replaced.Remove(c.MainMatGamePath);
        }
    }

    /// <summary>
    /// Every host is built: hand each shell's held normal its cut, and report every companion's outcome (D13). A companion
    /// left <see cref="Pending"/> (its host never built) reports as failed.
    /// </summary>
    public void Finish(IReadOnlySet<int> builtHosts)
    {
        foreach (var c in staged)
        {
            var fps = FootprintsOf(c.MainMaterial);
            bool hostBuilt = builtHosts.Contains(c.Host);
            var cut = CutFor(c, hostBuilt, fps);
            // The texels the cut opens, counted the way ApplyCut counts them: one that opens none leaves the shell whole.
            int cutTexels = cut != null ? ShellMatcap.ApplyCut(null, c.Size, c.Row, cut) : 0;
            if (cutTexels == 0) cut = null;
            if (cut != null && c.MainNormal != null)
            {
                c.MainNormal.MatcapCut = cut;
                c.MainNormal.MatcapRowForCut = c.Row;
            }
            // Published, but its host's model never made it out (a write or rebuild threw): failed, not "nothing drawable".
            else if (!hostBuilt && c.Status == ShellMatcapStatus.Drawn) c.Status = ShellMatcapStatus.Failed;
            else if (c.Status == ShellMatcapStatus.Drawn)
                c.Status = fps.Any(f => f.Unsafe) ? ShellMatcapStatus.UvUnsafe : ShellMatcapStatus.NothingDrawable;
            if (c.Status == Pending) c.Status = ShellMatcapStatus.Failed;
            Report(c.Owner, c.Pick, c.Status, c.RowTexels, cutTexels, cut != null ? c.Kept : 0);
        }
    }
}
