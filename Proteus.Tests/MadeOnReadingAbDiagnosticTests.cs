using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// made-on-reading's merge gate (#143): every garment detected with and without the whole read, in the search order the
/// automatic refit builds, every mod switched on. Zero triggers on game gear; at most 3.0 s parse-cold and 1.0 s warm
/// added per triggered garment; identical answers when nothing triggers; Slay Ride with ProteusDress moves to Neolithe.
/// Every other changed answer is printed, as tie flips or real fixes, for the merge record. Run alone (shared caches).
/// </summary>
[Trait("Suite", "Diagnostic")]
[Trait("Speed", "Slow")]
public class MadeOnReadingAbDiagnosticTests(ITestOutputHelper output)
{
    private const string Neolithe = "Neolithe [ALL IN ONE]", Tbse = "The Body SE";

    private static readonly string[] CorpusMods =
        ["Equinox - by Solona", "Precious - by Solona", "[HS] Savannah (Default)", "BiboPlus Sheer Elegance", "Slay Ride - by Solona",
         "geometric - by solona"];   // a second real trigger: its skirt beside "fix pubes", a one-size copy of a Bibo+ legs size

    private static readonly int[] WomenTops = [231, 279, 631, 6045, 6191, 6255], WomenLegs = [194, 231, 279, 6045, 6191, 6255];
    private static readonly int[] MenTops = [231, 279, 6045], MenLegs = [194, 279, 6045];

    /// <summary>What step 2 chose among (<see cref="RefitCore.ChoiceSeen"/>): every family mod's share, the choice, the
    /// rule that decided, and the mods read whole.</summary>
    private sealed record Choice(Dictionary<string, float> Shares, string? Chosen, string Rule, HashSet<string> WholeRead);

