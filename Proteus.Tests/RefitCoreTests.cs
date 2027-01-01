using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NSubstitute;
using Proteus.Services;
using Xunit;
using Redirect = Proteus.Services.PenumbraModMeta.Redirect;

namespace Proteus.Tests;

/// <summary>
/// What a Body size refit IS, shared between the Studio panel and the automatic refit: what its option is called,
/// which group it joins, and when a garment is baked for another race first.
/// </summary>
public class RefitCoreTests
{
    private const string Top = "chara/equipment/e6255/model/c0201e6255_top.mdl";

    [Fact]
    public void An_option_names_the_body_and_every_size_in_slot_order()
    {
        // Golden strings: these are option names already saved into people's mods, which the automatic refit has to
        // find again to switch a refit back on rather than making a second one.
        Assert.Equal("Rue — M", RefitCore.OptionName("Rue", ["M"]));
        Assert.Equal("Rue — M + Default · L", RefitCore.OptionName("Rue", ["M", "Default · L"]));
        Assert.Equal("S + M", RefitCore.LabelFrom(null, ["S", "M"]));
        Assert.Equal("Neolithe — S + M", RefitCore.LabelFrom("Neolithe", ["S", "M"]));
    }

    [Fact]
    public void A_new_size_joins_the_authors_size_group()
    {
        var redirects = new List<Redirect>
        {
            new(Top, "default/top.mdl", ""),                         // the default files: no group
            new(Top, "multi/top.mdl", "Extras / Lace"),              // a multi-select group
            new(Top, "size/m.mdl", "Size / M"),
            new("chara/equipment/e6255/model/c0201e6255_dwn.mdl", "dwn.mdl", "Legs / M"),
        };

        Assert.Equal("Size", RefitCore.SwitchingGroup(redirects, Top, null, ["Size", "Legs"]));
        // A group a refit made is never the author's size group.
        Assert.Null(RefitCore.SwitchingGroup(redirects, Top, ["size"], ["Size", "Legs"]));
        // Only single-choice groups take a size.
        Assert.Null(RefitCore.SwitchingGroup(redirects, Top, null, ["Legs"]));
    }

    private const string Skirt = "chara/equipment/e0041/model/c0201e0041_dwn.mdl";

