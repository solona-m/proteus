using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Neolithe XS across body mods: it has no legs of its own, but its chest is worn with the Small hips, so a top or dress
/// made on another body has its hem moved onto those (<see cref="SizeSetRefit.HemRel"/>) — "In the Club", made on Bibo+,
/// kept Bibo+'s hips at XS and Neolithe's came through it. Legs and shoes still have no XS. The rules, on the tables and
/// hand-written manifests; the real dress is in <see cref="SizeSetXsHemLocalTests"/>.
/// </summary>
public sealed class SizeSetXsHemTests : IDisposable
{
    private const string Small = "default legs - smallclothes/sfw small.mdl";
    private const string BiboSmall = "bottoms - small clothes/type a - small/chara/equipment/e0000/model/c0201e0000_dwn.mdl";
    private const string Top = "chara/equipment/e6000/model/c0201e6000_top.mdl";
    private const string Dwn = "chara/equipment/e6000/model/c0201e6000_dwn.mdl";
    private const string MenDwn = "chara/equipment/e6000/model/c0101e6000_dwn.mdl";

    private const string OnlyM = "M only:";

    private readonly List<string> made = [];

    public void Dispose()
    {
        foreach (string root in made)
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
    }

    private static SupportedBodies.Body Neolithe => SupportedBodies.Of("neolithe", "_top", false)!;
    private static SupportedBodies.Size Xs => Neolithe.Sizes.Single(s => s.Name == "XS");

