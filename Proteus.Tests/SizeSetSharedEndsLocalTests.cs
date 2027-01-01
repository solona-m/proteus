using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using Codes = Proteus.Services.SizeSetRefit.Codes;
using Data = Proteus.Tests.SizeSetBatchData;
using SizeStatus = Proteus.Services.SizeSetRefit.SizeStatus;

namespace Proteus.Tests;

/// <summary>
/// Women's sizes of shoes women borrow from the men's model (<c>SizeSetRefit.SharedEnds.cs</c>), on installed mods: each
/// run on a copy with Proteus's own sizes taken out first, since the installed one may have some.
/// </summary>
[Trait("Speed", "Slow")]
public class SizeSetSharedEndsLocalTests(ITestOutputHelper output)
{
    private const string Slouchy = LocalData.Mods + ":Slouchy Ribbon Boots - by Solona";
    private const string PlaidAndChain = LocalData.Mods + ":Plaid and Chain - by Solona";
    private const string Investigator = LocalData.Mods + ":Mid Type 2 Investigator-Noir Outfit";
    private const string Boot = "chara/equipment/e0016/model/c0201e0016_sho.mdl";

    private static string[] WomensKeys => SizeSetBatch.WomensKeys.Select(k => k + SizeSetKey.ForWomenSuffix).ToArray();

    /// <summary>A copy of the mod with nothing of ours in it.</summary>
    private static string Clean(string need)
    {
        string copy = Data.CopyOf(need);
        while (BodyRetargetWriter.ReadRecord(copy) is { Options.Count: > 0 } record)
        {
            var e = record.Options[^1];
            Assert.True(BodyRetargetWriter.Undo(copy, record.GroupOf(e), e.Name).Ok, $"{record.GroupOf(e)} / {e.Name}");
        }
        return copy;
    }

    private (int Made, SizeSetRefit.RunLog Log) Run(string copy, string[] keys, string[] bodyMods, string? madeOn = null,
                                                    string? size = null, bool remake = false)
    {
        var bodies = SizeSetBatch.ScanBodies(LocalData.Path(LocalData.Mods), bodyMods.Select(Data.Folder).ToList());
        var readGame = Data.Game();
        var gameBodies = SizeSetRefit.GameBodies(keys, readGame, ends: true);
        var log = Substitute.For<IPluginLog>();
        var runLog = new SizeSetRefit.RunLog();
        int made = SizeSetRefit.Run(new SizeSetRefit.Request(copy, keys, Yas: true, Remake: remake, bodies, readGame, Ends: true,
                                                             race => gameBodies.GetValueOrDefault(race), Piercings: false,
                                                             new SizeSetRefit.AcrossInputs(_ => null), madeOn, MadeOnSize: size),
                                    runLog, new UVRemapService(log, LocalData.Path(LocalData.UvMaps)), log, _ => { },
                                    CancellationToken.None);
        foreach (var s in runLog.Sizes)
            output.WriteLine($"{s.Body} {s.Option} {s.Status} {s.ReasonCode} [{s.Group}] {s.GamePath} {s.Reason} folded={s.Measures?.Folded}");
        foreach (string n in runLog.Notes.Concat(runLog.Warnings)) output.WriteLine("- " + n);
        return (made, runLog);
    }

    private static string Defaults(string root) => JsonSerializer.Serialize(PenumbraModMeta.TryReadDefaultData(root));

