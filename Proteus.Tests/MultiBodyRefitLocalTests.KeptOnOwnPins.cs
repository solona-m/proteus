using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.KeptOnOwnRig;

namespace Proteus.Tests;

/// <summary>
/// The kept-on-own refits the Studio now makes, judged against each body alone over every legs body measured (plan
/// keep-own-body, Step 2), and the measured facts the Studio's and the automatic refit's guards rest on. On demand only:
/// the release gate is <see cref="KeptOnOwnBodyAcceptanceTests"/>.
/// </summary>
public partial class MultiBodyRefitLocalTests
{
    /// <summary>The legs bodies the sweater dress is measured with: one size of each body that is not its own.</summary>
    private static List<(KeptOnOwnRig.Body Body, BodyOption Legs)> LegsBodies(KeptOnOwnRig.Body yab, KeptOnOwnRig.Body tre,
                                                                               KeptOnOwnRig.Body rue, KeptOnOwnRig.Body tf)
        => [(yab, yab.First("_dwn")), (tre, tre.Option("_dwn", TreLegs, "Medium - SFW")), (tre, tre.Option("_dwn", TreLegs, "Large - Gen A")),
            (rue, rue.First("_dwn")), (tf, tf.First("_dwn"))];

    /// <summary>
    /// One kept-on-own case: the Studio with the new body's skin judged against its one-body baselines; the Studio without
    /// it and the automatic refit logged, never judged (plan R6-7).
    /// </summary>
    private void KeptCase(Garment g, string chestTo, KeptOnOwnRig.Body body, BodyOption legs, bool tandF, List<string> fail)
    {
        string legsTo = body.PathOf(legs);
        var c = KeptOnOwnRig.Measure($"C Studio, {g.Name} chest {System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(chestTo))}, legs {body.Dir} {legs.Name}",
                                     g, KeptOnOwnRig.Refit(g, Route.Studio, chestTo, legsTo, across: true), chestTo, legsTo);
        var b1 = ChestBaseline(g, Route.Studio, chestTo);
        var b2 = LegsBaseline(g, Route.Studio, body, legs);
        output.WriteLine(MultiBodyMeasure.Describe(c));
        output.WriteLine("   " + MultiBodyMeasure.Describe(b1));
        output.WriteLine("   " + MultiBodyMeasure.Describe(b2));
        var judged = MultiBodyMeasure.Judge(c, b1, b2);
        if (tandF) judged.AddRange(TandFLegs(c, chestTo, b2, body.PathOf(body.ChestLike(legs))));
        output.WriteLine(judged.Count == 0 ? "   PASS" : "   FAIL " + string.Join(" | ", judged));
        fail.AddRange(judged);

        foreach (var (path, lay) in new[] { (Route.Studio, false), (Route.Auto, true) })
            try
            {
                var o = KeptOnOwnRig.Measure($"   logged {path}{(lay ? "" : " unticked")}", g,
                                             KeptOnOwnRig.Refit(g, path, chestTo, legsTo, across: true, lay), chestTo, legsTo);
                var j = MultiBodyMeasure.Judge(o, ChestBaseline(g, path, chestTo, lay), LegsBaseline(g, path, body, legs, lay));
                output.WriteLine(MultiBodyMeasure.Describe(o) + (j.Count == 0 ? "; would pass" : "; would fail: " + string.Join(" | ", j)));
            }
            catch (Exception e) { output.WriteLine($"   logged {path}{(lay ? "" : " unticked")} refused: {e.Message}"); }
    }

