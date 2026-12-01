using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// #142: a size-set remake keeps its group's Priority, place and Ids, and a same-input re-run leaves meta.json
/// byte-identical. Sizes are saved one at a time, as the size set does.
/// </summary>
public partial class BodyRetargetWriterTests
{
    private const string Legs = "chara/equipment/e6255/model/c0201e6255_dwn.mdl";
    private string MetaPath => Path.Combine(root, PenumbraModMeta.MetaFile);
    private JsonNode Meta() => JsonNode.Parse(File.ReadAllText(MetaPath))!;
    private void WriteMeta(JsonNode meta) => File.WriteAllText(MetaPath, meta.ToJsonString());
    private JsonArray Groups() => Meta()["Groups"]!.AsArray();
    private JsonObject GroupNode(string name) => Groups().OfType<JsonObject>().Single(g => (string?)g["Name"] == name);
    private int Prio(string name) => GroupNode(name)["Priority"]!.GetValue<int>();
    private int IndexOfGroup(string name) => Groups().Select((g, i) => ((string?)g?["Name"], i)).Single(p => p.Item1 == name).i;

    private static bool ValidId(JsonNode? node)
        => node?["Id"] is JsonValue v && v.TryGetValue<string>(out var s) && Guid.TryParseExact(s, "D", out var g) && g != Guid.Empty;

    /// <summary>Sizes saved one at a time into our group, as <c>SizeSetRefit.SizeGroup</c> does: each with
    /// <c>sourceFilesWin</c>, then the group's default put back to what it was ("Original" for a new group).</summary>
    private void RemakeRun(string group = Group, string path = GamePath, params string[] sizes)
    {
        if (sizes.Length == 0) sizes = ["Neolithe SFW S", "Neolithe SFW M", "Neolithe SFW L"];
        string defaultBefore = PenumbraModMeta.SingleDefault(root, group) ?? BodyRetargetWriter.OriginalOption;
        foreach (var s in sizes)
            Assert.True(BodyRetargetWriter.Save(root, group, path, "Neolithe", "SFW M",
                [new BodyRetargetWriter.Refit(s, [1, 2, (byte)s.Length], s)], sourceFilesWin: true).Ok);
        PenumbraModMeta.SetSingleDefault(root, group, defaultBefore);
    }

    private const string NoGroupText = "There is no retarget group in this mod.";

    /// <summary>An author's multi group claiming <paramref name="path"/> at <paramref name="priority"/> (none when null).</summary>
    private void AuthorGroup(string name, string path, int? priority = null, string type = "Multi")
    {
        var meta = Meta();
        var g = new JsonObject { ["Name"] = name, ["Type"] = type };
        if (priority is { } p) g["Priority"] = p;
        g["Options"] = new JsonArray(new JsonObject { ["Name"] = "Author", ["Files"] = new JsonObject { [path] = "author/top.mdl" } });
        (meta["Groups"] ??= new JsonArray()).AsArray().Add(g);
        WriteMeta(meta);
    }

    private string? Served(string path, params (string Group, string Option)[] ticked)
        => PenumbraPrecedence.Winner(root, path, ticked.GroupBy(t => t.Group)
            .ToDictionary(t => t.Key, t => (IReadOnlyCollection<string>)t.Select(x => x.Option).ToList()));

    [Fact]
    [Trait("Plan", "AC-gh142-sizeset-meta-stable-1")]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-15")]
    public void A_remake_keeps_the_own_size_group_s_priority()
    {
        AuthorGroup("Items", GamePath);
        RemakeRun();
        int p = Prio(Group), at = IndexOfGroup(Group);
        for (int run = 0; run < 2; run++)
        {
            RemakeRun();
            Assert.Equal(p, Prio(Group));
            Assert.Equal(at, IndexOfGroup(Group));
            var ours = PenumbraModMeta.TryReadFileOptions(root, Group)!.Single(o => o.Name == "Neolithe SFW L").Files[GamePath];
            Assert.Equal(ours, Served(GamePath, (Group, "Neolithe SFW L"), ("Items", "Author")));
        }
    }

