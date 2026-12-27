using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// A toe-cap mask over the toes alone, with no authored cap (#225). On Neolithe some rings near the slanted rim read one side
/// of the foot only: they come out narrow, and the full-width rings after them still have slots waiting at the rim.
/// </summary>
public class ToeCapToesOnlyTests(ITestOutputHelper o)
{
    private const int MaskSize = 512;

    /// <summary>Folded edges allowed, as a share of the cap's faces. Rue+, whose cap always built, has 1.07%.</summary>
    private const double FoldLimit = 0.02;

    [LocalDataFact(SecondSkinWriterVerbatimTests.NeolitheNeed)]
    [Trait("Plan", "AC-issue-sweep-e-12")]
    public void Neolithe_ToesOnly_Builds()
    {
        var parts = SecondSkinWriterVerbatimTests.Bodies.First(b => b.Body == "Neolithe").Parts;
        var (bytes, log) = BuildShell(parts);
        foreach (var line in log.Where(l => l.Contains("rings built again"))) o.WriteLine(line);
        SecondSkinWriterVerbatimTests.Validate(bytes);
        Assert.Contains(log, l => l.Contains("rings built again without 4 narrow ring(s): 13, 15, 17, 19, widest gap 2 steps"));
    }

    [LocalDataTheory(SecondSkinWriterVerbatimTests.NeolitheNeed, SecondSkinWriterVerbatimTests.BiboNeed,
                     SecondSkinWriterVerbatimTests.RueNeed)]
    [InlineData("Neolithe")]
    [InlineData("Bibo+")]
    [InlineData("Rue+")]
    [Trait("Plan", "AC-issue-sweep-e-12")]
    [Trait("Speed", "Slow")]
    public void ToesOnly_CapIsClosed_FoldsWithinLimit(string body)
    {
        var parts = SecondSkinWriterVerbatimTests.Bodies.First(b => b.Body == body).Parts;
        var feet = File.ReadAllBytes(parts[3]);
        var mask = GoldenTests.ToesMask(feet)!;

        // The writer solves each mesh by itself, so the measure does too.
        var faces = new List<int>();
        int meshes = SecondSkinWriter.Parse(feet).Lod0MeshCount;
        for (int m = 0; m < meshes; m++)
        {
            if (Solve(OnlyMesh(feet, m), mask) is not { } solved || solved.Plan.NewTriangles.Count == 0) continue;
            var cap = Measure(solved.Pos, solved.Plan);
            faces.Add(solved.Plan.NewTriangles.Count);
            o.WriteLine($"{body} mesh {m}: {solved.Plan.NewTriangles.Count} faces, {cap}");

            Assert.Equal(0, cap.ZeroArea);
            Assert.Equal(0, cap.Overused);
            Assert.Equal(0, cap.OpenAtMovedVertex);     // a hole in the cap itself
            Assert.Equal(0, cap.OffSimpleLoop);
            Assert.Equal(2, cap.OpenLoops);             // the sewn rim, once per foot
            Assert.True(cap.Folded <= FoldLimit * solved.Plan.NewTriangles.Count,
                        $"{cap.Folded} folded edges on {solved.Plan.NewTriangles.Count} faces");
        }

        // The caps measured above are the ones in the shell.
        var rebuilt = BuildShell(parts).Log.Select(l => Regex.Match(l, @"(\d+) triangles rebuilt"))
            .Where(x => x.Success).Select(x => int.Parse(x.Groups[1].Value)).Where(x => x > 0);
        Assert.NotEmpty(faces);
        Assert.Equal(rebuilt, faces);
    }

    private static (byte[] Bytes, List<string> Log) BuildShell(string[] parts)
    {
        var log = new List<string>();
        var bytes = SecondSkinWriter.Build(parts.Select(File.ReadAllBytes).ToList(),
            [new SecondSkinLayer
            {
                MaterialName = "/mt_c0201a0053_rir_b.mtrl", ToeCap = GoldenTests.ToesMask(File.ReadAllBytes(parts[3])),
                ToeCapWidth = MaskSize, ToeCapHeight = MaskSize, ToeCapStrength = 1f,
            }], null, false, out _, diag: log.Add);
        return (bytes, log);
    }

