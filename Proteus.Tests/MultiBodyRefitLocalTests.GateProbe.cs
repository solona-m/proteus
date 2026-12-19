using System;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.KeptOnOwnRig;

namespace Proteus.Tests;

public partial class MultiBodyRefitLocalTests
{
    private const string BlackIvy = LocalData.Mods + ":Black Ivy - by Solona";
    private const string TwoBTwoP = LocalData.Mods + ":2B-2P - by Solona";

    /// <summary>
    /// The skin gate's answer set beside the rebuild's in the shape the gate decides (plan keep-own-body, round 7
    /// critique): chest on its own made-for file, legs onto another body. Black Ivy (gate "no", yet 4 670 skin centroids
    /// below the waist) and 2B-2P (gate "yes"). Logged, not judged; a disagreement is T7.
    /// </summary>
    [LocalDataFact(BlackIvy, TwoBTwoP, Bibo, Rue, Yab, Tre, LocalData.UvMaps)]
    [Trait("Plan", "EDGE-keep-own-body-20")]
    [Trait("Plan", "EDGE-keep-own-body-22")]
    [Trait("Suite", "Diagnostic")]
    public void Kept_on_own_body_gate_probe()
    {
        var bibo = KeptOnOwnRig.Body.Of(Bibo);
        var rue = KeptOnOwnRig.Body.Of(Rue);
        var yab = KeptOnOwnRig.Body.Of(Yab);
        var tre = KeptOnOwnRig.Body.Of(Tre);
        var candidates = new[] { bibo, rue, yab };
        var garments = new[]
        {
            (BlackIvy, "size/rue m/chara/equipment/e0276/model/c0201e0276_top.mdl"),
            (TwoBTwoP, "top size/buff m/chara/equipment/e0388/model/c0201e0388_top.mdl"),
        };
        foreach (var (mod, rel) in garments)
        {
            var bytes = File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(LocalData.Path(mod), rel));
            var g = ReadGarment($"{Path.GetFileName(LocalData.Path(mod))} {rel}", bytes, candidates, out var why);
            Assert.True(g != null, why);
            var claims = Claims(g!);
            var authored = KeptOnOwnRig.Measure("authored", g!, null, g!.ChestFrom, g.LegsFrom);
            output.WriteLine($"\n=== {g.Name}: made on {g.MadeOn.Dir}; gate [{string.Join(",", claims)}]; "
                             + $"authored legs skin {authored.Regions[MultiBodyMeasure.Legs].CoverSamples}");
            // Where the garment's own skin is, per part file: on its made-for chest, on its made-for legs.
            var parts = KeptOnOwnSkin.SpannedSlots(g.Parts, [("_dwn", ModelPartReader.Read(File.ReadAllBytes(g.LegsFrom))!)]);
            output.WriteLine($"   gate against the legs file alone: [{string.Join(",", parts)}]");
            foreach (var (body, legs) in new[] { (bibo, bibo.First("_dwn")), (yab, yab.First("_dwn")),
                                                 (tre, tre.Option("_dwn", TreLegs, "Large - Gen A")) })
            {
                if (body.Dir == g.MadeOn.Dir) continue;
                string legsTo = body.PathOf(legs);
                try
                {
                    var run = KeptOnOwnRig.Refit(g, Route.Studio, g.ChestFrom, legsTo, across: true);
                    var o = KeptOnOwnRig.Measure($"kept-on-own, legs {body.Dir} {legs.Name}", g, run, g.ChestFrom, legsTo);
                    var r = o.Regions[MultiBodyMeasure.Legs];
                    bool rebuild = r.OnBodySamples >= MultiBodyMeasure.SampleFloor && r.OnBody > 0.5f;
                    output.WriteLine($"   legs {body.Dir}: rebuild put skin on the legs target {rebuild} ({r.OnBodySamples} samples, on-body {r.OnBody:F3}, "
                                     + $"cover {r.Coverage:F3} of {r.CoverSamples}); gate {claims.Contains("_dwn")}"
                                     + (claims.Contains("_dwn") == rebuild ? "" : "  <-- DISAGREE (T7)"));
                    output.WriteLine("      " + MultiBodyMeasure.Describe(o));
                    foreach (var line in run.Log.Where(l => l.StartsWith("skin swap", StringComparison.Ordinal)))
                        output.WriteLine("      log: " + line);
                }
                catch (Exception e) { output.WriteLine($"   legs {body.Dir}: refused: {e.Message}"); }
            }
        }
    }
}
