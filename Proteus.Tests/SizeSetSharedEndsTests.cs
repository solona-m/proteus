using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Gui;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Codes = Proteus.Services.SizeSetRefit.Codes;
using SizeStatus = Proteus.Services.SizeSetRefit.SizeStatus;

namespace Proteus.Tests;

/// <summary>
/// Women's sizes of the shoes and gloves women borrow from the men's model (<c>SizeSetRefit.SharedEnds.cs</c>): what is
/// offered, where sizes go and what is written, on hand-made mods over a hand-made Bibo+ of three leg sizes. The same on
/// installed mods is <see cref="SizeSetSharedEndsLocalTests"/>.
/// </summary>
public sealed class SizeSetSharedEndsTests : IDisposable
{
    private readonly List<string> made = [];

    public void Dispose()
    {
        foreach (string root in made)
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
    }

    private static string At(string race, string slot, string item = "e6000") => $"chara/equipment/{item}/model/c{race}{item}{slot}.mdl";
    private static readonly string Sho = At("0101", "_sho"), WSho = At("0201", "_sho");
    private static readonly string Glv = At("0101", "_glv"), WGlv = At("0201", "_glv");
    private static readonly string WTop = At("0201", "_top"), WDwn = At("0201", "_dwn");

    private string Folder()
    {
        string root = Path.Combine(Path.GetTempPath(), "proteus-shared-ends-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        made.Add(root);
        return root;
    }

    private static void Put(string root, string rel, byte[] bytes)
    {
        string path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    // ── a hand-made Bibo+, and shoes over its legs ────────────────────────────────────────────────────────────────

    private const string BiboSkin = "/mt_c0201b0001_bibo.mtrl";
    private const string Leather = "/mt_c0101e6000_sho_a.mtrl";

    /// <summary>A leg-like tube from <paramref name="y0"/> to <paramref name="y1"/>; below 10 cm it is the foot.</summary>
    private static SyntheticModel.SurfaceMesh Tube(string material, float radius, float y0, float y1, string limb = "j_asi_c_l",
                                                   string end = "j_asi_d_l")
    {
        const int around = 24;
        int rings = (int)MathF.Round((y1 - y0) / 0.02f);
        var pos = new List<Vector3>();
        var nrm = new List<Vector3>();
        var uv = new List<Vector2>();
        var weights = new List<(string, float)[]?>();
        var tris = new List<int>();
        for (int r = 0; r <= rings; r++)
            for (int s = 0; s < around; s++)
            {
                float a = 2 * MathF.PI * s / around, y = y0 + (y1 - y0) * r / rings;
                var d = new Vector3(MathF.Cos(a), 0f, MathF.Sin(a));
                pos.Add(new Vector3(0.1f, y, 0f) + d * radius);
                nrm.Add(d);
                uv.Add(new Vector2((s + 0.5f) / around, y));
                weights.Add([(y < 0.1f ? end : limb, 1f)]);
                if (r == rings) continue;
                int i = r * around + s, j = r * around + (s + 1) % around;
                tris.AddRange([i, i + around, j, j, i + around, j + around]);
            }
        return new SyntheticModel.SurfaceMesh(material, [.. pos], [.. nrm], [.. uv], [.. weights], [(0u, [.. tris])]);
    }

    private static byte[] Boot(float radius = 0.065f) => SyntheticModel.BuildSurface([], Tube(Leather, radius, 0f, 0.4f));

    private static readonly SupportedBodies.Body BiboLegs = SupportedBodies.Of("bibo", "_dwn", false)!;

    private BodyModIndex.Entry Bibo()
    {
        string root = Folder();
        var options = new List<BodyOption>();
        foreach (var (size, radius) in BiboLegs.Sizes.Zip([0.05f, 0.055f, 0.06f]))
        {
            Put(root, size.Rel, SyntheticModel.BuildSurface([], Tube(BiboSkin, radius, 0.06f, 0.9f)));
            options.Add(new BodyOption("Size", "", size.Name, size.Rel, "chara/equipment/e0000/model/c0201e0000_dwn.mdl", "_dwn"));
        }
        // Its feet, as every body has: what says a boot has no skin to read, rather than that nothing could be told.
        Put(root, "feet.mdl", SyntheticModel.BuildSurface([], Tube(BiboSkin, 0.05f, 0f, 0.1f)));
        options.Add(new BodyOption("Feet", "", "Feet", "feet.mdl", "chara/equipment/e0000/model/c0201e0000_sho.mdl", "_sho"));
        return new BodyModIndex.Entry("Bibo+", "Bibo+", new BodySizeCatalog(root, options));
    }

    /// <summary>A hand-made Bibo+ with chests too, arms alike on all: what a glove beside a chest follows.</summary>
    private BodyModIndex.Entry BiboWithChests()
    {
        var bibo = Bibo();
        var options = bibo.Catalog.Options.ToList();
        string root = Path.GetDirectoryName(bibo.Catalog.PathOf(options.Single(o => o.Slot == "_sho")))!;
        foreach (var (size, radius) in SupportedBodies.Of("bibo", "_top", false)!.Sizes.Zip([0.09f, 0.1f, 0.11f]))
        {
            Put(root, size.Rel, SyntheticModel.BuildSurface([], Tube(BiboSkin, radius, 0.9f, 1.3f, "j_sebo_b", "j_sebo_b"), Arm(BiboSkin, 0.03f)));
            options.Add(new BodyOption("Chest", "", size.Name, size.Rel, "chara/equipment/e0000/model/c0201e0000_top.mdl", "_top"));
        }
        return new BodyModIndex.Entry("Bibo+", "Bibo+", new BodySizeCatalog(root, options));
    }

    private static SyntheticModel.SurfaceMesh Arm(string material, float radius, float from = 0.1f)
        => Tube(material, radius, from, 0.6f, "j_ude_a_l", "j_te_l");

    /// <summary>A hand-made Rue: its one legs size, and feet drawn with <paramref name="feetSkin"/>.</summary>
    private BodyModIndex.Entry Rue(string feetSkin)
    {
        string root = Folder();
        var size = SupportedBodies.Of("rue", "_dwn", false)!.Sizes[0];
        Put(root, size.Rel, SyntheticModel.BuildSurface([], Tube(RueSkin, 0.06f, 0.06f, 0.9f)));
        Put(root, "feet.mdl", SyntheticModel.BuildSurface([], Tube(feetSkin, 0.056f, 0f, 0.1f)));
        return new BodyModIndex.Entry("Rue+", "Rue+", new BodySizeCatalog(root,
        [
            new BodyOption("Size", "", size.Name, size.Rel, "chara/equipment/e0000/model/c0201e0000_dwn.mdl", "_dwn"),
            new BodyOption("Feet", "", "Feet", "feet.mdl", "chara/equipment/e0000/model/c0201e0000_sho.mdl", "_sho"),
        ]));
    }

    private const string RueSkin = "/mt_c0201b0001_b.mtrl";

    /// <summary>The game: its deformer and its women's skeleton, and whatever women's models are named.</summary>
    private static Func<string, byte[]?> Game(params string[] womensModels)
    {
        string[] bones = [.. SyntheticSkeleton.Listed, "j_asi_a_l", "j_asi_c_l", "j_asi_d_l", "j_ude_a_l", "j_te_l"];
        byte[] pbd = SyntheticSkeleton.Pbd(101, new Dictionary<ushort, string[]> { [201] = bones });
        byte[] sklb = SyntheticSkeleton.Sklb(SyntheticSkeleton.Human("c0201", ("j_asi_c_l", "j_asi_a_l"), ("j_asi_d_l", "j_asi_c_l"),
                                                                     ("j_te_l", "j_ude_a_l")));
        return path => path == OtherRaceWearer.PbdPath ? pbd
                       : path == OtherRaceWearer.BaseSkeletonPath(201) ? sklb
                       : womensModels.Contains(path) ? [1] : null;
    }

    // ── a hand-made mod ───────────────────────────────────────────────────────────────────────────────────────────

    private static JsonObject Files(params (string Path, string File)[] files)
        => new(files.Select(f => KeyValuePair.Create(f.Path, (JsonNode?)f.File)));

    private static JsonObject Group(string name, string type, params (string Option, JsonObject Files)[] options)
        => new()
        {
            ["Version"] = 0, ["Name"] = name, ["Type"] = type, ["Priority"] = 0, ["DefaultSettings"] = 0,
            ["Options"] = new JsonArray(options.Select(o => (JsonNode)new JsonObject { ["Name"] = o.Option, ["Files"] = o.Files }).ToArray()),
        };

    private string Mod(JsonObject defaults, params JsonObject[] groups) => Mod(defaults, [], groups);

    private string Mod(JsonObject defaults, JsonArray manipulations, params JsonObject[] groups)
    {
        string root = Folder();
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile), new JsonObject
        {
            ["FileVersion"] = 4, ["Name"] = "Boots",
            ["DefaultData"] = new JsonObject { ["Files"] = defaults, ["FileSwaps"] = new JsonObject(), ["Manipulations"] = manipulations },
            ["Groups"] = new JsonArray(groups),
        }.ToJsonString());
        return root;
    }

