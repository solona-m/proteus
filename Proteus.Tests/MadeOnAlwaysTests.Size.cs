using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using NSubstitute;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using By = Proteus.Services.SizeSetRefit.ForcedBy;
using Fit = Proteus.Services.SizeSetRefit.MadeOnFit;
using Reading = Proteus.Services.SizeSetRefit.SourceReading;

namespace Proteus.Tests;

/// <summary>Which size of the body chosen under "Made on" a piece goes on when its skin places none of its sizes: its
/// option's name, the size chosen, then a guess (plan made-on-always, D11).</summary>
public sealed class MadeOnAlwaysSizeTests(ITestOutputHelper output) : IDisposable
{
    private const string Legs = "chara/equipment/e0000/model/c0201e0000_dwn.mdl";
    private const string Chest = "chara/equipment/e0000/model/c0201e0000_top.mdl";
    private const string PieceLegs = "chara/equipment/e0375/model/c0201e0375_dwn.mdl";
    private const string MenLegs = "chara/equipment/e0375/model/c0101e0375_dwn.mdl";

    private readonly string dir = Directory.CreateTempSubdirectory("made-on-always-size-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private static SupportedBodies.Body Table(string key, string slot)
        => SupportedBodies.Of(key, slot, false) ?? throw new InvalidOperationException($"no {key} {slot} table");

    private static BodyOption Option(string rel)
        => rel.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase) ? new("Size", "", rel, rel, Legs, "_dwn")
                                                                        : new("Size", "", rel, rel, Chest, "_top");

    private static BodySizeCatalog Catalog(string root, params SupportedBodies.Body[] tables)
        => new(root, tables.SelectMany(t => t.Sizes).SelectMany(s => new[] { s.Rel, s.LegsRel }).OfType<string>()
                           .Distinct(StringComparer.OrdinalIgnoreCase).Select(Option).ToList());

    private static readonly SupportedBodies.Body BiboLegs = Table("bibo", "_dwn"), BiboChest = Table("bibo", "_top");
    private static readonly BodySizeCatalog Bibo = Catalog("<body>", BiboChest, BiboLegs);

    private static string Rel(SupportedBodies.Body table, string size) => table.Sizes.Single(s => s.Name == size).Rel;

    /// <summary>A reading not taken, nearest <paramref name="nearest"/>'s legs; null for a garment with nothing to read.</summary>
    private static Reading Unclear(string? nearest, Fit fit = Fit.Unclear, SupportedBodies.Body? table = null)
        => new(null, true, fit)
        {
            Nearest = nearest == null ? null : new BodySizeMatch.Score(Option(Rel(table ?? BiboLegs, nearest)), 0f, 0.006f),
        };

    private static SizeSetRefit.Forcing Forced(string[] names, string? chosen, Reading read, SupportedBodies.Body? table = null,
                                               BodySizeCatalog? catalog = null, string slot = "_dwn", bool follows = false)
        => SizeSetRefit.ForcedOn(names, chosen, read, table ?? BiboLegs, catalog ?? Bibo, slot, "0201", follows);

    private static void Is(string size, By by, SizeSetRefit.Forcing got, SupportedBodies.Body? table = null)
        => Assert.Equal((Rel(table ?? BiboLegs, size), by), (got.On.Rel, got.By));

