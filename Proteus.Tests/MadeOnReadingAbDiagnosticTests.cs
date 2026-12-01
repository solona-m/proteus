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
        ["Equinox - by Solona", "Precious - by Solona", "[HS] Savannah (Default)", "BiboPlus Sheer Elegance", "Slay Ride - by Solona"];

    private static readonly int[] WomenTops = [231, 279, 631, 6045, 6191, 6255], WomenLegs = [194, 231, 279, 6045, 6191, 6255];
    private static readonly int[] MenTops = [231, 279, 6045], MenLegs = [194, 279, 6045];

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

    [LocalDataFact(LocalData.Mods, LocalData.GameData, LocalData.BeachBriefsPack, MadeOnReadingLocalTests.SlayRideBySolona,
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
        bool slayRideFixed = false;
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

            (AutoRefitDecisions.Pick? Pick, List<string> Notes, double Ms) Run(bool noWholeRead)
            {
                var notes = new List<string>();
                var clock = Stopwatch.StartNew();
                var pick = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoWholeRead: noWholeRead),
                    () => RefitCore.DetectSource(parts, bones, g.Slot, g.Race, order, targetDir, _ => true, notes.Add));
                return (pick, notes, clock.Elapsed.TotalMilliseconds);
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
            // What the right answer costs anyway: the same detection with the one-size mods (the copies that led) left
            // out — ranking a 114-size pack in step 3 is what every garment made on it pays. The gate is the whole
            // read's own cost over that, not over the old wrong answer's one-size rank.
            var natural = order.Where(m => m.Dir == VanillaBodyCatalog.Key
                                           || m.Catalog.For(g.Slot, g.Race).Count > AutoRefitDecisions.Samples).ToList();
            double Natural()
            {
                var clock = Stopwatch.StartNew();
                RefitCore.DetectSource(parts, bones, g.Slot, g.Race, natural, targetDir, _ => true, _ => { });
                return clock.Elapsed.TotalMilliseconds;
            }
            BodySizeMatch.ClearCaches();
            double naturalCold = Natural();
            var warmA = Run(noWholeRead: true);
            var warmB = Run(noWholeRead: false);
            double naturalWarm = Natural();
            double cold = b.Ms - naturalCold, warm = warmB.Ms - naturalWarm;
            output.WriteLine($"TRIGGER {g.Name}: +{cold:0} ms parse-cold, +{warm:0} ms warm over the natural detection "
                             + $"({naturalCold:0} / {naturalWarm:0} ms); against the old answer +{b.Ms - a.Ms:0} / +{warmB.Ms - warmA.Ms:0} ms; "
                             + string.Join("; ", b.Notes.Where(n => n.StartsWith("read whole", StringComparison.Ordinal))));
            if (cold > 3000) problems.Add($"{g.Name}: +{cold:0} ms parse-cold (over 3.0 s)");
            if (warm > 1000) problems.Add($"{g.Name}: +{warm:0} ms warm (over 1.0 s)");
            if (!same)
            {
                string line = $"{g.Name}: {Say(a.Pick)} -> {Say(b.Pick)} | old {a.Notes.LastOrDefault(n => n.StartsWith("family"))} "
                              + $"| new {b.Notes.LastOrDefault(n => n.StartsWith("family"))}";
                bool identical = a.Pick != null && b.Pick != null
                    && File.ReadAllBytes(bodies.Single(x => x.Dir == a.Pick.Dir).Catalog.PathOf(a.Pick.Option))
                           .AsSpan().SequenceEqual(File.ReadAllBytes(bodies.Single(x => x.Dir == b.Pick.Dir).Catalog.PathOf(b.Pick.Option)));
                (identical ? tieFlips : fixes).Add(line);
                if (g.Name.StartsWith("Slay Ride", StringComparison.Ordinal) && a.Pick?.Dir == "ProteusDress" && b.Pick?.Dir == Neolithe)
                    slayRideFixed = true;
            }
        }

        output.WriteLine($"{garments.Count} garments, {triggered} triggered ({gameTriggers} game gear)");
        output.WriteLine("TIE FLIPS (same skin, preference order):");
        foreach (var l in tieFlips) output.WriteLine("  " + l);
        output.WriteLine("REAL FIXES:");
        foreach (var l in fixes) output.WriteLine("  " + l);
        foreach (var p in problems) output.WriteLine("PROBLEM " + p);
        Assert.Empty(problems);
        Assert.True(slayRideFixed, "Slay Ride with ProteusDress did not move from ProteusDress to Neolithe");
    }
}
