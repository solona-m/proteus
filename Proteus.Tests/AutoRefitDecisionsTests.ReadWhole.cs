using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>#143: which sampled body packs are read whole before the family is formed.</summary>
public partial class AutoRefitDecisionsTests
{
    private static readonly Dictionary<string, string> NoGeometry = new();

    /// <summary>Read with the default floor (25%) unless one is given.</summary>
    private static List<string> ReadDirs(IReadOnlyList<AutoRefitDecisions.ModShare> sampled,
                                         IReadOnlyDictionary<string, string>? geometry = null, float? floor = null)
        => (floor is { } f ? AutoRefitDecisions.ReadWhole(sampled, geometry ?? NoGeometry, f)
                           : AutoRefitDecisions.ReadWhole(sampled, geometry ?? NoGeometry))
           .Select(w => w.Dir).ToList();

    [Fact]
    [Trait("Plan", "AC-made-on-reading-6")]
    [Trait("Plan", "EDGE-made-on-reading-1")]
    public void Packs_alone_are_never_read_whole()
        => Assert.Empty(ReadDirs([Share("Neolithe", 0.61f, sizes: 114), Share("Bibo", 0.01f, sizes: 40), Share("Rue", 0.02f, sizes: 50)]));

    [Fact]
    [Trait("Plan", "AC-made-on-reading-6")]
    [Trait("Plan", "EDGE-made-on-reading-2")]
    public void A_copy_that_only_ties_the_samples_reads_nothing_whole()
    {
        Assert.Empty(ReadDirs([Share("ProteusSecondSkin", 0.612f, sizes: 1), Share("Neolithe", 0.612f, sizes: 114),
                               Share("Neolithe YAS", 0.612f, sizes: 114)]));
        Assert.Empty(ReadDirs([Share("Copy", 0.632f, sizes: 1), Share("Neolithe", 0.612f, sizes: 114)]));
    }

    [Fact]
    [Trait("Plan", "AC-made-on-reading-6")]
    [Trait("Plan", "EDGE-made-on-reading-19")]
    public void The_games_body_never_leads_a_whole_read()
        => Assert.Empty(ReadDirs([Share(VanillaBodyCatalog.Key, 0.90f, sizes: 1), Share("Neolithe", 0.30f, sizes: 114),
                                  Share("Bibo", 0.28f, sizes: 40)]));