    /// <summary>The whole reads' own time, from their notes.</summary>
    private static double WholeReadMs(IEnumerable<string> notes)
        => notes.Where(n => n.StartsWith("read whole, as", StringComparison.Ordinal))
                .Select(n => System.Text.RegularExpressions.Regex.Match(n, @"sizes read in (\d+) ms"))
                .Where(m => m.Success).Sum(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));

    private sealed record Garment(string Name, byte[] Bytes, string Slot, string Race, bool Game);

    private static IEnumerable<Garment> ModGarments(string root, string name)
    {
        foreach (var piece in SizeSetRefit.PiecesOf(root, null, includeEnds: false).Where(p => p.Slot is "_top" or "_dwn"))
            foreach (var (option, file) in piece.Options)
            {
                string path = BodySizeCatalog.ResolveCaseInsensitive(root, file);
                if (!File.Exists(path)) continue;
                yield return new Garment($"{name} | {piece.Label} | {option}", File.ReadAllBytes(path), piece.Slot, piece.Race, false);
            }
    }

    private static IEnumerable<Garment> GameGarments(Func<string, byte[]?> game)
    {
        IEnumerable<Garment> List(string race, string slot, int[] sets)
        {
            int found = 0, set = 0;
            var wanted = new Queue<int>(sets);
            while (found < sets.Length)
            {
                set = wanted.Count > 0 ? wanted.Dequeue() : set + 1;
                if (set > 9999) yield break;
                string path = $"chara/equipment/e{set:D4}/model/c{race}e{set:D4}{slot}.mdl";
                if (game(path) is not { } bytes) continue;   // a missing one: the next set id up
                found++;
                yield return new Garment($"game {path}", bytes, slot, race, true);
            }
        }
        return List("0201", "_top", WomenTops).Concat(List("0201", "_dwn", WomenLegs))
            .Concat(List("0101", "_top", MenTops)).Concat(List("0101", "_dwn", MenLegs));
    }

    [LocalDataFact(LocalData.Mods, LocalData.GameData, LocalData.BeachBriefsPack, LocalData.GeometricMod, LocalData.FixPubesMod, MadeOnReadingLocalTests.SlayRideBySolona,
                   MadeOnReadingLocalTests.ProteusDressPack)]
    public void Whole_read_changes_only_what_it_should()
    {
        var game = SizeSetBatchData.Game();
        var bodies = SizeSetBatch.ScanBodies(LocalData.Path(LocalData.Mods)).Select(b => (b.Dir, b.Catalog)).ToList();
        bodies.Add(("ProteusDress", BodySizeCatalog.Read(SizeSetSkinMisfitTests.Unpacked(MadeOnReadingLocalTests.ProteusDressPack))));

        var garments = new List<Garment>();
        foreach (var mod in CorpusMods)
        {
            string dir = Path.Combine(LocalData.Path(LocalData.Mods), mod);
            if (Directory.Exists(dir)) garments.AddRange(ModGarments(dir, mod));
            else output.WriteLine($"not installed: {mod}");
        }
        garments.AddRange(ModGarments(SizeSetSkinMisfitTests.Unpacked(LocalData.BeachBriefsPack), "Beach Briefs"));
        garments.AddRange(GameGarments(game));

        int triggered = 0, gameTriggers = 0;
        var problems = new List<string>();
        var tieFlips = new List<string>();
        var fixes = new List<string>();
        var preferTies = new List<string>();
        var perSizeCold = new List<double>();
        var perSizeWarm = new List<double>();
        bool slayRideFixed = false, geometricBibo = false;
        foreach (var g in garments)
        {
            bool men = g.Race == "0101";
            string targetDir = men ? Tbse : Neolithe;
            if (bodies.All(b => b.Dir != targetDir)) continue;
            var vanilla = VanillaBodyCatalog.Read(g.Race, game);
            var target = bodies.Single(b => b.Dir == targetDir);
            var order = RefitCore.SearchOrder(targetDir, target.Catalog, bodies.Where(b => b.Dir != targetDir), vanilla);
            if (ModelPartReader.Read(g.Bytes) is not { } parts) continue;
            var bones = new HashSet<string>(SecondSkinWriter.Parse(g.Bytes).BoneNames, StringComparer.Ordinal);

            (AutoRefitDecisions.Pick? Pick, List<string> Notes, double Ms, Choice? Seen) Run(bool noWholeRead)
            {
                var notes = new List<string>();
                Choice? seen = null;
                RefitCore.ChoiceSeen.Value = (full, chosen, rule, whole) => seen = new Choice(
                    full.ToDictionary(m => m.Dir, m => m.Share, StringComparer.OrdinalIgnoreCase), chosen, rule,
                    new HashSet<string>(whole, StringComparer.OrdinalIgnoreCase));
                var clock = Stopwatch.StartNew();
                var pick = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoWholeRead: noWholeRead),
                    () => RefitCore.DetectSource(parts, bones, g.Slot, g.Race, order, targetDir, _ => true, notes.Add));
                double ms = clock.Elapsed.TotalMilliseconds;
                RefitCore.ChoiceSeen.Value = null;
                return (pick, notes, ms, seen);
            }

            BodySizeMatch.ClearCaches();
            var a = Run(noWholeRead: true);
            BodySizeMatch.ClearCaches();
            var b = Run(noWholeRead: false);
            bool fired = b.Notes.Any(n => n.StartsWith("read whole", StringComparison.Ordinal));
            string Say(AutoRefitDecisions.Pick? p) => p == null ? "none" : $"{p.Dir} / {p.Option.Rel} ({p.Confidence})";
            bool same = Say(a.Pick) == Say(b.Pick);

            if (!fired)
            {
                if (!same) problems.Add($"{g.Name}: changed without a whole read: {Say(a.Pick)} -> {Say(b.Pick)}");
                continue;
            }
            triggered++;
            if (g.Game) { gameTriggers++; problems.Add($"{g.Name}: game gear triggered a whole read"); }
            // Baseline (plan revision 4): the old answer A when the answer did not change; else the natural detection N —
            // the same search order without the mods step 1 reads whole (the game's body kept), whose answer must equal
            // B's. The gate is the whole read's own cost over the baseline; B - A is recorded, not gated.
            var natural = order.Where(m => m.Dir == VanillaBodyCatalog.Key
                                           || m.Catalog.For(g.Slot, g.Race).Count > AutoRefitDecisions.Samples).ToList();
            (AutoRefitDecisions.Pick? Pick, double Ms) Natural()
            {
                var clock = Stopwatch.StartNew();
                var naturalPick = RefitCore.DetectSource(parts, bones, g.Slot, g.Race, natural, targetDir, _ => true, _ => { });
                return (naturalPick, clock.Elapsed.TotalMilliseconds);
            }
            BodySizeMatch.ClearCaches();
            var nCold = Natural();
            var warmA = Run(noWholeRead: true);
            var warmB = Run(noWholeRead: false);
            var nWarm = Natural();
            if (!same && Say(nCold.Pick) != Say(b.Pick))
                problems.Add($"{g.Name}: the new answer {Say(b.Pick)} equals neither the old ({Say(a.Pick)}) nor the natural "
                             + $"detection's ({Say(nCold.Pick)}): its cost can't be attributed");
            double baseCold = same ? a.Ms : nCold.Ms, baseWarm = same ? warmA.Ms : nWarm.Ms;
            double cold = b.Ms - baseCold, warm = warmB.Ms - baseWarm;
            output.WriteLine($"TRIGGER {g.Name}: +{cold:0} ms parse-cold, +{warm:0} ms warm over the {(same ? "old answer" : "natural detection")} "
                             + $"({baseCold:0} / {baseWarm:0} ms); B - A +{b.Ms - a.Ms:0} / +{warmB.Ms - warmA.Ms:0} ms; "
                             + string.Join("; ", b.Notes.Where(n => n.StartsWith("read whole", StringComparison.Ordinal))));
            // The net cost over the baseline, and the whole read's own time from inside the pass (both gated).
            double readCold = WholeReadMs(b.Notes), readWarm = WholeReadMs(warmB.Notes);
            foreach (var (notes, into) in new[] { (b.Notes, perSizeCold), (warmB.Notes, perSizeWarm) })
                foreach (var n in notes)
                    if (System.Text.RegularExpressions.Regex.Match(n, @"\((\d+) of \d+ sizes read in (\d+) ms\)") is { Success: true } m
                        && int.Parse(m.Groups[1].Value) > 0)
                        into.Add(double.Parse(m.Groups[2].Value) / int.Parse(m.Groups[1].Value));
            output.WriteLine($"  whole read itself: {readCold:0} ms parse-cold, {readWarm:0} ms warm");
            if (cold > 3000) problems.Add($"{g.Name}: +{cold:0} ms parse-cold net over the baseline (over 3.0 s)");
            if (warm > 1000) problems.Add($"{g.Name}: +{warm:0} ms warm net over the baseline (over 1.0 s)");
            if (readCold > 3000) problems.Add($"{g.Name}: the whole read took {readCold:0} ms parse-cold (over 3.0 s)");
            if (readWarm > 1000) problems.Add($"{g.Name}: the whole read took {readWarm:0} ms warm (over 1.0 s)");
            if (g.Name.StartsWith("geometric", StringComparison.OrdinalIgnoreCase) && g.Slot == "_dwn" && b.Pick?.Dir == "Bibo+")
                geometricBibo = true;
            if (!same)
            {
                var probes = BodySizeMatch.ProbeKeys(BodySizeMatch.SkinPoints(parts));
                string PathOf(AutoRefitDecisions.Pick p) => bodies.Single(x => x.Dir == p.Dir).Catalog.PathOf(p.Option);
                int SizesOf(AutoRefitDecisions.Pick? p) => p == null ? 0 : bodies.Single(x => x.Dir == p.Dir).Catalog.For(g.Slot, g.Race).Count;
                float oldShare = a.Pick == null ? 0f : BodySizeMatch.Shared(probes, PathOf(a.Pick), out _);
                float newShare = b.Pick == null ? 0f : BodySizeMatch.Shared(probes, PathOf(b.Pick), out _);
                string line = $"{g.Name}: {Say(a.Pick)} {oldShare:P1} -> {Say(b.Pick)} {newShare:P1} "
                              + $"| old {a.Notes.LastOrDefault(n => n.StartsWith("family"))} | new {b.Notes.LastOrDefault(n => n.StartsWith("family"))}";
                bool identical = a.Pick != null && b.Pick != null
                    && File.ReadAllBytes(PathOf(a.Pick)).AsSpan().SequenceEqual(File.ReadAllBytes(PathOf(b.Pick)));
                bool oldWasWholeRead = a.Pick != null && SizesOf(a.Pick) <= AutoRefitDecisions.Samples;
                // The mod-level shares Choose decided on, at full precision (the hook), not the size Rank picked.
                if (a.Seen == null || b.Seen == null) { problems.Add($"{g.Name}: changed answer but no step-2 choice seen"); continue; }
                var newFamily = b.Seen.Shares;
                float oldMod = a.Pick != null && a.Seen.Shares.TryGetValue(a.Pick.Dir, out var om) ? om : 0f;
                float newMod = b.Pick != null && newFamily.TryGetValue(b.Pick.Dir, out var nm) ? nm : 0f;
                float oldInB = a.Pick != null && newFamily.TryGetValue(a.Pick.Dir, out var ob) ? ob : -1f;
                bool newReadWhole = b.Pick != null && b.Seen.WholeRead.Contains(b.Pick.Dir);
                float bandFloor = newFamily.Values.Max() - AutoRefitDecisions.TieMargin;
                bool inBand = newMod >= bandFloor && oldInB >= bandFloor;   // both picks inside B's tie band
                // The rule Prefer itself reported in B.
                string? rule = b.Seen.Rule == "share" ? null : b.Seen.Rule;
                var near = BodySizeMatch.NearProbePoints(BodySizeMatch.SkinPoints(parts));
                float? oldFit = a.Pick == null ? null : SizeSetRefit.OwnSkinFit(near, PathOf(a.Pick));
                float? newFit = b.Pick == null ? null : SizeSetRefit.OwnSkinFit(near, PathOf(b.Pick));
                line += $" | mod shares {oldMod:P1} -> {newMod:P1} | own fit {oldFit * 1000f:0.0} -> {newFit * 1000f:0.0} mm";
                if (identical && Math.Abs(newMod - oldMod) <= 1e-6f) tieFlips.Add(line);
                else if (oldWasWholeRead && newMod >= oldMod) fixes.Add(line);
                else if (oldWasWholeRead && newReadWhole && inBand && rule != null
                         && Math.Abs(newMod - oldMod) <= AutoRefitDecisions.TieMargin + 1e-6f
                         && oldFit is { } of && newFit is { } nf && nf <= of + SizeSetRefit.TieMm / 1000f)
                    preferTies.Add($"{line} | decided by {rule}");
                else problems.Add($"{g.Name}: changed answer not justified: {line}");
                if (g.Name.StartsWith("Slay Ride", StringComparison.Ordinal) && a.Pick?.Dir == "ProteusDress" && b.Pick?.Dir == Neolithe)
                    slayRideFixed = true;
            }
        }

        output.WriteLine($"{garments.Count} garments, {triggered} triggered ({gameTriggers} game gear)");
        // The no-stop upper bound (reported, not gated): every partly-sampled body mod read whole, at the median per-size cost.
        static double Median(List<double> v) => v.Count == 0 ? 0 : v.Order().ElementAt(v.Count / 2);
        foreach (var slot in new[] { "_top", "_dwn" })
        {
            int sizes = bodies.Select(x => x.Catalog.For(slot, "0201").Count).Where(c => c > AutoRefitDecisions.Samples).Sum();
            output.WriteLine($"NO-STOP BOUND {slot}: {sizes} sizes × {Median(perSizeCold):0.0} ms parse-cold = {sizes * Median(perSizeCold):0} ms; "
                             + $"× {Median(perSizeWarm):0.0} ms warm = {sizes * Median(perSizeWarm):0} ms");
        }
        output.WriteLine("TIE FLIPS (same skin, preference order):");
        foreach (var l in tieFlips) output.WriteLine("  " + l);
        output.WriteLine("PREFER TIES (within the tie margin, decided by Prefer):");
        foreach (var l in preferTies) output.WriteLine("  " + l);
        output.WriteLine("REAL FIXES:");
        foreach (var l in fixes) output.WriteLine("  " + l);
        foreach (var p in problems) output.WriteLine("PROBLEM " + p);
        Assert.Empty(problems);
        Assert.True(slayRideFixed, "Slay Ride with ProteusDress did not move from ProteusDress to Neolithe");
        Assert.True(geometricBibo, "Geometric's skirt beside \"fix pubes\" did not trigger and read as Bibo+");
    }
}
