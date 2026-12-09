extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using Data = Proteus.Tests.SizeSetBatchData;
using SizeStatus = Proteus.Services.SizeSetRefit.SizeStatus;
using Codes = Proteus.Services.SizeSetRefit.Codes;

namespace Proteus.Tests;

/// <summary>
/// The size set's skinless shoes placed by <c>--made-on-size</c> and its garments on the wrists slot, on the real mods
/// they were made for (solona.art's Falling and Alter) and the game's own wrists models. Each runs whole size sets or
/// scans the game, so they are diagnostics: run on demand with the targeted filter, never in the quick or full suite.
/// </summary>
[Trait("Speed", "Slow")]
[Trait("Suite", "Diagnostic")]
public class SizeSetFallingAlterLocalTests(ITestOutputHelper output)
{
    private const string Race = "0201";
    private const string MensRace = "0101";
    private const string Harness = "chara/accessory/a0097/model/c0201a0097_wrs.mdl";
    private const string ScarletJacket = "chara/accessory/a0095/model/c0201a0095_wrs.mdl";
    private const string MensHarness = "chara/accessory/a0097/model/c0101a0097_wrs.mdl";
    private const string Shoes = "chara/equipment/e6108/model/c0201e6108_sho.mdl";
    private const string MensShoes = "chara/equipment/e6108/model/c0101e6108_sho.mdl";
    private const string AlterTop = "chara/equipment/e6108/model/c0201e6108_top.mdl";

    // Fewer bodies than the CLI's "all", so a fixture runs in minutes: the Made-on body and one other, and the men's.
    private static readonly string[] Keys = ["bibo", "rue"];

    private (SizeSetBatch.Outcome Outcome, SizeSetRefit.RunLog Log, string Said) Run(string copy, string[] bodies,
                                                                                     string? madeOnSize = null,
                                                                                     bool accessories = false,
                                                                                     IReadOnlyList<string>? keys = null,
                                                                                     Func<string, byte[]?>? readGame = null)
    {
        var said = new StringWriter();
        var (outcome, log) = Data.Batch(copy, keys ?? Keys, men: true, bodies, readGame: readGame ?? Data.Game(),
                                        madeOn: madeOnSize != null ? Data.Folder(Data.Bibo) : null, madeOnSize: madeOnSize,
                                        log: RefitCli::Proteus.Refit.ConsoleLog.To(said), accessories: accessories);
        foreach (var s in log.Sizes)
            output.WriteLine($"{s.GamePath} {s.Body} {s.Option} {s.Status} {s.ReasonCode} from={s.From} cutFrom={s.CutFrom} — {s.Reason}");
        foreach (var n in log.Notes) output.WriteLine($"note: {n}");
        foreach (var w in log.Warnings) output.WriteLine($"check in game: {w}");
        return (outcome, log, said.ToString());
    }

    private static bool Is(SizeSetRefit.SizeOutcome s, string gamePath)
        => string.Equals(s.GamePath, gamePath, StringComparison.OrdinalIgnoreCase);

