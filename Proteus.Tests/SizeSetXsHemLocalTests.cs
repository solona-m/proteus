extern alias RefitCli;

using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// Neolithe XS of a garment made on Bibo+ (plan xs-hem-small-hips), on the reported mod: In the Club's Small dress, whose
/// skirt sat up to 5.7 mm inside Neolithe's Small hips at XS. Sized through the CLI from the pack as it shipped.
/// </summary>
[Trait("Speed", "Slow")]
public sealed class SizeSetXsHemLocalTests(ITestOutputHelper output)
{
    private const string Pack = LocalData.ModPacks + ":In the Club - by Solona.pmp";
    private const string Skirt = SizeSetBatchData.Heartthrob + "/bottom size/small/chara/equipment/e6071/model/c0201e6071_dwn.mdl";
    private const string Top = "chara/equipment/e9071/model/c0201e9071_top.mdl";
    private const string Dwn = "chara/equipment/e9071/model/c0201e9071_dwn.mdl";

    /// <summary>A mod of the dress's Small alone in a "Size" group, with Heartthrob's Small skirt beside it when asked —
    /// in the same option, or only in a second one giving the same dress.</summary>
    private static string Mod(bool skirt, bool ownOption = false)
    {
        string root = SizeSetBatchData.NewCopy();
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "top.mdl"),
                           LocalData.PackEntryEndingWith(Pack, "size/small/chara/equipment/e9071/model/c0201e9071_top.mdl"));
        if (skirt) File.Copy(LocalData.Path(Skirt), Path.Combine(root, "dwn.mdl"));
        string legs = $", \"{Dwn}\": \"dwn.mdl\"";
        string second = ownOption ? $", {{ \"Name\": \"With skirt\", \"Files\": {{ \"{Top}\": \"top.mdl\"{legs} }} }}" : "";
        if (!skirt || ownOption) legs = "";
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile), $$"""
            { "FileVersion": 4, "Name": "Dress",
              "DefaultData": { "Files": {}, "FileSwaps": {}, "Manipulations": [] },
              "Groups": [ { "Version": 0, "Name": "Size", "Type": "Single", "Priority": 0, "DefaultSettings": 0,
                            "Options": [ { "Name": "Small", "Files": { "{{Top}}": "top.mdl"{{legs}} } }{{second}} ] } ] }
            """);
        return root;
    }

    private static (JsonNode Report, string Log) Size(string root)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int exit = RefitCli::Proteus.Refit.Program.Dispatch(
            ["--size-set", root, "--bodies", "neolithe", "--mods-root", LocalData.Path(LocalData.Mods),
             "--game", LocalData.Path(LocalData.GameData), "--uvmaps", LocalData.Path(LocalData.UvMaps)], stdout, stderr);
        string log = stderr.ToString();
        Assert.True(exit == 0, log[^Math.Min(log.Length, 4000)..]);
        return (JsonNode.Parse(stdout.ToString())!, log);
    }

    private static JsonNode Outcome(JsonNode report, string slot, string option)
        => report["sizes"]!.AsArray().Single(s => (string?)s!["slot"] == slot && (string?)s["option"] == option)!;

    [LocalDataFact(Pack, SizeSetBatchData.Bibo, SizeSetBatchData.Neolithe, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-xs-hem-small-hips-1")]
    public void Dress_xs_clears_the_small_hips() // [AC-xs-hem-small-hips-1]
    {
        string root = Mod(skirt: false);
        try
        {
            var (report, log) = Size(root);
            Assert.Equal("made", (string?)Outcome(report, "_top", "Neolithe XS")["status"]);

            var record = BodyRetargetWriter.ReadRecord(root)!;
            var entry = record.Options.Single(e => e.Name == "Neolithe XS" && e.GamePath == Top);
            var dress = ModelPartReader.Read(File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(root, entry.File)))!;
            var neo = BodySizeCatalog.Read(LocalData.Path(SizeSetBatchData.Neolithe));
            var small = SizeSetRefit.OptionByFile(neo.For("_dwn", "0201"), "default legs - smallclothes/sfw small.mdl")!;
            var (near, inside, deepest) = Against(dress, neo.PathOf(small));
            int xs = (int)Outcome(report, "_top", "Neolithe XS")["folded"]!, s = (int)Outcome(report, "_top", "Neolithe S")["folded"]!;
            output.WriteLine($"XS: {inside} of {near} cloth points near the Small legs inside them, {deepest * 1000:F2} mm deep; folded XS {xs}, S {s}");

            Assert.Contains("Neolithe XS: hips: ", log);
            Assert.True(near > 100, $"only {near} cloth points near the Small legs");
            Assert.True(inside == 0, $"{inside} of {near} cloth points more than 0.2 mm inside the Small legs, {deepest * 1000:F2} mm deep");
            Assert.True(xs <= s, $"{xs} folded faces at XS, {s} at S");
        }
        finally
        {
            SizeSetBatchData.Delete(root);
        }
    }

    [LocalDataFact(Pack, Skirt, SizeSetBatchData.Bibo, SizeSetBatchData.Neolithe, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-xs-hem-small-hips-4")]
    public void Outfit_with_its_own_legs_keeps_its_hem_at_xs() // [AC-xs-hem-small-hips-4]
    {
        string root = Mod(skirt: true);
        try
        {
            var (report, log) = Size(root);
            output.WriteLine(string.Join("\n", log.Split('\n').Where(l => l.Contains("hips") || l.Contains("legs"))));
            Assert.Equal("made", (string?)Outcome(report, "_top", "Neolithe XS")["status"]);
            Assert.Equal(SizeSetRefit.Codes.NoOwnLegs, (string?)Outcome(report, "_dwn", "Neolithe XS")["reasonCode"]);
            Assert.DoesNotContain("Neolithe XS: hips: ", log);
            Assert.Contains("Neolithe XS: hips left as they are: its legs keep the author's at this size", log);
            // The hem was readable: the sizes with legs of their own move it, and say nothing of holding it.
            Assert.Contains("Neolithe S: hips: ", log);
            Assert.DoesNotContain("Neolithe S: hips left as they are", log);
        }
        finally
        {
            SizeSetBatchData.Delete(root);
        }
    }

    [LocalDataFact(Pack, Skirt, SizeSetBatchData.Bibo, SizeSetBatchData.Neolithe, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "EDGE-xs-hem-small-hips-13")]
    public void Dress_moves_its_hem_when_only_another_option_has_legs() // [EDGE-xs-hem-small-hips-13]
    {
        string root = Mod(skirt: true, ownOption: true);
        try
        {
            var (report, log) = Size(root);
            Assert.Equal("Small", (string?)Outcome(report, "_top", "Neolithe XS")["cutFrom"]);
            Assert.Contains("Neolithe XS: hips: ", log);
            Assert.DoesNotContain("hips left as they are", log);
        }
        finally
        {
            SizeSetBatchData.Delete(root);
        }
    }

    /// <summary>The garment's cloth points within <see cref="BodySizeMatch.ClothReach"/> of a body, how many of them lie
    /// more than 0.2 mm inside it, and the deepest.</summary>
    private static (int Near, int Inside, float Deepest) Against(ModelParts garment, string bodyPath)
    {
        var body = new BodySurface(ModelPartReader.Read(File.ReadAllBytes(bodyPath))!, BodySurface.CellFor(0.01f));
        int near = 0, inside = 0;
        float deepest = 0f;
        foreach (int v in garment.Parts.Where(p => p.Island < 0 && !SecondSkinWriter.IsBodySkinMaterial(p.Material))
                                       .SelectMany(p => p.Triangles).Distinct())
        {
            var p = new Vector3(garment.Positions[v * 3], garment.Positions[v * 3 + 1], garment.Positions[v * 3 + 2]);
            if (!body.Nearest(p, BodySizeMatch.ClothReach, out var hit)) continue;
            near++;
            float depth = -Vector3.Dot(p - hit.Point, hit.Normal);
            if (depth > 0.0002f) inside++;
            deepest = MathF.Max(deepest, depth);
        }
        return (near, inside, deepest);
    }
}
