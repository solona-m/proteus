using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// On demand: the solona.art packs whose men's sizes tore a garment's own skin into stripes, and the measured check of a
/// Romper re-made by this build (skin-uv-tiles). Reports more than it asserts; run with
/// <c>--filter "Suite=Diagnostic&amp;FullyQualifiedName~TiledSkinPacksDiagnosticTests"</c>.
/// </summary>
[Trait("Suite", "Diagnostic")]
[Trait("Speed", "Slow")]
public class TiledSkinPacksDiagnosticTests(ITestOutputHelper output)
{
    /// <summary>The share of a TBSE size's skin vertices within this of The Body SE's own skin that are measured.</summary>
    private const float Near = 0.03f;

    /// <summary>A skin vertex whose UV (mod 1, either axis) is further than this from the body's nearest one is off.</summary>
    private const float Off = 0.05f;

    /// <summary>The scan's packs in its order (the first with islands wholly in two U tiles is AC-2's garment), the ones
    /// reported torn, and Falling, the clean control.</summary>
    public static IEnumerable<object[]> Slugs() =>
        new[]
        {
            "alil", "asclepias", "auricula", "azalea", "azuma", "chantrieri", "chenille", "citron", "cuteness", "daphne",
            "dreaming-weapon", "floral-vest", "heart-to-get", "hello-kitty-pajamas", "hello-kitty-pajamas-bikini",
            "hibiscus", "killer-tank", "lantana", "loungewear", "luci", "maid-for-you", "maid-to-serve",
            "mistletoe-panties-neolithe", "new-rave", "ophelia", "picklish", "plumeria", "queen", "race-queen", "romper",
            "rose", "rose-2", "ruby-weapon-tracksuit", "sakura", "seaside", "sexy-danger", "sporty", "stormblessed", "summer",
            "thorn-princess", "undignified-grace", "verbena", "windflower", "womens-tank-top", "wonderland", "zora",
            "dita", "gala", "sweet-sensation", "sirius", "falling",
        }.Select(s => new object[] { s });

    /// <summary>Reported torn, and their skin straddles tiles: this fix covers them.</summary>
    private static readonly string[] ReportedTorn = ["romper", "heart-to-get", "auricula"];

    /// <summary>Reported torn too, but the scan found their skin in one tile: torn for another reason, not this bug.</summary>
    private static readonly string[] TornOtherwise = ["sirius", "dita", "gala", "sweet-sensation"];

    private static string? PackOf(string slug)
    {
        string dir = Path.Combine(LocalData.Path(LocalData.SolonaArt), "out", slug);
        return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.pmp").FirstOrDefault() : null;
    }

