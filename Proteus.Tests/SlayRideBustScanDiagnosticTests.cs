using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// On demand: every Slay Ride size model under a folder (PROTEUS_SLAY_DIR, else the installed mod's Body Retarget folder)
/// scanned for skin in front of the bodice over the whole bust, not just the nipple disc.
/// </summary>
[Trait("Suite", "Diagnostic")]
[Trait("Speed", "Slow")]
public sealed class SlayRideBustScanDiagnosticTests(ITestOutputHelper o)
{
    private static Vector3 P(ModelParts m, int i) => new(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]);

    [LocalDataFact(LocalData.SlayRideMod)]
    public void Scan_the_sizes()
    {
        string dir = Environment.GetEnvironmentVariable("PROTEUS_SLAY_DIR")
                     ?? "E:/tmp/slayride-v3/Body Retarget";
        var files = Directory.EnumerateFiles(dir, "*.mdl", SearchOption.AllDirectories).Order().ToList();
        files.Insert(0, Path.Combine(LocalData.Path(LocalData.SlayRideMod), SlayRideNippleClipLocalTests.Garment));
        foreach (var file in files)
        {
            var m = ModelPartReader.Read(File.ReadAllBytes(file))!;
            string name = Path.GetRelativePath(dir, file).Split(Path.DirectorySeparatorChar)[0];
            if (!Directory.Exists(Path.Combine(dir, name))) name = Path.GetFileNameWithoutExtension(file);
            float disc;
            try { disc = NippleClipMeasure.Measure(m).Worst(new[] { "1.1", "1.3" }) * 1000f; }
            catch (Exception) { disc = float.NaN; }
            o.WriteLine($"{name}: disc {disc:F1} mm; bust " + ScanBust(m));
        }
    }

    internal static string ScanBust(ModelParts m)
    {
        var (left, right, skin) = NippleClipMeasure.Tips(m);
        if (left == default || right == default) return "no chest skin";
        // The bust: front skin within 90 mm of either tip.
        var probes = skin.Where(v => Vector3.Distance(P(m, v), left) < 0.09f || Vector3.Distance(P(m, v), right) < 0.09f)
                         .Where(v => m.Normals[v * 3 + 2] > 0f).ToList();
        var parts = NippleClipMeasure.Cloth(m).Where(p => p.Label is "1.1" or "1.3").ToList();
        var worst = new List<(float Depth, Vector3 At, string Part)>();
        foreach (int v in probes)
        {
            var at = P(m, v);
            var n = new Vector3(m.Normals[v * 3], m.Normals[v * 3 + 1], m.Normals[v * 3 + 2]);
            if (n.LengthSquared() < 1e-12f) continue;
            n = Vector3.Normalize(n);
            float best = float.NaN;
            string bestPart = "";
            foreach (var part in parts)
            {
                float t = NippleClipMeasure.NearestHit(m, part.Triangles, at, n, -NippleClipMeasure.RayReach, NippleClipMeasure.RayReach);
                if (float.IsNaN(t)) continue;
                if (float.IsNaN(best) || MathF.Abs(t) < MathF.Abs(best)) { best = t; bestPart = part.Label; }
            }
            if (!float.IsNaN(best) && best < -0.0005f) worst.Add((-best, at, bestPart));
        }
        if (worst.Count == 0) return $"clear ({probes.Count} skin points)";
        var top = worst.OrderByDescending(w => w.Depth).First();
        string Where(Vector3 at)
        {
            var tip = at.X > 0 ? left : right;
            var d = at - tip;
            return $"{(at.X > 0 ? "L" : "R")} dx {d.X * 1000:F0} dy {d.Y * 1000:F0} dz {d.Z * 1000:F0} mm from tip";
        }
        int over1 = worst.Count(w => w.Depth > 0.001f);
        return $"worst {top.Depth * 1000:F1} mm ({top.Part}, {Where(top.At)}); {worst.Count} points > 0.5 mm, {over1} > 1 mm, " +
               $"of {probes.Count}";
    }
}
