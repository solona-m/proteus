using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Proteus.Services.ShowAccessories;
using Xunit;
using static Proteus.Services.ShowAccessories.ShowAccessoriesPlan;

namespace Proteus.Tests;

/// <summary>What "Show necklaces and bracelets" decides, without disk or game (plan show-accessories).</summary>
public class ShowAccessoriesPlanTests
{
    private const int Set = 330;
    private const ulong Vanilla = 0x270B;      // e0330: hides both
    private const ulong ShowsBoth = 0x3F0B;
    private const ulong NecklaceOnly = 0x2F0B;

    private static readonly PenumbraModMeta.ContainerRef Default = new("");
    private static readonly PenumbraModMeta.ContainerRef Small = new("Size", "Small");
    private static readonly PenumbraModMeta.ContainerRef Large = new("Size", "Large");
    private static readonly HashSet<PenumbraModMeta.ContainerRef> Clear = [];

    private static Verdict Judged(ulong vanilla, ulong? effective, params Own[] own) => Judge(Set, vanilla, effective, own, Clear);

    private static Reason ReasonFor(Verdict v, string slot) => v.Left.Single(l => l.Slot == slot).Reason;

    [Fact] // [AC-show-accessories-1]
    public void No_entry_adds_vanilla_plus_bits()
    {
        var v = Judged(Vanilla, null);
        var e = Assert.Single(v.Edits);
        Assert.Equal(new PenumbraModMeta.EqpEdit(Default, Set, "Body", null, ShowsBoth), e);
        Assert.Empty(v.Left);
        // A piece that shows both is left without a word.
        v = Judged(ShowsBoth, null);
        Assert.Empty(v.Edits);
        Assert.Empty(v.Left);
    }

    [Fact] // [AC-show-accessories-2] [EDGE-show-accessories-7]
    public void Carried_over_entries_all_corrected_and_default_added()
    {
        var v = Judged(Vanilla, Vanilla, new Own(Small, Vanilla), new Own(Large, 0x260B));
        Assert.Equal(
            [
                new PenumbraModMeta.EqpEdit(Small, Set, "Body", Vanilla, ShowsBoth),
                new PenumbraModMeta.EqpEdit(Large, Set, "Body", 0x260B, 0x3E0B),   // its other bits kept
                new PenumbraModMeta.EqpEdit(Default, Set, "Body", null, ShowsBoth),
            ], v.Edits);
        // Celestial Opposition as fixed by hand: the necklace shows, the bracelets follow.
        v = Judged(Vanilla, NecklaceOnly, new Own(Default, NecklaceOnly));
        Assert.Equal(new PenumbraModMeta.EqpEdit(Default, Set, "Body", NecklaceOnly, ShowsBoth), Assert.Single(v.Edits));
    }

    [Fact] // [AC-show-accessories-3]
    public void Author_hides_and_author_choice_are_left()
    {
        // The game shows both, the author hides them.
        var v = Judged(ShowsBoth, Vanilla, new Own(Default, Vanilla));
        Assert.Empty(v.Edits);
        Assert.Equal(Reason.AuthorHides, ReasonFor(v, "nek"));
        Assert.Equal(Reason.AuthorHides, ReasonFor(v, "wrs"));
        // One option shows, the worn one hides: an option of the author's.
        v = Judged(Vanilla, Vanilla, new Own(Small, Vanilla), new Own(Large, ShowsBoth));
        Assert.Empty(v.Edits);
        Assert.Equal(Reason.AuthorChoice, ReasonFor(v, "nek"));
    }

    [Fact] // [EDGE-show-accessories-8]
    public void Bits_are_judged_separately()
    {
        // The game shows the necklace, the author hides it; both hide the bracelets.
        var v = Judged(NecklaceOnly, Vanilla, new Own(Default, Vanilla));
        Assert.Equal(new PenumbraModMeta.EqpEdit(Default, Set, "Body", Vanilla, 0x370B), Assert.Single(v.Edits));
        Assert.Equal([("nek", Reason.AuthorHides)], v.Left);
    }

    [Fact] // [EDGE-show-accessories-9]
    public void Ambiguous_or_conflicting_containers_are_left()
    {
        var v = Judge(Set, Vanilla, Vanilla, [new Own(Small, Vanilla)], new HashSet<PenumbraModMeta.ContainerRef> { Small });
        Assert.Empty(v.Edits);
        Assert.Equal(Reason.UnclearOptions, ReasonFor(v, "nek"));
        v = Judged(Vanilla, Vanilla, new Own(Default, Vanilla), new Own(Default, 0x260B));
        Assert.Empty(v.Edits);
        Assert.Equal(Reason.UnclearOptions, ReasonFor(v, "wrs"));
    }

