using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Services;
using Xunit;
using static Proteus.Services.OverlayBlend;

namespace Proteus.Tests;

/// <summary>
/// A normal with transparency of its own is gated by that alpha, not by its diffuse's (plan normal-own-coverage).
/// Behaviour on the pure helpers the compositor pass routes through, and on TextureLoader's stored-file flag; the
/// routing itself is pinned in <see cref="NormalOwnCoverageWiringTests"/>. Synthetic fixtures only.
/// </summary>
public class NormalOwnCoverageTests
{
    private const int S = 64;

    private static byte[] Flat(int w = S, int h = S)
    {
        var b = new byte[w * h * 4];
        for (int i = 0; i < b.Length; i += 4) { b[i] = 128; b[i + 1] = 128; b[i + 2] = 255; b[i + 3] = 255; }
        return b;
    }

    /// <summary>A crisp stripe (R=200) at alpha 255 inside [lo,hi)², alpha 0 (RGB 0) outside — the creator's shape.</summary>
    private static byte[] StripeNormal(int lo, int hi, int w = S)
    {
        var n = new byte[w * w * 4];
        for (int y = 0; y < w; y++)
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                if (x >= lo && x < hi && y >= lo && y < hi) { n[o] = 200; n[o + 1] = 128; n[o + 2] = 255; n[o + 3] = 255; }
            }
        return n;
    }

    /// <summary>A diffuse whose alpha is <paramref name="a"/> inside [lo,hi)², 0 outside.</summary>
    private static byte[] Diffuse(int lo, int hi, byte a, int w = S)
    {
        var d = new byte[w * w * 4];
        for (int y = 0; y < w; y++)
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                d[o] = 200; d[o + 1] = 150; d[o + 2] = 100;
                if (x >= lo && x < hi && y >= lo && y < hi) d[o + 3] = a;
            }
        return d;
    }

    private static byte[] Compound(byte[] normal, byte[] gate)
    {
        var dst = Flat();
        CompoundNormal(dst, normal, S, S, gate);
        return dst;
    }

    /// <summary>The seed the pass would pick for the normal channel, given a diffuse seed.</summary>
    private static byte[] NewGate(byte[] normal, byte[] diffuseSeed)
        => NormalUsesOwnCoverage(true, OverlayBlend.HasOwnAlpha(normal)) ? NormalCoverageSeed(normal) : diffuseSeed;

    private static int R(byte[] b, int x, int y) => b[(y * S + x) * 4];

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-1")]
    public void Soft_diffuse_no_longer_scales_own_alpha_relief() // [AC-normal-own-coverage-1]
    {
        var n = StripeNormal(16, 48);
        var d = Diffuse(16, 48, 40);

        var legacy = Compound(n, d);
        Assert.InRange(R(legacy, 32, 32) - 128, 10, 18);           // 72 × 40/255 ≈ 11: flattened

        var updated = Compound(n, NewGate(n, d));
        var alone = Compound(n, NormalCoverageSeed(n));               // the same normal as a normal-only overlay
        Assert.Equal(alone, updated);
        Assert.Equal(200, R(updated, 32, 32));                        // the normal's own relief, full strength
    }

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-2")]
    public void Relief_outside_diffuse_and_none_where_normal_transparent() // [AC-normal-own-coverage-2]
    {
        var n = StripeNormal(8, 40);
        var d = Diffuse(24, 56, 255);                                  // overlaps the stripe's lower right only
        var outp = Compound(n, NewGate(n, d));

        Assert.Equal(200, R(outp, 10, 10));                           // normal opaque, diffuse 0 → relief
        Assert.Equal(128, R(outp, 50, 50));                           // diffuse opaque, normal 0 → base untouched
        Assert.Equal(128, R(Compound(n, d), 10, 10));                 // the legacy gate showed nothing there
    }

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-3")]
    public void Opaque_normal_keeps_the_diffuse_gate() // [AC-normal-own-coverage-3]
    {
        Assert.False(OverlayBlend.HasOwnAlpha(Flat()));
        Assert.True(NormalUsesOwnCoverage(true, true));
        Assert.False(NormalUsesOwnCoverage(true, false));
        Assert.False(NormalUsesOwnCoverage(false, true));
        Assert.False(NormalUsesOwnCoverage(false, false));

        var n = Flat(); for (int i = 0; i < n.Length; i += 4) n[i] = 200;   // opaque relief everywhere
        var d = Diffuse(16, 48, 40);
        Assert.Equal(Compound(n, d), Compound(n, NewGate(n, d)));          // the diffuse still cuts it out
    }

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-1")]
    [Trait("Plan", "AC-normal-own-coverage-3")]
    [Trait("Plan", "AC-normal-own-coverage-4")]
    public void PickCoverageSeed_normal_seed_first() // [AC-normal-own-coverage-1] [AC-normal-own-coverage-3] [AC-normal-own-coverage-4]
    {
        foreach (bool atSize in new[] { false, true })
            foreach (bool hasDiffuse in new[] { false, true })
            {
                Assert.Equal(CoverageSeed.Normal, PickCoverageSeed(OverlayChannel.Normal, true, atSize, hasDiffuse));
                var today = atSize ? CoverageSeed.Raw : hasDiffuse ? CoverageSeed.ReloadDiffuse : CoverageSeed.Scale;
                foreach (var ch in new[] { OverlayChannel.Diffuse, OverlayChannel.Normal, OverlayChannel.Mask })
                    Assert.Equal(today, PickCoverageSeed(ch, false, atSize, hasDiffuse));
                Assert.Equal(today, PickCoverageSeed(OverlayChannel.Diffuse, true, atSize, hasDiffuse));
                Assert.Equal(today, PickCoverageSeed(OverlayChannel.Mask, true, atSize, hasDiffuse));
            }
    }

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-4")]
    [Trait("Plan", "EDGE-normal-own-coverage-6")]
    public void NormalCoverageSeed_matches_the_old_synth() // [AC-normal-own-coverage-4] [EDGE-normal-own-coverage-6]
    {
        var rng = new Random(7);
        var n = new byte[512 * 512 * 4];   // big enough for ParallelPixels to split
        rng.NextBytes(n);
        var copy = (byte[])n.Clone();

        // The inline loop LoadNormalArt used before.
        var old = new byte[n.Length];
        for (int si = 0; si < n.Length; si += 4) { old[si] = old[si + 1] = old[si + 2] = 255; old[si + 3] = n[si + 3]; }

        var seed = NormalCoverageSeed(n);
        Assert.Equal(old, seed);
        Assert.Equal(copy, n);                         // input untouched
        Assert.NotSame(n, seed);

        var blue0 = (byte[])n.Clone(); for (int i = 2; i < blue0.Length; i += 4) blue0[i] = 0;
        Assert.Equal(seed, NormalCoverageSeed(blue0)); // blue never decides coverage
    }

    private static Dictionary<int, ColorTableRowOverride> Row16(int opacity, RowBlend blend = RowBlend.Paint)
        => BuildRowDict([new ColorTableRowPreset { Row = 16, SubRowA = new ColorTableSubRowPreset { Opacity = opacity, Blend = blend } }]);

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-5")]
    [Trait("Plan", "EDGE-normal-own-coverage-8")]
    [Trait("Plan", "EDGE-normal-own-coverage-9")]
    public void Masks_and_opacity_shape_the_own_seed() // [AC-normal-own-coverage-5] [EDGE-normal-own-coverage-8] [EDGE-normal-own-coverage-9]
    {
        var n = StripeNormal(16, 48);
        var seed = NormalCoverageSeed(n);

        // Masks group: W halves the relief; T cannot raise texels where the normal's alpha is 0.
        var w = Enumerable.Repeat((byte)128, S * S).ToArray();
        var t = Enumerable.Repeat((byte)0, S * S).ToArray();
        Assert.Equal(128 + 36, R(Compound(n, ApplyCoverageMask(seed, w, t)), 32, 32));
        var tFull = Enumerable.Repeat((byte)255, S * S).ToArray();
        var masked = ApplyCoverageMask(seed, w, tFull);
        Assert.Equal(0, masked[(2 * S + 2) * 4 + 3]);

        // Flat row-16 opacity, negative and positive.
        Assert.Equal(128 + 36, R(Compound(n, ScaleOverlayAlpha(seed, -50)), 32, 32));
        var half = NormalCoverageSeed(n); for (int i = 3; i < half.Length; i += 4) if (half[i] > 0) half[i] = 128;
        Assert.True(ScaleOverlayAlpha(half, 50)[(32 * S + 32) * 4 + 3] > 128);

        // Indexed opacity: row pair 15 (red 255), sub-row A (green 255) at -50.
        var idx = new byte[S * S * 4]; for (int i = 0; i < idx.Length; i += 4) { idx[i] = 255; idx[i + 1] = 255; }
        Assert.Equal(128 + 36, R(Compound(n, ApplyIndexedOpacity(seed, idx, Row16(-50))), 32, 32));
    }

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-5")]
    [Trait("Plan", "EDGE-normal-own-coverage-11")]
    public void Print_rows_take_relief_off_the_own_seed() // [AC-normal-own-coverage-5] [EDGE-normal-own-coverage-11]
    {
        var n = StripeNormal(16, 48);
        var seed = NormalCoverageSeed(n);
        var print = PaintCoverage(seed, null, Row16(0, RowBlend.Multiply), S, S);
        Assert.False(AnyCoverage(print));
        Assert.Equal(Flat(), Compound(n, print));
        Assert.Same(seed, PaintCoverage(seed, null, Row16(0), S, S));   // painting rows leave it alone
    }

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-5")]
    [Trait("Plan", "EDGE-normal-own-coverage-10")]
    public void Suppression_fade_applies_to_own_seed() // [AC-normal-own-coverage-5] [EDGE-normal-own-coverage-10]
    {
        var n = StripeNormal(0, S);
        var seed = NormalCoverageSeed(n);
        // Suppress's fade, a*(255-claim)/255, with a full claim over the left half.
        var faded = (byte[])seed.Clone();
        for (int y = 0; y < S; y++)
            for (int x = 0; x < S / 2; x++) { int o = (y * S + x) * 4 + 3; faded[o] = (byte)(faded[o] * (255 - 255) / 255); }
        var outp = Compound(n, faded);
        Assert.Equal(128, R(outp, 10, 10));
        Assert.Equal(200, R(outp, 50, 10));
    }

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-6")]
    [Trait("Plan", "EDGE-normal-own-coverage-24")]
    public void UnionAlpha_is_alpha_over_and_pure() // [AC-normal-own-coverage-6] [EDGE-normal-own-coverage-24]
    {
        var rng = new Random(3);
        var a = new byte[300 * 300 * 4]; var b = new byte[a.Length];
        rng.NextBytes(a); rng.NextBytes(b);
        var a0 = (byte[])a.Clone(); var b0 = (byte[])b.Clone();

        var u = UnionAlpha(a, b);
        var acc = new byte[a.Length / 4];
        for (int p = 0; p < acc.Length; p++) acc[p] = a[p * 4 + 3];
        UnionAlphaInto(acc, b);
        for (int p = 0; p < acc.Length; p++)
        {
            Assert.Equal(acc[p], u[p * 4 + 3]);
            Assert.Equal(a[p * 4], u[p * 4]);
            Assert.Equal(a[p * 4 + 1], u[p * 4 + 1]);
            Assert.Equal(a[p * 4 + 2], u[p * 4 + 2]);
        }
        Assert.Equal(a0, a); Assert.Equal(b0, b);
    }

    // ── AC-8: the legacy-path diagnostic ────────────────────────────────────────

    private const int D = 128;

    private static byte[] ReliefStripe(int x0, int x1)
    {
        var n = new byte[D * D * 4];
        for (int p = 0; p < D * D; p++)
        {
            int x = p % D, o = p * 4;
            n[o] = (byte)(x >= x0 && x < x1 ? 200 : 128); n[o + 1] = 128; n[o + 2] = 255; n[o + 3] = 255;
        }
        return n;
    }

    private static byte[] AlphaByX(Func<int, int> alphaAt)
    {
        var d = new byte[D * D * 4];
        for (int p = 0; p < D * D; p++) { d[p * 4] = 200; d[p * 4 + 3] = (byte)alphaAt(p % D); }
        return d;
    }

    /// <summary>Opaque from x=64 on, 0 before, with a linear anti-aliasing ramp of <paramref name="ramp"/> texels.</summary>
    private static byte[] AaSilhouette(int ramp)
        => AlphaByX(x => x < 64 - ramp ? 0 : x >= 64 ? 255 : (x - (64 - ramp) + 1) * 255 / (ramp + 1));

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-8")]
    [Trait("Plan", "EDGE-normal-own-coverage-22")]
    public void DiffuseScalesRelief_cases() // [AC-normal-own-coverage-8] [EDGE-normal-own-coverage-22]
    {
        var relief = ReliefStripe(40, 88);   // crosses x=64

        Assert.True(DiffuseScalesRelief(AlphaByX(_ => 60), relief, D, D));                       // soft interior
        Assert.True(DiffuseScalesRelief(AlphaByX(x => Math.Clamp((x - 44) * 255 / 40, 0, 255)), relief, D, D)); // faint gradient

        Assert.False(DiffuseScalesRelief(AaSilhouette(2), relief, D, D));                        // AA edge, 2-texel ramp
        Assert.False(DiffuseScalesRelief(AaSilhouette(4), relief, D, D));                        // AA edge, upscaled ramp
        Assert.False(DiffuseScalesRelief(AlphaByX(x => x >= 64 ? 255 : 0), relief, D, D));       // 0/255 silhouette

        // A soft patch under less than MinSoftReliefShare of the covered relief.
        int softCols = (int)(48 * MinSoftReliefShare) - 1;
        Assert.False(DiffuseScalesRelief(AlphaByX(x => x >= 40 && x < 40 + softCols ? 60 : 255), relief, D, D));

        // Soft only over flat texels far from any relief (pooling cells are 1 texel at 128 < 256 cells).
        Assert.False(DiffuseScalesRelief(AlphaByX(x => x < 20 ? 60 : x >= 40 ? 255 : 0), relief, D, D));

        Assert.False(DiffuseScalesRelief(AlphaByX(_ => 0), relief, D, D));
        Assert.False(DiffuseScalesRelief(AlphaByX(_ => 60), ReliefStripe(0, 0), D, D));          // flat normal

        // An AA ramp as wide as the edge band is still an edge.
        Assert.False(DiffuseScalesRelief(AaSilhouette(EdgeBandRadius), relief, D, D));

        Assert.Equal(200, SoftDiffuseMax);
        Assert.True(DiffuseScalesRelief(AlphaByX(_ => SoftDiffuseMax), relief, D, D));
        Assert.False(DiffuseScalesRelief(AlphaByX(_ => SoftDiffuseMax + 1), relief, D, D));
    }

    // ── Edge cases on the helpers ───────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-1")]
    public void Fully_transparent_normal_adds_no_relief_either_way() // [EDGE-normal-own-coverage-1]
    {
        var n = new byte[S * S * 4]; for (int i = 0; i < n.Length; i += 4) n[i] = 200;   // relief, alpha 0
        Assert.True(OverlayBlend.HasOwnAlpha(n));
        Assert.False(AnyCoverage(NormalCoverageSeed(n)));
        var d = Diffuse(0, S, 255);
        Assert.Equal(Flat(), Compound(n, d));
        Assert.Equal(Flat(), Compound(n, NewGate(n, d)));
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-2")]
    [Trait("Plan", "EDGE-normal-own-coverage-3")]
    public void Partial_or_padded_alpha_counts_as_own() // [EDGE-normal-own-coverage-2] [EDGE-normal-own-coverage-3]
    {
        var rng = new Random(11);
        var wet = Flat(); for (int i = 0; i < wet.Length; i += 4) { wet[i] = 200; wet[i + 3] = (byte)rng.Next(100, 256); }
        var padded = StripeNormal(4, 60);
        var d = Diffuse(28, 36, 255);   // a small diffuse

        foreach (var n in new[] { wet, padded })
        {
            Assert.True(OverlayBlend.HasOwnAlpha(n));
            var outp = Compound(n, NewGate(n, d));
            Assert.True(R(outp, 10, 10) > 128);   // relief follows its own alpha outside the diffuse
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-19")]
    public void Same_silhouette_normal_and_diffuse_unchanged() // [EDGE-normal-own-coverage-19]
    {
        var n = StripeNormal(16, 48);
        var d = Diffuse(16, 48, 255);
        Assert.Equal(Compound(n, d), Compound(n, NewGate(n, d)));

        var a1 = Flat(); AlphaComposite(a1, n, S, S, d);
        var a2 = Flat(); AlphaComposite(a2, n, S, S, NewGate(n, d));
        Assert.Equal(a1, a2);
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-7")]
    public void Replace_mode_uses_own_seed() // [EDGE-normal-own-coverage-7]
    {
        var n = StripeNormal(16, 48);
        for (int q = 0; q < n.Length; q += 4) if (n[q] == 200) n[q + 2] = 90;   // the author's blue under the stripe
        var outp = Flat();
        AlphaComposite(outp, n, S, S, NewGate(n, Diffuse(30, 34, 40)));
        int o = (32 * S + 32) * 4;
        Assert.Equal(200, outp[o]); Assert.Equal(90, outp[o + 2]);          // RGB incl. blue overwritten, full strength
        int far = (2 * S + 2) * 4;
        Assert.Equal(128, outp[far]); Assert.Equal(255, outp[far + 2]);     // outside the normal's alpha: base kept
    }

    // ── TextureLoader's stored-file flag ────────────────────────────────────────

    private static TextureLoader NewLoader(IPluginLog? log = null) => new(Substitute.For<IDataManager>(), log ?? Substitute.For<IPluginLog>());

    private sealed class TempDir : IDisposable
    {
        public readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "proteus-noc-" + Guid.NewGuid().ToString("N"));
        public TempDir() => Directory.CreateDirectory(Path);
        public string File(string name) => System.IO.Path.Combine(Path, name);
        public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
    }

    private static void WritePng(string path, byte[] data, int w, int h, StbImageWriteSharp.ColorComponents comp)
    {
        using var f = File.Create(path);
        new StbImageWriteSharp.ImageWriter().WritePng(data, w, h, comp, f);
    }

    private static byte[] Rgba(int w, int h, Func<int, byte> alpha)
    {
        var b = new byte[w * h * 4];
        for (int p = 0; p < w * h; p++) { b[p * 4] = 128; b[p * 4 + 1] = 128; b[p * 4 + 2] = 255; b[p * 4 + 3] = alpha(p); }
        return b;
    }

    private static void Bump(string path, int seconds) => File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(seconds));

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-3")]
    [Trait("Plan", "EDGE-normal-own-coverage-4")]
    public void File_flag_reads_stored_pixels() // [AC-normal-own-coverage-3] [EDGE-normal-own-coverage-4]
    {
        using var dir = new TempDir();
        var loader = NewLoader();
        var opaque = dir.File("opaque.png");
        WritePng(opaque, Rgba(37, 53, _ => 255), 37, 53, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);
        Assert.False(loader.HasOwnAlpha(opaque));
        Assert.NotNull(loader.LoadPngAsRgba(opaque, 128, 128, ResampleFilter.AlphaWeighted));
        Assert.False(loader.HasOwnAlpha(opaque));

        var one = dir.File("one.png");
        WritePng(one, Rgba(37, 53, p => p == 100 ? (byte)254 : (byte)255), 37, 53, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);
        Assert.True(loader.HasOwnAlpha(one));

        var zero = dir.File("zero.png");
        WritePng(zero, Rgba(8, 8, _ => 0), 8, 8, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);
        Assert.True(loader.HasOwnAlpha(zero));
    }

    /// <summary>A minimal PNG chunk stream: signature, IHDR (8-bit, given colour type), optional tRNS, IDAT, IEND. CRCs
    /// are zero — the header walk never checks them.</summary>
    private static byte[] HandPng(byte colourType, bool trns)
    {
        var ms = new MemoryStream();
        ms.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data)
        {
            ms.Write([(byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length]);
            ms.Write(System.Text.Encoding.ASCII.GetBytes(type));
            ms.Write(data);
            ms.Write([0, 0, 0, 0]);
        }
        Chunk("IHDR", [0, 0, 0, 4, 0, 0, 0, 4, 8, colourType, 0, 0, 0]);
        if (trns) Chunk("tRNS", [0, 0, 0, 0, 0, 0]);
        Chunk("IDAT", [0]);
        Chunk("IEND", []);
        return ms.ToArray();
    }

    /// <summary>A real 8-bit RGB PNG (zlib IDAT, correct CRCs) with an optional tRNS colour key.</summary>
    private static byte[] ValidRgbPng(int w, int h, byte[] rgb, byte[]? trnsRgb)
    {
        static uint Crc(byte[] bytes)
        {
            uint c = 0xFFFFFFFF;
            foreach (var b in bytes)
            {
                c ^= b;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }
            return ~c;
        }
        var ms = new MemoryStream();
        ms.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data)
        {
            ms.Write([(byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length]);
            var td = System.Text.Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            ms.Write(td);
            uint c = Crc(td);
            ms.Write([(byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c]);
        }
        Chunk("IHDR", [(byte)(w >> 24), (byte)(w >> 16), (byte)(w >> 8), (byte)w,
                       (byte)(h >> 24), (byte)(h >> 16), (byte)(h >> 8), (byte)h, 8, 2, 0, 0, 0]);
        if (trnsRgb != null) Chunk("tRNS", [0, trnsRgb[0], 0, trnsRgb[1], 0, trnsRgb[2]]);
        var raw = new MemoryStream();
        for (int y = 0; y < h; y++) { raw.WriteByte(0); raw.Write(rgb, y * w * 3, w * 3); }
        var z = new MemoryStream();
        using (var zs = new System.IO.Compression.ZLibStream(z, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            zs.Write(raw.ToArray());
        Chunk("IDAT", z.ToArray());
        Chunk("IEND", []);
        return ms.ToArray();
    }

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-3")]
    [Trait("Plan", "EDGE-normal-own-coverage-21")]
    public void Png_header_fast_path() // [AC-normal-own-coverage-3] [EDGE-normal-own-coverage-21]
    {
        using var dir = new TempDir();
        var loader = NewLoader();

        var rgb = dir.File("rgb.png");
        var px = new byte[16 * 16 * 3]; Array.Fill(px, (byte)128);
        WritePng(rgb, px, 16, 16, StbImageWriteSharp.ColorComponents.RedGreenBlue);
        Assert.True(TextureLoader.PngHeaderSaysOpaque(rgb));
        Assert.False(loader.HasOwnAlpha(rgb));

        var grey = dir.File("grey.png");
        WritePng(grey, new byte[16 * 16], 16, 16, StbImageWriteSharp.ColorComponents.Grey);
        Assert.True(TextureLoader.PngHeaderSaysOpaque(grey));
        Assert.False(loader.HasOwnAlpha(grey));

        var trns = dir.File("trns.png"); File.WriteAllBytes(trns, HandPng(2, trns: true));
        Assert.False(TextureLoader.PngHeaderSaysOpaque(trns));
        var plain = dir.File("plain.png"); File.WriteAllBytes(plain, HandPng(2, trns: false));
        Assert.True(TextureLoader.PngHeaderSaysOpaque(plain));
        // plain.png's IDAT cannot be decoded, so a decode would answer null: false proves the header answered.
        Assert.False(loader.HasOwnAlpha(plain));

        // A decodable RGB PNG whose tRNS colour matches one texel: the header defers, the decode finds alpha 0 there.
        var keyed = dir.File("keyed.png");
        File.WriteAllBytes(keyed, ValidRgbPng(2, 2, [10, 20, 30, 128, 128, 255, 128, 128, 255, 128, 128, 255], trnsRgb: [10, 20, 30]));
        Assert.False(TextureLoader.PngHeaderSaysOpaque(keyed));
        Assert.True(loader.HasOwnAlpha(keyed));
        var unkeyed = dir.File("unkeyed.png");
        File.WriteAllBytes(unkeyed, ValidRgbPng(2, 2, [10, 20, 30, 128, 128, 255, 128, 128, 255, 128, 128, 255], trnsRgb: [1, 2, 3]));
        Assert.False(loader.HasOwnAlpha(unkeyed));   // tRNS colour matches no texel: decoded, opaque

        var rgba = dir.File("rgba.png");
        WritePng(rgba, Rgba(16, 16, _ => 255), 16, 16, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);
        Assert.False(TextureLoader.PngHeaderSaysOpaque(rgba));
        Assert.False(loader.HasOwnAlpha(rgba));   // decoded: every texel 255

        var junk = dir.File("junk.bin"); File.WriteAllBytes(junk, [1, 2, 3, 4, 5, 6, 7, 8, 9]);
        Assert.Null(TextureLoader.PngHeaderSaysOpaque(junk));
    }

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-7")]
    [Trait("Plan", "EDGE-normal-own-coverage-15")]
    public void File_flag_follows_file_changes() // [AC-normal-own-coverage-7] [EDGE-normal-own-coverage-15]
    {
        using var dir = new TempDir();
        var loader = NewLoader();
        var p = dir.File("normal.png");
        WritePng(p, Rgba(16, 16, _ => 255), 16, 16, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);
        Bump(p, -60);
        Assert.False(loader.HasOwnAlpha(p));

        WritePng(p, Rgba(16, 16, q => q == 0 ? (byte)0 : (byte)255), 16, 16, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);
        Bump(p, 0);
        Assert.True(loader.HasOwnAlpha(p));

        WritePng(p, Rgba(16, 16, _ => 255), 16, 16, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);
        Bump(p, 60);
        Assert.False(loader.HasOwnAlpha(p));
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-14")]
    public void File_flag_missing_or_sibling() // [EDGE-normal-own-coverage-14]
    {
        using var dir = new TempDir();
        var loader = NewLoader();
        Assert.Null(loader.HasOwnAlpha(dir.File("absent.png")));

        WritePng(dir.File("normal.png"), Rgba(8, 8, _ => 0), 8, 8, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);
        Assert.True(loader.HasOwnAlpha(dir.File("normal.dds")));   // resolves the sibling .png

        var junk = dir.File("junk.png");
        var bytes = new byte[200]; new Random(5).NextBytes(bytes); bytes[0] = 0;
        File.WriteAllBytes(junk, bytes);
        Assert.Null(loader.HasOwnAlpha(junk));
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-14")]
    public void File_flag_unreadable_cached_once() // [EDGE-normal-own-coverage-14]
    {
        using var dir = new TempDir();
        var log = Substitute.For<IPluginLog>();
        var loader = NewLoader(log);
        var junk = dir.File("junk.png");
        var bytes = new byte[200]; new Random(9).NextBytes(bytes); bytes[0] = 0;
        File.WriteAllBytes(junk, bytes);
        Bump(junk, -60);

        for (int i = 0; i < 3; i++) Assert.Null(loader.HasOwnAlpha(junk));
        Assert.Equal(1, log.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IPluginLog.Error)));
        Assert.Contains(loader.CachedKeysForTests(), k => k.StartsWith("DERIVED|" + junk + "|") && k.EndsWith("|own-alpha|1x1"));

        WritePng(junk, Rgba(8, 8, q => q == 3 ? (byte)10 : (byte)255), 8, 8, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);
        Bump(junk, 60);
        Assert.True(loader.HasOwnAlpha(junk));
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-21")]
    public void File_flag_caches_only_the_bool() // [EDGE-normal-own-coverage-21]
    {
        using var dir = new TempDir();
        var loader = NewLoader();
        var p = dir.File("normal.png");
        WritePng(p, Rgba(32, 32, q => q < 10 ? (byte)0 : (byte)255), 32, 32, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);

        Assert.True(loader.HasOwnAlpha(p));
        Assert.True(loader.HasOwnAlpha(p));
        var keys = loader.CachedKeysForTests().Where(k => k.Contains(p)).ToList();
        Assert.Single(keys);
        Assert.EndsWith("|own-alpha|1x1", keys[0]);
    }
}
