using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>#142, the edges: raw positions, duplicate names, group types, Penumbra-shaped options, case-variant names,
/// manipulations, Ids from every source, and Undo raising a group a rival now outranks.</summary>
public partial class BodyRetargetWriterTests
{
    private static JsonElement El(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static readonly List<PenumbraModMeta.FileOption> FinalL =
        [new("L", new Dictionary<string, string> { [GamePath] = "x.mdl" })];

    private static string Rival(int prio)
        => $"{{\"Name\":\"Rival\",\"Priority\":{prio},\"Type\":\"Single\",\"Options\":[{{\"Name\":\"o\",\"Files\":{{\"{GamePath}\":\"r.mdl\"}}}}]}}";

    private static string Ours(int prio) => $"{{\"Name\":\"{Group}\",\"Priority\":{prio},\"Type\":\"Single\",\"Options\":[]}}";

    [Theory]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-7")]
    [InlineData(true)]
    [InlineData(false)]
    public void OwnGroupPriority_orders_by_raw_index_with_nameless_groups_counted(bool rivalLater)
    {
        var nameless = El("{\"Type\":\"Single\",\"Priority\":0,\"Options\":[]}");
        var raw = rivalLater ? new List<JsonElement> { nameless, El(Ours(5)), El(Rival(5)) }
                             : [nameless, El(Rival(5)), El(Ours(5))];
        Assert.Equal(rivalLater ? 6 : 5, BodyRetargetWriter.OwnGroupPriority(raw, Group, FinalL));
    }

    private void SetGroup(Action<JsonObject> edit, string name = Group)
    {
        var meta = Meta();
        edit(meta["Groups"]!.AsArray().OfType<JsonObject>().Single(x => (string?)x["Name"] == name));
        WriteMeta(meta);
    }

    private void WriteOwn(params PenumbraModMeta.FileOption[] options)
        => PenumbraModMeta.WriteFileOptionGroup(root, Group, g => BodyRetargetWriter.OwnGroupPriority(g, Group, options), options, 0);

    private static PenumbraModMeta.FileOption Opt(string name, string? rel = null, IReadOnlyList<object>? manips = null)
        => new(name, rel == null ? new Dictionary<string, string>() : new Dictionary<string, string> { [GamePath] = rel }, manips);

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-8")]
    public void Duplicate_option_names_each_keep_their_own_id_in_order()
    {
        WriteOwn(Opt(BodyRetargetWriter.OriginalOption), Opt("S", "a.mdl"), Opt("S", "b.mdl"));
        SetGroup(g =>
        {
            var o = g["Options"]!.AsArray().OfType<JsonObject>().ToList();
            o[1]["Id"] = "aaaaaaaa-0000-4000-8000-000000000001";
            o[2]["Id"] = "aaaaaaaa-0000-4000-8000-000000000002";
        });
        WriteOwn(Opt(BodyRetargetWriter.OriginalOption), Opt("S", "a.mdl"), Opt("S", "b.mdl"));
        var after = GroupNode(Group)["Options"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal("aaaaaaaa-0000-4000-8000-000000000001", (string?)after[1]["Id"]);
        Assert.Equal("aaaaaaaa-0000-4000-8000-000000000002", (string?)after[2]["Id"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-9")]
    public void A_multi_group_of_ours_becomes_single_keeping_its_keys()
    {
        RemakeRun(sizes: ["Neolithe SFW S"]);
        SetGroup(g => { g["Type"] = "Multi"; g["Id"] = "bbbbbbbb-0000-4000-8000-000000000001"; g["Description"] = "kept"; });
        RemakeRun(sizes: ["Neolithe SFW S"]);
        var after = GroupNode(Group);
        Assert.Equal("Single", (string?)after["Type"]);
        Assert.Equal("bbbbbbbb-0000-4000-8000-000000000001", (string?)after["Id"]);
        Assert.Equal("kept", (string?)after["Description"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-10")]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-12")]
    public void Penumbra_shaped_options_get_files_and_manipulations_and_keep_their_id_first()
    {
        RemakeRun(sizes: ["Neolithe SFW S"]);
        SetGroup(g =>
        {
            g["Options"] = new JsonArray(
                new JsonObject { ["Id"] = "cccccccc-0000-4000-8000-000000000001", ["Name"] = BodyRetargetWriter.OriginalOption },
                new JsonObject { ["Id"] = "cccccccc-0000-4000-8000-000000000002", ["Name"] = "Neolithe SFW S" });
        });
        RemakeRun(sizes: ["Neolithe SFW S"]);
        var o = GroupNode(Group)["Options"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal("cccccccc-0000-4000-8000-000000000001", (string?)o[0]["Id"]);
        Assert.Equal("cccccccc-0000-4000-8000-000000000002", (string?)o[1]["Id"]);
        Assert.All(o, x => Assert.Equal("Id", x.First().Key));
        Assert.All(o, x => Assert.True(x.ContainsKey("Files") && x.ContainsKey("Manipulations")));
        Assert.Empty(o[0]["Files"]!.AsObject());
        Assert.NotEmpty(o[1]["Files"]!.AsObject());
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-14")]
    public void A_non_object_option_in_the_author_s_group_refuses_the_save_and_writes_nothing()
    {
        AuthorGroup("Size", GamePath, priority: 4, type: "Single");
        SetGroup(g => g["Options"]!.AsArray().Add("not an option"), "Size");
        var before = File.ReadAllBytes(MetaPath);
        var outcome = BodyRetargetWriter.Save(root, "Size", "Rue S", GamePath, [1], "Rue", "Author", "S");
        Assert.False(outcome.Ok);
        Assert.Equal(before, File.ReadAllBytes(MetaPath));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-16")]
    public void A_case_variant_name_of_our_group_is_saved_in_place_under_the_passed_name()
    {
        AuthorGroup("Items", "other/x.mdl");
        RemakeRun(sizes: ["Neolithe SFW S"]);
        AuthorGroup("After", "other/y.mdl");
        string id = (string)GroupNode(Group)["Id"]!;
        int at = IndexOfGroup(Group);
        SetGroup(g => g["Name"] = Group.ToUpperInvariant());
        RemakeRun(sizes: ["Neolithe SFW S"]);
        Assert.Equal(at, IndexOfGroup(Group));
        Assert.Equal(id, (string?)GroupNode(Group)["Id"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-17")]
    public void Manipulations_round_trip_byte_stable()
    {
        var eqdp = El("{\"Type\":\"Eqdp\",\"Manipulation\":{\"Entry\":3,\"Gender\":\"Female\",\"Race\":\"Midlander\",\"SetId\":6255,\"Slot\":\"Body\"}}");
        object[] manips = [eqdp];
        WriteOwn(Opt(BodyRetargetWriter.OriginalOption), Opt("S", "a.mdl", manips));
        WriteOwn(Opt(BodyRetargetWriter.OriginalOption), Opt("S", "a.mdl", manips));
        var once = File.ReadAllBytes(MetaPath);
        WriteOwn(Opt(BodyRetargetWriter.OriginalOption), Opt("S", "a.mdl", manips));
        Assert.Equal(once, File.ReadAllBytes(MetaPath));
        var written = GroupNode(Group)["Options"]!.AsArray()[1]!["Manipulations"]!.AsArray().Single()!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(eqdp.GetRawText()), written));
    }

    [Fact]
    [Trait("Plan", "AC-gh142-sizeset-meta-stable-6")]
    public void Undo_raises_the_group_when_a_rival_now_outranks_it()
    {
        AuthorGroup("Items", GamePath);
        RemakeRun();
        int p = Prio(Group);
        SetGroup(g => g["Priority"] = p + 5, "Items");
        Assert.True(BodyRetargetWriter.Undo(root, Group, "Neolithe SFW M").Ok);
        Assert.Equal(p + 6, Prio(Group));
        var ours = PenumbraModMeta.TryReadFileOptions(root, Group)!.Single(o => o.Name == "Neolithe SFW L").Files[GamePath];
        Assert.Equal(ours, Served(GamePath, (Group, "Neolithe SFW L"), ("Items", "Author")));
    }

    private IEnumerable<string> AllIds()
    {
        foreach (var g in Groups().OfType<JsonObject>())
        {
            if (g["Id"] is JsonValue gv) yield return gv.ToString();
            foreach (var o in (g["Options"] as JsonArray ?? []).OfType<JsonObject>())
                if (o["Id"] is JsonValue ov) yield return ov.ToString();
        }
    }

    [Theory]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-28")]
    [InlineData("author-option")]
    [InlineData("other-own-group")]
    [InlineData("own-sibling")]
    public void A_duplicate_id_in_our_objects_is_reminted_from_any_source(string source)
    {
        const string Dup = "dddddddd-0000-4000-8000-000000000001";
        const string Other = "Body — other";
        AuthorGroup("Items", "other/x.mdl");
        RemakeRun(sizes: ["Neolithe SFW S", "Neolithe SFW M"]);
        RemakeRun(Other, Legs, "TBSE M");
        SetGroup(g => g["Options"]!.AsArray().OfType<JsonObject>().Single(o => (string?)o["Name"] == "Neolithe SFW S")["Id"] = Dup);
        switch (source)
        {
            case "author-option": SetGroup(g => g["Options"]![0]!["Id"] = Dup, "Items"); break;
            case "other-own-group": SetGroup(g => g["Id"] = Dup, Other); break;
            case "own-sibling":
                SetGroup(g => g["Options"]!.AsArray().OfType<JsonObject>().Single(o => (string?)o["Name"] == "Neolithe SFW M")["Id"] = Dup);
                break;
        }
        RemakeRun(sizes: ["Neolithe SFW S", "Neolithe SFW M"]);
        var ids = AllIds().ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        if (source == "own-sibling")   // the first keeps it
            Assert.Equal(Dup, (string?)GroupNode(Group)["Options"]!.AsArray().OfType<JsonObject>().Single(o => (string?)o["Name"] == "Neolithe SFW S")["Id"]);
        else
            Assert.Contains(Dup, ids);   // the other holder keeps it
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-28")]
    public void Our_option_in_an_author_group_copying_an_author_sibling_s_id_is_reminted()
    {
        const string Dup = "eeeeeeee-0000-4000-8000-000000000001";
        AuthorGroup("Size", GamePath, priority: 4, type: "Single");
        SetGroup(g => g["Options"]![0]!["Id"] = Dup, "Size");
        Assert.True(BodyRetargetWriter.Save(root, "Size", "Rue S", GamePath, [1], "Rue", "Author", "S").Ok);
        SetGroup(g => g["Options"]!.AsArray().OfType<JsonObject>().Single(o => (string?)o["Name"] == "Rue S")["Id"] = Dup, "Size");
        Assert.True(BodyRetargetWriter.Save(root, "Size", "Rue S", GamePath, [2], "Rue", "Author", "S").Ok);
        var o = GroupNode("Size")["Options"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal(Dup, (string?)o.Single(x => (string?)x["Name"] == "Author")["Id"]);
        var ours = o.Single(x => (string?)x["Name"] == "Rue S");
        Assert.True(ValidId(ours));
        Assert.NotEqual(Dup, (string?)ours["Id"]);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-24")]
    public void A_non_string_own_id_is_replaced_in_place_with_a_lower_case_guid()
    {
        RemakeRun(sizes: ["Neolithe SFW S"]);
        SetGroup(g => g["Id"] = 5);
        RemakeRun(sizes: ["Neolithe SFW S"]);
        var g = GroupNode(Group);
        Assert.True(ValidId(g));
        string id = (string)g["Id"]!;
        Assert.Equal(id.ToLowerInvariant(), id);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh142-sizeset-meta-stable-22")]
    public void An_imc_group_of_ours_is_rebuilt_single_keeping_its_id()
    {
        RemakeRun(sizes: ["Neolithe SFW S"]);
        SetGroup(g => { g["Type"] = "Imc"; g["Id"] = "ffffffff-0000-4000-8000-000000000001"; g["Identifier"] = new JsonObject(); });
        RemakeRun(sizes: ["Neolithe SFW S"]);
        var after = GroupNode(Group);
        Assert.Equal("Single", (string?)after["Type"]);
        Assert.False(after.ContainsKey("Identifier"));
        Assert.Equal("ffffffff-0000-4000-8000-000000000001", (string?)after["Id"]);
    }
}
