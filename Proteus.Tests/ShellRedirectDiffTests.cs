using System;
using System.Collections.Generic;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Change detection for content-addressed shell output: the redirect map just built against the one last published.
/// A revert to files still on disk writes nothing, so only the map shows the change.
/// </summary>
public class ShellRedirectDiffTests
{
    private const string Nek = "chara/accessory/a0081/model/c0201a0081_nek.mdl";
    private const string Mat = "chara/accessory/a0081/material/v0006/mt_c0201a0081_nek_c.mtrl";
    private const string Tex = "chara/accessory/a0081/texture/ss_c_norm.tex";

    private static Dictionary<string, string> Map(params (string K, string V)[] kv)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in kv) d[k] = v;
        return d;
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-3")]
    [Trait("Plan", "EDGE-shell-content-addressed-2")]
    public void Revert_to_an_earlier_model_file_is_a_model_change()
    {
        // [AC-shell-content-addressed-3] [EDGE-shell-content-addressed-2]
        var r = ShellRedirectDiff.Compare(Map((Nek, @"models\secondskin_1_bbbbbbbbbbbbbbbb.mdl")),
                                          Map((Nek, @"models\secondskin_1_aaaaaaaaaaaaaaaa.mdl")));
        Assert.True(r.ModelChanged);
        Assert.True(r.AnyChanged);
        Assert.Contains(Nek, r.FirstChange);
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-3")]
    public void Material_or_texture_only_change_is_not_a_model_change()
    {
        // [AC-shell-content-addressed-3]
        var before = Map((Nek, @"models\secondskin_1_aaaaaaaaaaaaaaaa.mdl"), (Mat, @"materials\ss_c_1111111111111111.mtrl"),
                         (Tex, @"textures\ss_c_norm_1111111111111111.tex"));
        var after = Map((Nek, @"models\secondskin_1_aaaaaaaaaaaaaaaa.mdl"), (Mat, @"materials\ss_c_2222222222222222.mtrl"),
                        (Tex, @"textures\ss_c_norm_2222222222222222.tex"));
        var r = ShellRedirectDiff.Compare(before, after);
        Assert.False(r.ModelChanged);
        Assert.True(r.AnyChanged);
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-4")]
    [Trait("Plan", "EDGE-shell-content-addressed-3")]
    public void Identical_maps_report_nothing()
    {
        // [AC-shell-content-addressed-4] [EDGE-shell-content-addressed-3] Separator and case differences are no change.
        var before = Map((Nek, @"models\secondskin_1_aaaaaaaaaaaaaaaa.mdl"), (Mat, @"materials\ss_c_1111111111111111.mtrl"));
        var after = Map((Nek.ToUpperInvariant(), "models/SECONDSKIN_1_AAAAAAAAAAAAAAAA.mdl"),
                        (Mat, "materials/ss_c_1111111111111111.mtrl"));
        var r = ShellRedirectDiff.Compare(before, after);
        Assert.False(r.ModelChanged);
        Assert.False(r.AnyChanged);
        Assert.Null(r.FirstChange);
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-1")]
    public void Same_game_path_new_file_is_a_model_change()
    {
        // [EDGE-shell-content-addressed-1] Host 1 moves from the ring's shell to the necklace's.
        var r = ShellRedirectDiff.Compare(
            Map(("chara/accessory/a0053/model/c0201a0053_ril.mdl", @"models\secondskin_1_aaaaaaaaaaaaaaaa.mdl")),
            Map((Nek, @"models\secondskin_1_bbbbbbbbbbbbbbbb.mdl")));
        Assert.True(r.ModelChanged);
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-19")]
    public void Effect_file_change_is_a_model_change()
    {
        // [EDGE-shell-content-addressed-19]
        const string vfx = "chara/accessory/a0053/vfx/eff/va0001.avfx";
        var r = ShellRedirectDiff.Compare(Map((vfx, @"vfx\effect_rir_1111111111111111.avfx")),
                                          Map((vfx, @"vfx\effect_rir_2222222222222222.avfx")));
        Assert.True(r.ModelChanged);
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-21")]
    public void Null_or_empty_previous_is_a_change()
    {
        // [EDGE-shell-content-addressed-21]
        var cur = Map((Nek, @"models\secondskin_1_aaaaaaaaaaaaaaaa.mdl"));
        Assert.True(ShellRedirectDiff.Compare(null, cur).ModelChanged);
        Assert.True(ShellRedirectDiff.Compare(Map(), cur).ModelChanged);
        Assert.True(ShellRedirectDiff.Compare(cur, Map()).ModelChanged);   // removed
        Assert.False(ShellRedirectDiff.Compare(null, Map()).AnyChanged);
    }
}