    [Fact] // [EDGE-show-accessories-10] [EDGE-show-accessories-42]
    public void Other_mod_is_left_but_our_before_value_is_not_other()
    {
        var v = Judged(Vanilla, 0x0100, new Own(Default, Vanilla));
        Assert.Empty(v.Edits);
        Assert.Equal(Reason.OtherMod, ReasonFor(v, "nek"));
        // No entry of its own at all, yet an override: another mod's.
        Assert.Equal(Reason.OtherMod, ReasonFor(Judged(Vanilla, 0x0100), "nek"));
        // Penumbra still serves what the mod held before our edit.
        v = Judged(Vanilla, NecklaceOnly, new Own(Default, ShowsBoth, true, NecklaceOnly));
        Assert.Empty(v.Edits);
        Assert.Empty(v.Left);
        Assert.Equal(Bracelets, v.Written);
        // Or has no override yet, for an entry we added.
        v = Judged(Vanilla, null, new Own(Default, ShowsBoth, true));
        Assert.Empty(v.Left);
        Assert.Equal(Both, v.Written);
        // Once Penumbra has had time to read the edit, the old value is another mod's that holds the same one.
        v = Judge(Set, Vanilla, Vanilla, [new Own(Default, ShowsBoth, true, Vanilla)], Clear, settled: true);
        Assert.Empty(v.Edits);
        Assert.Equal((Reason.OtherMod, 0ul), (ReasonFor(v, "nek"), v.Written));
        // Written, but another mod wins: said.
        Assert.Equal(Reason.OtherMod, ReasonFor(Judged(Vanilla, 0x0100, new Own(Default, ShowsBoth, true)), "nek"));
    }

    [Fact] // [EDGE-show-accessories-31]
    public void Own_entries_are_judged_by_before()
    {
        // Ours shows; an option added later carries the game's hiding over: not the author's choice, so corrected too.
        var v = Judged(Vanilla, Vanilla, new Own(Default, ShowsBoth, true), new Own(Small, Vanilla));
        Assert.Equal(new PenumbraModMeta.EqpEdit(Small, Set, "Body", Vanilla, ShowsBoth), Assert.Single(v.Edits));
    }

    [Fact] // [EDGE-show-accessories-32]
    public void No_override_means_the_games_value()
    {
        var v = Judged(Vanilla, null, new Own(Small, Vanilla));
        Assert.Equal(2, v.Edits.Count);
        Assert.Empty(v.Left);
    }

    [Fact] // [EDGE-show-accessories-33]
    public void Equal_override_counts_as_ours()
        => Assert.NotEmpty(Judged(Vanilla, 0x260B, new Own(Small, 0x260B), new Own(Large, Vanilla)).Edits);

    [Theory] // [AC-show-accessories-4]
    [InlineData(false, true, true, "InPlace")]
    [InlineData(false, false, true, "None")]
    [InlineData(true, true, true, "Redraw")]
    [InlineData(true, false, true, "Redraw")]
    [InlineData(true, true, false, "None")]
    [InlineData(true, true, null, "None")]
    [InlineData(false, true, false, "None")]
    [InlineData(false, true, null, "None")]
    public void RevealBy_truth_table(bool button, bool autoRedraw, bool? reveals, string expected)
    {
        Assert.Equal(expected, RevealBy(button, autoRedraw, reveals).ToString());
        Assert.NotEqual(Reveal.Redraw, RevealBy(false, autoRedraw, reveals));   // never by itself
    }

    private static Dictionary<string, Accessory> Worn(Accessory nek, Accessory wrs) => new() { ["nek"] = nek, ["wrs"] = wrs };

    private static readonly Accessory Real = new(true, false), Drawn = new(true, true), None = new(false, false), Unknown = new(null, false);

    [Fact] // [EDGE-show-accessories-17]
    public void Gloves_or_hat_still_hiding_means_no_reload_and_is_reported()
    {
        var hidden = new HashSet<string> { "wrs" };
        var worn = Worn(None, Real);
        var waiting = Waiting(Both, worn, hidden);
        Assert.Empty(waiting);
        Assert.False(Reveals(waiting, worn));
        Assert.Equal([("wrs", "gloves")], StillHidden(ShowsBoth, hidden));
        Assert.Equal([("nek", "hat")], StillHidden(ShowsBoth, new HashSet<string> { "nek" }));
        Assert.Empty(StillHidden(Vanilla, hidden));   // the top hides it itself: not the gloves' doing
    }

    [Fact] // [EDGE-show-accessories-18] [EDGE-show-accessories-25]
    public void Carrier_and_own_emperor_piece_never_reveal()
    {
        // Both read as "no real piece" (CarrierDecisions.HeldReal).
        var worn = Worn(None, None);
        Assert.Empty(Waiting(Both, worn, Hidden));
        // One already on the character has nothing to wait for.
        worn = Worn(Drawn, Drawn);
        Assert.Empty(Waiting(Both, worn, Hidden));
    }

    private static readonly HashSet<string> Hidden = [];

    [Fact] // [EDGE-show-accessories-26]
    public void Unknown_holder_waits_without_reload()
    {
        var worn = Worn(Unknown, None);
        var waiting = Waiting(Both, worn, Hidden);
        Assert.Equal(["nek"], waiting);
        Assert.Null(Reveals(waiting, worn));
        Assert.Equal(Reveal.None, RevealBy(false, true, Reveals(waiting, worn)));
        worn = Worn(Unknown, Real);
        Assert.True(Reveals(Waiting(Both, worn, Hidden), worn));
    }

    [Fact] // [AC-show-accessories-8]
    public void Every_reason_has_its_own_name()
        => Assert.Equal(Enum.GetValues<Reason>().Length, Enum.GetValues<Reason>().Select(ReasonName).Distinct().Count());
}
