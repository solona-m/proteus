using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Proteus.Services;
using Proteus.Services.PartsAccessory;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// <see cref="PartsAccessoryWriter"/>: a slotless accessory mod written from ticked parts — a new folder in the mods
/// root holding the cut model, its own copies of the materials and the textures the source ships, a v4 manifest whose
/// default data redirects only paths the accessory owns, and a one-piece Proteus sidecar. The source is never written.
/// </summary>
public class PartsAccessoryWriterTests : IDisposable
{
    private const string MatA = "/mt_c0201e6255_top_a.mtrl";
    private const string MatB = "/mt_c0201e6255_top_b.mtrl";
    private const string ModelGamePath = "chara/equipment/e6255/model/c0201e6255_top.mdl";
    private const string MtrlA = "chara/equipment/e6255/material/v0001/mt_c0201e6255_top_a.mtrl";
    private const string MtrlB = "chara/equipment/e6255/material/v0001/mt_c0201e6255_top_b.mtrl";
    private const string TexN = "chara/equipment/e0051/texture/v01_c0201e0051_top_n.tex";
    private const string TexM = "chara/equipment/e0051/texture/v01_c0201e0051_top_m.tex";
    private const string TexId = "chara/equipment/e0051/texture/v01_c0201e0051_top_id.tex";

    private readonly string temp = Path.Combine(Path.GetTempPath(), "proteus-pacc-tests", Guid.NewGuid().ToString("N"));
    private string ModsRoot => Path.Combine(temp, "mods");
    private string Config => Path.Combine(temp, "config");
    private string SourceRoot => Path.Combine(ModsRoot, "Source");

    public PartsAccessoryWriterTests()
    {
        Directory.CreateDirectory(ModsRoot);
        Directory.CreateDirectory(Config);
    }

    public void Dispose()
    {
        PartsAccessoryWriter.BeforeMove = null;
        try { Directory.Delete(temp, true); } catch { /* best effort */ }
    }

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    /// <summary>Mesh 1 (<see cref="MatA"/>): 1.1 two islands, 1.2 three triangles. Mesh 2 (<see cref="MatB"/>): 2.1.</summary>
    private static byte[] Garment(float offsetZ = 3f)
        => SyntheticModel.Build([],
            [
                new SyntheticModel.Mesh(MatA,
                    new SyntheticModel.Sub(0, Islands: 2, TrianglesPerIsland: 2),
                    new SyntheticModel.Sub(0, TrianglesPerIsland: 3, OffsetX: 5f)),
                new SyntheticModel.Mesh(MatB, new SyntheticModel.Sub(0, TrianglesPerIsland: 4, OffsetZ: offsetZ)),
            ],
            SyntheticModel.V6, []);

    /// <summary>The source mod on disk: model, both materials (B as <paramref name="mtrlB"/>), and the n and m textures.
    /// The id texture is the game's.</summary>
    private PartsAccessoryPlan.SourceMod MakeSource(byte[]? mtrlB = null, byte[]? model = null)
    {
        void Put(string rel, byte[] bytes)
        {
            var full = Path.Combine(SourceRoot, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, bytes);
        }
        Put("model/top.mdl", model ?? Garment());
        Put("mat/top_a.mtrl", Fixture("gear_top_a.mtrl"));
        Put("mat/top_b.mtrl", mtrlB ?? Fixture("gear_top_a.mtrl"));
        Put("tex/n.tex", [1, 2, 3]);
        Put("tex/m.tex", [4, 5, 6]);
        var files = new Dictionary<string, string>
        {
            [ModelGamePath] = "model/top.mdl", [MtrlA] = "mat/top_a.mtrl", [MtrlB] = "mat/top_b.mtrl",
            [TexN] = "tex/n.tex", [TexM] = "tex/m.tex",
        };
        foreach (var (rel, gp) in LegacyTextures) { Put(rel, [9, 9]); files[gp] = rel; }
        var manifest = new PenumbraPackage.Contents(SourceRoot, 3, "Source", "Author A", null, null, null,
            new Dictionary<string, long>(), files, []);
        return new PartsAccessoryPlan.SourceMod(SourceRoot, manifest, null);
    }

