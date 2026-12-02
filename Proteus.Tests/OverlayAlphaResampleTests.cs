using System;
using System.IO;
using System.Linq;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Overlay art resampled with alpha-weighted RGB (plan overlay-alpha-resample): the colour stored under transparent
/// texels must not bleed into an edge when an overlay is resized to its sheet. Synthetic fixtures mirror the reporting
/// creator's file (thin strokes, a 255 core and a ~0.6 rim, transparent texels (0,0,0,0)); their files are not committed.
/// </summary>
public class OverlayAlphaResampleTests
{
    // ── fixtures ─────────────────────────────────────────────────────────────

    /// <summary>Thin strokes on transparent black: alpha 255 core, alpha 153 rim, RGB per stroke.</summary>
    private static byte[] Strokes(int size, Func<int, (byte R, byte G, byte B)> colourOf)
    {
        var px = new byte[size * size * 4];
        int k = 0;
        void Put(int x, int y, byte a, (byte R, byte G, byte B) c)
        {
            if (x < 0 || y < 0 || x >= size || y >= size) return;
            int i = (y * size + x) * 4;
            if (px[i + 3] >= a) return;   // a core already there wins over a rim
            px[i] = c.R; px[i + 1] = c.G; px[i + 2] = c.B; px[i + 3] = a;
        }
        // Horizontal, vertical and diagonal strokes of widths 1–3, spread over the sheet.
        for (int s = 0; s < 12; s++, k++)
        {
            var c = colourOf(k);
            int width = 1 + s % 3;
            int ox = (s * 37) % (size - 40) + 8, oy = (s * 53) % (size - 40) + 8;
            for (int t = 0; t < 30; t++)
            {
                int x = s % 3 == 0 ? ox + t : s % 3 == 1 ? ox : ox + t;
                int y = s % 3 == 0 ? oy : s % 3 == 1 ? oy + t : oy + t;
                for (int w = 0; w < width; w++)
                {
                    int cx = s % 3 == 1 ? x + w : x, cy = s % 3 == 1 ? y : y + w;
                    Put(cx, cy, 255, c);
                }
                // Antialiased rim one texel either side.
                if (s % 3 == 1) { Put(x - 1, y, 153, c); Put(x + width, y, 153, c); }
                else            { Put(x, y - 1, 153, c); Put(x, y + width, 153, c); }
            }
        }
        return px;
    }

    private static readonly (byte, byte, byte) FlatNormal = (127, 127, 255);
    private static readonly (byte, byte, byte) SlopedNormal = (170, 100, 250);

    private static byte[] NormalStrokes(int size) => Strokes(size, k => k % 2 == 0 ? FlatNormal : SlopedNormal);
    private static byte[] FlatStrokes(int size) => Strokes(size, _ => FlatNormal);

    private static byte[] Solid(int size, byte r, byte g, byte b, byte a)
    {
        var px = new byte[size * size * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = a; }
        return px;
    }