    [LocalDataFact(Data.FallingPack, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-refit-ends-accessories-1")]
    [Trait("Plan", "AC-refit-ends-accessories-9")]
    [Trait("Plan", "EDGE-refit-ends-accessories-7")]
    public void Falling_womens_shoes_take_the_given_size() // [AC-refit-ends-accessories-1] [AC-refit-ends-accessories-9] [EDGE-refit-ends-accessories-7]
    {
        string copy = Data.UnpackedPack(Data.FallingPack);
        try
        {
            var before = Data.Shape(copy);
            var (_, log, said) = Run(copy, [Data.Bibo, Data.Rue, Data.Tbse], madeOnSize: "S");
            var shoes = log.Sizes.Where(s => Is(s, Shoes)).ToList();
            var made = shoes.Where(s => s.Status == SizeStatus.Made).ToList();
            Assert.NotEmpty(made);
            Assert.All(made, s => Assert.Null(s.CutFrom));
            Assert.Contains(made, s => s.Body == "rue");
            Assert.DoesNotContain(shoes, s => s.ReasonCode == Codes.AuthorsOwn || s.Status == SizeStatus.Failed);
            Assert.Contains(shoes, s => s.Body == "bibo" && (s.ReasonCode == Codes.MadeOnIt || s.Status == SizeStatus.Made));
            string shoeLabel = SizeSetRefit.PiecesOf(copy).Single(p => Is(p.GamePath, Shoes)).Label;
            Assert.Contains(string.Format(Strings.SizeSet.MadeOnGivenFmt, shoeLabel, "Bibo+", "S"), log.Warnings);
            Assert.Contains("by --made-on-size S", said);
            Assert.DoesNotContain("not placed on Bibo+", said);
            Assert.Contains(log.Sizes, s => Is(s, MensShoes) && s.Status == SizeStatus.Made);
            Data.AssertOnlyAppended(before, Data.Shape(copy));

            // A second run adds nothing.
            var first = Data.Shape(copy);
            var (_, again, _) = Run(copy, [Data.Bibo, Data.Rue, Data.Tbse], madeOnSize: "S");
            // Every size is already there or the one it was made on; a body not installed is still not installed.
            var notInstalled = log.Sizes.Where(s => s.ReasonCode == Codes.NotInstalled).Select(s => (s.GamePath, s.Body)).ToHashSet();
            Assert.All(again.Sizes.Where(s => Is(s, Shoes) || Is(s, MensShoes)),
                       s => Assert.True(s.ReasonCode is Codes.AlreadyThere or Codes.MadeOnIt
                                        || (s.ReasonCode == Codes.NotInstalled && notInstalled.Contains((s.GamePath, s.Body))),
                                        $"{s.GamePath} {s.Body}: {s.ReasonCode}"));
            Data.AssertOnlyAppended(first, Data.Shape(copy));
        }
        finally
        {
            Data.Delete(copy);
        }
    }

    [LocalDataFact(Data.FallingPack, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-refit-ends-accessories-3")]
    public void Falling_without_a_given_size_drops_the_womens_shoe_as_before() // [AC-refit-ends-accessories-3]
    {
        string copy = Data.UnpackedPack(Data.FallingPack);
        try
        {
            var said = new StringWriter();
            var log = Data.Batch(copy, Keys, men: false, [Data.Bibo, Data.Rue], readGame: Data.Game(),
                                 madeOn: Data.Folder(Data.Bibo), log: RefitCli::Proteus.Refit.ConsoleLog.To(said)).Log;
            Assert.DoesNotContain(log.Sizes, s => Is(s, Shoes) && s.Status == SizeStatus.Made);
            Assert.Contains("not placed on Bibo+: no option name", said.ToString());
        }
        finally
        {
            Data.Delete(copy);
        }
    }

    [LocalDataFact(Data.AlterPack, Data.IvcsBibo, Data.Bibo, Data.Rue, Data.Tbse, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-refit-ends-accessories-4")]
    [Trait("Plan", "AC-refit-ends-accessories-9")]
    [Trait("Plan", "EDGE-refit-ends-accessories-16")]
    [Trait("Plan", "EDGE-refit-ends-accessories-25")]
    [Trait("Plan", "AC-wrists-jacket-made-on-6")]
    public void Alter_harness_takes_the_chest_sizes() // [AC-refit-ends-accessories-4] [AC-refit-ends-accessories-9] [EDGE-refit-ends-accessories-16] [EDGE-refit-ends-accessories-25]
    {
        string copy = Data.UnpackedPack(Data.AlterPack);
        try
        {
            var before = Data.Shape(copy);
            var (_, log, _) = Run(copy, [Data.IvcsBibo, Data.Bibo, Data.Rue, Data.Tbse], accessories: true);
            var harness = log.Sizes.Where(s => Is(s, Harness)).ToList();
            var made = harness.Where(s => s.Status == SizeStatus.Made).ToList();
            Assert.NotEmpty(made);
            Assert.All(made, s => Assert.Equal("_wrs", s.Slot));
            Assert.All(made, s => Assert.Contains("Smallclothes", s.From!, StringComparison.OrdinalIgnoreCase));
            Assert.All(made, s => Assert.Null(s.CutFrom));
            var topOptions = log.Sizes.Where(s => Is(s, AlterTop) && s.Status == SizeStatus.Made).Select(s => s.Option).ToHashSet();
            Assert.Subset(topOptions, made.Select(s => s.Option).ToHashSet());
            // A group of ours (the harness is in a Multi group of the author's), only appended.
            string ours = Assert.Single(made.Select(s => s.Group).Distinct())!;
            Assert.DoesNotContain(before, g => g.Group == ours);
            Assert.All(made, s => Assert.Equal(0, s.Measures?.Folded ?? 0));
            // The men's harness: on the men's stand-in it reaches the waist too, so it is left out (decided: accepted, noted
            // in the report); never made, never a failure.
            Assert.Contains(log.Sizes, s => Is(s, MensHarness));
            Assert.All(log.Sizes.Where(s => Is(s, MensHarness)),
                       s => Assert.Contains(s.ReasonCode, new[] { Codes.AccessoryLeftOut, Codes.NotAGarment, Codes.Unreadable }));

            var original = ModelOf(copy, Harness, option: null);
            var redirects = PenumbraModMeta.ReadAllRedirects(copy)
                                           .Where(r => Is(r.GamePath, Harness) && r.Source.StartsWith(made[0].Group + " / ", StringComparison.Ordinal))
                                           .ToList();
            Assert.NotEmpty(redirects);
            foreach (var r in redirects)
            {
                var written = Read(BodySizeCatalog.ResolveCaseInsensitive(copy, r.File));
                Assert.NotNull(written);
                Assert.NotEqual(original.Positions, written!.Positions);
            }
            Data.AssertOnlyAppended(before, Data.Shape(copy));

            var first = Data.Shape(copy);
            var (_, again, _) = Run(copy, [Data.IvcsBibo, Data.Bibo, Data.Rue, Data.Tbse], accessories: true);
            Assert.All(again.Sizes.Where(s => Is(s, Harness)),
                       s => Assert.Contains(s.ReasonCode, new[] { Codes.AlreadyThere, Codes.MadeOnIt }));
            Data.AssertOnlyAppended(first, Data.Shape(copy));
        }
        finally
        {
            Data.Delete(copy);
        }
    }

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    [LocalDataFact(Data.AlterPack, Data.IvcsBibo, Data.Rue, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "EDGE-refit-ends-accessories-22")]
    public void Alter_harness_for_a_body_not_installed() // [EDGE-refit-ends-accessories-22]
    {
        string copy = Data.UnpackedPack(Data.AlterPack);
        try
        {
            // IVCS Bibo+ is what the harness was made over, but not a body sizes are made for: with it the only Bibo mod,
            // Bibo is not installed; Neolithe is asked for but not given.
            var (_, log, _) = Run(copy, [Data.IvcsBibo, Data.Rue], accessories: true, keys: ["bibo", "neolithe"]);
            var harness = log.Sizes.Where(s => Is(s, Harness)).ToList();
            Assert.Contains(harness, s => s.Body == "bibo" && s.ReasonCode == Codes.NotInstalled);
            Assert.Contains(harness, s => s.Body == "neolithe" && s.ReasonCode == Codes.NotInstalled);
            Assert.Equal(2, harness.Count);
        }
        finally
        {
            Data.Delete(copy);
        }
    }

    [LocalDataFact(Data.AlterPack, Data.IvcsBibo, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-refit-ends-accessories-6")]
    [Trait("Plan", "EDGE-refit-ends-accessories-24")]
    [Trait("Plan", "AC-wrists-jacket-made-on-6")]
    public void Alter_harness_alone_is_noted() // [AC-refit-ends-accessories-6] [EDGE-refit-ends-accessories-24]
    {
        string copy = Data.UnpackedPack(Data.AlterPack);
        try
        {
            // The top's group taken out of the temp copy's manifest: the harness has no outfit piece to be read by.
            RemoveGroupServing(copy, AlterTop);
            Assert.DoesNotContain(PenumbraModMeta.ReadAllRedirects(copy), r => Is(r.GamePath, AlterTop));
            var (_, log, said) = Run(copy, [Data.IvcsBibo, Data.Bibo, Data.Rue], accessories: true);
            foreach (var line in said.Split('\n').Where(l => l.Contains("covers", StringComparison.Ordinal))) output.WriteLine(line.Trim());
            var outcome = log.Sizes.Single(s => Is(s, Harness));
            if (outcome.ReasonCode == Codes.Unreadable)
                Assert.Contains(log.Notes, n => n == outcome.Reason);
            else
                Assert.Equal(Codes.NotAGarment, outcome.ReasonCode);
        }
        finally
        {
            Data.Delete(copy);
        }
    }

    /// <summary>Takes out of a mod's manifest every group with an option serving <paramref name="gamePath"/>: an embedded
    /// group from meta.json, or its group_*.json file.</summary>
    private static void RemoveGroupServing(string root, string gamePath)
    {
        static bool Serves(System.Text.Json.Nodes.JsonNode? group, string path)
            => group?["Options"]?.AsArray().Any(o => o?["Files"]?.AsObject().Any(f => Is(f.Key, path)) == true) == true;
        string meta = Path.Combine(root, PenumbraModMeta.MetaFile);
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(meta))!;
        if (node["Groups"] is System.Text.Json.Nodes.JsonArray groups)
        {
            foreach (var g in groups.Where(g => Serves(g, gamePath)).ToList()) groups.Remove(g);
            File.WriteAllText(meta, node.ToJsonString());
        }
        foreach (string file in Directory.GetFiles(root, "group_*.json"))
            if (Serves(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file)), gamePath)) File.Delete(file);
    }

    [LocalDataFact(Data.AlterPack, Data.IvcsBibo, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-refit-ends-accessories-7")]
    [Trait("Plan", "EDGE-refit-ends-accessories-20")]
    public void Alter_with_no_accessories_leaves_the_harness() // [AC-refit-ends-accessories-7] [EDGE-refit-ends-accessories-20]
    {
        string copy = Data.UnpackedPack(Data.AlterPack);
        try
        {
            var (_, log, _) = Run(copy, [Data.IvcsBibo, Data.Bibo, Data.Rue], accessories: false);
            Assert.DoesNotContain(log.Sizes, s => s.Slot == "_wrs");
            Assert.Contains(log.Sizes, s => Is(s, AlterTop) && s.Status == SizeStatus.Made);
            Assert.DoesNotContain(PenumbraModMeta.ReadAllRedirects(copy),
                                  r => Is(r.GamePath, Harness) && r.File.Contains(BodyRetargetWriter.Subfolder, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Data.Delete(copy);
        }
    }

    [LocalDataFact(Data.IvcsBibo, Data.Rue, Data.Neolithe, LocalData.GameData)]
    [Trait("Plan", "AC-refit-ends-accessories-5")]
    public void A_real_bracelet_is_not_sized() // [AC-refit-ends-accessories-5]
    {
        // A women's game wrists model (every one covers 0% off the forearm, by the gate), in a mod of its own, read with no
        // game reader so the copy is not dropped as the game's own model.
        var game = Data.Game();
        var (id, bytes) = Enumerable.Range(1, 400)
            .Select(i => (Id: i, Bytes: game($"chara/accessory/a{i:D4}/model/c0201a{i:D4}_wrs.mdl")))
            .Where(m => m.Bytes != null && ModelPartReader.Read(m.Bytes) != null)
            .Select(m => (m.Id, m.Bytes!))
            .First();
        string gamePath = $"chara/accessory/a{id:D4}/model/c0201a{id:D4}_wrs.mdl";
        string root = Data.NewCopy();
        Directory.CreateDirectory(root);
        try
        {
            var parts = ModelPartReader.Read(bytes)!;
            File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile),
                $"{{ \"FileVersion\": 4, \"Name\": \"Bracelet\", \"DefaultData\": {{ \"Files\": {{ \"{gamePath}\": \"wrs.mdl\" }}, "
                + "\"FileSwaps\": {}, \"Manipulations\": [] }, \"Groups\": [] }");
            File.WriteAllBytes(Path.Combine(root, "wrs.mdl"), bytes);
            var (_, log, said) = Run(root, [Data.IvcsBibo, Data.Rue, Data.Neolithe], accessories: true, keys: ["rue", "neolithe"],
                                     readGame: _ => null);
            output.WriteLine($"summary: {SizeSetRefit.Summarize(log, 0)}");
            Assert.Equal(SizeSetRefit.Summary.HadEverySize, SizeSetRefit.Summarize(log, 0));
            output.WriteLine($"a{id:D4}: {parts.Positions.Length / 3} vertices");
            foreach (var line in said.Split('\n').Where(l => l.Contains("covers", StringComparison.Ordinal))) output.WriteLine(line.Trim());
            var outcome = log.Sizes.Single(s => Is(s, gamePath));
            Assert.Equal(Codes.NotAGarment, outcome.ReasonCode);
            Assert.Empty(log.Notes);
        }
        finally
        {
            Data.Delete(root);
        }
    }

    /// <summary>A body measured against: its name, its part, the model and its rig (read from the same file).</summary>
    internal sealed record Measured(string Name, string Part, ModelParts Model, XivLiveMesh.SkinnedMesh? Skin)
    {
        public bool Chest => Part == "_top";
    }

    private static ModelParts? Read(string path) => File.Exists(path) ? ModelPartReader.Read(File.ReadAllBytes(path)) : null;

    private static Measured? Body(string name, string part, string path)
    {
        if (!File.Exists(path)) return null;
        byte[] bytes = File.ReadAllBytes(path);
        return ModelPartReader.Read(bytes) is { } model
            ? new Measured(name, part, model, ModelSkinReader.Read(bytes, null, null))
            : null;
    }

    /// <summary>A table body's size of one part in its installed mod: "M", else its first size.</summary>
    private static Measured? TableBody(string need, string key, string part, string race)
    {
        string dir = LocalData.Path(need);
        foreach (bool yas in new[] { false, true })
        {
            if (SupportedBodies.Of(key, part, yas) is not { } table) continue;
            var size = table.Sizes.FirstOrDefault(s => s.Name == "M") ?? table.Sizes[0];
            if (table.Race != race) continue;
            if (Body($"{table.Label} {size.Name}".Trim(), part, BodySizeCatalog.ResolveCaseInsensitive(dir, size.Rel)) is { } body)
                return body;
        }
        return null;
    }

    /// <summary>[IVCS] Bibo+'s Smallclothes chest: what Alter's top was read as made on.</summary>
    private static Measured IvcsSmallclothes()
    {
        var catalog = BodySizeCatalog.Read(LocalData.Path(SizeSetBatchData.IvcsBibo));
        var chest = catalog.For("_top", Race).First(o => o.Label.Contains("Smallclothes", StringComparison.OrdinalIgnoreCase));
        return Body("[IVCS] Bibo+ " + chest.Label, "_top", catalog.PathOf(chest))!;
    }

    /// <summary>A game wrists model of one id: the women's when the game has it, else the men's; null for neither.</summary>
    private static (string Race, ModelParts Model)? GameWrists(Func<string, byte[]?> game, int id)
    {
        foreach (string race in new[] { Race, MensRace })
            if (game($"chara/accessory/a{id:D4}/model/c{race}a{id:D4}_wrs.mdl") is { } bytes
                && ModelPartReader.Read(bytes) is { } model)
                return (race, model);
        return null;
    }

    private static float Share(ModelParts accessory, Measured body) => AccessoryCover.Share(accessory, body.Model);

    private static float Above(ModelParts accessory, Measured body)
        => AccessoryCover.ShareAboveForearm(accessory, body.Model, body.Skin, body.Chest);

    /// <summary>
    /// The measurement AccessoryCover.SizeSetGarment rests on, by a rule fixed before any number was seen:
    /// every game wrists model (the women's, else the men's on the men's body only) against the women's chests and legs,
    /// and Alter's harness and Scarlet's jacket on the three women's chests, by the cover off the forearm
    /// (<see cref="AccessoryCover.ShareAboveForearm"/>). maxReal is the largest real share, floor = max(maxReal, 1%),
    /// minGarment the smaller garment's smallest share; a clean gap is minGarment at least twice floor, and the threshold
    /// their geometric midpoint to two significant figures. No clean gap — Scarlet's alone included — is a stop, never a
    /// constant tuned by hand. Share alone is logged beside it, as the first gate measured.
    /// </summary>
    [LocalDataFact(SizeSetBatchData.IvcsBibo, SizeSetBatchData.Rue, SizeSetBatchData.Neolithe, SizeSetBatchData.Tbse,
                   SizeSetBatchData.AlterPack, SizeSetBatchData.ScarletPack, LocalData.GameData)]
    [Trait("Plan", "AC-refit-ends-accessories-4")]
    [Trait("Plan", "AC-refit-ends-accessories-5")]
    public void Wrists_cover_above_forearm_sets_SizeSetGarment()
    {
        var game = SizeSetBatchData.Game();
        var womens = new List<Measured>
        {
            IvcsSmallclothes(),
            TableBody(SizeSetBatchData.Rue, "rue", "_top", Race) ?? throw new InvalidOperationException("no Rue chest"),
            TableBody(SizeSetBatchData.Neolithe, "neolithe", "_top", Race) ?? throw new InvalidOperationException("no Neolithe chest"),
            TableBody(SizeSetBatchData.Rue, "rue", "_dwn", Race) ?? throw new InvalidOperationException("no Rue legs"),
            TableBody(SizeSetBatchData.Neolithe, "neolithe", "_dwn", Race) ?? throw new InvalidOperationException("no Neolithe legs"),
        };
        var mens = new List<Measured>
        {
            TableBody(SizeSetBatchData.Tbse, "tbse", "_top", MensRace) ?? throw new InvalidOperationException("no TBSE chest"),
            TableBody(SizeSetBatchData.Tbse, "tbse", "_dwn", MensRace) ?? throw new InvalidOperationException("no TBSE legs"),
        };
        foreach (var b in womens.Concat(mens))
        {
            int vc = b.Model.Positions.Length / 3;
            int forearm = b.Skin == null ? 0 : Enumerable.Range(0, vc).Count(v =>
                BodyRetarget.EndShareOf(b.Skin, v, AccessoryCover.IsForearmOrHand) >= AccessoryCover.ForearmShare);
            output.WriteLine($"body: {b.Name} ({b.Part}): {vc} vertices, {b.Skin?.VertexCount} weighted, {forearm} forearm or hand");
            Assert.True(b.Skin != null && b.Skin.VertexCount == vc, $"{b.Name}: its weights do not match its model");
            if (b.Chest) Assert.True(forearm > 0, $"{b.Name}: no forearm found");
        }

        // Every game wrists model, until 200 ids in a row are missing past the highest found.
        var shares = new List<(int Id, string Race, string Body, string Part, float Share, float Above)>();
        int highest = 0, misses = 0, id = 1, womensCount = 0, mensCount = 0;
        for (; misses < 200; id++)
        {
            if (GameWrists(game, id) is not { } found)
            {
                misses++;
                continue;
            }
            misses = 0;
            highest = id;
            if (found.Race == Race) womensCount++;
            else mensCount++;
            foreach (var body in found.Race == Race ? womens : mens)
                shares.Add((id, found.Race, body.Name, body.Part, Share(found.Model, body), Above(found.Model, body)));
        }
        output.WriteLine($"wrists models: {womensCount} women's, {mensCount} men's only; highest id a{highest:D4}, scan "
                         + $"stopped at a{id - 1:D4}");
        Assert.True(womensCount + mensCount >= 50, $"only {womensCount + mensCount} wrists models found: the wrong game folder?");
        Assert.All(shares.Where(s => s.Race == MensRace), s => Assert.Contains(s.Body, mens.Select(b => b.Name)));

        var maxShare = shares.MaxBy(s => s.Share);
        var maxReal = shares.MaxBy(s => s.Above);
        output.WriteLine($"share alone: max {maxShare.Share:P2} (a{maxShare.Id:D4} c{maxShare.Race} on {maxShare.Body}, {maxShare.Part})");
        output.WriteLine($"maxReal (off the forearm): {maxReal.Above:P2} (a{maxReal.Id:D4} c{maxReal.Race} on {maxReal.Body}, "
                         + $"{maxReal.Part}; share alone {maxReal.Share:P2})");
        foreach (string part in new[] { "_top", "_dwn" })
        {
            var ordered = shares.Where(s => s.Part == part).Select(s => s.Above).OrderBy(s => s).ToList();
            output.WriteLine($"{part}: 95th percentile {ordered[(int)(ordered.Count * 0.95)]:P2}, max {ordered[^1]:P2}");
        }
        foreach (var top in shares.OrderByDescending(s => s.Above).Take(10))
            output.WriteLine($"  a{top.Id:D4} c{top.Race} {top.Above:P2} (share alone {top.Share:P2}) on {top.Body} ({top.Part})");

        string alter = SizeSetBatchData.UnpackedPack(SizeSetBatchData.AlterPack);
        string scarlet = SizeSetBatchData.UnpackedPack(SizeSetBatchData.ScarletPack);
        try
        {
            var chests = womens.Where(b => b.Chest).ToList();
            var garments = new[]
            {
                ("Alter's harness", ModelOf(alter, Harness, option: null)),
                ("Scarlet's jacket", ModelOf(scarlet, ScarletJacket, option: "Neolithe XS")),
            };
            var garmentShares = new List<(string Piece, string Body, float Above)>();
            foreach (var (piece, model) in garments)
                foreach (var b in chests)
                {
                    float above = Above(model, b);
                    garmentShares.Add((piece, b.Name, above));
                    output.WriteLine($"{piece}: {above:P2} off the forearm of {b.Name} (share alone {Share(model, b):P2})");
                }
            var minGarment = garmentShares.MinBy(s => s.Above);
            float floor = Math.Max(maxReal.Above, 0.01f);
            output.WriteLine($"minGarment: {minGarment.Above:P2} ({minGarment.Piece} on {minGarment.Body}); floor {floor:P2}; "
                             + $"margin {minGarment.Above / floor:F2}x");
            double mid = Math.Sqrt(floor * minGarment.Above);
            double rounded = Math.Round(mid, 1 - (int)Math.Floor(Math.Log10(mid)));
            output.WriteLine($"SizeSetGarment by the rule: {rounded:R} (midpoint {mid:R})");
            Assert.True(minGarment.Above >= 2 * floor, $"no clean gap: {minGarment.Above:P2} < 2 x {floor:P2}");
            // The constant is the rule's, and sits in the gap.
            Assert.True(floor < AccessoryCover.SizeSetGarment && AccessoryCover.SizeSetGarment <= minGarment.Above,
                        $"SizeSetGarment {AccessoryCover.SizeSetGarment:P2} is not between {floor:P2} and {minGarment.Above:P2}");
            Assert.Equal(AccessoryCover.SizeSetGarment, rounded, 3);
        }
        finally
        {
            SizeSetBatchData.Delete(alter);
            SizeSetBatchData.Delete(scarlet);
        }
    }

    /// <summary>The model a mod serves at <paramref name="gamePath"/>, through its manifests' redirects — from the option
    /// named when given, else the first that serves it.</summary>
    private static ModelParts ModelOf(string root, string gamePath, string? option)
    {
        var served = PenumbraModMeta.ReadAllRedirects(root)
                                    .Where(r => string.Equals(r.GamePath, gamePath, StringComparison.OrdinalIgnoreCase))
                                    .ToList();
        var redirect = option == null
            ? served.First()
            : served.First(r => r.Source.EndsWith("/ " + option, StringComparison.OrdinalIgnoreCase));
        return Read(BodySizeCatalog.ResolveCaseInsensitive(root, redirect.File))
               ?? throw new InvalidOperationException($"{gamePath} unreadable in {root}");
    }
}
