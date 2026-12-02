using System;
using System.Diagnostics;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// What alpha-weighted resampling costs on the composite's critical path (plan overlay-alpha-resample, EDGE-17): a
/// 2048² sheet taken to 4096² and back, straight and weighted, reported not asserted (see <see cref="TimingCollection"/>).
/// The ratio that matters is weighted against Auto: both are the same parallel kernel. The frozen legacy kernel is serial
/// and shown only for scale. Over 1.5× Auto on either fixture is reported to the owner.
/// </summary>
[Collection(TimingCollection.Name)]
[Trait("Speed", "Slow")]
public class OverlayAlphaResampleTimingTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Plan", "EDGE-overlay-alpha-resample-17")]
    public void Upscale_cost_is_reported() // [EDGE-overlay-alpha-resample-17]
    {
        const int S = 2048, L = 4096;
        foreach (var (name, sheet) in new[] { ("thin strokes", ThinStrokes(S)), ("alpha gradient (worst case)", Gradient(S)) })
        {
            foreach (var (dir, sw, dw) in new[] { ("2048→4096", S, L), ("4096→2048", L, S) })
            {
                var src = sw == S ? sheet : TextureLoader.Resample(sheet, S, S, L, L, ResampleFilter.Auto);
                _ = TextureLoader.Resample(src, sw, sw, dw, dw, ResampleFilter.Auto);            // warm-up
                _ = TextureLoader.Resample(src, sw, sw, dw, dw, ResampleFilter.AlphaWeighted);
                double auto = Time(() => TextureLoader.Resample(src, sw, sw, dw, dw, ResampleFilter.Auto));
                double weighted = Time(() => TextureLoader.Resample(src, sw, sw, dw, dw, ResampleFilter.AlphaWeighted));
                double legacy = Time(() => OverlayAlphaResampleTests.LegacyResize.Resample(src, sw, sw, dw, dw));
                output.WriteLine($"{name}, {dir}: Auto {auto:F0} ms, AlphaWeighted {weighted:F0} ms ({weighted / auto:F2}× Auto), "
                               + $"legacy serial {legacy:F0} ms{(weighted > 1.5 * auto ? "  <-- over 1.5× Auto: report to the owner" : "")}");
            }
        }
    }

    private static double Time(Func<byte[]> run)
    {
        var sw = Stopwatch.StartNew();
        GC.KeepAlive(run());
        return sw.Elapsed.TotalMilliseconds;
    }

    /// <summary>Horizontal strokes, 2 px with a 153 rim, every 16 rows, on transparent black.</summary>
    private static byte[] ThinStrokes(int s)
    {
        var px = new byte[s * s * 4];
        for (int y = 0; y < s; y++)
        {
            int m = y % 16;
            byte a = m is 5 or 6 ? (byte)255 : m is 4 or 7 ? (byte)153 : (byte)0;
            if (a == 0) continue;
            for (int x = 0; x < s; x++)
            {
                int i = (y * s + x) * 4;
                px[i] = 127; px[i + 1] = 127; px[i + 2] = 255; px[i + 3] = a;
            }
        }
        return px;
    }

    /// <summary>
    /// Alpha a steep ramp that changes every texel (a smooth whole-sheet gradient would leave most neighbours on the same
    /// byte), random RGB: every footprint is mixed, so every texel takes the weighted path.
    /// </summary>
    private static byte[] Gradient(int s)
    {
        var rng = new Random(11);
        var px = new byte[s * s * 4];
        rng.NextBytes(px);
        for (int y = 0; y < s; y++)
        for (int x = 0; x < s; x++)
            px[(y * s + x) * 4 + 3] = (byte)((x * 7 + y * 13) & 0xFF);
        return px;
    }
}
