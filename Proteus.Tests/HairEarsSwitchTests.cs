using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Proteus.Gui;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.EarsFixtures;
using static Proteus.Tests.HairPortFixtures;
using Mod = Proteus.Tests.HairPortFixtures.Mod;

namespace Proteus.Tests;

/// <summary>
/// A Miqo'te race ported both with and without ears: one eared model, and an option group of the mod that hides them
/// (<see cref="HairEarsSwitch"/>) — made, kept, and left without effect without touching anything of the author's or the user's.
/// </summary>
public class HairEarsSwitchTests
{
    private const string Tag = "atrx_proteus_ears_c0801h0130";
    private const int Other = 131;
    private static readonly string OtherSource = HairPortPlan.HairPath(201, Other), OtherTarget = HairPortPlan.HairPath(Miqo, Other);
    private static readonly string OtherTag = HairEarsSwitch.Attribute(Miqo, Other);

    private static void Edit(Mod mod, Action<JsonNode> edit) => CrossSexFixtures.EditMeta(mod, edit);
    private static JsonArray Groups(Mod mod) => JsonNode.Parse(mod.Manifest)!["Groups"]!.AsArray();
    private static JsonNode Switch(Mod mod) => Groups(mod).Single(g => Entries(g!).Any())!;

    private static IEnumerable<(string Option, string Attribute, bool On)> Entries(JsonNode g)
        => from o in g["Options"]!.AsArray()
           from m in o!["Manipulations"]?.AsArray() ?? []
           where (string?)m!["Type"] == "Atr" && ((string?)m["Manipulation"]!["Attribute"])!.StartsWith("atrx_proteus_ears_")
           select ((string)o["Name"]!, (string)m["Manipulation"]!["Attribute"]!, (bool)m["Manipulation"]!["Entry"]!);

    private static (string, string, bool)[] Pair(string tag = Tag, string on = "On", string off = "Off") => [(on, tag, true), (off, tag, false)];

    private static void AppendGroup(Mod mod, string name)
        => Edit(mod, n => n["Groups"]!.AsArray().Add(JsonNode.Parse(Group(name, "Single", ("A", []), ("B", [])))));

    private static HairPortPanel.State[] States(Mod mod, string? source = null)
        => [.. Rows(mod, TwoStyles(), source).Where(r => r.Race == Miqo).Select(r => r.State)];

    private static readonly HairPortPanel.State[] BothPorted = [HairPortPanel.State.Ported, HairPortPanel.State.Ported];
    private static readonly HairPortPanel.State[] EarsOnly = [HairPortPanel.State.PortedOtherEars, HairPortPanel.State.Ported];

    /// <summary>What is drawn of a model: each part's material and triangle count, those an attribute hides left out — as
    /// Penumbra does it: an attribute no entry names is drawn, one named false is not.</summary>
    private static List<(string, uint)> Drawn(byte[] mdl, IReadOnlyDictionary<string, bool>? entries = null)
    {
        var src = SecondSkinWriter.Parse(mdl);
        uint hidden = 0;
        for (int i = 0; i < src.AttrNames.Length; i++)
            if (entries?.TryGetValue(src.AttrNames[i], out bool on) == true && !on) hidden |= 1u << i;
        var drawn = new List<(string, uint)>();
        for (int m = 0; m < src.MeshCount; m++)
        {
            int mo = src.MeshStart + m * 36;
            for (int s = 0; s < BitConverter.ToUInt16(mdl, mo + 12); s++)
            {
                int at = src.SubmeshStart + (BitConverter.ToUInt16(mdl, mo + 10) + s) * 16;
                if ((BitConverter.ToUInt32(mdl, at + 8) & hidden) == 0)
                    drawn.Add((src.MatNames[BitConverter.ToUInt16(mdl, mo + 8)], BitConverter.ToUInt32(mdl, at + 4)));
            }
        }
        return drawn;
    }

    private static Dictionary<string, bool> Selected(Mod mod, string option)
        => Entries(Switch(mod)).Where(e => e.Option == option).ToDictionary(e => e.Attribute, e => e.On);

    /// <summary>The game with hairstyle 131 too, its Miqo'te one eared.</summary>
    private static Func<string, byte[]?> TwoStyles()
    {
        var files = GameFiles();
        foreach (var path in files.Keys.Where(k => HairPortPlan.Parse(k) != null).ToList())
        {
            ushort race = HairPortPlan.Parse(path)!.Value.Race;
            files[HairPortPlan.HairPath(race, Other)] = HairModelOf(race, Other);
            files[HairMaterialPath.GamePath(race, Other, $"/mt_c{race:D4}h{Other:D4}_hir_a.mtrl")!] = [1, 2, 3];
        }
        const string name = "/mt_c0801h0131_hir_a.mtrl";
        files[OtherTarget] = SyntheticModel.BuildSurface([],
            [Sphere(name, Head + Offset(Miqo), 0.1f, [("j_kao", 1f)], minY: -0.2f),
             Sphere(name, Head + Offset(Miqo) + new Vector3(0.07f, 0.08f, 0f), 0.02f, [("j_mimi_l", 1f)], rings: 8, segments: 12)]);
        files[HairMaterialPath.GamePath(Miqo, Other, name)!] = Material();
        return Game(files);
    }

