extern alias RefitCli;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using Data = Proteus.Tests.SizeSetBatchData;

namespace Proteus.Tests;

/// <summary>
/// Cyberfluff 2077 Bomber Jacket moved off the gloves slot onto the Acacia Bracelet (a0134, wrists) — its game path
/// repointed in a copy of the shipped pack, its own hands tagged <c>atr_wv_j</c> as the released pack hides them — sized
/// through the CLI with --made-on Bibo+ --made-on-size M for Bibo and Rue: upscale's own path. Then run again on the
/// same copy without --remake.
/// </summary>
public sealed class BomberWristsRun : IDisposable
{
    internal static readonly string[] Needs = [Data.BomberPack, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.TbseUvMaps];

    internal const string GlovePath = "chara/equipment/e6116/model/c0201e6116_glv.mdl";
    internal const string WristsPath = "chara/accessory/a0134/model/c0201a0134_wrs.mdl";
    internal const string HideHands = "atr_wv_j";

    internal string Copy { get; } = "";
    internal string ModsRoot { get; } = "";
    internal HashSet<string> Before { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal byte[] Author { get; } = [];
    internal int Exit { get; } = -1;
    internal JsonObject Report { get; } = new();
    internal JsonObject Again { get; } = new();
    internal string Log { get; } = "";
    internal double SetupSeconds { get; }

    public BomberWristsRun()
    {
        if (LocalData.Missing(Needs) != null) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Copy = Data.UnpackedPack(Data.BomberPack);
        int repointed = 0;
        foreach (string json in Directory.GetFiles(Copy, "*.json"))
        {
            string text = File.ReadAllText(json);
            string moved = Regex.Replace(text, Regex.Escape(GlovePath), _ => { repointed++; return WristsPath; },
                                         RegexOptions.IgnoreCase);
            if (moved != text) File.WriteAllText(json, moved);
        }
        if (repointed != 1) throw new InvalidOperationException($"{repointed} redirects of {GlovePath} in the pack, not 1");

        // The released pack hides the jacket's own hands on the bracelet: their skin submeshes carry atr_wv_j.
        string model = Directory.GetFiles(Copy, "c0201e6116_glv.mdl", SearchOption.AllDirectories).Single();
        byte[] bytes = File.ReadAllBytes(model);
        var parts = ModelPartReader.Read(bytes)!;
        var hands = parts.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material))
                         .Select(p => p.Label.Split('.')).Select(a => (int.Parse(a[0], CultureInfo.InvariantCulture) - 1,
                                                                       int.Parse(a[1], CultureInfo.InvariantCulture) - 1))
                         .Distinct().ToList();
        if (hands.Count == 0) throw new InvalidOperationException("no skin submesh in the jacket");
        Author = ModelAttributeWriter.AddAttribute(bytes, HideHands, hands);
        File.WriteAllBytes(model, Author);

        Before.UnionWith(Directory.GetFiles(Copy, "*", SearchOption.AllDirectories));
        ModsRoot = Data.ModsRootWith(Data.Bibo, Data.Rue);
        (Exit, Report, Log) = Size();
        SetupSeconds = clock.Elapsed.TotalSeconds;
        Again = Size().Report;
    }

    private (int Exit, JsonObject Report, string Log) Size()
    {
        string report = Copy + "-report.json";
        var stderr = new StringWriter();
        int exit = RefitCli::Proteus.Refit.Program.Dispatch(
            ["--size-set", Copy, "--bodies", "bibo,rue", "--no-ends", "--mods-root", ModsRoot,
             "--game", LocalData.Path(LocalData.GameData), "--uvmaps", LocalData.Path(LocalData.TbseUvMaps),
             "--made-on", Data.Folder(Data.Bibo), "--made-on-size", "M", "--report", report],
            TextWriter.Null, stderr);
        var parsed = new JsonObject();
        if (File.Exists(report))
        {
            parsed = JsonNode.Parse(File.ReadAllText(report))!.AsObject();
            File.Delete(report);
        }
        return (exit, parsed, stderr.ToString());
    }

    public void Dispose()
    {
        Data.Delete(Copy);
        Data.DeleteModsRoot(ModsRoot);
    }
}

[Trait("Speed", "Slow")]
public class SizeSetWristsMadeOnLocalTests(ITestOutputHelper output, BomberWristsRun bomber) : IClassFixture<BomberWristsRun>
{
    private const string Piece = "Bracelets — a0134";

    /// <summary>
    /// How far inside a body cloth may sit before it counts as buried: within 0.5 mm is the surface (the step-0 probe's
    /// band, 2026-12-09).
    /// </summary>
    private const float InsideBelow = -0.0005f;