    [Fact]
    public void A_piece_ticked_in_a_multi_choice_list_gets_its_new_size_in_that_list()
    {
        // Farfalla, as it was: the skirt's model lives in the "Items" list beside the choker and the jacket, and no size
        // group switches it. The new size belongs beside "Skirt", not in a group of its own.
        var redirects = new List<Redirect>
        {
            new(Skirt, @"items\skirt\chara\equipment\e0041\model\c0201e0041_dwn.mdl", "Items / Skirt"),
            new("chara/equipment/e0041/model/c0201e0041_top.mdl", @"items\shirt\top.mdl", "Items / Shirt"),
        };
        const string rel = "items/skirt/chara/equipment/e0041/model/c0201e0041_dwn.mdl";

        Assert.Equal("Items", RefitCore.SwitchingGroup(redirects, Skirt, null, [], rel, ["Items"]));
        // A size group still comes first.
        var sized = redirects.Append(new(Skirt, @"size\m.mdl", "Skirt Size / M")).ToList();
        Assert.Equal("Skirt Size", RefitCore.SwitchingGroup(sized, Skirt, null, ["Skirt Size"], rel, ["Items"]));
        // A list with no room left (Penumbra's 32), or a group a refit made, gets a group of its own.
        Assert.Null(RefitCore.SwitchingGroup(redirects, Skirt, null, [], rel, []));
        Assert.Null(RefitCore.SwitchingGroup(redirects, Skirt, ["Items"], [], rel, ["Items"]));
        // Only the list the drawn file is ticked in: another model of the same path elsewhere says nothing.
        Assert.Null(RefitCore.SwitchingGroup(redirects, Skirt, null, [], "other/skirt.mdl", ["Items"]));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-hand-foot-skin-21")]   // shoes and gloves save through the same SelectionFor
    public void Wearing_a_size_in_a_multi_choice_list_swaps_it_for_the_piece_and_keeps_the_rest()
    {
        const string size = "Neolithe — S";

        Assert.Equal(["Choker", "Jacket", size],
                     RefitCore.SelectionFor(true, size, ["Choker", "Skirt", "Jacket"], cutFrom: "skirt"));
        Assert.Equal([size], RefitCore.SelectionFor(true, size, null, "Skirt"));
        // Picked again: once, not twice.
        Assert.Equal(["Choker", size], RefitCore.SelectionFor(true, size, ["Choker", size], "Skirt"));
        // A single-choice group holds one answer.
        Assert.Equal([size], RefitCore.SelectionFor(false, size, ["M"], "M"));
    }

    [Fact]
    [Trait("Plan", "EDGE-own-model-overwrite-10")]
    public void A_mans_garment_is_baked_for_a_woman_unless_the_author_made_hers()
    {
        const string mans = "chara/equipment/e6255/model/c0101e6255_top.mdl";
        static bool Bodies(ushort code) => code == 201;

        Assert.Equal(201, RefitCore.BakeTarget(mans, 201, Bodies, [], null));

        // The author ships the woman's model: hers stands, nothing is baked over it.
        var hers = new List<Redirect> { new(Top, "top/f.mdl", "Size / M") };
        Assert.Equal(0, RefitCore.BakeTarget(mans, 201, Bodies, hers, null));

        // ...unless that model at her path is one a refit saved — then it is not the author's.
        var record = new BodyRetargetWriter.Record();
        record.Options.Add(new BodyRetargetWriter.Entry { File = "top/f.mdl", GamePath = Top });
        Assert.Equal(201, RefitCore.BakeTarget(mans, 201, Bodies, hers, record));

        // Already the wearer's own race: nothing to bake.
        Assert.Equal(0, RefitCore.BakeTarget(Top, 201, Bodies, [], null));
    }

    // ── naming the "keep shape" pieces a refit let go ───────────────────────────────────────────────────

    /// <summary>A model of two submeshes: 0.0 split into islands 0.0.1 (vertices 0-2) and 0.0.2 (3-5); 0.1 one piece
    /// (6-8).</summary>
    private static ModelParts Pieces()
    {
        static ModelPart Part(int sub, int island, string label, int[] tris) => new()
        {
            Mesh = 0, Submesh = sub, Island = island, Label = label, Material = "/mt_c0201e6255_top_a.mtrl",
            Triangles = tris, Ordinals = Enumerable.Range(0, tris.Length / 3).ToArray(), AttributeMask = 0,
            Min = default, Max = default, Toggleable = true,
        };
        return new ModelParts
        {
            Positions = new float[27],
            Normals = new float[27],
            MeshSpans = [new MeshSpan(0, 0, 9)],
            Parts =
            [
                Part(0, -1, "0.0", [0, 1, 2, 3, 4, 5]),
                Part(0, 0, "0.0.1", [0, 1, 2]),
                Part(0, 1, "0.0.2", [3, 4, 5]),
                Part(1, -1, "0.1", [6, 7, 8]),
            ],
            AttributeNames = [],
            Min = default,
            Max = default,
            ShatteredSubmeshes = new Dictionary<string, int>(),
        };
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-shape-release-9")]
    public void ShapePieces_names_follow_the_pieces()
    {
        var model = Pieces();

        // A ticked row: each of its islands, named by its own label. A submesh with no islands: itself.
        var labels = new HashSet<string> { "0.0", "0.1" };
        var pieces = RefitCore.ShapePieces(model, labels, out var names);
        Assert.Equal(["0.0.1", "0.0.2", "0.1"], names);
        Assert.Equal(new[] { 0, 1, 2 }, pieces[0].Order());
        Assert.Equal(new[] { 3, 4, 5 }, pieces[1].Order());
        Assert.Equal(new[] { 6, 7, 8 }, pieces[2].Order());

        // One island ticked alone.
        RefitCore.ShapePieces(model, new HashSet<string> { "0.0.2" }, out var one);
        Assert.Equal(["0.0.2"], one);

        // The overload without names gives the same pieces.
        Assert.Equal(pieces.Select(p => p.Order().ToArray()), RefitCore.ShapePieces(model, labels).Select(p => p.Order().ToArray()));
    }

    private static BodyRetarget.Report Report(params BodyRetarget.ShapeOutcome[] shapes)
        => new(1, 0, 1, 0, 0, 0f, 0f, 0, false, Shapes: shapes);

    [Fact]
    [Trait("Plan", "AC-keep-shape-release-8")]
    public void KeptPieces_lists_judged_pieces_with_sink_and_release()
    {
        var report = Report(new(true, 0.0064f, true, 0.19f), new(false, 0f, false), new(true, 0.001f, false, 0f));

        var kept = RefitCore.KeptPieces(report, ["2.1.7", "2.1.8", "2.1.3"]);

        Assert.Equal([new RefitCore.KeptPiece("2.1.7", 0.0064f, true, 0.19f), new RefitCore.KeptPiece("2.1.3", 0.001f, false)],
                     kept);
        Assert.Empty(RefitCore.KeptPieces(new BodyRetarget.Report(1, 0, 1, 0, 0, 0f, 0f, 0, false), ["2.1.7"]));
    }

    [Fact]
    [Trait("Plan", "AC-keep-shape-release-7")]
    [Trait("Plan", "EDGE-keep-shape-release-10")]
    public void ReleasedLog_names_every_released_piece_with_its_depth()
    {
        var names = Enumerable.Range(1, 176).Select(i => $"3.1.{i}").ToList();
        var report = Report(names.Select(_ => new BodyRetarget.ShapeOutcome(true, 0.0065f, true)).ToArray());

        string log = RefitCore.ReleasedLog(report, names)!;

        Assert.All(names, n => Assert.Contains($"{n} (6.5 mm)", log));
        Assert.Null(RefitCore.ReleasedLog(Report(new BodyRetarget.ShapeOutcome(true, 0.001f, false)), ["2.1.3"]));
    }

    [Fact]
    [Trait("Plan", "AC-keep-shape-release-5")]
    [Trait("Plan", "EDGE-keep-shape-release-10")]
    public void ReleasedWarning_names_five_and_counts_the_rest()
    {
        var names = Enumerable.Range(1, 8).Select(i => $"3.1.{i}").ToList();
        var shapes = names.Select((_, i) => new BodyRetarget.ShapeOutcome(true, 0.003f + i * 0.001f, true)).ToArray();

        string warning = RefitCore.ReleasedWarning(Report(shapes), names)!;

        Assert.Contains("8 kept piece(s)", warning);
        Assert.Contains("10.0 mm", warning);   // the deepest: 3 mm + 7 x 1 mm
        Assert.Contains("3.1.1, 3.1.2, 3.1.3, 3.1.4, 3.1.5, +3", warning);
        Assert.DoesNotContain("3.1.6", warning);
        Assert.Null(RefitCore.ReleasedWarning(Report(new BodyRetarget.ShapeOutcome(true, 0.001f, false)), ["2.1.3"]));
    }

    [Fact]
    public void The_races_a_body_mod_covers()
    {
        var catalog = new BodySizeCatalog("x", [
            new BodyOption("Chest", "", "M", "m.mdl", "chara/equipment/e0000/model/c0201e0000_top.mdl", "_top"),
            new BodyOption("Chest", "", "M", "v.mdl", "chara/equipment/e0000/model/c1801e0000_top.mdl", "_top"),
        ]);
        Assert.Equal(new HashSet<string> { "0201", "1801" }, RefitCore.RacesOf(catalog));
        Assert.Empty(RefitCore.RacesOf(null));
    }
}

/// <summary>What garments were read as, kept on disk so a garment is read once rather than on every equip.</summary>
public class DetectionCacheTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("proteus-garment-cache").FullName;
    private string File => Path.Combine(dir, "autorefit-garments.json");

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* a test folder, not worth failing over */ }
        GC.SuppressFinalize(this);
    }

    private DetectionCache Open() => new(File, Substitute.For<Dalamud.Plugin.Services.IPluginLog>());

    private static DetectionCache.Entry Read(string rel = "chest/m.mdl")
        => new("Neolithe", rel, BodySizeMatch.Confidence.Likely, false,
               new Dictionary<string, string> { ["_dwn"] = "legs/m.mdl" });

    [Fact]
    public void A_reading_survives_a_restart_with_the_parts_it_reaches()
    {
        string key = DetectionCache.KeyOf([1, 2, 3], "_top", "0201", "Rue", "v1");
        var cache = Open();
        cache.Put(key, Read());
        cache.Flush();

        var back = Open().TryGet(key);
        Assert.NotNull(back);
        Assert.Equal("Neolithe", back!.Dir);
        Assert.Equal(BodySizeMatch.Confidence.Likely, back.Confidence);
        Assert.Equal("legs/m.mdl", back.Others["_dwn"]);
    }

    [Fact]
    [Trait("Plan", "AC-made-on-reading-2")]
    [Trait("Plan", "EDGE-made-on-reading-10")]
    public void A_reading_saved_before_made_on_reading_is_not_reused()
    {
        string key = DetectionCache.KeyOf([1, 2, 3], "_top", "0201", "Rue", "v1");
        Assert.StartsWith("6|", key);
        var cache = Open();
        // Readings of builds before made-on-reading (3) and of its first cut (4, which could keep an Ambiguous pack).
        cache.Put("3|" + key[2..], Read("chest/proteusdress.mdl"));
        cache.Put("4|" + key[2..], Read("chest/proteusdress.mdl"));
        // And of the builds before a chest piece's hem could read the legs size it nearly clears (5).
        cache.Put("5|" + key[2..], Read("chest/proteusdress.mdl"));
        cache.Flush();
        Assert.Null(Open().TryGet(key));
    }

    [Fact]
    public void The_file_is_written_once_a_batch_not_once_a_reading()
    {
        var cache = Open();
        cache.Put("a", Read());
        cache.Put("b", Read());
        Assert.False(System.IO.File.Exists(File), "a reading was written before the batch ended");

        cache.Flush();
        Assert.NotNull(Open().TryGet("b"));
    }

    [Fact]
    public void A_different_garment_body_set_or_preferred_body_is_another_reading()
    {
        string key = DetectionCache.KeyOf([1, 2, 3], "_top", "0201", "Rue", "v1");
        Assert.NotEqual(key, DetectionCache.KeyOf([1, 2, 4], "_top", "0201", "Rue", "v1"));
        Assert.NotEqual(key, DetectionCache.KeyOf([1, 2, 3], "_top", "0201", "Rue", "v2"));
        Assert.NotEqual(key, DetectionCache.KeyOf([1, 2, 3], "_top", "0201", "Neolithe", "v1"));
        Assert.NotEqual(key, DetectionCache.KeyOf([1, 2, 3], "_top", "1801", "Rue", "v1"));
        Assert.Equal(key, DetectionCache.KeyOf([1, 2, 3], "_top", "0201", "RUE", "v1"));
    }

    [Fact]
    public void Switching_another_copy_of_a_body_on_or_a_game_patch_is_another_body_set()
    {
        // Between two copies of one body the switched-on one is the answer, so which are on is part of the reading.
        string on = DetectionCache.BodiesOf("v1", ["Neolithe YAS AIO", "Rue"], "game1");
        Assert.Equal(on, DetectionCache.BodiesOf("v1", ["rue", "neolithe yas aio"], "game1"));
        Assert.NotEqual(on, DetectionCache.BodiesOf("v1", ["Neolithe [ALL IN ONE]", "Rue"], "game1"));
        Assert.NotEqual(on, DetectionCache.BodiesOf("v1", ["Neolithe YAS AIO", "Rue"], "game2"));
        Assert.NotEqual(on, DetectionCache.BodiesOf("v2", ["Neolithe YAS AIO", "Rue"], "game1"));
    }

    [Fact]
    public void Confidence_is_written_by_name_and_an_older_number_still_reads()
    {
        var cache = Open();
        cache.Put("k", Read());
        cache.Flush();
        Assert.Contains("\"Likely\"", System.IO.File.ReadAllText(File));

        System.IO.File.WriteAllText(File, """{"old":{"Dir":"Rue","Rel":"m.mdl","Confidence":3,"FromCloth":false,"Others":{}}}""");
        Assert.Equal(BodySizeMatch.Confidence.Likely, Open().TryGet("old")!.Confidence);
    }

    [Fact]
    public void A_garment_that_could_not_be_read_is_remembered_too()
    {
        // The case that flooded chat and re-read every body on each equip: gloves with no skin in them.
        string key = DetectionCache.KeyOf([9], "_glv", "0201", "Rue", "v1");
        var cache = Open();
        cache.Put(key, new DetectionCache.Entry("", "", BodySizeMatch.Confidence.NoBodyMesh, false, []));
        cache.Flush();
        Assert.Equal(BodySizeMatch.Confidence.NoBodyMesh, Open().TryGet(key)!.Confidence);
    }

    [Fact]
    public void An_unreadable_cache_file_is_started_over()
    {
        System.IO.File.WriteAllText(File, "{ not json");
        var cache = Open();
        Assert.Null(cache.TryGet("anything"));
        cache.Put("k", Read());
        cache.Flush();
        Assert.NotNull(Open().TryGet("k"));
    }
}

