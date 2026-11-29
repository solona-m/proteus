using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>The YAS version of a body mod's size (see <see cref="YasVersion"/>), on synthetic catalogs.</summary>
public class YasVersionTests
{
    private const string Top = "chara/equipment/e0000/model/c0201e0000_top.mdl";
    private static readonly string[] YasChest = ["iv_c_mune_l", "iv_c_mune_r", "j_kosi"];
    private static readonly string[] PlainChest = ["j_mune_l", "j_mune_r", "j_kosi"];

    private static BodyOption O(string name, string section = "Omit", string group = "Chest")
        => new(group, section, name, $"common/{name.Replace(' ', '_')}/c0201e0000_top.mdl", Top, "_top");

    /// <summary>Weighted bones by name: YAS for the names in <paramref name="yas"/>, plain otherwise; counts the reads.</summary>
    private sealed class Rigs(params string[] yas)
    {
        public readonly List<string> Read = [];
        public IReadOnlyCollection<string>? Of(BodyOption o)
        {
            Read.Add(o.Name);
            return yas.Contains(o.Name) ? YasChest : PlainChest;
        }
    }

    private static readonly BodyOption[] Lava =
    [
        O("Teardrop"), O("Cupcake"), O("Cupcake Soft"), O("Sugar"), O("Buff - Sugar"), O("LaRue - Sugar"),
        O("Yiggle - Teardrop"), O("Yiggle - Cupcake"), O("Yiggle - Cupcake Soft"), O("Yiggle - Sugar"),
        O("Yiggle - Buff - Sugar"), O("Yiggle - LaRue - Sugar"),
    ];

    private static Rigs LavaRigs() => new([.. Lava.Where(o => o.Name.StartsWith("Yiggle", StringComparison.Ordinal)).Select(o => o.Name)]);