    [LocalDataFact(Slouchy, Data.Bibo, Data.Neolithe, Data.Rue, Data.Yab, Data.TreYas, Data.Rosaline, LocalData.GameData,
                   LocalData.UvMaps)]
    [Trait("Plan", "AC-shared-model-womens-sizes-5")]
    [Trait("Plan", "AC-shared-model-womens-sizes-2")]
    public void Slouchy_boots_get_every_standard_size() // [AC-shared-model-womens-sizes-5] [AC-shared-model-womens-sizes-2]
    {
        string copy = Clean(Slouchy);
        try
        {
            string before = Defaults(copy);
            var (made, log) = Run(copy, WomensKeys, [Data.Bibo, Data.Neolithe, Data.Rue, Data.Yab, Data.TreYas, Data.Rosaline],
                                  Data.Folder(Data.Bibo), "M");
            Assert.True(made > 0);
            foreach (string key in SizeSetBatch.WomensKeys)
            {
                if (SupportedBodies.AnyRig(key, "_dwn", []) is not { } table) continue;   // YAB Buff: no legs of its own
                var theirs = log.Sizes.Where(s => s.Body == key).ToList();
                Assert.Equal(table.Sizes.Count, theirs.Count);
                Assert.All(theirs, s => Assert.True(s.Status == SizeStatus.Made
                                                    || (key == "bibo" && s.ReasonCode is Codes.MadeOnIt or Codes.AuthorsOwn),
                                                    $"{s.Body} {s.Option}: {s.ReasonCode} {s.Reason}"));
            }
            Assert.Equal(before, Defaults(copy));
            Assert.All(log.Sizes.Where(s => s.Status == SizeStatus.Made),
                       s => Assert.True(s.Measures?.Folded <= 20, $"{s.Option}: {s.Measures?.Folded} folded"));

            string group = Assert.Single(log.Sizes.Where(s => s.Status == SizeStatus.Made).Select(s => s.Group!).Distinct());
            var options = PenumbraModMeta.TryReadFileOptions(copy, group)!;
            Assert.Equal(BodyRetargetWriter.OriginalOption, options[0].Name);
            Assert.Equal(0, Data.Shape(copy).Single(g => g.Group == group).Default);
            foreach (var option in options.Skip(1))
            {
                Assert.Equal(Boot, Assert.Single(option.Files).Key);
                Assert.True(SizeSetRefit.AuthorsWomensEqdp([Assert.Single(option.Manipulations!)], Boot));
                byte[] model = File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(copy, option.Files[Boot]));
                Assert.NotNull(ModelPartReader.Read(model));
            }
        }
        finally { Data.Delete(copy); }
    }

    [LocalDataFact(Slouchy, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-shared-model-womens-sizes-7")]
    public void Slouchy_boots_rerun_skips_and_remake_remakes() // [AC-shared-model-womens-sizes-7]
    {
        string copy = Clean(Slouchy);
        try
        {
            string[] bodies = [Data.Bibo, Data.Rue];
            var (made, first) = Run(copy, ["rue@men"], bodies, Data.Folder(Data.Bibo), "M");
            Assert.True(made > 0);
            var one = first.Sizes.First(s => s.Status == SizeStatus.Made);
            string option = one.Option!, group = one.Group!;
            byte[] Model() => File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(
                copy, PenumbraModMeta.TryReadFileOptions(copy, group)!.Single(o => o.Name == option).Files[Boot]));
            byte[] saved = Model();

            var (again, second) = Run(copy, ["rue@men"], bodies, Data.Folder(Data.Bibo), "M");
            Assert.Equal(0, again);
            Assert.All(second.Sizes.Where(s => s.Body == "rue"), s => Assert.Equal(Codes.AlreadyThere, s.ReasonCode));
            Assert.Equal(SizeSetRefit.Summary.HadEverySize, SizeSetRefit.Summarize(second, 0));

            // Made again from the author's file, not from the size there: the same model.
            var (remade, _) = Run(copy, ["rue@men"], bodies, Data.Folder(Data.Bibo), "M", remake: true);
            Assert.Equal(made, remade);
            Assert.Equal(saved, Model());
            Assert.Equal(1 + made, PenumbraModMeta.TryReadFileOptions(copy, group)!.Count);
        }
        finally { Data.Delete(copy); }
    }

    [LocalDataFact(Slouchy, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-shared-model-womens-sizes-7")]
    public void Removing_a_womens_version_leaves_the_authors_boot() // [AC-shared-model-womens-sizes-7]
    {
        string copy = Clean(Slouchy);
        try
        {
            var groups = Data.Shape(copy);
            string before = Defaults(copy);
            var (made, log) = Run(copy, ["rue@men"], [Data.Bibo, Data.Rue], Data.Folder(Data.Bibo), "M");
            Assert.True(made > 0);
            foreach (var s in log.Sizes.Where(s => s.Status == SizeStatus.Made))
                Assert.True(BodyRetargetWriter.Undo(copy, s.Group!, s.Option!).Ok);
            Assert.Equal(groups.Select(g => g.Group), Data.Shape(copy).Select(g => g.Group));
            Assert.Equal(before, Defaults(copy));
            Assert.Empty(BodyRetargetWriter.ReadRecord(copy)?.Options ?? []);
            Assert.All(PenumbraModMeta.ReadAllRedirects(copy),
                       r => Assert.True(File.Exists(BodySizeCatalog.ResolveCaseInsensitive(copy, r.File))
                                        || !r.File.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase), r.File));
        }
        finally { Data.Delete(copy); }
    }

    [LocalDataFact(PlaidAndChain, Data.Bibo, Data.Neolithe, Data.Rue, Data.Yab, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-14")]
    public void Borrowed_shoe_is_sized_by_the_womens_legs_beside_it() // [EDGE-shared-model-womens-sizes-14]
    {
        string copy = Clean(PlaidAndChain);
        try
        {
            var (_, log) = Run(copy, ["rue@men"], [Data.Bibo, Data.Neolithe, Data.Rue, Data.Yab]);
            Assert.Contains(log.Sizes, s => s.Status == SizeStatus.Made && s.GamePath.EndsWith("_sho.mdl")
                                            && s.GamePath.Contains("/c0201"));
        }
        finally { Data.Delete(copy); }
    }

    [LocalDataFact(Investigator, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-15")]
    public void Mens_skinned_shoe_is_reported_and_not_written() // [EDGE-shared-model-womens-sizes-15]
    {
        string copy = Clean(Investigator);
        try
        {
            var before = Data.Shape(copy);
            var (made, log) = Run(copy, ["rue@men"], [Data.Bibo, Data.Rue]);
            Assert.Equal(0, made);
            Assert.NotEmpty(log.Notes);
            Assert.Contains(log.Sizes, s => s.ReasonCode is Codes.Unreadable or Codes.EndsUnreadable);
            Assert.Equal(before.Select(g => g.Group), Data.Shape(copy).Select(g => g.Group));
        }
        finally { Data.Delete(copy); }
    }
}