    /// <summary>A mod of one men's boot in its default data.</summary>
    private string BootMod(params JsonObject[] groups)
    {
        string root = Mod(Files((Sho, "boot.mdl")), groups);
        Put(root, "boot.mdl", Boot());
        return root;
    }

    private static JsonObject Eqdp(object entry, string slot = "Feet", object? set = null, string gender = "Female",
                                   string race = "Midlander")
        => new()
        {
            ["Type"] = "Eqdp",
            ["Manipulation"] = new JsonObject
            {
                ["Entry"] = JsonValue.Create(entry), ["Gender"] = gender, ["Race"] = race,
                ["SetId"] = JsonValue.Create(set ?? 6000), ["Slot"] = slot,
            },
        };

    private static SizeSetRefit.SharedEndsRead Shared(string root, Func<string, byte[]?>? game)
        => SizeSetRefit.SharedEndsOf(SizeSetRefit.PiecesOf(root), root, game);

    private (int Made, SizeSetRefit.RunLog Log) Run(string root, string[] keys, BodyModIndex.Entry bibo, string? size = "M",
                                                    Func<string, byte[]?>? game = null, Action<string>? progress = null,
                                                    CancellationToken ct = default, BodyModIndex.Entry? also = null,
                                                    bool remake = false, string? madeOn = "Bibo+")
    {
        var log = Substitute.For<IPluginLog>();
        var runLog = new SizeSetRefit.RunLog();
        int count = SizeSetRefit.Run(new SizeSetRefit.Request(root, keys, Yas: false, Remake: remake, also == null ? [bibo] : [bibo, also], game ?? Game(),
                                                              Across: new SizeSetRefit.AcrossInputs(_ => null), MadeOn: madeOn,
                                                              MadeOnSize: size),
                                     runLog, new UVRemapService(log, "."), log, progress ?? (_ => { }), ct);
        return (count, runLog);
    }

    private static string Said(SizeSetRefit.RunLog log)
        => string.Join("; ", log.Sizes.Select(s => $"{s.Option} {s.Status} {s.ReasonCode} {s.Reason}").Concat(log.Notes));

    private static int? DefaultOf(string root, string group)
        => SizeSetBatchData.Shape(root).Single(g => g.Group == group).Default;

    private static List<string> OptionsOf(string root, string group)
        => SizeSetBatchData.Shape(root).Single(g => g.Group == group).Options;

    // ── what is offered ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-shared-model-womens-sizes-1")]
    public void Womens_bodies_are_offered_for_a_borrowed_shoe() // [AC-shared-model-womens-sizes-1]
    {
        string root = BootMod();
        var pieces = SizeSetRefit.PiecesOf(root);
        var basis = SizeSetRefit.Basis(pieces, root, Game());
        Assert.Equal([pieces[0].Label], basis.Shared!.Select(p => p.Label));
        var listed = SupportedBodies.Choices.Select(c => new SupportedBodies.Listed(c.Key, c.Label, c.Male, null)).ToList();
        var offered = SizeSetRefit.Offered(basis, listed);
        var women = offered.Where(c => c.ForWomen).ToList();
        Assert.Contains(women, c => c.Key == "rue@men" && c.Body == "rue" && c.Label == string.Format(Strings.SizeSet.ForWomenFmt, "Rue"));
        Assert.Equal(["neolithe", "bibo", "rue", "yab", "tre", "rosaline"], women.Select(c => c.Body));   // no YAB Buff: no legs of its own
        Assert.Equal(women, offered.TakeLast(women.Count));                                              // after every other row
        Assert.All(women, c => Assert.False(c.Male || c.ForMen || c.AcrossTip));
        Assert.DoesNotContain(offered, c => c.Key == "rue");

        // Worked out with the pieces, off the frame; the rows have a tooltip of their own.
        string panel = SourceText.Read("Proteus/Gui/SizeSetPanel.cs");
        Assert.Contains("SizeSetRefit.Basis(kept, modRoot, readGameFile)", panel);
        Assert.Contains("string.Format(s.ForWomenTipFmt, BodyLabel(body),", panel);
        Assert.Equal(1, panel.Split("SizeSetRefit.Basis(").Length - 1);
    }