    private static readonly (string Rel, string GamePath)[] LegacyTextures =
    [
        ("tex/b_n.tex", "chara/equipment/e6024/texture/c0201e6024_top_b_n.tex"),
        ("tex/b_s.tex", "chara/equipment/e6024/texture/c0201e6024_top_b_s.tex"),
        ("tex/b_d.tex", "chara/equipment/e6024/texture/c0201e6024_top_b_d.tex"),
        ("tex/b_id.tex", "chara/equipment/e6024/texture/c0201e6024_top_b_id.tex"),
    ];

    private PartsAccessoryWriter.Request Request(PartsAccessoryPlan.SourceMod? source, string[] kept, string name = "",
                                                 byte[]? vanillaBytes = null, Func<string, byte[]?>? game = null,
                                                 IReadOnlyList<string>? gamePaths = null, string? modsRoot = null)
    {
        byte[] bytes = vanillaBytes ?? File.ReadAllBytes(Path.Combine(SourceRoot, "model", "top.mdl"));
        return new PartsAccessoryWriter.Request(
            modsRoot ?? ModsRoot, vanillaBytes, vanillaBytes == null ? Path.Combine(SourceRoot, "model", "top.mdl") : null,
            ModelPartReader.Read(bytes)!, kept.ToHashSet(StringComparer.Ordinal), gamePaths ?? [ModelGamePath], source,
            "Source", name, "Accessory", 1, [1], Config, game ?? (_ => null), gp => gp == TexId);
    }

    private static Dictionary<string, string> HashTree(string root)
        => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .ToDictionary(f => Path.GetRelativePath(root, f), f => PartsAccessoryWriter.Hash(File.ReadAllBytes(f)));

