extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using Confidence = Proteus.Services.BodySizeMatch.Confidence;
using HemTuck = Proteus.Services.BodySizeMatch.HemTuck;

namespace Proteus.Tests;

/// <summary>
/// Slay Ride's bodysuit, made on Neolithe, whose hem sits 1.3% into Default SFW Small and half into every larger legs
/// size: the tucked-hem reading names those legs, the worn refit takes them along, and a size set onto Rue, YAB, YAB Buff
/// and Rosaline refits the hips of every size with no flag (plan hem-legs-tuck).
/// </summary>
[Trait("Speed", "Slow")]
public sealed class SlayRideHemLegsLocalTests(ITestOutputHelper output)
{
    private const string Race = "0201";
    private const string SfwSmall = @"default legs - smallclothes\sfw small.mdl";
    private const string NeobellySmall = @"neobelly legs - smallclothes\sfw small.mdl";

    private static (byte[] Bytes, ModelParts Garment, HashSet<string> Bones) Garment()
    {
        var bytes = File.ReadAllBytes(Path.Combine(LocalData.Path(LocalData.SlayRideMod), SlayRideNippleClipLocalTests.Garment));
        return (bytes, ModelPartReader.Read(bytes)!,
                new HashSet<string>(SecondSkinWriter.Parse(bytes).BoneNames, StringComparer.Ordinal));
    }

    private static BodySizeCatalog Neolithe() => BodySizeCatalog.Read(LocalData.Path(LocalData.NeolitheMod));

    [LocalDataFact(LocalData.SlayRideMod, LocalData.NeolitheMod)]
    [Trait("Plan", "AC-hem-legs-tuck-1")]
    [Trait("Plan", "AC-hem-legs-tuck-2")]
    [Trait("Plan", "AC-hem-legs-tuck-7")]
    public void Slay_Ride_hem_reads_Neolithe_default_SFW_Small()
    {
        var (_, garment, bones) = Garment();
        var neo = Neolithe();
        var legs = neo.For("_dwn", Race);

        var hem = BodySizeMatch.Rank(garment, legs, neo.PathOf, bones, hem: true);
        output.WriteLine(string.Join("\n", hem.Scores.Take(6).Select(s => $"{s.Option.Rel} {s.Rms * 1000:F3} mm")));
        Assert.Equal(Confidence.Likely, hem.Confidence);
        Assert.True(hem.FromCloth);
        Assert.Equal(HemTuck.Read, hem.HemStep);
        Assert.Equal(RefitCore.Normal(SfwSmall), RefitCore.Normal(hem.Best!.Value.Option.Rel));
        Assert.Equal(RefitCore.Normal(NeobellySmall), RefitCore.Normal(hem.Scores[1].Option.Rel));

        var plain = BodySizeMatch.Rank(garment, legs, neo.PathOf, bones);
        Assert.Equal(Confidence.Ambiguous, plain.Confidence);
    }

    [LocalDataFact(LocalData.SlayRideMod, LocalData.NeolitheMod)]
    [Trait("Plan", "AC-hem-legs-tuck-4")]
    public void Slay_Ride_worn_refit_takes_the_legs_along()
    {
        var (_, garment, bones) = Garment();
        var neo = Neolithe();
        var madeOn = neo.For("_top", Race).First(o => RefitCore.Normal(o.Rel) == RefitCore.Normal(SlayRideNippleClipLocalTests.MadeOn));
        var pick = new AutoRefitDecisions.Pick("Neolithe [ALL IN ONE]", madeOn, Confidence.Exact, false);

        var others = AutoRefitWatcher.OtherParts(garment, "_top", Race, pick, neo,
            (s, options) => BodySizeMatch.Rank(garment, options, neo.PathOf, bones, hem: RefitCore.HemReading("_top", s)));
        Assert.True(others.TryGetValue("_dwn", out var legs), "the hem's legs must be taken along");
        Assert.Equal(RefitCore.Normal(SfwSmall), RefitCore.Normal(legs!));

        var without = AutoRefitWatcher.OtherParts(garment, "_top", Race, pick, neo,
            (_, options) => BodySizeMatch.Rank(garment, options, neo.PathOf, bones));
        Assert.False(without.ContainsKey("_dwn"));
    }