    /// <summary>
    /// What H0 says of legs on T&amp;F, whose skin is in another layout: with too few legs samples to judge, each output's
    /// skin materials are exactly its own chest target's — the kept-on-own refit's those of the body it was made on, the
    /// one-body legs baseline's T&amp;F's; otherwise T&amp;F's own <c>_a</c> skin is in the output.
    /// </summary>
    private static IEnumerable<string> TandFLegs(MultiBodyMeasure.Outcome c, string chestTo, MultiBodyMeasure.Outcome b2, string b2Chest)
    {
        if (c.Regions[MultiBodyMeasure.Legs].CoverSamples < MultiBodyMeasure.SampleFloor)
        {
            foreach (var (o, target) in new[] { (c, chestTo), (b2, b2Chest) })
            {
                var want = ModelPartReader.Read(System.IO.File.ReadAllBytes(target))!.Parts
                                          .Where(q => q.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(q.Material))
                                          .Select(q => q.Material).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!want.SetEquals(o.SkinMaterials))
                    yield return $"{o.What}: skin [{string.Join(", ", o.SkinMaterials)}], its chest target's [{string.Join(", ", want)}]";
            }
        }
        else if (!c.SkinMaterials.Any(m => m.EndsWith("_a.mtrl", StringComparison.OrdinalIgnoreCase)))
            yield return $"{c.What}: no T&F _a skin in [{string.Join(", ", c.SkinMaterials)}]";
    }

    [LocalDataFact(Dresses, Bibo, Rue, Yab, Tre, TandF, LocalData.UvMaps)]
    [Trait("Plan", "AC-keep-own-body-2")]
    [Trait("Plan", "AC-per-part-target-body-3")]
    [Trait("Plan", "EDGE-keep-own-body-1")]
    [Trait("Plan", "EDGE-keep-own-body-3")]
    [Trait("Plan", "EDGE-keep-own-body-4")]
    [Trait("Plan", "EDGE-keep-own-body-5")]
    [Trait("Plan", "EDGE-keep-own-body-18")]
    [Trait("Suite", "Diagnostic")]
    public void A_dress_kept_on_its_own_file_with_its_legs_on_another_body_swaps_as_on_one_body()
    {
        var (bibo, rue, yab, tre, tf) = (KeptOnOwnRig.Body.Of(Bibo), KeptOnOwnRig.Body.Of(Rue), KeptOnOwnRig.Body.Of(Yab),
                                         KeptOnOwnRig.Body.Of(Tre), KeptOnOwnRig.Body.Of(TandF));
        var dress = SweaterDress(bibo, [bibo, rue, yab]);
        var fail = new List<string>();
        foreach (var (body, legs) in LegsBodies(yab, tre, rue, tf))
            KeptCase(dress, dress.ChestFrom, body, legs, body == tf, fail);
        Assert.True(fail.Count == 0, string.Join("\n", fail));
    }

    [LocalDataFact(Dresses, Bibo, Rue, Yab, Tre, TandF, LocalData.UvMaps)]
    [Trait("Plan", "AC-keep-own-body-3")]
    [Trait("Plan", "EDGE-keep-own-body-2")]
    [Trait("Plan", "EDGE-keep-own-body-3")]
    [Trait("Plan", "EDGE-keep-own-body-4")]
    [Trait("Plan", "EDGE-keep-own-body-19")]
    [Trait("Suite", "Diagnostic")]
    public void A_dress_kept_on_its_own_body_at_another_size_with_its_legs_on_another_body_swaps_as_on_one_body()
    {
        var (bibo, rue, yab, tre, tf) = (KeptOnOwnRig.Body.Of(Bibo), KeptOnOwnRig.Body.Of(Rue), KeptOnOwnRig.Body.Of(Yab),
                                         KeptOnOwnRig.Body.Of(Tre), KeptOnOwnRig.Body.Of(TandF));
        var candidates = new[] { bibo, rue, yab };
        var dress = SweaterDress(bibo, candidates);
        var other = OtherSize(bibo, dress);
        var anySize = bibo.Catalog.For("_top", Race).First(o => bibo.PathOf(o) != dress.ChestFrom);
        output.WriteLine($"(O) {other.FullLabel}; (O-any) {anySize.FullLabel}");
        var fail = new List<string>();
        foreach (var chest in new[] { other, anySize })
            foreach (var (body, legs) in LegsBodies(yab, tre, rue, tf))
                KeptCase(dress, bibo.PathOf(chest), body, legs, body == tf, fail);

        // O' and O'': the YAB+ dress at the other YAB+ size, legs on Tre Large - Gen A.
        var medium = yab.Option("_top", YabChest, "Medium");
        var yiggle = yab.Option("_top", YabChest, "Yiggle - Medium");
        var (bytes, yabLegs, _) = YabDress(bibo, yab, candidates, medium);
        var treGen = tre.Option("_dwn", TreLegs, "Large - Gen A");
        KeptCase(Reading(bytes, yab, medium, yabLegs), yab.PathOf(yiggle), tre, treGen, false, fail);
        KeptCase(Reading(bytes, yab, yiggle, yabLegs), yab.PathOf(medium), tre, treGen, false, fail);
        Assert.True(fail.Count == 0, string.Join("\n", fail));
    }

    /// <summary>
    /// Why the automatic refit keeps a part on the garment's own body (AutoRefitTargets.PlanParts, KeptOnLead): on its
    /// path, the sweater dress kept on Bibo+ at another size with its legs on another body flips more chest triangles than
    /// the same refit within Bibo+ (measured 12 vs 10, 3 vs 2). Its cover and skin counts are not comparable with an
    /// "already fits" baseline, so they are logged only.
    /// </summary>
    [LocalDataFact(Dresses, Bibo, Rue, Yab, LocalData.UvMaps)]
    [Trait("Plan", "EDGE-auto-refit-part-bodies-31")]
    [Trait("Suite", "Diagnostic")]
    public void The_automatic_refit_kept_on_its_own_body_at_another_size_falls_short_of_its_own_body()
    {
        var (bibo, rue, yab) = (KeptOnOwnRig.Body.Of(Bibo), KeptOnOwnRig.Body.Of(Rue), KeptOnOwnRig.Body.Of(Yab));
        var dress = SweaterDress(bibo, [bibo, rue, yab]);
        string chestTo = bibo.PathOf(OtherSize(bibo, dress));
        var b1 = ChestBaseline(dress, Route.Auto, chestTo);
        output.WriteLine(MultiBodyMeasure.Describe(b1));
        var worse = new List<string>();
        foreach (var (body, legs) in new[] { (rue, rue.First("_dwn")), (yab, yab.First("_dwn")) })
        {
            string legsTo = body.PathOf(legs);
            var c = KeptOnOwnRig.Measure($"auto C legs {body.Dir}", dress, KeptOnOwnRig.Refit(dress, Route.Auto, chestTo, legsTo, across: true),
                                         chestTo, legsTo);
            output.WriteLine(MultiBodyMeasure.Describe(c) + $"; not comparable: cover, removed {c.Removed} vs {b1.Removed}");
            if (c.Regions[MultiBodyMeasure.Chest].Folds > b1.Regions[MultiBodyMeasure.Chest].Folds)
                worse.Add($"{body.Dir}: chest folds {c.Regions[MultiBodyMeasure.Chest].Folds} > {b1.Regions[MultiBodyMeasure.Chest].Folds}");
        }
        output.WriteLine(string.Join("\n", worse));
        Assert.NotEmpty(worse);
    }

    /// <summary>
    /// YAB+'s legs onto Tre's SFW legs are not one body's sizes, so the pair is refused (the Studio holds Preview on it,
    /// whatever the kept-on-own hold says) — and the same refit onto Tre alone is refused with the same words.
    /// </summary>
    [LocalDataFact(Dresses, Bibo, Rue, Yab, Tre, LocalData.UvMaps)]
    [Trait("Plan", "EDGE-keep-own-body-27")]
    [Trait("Suite", "Diagnostic")]
    public void Yab_legs_onto_tre_sfw_are_refused_as_on_one_body()
    {
        var (bibo, rue, yab, tre) = (KeptOnOwnRig.Body.Of(Bibo), KeptOnOwnRig.Body.Of(Rue), KeptOnOwnRig.Body.Of(Yab), KeptOnOwnRig.Body.Of(Tre));
        var medium = yab.Option("_top", YabChest, "Medium");
        var (bytes, yabLegs, _) = YabDress(bibo, yab, [bibo, rue, yab], medium);
        var treSfw = tre.Option("_dwn", TreLegs, "Medium - SFW");
        string? refusal = BodyRetarget.BuildPair("_dwn", yabLegs, tre.PathOf(treSfw), "_dwn", false, null, null, Maps.Value, out _);
        output.WriteLine($"Studio pair: {refusal}");
        Assert.NotNull(refusal);
        Assert.StartsWith("Only", refusal);
        var e = Assert.ThrowsAny<Exception>(() => LegsBaseline(Reading(bytes, yab, medium, yabLegs), Route.Studio, tre, treSfw));
        output.WriteLine($"one-body pair: {e.Message}");
        Assert.Contains(refusal, e.Message);
    }

    /// <summary>
    /// Each reading of the YAB+ dress has its own one-body baseline: refitted within YAB+ onto Yiggle - Medium, its chest
    /// cloth keeps the bust its reading's made-for chest gave it — iv_c_mune read as Medium, j_mune read as Yiggle.
    /// </summary>
    [LocalDataFact(Dresses, Bibo, Rue, Yab, LocalData.UvMaps)]
    [Trait("Plan", "AC-keep-own-body-8")]
    [Trait("Plan", "EDGE-keep-own-body-19")]
    [Trait("Plan", "EDGE-keep-own-body-26")]
    [Trait("Suite", "Diagnostic")]
    public void The_yab_dress_readings_have_their_own_one_body_baselines()
    {
        var (bibo, rue, yab) = (KeptOnOwnRig.Body.Of(Bibo), KeptOnOwnRig.Body.Of(Rue), KeptOnOwnRig.Body.Of(Yab));
        var medium = yab.Option("_top", YabChest, "Medium");
        var yiggle = yab.Option("_top", YabChest, "Yiggle - Medium");
        var (bytes, yabLegs, _) = YabDress(bibo, yab, [bibo, rue, yab], medium);
        var m = ChestBaseline(Reading(bytes, yab, medium, yabLegs), Route.Studio, yab.PathOf(yiggle));
        var y = ChestBaseline(Reading(bytes, yab, yiggle, yabLegs), Route.Studio, yab.PathOf(yiggle));
        output.WriteLine($"read as Medium: cloth bust [{m.ClothBust}]; read as Yiggle: cloth bust [{y.ClothBust}]");
        Assert.True(m.ClothBust.IvShare >= 0.95f, $"read as Medium: [{m.ClothBust}]");
        Assert.True(y.ClothBust.MuneShare >= 0.95f, $"read as Yiggle: [{y.ClothBust}]");
    }
}
