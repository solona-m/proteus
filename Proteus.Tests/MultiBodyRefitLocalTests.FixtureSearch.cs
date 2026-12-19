using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.KeptOnOwnRig;

namespace Proteus.Tests;

public partial class MultiBodyRefitLocalTests
{
    /// <summary>
    /// Step 1b of plan keep-own-body: among Solona's own mods, a chest model that reaches the legs and carries at least
    /// <see cref="MultiBodyMeasure.SampleFloor"/> skin centroids below its made-on chest's waist, which the skin gate
    /// (<see cref="KeptOnOwnSkin.SpannedSlots"/>) reads as claiming <c>_dwn</c>. Each one found is then refitted onto one
    /// other body (Studio, skin replaced), and the gate's answer is set beside the claim the rebuild made (1b′: at least
    /// that many output skin samples in the legs region on the legs target). Logged, not judged; a disagreement is T7.
    /// </summary>
    [LocalDataFact(Bibo, Rue, Yab, LocalData.UvMaps)]
    [Trait("Plan", "EDGE-keep-own-body-20")]
    [Trait("Plan", "EDGE-keep-own-body-22")]
    [Trait("Plan", "EDGE-keep-own-body-29")]
    [Trait("Suite", "Diagnostic")]
    public void Kept_on_own_body_fixture_search()
    {
        var bibo = KeptOnOwnRig.Body.Of(Bibo);
        var rue = KeptOnOwnRig.Body.Of(Rue);
        var yab = KeptOnOwnRig.Body.Of(Yab);
        var candidates = new[] { bibo, rue, yab };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int read = 0, reaching = 0, heldByCount = 0, heldBySpan = 0, liftedCount = 0, liftedWithBand = 0;
        var found = new List<(Garment G, int Below, IReadOnlySet<string> Claims, string Model)>();
        foreach (var mod in Directory.EnumerateDirectories(LocalData.Path(LocalData.Mods), "* - by Solona"))
            foreach (var mdl in Directory.EnumerateFiles(mod, "c0201e*_top.mdl", SearchOption.AllDirectories))
            {
                byte[] bytes = File.ReadAllBytes(mdl);
                if (!seen.Add(Convert.ToHexString(SHA256.HashData(bytes)))) continue;
                read++;
                string name = $"{Path.GetFileName(mod)}: {Path.GetRelativePath(mod, mdl)}";
                Garment? g;
                try { g = ReadGarment(name, bytes, candidates, out _); }
                catch (Exception e) { output.WriteLine($"  {name}: read failed: {e.Message}"); continue; }
                if (g == null) continue;
                reaching++;
                var authored = KeptOnOwnRig.Measure("authored", g, null, g.ChestFrom, g.LegsFrom);
                int below = authored.Regions[MultiBodyMeasure.Legs].CoverSamples;
                // Round 9-10: every garment that reaches the legs, as the Studio's gate (KeptOnOwnSkin.Claim) answers it —
                // its skin below the waist, the span rule's answer and, for one both let through, its skin in the waist
                // band (an upper bound on what neither rule sees).
                var sw = Stopwatch.StartNew();
                var claims = Claims(g);
                long spanMs = sw.ElapsedMilliseconds;
                int gateBelow = KeptOnOwnRig.SkinBelowWaist(g);
                var answer = KeptOnOwnRig.Claim(g);
                int band = authored.Regions[MultiBodyMeasure.Band].CoverSamples;
                bool lifted = !answer.Claims && answer.Error == null;
                if (gateBelow > 0) heldByCount++;
                else if (claims.Contains("_dwn")) heldBySpan++;
                if (lifted) { liftedCount++; if (band > 0) liftedWithBand++; }
                output.WriteLine($"[R9] {name}: skin below the waist {gateBelow}{(gateBelow == below ? "" : $" (measure {below})")}, span [{string.Join(",", claims)}], "
                                 + (lifted ? $"lifted, band skin {band}" : answer.Error ?? "held"));
                if (below < MultiBodyMeasure.SampleFloor) continue;
                output.WriteLine($"[1b] {name}: made on {g.MadeOn.Dir} {Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(g.ChestFrom)))}, "
                                 + $"{below} skin centroids below the waist; gate claims [{string.Join(",", claims)}] in {spanMs} ms");
                found.Add((g, below, claims, mdl));
            }
        output.WriteLine($"[1b] {read} distinct chest models, {reaching} reach the legs, {found.Count} with >= {MultiBodyMeasure.SampleFloor} skin centroids below the waist");
        output.WriteLine($"[R9] of {reaching} reaching the legs: {heldByCount} held by skin below the waist, {heldBySpan} more by the span rule, "
                         + $"{liftedCount} lifted ({liftedWithBand} of them with skin in the waist band)");

        // 1b′: the gate against the rebuild's own claim, one other body (Bibo+-made onto YAB+, else onto Bibo+).
        foreach (var (g, below, claims, _) in found.Take(6))
        {
            var onto = g.MadeOn.Dir == bibo.Dir ? yab : bibo;
            string chest = onto.PathOf(onto.First("_top")), legs = onto.PathOf(onto.First("_dwn"));
            try
            {
                var run = KeptOnOwnRig.Refit(g, Route.Studio, chest, legs,
                                             across: StudioPartBodies.Across(g.MadeOn.Dir, onto.Dir, [onto.Dir], false));
                var o = KeptOnOwnRig.Measure($"{g.Name} onto {onto.Dir}", g, run, chest, legs);
                var r = o.Regions[MultiBodyMeasure.Legs];
                bool rebuildClaims = r.OnBodySamples >= MultiBodyMeasure.SampleFloor && r.OnBody > 0.5f;
                output.WriteLine($"[1b′] {g.Name}: rebuild claims _dwn {rebuildClaims} ({r.OnBodySamples} legs skin samples, on-body {r.OnBody:F3}); "
                                 + $"gate {claims.Contains("_dwn")}" + (claims.Contains("_dwn") == rebuildClaims ? "" : "  <-- DISAGREE (T7)"));
                output.WriteLine("    " + MultiBodyMeasure.Describe(o));
            }
            catch (Exception e) { output.WriteLine($"[1b′] {g.Name} onto {onto.Dir}: refused: {e.Message}"); }
        }
    }
}