    private static JsonElement Meta(string root) => JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "meta.json"))).RootElement;

    private static ProteusMetadata Sidecar(string root)
        => JsonSerializer.Deserialize<ProteusMetadata>(File.ReadAllText(Path.Combine(root, "Proteus", "metadata.json")),
                                                       ProteusJson.MetadataWrite)!;

    private string[] ModFolders() => [.. Directory.EnumerateDirectories(ModsRoot).Select(Path.GetFileName).OrderBy(n => n)!];

    private bool StagingEmpty()
        => !Directory.Exists(Path.Combine(Config, PartsAccessoryWriter.StagingFolder))
        || !Directory.EnumerateFileSystemEntries(Path.Combine(Config, PartsAccessoryWriter.StagingFolder)).Any();

    // ── the pack ────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-parts-accessory-1")]
    public void Writes_a_v4_content_pack_with_one_piece()
    {
        var r = PartsAccessoryWriter.Write(Request(MakeSource(), ["1.1"], name: "Belt"));

        Assert.True(r.Ok, r.Message);
        Assert.Equal("Belt (Source)", r.ModName);
        Assert.Equal(Path.Combine(ModsRoot, r.DirName), r.Root);

        var meta = Meta(r.Root);
        Assert.Equal(4, meta.GetProperty("FileVersion").GetInt32());
        Assert.Equal("Belt (Source)", meta.GetProperty("Name").GetString());
        Assert.Equal("Proteus", meta.GetProperty("Author").GetString());
        Assert.Contains("Source", meta.GetProperty("Description").GetString());
        Assert.Contains("Author A", meta.GetProperty("Description").GetString());
        Assert.False(PenumbraModMeta.IsLegacyFolder(r.Root));

        var data = PenumbraModMeta.TryReadDefaultData(r.Root)!.Value;
        Assert.Equal(2, data.Files.Count);   // the owned n and m copies, nothing else
        Assert.All(data.Files.Keys, k => Assert.Contains(PartsAccessoryPlan.OwnedMarker, k));
        var swaps = meta.GetProperty("DefaultData").GetProperty("FileSwaps");
        Assert.Equal(ModCreationService.DummySwapPath, swaps.GetProperty(ModCreationService.DummySwapPath).GetString());

        var sidecar = Sidecar(r.Root);
        var piece = Assert.Single(sidecar.Content!);
        Assert.Equal(ModelGamePath, piece.Models!["0201"]);
        Assert.True(File.Exists(Path.Combine(r.Root, ModelGamePath.Replace('/', Path.DirectorySeparatorChar))));
        Assert.False(File.Exists(Path.Combine(r.Root, PartsAccessoryWriter.StagingMarker)));
        Assert.True(StagingEmpty());
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-1")]
    [Trait("Plan", "EDGE-parts-accessory-14")]
    public void Empty_name_becomes_Accessory()
    {
        var r = PartsAccessoryWriter.Write(Request(MakeSource(), ["1.1"], name: "  "));
        Assert.True(r.Ok, r.Message);
        Assert.Equal("Accessory (Source)", r.ModName);
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-3")]
    [Trait("Plan", "EDGE-parts-accessory-8")]
    public void Copies_materials_and_owned_textures()
    {
        var r = PartsAccessoryWriter.Write(Request(MakeSource(), ["1.1"]));
        Assert.True(r.Ok, r.Message);

        var mtrl = File.ReadAllBytes(Path.Combine(r.Root, MtrlA.Replace('/', Path.DirectorySeparatorChar)));
        var textures = PartsAccessoryPlan.TexturesOf(mtrl);
        Assert.Contains(TexId, textures);                                   // the game's: kept on its game path
        Assert.DoesNotContain(TexN, textures);                              // shipped: retargeted
        Assert.DoesNotContain(TexM, textures);
        Assert.Equal(2, textures.Count(t => t.Contains(PartsAccessoryPlan.OwnedMarker)));
        Assert.Equal(1, r.TexturesFromGame);
        Assert.Empty(r.TexturesMissing);

        var ownedN = textures.Single(t => t.Contains("_top_n" + PartsAccessoryPlan.OwnedMarker));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(r.Root, ownedN.Replace('/', Path.DirectorySeparatorChar))));
        var info = Assert.Single(r.Materials);
        Assert.Equal(PartsAccessoryPlan.From.Mod, info.From);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-8")]
    public void Texture_found_nowhere_is_reported_and_not_copied()
    {
        var source = MakeSource();
        File.Delete(Path.Combine(SourceRoot, "tex", "m.tex"));
        var manifest = source.Manifest with
        {
            DefaultFiles = source.Manifest.DefaultFiles.Where(kv => kv.Key != TexM).ToDictionary(kv => kv.Key, kv => kv.Value),
        };
        var r = PartsAccessoryWriter.Write(Request(source with { Manifest = manifest }, ["1.1"]));
        Assert.True(r.Ok, r.Message);
        Assert.Equal([TexM], r.TexturesMissing);
        Assert.Single(r.OwnedTextures);
        Assert.Contains("1", PartsPanelAccessoryLine(r));
    }

    private static string PartsPanelAccessoryLine(PartsAccessoryWriter.Result r) => Gui.PartsPanel.AccessoryResultLine(r, []);

    [Fact]
    [Trait("Plan", "AC-parts-accessory-3")]
    [Trait("Plan", "EDGE-parts-accessory-27")]
    public void Sidecar_pins_no_path_the_source_or_game_serves()
    {
        var source = MakeSource();
        var r = PartsAccessoryWriter.Write(Request(source, ["1.1", "2.1"]));
        Assert.True(r.Ok, r.Message);

        var sourcePaths = source.Manifest.DefaultFiles.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var data = PenumbraModMeta.TryReadDefaultData(r.Root)!.Value;
        Assert.DoesNotContain(data.Files.Keys, sourcePaths.Contains);
        Assert.DoesNotContain(ModelGamePath, data.Files.Keys);                 // a content pack: the model is not redirected
        Assert.DoesNotContain(MtrlA, data.Files.Keys);

        var piece = Assert.Single(Sidecar(r.Root).Content!);
        Assert.All(piece.TextureOptions!.Keys, k =>
        {
            Assert.Contains(PartsAccessoryPlan.OwnedMarker, k);
            Assert.DoesNotContain(k, sourcePaths);
            Assert.NotEqual(TexId, k);
        });
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-4")]
    public void Source_mod_is_untouched()
    {
        var source = MakeSource();
        var before = HashTree(SourceRoot);
        var r = PartsAccessoryWriter.Write(Request(source, ["1.1", "1.2", "2.1"]));
        Assert.True(r.Ok, r.Message);
        Assert.Equal(before, HashTree(SourceRoot));
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-5")]
    public void Writes_from_vanilla_input()
    {
        var gameMtrl = Fixture("gear_top_a.mtrl");
        var r = PartsAccessoryWriter.Write(Request(null, ["1.1"], vanillaBytes: Garment(),
            game: gp => gp == MtrlA ? gameMtrl : null));

        Assert.True(r.Ok, r.Message);
        var info = Assert.Single(r.Materials);
        Assert.Equal(PartsAccessoryPlan.From.Game, info.From);
        Assert.Empty(r.OwnedTextures);   // nothing shipped: every texture stays on the game's own path
        var copy = File.ReadAllBytes(Path.Combine(r.Root, MtrlA.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Equal(gameMtrl, copy);
        Assert.Contains("Source", Meta(r.Root).GetProperty("Description").GetString());
    }

    // ── sharing ─────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-3")]
    public void Shared_material_copied_once()
    {
        var r = PartsAccessoryWriter.Write(Request(MakeSource(), ["1.1.1", "1.2"]));
        Assert.True(r.Ok, r.Message);
        Assert.Single(r.Materials);
        Assert.Single(r.Files.Keys, k => k.EndsWith(".mtrl", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-9")]
    public void Shared_texture_one_owned_copy()
    {
        // Both materials are the same fixture, naming the same n, m and id textures.
        var r = PartsAccessoryWriter.Write(Request(MakeSource(), ["1.1", "2.1"]));
        Assert.True(r.Ok, r.Message);
        Assert.Equal(2, r.Materials.Count);
        Assert.Equal(2, r.OwnedTextures.Count);
        Assert.Equal(2, r.Files.Keys.Count(k => k.EndsWith(".tex", StringComparison.Ordinal)));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-34")]
    public void Extra_texture_slot_copied_retargeted_and_redirected()
    {
        var r = PartsAccessoryWriter.Write(Request(MakeSource(mtrlB: Fixture("gear_legacy_diffuse.mtrl")), ["2.1"]));
        Assert.True(r.Ok, r.Message);

        Assert.Equal(4, r.OwnedTextures.Count);
        var mtrl = File.ReadAllBytes(Path.Combine(r.Root, MtrlB.Replace('/', Path.DirectorySeparatorChar)));
        var textures = PartsAccessoryPlan.TexturesOf(mtrl);
        Assert.Equal(4, textures.Count);
        Assert.All(textures, t => Assert.Contains(PartsAccessoryPlan.OwnedMarker, t));
        var data = PenumbraModMeta.TryReadDefaultData(r.Root)!.Value;
        Assert.All(textures, t => Assert.True(data.Files.ContainsKey(t), t));
    }

    // ── names ───────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-parts-accessory-8")]
    [Trait("Plan", "EDGE-parts-accessory-15")]
    public void Saving_twice_makes_a_second_mod()
    {
        var source = MakeSource();
        var first = PartsAccessoryWriter.Write(Request(source, ["1.1"], name: "Belt"));
        var firstHashes = HashTree(first.Root);
        var second = PartsAccessoryWriter.Write(Request(source, ["1.2"], name: "Belt"));

        Assert.True(second.Ok, second.Message);
        Assert.Equal("Belt (Source) (2)", second.ModName);
        Assert.NotEqual(first.Root, second.Root);
        Assert.Equal(firstHashes, HashTree(first.Root));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-14")]
    public void Name_unusable_refuses()
    {
        var r = PartsAccessoryWriter.Write(Request(MakeSource(), ["1.1"]) with { Name = "Proteus", Subject = "" });
        Assert.Equal(PartsAccessoryWriter.NameUnusable, r.Code);
        Assert.Equal(["Source"], ModFolders());
    }

    // ── failures ────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-16")]
    public void No_mods_root_refuses_before_writing()
    {
        MakeSource();
        var r = PartsAccessoryWriter.Write(Request(null, ["1.1"], modsRoot: Path.Combine(temp, "missing")));
        Assert.Equal(PartsAccessoryWriter.NoModDir, r.Code);
        Assert.True(StagingEmpty());
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-21")]
    public void Unreadable_model_writes_nothing()
    {
        var source = MakeSource();
        var req = Request(source, ["1.1"]);
        File.Delete(req.ModelFile!);
        var r = PartsAccessoryWriter.Write(req);
        Assert.Equal(PartsAccessoryWriter.ModelUnreadable, r.Code);
        Assert.Equal(["Source"], ModFolders());
        Assert.True(StagingEmpty());
    }

    public static TheoryData<string> Failures => ["material", "topology", "move-io", "move-denied", "exists"];

    [Theory]
    [MemberData(nameof(Failures))]
    [Trait("Plan", "AC-parts-accessory-7")]
    [Trait("Plan", "EDGE-parts-accessory-17")]
    public void Failure_leaves_no_folder(string failure)
    {
        var source = MakeSource();
        var req = Request(source, ["1.1"]);
        string expected;
        switch (failure)
        {
            case "material":
                File.Delete(Path.Combine(SourceRoot, "mat", "top_a.mtrl"));
                expected = PartsAccessoryWriter.MaterialMissing;
                break;
            case "topology":
                File.WriteAllBytes(req.ModelFile!, SyntheticModel.Build([],
                    [new SyntheticModel.Mesh(MatA, new SyntheticModel.Sub(0, TrianglesPerIsland: 7))], SyntheticModel.V6, []));
                expected = PartsAccessoryWriter.StudioChanged;
                break;
            case "move-io":
                PartsAccessoryWriter.BeforeMove = _ => throw new IOException("sharing violation");
                expected = PartsAccessoryWriter.WriteFailed;
                break;
            case "move-denied":
                PartsAccessoryWriter.BeforeMove = _ => throw new UnauthorizedAccessException("denied");
                expected = PartsAccessoryWriter.WriteFailed;
                break;
            default:
                PartsAccessoryWriter.BeforeMove = target => Directory.CreateDirectory(target);
                expected = PartsAccessoryWriter.FolderExists;
                break;
        }
        var r = PartsAccessoryWriter.Write(req);

        Assert.Equal(expected, r.Code);
        Assert.False(r.Ok);
        Assert.True(StagingEmpty());
        if (failure != "exists") Assert.Equal(["Source"], ModFolders());
        Assert.DoesNotContain(ModFolders(), n => n!.StartsWith(PartsAccessoryWriter.InRootStagingPrefix, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-29")]
    public void Target_appearing_before_move_refuses_and_is_untouched()
    {
        var source = MakeSource();
        string? other = null;
        PartsAccessoryWriter.BeforeMove = target =>
        {
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "theirs.txt"), "mine");
            other = target;
        };
        var r = PartsAccessoryWriter.Write(Request(source, ["1.1"]));

        Assert.Equal(PartsAccessoryWriter.FolderExists, r.Code);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(other!, "theirs.txt")));
        Assert.Single(Directory.EnumerateFileSystemEntries(other!));
        Assert.True(StagingEmpty());
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-39")]
    public void Move_failure_other_than_existing_target_is_write_failed()
    {
        var source = MakeSource();
        foreach (Exception ex in new Exception[] { new IOException("sharing"), new UnauthorizedAccessException("denied") })
        {
            PartsAccessoryWriter.BeforeMove = _ => throw ex;
            var r = PartsAccessoryWriter.Write(Request(source, ["1.1"]));
            Assert.Equal(PartsAccessoryWriter.WriteFailed, r.Code);
            Assert.True(StagingEmpty());
            Assert.Equal(["Source"], ModFolders());
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-40")]
    public void Manifest_written_last_and_complete()
    {
        var source = MakeSource();
        bool checkedStaging = false;
        PartsAccessoryWriter.BeforeMove = _ =>
        {
            var staging = Assert.Single(Directory.EnumerateDirectories(Path.Combine(Config, PartsAccessoryWriter.StagingFolder)));
            var meta = new FileInfo(Path.Combine(staging, "meta.json"));
            Assert.True(meta.Exists);
            foreach (var f in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
                Assert.True(new FileInfo(f).LastWriteTimeUtc <= meta.LastWriteTimeUtc, f);
            Assert.True(File.Exists(Path.Combine(staging, PartsAccessoryWriter.StagingMarker)));   // marked until moved
            var doc = JsonDocument.Parse(File.ReadAllText(meta.FullName)).RootElement;
            Assert.Equal(4, doc.GetProperty("FileVersion").GetInt32());
            Assert.Equal(2, doc.GetProperty("DefaultData").GetProperty("Files").EnumerateObject().Count());
            checkedStaging = true;
        };
        var r = PartsAccessoryWriter.Write(Request(source, ["1.1"]));
        Assert.True(r.Ok, r.Message);
        Assert.True(checkedStaging);
    }

    // ── topology ────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-35")]
    public void Topology_changed_refuses_studio_changed()
    {
        var source = MakeSource();
        var req = Request(source, ["1.1"]);
        File.WriteAllBytes(req.ModelFile!, SyntheticModel.Build([],
            [new SyntheticModel.Mesh(MatA, new SyntheticModel.Sub(0, Islands: 3, TrianglesPerIsland: 2))], SyntheticModel.V6, []));
        Assert.Equal(PartsAccessoryWriter.StudioChanged, PartsAccessoryWriter.Write(req).Code);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-35")]
    public void Saved_brush_edit_is_accepted_and_cut()
    {
        var source = MakeSource();
        var req = Request(source, ["2.1"]);
        // The same topology with its vertices moved, as a saved brush edit leaves the file.
        var moved = Garment(offsetZ: 4f);
        File.WriteAllBytes(req.ModelFile!, moved);
        Assert.True(PartsAccessoryWriter.SameTopology(ModelPartReader.Read(moved), req.Parts));

        var r = PartsAccessoryWriter.Write(req);
        Assert.True(r.Ok, r.Message);
        var cut = File.ReadAllBytes(Path.Combine(r.Root, ModelGamePath.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Equal(ModelSubsetWriter.Keep(moved, req.Parts, req.Kept, out _), cut);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-35")]
    public void SameTopology_detects_index_changes()
    {
        var a = ModelPartReader.Read(Garment())!;
        var b = ModelPartReader.Read(SyntheticModel.Build([],
            [new SyntheticModel.Mesh(MatA, new SyntheticModel.Sub(0, Islands: 2, TrianglesPerIsland: 3))], SyntheticModel.V6, []))!;
        Assert.True(PartsAccessoryWriter.SameTopology(ModelPartReader.Read(Garment()), a));
        Assert.False(PartsAccessoryWriter.SameTopology(b, a));
        Assert.False(PartsAccessoryWriter.SameTopology(null, a));
    }

    // ── staging ─────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-37")]
    public void StagingRootFor_rules()
    {
        var same = PartsAccessoryWriter.StagingFor(ModsRoot, Config);
        Assert.StartsWith(Path.Combine(Config, PartsAccessoryWriter.StagingFolder) + Path.DirectorySeparatorChar, same);

        // A config directory on another volume: in the mods root itself, at the top, never its parent.
        string otherVolume = Path.GetPathRoot(ModsRoot)!.StartsWith("Z", StringComparison.OrdinalIgnoreCase) ? @"Y:\cfg" : @"Z:\cfg";
        var inRoot = PartsAccessoryWriter.StagingFor(ModsRoot, otherVolume);
        Assert.Equal(ModsRoot, Path.GetDirectoryName(inRoot));
        Assert.StartsWith(PartsAccessoryWriter.InRootStagingPrefix, Path.GetFileName(inRoot));

        Assert.Equal(ModsRoot, Path.GetDirectoryName(PartsAccessoryWriter.StagingFor(ModsRoot, null)));
        Assert.NotEqual(PartsAccessoryWriter.StagingFor(ModsRoot, Config), PartsAccessoryWriter.StagingFor(ModsRoot, Config));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-37")]
    [Trait("Plan", "EDGE-parts-accessory-41")]
    public void SweepStaging_removes_only_marked_folders_in_the_two_places()
    {
        string Marked(string dir, bool manifest = false)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, PartsAccessoryWriter.StagingMarker), []);
            if (manifest) File.WriteAllText(Path.Combine(dir, "meta.json"), "{}");
            return dir;
        }
        var stagingRoot = Path.Combine(Config, PartsAccessoryWriter.StagingFolder);
        var gone1 = Marked(Path.Combine(stagingRoot, "a"));
        var gone2 = Marked(Path.Combine(ModsRoot, PartsAccessoryWriter.InRootStagingPrefix + "x"));
        var unmarked = Path.Combine(stagingRoot, "b");
        Directory.CreateDirectory(unmarked);
        var grandchild = Marked(Path.Combine(stagingRoot, "c", "deeper"));
        var nested = Marked(Path.Combine(ModsRoot, "Some Mod", PartsAccessoryWriter.InRootStagingPrefix + "y"));
        var modNotStaging = Marked(Path.Combine(ModsRoot, "Marked Mod"));
        var withManifest = Marked(Path.Combine(ModsRoot, PartsAccessoryWriter.InRootStagingPrefix + "z"), manifest: true);

        var left = new List<string>();
        int swept = PartsAccessoryWriter.SweepStaging(ModsRoot, Config, left.Add);

        Assert.Equal(2, swept);
        Assert.False(Directory.Exists(gone1));
        Assert.False(Directory.Exists(gone2));
        Assert.True(Directory.Exists(unmarked));
        Assert.True(Directory.Exists(grandchild));
        Assert.True(Directory.Exists(nested));
        Assert.True(Directory.Exists(modNotStaging));
        Assert.True(Directory.Exists(withManifest));   // may already be listed by Penumbra: left, and said
        Assert.Equal([withManifest], left);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-37")]
    public void SweepStaging_never_follows_a_link()
    {
        var outside = Path.Combine(temp, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, PartsAccessoryWriter.StagingMarker), []);
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
        var link = Path.Combine(ModsRoot, PartsAccessoryWriter.InRootStagingPrefix + "link");
        try { Directory.CreateSymbolicLink(link, outside); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }   // no symlink rights here

        PartsAccessoryWriter.SweepStaging(ModsRoot, Config);

        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
        Assert.True(File.Exists(Path.Combine(outside, PartsAccessoryWriter.StagingMarker)));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-37")]
    public void Sweep_runs_at_save_start_before_own_staging()
    {
        var leftover = Path.Combine(Config, PartsAccessoryWriter.StagingFolder, "crashed");
        Directory.CreateDirectory(leftover);
        File.WriteAllBytes(Path.Combine(leftover, PartsAccessoryWriter.StagingMarker), []);
        int seen = -1;
        PartsAccessoryWriter.BeforeMove = _ =>
            seen = Directory.EnumerateDirectories(Path.Combine(Config, PartsAccessoryWriter.StagingFolder)).Count();

        var r = PartsAccessoryWriter.Write(Request(MakeSource(), ["1.1"]));
        Assert.True(r.Ok, r.Message);
        Assert.False(Directory.Exists(leftover));
        Assert.Equal(1, seen);   // only this save's own staging folder when it moves
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-41")]
    public void Sweep_leaves_marked_staging_with_manifest_and_warns()
    {
        var leftover = Path.Combine(ModsRoot, PartsAccessoryWriter.InRootStagingPrefix + "old");
        Directory.CreateDirectory(leftover);
        File.WriteAllBytes(Path.Combine(leftover, PartsAccessoryWriter.StagingMarker), []);
        File.WriteAllText(Path.Combine(leftover, "meta.json"), "{}");
        var warnings = new List<string>();

        var r = PartsAccessoryWriter.Write(Request(MakeSource(), ["1.1"]) with { Warn = warnings.Add });
        Assert.True(r.Ok, r.Message);
        Assert.True(Directory.Exists(leftover));
        Assert.Contains(warnings, w => w.Contains(PartsAccessoryWriter.InRootStagingPrefix + "old"));
        Assert.DoesNotContain(warnings, w => w.Contains(ModsRoot));   // a folder name, never the path
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-42")]
    public void Marker_removed_after_move()
    {
        var r = PartsAccessoryWriter.Write(Request(MakeSource(), ["1.1"]));
        Assert.True(r.Ok, r.Message);
        Assert.False(File.Exists(Path.Combine(r.Root, PartsAccessoryWriter.StagingMarker)));
        Assert.DoesNotContain(PartsAccessoryWriter.StagingMarker, r.Files.Keys);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-42")]
    public void Crash_before_move_leaves_marked_staging()
    {
        // An exception the writer does not expect stands in for a crash: whatever is left is marked for the sweep.
        PartsAccessoryWriter.BeforeMove = _ => throw new InvalidOperationException("crash");
        Assert.Throws<InvalidOperationException>(() => PartsAccessoryWriter.Write(Request(MakeSource(), ["1.1"])));
        var staging = Assert.Single(Directory.EnumerateDirectories(Path.Combine(Config, PartsAccessoryWriter.StagingFolder)));
        Assert.True(File.Exists(Path.Combine(staging, PartsAccessoryWriter.StagingMarker)));
        Assert.Equal(["Source"], ModFolders());
        Assert.Equal(1, PartsAccessoryWriter.SweepStaging(ModsRoot, Config));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-42")]
    public void Marker_delete_failure_only_logs()
    {
        string? marker = null;
        PartsAccessoryWriter.BeforeMove = _ =>
        {
            var staging = Directory.EnumerateDirectories(Path.Combine(Config, PartsAccessoryWriter.StagingFolder)).Single();
            File.SetAttributes(Path.Combine(staging, PartsAccessoryWriter.StagingMarker), FileAttributes.ReadOnly);
        };
        var warnings = new List<string>();
        var r = PartsAccessoryWriter.Write(Request(MakeSource(), ["1.1"]) with { Warn = warnings.Add });
        try
        {
            Assert.True(r.Ok, r.Message);
            marker = Path.Combine(r.Root, PartsAccessoryWriter.StagingMarker);
            Assert.True(File.Exists(marker));
            Assert.Contains(warnings, w => w.Contains("marker"));
        }
        finally
        {
            if (marker != null && File.Exists(marker)) File.SetAttributes(marker, FileAttributes.Normal);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-38")]
    public void Files_lists_every_authored_file_with_its_hash()
    {
        var r = PartsAccessoryWriter.Write(Request(MakeSource(), ["1.1", "2.1"]));
        Assert.True(r.Ok, r.Message);
        var onDisk = Directory.EnumerateFiles(r.Root, "*", SearchOption.AllDirectories)
                              .ToDictionary(f => Path.GetRelativePath(r.Root, f).Replace('\\', '/'),
                                            f => PartsAccessoryWriter.Hash(File.ReadAllBytes(f)));
        Assert.Equal(onDisk.OrderBy(kv => kv.Key), r.Files.OrderBy(kv => kv.Key));
        Assert.Contains("meta.json", r.Files.Keys);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-36")]
    [Trait("Plan", "AC-parts-accessory-7")]
    public void Retarget_null_with_map_refuses()
    {
        // A material already at the u16 size limit can't grow by the owned names: refused, never copied unretargeted.
        var full = Fixture("gear_top_a.mtrl");
        BitConverter.GetBytes((ushort)0xFFF0).CopyTo(full, 0x04);
        var r = PartsAccessoryWriter.Write(Request(MakeSource(mtrlB: full), ["2.1"]));
        Assert.Equal(PartsAccessoryWriter.MaterialUnretargetable, r.Code);
        Assert.Equal(["Source"], ModFolders());
        Assert.True(StagingEmpty());
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-32")]
    public void Failure_messages_carry_no_absolute_path()
    {
        var source = MakeSource();
        PartsAccessoryWriter.BeforeMove = target => throw new IOException($"The process cannot access '{target}'.");
        var r = PartsAccessoryWriter.Write(Request(source, ["1.1"]));
        Assert.Equal(PartsAccessoryWriter.WriteFailed, r.Code);
        Assert.DoesNotContain(ModsRoot, r.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-6")]
    [Trait("Plan", "AC-parts-accessory-3")]
    public void Unselected_option_texture_yields_to_the_game()
    {
        // The selection is known and picks nothing for the n texture, which only an unselected option ships: the worn
        // item draws the game's there, so the accessory keeps the game's path too.
        var source = MakeSource();
        var defaults = source.Manifest.DefaultFiles.Where(kv => kv.Key != TexN).ToDictionary(kv => kv.Key, kv => kv.Value);
        var group = new PenumbraPackage.PackGroup("Look", "Single", 0,
            [new PenumbraPackage.PackOption("Plain", null, new Dictionary<string, string>(), []),
             new PenumbraPackage.PackOption("Shiny", null, new Dictionary<string, string> { [TexN] = "tex/n.tex" }, [])], null);
        var withOption = source with
        {
            Manifest = source.Manifest with { DefaultFiles = defaults, Groups = [group] },
            Selection = new Dictionary<string, List<string>> { ["Look"] = ["Plain"] },
        };
        var req = Request(withOption, ["1.1"]) with { GameHasFile = gp => gp == TexId || gp == TexN };
        var r = PartsAccessoryWriter.Write(req);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(2, r.TexturesFromGame);      // id and n from the game
        Assert.Single(r.OwnedTextures);           // m only

        // Where the game ships nothing at that path, the option's file is still used.
        var r2 = PartsAccessoryWriter.Write(Request(withOption, ["1.1"]));
        Assert.Equal(2, r2.OwnedTextures.Count);
    }

    // ── rollback ────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-17")]
    [Trait("Plan", "EDGE-parts-accessory-18")]
    public void RollBack_removes_only_an_unchanged_accessory()
    {
        var source = MakeSource();
        var r = PartsAccessoryWriter.Write(Request(source, ["1.1"]));
        Assert.True(PartsAccessoryWriter.RollBack(r));
        Assert.False(Directory.Exists(r.Root));

        var again = PartsAccessoryWriter.Write(Request(source, ["1.1"]));
        File.AppendAllText(Path.Combine(again.Root, "Proteus", "metadata.json"), " ");
        Assert.False(PartsAccessoryWriter.RollBack(again));
        Assert.True(Directory.Exists(again.Root));
        Assert.False(PartsAccessoryWriter.RollBack(PartsAccessoryWriter.Result.Refuse("x", "y")));
    }
}
