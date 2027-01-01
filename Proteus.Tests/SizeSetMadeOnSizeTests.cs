extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Fit = Proteus.Services.SizeSetRefit.MadeOnFit;

namespace Proteus.Tests;

/// <summary>
/// --made-on-size: the size of the "Made on" body a skinless chest or legs piece was made on, given on the CLI for a piece
/// whose option names give none (<see cref="SizeSetRefit.TrustOnOrGiven"/>). The rules, on hand-made catalogs; the real
/// run on Belts and Bullets is in <see cref="SizeSetMadeOnSizeLocalTests"/>.
/// </summary>
public class SizeSetMadeOnSizeTests
{
    private const string Legs = "chara/equipment/e0000/model/c0201e0000_dwn.mdl";
    private const string Chest = "chara/equipment/e0000/model/c0201e0000_top.mdl";

    private static BodyOption Option(string rel)
        => new("Size", "", Path.GetFileName(Path.GetDirectoryName(rel.Replace('/', Path.DirectorySeparatorChar)) ?? rel) ?? rel, rel,
               rel.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase) ? Legs : Chest,
               rel.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase) ? "_dwn" : "_top");

    private static SupportedBodies.Body Table(string key, string slot, bool yas = false)
        => SupportedBodies.Of(key, slot, yas) ?? throw new InvalidOperationException($"no {key} {slot} table");

    private static BodySizeCatalog Catalog(params SupportedBodies.Body[] tables)
        => new("<body>", tables.SelectMany(t => t.Sizes).SelectMany(s => new[] { s.Rel, s.LegsRel }).OfType<string>()
                               .Distinct(StringComparer.OrdinalIgnoreCase).Select(Option).ToList());

    private static BodyModIndex.Entry Entry(string name, BodySizeCatalog catalog) => new(name, name, catalog);

    private static readonly SupportedBodies.Body BiboLegs = Table("bibo", "_dwn");
    private static readonly BodySizeCatalog Bibo = Catalog(Table("bibo", "_top"), BiboLegs);

    private static (SizeSetRefit.TrustedSize? Trusted, Fit Fit, string Why) Given(string? option, string?[] pieceOptions,
                                                                                    string? size, SupportedBodies.Body? table = null,
                                                                                    BodySizeCatalog? catalog = null,
                                                                                    string slot = "_dwn", bool followsChest = false)
        => SizeSetRefit.TrustOnOrGiven(option, pieceOptions, size, table ?? BiboLegs, catalog ?? Bibo, slot, "0201", followsChest);

    // ── placing ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-refit-made-on-size-1")]
    [Trait("Plan", "EDGE-refit-made-on-size-1")]
    [Trait("Plan", "EDGE-refit-made-on-size-2")]
    public void Given_size_places_an_unnamed_skinless_piece() // [AC-refit-made-on-size-1] [EDGE-refit-made-on-size-1] [EDGE-refit-made-on-size-2]
    {
        foreach (string? option in new[] { null, "Default", "Plain" })
        {
            var (trusted, fit, _) = Given(option, [option], "S");
            Assert.Equal(Fit.Trusted, fit);
            Assert.NotNull(trusted);
            Assert.True(trusted!.Given);
            Assert.Equal("S", trusted.Size);
            Assert.Contains("type a - small", trusted.On.Rel);
        }
        // "Bibo S" and "small" name the same size.
        Assert.Equal("S", Given(null, [null], "Bibo S").Trusted?.Size);
        Assert.Equal("S", Given(null, [null], "small").Trusted?.Size);
    }

    [Fact]
    [Trait("Plan", "AC-refit-made-on-size-2")]
    [Trait("Plan", "EDGE-refit-made-on-size-3")]
    [Trait("Plan", "EDGE-refit-made-on-size-4")]
    [Trait("Plan", "EDGE-refit-made-on-size-5")]
    public void Names_always_win_over_the_given_size() // [AC-refit-made-on-size-2] [EDGE-refit-made-on-size-3] [EDGE-refit-made-on-size-4] [EDGE-refit-made-on-size-5]
    {
        // Its own name places it: the given size is not used.
        var small = Given("Small", ["Small"], "L").Trusted!;
        Assert.Equal("S", small.Size);
        Assert.False(small.Given);

        // Another option of the piece gives a size: not used for any option of it.
        Assert.Equal(Fit.NoMatch, Given("Default", ["Default", "Medium"], "S").Fit);

        // Any size word at all, even one the body lacks, or another body's size name.
        foreach (string name in new[] { "XLarge", "XXL", "2XL", "Size 1", "S/M", "Small-Medium", "WC", "Coconut" })
        {
            var (trusted, fit, why) = Given(name, [name], "S");
            Assert.True(trusted == null, $"{name} was placed by the given size");
            Assert.Equal(Fit.NoMatch, fit);
            Assert.Contains("--made-on-size S", why);
        }

        // A name of another body.
        var rue = Given("Rue Small", ["Rue Small"], "S");
        Assert.Null(rue.Trusted);
        Assert.Contains("names another body", rue.Why);
        // Another body with no size word in it: still never the given size, and it isn't even tried.
        var rueAlone = Given("Rue", ["Rue"], "S");
        Assert.Null(rueAlone.Trusted);
        Assert.Contains("names another body", rueAlone.Why);
        Assert.DoesNotContain("--made-on-size", rueAlone.Why);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-made-on-size-6")]
    public void A_given_size_the_body_lacks_the_file_of_is_not_placed() // [EDGE-refit-made-on-size-6]
    {
        string small = BiboLegs.Sizes.First(s => s.Name == "S").Rel;
        var withoutSmall = new BodySizeCatalog("<body>", Bibo.Options.Where(o => o.Rel != small).ToList());
        var (trusted, _, why) = Given(null, [null], "S", catalog: withoutSmall);
        Assert.Null(trusted);
        Assert.Contains("nor does --made-on-size S: the body lacks", why);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-made-on-size-4")]
    public void AnySizeWord_counts_every_size_word() // [EDGE-refit-made-on-size-4]
    {
        foreach (string name in new[]
                 {
                     "XL", "XXL", "XXS", "XX-Large", "2XL", "3XS", "Size 1", "S/M", "Small-Medium", "Small", "s", "Bibo+ Small",
                     "WC", "sc", "Coconut", "Medium",
                 })
            Assert.True(SupportedBodies.AnySizeWord(name), $"{name} gives a size");
        foreach (string? name in new[] { "Default", "Type A", "Women's", "Plain", "Petite", "", null })
            Assert.False(SupportedBodies.AnySizeWord(name), $"{name ?? "null"} gives no size");

        Assert.True(SizeSetRefit.GivesSize("WC", BiboLegs));
        Assert.True(SizeSetRefit.GivesSize("WC", Table("rue", "_dwn")));
        Assert.False(SizeSetRefit.GivesSize("Default", BiboLegs));

        Assert.Equal(new[] { "Coconut", "L", "Large", "M", "Medium", "S", "SC", "WC", "XS" },
                     SupportedBodies.AllSizeNames.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    [Trait("Plan", "AC-refit-made-on-size-2")]
    [Trait("Plan", "EDGE-refit-made-on-size-18")]
    public void Without_a_given_size_it_is_TrustOn() // [AC-refit-made-on-size-2] [EDGE-refit-made-on-size-18]
    {
        var rueLegs = Table("rue", "_dwn");
        var rue = Catalog(Table("rue", "_top"), rueLegs);
        var cases = new (SupportedBodies.Body? Table, BodySizeCatalog Catalog, string Slot, bool Follows)[]
        {
            (BiboLegs, Bibo, "_dwn", false), (Table("bibo", "_top"), Bibo, "_top", false), (Table("bibo", "_top"), Bibo, "_dwn", true),
            (rueLegs, rue, "_dwn", false), (null, Bibo, "_dwn", false), (Table("rosaline", "_dwn"), Bibo, "_dwn", false),
        };
        foreach (var (table, catalog, slot, follows) in cases)
            foreach (string? option in new[] { null, "Default", "Small", "Medium", "WC", "Rue Small", "XXL" })
                Assert.Equal(SizeSetRefit.TrustOn(option, table, catalog, slot, "0201", follows),
                             SizeSetRefit.TrustOnOrGiven(option, [option], null, table, catalog, slot, "0201", follows));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-made-on-size-6")]
    public void A_given_size_the_piece_table_lacks_is_not_placed() // [EDGE-refit-made-on-size-6]
    {
        var rueLegs = Table("rue", "_dwn");
        var (trusted, fit, why) = Given(null, [null], "S", rueLegs, Catalog(Table("rue", "_top"), rueLegs));
        Assert.Null(trusted);
        Assert.Equal(Fit.NoMatch, fit);
        Assert.Contains("--made-on-size S", why);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-made-on-size-7")]
    public void A_follower_takes_the_legs_of_the_given_chest_size() // [EDGE-refit-made-on-size-7]
    {
        var rueChest = Table("rue", "_top");
        var rue = Catalog(rueChest, Table("rue", "_dwn"));
        var rueLegs = Given(null, [null], "M", rueChest, rue, "_dwn", followsChest: true).Trusted!;
        Assert.True(rueLegs.Given);
        Assert.Contains("watermelon crushers - a", rueLegs.On.Rel);

        var biboLegs = Given(null, [null], "L", Table("bibo", "_top"), Bibo, "_dwn", followsChest: true).Trusted!;
        Assert.Contains("type a - large", biboLegs.On.Rel);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-8")]
    [Trait("Plan", "EDGE-refit-made-on-size-17")]
    public void TrustOnOrGiven_never_searches_a_shoe_or_glove_slot() // [EDGE-refit-ends-accessories-8] [EDGE-refit-made-on-size-17]
    {
        // Exactly TrustOn: the given size is never even tried on a shoe or glove slot (a catalog holding shoes would
        // otherwise be searched). A skinless shoe takes it on the slot it is placed on, the legs (EndByName).
        foreach (string slot in new[] { "_sho", "_glv" })
        {
            var given = Given(null, [null], "S", slot: slot);
            Assert.Equal(SizeSetRefit.TrustOn(null, BiboLegs, Bibo, slot, "0201", false), given);
            Assert.DoesNotContain("--made-on-size", given.Why);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-made-on-size-13")]
    public void No_named_sizes_stays_NoTable() // [EDGE-refit-made-on-size-13]
    {
        Assert.Equal(Fit.NoTable, SizeSetRefit.TrustOnOrGiven(null, [null], "S", null, Bibo, "_dwn", "0201", false).Fit);
        Assert.Equal(Fit.NoTable, Given(null, [null], "S", Table("rosaline", "_dwn")).Fit);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-made-on-size-10")]
    [Trait("Plan", "EDGE-refit-made-on-size-15")]
    public void Given_placings_are_variants_and_replace_alike() // [EDGE-refit-made-on-size-10] [EDGE-refit-made-on-size-15]
    {
        string?[] options = ["Default", "Alt"];
        var first = Given("Default", options, "S").Trusted!;
        var second = Given("Alt", options, "S").Trusted!;
        Assert.Equal(first.On, second.On);
        // Placed again — the men's pass reads again, with caches of its own — it comes to the very same size.
        Assert.Equal(first, Given("Default", options, "S").Trusted);
        Assert.True(SizeSetRefit.ByName(new(null, true, Fit.Trusted, first)));

        const string Pants = "chara/equipment/e6116/model/c0201e6116_dwn.mdl";
        var piece = new SizeSetRefit.Piece(Pants, "_dwn", "Pants", [("Default", "d.mdl"), ("Alt", "a.mdl")], "Pants",
                                           "Pants — Legs", "0201");
        SizeSetRefit.SourceReading R(SizeSetRefit.TrustedSize t)
            => new(new AutoRefitDecisions.Pick("Bibo+", t.On, BodySizeMatch.Confidence.NoBodyMesh, false), true, Fit.Trusted, t);
        var auto = new Dictionary<string, AutoRefitDecisions.Pick?>
        {
            [SizeSetRefit.ReadingKey("d.mdl", "_dwn", "0201", "Bibo+")] = null,
            [SizeSetRefit.ReadingKey("a.mdl", "_dwn", "0201", "Bibo+")] = null,
        };
        var madeOn = new Dictionary<string, SizeSetRefit.SourceReading>
        {
            [SizeSetRefit.ReadingKey("a.mdl", "_dwn", "0201", "Bibo+", "Bibo+")] = R(second),
        };
        Assert.Equal(["Alt"], SizeSetRefit.OtherVariants(piece, "d.mdl", R(first).Pick!, "Bibo+", auto, madeOn, "Bibo+"));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-made-on-size-16")]
    public void A_given_size_is_never_remade() // [EDGE-refit-made-on-size-16]
    {
        var givenS = Given(null, [null], "S").Trusted!;
        BodyOption S(string size) => Option(BiboLegs.Sizes.First(s => s.Name == size).Rel);
        // A null option (default data, as Belts and Bullets ships): its own size is the one it was made on.
        Assert.Equal(SizeSetRefit.MadeOnIt, SizeSetRefit.Ineligible("Bibo+", givenS.On, false, "Bibo+", S("S")));
        Assert.Null(SizeSetRefit.Ineligible("Bibo+", givenS.On, false, "Bibo+", S("M")));
        // A named option placed by the given size is the author's own; a null one is not — it is caught above.
        string rel = BiboLegs.Sizes.First(s => s.Name == "S").Rel;
        Assert.Equal("Default", SizeSetRefit.TrustedOwn([("Default", givenS)], "bibo", rel));
        Assert.Null(SizeSetRefit.TrustedOwn([(null, givenS)], "bibo", rel));
    }

    // ── checking the size given ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-refit-made-on-size-3")]
    [Trait("Plan", "EDGE-refit-made-on-size-11")]
    [Trait("Plan", "EDGE-refit-made-on-size-13")]
    public void MadeOnSize_validates_against_the_body() // [AC-refit-made-on-size-3] [EDGE-refit-made-on-size-11] [EDGE-refit-made-on-size-13]
    {
        var bibo = Entry("Bibo+", Bibo);
        Assert.Equal("S", SizeSetBatch.MadeOnSize("S", bibo, out _));
        Assert.Equal("small", SizeSetBatch.MadeOnSize("small", bibo, out _));
        Assert.Equal("Small", SizeSetBatch.MadeOnSize(" Small ", bibo, out _));
        Assert.Equal("Bibo S", SizeSetBatch.MadeOnSize("Bibo S", bibo, out _));
        foreach (string bad in new[] { "XL", "Rue S", "WC" })
        {
            Assert.Null(SizeSetBatch.MadeOnSize(bad, bibo, out var error));
            Assert.Contains("--made-on-size", error);
            Assert.Contains("Bibo+", error);
            Assert.Contains("S, M, L", error);
        }

        var rue = Entry("hs-Rue+", Catalog(Table("rue", "_top"), Table("rue", "_dwn")));
        Assert.Equal("WC", SizeSetBatch.MadeOnSize("WC", rue, out _));
        Assert.Equal("S", SizeSetBatch.MadeOnSize("S", rue, out _));

        // A folder holding no table's files. (Rosaline's legs alone are not one: a chest table that hems onto them is
        // found through them, as MadeOnTable finds it for placing.)
        var outfit = Entry("Outfit", new BodySizeCatalog("<body>", [Option("some/other/c0201e0000_dwn.mdl")]));
        Assert.Null(SizeSetBatch.MadeOnSize("S", outfit, out var none));
        Assert.Contains("no named sizes", none);
        var tbse = Entry("The Body SE", Catalog(Table("tbse", "_top"), Table("tbse", "_dwn")));
        Assert.Null(SizeSetBatch.MadeOnSize("S", tbse, out var noTbse));
        Assert.Contains("no named sizes", noTbse);
    }

    [Fact]
    [Trait("Plan", "AC-refit-made-on-size-4")]
    [Trait("Plan", "EDGE-refit-made-on-size-14")]
    public void Cli_made_on_size_needs_made_on_and_a_value() // [AC-refit-made-on-size-4] [EDGE-refit-made-on-size-14]
    {
        string[] required = ["--size-set", @"C:\nowhere\mod", "--bodies", "rue", "--mods-root", @"C:\nowhere\mods",
                             "--game", @"C:\nowhere\sqpack", "--uvmaps", @"C:\nowhere\plugin"];
        var err = new StringWriter();
        Assert.Equal(2, RefitCli::Proteus.Refit.Program.Dispatch([.. required, "--made-on-size", "S"], TextWriter.Null, err));
        Assert.Contains("--made-on-size needs --made-on", err.ToString());

        var blank = new StringWriter();
        Assert.Equal(2, RefitCli::Proteus.Refit.Program.Dispatch([.. required, "--made-on", "Bibo+", "--made-on-size", "  "],
                                                                 TextWriter.Null, blank));
        Assert.Contains("--made-on-size needs a size", blank.ToString());
    }

    // ── what is said ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-refit-made-on-size-1")]
    public void Given_warning_says_the_size_was_chosen() // [AC-refit-made-on-size-1]
    {
        var byName = Given("Small", ["Small"], null).Trusted!;
        var given = Given(null, [null], "S").Trusted!;
        Assert.Equal(string.Format(Strings.SizeSet.MadeOnTrustedFmt, "Pants — Legs", "Bibo+"),
                     SizeSetRefit.TrustedWarning("Pants — Legs", "Bibo+", byName));
        string text = SizeSetRefit.TrustedWarning("Pants — Legs", "Bibo+", given);
        Assert.Equal(string.Format(Strings.SizeSet.MadeOnGivenFmt, "Pants — Legs", "Bibo+", "S"), text);
        Assert.Contains("the one chosen", text);   // in the Studio or on the command line: neither is named
        var log = new SizeSetRefit.RunLog();
        SizeSetRefit.AddWarningOnce(log, text);
        SizeSetRefit.AddWarningOnce(log, text);
        Assert.Single(log.Warnings, text);
    }

    [Fact]
    [Trait("Plan", "AC-refit-made-on-size-1")]
    [Trait("Plan", "EDGE-refit-made-on-size-18")]
    public void Report_carries_made_on_size() // [AC-refit-made-on-size-1] [EDGE-refit-made-on-size-18]
    {
        SizeSetBatch.Outcome Outcome(string? size)
            => new(["rue"], null, null, null, false, [], [], 1, 0, 0, "Bibo+", size);
        var with = SizeSetReport.Build("mod", 1, Outcome("S"), new SizeSetRefit.RunLog(), men: false, ends: true);
        Assert.Equal("S", (string?)with["madeOnSize"]);
        var without = SizeSetReport.Build("mod", 1, Outcome(null), new SizeSetRefit.RunLog(), men: false, ends: true);
        Assert.True(without.ContainsKey("madeOnSize"));
        Assert.Null(without["madeOnSize"]);
        Assert.Contains("\"madeOnSize\":null", SizeSetReport.ToText(without).Replace(" ", ""));
    }

    [Fact]
    [Trait("Plan", "AC-refit-made-on-size-5")]
    public void A_run_without_a_chosen_size_has_none() // [AC-refit-made-on-size-5]
    {
        var prepared = SizeSetLaunch.Prepare(new Dictionary<string, string>(), @"C:\mods", _ => null, @"C:\mods\Outfit", ["rue"],
                                             yas: true, remake: false, ends: false, piercings: false, keepHiddenSkin: false,
                                             madeOn: "Bibo+", "retired", _ => null, Substitute.For<IPluginLog>());
        Assert.Null(prepared.Request.MadeOnSize);
        Assert.Null(new SizeSetRefit.Request("mod", [], true, false, []).MadeOnSize);
    }

    [Fact]
    [Trait("Plan", "AC-refit-made-on-size-7")]
    [Trait("Plan", "AC-refit-ends-accessories-10")]
    public void Cli_usage_documents_made_on_size() // [AC-refit-made-on-size-7] [AC-refit-ends-accessories-10]
    {
        string usage = System.Text.RegularExpressions.Regex.Replace(RefitCli::Proteus.Refit.Program.Usage, @"\s+", " ");
        Assert.Contains("[--made-on-size <size>]", usage);
        // [AC-glove-jacket-made-on-8] Skinless shoes and glove-slot jackets take it now; plain gloves never do.
        Assert.Contains("a skinless shoe placed on that body's legs too; never for plain gloves", usage);
        Assert.DoesNotContain("never for shoes or gloves", usage);
    }

    [Fact]
    [Trait("Plan", "AC-refit-made-on-size-1")]
    public void Made_on_given_string_is_translated() // [AC-refit-made-on-size-1]
    {
        const string Key = "SizeSet.MadeOnGiven.Fmt";
        Dictionary<string, string> Messages(string lang)
        {
            using var stream = typeof(Plugin).Assembly.GetManifestResourceStream($"Proteus.Localization.{lang}.json");
            Assert.NotNull(stream);
            using var doc = JsonDocument.Parse(stream);
            return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetProperty("message").GetString()!);
        }
        static string Holes(string s) => string.Join(",", System.Text.RegularExpressions.Regex.Matches(s, @"\{\d\}")
                                                                   .Select(m => m.Value).Distinct().OrderBy(h => h));
        var en = Messages("en");
        Assert.Equal("{0},{1},{2}", Holes(en[Key]));
        Assert.DoesNotContain("--made-on-size", en[Key]);
        foreach (string lang in new[] { "de", "es", "fr", "ja", "ko", "ru", "zh" })
        {
            var other = Messages(lang);
            Assert.True(other.ContainsKey(Key), $"{lang}.json has no {Key}");
            Assert.NotEqual(en[Key], other[Key]);
            Assert.Equal(Holes(en[Key]), Holes(other[Key]));
            Assert.DoesNotContain("--made-on-size", other[Key]);
        }
    }
}
