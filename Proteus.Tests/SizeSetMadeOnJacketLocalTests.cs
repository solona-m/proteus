extern alias RefitCli;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using NSubstitute;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using Data = Proteus.Tests.SizeSetBatchData;

namespace Proteus.Tests;

/// <summary>
/// Cyberfluff 2077 Bomber Jacket as it shipped — a jacket on the gloves slot, v3, no groups, no option name, made on
/// Bibo+ Medium — sized through the CLI with --made-on Bibo+ --made-on-size M, for Bibo and Rue and the men's: upscale's
/// own path, on the real pack and the real bodies. Then run again on the same copy without --remake.
/// </summary>
public sealed class BomberRun : IDisposable
{
    internal static readonly string[] Needs =
        [Data.BomberPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps];

    internal string Copy { get; } = "";
    internal string ModsRoot { get; } = "";
    internal HashSet<string> Before { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal int Exit { get; } = -1;
    internal JsonObject Report { get; } = new();
    internal JsonObject Again { get; } = new();
    internal string Log { get; } = "";
    internal double SetupSeconds { get; }

    public BomberRun()
    {
        if (LocalData.Missing(Needs) != null) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Copy = Data.UnpackedPack(Data.BomberPack);
        Before.UnionWith(Directory.GetFiles(Copy, "*", SearchOption.AllDirectories));
        ModsRoot = Data.ModsRootWith(Data.Bibo, Data.Rue, Data.Tbse);
        (Exit, Report, Log) = Size();
        SetupSeconds = clock.Elapsed.TotalSeconds;
        Again = Size().Report;
    }

    private (int Exit, JsonObject Report, string Log) Size()
    {
        string report = Copy + "-report.json";
        var stderr = new StringWriter();
        int exit = RefitCli::Proteus.Refit.Program.Dispatch(
            ["--size-set", Copy, "--bodies", "bibo,rue", "--men", "--mods-root", ModsRoot,
             "--game", LocalData.Path(LocalData.GameData), "--uvmaps", LocalData.Path(LocalData.TbseUvMaps),
             "--made-on", Data.Folder(Data.Bibo), "--made-on-size", "M", "--report", report],
            TextWriter.Null, stderr);
        var parsed = new JsonObject();
        if (File.Exists(report))
        {
            parsed = JsonNode.Parse(File.ReadAllText(report))!.AsObject();
            File.Delete(report);
        }
        return (exit, parsed, stderr.ToString());
    }

    public void Dispose()
    {
        Data.Delete(Copy);
        Data.DeleteModsRoot(ModsRoot);
    }
}

[Trait("Speed", "Slow")]
public class SizeSetMadeOnJacketLocalTests(ITestOutputHelper output, BomberRun bomber) : IClassFixture<BomberRun>
{
    internal const string WomensJacket = "chara/equipment/e6116/model/c0201e6116_glv.mdl";
    private const string MensGloves = "chara/equipment/e6116/model/c0101e6116_glv.mdl";
    private const string Piece = "Hands — e6116";

    /// <summary>What the jacket's cloth covered of Bibo+ Nude - Medium's chest, measured 2026-12-06 on build 1534 (Bibo+,
    /// Rue+ 2.2.7, The Body SE): 56.9%.</summary>
    private const float MeasuredCover = 0.569f;
    /// <summary>The floor the cover is held to: the measurement less 5 points, never below the gate itself.</summary>
    private static readonly float CoverFloor = Math.Max(SizeSetRefit.JacketCoverAtLeast, MeasuredCover - 0.05f);

    /// <summary>No folded faces: what every made size measured on 2026-12-06, build 1534 (Bibo S, Bibo L, Rue S, Rue M,
    /// Rue L: 0 each). Well under solona-art/scripts/drop_folded.py LIMIT (100), above which a size never ships.</summary>
    private const int MostFolded = 0;

    /// <summary>Measured alone on 2026-12-06, build 1534: setup (unpack, mods root, one CLI run) 39–49.5 s; each made size
    /// 3.6–9.8 s (Bibo 3.6/4.4 s, Rue 8.8–9.8 s; median 8.8 s). Not a bound: beside the parallel suite the same setup ran
    /// past 75 s, and the suite's budget is kept by SuiteBudgetTests and the release run's trx timings.</summary>
    private const double MeasuredSetupSeconds = 49.5;

