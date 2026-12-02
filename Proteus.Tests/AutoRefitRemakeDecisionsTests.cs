using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Interop;
using Proteus.Services;
using Xunit;
using Reread = Proteus.Services.AutoRefitDecisions.Reread;
using Worn = Proteus.Services.AutoRefitDecisions.Worn;

namespace Proteus.Tests;

/// <summary>#122: the pure decisions of a forced remake of a worn own refit.</summary>
public class AutoRefitRemakeDecisionsTests
{
    private const string Path0 = "chara/equipment/e0231/model/c0201e0231_top.mdl";
    private const string Own = "Body Retarget/rue m/c0201e0231_top.mdl";
    private const string Author = "size/m/top.mdl";
    private static Worn W(string? rel, string? mod = "Mod") => new(Path0, mod, rel);

    private static AutoRefitDecisions.Remake R(bool authorGroup = true, string? authorOption = "M", params string[] backTo)
        => new(Own, authorGroup ? "Size" : "Body — x", "Rue — M", authorOption, authorGroup,
               backTo.Length > 0 ? backTo : authorGroup ? [authorOption ?? "M"] : [BodyRetargetWriter.OriginalOption]);

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-2")]
    public void Reresolved_Remaking_StillDrawingTheRefit_Proceeds_AndKeepsRemake()
    {
        var reread = AutoRefitDecisions.Reresolved(W(Author), W(Own), Own);
        Assert.Equal(Reread.Proceed, reread);
        Assert.NotNull(AutoRefitDecisions.RemakeAfterReread(R(), reread, W(Own)));
        Assert.Equal(Reread.OwnRefit, AutoRefitDecisions.Reresolved(W(Author), W(Own)));   // without the remake: as today
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-3")]
    public void RemakeAfterReread_AuthorsFileDrawn_DropsRemake()
    {
        var reread = AutoRefitDecisions.Reresolved(W(Author), W(Author), Own);
        Assert.Equal(Reread.Proceed, reread);
        Assert.Null(AutoRefitDecisions.RemakeAfterReread(R(), reread, W(Author)));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-4")]
    public void Reresolved_Remaking_AnotherOwnRefit_IsOwnRefit()
        => Assert.Equal(Reread.OwnRefit, AutoRefitDecisions.Reresolved(W(Author), W("Body Retarget/rue l/c0201e0231_top.mdl"), Own));

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-5")]
    public void Reresolved_Remaking_AnotherMod_Abandons()
        => Assert.Equal(Reread.Abandon, AutoRefitDecisions.Reresolved(W(Author), W(Own, "Other"), Own));

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-28")]
    public void RemakeAfterReread_Retarget_DropsRemake()
    {
        var reread = AutoRefitDecisions.Reresolved(W(Author), W("size/s/top.mdl"), Own);
        Assert.Equal(Reread.Retarget, reread);
        Assert.Null(AutoRefitDecisions.RemakeAfterReread(R(), reread, W("size/s/top.mdl")));
    }

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-4")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-11")]
    public void SwitchBacks_SingleChoice_AuthorOption_And_OwnGroup_Original()
    {
        var single = Assert.Single(AutoRefitDecisions.SwitchBacks(R()));
        Assert.Equal(("Size", "Rue — M"), (single.Group, single.CutFrom));
        Assert.Equal(["M"], single.Options);
        var own = Assert.Single(AutoRefitDecisions.SwitchBacks(R(authorGroup: false)));
        Assert.Equal([BodyRetargetWriter.OriginalOption], own.Options);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-42")]
    public void SwitchBacks_AuthorGroupWithoutAuthorOption_UsesBackTo_NeverOriginal()
    {
        var sb = Assert.Single(AutoRefitDecisions.SwitchBacks(R(true, null, "Loose", "Belt")));
        Assert.Equal(["Loose", "Belt"], sb.Options);
        Assert.DoesNotContain(BodyRetargetWriter.OriginalOption, sb.Options);
    }

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-4")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-34")]
    public void SwitchBacks_AuthorSize_InTheRefitsGroup_OneCall_InAnother_Both()
    {
        var one = Assert.Single(AutoRefitDecisions.SwitchBacks(R(), ("Size", "L", "Rue — M")));
        Assert.Equal(["L"], one.Options);
        var both = AutoRefitDecisions.SwitchBacks(R(authorGroup: false), ("Size", "L", "M"));
        Assert.Equal(2, both.Count);
        Assert.Equal(("Size", "M"), (both[0].Group, both[0].CutFrom));
        Assert.Equal(["L"], both[0].Options);
        Assert.Equal(("Body — x", "Rue — M"), (both[1].Group, both[1].CutFrom));
        Assert.Equal([BodyRetargetWriter.OriginalOption], both[1].Options);
    }

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-4")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-8")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-35")]
    public void SwitchBackSelection_And_SelectionFor_AlsoOff()
    {
        Assert.Equal(["S"], RefitCore.SwitchBackSelection(false, ["Rue — M"], ["S"], "Rue — M"));
        Assert.Equal(["Choker", "A", "B"], RefitCore.SwitchBackSelection(true, ["Rue — M", "Choker"], ["A", "B"], "Rue — M"));
        Assert.Equal(["Choker", "Rue — L"], RefitCore.SelectionFor(true, "Rue — L", ["Rue — M", "Choker"], "Author S", alsoOff: "Rue — M"));
        Assert.Equal(["Rue — L"], RefitCore.SelectionFor(false, "Rue — L", ["Rue — M"], null, alsoOff: "Rue — M"));
    }

    private static Dictionary<string, PenumbraBridge.ModSettingsSnapshot> Settings(params (string Mod, string Group, string[] Ticked)[] rows)
    {
        var d = new Dictionary<string, PenumbraBridge.ModSettingsSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in rows.GroupBy(r => r.Mod))
            d[g.Key] = new PenumbraBridge.ModSettingsSnapshot(true, 0,
                g.ToDictionary(r => r.Group, r => r.Ticked.ToList(), StringComparer.OrdinalIgnoreCase), false, false);
        return d;
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-36")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-25")]
    public void AsSwitchedBack_ReplacesOnlyTheRefitOption()
    {
        var input = Settings(("Mod", "Size", ["Rue — M", "Choker"]), ("Mod", "Other", ["X"]), ("Else", "Size", ["Rue — M"]));
        var view = AutoRefitDecisions.AsSwitchedBack(input, "Mod", R())!;
        Assert.Equal(["Choker", "M"], view["Mod"].Options["Size"]);
        Assert.Equal(["X"], view["Mod"].Options["Other"]);
        Assert.Equal(["Rue — M"], view["Else"].Options["Size"]);
        Assert.Equal(["Rue — M", "Choker"], input["Mod"].Options["Size"]);   // never mutated
        Assert.Equal(["Loose"], AutoRefitDecisions.AsSwitchedBack(Settings(("Mod", "Size", ["Rue — M"])), "Mod", R(true, null, "Loose"))!["Mod"].Options["Size"]);
        Assert.Equal([BodyRetargetWriter.OriginalOption],
                     AutoRefitDecisions.AsSwitchedBack(Settings(("Mod", "Body — x", ["Rue — M"])), "Mod", R(authorGroup: false))!["Mod"].Options["Body — x"]);
        Assert.Null(AutoRefitDecisions.AsSwitchedBack(null, "Mod", R()));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-44")]
    public void AsSwitchedBack_OwnOptionNotTicked_Unchanged()
    {
        var input = Settings(("Mod", "Size", ["M"]));
        Assert.Same(input, AutoRefitDecisions.AsSwitchedBack(input, "Mod", R()));
        Assert.Same(input, AutoRefitDecisions.AsSwitchedBack(input, "Missing", R()));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-17")]
    public void OutcomeKeys_RemakeWalked_HasBothKeys()
        => Assert.Equal(2, AutoRefitWatcher.OutcomeKeys("_top", W(Author), W(Own)).Count);

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-19")]
    public void WornKey_IgnoresRel() => Assert.Equal(W(Own).Key, W(Author).Key);

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-8")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-26")]
    public void OwnRefit_IsStillSkipped_ByShouldRefit()
        => Assert.Equal(AutoRefitDecisions.Skip.OwnRefit, AutoRefitDecisions.ShouldRefit("_top", W(Own), false, false));

    /// <summary>An up-to-date own refit, forced: same garment and same seam read as the existing refit — put back,
    /// nothing rewritten.</summary>
    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-3")]
    public void ForcedCurrentRefit_IsPutBack()
    {
        var e = new BodyRetargetWriter.Entry { GarmentRel = Author, Seam = "Tre|Tre|top size/tre s.mdl" };
        Assert.True(AutoRefitWatcher.SameGarment(e, Author, forced: true));
        Assert.True(AutoRefitWatcher.SameSeam(e, ("Tre|Tre|top size/tre s.mdl", true), forced: true));
    }

    [Theory]
    [Trait("Plan", "AC-gh122-forced-own-refit-6")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-33")]
    [InlineData("size/m/top.mdl", "size/m/top.mdl", true, true)]
    [InlineData("size/s/top.mdl", "size/m/top.mdl", true, false)]   // forced mismatch: made again
    [InlineData("size/s/top.mdl", "size/m/top.mdl", false, true)]   // unforced: put back as today
    [InlineData(null, "size/m/top.mdl", true, true)]                // none recorded
    public void SameGarment_ForcedMismatch_IsMadeAgain(string? recorded, string worn, bool forced, bool same)
        => Assert.Equal(same, AutoRefitWatcher.SameGarment(new BodyRetargetWriter.Entry { GarmentRel = recorded }, worn, forced));
}
