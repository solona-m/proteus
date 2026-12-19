using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using static Proteus.Tests.KeptOnOwnRig;

namespace Proteus.Tests;

/// <summary>
/// The bodies, garments, baselines and bone tables the kept-on-own acceptance rows share, each built once, on first use
/// (a fixture of skipped rows builds nothing). Baselines are keyed by everything they depend on, so a row never reads
/// another row's.
/// </summary>
public sealed class KeptOnOwnAcceptanceFixture
{
    /// <summary>What a baseline depends on: the garment, its made-for chest and legs, and the files it was refitted onto.</summary>
    internal readonly record struct BaselineKey(string Garment, string ChestFrom, string LegsFrom, string ChestTo, string LegsTo);

    internal sealed record Setup(Body Bibo, Body Rue, Body Yab, Body Tre, Body TandF, Garment Sweater, byte[] YabDress,
                                 string YabLegs, TimeSpan Took);

    private readonly Lazy<Setup> setup = new(() =>
    {
        var sw = Stopwatch.StartNew();
        var bibo = Body.Of(Bibo);
        var rue = Body.Of(Rue);
        var yab = Body.Of(Yab);
        var tre = Body.Of(Tre);
        var tf = Body.Of(TandF);
        var candidates = new[] { bibo, rue, yab };
        var sweater = SweaterDress(bibo, candidates);
        var (yabBytes, yabLegs, _) = YabDress(bibo, yab, candidates, yab.Option("_top", YabChest, "Medium"));
        return new Setup(bibo, rue, yab, tre, tf, sweater, yabBytes, yabLegs, sw.Elapsed);
    });

    private readonly ConcurrentDictionary<BaselineKey, MultiBodyMeasure.Outcome> baselines = new();
    private readonly ConcurrentDictionary<string, IReadOnlySet<string>> tables = new(StringComparer.OrdinalIgnoreCase);

    internal Setup Get => setup.Value;

    /// <summary>A baseline, made once a key.</summary>
    internal MultiBodyMeasure.Outcome Baseline(BaselineKey key, Func<MultiBodyMeasure.Outcome> make) => baselines.GetOrAdd(key, _ => make());

    /// <summary>A body file's bone table, parsed whole once (the code has no cheaper bone-name reader).</summary>
    internal IReadOnlySet<string> Table(string path)
        => tables.GetOrAdd(path, p => SecondSkinWriter.Parse(File.ReadAllBytes(p)).BoneNames.ToHashSet(StringComparer.Ordinal));
}