    /// <summary>Measured alone on 2026-12-09 (build 1537 base): setup (unpack, mods root, one CLI run) 30.0 s; each made
    /// size 1.7–7.9 s (Bibo 1.7/3.1 s, Rue 7.1–7.9 s). A record, not a bound: the suite's budget is kept by
    /// SuiteBudgetTests and the release run's trx timings.</summary>
    private const double MeasuredSetupSeconds = 30.0;

    /// <summary>
    /// Folded faces a made size may have: what each measured on 2026-12-09 — Bibo S and L 0; Rue S 16, M 16, L 20. All on
    /// the hem band at the sides and back of the hips (y ≈ 0.96), where the hem rides up onto Rue's wider hips and the
    /// clearing squeezes a few of its 32,769 triangles (about 12 mm² each) over. Without the hips the hem sat up to
    /// 12.2 mm inside Rue's hips (103 points). Well under solona-art/scripts/drop_folded.py LIMIT (100).
    /// </summary>
    private const int MostFolded = 20;

    /// <summary>Folded faces a Bibo+ size may have: none, as measured.</summary>
    private const int MostFoldedBibo = 0;

    private List<JsonObject> Rows(JsonObject report)
        => report["sizes"]!.AsArray().OfType<JsonObject>()
                 .Where(s => ((string?)s["gamePath"])?.Equals(BomberWristsRun.WristsPath, StringComparison.OrdinalIgnoreCase) == true)
                 .ToList();

    private List<JsonObject> Rows() => Rows(bomber.Report);

    private List<JsonObject> Made() => Rows().Where(s => (string?)s["status"] == "made").ToList();

    private void Print()
    {
        output.WriteLine($"setup {bomber.SetupSeconds:F1} s, exit {bomber.Exit}");
        foreach (var s in bomber.Report["sizes"]?.AsArray().OfType<JsonObject>() ?? [])
            output.WriteLine($"{s["gamePath"]} {s["option"]} {s["status"]} {s["reasonCode"]} folded {s["folded"]} "
                           + $"{s["seconds"]} s — {s["reason"]}");
    }

