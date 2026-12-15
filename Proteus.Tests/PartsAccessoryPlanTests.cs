using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Proteus.Services.PartsAccessory;
using Xunit;

namespace Proteus.Tests;

/// <summary><see cref="PartsAccessoryPlan"/>: the pure decisions of an accessory save — its name, where each material and
/// texture comes from, the paths it owns, and what it carries.</summary>
public class PartsAccessoryPlanTests : IDisposable
{
    private const string ModelGamePath = "chara/equipment/e6255/model/c0201e6255_top.mdl";
    private const string Mtrl1 = "chara/equipment/e6255/material/v0001/mt_c0201e6255_top_a.mtrl";

    private readonly string root = Path.Combine(Path.GetTempPath(), "proteus-pacc-plan", Guid.NewGuid().ToString("N"));

    public PartsAccessoryPlanTests() => Directory.CreateDirectory(root);

    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(root)!, true); } catch { /* best effort */ } }

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private string Put(string rel, byte[] bytes)
    {
        var full = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
        return full;
    }

    private PartsAccessoryPlan.SourceMod Mod(IReadOnlyDictionary<string, string> defaults, IReadOnlyList<PenumbraPackage.PackGroup>? groups = null,
                                             IReadOnlyDictionary<string, List<string>>? selection = null, int version = 3,
                                             IReadOnlyList<PenumbraPackage.PackEst>? est = null)
        => new(root, new PenumbraPackage.Contents(root, version, "Src", "A", null, null, null, new Dictionary<string, long>(),
                                                 defaults, groups ?? [], est), selection);

    private static PenumbraPackage.PackGroup Group(string name, params (string Option, Dictionary<string, string> Files, PenumbraPackage.PackEst[]? Est)[] options)
        => new(name, "Single", 0, [.. options.Select(o => new PenumbraPackage.PackOption(o.Option, null, o.Files, [], Est: o.Est))], null);

    // ── names ───────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-parts-accessory-1")]
    [Trait("Plan", "EDGE-parts-accessory-14")]
    public void ModName_defaults_to_Accessory()
    {
        Assert.Equal("Accessory (Robe)", PartsAccessoryPlan.ModName("", "Robe", "Accessory"));
        Assert.Equal("Accessory (Robe)", PartsAccessoryPlan.ModName(null, "Robe", "Accessory"));
        Assert.Equal("Belt (Robe)", PartsAccessoryPlan.ModName("  Belt ", "Robe", "Accessory"));
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-8")]
    [Trait("Plan", "EDGE-parts-accessory-15")]
    public void FreeName_numbers_on_clash()
    {
        Assert.Equal((RefitModService.DirFor("Belt (Robe)")!, "Belt (Robe)"), RefitModService.FreeName(root, "Belt (Robe)"));
        Directory.CreateDirectory(Path.Combine(root, RefitModService.DirFor("Belt (Robe)")!));
        Assert.Equal("Belt (Robe) (2)", RefitModService.FreeName(root, "Belt (Robe)")!.Value.Name);
        for (int n = 2; n <= 20; n++) Directory.CreateDirectory(Path.Combine(root, RefitModService.DirFor($"Belt (Robe) ({n})")!));
        Assert.Null(RefitModService.FreeName(root, "Belt (Robe)"));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-14")]
    public void Name_unusable_or_reserved()
    {
        Assert.Null(RefitModService.DirFor(PartsAccessoryPlan.ModName("Proteus", "", "Accessory")));
        Assert.Null(RefitModService.DirFor(PartsAccessoryPlan.ModName("???", "", "Accessory")));
        Assert.NotNull(RefitModService.DirFor(PartsAccessoryPlan.ModName("Proteus", "Robe", "Accessory")));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-26")]
    public void Accessory_name_never_matches_refit_Find()
    {
        // A refit mod of the same item for a body would be "Robe — Body"; the accessory form never reads as one.
        string name = PartsAccessoryPlan.ModName("", "Robe", "Accessory");
        var dir = Path.Combine(root, RefitModService.DirFor(name)!);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "meta.json"), PenumbraModMeta.NewMetaJson(name, "Proteus", ""));
        foreach (var body in new[] { "Accessory", "Robe", "" })
            Assert.Null(RefitModService.Find(root, "Robe", body));
    }

    // ── materials ───────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-7")]
    public void MaterialGamePaths_relative_and_absolute()
    {
        var rel = PartsAccessoryPlan.MaterialGamePaths(ModelGamePath, "/mt_c0201e6255_top_a.mtrl", 3, [1, 3, 2]);
        Assert.Equal("chara/equipment/e6255/material/v0003/mt_c0201e6255_top_a.mtrl", rel[0]);   // worn first
        Assert.Equal("chara/equipment/e6255/material/v0001/mt_c0201e6255_top_a.mtrl", rel[1]);
        Assert.Equal(3, rel.Count);

        var abs = PartsAccessoryPlan.MaterialGamePaths(ModelGamePath, "chara/Other/Mt_X.mtrl", 3, [1]);
        Assert.Equal(["chara/other/mt_x.mtrl"], abs);

        Assert.Empty(PartsAccessoryPlan.MaterialGamePaths("chara/human/c0201/obj/hair/h0001/model/c0201h0001_hir.mdl", "/mt_x.mtrl", null, [1]));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-6")]
    public void ResolveSource_order()
    {
        var game = new byte[] { 7 };
        Put("def.mtrl", [1]);
        Put("opt_a.mtrl", [2]);
        Put("opt_b.mtrl", [3]);
        var groups = new[]
        {
            Group("Colour", ("A", new Dictionary<string, string> { [Mtrl1] = "opt_a.mtrl" }, null),
                            ("B", new Dictionary<string, string> { [Mtrl1] = "opt_b.mtrl" }, null)),
        };
        byte[]? Game(string gp) => gp == Mtrl1 ? game : null;

        // The player's selection first.
        var picked = PartsAccessoryPlan.ResolveMaterial([Mtrl1],
            Mod(new Dictionary<string, string> { [Mtrl1] = "def.mtrl" }, groups, new Dictionary<string, List<string>> { ["Colour"] = ["B"] }), Game)!;
        Assert.Equal([3], picked.Bytes);
        Assert.Equal(PartsAccessoryPlan.From.Mod, picked.From);

        // No selection: default data, then the first option that ships it.
        Assert.Equal([1], PartsAccessoryPlan.ResolveMaterial([Mtrl1], Mod(new Dictionary<string, string> { [Mtrl1] = "def.mtrl" }, groups), Game)!.Bytes);
        Assert.Equal([2], PartsAccessoryPlan.ResolveMaterial([Mtrl1], Mod(new Dictionary<string, string>(), groups), Game)!.Bytes);

        // The game's, and nothing.
        var fromGame = PartsAccessoryPlan.ResolveMaterial([Mtrl1], Mod(new Dictionary<string, string>()), Game)!;
        Assert.Equal(PartsAccessoryPlan.From.Game, fromGame.From);
        Assert.Null(PartsAccessoryPlan.ResolveMaterial([Mtrl1], Mod(new Dictionary<string, string>()), _ => null));
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-5")]
    public void Vanilla_source_copies_mtrl_from_game_data()
    {
        var bytes = Fixture("gear_top_a.mtrl");
        var r = PartsAccessoryPlan.ResolveMaterial([Mtrl1], null, gp => gp == Mtrl1 ? bytes : null)!;
        Assert.Equal(PartsAccessoryPlan.From.Game, r.From);
        Assert.Equal(Mtrl1, r.GamePath);
        Assert.Equal(bytes, r.Bytes);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-10")]
    public void Traversal_or_rooted_source_entries_never_read()
    {
        var outside = Path.Combine(Path.GetDirectoryName(root)!, "outside.mtrl");
        File.WriteAllBytes(outside, [9]);
        foreach (var bad in new[] { "../outside.mtrl", outside, "/outside.mtrl" })
            Assert.Null(PartsAccessoryPlan.SourceFile(Mod(new Dictionary<string, string> { [Mtrl1] = bad }), Mtrl1));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-22")]
    public void Legacy_source_manifest_resolves()
    {
        Put("def.mtrl", [5]);
        var mod = Mod(new Dictionary<string, string> { [Mtrl1] = "def.mtrl" }, version: 0);
        Assert.Equal(Path.Combine(root, "def.mtrl"), PartsAccessoryPlan.SourceFile(mod, Mtrl1));
    }

    // ── textures ────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-8")]
    public void Texture_shipped_game_or_missing()
    {
        var textures = PartsAccessoryPlan.TexturesOf(Fixture("gear_top_a.mtrl"));
        Assert.Equal(3, textures.Count);
        Put("n.tex", [1]);
        var mod = Mod(new Dictionary<string, string> { [textures[0]] = "n.tex" });
        Assert.NotNull(PartsAccessoryPlan.SourceFile(mod, textures[0]));   // shipped
        Assert.Null(PartsAccessoryPlan.SourceFile(mod, textures[1]));      // the game's, or nowhere
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-27")]
    public void OwnedTexturePath_unique_and_not_game_shipped()
    {
        const string tex = "chara/equipment/e0051/texture/v01_c0201e0051_top_n.tex";
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var first = PartsAccessoryPlan.OwnedTexturePath(tex, "Belt (Robe)", taken, _ => false);
        Assert.StartsWith("chara/equipment/e0051/texture/v01_c0201e0051_top_n" + PartsAccessoryPlan.OwnedMarker, first);
        Assert.EndsWith(".tex", first);

        var second = PartsAccessoryPlan.OwnedTexturePath(tex, "Belt (Robe)", taken, _ => false);
        Assert.NotEqual(first, second);                                   // taken → counter

        var other = PartsAccessoryPlan.OwnedTexturePath(tex, "Belt (Robe) (2)", new HashSet<string>(), _ => false);
        Assert.NotEqual(first, other);                                    // another accessory, another token

        var avoid = PartsAccessoryPlan.OwnedTexturePath(tex, "Belt (Robe)", new HashSet<string>(), gp => gp == first);
        Assert.NotEqual(first, avoid);                                    // the game ships it → counter
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-36")]
    public void Retarget_points_named_textures_and_leaves_others()
    {
        var mtrl = Fixture("gear_top_a.mtrl");
        var textures = PartsAccessoryPlan.TexturesOf(mtrl);
        var map = new Dictionary<string, string> { [textures[0]] = textures[0].Replace(".tex", "_pacc12345678.tex") };
        var rewritten = PartsAccessoryPlan.Retarget(mtrl, map)!;
        var after = PartsAccessoryPlan.TexturesOf(rewritten);
        Assert.Contains(map[textures[0]], after);
        Assert.DoesNotContain(textures[0], after);
        Assert.Contains(textures[1], after);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-36")]
    public void Retarget_null_with_empty_map_copies_unchanged()
    {
        var mtrl = Fixture("gear_top_a.mtrl");
        Assert.Same(mtrl, PartsAccessoryPlan.Retarget(mtrl, new Dictionary<string, string>()));
        Assert.Same(mtrl, PartsAccessoryPlan.Retarget(mtrl, new Dictionary<string, string> { ["chara/x.tex"] = "chara/y.tex" }));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-36")]
    public void Dashdash_texture_is_normalised()
    {
        Assert.Equal("chara/x.tex", PartsAccessoryPlan.Normalize("--chara/x.tex"));
        Assert.Equal("chara/x.tex", PartsAccessoryPlan.Normalize("chara/x.tex"));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-36")]
    public void Unparseable_material_names_nothing_and_is_not_rewritten()
    {
        // Bytes the reader can't parse name no texture, so nothing of the map applies; the writer's post-check then
        // finds no shipped path in them either.
        var junk = new byte[] { 1, 2, 3, 4 };
        Assert.Same(junk, PartsAccessoryPlan.Retarget(junk, new Dictionary<string, string> { ["chara/x.tex"] = "chara/y.tex" }));
        Assert.Empty(PartsAccessoryPlan.TexturesOf(junk));
    }

    // ── races, skeletons ────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-11")]
    public void RaceCodes_from_every_published_path()
    {
        Assert.Equal(["0201", "1801"], PartsAccessoryPlan.RaceCodes(
        [
            ModelGamePath, "chara/equipment/e6255/model/c1801e6255_top.mdl", "chara/equipment/e6255/model/c0201e6255_top.mdl",
        ]));
        Assert.Equal(["0201"], PartsAccessoryPlan.RaceCodes([ModelGamePath]));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-11")]
    public void RaceLine_names_them()
    {
        var r = PartsAccessoryWriter.Result.Refuse("", "") with { ModName = "Belt (Robe)", Races = ["0201", "1801"] };
        var line = Gui.PartsPanel.AccessoryResultLine(r, []);
        Assert.Contains("Belt (Robe)", line);
        Assert.Contains("♀", line);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-12")]
    public void Skeletons_carried_for_this_set_only()
    {
        var est = new[] { new PenumbraPackage.PackEst("Top", 6255, 12), new PenumbraPackage.PackEst("Top", 6000, 4),
                          new PenumbraPackage.PackEst("Top", 6255, 0) };
        var groups = new[] { Group("Fit", ("On", new Dictionary<string, string>(), [new PenumbraPackage.PackEst("Top", 6255, 13)]),
                                          ("Off", new Dictionary<string, string>(), [new PenumbraPackage.PackEst("Top", 6255, 14)])) };
        var mod = Mod(new Dictionary<string, string>(), groups, new Dictionary<string, List<string>> { ["Fit"] = ["On"] }, est: est);

        var skeletons = PartsAccessoryPlan.Skeletons(mod, 6255);
        Assert.Equal([12, 13], skeletons.Select(s => s.Entry));
        Assert.Empty(PartsAccessoryPlan.Skeletons(null, 6255));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-12")]
    public void No_extra_skeleton_warning_for_ex_bone()
    {
        var r = PartsAccessoryWriter.Result.Refuse("", "") with { ModName = "X", ExtraBoneWithoutSkeleton = true };
        Assert.Contains(ProteusLoc.Localize("Parts.Accessory.NoExtraSkeleton", "Some parts follow extra bones"),
                        Gui.PartsPanel.AccessoryResultLine(r, []));
    }

    // ── sidecar ─────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-parts-accessory-1")]
    public void Sidecar_is_one_ungated_piece()
    {
        var sidecar = PartsAccessoryPlan.BuildSidecar("Belt (Robe)", ModelGamePath, ["0201", "1801"], "top",
            [new PartsAccessoryPlan.MaterialCopy("/mt_a.mtrl", Mtrl1, Mtrl1, PartsAccessoryPlan.From.Mod)],
            new Dictionary<string, string> { ["chara/t_pacc1.tex"] = "chara/t_pacc1.tex" }, []);
        var piece = Assert.Single(sidecar.Content!);
        Assert.Equal(2, piece.Models!.Count);
        Assert.True(string.IsNullOrEmpty(piece.Model));
        Assert.Equal(Mtrl1, piece.Materials["/mt_a.mtrl"]);
        Assert.True(string.IsNullOrEmpty(Assert.Single(piece.MaterialOptions!["/mt_a.mtrl"]).Group));   // default data
        Assert.Equal([Mtrl1], piece.MaterialGamePaths!["/mt_a.mtrl"]);
        Assert.Single(piece.TextureOptions!);
        Assert.Null(sidecar.ContentSkeletons);
        Assert.Equal("Proteus", sidecar.Author);
    }
}