    /// <summary>A mod with hairstyles 130 and 131 in the one option.</summary>
    private static Mod TwoStyleMod()
    {
        var mod = HairMod();
        mod.Put("other.mdl", HairModelOf(201, Other));
        Edit(mod, n => CrossSexFixtures.Option(n, "Long")["Files"]![OtherSource] = "other.mdl");
        return mod;
    }

    private static HairPortWriter.Outcome Remove(Mod mod, string? source = null) => HairPortPanel.RemoveByHand(mod.Root, source ?? Source);

    private static HairPortWriter.Outcome Remake(Mod mod, float radius = 0.103f)
    {
        mod.Put("long.mdl", HairModelOf(201, Id, radius));
        var saved = HairPortWriter.Save(mod.Root, Auto(mod).Writes, auto: true);
        Assert.True(saved.Ok, saved.Message);
        return saved;
    }

    private static void EditRecord(Mod mod, Action<JsonObject> edit)
    {
        var path = Path.Combine(mod.Root, "Proteus", "hairport.json");
        var node = JsonNode.Parse(File.ReadAllText(path))!;
        foreach (var port in node["Ports"]!.AsArray()) edit(port!.AsObject());
        File.WriteAllText(path, node.ToJsonString());
    }

    // ── making it ───────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-hair-ears-toggle-1")]
    [Trait("Plan", "EDGE-hair-ears-toggle-22")]
    public void Both_lines_make_one_eared_port_and_a_switch()
    {
        using var mod = HairMod();
        var saved = Press(mod, HairLines.Both);
        Assert.Equal(HairEars.Version, Assert.Single(HairPortRecord.Read(mod.Root).Ports).Ears);
        Assert.Equal(["Cut", "Miqo'te ears"], Groups(mod).Select(g => (string)g!["Name"]!));
        var group = Groups(mod)[1]!;
        Assert.Equal(("Single", 0), ((string)group["Type"]!, (int)group["DefaultSettings"]!));
        Assert.Equal(Pair(), Entries(group));
        Assert.All(group["Options"]!.AsArray(), o =>
        {
            Assert.Empty(o!["Files"]!.AsObject());
            var m = Assert.Single(o["Manipulations"]!.AsArray())!["Manipulation"]!.AsObject();
            Assert.Equal(["Slot", "Attribute", "Entry"], m.Select(p => p.Key));
            Assert.Equal("Hair", (string)m["Slot"]!);
        });
        Assert.Equal(BothPorted, States(mod));
        Assert.Equal(("Miqo'te ears", 801, true, false), (saved.Switch!.Group, saved.Switch.Added.Single(), saved.Switch.Written, saved.Switch.MayBeOff));
    }

    [Theory]
    [Trait("Plan", "AC-hair-ears-toggle-2")]
    [InlineData(true)]
    [InlineData(false)]
    public void The_other_line_is_added(bool earsFirst)
    {
        using var mod = HairMod();
        Press(mod, earsFirst ? HairLines.Ears : HairLines.Plain);
        var port = mod.Get(Entry(mod).File);
        var saved = Press(mod, earsFirst ? HairLines.Plain : HairLines.Ears);
        Assert.Equal(BothPorted, States(mod));
        Assert.Equal(Pair(), Entries(Switch(mod)));
        Assert.Equal(earsFirst ? 0 : 1, saved.Count);
        Assert.True(saved.Changed);
        if (earsFirst) Assert.Equal(port, mod.Get(Entry(mod).File));
    }

    [Fact]
    [Trait("Plan", "AC-hair-ears-toggle-3")]
    public void Off_hides_the_ears_and_nothing_else()
    {
        using var mod = HairMod();
        var plain = Drawn(Plan(mod, ears: false).Writes.Single().Model);
        Press(mod, HairLines.Both);
        var model = mod.Get(Entry(mod).File);
        Assert.Equal(plain, Drawn(model, Selected(mod, "Off")));
        Assert.Equal(Drawn(model), Drawn(model, Selected(mod, "On")));
        Assert.True(Drawn(model).Count > plain.Count);
    }

