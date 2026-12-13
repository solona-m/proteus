extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using Confidence = Proteus.Services.BodySizeMatch.Confidence;
using HemTuck = Proteus.Services.BodySizeMatch.HemTuck;

namespace Proteus.Tests;

/// <summary>
/// The tucked-hem rule (plan hem-legs-tuck) across the tops installed here, on demand: which readings it changes and
/// which it refuses, by step (the corpus scan); and, on real authored tops whose reading it changes, whether refitting
/// with the read hips puts the hem nearer the way its author fitted it than any other size of the same legs line would,
/// and less of it inside the new legs than refitting without hips (the outcome check). Run as two invocations, corpus
/// first: the outcome check samples the corpus's TSV and refuses one older than this build.
/// </summary>
[Trait("Suite", "Diagnostic")]
[Trait("Speed", "Slow")]
public sealed class HemLegsCorpusDiagnosticTests(ITestOutputHelper output)
{
    private static readonly Regex WomensTop = new(@"^c(\d\d)01e\d{4}_top\.mdl$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string TsvPath => Path.Combine(LocalData.Path(LocalData.HemScanOut), "hem-scan.tsv");

    /// <summary>Every body mod installed, as the automatic refit sees them all switched on.</summary>
    private static IReadOnlyList<BodyModIndex.Entry> Bodies(string modsRoot)
    {
        var dirs = Directory.GetDirectories(modsRoot).Select(Path.GetFileName).ToDictionary(d => d!, d => d!);
        return new BodyModIndex().Refresh(dirs, modsRoot);
    }

    /// <summary>A women's top's race, or null: c0201, c0401, … c1801 (the even race codes).</summary>
    private static string? RaceOf(string file)
        => WomensTop.Match(Path.GetFileName(file)) is { Success: true } m && int.Parse(m.Groups[1].Value) % 2 == 0
               ? $"{m.Groups[1].Value}01" : null;

    /// <summary>A mod's authored women's tops: not Proteus's own sizes.</summary>
    private static IEnumerable<string> TopsOf(string modDir)
        => Directory.EnumerateFiles(modDir, "*_top.mdl", SearchOption.AllDirectories)
                    .Where(f => RaceOf(f) != null)
                    .Where(f => !Path.GetRelativePath(modDir, f).Split(Path.DirectorySeparatorChar)
                                    .Any(p => p.Equals("Body Retarget", StringComparison.OrdinalIgnoreCase)
                                              || p.Equals("Proteus", StringComparison.OrdinalIgnoreCase)))
                    .Order(StringComparer.OrdinalIgnoreCase);

    private sealed record Read(string Path, byte[] Bytes, ModelParts Garment, HashSet<string> Bones, string Race,
                               AutoRefitDecisions.Pick? Pick, BodyModIndex.Entry? MadeOn,
                               BodySizeMatch.Ranking? Before, BodySizeMatch.Ranking? After);

    /// <summary>A top read as the automatic refit reads it: its made-on body, then its hem's legs without and with the rule.</summary>
    private static Read ReadTop(string path, IReadOnlyList<BodyModIndex.Entry> bodies)
    {
        var bytes = File.ReadAllBytes(path);
        string race = RaceOf(path)!;
        var garment = ModelPartReader.Read(bytes);
        var bones = new HashSet<string>(SecondSkinWriter.Parse(bytes).BoneNames, StringComparer.Ordinal);
        if (garment == null) return new Read(path, bytes, null!, bones, race, null, null, null, null);
        var pick = RefitCore.DetectSource(garment, bones, "_top", race, bodies.Select(b => (b.Dir, b.Catalog)).ToList(), "",
                                          _ => true);
        if (pick == null || !AutoRefitDecisions.Proceed(pick.Confidence))
            return new Read(path, bytes, garment, bones, race, pick, null, null, null);
        var madeOn = bodies.First(b => b.Dir == pick.Dir);
        var legs = madeOn.Catalog.For("_dwn", race);
        if (legs.Count == 0) return new Read(path, bytes, garment, bones, race, pick, madeOn, null, null);
        return new Read(path, bytes, garment, bones, race, pick, madeOn,
                        BodySizeMatch.Rank(garment, legs, madeOn.Catalog.PathOf, bones),
                        BodySizeMatch.Rank(garment, legs, madeOn.Catalog.PathOf, bones, hem: true));
    }

    private static string Where(BodySizeMatch.Ranking r) => $"{r.Confidence}\t{r.Best?.Option.Rel ?? "-"}";

    private static (float Share, float Gap) On(ModelParts garment, string bodyPath)
        => BodySizeMatch.ClothAgainst(garment, bodyPath) is { } on && on.Near > 0 ? ((float)on.Inside / on.Near, on.Gap) : (1f, 0f);

    // ── the corpus scan ──

    [LocalDataFact(LocalData.Mods, LocalData.HemScanOut)]
    [Trait("Plan", "AC-hem-legs-tuck-7")]
    [Trait("Plan", "AC-hem-legs-tuck-3")]
    [Trait("Plan", "EDGE-hem-legs-tuck-23")]
    [Trait("Plan", "EDGE-hem-legs-tuck-27")]
    [Trait("Plan", "EDGE-hem-legs-tuck-20")]
    public void Hem_rule_coverage_across_installed_tops()
    {
        var clock = Stopwatch.StartNew();
        string modsRoot = LocalData.Path(LocalData.Mods);
        var bodies = Bodies(modsRoot);
        var bodyDirs = bodies.Select(b => b.Dir).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool all = Environment.GetEnvironmentVariable("PROTEUS_HEM_SCAN_ALL") == "1";

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var tops = new List<string>();
        foreach (string mod in Directory.GetDirectories(modsRoot).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (bodyDirs.Contains(Path.GetFileName(mod))) continue;
            foreach (string top in TopsOf(mod))
            {
                if (!seen.Add(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(top))))) continue;
                tops.Add(top);
                if (!all) break;
            }
        }

