using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.KeptOnOwnRig;

namespace Proteus.Tests;

public partial class MultiBodyRefitLocalTests
{
    private const string Tre = LocalData.TreMod;
    private const string TreLegs = "Tre Legs (SmallClothes)";
    private const string YabChest = "Chest - Smallclothes";

    /// <summary>
    /// A garment kept on the body it was made for, its legs sent to another (plan keep-own-body, Step 1): measured, not
    /// judged. Written before the first run, the outcome rule:
    /// <list type="bullet">
    /// <item>H0 holds when the chest kept on its own file (S) covers the chest as its chest-body baseline B1 does
    /// (within 0.01), keeps and poses nothing, and puts in exactly the chest file's skin.</item>
    /// <item>H1a when another size of the same body (O) folds no more in the chest than its own B1.</item>
    /// <item>H1b when its excess folds are all in the waist band, and only with Rue+ legs.</item>
    /// <item>H1c when it has excess folds with legs that are not Rue+.</item>
    /// </list>
    /// Every run also says whether the skin gate (KeptOnOwnSkin) agrees with the claim the rebuild made, what the gate
    /// cost, and the user's YAB+ dress under both readings (Medium, Yiggle - Medium).
    /// </summary>
    [LocalDataFact(Dresses, Bibo, Rue, Yab, Tre, TandF, LocalData.UvMaps)]
    [Trait("Plan", "AC-keep-own-body-2")]
    [Trait("Plan", "AC-keep-own-body-3")]
    [Trait("Plan", "AC-keep-own-body-8")]
    [Trait("Plan", "EDGE-keep-own-body-1")]
    [Trait("Plan", "EDGE-keep-own-body-2")]
    [Trait("Plan", "EDGE-keep-own-body-12")]
    [Trait("Plan", "EDGE-keep-own-body-15")]
    [Trait("Plan", "EDGE-keep-own-body-17")]
    [Trait("Plan", "EDGE-keep-own-body-18")]
    [Trait("Plan", "EDGE-keep-own-body-19")]
    [Trait("Plan", "EDGE-keep-own-body-22")]
    [Trait("Suite", "Diagnostic")]
    public void Kept_on_own_body_diagnosis()
    {
        var bibo = KeptOnOwnRig.Body.Of(Bibo);
        var rue = KeptOnOwnRig.Body.Of(Rue);
        var yab = KeptOnOwnRig.Body.Of(Yab);
        var tre = KeptOnOwnRig.Body.Of(Tre);
        var tf = KeptOnOwnRig.Body.Of(TandF);
        var candidates = new[] { bibo, rue, yab };
        var treSfw = tre.Option("_dwn", TreLegs, "Medium - SFW");
        var treGen = tre.Option("_dwn", TreLegs, "Large - Gen A");
        var legsBodies = new List<(KeptOnOwnRig.Body Body, BodyOption Legs)>
            { (yab, yab.First("_dwn")), (tre, treSfw), (tre, treGen), (rue, rue.First("_dwn")), (tf, tf.First("_dwn")) };

        // 1a. Skin counts of every target file.
        void Count(string what, string path)
        {
            var m = ModelPartReader.Read(File.ReadAllBytes(path))!;
            var skin = m.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material)).ToList();
            var undies = m.Parts.Where(p => p.Island < 0 && BodySurface.IsSmallclothes(p.Material)).ToList();
            output.WriteLine($"[1a] {what}: skin {skin.Sum(p => p.Triangles.Length / 3)} tris / "
                             + $"{skin.SelectMany(p => p.Triangles).Distinct().Count()} verts, smallclothes "
                             + $"{undies.Sum(p => p.Triangles.Length / 3)} tris; bones "
                             + $"{string.Join(" ", SecondSkinWriter.Parse(File.ReadAllBytes(path)).BoneNames.Where(b => b.Contains("mune") || b.Contains("nitoukin")))}");
        }

        var dress = SweaterDress(bibo, candidates);
        var other = bibo.Catalog.For("_top", Race).Where(o => bibo.PathOf(o) != dress.ChestFrom)
                        .FirstOrDefault(o => SameMesh(dress.ChestFrom, bibo.PathOf(o)))
                    ?? bibo.Catalog.For("_top", Race).First(o => bibo.PathOf(o) != dress.ChestFrom);
        output.WriteLine($"sweater dress made on {Path.GetFileName(dress.ChestFrom)} / legs {Path.GetFileName(Path.GetDirectoryName(dress.LegsFrom))}; "
                         + $"other size {other.FullLabel} (same mesh {SameMesh(dress.ChestFrom, bibo.PathOf(other))})");
        Count("Bibo+ chest (made on)", dress.ChestFrom);
        Count($"Bibo+ chest {other.Name}", bibo.PathOf(other));
        // The old test's other size: the first chest option other than the pick, whatever its mesh (130 folds, 2026-12-19).
        var anySize = bibo.Catalog.For("_top", Race).First(o => bibo.PathOf(o) != dress.ChestFrom);
        output.WriteLine($"any other size {anySize.FullLabel} (same mesh {SameMesh(dress.ChestFrom, bibo.PathOf(anySize))})");
        Count($"Bibo+ chest {anySize.Name}", bibo.PathOf(anySize));
        foreach (var (b, l) in legsBodies) Count($"{b.Dir} legs {l.FullLabel}", b.PathOf(l));

        // 1c. The user's chest pair.
        var medium = yab.Option("_top", YabChest, "Medium");
        var yiggle = yab.Option("_top", YabChest, "Yiggle - Medium");
        Count("YAB+ Medium", yab.PathOf(medium));
        Count("YAB+ Yiggle - Medium", yab.PathOf(yiggle));
        var (yabBytes, yabLegs, detected) = YabDress(bibo, yab, candidates, medium);
        output.WriteLine($"[1c] YAB+ dress read by DetectSource as {detected?.Dir} / {detected?.Option.FullLabel} ({detected?.Confidence})");
        var readM = Reading(yabBytes, yab, medium, yabLegs);
        var readY = Reading(yabBytes, yab, yiggle, yabLegs);

        // The cases: (garment, chest target, label).
        var cases = new List<(Garment G, string ChestTo, string Case)>
        {
            (dress, dress.ChestFrom, "S"),
            (dress, bibo.PathOf(other), "O"),
            (dress, bibo.PathOf(anySize), "O-any"),
            (readM, yab.PathOf(yiggle), "O' (Medium -> Yiggle)"),
            (readY, yab.PathOf(yiggle), "S (Yiggle -> Yiggle)"),
            (readY, yab.PathOf(medium), "O'' (Yiggle -> Medium)"),
        };
        foreach (var (g, chestTo, label) in cases)
        {
            var sw = Stopwatch.StartNew();
            var claims = Claims(g);
            output.WriteLine($"\n=== {g.Name}, case {label}; gate claims [{string.Join(",", claims)}] in {sw.ElapsedMilliseconds} ms");
            // Probe: between bodies with the legs left on the garment's own file — what going "across" alone does, without
            // a second body.
            foreach (var path in new[] { Route.Auto, Route.Studio })
                try
                {
                    var x = KeptOnOwnRig.Refit(g, path, chestTo, g.LegsFrom, across: true);
                    output.WriteLine("   B1x " + MultiBodyMeasure.Describe(KeptOnOwnRig.Measure($"{path} across, own legs", g, x, chestTo, g.LegsFrom))
                                     + $"; solver folded {x.Plan.Report.Folded}");
                }
                catch (Exception e) { output.WriteLine($"   B1x {path} refused: {e.Message}"); }
            foreach (var (body, legs) in legsBodies)
            {
                if (body.Dir == g.MadeOn.Dir) continue;
                if (g != dress && body != tre) continue;   // the YAB+ dress: the user's legs body only
                string legsTo = body.PathOf(legs);
                foreach (var path in new[] { Route.Auto, Route.Studio })
                    foreach (bool lay in path == Route.Studio ? new[] { true, false } : [true])
                    try
                    {
                        var c = KeptOnOwnRig.Refit(g, path, chestTo, legsTo, across: true, lay);
                        var o = KeptOnOwnRig.Measure($"C {path}{(lay ? "" : " unticked")} legs {body.Dir} {legs.Name}", g, c, chestTo, legsTo);
                        var b1 = ChestBaseline(g, path, chestTo, lay);
                        var b2 = LegsBaseline(g, path, body, legs, lay);
                        output.WriteLine(MultiBodyMeasure.Describe(o));
                        output.WriteLine("   " + MultiBodyMeasure.Describe(b1));
                        output.WriteLine("   " + MultiBodyMeasure.Describe(b2));
                        var judged = MultiBodyMeasure.Judge(o, b1, b2);
                        output.WriteLine(judged.Count == 0 ? "   PASS" : "   FAIL " + string.Join(" | ", judged));
                        bool rebuildClaims = o.Regions[MultiBodyMeasure.Legs].OnBodySamples >= MultiBodyMeasure.SampleFloor
                                             && o.Regions[MultiBodyMeasure.Legs].OnBody > 0.5f;
                        output.WriteLine($"   gate: claims _dwn {claims.Contains("_dwn")}, rebuild put skin on the legs {rebuildClaims}"
                                         + (claims.Contains("_dwn") == rebuildClaims ? "" : "  <-- DISAGREE (T7)"));
                        foreach (var line in c.Log.Where(l => l.StartsWith("skin swap", StringComparison.Ordinal)))
                            output.WriteLine("   log: " + line);
                        output.WriteLine($"   solver folded: C {c.Plan.Report.Folded}");
                    }
                    catch (Exception e) { output.WriteLine($" C {path} legs {body.Dir} {legs.Name} refused: {e.Message}"); }
            }
        }
    }

    private static bool SameMesh(string a, string b)
    {
        if (BodyRetarget.BuildPair("_top", a, b, "_top", false, null, null, KeptOnOwnRig.Maps.Value, out var pair) != null) return false;
        return pair.Correspondence.SameMesh;
    }
}
