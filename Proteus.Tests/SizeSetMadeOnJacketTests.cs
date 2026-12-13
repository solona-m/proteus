extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Codes = Proteus.Services.SizeSetRefit.Codes;
using Confidence = Proteus.Services.BodySizeMatch.Confidence;
using Fit = Proteus.Services.SizeSetRefit.MadeOnFit;
using How = Proteus.Services.SizeSetRefit.EndMadeOnHow;

namespace Proteus.Tests;

/// <summary>
/// A jacket modelled on the gloves slot, sized on the "Made on" body's chest sizes when nothing else places it
/// (<c>SizeSetRefit.MadeOnJacket.cs</c>): placed by its option name, else by --made-on-size, never by its own skin. The
/// rules, on hand-made catalogs; the real run on Cyberfluff 2077 Bomber Jacket is in
/// <see cref="SizeSetMadeOnJacketLocalTests"/>.
/// </summary>
public class SizeSetMadeOnJacketTests
{
    private const string Legs = "chara/equipment/e0000/model/c0201e0000_dwn.mdl";
    private const string Chest = "chara/equipment/e0000/model/c0201e0000_top.mdl";
    private const string Piece = "Hands — e6116";
    private const string Skin = "/mt_c0201b0001_bibo.mtrl";
    private const string Cloth = "/mt_c0201e6116_glv_a.mtrl";

