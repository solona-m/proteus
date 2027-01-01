extern alias RefitCli;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using Data = Proteus.Tests.SizeSetBatchData;
using SizeStatus = Proteus.Services.SizeSetRefit.SizeStatus;

namespace Proteus.Tests;

/// <summary>
/// "Denim and Lace", whose men's legs are its women's jeans under the men's name, sized with "Made on" = Bibo+ for a men's
/// body mod Bibo+ has nothing of (plan made-on-always): once, and once more.
/// </summary>
public sealed class DenimRun : IDisposable
{
    internal const string Denim = LocalData.Mods + ":Denim and Lace - by Solona";
    internal const string TransMen = LocalData.Mods + ":[HS] Fabulous Trans Men – Special Edition (Main File)";
    internal const string Legs = "chara/equipment/e0375/model/c0101e0375_dwn.mdl";

    internal static readonly string[] Needs =
        [Denim, TransMen, Data.Bibo, LocalData.GameData, LocalData.UvMaps, LocalData.TbseUvMaps];

    internal static string Key => DerivedBodies.KeyOf(Data.Folder(TransMen), true);

    internal string Copy { get; } = "";
    internal List<(string Group, List<string> Options, int? Default)> Before { get; } = [];
    internal Dictionary<string, string> Files { get; } = [];
    internal SizeSetRefit.RunLog First { get; } = new();
    internal SizeSetRefit.RunLog Second { get; } = new();
    internal string Log { get; } = "";
    internal string BiboName { get; } = "";

    public DenimRun()
    {
        if (LocalData.Missing(Needs) != null) return;
        // The author's mod as it ships: sizes the owner already made are left out of the copy.
        Copy = Data.CopyOf(Denim, withRecord: false);
        PenumbraModMeta.MigrateWorkCopy(Copy, LocalData.Path(LocalData.Mods));
        Before = Data.Shape(Copy);
        Files = Hashes(Copy);
        var readGame = Data.Game();
        BiboName = SizeSetBatch.ScanBodies(LocalData.Path(LocalData.Mods), [Data.Folder(Data.Bibo)])[0].Name;
        var said = new StringWriter();
        First = Run(Copy, readGame, RefitCli::Proteus.Refit.ConsoleLog.To(said));
        Second = Run(Copy, readGame);
        Log = said.ToString();
    }

    internal static SizeSetRefit.RunLog Run(string copy, Func<string, byte[]?> readGame,
                                            Dalamud.Plugin.Services.IPluginLog? log = null)
        => Data.Batch(copy, [Key], men: false, [Data.Bibo, TransMen], ends: false, readGame: readGame,
                      uvmaps: LocalData.Path(LocalData.TbseUvMaps), madeOn: Data.Folder(Data.Bibo), log: log).Log;

    internal static Dictionary<string, string> Hashes(string root)
        => Directory.GetFiles(root, "*.mdl", SearchOption.AllDirectories)
                    .ToDictionary(f => Path.GetRelativePath(root, f), f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    public void Dispose() => Data.Delete(Copy);
}

public class MadeOnAlwaysHsLocalTests(ITestOutputHelper output, DenimRun run) : IClassFixture<DenimRun>
{
    /// <summary>Folds measured in the first run that made the size: 9. Its furthest move: 46.1 mm.</summary>
    private const int MostFolds = 20;
    private const double MostMoveMm = 50;

    private SizeSetRefit.SizeOutcome Made()
    {
        foreach (var s in run.First.Sizes) output.WriteLine($"{s.GamePath} {s.Option} {s.Status} {s.ReasonCode} {s.Reason}");
        return Assert.Single(run.First.Sizes, s => s.GamePath.Equals(DenimRun.Legs, StringComparison.OrdinalIgnoreCase)
                                                   && s.Status == SizeStatus.Made);
    }