    private List<JsonObject> Rows(JsonObject report, string gamePath)
        => report["sizes"]!.AsArray().OfType<JsonObject>()
                 .Where(s => ((string?)s["gamePath"])?.Equals(gamePath, StringComparison.OrdinalIgnoreCase) == true).ToList();

    private List<JsonObject> Rows(string gamePath) => Rows(bomber.Report, gamePath);

    private void Print()
    {
        output.WriteLine($"setup {bomber.SetupSeconds:F1} s, exit {bomber.Exit}");
        foreach (var s in bomber.Report["sizes"]?.AsArray().OfType<JsonObject>() ?? [])
            output.WriteLine($"{s["gamePath"]} {s["option"]} {s["status"]} {s["reasonCode"]} folded {s["folded"]} "
                           + $"{s["seconds"]} s — {s["reason"]}");
    }

    private List<string> Warnings() => bomber.Report["warnings"]!.AsArray().Select(w => (string?)w ?? "").ToList();

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-glove-jacket-made-on-9")]
    [Trait("Plan", "AC-glove-jacket-made-on-1")]
    [Trait("Plan", "AC-glove-jacket-made-on-3")]
    public void Bomber_gets_Bibo_and_Rue_sizes_by_made_on_size_M() // [AC-glove-jacket-made-on-9] [AC-glove-jacket-made-on-1] [AC-glove-jacket-made-on-3]
    {
        Print();
        Assert.Equal(0, bomber.Exit);
        Assert.Equal("M", (string?)bomber.Report["madeOnSize"]);
        // The pack's layout: every file in default data, so no option name — placed by --made-on-size alone.
        var piece = Assert.Single(SizeSetRefit.PiecesOf(bomber.Copy),
                                  p => p.GamePath.Equals(WomensJacket, StringComparison.OrdinalIgnoreCase));
        Assert.Equal([null], piece.Options.Select(o => o.Option));
        var rows = Rows(WomensJacket);
        Assert.Contains(rows, s => (string?)s["option"] == "Bibo S" && (string?)s["status"] == "made");
        Assert.Contains(rows, s => (string?)s["option"] == "Bibo L" && (string?)s["status"] == "made");
        Assert.Contains(rows, s => ((string?)s["option"])?.StartsWith("Rue ", StringComparison.Ordinal) == true
                                   && (string?)s["status"] == "made");
        Assert.All(rows, s => Assert.Equal("_glv", (string?)s["slot"]));
        Assert.Contains("by --made-on-size M", bomber.Log);
        // The given-size warning, once, and nothing else about the piece: no cloth-gap warning however loose it sits.
        Assert.Equal([string.Format(Strings.SizeSet.MadeOnGivenFmt, Piece, "Bibo+", "M")],
                     Warnings().Where(w => w.StartsWith(Piece, StringComparison.Ordinal)));
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-glove-jacket-made-on-2")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-20")]
    [Trait("Plan", "AC-wrists-jacket-made-on-6")]
    public void Bomber_hem_follows_the_hips_where_both_legs_are_known() // [AC-glove-jacket-made-on-2] [EDGE-glove-jacket-made-on-20]
    {
        // Onto Rue the placed Bibo M's legs and Rue's legs of that size are both known: the hips ride along. Within
        // Bibo+ no legs are known for the size (the family's legs are not), so the hips stay as they are — still made.
        foreach (string size in new[] { "Rue S", "Rue M", "Rue L" })
            Assert.Matches(new Regex($@"{Regex.Escape(Piece)} {size}: hips: "), bomber.Log);
        foreach (string size in new[] { "Bibo S", "Bibo L" })
        {
            Assert.Contains($"{Piece} {size}: hips left as they are: no legs known for it", bomber.Log);
            Assert.Contains(Rows(WomensJacket), s => (string?)s["option"] == size && (string?)s["status"] == "made");
        }
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "EDGE-glove-jacket-made-on-7")]
    public void Bomber_is_placed_without_reading_its_skin() // [EDGE-glove-jacket-made-on-7]
    {
        // Its arm skin reads every Bibo+ chest size alike (Ambiguous, S listed first): only the given size places it.
        var womens = bomber.Log.Split('\n').Where(l => l.Contains("c0201e6116_glv", StringComparison.Ordinal)
                                                       || l.Contains(Piece, StringComparison.Ordinal)).ToList();
        Assert.Contains(womens, l => l.Contains("taken as Bibo+", StringComparison.Ordinal)
                                     && l.Contains("by --made-on-size M", StringComparison.Ordinal));
        Assert.DoesNotContain(womens, l => l.Contains(" read on ", StringComparison.Ordinal)
                                           || l.Contains("ranked", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Rows(WomensJacket), s => (string?)s["option"] == "Bibo S" && (string?)s["reasonCode"] == SizeSetRefit.Codes.MadeOnIt);
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-glove-jacket-made-on-9")]
    public void Bomber_covers_the_chest_with_margin() // [AC-glove-jacket-made-on-9]
    {
        var match = Regex.Match(bomber.Log, @"c0201e6116_glv\.mdl covers ([0-9.]+)% of Bibo\+ ");
        Assert.True(match.Success, "no cover line for the women's jacket");
        float share = float.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) / 100f;
        output.WriteLine($"cover {share:P1}, floor {CoverFloor:P1}, gate {SizeSetRefit.JacketCoverAtLeast:P0}");
        Assert.True(share >= CoverFloor, $"covers {share:P1}, under {CoverFloor:P1}");
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-glove-jacket-made-on-9")]
    [Trait("Plan", "AC-glove-jacket-made-on-5")]
    public void Bomber_Bibo_M_is_the_size_it_was_made_on() // [AC-glove-jacket-made-on-9] [AC-glove-jacket-made-on-5]
    {
        Print();
        Assert.Contains(Rows(WomensJacket), s => (string?)s["option"] == "Bibo M" && (string?)s["status"] == "skipped"
                                                 && (string?)s["reasonCode"] == SizeSetRefit.Codes.MadeOnIt);
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-glove-jacket-made-on-9")]
    [Trait("Plan", "AC-glove-jacket-made-on-2")]
    [Trait("Plan", "AC-wrists-jacket-made-on-6")]
    public void Bomber_sizes_are_valid_and_keep_the_hand() // [AC-glove-jacket-made-on-9] [AC-glove-jacket-made-on-2]
    {
        Print();
        var made = Rows(WomensJacket).Where(s => (string?)s["status"] == "made").ToList();
        Assert.NotEmpty(made);
        foreach (var s in made)
        {
            Assert.True((int)s["folded"]! <= MostFolded, $"{s["option"]}: {s["folded"]} folded faces");
            Assert.True((int)s["folded"]! <= 100);
        }
        byte[] author = File.ReadAllBytes(Directory.GetFiles(bomber.Copy, "c0201e6116_glv.mdl", SearchOption.AllDirectories)
                                                   .Single(f => bomber.Before.Contains(f)));
        var written = Directory.GetFiles(bomber.Copy, "*.mdl", SearchOption.AllDirectories)
                               .Where(f => !bomber.Before.Contains(f)).ToList();
        Assert.Equal(made.Count, written.Count);
        foreach (string file in written)
        {
            byte[] saved = File.ReadAllBytes(file);
            Assert.True(ModelPartReader.Read(saved) != null, $"{file} does not read back");
            Assert.Equal(0, SizeSetRefitTests.EndPointsMissing(author, "_glv", saved));
        }
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-glove-jacket-made-on-9")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-5")]
    public void Bomber_mens_rows_are_unchanged() // [AC-glove-jacket-made-on-9] [EDGE-glove-jacket-made-on-5]
    {
        Print();
        var mens = Rows(MensGloves);
        Assert.NotEmpty(mens);
        // None made; the installed men's body (TBSE) says it can't be read, as before — a men's body the test's mods
        // root lacks (TBSE-X) says so instead.
        Assert.All(mens, s => Assert.Equal("skipped", (string?)s["status"]));
        var tbse = Assert.Single(mens, s => (string?)s["option"] == "TBSE");
        Assert.Equal(SizeSetRefit.Codes.Unreadable, (string?)tbse["reasonCode"]);
        Assert.Equal(string.Format(Strings.SizeSet.UnreadableFmt, Piece), (string?)tbse["reason"]);
        Assert.All(mens.Where(s => s != tbse), s => Assert.Equal(SizeSetRefit.Codes.NotInstalled, (string?)s["reasonCode"]));
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-glove-jacket-made-on-9")]
    public void Bomber_run_time_is_recorded() // [AC-glove-jacket-made-on-9]
    {
        var seconds = Rows(WomensJacket).Where(s => (string?)s["status"] == "made").Select(s => (double)s["seconds"]!)
                                        .OrderBy(s => s).ToList();
        output.WriteLine($"setup {bomber.SetupSeconds:F1} s (measured alone {MeasuredSetupSeconds} s); made sizes "
                       + $"{string.Join(", ", seconds.Select(s => s.ToString("F1", CultureInfo.InvariantCulture)))} s, "
                       + $"median {seconds[seconds.Count / 2]:F1} s");
        // Every made size reports how long it took, as upscale's triage reads it.
        Assert.NotEmpty(seconds);
        Assert.All(seconds, s => Assert.True(s > 0, "a made size reported no time"));
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "EDGE-glove-jacket-made-on-23")]
    public void Bomber_run_again_leaves_its_sizes_already_there() // [EDGE-glove-jacket-made-on-23]
    {
        var first = Rows(WomensJacket).Where(s => (string?)s["status"] == "made").Select(s => (string?)s["option"]).ToList();
        var again = Rows(bomber.Again, WomensJacket);
        foreach (string? option in first)
            Assert.Contains(again, s => (string?)s["option"] == option && (string?)s["status"] == "skipped"
                                        && (string?)s["reasonCode"] == SizeSetRefit.Codes.AlreadyThere);
        Assert.Equal(0, (int)bomber.Again["made"]!);
    }
}

/// <summary>
/// The jacket path beside the gloves it must leave alone, on the real bodies: each run made with and without "Made on",
/// its rows compared. Cheaper pieces than <see cref="BomberRun"/>'s, run straight through <see cref="SizeSetRefit.Run"/>.
/// </summary>
[Trait("Speed", "Slow")]
public class SizeSetMadeOnJacketGuardLocalTests(ITestOutputHelper output)
{
    private const string Seen = LocalData.Mods + ":Seen - by Solona/common/8/c0201e0670_glv.mdl";
    private const string JacketPath = SizeSetMadeOnJacketLocalTests.WomensJacket;

    private static byte[] Entry(string ending) => LocalData.PackEntryEndingWith(Data.BomberPack, ending);

    /// <summary>A mod of one glove-slot piece in a "Gloves" group, one option per (name, model).</summary>
    private static string GloveMod(params (string Option, byte[] Model)[] options)
    {
        string root = Path.Combine(Path.GetTempPath(), "proteus-jacket-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var json = new List<string>();
        for (int i = 0; i < options.Length; i++)
        {
            File.WriteAllBytes(Path.Combine(root, $"glv{i}.mdl"), options[i].Model);
            json.Add($"{{ \"Name\": \"{options[i].Option}\", \"Files\": {{ \"{JacketPath}\": \"glv{i}.mdl\" }} }}");
        }
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile),
            "{ \"FileVersion\": 4, \"Name\": \"Jacket\", \"DefaultData\": { \"Files\": {}, \"FileSwaps\": {}, \"Manipulations\": [] },"
          + " \"Groups\": [ { \"Version\": 0, \"Name\": \"Gloves\", \"Type\": \"Single\", \"Priority\": 0, \"DefaultSettings\": 0,"
          + $" \"Options\": [ {string.Join(", ", json)} ] }} ] }}");
        return root;
    }

    private static List<BodyModIndex.Entry> Installed(Func<BodyModIndex.Entry, BodySizeCatalog>? edit, params string[] bodyMods)
    {
        var dirs = bodyMods.Select(n => Path.GetFileName(LocalData.Path(n))).ToDictionary(d => d, d => d);
        return new BodyModIndex().RefreshState(dirs, LocalData.Path(LocalData.Mods)).List
                                 .Select(e => edit == null ? e : e with { Catalog = edit(e) }).ToList();
    }

    /// <summary>One run on a fresh copy of <paramref name="options"/>: its rows (no timings) and its log lines.</summary>
    private (List<string> Rows, List<string> Notes, List<string> Log) Run((string, byte[])[] options, string? madeOn,
                                                                         string? madeOnSize, string[] keys,
                                                                         IReadOnlyList<BodyModIndex.Entry> bodies,
                                                                         bool ends = true)
    {
        string root = GloveMod(options);
        try
        {
            var lines = new List<string>();
            var log = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
            log.When(l => l.Information(Arg.Any<string>(), Arg.Any<object[]>()))
               .Do(c => lines.Add(string.Format(CultureInfo.InvariantCulture, (string)c[0], (object[])c[1])));
            var runLog = new SizeSetRefit.RunLog();
            SizeSetRefit.Run(new SizeSetRefit.Request(root, keys, false, false, bodies, Ends: ends, MadeOn: madeOn,
                                                      MadeOnSize: madeOnSize),
                             runLog, new UVRemapService(log, "."), log, _ => { }, CancellationToken.None);
            var rows = runLog.Sizes.Select(s => $"{s.GamePath}|{s.Slot}|{s.Option}|{s.Status}|{s.ReasonCode}|{s.Reason}").ToList();
            foreach (string r in rows) output.WriteLine($"{madeOn ?? "-"}/{madeOnSize ?? "-"}: {r}");
            return (rows, runLog.Notes, lines);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue)]
    [Trait("Plan", "AC-glove-jacket-made-on-7")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-6")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-12")]
    public void Plain_gloves_keep_todays_rows_and_only_covering_files_are_placed() // [AC-glove-jacket-made-on-7] [EDGE-glove-jacket-made-on-6] [EDGE-glove-jacket-made-on-12]
    {
        // The pack's own men's model, a plain glove that reads no body, worn at the women's path: it covers little of
        // any chest, so it is gloves — said as today with or without "Made on".
        var bodies = Installed(null, Data.Bibo, Data.Rue);
        (string, byte[])[] plain = [("Gloves", Entry("c0101e6116_glv.mdl"))];
        var without = Run(plain, null, null, ["bibo", "rue"], bodies);
        var withBody = Run(plain, "Bibo+", null, ["bibo", "rue"], bodies);
        var withSize = Run(plain, "Bibo+", "M", ["bibo", "rue"], bodies);
        Assert.Equal(without.Rows, withBody.Rows);
        Assert.Equal(without.Rows, withSize.Rows);
        Assert.Equal(without.Notes, withSize.Notes);
        Assert.Contains(withSize.Log, l => l.Contains("gloves, not a jacket", StringComparison.Ordinal));

        // Beside the jacket, in the same group: only the jacket is placed; the gloves add no verdict.
        var both = Run([("Jacket", Entry("c0201e6116_glv.mdl")), ("Gloves", Entry("c0101e6116_glv.mdl"))], "Bibo+", "M",
                       ["bibo"], bodies);
        Assert.Contains(both.Log, l => l.Contains("Jacket: taken as Bibo+", StringComparison.Ordinal)
                                       && l.Contains("by --made-on-size M", StringComparison.Ordinal));
        Assert.Contains(both.Log, l => l.Contains("Gloves covers", StringComparison.Ordinal)
                                       && l.Contains("gloves, not a jacket", StringComparison.Ordinal));
        Assert.DoesNotContain(both.Log, l => l.Contains("Gloves: taken as", StringComparison.Ordinal)
                                             || l.Contains("Gloves: not placed", StringComparison.Ordinal));
        Assert.Contains(both.Rows, r => r.Contains("|Bibo S|Made|", StringComparison.Ordinal));
    }

    [LocalDataFact(Data.BomberPack, Seen, Data.Bibo, Data.Rue)]
    [Trait("Plan", "AC-glove-jacket-made-on-7")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-13")]
    public void A_glove_placed_by_its_own_route_is_never_measured() // [AC-glove-jacket-made-on-7] [EDGE-glove-jacket-made-on-13]
    {
        // A glove that reads first, the jacket second: sized from the glove as today, its cover never measured.
        var bodies = Installed(null, Data.Bibo, Data.Rue);
        (string, byte[])[] options = [("Gloves", File.ReadAllBytes(LocalData.Path(Seen))), ("Jacket", Entry("c0201e6116_glv.mdl"))];
        var without = Run(options, null, null, ["rue"], bodies);
        var with = Run(options, "Bibo+", "M", ["rue"], bodies);
        Assert.Equal(without.Rows, with.Rows);
        Assert.DoesNotContain(with.Log, l => l.Contains(" covers ", StringComparison.Ordinal));
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue)]
    [Trait("Plan", "AC-glove-jacket-made-on-7")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-3")]
    public void A_glove_with_a_chest_piece_beside_it_keeps_todays_rows() // [AC-glove-jacket-made-on-7] [EDGE-glove-jacket-made-on-3]
    {
        // The jacket with a chest piece in its option: route D's to size (or refuse) — never measured as a jacket.
        var bodies = Installed(null, Data.Bibo, Data.Rue);
        string top = Path.Combine(LocalData.Path(Data.Bibo), SupportedBodies.Of("bibo", "_top", false)!.Sizes.First(s => s.Name == "M").Rel);
        byte[] topBytes = File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(LocalData.Path(Data.Bibo),
            SupportedBodies.Of("bibo", "_top", false)!.Sizes.First(s => s.Name == "M").Rel));
        output.WriteLine($"top {top}");
        List<string> RunWithTop(string? madeOn, string? size)
        {
            string root = GloveMod(("Jacket", Entry("c0201e6116_glv.mdl")));
            try
            {
                File.WriteAllBytes(Path.Combine(root, "top.mdl"), topBytes);
                string meta = File.ReadAllText(Path.Combine(root, PenumbraModMeta.MetaFile))
                                  .Replace("\"glv0.mdl\" }", "\"glv0.mdl\", \"chara/equipment/e6116/model/c0201e6116_top.mdl\": \"top.mdl\" }");
                File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile), meta);
                var log = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
                var lines = new List<string>();
                log.When(l => l.Information(Arg.Any<string>(), Arg.Any<object[]>()))
                   .Do(c => lines.Add(string.Format(CultureInfo.InvariantCulture, (string)c[0], (object[])c[1])));
                var runLog = new SizeSetRefit.RunLog();
                SizeSetRefit.Run(new SizeSetRefit.Request(root, ["rue"], false, false, bodies, MadeOn: madeOn, MadeOnSize: size),
                                 runLog, new UVRemapService(log, "."), log, _ => { }, CancellationToken.None);
                Assert.DoesNotContain(lines, l => l.Contains("e6116: glv0.mdl covers", StringComparison.Ordinal)
                                                  || l.Contains("Jacket covers", StringComparison.Ordinal));
                return runLog.Sizes.Where(s => s.Slot == "_glv")
                                   .Select(s => $"{s.Option}|{s.Status}|{s.ReasonCode}|{s.Reason}").ToList();
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }
        var without = RunWithTop(null, null);
        var with = RunWithTop("Bibo+", "M");
        foreach (string r in with) output.WriteLine(r);
        Assert.Equal(without, with);
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue)]
    [Trait("Plan", "EDGE-glove-jacket-made-on-16")]
    public void A_size_the_target_lacks_is_noted() // [EDGE-glove-jacket-made-on-16]
    {
        string rueL = SupportedBodies.Of("rue", "_top", false)!.Sizes.First(s => s.Name == "L").Rel;
        var bodies = Installed(e => e.Name.Contains("Rue", StringComparison.OrdinalIgnoreCase)
                                    ? e.Catalog with { Options = e.Catalog.Options
                                          .Where(o => RefitCore.Normal(o.Rel) != RefitCore.Normal(rueL)).ToList() }
                                    : e.Catalog, Data.Bibo, Data.Rue);
        var run = Run([("Jacket", Entry("c0201e6116_glv.mdl"))], "Bibo+", "M", ["rue"], bodies);
        Assert.Contains(run.Rows, r => r.Contains("|Rue L|Skipped|" + SizeSetRefit.Codes.NoSuchSize + "|", StringComparison.Ordinal));
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue)]
    [Trait("Plan", "AC-glove-jacket-made-on-4")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-10")]
    public void A_covering_jacket_with_no_size_says_why_as_a_chest_piece() // [AC-glove-jacket-made-on-4] [EDGE-glove-jacket-made-on-10]
    {
        // Made on given but no size (the Studio's case): its option names give none — not "couldn't tell which body".
        var bodies = Installed(null, Data.Bibo, Data.Rue);
        var run = Run([("Everything", Entry("c0201e6116_glv.mdl"))], "Bibo+", null, ["bibo"], bodies);
        Assert.Contains(string.Format(Strings.SizeSet.MadeOnNoSizeNameFmt, "Hands — e6116", "Bibo+"), run.Notes);
        Assert.Contains(run.Rows, r => r.Contains("|Skipped|" + SizeSetRefit.Codes.NotMadeOn + "|", StringComparison.Ordinal));
        Assert.DoesNotContain(run.Rows, r => r.Contains("|" + SizeSetRefit.Codes.Unreadable + "|", StringComparison.Ordinal)
                                             || r.Contains("|Made|", StringComparison.Ordinal));
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue)]
    [Trait("Plan", "AC-glove-jacket-made-on-6")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-22")]
    public void Two_placed_sizes_each_size_is_cut_from_the_nearer() // [AC-glove-jacket-made-on-6] [EDGE-glove-jacket-made-on-22]
    {
        // The jacket placed twice by name, on Bibo S and Bibo L: both are the sizes they were made on, and Bibo M and
        // each Rue size is cut from one of them, said with how it was chosen.
        var bodies = Installed(null, Data.Bibo, Data.Rue);
        byte[] jacket = Entry("c0201e6116_glv.mdl");
        var run = Run([("Bibo Small", jacket), ("Bibo Large", jacket)], "Bibo+", null, ["bibo", "rue"], bodies);
        Assert.Contains(run.Rows, r => r.Contains("|Bibo S|Skipped|" + SizeSetRefit.Codes.MadeOnIt + "|", StringComparison.Ordinal));
        Assert.Contains(run.Rows, r => r.Contains("|Bibo L|Skipped|" + SizeSetRefit.Codes.MadeOnIt + "|", StringComparison.Ordinal));
        Assert.Contains(run.Rows, r => r.Contains("|Bibo M|Made|", StringComparison.Ordinal));
        var chosen = run.Notes.Concat(run.Log)
                        .Where(l => Regex.IsMatch(l, @" from Bibo (Small|Large) \(by .+, [0-9.,]+ mm ahead\)")).ToList();
        foreach (string l in chosen) output.WriteLine(l);
        Assert.Contains(chosen, l => l.Contains("Bibo M from", StringComparison.Ordinal));
        // Rue L, the biggest bust, is nearer the placed Large than the Small.
        Assert.Contains(chosen, l => l.Contains("Rue L from Bibo Large", StringComparison.Ordinal));
    }

    [LocalDataFact(Data.Bibo, Data.Rue, Data.BomberPack)]
    [Trait("Plan", "EDGE-glove-jacket-made-on-18")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-19")]
    public void Unreadable_files_and_no_ends_are_unchanged() // [EDGE-glove-jacket-made-on-18] [EDGE-glove-jacket-made-on-19]
    {
        var bodies = Installed(null, Data.Bibo, Data.Rue);
        var empty = Run([("Jacket", Array.Empty<byte>())], "Bibo+", "M", ["bibo"], bodies);
        Assert.Contains(string.Format(Strings.SizeSet.EndsUnreadableFmt, "Hands — e6116"), empty.Notes);
        Assert.Equal(Run([("Jacket", Array.Empty<byte>())], null, null, ["bibo"], bodies).Rows, empty.Rows);
        // Shoes and gloves not ticked: left out as today, never measured or placed.
        (string, byte[])[] jacket = [("Jacket", Entry("c0201e6116_glv.mdl"))];
        var noEnds = Run(jacket, "Bibo+", "M", ["bibo"], bodies, ends: false);
        Assert.Equal(Run(jacket, null, null, ["bibo"], bodies, ends: false).Rows, noEnds.Rows);
        Assert.DoesNotContain(noEnds.Rows, r => r.Contains("|Made|", StringComparison.Ordinal));
        Assert.DoesNotContain(noEnds.Log, l => l.Contains(" covers ", StringComparison.Ordinal));
    }
}
