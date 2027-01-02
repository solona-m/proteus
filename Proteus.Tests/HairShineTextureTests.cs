using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Proteus.Services.HairFlow;
using Xunit;
using static Proteus.Services.HairFlow.HairShineTexture;

namespace Proteus.Tests;

/// <summary>The Shine slider's texture: what changes in a hair's mask, and everything that must not.</summary>
public class HairShineTextureTests
{
    private const uint Bgra8 = 0x1450, Bc3 = 0x3431, Bc7 = 0x6432;

    /// <summary>A stand-in for the block codec: a block holds one colour, in its first four bytes. Exact both ways.</summary>
    private static readonly Codec Blocks = new(
        (_, src, w, h) =>
        {
            var rgba = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                Array.Copy(src, (y / 4 * (w / 4) + x / 4) * 16, rgba, (y * w + x) * 4, 4);
            return rgba;
        },
        (rgba, w, h) =>
        {
            var to = new byte[w / 4 * (h / 4) * 16];
            for (int by = 0; by < h / 4; by++)
            for (int bx = 0; bx < w / 4; bx++)
                Array.Copy(rgba, (by * 4 * w + bx * 4) * 4, to, (by * (w / 4) + bx) * 16, 4);
            return to;
        });

    private static int Size(uint format, int w, int h) => (int)TextureLoader.Mip0ByteSize(format, w, h);

    /// <summary>A texture with its levels packed one after another; each holds (red, green, blue, alpha) varied a little.</summary>
    private static byte[] Tex(uint format, int w, int h, int mips, (byte R, byte G, byte B, byte A)? flat = null)
    {
        var sizes = Enumerable.Range(0, mips).Select(i => Size(format, Math.Max(1, w >> i), Math.Max(1, h >> i))).ToArray();
        var tex = new byte[80 + sizes.Sum()];
        BinaryPrimitives.WriteUInt32LittleEndian(tex, 0x00800000);
        BinaryPrimitives.WriteUInt32LittleEndian(tex.AsSpan(4), format);
        BinaryPrimitives.WriteUInt16LittleEndian(tex.AsSpan(8), (ushort)w);
        BinaryPrimitives.WriteUInt16LittleEndian(tex.AsSpan(10), (ushort)h);
        BinaryPrimitives.WriteUInt16LittleEndian(tex.AsSpan(12), 1);
        tex[14] = (byte)mips;
        tex[15] = 1;
        int at = 80, step = format == Bgra8 ? 4 : 16;
        for (int i = 0; i < mips; at += sizes[i++])
        {
            BinaryPrimitives.WriteUInt32LittleEndian(tex.AsSpan(28 + i * 4), (uint)at);
            for (int p = at; p < at + sizes[i]; p += step)
            {
                var c = flat ?? ((byte)(120 + p % 40), (byte)(80 + p % 50), (byte)(p % 251), (byte)(p % 241));
                byte[] px = format == Bgra8 ? [c.B, c.G, c.R, c.A] : [c.R, c.G, c.B, c.A];
                px.CopyTo(tex, p);
            }
        }
        return tex;
    }

    private static IEnumerable<(byte R, byte G, byte B, byte A)> Colours(byte[] tex, int from = 80, int? to = null)
    {
        bool raw = BinaryPrimitives.ReadUInt32LittleEndian(tex.AsSpan(4)) == Bgra8;
        for (int p = from; p < (to ?? tex.Length); p += raw ? 4 : 16)
            yield return raw ? (tex[p + 2], tex[p + 1], tex[p], tex[p + 3]) : (tex[p], tex[p + 1], tex[p + 2], tex[p + 3]);
    }

    private static void SetOffset(byte[] tex, int level, int at) => BinaryPrimitives.WriteUInt32LittleEndian(tex.AsSpan(28 + level * 4), (uint)at);

