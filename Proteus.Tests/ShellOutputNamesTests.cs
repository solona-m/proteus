using System.Text.RegularExpressions;
using Proteus.Interop;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Every second-skin output is named by its content, so the game can never be served a model or texture it loaded
/// from the same file earlier (the a0053/ril shell drawn on the a0081/nek host, 2026-11-29). These pin the name
/// shapes and the parsers the live-handle readers rely on.
/// </summary>
public class ShellOutputNamesTests
{
    private const string Hex = "0123456789abcdef";

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-1")]
    public void Model_name_differs_for_different_bytes_at_the_same_host_index()
    {
        // [AC-shell-content-addressed-1] Host 1 carrying the ring's shell, then the necklace's.
        var ring = ShellOutputNames.Model(1, ShellOutputNames.ContentHash([1, 2, 3, 4]));
        var necklace = ShellOutputNames.Model(1, ShellOutputNames.ContentHash([5, 6, 7, 8]));
        Assert.NotEqual(ring, necklace);
        Assert.Matches("^secondskin_1_[0-9a-f]{16}\\.mdl$", ring);
        Assert.Matches("^secondskin_1_[0-9a-f]{16}\\.mdl$", necklace);
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-4")]
    public void Model_names_differ_by_host_index_for_identical_bytes()
    {
        // [EDGE-shell-content-addressed-4]
        var h = ShellOutputNames.ContentHash([9, 9, 9]);
        Assert.NotEqual(ShellOutputNames.Model(0, h), ShellOutputNames.Model(1, h));
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-2")]
    public void Same_bytes_same_name_and_every_builder_embeds_the_hash()
    {
        // [AC-shell-content-addressed-2]
        byte[] a = [1, 2, 3], b = [1, 2, 4];
        Assert.Equal(ShellOutputNames.ContentHash(a), ShellOutputNames.ContentHash((byte[])a.Clone()));
        Assert.NotEqual(ShellOutputNames.ContentHash(a), ShellOutputNames.ContentHash(b));

        ulong h = 0xDEADBEEF12345678ul;
        Assert.Equal("ss_c_deadbeef12345678.mtrl", ShellOutputNames.Material('c', h));
        Assert.Equal("ss_c_mask_deadbeef12345678.tex", ShellOutputNames.Texture('c', "mask", h));
        Assert.Equal("effect_rir_deadbeef12345678.avfx", ShellOutputNames.Effect("rir", h));
        Assert.Equal(@"E:\P\textures\ct_c_0_deadbeef12345678.tex", ShellOutputNames.PackCopy(@"E:\P\textures\ct_c_0", h));

        foreach (var ss in new[] { ShellOutputNames.Material('c', h), ShellOutputNames.Texture('c', "id", h) })
        {
            Assert.Equal('c', ss[3]);
            Assert.Equal('_', ss[4]);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-5")]
    public void Texture_name_follows_content_not_letter_history()
    {
        // [EDGE-shell-content-addressed-5] Same letter and slot: the bytes decide the file.
        Assert.NotEqual(ShellOutputNames.Texture('a', "norm", 1), ShellOutputNames.Texture('a', "norm", 2));
        Assert.Equal(ShellOutputNames.Texture('a', "norm", 7), ShellOutputNames.Texture('a', "norm", 7));
    }

    [Fact]
    [Trait("Plan", "EDGE-shell-content-addressed-6")]
    public void Material_name_depends_only_on_its_bytes()
    {
        // [EDGE-shell-content-addressed-6] No dependency on its textures: Penumbra re-identifies materials per reload.
        byte[] mtrl = [3, 1, 4, 1, 5, 9];
        Assert.Equal(ShellOutputNames.Material('b', ShellOutputNames.ContentHash(mtrl)),
                     ShellOutputNames.Material('b', ShellOutputNames.ContentHash((byte[])mtrl.Clone())));
    }

    [Theory]
    [Trait("Plan", "AC-shell-content-addressed-6")]
    [Trait("Plan", "EDGE-shell-content-addressed-14")]
    [InlineData("ss_c.mtrl", "ss_c", "")]
    [InlineData("ss_c_" + Hex + ".mtrl", "ss_c", "")]
    [InlineData("ss_c_id.tex", "ss_c", "id")]
    [InlineData("ss_c_norm_" + Hex + ".tex", "ss_c", "norm")]
    [InlineData("ss_c_mask_" + Hex + ".tex", "ss_c", "mask")]
    [InlineData("SS_C_0123456789ABCDEF.MTRL", "ss_c", "")]
    [InlineData("ss_7_catc_" + Hex + ".tex", "ss_7", "catc")]
    public void TryShellStem_accepts_every_form(string leaf, string stem, string slot)
    {
        // [AC-shell-content-addressed-6] [EDGE-shell-content-addressed-14]
        Assert.True(ShellOutputNames.TryShellSlot(leaf, out var s, out var sl));
        Assert.Equal(stem, s);
        Assert.Equal(slot, sl);
        Assert.Equal(stem, ShellOutputNames.ShellKeyOf(leaf));
    }

    [Theory]
    [Trait("Plan", "AC-shell-content-addressed-6")]
    [InlineData("mt_c0201a0081_nek_c.mtrl")]
    [InlineData("ss_.mtrl")]
    [InlineData("ss_cc.mtrl")]
    [InlineData("ss_c_0123.mtrl")]
    [InlineData("ss_c.tex")]
    [InlineData("ss_c_a_b_c.tex")]
    [InlineData("secondskin_1_" + Hex + ".mdl")]
    [InlineData("")]
    public void TryShellStem_rejects_everything_else(string leaf)
    {
        // [AC-shell-content-addressed-6]
        Assert.False(ShellOutputNames.TryShellStem(leaf, out _));
        Assert.Equal(leaf, ShellOutputNames.ShellKeyOf(leaf));
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-6")]
    public void Hashed_material_leaf_keeps_the_letter_for_MaxLetter()
    {
        // [AC-shell-content-addressed-6]
        Assert.Equal('a', ColorTableHighlighter.MaxLetter(["ss_3_" + Hex + ".mtrl", "ss_a_" + Hex + ".mtrl"]));
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-6")]
    [Trait("Plan", "EDGE-shell-content-addressed-14")]
    public void SameKeys_compares_by_stem_across_renames()
    {
        // [AC-shell-content-addressed-6] [EDGE-shell-content-addressed-14] A pinned Glow survives a colour edit's rename.
        var pinned = new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase) { "ss_c", "ss_d" };
        Assert.True(ShellOutputNames.SameKeys(pinned, ["ss_c_1111111111111111.mtrl", "ss_d.mtrl"]));
        Assert.True(ShellOutputNames.SameKeys(pinned, ["ss_c_2222222222222222.mtrl", "ss_c.mtrl", "ss_d_" + Hex + ".mtrl"]));
        Assert.False(ShellOutputNames.SameKeys(pinned, ["ss_c_1111111111111111.mtrl"]));                 // ss_d missing
        Assert.False(ShellOutputNames.SameKeys(pinned, ["ss_c.mtrl", "ss_d.mtrl", "ss_e.mtrl"]));        // extra
        Assert.Same(ShellOutputNames.ShellKeyOf("ss_c_" + Hex + ".mtrl"), ShellOutputNames.ShellKeyOf("SS_C.MTRL")); // interned
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-2")]
    public void Writer_salt_moves_with_the_encoder_and_compression()
    {
        // [AC-shell-content-addressed-2]
        var none = ShellOutputNames.TextureWriterSalt(false, true);
        Assert.Equal(none, ShellOutputNames.TextureWriterSalt(false, false));   // uncompressed: no encoder ran
        Assert.NotEqual(none, ShellOutputNames.TextureWriterSalt(true, true));
        Assert.NotEqual(ShellOutputNames.TextureWriterSalt(true, true), ShellOutputNames.TextureWriterSalt(true, false));
    }

    [Fact]
    [Trait("Plan", "AC-shell-content-addressed-2")]
    public void Names_carry_sixteen_lowercase_hex()
    {
        // [AC-shell-content-addressed-2]
        Assert.Matches(new Regex("_[0-9a-f]{16}\\.tex$"), ShellOutputNames.Texture('z', "norm", ulong.MaxValue));
        Assert.Matches(new Regex("_0000000000000001\\.mtrl$"), ShellOutputNames.Material('z', 1));
    }
}