    [Fact]
    [Trait("Plan", "AC-gh142-sizeset-meta-stable-2")]
    [Trait("Plan", "AC-gh142-sizeset-meta-stable-9")]
    public void Saving_into_an_own_group_keeps_group_and_option_ids_and_fields()
    {
        RemakeRun(sizes: ["Neolithe SFW S"]);
        var meta = Meta();
        var g = meta["Groups"]!.AsArray().OfType<JsonObject>().Single(x => (string?)x["Name"] == Group);
        g["Id"] = "11111111-1111-1111-1111-111111111111";
        g["Description"] = "the author's words";
        g["Image"] = "pic.png";
        var s = g["Options"]!.AsArray().OfType<JsonObject>().Single(o => (string?)o["Name"] == "Neolithe SFW S");
        s["Id"] = "22222222-2222-2222-2222-222222222222";
        s["Description"] = "small";
        s["FileSwaps"] = new JsonObject { ["a/b.tex"] = "c/d.tex" };
        WriteMeta(meta);

        RemakeRun(sizes: ["Neolithe SFW S", "Neolithe SFW M"]);

        var after = GroupNode(Group);
        Assert.Equal("11111111-1111-1111-1111-111111111111", (string?)after["Id"]);
        Assert.Equal("the author's words", (string?)after["Description"]);
        Assert.Equal("pic.png", (string?)after["Image"]);
        var options = after["Options"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal([BodyRetargetWriter.OriginalOption, "Neolithe SFW S", "Neolithe SFW M"], options.Select(o => (string?)o["Name"]));
        Assert.Equal("22222222-2222-2222-2222-222222222222", (string?)options[1]["Id"]);
        Assert.Equal("small", (string?)options[1]["Description"]);
        Assert.Equal("c/d.tex", (string?)options[1]["FileSwaps"]!["a/b.tex"]);
        Assert.All(options, o => Assert.True(ValidId(o)));   // minted for the new size and "Original"
    }

    [Fact]
    [Trait("Plan", "AC-gh142-sizeset-meta-stable-3")]
    [Trait("Plan", "AC-gh142-sizeset-meta-stable-9")]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-26")]
    public void A_same_input_remake_leaves_meta_json_byte_identical()
    {
        AuthorGroup("Items", GamePath);
        RemakeRun();
        var once = File.ReadAllBytes(MetaPath);
        RemakeRun();
        Assert.Equal(once, File.ReadAllBytes(MetaPath));
        Assert.True(ValidId(GroupNode(Group)));
        Assert.False(GroupNode("Items").ContainsKey("Id"));   // never the author's
    }

    [Fact]
    [Trait("Plan", "AC-gh142-sizeset-meta-stable-3")]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-18")]
    public void A_remake_on_a_penumbra_shaped_manifest_is_stable_from_the_second_run()
    {
        AuthorGroup("Items", GamePath);
        RemakeRun();
        var meta = Meta();
        var g = meta["Groups"]!.AsArray().OfType<JsonObject>().Single(x => (string?)x["Name"] == Group);
        g["Priority"] = 62;
        g.Remove("DefaultSettings");
        g.Remove("Description");
        g.Remove("Image");
        g.Remove("Page");
        var ids = new Dictionary<string, string>();
        foreach (var o in g["Options"]!.AsArray().OfType<JsonObject>())
            ids[(string)o["Name"]!] = (string)o["Id"]!;
        WriteMeta(meta);

        RemakeRun();
        var once = File.ReadAllBytes(MetaPath);
        RemakeRun();
        Assert.Equal(once, File.ReadAllBytes(MetaPath));
        Assert.Equal(62, Prio(Group));
        foreach (var o in GroupNode(Group)["Options"]!.AsArray().OfType<JsonObject>())
            Assert.Equal(ids[(string)o["Name"]!], (string?)o["Id"]);
    }

    [Fact]
    [Trait("Plan", "AC-gh142-sizeset-meta-stable-4")]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-11")]
    public void Undo_keeps_priority_and_the_remaining_ids()
    {
        AuthorGroup("Items", GamePath);
        RemakeRun();
        int p = Prio(Group);
        var ids = GroupNode(Group)["Options"]!.AsArray().OfType<JsonObject>().ToDictionary(o => (string)o["Name"]!, o => (string)o["Id"]!);

        Assert.True(BodyRetargetWriter.Undo(root, Group, "Neolithe SFW M").Ok);

        Assert.Equal(p, Prio(Group));
        var left = GroupNode(Group)["Options"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.DoesNotContain(left, o => (string?)o["Name"] == "Neolithe SFW M");
        Assert.All(left, o => Assert.Equal(ids[(string)o["Name"]!], (string?)o["Id"]));
    }

    [Fact]
    [Trait("Plan", "AC-gh142-sizeset-meta-stable-6")]
    public void A_size_group_that_now_loses_a_path_is_raised_above_every_group()
    {
        AuthorGroup("Items", GamePath);
        RemakeRun();
        int p = Prio(Group);
        var meta = Meta();
        meta["Groups"]!.AsArray().OfType<JsonObject>().Single(x => (string?)x["Name"] == "Items")["Priority"] = p + 5;
        WriteMeta(meta);

        RemakeRun(sizes: ["Neolithe SFW L"]);

        Assert.Equal(p + 6, Prio(Group));
        var ours = PenumbraModMeta.TryReadFileOptions(root, Group)!.Single(o => o.Name == "Neolithe SFW L").Files[GamePath];
        Assert.Equal(ours, Served(GamePath, (Group, "Neolithe SFW L"), ("Items", "Author")));
    }

    [Fact]
    [Trait("Plan", "AC-gh142-sizeset-meta-stable-7")]
    public void Two_own_groups_on_different_paths_never_leapfrog()
    {
        const string Mens = "Men's body";
        RemakeRun();
        RemakeRun(Mens, Legs, "TBSE M");
        int women = Prio(Group), men = Prio(Mens);
        for (int round = 0; round < 3; round++)
        {
            RemakeRun(sizes: ["Neolithe SFW M"]);
            RemakeRun(Mens, Legs, "TBSE M");
            Assert.Equal(women, Prio(Group));
            Assert.Equal(men, Prio(Mens));
        }
    }

    [Fact]
    [Trait("Plan", "AC-gh142-sizeset-meta-stable-8")]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-19")]
    public void A_nameless_group_before_ours_never_moves_it()
    {
        var meta = Meta();
        (meta["Groups"] ??= new JsonArray()).AsArray().Add(new JsonObject { ["Type"] = "Single", ["Options"] = new JsonArray() });
        WriteMeta(meta);
        AuthorGroup("Items", GamePath);
        RemakeRun();
        Assert.Equal(2, IndexOfGroup(Group));
        RemakeRun();
        var once = File.ReadAllBytes(MetaPath);
        RemakeRun();
        Assert.Equal(once, File.ReadAllBytes(MetaPath));
        Assert.True(BodyRetargetWriter.Undo(root, Group, "Neolithe SFW S").Ok);
        Assert.Equal(2, IndexOfGroup(Group));
    }

    [Fact]
    [Trait("Plan", "AC-gh142-sizeset-meta-stable-5")]
    [Trait("Plan", "AC-gh142-sizeset-meta-stable-9")]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-25")]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-13")]
    public void A_size_saved_again_into_the_author_s_group_keeps_its_id_and_only_ours_get_ids()
    {
        AuthorGroup("Size", GamePath, priority: 4, type: "Single");
        Assert.True(BodyRetargetWriter.Save(root, "Size", "Rue S", GamePath, [1], "Rue", "Author", "S").Ok);
        var meta = Meta();
        var o = meta["Groups"]!.AsArray().OfType<JsonObject>().Single(x => (string?)x["Name"] == "Size")["Options"]!.AsArray()
                    .OfType<JsonObject>().Single(x => (string?)x["Name"] == "Rue S");
        Assert.True(ValidId(o));
        o["Id"] = "33333333-3333-3333-3333-333333333333";
        o["Description"] = "ours";
        WriteMeta(meta);
        var authorBefore = GroupNode("Size")["Options"]!.AsArray().OfType<JsonObject>().Single(x => (string?)x["Name"] == "Author").ToJsonString();

        Assert.True(BodyRetargetWriter.Save(root, "Size", "Rue S", GamePath, [2], "Rue", "Author", "S").Ok);
        var once = File.ReadAllBytes(MetaPath);
        Assert.True(BodyRetargetWriter.Save(root, "Size", "Rue S", GamePath, [2], "Rue", "Author", "S").Ok);

        var group = GroupNode("Size");
        var ours = group["Options"]!.AsArray().OfType<JsonObject>().Single(x => (string?)x["Name"] == "Rue S");
        Assert.Equal("33333333-3333-3333-3333-333333333333", (string?)ours["Id"]);
        Assert.Equal("ours", (string?)ours["Description"]);
        Assert.Equal(authorBefore, group["Options"]!.AsArray().OfType<JsonObject>().Single(x => (string?)x["Name"] == "Author").ToJsonString());
        Assert.False(group.ContainsKey("Id"));
        Assert.Equal(4, group["Priority"]!.GetValue<int>());
        Assert.Equal(once, File.ReadAllBytes(MetaPath));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-20")]
    public void An_unreadable_manifest_refuses_save_and_undo_and_changes_nothing()
    {
        RemakeRun();
        File.WriteAllText(MetaPath, "{not json");
        var save = BodyRetargetWriter.Save(root, Group, "Neolithe SFW XL", GamePath, [9], "Neolithe", "SFW M", "SFW XL");
        var undo = BodyRetargetWriter.Undo(root, Group, "Neolithe SFW S");
        Assert.False(save.Ok);
        Assert.False(undo.Ok);
        // Refused as unreadable — never "no retarget group" (the old Undo's answer).
        const string unreadable = "could not be read, so it was not changed";
        Assert.Contains(unreadable, save.Message);
        Assert.Contains(unreadable, undo.Message);
        Assert.DoesNotContain(NoGroupText, undo.Message);
        Assert.Equal("{not json", File.ReadAllText(MetaPath));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-20")]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-27")]
    public void A_held_manifest_refuses_and_a_briefly_held_one_keeps_the_priority()
    {
        AuthorGroup("Items", GamePath);
        RemakeRun();
        int p = Prio(Group);
        var before = File.ReadAllBytes(MetaPath);
        using (new FileStream(MetaPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var save = BodyRetargetWriter.Save(root, Group, "Neolithe SFW XL", GamePath, [9], "Neolithe", "SFW M", "SFW XL");
            var undo = BodyRetargetWriter.Undo(root, Group, "Neolithe SFW S");
            Assert.False(save.Ok);
            Assert.False(undo.Ok);
            // Refused as in use on the FIRST read — never "no retarget group" (the old Undo's answer).
            const string inUse = "is in use by another program";
            Assert.Contains(inUse, save.Message);
            Assert.Contains(inUse, undo.Message);
            Assert.DoesNotContain(NoGroupText, undo.Message);
        }
        Assert.Equal(before, File.ReadAllBytes(MetaPath));

        var hold = new FileStream(MetaPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = System.Threading.Tasks.Task.Delay(150).ContinueWith(_ => hold.Dispose());
        Assert.True(BodyRetargetWriter.Save(root, Group, "Neolithe SFW XL", GamePath, [9], "Neolithe", "SFW M", "SFW XL").Ok);
        release.Wait();
        Assert.Equal(p, Prio(Group));
        Assert.Equal(5, GroupNode(Group)["Options"]!.AsArray().Count);   // Original + S, M, L + XL
    }

    [Theory]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-2")]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-3")]
    [InlineData(true)]
    [InlineData(false)]
    public void OwnGroupPriority_on_a_tie_follows_penumbras_later_group_rule(bool rivalLater)
    {
        var final = new List<PenumbraModMeta.FileOption> { new("L", new Dictionary<string, string> { [GamePath] = "x.mdl" }) };
        JsonElement G(string name, int prio) => JsonDocument.Parse(
            $"{{\"Name\":\"{name}\",\"Priority\":{prio},\"Type\":\"Single\",\"Options\":[{{\"Name\":\"o\",\"Files\":{{\"{GamePath}\":\"r.mdl\"}}}}]}}").RootElement.Clone();
        var raw = rivalLater ? new List<JsonElement> { G(Group, 5), G("Rival", 5) } : [G("Rival", 5), G(Group, 5)];
        Assert.Equal(rivalLater ? 6 : 5, BodyRetargetWriter.OwnGroupPriority(raw, Group, final));
    }