    private static BodyOption Option(string rel)
        => new("Size", "", Path.GetFileNameWithoutExtension(rel), rel,
               rel.Contains("legs", StringComparison.OrdinalIgnoreCase) || rel.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase)
                   ? "chara/equipment/e0000/model/c0201e0000_dwn.mdl" : "chara/equipment/e0000/model/c0201e0000_top.mdl",
               rel.Contains("legs", StringComparison.OrdinalIgnoreCase) || rel.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase)
                   ? "_dwn" : "_top");

    /// <summary>A mod with one single-choice group per entry, each giving its paths in options S and M — or, a path marked
    /// "M only", in M alone.</summary>
    private string Mod(params (string Group, string[] Paths)[] groups)
    {
        string root = Path.Combine(Path.GetTempPath(), "proteus-xs-hem-" + Guid.NewGuid().ToString("N"));
        made.Add(root);
        Directory.CreateDirectory(root);
        string Files(string group, string option, string[] paths)
            => string.Join(", ", paths.Select((p, i) => (Path: p, Index: i)).Where(p => option == "M" || !p.Path.StartsWith(OnlyM))
                                      .Select(p => $"\"{p.Path.Replace(OnlyM, "")}\": \"{group}{option}\\\\{p.Index}.mdl\""));
        string json = string.Join(", ", groups.Select(g =>
            $"{{ \"Version\": 0, \"Name\": \"{g.Group}\", \"Type\": \"Single\", \"Priority\": 0, \"DefaultSettings\": 0, \"Options\": ["
            + string.Join(", ", new[] { "S", "M" }.Select(o => $"{{ \"Name\": \"{o}\", \"Files\": {{ {Files(g.Group, o, g.Paths)} }} }}"))
            + "] }"));
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile),
            "{ \"FileVersion\": 4, \"Name\": \"Outfit\", \"DefaultData\": { \"Files\": {}, \"FileSwaps\": {}, \"Manipulations\": [] }, "
            + $"\"Groups\": [ {json} ] }}");
        return root;
    }

    [Fact]
    [Trait("Plan", "AC-xs-hem-small-hips-1")]
    [Trait("Plan", "EDGE-xs-hem-small-hips-6")]
    [Trait("Plan", "EDGE-xs-hem-small-hips-12")]
    public void Xs_hem_goes_to_the_small_legs_across_bodies() // [AC-xs-hem-small-hips-1] [EDGE-xs-hem-small-hips-6] [EDGE-xs-hem-small-hips-12]
    {
        // Whatever legs the hem was read on: a name with no size in it, and another Neolithe copy's own Small, included.
        foreach (string source in new[] { BiboSmall, BiboSmall.Replace("small/chara", "large/chara"),
                                          "files/common/13/c0201e0000_dwn.mdl", Small })
            Assert.Equal(Small, SizeSetRefit.HemRel(across: true, Xs, source, legsFollow: false));
        // The very legs Neolithe S goes onto.
        Assert.Equal(Neolithe.Sizes.Single(s => s.Name == "S").LegsRel, Xs.HemLegsRel);
    }

    [Fact]
    [Trait("Plan", "AC-xs-hem-small-hips-1")]
    [Trait("Plan", "AC-xs-hem-small-hips-4")]
    public void The_run_asks_the_rule_and_the_outfit() // [AC-xs-hem-small-hips-1] [AC-xs-hem-small-hips-4]
    {
        const string file = "Proteus/Services/SizeSet/SizeSetRefit.cs";
        string piece = SourceText.Method(file, "private static int RunPiece(");
        Assert.Contains("HemRel(across, size, sourceLegs.Rel, legsFollow)", piece);
        Assert.DoesNotContain("across ? size.LegsRel : SupportedBodies.FamilyLegs(sourceLegs.Rel", piece);
        // Asked of the option the size is cut from, whose files it carries.
        Assert.Contains("LegsFollow(piece, option, sourceOption, pieces, redirects)", piece);
    }

    [Fact]
    [Trait("Plan", "AC-xs-hem-small-hips-2")]
    public void A_made_on_jacket_xs_rides_onto_the_small_legs() // [AC-xs-hem-small-hips-2]
    {
        var own = new SizeSetRefit.TrustedSize("bibo", "S", Option("bibo/s/c0201e0000_top.mdl"), Option(BiboSmall));
        Assert.Equal((BiboSmall, Small), SizeSetRefit.JacketHips(own, Xs, across: true));
        // Legs unknown: still left as they are.
        Assert.Null(SizeSetRefit.JacketHips(own with { Legs = null }, Xs, across: true));
    }

    [Fact]
    [Trait("Plan", "AC-xs-hem-small-hips-3")]
    [Trait("Plan", "EDGE-xs-hem-small-hips-8")]
    public void Every_other_size_keeps_its_hem_target() // [AC-xs-hem-small-hips-3] [EDGE-xs-hem-small-hips-8]
    {
        int seen = 0;
        foreach (var body in SupportedBodies.Tables)
            foreach (var size in body.Sizes)
            {
                if (body.Key == "neolithe" && body.Slot == "_top" && size.Name == "XS") continue;
                Assert.Null(size.HemLegsRel);
                foreach (bool legsFollow in new[] { false, true })
                    foreach (string source in new[] { BiboSmall, Small })
                    {
                        Assert.Equal(size.LegsRel, SizeSetRefit.HemRel(true, size, source, legsFollow));
                        Assert.Equal(SupportedBodies.FamilyLegs(source, size.Name), SizeSetRefit.HemRel(false, size, source, legsFollow));
                    }
                seen++;
            }
        Assert.True(seen > 30, $"only {seen} sizes checked");
    }

    [Fact]
    [Trait("Plan", "AC-xs-hem-small-hips-4")]
    [Trait("Plan", "EDGE-xs-hem-small-hips-9")]
    public void Legs_in_the_same_group_hold_the_hem() // [AC-xs-hem-small-hips-4] [EDGE-xs-hem-small-hips-9]
    {
        Assert.True(Follow(Mod(("Size", [Top, Dwn]))));
        Assert.False(Follow(Mod(("Size", [Top]))));
        // Legs switched apart are not dressed by the chest's option, and a man's legs are not hers.
        Assert.False(Follow(Mod(("Size", [Top]), ("Legs", [Dwn]))));
        Assert.False(Follow(Mod(("Size", [Top, MenDwn]))));

        Assert.Null(SizeSetRefit.HemRel(across: true, Xs, BiboSmall, legsFollow: true));
    }

    /// <summary>Whether the mod's top, cut from <paramref name="from"/> and saved as <paramref name="option"/>, is worn
    /// with legs of its own.</summary>
    private static bool Follow(string root, string? from = "S", string option = "Neolithe XS")
    {
        var pieces = SizeSetRefit.PiecesOf(root);
        return SizeSetRefit.LegsFollow(pieces.Single(p => p.Slot == "_top"), option, from, pieces,
                                       PenumbraModMeta.ReadAllRedirects(root));
    }

    [Fact]
    [Trait("Plan", "EDGE-xs-hem-small-hips-13")]
    public void Legs_only_another_option_gives_do_not_hold_the_hem() // [EDGE-xs-hem-small-hips-13]
    {
        string root = Mod(("Size", [Top, OnlyM + Dwn]));
        Assert.False(Follow(root, "S"));
        Assert.True(Follow(root, "M"));
        Assert.False(Follow(root, from: null));
    }

    [Fact]
    [Trait("Plan", "EDGE-xs-hem-small-hips-14")]
    public void A_remade_size_still_carrying_its_old_legs_holds_the_hem() // [EDGE-xs-hem-small-hips-14]
        // The size being made ("M" here stands for a Neolithe XS an earlier run cut) has legs its new source does not give.
        => Assert.True(Follow(Mod(("Size", [Top, OnlyM + Dwn])), from: "S", option: "M"));

    [Fact]
    [Trait("Plan", "EDGE-xs-hem-small-hips-15")]
    public void Default_legs_only_some_options_replace_hold_the_hem() // [EDGE-xs-hem-small-hips-15]
    {
        string root = Mod(("Size", [Top, OnlyM + Dwn]));
        string meta = Path.Combine(root, PenumbraModMeta.MetaFile);
        File.WriteAllText(meta, File.ReadAllText(meta).Replace("\"DefaultData\": { \"Files\": {}",
                                                               $"\"DefaultData\": {{ \"Files\": {{ \"{Dwn}\": \"default.mdl\" }}"));
        Assert.True(Follow(root, "S"));
    }

    [Fact]
    [Trait("Plan", "AC-xs-hem-small-hips-5")]
    public void Within_neolithe_xs_has_no_hem_target() // [AC-xs-hem-small-hips-5]
        => Assert.Null(SizeSetRefit.HemRel(across: false, Xs, Small, legsFollow: false));

    [Fact]
    [Trait("Plan", "AC-xs-hem-small-hips-6")]
    public void Xs_still_has_no_legs_of_its_own() // [AC-xs-hem-small-hips-6]
    {
        Assert.Null(Xs.LegsRel);
        Assert.Null(SizeSetRefit.TargetRel(followsChest: true, across: true, Xs, BiboSmall));
        Assert.Equal(["XS", "S", "M", "L"], Neolithe.Sizes.Select(s => s.Name));
        Assert.Equal(["S", "M", "L"], SupportedBodies.Of("neolithe", "_dwn", false)!.Sizes.Select(s => s.Name));
    }

    [Fact]
    [Trait("Plan", "EDGE-xs-hem-small-hips-5")]
    public void A_shoe_on_the_small_legs_is_still_S() // [EDGE-xs-hem-small-hips-5]
    {
        var small = Option(Small);
        var neo = new BodyModIndex.Entry("Neolithe [ALL IN ONE]", "Neolithe [ALL IN ONE]", new BodySizeCatalog("<body>",
            Neolithe.Sizes.SelectMany(s => new[] { s.Rel, s.LegsRel }).OfType<string>().Select(Option).ToList()));
        var ranking = new BodySizeMatch.Ranking(BodySizeMatch.Confidence.Exact, [new BodySizeMatch.Score(small, 0f, 0.002f)], FromCloth: true);
        var r = SizeSetRefit.PlaceEndOnMadeOn((small, 0.002f, ranking), "Small", neo, "0201", yas: false, followsChest: true,
                                              _ => (300, 0, 0.002f));
        Assert.Equal("S", r.Own!.Size);
    }

    [Fact]
    [Trait("Plan", "EDGE-xs-hem-small-hips-7")]
    public void An_unpaired_derived_size_has_no_hem_target() // [EDGE-xs-hem-small-hips-7]
        => Assert.Null(SizeSetRefit.HemRel(across: true, new SupportedBodies.Size("XS", "c/xs.mdl", null), BiboSmall, legsFollow: false));

    [Fact]
    [Trait("Plan", "EDGE-xs-hem-small-hips-11")]
    public void Family_sizes_keep_the_hem_legs() // [EDGE-xs-hem-small-hips-11]
    {
        var sizes = SupportedBodies.SizesFor(Neolithe, "almond chest - smallclothes/sfw almond s.mdl");
        var xs = sizes.Single(s => s.Name == "XS");
        Assert.Equal("almond chest - smallclothes/sfw almond xs.mdl", xs.Rel);
        Assert.Equal(Small, xs.HemLegsRel);
    }
}