    private static IEnumerable<(string Name, byte[] Bytes)> Models(string pack)
    {
        using var zip = ZipFile.OpenRead(pack);
        foreach (var e in zip.Entries.Where(e => e.FullName.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)))
        {
            using var s = e.Open();
            using var m = new MemoryStream();
            s.CopyTo(m);
            yield return (e.FullName.Replace('\\', '/'), m.ToArray());
        }
    }

    // [AC-skin-uv-tiles-1] [AC-skin-uv-tiles-2]
    [Theory]
    [MemberData(nameof(Slugs))]
    [Trait("Plan", "AC-skin-uv-tiles-1")]
    [Trait("Plan", "AC-skin-uv-tiles-2")]
    public void Packs_reported_torn_have_skin_across_tiles(string slug)
    {
        if (LocalData.Missing([LocalData.SolonaArt]) is { } why) { output.WriteLine(why); return; }
        if (PackOf(slug) is not { } pack) { output.WriteLine($"{slug}: no pack under out/"); return; }

        // Per mesh, as the refit decides it: the rewriter's own log, with a converter that changes nothing.
        bool straddles = false;
        int crossing = 0;
        foreach (var (name, bytes) in Models(pack).Where(m => !m.Name.StartsWith("Body Retarget/", StringComparison.OrdinalIgnoreCase)
                                                            && !m.Name.StartsWith("Proteus/", StringComparison.OrdinalIgnoreCase)))
        {
            var lines = new List<string>();
            FaceUvRewriter.RewriteFaceUv0(bytes, SecondSkinWriter.IsBodySkinMaterial, (u, v, _) => (u, v), out _, lines.Add, tiled: true);
            foreach (var l in lines.Where(l => l.Contains("lies across UV tiles") || l.Contains("tile line")))
            {
                output.WriteLine($"{slug}: {name}: {l}");
                if (l.Contains("lies across UV tiles")) straddles = true;
                if (l.Contains("cross a U tile line")) crossing++;
            }
        }
        foreach (var (name, bytes) in Models(pack).Where(m => m.Name.StartsWith("Body Retarget/TBSE", StringComparison.OrdinalIgnoreCase)
                                                            && m.Name.EndsWith("_top.mdl", StringComparison.OrdinalIgnoreCase)))
            output.WriteLine($"{slug}: {name}: {Measure(bytes)}");
        output.WriteLine($"{slug}: {(straddles ? "skin straddles tiles inside a mesh" : "no skin mesh straddles tiles")}; "
                       + $"{crossing} mesh(es) refused for an island across a U tile line");

        if (slug == "falling") Assert.False(straddles, "the clean control's skin straddles tiles");
        else if (ReportedTorn.Contains(slug))
            Assert.True(straddles, $"{slug} was reported torn but its skin sits in one tile: not this bug (file a known-issue)");
        else if (TornOtherwise.Contains(slug))
            output.WriteLine($"{slug}: reported torn, skin {(straddles ? "straddles tiles — covered by this fix after all" : "in one tile — not this bug")}");
    }

    // [AC-skin-uv-tiles-1]
    [Fact]
    [Trait("Plan", "AC-skin-uv-tiles-1")]
    public void Romper_remade_by_this_build_meets_the_measured_bar()
    {
        if (LocalData.Missing([LocalData.RomperNow, LocalData.SolonaArt, CrossSexRefitLocalTests.Tbse]) is { } why)
        {
            output.WriteLine(why);
            return;
        }
        string dir = LocalData.Path(LocalData.RomperNow);
        string deployed = PackOf("romper")!;
        // The bar is the hotfix build's own output (deployed 2026-12-11) under THIS measure: 4.5% / 5.4% (a Python
        // measure of the same bytes read 4.0% / 4.9%; it pairs vertices differently). Falling, clean, reads 6.2% / 7.0%.
        foreach (var (option, bar) in new[] { ("TBSE", 4.5), ("TBSE-X", 5.4) })
        {
            string rel = $"Body Retarget/{option}/chara/equipment/e0027/model/c0101e0027_top.mdl";
            string path = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(path), $"this run did not write {rel}");
            var made = File.ReadAllBytes(path);
            var (share, line) = MeasureShare(made);
            var shipped = Models(deployed).FirstOrDefault(m => m.Name.Equals(rel, StringComparison.OrdinalIgnoreCase)).Bytes;
            output.WriteLine($"{option}: {line}; byte-identical to the deployed pack: {shipped != null && shipped.SequenceEqual(made)}");
            Assert.True(share <= bar, $"{option}: {share:F1}% of Romper's skin is off the body's UVs (bar {bar}%)");
        }
        if (PackOf("falling") is { } falling)
            foreach (var (name, bytes) in Models(falling).Where(m => m.Name.StartsWith("Body Retarget/TBSE/", StringComparison.OrdinalIgnoreCase)
                                                                   && m.Name.EndsWith("_top.mdl", StringComparison.OrdinalIgnoreCase)))
                output.WriteLine($"control falling {name}: {Measure(bytes)}");
    }

    private static string Measure(byte[] model) => MeasureShare(model).Line;

    /// <summary>The share of the model's skin vertices near The Body SE's skin whose UV (mod 1) is off the body's nearest
    /// vertex's by more than <see cref="Off"/>, and a line with it and the stripe count (skin triangles whose UV box is
    /// wider than 0.25).</summary>
    private static (double Share, string Line) MeasureShare(byte[] model)
    {
        string body = Path.Combine(LocalData.Path(CrossSexRefitLocalTests.Tbse), UvBakeInputs.TbseChest);
        if (!SecondSkinWriter.TryReadLod0Geometry(File.ReadAllBytes(body), out var bp, out var bu, out _, SecondSkinWriter.IsBodySkinMaterial)
            || !SecondSkinWriter.TryReadLod0Geometry(model, out var p, out var u, out var t, SecondSkinWriter.IsBodySkinMaterial))
            return (0, "no skin");
        int n = p.Length / 3, bn = bp.Length / 3, near = 0, off = 0;
        static float Circ(float a, float b) { float d = MathF.Abs((a - b) - MathF.Round(a - b)); return d; }
        for (int i = 0; i < n; i++)
        {
            float best = float.MaxValue;
            int at = -1;
            for (int j = 0; j < bn; j++)
            {
                float dx = p[i * 3] - bp[j * 3], dy = p[i * 3 + 1] - bp[j * 3 + 1], dz = p[i * 3 + 2] - bp[j * 3 + 2];
                float d = dx * dx + dy * dy + dz * dz;
                if (d < best) { best = d; at = j; }
            }
            if (best >= Near * Near) continue;
            near++;
            if (MathF.Max(Circ(u[i * 2], bu[at * 2]), Circ(u[i * 2 + 1], bu[at * 2 + 1])) > Off) off++;
        }
        int stripes = 0;
        for (int k = 0; k + 2 < t.Length; k += 3)
        {
            float lo = float.MaxValue, hi = float.MinValue, lo2 = float.MaxValue, hi2 = float.MinValue;
            foreach (int c in new[] { t[k], t[k + 1], t[k + 2] })
            {
                lo = MathF.Min(lo, u[c * 2]); hi = MathF.Max(hi, u[c * 2]);
                lo2 = MathF.Min(lo2, u[c * 2 + 1]); hi2 = MathF.Max(hi2, u[c * 2 + 1]);
            }
            if (hi - lo > 0.25f || hi2 - lo2 > 0.25f) stripes++;
        }
        double share = near == 0 ? 0 : off * 100.0 / near;
        return (share, $"{near}/{n} skin vertices near the body, {share:F1}% off by more than {Off}; {stripes} stripe triangle(s)");
    }
}