    [Fact]
    [Trait("Plan", "AC-shared-model-womens-sizes-1")]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-23")]
    public void A_shoe_in_a_mens_outfit_is_offered_by_its_legs() // [AC-shared-model-womens-sizes-1] [EDGE-shared-model-womens-sizes-23]
    {
        // Sized with a men's chest it follows that chest; for women it follows nothing, so the legs' sizes are the ones asked.
        string root = Mod(Files(), Group("Size", "Single", ("S", Files((At("0101", "_top"), "t.mdl"), (Sho, "s.mdl"))),
                                                           ("M", Files((At("0101", "_top"), "t2.mdl"), (Sho, "s2.mdl")))));
        var pieces = SizeSetRefit.PiecesOf(root);
        Assert.True(pieces.Single(p => p.GamePath == Sho).FollowsChest);
        var basis = SizeSetRefit.Basis(pieces, root, Game());
        Assert.Equal("_dwn", Assert.Single(basis.Shared!).Slot);
        Assert.Equal(["neolithe", "bibo", "rue", "yab", "tre", "rosaline"],
                     SizeSetRefit.Offered(basis, SupportedBodies.CuratedListed).Where(c => c.ForWomen).Select(c => c.Body));
        Assert.Equal(["WC"], SizeSetRefit.MadeOnSizes(Rue(RueSkin), basis));
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-1")]
    public void An_authors_womens_model_stops_the_offer() // [EDGE-shared-model-womens-sizes-1]
    {
        Assert.Single(Shared(BootMod(), Game()).Pieces);
        Assert.Empty(Shared(Mod(Files((Sho, "boot.mdl"), (WSho, "women.mdl"))), Game()).Pieces);
        // The game has one, and the author says nothing.
        Assert.Empty(Shared(BootMod(), Game(WSho)).Pieces);
        // Chest and legs are never shared.
        Assert.Empty(Shared(Mod(Files((At("0101", "_top"), "a.mdl"), (At("0101", "_dwn"), "b.mdl"))), Game()).Pieces);
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-2")]
    public void The_authors_eqdp_model_bit_decides() // [EDGE-shared-model-womens-sizes-2]
    {
        bool? Says(string path, params JsonObject[] m)
            => SizeSetRefit.AuthorsWomensEqdp(m.Select(x => (object)JsonDocument.Parse(x.ToJsonString()).RootElement), path);
        foreach (var (path, slot, other, lower) in new[] { (WSho, "Feet", "Hands", 256), (WGlv, "Hands", "Feet", 16) })
        {
            int model = lower * 2;
            Assert.Null(Says(path));
            Assert.False(Says(path, Eqdp(0, slot)));
            Assert.False(Says(path, Eqdp(lower, slot)));
            Assert.True(Says(path, Eqdp(model, slot)));
            Assert.True(Says(path, Eqdp(model | lower, slot)));
            Assert.True(Says(path, Eqdp(model.ToString(), slot, "6000")));
            Assert.False(Says(path, Eqdp("0", slot, "6000")));
            Assert.False(Says(path, Eqdp(1023 & ~model, slot)));          // every other slot's bits
            Assert.Null(Says(path, Eqdp(model, other)));
            Assert.Null(Says(path, Eqdp(model, slot, 6001)));
            Assert.Null(Says(path, Eqdp(model, slot, gender: "Male")));
            Assert.Null(Says(path, Eqdp(model, slot, race: "Highlander")));
            Assert.True(Says(path, Eqdp(0, slot), Eqdp(model, slot)));    // one option of several gives her a model
        }

        // The author's word goes before the game's.
        string Root(object entry)
        {
            string root = Mod(Files((Sho, "boot.mdl")), new JsonArray(Eqdp(entry)));
            Put(root, "boot.mdl", Boot());
            return root;
        }
        Assert.Single(Shared(Root(0), Game(WSho)).Pieces);
        Assert.Empty(Shared(Root(512), Game()).Pieces);

        // A combining group's metadata hangs off its containers, not its options.
        var combining = Group("Extras", "Combining", ("Bow", Files()));
        combining["Containers"] = new JsonArray(new JsonObject(), new JsonObject { ["Manipulations"] = new JsonArray(Eqdp(512)) });
        Assert.Empty(Shared(BootMod(combining), Game()).Pieces);
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-5")]
    public void An_unreadable_control_file_offers_nothing_and_says_so() // [EDGE-shared-model-womens-sizes-5]
    {
        string root = BootMod();
        foreach (var game in new Func<string, byte[]?>?[] { null, _ => null, _ => [] })
        {
            var read = Shared(root, game);
            Assert.Empty(read.Pieces);
            Assert.True(read.GameUnreadable);
        }
        var basis = SizeSetRefit.Basis(SizeSetRefit.PiecesOf(root), root, _ => null);
        Assert.Null(basis.Shared);
        Assert.True(basis.SharedUnreadable);
        // Nothing to ask of it, nothing said.
        Assert.False(Shared(Mod(Files((WSho, "w.mdl"))), _ => null).GameUnreadable);
        Assert.Contains("if (basis?.SharedUnreadable == true) ImGui.TextWrapped(s.ForWomenNoGameData);",
                        SourceText.Read("Proteus/Gui/SizeSetPanel.cs"));

        var (count, log) = Run(root, ["bibo@men"], Bibo(), game: _ => null);
        Assert.Equal(0, count);
        Assert.Contains(Strings.SizeSet.ForWomenNoGameData, log.Notes);
    }

    [Fact]
    [Trait("Plan", "AC-shared-model-womens-sizes-6")]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-16")]
    public void Empty_panel_line_names_left_out_shoes() // [AC-shared-model-womens-sizes-6] [EDGE-shared-model-womens-sizes-16]
    {
        var read = SizeSetRefit.ReadPieces(BootMod(), Game(), ends: false);
        Assert.Empty(read.Pieces);
        Assert.Single(read.EndsLeftOut);
        string line = string.Format(Strings.SizeSet.EndsLeftOutFmt, read.EndsLeftOut[0].Label);
        Assert.Contains("Include shoes and gloves", line);
        Assert.DoesNotContain("men's", line);

        // No pieces: that line alone when shoes are left out, in the warning colour, else "no models".
        string panel = SourceText.Read("Proteus/Gui/SizeSetPanel.cs").ReplaceLineEndings("\n");
        Assert.Contains("if (endsLeftOut.Count > 0) DrawEndsLeftOut(ProteusStyle.Warn);\n            else ImGui.TextDisabled(s.NoPieces);", panel);
        Assert.Contains("if (pieces is { Count: > 0 } && !config.SizeSetEnds) DrawEndsLeftOut(null);", panel);
    }

    // ── what is written ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-shared-model-womens-sizes-2")]
    [Trait("Plan", "AC-shared-model-womens-sizes-3")]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-8")]
    public void Womens_version_is_saved_at_c0201_with_its_eqdp() // [AC-shared-model-womens-sizes-2]
    {
        string root = BootMod();
        byte[] boot = File.ReadAllBytes(Path.Combine(root, "boot.mdl"));
        string defaults = JsonSerializer.Serialize(PenumbraModMeta.TryReadDefaultData(root));
        var (count, log) = Run(root, ["bibo@men"], Bibo());
        Assert.True(count == 2, Said(log));   // S and L; M is the size it was made on
        Assert.Contains(log.Sizes, s => s.Body == "bibo" && s.ReasonCode == Codes.MadeOnIt);

        string group = log.Sizes.First(s => s.Status == SizeStatus.Made).Group!;
        Assert.Equal(BodyRetargetWriter.OriginalOption, OptionsOf(root, group)[0]);
        Assert.Equal(0, DefaultOf(root, group));
        foreach (var option in PenumbraModMeta.TryReadFileOptions(root, group)!.Skip(1))
        {
            Assert.Equal(WSho, Assert.Single(option.Files).Key);
            Assert.True(SizeSetRefit.AuthorsWomensEqdp([Assert.Single(option.Manipulations!)], WSho));
            Assert.NotNull(ModelPartReader.Read(File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(root, option.Files[WSho]))));
        }
        Assert.Equal(boot, File.ReadAllBytes(Path.Combine(root, "boot.mdl")));
        Assert.Equal(defaults, JsonSerializer.Serialize(PenumbraModMeta.TryReadDefaultData(root)));
        Assert.All(BodyRetargetWriter.ReadRecord(root)!.Options, e => Assert.Equal("boot.mdl", e.GarmentRel));
    }

    [Fact]
    public void A_shared_shoe_says_which_size_its_original_is()
    {
        // Only the size it was made on: the mod has no such size, so never "already has every size".
        var log = new SizeSetRefit.RunLog();
        var piece = new SizeSetRefit.Piece(WSho, "_sho", null, [], "Feet", "Body", "0201");
        log.Add(piece, SizeStatus.Skipped, Codes.MadeOnIt, "the size it was made on", "Body", "Bibo M");
        Assert.Equal(SizeSetRefit.Summary.HadEverySize, SizeSetRefit.Summarize(log, 0));   // a named size's run, as before
        log.Notes.Add("Original is Bibo M");
        Assert.Equal(SizeSetRefit.Summary.SeeLeftOut, SizeSetRefit.Summarize(log, 0));
        log.Add(piece, SizeStatus.Skipped, Codes.AlreadyThere, null, "Body", "Bibo L");
        Assert.Equal(SizeSetRefit.Summary.HadEverySize, SizeSetRefit.Summarize(log, 0));

        // A real run names it.
        string root = BootMod();
        var bibo = Bibo();
        var (made, first) = Run(root, ["bibo@men"], bibo);
        Assert.True(made > 0, Said(first));
        string original = first.Sizes.First(s => s.ReasonCode == Codes.MadeOnIt).Option!;
        string label = first.Sizes.First(s => s.Status == SizeStatus.Made).Piece;
        Assert.Contains(string.Format(Strings.SizeSet.OriginalIsItFmt, label, original, BodyRetargetWriter.OriginalOption), first.Notes);

        // The same size left by an earlier run from another "Made on": left, and said, whatever else is there.
        string group = first.Sizes.First(s => s.Status == SizeStatus.Made).Group!;
        Assert.True(BodyRetargetWriter.Save(root, group, original, WSho, Boot(0.07f), "b", "f", "t").Ok);
        var (_, stale) = Run(root, ["bibo@men"], bibo, remake: true);
        Assert.Contains(stale.Sizes, s => s.Option == original && s.ReasonCode == Codes.MadeOnItStale);
        Assert.Contains(string.Format(Strings.SizeSet.OriginalIsItStaleFmt, label, original, BodyRetargetWriter.OriginalOption), stale.Notes);
        var only = new SizeSetRefit.RunLog();
        only.Add(piece, SizeStatus.Skipped, Codes.MadeOnItStale, null, "Body", original);
        only.Add(piece, SizeStatus.Skipped, Codes.AlreadyThere, null, "Body", "Bibo L");
        only.Notes.Add("stale");
        Assert.Equal(SizeSetRefit.Summary.SeeLeftOut, SizeSetRefit.Summarize(only, 0));
    }

    [Fact]
    [Trait("Plan", "AC-shared-model-womens-sizes-7")]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-3")]
    public void Our_own_sizes_and_eqdp_do_not_stop_the_offer() // [AC-shared-model-womens-sizes-7] [EDGE-shared-model-womens-sizes-3]
    {
        string root = BootMod();
        var bibo = Bibo();
        var (first, log) = Run(root, ["bibo@men"], bibo);
        Assert.True(first > 0, Said(log));
        Assert.Single(Shared(root, Game()).Pieces);
        var (second, again) = Run(root, ["bibo@men"], bibo);
        Assert.Equal(0, second);
        Assert.Equal(first, again.Sizes.Count(s => s.ReasonCode == Codes.AlreadyThere));
        Assert.Equal(SizeSetRefit.Summary.HadEverySize, SizeSetRefit.Summarize(again, 0));
    }

    [Fact]
    [Trait("Plan", "AC-shared-model-womens-sizes-3")]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-8")]
    public void Mens_and_womens_sizes_share_one_group_on_Original() // [AC-shared-model-womens-sizes-3] [EDGE-shared-model-womens-sizes-8]
    {
        string root = BootMod();
        var mens = SizeSetRefit.PiecesOf(root)[0];
        Assert.True(BodyRetargetWriter.Save(root, mens.GroupName, "TBSE", Sho, Boot(0.07f), "b", "f", "t").Ok);
        PenumbraModMeta.SetSingleDefault(root, mens.GroupName, BodyRetargetWriter.OriginalOption);   // as a size set leaves it
        string tbse = PenumbraModMeta.TryReadFileOptions(root, mens.GroupName)!.Single(o => o.Name == "TBSE").Files[Sho];
        byte[] before = File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(root, tbse));
        var (count, log) = Run(root, ["bibo@men"], Bibo());
        Assert.True(count > 0, Said(log));
        Assert.Equal([mens.GroupName], SizeSetBatchData.Shape(root).Select(g => g.Group));
        Assert.Equal(0, DefaultOf(root, mens.GroupName));
        Assert.Equal(2 + count, OptionsOf(root, mens.GroupName).Count);
        var still = PenumbraModMeta.TryReadFileOptions(root, mens.GroupName)!.Single(o => o.Name == "TBSE");
        Assert.Equal(tbse, Assert.Single(still.Files).Value);
        Assert.Equal(before, File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(root, tbse)));
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-6")]
    public void A_refused_bake_is_noted_and_writes_nothing() // [EDGE-shared-model-womens-sizes-6]
    {
        // No women's skeleton to bake for: refused, with why.
        string root = BootMod();
        string manifest = File.ReadAllText(Path.Combine(root, PenumbraModMeta.MetaFile));
        var game = Game();
        var (count, log) = Run(root, ["bibo@men"], Bibo(), game: p => p == OtherRaceWearer.PbdPath ? game(p) : null);
        Assert.Equal(0, count);
        Assert.Contains(log.Sizes, s => s.ReasonCode == Codes.NotBaked && s.GamePath == WSho);
        Assert.Contains(log.Notes, n => n.Contains(SizeSetRefit.PiecesOf(root)[0].Label));
        Assert.Equal(manifest, File.ReadAllText(Path.Combine(root, PenumbraModMeta.MetaFile)));

        // A damaged model beside a good one: only the damaged one is left out.
        string two = Mod(Files(), Group("Size", "Single", ("Small", Files((Sho, "bad.mdl"))), ("Medium", Files((Sho, "boot.mdl")))));
        Put(two, "bad.mdl", new byte[300]);
        Put(two, "boot.mdl", Boot());
        var (some, twoLog) = Run(two, ["bibo@men"], Bibo(), size: null);
        Assert.True(some > 0, Said(twoLog));
        Assert.All(twoLog.Sizes.Where(s => s.Status == SizeStatus.Made), s => Assert.Equal("Medium", s.CutFrom));
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-6")]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-25")]
    public void A_size_carries_the_entry_and_name_of_the_file_it_was_cut_from() // [EDGE-shared-model-womens-sizes-6] [EDGE-shared-model-womens-sizes-25]
    {
        // Outside a size group both files are the piece's, with no option name to tell them apart; the first can't be made.
        string root = Mod(Files(), Group("Items", "Multi", ("Torn", Files((Sho, "bad.mdl"))), ("Boots", Files((Sho, "boot.mdl")))));
        Put(root, "bad.mdl", new byte[300]);
        Put(root, "boot.mdl", Boot());
        var (count, log) = Run(root, ["bibo@men"], Bibo());
        Assert.True(count > 0, Said(log));
        string group = log.Sizes.First(s => s.Status == SizeStatus.Made).Group!;
        foreach (var option in PenumbraModMeta.TryReadFileOptions(root, group)!.Skip(1))
            Assert.True(SizeSetRefit.AuthorsWomensEqdp(option.Manipulations ?? [], WSho), $"{option.Name} has no EQDP entry");
        Assert.All(BodyRetargetWriter.ReadRecord(root)!.Options, e => Assert.Equal("boot.mdl", e.GarmentRel));
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-17")]
    public void A_stopped_run_keeps_Original_as_default() // [EDGE-shared-model-womens-sizes-17]
    {
        string root = BootMod();
        using var cts = new CancellationTokenSource();
        int sizes = 0;
        Assert.ThrowsAny<OperationCanceledException>(() => Run(root, ["bibo@men"], Bibo(), ct: cts.Token, progress: _ =>
        {
            if (BodyRetargetWriter.ReadRecord(root)?.Options.Count > 0 && sizes++ == 0) cts.Cancel();
        }));
        string group = Assert.Single(SizeSetBatchData.Shape(root)).Group;
        Assert.Equal(2, OptionsOf(root, group).Count);   // Original and the one size saved
        Assert.Equal(0, DefaultOf(root, group));
    }

    // ── leftover skin ─────────────────────────────────────────────────────────────────────────────────────────────

    private string BodyFile(string skin)
    {
        string root = Folder();
        Put(root, "body.mdl", SyntheticModel.BuildSurface([], Tube(skin, 0.05f, 0f, 0.5f)));
        return Path.Combine(root, "body.mdl");
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-7")]
    public void A_gloves_leftover_skin_is_renamed_before_saving() // [EDGE-shared-model-womens-sizes-7]
    {
        var log = Substitute.For<IPluginLog>();
        var glove = SyntheticModel.BuildSurface([], Tube("/mt_c0101b0001_a.mtrl", 0.03f, 0f, 0.2f, "j_ude_a_l", "j_te_l"),
                                                Tube("/mt_c0101e6000_glv_a.mtrl", 0.035f, 0f, 0.3f, "j_ude_a_l", "j_te_l"));
        var game = Game();
        var wearer = OtherRaceWearer.Gather(201, Glv, game, _ => null, _ => null, [], (_, _) => { });
        var (baked, _, why) = SizeSetRefit.BakeForWomen(glove, wearer);
        Assert.True(baked != null, why);
        string body = BodyFile(BiboSkin);
        Assert.NotEmpty(RefitCore.ForeignSkin(baked!, [body]));
        byte[] saved = RefitCore.WithBodySkin(baked!, [body], log);
        Assert.Empty(RefitCore.ForeignSkin(saved, [body]));
        Assert.Contains(BiboSkin, SecondSkinWriter.Parse(saved).MatNames);
        Assert.Contains("/mt_c0101e6000_glv_a.mtrl", SecondSkinWriter.Parse(saved).MatNames);
        // Nothing left to rename: the same model, so the skin-only run can still tell it already matches.
        Assert.Same(saved, RefitCore.WithBodySkin(saved, [body], log));
        // And it is what every reshaped size goes through before it is saved.
        string run = SourceText.Read("Proteus/Services/SizeSet/SizeSetRefit.Ends.cs");
        Assert.True(run.IndexOf("FinishShared(plan, onto, log)", StringComparison.Ordinal)
                    < run.IndexOf("new BodyRetargetWriter.Refit(option, plan.Model", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-7")]
    public void A_skin_only_shoe_is_saved_with_the_bodys_skin_or_not_at_all() // [EDGE-shared-model-womens-sizes-7]
    {
        // A low shoe showing the foot's own skin and reaching no leg: only its skin is drawn anew.
        var foot = Tube("/mt_c0101b0001_a.mtrl", 0.05f, 0f, 0.1f, "j_asi_d_l");
        // The body's feet are that foot as the game bends it onto her.
        var wearer = OtherRaceWearer.Gather(201, Sho, Game(), _ => null, _ => null, [], (_, _) => { });
        var bibo = Bibo();
        File.WriteAllBytes(bibo.Catalog.PathOf(bibo.Catalog.Options.Single(o => o.Slot == "_sho")),
                           SizeSetRefit.BakeForWomen(SyntheticModel.BuildSurface([], foot), wearer).Model!);
        string Shoe()
        {
            string root = BootMod();
            Put(root, "boot.mdl", SyntheticModel.BuildSurface([], foot,
                                                              Tube(Leather, 0.055f, 0f, 0.06f, "j_asi_d_l")));
            return root;
        }
        string good = Shoe();
        var (count, log) = Run(good, ["rue@men"], bibo, also: Rue(RueSkin));
        Assert.True(count == 1, Said(log));
        var made = log.Sizes.Single(s => s.Status == SizeStatus.Made);
        var option = PenumbraModMeta.TryReadFileOptions(good, made.Group!)!.Single(o => o.Name == made.Option);
        Assert.True(SizeSetRefit.AuthorsWomensEqdp(option.Manipulations!, WSho));
        var materials = SecondSkinWriter.Parse(File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(good, option.Files[WSho]))).MatNames;
        Assert.Contains(RueSkin, materials);
        Assert.DoesNotContain(materials, m => m.Contains("b0001_a.mtrl"));

        // A body giving no skin to draw it with: refused, and nothing written.
        string bad = Shoe();
        string manifest = File.ReadAllText(Path.Combine(bad, PenumbraModMeta.MetaFile));
        var (none, badLog) = Run(bad, ["rue@men"], bibo, also: Rue("/mt_c0201e0000_sho_a.mtrl"));
        Assert.True(none == 0, Said(badLog));
        Assert.Contains(badLog.Sizes, s => s.Status == SizeStatus.Refused && s.ReasonCode == Codes.RefusedPair);
        Assert.Equal(manifest, File.ReadAllText(Path.Combine(bad, PenumbraModMeta.MetaFile)));
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-7")]
    public void Skin_only_sizes_are_renamed_before_they_are_compared() // [EDGE-shared-model-womens-sizes-7]
    {
        string run = SourceText.Read("Proteus/Services/SizeSet/SizeSetRefit.Ends.cs");
        int rename = run.IndexOf("model = RefitCore.WithBodySkin(model, [targetCat.PathOf(end)], log);", StringComparison.Ordinal);
        int foreign = run.IndexOf("RefitCore.ForeignSkin(model, [targetCat.PathOf(end)])", StringComparison.Ordinal);
        int compare = run.IndexOf("Codes.SameSkin", rename, StringComparison.Ordinal);
        int save = run.IndexOf("new BodyRetargetWriter.Refit(option, model, KeepEnds.SkinOnlyLabel)", StringComparison.Ordinal);
        Assert.True(rename > 0 && rename < foreign && foreign < compare && compare < save, $"{rename} {foreign} {compare} {save}");
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-7")]
    public void Skin_no_body_ships_is_refused() // [EDGE-shared-model-womens-sizes-7]
    {
        // A body with no skin of its own to give: the leftover skin stays, and the save is refused.
        var log = Substitute.For<IPluginLog>();
        string bare = BodyFile("/mt_c0201e0000_dwn_a.mtrl");
        var model = SyntheticModel.BuildSurface([], Tube("/mt_c0201b0001_a.mtrl", 0.05f, 0f, 0.3f));
        Assert.Same(model, RefitCore.WithBodySkin(model, [bare], log));
        Assert.Equal(["/mt_c0201b0001_a.mtrl"], RefitCore.ForeignSkin(model, [bare]));
        string run = SourceText.Read("Proteus/Services/SizeSet/SizeSetRefit.Ends.cs");
        Assert.Contains("Out(SizeStatus.Refused, Codes.RefusedPair, left);", run);
    }

    // ── which group ───────────────────────────────────────────────────────────────────────────────────────────────

    private static SizeSetRefit.Piece Womens(string root, string path)
    {
        var all = SizeSetRefit.PiecesOf(root);
        return SizeSetRefit.WomensPieceOf(all.Single(p => p.GamePath == path), all, root);
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-9")]
    public void Shared_shoe_and_glove_each_get_their_own_group() // [EDGE-shared-model-womens-sizes-9]
    {
        string apart = Mod(Files((Sho, "s.mdl"), (Glv, "g.mdl")));
        string together = Mod(Files(), Group("Size", "Single", ("S", Files((Sho, "s.mdl"), (Glv, "g.mdl"))),
                                                               ("M", Files((Sho, "s2.mdl"), (Glv, "g2.mdl")))));
        foreach (string root in new[] { apart, together })
        {
            var (shoe, glove) = (Womens(root, Sho), Womens(root, Glv));
            Assert.Null(shoe.Group);
            Assert.Null(glove.Group);
            Assert.NotEqual(shoe.GroupName, glove.GroupName);
            Assert.Equal((WSho, WGlv), (shoe.GamePath, glove.GamePath));
            Assert.All(new[] { shoe, glove }, p => Assert.False(p.FollowsChest || p.FollowsLegs || p.Unpaired));
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-10")]
    public void An_authors_group_of_that_name_is_left_alone() // [EDGE-shared-model-womens-sizes-10]
    {
        string name = SizeSetRefit.PiecesOf(BootMod())[0].GroupName;
        string root = BootMod(Group(name, "Single", ("Plain", Files()), ("Gold", Files())));
        string manifest = File.ReadAllText(Path.Combine(root, PenumbraModMeta.MetaFile));
        var (count, log) = Run(root, ["bibo@men"], Bibo());
        Assert.Equal(0, count);
        Assert.Contains(log.Sizes, s => s.ReasonCode == Codes.GroupTaken);
        Assert.Contains(string.Format(Strings.SizeSet.GroupTakenFmt, SizeSetRefit.PiecesOf(root)[0].Label, name), log.Notes);
        Assert.Equal(manifest, File.ReadAllText(Path.Combine(root, PenumbraModMeta.MetaFile)));
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-19")]
    public void Sizes_join_a_prior_automatic_refits_own_group() // [EDGE-shared-model-womens-sizes-19]
    {
        string root = BootMod();
        const string prior = "Körper — Stiefel";   // named in another language
        Assert.True(BodyRetargetWriter.Save(root, prior, "Rue — WC", WSho, Boot(0.07f), "b", "f", "t").Ok);
        int? before = DefaultOf(root, prior);
        var (count, log) = Run(root, ["bibo@men"], Bibo());
        Assert.True(count > 0, Said(log));
        Assert.Equal([prior], SizeSetBatchData.Shape(root).Select(g => g.Group));
        Assert.Contains("Rue — WC", OptionsOf(root, prior));
        Assert.Equal(before, DefaultOf(root, prior));
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-20")]
    public void Sizes_join_a_group_that_sizes_the_shoe_alone() // [EDGE-shared-model-womens-sizes-20]
    {
        string root = Mod(Files(), Group("Boot Size", "Single", ("Small", Files((Sho, "s.mdl"), ("chara/x.tex", "s.tex"))),
                                                                ("Medium", Files((Sho, "m.mdl"), ("chara/x.tex", "m.tex")))));
        Put(root, "s.mdl", Boot(0.06f));
        Put(root, "m.mdl", Boot());
        Put(root, "s.tex", [1]);
        Put(root, "m.tex", [2]);
        var (count, log) = Run(root, ["bibo@men"], Bibo(), size: null);
        Assert.True(count > 0, Said(log));
        Assert.Equal(["Boot Size"], SizeSetBatchData.Shape(root).Select(g => g.Group));
        Assert.Equal(0, DefaultOf(root, "Boot Size"));
        var options = PenumbraModMeta.TryReadFileOptions(root, "Boot Size")!;
        Assert.DoesNotContain(options, o => o.Name == BodyRetargetWriter.OriginalOption);
        foreach (var s in log.Sizes.Where(s => s.Status == SizeStatus.Made))
        {
            var (size, from) = (options.Single(o => o.Name == s.Option), options.Single(o => o.Name == s.CutFrom));
            Assert.True(size.Files.ContainsKey(WSho));
            foreach (string path in from.Files.Keys) Assert.Equal(from.Files[path], size.Files[path]);   // men keep their size
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-20")]
    public void The_size_sets_own_group_choice_is_kept() // [EDGE-shared-model-womens-sizes-20]
    {
        // A lone look ("Lace") first, then the size group: the refits' SwitchingGroup takes the first, the size set the one
        // that sizes.
        string root = Mod(Files((Sho, "d.mdl")), Group("Look", "Single", ("Lace", Files((Sho, "d.mdl")))),
                          Group("Boot Size", "Single", ("Small", Files((Sho, "s.mdl"))), ("Medium", Files((Sho, "m.mdl")))));
        var piece = SizeSetRefit.PiecesOf(root).Single();
        string? switching = RefitCore.SwitchingGroup(PenumbraModMeta.ReadAllRedirects(root), Sho, null, RefitCore.SingleGroups(root));
        Assert.Equal("Look", switching);
        Assert.Equal("Boot Size", piece.Group);
        Assert.Equal("Boot Size", Womens(root, Sho).Group);
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-21")]
    public void A_shared_shoe_in_an_outfit_group_gets_its_own_group() // [EDGE-shared-model-womens-sizes-21]
    {
        string root = Mod(Files(), Group("Size", "Single", ("Small", Files((WTop, "t.mdl"), (Sho, "s.mdl"))),
                                                           ("Medium", Files((WTop, "t2.mdl"), (Sho, "s2.mdl")))));
        var all = SizeSetRefit.PiecesOf(root);
        Assert.Equal("Size", all.Single(p => p.GamePath == Sho).Group);
        var shoe = Womens(root, Sho);
        Assert.Null(shoe.Group);
        Assert.NotEqual("Size", shoe.GroupName);
        Assert.Equal(["Small", "Medium"], shoe.Options.Select(o => o.Option));
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-21")]
    public void The_outfits_womens_pieces_are_sized_as_in_a_plain_run() // [EDGE-shared-model-womens-sizes-21]
    {
        // Women's legs on Bibo+ M beside the shared shoe, in one group: sized alike with and without the "for women" tick.
        var bibo = Bibo();
        string Outfit()
        {
            string root = Mod(Files(), Group("Size", "Single", ("Medium", Files((WDwn, "legs.mdl"), (Sho, "boot.mdl")))));
            Put(root, "legs.mdl", SyntheticModel.BuildSurface([], Tube(BiboSkin, 0.055f, 0.06f, 0.9f),
                                                              Tube("/mt_c0201e6000_dwn_a.mtrl", 0.058f, 0.5f, 0.9f)));
            Put(root, "boot.mdl", Boot());
            return root;
        }
        string plain = Outfit(), both = Outfit();
        var (madePlain, plainLog) = Run(plain, ["bibo"], bibo);
        var (madeBoth, bothLog) = Run(both, ["bibo", "bibo@men"], bibo);
        Assert.True(madePlain > 0, Said(plainLog));
        Assert.True(madeBoth > madePlain, Said(bothLog));
        Assert.Equal(OptionsOf(plain, "Size"), OptionsOf(both, "Size"));
        foreach (var option in PenumbraModMeta.TryReadFileOptions(plain, "Size")!)
        {
            var same = PenumbraModMeta.TryReadFileOptions(both, "Size")!.Single(o => o.Name == option.Name);
            Assert.Equal(option.Files.OrderBy(f => f.Key), same.Files.OrderBy(f => f.Key));
            foreach (string file in option.Files.Values)
                Assert.Equal(File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(plain, file)),
                             File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(both, file)));
        }
    }

    private static string Outcomes(SizeSetRefit.RunLog log, string path)
        => string.Join(", ", log.Sizes.Where(s => s.GamePath == path).Select(s => $"{s.Option} {s.Status}"));

    [Fact]
    [Trait("Plan", "AC-made-on-always-11")]
    [Trait("Plan", "EDGE-made-on-always-30")]
    public void A_borrowed_boot_follows_legs_the_choice_moved() // [AC-made-on-always-11] [EDGE-made-on-always-30]
    {
        // A copy of Bibo+ M, its top three rings its own: too few points to keep the legs on it against the choice.
        string copy = Folder();
        byte[] Legs(params SyntheticModel.SurfaceMesh[] more)
            => SyntheticModel.BuildSurface([], [Tube(BiboSkin, 0.055f, 0.06f, 0.84f), Tube(BiboSkin, 0.057f, 0.86f, 0.9f), .. more]);
        Put(copy, "legs.mdl", Legs());
        var fork = new BodyModIndex.Entry("Copy", "Copy", new BodySizeCatalog(copy,
            [new BodyOption("Size", "", "Only", "legs.mdl", "chara/equipment/e0000/model/c0201e0000_dwn.mdl", "_dwn")]));
        SizeSetRefit.RunLog Boots(string? madeOn)
        {
            string root = Mod(Files(), Group("Size", "Single", ("Gold", Files((WDwn, "legs.mdl"), (Sho, "boot.mdl")))));
            Put(root, "legs.mdl", Legs(Tube("/mt_c0201e6000_dwn_a.mtrl", 0.058f, 0.5f, 0.84f)));
            Put(root, "boot.mdl", Boot());
            return Run(root, ["bibo@men"], Bibo(), size: null, also: fork, madeOn: madeOn).Log;
        }
        // Read by itself the boot is the copy's, so Bibo+'s M is made of it too; on Bibo+ it is M itself.
        Assert.Equal("Bibo S Made, Bibo M Made, Bibo L Made", Outcomes(Boots(null), WSho));
        Assert.Equal("Bibo S Made, Bibo M Skipped, Bibo L Made", Outcomes(Boots("Bibo+"), WSho));
    }

    [Fact]
    [Trait("Plan", "AC-made-on-always-11")]
    [Trait("Plan", "EDGE-made-on-always-31")]
    public void A_borrowed_boot_and_legs_that_show_no_size_both_take_the_one_chosen() // [AC-made-on-always-11] [EDGE-made-on-always-31]
    {
        string root = Mod(Files(), Group("Size", "Single", ("Gold", Files((WDwn, "legs.mdl"), (Sho, "boot.mdl")))));
        Put(root, "legs.mdl", SyntheticModel.BuildSurface([], Tube("/mt_c0201e6000_dwn_a.mtrl", 0.07f, 0.4f, 0.9f)));
        Put(root, "boot.mdl", Boot());
        var log = Run(root, ["bibo", "bibo@men"], Bibo()).Log;
        Assert.Equal("Bibo S Made, Bibo M Skipped, Bibo L Made", Outcomes(log, WDwn));
        Assert.Equal("Bibo S Made, Bibo M Skipped, Bibo L Made", Outcomes(log, WSho));
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-21")]
    public void The_outfits_chest_and_glove_are_sized_as_in_a_plain_run() // [EDGE-shared-model-womens-sizes-21]
    {
        var bibo = BiboWithChests();
        string Outfit()
        {
            string root = Mod(Files(), Group("Size", "Single", ("Medium", Files((WTop, "top.mdl"), (WGlv, "glove.mdl"), (Sho, "boot.mdl")))));
            Put(root, "top.mdl", SyntheticModel.BuildSurface([], Tube(BiboSkin, 0.1f, 0.9f, 1.3f, "j_sebo_b", "j_sebo_b"),
                                                             Arm("/mt_c0201e6000_top_a.mtrl", 0.033f, 0.4f)));
            Put(root, "glove.mdl", SyntheticModel.BuildSurface([], Arm(BiboSkin, 0.03f), Arm("/mt_c0201e6000_glv_a.mtrl", 0.032f, 0f)));
            Put(root, "boot.mdl", Boot());
            return root;
        }
        string plain = Outfit(), both = Outfit();
        var (madePlain, plainLog) = Run(plain, ["bibo"], bibo);
        var (madeBoth, bothLog) = Run(both, ["bibo", "bibo@men"], bibo);
        Assert.True(plainLog.Sizes.Any(s => s.GamePath == WTop && s.Status == SizeStatus.Made), Said(plainLog));
        Assert.True(madeBoth > madePlain, Said(bothLog));
        static IEnumerable<string> Outcomes(SizeSetRefit.RunLog log) => log.Sizes.Where(s => s.GamePath is var p && (p == WTop || p == WGlv))
            .Select(s => $"{s.GamePath} {s.Option} {s.Status} {s.ReasonCode} {s.CutFrom}");
        Assert.Contains(Outcomes(plainLog), o => o.StartsWith(WGlv));
        Assert.Equal(Outcomes(plainLog), Outcomes(bothLog));
        Assert.Equal(OptionsOf(plain, "Size"), OptionsOf(both, "Size"));
        foreach (var option in PenumbraModMeta.TryReadFileOptions(plain, "Size")!)
        {
            var same = PenumbraModMeta.TryReadFileOptions(both, "Size")!.Single(o => o.Name == option.Name);
            Assert.Equal(option.Files.OrderBy(f => f.Key), same.Files.OrderBy(f => f.Key));
            foreach (string file in option.Files.Values)
                Assert.Equal(File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(plain, file)),
                             File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(both, file)));
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-22")]
    public void A_multi_choice_list_is_never_joined() // [EDGE-shared-model-womens-sizes-22]
    {
        string root = Mod(Files(), Group("Items", "Multi", ("Boots", Files((Sho, "boot.mdl")))));
        Put(root, "boot.mdl", Boot());
        Assert.Null(Womens(root, Sho).Group);
        var (count, log) = Run(root, ["bibo@men"], Bibo());
        Assert.True(count > 0, Said(log));
        Assert.Equal(["Boots"], OptionsOf(root, "Items"));
        Assert.Equal(2, SizeSetBatchData.Shape(root).Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-25")]
    public void Two_sizes_sharing_a_file_record_it() // [EDGE-shared-model-womens-sizes-25]
    {
        string root = Mod(Files(), Group("Size", "Single", ("Small", Files((Sho, "boot.mdl"), (WTop, "t.mdl"))),
                                                           ("Medium", Files((Sho, "boot.mdl"), (WTop, "t2.mdl")))));
        Put(root, "boot.mdl", Boot());
        Put(root, "t.mdl", Boot());
        Put(root, "t2.mdl", Boot(0.066f));
        var (count, log) = Run(root, ["bibo@men"], Bibo(), size: null);
        Assert.True(count > 0, Said(log));
        var saved = BodyRetargetWriter.ReadRecord(root)!.Options.Where(e => e.GamePath == WSho).ToList();
        Assert.Equal(count, saved.Count);
        Assert.All(saved, e => Assert.Equal("boot.mdl", e.GarmentRel));
    }
}
