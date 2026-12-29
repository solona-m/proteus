using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// A size a mod already has, from the size set or made by hand, switched on instead of refitted: when it is the size
/// chosen, and when it is not sure to be. Over real temp mod folders.
/// </summary>
public sealed class ExistingSizeTests : IDisposable
{
    private const string Top = "chara/equipment/e6255/model/c0201e6255_top.mdl";
    private const string Legs = "chara/equipment/e6255/model/c0201e6255_dwn.mdl";
    private const string Shoes = "chara/equipment/e6255/model/c0201e6255_sho.mdl";
    private const string Size = "Size";

    private readonly string root = Path.Combine(Path.GetTempPath(), "proteus-existing-" + Guid.NewGuid().ToString("N"), "Outfit");
    private readonly Dictionary<string, ExistingSize.Part> chosen = new()
    {
        ["_top"] = new("Rue", "Small", true),
        ["_dwn"] = new("Rue", "Legs A", true),
    };

    public ExistingSizeTests()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile), PenumbraModMeta.NewMetaJson("Outfit", "Someone", ""));
        PenumbraModMeta.WriteFileOptionGroup(root, Size, _ => 0,
            [new PenumbraModMeta.FileOption("M", new Dictionary<string, string> { [Top] = "author/m_top.mdl", [Legs] = "author/m_dwn.mdl", [Shoes] = "author/m_sho.mdl" })], 0);
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(root)!, recursive: true); } catch { /* best effort */ }
    }

    private void Save(string option, string gamePath, string to, string group = Size, string body = "Rue", bool auto = false, string? from = null,
                      string? cutFrom = null, string madeOn = "Bibo — Medium")
        => Assert.True(BodyRetargetWriter.Save(root, group, gamePath, body, madeOn,
                                               [new BodyRetargetWriter.Refit(option, [1, 2, 3], to)], from, auto: auto,
                                               garmentRel: cutFrom).Ok);

    private BodyRetargetWriter.Record Record => BodyRetargetWriter.ReadRecord(root)!;

    private ExistingSize.Query Top_(params string[]? others)
        => new("_top", Top, chosen, others) { Drawn = p => p == Top, NameOf = d => d };

    private ExistingSize.Found? Find(ExistingSize.Query q)
        => ExistingSize.Find(root, Record, PenumbraModMeta.ReadAllRedirects(root), q);

    [Fact]
    [Trait("Plan", "AC-body-size-ease-7")]
    public void The_size_chosen_is_found_in_the_authors_group_and_in_one_of_proteuss()
    {
        Save("Rue S", Top, "Small");
        Assert.Equal((Size, "Rue S"), (Find(Top_())!.Group, Find(Top_())!.Option));

        chosen["_top"] = new("Rue", "Large", true);
        Save("Rue — Large", Top, "Large", group: "Body — top");
        Assert.Equal("Body — top", Find(Top_())!.Group);
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-7")]
    public void A_dress_goes_by_every_part_it_changes()
    {
        Save("Rue S", Top, "Small + Legs A");
        Assert.NotNull(Find(Top_("_dwn")));
        Assert.Null(Find(Top_()));                  // known not to reach the legs: another garment's size
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-8")]
    public void Another_body_or_size_or_an_automatic_refit_is_no_match()
    {
        Save("a", Top, "Medium");
        Save("b", Top, "Small", body: "Neolithe");
        Save("c", Top, "Small + Something");
        Save("d", Top, "Small", auto: true);        // looked up by its own name
        Assert.Null(Find(Top_()));
        Assert.Null(Find(Top_() with { Others = null }));
        Assert.Equal("d", Find(Top_() with { Automatic = true })!.Option);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-7")]
    public void Two_sizes_of_the_body_reading_the_same_are_no_match()
    {
        Save("Rue S", Top, "Small");
        chosen["_top"] = new("Rue", "Small", false);
        Assert.Null(Find(Top_()));

        BodyOption a = new("Chest", "", "Small", "a.mdl", "p", "_top"), b = a with { Rel = "b.mdl" }, c = a with { Name = "Large" };
        Assert.False(ExistingSize.PartOf("Rue", a, [a, b, c]).Unique);
        Assert.True(ExistingSize.PartOf("Rue", c, [a, b, c]).Unique);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-8")]
    public void An_option_giving_the_worn_legs_another_size_is_no_match()
    {
        Save("Rue S", Top, "Small", from: "M");     // carries the author's legs along
        Assert.NotNull(Find(Top_()));               // legs not worn
        var worn = Top_() with { Drawn = _ => true };
        Assert.Null(Find(worn));
        Save("Rue S", Legs, "Legs B", from: "M");
        Assert.Null(Find(worn));
        Save("Rue S", Legs, "Legs A", from: "M");
        Assert.NotNull(Find(worn));
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-8")]
    public void In_a_group_sizing_both_an_option_leaving_out_the_worn_legs_is_no_match()
    {
        Save("Rue S", Top, "Small");
        Assert.Null(Find(Top_() with { Drawn = _ => true, MustCover = [Top, Legs] }));
        Assert.NotNull(Find(Top_() with { MustCover = [Top, Legs] }));   // not worn: nothing to switch off
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-9")]
    public void A_file_gone_or_outside_the_mod_is_no_match()
    {
        Save("Rue S", Top, "Small");
        string file = Find(Top_())!.File;
        File.Delete(Path.Combine(root, file));
        Assert.Null(Find(Top_()));

        string outside = Path.Combine(Path.GetDirectoryName(root)!, "outside.mdl");
        File.WriteAllBytes(outside, [1]);
        var record = Record;
        record.Options[0].File = "../outside.mdl";
        Assert.Null(ExistingSize.Find(root, record, [new(Top, "../outside.mdl", Size + " / Rue S")], Top_()));
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-21")]
    [Trait("Plan", "EDGE-body-size-ease-22")]
    public void What_the_piece_reaches_unknown_its_own_size_alone_or_with_the_chosen_legs_will_do()
    {
        var unknown = Top_() with { Others = null };
        Save("Rue S", Top, "Small");
        Assert.NotNull(Find(unknown));
        Save("Rue S", Top, "Small + Legs A");
        Assert.NotNull(Find(unknown));
        Save("Rue S", Top, "Small + Legs B");       // the hips are not the legs chosen
        Assert.Null(Find(unknown));
        Assert.Null(Find(Top_("_dwn")));
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-8")]
    public void A_part_going_onto_another_body_is_never_matched_by_name()
    {
        Save("Rue S", Top, "Small + Legs A");
        chosen["_dwn"] = new("Neolithe", "Legs A", true);
        Assert.Null(Find(Top_("_dwn")));
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-8")]
    public void A_size_made_on_a_body_not_installed_needs_the_very_skin()
    {
        Save("Rue S", Top, "Small", body: "Rue 1.0");
        Assert.Null(Find(Top_() with { SameSkin = _ => true }));                              // installed: another body
        Assert.Null(Find(Top_() with { Installed = b => b == "Rue" }));
        Assert.NotNull(Find(Top_() with { Installed = b => b == "Rue", SameSkin = _ => true }));
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-24")]
    public void Of_several_the_ticked_one_then_the_authors_group_then_the_newest()
    {
        Save("Older", Top, "Small");
        Save("Newer", Top, "Small");
        Save("Own", Top, "Small", group: "Body — top");
        void Age(string option, int days) => File.SetLastWriteTimeUtc(
            Path.Combine(root, Record.Options.Single(e => e.Name == option).File), new DateTime(2026, 1, 1).AddDays(days));
        Age("Older", 1);
        Age("Newer", 2);
        Age("Own", 3);

        Assert.Equal("Newer", Find(Top_())!.Option);
        Assert.Equal("Own", Find(Top_() with { Ticked = g => g == "Body — top" ? ["Own"] : null })!.Option);
        Assert.Equal("Older", Find(Top_() with { Ticked = g => g == Size ? ["Older"] : null })!.Option);
        Assert.Equal("Own", Find(Top_() with { OnlyGroup = "Body — top" })!.Option);
    }

    [Theory]
    [Trait("Plan", "AC-body-size-ease-8")]
    [InlineData("Bibo — Medium", "Bibo — Large", true)]              // the author's M and L: one coat
    [InlineData("Bibo — Medium", "Bibo — Medium", false)]            // the cropped coat and the long one, both on Medium
    [InlineData("Medium + Legs A", "Rue — Medium", false)]
    [InlineData("Medium", "YAB — Medium", true)]              // one garment made for two bodies, their sizes named alike
    [InlineData("Bibo — Medium + Legs A", "Bibo — Medium", false)]
    [Trait("Plan", "EDGE-body-size-ease-21")]
    [InlineData("Bibo — Medium", null, true)]                 // not known, and nothing says the mod has two
    public void A_size_cut_from_another_garment_is_no_match_and_one_from_another_size_of_it_is(string madeOn, string? wornOn, bool found)
    {
        Save("Rue S", Top, "Small", cutFrom: "author/long_top.mdl", madeOn: madeOn);
        ExistingSize.Query Worn(string rel) => Top_() with { Worn = new(rel, wornOn) };

        Assert.Equal(found, Find(Worn("author/cropped_top.mdl")) != null);
        Assert.NotNull(Find(Worn("Author\\long_top.mdl")));
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-8")]
    public void In_a_mod_known_to_hold_two_garments_only_a_size_of_the_file_worn_will_do()
    {
        Save("Rue S", Top, "Small", cutFrom: "author/long_m.mdl");
        ExistingSize.Query Cropped(string? on) => Top_() with { Worn = new("author/cropped_l.mdl", on) };
        const string large = "Bibo — Large";
        Assert.NotNull(Find(Cropped(large)));      // nothing tells it from the long one's L
        Save("Rue L", Top, "Large", cutFrom: "author/cropped_m.mdl");   // two files on Medium: two garments
        Assert.Null(Find(Cropped(large)));
        Assert.Null(Find(Cropped(null)));
        Assert.NotNull(Find(Top_() with { Worn = new("author/long_m.mdl", null) }));
    }

    [Theory]
    [InlineData("Medium", "Rue+", "Rue+ — Medium")]
    [InlineData("Medium + Legs A", "Rue+", "Rue+ — Medium")]
    [InlineData("Bibo+ — Medium", "Rue+", "Bibo+ — Medium")]
    [InlineData("Bibo+ — Medium + Legs A", null, "Bibo+ — Medium")]
    [InlineData("Medium", null, null)]                        // on a body gone since: says nothing
    public void The_size_a_garment_was_made_on_is_read_off_the_record(string from, string? onto, string? madeOn)
        => Assert.Equal(madeOn, ExistingSize.MadeOnOf(from, onto));

    [Fact]
    [Trait("Plan", "AC-body-size-ease-7")]
    public void A_top_shipped_for_two_bodies_whose_sizes_are_named_alike_is_one_garment()
    {
        Save("Rue S", Top, "Small", cutFrom: "author/yab_m.mdl", madeOn: "YAB+ — Medium");
        Save("Rue M", Top, "Medium", cutFrom: "author/rue_m.mdl", madeOn: "Medium");
        Assert.NotNull(Find(Top_() with { Worn = new("author/yab_l.mdl", "YAB+ — Large") }));
        Assert.NotNull(Find(Top_() with { Worn = new("author/rue_m.mdl", "Rue — Medium") }));
        Assert.NotNull(Find(Top_() with { Worn = new("author/loose.mdl", null) }));
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-24")]
    public void The_size_cut_from_the_very_file_worn_comes_first()
    {
        Save("From L", Top, "Small", cutFrom: "author/l_top.mdl", madeOn: "Bibo — Large");
        Save("From M", Top, "Small", cutFrom: "author/m_top.mdl");
        var q = Top_() with { Worn = new("author/l_top.mdl", "Large"), Ticked = _ => ["From M"] };
        Assert.Equal("From L", Find(q)!.Option);
        Save("Before it was recorded", Top, "Small");
        Assert.NotNull(Find(Top_() with { Worn = new("author/other.mdl", null) }));   // its record does not say: as before
    }

    // ── a glove goes on after the top ───────────────────────────────────────

    private const string Glove = "chara/equipment/e6255/model/c0201e6255_glv.mdl";

    private ExistingSize.Query Glove_(params string[] on)
        => new("_top", Glove, chosen, []) { Drawn = p => p is Top or Glove, NameOf = d => d, Ticked = g => g == Size ? on : null };

    [Fact]
    [Trait("Plan", "AC-body-size-ease-8")]
    [Trait("Plan", "EDGE-body-size-ease-22")]
    public void A_glove_never_switches_the_tops_refit_to_a_size_naming_less()
    {
        Save("Rue S", Top, "Small");
        Save("Rue S", Glove, "Small");
        Save("Rue — Small + Legs A", Top, "Small + Legs A", auto: true);
        Assert.Equal("Rue S", Find(Glove_("M"))!.Option);                     // the top still on the author's
        Assert.Null(Find(Glove_("Rue — Small + Legs A")));
        // The remake's own option reads as switched back; the top is on it all the same.
        Assert.Null(Find(Glove_("M") with { DrawnFrom = _ => ["M", "Rue — Small + Legs A"] }));

        Save("Rue S", Top, "Small + Legs A");
        Assert.NotNull(Find(Glove_("Rue — Small + Legs A")));                 // the same size: nothing lost
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-8")]
    public void A_glove_never_switches_the_top_to_another_garment()
    {
        Save("Rue S", Top, "Small", cutFrom: "author/cropped_m.mdl");
        Save("Rue S", Glove, "Small", cutFrom: "author/glove_m.mdl");
        Save("Rue — Small", Top, "Small", auto: true, cutFrom: "author/long_m.mdl");
        var q = Glove_("Rue — Small") with { Worn = new("author/glove_m.mdl", "Bibo — Medium") };
        Assert.Null(Find(q));
        Assert.NotNull(Find(q with { Ticked = _ => ["Rue S"] }));
        // The top on the author's own file: the record knows of two garments, and this is not the one the size was cut from.
        PenumbraModMeta.AddFileOptions(root, Size, [new("Long", new Dictionary<string, string> { [Top] = "author/long_l.mdl" })]);
        Assert.Null(Find(q with { Ticked = _ => ["Long"] }));
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-8")]
    public void A_glove_never_switches_the_tops_refit_off_for_a_size_without_the_top()
    {
        Save("Rue S", Glove, "Small");
        Save("Rue — Small", Top, "Small", auto: true);
        Assert.Null(Find(Glove_("Rue — Small")));
        Assert.NotNull(Find(Glove_("Rue — Small") with { Drawn = p => p == Glove }));   // the top not worn
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-8")]
    public void No_worn_piece_is_left_out_by_the_size_switched_on()
    {
        PenumbraModMeta.AddFileOptions(root, Size,
            [new("With gloves", new Dictionary<string, string> { [Top] = "author/top.mdl", [Glove] = "author/glv.mdl" })]);
        // The top sized, its option without the gloves worn with it.
        Save("Rue S", Top, "Small", cutFrom: "author/top.mdl");
        var top = Top_() with { Drawn = p => p is Top or Glove, Ticked = _ => ["With gloves"], Worn = new("author/top.mdl", null) };
        Assert.Null(Find(top));
        Assert.NotNull(Find(top with { Drawn = p => p == Top }));             // no gloves worn
        Save("Rue S", Top, "Small", from: "With gloves", cutFrom: "author/top.mdl");
        Assert.NotNull(Find(top));                                            // carried along with it

        // The gloves sized, their option without the top, which is on the author's own size.
        Save("Rue gloves", Glove, "Small", group: Size);
        Assert.DoesNotContain("Rue gloves", Find(Glove_("With gloves"))?.Option ?? "");
        Assert.Equal("Rue gloves", Find(Glove_("With gloves") with { Drawn = p => p == Glove })!.Option);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-8")]
    public void In_a_multi_choice_group_the_option_that_goes_off_takes_no_worn_piece_with_it()
    {
        PenumbraModMeta.AddFileOptions(root, Size,
            [new("Coat", new Dictionary<string, string> { [Top] = "author/top.mdl" }),
             new("Coat with gloves", new Dictionary<string, string> { [Top] = "author/top.mdl", [Glove] = "author/glv.mdl" }),
             new("Gloves", new Dictionary<string, string> { [Glove] = "author/glv.mdl" })]);
        Save("Rue S", Top, "Small");
        string meta = Path.Combine(root, PenumbraModMeta.MetaFile);
        File.WriteAllText(meta, File.ReadAllText(meta).Replace("\"Single\"", "\"Multi\""));
        Assert.True(RefitCore.IsMulti(root, Size));
        var redirects = PenumbraModMeta.ReadAllRedirects(root);
        ExistingSize.Found? With(params string[] on) => Find(Top_() with
        {
            Drawn = p => p is Top or Glove, Ticked = _ => on,
            GoesOff = g => [ExistingSize.WornOption(redirects, g, on, "author/top.mdl")!],
        });

        // The two coats share a file: the one ticked is the one that goes, not the first.
        Assert.Equal("Coat with gloves", ExistingSize.WornOption(redirects, Size, ["Coat with gloves"], "Author\\top.mdl"));
        Assert.Equal("Coat", ExistingSize.WornOption(redirects, Size, [], "author/top.mdl"));
        Assert.Null(With("Coat with gloves"));
        Assert.NotNull(With("Coat with gloves", "Gloves"));    // still given by one that stays
        Assert.NotNull(With("Coat", "Gloves"));
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-8")]
    public void The_piece_drawn_for_another_race_than_it_is_saved_for_is_no_other_piece()
    {
        const string drawn = "chara/equipment/e6255/model/c0101e6255_top.mdl";
        PenumbraModMeta.AddFileOptions(root, Size, [new("L", new Dictionary<string, string> { [drawn] = "author/l.mdl" })]);
        Save("Rue S", Top, "Small", from: "L");     // carries the author's own along
        Assert.Contains(PenumbraModMeta.ReadAllRedirects(root), r => r.Source == Size + " / Rue S" && r.GamePath == drawn);
        Assert.NotNull(Find(Top_() with { Drawn = p => p == drawn, Ticked = _ => ["L"] }));
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-7")]
    [Trait("Plan", "EDGE-body-size-ease-8")]
    public void An_outfit_saved_for_another_race_than_it_is_drawn_in_goes_by_the_sizes_it_records()
    {
        string top = Top.Replace("c0201", "c0101"), legs = Legs.Replace("c0201", "c0101");
        PenumbraModMeta.AddFileOptions(root, Size, [new("L", new Dictionary<string, string> { [top] = "author/l_top.mdl", [legs] = "author/l_dwn.mdl" })]);
        var q = Top_() with { Drawn = p => p == top || p == legs, Ticked = _ => ["L"], MustCover = [top, legs] };
        Save("Rue S", Top, "Small", from: "L");
        Assert.Null(Find(q));                       // the legs still the author's
        Save("Rue S", Legs, "Legs B", from: "L");
        Assert.Null(Find(q));
        Save("Rue S", Legs, "Legs A", from: "L");
        Assert.NotNull(Find(q));

        // Nothing of the author's carried along: the legs it gives are worn all the same, whichever race they are drawn for.
        var worn = new[] { top, legs }.Select(AutoRefitUndo.PieceOf).ToHashSet();
        q = q with { Drawn = p => worn.Contains(AutoRefitUndo.PieceOf(p)) };
        Save("Rue 2", Top, "Small", group: "Body — both");
        Save("Rue 2", Legs, "Legs B", group: "Body — both");
        Assert.Null(Find(q with { OnlyGroup = "Body — both" }));
        Save("Rue 2", Legs, "Legs A", group: "Body — both");
        Assert.NotNull(Find(q with { OnlyGroup = "Body — both" }));
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-29")]
    public void A_glove_joins_the_tops_numbered_refit_and_not_the_size_made_by_hand()
    {
        BodyRetargetWriter.Entry E(string name, string path, bool auto) => new()
        {
            Group = Size, InAuthorGroup = true, Name = name, GamePath = path, BodyMod = "rue", Auto = auto,
            Targets = new() { ["_top"] = "s.mdl" },
        };
        var to = new Dictionary<string, string> { ["_top"] = "s.mdl" };
        string Join(params BodyRetargetWriter.Entry[] options)
            => RefitCore.JoinOption(new BodyRetargetWriter.Record { Options = [.. options] }, Size, Glove, "rue", to, to, "Rue — Small");

        var byHand = E("Rue — Small", Top, false);
        var refit = E("Rue — Small (2)", Top, true);
        Assert.Equal("Rue — Small (2)", Join(byHand, refit));
        Assert.Equal("Rue — Small (2)", Join(byHand, refit, E("Rue — Small (2)", Glove, true)));   // and stays there
        Assert.Equal("Rue — Small", Join(byHand));
        Assert.Equal("Rue — Small", Join(E("Rue — Small", Glove, true), refit));                   // its own from before
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-21")]
    public void A_piece_back_on_the_authors_file_is_no_longer_untraced()
        => InOrder(Source("AutoRefitWatcher.cs"), "case AutoRefitDecisions.Reread.Retarget:", "Untraced = null", "break;");

    // ── the size worn is already right ──────────────────────────────────────

    [Theory]
    [Trait("Plan", "EDGE-body-size-ease-18")]
    [InlineData("Small", "Rue", true)]
    [InlineData("Small + Legs A", "Rue", true)]
    [InlineData("Small + Legs B", "Rue", false)]
    [InlineData("Small + Legs A + Legs A", "Rue", false)]
    [InlineData("Medium", "Rue", false)]
    [InlineData("Small", "Neolithe", false)]
    public void A_worn_size_is_right_only_when_every_part_it_names_is_the_size_chosen(string to, string body, bool right)
        => Assert.Equal(right, ExistingSize.IsRight(new BodyRetargetWriter.Entry { To = to, BodyMod = body }, "_top", chosen));

    // ── a later piece joins the size switched on ────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-29")]
    public void Boots_are_refitted_into_the_size_switched_on_for_the_legs()
    {
        Save("Rue S", Legs, "Legs A", from: "M");
        string? Join(string? on = "Rue S", params string[] ticked)
            => ExistingSize.JoinSwitchedOn(Record, Size, Shoes, on, ticked.Length > 0 ? ticked : ["Rue S"], chosen);

        Assert.Equal("Rue S", Join());
        Assert.Null(Join(on: null));
        Assert.Null(Join("Rue S", "M"));            // no longer ticked
        Save("Rue S", Shoes, "Legs A", auto: true); // its own refit there: put back or made again in place
        Assert.Equal("Rue S", Join());
        chosen["_dwn"] = new("Rue", "Legs B", true);
        Assert.Null(Join());                        // another size chosen since
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-29")]
    public void A_size_of_the_boots_made_by_hand_is_not_saved_over_by_joining()
    {
        Save("Rue S", Legs, "Legs A", from: "M");
        Save("Rue S", Shoes, "Legs B");
        Assert.Null(ExistingSize.JoinSwitchedOn(Record, Size, Shoes, "Rue S", ["Rue S"], chosen));
        // No chest or legs size in it says nothing of the sizes it is for.
        Save("Only boots", Shoes, "Legs A");
        Assert.Null(ExistingSize.JoinSwitchedOn(Record, Size, Top, "Only boots", ["Only boots"], chosen));
    }

    // ── where it is asked ───────────────────────────────────────────────────

    private static string Source(string file, [CallerFilePath] string here = "")
        => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus", "Services", "AutoRefit", file)).Replace("\r", "");

    private static void InOrder(string text, string from, params string[] steps)
    {
        int at = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(at >= 0, "no " + from);
        foreach (string step in steps)
        {
            int next = text.IndexOf(step, at, StringComparison.Ordinal);
            Assert.True(next >= 0, $"no {step} after the step before it");
            at = next + step.Length;
        }
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-7")]
    [Trait("Plan", "AC-body-size-ease-11")]
    [Trait("Plan", "EDGE-body-size-ease-21")]
    public void Every_job_looks_for_the_size_before_it_gives_up_and_before_it_refits()
    {
        InOrder(Source("AutoRefitWatcher.cs"), "private async Task RunJob(",
                "WornSizeIsRight(", "await SwitchToAuthorSize(", "if (r.Untraced != null)", "SwitchToExisting(", "LeftUntraced(",
                "ReadSource(", "SwitchToExisting(", "Chat.AutoRefit.Unsure.Fmt", "if (parts.AlreadyFits)", "SwitchToExisting(",
                "SwitchedOnToJoin(", "Paired: true", "RefitCore.JoinOption(", "LetBeOrPutBack(");
        InOrder(Source("AutoRefitWatcher.KeepEnds.cs"), "private async Task RunKeepingEnds(",
                "WornSizeIsRight(", "await SwitchToAuthorSize(", "SwitchToExisting(", "LeftUntraced(", "KeepEnds.Decide(",
                "decision is KeepEnds.LeftAsIs && await UseExisting(", "decision is KeepEnds.Refit known && await UseExisting(",
                "case KeepEnds.LeftAsIs", "SwitchedOnToJoin(", "Paired: true", "LetBeOrPutBack(");
        InOrder(Source("AutoRefitWatcher.Accessories.cs"), "private async Task RunAccessory(",
                "sizedPart == null && AccessoryCover.KnownJewellery(", "if (covered.Count == 0)", "await UseExisting(",
                "if (parts.Refused is", "await UseExisting(", "\"it already fits\"", "await UseExisting(", "SwitchedOnToJoin(",
                "Chat.AutoRefit.Accessory.Shared.Fmt", "LetBeOrPutBack(");
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-10")]
    [Trait("Plan", "EDGE-body-size-ease-26")]
    public void A_group_switched_away_from_is_left_and_a_remake_switches_its_own_group_back_too()
    {
        string src = Source("AutoRefitWatcher.ExistingSize.cs");
        InOrder(src, "private async Task<bool> SwitchToExisting(",
                "NameOf(source.Dir), [source.Option.Label]", "new ExistingSize.Garment(r.Worn.Rel!, madeOn)",
                "MadeOnOf(wornSize.From, NameOf(wornSize.BodyMod))", "DrawnFrom = group => TickedNow(r, g, dir, group)", "GoesOff = GoesOff",
                "drawn?.Contains(AutoRefitUndo.PieceOf(path)) != false", "Worn = garment", "NameOf = NameOf", "OnlyGroup = r.Untraced?.Group", "wornThere = WornIn(found.Group)", "if (r.Remake != null)",
                "SwitchBackToSource(", "!r.Forced && ChoseOtherwise(g, root, found.Group)", "await Apply(",
                "authorSize: !found.Automatic", "Outcome(r, onTarget: true, source, found.File)");

        // One made by hand under the refit's own name is not taken for it when cut from another garment, forced or not.
        InOrder(Source("AutoRefitWatcher.cs"), "private async Task<bool> LetBeOrPutBack(", "RefitCore.AutomaticName(",
                "!SameGarment(RecordedEntry(root, group, option, savePath), r.Worn.Rel, forced: true)", "option = free;");

        var remake = new AutoRefitDecisions.Remake("Body Retarget/x.mdl", Size, "Rue M", "M", true, ["M"]);
        var both = AutoRefitDecisions.SwitchBacks(remake, ("Body — top", "Rue S", null));
        Assert.Equal([("Body — top", "Rue S"), (Size, "M")], both.Select(b => (b.Group, b.Options[0])));
        Assert.Equal((Size, "Rue S"), AutoRefitDecisions.SwitchBacks(remake, (Size, "Rue S", null)).Select(b => (b.Group, b.Options[0])).Single());
    }
}