    [Theory]
    [Trait("Plan", "AC-hair-ears-toggle-4")]
    [InlineData(HairLines.Plain)]
    [InlineData(HairLines.Ears)]
    public void One_line_alone_adds_no_group(object line)
    {
        using var mod = HairMod();
        // The ports go into the author's options; the groups and options themselves are as they were.
        string Shape() => string.Join("\n", Groups(mod).Select(g => g!["Name"] + ": " + string.Join(", ",
            g["Options"]!.AsArray().Select(o => $"{o!["Name"]} {o["Manipulations"]?.ToJsonString()}"))));
        string shape = Shape();
        var saved = Press(mod, (HairLines)line);
        Assert.Null(saved.Switch);
        Assert.Equal(shape, Shape());
        // The eared model is the untagged one but for the tag.
        var model = mod.Get(Entry(mod).File);
        var untagged = ModelAttributeWriter.ClearAttribute(model, Tag);
        Assert.Equal(Drawn(untagged), Drawn(model));
        Assert.Equal((HairLines)line == HairLines.Ears, !untagged.SequenceEqual(model));
        Assert.Equal(ModelMaterialWriterTests.Drawn(untagged), ModelMaterialWriterTests.Drawn(model));
        // And again, when it has to be remade.
        mod.Put("long.mdl", HairModelOf(201, Id, 0.103f));
        Assert.Null(Press(mod, (HairLines)line).Switch);
        Assert.Null(HairEarsSwitch.GroupOf(mod.Owners));
        Assert.Equal((HairLines)line, HairEarsSwitch.LinesOf(mod.Owners, HairPortRecord.Read(mod.Root), Source, Target));
    }

    [Fact]
    [Trait("Plan", "AC-hair-ears-toggle-5")]
    [Trait("Plan", "EDGE-hair-ears-toggle-13")]
    public void One_switch_covers_every_option_and_hairstyle_and_loses_only_its_own()
    {
        using var mod = TwoStyleMod();
        mod.Put("short.mdl", HairModelOf(201, Id, 0.104f));
        Edit(mod, n => n["Groups"]![0]!["Options"]!.AsArray().Add(JsonNode.Parse(
            $"{{\"Name\":\"Short\",\"Files\":{{\"{Source}\":\"short.mdl\"}},\"FileSwaps\":{{}},\"Manipulations\":[]}}")));
        Assert.Equal(2, Press(mod, HairLines.Both, TwoStyles()).Count);
        var second = Press(mod, HairLines.Both, TwoStyles(), OtherSource);
        Assert.Equal(2, Groups(mod).Count);
        Assert.Equal([("On", Tag, true), ("On", OtherTag, true), ("Off", Tag, false), ("Off", OtherTag, false)], Entries(Switch(mod)));
        // One the mod had already: the user may have set it to Off.
        Assert.True(second.Switch!.MayBeOff);
        var (line, _, _) = HairPortPanel.ResultOf(Ask(mod, HairLines.Both), second, false);
        Assert.EndsWith(Strings.HairPort.EarsSwitchOff, line);

        Assert.True(Remove(mod).Ok);
        Assert.Equal(Pair(OtherTag), Entries(Switch(mod)));
        Assert.Equal(BothPorted, States(mod, OtherSource));
    }

    [Fact]
    [Trait("Plan", "AC-hair-ears-toggle-5")]
    [Trait("Plan", "EDGE-hair-ears-toggle-13")]
    public void Hairstyles_and_races_never_share_a_switch_entry()
    {
        var names = new HashSet<string>();
        foreach (ushort race in new ushort[] { 701, 801 })
            for (int id = 0; id <= 9999; id++)
            {
                string name = HairEarsSwitch.Attribute(race, id);
                Assert.True(names.Add(name) && name.Length <= 30 && name.StartsWith("atrx_") && name != HairEarsSwitch.Neutral, name);
            }

        // Both Miqo'te races of one hairstyle, and one of them gone.
        using var mod = HairMod();
        string man = HairPortPlan.HairPath(701, Id);
        var record = new HairPortRecord { Ports = [Eared(Target), Eared(man)] };
        var none = HairEarsSwitch.Look(mod.Owners, new HairPortRecord());
        Assert.Equal([701, 801], HairEarsSwitch.Sync(mod.Root, record, none, [Target, man])!.Added.Select(r => (int)r));
        Assert.Equal(4, Entries(Switch(mod)).Count());
        var before = HairEarsSwitch.Look(mod.Owners, record);
        record.Ports.RemoveAt(1);
        Assert.True(HairEarsSwitch.Sync(mod.Root, record, before, [])!.Written);
        Assert.Equal(Pair(), Entries(Switch(mod)));
    }

    private static HairPortRecord.Entry Eared(string target)
        => new() { SourceGamePath = Source, TargetGamePath = target, File = "Hair Ports/x.mdl", Ears = HairEars.Version };

    [Fact]
    [Trait("Plan", "EDGE-hair-ears-toggle-1")]
    public void An_authors_group_of_the_same_name_is_left_alone()
    {
        using var mod = HairMod();
        AppendGroup(mod, "miqo'te EARS");
        string theirs = Groups(mod)[1]!.ToJsonString();
        Press(mod, HairLines.Both);
        Assert.Equal("Miqo'te ears 2", (string)Groups(mod)[2]!["Name"]!);
        Assert.Equal(theirs, Groups(mod)[1]!.ToJsonString());
        Assert.True(Remove(mod).Ok);
        Assert.Equal(3, Groups(mod).Count);
        Assert.Equal(theirs, Groups(mod)[1]!.ToJsonString());
    }