        var steps = new Dictionary<HemTuck, int>();
        var skipped = new Dictionary<string, int>();
        var races = new Dictionary<string, int>();
        var changedWrong = new List<string>();
        var edge20 = new List<string>();
        int scanned = 0, changed = 0;
        var tsv = new StringBuilder("mod\tmodel\trace\tmadeOn\tbefore\tbeforeBest\tafter\tafterBest\tstep\tnear\tbestShare\ttwinShare\tpinningShare\n");
        foreach (string top in tops)
        {
            Read r;
            try { r = ReadTop(top, bodies); }
            catch (Exception e) { Skip($"failed: {e.GetType().Name}"); continue; }
            races[r.Race] = races.GetValueOrDefault(r.Race) + 1;
            if (r.Garment == null) { Skip("unreadable"); continue; }
            if (r.MadeOn == null) { Skip("made-on not read"); continue; }
            if (r.Before == null || r.After == null) { Skip("race without a legs catalog"); continue; }
            scanned++;

            bool differs = Where(r.Before) != Where(r.After) || !r.Before.Scores.SequenceEqual(r.After.Scores);
            if (differs && !(r.Before.Confidence == Confidence.Ambiguous && r.After.Confidence == Confidence.Likely))
                changedWrong.Add($"{top}: {Where(r.Before)} -> {Where(r.After)}");
            if (differs) changed++;

            var cat = r.MadeOn.Catalog;
            if (r.After.HemStep != HemTuck.NotTried)
            {
                steps[r.After.HemStep] = steps.GetValueOrDefault(r.After.HemStep) + 1;
                // The first-listed family's sizes, the ones the rule reads: N (nearly cleared), its twins, the rest.
                string? primary = BodySizeMatch.TopologyOf(cat.PathOf(r.After.Scores[0].Option));
                var family = r.After.Scores.Where(x => BodySizeMatch.TopologyOf(cat.PathOf(x.Option)) == primary)
                                           .Select(x => (x.Option, On: On(r.Garment, cat.PathOf(x.Option)))).ToList();
                var near = BodySizeMatch.ClothAgainst(r.Garment, cat.PathOf(r.After.Scores[0].Option))?.Near ?? 0;
                var nearly = family.Where(x => x.On.Share <= BodySizeMatch.NearlyClearsBelow).ToList();
                float best = nearly.Count > 0 ? nearly.MinBy(x => x.On.Gap).On.Share : family.Min(x => x.On.Share);
                float b = nearly.Count > 0 ? nearly.Min(x => x.On.Gap) : float.NaN;
                var twinShares = family.Where(x => x.On.Share > BodySizeMatch.NearlyClearsBelow && x.On.Share < BodySizeMatch.PlainlyInside
                                                   && MathF.Abs(x.On.Gap - b) <= b * BodySizeMatch.SameAnswer)
                                       .Select(x => $"{x.On.Share:F4}").ToList();
                string twin = string.Join(",", twinShares);
                var pinning = family.Where(x => x.On.Share >= BodySizeMatch.PlainlyInside).Select(x => x.On.Share)
                                    .DefaultIfEmpty(float.NaN).Min();
                tsv.Append($"{Path.GetRelativePath(modsRoot, top).Split(Path.DirectorySeparatorChar)[0]}\t{Path.GetRelativePath(modsRoot, top)}\t")
                   .Append($"{r.Race}\t{r.MadeOn.Dir}\t{Where(r.Before)}\t{Where(r.After)}\t{r.After.HemStep}\t{near}\t")
                   .Append($"{best:F4}\t{twin}\t{pinning:F4}\n");
            }
            else if (r.Before.Confidence == Confidence.Likely && r.Before.FromCloth && r.Before.Best is { } strict)
            {
                // EDGE-20: a strict reading whose clearing size has another size of its family the hem NEARLY clears.
                string bestPath = cat.PathOf(strict.Option);
                string? family = BodySizeMatch.TopologyOf(bestPath);
                foreach (var s in r.Before.Scores.Skip(1))
                {
                    string path = cat.PathOf(s.Option);
                    if (BodySizeMatch.TopologyOf(path) != family) continue;
                    var (share, gap) = On(r.Garment, path);
                    if (share > BodySizeMatch.ClearsBelow && share <= BodySizeMatch.NearlyClearsBelow
                        && MathF.Abs(gap - strict.Rms) > strict.Rms * BodySizeMatch.SameAnswer)
                    {
                        edge20.Add($"{Path.GetRelativePath(modsRoot, top)}: reads {strict.Option.Rel}, nearly clears {s.Option.Rel} ({share:P1})");
                        break;
                    }
                }
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(TsvPath)!);
        File.WriteAllText(TsvPath, tsv.ToString());
        output.WriteLine($"{tops.Count} tops, {scanned} scanned, {changed} read differently, in {clock.Elapsed.TotalMinutes:F1} min");
        output.WriteLine("by race: " + string.Join(", ", races.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value}")));
        output.WriteLine("rule steps: " + string.Join(", ", steps.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value}")));
        output.WriteLine("skipped: " + string.Join(", ", skipped.Select(k => $"{k.Key} {k.Value}")));
        output.WriteLine($"EDGE-20 occurrences: {edge20.Count}");
        foreach (string e in edge20) output.WriteLine("  " + e);
        output.WriteLine($"TSV: {TsvPath}");

        Assert.True(scanned > 0, "no top scanned");
        Assert.True(changedWrong.Count == 0, "readings changed other than Ambiguous -> Likely:\n" + string.Join("\n", changedWrong));

        void Skip(string why) => skipped[why] = skipped.GetValueOrDefault(why) + 1;
    }

    // ── the outcome check ──

    private static readonly string[] Named =
        ["Slay Ride", "Nomura", "Ronin", "Stormblessed", "Equinox", "Evangeline", "Linen", "Warm Cider", "Code"];

    private static readonly string[] SizeOrder = ["XS", "S", "M", "L", "XL"];

    private sealed record Refit(float Share, float Gap, float D);

    [LocalDataFact(LocalData.Mods, LocalData.HemOutcome, LocalData.UvMaps)]
    [Trait("Plan", "AC-hem-legs-tuck-9")]
    [Trait("Plan", "EDGE-hem-legs-tuck-28")]
    [Trait("Plan", "EDGE-hem-legs-tuck-29")]
    public void Changed_readings_lower_the_hem_inside_the_target_legs()
    {
        var clock = Stopwatch.StartNew();
        string modsRoot = LocalData.Path(LocalData.Mods);
        string work = Path.Combine(LocalData.Path(LocalData.HemOutcome), "run-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(work);
        var bodies = Bodies(modsRoot);

        // The sample: the first authored top of each named mod, then the corpus's changed readings by made-on body.
        var sample = new List<(string Label, string? Path, string? ModDir)>();
        foreach (string name in Named)
        {
            string dir = Path.Combine(modsRoot, $"{name} - by Solona");
            string pmp = dir + ".pmp";
            if (!Directory.Exists(dir) && File.Exists(pmp))
            {
                dir = Path.Combine(work, "unpacked", name);
                ZipFile.ExtractToDirectory(pmp, dir, overwriteFiles: true);
            }
            sample.Add((name, Directory.Exists(dir) ? TopsOf(dir).FirstOrDefault() : null, Directory.Exists(dir) ? dir : null));
        }
        var fromCorpus = new List<(string MadeOn, string Model)>();
        string? tsvNeed = Environment.GetEnvironmentVariable(LocalData.HemScanOut);
        if (!string.IsNullOrEmpty(tsvNeed) && File.Exists(TsvPath))
        {
            var dll = typeof(BodySizeMatch).Assembly.Location;
            Assert.False(File.GetLastWriteTimeUtc(TsvPath) < File.GetLastWriteTimeUtc(dll), "stale corpus TSV: run the corpus scan again");
            var rng = new Random(1540);
            fromCorpus = RoundRobin(File.ReadAllLines(TsvPath).Skip(1).Select(l => l.Split('\t'))
                             .Where(c => c.Length > 9 && c[8] == nameof(HemTuck.Read))
                             .Select(c => (MadeOn: c[3], Model: c[1]))
                             .Where(c => !Named.Any(n => c.Model.StartsWith(n + " - by Solona", StringComparison.OrdinalIgnoreCase)))
                             .GroupBy(c => c.MadeOn)
                             .OrderBy(g => g.Key, StringComparer.Ordinal)
                             .Select(g => new Queue<(string, string)>(g.OrderBy(_ => rng.Next())))
                             .ToList());
        }

        var lines = new List<string>();
        var judged = new List<(string Label, string Body)>();
        var doubtful = new List<string>();
        var lineLengths = new Dictionary<string, List<int>>();
        int corpusJudgeable = 0;

        foreach (var (label, path, modDir) in sample)
        {
            if (path == null) { lines.Add($"{label}\tnot judged: mod missing"); continue; }
            Judge(label, path, modDir!, corpus: false);
        }
        foreach (var (madeOn, model) in fromCorpus)
        {
            if (corpusJudgeable >= 10) break;
            string path = Path.Combine(modsRoot, model);
            if (!File.Exists(path)) continue;
            if (Judge(model, path, Path.Combine(modsRoot, model.Split(Path.DirectorySeparatorChar)[0]), corpus: true)) corpusJudgeable++;
        }

        foreach (string l in lines) output.WriteLine(l);
        output.WriteLine("line lengths met: " + string.Join("; ", lineLengths.Select(k => $"{k.Key}: {string.Join(",", k.Value)}")));
        output.WriteLine($"judged {judged.Count} across {judged.Select(j => j.Body).Distinct().Count()} bodies; doubtful {doubtful.Count}; "
                         + $"{clock.Elapsed.TotalMinutes:F1} min");
        File.WriteAllLines(Path.Combine(work, "outcome.tsv"), lines);

        Assert.True(doubtful.Count == 0, "doubtful:\n" + string.Join("\n", doubtful));
        int n = judged.Count, m = judged.Select(j => j.Body).Distinct().Count();
        Assert.True(n >= 5 && m >= 3, $"not enough evidence: {n} judged across {m} bodies");

        // Whether this top could be judged (a corpus row counts towards its ten only then).
        bool Judge(string label, string path, string modDir, bool corpus)
        {
            Read r;
            try { r = ReadTop(path, bodies); }
            catch (Exception e) { lines.Add($"{label}\tnot judged: read failed ({e.Message})"); return false; }
            if (r.MadeOn == null || r.Garment == null) { lines.Add($"{label}\tnot judged: made-on not read"); return false; }
            if (r.After == null || r.Before == null) { lines.Add($"{label}\t{r.MadeOn.Name}\tnot judged: no legs for its race"); return false; }
            var cat = r.MadeOn.Catalog;
            string head = $"{label}\t{r.MadeOn.Name}\t{r.After.HemStep}\t{r.After.Best?.Option.Rel ?? "-"}";
            string naming = Naming(modDir, path, r.After.Best?.Option.Rel, TableOf(r.MadeOn, r.Pick!.Option.Rel),
                                   out int off, out int tolerance);
            if (r.After.HemStep != HemTuck.Read) { lines.Add($"{head}\t{naming}\tnot judged: refused reading ({r.After.HemStep})"); return false; }

            var readLegs = r.After.Best!.Value.Option;
            var legsOptions = cat.For("_dwn", r.Race);
            var table = TableOf(r.MadeOn, r.Pick!.Option.Rel);
            var (line, chestOf) = Line(r.MadeOn, table, readLegs.Rel, legsOptions, cat.For("_top", r.Race));
            lineLengths.TryAdd(r.MadeOn.Name, []);
            lineLengths[r.MadeOn.Name].Add(line.Count);
            int at = line.FindIndex(o => RefitCore.Normal(o.Rel) == RefitCore.Normal(readLegs.Rel));
            if (at < 0) { lines.Add($"{head}\t{naming}\tnot judged: the read legs are on no table line (line {line.Count})"); return false; }
            if (line.Count < 3) { lines.Add($"{head}\t{naming}\tnot judged: no neighbour source to compare (line {line.Count})"); return false; }
            if (at == line.Count - 1) { lines.Add($"{head}\t{naming}\tnot judged: no larger size"); return false; }
            var target = line[^1];
            if (chestOf(target) is not { } targetChest) { lines.Add($"{head}\t{naming}\tnot judged: no table chest for the target"); return false; }
            if (!BodySizeMatch.ShapesDiffer(r.Garment, cat.PathOf(readLegs), cat.PathOf(target)))
            { lines.Add($"{head}\t{naming}\tnot judged: target same shape where the hem is"); return false; }

            var (s0, g0) = On(r.Garment, cat.PathOf(readLegs));
            string root = Path.Combine(modsRoot, r.MadeOn.Dir);
            string outDir = Path.Combine(work, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..12]);
            string? refused = null;
            Refit? Run(string tag, BodyOption? from)
            {
                string dir = Path.Combine(outDir, tag);
                Directory.CreateDirectory(dir);
                var args = new List<string>
                {
                    "--garment", path, "--from-root", root, "--from", r.Pick!.Option.Rel, "--body-root", root,
                    "--to", $"{targetChest.Rel}=Out", "--uvmaps", LocalData.Path(LocalData.UvMaps), "--whole",
                    "--race", r.Race, "--out-dir", dir,
                };
                if (from != null) args.AddRange(["--legs-from", from.Rel, "--legs-to", target.Rel]);
                var err = new StringWriter();
                var task = Task.Run(() => RefitCli::Proteus.Refit.Program.Dispatch([.. args], TextWriter.Null, err));
                if (!task.Wait(TimeSpan.FromMinutes(3))) { refused ??= $"{tag} timed out"; return null; }
                if (task.Result != 0)
                {
                    refused ??= $"{tag} exit {task.Result}: " + err.ToString().Trim().Split('\n').LastOrDefault()?.Trim();
                    return null;
                }
                string made = Path.Combine(dir, "Out.mdl");
                if (!File.Exists(made) || ModelPartReader.Read(File.ReadAllBytes(made)) is not { } parts) return null;
                var (s, g) = On(parts, cat.PathOf(target));
                return new Refit(s, g, MathF.Abs(s - s0) / 0.01f + MathF.Abs(g - g0) / 0.0005f);
            }

            var a = Run("A", readLegs);
            var b = Run("B", null);
            var others = line.Where(o => o != readLegs && o != target).Select(o => (o, Run("A'-" + Path.GetFileNameWithoutExtension(o.Rel), o))).ToList();
            if (a == null || b == null || others.Any(x => x.Item2 == null))
            { lines.Add($"{head}\t{naming}\tnot judged: refit refused or timed out ({refused ?? "no model written"})"); return false; }

            var why = new List<string>();
            float minOther = others.Min(x => x.Item2!.D);
            if (minOther < a.D - 0.5f) why.Add($"a neighbour fits nearer (d {minOther:F2} < {a.D:F2})");
            if (a.Share > b.Share - 0.005f) why.Add($"the hips do not lower the hem inside ({a.Share:P1} vs {b.Share:P1} without)");
            if (off > tolerance) why.Add($"named size off by {off}");
            judged.Add((label, r.MadeOn.Name));
            string verdict = why.Count == 0 ? "judged: ok" : "judged: DOUBTFUL " + string.Join("; ", why);
            if (why.Count > 0) doubtful.Add($"{label}: {string.Join("; ", why)}");
            lines.Add($"{head}\t{naming}\tline {string.Join(" / ", line.Select(o => Path.GetFileNameWithoutExtension(o.Rel)))}"
                      + $"\ttarget {target.Rel}\ts0 {s0:P1} g0 {g0 * 1000:F2}mm\tA {a.Share:P1} {a.Gap * 1000:F2}mm d{a.D:F2}"
                      + $"\tB {b.Share:P1}\t" + string.Join(" ", others.Select(x => $"A'({Path.GetFileNameWithoutExtension(x.o.Rel)}) {x.Item2!.Share:P1} d{x.Item2.D:F2}"))
                      + $"\t{verdict}");
            return true;
        }
    }

    private static List<(string, string)> RoundRobin(List<Queue<(string, string)>> queues)
    {
        var all = new List<(string, string)>();
        while (queues.Any(q => q.Count > 0))
            foreach (var q in queues.Where(q => q.Count > 0)) all.Add(q.Dequeue());
        return all;
    }

    /// <summary>The made-on body's size table holding the chest the top was read as made on; else its first.</summary>
    private static SupportedBodies.Body? TableOf(BodyModIndex.Entry madeOn, string chestRel)
    {
        var bodies = new[] { madeOn };
        var tables = SupportedBodies.CuratedListed.Select(l => l.Key).Distinct()
                                    .SelectMany(k => new[] { SupportedBodies.Of(k, "_top", false), SupportedBodies.Of(k, "_top", true) })
                                    .OfType<SupportedBodies.Body>()
                                    .Where(b => SupportedBodies.Find(b, bodies) == madeOn).ToList();
        return tables.FirstOrDefault(t => t.Sizes.Any(z => RefitCore.Normal(z.Rel) == RefitCore.Normal(chestRel)))
               ?? tables.FirstOrDefault();
    }

    /// <summary>
    /// The read legs' own size line: the table's sizes, in order, through <see cref="SupportedBodies.FamilyLegs"/> to legs
    /// files the catalog has — each file once, and once per geometry, the read legs always kept — and, per legs file, the
    /// table chest of that size.
    /// </summary>
    private static (List<BodyOption> Line, Func<BodyOption, BodyOption?> ChestOf) Line(
        BodyModIndex.Entry madeOn, SupportedBodies.Body? table, string readRel, IReadOnlyList<BodyOption> legsOptions,
        IReadOnlyList<BodyOption> chests)
    {
        var line = new List<BodyOption>();
        var chestOf = new Dictionary<BodyOption, BodyOption>();
        if (table == null || SizeSetRefit.OptionByFile(legsOptions, readRel) is not { } read) return (line, _ => null);
        string Shape(BodyOption o) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(madeOn.Catalog.PathOf(o))));
        var files = new HashSet<string>(StringComparer.Ordinal);
        var shapes = new HashSet<string>(StringComparer.Ordinal) { Shape(read) };
        foreach (var size in table.Sizes)
        {
            if (SupportedBodies.FamilyLegs(readRel, size.Name) is not { } rel
                || SizeSetRefit.OptionByFile(legsOptions, rel) is not { } legs) continue;
            bool isRead = RefitCore.Normal(legs.Rel) == RefitCore.Normal(read.Rel);
            if (!files.Add(RefitCore.Normal(legs.Rel)) || (!isRead && !shapes.Add(Shape(legs)))) continue;
            line.Add(legs);
            if (SizeSetRefit.OptionByFile(chests, size.Rel) is { } chest) chestOf[legs] = chest;
        }
        return (line, o => chestOf.GetValueOrDefault(o));
    }

