using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Proteus.Tests;

/// <summary>The rig half of the kept-on-own acceptance (<see cref="MultiBodyMeasure.JudgeRig"/>), on outcomes built by hand.</summary>
public class MultiBodyMeasureTests
{
    private static readonly MultiBodyMeasure.Bust OnIv = new(1f, 0f, 1f, 0f, 0f);

    private static HashSet<string> Set(params string[] bones) => new(bones, StringComparer.Ordinal);

    private static MultiBodyMeasure.Outcome Outcome(string what, string[] targets, string[] named, string[] weighted,
                                                    MultiBodyMeasure.Bust? cloth = null)
        => new(what, [], 0f, 0, 0, 0, 0, 0, 0, named.Length, true, cloth ?? OnIv, OnIv, [], [])
        {
            Named = Set(named),
            Weighted = Set(weighted),
            TargetBones = Set(targets),
        };

    // Yiggle's chest names iv_c_mune, not j_mune; Tre's legs name YAS bones.
    private static readonly string[] Yiggle = ["j_kosi", "j_sebo_c", "iv_c_mune_l", "iv_c_mune_r"];
    private static readonly string[] TreLegs = ["j_kosi", "iv_kougan_l", "iv_nitoukin_l"];
    private static readonly string[] Both = [.. Yiggle, .. TreLegs];

    private static MultiBodyMeasure.Outcome B1 => Outcome("B1", Yiggle, [.. Yiggle, "j_mune_l", "j_mune_r"], Yiggle);
    private static MultiBodyMeasure.Outcome B2 => Outcome("B2", ["j_kosi", "j_mune_l", "j_mune_r", .. TreLegs], ["j_kosi", "j_mune_l", "j_mune_r", .. TreLegs], TreLegs);

    [Fact]
    [Trait("Plan", "AC-keep-own-body-8")]
    [Trait("Plan", "EDGE-keep-own-body-17")]
    public void A_refit_on_both_rigs_with_nothing_stray_passes()
    {
        var c = Outcome("C", Both, [.. Both, "j_mune_l", "j_mune_r"], Both);
        Assert.Empty(MultiBodyMeasure.JudgeRig(c, B1, B2, Set()));
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-8")]
    [Trait("Plan", "EDGE-keep-own-body-26")]
    public void Reading_yiggle_with_any_j_mune_weight_fails()
    {
        // 1% of one vertex's weight on j_mune_l in the band is still weight on a bone neither target has.
        var c = Outcome("C", Both, [.. Both, "j_mune_l"], [.. Both, "j_mune_l"]);
        Assert.Contains(MultiBodyMeasure.JudgeRig(c, B1, B2, Set()), f => f.Contains("j_mune_l"));
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-8")]
    [Trait("Plan", "EDGE-keep-own-body-26")]
    public void J_mune_in_the_authored_table_but_in_neither_made_for_file_is_not_the_garments_own()
    {
        var own = MultiBodyMeasure.OwnBones(Set("j_mune_l", "n_skirt_a"), [Set(Yiggle), Set(TreLegs)]);
        Assert.Equal(Set("n_skirt_a"), own);
        var c = Outcome("C", Both, [.. Both, "j_mune_l"], [.. Both, "j_mune_l"]);
        Assert.NotEmpty(MultiBodyMeasure.JudgeRig(c, B1, B2, own));
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-8")]
    [Trait("Plan", "EDGE-keep-own-body-17")]
    public void A_garments_own_bone_in_no_body_table_passes()
    {
        var own = MultiBodyMeasure.OwnBones(Set("n_skirt_a", "j_kosi"), [Set(Yiggle), Set(TreLegs)]);
        var c = Outcome("C", Both, [.. Both, "n_skirt_a"], [.. Both, "n_skirt_a"]);
        // The garment's own bone goes through every refit of it: each baseline names it too.
        var b1 = Outcome("B1", Yiggle, [.. Yiggle, "n_skirt_a"], [.. Yiggle, "n_skirt_a"]);
        var b2 = Outcome("B2", TreLegs, [.. TreLegs, "n_skirt_a"], [.. TreLegs, "n_skirt_a"]);
        Assert.Empty(MultiBodyMeasure.JudgeRig(c, b1, b2, own));
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-8")]
    public void OwnBones_takes_only_authored_bones_in_no_table_and_of_no_body_family()
    {
        var own = MultiBodyMeasure.OwnBones(Set("n_skirt_a", "j_kosi", "iv_c_mune_l", "j_mune_r", "iv_kougan_l", "n_hair"),
                                            [Set("j_kosi"), Set("iv_kougan_l"), Set("n_hair")]);
        Assert.Equal(Set("n_skirt_a"), own);
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-8")]
    [Trait("Plan", "EDGE-keep-own-body-17")]
    public void A_bone_named_only_by_the_legs_baselines_chest_target_fails()
    {
        // B2's chest names j_mune within its own targets, so it is not outside there: C naming it outside its own fails.
        var c = Outcome("C", Both, [.. Both, "j_mune_l"], Both);
        var b1 = Outcome("B1", Yiggle, Yiggle, Yiggle);
        Assert.Contains(MultiBodyMeasure.JudgeRig(c, b1, B2, Set()), f => f.Contains("names outside"));
        // Named outside by B1 too: allowed.
        Assert.Empty(MultiBodyMeasure.JudgeRig(c, B1, B2, Set()));
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-8")]
    public void Bust_weight_off_iv_c_mune_fails()
    {
        var c = Outcome("C", Both, Both, Both, cloth: new MultiBodyMeasure.Bust(1f, 0.1f, 0.9f, 0f, 0f));
        Assert.Contains(MultiBodyMeasure.JudgeRig(c, B1, B2, Set()), f => f.Contains("cloth bust"));
        var none = Outcome("C", Both, Both, Both, cloth: default(MultiBodyMeasure.Bust));
        Assert.Contains(MultiBodyMeasure.JudgeRig(none, B1, B2, Set()), f => f.Contains("cloth bust"));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-17")]
    public void StrayWeighted_and_NamedOutside_read_against_the_outcomes_own_targets()
    {
        var c = Outcome("C", Yiggle, [.. Yiggle, "a", "b"], [.. Yiggle, "a"]);
        Assert.Equal(["a"], MultiBodyMeasure.StrayWeighted(c, Set()));
        Assert.Empty(MultiBodyMeasure.StrayWeighted(c, Set("a")));
        Assert.Equal(Set("a", "b"), MultiBodyMeasure.NamedOutside(c).ToHashSet());
    }
}
