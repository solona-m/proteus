extern alias RefitCli;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using Data = Proteus.Tests.SizeSetBatchData;

namespace Proteus.Tests;

/// <summary>
/// Belts and Bullets as it ships — v3, no groups, legs with no skin made on Bibo+ Small, no option name — sized once
/// through the CLI with --made-on Bibo+ --made-on-size S, for Bibo and Rue and the men's: upscale's own path, on the real
/// pack and the real bodies.
/// </summary>
public sealed class BeltsRun : IDisposable
{
    internal static readonly string[] Needs =
        [Data.BeltsPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps];

    internal string Copy { get; } = "";
    internal string ModsRoot { get; } = "";
    internal HashSet<string> Before { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal int Exit { get; } = -1;
    internal JsonObject Report { get; } = new();
    internal string Log { get; } = "";
    internal double SetupSeconds { get; }

    public BeltsRun()
    {
        if (LocalData.Missing(Needs) != null) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Copy = Data.UnpackedPack(Data.BeltsPack);
        Before.UnionWith(Directory.GetFiles(Copy, "*", SearchOption.AllDirectories));
        ModsRoot = Data.ModsRootWith(Data.Bibo, Data.Rue, Data.Tbse);
        string report = Copy + "-report.json";
        var stderr = new StringWriter();
        Exit = RefitCli::Proteus.Refit.Program.Dispatch(
            ["--size-set", Copy, "--bodies", "bibo,rue", "--men", "--mods-root", ModsRoot,
             "--game", LocalData.Path(LocalData.GameData), "--uvmaps", LocalData.Path(LocalData.TbseUvMaps),
             "--made-on", Data.Folder(Data.Bibo), "--made-on-size", "S", "--report", report],
            TextWriter.Null, stderr);
        if (File.Exists(report))
        {
            Report = JsonNode.Parse(File.ReadAllText(report))!.AsObject();
            File.Delete(report);
        }
        Log = stderr.ToString();
        SetupSeconds = clock.Elapsed.TotalSeconds;
    }

    public void Dispose()
    {
        Data.Delete(Copy);
        Data.DeleteModsRoot(ModsRoot);
    }
}

[Trait("Speed", "Slow")]
public class SizeSetMadeOnSizeLocalTests(ITestOutputHelper output, BeltsRun belts) : IClassFixture<BeltsRun>
{
    private const string WomensLegs = "chara/equipment/e6116/model/c0201e6116_dwn.mdl";
    private const string MensLegs = "chara/equipment/e6116/model/c0101e6116_dwn.mdl";

    /// <summary>No folded faces: what every made size measured (Bibo M, Bibo L, Rue WC: 0 each). Well under
    /// solona-art/scripts/drop_folded.py LIMIT (100), above which a size never ships.</summary>
    private const int MostFolded = 0;

    private List<JsonObject> Rows(string gamePath)
        => belts.Report["sizes"]!.AsArray().OfType<JsonObject>()
                .Where(s => ((string?)s["gamePath"])?.Equals(gamePath, StringComparison.OrdinalIgnoreCase) == true).ToList();

    private void Print()
    {
        output.WriteLine($"setup {belts.SetupSeconds:F1} s, exit {belts.Exit}");
        foreach (var s in belts.Report["sizes"]?.AsArray().OfType<JsonObject>() ?? [])
            output.WriteLine($"{s["gamePath"]} {s["option"]} {s["status"]} {s["reasonCode"]} folded {s["folded"]} — {s["reason"]}");
    }

    [LocalDataFact(Data.BeltsPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-refit-made-on-size-1")]
    [Trait("Plan", "EDGE-refit-made-on-size-1")]
    public void Belts_legs_are_made_for_Rue_from_Bibo_S() // [AC-refit-made-on-size-1] [EDGE-refit-made-on-size-1]
    {
        Print();
        Assert.Equal(0, belts.Exit);
        Assert.Equal("S", (string?)belts.Report["madeOnSize"]);
        Assert.Contains(Rows(WomensLegs), s => (string?)s["option"] == "Rue WC" && (string?)s["status"] == "made");
        var warnings = belts.Report["warnings"]!.AsArray().Select(w => (string?)w).ToList();
        Assert.Contains(string.Format(Proteus.Localization.Strings.SizeSet.MadeOnGivenFmt, "Legs — e6116", "Bibo+", "S"), warnings);
        Assert.Contains("by --made-on-size S", belts.Log);
    }

    [LocalDataFact(Data.BeltsPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-refit-made-on-size-1")]
    public void Belts_sizes_are_valid_meshes() // [AC-refit-made-on-size-1]
    {
        Print();
        var made = Rows(WomensLegs).Where(s => (string?)s["status"] == "made").ToList();
        Assert.NotEmpty(made);
        foreach (var s in made)
        {
            Assert.NotNull(s["folded"]);
            Assert.True((int)s["folded"]! <= MostFolded, $"{s["option"]}: {s["folded"]} folded faces");
        }
        // Every model the run wrote reads back as a model.
        var written = Directory.GetFiles(belts.Copy, "*.mdl", SearchOption.AllDirectories)
                               .Where(f => !belts.Before.Contains(f)).ToList();
        Assert.NotEmpty(written);
        foreach (string file in written)
            Assert.True(ModelPartReader.Read(File.ReadAllBytes(file)) != null, $"{file} does not read back");
    }

    [LocalDataFact(Data.BeltsPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-refit-made-on-size-1")]
    [Trait("Plan", "EDGE-refit-made-on-size-16")]
    public void Belts_Bibo_S_is_the_size_it_was_made_on() // [AC-refit-made-on-size-1] [EDGE-refit-made-on-size-16]
    {
        Print();
        var rows = Rows(WomensLegs);
        Assert.Contains(rows, s => (string?)s["option"] == "Bibo S" && (string?)s["status"] == "skipped"
                                   && (string?)s["reasonCode"] == SizeSetRefit.Codes.MadeOnIt);
        Assert.Contains(rows, s => (string?)s["option"] == "Bibo M" && (string?)s["status"] == "made");
        Assert.Contains(rows, s => (string?)s["option"] == "Bibo L" && (string?)s["status"] == "made");
    }

    [LocalDataFact(Data.BeltsPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "EDGE-refit-made-on-size-8")]
    public void Belts_mens_model_is_unchanged() // [EDGE-refit-made-on-size-8]
    {
        Print();
        var mens = Rows(MensLegs);
        Assert.NotEmpty(mens);
        Assert.All(mens, s =>
        {
            Assert.Equal("skipped", (string?)s["status"]);
            Assert.Equal(SizeSetRefit.Codes.NotMadeOn, (string?)s["reasonCode"]);
        });
        string piece = (string)mens[0]["piece"]!;
        Assert.Contains(mens, s => (string?)s["reason"] == string.Format(Strings.SizeSet.MadeOnOtherShapeFmt, piece, "Bibo+"));
    }
}