    // ── taking it out ───────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-hair-ears-toggle-6")]
    public void Remove_ports_leaves_the_switch_without_effect_and_nothing_else()
    {
        using var mod = HairMod(["Long", "Short"]);
        AppendGroup(mod, "Colour");
        var groups = Groups(mod).Select(g => g!.ToJsonString()).ToList();
        var files = Tree(mod);
        files.Remove("meta.json");
        Press(mod, HairLines.Both);
        var removed = Remove(mod);
        Assert.True(removed is { Ok: true, Message: "" });
        // Never deleted: Penumbra can't reload a mod whose saved settings name a group that is gone.
        Assert.Equal(groups, Groups(mod).SkipLast(1).Select(g => g!.ToJsonString()));
        Assert.Equal(Pair(HairEarsSwitch.Neutral), Entries(Groups(mod)[^1]!));
        var after = Tree(mod);
        after.Remove("meta.json");
        Assert.Equal(files, after);

        // Ported again, the same group switches them, and its saved choice may still be Off.
        var again = Press(mod, HairLines.Both);
        Assert.True(again.Switch is { Written: true, MayBeOff: true, Error: null });
        Assert.Equal(groups.Count + 1, Groups(mod).Count);
        Assert.Equal(Pair(), Entries(Groups(mod)[^1]!));
    }

