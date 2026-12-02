extern alias RefitCli;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>On demand: why the face settle left the bodice faces the skin still comes through on Rue+ Yiggle Small.</summary>
[Trait("Suite", "Diagnostic")]
[Trait("Speed", "Slow")]
public sealed class SlayRideFaceTraceDiagnosticTests(ITestOutputHelper o) : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "proteus-slaytrace-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static Vector3 P(ModelParts m, int i) => new(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]);

    [LocalDataTheory(LocalData.SlayRideMod, LocalData.NeolitheMod, LocalData.RueMod, LocalData.UvMaps)]
    [InlineData("small", "NoNippleSmooth")]
    [InlineData("small", "NoLayerOrder")]
    public void Why_the_faces_stay_through(string size, string tune)
    {
        string garment = Path.Combine(LocalData.Path(LocalData.SlayRideMod), SlayRideNippleClipLocalTests.Garment);
        var original = ModelPartReader.Read(File.ReadAllBytes(garment))!;
        var trace = new ConcurrentDictionary<(int, int, int), List<string>>();
        Directory.CreateDirectory(dir);
        var args = new List<string>
        {
            "--garment", garment, "--from-root", LocalData.Path(LocalData.NeolitheMod), "--from", SlayRideNippleClipLocalTests.MadeOn,
            "--body-root", LocalData.Path(LocalData.RueMod), "--to", SlayRideNippleClipLocalTests.Rue(size) + "=Out",
            "--uvmaps", LocalData.Path(LocalData.UvMaps), "--whole", "--out-dir", dir,
        };
        if (tune.Length > 0) args.AddRange(["--tune", tune]);
        BodyRetarget.FaceTrace.Value = (k, s) => trace.GetOrAdd(k, _ => []).Add(s);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var console = Console.Out;
        int exit;
        Console.SetOut(stdout);
        try { exit = RefitCli::Proteus.Refit.Program.Dispatch([.. args], stdout, stderr); }
        finally { Console.SetOut(console); BodyRetarget.FaceTrace.Value = null; }
        Assert.True(exit == 0, stderr.ToString());
        var refit = ModelPartReader.Read(File.ReadAllBytes(Path.Combine(dir, "Out.mdl")))!;

        var sets = BodyRetarget.Sets.From(original);
        var (left, right, skin) = NippleClipMeasure.Tips(refit);
        var bodiceOut = NippleClipMeasure.Cloth(refit).Single(p => p.Label == "1.1");
        var bodiceIn = NippleClipMeasure.Cloth(original).Single(p => p.Label == "1.1");
        Assert.Equal(bodiceIn.Triangles.Length, bodiceOut.Triangles.Length);
        var tally = new Dictionary<string, int>();
        var seen = new HashSet<(int, int, int)>();
        int probes = 0;
        foreach (int v in skin)
        {
            var at = P(refit, v);
            if (Vector3.Distance(at, left) >= 0.09f && Vector3.Distance(at, right) >= 0.09f) continue;
            var n = new Vector3(refit.Normals[v * 3], refit.Normals[v * 3 + 1], refit.Normals[v * 3 + 2]);
            if (n.LengthSquared() < 1e-12f || n.Z <= 0f) continue;
            float t = NippleClipMeasure.NearestHit(refit, bodiceOut.Triangles, at, Vector3.Normalize(n),
                                                   -NippleClipMeasure.RayReach, NippleClipMeasure.RayReach, out int k, out _, out _);
            if (float.IsNaN(t) || t > -0.001f) continue;
            probes++;
            int a = sets.NodeOf[bodiceIn.Triangles[k]], b = sets.NodeOf[bodiceIn.Triangles[k + 1]], c = sets.NodeOf[bodiceIn.Triangles[k + 2]];
            var key = Sorted(a, b, c);
            if (!seen.Add(key)) continue;
            string what = trace.TryGetValue(key, out var s) ? string.Join(">", s.Distinct()) : "(no trace)";
            tally[what] = tally.GetValueOrDefault(what) + 1;
        }
        o.WriteLine($"Rue {size} [{tune}]: {NippleClipMeasure.BustScan(refit, SlayRideBustScanDiagnosticTests.Bodice)}; turned bodice " +
                    $"{NippleClipMeasure.TurnedOverByPart(original, refit)["1.1"]}, roll {NippleClipMeasure.TurnedOverByPart(original, refit)["1.3"]}");
        o.WriteLine($"Rue {size}: {probes} skin points > 1 mm in front of the bodice, under {seen.Count} faces:");
        foreach (var (what, count) in tally.OrderByDescending(kv => kv.Value)) o.WriteLine($"  {count,4}  {what}");
        // The cloth the layer guard said a push crossed, by part.
        var partOf = new Dictionary<(int, int, int), string>();
        foreach (var part in original.Parts.Where(p => p.Island < 0))
            for (int k = 0; k + 2 < part.Triangles.Length; k += 3)
                partOf.TryAdd(Sorted(sets.NodeOf[part.Triangles[k]], sets.NodeOf[part.Triangles[k + 1]], sets.NodeOf[part.Triangles[k + 2]]), part.Label);
        var crossedParts = trace.Where(kv => kv.Value.Any(s => s.StartsWith("crossed-by:", StringComparison.Ordinal)))
                                .GroupBy(kv => partOf.GetValueOrDefault(kv.Key, "?")).Select(g => $"{g.Key}:{g.Count()}");
        o.WriteLine($"  crossed: {string.Join(" ", crossedParts)}");
        foreach (var (fa, fb, fc) in seen)
            foreach (int corner in new[] { fa, fb, fc })
            {
                var hits = trace.Where(kv => kv.Value.Contains("crossed-by:" + corner))
                                .Select(kv => $"{partOf.GetValueOrDefault(kv.Key, "?")}{(kv.Value.Contains("rooted") ? "(rooted)" : "")}" +
                                              $" {Vector3.Distance(ToV(sets.NodeAt[kv.Key.Item1]), ToV(sets.NodeAt[corner])) * 1000:F0}mm")
                                .ToList();
                if (hits.Count > 0) o.WriteLine($"  corner {corner} of a face through crossed: {string.Join(", ", hits)}");
            }
        var rootedParts = partOf.GroupBy(kv => kv.Value)
                                .Select(g => $"{g.Key}:{g.Count(kv => trace.TryGetValue(kv.Key, out var s) && s.Contains("rooted"))}/{g.Count()}");
        o.WriteLine($"  rooted: {string.Join(" ", rootedParts)}");
        var (tl, tr, _) = NippleClipMeasure.Tips(original);
        foreach (var g in partOf.Where(kv => trace.TryGetValue(kv.Key, out var s) && s.Contains("buried-corner")).GroupBy(kv => kv.Value))
        {
            var near = g.Select(kv => MathF.Min(Vector3.Distance(ToV(sets.NodeAt[kv.Key.Item1]), tl),
                                                Vector3.Distance(ToV(sets.NodeAt[kv.Key.Item1]), tr))).ToList();
            o.WriteLine($"  buried-corner {g.Key}: {g.Count()} tris, nearest a nipple {near.Min() * 1000:F0} mm, " +
                        $"y {g.Min(kv => sets.NodeAt[kv.Key.Item1].Y):F3}..{g.Max(kv => sets.NodeAt[kv.Key.Item1].Y):F3}");
        }
        static Vector3 ToV(SecondSkinWriter.Vec3 v) => new(v.X, v.Y, v.Z);
    }

    /// <summary>
    /// The triangles the solver roots in Slay Ride (by the original's sorted corner nodes) — read through
    /// <see cref="BodyRetarget.FaceTrace"/> on one refit, made on Neolithe onto Rue <paramref name="size"/>. Rooting is read
    /// against the made-on skin, not the target, so every target gives the same set.
    /// </summary>
    internal static HashSet<(int, int, int)> RootedTriangles(string size = "small")
    {
        string garment = Path.Combine(LocalData.Path(LocalData.SlayRideMod), SlayRideNippleClipLocalTests.Garment);
        string dir = Path.Combine(Path.GetTempPath(), "proteus-slayroot-" + Guid.NewGuid().ToString("N"));
        var rooted = new ConcurrentDictionary<(int, int, int), byte>();
        Directory.CreateDirectory(dir);
        string[] args =
        [
            "--garment", garment, "--from-root", LocalData.Path(LocalData.NeolitheMod), "--from", SlayRideNippleClipLocalTests.MadeOn,
            "--body-root", LocalData.Path(LocalData.RueMod), "--to", SlayRideNippleClipLocalTests.Rue(size) + "=Out",
            "--uvmaps", LocalData.Path(LocalData.UvMaps), "--whole", "--out-dir", dir,
        ];
        BodyRetarget.FaceTrace.Value = (k, s) => { if (s == "rooted") rooted[k] = 0; };
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var console = Console.Out;
        int exit;
        Console.SetOut(stdout);
        try { exit = RefitCli::Proteus.Refit.Program.Dispatch(args, stdout, stderr); }
        finally
        {
            Console.SetOut(console);
            BodyRetarget.FaceTrace.Value = null;
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        if (exit != 0) throw new InvalidOperationException(stderr.ToString());
        return [.. rooted.Keys];
    }

    /// <summary>
    /// The solver's rooted nodes (<see cref="BodyRetarget.FaceCheck.RootedNode"/>) from its rooted triangles: a node is
    /// rooted when every triangle on it is — a vertex on a rooted piece roots all its triangles, so a node with any
    /// unrooted triangle has a vertex on cloth.
    /// </summary>
    internal static bool[] RootedNodes(ModelParts original, HashSet<(int, int, int)> rootedTris)
    {
        var sets = BodyRetarget.Sets.From(original);
        var rooted = new bool[sets.NodeCount];
        var seen = new bool[sets.NodeCount];
        foreach (var part in NippleClipMeasure.Cloth(original))
            for (int k = 0; k + 2 < part.Triangles.Length; k += 3)
            {
                int a = sets.NodeOf[part.Triangles[k]], b = sets.NodeOf[part.Triangles[k + 1]], c = sets.NodeOf[part.Triangles[k + 2]];
                if (a < 0 || b < 0 || c < 0 || a == b || b == c || a == c) continue;
                bool r = rootedTris.Contains(Sorted(a, b, c));
                foreach (int n in new[] { a, b, c })
                {
                    rooted[n] = seen[n] ? rooted[n] && r : r;
                    seen[n] = true;
                }
            }
        return rooted;
    }

    /// <summary>
    /// R10b: how Slay Ride's fur cards (part 1.2) compare with the triangles the solver roots — printed, and asserted
    /// one-way: the solver roots nothing that is not a card. Measured: 2050 of the 2208 card triangles are rooted, 158 are
    /// not (cards not buried in the made-on skin), so the inversion split is by the solver's rooted nodes, not by label.
    /// </summary>
    [LocalDataFact(LocalData.SlayRideMod, LocalData.NeolitheMod, LocalData.RueMod, LocalData.UvMaps)]
    [Trait("Plan", "AC-slay-ride-bust-clip-7")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-32")]
    public void The_rooted_triangles_are_fur_cards()
    {
        string garment = Path.Combine(LocalData.Path(LocalData.SlayRideMod), SlayRideNippleClipLocalTests.Garment);
        var original = ModelPartReader.Read(File.ReadAllBytes(garment))!;
        var rooted = RootedTriangles();
        Assert.True(rooted.SetEquals(RootedTriangles("large")), "the target changed the rooted set");
        var sets = BodyRetarget.Sets.From(original);
        var cards = new HashSet<(int, int, int)>();
        foreach (var part in NippleClipMeasure.Cloth(original).Where(p => p.Label == SlayRideNippleClipLocalTests.Cards))
            for (int k = 0; k + 2 < part.Triangles.Length; k += 3)
            {
                int a = sets.NodeOf[part.Triangles[k]], b = sets.NodeOf[part.Triangles[k + 1]], c = sets.NodeOf[part.Triangles[k + 2]];
                if (a < 0 || b < 0 || c < 0 || a == b || b == c || a == c) continue;
                cards.Add(Sorted(a, b, c));
            }
        int notRooted = cards.Count(k => !rooted.Contains(k)), notCards = rooted.Count(k => !cards.Contains(k));
        o.WriteLine($"{cards.Count} card triangles, {rooted.Count} rooted; cards not rooted {notRooted}, rooted not cards {notCards}; "
                  + $"rooted nodes {RootedNodes(original, rooted).Count(r => r)}");
        Assert.Equal(0, notCards);
    }

    private static (int, int, int) Sorted(int a, int b, int c)
    {
        Span<int> s = [a, b, c];
        s.Sort();
        return (s[0], s[1], s[2]);
    }
}