/// <summary>The installed body mods, read once and again only when a manifest changes.</summary>
public class BodyModIndexTests : IDisposable
{
    private readonly string modsRoot = Directory.CreateTempSubdirectory("proteus-body-index").FullName;

    public void Dispose()
    {
        try { Directory.Delete(modsRoot, recursive: true); } catch { /* a test folder, not worth failing over */ }
        GC.SuppressFinalize(this);
    }

    private void WriteMod(string dir, string defaultFiles)
    {
        string root = Path.Combine(modsRoot, dir);
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "meta.json"), $$"""
            {
              "FileVersion": 4,
              "Name": "{{dir}}",
              "Author": "somebody",
              "Version": "1.0",
              "DefaultData": { "Files": {{{defaultFiles}}}, "Manipulations": [] },
              "Groups": []
            }
            """);
    }

    private const string Body = "\"chara/equipment/e0000/model/c0201e0000_top.mdl\": \"body/top.mdl\"";

    [Fact]
    public void Only_body_mods_are_listed_by_name()
    {
        WriteMod("rue", Body);
        WriteMod("coat", "\"chara/equipment/e6255/model/c0201e6255_top.mdl\": \"coat.mdl\"");
        var index = new BodyModIndex();

        var bodies = index.Refresh(new Dictionary<string, string> { ["rue"] = "Rue", ["coat"] = "A Coat" }, modsRoot);

        var only = Assert.Single(bodies);
        Assert.Equal("Rue", only.Name);
        Assert.Same(only, index.Find("RUE"));
        Assert.Null(index.Find("coat"));
    }

    [Fact]
    public void A_mod_is_read_again_when_its_manifest_changes_and_forgotten_when_it_goes()
    {
        WriteMod("rue", "\"chara/equipment/e6255/model/c0201e6255_top.mdl\": \"coat.mdl\"");
        var index = new BodyModIndex();
        var mods = new Dictionary<string, string> { ["rue"] = "Rue" };
        Assert.Empty(index.Refresh(mods, modsRoot));

        // Now it ships a body — a different length, so the fingerprint moves whatever the clock does.
        WriteMod("rue", Body + ", \"chara/equipment/e0000/model/c0201e0000_dwn.mdl\": \"body/dwn.mdl\"");
        Assert.Single(index.Refresh(mods, modsRoot));

        Assert.Empty(index.Refresh(new Dictionary<string, string>(), modsRoot));
        Assert.Null(index.Find("rue"));
    }

    [Fact]
    public void The_version_moves_when_a_body_changes_and_not_for_any_other_mod()
    {
        WriteMod("rue", Body);
        WriteMod("coat", "\"chara/equipment/e6255/model/c0201e6255_top.mdl\": \"coat.mdl\"");
        var index = new BodyModIndex();
        var mods = new Dictionary<string, string> { ["rue"] = "Rue", ["coat"] = "A Coat" };
        index.Refresh(mods, modsRoot);
        string first = index.Version;
        Assert.NotEmpty(first);

        // Proteus's own composites rewrite manifests all the time; an outfit's edit must not throw away every reading.
        WriteMod("coat", "\"chara/equipment/e6255/model/c0201e6255_top.mdl\": \"coat/longer/name.mdl\"");
        index.Refresh(mods, modsRoot);
        Assert.Equal(first, index.Version);

        WriteMod("rue", Body + ", \"chara/equipment/e0000/model/c0201e0000_dwn.mdl\": \"body/dwn.mdl\"");
        index.Refresh(mods, modsRoot);
        Assert.NotEqual(first, index.Version);
    }

    [Fact]
    public void A_refresh_hands_over_its_list_and_version_as_one()
    {
        // A refit takes the two together, so a refresh landing mid-refit cannot pair one refresh's bodies with another's
        // version.
        WriteMod("rue", Body);
        var index = new BodyModIndex();
        Assert.Null(index.Current);

        var state = index.RefreshState(new Dictionary<string, string> { ["rue"] = "Rue" }, modsRoot);
        Assert.Same(state, index.Current);
        Assert.Equal(state.Version, index.Version);
        Assert.Same(state.List, index.Snapshot);
        Assert.Equal("Rue", state.Find("RUE")!.Name);
    }

    [Fact]
    public void A_rename_in_Penumbra_is_picked_up_without_a_reread()
    {
        WriteMod("rue", Body);
        var index = new BodyModIndex();
        index.Refresh(new Dictionary<string, string> { ["rue"] = "Rue" }, modsRoot);

        var renamed = index.Refresh(new Dictionary<string, string> { ["rue"] = "Rue+ 2.0" }, modsRoot);
        Assert.Equal("Rue+ 2.0", Assert.Single(renamed).Name);
    }

    private const string MensBoot = "chara/equipment/e0016/model/c0101e0016_sho.mdl";
    private const string WomensBoot = "chara/equipment/e0016/model/c0201e0016_sho.mdl";

    private static BodyRetargetWriter.Entry Saved(string group, string path, bool authors = false)
        => new() { Group = group, Name = "Rue — WC", GamePath = path, File = "a.mdl", InAuthorGroup = authors };

    [Fact]
    [Trait("Plan", "AC-shared-model-womens-sizes-3")]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-11")]
    public void One_group_per_baked_path() // [AC-shared-model-womens-sizes-3] [EDGE-shared-model-womens-sizes-11]
    {
        var up = new RacialModelBake.Route(101, 201, Down: false);
        // Named in another language, or after another option: still the group that holds the path.
        foreach (string name in new[] { "Körper — Stiefel", "Body — Gold" })
        {
            var record = new BodyRetargetWriter.Record { Options = [Saved(name, WomensBoot)] };
            Assert.Equal(name, RefitCore.OwnGroupAt(record, up, MensBoot, ["Size", name]));
            Assert.Null(RefitCore.OwnGroupAt(record, up, MensBoot, ["Size"]));                   // gone from the mod
            Assert.Null(RefitCore.OwnGroupAt(record, new RacialModelBake.Route(101, 301, Down: false), MensBoot, [name]));
        }
        var two = new BodyRetargetWriter.Record
        {
            Options = [Saved("Old", WomensBoot), Saved("New", WomensBoot), Saved("Theirs", WomensBoot, authors: true), Saved("Other", MensBoot)],
        };
        Assert.Equal("New", RefitCore.OwnGroupAt(two, up, MensBoot, ["Old", "New", "Theirs", "Other"]));
        Assert.Equal("Old", RefitCore.OwnGroupAt(two, up, MensBoot, ["Old", "Theirs", "Other"]));
        Assert.Null(RefitCore.OwnGroupAt(null, up, MensBoot, ["Old"]));

        // The author's group first, in both refits: only where a name would be made up is the record asked.
        string where = SourceText.Method(SourceText.Read("Proteus/Services/AutoRefit/AutoRefitWatcher.cs"),
                                         "private (string? Root, string Group, string? CutFrom)? WhereItGoes(");
        int author = where.IndexOf("RefitCore.SwitchingGroup(", StringComparison.Ordinal);
        int ours = where.IndexOf("?? RefitCore.OwnGroupAt(", StringComparison.Ordinal);
        Assert.True(author >= 0 && author < ours, $"{author} {ours}");
        Assert.Contains("=> SwitchingGroup(ctx) ?? RefitCore.OwnGroupAt(record, active?.Route ?? RacialModelBake.Route.None, ctx.GamePath, singleGroups);",
                        SourceText.Read("Proteus/Gui/BodyRetargetPanel.cs"));
    }

    [Fact]
    [Trait("Plan", "AC-shared-model-womens-sizes-3")]
    public void Only_up_baked_saves_look_in_the_record() // [AC-shared-model-womens-sizes-3]
    {
        // A group of ours holds the very path each of these saves at: only the one baked up asks for it.
        const string highlander = "chara/equipment/e0016/model/c0301e0016_sho.mdl";
        var record = new BodyRetargetWriter.Record { Options = [Saved("G", WomensBoot), Saved("M", MensBoot), Saved("H", highlander)] };
        string? At(RacialModelBake.Route route, string worn) => RefitCore.OwnGroupAt(record, route, worn, ["G", "M", "H"]);
        Assert.Equal("G", At(new RacialModelBake.Route(101, 201, Down: false), MensBoot));
        Assert.Null(At(new RacialModelBake.Route(301, 101, Down: false, Lowered: true), highlander));
        Assert.Null(At(new RacialModelBake.Route(301, 101, Down: true), highlander));
        Assert.Null(At(RacialModelBake.Route.None, MensBoot));

        string watcher = SourceText.Read("Proteus/Services/AutoRefit/AutoRefitWatcher.cs");
        Assert.Contains("WhereItGoes(r, g, lead, redirects, item, route)", watcher);
        Assert.Contains("WhereItGoes(r, g, targetMod, redirects, item, route)", watcher);
        Assert.Contains("WhereItGoes(r, g, savedFor, j.Redirects, item, j.Route)",
                        SourceText.Read("Proteus/Services/AutoRefit/AutoRefitWatcher.KeepEnds.cs"));
        Assert.Contains("WhereItGoes(r, g, lead, redirects, item, RacialModelBake.Route.None)",
                        SourceText.Read("Proteus/Services/AutoRefit/AutoRefitWatcher.Accessories.cs"));
        // The hand panel: not for a new mod, and never over a group the user chose.
        Assert.Contains("if (!saveToChosen && !toNewMod && saveToFor != SavePath(ctx)) saveTo = Preselected(ctx);",
                        SourceText.Read("Proteus/Gui/BodyRetargetPanel.cs"));
    }
}