    [Fact]
    [Trait("Plan", "AC-hair-ears-toggle-6")]
    [Trait("Plan", "EDGE-hair-ears-toggle-2")]
    public void A_switch_with_groups_after_it_stays_neutral_and_is_reused()
    {
        using var mod = TwoStyleMod();
        Press(mod, HairLines.Both, TwoStyles());
        Press(mod, HairLines.Both, TwoStyles(), OtherSource);
        AppendGroup(mod, "Later");
        Assert.True(HairPortWriter.Undo(mod.Root, _ => true, decline: false).Ok);
        Assert.Equal(["Cut", "Miqo'te ears", "Later"], Groups(mod).Select(g => (string)g!["Name"]!));
        Assert.Equal(Pair(HairEarsSwitch.Neutral), Entries(Switch(mod)));

        // Ears alone: no switch comes back, and the plain line is still on offer.
        Assert.Null(Press(mod, HairLines.Ears).Switch);
        Assert.Equal(EarsOnly, States(mod));
        var plan = Ask(mod, HairLines.Plain);
        var saved = HairPortPanel.SaveByHand(mod.Root, plan, null);
        Assert.Equal(3, Groups(mod).Count);
        Assert.Equal(Pair(), Entries(Switch(mod)));
        Assert.EndsWith(Strings.HairPort.EarsSwitchOff, HairPortPanel.ResultOf(plan, saved, false).Text);
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-ears-toggle-24")]
    [InlineData("file")]
    [InlineData("swap")]
    [InlineData("manipulation")]
    [InlineData("option")]
    [InlineData("no On")]
    public void What_the_user_added_to_the_switch_survives_removal(string what)
    {
        using var mod = TwoStyleMod();
        mod.Put("mine.tex", [7]);
        Press(mod, HairLines.Both, TwoStyles());
        Press(mod, HairLines.Both, TwoStyles(), OtherSource);
        Edit(mod, n =>
        {
            var options = n["Groups"]![1]!["Options"]!.AsArray();
            if (what == "no On") options.RemoveAt(0);
            var o = options[^1]!;
            if (what is "file" or "no On") o["Files"]!["chara/x.tex"] = "mine.tex";
            if (what == "swap") o["FileSwaps"]!["chara/x.tex"] = "chara/y.tex";
            if (what == "manipulation") o["Manipulations"]!.AsArray().Add(JsonNode.Parse(
                """{"Type":"Atr","Manipulation":{"Slot":"Hair","Attribute":"atrx_mine","Entry":false}}"""));
            if (what == "option") options.Add(JsonNode.Parse("""{"Name":"Third","Files":{},"FileSwaps":{},"Manipulations":[]}"""));
        });
        Assert.True(HairPortWriter.Undo(mod.Root, _ => true, decline: false).Ok);
        var group = Switch(mod);
        Assert.Equal(what == "no On" ? [("Off", HairEarsSwitch.Neutral, false)] : Pair(HairEarsSwitch.Neutral), Entries(group));
        string left = group.ToJsonString();
        Assert.Contains(what switch { "file" or "no On" => "mine.tex", "swap" => "chara/y.tex", "manipulation" => "atrx_mine", _ => "Third" }, left);
        Assert.Equal(what switch { "option" => 3, "no On" => 1, _ => 2 }, group["Options"]!.AsArray().Count);
    }

    // ── what the user does to it ────────────────────────────────────────────

    [Theory]
    [Trait("Plan", "EDGE-hair-ears-toggle-3")]
    [Trait("Plan", "AC-hair-ears-toggle-3")]
    [InlineData(false)]
    [InlineData(true)]
    public void A_renamed_switch_is_recognised_and_keeps_the_users_changes(bool omitted)
    {
        using var mod = TwoStyleMod();
        Press(mod, HairLines.Both, TwoStyles());
        Edit(mod, n =>
        {
            var g = n["Groups"]![1]!.AsObject();
            g["Name"] = "Kitty";
            g["Description"] = "mine";
            g["Options"]![0]!["Name"] = "Yes";
            g["Options"]![1]!["Name"] = "No";
            if (omitted) { g.Remove("Priority"); g.Remove("DefaultSettings"); } else { g["Priority"] = 7; g["DefaultSettings"] = 1; }
        });
        Assert.Equal(BothPorted, States(mod));
        Assert.Equal("Kitty", Press(mod, HairLines.Both, TwoStyles(), OtherSource).Switch!.Group);
        var group = Switch(mod);
        Assert.Equal(("Kitty", "mine", omitted ? 0 : 7, omitted ? 0 : 1),
                     ((string)group["Name"]!, (string)group["Description"]!, (int)group["Priority"]!, (int)group["DefaultSettings"]!));
        Assert.Equal([("Yes", Tag, true), ("Yes", OtherTag, true), ("No", Tag, false), ("No", OtherTag, false)], Entries(group));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-ears-toggle-4")]
    public void A_deleted_switch_is_offered_again_and_restored()
    {
        using var mod = HairMod();
        Press(mod, HairLines.Both);
        Edit(mod, n => n["Groups"]!.AsArray().RemoveAt(1));
        Assert.Equal(EarsOnly, States(mod));
        Assert.True(HairPortPanel.CanTick(Rows(mod).Single(r => r.Race == Miqo && !r.Ears)));
        // By itself it never comes back.
        Assert.Null(Remake(mod).Switch);
        Assert.Single(Groups(mod));
        var saved = Press(mod, HairLines.Plain);
        Assert.Equal((0, true, false), (saved.Count, saved.Switch!.Written, saved.Switch.MayBeOff));
        Assert.Equal(BothPorted, States(mod));
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-ears-toggle-5")]
    [InlineData("On")]
    [InlineData("Off")]
    public void A_deleted_option_is_offered_and_appended_again(string deleted)
    {
        using var mod = HairMod();
        Press(mod, HairLines.Both);
        Edit(mod, n => n["Groups"]![1]!["Options"]!.AsArray().RemoveAt(deleted == "On" ? 0 : 1));
        string left = Groups(mod)[1]!.ToJsonString();
        Assert.Null(Remake(mod).Switch);
        Assert.Equal(left, Groups(mod)[1]!.ToJsonString());

        Assert.Equal(EarsOnly, States(mod));
        var plan = Ask(mod, HairLines.Plain);
        var saved = HairPortPanel.SaveByHand(mod.Root, plan, null);
        Assert.Equal((0, true), (saved.Count, saved.Changed));
        Assert.Equal(Pair().Order(), Entries(Switch(mod)).Order());
        Assert.Equal(deleted, (string)Switch(mod)["Options"]![1]!["Name"]!);
        Assert.Equal(deleted == "On" ? 1 : 0, (int)Switch(mod)["DefaultSettings"]!);
        Assert.EndsWith(Strings.HairPort.EarsSwitchOff, HairPortPanel.ResultOf(plan, saved, false).Text);
        Assert.Equal(BothPorted, States(mod));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-ears-toggle-20")]
    public void Two_groups_of_the_switchs_name_are_never_touched()
    {
        using var mod = TwoStyleMod();
        Press(mod, HairLines.Both, TwoStyles());
        AppendGroup(mod, "Miqo'te ears");
        LeftAlone(mod);

        // Left alone with its entries in, it switches the first hairstyle again once that is ported: no failure.
        var saved = Press(mod, HairLines.Both, TwoStyles());
        Assert.True(saved.Switch is { Written: false, MayBeOff: true, Error: null, Added: [801] });
        Assert.Equal(HairLines.Both, HairEarsSwitch.LinesOf(mod.Owners, HairPortRecord.Read(mod.Root), Source, Target));
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-ears-toggle-25")]
    [InlineData("Multi")]
    [InlineData("Imc")]
    public void A_switch_turned_into_another_type_is_left_alone(string type)
    {
        using var mod = TwoStyleMod();
        Press(mod, HairLines.Both, TwoStyles());
        Edit(mod, n => n["Groups"]![1]!["Type"] = type);
        LeftAlone(mod);
        // Asked for again, its entries are all there and it still is no switch: said, too.
        Port(mod, ears: true);
        string groups = Groups(mod)[1]!.ToJsonString();
        Assert.Contains("left alone", Press(mod, HairLines.Plain).Switch!.Error);
        Assert.Equal(groups, Groups(mod)[1]!.ToJsonString());
    }

    /// <summary>Neither adding a hairstyle nor taking the ports out writes the groups; the ports go through, and it is said.</summary>
    private static void LeftAlone(Mod mod)
    {
        string groups = string.Join("\n", Groups(mod).Skip(1).Select(g => g!.ToJsonString()));
        var saved = Press(mod, HairLines.Both, TwoStyles(), OtherSource);
        Assert.Equal((1, false), (saved.Count, saved.Switch!.Written));
        Assert.Contains("left alone", saved.Switch.Error);
        var removed = HairPortWriter.Undo(mod.Root, _ => true, decline: false);
        Assert.True(removed.Ok);
        Assert.Contains("left alone", removed.Message);
        Assert.Contains("may still hide the ears", removed.Message);
        Assert.Equal(groups, string.Join("\n", Groups(mod).Skip(1).Select(g => g!.ToJsonString())));
    }

    // ── what happens to the ports ───────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-hair-ears-toggle-7")]
    public void An_automatic_remake_keeps_the_switch_and_never_adds_one()
    {
        using var mod = HairMod();
        Port(mod, ears: true);
        Assert.Null(Remake(mod, 0.102f).Switch);
        Assert.Single(Groups(mod));

        Press(mod, HairLines.Plain);
        string group = Groups(mod)[1]!.ToJsonString();
        Remake(mod);
        mod.Put("mid.mdl", HairModelOf(201, Id, 0.104f));
        Edit(mod, n => n["Groups"]![0]!["Options"]!.AsArray().Add(JsonNode.Parse(
            $"{{\"Name\":\"Mid\",\"Files\":{{\"{Source}\":\"mid.mdl\"}},\"FileSwaps\":{{}},\"Manipulations\":[]}}")));
        Assert.True(HairPortWriter.Save(mod.Root, Auto(mod).Writes, auto: true).Ok);
        Assert.Equal(group, Groups(mod)[1]!.ToJsonString());
        foreach (string option in new[] { "Long", "Mid" })
            Assert.True(Drawn(mod.Get(Entry(mod, option).File), Selected(mod, "Off")).Count < Drawn(mod.Get(Entry(mod, option).File)).Count);
        Assert.Equal(BothPorted, States(mod));
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-ears-toggle-6")]
    [Trait("Plan", "EDGE-hair-ears-toggle-7")]
    [InlineData(false)]
    [InlineData(true)]
    public void An_untagged_eared_port_is_remade_once(bool dropped)
    {
        using var mod = HairMod();
        Press(mod, HairLines.Both);
        // Version 1, as the builds before wrote it — or the field dropped by one older still.
        EditRecord(mod, p => { if (dropped) p.Remove("Ears"); else p["Ears"] = 1; });
        Assert.Equal([HairPortPanel.State.Stale, HairPortPanel.State.Stale], States(mod));
        Assert.Single(Auto(mod).Writes);
        Assert.True(HairPortWriter.Save(mod.Root, Auto(mod).Writes, auto: true).Ok);
        Assert.Equal(HairEars.Version, Entry(mod).Ears);
        Assert.Empty(Auto(mod).Writes);
        Assert.Equal(BothPorted, States(mod));
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-ears-toggle-7")]
    [InlineData(false)]
    [InlineData(true)]
    public void Entries_an_older_build_left_behind_give_no_switch(bool replaced)
    {
        using var mod = HairMod();
        Press(mod, HairLines.Both);
        // An older build took the ports out, or put plain ones in their place, and knew nothing of the group.
        string group = Groups(mod)[1]!.ToJsonString();
        if (replaced) Port(mod, ears: false); else Remove(mod);
        Edit(mod, n => n["Groups"]![1] = JsonNode.Parse(group));
        if (replaced) Assert.Equal(HairLines.Plain, HairEarsSwitch.LinesOf(mod.Owners, HairPortRecord.Read(mod.Root), Source, Target));
        Port(mod, ears: true);
        Assert.Equal(EarsOnly, States(mod));
        Assert.Equal(Pair(HairEarsSwitch.Neutral), Entries(Switch(mod)));
    }

    /// <summary>A file held only while the race's lines are read: refused, or the plain line would replace the ears.</summary>
    [Theory]
    [Trait("Plan", "EDGE-hair-ears-toggle-18")]
    [InlineData("Proteus/hairport.json")]
    [InlineData("meta.json")]
    public void A_file_held_for_the_first_read_only_replaces_nothing(string file)
    {
        using var mod = HairMod();
        Press(mod, HairLines.Ears);
        HairPortBuilder.Plan plan;
        using (var held = new FileStream(Path.Combine(mod.Root, file), FileMode.Open, FileAccess.Read, FileShare.None))
            plan = HairPortPanel.PlanByHand(mod.Root, Source, new Released(held) { [Miqo] = HairLines.Plain }, Pbd(), Game(), default, null);
        Assert.True(plan.Unreadable);
        Assert.Empty(plan.Writes);
        Assert.True(plan.Refused.ContainsKey(Miqo));
        Assert.Equal(EarsOnly, States(mod));
    }

    /// <summary>Ticks that let go of a file as soon as they are looked at.</summary>
    private sealed class Released(FileStream held) : Dictionary<ushort, HairLines>, IReadOnlyDictionary<ushort, HairLines>,
                                                     IEnumerable<KeyValuePair<ushort, HairLines>>
    {
        IEnumerator<KeyValuePair<ushort, HairLines>> IEnumerable<KeyValuePair<ushort, HairLines>>.GetEnumerator()
        {
            held.Dispose();
            return base.GetEnumerator();
        }

        IEnumerable<ushort> IReadOnlyDictionary<ushort, HairLines>.Keys
        {
            get
            {
                held.Dispose();
                return base.Keys;
            }
        }
    }

    [Fact]
    [Trait("Plan", "AC-hair-ears-toggle-8")]
    [Trait("Plan", "EDGE-hair-ears-toggle-7")]
    public void Entries_left_behind_that_work_again_are_said()
    {
        using var mod = HairMod();
        Press(mod, HairLines.Both);
        string group = Groups(mod)[1]!.ToJsonString();
        Remove(mod);
        Edit(mod, n => n["Groups"]![1] = JsonNode.Parse(group));
        var plan = Ask(mod, HairLines.Both);
        var saved = HairPortPanel.SaveByHand(mod.Root, plan, null);
        Assert.True(saved.Switch is { Written: false, MayBeOff: true, Error: null, Added: [801] });
        Assert.Equal(BothPorted, States(mod));
        string text = HairPortPanel.ResultOf(plan, saved, false).Text;
        Assert.Contains("Miqo'te ears", text);
        Assert.EndsWith(Strings.HairPort.EarsSwitchOff, text);
    }

    /// <summary>The ports' record is gone, the tagged model still worn: its switch works, so another hairstyle's port leaves it.</summary>
    [Fact]
    [Trait("Plan", "EDGE-hair-ears-toggle-7")]
    public void A_switch_whose_port_is_no_longer_recorded_is_kept()
    {
        using var mod = TwoStyleMod();
        Press(mod, HairLines.Both, TwoStyles());
        File.Delete(Path.Combine(mod.Root, "Proteus", "hairport.json"));
        Press(mod, HairLines.Ears, TwoStyles(), OtherSource);
        Assert.Equal(Pair(), Entries(Switch(mod)));
        Press(mod, HairLines.Plain, TwoStyles(), OtherSource);
        Assert.Equal([("On", Tag, true), ("On", OtherTag, true), ("Off", Tag, false), ("Off", OtherTag, false)], Entries(Switch(mod)));
        Remove(mod, OtherSource);
        Assert.Equal(Pair(), Entries(Switch(mod)));
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-ears-toggle-8")]
    [InlineData(true)]
    [InlineData(false)]
    public void An_edited_port_gets_the_switch_only_when_no_model_is_written(bool eared)
    {
        using var mod = HairMod();
        Port(mod, eared);
        string file = Entry(mod).File;
        mod.Put($"Proteus/{MeshVolumeService.BackupSubdir}/{file}", mod.Get(file));
        var port = mod.Get(file);
        var plan = Ask(mod, HairLines.Both);
        Assert.Equal(!eared, plan.Refused.ContainsKey(Miqo));
        string before = mod.Manifest;
        var saved = HairPortPanel.SaveByHand(mod.Root, plan, null);
        Assert.Equal(port, mod.Get(file));
        Assert.Equal(eared, saved.Changed);
        if (!eared) Assert.Equal(before, mod.Manifest);
        else Assert.Equal(BothPorted, States(mod));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-ears-toggle-23")]
    public void An_untagged_edited_port_is_refused_untouched()
    {
        using var mod = HairMod();
        Port(mod, ears: true);
        EditRecord(mod, p => p["Ears"] = 1);
        string file = Entry(mod).File;
        mod.Put($"Proteus/{MeshVolumeService.BackupSubdir}/{file}", mod.Get(file));
        var before = Tree(mod);
        var plan = Ask(mod, HairLines.Both);
        Assert.Contains("brush", plan.Refused[Miqo]);
        Assert.False(HairPortPanel.SaveByHand(mod.Root, plan, null).Changed);
        Assert.Equal(before, Tree(mod));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-ears-toggle-11")]
    public void A_source_that_gained_ears_drops_its_switch()
    {
        using var mod = HairMod();
        Press(mod, HairLines.Both);
        mod.Put("long.mdl", EaredSource(201));
        Press(mod, HairPortPanel.DefaultTicks(Rows(mod))[Miqo]);
        Assert.Equal(0, Entry(mod).Ears);
        Assert.Equal(Pair(HairEarsSwitch.Neutral), Entries(Switch(mod)));
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-ears-toggle-15")]
    [InlineData(true)]
    [InlineData(false)]
    public void Replacing_another_hairstyles_port_keeps_or_drops_the_switch(bool eared)
    {
        // The Au Ra woman's hairstyle 130 in the same option.
        string other = HairPortPlan.HairPath(1401, Id);
        using var mod = HairMod();
        mod.Put("aura.mdl", HairModelOf(1401, Id));
        Edit(mod, n => CrossSexFixtures.Option(n, "Long")["Files"]![other] = "aura.mdl");
        Press(mod, HairLines.Both);
        Press(mod, eared ? HairLines.Ears : HairLines.Plain, source: other);
        Assert.Equal(other, Entry(mod).SourceGamePath);
        Assert.Equal(Pair(eared ? Tag : HairEarsSwitch.Neutral), Entries(Switch(mod)));
        Assert.Equal(eared ? HairLines.Both : HairLines.Plain, HairEarsSwitch.LinesOf(mod.Owners, HairPortRecord.Read(mod.Root), other, Target));
    }

    // ── what goes wrong ─────────────────────────────────────────────────────

    [Theory]
    [Trait("Plan", "EDGE-hair-ears-toggle-9")]
    [InlineData(false)]
    [InlineData(true)]
    public void A_switch_that_cannot_be_written_keeps_the_ports_and_says_so(bool removing)
    {
        using var mod = HairMod();
        if (removing) Press(mod, HairLines.Both);
        HairEarsSwitch.BeforeWrite = () => throw new IOException("held open");
        try
        {
            if (removing)
            {
                var removed = Remove(mod);
                Assert.True(removed.Ok);
                Assert.Contains("held open", removed.Message);
                Assert.Empty(HairPortRecord.Read(mod.Root).Ports);
                return;
            }
            var plan = Ask(mod, HairLines.Both);
            var saved = HairPortPanel.SaveByHand(mod.Root, plan, null);
            Assert.Equal((true, 1, "held open"), (saved.Ok, saved.Count, saved.Switch!.Error));
            var (text, failed, warn) = HairPortPanel.ResultOf(plan, saved, false);
            Assert.Contains("held open", text);
            Assert.Equal((false, true), (failed, warn));
        }
        finally { HairEarsSwitch.BeforeWrite = null; }
        Assert.Equal(EarsOnly, States(mod));
        Press(mod, HairLines.Plain);
        Assert.Equal(BothPorted, States(mod));
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-ears-toggle-10")]
    [InlineData(false)]
    [InlineData(true)]
    public void A_failed_save_leaves_the_switch_as_it_was(bool had)
    {
        using var mod = HairMod();
        if (had)
        {
            Press(mod, HairLines.Both);
            mod.Put("long.mdl", HairModelOf(201, Id, 0.103f));
        }
        string groups = Groups(mod).ToJsonString();
        var plan = Ask(mod, HairLines.Both);
        HairPortWriter.BeforeMerge = _ => throw new IOException("boom");
        try { Assert.False(HairPortPanel.SaveByHand(mod.Root, plan, null).Ok); }
        finally { HairPortWriter.BeforeMerge = null; }
        Assert.Equal(groups, Groups(mod).ToJsonString());
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-ears-toggle-14")]
    [InlineData("unreadable")]
    [InlineData("attributes")]
    public void Ears_that_cannot_be_added_refuse_both_lines(string what)
    {
        using var mod = HairMod();
        var files = GameFiles();
        if (what == "unreadable") files.Remove(Mask);
        else
            mod.Put("long.mdl", SyntheticModel.BuildSurface([.. Enumerable.Range(0, 32).Select(i => $"atr_x{i}")],
                Sphere("/mt_c0201h0130_hir_a.mtrl", Head, 0.1f, [("j_kao", 1f)], minY: -0.2f)));
        string before = mod.Manifest;
        var plan = Ask(mod, HairLines.Both, Game(files));
        Assert.True(plan.Refused.ContainsKey(Miqo));
        Assert.Empty(plan.Switches!);
        Assert.False(HairPortPanel.SaveByHand(mod.Root, plan, null).Changed);
        Assert.Equal(before, mod.Manifest);
    }

    [Theory]
    [Trait("Plan", "EDGE-hair-ears-toggle-18")]
    [InlineData("v3")]
    [InlineData("manifest")]
    [InlineData("record")]
    public void An_unreadable_mod_gets_no_switch(string what)
    {
        using var mod = HairMod();
        Port(mod, ears: true);
        if (what == "v3") Edit(mod, n => n["FileVersion"] = 3);
        if (what == "manifest") mod.Put("meta.json", "{ no"u8.ToArray());
        if (what == "record") mod.Put("Proteus/hairport.json", "{ no"u8.ToArray());
        var before = Tree(mod);
        Assert.True(Ask(mod, HairLines.Both).Refused.ContainsKey(Miqo));
        var saved = HairPortWriter.Save(mod.Root, [], auto: false, [Target]);
        Assert.False(saved.Ok || saved.Changed);
        Assert.Equal(before, Tree(mod));
    }
}