    private static BodyOption Named(string name) => Lava.Single(o => o.Name == name);

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-1")]
    public void Plain_pick_finds_the_yiggle_sibling_with_fewest_extra_words()
    {
        // [AC-yas-version-bust-1]
        var r = YasVersion.Find(Lava, Named("Sugar"), "_top", LavaRigs().Of);
        Assert.Equal(YasVersion.Kind.Found, r.Kind);
        Assert.Equal("Yiggle - Sugar", r.Yas!.Name);
        Assert.Equal("yiggle", r.Marker);

        Assert.Equal("Yiggle - Buff - Sugar", YasVersion.Find(Lava, Named("Buff - Sugar"), "_top", LavaRigs().Of).Yas!.Name);
        Assert.Equal(YasVersion.Kind.PickedIsYas, YasVersion.Find(Lava, Named("Yiggle - Sugar"), "_top", LavaRigs().Of).Kind);
    }

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-1")]
    public void Sugar_picks_yiggle_sugar_over_a_systematic_yiggle_sugar_soft()
    {
        // [AC-yas-version-bust-1] F3: the first tier decides; "Yiggle - Sugar Soft" is a tier further.
        BodyOption[] options = [O("Sugar"), O("Sugar Soft"), O("Cupcake"), O("Cupcake Soft"),
                                O("Yiggle - Sugar"), O("Yiggle - Sugar Soft"), O("Yiggle - Cupcake"), O("Yiggle - Cupcake Soft")];
        var rigs = new Rigs("Yiggle - Sugar", "Yiggle - Sugar Soft", "Yiggle - Cupcake", "Yiggle - Cupcake Soft");

        var r = YasVersion.Find(options, options[0], "_top", rigs.Of);
        Assert.Equal("Yiggle - Sugar", r.Yas!.Name);
        Assert.DoesNotContain("Yiggle - Sugar Soft", rigs.Read);
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-1")]
    public void Two_survivors_of_the_marker_filter_in_the_deciding_tier_are_ambiguous()
    {
        // [EDGE-yas-version-bust-1]
        BodyOption[] options = [O("Sugar"), O("Cupcake"), O("Yiggle Sugar"), O("Yiggle Cupcake"), O("YAS Sugar"), O("YAS Cupcake")];
        var r = YasVersion.Find(options, options[0], "_top", new Rigs("Yiggle Sugar", "Yiggle Cupcake", "YAS Sugar", "YAS Cupcake").Of);

        Assert.Equal(YasVersion.Kind.Ambiguous, r.Kind);
        Assert.Equal(["Yiggle Sugar", "YAS Sugar"], r.Tied!.Select(t => t.Name).Order(StringComparer.Ordinal).Reverse());
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-3")]
    public void Unreadable_bones_give_unreadable_not_pending()
    {
        // [EDGE-yas-version-bust-3]
        Assert.Equal(YasVersion.Kind.Unreadable, YasVersion.Find(Lava, Named("Sugar"), "_top", _ => null).Kind);
        var candidatesUnread = YasVersion.Find(Lava, Named("Sugar"), "_top", o => o.Name == "Sugar" ? PlainChest : null);
        Assert.Equal(YasVersion.Kind.Unreadable, candidatesUnread.Kind);
        // A result of any kind is an answer: the Studio does not wait on it.
        Assert.False(StudioYas.Pending(new Dictionary<string, List<BodyOption>> { ["_top"] = [Named("Sugar")] },
                                       (_, o) => candidatesUnread, box: true));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-8")]
    public void Chest_entries_default_data_and_single_options_are_not_looked_up()
    {
        // [EDGE-yas-version-bust-8]
        var rigs = new Rigs();
        var shape = new BodyOption("Chest", "", "Shape A", "common/1/c0201e0000_top.mdl" + BodySizeCatalog.ShapeMark + "A", Top, "_top");
        var ownBody = new BodyOption(BodySizeCatalog.DefaultGroupName, "", BodySizeCatalog.DefaultSizeName, "c.mdl", Top, "_top");
        Assert.Equal(YasVersion.Kind.NotLooked, YasVersion.Find([shape], shape, "_top", rigs.Of).Kind);
        Assert.Equal(YasVersion.Kind.NotLooked, YasVersion.Find([ownBody], ownBody, "_top", rigs.Of).Kind);
        Assert.Empty(rigs.Read);

        var single = O("Sugar");
        Assert.Equal(YasVersion.Kind.None, YasVersion.Find([single], single, "_top", new Rigs().Of).Kind);
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-10")]
    public void Plain_siblings_are_never_chosen_and_soft_is_not_cupcake()
    {
        // [EDGE-yas-version-bust-10]
        Assert.Equal("Yiggle - Cupcake", YasVersion.Find(Lava, Named("Cupcake"), "_top", LavaRigs().Of).Yas!.Name);
        // Only plain siblings add words: none.
        BodyOption[] plainOnly = [O("Sugar"), O("Buff - Sugar"), O("Cupcake"), O("Buff - Cupcake")];
        Assert.Equal(YasVersion.Kind.None, YasVersion.Find(plainOnly, plainOnly[0], "_top", new Rigs().Of).Kind);
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-11")]
    public void Mens_body_without_yiggle_has_none()
    {
        // [EDGE-yas-version-bust-11] TBSE-like chests: IVCS everywhere, never iv_c_mune — no chest is YAS by the chest rule.
        string[] ivcs = ["j_mune_l", "iv_kyokin_phys_l", "iv_shiri_l"];
        BodyOption[] tbse = [O("Chest"), O("Chest Buff"), O("Pecs"), O("Pecs Buff")];
        Assert.Equal(YasVersion.Kind.None, YasVersion.Find(tbse, tbse[0], "_top", _ => ivcs).Kind);
        Assert.False(StudioYas.Applies("0101"));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-27")]
    public void One_word_generic_picks_match_only_a_systematic_marker()
    {
        // [EDGE-yas-version-bust-27]
        BodyOption[] gen = [O("A"), O("Gen A"), O("Gen B"), O("Default"), O("Default Plus")];
        var rigs = new Rigs("Gen A", "Gen B", "Default Plus");
        Assert.Equal(YasVersion.Kind.None, YasVersion.Find(gen, gen[0], "_top", rigs.Of).Kind);
        Assert.Equal(YasVersion.Kind.None, YasVersion.Find(gen, gen[3], "_top", rigs.Of).Kind);

        BodyOption[] typed = [O("A"), O("B"), O("Yiggle - Type A"), O("Yiggle - Type B")];
        var r = YasVersion.Find(typed, typed[0], "_top", new Rigs("Yiggle - Type A", "Yiggle - Type B").Of);
        Assert.Equal("Yiggle - Type A", r.Yas!.Name);
        Assert.Equal("yiggle type", r.Marker);
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-33")]
    public void A_deciding_tier_with_no_systematic_survivor_is_none_and_later_tiers_are_not_read()
    {
        // [EDGE-yas-version-bust-33] "Odd Sugar" is YAS but no other size has an "Odd" version; "Yiggle - X Sugar" is a
        // tier further.
        BodyOption[] options = [O("Sugar"), O("Cupcake"), O("Odd Sugar"), O("Yiggle X Sugar"), O("Yiggle X Cupcake")];
        var rigs = new Rigs("Odd Sugar", "Yiggle X Sugar", "Yiggle X Cupcake");

        Assert.Equal(YasVersion.Kind.None, YasVersion.Find(options, options[0], "_top", rigs.Of).Kind);
        Assert.DoesNotContain("Yiggle X Sugar", rigs.Read);
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-30")]
    public void Chest_rig_needs_a_weighted_iv_c_mune()
    {
        // [EDGE-yas-version-bust-30]
        Assert.False(YasVersion.Rig("_top", ["iv_shiri_l", "ya_daitai_phys_l", "j_mune_l"]));
        Assert.True(YasVersion.Rig("_top", ["iv_c_mune_r"]));
        // Legs: a YAS physics bone, never an IVCS one alone — plain NSFW legs weight IVCS genital and buttock bones.
        Assert.True(YasVersion.Rig("_dwn", ["j_kosi", "ya_daitai_phys_l"]));
        Assert.False(YasVersion.Rig("_dwn", ["j_kosi", "iv_shiri_l", "iv_kintama_phys_l"]));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-3")]
    public void An_unreadable_size_in_the_deciding_tier_stops_the_lookup()
    {
        // [EDGE-yas-version-bust-3] "Yiggle - Sugar" cannot be read: never swapped to the tier after it.
        BodyOption[] options = [O("Sugar"), O("Cupcake"), O("Yiggle - Sugar"), O("Yiggle - Cupcake"),
                                O("Yiggle - Sugar Soft"), O("Cupcake Soft"), O("Yiggle - Cupcake Soft")];
        var r = YasVersion.Find(options, options[0], "_top",
                                o => o.Name == "Yiggle - Sugar" ? null : o.Name.StartsWith("Yiggle", StringComparison.Ordinal) ? YasChest : PlainChest);
        Assert.Equal(YasVersion.Kind.Unreadable, r.Kind);
    }
}
