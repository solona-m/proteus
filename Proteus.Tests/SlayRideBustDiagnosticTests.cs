using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// On demand: the twelve Slay Ride sizes reported clipping (plan slay-ride-bust-clip), as three size-set runs made them —
/// this build (<see cref="LocalData.SlayRideNow"/>), this build without the rooted margin
/// (<see cref="LocalData.SlayRideMarginless"/>) and the build before the change (<see cref="LocalData.SlayRideFresh"/>) —
/// each a work copy of the mod remade by the refit CLI's <c>--size-set</c>, its <c>Body Retarget</c> folder named. The bars
/// are the values measured on the build that shipped the change: the refit is deterministic, so a bar with no headroom
/// holds until a later change moves the output, which then re-measures them.
/// </summary>
[Trait("Suite", "Diagnostic")]
[Trait("Speed", "Slow")]
public sealed class SlayRideBustDiagnosticTests(ITestOutputHelper o)
{
    /// <summary>Each listed size: its folder in a size set's <c>Body Retarget</c>, the deepest the skin may stand through the
    /// bodice and fur roll (mm) and how many skin points may stand more than 1 mm through. 1.0 mm and none, but where the
    /// build measured more (unrounded: Neolithe M 1.070, Rue M 1.118, Rue L 1.484, Rosaline Coconut 1.074 mm; a size passes below its bar + 0.05).</summary>
    internal static readonly (string Size, float Bar, int Over1mm)[] Listed =
    [
        ("Neolithe M", 1.1f, 10), ("Neolithe L", 1.0f, 0),
        ("Bibo S", 1.0f, 0), ("Bibo M", 1.0f, 0), ("Bibo L", 1.0f, 0),
        ("Rue S", 1.0f, 0), ("Rue M", 1.1f, 2), ("Rue L", 1.5f, 34),
        ("YAB S", 1.0f, 0), ("YAB Buff S", 1.0f, 0), ("Tre S", 1.0f, 0),
        ("Rosaline Coconut", 1.1f, 1),
    ];

    /// <summary>The largest the bodice's standoff grew over the build before, paired ray for ray, at the median and the 90th
    /// percentile over the listed sizes (mm; both Rosaline Coconut, 0.679881 and 1.958218, rounded up to 0.001); and the
    /// median over rays that stood 1 mm clear already (Rosaline Coconut 0.463400).</summary>
    internal const float TotalMedianGainMm = 0.680f, TotalP90GainMm = 1.959f, ClearRayMedianGainMm = 0.464f;

    /// <summary>What the rooted margin alone may add to the standoff, against the same build without it (mm; measured at
    /// most 0.001884 at the median, Neolithe L, and 0.759260 at the 90th percentile, Bibo M).</summary>
    internal const float MarginMedianGainMm = 0.05f, MarginP90GainMm = 0.8f;

    /// <summary>Real-layer inversions the rooted margin may add per size, against the same build without it: 1, and 2 on
    /// Bibo L (12 to 14 on the solver's split: one behind an unrooted fur card, one behind the bodice).</summary>
    private static int MarginInversionSlack(string size) => size == "Bibo L" ? 2 : 1;

    /// <summary>Real-layer inversions every new rule together may add per size against the build before (12: Rue M 9 to 21,
    /// nearly all from the holds — 20 without the margin).</summary>
    private const int TotalInversionSlack = 12;

    /// <summary>Visible fur cards (a card point in front of the skin) more than 0.5 mm behind the bodice the margin alone may
    /// add (7: Rue L 60 to 67), and every new rule together (12: Rue M 46 to 58).</summary>
    internal const int MarginCardSlack = 7, TotalCardSlack = 12;

    /// <summary>Bodice (1.1) and fur roll (1.3) triangles the new rules may turn over beyond the build before (20; Rue L's
    /// bodice measured 23 to 37), and fur cards (1.2) beyond 1% of the card part's triangles.</summary>
    private const int TurnSlack = 20;

    private static readonly string[] Bodice = SlayRideBustScanDiagnosticTests.Bodice;