    [LocalDataFact(DenimRun.Denim, DenimRun.TransMen, Data.Bibo, LocalData.GameData, LocalData.UvMaps, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-made-on-always-1")]
    [Trait("Plan", "EDGE-made-on-always-3")]
    [Trait("Plan", "EDGE-made-on-always-20")]
    [Trait("Speed", "Slow")]
    public void Denim_mens_legs_are_made_on_the_picked_body() // [AC-made-on-always-1] [EDGE-made-on-always-3] [EDGE-made-on-always-20]
    {
        var made = Made();
        var m = made.Measures!;
        output.WriteLine($"folded {m.Folded}, moved {m.WorstMoveMm} mm, matched {m.Coverage}");
        Assert.Equal("Rue WC", made.CutFrom);
        Assert.True(m.Coverage >= 0.90 && m.Folded <= MostFolds && m.WorstMoveMm <= MostMoveMm);
        // The size that was read, not the one of its build that matched; that one is logged and said.
        Assert.Contains("Type A - Medium", made.From);
        Assert.Contains("as made on SFW Undies - Medium: 97", run.Log);

        string file = SizeSetRefit.ResolveOptionFile(PenumbraModMeta.ReadAllRedirects(run.Copy), DenimRun.Legs, made.Group!, made.Option!)!;
        var model = ModelPartReader.Read(File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(run.Copy, file)))!;
        Assert.Contains(model.Parts, p => p.Material.EndsWith("mt_c0101b0001_ftmse.mtrl", StringComparison.OrdinalIgnoreCase));
        Assert.All(model.Positions, x => Assert.True(float.IsFinite(x)));
    }

    [LocalDataFact(DenimRun.Denim, DenimRun.TransMen, Data.Bibo, LocalData.GameData, LocalData.UvMaps, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-made-on-always-5")]
    [Trait("Speed", "Slow")]
    public void Denim_says_what_to_check_in_game() // [AC-made-on-always-5]
    {
        var made = Made();
        Assert.Single(run.First.Warnings, w => w == string.Format(Strings.SizeSet.MadeOnFromWomensFmt, made.Piece, run.BiboName));
        Assert.Single(run.First.Warnings, w => w == string.Format(Strings.SizeSet.MadeOnSameBuildFmt, made.Piece, made.Option,
                                                                  "SFW Undies - Medium", "Type A - Medium"));
    }

    [LocalDataFact(DenimRun.Denim, DenimRun.TransMen, Data.Bibo, LocalData.GameData, LocalData.UvMaps, LocalData.TbseUvMaps)]
    [Trait("Plan", "EDGE-made-on-always-13")]
    [Trait("Speed", "Slow")]
    public void Denim_gains_one_option_and_undo_takes_it_out() // [EDGE-made-on-always-13]
    {
        var made = Made();
        Assert.Equal(0, run.Second.Made);
        Assert.Contains(run.Second.Sizes, s => s.Option == made.Option && s.ReasonCode == SizeSetRefit.Codes.AlreadyThere);
        var after = Data.Shape(run.Copy);
        Data.AssertOnlyAppended(run.Before, after);
        Assert.Equal(run.Before.Sum(g => g.Options.Count) + 1, after.Sum(g => g.Options.Count));
        var files = DenimRun.Hashes(run.Copy);
        Assert.All(run.Files, f => Assert.Equal(f.Value, files[f.Key]));

        // Undone in a copy of its own: the other tests read this one.
        string copy = Data.NewCopy();
        try
        {
            SizeSetRefitTests.CopyModels(run.Copy, copy, withRecord: true);
            // Made again: our option's model alone is written over, and nothing is added.
            string ours = SizeSetRefit.ResolveOptionFile(PenumbraModMeta.ReadAllRedirects(copy), DenimRun.Legs, made.Group!, made.Option!)!;
            File.WriteAllBytes(BodySizeCatalog.ResolveCaseInsensitive(copy, ours), [1, 2, 3]);
            var plugin = NSubstitute.Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
            var again = new SizeSetRefit.RunLog();
            SizeSetBatch.Run(new SizeSetBatch.Inputs(copy, LocalData.Path(LocalData.Mods), [DenimRun.Key], false, false, Data.Game(),
                                                     new UVRemapService(plugin, LocalData.Path(LocalData.TbseUvMaps)), plugin,
                                                     ModDirs: [Data.Folder(Data.Bibo), Data.Folder(DenimRun.TransMen)],
                                                     MadeOn: Data.Folder(Data.Bibo), Remake: true),
                             again, _ => { }, default);
            Assert.Equal(1, again.Made);
            Assert.Equal(after.SelectMany(g => g.Options.Prepend(g.Group)), Data.Shape(copy).SelectMany(g => g.Options.Prepend(g.Group)));
            var remade = DenimRun.Hashes(copy);
            Assert.All(run.Files, f => Assert.Equal(f.Value, remade[f.Key]));
            Assert.Equal(files.OrderBy(f => f.Key), remade.OrderBy(f => f.Key));

            Assert.True(BodyRetargetWriter.Undo(copy, made.Group!, made.Option!).Ok);
            Assert.Equal(run.Before.SelectMany(g => g.Options.Prepend(g.Group)), Data.Shape(copy).SelectMany(g => g.Options.Prepend(g.Group)));
            Assert.Equal(run.Files.OrderBy(f => f.Key), DenimRun.Hashes(copy).OrderBy(f => f.Key));
        }
        finally { Data.Delete(copy); }
    }
}