/// <summary>
/// A garment kept on the body it was made for while its legs go onto another body mod, refitted in the Studio with the new
/// body's skin, against the same garment refitted onto each body alone (plan keep-own-body, Step 2): the release gate for
/// lifting the Studio's hold on it (<see cref="StudioPartBodies.HeldPart"/>).
/// </summary>
[Trait("Speed", "Slow")]
public sealed class KeptOnOwnBodyAcceptanceTests(KeptOnOwnAcceptanceFixture fixture, ITestOutputHelper output)
    : IClassFixture<KeptOnOwnAcceptanceFixture>
{
    private static readonly TimeSpan RowBudget = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SetupBudget = TimeSpan.FromSeconds(7.5);

    private static string Normal(string path) => Path.GetFullPath(path);

    /// <summary>
    /// The fixture's setup, its time logged against its budget. The budgets (plan keep-own-body R7-8) are measured idle
    /// and acted on by moving the test, never asserted here: under the full suite's parallel load the wall clock says
    /// more about the machine than the refit.
    /// </summary>
    private KeptOnOwnAcceptanceFixture.Setup Setup()
    {
        var s = fixture.Get;
        output.WriteLine($"fixture setup {s.Took.TotalSeconds:F1} s (budget {SetupBudget.TotalSeconds} s idle)");
        return s;
    }

    /// <summary>The gate on the row's made-for files lifts it, with no skin below the made-for chest's waist line.</summary>
    private void AssertLifted(Garment g, List<string> fail)
    {
        var answer = Claim(g);
        int below = SkinBelowWaist(g);
        output.WriteLine($"{g.Name}: skin below the waist {below}; claim {answer}");
        if (answer.Error != null) fail.Add($"{g.Name}: the skin check failed: {answer.Error}");
        else if (answer.Claims) fail.Add($"{g.Name}: the gate holds it (re-plan)");
        if (below != 0) fail.Add($"{g.Name}: {below} skin triangles below the waist line");
    }

    private void Report(List<string> fail, Stopwatch row, TimeSpan parse)
    {
        var refit = row.Elapsed - parse;
        output.WriteLine($"row {refit.TotalSeconds:F1} s without the bone tables' {parse.TotalSeconds:F1} s (budget {RowBudget.TotalSeconds} s idle)");
        Assert.True(fail.Count == 0, string.Join("\n", fail));
    }

    [LocalDataTheory(Dresses, Bibo, Rue, Yab, TandF, LocalData.TreMod, LocalData.UvMaps)]
    [InlineData("Medium")]
    [InlineData("Yiggle - Medium")]
    [Trait("Plan", "AC-keep-own-body-2")]
    [Trait("Plan", "AC-keep-own-body-3")]
    [Trait("Plan", "AC-keep-own-body-8")]
    [Trait("Plan", "EDGE-keep-own-body-4")]
    [Trait("Plan", "EDGE-keep-own-body-17")]
    [Trait("Plan", "EDGE-keep-own-body-19")]
    [Trait("Plan", "EDGE-keep-own-body-26")]
    public void The_users_yab_dress_kept_on_yab_with_its_legs_on_tre_refits_as_on_one_body(string reading)
    {
        var s = Setup();
        var row = Stopwatch.StartNew();
        var fail = new List<string>();
        var madeOn = s.Yab.Option("_top", YabChest, reading);
        var otherReading = s.Yab.Option("_top", YabChest, reading == "Medium" ? "Yiggle - Medium" : "Medium");
        var g = Reading(s.YabDress, s.Yab, madeOn, s.YabLegs);
        var treGen = s.Tre.Option("_dwn", TreLegs, "Large - Gen A");
        string chestTo = s.Yab.PathOf(s.Yab.Option("_top", YabChest, "Yiggle - Medium"));
        string legsTo = s.Tre.PathOf(treGen);
        AssertLifted(g, fail);

        var c = KeptOnOwnRig.Measure($"C ({reading})", g, KeptOnOwnRig.Refit(g, Route.Studio, chestTo, legsTo, across: true), chestTo, legsTo);
        // B1 by structure: its key is this reading's made-for chest, never the other reading's.
        var b1Key = new KeptOnOwnAcceptanceFixture.BaselineKey(g.Name, g.ChestFrom, g.LegsFrom, chestTo, g.LegsFrom);
        var otherKey = b1Key with { ChestFrom = s.Yab.PathOf(otherReading) };
        Assert.Equal(Normal(s.Yab.PathOf(madeOn)), Normal(b1Key.ChestFrom));
        Assert.NotEqual(b1Key, otherKey);
        var b1 = fixture.Baseline(b1Key, () => ChestBaseline(g, Route.Studio, chestTo));
        var b2Chest = s.Tre.PathOf(s.Tre.ChestLike(treGen));
        var b2 = fixture.Baseline(new KeptOnOwnAcceptanceFixture.BaselineKey(g.Name, g.ChestFrom, g.LegsFrom, b2Chest, legsTo),
                                  () => LegsBaseline(g, Route.Studio, s.Tre, treGen));
        output.WriteLine(MultiBodyMeasure.Describe(c));
        output.WriteLine("   " + MultiBodyMeasure.Describe(b1));
        output.WriteLine("   " + MultiBodyMeasure.Describe(b2));
        fail.AddRange(MultiBodyMeasure.Judge(c, b1, b2));

        // The garment's own bones, against every body table the refit could have drawn from: parsed apart from the row.
        var parse = Stopwatch.StartNew();
        var bodies = new[] { s.Bibo, s.Yab, s.Rue, s.Tre, s.TandF };
        var bodyTables = bodies.Select(b => (b.Dir, Tables: new[] { "_top", "_dwn" }
                                                      .SelectMany(slot => b.Catalog.For(slot, Race))
                                                      .Select(o => fixture.Table(b.PathOf(o))).ToList()))
                               .ToList();
        parse.Stop();
        output.WriteLine($"bone tables: {string.Join(", ", bodyTables.Select(t => $"{t.Dir} {t.Tables.Count}"))} in {parse.Elapsed.TotalSeconds:F1} s");
        foreach (var b in bodies)
        {
            var mine = bodyTables.Single(t => t.Dir == b.Dir).Tables;
            Assert.True(mine.Count > 0 && mine.All(t => t.Count > 0), $"{b.Dir}: no bone tables, or an empty one");
        }
        var authored = SecondSkinWriter.Parse(g.Bytes).BoneNames.ToHashSet(StringComparer.Ordinal);
        var own = MultiBodyMeasure.OwnBones(authored, bodyTables.SelectMany(t => t.Tables));
        output.WriteLine($"own bones: {string.Join(", ", own.OrderBy(b => b, StringComparer.Ordinal))}");
        fail.AddRange(MultiBodyMeasure.JudgeRig(c, b1, b2, own));
        Report(fail, row, parse.Elapsed);
    }

    [LocalDataTheory(Dresses, Bibo, Rue, Yab, TandF, LocalData.TreMod, LocalData.UvMaps)]
    [InlineData("own")]
    [InlineData("other")]
    [Trait("Plan", "AC-keep-own-body-2")]
    [Trait("Plan", "AC-keep-own-body-3")]
    [Trait("Plan", "EDGE-keep-own-body-1")]
    [Trait("Plan", "EDGE-keep-own-body-2")]
    [Trait("Plan", "EDGE-keep-own-body-4")]
    [Trait("Plan", "EDGE-keep-own-body-18")]
    public void The_sweater_dress_kept_on_bibo_with_its_legs_on_tre_sfw_refits_as_on_one_body(string chest)
    {
        var s = Setup();
        var row = Stopwatch.StartNew();
        var fail = new List<string>();
        var g = s.Sweater;
        string chestTo = g.ChestFrom;
        if (chest == "other")
        {
            var other = OtherSize(s.Bibo, g);
            Assert.Equal("Nude - Small", other.Name);
            chestTo = s.Bibo.PathOf(other);
        }
        var treSfw = s.Tre.Option("_dwn", TreLegs, "Medium - SFW");
        string legsTo = s.Tre.PathOf(treSfw);
        AssertLifted(g, fail);

        var c = KeptOnOwnRig.Measure($"C ({chest})", g, KeptOnOwnRig.Refit(g, Route.Studio, chestTo, legsTo, across: true), chestTo, legsTo);
        var b1 = fixture.Baseline(new KeptOnOwnAcceptanceFixture.BaselineKey(g.Name, g.ChestFrom, g.LegsFrom, chestTo, g.LegsFrom),
                                  () => ChestBaseline(g, Route.Studio, chestTo));
        var b2Chest = s.Tre.PathOf(s.Tre.ChestLike(treSfw));
        var b2 = fixture.Baseline(new KeptOnOwnAcceptanceFixture.BaselineKey(g.Name, g.ChestFrom, g.LegsFrom, b2Chest, legsTo),
                                  () => LegsBaseline(g, Route.Studio, s.Tre, treSfw));
        output.WriteLine(MultiBodyMeasure.Describe(c));
        output.WriteLine("   " + MultiBodyMeasure.Describe(b1));
        output.WriteLine("   " + MultiBodyMeasure.Describe(b2));
        fail.AddRange(MultiBodyMeasure.Judge(c, b1, b2));
        Report(fail, row, TimeSpan.Zero);
    }
}