    [Theory]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-4")]
    [InlineData("")]
    [InlineData(",\"Priority\":0")]
    [InlineData(",\"Priority\":-3")]
    [InlineData(",\"Priority\":1.5")]
    [InlineData(",\"Priority\":\"high\"")]
    public void OwnGroupPriority_raises_a_missing_or_unusable_priority(string priority)
    {
        var final = new List<PenumbraModMeta.FileOption> { new("L", new Dictionary<string, string> { [GamePath] = "x.mdl" }) };
        var raw = new List<JsonElement>
        {
            JsonDocument.Parse($"{{\"Name\":\"{Group}\",\"Type\":\"Single\"{priority}}}").RootElement.Clone(),
            JsonDocument.Parse("{\"Name\":\"Other\",\"Priority\":7,\"Type\":\"Single\"}").RootElement.Clone(),
        };
        Assert.Equal(8, BodyRetargetWriter.OwnGroupPriority(raw, Group, final));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-1")]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-6")]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-21")]
    public void OwnGroupPriority_counts_only_real_claims()
    {
        var final = new List<PenumbraModMeta.FileOption> { new("L", new Dictionary<string, string> { [GamePath] = "x.mdl" }) };
        JsonElement E(string json) => JsonDocument.Parse(json).RootElement.Clone();
        var ours = E($"{{\"Name\":\"{Group}\",\"Priority\":5,\"Type\":\"Single\",\"Options\":[{{\"Name\":\"L\",\"FileSwaps\":{{\"chara\\\\swap.tex\":\"s.tex\"}}}}]}}");
        // An unrelated group far above: kept.
        Assert.Equal(5, BodyRetargetWriter.OwnGroupPriority([ours, E("{\"Name\":\"U\",\"Priority\":90,\"Type\":\"Single\",\"Options\":[{\"Name\":\"o\",\"Files\":{\"other/path.mdl\":\"a\"}}]}")], Group, final));
        // An Imc group never counts.
        Assert.Equal(5, BodyRetargetWriter.OwnGroupPriority([ours, E($"{{\"Name\":\"I\",\"Priority\":90,\"Type\":\"Imc\",\"Options\":[{{\"Name\":\"o\",\"Files\":{{\"{GamePath}\":\"a\"}}}}]}}")], Group, final));
        // A swap, a combining container, or our own kept swap path (other case, other slash) counts.
        Assert.Equal(91, BodyRetargetWriter.OwnGroupPriority([ours, E($"{{\"Name\":\"S\",\"Priority\":90,\"Type\":\"Single\",\"Options\":[{{\"Name\":\"o\",\"FileSwaps\":{{\"{GamePath}\":\"a\"}}}}]}}")], Group, final));
        Assert.Equal(91, BodyRetargetWriter.OwnGroupPriority([ours, E($"{{\"Name\":\"C\",\"Priority\":90,\"Type\":\"Combining\",\"Containers\":[{{\"Files\":{{\"{GamePath}\":\"a\"}}}}]}}")], Group, final));
        Assert.Equal(91, BodyRetargetWriter.OwnGroupPriority([ours, E("{\"Name\":\"W\",\"Priority\":90,\"Type\":\"Single\",\"Options\":[{\"Name\":\"o\",\"Files\":{\"CHARA/SWAP.tex\":\"a\"}}]}")], Group, final));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-5")]
    public void A_new_group_is_put_above_every_group_as_before()
    {
        AuthorGroup("A", "other/a.mdl", 4);
        AuthorGroup("B", "other/b.mdl", 7);
        RemakeRun(sizes: ["Neolithe SFW L"]);
        Assert.Equal(8, Prio(Group));
        Assert.True(ValidId(GroupNode(Group)));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-22")]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-28")]
    public void A_combining_group_is_rebuilt_keeping_identity_and_duplicate_ids_are_reminted()
    {
        RemakeRun(sizes: ["Neolithe SFW S"]);
        var meta = Meta();
        var g = meta["Groups"]!.AsArray().OfType<JsonObject>().Single(x => (string?)x["Name"] == Group);
        g["Type"] = "Combining";
        g["Containers"] = new JsonArray(new JsonObject { ["Files"] = new JsonObject() });
        g["Id"] = "44444444-4444-4444-4444-444444444444";
        var s = g["Options"]!.AsArray().OfType<JsonObject>().Single(o => (string?)o["Name"] == "Neolithe SFW S");
        s["Id"] = "55555555-5555-5555-5555-555555555555";
        // An author's group holding the same Id as our "Original": ours must be re-minted.
        var orig = g["Options"]!.AsArray().OfType<JsonObject>().Single(o => (string?)o["Name"] == BodyRetargetWriter.OriginalOption);
        orig["Id"] = "66666666-6666-6666-6666-666666666666";
        (meta["Groups"] ??= new JsonArray()).AsArray().Add(new JsonObject { ["Name"] = "Author", ["Id"] = "66666666-6666-6666-6666-666666666666", ["Type"] = "Single", ["Options"] = new JsonArray() });
        WriteMeta(meta);

        RemakeRun(sizes: ["Neolithe SFW S"]);

        var after = GroupNode(Group);
        Assert.Equal("Single", (string?)after["Type"]);
        Assert.False(after.ContainsKey("Containers"));
        Assert.Equal("44444444-4444-4444-4444-444444444444", (string?)after["Id"]);
        var options = after["Options"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal("55555555-5555-5555-5555-555555555555", (string?)options.Single(o => (string?)o["Name"] == "Neolithe SFW S")["Id"]);
        var newOrig = options.Single(o => (string?)o["Name"] == BodyRetargetWriter.OriginalOption);
        Assert.True(ValidId(newOrig));
        Assert.NotEqual("66666666-6666-6666-6666-666666666666", (string?)newOrig["Id"]);
        Assert.Equal("66666666-6666-6666-6666-666666666666", (string?)GroupNode("Author")["Id"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-23")]
    public void Two_own_groups_on_one_path_last_saved_wins()
    {
        const string Other = "Body — other";
        RemakeRun(sizes: ["Neolithe SFW S"]);
        RemakeRun(Other, GamePath, "Neolithe SFW S");
        Assert.True(Prio(Other) > Prio(Group));
        RemakeRun(sizes: ["Neolithe SFW S"]);
        Assert.True(Prio(Group) > Prio(Other));
        int p = Prio(Group);
        RemakeRun(sizes: ["Neolithe SFW S"]);
        Assert.Equal(p, Prio(Group));
    }

    [Theory]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-24")]
    [InlineData("{8a3a9e5e-1111-4222-8333-944444444444}")]
    [InlineData("8a3a9e5e111142228333944444444444")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("not a guid")]
    public void An_unusable_own_id_is_replaced(string id)
    {
        RemakeRun(sizes: ["Neolithe SFW S"]);
        var meta = Meta();
        meta["Groups"]!.AsArray().OfType<JsonObject>().Single(x => (string?)x["Name"] == Group)["Id"] = id;
        WriteMeta(meta);
        RemakeRun(sizes: ["Neolithe SFW S"]);
        Assert.True(ValidId(GroupNode(Group)));
        Assert.NotEqual(id, (string?)GroupNode(Group)["Id"]);
    }
}