    private static string Model(string run, string size)
        => Path.Combine(LocalData.Path(run), size, "chara", "equipment", "e0231", "model", "c0201e0231_top.mdl");

    private static ModelParts Read(string run, string size) => ModelPartReader.Read(File.ReadAllBytes(Model(run, size)))!;

    private static ModelParts Garment()
        => ModelPartReader.Read(File.ReadAllBytes(Path.Combine(LocalData.Path(LocalData.SlayRideMod), SlayRideNippleClipLocalTests.Garment)))!;

    [LocalDataFact(LocalData.SlayRideNow)]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-16")]
    public void Every_listed_size_was_remade()
    {
        // Each listed size has a model in the run: a size the set skipped measures nothing.
        foreach (var (size, _, _) in Listed)
            Assert.True(File.Exists(Model(LocalData.SlayRideNow, size)), $"{size}: no model in {LocalData.SlayRideNow}");
    }

    [LocalDataFact(LocalData.SlayRideNow, LocalData.SlayRideFresh)]
    [Trait("Plan", "AC-slay-ride-bust-clip-1")]
    public void Every_listed_size_is_clear()
    {
        // [AC-slay-ride-bust-clip-1] Each listed size within its bar, and no deeper than before; and each bar a fix: no
        // looser than the size was before.
        var failures = new List<string>();
        foreach (var (size, bar, over) in Listed)
        {
            var now = NippleClipMeasure.BustScan(Read(LocalData.SlayRideNow, size), Bodice);
            var was = NippleClipMeasure.BustScan(Read(LocalData.SlayRideFresh, size), Bodice);
            o.WriteLine($"{size}: {was.Worst * 1000:F3} -> {now.Worst * 1000:F3} mm, {was.Over1mm} -> {now.Over1mm} points > 1 mm");
            Assert.True(bar <= 1.3f || size == "Rue L", $"{size}: the bar {bar} mm is no fix");
            if (now.Worst * 1000f >= bar + 0.05f || now.Over1mm > over) failures.Add($"{size}: {now}");
            if (now.Worst > was.Worst) failures.Add($"{size}: deeper than before ({was.Worst * 1000:F3} mm)");
            if (bar / 1000f > was.Worst) failures.Add($"{size}: the bar {bar} mm is looser than before ({was.Worst * 1000:F3} mm)");
            if (over > was.Over1mm) failures.Add($"{size}: {over} points > 1 mm allowed, {was.Over1mm} before");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [LocalDataFact(LocalData.SlayRideMod, LocalData.SlayRideNow, LocalData.SlayRideMarginless, LocalData.SlayRideFresh)]
    [Trait("Plan", "AC-slay-ride-bust-clip-3")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-35")]
    public void No_listed_size_folds_more()
    {
        // [AC-slay-ride-bust-clip-3] The bodice and the roll each turn no more than TurnSlack more triangles than before, the
        // cards no more than 1% of theirs; near the tips the margin turns none more than the same build without it.
        var garment = Garment();
        int cardTris = garment.Parts.Single(p => p.Island < 0 && p.Label == SlayRideNippleClipLocalTests.Cards).Triangles.Length / 3;
        var failures = new List<string>();
        foreach (var (size, _, _) in Listed)
        {
            var now = Read(LocalData.SlayRideNow, size);
            var was = Read(LocalData.SlayRideFresh, size);
            var bare = Read(LocalData.SlayRideMarginless, size);
            var t = NippleClipMeasure.TurnedOverByPart(garment, now);
            var f = NippleClipMeasure.TurnedOverByPart(garment, was);
            int nearNow = NippleClipMeasure.TurnedOverByPart(garment, now, 0.09f).GetValueOrDefault("1.1");
            int nearWas = NippleClipMeasure.TurnedOverByPart(garment, was, 0.09f).GetValueOrDefault("1.1");
            int nearBare = NippleClipMeasure.TurnedOverByPart(garment, bare, 0.09f).GetValueOrDefault("1.1");
            o.WriteLine($"{size}: 1.1 {f["1.1"]} -> {t["1.1"]}, 1.2 {f["1.2"]} -> {t["1.2"]}, 1.3 {f["1.3"]} -> {t["1.3"]}; " +
                        $"near the tips {nearWas} -> {nearNow} ({nearNow - nearWas:+0;-0;0} vs before, {nearBare} without the margin)");
            if (t["1.1"] > f["1.1"] + TurnSlack) failures.Add($"{size}: bodice {f["1.1"]} -> {t["1.1"]}");
            if (t["1.3"] > f["1.3"] + TurnSlack) failures.Add($"{size}: roll {f["1.3"]} -> {t["1.3"]}");
            if (t["1.2"] > f["1.2"] + cardTris / 100) failures.Add($"{size}: cards {f["1.2"]} -> {t["1.2"]}");
            if (nearNow > nearBare) failures.Add($"{size}: near the tips {nearNow}, {nearBare} without the margin");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [LocalDataFact(LocalData.SlayRideMod, LocalData.SlayRideNow, LocalData.SlayRideMarginless, LocalData.SlayRideFresh)]
    [Trait("Plan", "AC-slay-ride-bust-clip-4")]
    public void Few_more_visible_fur_cards_end_behind_the_bodice()
    {
        // [AC-slay-ride-bust-clip-4] Few more visible fur cards end behind the bodice. Hidden card points (roots inside the
        // chest) are not counted, and not bounded.
        var garment = Garment();
        var pairs = NippleClipMeasure.CardPairs(garment, SlayRideNippleClipLocalTests.Bodice(garment), SlayRideNippleClipLocalTests.Cards);
        int Visible(ModelParts m)
        {
            var (behind, visible) = NippleClipMeasure.CardsBehindWhere(garment, m, pairs, SlayRideNippleClipLocalTests.Cards);
            return behind.Where((b, k) => visible[k] && b > 0.0005f).Count();
        }
        var failures = new List<string>();
        foreach (var (size, _, _) in Listed)
        {
            int now = Visible(Read(LocalData.SlayRideNow, size));
            int bare = Visible(Read(LocalData.SlayRideMarginless, size));
            int was = Visible(Read(LocalData.SlayRideFresh, size));
            o.WriteLine($"{size}: visible cards behind {was} before, {bare} without the margin, {now} now");
            if (now > bare + MarginCardSlack || now > was + TotalCardSlack) failures.Add($"{size}: {was} / {bare} / {now}");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [LocalDataFact(LocalData.SlayRideNow, LocalData.SlayRideMarginless, LocalData.SlayRideFresh)]
    [Trait("Plan", "AC-slay-ride-bust-clip-5")]
    public void The_bodice_balloons_only_modestly()
    {
        // [AC-slay-ride-bust-clip-5] Ray for ray, the margin alone adds next to nothing; every rule together stands the bodice
        // out about 1.2-2.0 mm at the 90th percentile (median up to 0.68 mm) — the holds keep the cloth off where the build
        // before let it sink — and the neckline's top band no more than 0.7 mm further on average, 1.5 mm at most.
        var failures = new List<string>();
        foreach (var (size, _, _) in Listed)
        {
            var now = Read(LocalData.SlayRideNow, size);
            var was = Read(LocalData.SlayRideFresh, size);
            var bare = Read(LocalData.SlayRideMarginless, size);
            var margin = NippleClipMeasure.PairedStandoff(bare, now, "1.1");
            var total = NippleClipMeasure.PairedStandoff(was, now, "1.1");
            var clear = NippleClipMeasure.PairedStandoff(was, now, "1.1", clearInA: 0.001f);
            var bandNow = NippleClipMeasure.BodiceStandoff(now, "1.1");
            var bandWas = NippleClipMeasure.BodiceStandoff(was, "1.1");
            o.WriteLine($"{size}: margin median {margin.Median * 1000:F6} p90 {margin.P90 * 1000:F6} ({margin.Rays}); total median " +
                        $"{total.Median * 1000:F6} p90 {total.P90 * 1000:F6} ({total.Rays}); clear median {clear.Median * 1000:F6} " +
                        $"({clear.Rays}); top band {bandWas.TopBandMean * 1000:F3} -> {bandNow.TopBandMean * 1000:F3} mean, " +
                        $"{bandWas.TopBandMax * 1000:F3} -> {bandNow.TopBandMax * 1000:F3} max ({bandNow.TopBandCount} vertices)");
            if (margin.Rays <= 200 || total.Rays <= 200) failures.Add($"{size}: too few rays ({margin.Rays}, {total.Rays})");
            if (bandNow.TopBandCount <= 20) failures.Add($"{size}: top band of {bandNow.TopBandCount} vertices");
            if (margin.Median * 1000f > MarginMedianGainMm || margin.P90 * 1000f > MarginP90GainMm) failures.Add($"{size}: the margin's own gain");
            if (total.Median * 1000f > TotalMedianGainMm || total.P90 * 1000f > TotalP90GainMm) failures.Add($"{size}: the total gain");
            if (clear.Median * 1000f > ClearRayMedianGainMm) failures.Add($"{size}: the gain on rays already clear");
            if (bandNow.TopBandMean > bandWas.TopBandMean + 0.0007f || bandNow.TopBandMax > bandWas.TopBandMax + 0.0015f)
                failures.Add($"{size}: the top band");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [LocalDataFact(LocalData.SlayRideMod, LocalData.NeolitheMod, LocalData.RueMod, LocalData.UvMaps,
                   LocalData.SlayRideNow, LocalData.SlayRideMarginless, LocalData.SlayRideFresh)]
    [Trait("Plan", "AC-slay-ride-bust-clip-7")]
    public void Real_layers_are_no_more_inverted()
    {
        // [AC-slay-ride-bust-clip-7] Covered points left in front of a cover not rooted on all three corners (the solver's
        // own rooted nodes), per size: the margin adds at most its slack, every rule together at most TotalInversionSlack.
        // The part-label split and the all-rooted (card) counts print beside it, unbarred.
        var garment = Garment();
        var rooted = SlayRideFaceTraceDiagnosticTests.RootedNodes(garment, SlayRideFaceTraceDiagnosticTests.RootedTriangles());
        var byLabel = new bool[rooted.Length];
        var sets = BodyRetarget.Sets.From(garment);
        foreach (int v in garment.Parts.Where(p => p.Island < 0 && p.Label == SlayRideNippleClipLocalTests.Cards).SelectMany(p => p.Triangles))
            if (sets.NodeOf[v] >= 0) byLabel[sets.NodeOf[v]] = true;
        var failures = new List<string>();
        foreach (var (size, _, _) in Listed)
        {
            var now = SlayRideNippleClipDiagnosticTests.Inversions(garment, Read(LocalData.SlayRideNow, size), rooted);
            var bare = SlayRideNippleClipDiagnosticTests.Inversions(garment, Read(LocalData.SlayRideMarginless, size), rooted);
            var was = SlayRideNippleClipDiagnosticTests.Inversions(garment, Read(LocalData.SlayRideFresh, size), rooted);
            var labelNow = SlayRideNippleClipDiagnosticTests.Inversions(garment, Read(LocalData.SlayRideNow, size), byLabel);
            var labelBare = SlayRideNippleClipDiagnosticTests.Inversions(garment, Read(LocalData.SlayRideMarginless, size), byLabel);
            var labelWas = SlayRideNippleClipDiagnosticTests.Inversions(garment, Read(LocalData.SlayRideFresh, size), byLabel);
            o.WriteLine($"{size}: real {was.Real} -> {bare.Real} -> {now.Real} (before -> no margin -> now); cards {was.Cards} -> " +
                        $"{bare.Cards} -> {now.Cards}; by label real {labelWas.Real} -> {labelBare.Real} -> {labelNow.Real}");
            if (now.Real > bare.Real + MarginInversionSlack(size)) failures.Add($"{size}: the margin's {bare.Real} -> {now.Real}");
            if (now.Real > was.Real + TotalInversionSlack) failures.Add($"{size}: {was.Real} -> {now.Real} in all");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
