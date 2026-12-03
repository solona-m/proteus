using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// On demand: every Slay Ride size model under a folder — <c>PROTEUS_SLAY_DIR</c>, else the installed mod's
/// <c>Body Retarget</c> folder — scanned for skin in front of the bodice over the whole bust
/// (<see cref="NippleClipMeasure.BustScan"/>), with the garment as its author made it first: the bar.
/// </summary>
[Trait("Suite", "Diagnostic")]
[Trait("Speed", "Slow")]
public sealed class SlayRideBustScanDiagnosticTests(ITestOutputHelper o)
{
    /// <summary>The parts the bust is read through: the bodice and the fur roll along its top.</summary>
    internal static readonly string[] Bodice = ["1.1", "1.3"];

    [LocalDataFact(LocalData.SlayRideMod, LocalData.NeolitheMod, LocalData.RueMod, LocalData.UvMaps)]
    public void Scan_the_sizes()
    {
        string mod = LocalData.Path(LocalData.SlayRideMod);
        string dir = Environment.GetEnvironmentVariable("PROTEUS_SLAY_DIR") is { Length: > 0 } given
            ? given
            : Path.Combine(mod, "Body Retarget");
        var garment = ModelPartReader.Read(File.ReadAllBytes(Path.Combine(mod, SlayRideNippleClipLocalTests.Garment)))!;
        o.WriteLine($"as authored: {NippleClipMeasure.BustScan(garment, Bodice)}");
        var pairs = NippleClipMeasure.CardPairs(garment, SlayRideNippleClipLocalTests.Bodice(garment), SlayRideNippleClipLocalTests.Cards);
        var rootedNodes = SlayRideFaceTraceDiagnosticTests.RootedNodes(garment, SlayRideFaceTraceDiagnosticTests.RootedTriangles());
        foreach (var file in Directory.EnumerateFiles(dir, "*.mdl", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            var m = ModelPartReader.Read(File.ReadAllBytes(file))!;
            var (mean, edge, edgeMax, _) = NippleClipMeasure.BodiceStandoff(m, "1.1");
            var turned = NippleClipMeasure.TurnedOverByPart(garment, m);
            var inv = SlayRideNippleClipDiagnosticTests.Inversions(garment, m, rootedNodes);
            var behind = NippleClipMeasure.CardsBehind(garment, m, pairs, SlayRideNippleClipLocalTests.Cards);
            o.WriteLine($"{Path.GetRelativePath(dir, file)}: {NippleClipMeasure.BustScan(m, Bodice)}; standoff mean "
                      + $"{mean * 1000:F1} mm, top band {edge * 1000:F1} (max {edgeMax * 1000:F1}); turned 1.1 {turned.GetValueOrDefault("1.1")} "
                      + $"1.2 {turned.GetValueOrDefault("1.2")} 1.3 {turned.GetValueOrDefault("1.3")}; cards behind {behind.Count(b => b > 0.0005f)}"
                      + $"/{behind.Length} worst {behind.Max() * 1000:F1} mm; inverted {inv.Real} real {inv.Cards} cards");
        }
    }

    /// <summary>
    /// Every size under <c>PROTEUS_SLAY_DIR</c> against the same size under <c>PROTEUS_SLAY_REF</c> (another run's
    /// <c>Body Retarget</c> folder): visible fur cards more than 0.5 mm behind the bodice, the bodice's standoff ray for
    /// ray, bodice triangles turned over near the tips, and covered points left in front of a real (not rooted) cover.
    /// </summary>
    [LocalDataFact(LocalData.SlayRideMod, LocalData.NeolitheMod, LocalData.RueMod, LocalData.UvMaps)]
    public void Compare_the_sizes()
    {
        string mod = LocalData.Path(LocalData.SlayRideMod);
        string? dir = Environment.GetEnvironmentVariable("PROTEUS_SLAY_DIR"), reference = Environment.GetEnvironmentVariable("PROTEUS_SLAY_REF");
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(reference)) { o.WriteLine("set PROTEUS_SLAY_DIR and PROTEUS_SLAY_REF"); return; }
        var garment = ModelPartReader.Read(File.ReadAllBytes(Path.Combine(mod, SlayRideNippleClipLocalTests.Garment)))!;
        var pairs = NippleClipMeasure.CardPairs(garment, SlayRideNippleClipLocalTests.Bodice(garment), SlayRideNippleClipLocalTests.Cards);
        var rootedNodes = SlayRideFaceTraceDiagnosticTests.RootedNodes(garment, SlayRideFaceTraceDiagnosticTests.RootedTriangles());
        foreach (var file in Directory.EnumerateFiles(dir, "*.mdl", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            string rel = Path.GetRelativePath(dir, file), refFile = Path.Combine(reference, rel);
            if (!File.Exists(refFile)) continue;
            var now = ModelPartReader.Read(File.ReadAllBytes(file))!;
            var was = ModelPartReader.Read(File.ReadAllBytes(refFile))!;
            int Visible(ModelParts m)
            {
                var (behind, visible) = NippleClipMeasure.CardsBehindWhere(garment, m, pairs, SlayRideNippleClipLocalTests.Cards);
                return behind.Where((b, k) => visible[k] && b > 0.0005f).Count();
            }
            var (median, p90, rays) = NippleClipMeasure.PairedStandoff(was, now, "1.1");
            var (cMedian, cP90, cRays) = NippleClipMeasure.PairedStandoff(was, now, "1.1", clearInA: 0.001f);
            int turnedWas = NippleClipMeasure.TurnedOverByPart(garment, was, 0.09f).GetValueOrDefault("1.1");
            int turnedNow = NippleClipMeasure.TurnedOverByPart(garment, now, 0.09f).GetValueOrDefault("1.1");
            var invWas = SlayRideNippleClipDiagnosticTests.Inversions(garment, was, rootedNodes);
            var invNow = SlayRideNippleClipDiagnosticTests.Inversions(garment, now, rootedNodes);
            o.WriteLine($"{rel.Split(Path.DirectorySeparatorChar)[0]}: visible cards behind {Visible(was)} -> {Visible(now)}; "
                      + $"standoff paired median {median * 1000:F3} p90 {p90 * 1000:F3} mm ({rays} rays), clear >=1 mm median "
                      + $"{cMedian * 1000:F3} p90 {cP90 * 1000:F3} ({cRays}); turned 1.1 near tips "
                      + $"{turnedWas} -> {turnedNow}; real inversions {invWas.Real} -> {invNow.Real}");
        }
    }
}