    [Fact]
    [Trait("Plan", "AC-made-on-always-10")]
    [Trait("Plan", "EDGE-made-on-always-5")]
    [Trait("Plan", "EDGE-made-on-always-23")]
    [Trait("Plan", "EDGE-made-on-always-24")]
    [Trait("Plan", "EDGE-made-on-always-33")]
    public void Its_name_then_the_size_chosen_then_a_guess() // [AC-made-on-always-10] [EDGE-made-on-always-5] [EDGE-made-on-always-23] [EDGE-made-on-always-24] [EDGE-made-on-always-33]
    {
        foreach (var fit in new[] { Fit.Unclear, Fit.TooFar })
        {
            Is("L", By.Name, Forced(["Large"], "M", Unclear("S", fit)));
            Is("L", By.Name, Forced(["Large"], null, Unclear("M", fit)));
            Is("M", By.Chosen, Forced(["Gold"], "M", Unclear("L", fit)));
            Is("L", By.Guess, Forced(["Gold"], null, Unclear("L", fit)));
        }
        Is("M", By.Guess, Forced(["Gold"], null, Unclear(null, Fit.NoMatch)));
        // A body with no sizes of its own names: its first.
        var first = SizeSetRefit.ForcedOn([], "M", Unclear(null, Fit.NoTable), null, Bibo, "_dwn", "0201", false);
        Assert.Equal((Bibo.For("_dwn", "0201")[0].Rel, By.Guess), (first.On.Rel, first.By));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-32")]
    public void Options_sharing_a_file_count_only_when_they_agree() // [EDGE-made-on-always-32]
    {
        Is("M", By.Chosen, Forced(["Small", "Large"], "M", Unclear("L")));
        Is("L", By.Guess, Forced(["Small", "Large"], null, Unclear("L")));
        Is("M", By.Chosen, Forced(["Small", "Gold"], "M", Unclear("L")));
        Is("S", By.Name, Forced(["Small", "S"], "M", Unclear("L")));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-25")]
    [Trait("Plan", "EDGE-made-on-always-26")]
    public void A_size_the_piece_has_not_is_passed_over_and_a_name_of_another_body_says_nothing() // [EDGE-made-on-always-25] [EDGE-made-on-always-26]
    {
        var (rueLegs, rueChest) = (Table("rue", "_dwn"), Table("rue", "_top"));
        var rue = Catalog("<rue>", rueChest, rueLegs);
        string wc = rueLegs.Sizes.Single(s => s.Name == "WC").Rel;
        // Rue's legs of their own are WC alone: "M" is none of them, and WC goes before options naming S, M and L.
        var near = new Reading(null, true, Fit.Unclear) { Nearest = new BodySizeMatch.Score(Option(wc), 0f, 0.006f) };
        Assert.Equal(By.Guess, Forced(["Gold"], "M", near, rueLegs, rue).By);
        foreach (string name in new[] { "Small", "Medium", "Large" })
            Assert.Equal((wc, By.Chosen), (Forced([name], "WC", near, rueLegs, rue).On.Rel, Forced([name], "WC", near, rueLegs, rue).By));
        // Legs following a chest go by the chest's sizes, onto the legs that one is worn with.
        var m = rueChest.Sizes.Single(s => s.Name == "M");
        var following = Forced(["Gold"], "M", near, rueChest, rue, follows: true);
        Assert.Equal((m.LegsRel, By.Chosen), (following.On.Rel, following.By));

        // Denim's men's legs are "Rue WC" and made on Bibo+. Placed in the ordinary way the size chosen is still refused.
        Is("M", By.Chosen, Forced(["Rue WC"], "M", Unclear("S")));
        Assert.Null(SizeSetRefit.TrustOnOrGiven("Rue WC", ["Rue WC"], "M", BiboLegs, Bibo, "_dwn", "0201", false).Trusted);
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-34")]
    public void A_hem_takes_the_tables_legs_only_with_nothing_to_read_it_by() // [EDGE-made-on-always-34]
    {
        var size = BiboChest.Sizes.Single(s => s.Name == "M");
        foreach (var bare in new[] { Unclear(null, Fit.NoMatch), Unclear("S", Fit.NoMatch, BiboChest), Unclear(null) })
        {
            var got = Forced(["Rue WC"], "M", bare, BiboChest, slot: "_top");
            Assert.Equal((size.Rel, By.Chosen, true, size.LegsRel), (got.On.Rel, got.By, got.TableLegs, got.Legs?.Rel));
        }
        foreach (string name in new[] { "Gold", "Medium" })
        {
            var read = Forced([name], "M", Unclear("S", table: BiboChest), BiboChest, slot: "_top");
            Assert.Equal((size.Rel, false, null), (read.On.Rel, read.TableLegs, read.Legs));
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-32")]
    public void Every_option_of_the_group_giving_the_file_names_it_but_ours() // [EDGE-made-on-always-32]
    {
        var piece = new SizeSetRefit.Piece(PieceLegs, "_dwn", "Size", [("Small", "a/l.mdl"), ("Gold", "b/l.mdl")], "Legs", "Legs", "0201");
        PenumbraModMeta.Redirect[] redirects =
        [
            new(PieceLegs, "a/l.mdl", "Size / Small"), new(PieceLegs, "b/l.mdl", "Size / Gold"),
            new(PieceLegs, "A\\l.mdl", "Size / Large"), new(PieceLegs, "a/l.mdl", "Size / Rue M"),
            new(MenLegs, "a/l.mdl", "Size / Men"), new(PieceLegs, "a/l.mdl", "Color / Red"), new(PieceLegs, "a/l.mdl", ""),
        ];
        var ours = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Rue M" };
        Assert.Equal(["Small", "Large"], SizeSetRefit.NamesGiving(redirects, piece, ours, "a/l.mdl"));
        Assert.Equal(["Gold"], SizeSetRefit.NamesGiving(redirects, piece, ours, "b/l.mdl"));
        Assert.Empty(SizeSetRefit.NamesGiving(redirects, piece with { Group = null }, ours, "a/l.mdl"));
    }

    [Fact]
    [Trait("Plan", "AC-made-on-always-10")]
    [Trait("Plan", "EDGE-made-on-always-28")]
    public void A_womens_model_standing_for_several_mens_sizes_goes_by_all_their_names() // [AC-made-on-always-10] [EDGE-made-on-always-28]
    {
        var mens = new SizeSetRefit.Piece(MenLegs, "_dwn", "Size", [("Small", "s.mdl"), ("Large", "l.mdl")], "Legs", "Legs", "0101");
        var hers = mens with { GamePath = PieceLegs, Race = "0201", Options = [("Small", "w.mdl"), ("Large", "w.mdl")] };
        PenumbraModMeta.Redirect[] redirects =
        [
            new(MenLegs, "s.mdl", "Size / Small"), new(MenLegs, "l.mdl", "Size / Large"), new(MenLegs, "own.mdl", "Size / Medium"),
            new(PieceLegs, "w.mdl", ""),
        ];
        var twins = new Dictionary<string, string> { [RefitCore.Normal("s.mdl")] = "w.mdl", [RefitCore.Normal("l.mdl")] = "w.mdl" };
        var names = SizeSetRefit.TwinNames(redirects, mens, hers, twins, new HashSet<string>(), "w.mdl");
        Assert.Equal(["Small", "Large"], names.Order(StringComparer.Ordinal).Reverse());
        // So neither name counts where its skin is unclear: the size chosen does, as for a women's piece of its own. (With
        // no skin at all it never gets this far: it is placed by its first option's name, as before.)
        Is("M", By.Chosen, Forced([.. names], "M", Unclear("L")));
        // And the crossing reads its sources by those names.
        Assert.Contains("file => TwinNames(redirects, piece, womens, twinOfFile, OurNames(root, piece.Group), file)",
                        SourceText.Read("Proteus/Services/SizeSet/SizeSetRefit.MadeOnCross.cs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-28")]
    public void The_sizes_offered_for_a_mens_piece_with_a_womens_model_are_the_womens() // [EDGE-made-on-always-28]
    {
        var mens = new SizeSetRefit.Piece(MenLegs, "_dwn", "Size", [("Gold", "m.mdl")], "Legs", "Legs", "0101");
        var hers = mens with { GamePath = PieceLegs, Race = "0201", Options = [("Gold", "w.mdl")] };
        Assert.Equal(["S", "M", "L"], SizeSetRefit.MadeOnSizes(new("Bibo+", "Bibo+", Bibo), SizeSetRefit.Basis([mens, hers])));
    }

    [Fact]
    [Trait("Plan", "AC-made-on-always-5")]
    [Trait("Plan", "EDGE-made-on-always-7")]
    public void Only_a_guess_is_called_one() // [AC-made-on-always-5] [EDGE-made-on-always-7]
    {
        string Said(By by) => SizeSetRefit.ForcedWarning(by, "Legs", "Gold", "Bibo+", "Medium");
        Assert.Contains("best guess", Said(By.Guess));
        Assert.DoesNotContain("guess", Said(By.Name));
        Assert.Equal(Said(By.Name), Said(By.Chosen));
        Assert.EndsWith("so Medium was used.", Said(By.Chosen));
        Assert.DoesNotContain("guess", Strings.SizeSet.MadeOnForcedOwnFmt);
    }

    // ── whole runs ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A strip of 200 points, 1 cm apart, <paramref name="z"/> metres out, its last 60 at <paramref name="end"/>.</summary>
    private static byte[] Strip(float z, string material, float? end = null)
    {
        var p = Enumerable.Range(0, 200).Select(i => new Vector3(i / 2 * 0.01f, i % 2 * 0.01f, i < 140 ? z : end ?? z)).ToArray();
        return SyntheticModel.BuildSurface([], new SyntheticModel.SurfaceMesh(
            material, p, p.Select(_ => Vector3.UnitZ).ToArray(), p.Select(v => new Vector2(v.X, v.Y)).ToArray(),
            new (string, float)[]?[p.Length],
            [(0u, Enumerable.Range(0, p.Length - 2).SelectMany(i => new[] { i, i + 1, i + 2 }).ToArray())]));
    }

    /// <summary>Bibo+, its S, M and L 20 cm apart, chests and legs alike.</summary>
    private BodyModIndex.Entry Body()
    {
        string root = Path.Combine(dir, "Bibo+");
        var catalog = Catalog(root, BiboChest, BiboLegs);
        bool Of(BodyOption o, string size) => o.Rel == Rel(BiboLegs, size) || o.Rel == Rel(BiboChest, size);
        foreach (var o in catalog.Options)
        {
            string file = Path.Combine(root, o.Rel.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, Strip(Of(o, "S") ? 0f : Of(o, "M") ? 0.2f : 0.4f, "/mt_c0201b0001_bibo.mtrl"));
        }
        return new("Bibo+", "Bibo+", catalog);
    }

    /// <summary>What a run over a mod of these options' legs logs, Made on Bibo+; nothing to size them for is installed.</summary>
    private List<string> Run(string? chosen, params (string Option, string File, byte[] Model)[] options) => Run(chosen, null, options);

    /// <param name="chest">A chest every option gives too, whose legs then follow it; null for none.</param>
    private List<string> Run(string? chosen, byte[]? chest, (string Option, string File, byte[] Model)[] options)
        => Lines(PieceLegs, chosen, null, chest, options).Where(l => l.Contains("put there", StringComparison.Ordinal)).ToList();

    private List<string> Lines(string path, string? chosen, string? legsFrom, byte[]? chest,
                               (string Option, string File, byte[] Model)[] options)
    {
        string root = Path.Combine(dir, "mod");
        Directory.CreateDirectory(root);
        foreach (var o in options) File.WriteAllBytes(Path.Combine(root, o.File), o.Model);
        if (chest != null) File.WriteAllBytes(Path.Combine(root, "chest.mdl"), chest);
        string also = chest == null ? "" : $", \"{PieceLegs.Replace("_dwn", "_top")}\": \"chest.mdl\"";
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile),
            "{ \"FileVersion\": 4, \"Name\": \"Jeans\", \"DefaultData\": { \"Files\": {}, \"FileSwaps\": {}, \"Manipulations\": [] },"
          + " \"Groups\": [ { \"Name\": \"Size\", \"Type\": \"Single\", \"Priority\": 0, \"DefaultSettings\": 0, \"Options\": ["
          + string.Join(",", options.Select(o => $" {{ \"Name\": \"{o.Option}\", \"Files\": {{ \"{path}\": \"{o.File}\"{also} }} }}")) + " ] } ] }");
        var plugin = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
        SizeSetRefit.Run(new SizeSetRefit.Request(root, ["rue"], false, false, [Body()], null, MadeOn: "Bibo+") { MadeOnSize = chosen, LegsFrom = legsFrom },
                         new SizeSetRefit.RunLog(), null, plugin, _ => { }, default);
        var lines = plugin.ReceivedCalls().SelectMany(c => c.GetArguments().OfType<object[]>().SelectMany(a => a).OfType<string>()).ToList();
        foreach (string line in lines) output.WriteLine(line);
        return lines;
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-34")]
    public void A_bare_chest_put_on_the_size_chosen_says_legs_from_was_not_applied() // [EDGE-made-on-always-34]
    {
        const string top = "chara/equipment/e0375/model/c0201e0375_top.mdl";
        string legs = Rel(BiboLegs, "L");
        List<string> Said(byte[] chest, string? legsFrom)
        {
            var lines = Lines(top, "M", legsFrom, null, [("Rue WC", "a.mdl", chest)]);
            Assert.Contains(Rel(BiboChest, "M"), Assert.Single(lines, l => l.Contains("put there by the size chosen as ", StringComparison.Ordinal)));
            return lines.Where(l => l.Contains("--legs-from not applied", StringComparison.Ordinal)).ToList();
        }
        byte[] bare = Strip(0.205f, "/mt_c0201e0375_top_a.mtrl");
        Assert.Contains(BiboChest.Sizes.Single(s => s.Name == "M").LegsRel!, Assert.Single(Said(bare, legs)));
        Assert.Empty(Said(bare, null));
        Assert.Empty(Said(NearM, legs));   // skin to read its hem by
    }

    // Most of it 5 mm off M, enough skin to read; its end 30 mm off, past what a size of the body may be.
    private static readonly byte[] NearM = Strip(0.205f, "/mt_c0201b0001_bibo.mtrl", 0.23f);

    [Fact]
    [Trait("Plan", "AC-made-on-always-9")]
    [Trait("Plan", "EDGE-made-on-always-32")]
    [Trait("Plan", "EDGE-made-on-always-33")]
    public void A_run_puts_an_unclear_file_by_its_names_the_size_chosen_or_the_nearest() // [AC-made-on-always-9] [EDGE-made-on-always-32] [EDGE-made-on-always-33]
    {
        void Put(string by, string size, List<string> lines)
        {
            string line = Assert.Single(lines);
            Assert.Contains($"put there {by} as ", line);
            Assert.Contains(Option(Rel(BiboLegs, size)).Label, line);
        }
        Put("by best guess", "M", Run(null, ("Gold", "a.mdl", NearM)));
        Put("by its name", "L", Run(null, ("Large", "a.mdl", NearM)));
        Put("by the size chosen", "S", Run("S", ("Gold", "a.mdl", NearM)));
        // One file under two sizes' names says neither.
        Put("by the size chosen", "S", Run("S", ("Medium", "a.mdl", NearM), ("Large", "a.mdl", NearM)));
        Put("by best guess", "M", Run(null, ("Small", "a.mdl", NearM), ("Large", "a.mdl", NearM)));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-6")]
    [Trait("Plan", "EDGE-made-on-always-32")]
    public void Legs_two_chest_sizes_share_are_put_once_on_the_legs_of_the_chest_size_chosen() // [EDGE-made-on-always-6] [EDGE-made-on-always-32]
    {
        byte[] onM = Strip(0.2f, "/mt_c0201b0001_bibo.mtrl");
        string line = Assert.Single(Run("S", onM, [("Small", "a.mdl", NearM), ("Large", "a.mdl", NearM)]));
        Assert.Contains("put there by the size chosen as ", line);
        Assert.Contains(BiboChest.Sizes.Single(s => s.Name == "S").LegsRel!, line);
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-22")]
    [Trait("Plan", "EDGE-made-on-always-27")]
    public void Nothing_is_put_anywhere_while_one_size_reads() // [EDGE-made-on-always-22] [EDGE-made-on-always-27]
    {
        // On M itself, whatever its name says and whatever size is chosen; and the unclear one beside it is left.
        byte[] onM = Strip(0.2f, "/mt_c0201b0001_bibo.mtrl");
        Assert.Empty(Run("S", ("Large", "a.mdl", onM)));
        Assert.Empty(Run("S", ("Gold", "a.mdl", onM), ("Large", "b.mdl", NearM)));
    }
}