    /// <summary>The model with every other LOD0 mesh's index count at 0, which the geometry reader passes over.</summary>
    private static byte[] OnlyMesh(byte[] mdl, int keep)
    {
        var src = SecondSkinWriter.Parse(mdl);
        var copy = (byte[])mdl.Clone();
        for (int m = 0; m < src.Lod0MeshCount; m++)
            if (m != keep) BitConverter.GetBytes(0u).CopyTo(copy, src.MeshStart + (src.Lod0MeshIndex + m) * 36 + 4);
        return copy;
    }

    private static (SecondSkinWriter.Vec3[] Pos, ToeCapSolver.ToeCapPlan Plan)? Solve(byte[] mdl, byte[] mask)
    {
        if (!SecondSkinWriter.TryReadLod0Geometry(mdl, out var p, out var uv, out var tri, out _, out var n)) return null;
        int count = p.Length / 3;
        Assert.True(count <= ushort.MaxValue);
        var pos = Enumerable.Range(0, count).Select(i => new SecondSkinWriter.Vec3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2])).ToArray();
        var nrm = Enumerable.Range(0, count).Select(i => new SecondSkinWriter.Vec3(n[i * 3], n[i * 3 + 1], n[i * 3 + 2])).ToArray();
        var uvs = Enumerable.Range(0, count).Select(i => (uv[i * 2], uv[i * 2 + 1])).ToArray();
        return ToeCapSolver.ToeCapSolve(pos, nrm, uvs, tri.Select(t => (ushort)t).ToArray(), mask, MaskSize, MaskSize, 1f) is { } plan
            ? (pos, plan) : null;
    }

    /// <param name="Folded">Edges whose two faces turn over 120° against each other.</param>
    /// <param name="Overused">Edges on three or more faces.</param>
    /// <param name="Open">Edges on one face.</param>
    /// <param name="OpenAtMovedVertex">Open edges at a vertex the cap moved; the rim it is sewn to never moves.</param>
    /// <param name="OffSimpleLoop">Vertices on open edges without exactly two of them.</param>
    private sealed record CapMeasure(int ZeroArea, int Folded, int Overused, int Open, int OpenLoops, int OpenAtMovedVertex,
                                     int OffSimpleLoop);

    private static CapMeasure Measure(SecondSkinWriter.Vec3[] pos, ToeCapSolver.ToeCapPlan plan)
    {
        (double X, double Y, double Z) At(ushort v)
            => (pos[v].X + plan.Delta[v].X, pos[v].Y + plan.Delta[v].Y, pos[v].Z + plan.Delta[v].Z);

        int zero = 0;
        var byEdge = new Dictionary<(int, int), List<(double X, double Y, double Z)>>();
        foreach (var (a, b, c) in plan.NewTriangles)
        {
            var (pa, pb, pc) = (At(a), At(b), At(c));
            double ux = pb.X - pa.X, uy = pb.Y - pa.Y, uz = pb.Z - pa.Z;
            double wx = pc.X - pa.X, wy = pc.Y - pa.Y, wz = pc.Z - pa.Z;
            double nx = uy * wz - uz * wy, ny = uz * wx - ux * wz, nz = ux * wy - uy * wx;
            double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            Assert.True(double.IsFinite(len));
            bool flat = len < 1e-12;
            if (flat) { zero++; len = 1; }
            int na = plan.NodeOf[a], nb = plan.NodeOf[b], nc = plan.NodeOf[c];
            foreach (var (s, t) in new[] { (na, nb), (nb, nc), (nc, na) })
            {
                var key = s < t ? (s, t) : (t, s);
                if (!byEdge.TryGetValue(key, out var faces)) byEdge[key] = faces = [];
                faces.Add((nx / len, ny / len, nz / len));
            }
        }

        var open = byEdge.Where(e => e.Value.Count == 1).Select(e => e.Key).ToList();
        var next = open.SelectMany(e => new[] { (From: e.Item1, To: e.Item2), (From: e.Item2, To: e.Item1) })
            .ToLookup(e => e.From, e => e.To);
        int loops = 0;
        var seen = new HashSet<int>();
        foreach (var start in next)
        {
            if (!seen.Add(start.Key)) continue;
            loops++;
            var todo = new Stack<int>([start.Key]);
            while (todo.Count > 0)
                foreach (int n in next[todo.Pop()]) if (seen.Add(n)) todo.Push(n);
        }
        return new CapMeasure(zero,
            byEdge.Values.Count(f => f.Count == 2 && f[0].X * f[1].X + f[0].Y * f[1].Y + f[0].Z * f[1].Z < -0.5),
            byEdge.Values.Count(f => f.Count > 2), open.Count, loops,
            open.Count(e => plan.NodeWeight[e.Item1] > 0 || plan.NodeWeight[e.Item2] > 0),
            next.Count(n => n.Count() != 2));
    }

    // ── which rings go ────────────────────────────────────────────────────────

    /// <summary>A ring of <paramref name="width"/> slots, the first <paramref name="waiting"/> of them still at the rim.</summary>
    private static int[] Ring(int width, int waiting = 0) => Enumerable.Range(0, width).Select(j => j < waiting ? -1 : j).ToArray();

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-12")]
    public void RingsToLeaveOut_NeolitheWidths()
    {
        int[] widths = [.. Enumerable.Repeat(50, 13), 38, 50, 37, 50, 37, 50, 37, .. Enumerable.Repeat(50, 10), 45, 42, 37, 16];
        var chain = widths.Select((w, r) => Ring(w, w < 50 || r == 0 ? 0 : r < 13 ? 50 : r == 14 ? 35 : r == 16 ? 18 : 0)).ToArray();
        Assert.Equal([13, 15, 17, 19], ToeCapSolver.RingsToLeaveOut(chain, 50));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-18")]
    public void RingsToLeaveOut_StitchableChain_Empty()
    {
        int[][][] fine =
        [
            [Ring(8), Ring(8, 3), Ring(6), Ring(5)],            // narrowing only
            [Ring(8), Ring(8, 8), Ring(8, 3), Ring(8, 1)],      // waiting throughout
            [Ring(8), Ring(8, 2), Ring(6), Ring(8)],            // full again, all joined
            [Ring(8)],
        ];
        foreach (var chain in fine)
        {
            Assert.Empty(ToeCapSolver.RingsToLeaveOut(chain, 8));
            var asked = new List<IReadOnlySet<int>?>();
            Assert.True(ToeCapSolver.BuildStitchableChain(skip =>
            {
                asked.Add(skip);
                return (chain, Enumerable.Range(0, chain.Length).ToList());
            }, 8));
            Assert.Null(Assert.Single(asked));
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-18")]
    public void RingsToLeaveOut_OnlyWhereTheStitchThrows()
    {
        int bad = 0;
        foreach (var chain in RandomChains())
        {
            bool throws = StitchReachesAWaitingSlot(chain);
            Assert.Equal(throws, ToeCapSolver.RingsToLeaveOut(chain, chain[0].Length).Count > 0);
            if (throws) bad++;
        }
        Assert.InRange(bad, 100, 1900);   // both kinds were tried
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-34")]
    public void RingsToLeaveOut_RemovedChain_IsClean()
    {
        foreach (var chain in RandomChains())
        {
            var bad = ToeCapSolver.RingsToLeaveOut(chain, chain[0].Length);
            var kept = chain.Where((_, r) => !bad.Contains(r)).ToArray();
            Assert.Empty(ToeCapSolver.RingsToLeaveOut(kept, chain[0].Length));
            Assert.False(StitchReachesAWaitingSlot(kept));
        }
    }

    /// <summary>What the stitch between rings of different widths reads of the inner one, with the solver's own pairing.</summary>
    private static bool StitchReachesAWaitingSlot(int[][] chain)
    {
        for (int r = 0; r + 1 < chain.Length; r++)
        {
            int outer = chain[r].Length, inner = chain[r + 1].Length;
            if (outer == inner) continue;
            for (int i = 0; i < outer; i++)
            {
                int b0 = ToeCapSolver.PairedSlot(i, outer, inner), b1 = ToeCapSolver.PairedSlot(i + 1, outer, inner);
                if (chain[r + 1][b1] < 0) return true;
                for (int k = b0; k != b1; k = (k + 1) % inner)
                    if (chain[r + 1][k] < 0) return true;
            }
        }
        return false;
    }

    /// <summary>Chains as the solver makes them: ring 1 is full, a narrow ring never waits, a joined slot never waits again.</summary>
    private static IEnumerable<int[][]> RandomChains()
    {
        var random = new Random(225);
        for (int n = 0; n < 2000; n++)
        {
            int rim = random.Next(12, 51), rings = random.Next(1, 20);
            var joinAt = Enumerable.Range(0, rim).Select(_ => random.Next(1, rings + 3)).ToArray();
            var chain = new List<int[]> { Ring(rim) };
            for (int r = 1; r <= rings; r++)
                chain.Add(r > 1 && random.Next(3) == 0
                    ? Ring(random.Next(Math.Min(12, rim - 1), rim))
                    : joinAt.Select((at, j) => r < at ? -1 : j).ToArray());
            yield return chain.ToArray();
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-34")]
    public void BuildStitchableChain_TwoRounds()
    {
        // Donors run out after ring 3 at first. Without ring 2 the rebuild gets further, and ring 4 is bad as well: there it
        // sits at position 3, so a position taken for a ring number would show.
        var builds = new Queue<(int[][] Chain, int[] RingOf)>(
        [
            ([Ring(8), Ring(8, 6), Ring(6), Ring(8, 4), Ring(5)], [0, 1, 2, 3, 9]),
            ([Ring(8), Ring(8, 6), Ring(8, 4), Ring(6), Ring(8, 2), Ring(5)], [0, 1, 3, 4, 5, 9]),
            ([Ring(8), Ring(8, 6), Ring(8, 4), Ring(8, 2), Ring(5)], [0, 1, 3, 5, 9]),
        ]);
        var asked = new List<int[]?>();
        Assert.True(ToeCapSolver.BuildStitchableChain(skip =>
        {
            asked.Add(skip?.Order().ToArray());
            var (chain, ringOf) = builds.Dequeue();
            return (chain, ringOf);
        }, 8));
        Assert.Equal(3, asked.Count);
        Assert.Null(asked[0]);
        Assert.Equal([2], asked[1]!);
        Assert.Equal([2, 4], asked[2]!);
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-35")]
    public void RingsToLeaveOut_TipIsTheWaitingRing()
    {
        int[][] chain = [Ring(8), Ring(8, 5), Ring(6), Ring(8, 1)];
        Assert.Equal([2], ToeCapSolver.RingsToLeaveOut(chain, 8));
        foreach (var any in RandomChains())
        {
            var bad = ToeCapSolver.RingsToLeaveOut(any, any[0].Length);
            Assert.DoesNotContain(0, bad);
            Assert.DoesNotContain(any.Length - 1, bad);
            Assert.True(any.Length - bad.Count >= 2);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-36")]
    public void RingsToLeaveOut_RunOfNarrowRings()
    {
        // The narrow ring after the last full one can be stitched, and stays.
        int[][] chain = [Ring(8), Ring(8, 5), Ring(6), Ring(5), Ring(6), Ring(8, 1), Ring(7), Ring(8), Ring(6)];
        Assert.Equal([2, 3, 4, 6], ToeCapSolver.RingsToLeaveOut(chain, 8));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-37")]
    public void BuildStitchableChain_NoNewRing_Stops()
    {
        int builds = 0;
        int[][] chain = [Ring(8), Ring(8, 5), Ring(6), Ring(8, 1)];
        Assert.False(ToeCapSolver.BuildStitchableChain(_ => { builds++; return (chain, [0, 1, 2, 3]); }, 8));
        Assert.Equal(2, builds);

        // The foot is then left alone: nothing stays marked as moved.
        var sweep = IssueSweepEWiringTests.Member(IssueSweepEWiringTests.Source("Services/ToeCapSolver.FootCap.cs"),
                                                  "private bool SweepRings()");
        int refused = sweep.IndexOf("if (!BuildStitchableChain(BuildChain, rimCount))", StringComparison.Ordinal);
        Assert.True(refused >= 0);
        int release = sweep.IndexOf("ReleaseRings();", refused, StringComparison.Ordinal);
        Assert.InRange(release, refused, sweep.IndexOf("return false;", refused, StringComparison.Ordinal));
    }
}