    private static readonly Regex ChestGroup = new(@"top|shirt|chest|bust|bra|cup|blouse|bodice", RegexOptions.IgnoreCase);

    /// <summary>
    /// The size the mod's own option names give the top (<see cref="SupportedBodies.SizeToken"/>) against the read legs'
    /// size word: "exact", "off by n" or "no size named". The tolerance is 0 steps, except 1 for a CHEST-size name (an
    /// option of a group about the top's size) on a body whose legs sizes are chosen apart from its chest — its size table
    /// lists more than one legs size of its own (Bibo+, Neolithe, YAB+); one whose table gives a single legs body for every
    /// chest (Rue+, Rosaline) ties them.
    /// </summary>
    private static string Naming(string modDir, string topPath, string? readRel, SupportedBodies.Body? table,
                                 out int off, out int tolerance)
    {
        off = 0;
        tolerance = 0;
        string rel = RefitCore.Normal(Path.GetRelativePath(modDir, topPath));
        var named = OptionNames(modDir, rel).Select(o => (o.Group, Token: SupportedBodies.SizeToken(o.Option)))
                                            .FirstOrDefault(o => o.Token != null);
        string? legsWord = readRel == null ? null
                         : SupportedBodies.SizeToken(Path.GetFileNameWithoutExtension(readRel.Replace('\\', '/').Split('/')[^1]));
        if (named.Token == null || legsWord == null) return "no size named";
        bool independent = table != null && SupportedBodies.Of(table.Key, "_dwn", table.Yas) is { Sizes.Count: > 1 };
        if (independent && ChestGroup.IsMatch(named.Group)) tolerance = 1;
        off = Math.Abs(Array.IndexOf(SizeOrder, named.Token) - Array.IndexOf(SizeOrder, legsWord));
        string kind = tolerance == 1 ? "chest size" : "size";
        return off == 0 ? $"named {kind} {named.Token}: exact" : $"named {kind} {named.Token}: off by {off}";
    }

