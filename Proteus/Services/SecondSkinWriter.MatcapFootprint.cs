using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services.Matcap;

namespace Proteus.Services;

/// <summary>
/// Row-matcap companions (plan overlay-row-matcap D4, D16, D20). A companion layer (<see cref="SecondSkinLayer.MatcapFor"/>)
/// lies one layer beneath an overlay shell on the game's matcap shader. It is emitted AFTER that shell, from the shell's own
/// kept triangles, so it shares every decision the shell made (coverage, the toe cap's cut and drop, join flaps, hidden
/// submeshes) — the toe cap's plan is the very one the shell used. Of those triangles it keeps only the ones the majority
/// rule allows: touching at least as many row texels as see-through texels inside the shell's UV islands, and no toe texel,
/// judged at the sheet's own resolution on the triangle grown by one texel. Where a kept triangle's art is see-through the
/// matcap shows there; the cut never opens such a texel. The footprint it reports says where the shell may be cut open.
/// </summary>
public static partial class SecondSkinWriter
{
    /// <summary>Per companion, keyed by the shell it lies beneath (its <see cref="SecondSkinLayer.MatcapFor"/>).</summary>
    public sealed class MatcapReport
    {
        public Dictionary<string, MatcapFootprint> Footprints { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>A triangle bigger than this many texels at the sheet's size cannot be judged; the layer is unsafe.</summary>
    internal const long MatcapMaxTriangleTexels = 1L << 18;

    /// <summary>One shell mesh as it was emitted: its UVs, the triangles past coverage, the ones kept, the ones added.</summary>
    private sealed class MatcapMeshRecord
    {
        public required Source Src { get; init; }
        public required int M { get; init; }
        public required SecondSkinLayer? Cov { get; init; }
        public (float U, float V)[] Uv = [];
        /// <summary>Past the coverage gate, before the toe cap cut or dropped anything: (submesh, ordinal, corners).</summary>
        public readonly List<(int Su, int Ord, ushort A, ushort B, ushort C)> PreCap = new();
        /// <summary>The plain triangles the shell kept.</summary>
        public readonly List<(int Su, int Ord, ushort A, ushort B, ushort C)> Final = new();
        /// <summary>Triangles the shell added (the generated cap, closed sockets): never under a companion, never cut.</summary>
        public readonly List<(ushort A, ushort B, ushort C)> Extra = new();
        /// <summary>
        /// Plain triangles the toe cap reached — a corner on the cut's lip (welded to the cap's rim) or moved by the cap.
        /// The companion never re-solves the cap, so it would not follow them: never under a companion, never cut.
        /// </summary>
        public readonly HashSet<(int Su, int Ord)> CapReached = new();
        /// <summary>
        /// The shell's triangles the authored cap's weld changed (a corner moved, re-UV'd or added), with the UVs they are
        /// drawn with: they sample the sheet, nothing lies beneath them, so they are never cut.
        /// </summary>
        public readonly List<((float U, float V) A, (float U, float V) B, (float U, float V) C)> Welded = new();
    }

    /// <summary>Everything the shell beneath which a companion lies emitted.</summary>
    private sealed class MatcapMainRecord
    {
        public readonly List<MatcapMeshRecord> Meshes = new();
        /// <summary>The authored cap's UV plans as the shell grafted them, with the coverage that trimmed them.</summary>
        public readonly List<(CapUvPlan Plan, SecondSkinLayer? CapDef)> Caps = new();
        /// <summary>
        /// Every triangle the grafted cap's meshes draw, as written (its rim split included), with the UVs read back from
        /// the written stream: they sample the sheet with nothing beneath them, so they are never cut.
        /// </summary>
        public readonly List<((float U, float V) A, (float U, float V) B, (float U, float V) C)> CapDrawn = new();
        public float Push;
    }

    private sealed partial class ShellBuild
    {
        /// <summary>Records of the shells a companion lies beneath, by material name; null when no layer is a companion.</summary>
        private Dictionary<string, MatcapMainRecord>? matcapMains;

        /// <summary>The shell being recorded right now (set around its emission), or null.</summary>
        private MatcapMainRecord? matcapRecording;

        private MatcapReport? matcapReport;

        /// <summary>The order layers are emitted in: a companion straight after the shell it lies beneath.</summary>
        private IEnumerable<ushort> MatcapEmissionOrder()
        {
            var companionOf = new Dictionary<string, ushort>(StringComparer.Ordinal);
            for (ushort l = 0; l < layers.Count; l++)
                if (layers[l].MatcapFor is { } main) companionOf[main] = l;
            matcapMains = companionOf.Count == 0 ? null : companionOf.Keys.ToDictionary(k => k, _ => new MatcapMainRecord(), StringComparer.Ordinal);
            for (ushort l = 0; l < layers.Count; l++)
            {
                if (layers[l].MatcapFor != null)
                {
                    // A companion whose shell is not in this build emits nothing.
                    if (!layers.Any(x => string.Equals(x.MaterialName, layers[l].MatcapFor, StringComparison.Ordinal)))
                        matcapReport?.Footprints.TryAdd(layers[l].MatcapFor!, new MatcapFootprint(null, null, layers[l].MatcapRow?.Size ?? 0, 0, 0, false));
                    continue;
                }
                yield return l;
                if (companionOf.TryGetValue(layers[l].MaterialName, out var comp)) yield return comp;
            }
        }

        /// <summary>The shell <paramref name="layer"/> is a companion of has been emitted: judge and emit the companion.</summary>
        private void EmitCompanion(ushort layer)
        {
            var def = layers[layer];
            var mainName = def.MatcapFor!;
            if (matcapMains == null || !matcapMains.TryGetValue(mainName, out var rec)
                || def.MatcapRow is not { } row || def.MatcapSeeThrough is not { } see)
            {
                matcapReport?.Footprints.TryAdd(mainName, new MatcapFootprint(null, null, def.MatcapRow?.Size ?? 0, 0, 0, false));
                return;
            }
            var fp = JudgeCompanion(rec, row, see, def.MatcapToeRegion, out var keep, diag);
            matcapReport?.Footprints[mainName] = fp;
            diag?.Invoke($"row matcap beneath {mainName}: kept {fp.Kept}, rejected {fp.Rejected} row triangle(s)"
                       + (fp.Unsafe ? " — UVs unsafe, nothing drawn" : ""));
            if (fp.Unsafe || fp.Kept == 0) return;

            float push = (BaseOffset + LayerSeparation * layer) * def.PushScale;
            footLift = FootLiftOf(layer, def.PushScale);
            ushort matIndex = (ushort)(baseMatCount + layer);
            foreach (var mesh in rec.Meshes)
            {
                if (!keep.TryGetValue(mesh, out var set) || set.Count == 0) continue;
                // The shell's own coverage definition: the same UVs and nail beds as the shell; never its toe cap, whose
                // triangles the companion does not keep.
                EmitMesh(mesh.Src, mesh.M, matIndex, push, preserve: false, cov: mesh.Cov, matcapKeep: set);
            }
        }

        /// <summary>
        /// The majority rule (D4, loosened by the owner) over one shell's record: which plain triangles the companion keeps, per mesh, as
        /// (submesh &lt;&lt; 32 | ordinal); and the footprint (D4 d).
        /// </summary>
        private static MatcapFootprint JudgeCompanion(MatcapMainRecord rec, BitMask row, BitMask see, BitMask? toe,
                                                      out Dictionary<MatcapMeshRecord, HashSet<long>> keep,
                                                      Action<string>? diag = null)
        {
            keep = new Dictionary<MatcapMeshRecord, HashSet<long>>();
            int size = row.Size;
            MatcapFootprint Unsafe(string kind, int mesh, (float U, float V) a, (float U, float V) b, (float U, float V) c)
            {
                diag?.Invoke($"row matcap: {kind} triangle of mesh {mesh} has UVs no companion can be judged on "
                           + $"(({a.U:0.####},{a.V:0.####}) ({b.U:0.####},{b.V:0.####}) ({c.U:0.####},{c.V:0.####}), sheet {size})");
                return new MatcapFootprint(null, null, size, 0, 0, true);
            }
            (float U, float V) At((float U, float V)[] uv, ushort i) => i < uv.Length ? uv[i] : (float.NaN, float.NaN);

            // (a) the guard: every triangle the shell drew from the sheet must be judgeable.
            int mi = 0;
            foreach (var mesh in rec.Meshes)
            {
                foreach (var t in mesh.PreCap)
                    if (!MatcapUvSafe(mesh.Uv, t.A, t.B, t.C, size)) return Unsafe("plain", mi, At(mesh.Uv, t.A), At(mesh.Uv, t.B), At(mesh.Uv, t.C));
                foreach (var t in mesh.Extra)
                    if (!MatcapUvSafe(mesh.Uv, t.A, t.B, t.C, size)) return Unsafe("added", mi, At(mesh.Uv, t.A), At(mesh.Uv, t.B), At(mesh.Uv, t.C));
                foreach (var (a, b, c) in mesh.Welded)
                    if (!SecondSkinWriter.MatcapUvSafe(a, b, c, size)) return Unsafe("welded", mi, a, b, c);
                mi++;
            }
            foreach (var (a, b, c) in rec.CapDrawn)
                if (!SecondSkinWriter.MatcapUvSafe(a, b, c, size)) return Unsafe("toe-cap", -1, a, b, c);
            var capTris = new List<((float U, float V) A, (float U, float V) B, (float U, float V) C)>();
            foreach (var (plan, capDef) in rec.Caps)
            {
                var uv = plan.Uv;
                for (int f = 0; f * 3 + 2 < plan.Corner.Length; f++)
                {
                    int a = plan.Corner[f * 3], b = plan.Corner[f * 3 + 1], c = plan.Corner[f * 3 + 2];
                    if (a >= uv.Length || b >= uv.Length || c >= uv.Length) continue;
                    if (capDef?.Coverage != null && !AnyVisible(capDef, uv[a], uv[b], uv[c])) continue;
                    if (!SecondSkinWriter.MatcapUvSafe(uv[a], uv[b], uv[c], size)) return Unsafe("cap-plan", -1, uv[a], uv[b], uv[c]);
                    capTris.Add((uv[a], uv[b], uv[c]));
                }
            }

            // (b) the island: every texel whose centre a triangle the shell samples the sheet with covers.
            var island = new BitMask(size);
            foreach (var mesh in rec.Meshes)
            {
                foreach (var t in mesh.PreCap) RasterCentres(island, mesh.Uv[t.A], mesh.Uv[t.B], mesh.Uv[t.C]);
                foreach (var t in mesh.Extra) RasterCentres(island, mesh.Uv[t.A], mesh.Uv[t.B], mesh.Uv[t.C]);
                foreach (var (a, b, c) in mesh.Welded) RasterCentres(island, a, b, c);
            }
            foreach (var (a, b, c) in capTris) RasterCentres(island, a, b, c);
            foreach (var (a, b, c) in rec.CapDrawn) RasterCentres(island, a, b, c);

            // (c) per plain triangle the shell kept, (d) the footprint.
            var allowed = new BitMask(size);
            var denied = new BitMask(size);
            int kept = 0, rejected = 0;
            foreach (var mesh in rec.Meshes)
            {
                HashSet<long>? set = null;
                foreach (var t in mesh.Final)
                {
                    var (a, b, c) = (mesh.Uv[t.A], mesh.Uv[t.B], mesh.Uv[t.C]);
                    if (mesh.CapReached.Contains((t.Su, t.Ord)))
                    {
                        ForEachTouched(a, b, c, size, 1.0, i => denied[i] = true);
                        continue;
                    }
                    // The majority rule: a triangle is kept when at least as many of its texels are on the row as see through,
                    // and none is on the toes. A lace or a soft-edged print has no wholly solid triangle, so the strict rule
                    // (none see-through) drew nothing on it; the price is a faint edge of matcap where the art is sheer.
                    int nRow = 0, nBad = 0, nToe = 0;
                    ForEachTouched(a, b, c, size, 1.0, i =>
                    {
                        if (row[i]) nRow++;
                        if (see[i] && (island[i] || (toe != null && toe[i]))) nBad++;
                        if (toe != null && toe[i]) nToe++;
                    });
                    if (nRow == 0) continue;
                    if (nToe == 0 && nRow >= nBad)
                    {
                        (set ??= new HashSet<long>()).Add(((long)t.Su << 32) | (uint)t.Ord);
                        RasterCentres(allowed, a, b, c);
                        kept++;
                    }
                    else
                    {
                        ForEachTouched(a, b, c, size, 1.0, i => denied[i] = true);
                        rejected++;
                    }
                }
                if (set != null) keep[mesh] = set;
                // What the shell added is never under a companion: the cut must not open there.
                foreach (var t in mesh.Extra) ForEachTouched(mesh.Uv[t.A], mesh.Uv[t.B], mesh.Uv[t.C], size, 1.0, i => denied[i] = true);
                foreach (var (a, b, c) in mesh.Welded) ForEachTouched(a, b, c, size, 1.0, i => denied[i] = true);
            }
            // The grafted cap samples the sheet too, and has nothing beneath it.
            foreach (var (a, b, c) in capTris) ForEachTouched(a, b, c, size, 1.0, i => denied[i] = true);
            foreach (var (a, b, c) in rec.CapDrawn) ForEachTouched(a, b, c, size, 1.0, i => denied[i] = true);

            return new MatcapFootprint(allowed, denied, size, kept, rejected, false);
        }

        /// <summary>The (a) guard for a triangle in a mesh's UVs.</summary>
        private static bool MatcapUvSafe((float U, float V)[] uv, ushort a, ushort b, ushort c, int size)
            => a < uv.Length && b < uv.Length && c < uv.Length && SecondSkinWriter.MatcapUvSafe(uv[a], uv[b], uv[c], size);
    }

    /// <summary>
    /// The (a) guard (EDGE-30): finite, within <see cref="MatcapRowCut.MaxUvTiles"/> tiles, narrower than a whole tile on
    /// each axis, and small enough to rasterise. Computed in doubles.
    /// </summary>
    internal static bool MatcapUvSafe((float U, float V) a, (float U, float V) b, (float U, float V) c, int size)
    {
        double[] us = [a.U, b.U, c.U], vs = [a.V, b.V, c.V];
        foreach (var x in us.Concat(vs))
            if (!double.IsFinite(x) || Math.Abs(x) > MatcapRowCut.MaxUvTiles) return false;
        double du = us.Max() - us.Min(), dv = vs.Max() - vs.Min();
        if (du >= 1.0 || dv >= 1.0) return false;
        double w = du * size + 4, h = dv * size + 4;
        return w * h <= MatcapMaxTriangleTexels;
    }

    /// <summary>Set every texel whose centre lies inside the triangle (wrapped indexing, unwrapped geometry).</summary>
    internal static void RasterCentres(BitMask mask, (float U, float V) a, (float U, float V) b, (float U, float V) c)
    {
        int size = mask.Size;
        double ax = a.U * (double)size, ay = a.V * (double)size;
        double bx = b.U * (double)size, by = b.V * (double)size;
        double cx = c.U * (double)size, cy = c.V * (double)size;
        double den = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy);
        if (Math.Abs(den) < 1e-12) return;
        int x0 = (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx))), x1 = (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx)));
        int y0 = (int)Math.Floor(Math.Min(ay, Math.Min(by, cy))), y1 = (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy)));
        if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > MatcapMaxTriangleTexels) return;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                double px = x + 0.5, py = y + 0.5;
                double w0 = ((by - cy) * (px - cx) + (cx - bx) * (py - cy)) / den;
                double w1 = ((cy - ay) * (px - cx) + (ax - cx) * (py - cy)) / den;
                double w2 = 1 - w0 - w1;
                if (w0 < -1e-9 || w1 < -1e-9 || w2 < -1e-9) continue;
                mask.SetAt(x, y);
            }
    }

    /// <summary>
    /// Every texel (wrapped index) whose square meets the triangle grown by <paramref name="grow"/> texels: a conservative
    /// raster. Each edge's half-plane is pushed out by the grow plus the texel's half-extent along that edge's normal, so
    /// no texel the grown triangle touches is missed (a few corner texels more are taken).
    /// </summary>
    internal static void ForEachTouched((float U, float V) a, (float U, float V) b, (float U, float V) c, int size,
                                        double grow, Action<int> visit)
    {
        double ax = a.U * (double)size, ay = a.V * (double)size;
        double bx = b.U * (double)size, by = b.V * (double)size;
        double cx = c.U * (double)size, cy = c.V * (double)size;
        int pad = (int)Math.Ceiling(grow) + 1;
        int x0 = (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx))) - pad, x1 = (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))) + pad;
        int y0 = (int)Math.Floor(Math.Min(ay, Math.Min(by, cy))) - pad, y1 = (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))) + pad;
        if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > MatcapMaxTriangleTexels * 4) return;

        double area = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
        bool degenerate = Math.Abs(area) < 1e-12;
        double sign = area >= 0 ? 1 : -1;
        // Edge (p→q) inward normal for a counter-clockwise (sign-corrected) triangle, unit length.
        (double Nx, double Ny, double D) Edge(double px, double py, double qx, double qy)
        {
            double ex = qx - px, ey = qy - py;
            double len = Math.Sqrt(ex * ex + ey * ey);
            if (len < 1e-12) return (0, 0, double.PositiveInfinity);
            double nx = -ey / len * sign, ny = ex / len * sign;
            return (nx, ny, nx * px + ny * py);
        }
        var e0 = Edge(ax, ay, bx, by);
        var e1 = Edge(bx, by, cx, cy);
        var e2 = Edge(cx, cy, ax, ay);
        bool Inside((double Nx, double Ny, double D) e, double px, double py)
            => double.IsPositiveInfinity(e.D)
            || e.Nx * px + e.Ny * py - e.D >= -(grow + 0.5 * (Math.Abs(e.Nx) + Math.Abs(e.Ny)));

        for (int y = y0; y <= y1; y++)
        {
            int wy = ((y % size) + size) % size;
            for (int x = x0; x <= x1; x++)
            {
                double px = x + 0.5, py = y + 0.5;
                if (!degenerate && (!Inside(e0, px, py) || !Inside(e1, px, py) || !Inside(e2, px, py))) continue;
                int wx = ((x % size) + size) % size;
                visit(wy * size + wx);
            }
        }
    }
}