    private static byte[] Random(int w, int h, int seed, Func<System.Random, byte> alpha)
    {
        var rng = new System.Random(seed);
        var px = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i += 4)
        {
            px[i] = (byte)rng.Next(256); px[i + 1] = (byte)rng.Next(256); px[i + 2] = (byte)rng.Next(256);
            px[i + 3] = alpha(rng);
        }
        return px;
    }

    // ── the frozen pre-change kernels ────────────────────────────────────────

    /// <summary>
    /// FROZEN: a verbatim copy of <c>UVRemapService.ResizeBox</c> / <c>ResizeBilinear</c> (and the Auto kernel choice in
    /// <c>TextureLoader.Resample</c>) from <c>test</c> at 3fc81eba, before alpha weighting. The byte-identity tests compare
    /// against this, never against the new code's own straight branch. Do not edit.
    /// </summary>
    internal static class LegacyResize
    {
        public static byte[] Resample(byte[] src, int sw, int sh, int dw, int dh)
        {
            if (sw == dw && sh == dh) return src;
            return dw < sw || dh < sh ? Box(src, sw, sh, dw, dh) : Bilinear(src, sw, sh, dw, dh);
        }

        public static byte[] Box(byte[] src, int srcW, int srcH, int dstW, int dstH)
        {
            if (srcW == dstW && srcH == dstH) return src;
            var dst = new byte[Math.Max(0, dstW) * Math.Max(0, dstH) * 4];
            if (srcW <= 0 || srcH <= 0 || dstW <= 0 || dstH <= 0) return dst;
            for (int dy = 0; dy < dstH; dy++)
            {
                int y0 = (int)((long)dy * srcH / dstH);
                int y1 = (int)(((long)dy + 1) * srcH / dstH);
                if (y1 <= y0) y1 = y0 + 1;
                if (y1 > srcH) y1 = srcH;
                for (int dx = 0; dx < dstW; dx++)
                {
                    int x0 = (int)((long)dx * srcW / dstW);
                    int x1 = (int)(((long)dx + 1) * srcW / dstW);
                    if (x1 <= x0) x1 = x0 + 1;
                    if (x1 > srcW) x1 = srcW;
                    int r = 0, g = 0, b = 0, a = 0, n = 0;
                    for (int sy = y0; sy < y1; sy++)
                    {
                        int rowOff = sy * srcW * 4;
                        for (int sx = x0; sx < x1; sx++)
                        {
                            int si = rowOff + sx * 4;
                            r += src[si];
                            g += src[si + 1];
                            b += src[si + 2];
                            a += src[si + 3];
                            n++;
                        }
                    }
                    int di = (dy * dstW + dx) * 4;
                    dst[di]     = (byte)((r + n / 2) / n);
                    dst[di + 1] = (byte)((g + n / 2) / n);
                    dst[di + 2] = (byte)((b + n / 2) / n);
                    dst[di + 3] = (byte)((a + n / 2) / n);
                }
            }
            return dst;
        }

        public static byte[] Bilinear(byte[] src, int srcW, int srcH, int dstW, int dstH)
        {
            if (srcW == dstW && srcH == dstH) return src;
            var dst = new byte[dstW * dstH * 4];
            float xScale = (float)srcW / dstW;
            float yScale = (float)srcH / dstH;
            for (int dy = 0; dy < dstH; dy++)
            {
                for (int dx = 0; dx < dstW; dx++)
                {
                    float srcXf = Math.Clamp((dx + 0.5f) * xScale - 0.5f, 0, srcW - 1);
                    float srcYf = Math.Clamp((dy + 0.5f) * yScale - 0.5f, 0, srcH - 1);
                    int x1 = (int)srcXf, y1 = (int)srcYf;
                    int x2 = Math.Min(x1 + 1, srcW - 1), y2 = Math.Min(y1 + 1, srcH - 1);
                    float xf = srcXf - x1, yf = srcYf - y1;
                    int dstOff = (dy * dstW + dx) * 4;
                    for (int c = 0; c < 4; c++)
                    {
                        float topLeft     = src[(y1 * srcW + x1) * 4 + c];
                        float topRight    = src[(y1 * srcW + x2) * 4 + c];
                        float bottomLeft  = src[(y2 * srcW + x1) * 4 + c];
                        float bottomRight = src[(y2 * srcW + x2) * 4 + c];
                        dst[dstOff + c] = (byte)(topLeft     * (1 - xf) * (1 - yf)
                                               + topRight    * xf       * (1 - yf)
                                               + bottomLeft  * (1 - xf) * yf
                                               + bottomRight * xf       * yf
                                               + 0.5f);
                    }
                }
            }
            return dst;
        }
    }

    // ── AC-1 / AC-3: resize-then-blend equals blend-then-resize ──────────────

    public enum Blend { Compound, Replace }

    private static void Apply(Blend blend, byte[] dst, byte[] ov, int size)
    {
        if (blend == Blend.Compound) OverlayBlend.CompoundNormal(dst, ov, size, size);
        else OverlayBlend.AlphaComposite(dst, ov, size, size);
    }

    /// <summary>Max and mean |W−F| over region R, and the Auto control's mean over the same R.</summary>
    private static (int Max, double Mean, double AutoMean, int Count) Compare(Blend blend, int from, int to)
    {
        var ov = NormalStrokes(from);
        var flatFrom = Solid(from, 128, 128, 255, 255);
        Apply(blend, flatFrom, ov, from);
        var reference = LegacyResize.Resample(flatFrom, from, from, to, to);

        var weightedOv = TextureLoader.Resample(ov, from, from, to, to, ResampleFilter.AlphaWeighted);
        var autoOv     = TextureLoader.Resample(ov, from, from, to, to, ResampleFilter.Auto);
        var w = Solid(to, 128, 128, 255, 255);
        var a = Solid(to, 128, 128, 255, 255);
        Apply(blend, w, weightedOv, to);
        Apply(blend, a, autoOv, to);

        int max = 0, count = 0;
        long sum = 0, autoSum = 0;
        for (int p = 0; p < to * to; p++)
        {
            int i = p * 4;
            bool differsFromFlat = reference[i] != 128 || reference[i + 1] != 128 || reference[i + 2] != 255;
            if (weightedOv[i + 3] == 0 && !differsFromFlat) continue;
            count++;
            for (int c = 0; c < 3; c++)
            {
                int d = Math.Abs(w[i + c] - reference[i + c]);
                max = Math.Max(max, d);
                sum += d;
                autoSum += Math.Abs(a[i + c] - reference[i + c]);
            }
        }
        Assert.True(count > 0, "region R is empty — the fixture drew nothing");
        return (max, sum / (count * 3.0), autoSum / (count * 3.0), count);
    }

    [Fact]
    [Trait("Plan", "AC-overlay-alpha-resample-1")]
    public void Normal_only_overlay_upscaled_composites_like_source_resolution_compound() // [AC-overlay-alpha-resample-1]
    {
        var (max, mean, autoMean, _) = Compare(Blend.Compound, 256, 512);
        Assert.True(max <= 3, $"max {max}");
        Assert.True(mean <= 1, $"mean {mean:F2}");
        Assert.True(autoMean > 5, $"the Auto control should show the rim, mean {autoMean:F2}");
    }

    [Fact]
    [Trait("Plan", "AC-overlay-alpha-resample-1")]
    public void Normal_only_overlay_upscaled_composites_like_source_resolution_replace() // [AC-overlay-alpha-resample-1]
    {
        var (max, mean, autoMean, _) = Compare(Blend.Replace, 256, 512);
        Assert.True(max <= 3, $"max {max}");
        Assert.True(mean <= 1, $"mean {mean:F2}");
        Assert.True(autoMean > 5, $"the Auto control should show the rim, mean {autoMean:F2}");
    }

    [Theory]
    [Trait("Plan", "AC-overlay-alpha-resample-3")]
    [Trait("Plan", "EDGE-overlay-alpha-resample-6")]
    [InlineData(Blend.Compound)]
    [InlineData(Blend.Replace)]
    public void Shrunk_art_composites_like_source_resolution(Blend blend) // [AC-overlay-alpha-resample-3] [EDGE-overlay-alpha-resample-6]
    {
        var (max, mean, autoMean, _) = Compare(blend, 512, 256);
        Assert.True(max <= 3, $"max {max}");
        Assert.True(mean <= 1, $"mean {mean:F2}");
        Assert.True(autoMean > 5, $"the Auto control should show the rim, mean {autoMean:F2}");

        // One opaque red texel and three transparent black, boxed to one texel.
        var block = new byte[] { 255, 0, 0, 255,  0, 0, 0, 0,  0, 0, 0, 0,  0, 0, 0, 0 };
        var one = TextureLoader.Resample(block, 2, 2, 1, 1, ResampleFilter.AlphaWeighted);
        Assert.Equal(new byte[] { 255, 0, 0, 64 }, one);
        Assert.Equal(64, LegacyResize.Box(block, 2, 2, 1, 1)[3]);
    }

    [Theory]
    [Trait("Plan", "AC-overlay-alpha-resample-1")]
    [Trait("Plan", "EDGE-overlay-alpha-resample-5")]
    [InlineData(256, 512)]
    [InlineData(512, 256)]
    public void Flat_normal_stroke_edges_keep_flat_after_upscale(int from, int to) // [AC-overlay-alpha-resample-1] [EDGE-overlay-alpha-resample-5]
    {
        var ov = FlatStrokes(from);
        var weighted = TextureLoader.Resample(ov, from, from, to, to, ResampleFilter.AlphaWeighted);
        var auto = TextureLoader.Resample(ov, from, from, to, to, ResampleFilter.Auto);
        int autoLow = 0;
        for (int i = 0; i < weighted.Length; i += 4)
        {
            if (weighted[i + 3] == 0) continue;
            // Exact: every alpha>0 texel is weighted over taps that all carry (127,127,255), or straight over equal-alpha stroke.
            Assert.True(weighted[i] == 127 && weighted[i + 1] == 127 && weighted[i + 2] == 255,
                $"texel {i / 4}: ({weighted[i]},{weighted[i + 1]},{weighted[i + 2]}) at alpha {weighted[i + 3]}");
            if (auto[i] < 110) autoLow++;
        }
        Assert.True(autoLow > 0, "the Auto control should darken stroke edges below 110");
    }

    // ── AC-2: diffuse colour to the edge ─────────────────────────────────────

    [Theory]
    [Trait("Plan", "AC-overlay-alpha-resample-2")]
    [InlineData(256, 512)]
    [InlineData(512, 256)]
    [InlineData(300, 512)]
    public void Diffuse_stroke_keeps_its_colour_to_the_edge(int from, int to) // [AC-overlay-alpha-resample-2]
    {
        var ov = Strokes(from, _ => (255, 0, 0));
        var weighted = TextureLoader.Resample(ov, from, from, to, to, ResampleFilter.AlphaWeighted);
        var legacy = LegacyResize.Resample(ov, from, from, to, to);
        for (int i = 0; i < weighted.Length; i += 4)
        {
            Assert.Equal(legacy[i + 3], weighted[i + 3]);
            if (weighted[i + 3] == 0) continue;
            Assert.True(weighted[i] == 255 && weighted[i + 1] == 0 && weighted[i + 2] == 0,
                $"texel {i / 4}: ({weighted[i]},{weighted[i + 1]},{weighted[i + 2]}) at alpha {weighted[i + 3]}");
        }
    }

    // ── AC-4 / AC-6: byte identity against the frozen kernels ────────────────

    public static TheoryData<int, int, int, int> Ratios => new()
    {
        { 256, 256, 512, 512 }, { 512, 512, 256, 256 }, { 300, 300, 512, 512 }, { 512, 512, 300, 300 },
        { 256, 256, 384, 384 }, { 64, 128, 128, 128 }, { 97, 61, 40, 33 },
    };

    [Theory]
    [Trait("Plan", "AC-overlay-alpha-resample-4")]
    [Trait("Plan", "EDGE-overlay-alpha-resample-1")]
    [MemberData(nameof(Ratios))]
    public void Opaque_art_is_byte_identical_to_legacy(int sw, int sh, int dw, int dh) // [AC-overlay-alpha-resample-4] [EDGE-overlay-alpha-resample-1]
    {
        var src = Random(sw, sh, 1, _ => 255);
        Assert.Equal(LegacyResize.Resample(src, sw, sh, dw, dh), TextureLoader.Resample(src, sw, sh, dw, dh, ResampleFilter.AlphaWeighted));
    }

    [Theory]
    [Trait("Plan", "AC-overlay-alpha-resample-4")]
    [Trait("Plan", "EDGE-overlay-alpha-resample-2")]
    [MemberData(nameof(Ratios))]
    public void Transparent_regions_are_byte_identical_to_legacy(int sw, int sh, int dw, int dh) // [AC-overlay-alpha-resample-4] [EDGE-overlay-alpha-resample-2]
    {
        var src = Random(sw, sh, 2, _ => 0);   // random, non-black RGB under alpha 0
        Assert.Equal(LegacyResize.Resample(src, sw, sh, dw, dh), TextureLoader.Resample(src, sw, sh, dw, dh, ResampleFilter.AlphaWeighted));
    }

    [Theory]
    [Trait("Plan", "AC-overlay-alpha-resample-4")]
    [Trait("Plan", "EDGE-overlay-alpha-resample-3")]
    [MemberData(nameof(Ratios))]
    public void Constant_alpha_art_is_byte_identical_to_legacy(int sw, int sh, int dw, int dh) // [AC-overlay-alpha-resample-4] [EDGE-overlay-alpha-resample-3]
    {
        var src = Random(sw, sh, 3, _ => 128);
        Assert.Equal(LegacyResize.Resample(src, sw, sh, dw, dh), TextureLoader.Resample(src, sw, sh, dw, dh, ResampleFilter.AlphaWeighted));
    }

    [Theory]
    [Trait("Plan", "AC-overlay-alpha-resample-4")]
    [MemberData(nameof(Ratios))]
    public void Alpha_lane_is_byte_identical_to_legacy(int sw, int sh, int dw, int dh) // [AC-overlay-alpha-resample-4]
    {
        var src = Random(sw, sh, 4, r => (byte)r.Next(256));
        var legacy = LegacyResize.Resample(src, sw, sh, dw, dh);
        var weighted = TextureLoader.Resample(src, sw, sh, dw, dh, ResampleFilter.AlphaWeighted);
        for (int i = 3; i < legacy.Length; i += 4) Assert.Equal(legacy[i], weighted[i]);
    }

    [Theory]
    [Trait("Plan", "AC-overlay-alpha-resample-6")]
    [Trait("Plan", "EDGE-overlay-alpha-resample-15")]
    [MemberData(nameof(Ratios))]
    public void Default_kernels_on_mixed_alpha_stay_legacy(int sw, int sh, int dw, int dh) // [AC-overlay-alpha-resample-6] [EDGE-overlay-alpha-resample-15]
    {
        var src = Random(sw, sh, 5, r => (byte)r.Next(256));
        Assert.Equal(LegacyResize.Resample(src, sw, sh, dw, dh), TextureLoader.Resample(src, sw, sh, dw, dh, ResampleFilter.Auto));
        if (dw <= sw && dh <= sh && (dw < sw || dh < sh))
            Assert.Equal(LegacyResize.Box(src, sw, sh, dw, dh), UVRemapService.ResizeBox(src, sw, sh, dw, dh));
        Assert.Equal(LegacyResize.Bilinear(src, sw, sh, dw, dh), UVRemapService.ResizeBilinear(src, sw, sh, dw, dh));
    }

    // ── kernel edge cases ────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-overlay-alpha-resample-4")]
    public void Border_zero_weight_taps_do_not_leave_the_straight_path() // [EDGE-overlay-alpha-resample-4]
    {
        // Output column 0 clamps to source column 0 (xf = 0): the only weighted tap is TRANSPARENT with non-black RGB,
        // and column 1 is a zero-weight opaque tap. Judging the zero-weight tap would divide by Σw·a = 0 here.
        var src = new byte[] { 10, 20, 30, 0,  200, 100, 50, 255 };
        var weighted = UVRemapService.ResizeBilinear(src, 2, 1, 4, 1, alphaWeighted: true);
        var legacy = LegacyResize.Bilinear(src, 2, 1, 4, 1);
        Assert.Equal(new byte[] { 10, 20, 30, 0 }, legacy[..4]);
        Assert.Equal(legacy[..4], weighted[..4]);

        // Interior exact texel centre (yf = 0): transparent top-left over an opaque row the kernel gives no weight to.
        var tall = new byte[] { 10, 20, 30, 0,  200, 100, 50, 255 };   // 1 wide, 2 tall
        var wTall = UVRemapService.ResizeBilinear(tall, 1, 2, 3, 2, alphaWeighted: true);
        var lTall = LegacyResize.Bilinear(tall, 1, 2, 3, 2);
        Assert.Equal(lTall, wTall);
    }

    [Theory]
    [Trait("Plan", "EDGE-overlay-alpha-resample-7")]
    [InlineData(61, 47, 128, 99)]
    [InlineData(128, 99, 61, 47)]
    public void Weighted_rgb_stays_within_its_taps(int sw, int sh, int dw, int dh) // [EDGE-overlay-alpha-resample-7]
    {
        var src = Random(sw, sh, 6, r => (byte)(r.Next(3) == 0 ? 0 : r.Next(256)));
        var dst = TextureLoader.Resample(src, sw, sh, dw, dh, ResampleFilter.AlphaWeighted);
        bool shrink = dw < sw || dh < sh;
        float xScale = (float)sw / dw, yScale = (float)sh / dh;
        for (int dy = 0; dy < dh; dy++)
        for (int dx = 0; dx < dw; dx++)
        {
            var taps = new System.Collections.Generic.List<int>();
            if (shrink)
            {
                int y0 = (int)((long)dy * sh / dh), y1 = Math.Min(sh, Math.Max(y0 + 1, (int)(((long)dy + 1) * sh / dh)));
                int x0 = (int)((long)dx * sw / dw), x1 = Math.Min(sw, Math.Max(x0 + 1, (int)(((long)dx + 1) * sw / dw)));
                for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) taps.Add((y * sw + x) * 4);
            }
            else
            {
                float fx = Math.Clamp((dx + 0.5f) * xScale - 0.5f, 0, sw - 1), fy = Math.Clamp((dy + 0.5f) * yScale - 0.5f, 0, sh - 1);
                int x1 = (int)fx, y1 = (int)fy, x2 = Math.Min(x1 + 1, sw - 1), y2 = Math.Min(y1 + 1, sh - 1);
                float xf = fx - x1, yf = fy - y1;
                taps.Add((y1 * sw + x1) * 4);
                if (xf > 0) taps.Add((y1 * sw + x2) * 4);
                if (yf > 0) taps.Add((y2 * sw + x1) * 4);
                if (xf > 0 && yf > 0) taps.Add((y2 * sw + x2) * 4);
            }
            int o = (dy * dw + dx) * 4;
            for (int c = 0; c < 3; c++)
            {
                int lo = taps.Min(t => src[t + c]), hi = taps.Max(t => src[t + c]);
                Assert.InRange(dst[o + c], (byte)lo, (byte)hi);
            }
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-overlay-alpha-resample-8")]
    public void Large_box_footprint_does_not_overflow() // [EDGE-overlay-alpha-resample-8]
    {
        const int S = 512;
        var src = new byte[S * S * 4];
        for (int p = 0; p < S * S; p++)
        {
            int i = p * 4;
            if (p % 2 == 0) { src[i] = src[i + 1] = src[i + 2] = 255; src[i + 3] = 255; }
            else src[i + 3] = 1;
        }
        var one = UVRemapService.ResizeBox(src, S, S, 1, 1, alphaWeighted: true);
        Assert.True(one[0] >= 254 && one[1] >= 254 && one[2] >= 254, $"({one[0]},{one[1]},{one[2]})");
    }

    [Fact]
    [Trait("Plan", "EDGE-overlay-alpha-resample-9")]
    public void Half_sheet_to_square_is_weighted_bilinear() // [EDGE-overlay-alpha-resample-9]
    {
        // Height equal, width grows: the bilinear path. Column 0 opaque, column 1 transparent black.
        var src = new byte[] { 200, 50, 25, 255,  0, 0, 0, 0,
                               200, 50, 25, 255,  0, 0, 0, 0 };
        var dst = TextureLoader.Resample(src, 2, 2, 8, 2, ResampleFilter.AlphaWeighted);
        for (int i = 0; i < dst.Length; i += 4)
        {
            if (dst[i + 3] == 0) continue;
            Assert.Equal(new byte[] { 200, 50, 25 }, dst[i..(i + 3)]);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-overlay-alpha-resample-10")]
    public void Resample_same_size_returns_same_buffer_for_alpha_weighted() // [EDGE-overlay-alpha-resample-10]
    {
        var src = Random(8, 8, 7, r => (byte)r.Next(256));
        Assert.Same(src, TextureLoader.Resample(src, 8, 8, 8, 8, ResampleFilter.AlphaWeighted));
    }

    [Fact]
    [Trait("Plan", "EDGE-overlay-alpha-resample-11")]
    public void Nearest_unchanged() // [EDGE-overlay-alpha-resample-11]
    {
        var src = Random(13, 9, 8, r => (byte)r.Next(256));
        var near = TextureLoader.Resample(src, 13, 9, 29, 5, ResampleFilter.Nearest);
        for (int dy = 0; dy < 5; dy++)
        for (int dx = 0; dx < 29; dx++)
        {
            int si = ((dy * 9 / 5) * 13 + dx * 13 / 29) * 4, di = (dy * 29 + dx) * 4;
            Assert.Equal(src[si..(si + 4)], near[di..(di + 4)]);
        }
    }

    // ── AC-8: flat strokes stop reading as relief ────────────────────────────

    [Theory]
    [Trait("Plan", "AC-overlay-alpha-resample-8")]
    [InlineData(256, 512)]
    [InlineData(512, 256)]
    public void Flat_stroke_edges_no_longer_read_as_relief_after_resize(int from, int to) // [AC-overlay-alpha-resample-8]
    {
        using var dir = new TempDir();
        var path = dir.Png("flat.png", FlatStrokes(from), from);
        var loader = NewLoader();
        var weighted = loader.LoadPngAsRgba(path, to, to, ResampleFilter.AlphaWeighted)!;
        var auto = loader.LoadPngAsRgba(path, to, to, ResampleFilter.Auto)!;
        int autoRelief = 0;
        for (int i = 0; i < weighted.Length; i += 4)
        {
            if (weighted[i + 3] == 0) continue;
            Assert.True(Deviation(weighted, i) < OverlayBlend.MaskReliefDeadzone, $"texel {i / 4} deviates {Deviation(weighted, i)}");
            if (Deviation(auto, i) >= OverlayBlend.MaskReliefDeadzone) autoRelief++;
        }
        Assert.True(autoRelief > 0, "the Auto control should read stroke edges as relief");
    }

    private static int Deviation(byte[] n, int i) => Math.Abs(n[i] - 128) + Math.Abs(n[i + 1] - 128);

    // ── AC-7: the decode cache keeps straight and weighted apart ─────────────

    [Fact]
    [Trait("Plan", "AC-overlay-alpha-resample-7")]
    [Trait("Plan", "EDGE-overlay-alpha-resample-12")]
    public void Loader_keeps_straight_and_weighted_apart() // [AC-overlay-alpha-resample-7] [EDGE-overlay-alpha-resample-12]
    {
        using var dir = new TempDir();
        var art = NormalStrokes(256);
        var path = dir.Png("n.png", art, 256);
        var loader = NewLoader();

        var wantAuto = TextureLoader.Resample(art, 256, 256, 512, 512, ResampleFilter.Auto);
        var wantWeighted = TextureLoader.Resample(art, 256, 256, 512, 512, ResampleFilter.AlphaWeighted);
        Assert.NotEqual(wantAuto, wantWeighted);

        Assert.Equal(wantAuto, loader.LoadPngAsRgba(path, 512, 512, ResampleFilter.Auto));
        Assert.Equal(wantWeighted, loader.LoadPngAsRgba(path, 512, 512, ResampleFilter.AlphaWeighted));
        Assert.Equal(wantAuto, loader.LoadPngAsRgba(path, 512, 512, ResampleFilter.Auto));

        Assert.Equal("a", TextureLoader.FilterKey(ResampleFilter.Auto));
        Assert.Equal("n", TextureLoader.FilterKey(ResampleFilter.Nearest));
        Assert.Equal("w", TextureLoader.FilterKey(ResampleFilter.AlphaWeighted));
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static TextureLoader NewLoader() => new(Substitute.For<IDataManager>(), Substitute.For<IPluginLog>());

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "proteus-alpha-resample-" + Guid.NewGuid().ToString("N"));
        public TempDir() => Directory.CreateDirectory(Path);

        public string Png(string name, byte[] rgba, int size)
        {
            var p = System.IO.Path.Combine(Path, name);
            using var f = File.Create(p);
            new StbImageWriteSharp.ImageWriter().WritePng(rgba, size, size, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, f);
            return p;
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch { /* best effort */ }
        }
    }
}