    /// <summary>The options (with their group) that put <paramref name="rel"/> on the game, from the mod's json.</summary>
    private static IEnumerable<(string Group, string Option)> OptionNames(string modDir, string rel)
    {
        var names = new List<(string, string)>();
        foreach (string json in Directory.EnumerateFiles(modDir, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(json));
                Walk(doc.RootElement, "");
            }
            catch (JsonException) { }
        }
        return names;

        void Walk(JsonElement e, string group)
        {
            if (e.ValueKind == JsonValueKind.Array) { foreach (var x in e.EnumerateArray()) Walk(x, group); return; }
            if (e.ValueKind != JsonValueKind.Object) return;
            bool named = e.TryGetProperty("Name", out var name) && name.ValueKind == JsonValueKind.String;
            if (named && e.TryGetProperty("Files", out var files) && files.ValueKind == JsonValueKind.Object
                && files.EnumerateObject().Any(f => f.Value.ValueKind == JsonValueKind.String
                                                    && RefitCore.Normal(f.Value.GetString()!) == rel))
                names.Add((group, name.GetString()!));
            // A group names the options under it.
            string inner = named && e.TryGetProperty("Options", out _) ? name.GetString()! : group;
            foreach (var p in e.EnumerateObject()) Walk(p.Value, inner);
        }
    }
}