    [Theory]
    [Trait("Plan", "AC-hair-flow-brush-11")]
    [InlineData(Bgra8)]
    [InlineData(Bc7)]
    [InlineData(Bc3)]
    public void More_shine_lowers_green_and_raises_red_at_every_level(uint format)
    {
        var tex = Tex(format, 32, 16, 6);
        var half = Apply(tex, 50, Blocks);
        var full = Apply(tex, 100, Blocks);
        Assert.Equal((6, 6), (half.Levels, full.Levels));
        foreach (var (was, (mid, most)) in Colours(tex).Zip(Colours(half.Bytes!).Zip(Colours(full.Bytes!))))
        {
            Assert.True(most.G < mid.G && mid.G < was.G);
            Assert.True(most.R > mid.R && mid.R > was.R);
        }
    }

    [Theory]
    [Trait("Plan", "AC-hair-flow-brush-13")]
    [InlineData(Bgra8, Bgra8)]
    [InlineData(Bc7, Bc7)]
    [InlineData(Bc3, Bc7)]
    public void Blue_alpha_size_and_mips_are_kept(uint format, uint becomes)
    {
        var tex = Tex(format, 32, 32, 6);
        var original = (byte[])tex.Clone();
        var after = Apply(tex, 100, Blocks).Bytes!;
        Assert.Equal(original, tex);   // the author's bytes are never edited in place
        Assert.Equal(tex.Length, after.Length);
        Assert.Equal(becomes, BinaryPrimitives.ReadUInt32LittleEndian(after.AsSpan(4)));
        Assert.Equal(tex[..4], after[..4]);
        Assert.Equal(tex[8..80], after[8..80]);
        Assert.Equal(Colours(tex).Select(c => (c.B, c.A)), Colours(after).Select(c => (c.B, c.A)));
        Assert.Equal(tex, Apply(tex, 0, Blocks).Bytes!);   // the exact file
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-38")]
    public void Bad_or_unsupported_textures_are_refused()
    {
        var good = Tex(Bgra8, 16, 16, 1);
        byte[] With(Action<byte[]> change) { var t = (byte[])good.Clone(); change(t); return t; }
        Assert.Equal(Refusal.NotATexture, Apply([], 50, Blocks).Refused);
        Assert.Equal(Refusal.NotATexture, Apply(new byte[79], 50, Blocks).Refused);
        Assert.Equal(Refusal.NotATexture, Apply(With(t => t[2] = 0), 50, Blocks).Refused);      // not 2D
        Assert.Equal(Refusal.NotATexture, Apply(With(t => t[12] = 2), 50, Blocks).Refused);     // a volume
        Assert.Equal(Refusal.NotATexture, Apply(With(t => t[8] = 0), 50, Blocks).Refused);      // no width
        Assert.Equal(Refusal.NotATexture, Apply(With(t => t[14] = 14), 50, Blocks).Refused);    // more levels than the header holds
        foreach (uint format in new uint[] { 0x3420, 0x6230, 0x1440, 0x2460, 0, uint.MaxValue })
            Assert.Equal(Refusal.UnsupportedFormat, Apply(With(t => BinaryPrimitives.WriteUInt32LittleEndian(t.AsSpan(4), format)), 50, Blocks).Refused);
        Assert.Equal(Refusal.TooLarge, Apply(With(t => BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(8), 8193)), 50, Blocks).Refused);
        Assert.Equal(Refusal.Damaged, Apply(good[..^1], 50, Blocks).Refused);
        Assert.Equal(Refusal.Damaged, Apply(With(t => SetOffset(t, 0, 0)), 50, Blocks).Refused);   // over the header
        Assert.Equal(Refusal.Damaged, Apply(With(t => SetOffset(t, 0, -1)), 50, Blocks).Refused);
        Assert.Equal(Refusal.Damaged, Apply(Tex(Bc7, 16, 16, 1), 50, Blocks with { Decode = (_, _, _, _) => null }).Refused);
        Assert.Equal(Refusal.Damaged, Apply(Tex(Bc7, 16, 16, 1), 50, Blocks with { EncodeBc7 = (_, _, _) => [] }).Refused);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-38")]
    public void Only_sound_levels_are_edited_when_no_chain_fits()
    {
        // Level 1 is missing altogether: the file ends with level 0.
        var tex = Tex(Bc7, 32, 32, 1);
        tex[14] = 2;
        SetOffset(tex, 1, 99999);
        var result = Apply(tex, 100, Blocks);
        Assert.Equal((1, 2, Refusal.None), (result.Levels, result.LevelsInFile, result.Refused));
        Assert.Equal(tex[8..80], result.Bytes![8..80]);

        // As BC3 the level left behind would read as noise under the new format code.
        BinaryPrimitives.WriteUInt32LittleEndian(tex.AsSpan(4), Bc3);
        Assert.Equal(Refusal.Damaged, Apply(tex, 100, Blocks).Refused);
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-flow-brush-54")]
    [InlineData(false)]
    [InlineData(true)]
    public void Wrong_offsets_use_the_packed_chain_and_keep_the_header(bool overlapping)
    {
        var tex = Tex(Bc7, 64, 64, 7);
        // What an uncompressed texture's offsets would be; or a level starting inside the one before.
        int at = 80;
        for (int i = 1; i < 7 && !overlapping; i++) SetOffset(tex, i, at += Size(Bgra8, 64 >> (i - 1), 64 >> (i - 1)));
        if (overlapping) SetOffset(tex, 1, 96);
        var result = Apply(tex, 100, Blocks);
        Assert.Equal(7, result.Levels);
        Assert.Equal(tex[..80], result.Bytes![..80]);
        Assert.All(Colours(tex).Zip(Colours(result.Bytes)), p => Assert.True(p.Second.G < p.First.G));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-66")]
    public void A_cut_short_chain_edits_whole_levels_and_keeps_the_tail()
    {
        var tex = Tex(Bc7, 64, 64, 7);
        for (int i = 1; i < 7; i++) SetOffset(tex, i, 1_000_000 + i * 1000);
        tex = tex[..^24];   // the last level gone, and half of the one before
        var result = Apply(tex, 100, Blocks);
        Assert.Equal((5, 7), (result.Levels, result.LevelsInFile));
        Assert.Equal(tex[^8..], result.Bytes![^8..]);
        Assert.Equal(tex.Length, result.Bytes.Length);
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-flow-brush-39")]
    [InlineData(Bgra8, 10, 6, 4)]
    [InlineData(Bc7, 10, 6, 4)]
    [InlineData(Bc7, 1, 64, 7)]
    public void Tiny_mips_and_odd_sizes_keep_the_length(uint format, int w, int h, int mips)
    {
        var tex = Tex(format, w, h, mips);
        var result = Apply(tex, 100, Blocks);
        Assert.Equal((mips, tex.Length), (result.Levels, result.Bytes!.Length));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-40")]
    public void One_colour_mask_keeps_its_size()
    {
        var tex = Tex(Bgra8, 16, 16, 1, (143, 97, 200, 255));
        var after = Apply(tex, 100, Blocks).Bytes!;
        Assert.Equal(tex.Length, after.Length);
        var c = Assert.Single(Colours(after).Distinct());
        Assert.Equal((200, 255), (c.B, c.A));
        Assert.InRange(c.G, 38, 40);
        Assert.InRange(c.R, 212, 216);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-48")]
    public void Red_at_or_near_zero_stays_low()
    {
        foreach (int percent in new[] { 0, 1, 50, 100 })
        {
            var red = Curve(percent).Red;
            Assert.Equal(0, red[0]);
            Assert.InRange(red[1], 1, 3);
            Assert.InRange(red[8], 8, 24);
            Assert.Equal(255, red[255]);
            for (int v = 1; v < 256; v++) Assert.True(red[v] >= red[v - 1] && red[v] >= v);   // in order, never duller
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-61")]
    public void Green_is_never_raised()
    {
        for (int percent = 0; percent <= 100; percent++)
        {
            var green = Curve(percent).Green;
            for (int v = 0; v < 256; v++)
            {
                Assert.True(green[v] <= v);
                if (v <= 20) Assert.Equal(v, green[v]);
                else Assert.True(green[v] >= 20);
            }
        }
        var (red, same) = Curve(0);
        Assert.Equal(Enumerable.Range(0, 256).Select(v => (byte)v), red);
        Assert.Equal(Enumerable.Range(0, 256).Select(v => (byte)v), same);
    }
}