    private static readonly (string Key, string Mod)[] Bodies =
        [("rue", LocalData.RueMod), ("yab", LocalData.YabMod), ("yab-buff", LocalData.YabMod), ("rosaline", LocalData.RosalineMod)];

    private static (int Exit, JsonNode Report, string Err) SizeSet(string copy, string bodies, params string[] more)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int exit = RefitCli::Proteus.Refit.Program.Dispatch(
            ["--size-set", copy, "--bodies", bodies, "--remake", "--mods-root", LocalData.Path(LocalData.Mods),
             "--game", LocalData.Path(LocalData.GameData), "--uvmaps", LocalData.Path(LocalData.UvMaps), .. more],
            stdout, stderr);
        return (exit, JsonNode.Parse(stdout.ToString())!, stderr.ToString());
    }

    /// <summary>The size's model in the work copy, by its option name in the size record.</summary>
    private static string SizeFile(string copy, string option)
    {
        var record = JsonNode.Parse(File.ReadAllText(Path.Combine(copy, "Proteus", "bodyretarget.json")))!;
        var file = record["Options"]!.AsArray()
                                     .FirstOrDefault(o => string.Equals((string?)o!["Name"], option, StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidOperationException($"no size \"{option}\" in the record");
        return BodySizeCatalog.ResolveCaseInsensitive(copy, (string)file["File"]!);
    }

    [LocalDataFact(LocalData.SlayRideMod, LocalData.NeolitheMod, LocalData.RueMod, LocalData.YabMod, LocalData.RosalineMod,
                   LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-hem-legs-tuck-1")]
    [Trait("Plan", "EDGE-hem-legs-tuck-24")]
    public void Slay_Ride_size_set_onto_four_bodies_refits_the_hips()
    {
        string copy = SizeSetBatchData.CopyOf(LocalData.SlayRideMod);
        try
        {
            var (exit, report, err) = SizeSet(copy, string.Join(",", Bodies.Select(b => b.Key)));
            Assert.True(exit == 0, err[^Math.Min(err.Length, 4000)..]);
            Assert.DoesNotContain("hem's legs not read", err);

            var (_, authored, _) = Garment();
            var neo = Neolithe();
            var small = new BodySurface(ModelPartReader.Read(File.ReadAllBytes(
                neo.PathOf(SizeSetRefit.OptionByFile(neo.For("_dwn", Race), SfwSmall)!)))!, BodySurface.CellFor(0.01f));
            var band = HipBand(authored, small);
            output.WriteLine($"hip band: {band.Count} cloth vertices");
            Assert.True(band.Count > 100, $"only {band.Count} cloth vertices near the hips");

            int sizes = 0;
            foreach (var (key, mod) in Bodies)
            {
                var table = SupportedBodies.Of(key, "_top", true) ?? SupportedBodies.Of(key, "_top", false)!;
                var cat = BodySizeCatalog.Read(LocalData.Path(mod));
                foreach (var size in table.Sizes)
                {
                    string option = $"{table.Label} {size.Name}";
                    Assert.Contains($"{option}: hips:", err);
                    var legs = SizeSetRefit.OptionByFile(cat.For("_dwn", Race), size.LegsRel!)
                               ?? throw new InvalidOperationException($"{option}: no legs {size.LegsRel} in {mod}");
                    var made = ModelPartReader.Read(File.ReadAllBytes(SizeFile(copy, option)))!;
                    var on = BodySizeMatch.ClothAgainst(made, cat.PathOf(legs))!.Value;
                    float share = (float)on.Inside / Math.Max(1, on.Near);
                    output.WriteLine($"{option}: {on.Inside} of {on.Near} near its legs inside ({share:P1}), gap {on.Gap * 1000:F2} mm");
                    Assert.True(share <= 0.05f, $"{option}: {share:P1} of the cloth near its legs sits inside them");

                    var (folded, broken) = NewFolds(authored, made, band);
                    output.WriteLine($"{option}: hip band {folded} new folds, {broken} new non-finite corners");
                    Assert.Equal(0, broken);
                    Assert.Equal(0, folded);
                    sizes++;
                }
            }
            Assert.Equal(12, sizes);
            output.WriteLine($"{(double?)report["seconds"]} s");
        }
        finally
        {
            SizeSetBatchData.Delete(copy);
        }
    }

    [LocalDataFact(LocalData.SlayRideMod, LocalData.NeolitheMod, LocalData.RueMod, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-hem-legs-tuck-6")]
    [Trait("Plan", "EDGE-hem-legs-tuck-16")]
    [Trait("Plan", "EDGE-hem-legs-tuck-10")]
    [Trait("Plan", "EDGE-hem-legs-tuck-25")]
    public void Slay_Ride_size_set_pin_and_reading_agree()
    {
        string read = SizeSetBatchData.CopyOf(LocalData.SlayRideMod);
        string pinned = SizeSetBatchData.CopyOf(LocalData.SlayRideMod);
        try
        {
            var (exitRead, _, errRead) = SizeSet(read, "rue");
            Assert.True(exitRead == 0, errRead);
            var (exitPinned, report, errPinned) = SizeSet(pinned, "rue", "--legs-from", SfwSmall);
            Assert.True(exitPinned == 0, errPinned);

            Assert.Contains("the reading agrees", errPinned);
            Assert.DoesNotContain(report["warnings"]!.AsArray(), w => ((string?)w ?? "").Contains("source garments"));

            var table = SupportedBodies.Of("rue", "_top", true) ?? SupportedBodies.Of("rue", "_top", false)!;
            foreach (var size in table.Sizes)
            {
                string option = $"{table.Label} {size.Name}";
                Assert.True(File.ReadAllBytes(SizeFile(read, option)).AsSpan().SequenceEqual(File.ReadAllBytes(SizeFile(pinned, option))),
                            $"{option}: the pinned and read sizes differ");
            }
        }
        finally
        {
            SizeSetBatchData.Delete(read);
            SizeSetBatchData.Delete(pinned);
        }
    }

    /// <summary>The authored garment's cloth vertices within <see cref="BodySizeMatch.ClothReach"/> of the legs it was
    /// made on: the hip band.</summary>
    private static HashSet<int> HipBand(ModelParts garment, BodySurface legs)
    {
        var band = new HashSet<int>();
        int vc = garment.Positions.Length / 3;
        foreach (var part in garment.Parts)
        {
            if (part.Island >= 0 || SecondSkinWriter.IsBodySkinMaterial(part.Material)) continue;
            foreach (int v in part.Triangles)
                if (v >= 0 && v < vc && legs.Nearest(At(garment, v), BodySizeMatch.ClothReach, out _)) band.Add(v);
        }
        return band;
    }

    private static Vector3 At(ModelParts m, int v) => new(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);

    /// <summary>
    /// Cloth triangles in the hip band that were at least 1 mm² and faced their authored way, now turned against it or
    /// collapsed; and corners that are no longer finite. The cloth's numbering must be the authored one — a size set keeps
    /// it, adding only the new body's skin — so each cloth part's triangles are asserted identical, never skipped.
    /// </summary>
    private static (int Folded, int Broken) NewFolds(ModelParts authored, ModelParts made, HashSet<int> band)
    {
        var clothA = authored.Parts.Where(p => p.Island < 0 && !SecondSkinWriter.IsBodySkinMaterial(p.Material)).ToList();
        var clothM = made.Parts.Where(p => p.Island < 0 && !SecondSkinWriter.IsBodySkinMaterial(p.Material)).ToList();
        Assert.Equal(clothA.Select(p => p.Triangles.Length), clothM.Select(p => p.Triangles.Length));

        int folded = 0;
        var broken = new HashSet<int>();
        for (int k = 0; k < clothA.Count; k++)
        {
            var tris = clothA[k].Triangles;
            Assert.Equal(tris, clothM[k].Triangles);
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                if (!band.Contains(a) && !band.Contains(b) && !band.Contains(c)) continue;
                foreach (int v in new[] { a, b, c })
                {
                    var p = At(made, v);
                    if (!(float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z)) && float.IsFinite(At(authored, v).X))
                        broken.Add(v);
                }
                var was = Vector3.Cross(At(authored, b) - At(authored, a), At(authored, c) - At(authored, a));
                if (was.Length() / 2 < 1e-6f) continue;
                var now = Vector3.Cross(At(made, b) - At(made, a), At(made, c) - At(made, a));
                if (now.Length() / 2 < 1e-8f || Vector3.Dot(Vector3.Normalize(was), now) <= 0f) folded++;
            }
        }
        return (folded, broken.Count);
    }
}