    private static BodyOption Option(string rel)
        => new("Size", "", Path.GetFileName(Path.GetDirectoryName(rel.Replace('/', Path.DirectorySeparatorChar)) ?? rel) ?? rel, rel,
               rel.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase) ? Legs : Chest,
               rel.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase) ? "_dwn" : "_top");

    private static SupportedBodies.Body Table(string key, string slot, bool yas = false) => SupportedBodies.Of(key, slot, yas)!;

    private static BodySizeCatalog Catalog(IEnumerable<SupportedBodies.Body> tables, params string[] extra)
        => new("<body>", tables.SelectMany(t => t.Sizes).SelectMany(s => new[] { s.Rel, s.LegsRel }).OfType<string>()
                               .Concat(extra).Distinct(StringComparer.OrdinalIgnoreCase).Select(Option).ToList());

    private static BodyModIndex.Entry Entry(string name, BodySizeCatalog catalog) => new(name, name, catalog);

    private static readonly SupportedBodies.Body BiboChest = Table("bibo", "_top");
    private static readonly SupportedBodies.Body BiboLegs = Table("bibo", "_dwn");
    private static BodyModIndex.Entry Bibo() => Entry("Bibo+", Catalog([BiboChest, BiboLegs]));

    private static BodyOption ChestOf(BodyModIndex.Entry body, SupportedBodies.Body table, string size)
        => SizeSetRefit.OptionByFile(body.Catalog.For("_top", "0201"), table.Sizes.First(s => s.Name == size).Rel)!;

    private static SizeSetRefit.EndMadeOnRead Place(string? option, string? given, IReadOnlyList<string?>? options = null,
                                                    BodyModIndex.Entry? body = null, bool yas = false)
        => SizeSetRefit.PlaceJacketOnMadeOn(option, options ?? [option], given, body ?? Bibo(), "0201", yas);

    private static SizeSetRefit.Piece Glove(string slot = "_glv", bool followsChest = false, bool unpaired = false,
                                            string race = "0201")
        => new($"chara/equipment/e6116/model/c{race}e6116{slot}.mdl", slot, null, [(null, "glv.mdl")], Piece, "Body",
               race, FollowsChest: followsChest, Unpaired: unpaired);

    private static SizeSetRefit.Request Request(string? madeOn, params BodyModIndex.Entry[] bodies)
        => new("<mod>", ["bibo"], false, false, bodies, MadeOn: madeOn);

    // ── the gate ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A flat square <paramref name="half"/> m each way about (x0, 1) at depth <paramref name="z"/>.</summary>
    private static (float, float, float)[] Sheet(float half, float z, int n, float x0 = 0f)
    {
        var corners = new List<(float, float, float)>();
        float step = 2 * half / n;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                float x = x0 - half + i * step, y = 1f - half + j * step;
                corners.AddRange([(x, y, z), (x + step, y, z), (x, y + step, z)]);
                corners.AddRange([(x + step, y, z), (x + step, y + step, z), (x, y + step, z)]);
            }
        return corners.ToArray();
    }

    private static ModelParts Read(string material, (float, float, float)[] corners)
        => ModelPartReader.Read(SyntheticModel.Build([], new SyntheticModel.Mesh(material, new SyntheticModel.Sub(0, Corners: corners))))!;

    [Fact]
    [Trait("Plan", "AC-glove-jacket-made-on-1")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-6")]
    public void Cover_gate_takes_a_jacket_at_forty_percent() // [AC-glove-jacket-made-on-1] [EDGE-glove-jacket-made-on-6]
    {
        Assert.True(SizeSetRefit.CoversChest(0.40f));
        Assert.False(SizeSetRefit.CoversChest(0.399f));
        Assert.Equal(AccessoryCover.Alone, SizeSetRefit.JacketCoverAtLeast);

        // A jacket's cloth over most of a chest clears it; a cuff over one edge of it does not.
        var chest = Read(Skin, Sheet(0.15f, 0f, 20));
        Assert.True(SizeSetRefit.CoversChest(AccessoryCover.Share(Read(Cloth, Sheet(0.12f, 0.01f, 10)), chest)));
        Assert.False(SizeSetRefit.CoversChest(AccessoryCover.Share(Read(Cloth, Sheet(0.04f, 0.01f, 4, x0: 0.11f)), chest)));
    }

    [Fact]
    [Trait("Plan", "AC-glove-jacket-made-on-1")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-1")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-2")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-4")]
    public void Only_a_free_standing_glove_with_an_installed_made_on_chest_is_a_candidate() // [AC-glove-jacket-made-on-1] [EDGE-glove-jacket-made-on-1] [EDGE-glove-jacket-made-on-2] [EDGE-glove-jacket-made-on-4]
    {
        var bibo = Bibo();
        Assert.Same(bibo, SizeSetRefit.JacketMadeOnBody(Request("Bibo+", bibo), Glove()));
        Assert.Null(SizeSetRefit.JacketMadeOnBody(Request("Bibo+", bibo), Glove(slot: "_sho")));
        Assert.Null(SizeSetRefit.JacketMadeOnBody(Request("Bibo+", bibo), Glove(followsChest: true)));
        Assert.Null(SizeSetRefit.JacketMadeOnBody(Request("Bibo+", bibo), Glove(unpaired: true)));
        Assert.Null(SizeSetRefit.JacketMadeOnBody(Request(null, bibo), Glove()));
        Assert.Null(SizeSetRefit.JacketMadeOnBody(Request("Rue+", bibo), Glove()));                  // not installed
        Assert.Null(SizeSetRefit.JacketMadeOnBody(Request("Bibo+", bibo), Glove(race: "0101")));      // no men's chests
        var legsOnly = Entry("Bibo+", Catalog([BiboLegs]));
        Assert.Null(SizeSetRefit.JacketMadeOnBody(Request("Bibo+", legsOnly), Glove()));
    }

    private static SizeSetRefit.Piece Wrists(string race = "0201", bool unpaired = false)
        => new($"chara/accessory/a0134/model/c{race}a0134_wrs.mdl", "_wrs", null, [(null, "wrs.mdl")], "Wrists — a0134",
               "Body", race, Unpaired: unpaired);

    private static SizeSetRefit.Piece Top(string race, params string[] files)
        => new($"chara/equipment/e6000/model/c{race}e6000_top.mdl", "_top", files.Length > 1 ? "Size" : null,
               files.Select((f, i) => (files.Length > 1 ? (string?)$"O{i}" : null, f)).ToList(), "Body — e6000", "Body", race);

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-1")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-1")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-2")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-3")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-4")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-11")]
    public void Only_a_lone_wrists_piece_with_an_installed_made_on_chest_is_placed() // [AC-wrists-jacket-made-on-1] [EDGE-wrists-jacket-made-on-1] [EDGE-wrists-jacket-made-on-2] [EDGE-wrists-jacket-made-on-3] [EDGE-wrists-jacket-made-on-4] [EDGE-wrists-jacket-made-on-11]
    {
        var bibo = Bibo();
        var wrists = Wrists();
        var request = Request("Bibo+", bibo);
        Assert.Same(bibo, SizeSetRefit.MadeOnChestBody(request, "0201"));
        Assert.Same(bibo, SizeSetRefit.WristsMadeOnBody(request, wrists, [wrists], "_top", 0));

        Assert.Null(SizeSetRefit.WristsMadeOnBody(Request(null, bibo), wrists, [wrists], "_top", 0));
        Assert.Null(SizeSetRefit.WristsMadeOnBody(Request("Rue+", bibo), wrists, [wrists], "_top", 0));        // not installed
        Assert.Null(SizeSetRefit.WristsMadeOnBody(Request("Bibo+", Entry("Bibo+", Catalog([BiboLegs]))), wrists, [wrists],
                                                  "_top", 0));                                                    // no chests
        var mens = Wrists(race: "0101");
        Assert.Null(SizeSetRefit.WristsMadeOnBody(request, mens, [mens], "_top", 0));                             // no men's chests
        Assert.Null(SizeSetRefit.WristsMadeOnBody(request, wrists, [wrists], "_dwn", 0));                         // legs: never
        Assert.Null(SizeSetRefit.WristsMadeOnBody(request, wrists, [wrists], "_top", 1));                         // a chest sibling
        Assert.Null(SizeSetRefit.WristsMadeOnBody(request, wrists, [Top("0201", "top.mdl"), wrists], "_top", 0));
        Assert.Null(SizeSetRefit.WristsMadeOnBody(request, wrists, [Top("0201", "s.mdl", "m.mdl"), wrists], "_top", 0));
        var unpaired = Wrists(unpaired: true);
        Assert.Null(SizeSetRefit.WristsMadeOnBody(request, unpaired, [unpaired], "_top", 0));
        var glove = Glove();
        Assert.Null(SizeSetRefit.WristsMadeOnBody(request, glove, [glove], "_top", 0));
        // A men's top beside a women's jacket says nothing of the jacket's chest.
        Assert.Same(bibo, SizeSetRefit.WristsMadeOnBody(request, wrists, [Top("0101", "top.mdl"), wrists], "_top", 0));
        // The glove route's own gate is unchanged.
        Assert.Same(bibo, SizeSetRefit.JacketMadeOnBody(request, Glove()));
    }

    // ── placing ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-glove-jacket-made-on-3")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-14")]
    public void Given_size_places_an_unnamed_jacket_with_the_given_warning() // [AC-glove-jacket-made-on-3] [EDGE-glove-jacket-made-on-14]
    {
        var bibo = Bibo();
        var read = Place(null, "M", body: bibo);
        Assert.Equal(How.Name, read.How);
        Assert.Equal(ChestOf(bibo, BiboChest, "M"), read.On);
        Assert.True(read.Own!.Given);
        Assert.Equal("M", read.Own.Size);
        Assert.Equal(Fit.Trusted, read.Fit);
        Assert.Equal(Confidence.NoBodyMesh, read.Confidence);
        Assert.Null(read.ClothOn);
        Assert.Contains("by --made-on-size M", read.Why);
        Assert.Equal([string.Format(Strings.SizeSet.MadeOnGivenFmt, Piece, "Bibo+", "M")],
                     SizeSetRefit.EndMadeOnWarnings(Piece, null, read, "Bibo+"));
    }

    [Fact]
    [Trait("Plan", "AC-glove-jacket-made-on-3")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-8")]
    public void Names_win_over_the_given_size_for_a_jacket() // [AC-glove-jacket-made-on-3] [EDGE-glove-jacket-made-on-8]
    {
        var bibo = Bibo();
        var named = Place("Large", "S", body: bibo);
        Assert.Equal(ChestOf(bibo, BiboChest, "L"), named.On);
        Assert.False(named.Own!.Given);
        Assert.Equal([string.Format(Strings.SizeSet.MadeOnTrustedFmt, Piece, "Bibo+")],
                     SizeSetRefit.EndMadeOnWarnings(Piece, "Large", named, "Bibo+"));

        // One option giving a size keeps the given size off the others.
        var other = Place("Black", "M", options: ["Black", "Large"], body: bibo);
        Assert.Equal(How.None, other.How);
        // An option naming another body is never placed on this one, by name or by the given size.
        Assert.Equal(How.None, Place("Rue M", "M", body: bibo).How);
    }

    [Fact]
    [Trait("Plan", "AC-glove-jacket-made-on-3")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-7")]
    public void A_jacket_is_never_placed_by_its_skin() // [AC-glove-jacket-made-on-3] [EDGE-glove-jacket-made-on-7]
    {
        // Nothing of the jacket's own is read: the placing takes only names and the given size — so arm skin that would
        // tie every chest size and fall to the first listed (S) never chooses. The size given is the one it lands on, and
        // the first-listed size stays a target it is cut onto, never the size it was made on.
        var bibo = Bibo();
        var read = Place(null, "M", body: bibo);
        var m = ChestOf(bibo, BiboChest, "M");
        var s = ChestOf(bibo, BiboChest, "S");
        Assert.Equal(m, read.On);
        var pick = new AutoRefitDecisions.Pick("Bibo+", read.On!, read.Confidence, false);
        Assert.True(SizeSetRefit.PlacedOnTarget([pick], "Bibo+", m));
        Assert.False(SizeSetRefit.PlacedOnTarget([pick], "Bibo+", s));
        Assert.DoesNotContain("read on", read.Why);
    }

    [Fact]
    [Trait("Plan", "AC-glove-jacket-made-on-3")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-24")]
    public void A_loose_jacket_gets_no_cloth_gap_warning() // [AC-glove-jacket-made-on-3] [EDGE-glove-jacket-made-on-24]
    {
        // Nothing measured, so the only warning is how it was placed — never the cloth-gap one, however loose it sits.
        Assert.Equal([string.Format(Strings.SizeSet.MadeOnGivenFmt, Piece, "Bibo+", "M")],
                     SizeSetRefit.EndMadeOnWarnings(Piece, null, Place(null, "M"), "Bibo+"));
        Assert.Equal([string.Format(Strings.SizeSet.MadeOnTrustedFmt, Piece, "Bibo+")],
                     SizeSetRefit.EndMadeOnWarnings(Piece, "Large", Place("Large", null), "Bibo+"));

        // A skinless shoe placed by name with its shaft 20 mm off still says so: the shoe's path is as it was.
        var legs = SizeSetRefit.OptionByFile(Bibo().Catalog.For("_dwn", "0201"), BiboLegs.Sizes.First(x => x.Name == "M").Rel)!;
        var shoe = new SizeSetRefit.EndMadeOnRead(How.Name, legs, Confidence.NoBodyMesh, (300, 0, 0.020f),
                                                  new SizeSetRefit.TrustedSize("bibo", "M", legs, null), Fit.Trusted, "");
        Assert.Equal([string.Format(Strings.SizeSet.MadeOnTrustedFmt, "Feet", "Bibo+"),
                      string.Format(Strings.SizeSet.EndClothGapFmt, "Feet", "M", 20f, "Bibo+")],
                     SizeSetRefit.EndMadeOnWarnings("Feet", "M", shoe, "Bibo+"));
    }

    [Fact]
    [Trait("Plan", "AC-glove-jacket-made-on-4")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-9")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-10")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-11")]
    public void Unplaced_jacket_says_why_as_a_chest_piece() // [AC-glove-jacket-made-on-4] [EDGE-glove-jacket-made-on-9] [EDGE-glove-jacket-made-on-10] [EDGE-glove-jacket-made-on-11]
    {
        // No name and no given size (the Studio, or the CLI without one): its option names give no size.
        var none = Place(null, null);
        Assert.Equal((How.None, Fit.NoMatch), (none.How, none.Fit));
        Assert.Equal((string.Format(Strings.SizeSet.MadeOnNoSizeNameFmt, Piece, "Bibo+"), Codes.NotMadeOn),
                     SizeSetRefit.EndsUnplaced(Piece, true, "Bibo+", "Bibo+", [none.Fit]));
        // A given size the body's chest table lacks.
        var unknown = Place(null, "XXL");
        Assert.Equal((How.None, Fit.NoMatch), (unknown.How, unknown.Fit));
        Assert.Contains("no such size", unknown.Why);
        // A body Proteus knows no named sizes of.
        var unnamed = Entry("Some Body", new BodySizeCatalog("<body>", [Option("s/chara/equipment/e0000/model/c0201e0000_top.mdl")]));
        var noTable = Place(null, "M", body: unnamed);
        Assert.Equal((How.None, Fit.NoTable), (noTable.How, noTable.Fit));
        Assert.Equal((string.Format(Strings.SizeSet.MadeOnNoSizeTableFmt, Piece, "Some Body"), Codes.NotMadeOn),
                     SizeSetRefit.EndsUnplaced(Piece, true, "Some Body", "Some Body", [noTable.Fit]));
    }

    // ── its sizes ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-glove-jacket-made-on-5")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-15")]
    public void The_placed_size_is_made_on_it_named_or_not() // [AC-glove-jacket-made-on-5] [EDGE-glove-jacket-made-on-15]
    {
        var bibo = Bibo();
        var m = ChestOf(bibo, BiboChest, "M");
        foreach (var read in new[] { Place(null, "M", body: bibo), Place("Medium", null, body: bibo) })
        {
            var pick = new AutoRefitDecisions.Pick("Bibo+", read.On!, read.Confidence, false);
            Assert.True(SizeSetRefit.PlacedOnTarget([pick], "Bibo+", m));
            Assert.False(SizeSetRefit.PlacedOnTarget([pick], "Bibo+", ChestOf(bibo, BiboChest, "L")));
            Assert.False(SizeSetRefit.PlacedOnTarget([pick], "Rue+", m));     // the same file of another body is not it
        }
    }

    [Fact]
    [Trait("Plan", "AC-glove-jacket-made-on-6")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-22")]
    public void Each_size_is_cut_from_the_nearest_placed_one() // [AC-glove-jacket-made-on-6] [EDGE-glove-jacket-made-on-22]
    {
        static SizeSetRefit.SourceDistance D(float body, int order) => new(body, body, 0.01f, 0.01f, order, ByMadeOn: true);
        // S, M, L placed: the nearest body wins.
        Assert.Equal(1, SizeSetRefit.NearestJacketSource([(D(0.030f, 0), null), (D(0.004f, 1), null), (D(0.020f, 2), null)])!.Value.Index);
        // One that may not go onto it is passed over, nearest or not.
        Assert.Equal(2, SizeSetRefit.NearestJacketSource([(D(0.030f, 0), null), (D(0.004f, 1), "another family of its body"),
                                                          (D(0.020f, 2), null)])!.Value.Index);
        // None may: nothing.
        Assert.Null(SizeSetRefit.NearestJacketSource([(D(0.01f, 0), SizeSetRefit.MadeOnIt)]));
        // Colour variants placed on one size by the given size: all alike, the author's order.
        Assert.Equal(0, SizeSetRefit.NearestJacketSource([(D(0.01f, 0), null), (D(0.01f, 1), null)])!.Value.Index);
    }

    [Fact]
    [Trait("Plan", "AC-glove-jacket-made-on-2")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-20")]
    public void Hips_ride_along_only_when_both_are_known() // [AC-glove-jacket-made-on-2] [EDGE-glove-jacket-made-on-20]
    {
        var legs = Option("bibo/legs - m/chara/equipment/e0000/model/c0201e0000_dwn.mdl");
        var own = new SizeSetRefit.TrustedSize("bibo", "M", Option("bibo/m/chara/equipment/e0000/model/c0201e0000_top.mdl"), legs);
        var rueM = new SupportedBodies.Size("M", "rue/m_top.mdl", "rue/m_dwn.mdl");
        Assert.Equal((legs.Rel, "rue/m_dwn.mdl"), SizeSetRefit.JacketHips(own, rueM, across: true));
        // A chest size with no legs of its own (Neolithe XS keeps the Small hips), or a placed size whose legs are unknown.
        Assert.Null(SizeSetRefit.JacketHips(own, rueM with { LegsRel = null }, across: true));
        Assert.Null(SizeSetRefit.JacketHips(own with { Legs = null }, rueM, across: true));
        Assert.Null(SizeSetRefit.JacketHips(null, rueM, across: true));
        // Within one body mod, the source's own family's legs of that size.
        var rue = Table("rue", "_top");
        var fromM = new SizeSetRefit.TrustedSize("rue", "M", Option(rue.Sizes.First(x => x.Name == "M").Rel),
                                                 Option(rue.Sizes.First(x => x.Name == "M").LegsRel!));
        var l = rue.Sizes.First(x => x.Name == "L");
        Assert.Equal(SupportedBodies.FamilyLegs(fromM.Legs!.Rel, "L"), SizeSetRefit.JacketHips(fromM, l, across: false)?.TargetLegsRel);
    }

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-4")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-16")]
    public void JacketHipsPair_says_why_the_hips_are_left() // [AC-wrists-jacket-made-on-4] [EDGE-wrists-jacket-made-on-16]
    {
        var bibo = Bibo();
        var m = BiboChest.Sizes.First(x => x.Name == "M");
        var legsM = SizeSetRefit.OptionByFile(bibo.Catalog.For("_dwn", "0201"), m.LegsRel ?? BiboLegs.Sizes[0].Rel)!;
        var own = new SizeSetRefit.TrustedSize("bibo", "M", ChestOf(bibo, BiboChest, "M"), legsM);
        (BodyRetarget.SlotPair? Pair, string? Why) Hips(SupportedBodies.Size? size, BodyModIndex.Entry target, SizeSetRefit.TrustedSize? from = null)
            => SizeSetRefit.JacketHipsPair(from ?? own, size, across: true, bibo.Dir, bibo.Catalog, target.Dir, target.Catalog,
                                           "0201", false, null, _ => throw new InvalidOperationException("mask asked"), null);
        var onto = new SupportedBodies.Size("M", m.Rel, legsM.Rel);
        Assert.Equal((null, "no legs known for it"), Hips(onto, bibo, own with { Legs = null }));
        Assert.Equal((null, "no legs known for it"), Hips(onto with { LegsRel = null }, bibo));
        Assert.Equal((null, "the legs are not installed"), Hips(onto, Entry("Chest only",
            new BodySizeCatalog("<body>", BiboChest.Sizes.Select(x => Option(x.Rel)).ToList()))));
        Assert.Equal((null, "the same legs"), Hips(onto, bibo));
    }

    [Fact]
    [Trait("Plan", "EDGE-glove-jacket-made-on-17")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-21")]
    public void Cover_chest_and_placing_use_the_right_table() // [EDGE-glove-jacket-made-on-17] [EDGE-glove-jacket-made-on-21]
    {
        var bibo = Bibo();
        Assert.Equal(ChestOf(bibo, BiboChest, "L"), SizeSetRefit.JacketCoverChest(bibo, "0201", false, "L"));
        Assert.Equal(ChestOf(bibo, BiboChest, "M"), SizeSetRefit.JacketCoverChest(bibo, "0201", false, null));
        Assert.Equal(ChestOf(bibo, BiboChest, "M"), SizeSetRefit.JacketCoverChest(bibo, "0201", false, "XXL"));
        // No table: the body's first chest.
        var first = Option("a/chara/equipment/e0000/model/c0201e0000_top.mdl");
        var unnamed = Entry("Some Body", new BodySizeCatalog("<body>", [first, Option("b/chara/equipment/e0000/model/c0201e0000_top.mdl")]));
        Assert.Equal(first, SizeSetRefit.JacketCoverChest(unnamed, "0201", false, null));

        // YAS: the body's YAS chest table, for the cover and for the placing.
        var rue = Table("rue", "_top");
        var rueYas = Table("rue", "_top", yas: true);
        var rueEntry = Entry("hs-Rue+-2.2.7-y0f", Catalog([rue, rueYas, Table("rue", "_dwn"), Table("rue", "_dwn", yas: true)]));
        var yasM = SizeSetRefit.OptionByFile(rueEntry.Catalog.For("_top", "0201"), rueYas.Sizes.First(x => x.Name == "M").Rel)!;
        var plainM = SizeSetRefit.OptionByFile(rueEntry.Catalog.For("_top", "0201"), rue.Sizes.First(x => x.Name == "M").Rel)!;
        Assert.NotEqual(plainM, yasM);
        Assert.Equal(yasM, SizeSetRefit.JacketCoverChest(rueEntry, "0201", true, "M"));
        Assert.Equal(yasM, Place(null, "M", body: rueEntry, yas: true).On);
        Assert.Equal(plainM, Place(null, "M", body: rueEntry, yas: false).On);
    }

    [Fact]
    [Trait("Plan", "AC-glove-jacket-made-on-7")]
    [Trait("Plan", "EDGE-glove-jacket-made-on-25")]
    public void A_given_size_never_places_on_a_shoe_or_glove_slot_itself() // [AC-glove-jacket-made-on-7] [EDGE-glove-jacket-made-on-25]
    {
        // Asked on a shoe's or glove's own slot, the given size is refused: a glove-slot jacket asks as a chest piece
        // ("_top"), and a skinless shoe on the legs ("_dwn", SizeSetEndsMadeOnSizeTests) — a plain glove never asks.
        var bibo = Bibo();
        foreach (var (slot, table) in new[] { ("_glv", BiboChest), ("_sho", BiboLegs) })
        {
            var (trusted, _, _) = SizeSetRefit.TrustOnOrGiven(null, [null], "M", table, bibo.Catalog, slot, "0201", false);
            Assert.Null(trusted);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-glove-jacket-made-on-5")]
    public void Mens_version_of_an_unsure_glove_still_ignores_made_on() // [EDGE-glove-jacket-made-on-5]
    {
        Assert.Equal(SizeSetRefit.EndMadeForChoice.Unreadable,
                     SizeSetRefit.EndMadeFor(KeepEnds.Route.Unsure, null, madeOnFits: true, clothFits: true, gameBody: true));
    }

    [Fact]
    [Trait("Plan", "AC-glove-jacket-made-on-8")]
    public void Cli_usage_says_a_glove_slot_jacket_is_sized_on_made_on() // [AC-glove-jacket-made-on-8]
    {
        string usage = System.Text.RegularExpressions.Regex.Replace(RefitCli::Proteus.Refit.Program.Usage, @"\s+", " ");
        Assert.Contains("a glove-slot piece whose cloth covers the chest (a jacket on the gloves slot) that can't be read "
                      + "otherwise is placed on that body's chest size its option names give, else --made-on-size's, and "
                      + "sized as a chest piece", usage);
        Assert.Contains("or such a glove-slot jacket, was made on", usage);
        Assert.Contains("a skinless shoe placed on that body's legs too; never for plain gloves", usage);
        Assert.DoesNotContain("never for shoes or gloves", usage);
    }

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-5")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-7")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-19")]
    public void WristsUnsizedNote_names_the_made_on_reason() // [AC-wrists-jacket-made-on-5] [EDGE-wrists-jacket-made-on-7] [EDGE-wrists-jacket-made-on-19]
    {
        var s = Strings.SizeSet;
        Assert.Equal((string.Format(s.MadeOnNoSizeTableFmt, "W", "Bibo+"), Codes.NotMadeOn),
                     SizeSetRefit.WristsUnsizedNote("W", SizeSetRefit.AccessoryOutcome.NoSource, "bibo dir", "Bibo+", Fit.NoTable, false));
        Assert.Equal((string.Format(s.MadeOnNoSizeNameFmt, "W", "Bibo+"), Codes.NotMadeOn),
                     SizeSetRefit.WristsUnsizedNote("W", SizeSetRefit.AccessoryOutcome.NoSource, "bibo dir", "Bibo+", Fit.NoMatch, false));
        Assert.Equal((string.Format(s.NotMadeOnFmt, "W", "Bibo+"), Codes.NotMadeOn),
                     SizeSetRefit.WristsUnsizedNote("W", SizeSetRefit.AccessoryOutcome.OffBody, "bibo dir", "Bibo+", null, true));
        Assert.Equal((string.Format(s.UnreadableFmt, "W"), Codes.Unreadable),
                     SizeSetRefit.WristsUnsizedNote("W", SizeSetRefit.AccessoryOutcome.NoSource, null, null, null, false));
        Assert.Equal((string.Format(s.UnreadableFmt, "W"), Codes.Unreadable),
                     SizeSetRefit.WristsUnsizedNote("W", SizeSetRefit.AccessoryOutcome.OffBody, null, null, null, false));
    }
}