    [Fact]
    [Trait("Plan", "AC-made-on-reading-6")]
    [Trait("Plan", "EDGE-made-on-reading-26")]
    public void A_copy_tying_the_games_body_reads_nothing_whole()
    {
        Assert.Empty(ReadDirs([Share(VanillaBodyCatalog.Key, 0.90f, sizes: 1), Share("Copy", 0.91f, sizes: 1),
                               Share("Neolithe", 0.30f, sizes: 114)]));
        Assert.Equal(["Neolithe"], ReadDirs([Share(VanillaBodyCatalog.Key, 0.90f, sizes: 1), Share("Copy", 0.93f, sizes: 1),
                                             Share("Neolithe", 0.30f, sizes: 114)]));
        Assert.Equal(["Neolithe"], ReadDirs([Share("Copy", 0.91f, sizes: 1), Share("Neolithe", 0.30f, sizes: 114)]));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-20")]
    public void A_leader_below_the_weak_share_reads_nothing_whole()
    {
        // The leader's own bound, with a pack under the default floor read all the same.
        Assert.Empty(ReadDirs([Share("Copy", 0.20f, sizes: 1), Share("Pack", 0.08f, sizes: 40)], floor: AutoRefitDecisions.MinShared));
        Assert.Equal(["Pack"], ReadDirs([Share("Copy", 0.25f, sizes: 1), Share("Pack", 0.08f, sizes: 40)], floor: AutoRefitDecisions.MinShared));
        // With the default floor a pack is read only when its samples share 25% or more.
        Assert.Equal(["Pack"], ReadDirs([Share("Copy", 0.30f, sizes: 1), Share("Pack", 0.27f, sizes: 40)]));
        Assert.Empty(ReadDirs([Share("Copy", 0.30f, sizes: 1), Share("Pack", 0.24f, sizes: 40)]));
    }

    [Fact]
    [Trait("Plan", "AC-made-on-reading-1")]
    [Trait("Plan", "EDGE-made-on-reading-4")]
    [Trait("Plan", "EDGE-made-on-reading-24")]
    [Trait("Plan", "EDGE-made-on-reading-25")]
    public void A_copy_out_sharing_the_samples_has_the_related_packs_read_whole()
    {
        AutoRefitDecisions.ModShare[] packs =
        [
            Share("Neolithe", 0.612f, sizes: 114), Share("Neolithe YAS", 0.612f, sizes: 114),
            Share("Bibo", 0.005f, sizes: 40), Share("Rosaline", 0.30f, sizes: 20), Share("Tre", 0.169f, sizes: 12),
        ];
        var geometry = new Dictionary<string, string>
            { ["Neolithe"] = "a", ["Neolithe YAS"] = "b", ["Bibo"] = "c", ["Rosaline"] = "d", ["Tre"] = "e" };
        var withCopy = new[] { Share("ProteusDress", 0.978f, sizes: 1) }.Concat(packs).ToList();

        // Neolithe lies outside the family margin of 0.978 (0.878) and is read all the same; Tre (16.9% sampled, under
        // the 25% floor) and Bibo are not.
        Assert.Equal(["Neolithe", "Neolithe YAS", "Rosaline"], ReadDirs(withCopy, geometry));
        Assert.Empty(ReadDirs(packs, geometry));   // no whole-read leader: nothing extra (EDGE-25)
        Assert.Equal(["Neolithe", "Neolithe YAS"],
                     ReadDirs(withCopy.Select(m => m.Dir == "Rosaline" ? m with { Share = 0.20f } : m).ToList(), geometry));
        // The lower floor would read Tre too.
        Assert.Contains("Tre", ReadDirs(withCopy, geometry, AutoRefitDecisions.MinShared));
    }

    private static AutoRefitDecisions.Pick Pick(string dir, BodySizeMatch.Confidence confidence)
        => new(dir, new BodyOption("Legs", "", "S", "s.mdl", "chara/equipment/e0000/model/c0201e0000_dwn.mdl", "_dwn"), confidence, false);

    [Theory]
    [Trait("Plan", "AC-made-on-reading-7")]
    [Trait("Plan", "EDGE-made-on-reading-29")]
    [Trait("Plan", "EDGE-made-on-reading-30")]
    [Trait("Plan", "EDGE-made-on-reading-32")]
    // now, earlier, earlier's share in now's family, now's best, kept
    [InlineData("Ambiguous", "Guess", 0.604f, 0.604f, true)]
    [InlineData(null, "Likely", 0.604f, 0.604f, true)]
    [InlineData("TooLittle", "Exact", 0.60f, 0.61f, true)]
    [InlineData("NoBodyMesh", "Exact", 0.60f, 0.61f, true)]
    [InlineData("Ambiguous", "Guess", 0.58f, 0.60f, true)]      // exactly the margin below
    [InlineData("Ambiguous", "Guess", 0.579f, 0.60f, false)]    // just outside it
    [InlineData("Ambiguous", "Guess", null, 0.60f, false)]      // not in now's family
    [InlineData("Ambiguous", "Likely", 0.50f, 0.60f, false)]    // out of band: no exception for a sure earlier
    [InlineData("Ambiguous", "Exact", 0.50f, 0.60f, false)]
    [InlineData("Exact", "Guess", 0.60f, 0.60f, false)]         // now can proceed
    [InlineData("Likely", "Exact", 0.60f, 0.60f, false)]
    [InlineData("Guess", "Exact", 0.60f, 0.60f, false)]
    [InlineData("Ambiguous", "Ambiguous", 0.60f, 0.60f, false)] // earlier can't either
    [InlineData("Ambiguous", null, 0.60f, 0.60f, false)]
    public void Keep_the_earlier_reading_only_where_the_whole_read_lost_one_that_could_proceed(
        string? now, string? earlier, float? earlierShare, float best, bool kept)
    {
        static AutoRefitDecisions.Pick? Of(string dir, string? c)
            => c == null ? null : Pick(dir, System.Enum.Parse<BodySizeMatch.Confidence>(c));
        Assert.Equal(kept, AutoRefitDecisions.KeepEarlier(Of("Pack", now), Of("Copy", earlier), earlierShare, best));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-30")]
    public void The_same_mod_is_never_kept_in_its_own_place()
        => Assert.False(AutoRefitDecisions.KeepEarlier(Pick("Bibo+", BodySizeMatch.Confidence.Ambiguous),
                                                       Pick("bibo+", BodySizeMatch.Confidence.Guess), 0.60f, 0.60f));

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-21")]
    public void Forks_with_one_geometry_are_one_whole_read()
    {
        var geometry = new Dictionary<string, string> { ["Neolithe"] = "same", ["Neolithe YAS"] = "same" };
        AutoRefitDecisions.WholeRead One(params AutoRefitDecisions.ModShare[] packs)
            => Assert.Single(AutoRefitDecisions.ReadWhole(new[] { Share("Copy", 0.97f, sizes: 1) }.Concat(packs).ToList(), geometry));

        var first = One(Share("Neolithe", 0.6f, sizes: 114), Share("Neolithe YAS", 0.6f, sizes: 114));
        Assert.Equal("Neolithe", first.Dir);
        Assert.Equal(["Neolithe YAS"], first.Forks);
        Assert.Equal("Neolithe YAS", One(Share("Neolithe", 0.6f, sizes: 114), Share("Neolithe YAS", 0.6f, enabled: true, sizes: 114)).Dir);
        Assert.Equal("Neolithe YAS", One(Share("Neolithe", 0.6f, enabled: true, sizes: 114),
                                         Share("Neolithe YAS", 0.6f, preferred: true, sizes: 114)).Dir);
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-27")]
    public void Whole_reads_come_in_Prefers_order()
    {
        var copy = Share("Copy", 0.97f, sizes: 1);
        List<string> Order(params AutoRefitDecisions.ModShare[] packs) => ReadDirs(new[] { copy }.Concat(packs).ToList());

        Assert.Equal(["B", "A"], Order(Share("A", 0.6f, sizes: 114), Share("B", 0.6f, preferred: true, sizes: 114)));
        Assert.Equal(["B", "A"], Order(Share("A", 0.6f, sizes: 114), Share("B", 0.6f, enabled: true, sizes: 114)));
        Assert.Equal(["B", "A"], Order(Share("A", 0.6f, sizes: 20), Share("B", 0.6f, sizes: 114)));
        Assert.Equal(["A", "B"], Order(Share("A", 0.6f, sizes: 114), Share("B", 0.6f, sizes: 114)));
        Assert.Equal(["B", "A"], Order(Share("A", 0.6f, enabled: true, sizes: 200), Share("B", 0.6f, preferred: true, sizes: 20)));

        // Forks: the last tie goes by the group's FIRST member (where step 2 keeps it), not the read member's place.
        var geometry = new Dictionary<string, string> { ["P1a"] = "one", ["P1b"] = "one", ["P2"] = "two" };
        var forks = AutoRefitDecisions.ReadWhole([copy, Share("P1a", 0.6f, sizes: 114), Share("P2", 0.6f, enabled: true, sizes: 114),
                                                  Share("P1b", 0.6f, enabled: true, sizes: 114)], geometry);
        Assert.Equal(["P1b", "P2"], forks.Select(w => w.Dir));
        Assert.Equal(["P1a"], forks[0].Forks);
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-6")]
    public void Choose_names_the_rule_that_broke_the_tie()
    {
        string Rule(params AutoRefitDecisions.ModShare[] full) { AutoRefitDecisions.Choose(full, out var r); return r; }
        Assert.Equal("share", Rule(Share("A", 0.9f), Share("B", 0.5f)));
        Assert.Equal("preferred", Rule(Share("A", 0.9f), Share("B", 0.89f, preferred: true)));
        Assert.Equal("switched on", Rule(Share("A", 0.9f), Share("B", 0.89f, enabled: true)));
        Assert.Equal("larger pack", Rule(Share("A", 0.9f, sizes: 1), Share("B", 0.89f, sizes: 114)));
        Assert.Equal("order", Rule(Share("A", 0.9f), Share("B", 0.89f)));
        // More than the tie margin behind: never the result, however preferred.
        Assert.Equal("A", AutoRefitDecisions.Choose([Share("A", 0.9f), Share("B", 0.85f, preferred: true)], out var alone));
        Assert.Equal("share", alone);
    }

    [Fact]
    [Trait("Plan", "AC-made-on-reading-5")]
    [Trait("Plan", "EDGE-made-on-reading-3")]
    public void A_garment_matching_nothing_reads_nothing_whole()
        => Assert.Empty(ReadDirs([Share("Copy", 0.01f, sizes: 1), Share("Neolithe", 0.009f, sizes: 114)]));
}