    /// <summary>The model each made option saved, by option name.</summary>
    private Dictionary<string, byte[]> Saved()
    {
        var redirects = PenumbraModMeta.ReadAllRedirects(bomber.Copy);
        var byOption = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var row in Made())
        {
            string option = (string)row["option"]!;
            var file = redirects.Where(r => r.GamePath.Equals(BomberWristsRun.WristsPath, StringComparison.OrdinalIgnoreCase)
                                            && r.Source.EndsWith(" / " + option, StringComparison.Ordinal))
                                .Select(r => r.File).Single();
            byOption[option] = File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(bomber.Copy, file));
        }
        return byOption;
    }

    /// <summary>The chest body a made row was cut onto: its body mod's file of the row's size.</summary>
    private static string TargetChest(JsonObject row)
    {
        string option = (string)row["option"]!;
        var (key, need) = option.StartsWith("Bibo ", StringComparison.Ordinal) ? ("bibo", Data.Bibo) : ("rue", Data.Rue);
        var table = SupportedBodies.Of(key, "_top", false)!;
        var rel = table.Sizes.Single(s => SupportedBodies.OptionName(table, s) == option).Rel;
        return BodySizeCatalog.ResolveCaseInsensitive(LocalData.Path(need), rel);
    }

    private static float Mune(XivLiveMesh.SkinnedMesh skin, int v)
    {
        const int K = XivLiveMesh.SkinnedMesh.MaxInfluences;
        float m = 0;
        for (int k = 0; k < K; k++)
        {
            float w = skin.BoneWeights[v * K + k];
            if (w <= 0) continue;
            string bone = skin.BoneNames[skin.BoneIndices[v * K + k]];
            if (bone.StartsWith("j_mune", StringComparison.Ordinal) || bone.StartsWith("iv_c_mune", StringComparison.Ordinal))
                m += w;
        }
        return m;
    }

    /// <summary>
    /// Cloth over the breast buried in the chest: cloth (not body skin) vertices whose nearest chest point carries more
    /// than 0.3 of j_mune_*/iv_c_mune_* weight and that sit more than <see cref="InsideBelow"/> inside it. With the
    /// deepest.
    /// </summary>
    internal static (int Count, float Deepest) BreastInside(byte[] garmentBytes, byte[] chestBytes)
    {
        var garment = ModelPartReader.Read(garmentBytes)!;
        var chest = ModelPartReader.Read(chestBytes)!;
        var skin = ModelSkinReader.Read(chestBytes, null, null)!;
        var surface = new BodySurface(chest, 0.01f);
        int count = 0;
        float deepest = 0f;
        var cloth = garment.Parts.Where(p => p.Island < 0 && !SecondSkinWriter.IsBodySkinMaterial(p.Material))
                           .SelectMany(p => p.Triangles).Distinct();
        foreach (int v in cloth)
        {
            var p = new Vector3(garment.Positions[v * 3], garment.Positions[v * 3 + 1], garment.Positions[v * 3 + 2]);
            if (!surface.Nearest(p, 0.03f, out var hit)) continue;
            float standoff = Vector3.Dot(p - hit.Point, hit.Normal);
            float mune = Mune(skin, hit.A) * hit.U + Mune(skin, hit.B) * hit.V + Mune(skin, hit.C) * hit.W;
            if (mune <= 0.3f || standoff >= InsideBelow) continue;
            count++;
            deepest = Math.Min(deepest, standoff);
        }
        return (count, deepest);
    }

    private static int SkinTriangles(ModelParts model)
        => model.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material)).Sum(p => p.TriangleCount);

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-wrists-jacket-made-on-1")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-10")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-21")]
    public void Bomber_on_the_bracelet_gets_Bibo_and_Rue_sizes() // [AC-wrists-jacket-made-on-1] [EDGE-wrists-jacket-made-on-10] [EDGE-wrists-jacket-made-on-21]
    {
        Print();
        Assert.Equal(0, bomber.Exit);
        var rows = Rows();
        foreach (string size in new[] { "Bibo S", "Bibo L", "Rue S", "Rue M", "Rue L" })
            Assert.Contains(rows, s => (string?)s["option"] == size && (string?)s["status"] == "made");
        Assert.All(rows.Where(s => ((string?)s["option"])?.StartsWith("Rue ", StringComparison.Ordinal) == true),
                   s => Assert.True((string?)s["status"] == "made" || (string?)s["reasonCode"] == SizeSetRefit.Codes.NoSuchSize,
                                    $"{s["option"]}: {s["status"]} {s["reasonCode"]}"));
        Assert.All(rows, s => Assert.Equal("_wrs", (string?)s["slot"]));
        Assert.DoesNotContain(rows, s => (string?)s["reasonCode"] is SizeSetRefit.Codes.Unreadable or SizeSetRefit.Codes.NotMadeOn);
        var cover = Regex.Match(bomber.Log, @"covers ([0-9.]+)% of Bibo\+ .*'s chest: tried on Made on as a jacket");
        Assert.True(cover.Success, "no cover line");
        Assert.True(float.Parse(cover.Groups[1].Value, CultureInfo.InvariantCulture) / 100f >= SizeSetRefit.JacketCoverAtLeast);
        Assert.Single(Regex.Matches(bomber.Log, @"taken as Bibo\+ .* by --made-on-size M"));
        Assert.Single(Regex.Matches(bomber.Log, Regex.Escape("its hem on the legs rides onto each size's hips")));
        Assert.DoesNotContain("(no source: a stand-in)", bomber.Log);
        Assert.DoesNotContain(rows, s => (string?)s["reasonCode"] == SizeSetRefit.Codes.AccessoryLeftOut);
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-wrists-jacket-made-on-2")]
    public void Bomber_on_the_bracelet_clears_the_breast_in_every_size() // [AC-wrists-jacket-made-on-2]
    {
        Print();
        // The measure sees the author's clip: on the Bibo+ size it was made on, cloth sits in the breast.
        var bibo = SupportedBodies.Of("bibo", "_top", false)!;
        byte[] madeOn = File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(LocalData.Path(Data.Bibo),
                                                                                   bibo.Sizes.First(s => s.Name == "M").Rel));
        var (authored, authoredDeepest) = BreastInside(bomber.Author, madeOn);
        output.WriteLine($"author's file on Bibo+ M: {authored} breast cloth inside, deepest {authoredDeepest * 1000f:F1} mm");
        Assert.True(authored >= 1, "the author's clip is not seen");

        var made = Made();
        Assert.NotEmpty(made);
        var saved = Saved();
        foreach (var row in made)
        {
            string option = (string)row["option"]!;
            byte[] model = saved[option];
            string chest = TargetChest(row);
            Assert.True(ModelPartReader.Read(model) != null, $"{option} does not read back");
            var (inside, deepest) = BreastInside(model, File.ReadAllBytes(chest));
            var against = BodySizeMatch.ClothAgainst(ModelPartReader.Read(model)!, chest);
            output.WriteLine($"{option}: {inside} breast cloth inside (deepest {deepest * 1000f:F1} mm); cloth against the "
                           + $"chest {against}; folded {row["folded"]}");
            Assert.Equal(0, inside);
            Assert.NotNull(against);
            var on = against.Value;
            Assert.True(on.Inside <= on.Near * KeepEnds.SiblingInsideAtMost, $"{option}: {on.Inside} of {on.Near} inside");
            int most = option.StartsWith("Bibo ", StringComparison.Ordinal) ? MostFoldedBibo : MostFolded;
            Assert.True((int)row["folded"]! <= most, $"{option}: {row["folded"]} folded faces, {most} at most");
        }
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-wrists-jacket-made-on-3")]
    public void Bomber_on_the_bracelet_skips_Bibo_M_and_warns_once() // [AC-wrists-jacket-made-on-3]
    {
        Print();
        Assert.Contains(Rows(), s => (string?)s["option"] == "Bibo M" && (string?)s["status"] == "skipped"
                                     && (string?)s["reasonCode"] == SizeSetRefit.Codes.MadeOnIt);
        var warnings = bomber.Report["warnings"]!.AsArray().Select(w => (string?)w ?? "")
                             .Where(w => w.StartsWith(Piece, StringComparison.Ordinal)).ToList();
        Assert.Equal([string.Format(Strings.SizeSet.MadeOnGivenFmt, Piece, "Bibo+", "M")], warnings);
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-wrists-jacket-made-on-4")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-16")]
    public void Bomber_on_the_bracelet_hem_follows_the_hips() // [AC-wrists-jacket-made-on-4] [EDGE-wrists-jacket-made-on-16]
    {
        foreach (string size in new[] { "Rue S", "Rue M", "Rue L" })
            Assert.Matches(new Regex($@"{Regex.Escape(Piece)} {size}: hips: "), bomber.Log);
        foreach (string size in new[] { "Bibo S", "Bibo L" })
        {
            Assert.Contains($"{Piece} {size}: hips left as they are: no legs known for it", bomber.Log);
            Assert.Contains(Rows(), s => (string?)s["option"] == size && (string?)s["status"] == "made");
        }
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-15")]
    public void Bomber_on_the_bracelet_keeps_its_hidden_hands() // [EDGE-wrists-jacket-made-on-15]
    {
        var author = ModelPartReader.Read(bomber.Author)!;
        int skin = SkinTriangles(author);
        Assert.True(skin > 0);
        foreach (var (option, model) in Saved())
        {
            var parts = ModelPartReader.Read(model)!;
            Assert.Equal(skin, SkinTriangles(parts));
            int bit = parts.AttributeNames.ToList().IndexOf(BomberWristsRun.HideHands);
            Assert.True(bit >= 0, $"{option}: {BomberWristsRun.HideHands} dropped");
            Assert.All(parts.Parts.Where(p => p.Island < 0 && SecondSkinWriter.IsBodySkinMaterial(p.Material)),
                       p => Assert.True((p.AttributeMask & (1u << bit)) != 0, $"{option} {p.Label}: hands no longer hidden"));
        }
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-14")]
    public void Bomber_on_the_bracelet_run_again_is_already_there() // [EDGE-wrists-jacket-made-on-14]
    {
        var first = Made().Select(s => (string?)s["option"]).ToList();
        var again = Rows(bomber.Again);
        foreach (string? option in first)
            Assert.Contains(again, s => (string?)s["option"] == option && (string?)s["status"] == "skipped"
                                        && (string?)s["reasonCode"] == SizeSetRefit.Codes.AlreadyThere);
        Assert.Equal(0, (int)bomber.Again["made"]!);
    }

    [LocalDataFact(Data.BomberPack, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-wrists-jacket-made-on-1")]
    public void Bomber_on_the_bracelet_run_time_is_recorded() // [AC-wrists-jacket-made-on-1]
    {
        var seconds = Made().Select(s => (double)s["seconds"]!).OrderBy(s => s).ToList();
        output.WriteLine($"setup {bomber.SetupSeconds:F1} s (measured alone {MeasuredSetupSeconds} s); made sizes "
                       + $"{string.Join(", ", seconds.Select(s => s.ToString("F1", CultureInfo.InvariantCulture)))} s");
        Assert.NotEmpty(seconds);
        Assert.All(seconds, s => Assert.True(s > 0, "a made size reported no time"));
    }
}
