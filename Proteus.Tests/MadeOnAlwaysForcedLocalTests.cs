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
using SizeStatus = Proteus.Services.SizeSetRefit.SizeStatus;

namespace Proteus.Tests;

/// <summary>
/// Tutting's skinless pants with size names that say nothing: nothing places them on the body chosen under "Made on", and
/// they are made all the same, by best guess (plan made-on-always).
/// </summary>
[Trait("Speed", "Slow")]
public class MadeOnAlwaysForcedLocalTests(ITestOutputHelper output)
{
    private const string Pants = "chara/equipment/e6118/model/c0201e6118_dwn.mdl";
    private const string Top = "chara/equipment/e6118/model/c0201e6118_top.mdl";

    private static readonly Dictionary<string, string> Meaningless = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Small"] = "Petite", ["Medium"] = "Regular", ["Large"] = "Curvy", ["XLarge"] = "Lush",
    };

    private static bool Is(SizeSetRefit.SizeOutcome s, string path) => s.GamePath.Equals(path, StringComparison.OrdinalIgnoreCase);

    private static string GroupFile(string copy, string name)
        => Directory.GetFiles(copy, "group_*.json").Single(f => (string?)JsonNode.Parse(File.ReadAllText(f))!["Name"] == name);

    private static void Rename(JsonNode group, string? keep = null)
    {
        foreach (var option in group["Options"]!.AsArray())
            if ((string?)option!["Name"] != keep && Meaningless.TryGetValue((string)option!["Name"]!, out var renamed)) option["Name"] = renamed;
    }

    private (SizeSetRefit.RunLog Log, string Text, string Bibo) Run(string copy, params string[] keys)
    {
        PenumbraModMeta.MigrateWorkCopy(copy, LocalData.Path(LocalData.Mods));
        var said = new StringWriter();
        var log = Data.Batch(copy, keys, men: false, [Data.Bibo, Data.Rue], readGame: Data.Game(), madeOn: Data.Folder(Data.Bibo),
                             log: RefitCli::Proteus.Refit.ConsoleLog.To(said)).Log;
        foreach (var s in log.Sizes) output.WriteLine($"{s.Piece} {s.Option}: {s.Status} {s.ReasonCode}");
        foreach (var w in log.Warnings.Concat(log.Notes)) output.WriteLine(w);
        return (log, said.ToString(), SizeSetBatch.ScanBodies(LocalData.Path(LocalData.Mods), [Data.Folder(Data.Bibo)])[0].Name);
    }

    [LocalDataFact(Data.DancePack, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-made-on-always-3")]
    [Trait("Plan", "AC-made-on-always-5")]
    [Trait("Plan", "EDGE-made-on-always-5")]
    [Trait("Plan", "EDGE-made-on-always-7")]
    public void Pants_nothing_places_are_made_by_best_guess() // [AC-made-on-always-3] [AC-made-on-always-5] [EDGE-made-on-always-5] [EDGE-made-on-always-7]
    {
        string copy = Data.UnpackedPack(Data.DancePack);
        try
        {
            string file = GroupFile(copy, "Pant Size");
            var json = JsonNode.Parse(File.ReadAllText(file))!;
            Rename(json);
            File.WriteAllText(file, json.ToJsonString());
            var (log, text, bibo) = Run(copy, "bibo", "rue");

            var pants = log.Sizes.Where(s => Is(s, Pants)).ToList();
            Assert.Contains(pants, s => s.Body == "rue" && s.Status == SizeStatus.Made);
            Assert.Single(text.Split('\n'), l => l.Contains("put there by best guess", StringComparison.Ordinal));
            string piece = pants[0].Piece;
            Assert.Single(log.Warnings, w => w.StartsWith(piece, StringComparison.Ordinal)
                                             && w.Contains(string.Format(Strings.SizeSet.MadeOnForcedFmt, piece, "|", bibo, "|").Split('|')[1],
                                                           StringComparison.Ordinal));
            // On Bibo+ itself, only the size the guess put the author's own on is left out, and that is said.
            var own = Assert.Single(pants, s => s.Body == "bibo" && s.ReasonCode == SizeSetRefit.Codes.MadeOnIt);
            Assert.Contains(pants, s => s.Body == "bibo" && s.Status == SizeStatus.Made);
            Assert.Contains(log.Warnings, w => w.Contains($"\"{own.Option}\"", StringComparison.Ordinal)
                                               && w.StartsWith(piece, StringComparison.Ordinal));
        }
        finally { Data.Delete(copy); }
    }

    [LocalDataFact(Data.DancePack, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "EDGE-made-on-always-6")]
    public void Legs_following_a_chest_are_each_put_there_once() => Following(placed: null); // [EDGE-made-on-always-6]

    [LocalDataFact(Data.DancePack, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "EDGE-made-on-always-4")]
    [Trait("Plan", "EDGE-made-on-always-6")]
    public void Legs_with_one_size_placed_are_cut_from_it_and_none_is_guessed() => Following("Small"); // [EDGE-made-on-always-4] [EDGE-made-on-always-6]

    /// <param name="placed">The one option keeping the name that places its legs; null for none.</param>
    private void Following(string? placed)
    {
        string copy = Data.UnpackedPack(Data.DancePack);
        try
        {
            // The pants into the top's group, whose sizes read by their skin; the pants have none to read.
            string file = GroupFile(copy, "Top Size");
            var json = JsonNode.Parse(File.ReadAllText(file))!;
            foreach (var option in json["Options"]!.AsArray())
            {
                string size = ((string)option!["Name"]!).ToLowerInvariant() is var n && n == "xlarge" ? "large" : n;
                option["Files"]![Pants] = $"pant size\\{size}\\chara\\equipment\\e6118\\model\\c0201e6118_dwn.mdl";
            }
            Rename(json, placed);
            File.WriteAllText(file, json.ToJsonString());
            File.Delete(GroupFile(copy, "Pant Size"));
            var (log, text, _) = Run(copy, "rue");

            var chests = log.Sizes.Where(s => Is(s, Top) && s.Status == SizeStatus.Made).Select(s => s.Option).ToHashSet();
            Assert.NotEmpty(chests);
            Assert.Equal(chests, log.Sizes.Where(s => Is(s, Pants) && s.Status == SizeStatus.Made).Select(s => s.Option).ToHashSet());
            // Each file the chest's sizes ask for, once.
            var forced = text.Split('\n').Where(l => l.Contains("put there by best guess", StringComparison.Ordinal)).ToList();
            if (placed != null)
            {
                Assert.Empty(forced);
                Assert.All(log.Sizes.Where(s => Is(s, Pants) && s.Status == SizeStatus.Made), s => Assert.Equal(placed, s.CutFrom));
                return;
            }
            Assert.NotEmpty(forced);
            Assert.Equal(forced.Count, forced.Distinct().Count());
        }
        finally { Data.Delete(copy); }
    }
}
