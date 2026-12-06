using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Confidence = Proteus.Services.BodySizeMatch.Confidence;
using Fit = Proteus.Services.SizeSetRefit.MadeOnFit;
using How = Proteus.Services.SizeSetRefit.EndMadeOnHow;

namespace Proteus.Tests;

/// <summary>
/// The CLI's --made-on-size placing a skinless women's shoe whose option names give no size — or that has no option
/// name at all, as solona.art's Falling — on the "Made on" body's legs (<c>SizeSetRefit.MadeOnEnds.cs</c>). The rules,
/// on hand-made catalogs; the real run on Falling is in <see cref="SizeSetFallingAlterLocalTests"/>.
/// </summary>
public class SizeSetEndsMadeOnSizeTests
{
    private const string Legs = "chara/equipment/e0000/model/c0201e0000_dwn.mdl";
    private const string Chest = "chara/equipment/e0000/model/c0201e0000_top.mdl";

    private static BodyOption Option(string rel)
        => new("Size", "", Path.GetFileName(Path.GetDirectoryName(rel.Replace('/', Path.DirectorySeparatorChar)) ?? rel) ?? rel, rel,
               rel.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase) ? Legs : Chest,
               rel.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase) ? "_dwn" : "_top");

    private static SupportedBodies.Body Table(string key, string slot) => SupportedBodies.Of(key, slot, false)!;

    private static readonly SupportedBodies.Body BiboLegs = Table("bibo", "_dwn");
    private static readonly SupportedBodies.Body BiboChest = Table("bibo", "_top");

    private static BodyModIndex.Entry Bibo(Func<string, bool>? keep = null)
    {
        var rels = new[] { BiboChest, BiboLegs }.SelectMany(t => t.Sizes).SelectMany(s => new[] { s.Rel, s.LegsRel })
                                                 .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
                                                 .Where(r => keep?.Invoke(r) ?? true);
        return new BodyModIndex.Entry("Bibo+", "Bibo+", new BodySizeCatalog("<body>", rels.Select(Option).ToList()));
    }

    private static BodyOption LegsOf(BodyModIndex.Entry body, string size)
        => SizeSetRefit.OptionByFile(body.Catalog.For("_dwn", "0201"), BiboLegs.Sizes.First(s => s.Name == size).Rel)!;

    private static (BodyOption, float, BodySizeMatch.Ranking) Cloth(BodyOption on, Confidence confidence)
        => (on, 0.002f, new BodySizeMatch.Ranking(confidence, [new BodySizeMatch.Score(on, 0f, 0.002f)], FromCloth: true));

    private static readonly Func<BodyOption, (int Near, int Inside, float Gap)?> Sits = _ => (300, 0, 0.002f);

    private static SizeSetRefit.EndMadeOnRead Place((BodyOption, float, BodySizeMatch.Ranking)? cloth, string? option,
                                                    BodyModIndex.Entry body, IReadOnlyList<string?> pieceOptions,
                                                    string? madeOnSize, bool followsChest = false)
        => SizeSetRefit.PlaceEndOnMadeOn(cloth, option, body, "0201", yas: false, followsChest, Sits, pieceOptions, madeOnSize);

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-1")]
    [Trait("Plan", "EDGE-refit-ends-accessories-7")]
    public void Given_size_places_an_option_less_skinless_shoe() // [AC-refit-ends-accessories-1] [EDGE-refit-ends-accessories-7]
    {
        var bibo = Bibo();
        var small = LegsOf(bibo, "S");
        var r = Place(null, null, bibo, [null], "S");
        Assert.Equal(How.Name, r.How);
        Assert.Equal(small, r.On);
        Assert.True(r.Own!.Given);
        Assert.Equal(("bibo", "S"), (r.Own.Key, r.Own.Size));
        Assert.Equal(Fit.Trusted, r.Fit);
        Assert.Contains("--made-on-size S", r.Why);

        // No option name: never the author's own by name — that size is left to SameFile, which runs first.
        Assert.Null(SizeSetRefit.TrustedOwn([(null, r.Own)], "bibo", small.Rel));
        Assert.True(AutoRefitDecisions.SameFile("Bibo+", r.On!, "Bibo+", small));
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-1")]
    [Trait("Plan", "EDGE-refit-ends-accessories-7")]
    public void Given_size_places_a_named_skinless_shoe_and_it_is_the_authors_own() // [AC-refit-ends-accessories-1] [EDGE-refit-ends-accessories-7]
    {
        var bibo = Bibo();
        var r = Place(null, "Everything", bibo, ["Everything"], "S");
        Assert.Equal(How.Name, r.How);
        Assert.True(r.Own!.Given);
        Assert.Equal("Everything", SizeSetRefit.TrustedOwn([("Everything", r.Own)], "bibo", LegsOf(bibo, "S").Rel));
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-1")]
    public void Check_in_game_names_the_flag_for_a_given_shoe() // [AC-refit-ends-accessories-1]
    {
        var bibo = Bibo();
        var given = Place(null, null, bibo, [null], "S");
        var warnings = SizeSetRefit.EndMadeOnWarnings("Shoes", null, given, "Bibo+");
        Assert.Contains(string.Format(Strings.SizeSet.MadeOnGivenFmt, "Shoes", "Bibo+", "S"), warnings);
        Assert.DoesNotContain(string.Format(Strings.SizeSet.MadeOnTrustedFmt, "Shoes", "Bibo+"), warnings);

        var byName = Place(null, "Small", bibo, ["Small"], null);
        Assert.Contains(string.Format(Strings.SizeSet.MadeOnTrustedFmt, "Shoes", "Bibo+"),
                        SizeSetRefit.EndMadeOnWarnings("Shoes", "Small", byName, "Bibo+"));
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-2")]
    [Trait("Plan", "EDGE-refit-ends-accessories-1")]
    public void A_size_in_any_option_name_keeps_the_given_size_out() // [AC-refit-ends-accessories-2] [EDGE-refit-ends-accessories-1]
    {
        var bibo = Bibo();
        var named = Place(null, "Small", bibo, ["Small", "Other"], "M");
        Assert.Equal(How.Name, named.How);
        Assert.Equal(LegsOf(bibo, "S"), named.On);
        Assert.False(named.Own!.Given);

        var other = Place(null, "Other", bibo, ["Small", "Other"], "M");
        Assert.Equal(How.None, other.How);
        Assert.Contains("an option name of the piece gives a size", other.Why);
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-2")]
    [Trait("Plan", "EDGE-refit-ends-accessories-2")]
    public void An_option_naming_another_body_is_never_placed() // [AC-refit-ends-accessories-2] [EDGE-refit-ends-accessories-2]
    {
        var r = Place(null, "Rue", Bibo(), ["Rue"], "S");
        Assert.Equal(How.None, r.How);
        Assert.Null(r.On);
        Assert.Contains("names another body", r.Why);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-3")]
    public void A_given_size_the_table_or_body_lacks_places_nothing() // [EDGE-refit-ends-accessories-3]
    {
        var notInTable = Place(null, null, Bibo(), [null], "WC");
        Assert.Equal(How.None, notInTable.How);
        Assert.Contains("nor does --made-on-size", notInTable.Why);

        string smallLegs = BiboLegs.Sizes.First(s => s.Name == "S").Rel;
        var lacking = Place(null, null, Bibo(r => !string.Equals(r, smallLegs, StringComparison.OrdinalIgnoreCase)), [null], "S");
        Assert.Equal(How.None, lacking.How);
        Assert.Contains("the body lacks", lacking.Why);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-4")]
    public void A_follower_shoe_takes_the_legs_of_the_given_chest_size() // [EDGE-refit-ends-accessories-4]
    {
        var bibo = Bibo();
        var r = Place(null, null, bibo, [null], "S", followsChest: true);
        Assert.Equal(How.Name, r.How);
        string legs = BiboChest.Sizes.First(s => s.Name == "S").LegsRel!;
        Assert.Equal(RefitCore.Normal(legs), RefitCore.Normal(r.On!.Rel));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-5")]
    public void Clear_cloth_wins_over_a_given_size() // [EDGE-refit-ends-accessories-5]
    {
        var bibo = Bibo();
        var medium = LegsOf(bibo, "M");
        var r = Place(Cloth(medium, Confidence.Likely), null, bibo, [null], "S");
        Assert.Equal(How.Cloth, r.How);
        Assert.Equal(medium, r.On);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-6")]
    public void Given_placings_alone_are_no_collision() // [EDGE-refit-ends-accessories-6]
    {
        var bibo = Bibo();
        var small = LegsOf(bibo, "S");
        var table = SupportedBodies.MadeOnTable(bibo, "_dwn", "0201", false);
        BodyOption? Given(string? option)
            => SizeSetRefit.EndByName(option, [null, null], "S", table, bibo.Catalog, "0201", false).Trusted?.On;

        Assert.Equal(small, Given(null));
        Assert.False(SizeSetRefit.ClothCollides([(null, null, Given(null)), ("b", null, Given(null))], out _));
        Assert.True(SizeSetRefit.ClothCollides([(null, small, Given(null)), ("b", null, Given(null))], out string why));
        Assert.Contains("every size taken by its name", why);
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-3")]
    [Trait("Plan", "EDGE-refit-ends-accessories-8")]
    public void Without_a_given_size_shoes_place_as_before() // [AC-refit-ends-accessories-3] [EDGE-refit-ends-accessories-8]
    {
        var bibo = Bibo();
        var medium = LegsOf(bibo, "M");
        foreach (var (cloth, option) in new (( BodyOption, float, BodySizeMatch.Ranking)?, string?)[]
                 {
                     (Cloth(medium, Confidence.Likely), "Small"), (null, "Small"), (null, "Large"), (null, "Rue Small"),
                     (null, "Wild Rose"), (null, null),
                 })
        {
            var before = SizeSetRefit.PlaceEndOnMadeOn(cloth, option, bibo, "0201", false, false, Sits);
            var withNull = Place(cloth, option, bibo, [option], null);
            Assert.Equal(before, withNull);
        }

        // Gloves never take "Made on", given size or not (decision A).
        var request = new SizeSetRefit.Request("mod", ["bibo"], true, false, [bibo], MadeOn: "Bibo+");
        Assert.Null(SizeSetRefit.EndMadeOnBody(request, "_glv", "0201", KeepEnds.Route.NoSkin));
        Assert.Null(SizeSetRefit.EndMadeOnBody(request with { MadeOnSize = "S" }, "_glv", "0201", KeepEnds.Route.NoSkin));
        Assert.NotNull(SizeSetRefit.EndMadeOnBody(request with { MadeOnSize = "S" }, "_sho", "0201", KeepEnds.Route.NoSkin));
    }
}
