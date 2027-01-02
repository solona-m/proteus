using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Proteus.Gui;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.EarsFixtures;
using static Proteus.Tests.HairPortFixtures;
using Mod = Proteus.Tests.HairPortFixtures.Mod;

namespace Proteus.Tests;

/// <summary>
/// "Miqo'te with ears": a port that gets the ears of the game's own hairstyle of the same number — taken
/// (<see cref="HairEars"/>), built (<see cref="HairPortBuilder.Build"/>), written into the mod and taken out again.
/// </summary>
public class HairEarsTests
{
    private static void Edit(Mod mod, Action<JsonNode> edit) => CrossSexFixtures.EditMeta(mod, edit);
    private static JsonObject FilesOf(JsonNode meta, string option) => CrossSexFixtures.Option(meta, option)["Files"]!.AsObject();

    private static void EditRecord(Mod mod, Action<JsonObject> edit)
    {
        var path = Path.Combine(mod.Root, "Proteus", "hairport.json");
        var node = JsonNode.Parse(File.ReadAllText(path))!;
        foreach (var port in node["Ports"]!.AsArray()) edit(port!.AsObject());
        File.WriteAllText(path, node.ToJsonString());
    }

    // ── taking and adding ───────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-miqote-ears-2")]
    [Trait("Plan", "EDGE-miqote-ears-9")]
    public void The_port_is_the_hair_plus_the_games_ears_in_place()
    {
        using var mod = HairMod();
        var plain = Plan(mod, ears: false).Writes.Single().Model;
        var write = Plan(mod, ears: true).Writes.Single();
        Assert.Equal(HairEars.Version, write.Ears);
        Assert.Equal(0, EarlessHair.DrawnFur(plain));
        Assert.True(GameFur > 0);
        Assert.Equal(GameFur, EarlessHair.DrawnFur(write.Model));

        // The hair first, as it was; then one mesh, the ears where the game has them, on the ears' own material.
        var src = SecondSkinWriter.Parse(write.Model);
        int hairMeshes = SecondSkinWriter.Parse(plain).MeshCount;
        Assert.Equal(hairMeshes + 1, src.MeshCount);
        Assert.Equal(EarsMaterialName, src.MatNames[^1]);
        var ears = HatCompatSolve.ReadLod0Meshes(write.Model)[^1].Positions;
        var game = HatCompatSolve.ReadLod0Meshes(GameHair())[^1].Positions;
        Assert.All(ears, p => Assert.Contains(p, game));
        Assert.Equal(HatCompatSolve.ReadLod0Meshes(plain).SelectMany(m => m.Positions),
                     HatCompatSolve.ReadLod0Meshes(write.Model).Take(hairMeshes).SelectMany(m => m.Positions));

        // On the ear bone still; the bone only that hairstyle's skeleton has is the head's now.
        Assert.Contains("j_mimi_l", src.BoneNames);
        Assert.DoesNotContain("j_ex_h0130_ke_a", src.BoneNames);
        Assert.All(ModelMeshAppendWriterTests.Skinning(write.Model, hairMeshes), v => { Assert.Contains("j_mimi_l", v); Assert.Contains("j_kao", v); });
    }

    [Fact]
    [Trait("Plan", "AC-miqote-ears-3")]
    [Trait("Plan", "EDGE-miqote-ears-10")]
    public void Ears_use_their_own_copy_of_the_games_material_and_textures()
    {
        // The mod redirects the game's material and both textures: its own atlas, which would garble the ears.
        using var mod = HairMod(defaults: new Dictionary<string, string> { [Norm] = "n.tex", [Mask] = "m.tex", [GameMaterial] = "m.mtrl" });
        mod.Put("n.tex", [1]); mod.Put("m.tex", [2]); mod.Put("m.mtrl", [3]);
        Port(mod, ears: true);
        var owner = mod.Owner("Cut", "Long");
        byte[] Served(string path) => mod.Get(HairPortPlan.FileFor(owner, path)!);
        Assert.Equal(new byte[] { 10, 11, 12 }, Served(EarsNorm));
        Assert.Equal(new byte[] { 20, 21, 22 }, Served(EarsMask));
        Assert.Equal([EarsNorm, EarsMask, Common], ShaderUpgradePlan.TexturePaths(Served(EarsMaterial))!);
        // Nothing of another race's, or the game's own names, published by the port.
        Assert.Equal(EarsFiles.Append(Source).Append(Target).Order(), owner.Files.Keys.Order());
        Assert.Equal(EarsFiles.Order(), Entry(mod).Materials.Keys.Order());
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-1")]
    public void No_ears_in_the_game_is_refused()
    {
        using var mod = HairMod();
        var files = GameFiles();
        files[Target] = HairModel(Miqo);
        var plan = Plan(mod, ears: true, Game(files));
        Assert.Contains("no ears", plan.Refused[Miqo]);
        Assert.Empty(plan.Writes);
        // A few strands on an ear bone are none either.
        files[Target] = EaredHairModel(Miqo);
        Assert.False(HairEars.GameHas(Miqo, Id, Game(files)));
        Assert.Contains("no ears", Plan(mod, ears: true, Game(files)).Refused[Miqo]);
        files[Target] = HairModel(Miqo);
        Assert.Empty(Plan(mod, ears: false, Game(files)).Refused);
    }

    [Theory]
    [Trait("Plan", "EDGE-miqote-ears-11")]
    [InlineData("material")]
    [InlineData("texture")]
    [InlineData("skeleton")]
    public void An_unreadable_ear_file_is_refused(string what)
    {
        using var mod = HairMod();
        string path = what switch { "material" => GameMaterial, "texture" => Mask, _ => Skeleton };
        var files = GameFiles();
        files.Remove(path);
        var plan = Plan(mod, ears: true, Game(files));
        Assert.Contains(path, plan.Refused[Miqo]);
        Assert.Empty(plan.Writes);
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-8")]
    public void A_port_that_draws_fur_is_refused_more()
    {
        var donor = HairEars.Take(Miqo, Id, Game(), out var why)!;
        Assert.Equal("", why);
        Assert.Null(HairEars.AddTo(EaredSource(Miqo), donor, out why));
        Assert.NotEqual("", why);
        // No room for another material: refused, with the race, and nothing written.
        var full = SyntheticModel.BuildSurface([], [.. Enumerable.Range(0, SecondSkinWriter.MaxMaterials)
            .Select(i => Sphere($"chara/common/mt_{i}.mtrl", Head, 0.1f, [("j_kao", 1f)], rings: 4, segments: 6, minY: -0.2f))]);
        using var mod = HairMod();
        mod.Put("long.mdl", full);
        var plan = Plan(mod, ears: true);
        Assert.True(plan.Refused.ContainsKey(Miqo));
        Assert.Empty(plan.Writes);
    }

    // ── which form each place gets ──────────────────────────────────────────

    [Theory]
    [Trait("Plan", "AC-miqote-ears-5")]
    [InlineData(true)]
    [InlineData(false)]
    public void Porting_the_other_form_remakes_a_current_port(bool first)
    {
        using var mod = HairMod();
        Port(mod, first);
        Assert.Contains(Miqo, Plan(mod, first).Current);
        Assert.Empty(Plan(mod, first).Writes);
        Port(mod, !first);
        Assert.Equal(first ? 0 : HairEars.Version, Entry(mod).Ears);
        Assert.Equal(first ? 0 : GameFur, EarlessHair.DrawnFur(mod.Get(Entry(mod).File)));
    }

    [Fact]
    [Trait("Plan", "AC-miqote-ears-6")]
    public void An_automatic_remake_keeps_ears_and_a_first_automatic_port_has_none()
    {
        using var mod = HairMod();
        Assert.Equal(0, Auto(mod).Writes.Single(w => w.TargetGamePath == Target).Ears);
        Port(mod, ears: true);
        Assert.Contains(Miqo, Auto(mod).Current);
        mod.Put("long.mdl", HairModelOf(201, Id, 0.103f));
        var remake = Auto(mod).Writes.Single(w => w.TargetGamePath == Target);
        Assert.Equal(HairEars.Version, remake.Ears);
        Assert.Equal(GameFur, EarlessHair.DrawnFur(remake.Model));
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-4")]
    public void A_source_with_ears_is_ported_plain()
    {
        // A Miqo'te man's hair with ears, to the woman.
        string man = HairPortPlan.HairPath(701, Id);
        using var mod = HairMod(source: man);
        mod.Put("long.mdl", EaredSource(701));
        var game = GameFiles();
        game[HairPortPlan.HeadPaths(701).First()] = HeadModel(701);
        game[man] = HairModel(701);
        var pbd = new XivLiveMesh.PbdFile(BuildPbd([
            (101, ushort.MaxValue, new() { ["j_kao"] = System.Numerics.Matrix4x4.Identity }),
            (201, 101, new() { ["j_kao"] = System.Numerics.Matrix4x4.Identity }),
            (701, 101, new() { ["j_kao"] = System.Numerics.Matrix4x4.Identity }),
            (801, 201, new() { ["j_kao"] = System.Numerics.Matrix4x4.CreateTranslation(Offset(801)) })]));
        HairPortBuilder.Plan Of(bool ears) => HairPortPanel.PlanByHand(mod.Root, man, new Dictionary<ushort, HairLines> { [Miqo] = ears ? HairLines.Ears : HairLines.Plain },
                                                                       pbd, Game(game), default, null);
        var asked = Of(true);
        Assert.Empty(asked.Refused);
        var write = Assert.Single(asked.Writes);
        Assert.Equal(0, write.Ears);
        Assert.Equal(EarlessHair.DrawnFur(EaredSource(701)), EarlessHair.DrawnFur(write.Model));
        Assert.Equal(Of(false).Writes.Single().Model, write.Model);
        Assert.DoesNotContain(Rows(mod, Game(game), man), r => r.Ears);

        // An earless one keeps the line.
        mod.Put("long.mdl", HairModelOf(701, Id));
        Assert.Contains(Rows(mod, Game(game), man), r => r.Ears && r.Race == Miqo);
    }

    /// <summary>A few strands hung on an ear bone, as the game's own Midlander h0108 has them, are not ears.</summary>
    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-4")]
    public void Strands_on_an_ear_bone_are_not_ears()
    {
        using var mod = HairMod();
        mod.Put("long.mdl", EaredHairModel(201));
        int strands = EarlessHair.DrawnFur(EaredHairModel(201));
        Assert.InRange(strands, 1, 99);
        Assert.Contains(Rows(mod), r => r.Ears && r.Race == Miqo && HairPortPanel.CanTick(r));
        Port(mod, ears: true);
        Assert.Equal(HairEars.Version, Entry(mod).Ears);
        Assert.Equal(strands + GameFur, EarlessHair.DrawnFur(mod.Get(Entry(mod).File)));
        Assert.Contains(Miqo, Plan(mod, ears: true).Current);
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-13")]
    public void Across_the_sexes_both_own_materials_are_published()
    {
        string man = HairPortPlan.HairPath(101, Id);
        using var mod = HairMod(source: man);
        Port(mod, ears: true, source: man);
        var entry = HairPortRecord.Read(mod.Root).Ports.Single();
        string own = HairMaterialPath.GamePath(Miqo, Id, "/mt_c0801h0130_hir_a_port0801.mtrl")!;
        Assert.Equal(EarsFiles.Append(own).Order(), entry.Materials.Keys.Order());
        HairPortOwnMaterialTests.AssertOwnMaterialsPublished(mod.Root);
        Assert.True(HairPortWriter.Undo(mod.Root, _ => true, decline: false).Ok);
        Assert.Equal([man], mod.Owner("Cut", "Long").Files.Keys);
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-16")]
    public void Every_option_gets_ears_and_a_new_one_follows()
    {
        using var mod = HairMod(["Long", "Short"]);
        Port(mod, ears: true);
        Assert.All(new[] { "Long", "Short" }, o => Assert.Equal(HairEars.Version, Entry(mod, o).Ears));

        // The author adds an option: the automatic path fits it as the others are.
        mod.Put("mid.mdl", HairModelOf(201, Id, 0.104f));
        Edit(mod, n => n["Groups"]![0]!["Options"]!.AsArray().Add(JsonNode.Parse(
            $"{{\"Name\":\"Mid\",\"Files\":{{\"{Source}\":\"mid.mdl\"}},\"FileSwaps\":{{}},\"Manipulations\":[]}}")));
        var write = Assert.Single(Auto(mod).Writes, w => w.TargetGamePath == Target);
        Assert.Equal(("Mid", HairEars.Version), (write.Into.Option, write.Ears));
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-25")]
    public void Only_the_earless_file_gets_ears_and_both_are_then_current()
    {
        using var mod = HairMod(["Long", "Short"]);
        mod.Put("short.mdl", EaredSource(201));
        Assert.Contains(Rows(mod), r => r.Ears && r.Race == Miqo && HairPortPanel.CanTick(r));
        Port(mod, ears: true);
        Assert.Equal(HairEars.Version, Entry(mod, "Long").Ears);
        Assert.Equal(0, Entry(mod, "Short").Ears);
        Assert.True(EarlessHair.DrawnFur(mod.Get(Entry(mod, "Short").File)) > 0);
        Assert.Empty(Plan(mod, ears: true).Writes);
        Assert.DoesNotContain(Auto(mod).Writes, w => w.TargetGamePath == Target);
        Assert.Equal(HairPortPanel.State.Ported, Rows(mod).Single(r => r.Ears && r.Race == Miqo).State);
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-26")]
    public void Remaking_from_a_mixed_race_keeps_the_ears()
    {
        using var mod = HairMod(["Long", "Short"]);
        Port(mod, ears: false);
        var eared = Plan(mod, ears: true).Writes.Where(w => w.Into.Option == "Long").ToList();
        Assert.True(HairPortWriter.Save(mod.Root, eared, auto: false).Ok);
        mod.Put("short.mdl", HairModelOf(201, Id, 0.105f));

        var ticks = HairPortPanel.DefaultTicks(Rows(mod));
        Assert.Equal(HairLines.Ears, ticks[Miqo]);
        var plan = Ask(mod, ticks[Miqo]);
        Assert.True(HairPortWriter.Save(mod.Root, plan.Writes, auto: false).Ok);
        Assert.All(new[] { "Long", "Short" }, o => Assert.Equal(HairEars.Version, Entry(mod, o).Ears));
        Assert.Equal(HairPortPanel.State.Ported, Rows(mod).Single(r => r.Ears && r.Race == Miqo).State);
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-27")]
    public void Sources_that_gained_ears_are_remade_plain()
    {
        using var mod = HairMod();
        Port(mod, ears: true);
        var old = Entry(mod).Materials.Values.ToList();
        mod.Put("long.mdl", EaredSource(201));
        Assert.Equal(HairLines.Plain, HairPortPanel.DefaultTicks(Rows(mod))[Miqo]);
        Port(mod, ears: false);
        Assert.Equal(0, Entry(mod).Ears);
        Assert.Equal(EarlessHair.DrawnFur(EaredSource(201)), EarlessHair.DrawnFur(mod.Get(Entry(mod).File)));
        Assert.All(old, f => Assert.False(mod.Has(f), f));
        Assert.DoesNotContain(mod.Owner("Cut", "Long").Files.Keys, HairMaterialPath.IsEarsName);
    }

    // ── never over the author's own files ───────────────────────────────────

    public static TheoryData<bool, bool> Covered => new() { { true, false }, { true, true }, { false, false }, { false, true } };

    /// <summary>A file of the author's at the exact path of one of the ears' files.</summary>
    private static void Cover(Mod mod, bool texture, bool inDefaults)
    {
        string path = texture ? EarsNorm : EarsMaterial;
        mod.Put("theirs.bin", [9, 9]);
        Edit(mod, n => (inDefaults ? n["DefaultData"]!["Files"]!.AsObject() : FilesOf(n, "Long"))[path] = "theirs.bin");
    }

    [Theory]
    [MemberData(nameof(Covered))]
    [Trait("Plan", "EDGE-miqote-ears-28")]
    public void An_ear_file_the_author_covers_refuses_the_race(bool texture, bool inDefaults)
    {
        using var mod = HairMod();
        Cover(mod, texture, inDefaults);
        var plan = Plan(mod, ears: true);
        Assert.Contains(texture ? EarsNorm : EarsMaterial, plan.Refused[Miqo]);
        Assert.Empty(plan.Writes);
        Assert.Empty(Plan(mod, ears: false).Refused);
    }

    [Theory]
    [MemberData(nameof(Covered))]
    [Trait("Plan", "EDGE-miqote-ears-28")]
    public void Save_refuses_an_ear_file_it_cannot_publish(bool texture, bool inDefaults)
    {
        using var mod = HairMod();
        var writes = Plan(mod, ears: true).Writes;
        Cover(mod, texture, inDefaults);
        // The record, which the mod's author controls, claims the file is a port's.
        var claim = new HairPortRecord.Entry
        {
            SourceGamePath = Source, SourceFile = "long.mdl", TargetGamePath = Target, File = "long.mdl", Ears = 1,
            Group = inDefaults ? "" : "Cut", Option = inDefaults ? "" : "Long",
            Materials = new(StringComparer.OrdinalIgnoreCase) { [texture ? EarsNorm : EarsMaterial] = "theirs.bin" },
        };
        HairPortRecord.Write(mod.Root, new HairPortRecord { Ports = [claim] });
        var before = Tree(mod);
        var saved = HairPortWriter.Save(mod.Root, writes, auto: false);
        Assert.False(saved.Ok);
        Assert.Contains(texture ? EarsNorm : EarsMaterial, saved.Message);
        Assert.Equal(before, Tree(mod));
    }

    /// <summary>The default data's own eared port is no reason for an option's to go without its files.</summary>
    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-28")]
    public void An_option_never_borrows_the_default_datas_ears()
    {
        using var mod = HairMod(defaults: new Dictionary<string, string> { [Source] = "base.mdl" });
        mod.Put("base.mdl", HairModelOf(201, Id, 0.102f));
        Port(mod, ears: true);
        Assert.Equal(2, HairPortRecord.Read(mod.Root).Ports.Count);
        Assert.All(new[] { mod.Owner("", ""), mod.Owner("Cut", "Long") },
                   o => Assert.All(EarsFiles, f => Assert.True(mod.Has(HairPortPlan.FileFor(o, f)!))));
        // The default data's undone: the option's keeps its own.
        Assert.True(HairPortWriter.Undo(mod.Root, e => e.Group.Length == 0, decline: false).Ok);
        Assert.DoesNotContain(mod.Owner("", "").Files.Keys, HairMaterialPath.IsEarsName);
        Assert.All(EarsFiles, f => Assert.True(mod.Has(HairPortPlan.FileFor(mod.Owner("Cut", "Long"), f)!)));
    }

    // ── taken out again ─────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-miqote-ears-7")]
    public void Undo_takes_the_ears_out_and_leaves_the_author_alone()
    {
        using var mod = HairMod(["Long", "Short"]);
        var files = Tree(mod);
        files.Remove("meta.json");
        var owners = mod.Owners.Select(o => (o.Group, o.Option, string.Join("|", o.Files))).ToList();
        Port(mod, ears: true);
        Assert.True(HairPortPanel.RemoveByHand(mod.Root, Source).Ok);
        var after = Tree(mod);
        after.Remove("meta.json");
        Assert.Equal(files, after);
        Assert.Equal(owners, mod.Owners.Select(o => (o.Group, o.Option, string.Join("|", o.Files))));
        Assert.Empty(HairPortRecord.Read(mod.Root).Ports);
    }

    [Fact]
    [Trait("Plan", "AC-miqote-ears-5")]
    public void Switching_to_plain_takes_the_ear_files_out()
    {
        using var mod = HairMod();
        Port(mod, ears: false);
        var plain = Tree(mod);
        Port(mod, ears: true);
        Port(mod, ears: false);
        Assert.Equal(plain.Keys.Order(), Tree(mod).Keys.Order());
        Assert.DoesNotContain(mod.Owner("Cut", "Long").Files.Keys, HairMaterialPath.IsEarsName);
        Assert.Empty(Entry(mod).Materials);
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-12")]
    public void Undoing_another_race_keeps_the_eared_port()
    {
        using var mod = HairMod();
        Port(mod, ears: true);
        var plan = HairPortPanel.PlanByHand(mod.Root, Source, new Dictionary<ushort, HairLines> { [401] = HairLines.Plain }, Pbd(), Game(), default, null);
        Assert.Empty(plan.Refused);
        Assert.True(HairPortWriter.Save(mod.Root, plan.Writes, auto: false).Ok);
        Assert.True(HairPortWriter.Undo(mod.Root, e => e.TargetGamePath.Contains("c0401"), decline: false).Ok);
        Assert.Equal(Target, HairPortRecord.Read(mod.Root).Ports.Single().TargetGamePath);
        Assert.All(EarsFiles, f => Assert.True(mod.Has(HairPortPlan.FileFor(mod.Owner("Cut", "Long"), f)!)));
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-23")]
    public void Undo_leaves_an_authors_redirect_of_a_matching_name()
    {
        string theirs = $"{HairMaterialPath.Folder(Miqo, Id)}/texture/mine_ears0801.tex";
        using var mod = HairMod();
        mod.Put("mine.tex", [7]);
        Edit(mod, n => FilesOf(n, "Long")[theirs] = "mine.tex");
        Port(mod, ears: true);
        Assert.True(HairPortWriter.Undo(mod.Root, _ => true, decline: false).Ok);
        Assert.Equal("mine.tex", HairPortPlan.FileFor(mod.Owner("Cut", "Long"), theirs));
        Assert.True(mod.Has("mine.tex"));
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-29")]
    public void A_remake_leaves_an_ears_redirect_naming_an_authors_file()
    {
        using var mod = HairMod();
        Port(mod, ears: true);
        // The author took the path over, in the manifest and in the record that travels with it.
        mod.Put("mine.tex", [7]);
        Edit(mod, n => FilesOf(n, "Long")[EarsNorm] = "mine.tex");
        EditRecord(mod, p => p["Materials"]![EarsNorm] = "mine.tex");
        Port(mod, ears: false);
        Assert.Equal("mine.tex", HairPortPlan.FileFor(mod.Owner("Cut", "Long"), EarsNorm));
        Assert.True(mod.Has("mine.tex"));
        Assert.Null(HairPortPlan.FileFor(mod.Owner("Cut", "Long"), EarsMaterial));
    }

    // ── the record ──────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-14")]
    public void An_old_record_reads_as_not_eared_and_current()
    {
        using var mod = HairMod();
        Port(mod, ears: false);
        EditRecord(mod, p => p.Remove("Ears"));
        Assert.Equal(0, Entry(mod).Ears);
        Assert.Contains(Miqo, Auto(mod).Current);
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-22")]
    public void A_dropped_ears_field_is_restored_from_the_materials()
    {
        using var mod = HairMod();
        Port(mod, ears: true);
        EditRecord(mod, p => p.Remove("Ears"));
        Assert.Equal(1, Entry(mod).Ears);
        mod.Put("long.mdl", HairModelOf(201, Id, 0.103f));
        var remake = Auto(mod).Writes.Where(w => w.TargetGamePath == Target).ToList();
        Assert.Equal(HairEars.Version, Assert.Single(remake).Ears);
        Assert.True(HairPortWriter.Save(mod.Root, remake, auto: true).Ok);
        EditRecord(mod, p => p.Remove("Ears"));
        Assert.True(HairPortWriter.Undo(mod.Root, _ => true, decline: false).Ok);
        Assert.Equal([Source], mod.Owner("Cut", "Long").Files.Keys);
    }

    [Theory]
    [Trait("Plan", "EDGE-miqote-ears-30")]
    [InlineData("race")]
    [InlineData("outside the mod")]
    [InlineData("outside Hair Ports")]
    [InlineData("negative")]
    public void Ears_is_not_restored_from_a_name_that_is_not_ours(string what)
    {
        using var mod = HairMod();
        Port(mod, ears: false);
        mod.Put("x.mtrl", [1]);
        EditRecord(mod, p =>
        {
            p["Ears"] = what == "negative" ? -3 : 0;
            if (what == "negative") return;
            string key = what == "race" ? EarsMaterial.Replace("_ears0801", "_ears0701") : EarsMaterial;
            p["Materials"]!.AsObject()[key] = what switch
            {
                "race" => "Hair Ports/x.mtrl", "outside the mod" => "Hair Ports/../../x.mtrl", _ => "x.mtrl",
            };
        });
        Assert.Equal(0, Entry(mod).Ears);
    }

    /// <summary>A port just made, either form, is current: nothing remakes it at every look.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_fresh_port_is_current(bool ears)
    {
        using var mod = HairMod();
        Port(mod, ears);
        var record = HairPortRecord.Read(mod.Root);
        var entry = record.Ports.Single();
        Assert.False(HairPortBuilder.IsOutOfDate(mod.Root, entry, mod.Get(entry.SourceFile), mod.Owners, record.Ports, Game()));
    }

    // ── saves that don't go through ─────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-15")]
    public void An_edited_port_is_not_switched()
    {
        using var mod = HairMod();
        Port(mod, ears: true);
        string file = Entry(mod).File;
        mod.Put($"Proteus/{MeshVolumeService.BackupSubdir}/{file}", mod.Get(file));
        var before = Tree(mod);
        var plan = Plan(mod, ears: false);
        var saved = HairPortWriter.Save(mod.Root, plan.Writes, auto: false);
        Assert.True(plan.Refused.ContainsKey(Miqo) || !saved.Ok);
        Assert.Equal(before, Tree(mod));
        Assert.Equal(HairEars.Version, Entry(mod).Ears);
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-17")]
    public void A_strip_keeps_the_ears()
    {
        using var mod = HairMod();
        var write = Plan(mod, ears: true).Writes.Single() with { Est = Id, SkeletonFrom = 170 };
        Assert.True(HairPortWriter.Save(mod.Root, [write], auto: false).Ok);
        var strip = write with
        {
            Est = 0, SkeletonFrom = 0, Stripped = true, StrippedFrom = (Id, 170), Ears = 0,
            Model = mod.Get(Entry(mod).File),
            Materials = [.. Entry(mod).Materials.Select(m => new HairPortWriter.MaterialWrite(m.Key, m.Value, null))],
        };
        var saved = HairPortWriter.Save(mod.Root, [strip], auto: true);
        Assert.True(saved.Ok, saved.Message);
        Assert.Equal((HairEars.Version, 0), (Entry(mod).Ears, Entry(mod).SkeletonFrom));
        Assert.Equal(GameFur, EarlessHair.DrawnFur(mod.Get(Entry(mod).File)));
        Assert.All(EarsFiles, f => Assert.True(mod.Has(HairPortPlan.FileFor(mod.Owner("Cut", "Long"), f)!)));
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-19")]
    public void A_failed_save_leaves_no_ear_files()
    {
        using var mod = HairMod(["Long", "Short"]);
        var writes = Plan(mod, ears: true).Writes;
        HairPortWriter.BeforeMerge = n => { if (n == 1) throw new IOException("boom"); };
        try { Assert.False(HairPortWriter.Save(mod.Root, writes, auto: false).Ok); }
        finally { HairPortWriter.BeforeMerge = null; }
        Assert.DoesNotContain(mod.Owners.SelectMany(o => o.Files.Keys), HairMaterialPath.IsEarsName);
        Assert.DoesNotContain(Tree(mod).Keys, HairMaterialPath.IsEarsName);
        Assert.Empty(HairPortRecord.Read(mod.Root).Ports);
    }

    /// <summary>A switch to the other form that fails before the option is written leaves the port as it was: the model, and
    /// every redirect and file it draws with.</summary>
    [Theory]
    [Trait("Plan", "EDGE-miqote-ears-19")]
    [InlineData(false)]
    [InlineData(true)]
    public void A_failed_switch_leaves_the_port_as_it_was(bool eared)
    {
        using var mod = HairMod();
        Port(mod, eared);
        var before = Tree(mod);
        before.Remove("meta.json");
        var redirects = mod.Owner("Cut", "Long").Files.OrderBy(f => f.Key).ToList();
        FailToSave(mod, Plan(mod, !eared).Writes);

        var after = Tree(mod);
        after.Remove("meta.json");
        Assert.Equal(before, after);
        Assert.Equal(redirects, mod.Owner("Cut", "Long").Files.OrderBy(f => f.Key));
        Assert.Equal(eared ? HairEars.Version : 0, Entry(mod).Ears);
        Assert.Contains(Miqo, Plan(mod, eared).Current);
        Port(mod, !eared);   // and it can be switched once the disk lets it
    }

    private static void FailToSave(Mod mod, IReadOnlyList<HairPortWriter.PortWrite> writes, Action? before = null)
    {
        HairPortWriter.BeforeMerge = _ => { before?.Invoke(); throw new IOException("boom"); };
        try { Assert.False(HairPortWriter.Save(mod.Root, writes, auto: false).Ok); }
        finally { HairPortWriter.BeforeMerge = null; }
    }

    /// <summary>What the author did with an ear path since stays theirs, a failed save included.</summary>
    [Theory]
    [Trait("Plan", "EDGE-miqote-ears-29")]
    [InlineData("mine.tex")]
    [InlineData(null)]
    public void A_failed_switch_leaves_a_redirect_the_author_changed(string? theirs)
    {
        using var mod = HairMod();
        Port(mod, ears: true);
        mod.Put("mine.tex", [7]);
        Edit(mod, n => { if (theirs == null) FilesOf(n, "Long").Remove(EarsNorm); else FilesOf(n, "Long")[EarsNorm] = theirs; });
        FailToSave(mod, Plan(mod, ears: false).Writes);
        Assert.Equal(theirs, HairPortPlan.FileFor(mod.Owner("Cut", "Long"), EarsNorm));
        Assert.NotNull(HairPortPlan.FileFor(mod.Owner("Cut", "Long"), EarsMask));
    }

    /// <summary>A port with a hat fit goes back to what it was before the fit, whose record went with the remake.</summary>
    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-19")]
    public void A_failed_switch_of_a_hat_fitted_port_leaves_it_unfitted()
    {
        using var mod = HairMod();
        Port(mod, ears: false);
        string file = Entry(mod).File;
        var plain = mod.Get(file);
        var fitted = ModelAttributeWriter.AddShape(plain, HatCompatService.HatShape, new Dictionary<int, IReadOnlyDictionary<int, System.Numerics.Vector3>>
        {
            [0] = new Dictionary<int, System.Numerics.Vector3> { [HatCompatSolve.ReadLod0Meshes(plain)[0].Positions.Length / 2] = Head },
        });
        Assert.True(HatCompatService.LooksPatched(fitted));
        mod.Put($"Proteus/{HatCompatService.BackupSubdir}/{file}", plain);
        mod.Put("Proteus/hatcompat.json", System.Text.Encoding.UTF8.GetBytes(
            System.Text.Json.JsonSerializer.Serialize(new HatCompatRecord { Files = [file] })));
        mod.Put(file, fitted);

        FailToSave(mod, Plan(mod, ears: true).Writes);
        Assert.Equal(plain, mod.Get(file));
        Assert.False(mod.Has($"Proteus/{HatCompatService.BackupSubdir}/{file}"));
        Assert.Equal(file, HairPortPlan.FileFor(mod.Owner("Cut", "Long"), Target));
    }

    /// <summary>The old model can't be written back either: the port comes off whole, and the game's own hair shows.</summary>
    [Theory]
    [Trait("Plan", "EDGE-miqote-ears-19")]
    [InlineData(false)]
    [InlineData(true)]
    public void A_port_that_cannot_be_put_back_is_unpublished(bool eared)
    {
        using var mod = HairMod();
        Port(mod, eared);
        string path = Path.Combine(mod.Root, Entry(mod).File.Replace('/', Path.DirectorySeparatorChar));
        var writes = Plan(mod, !eared).Writes;
        FileStream? held = null;
        try { FailToSave(mod, writes, () => held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)); }
        finally { held?.Dispose(); }
        Assert.Equal([Source], mod.Owner("Cut", "Long").Files.Keys);
        Assert.Empty(HairPortRecord.Read(mod.Root).Ports);
    }

    /// <summary>Of two options, the one written before the failure is taken out whole; the other keeps its old port.</summary>
    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-19")]
    public void A_switch_failing_between_options_leaves_no_port_without_its_material()
    {
        using var mod = HairMod(["Long", "Short"]);
        Port(mod, ears: false);
        var writes = Plan(mod, ears: true).Writes;
        HairPortWriter.BeforeMerge = n => { if (n == 1) throw new IOException("boom"); };
        try { Assert.False(HairPortWriter.Save(mod.Root, writes, auto: false).Ok); }
        finally { HairPortWriter.BeforeMerge = null; }
        var left = Assert.Single(HairPortRecord.Read(mod.Root).Ports);
        Assert.Equal(0, left.Ears);
        Assert.Equal(0, EarlessHair.DrawnFur(mod.Get(left.File)));
        Assert.DoesNotContain(mod.Owners.SelectMany(o => o.Files.Keys), HairMaterialPath.IsEarsName);
    }

    // ── hats ────────────────────────────────────────────────────────────────

    /// <summary>A hat leaves the ears alone — cut nor pressed — and judges an author's mask as it did without them.</summary>
    [Theory]
    [Trait("Plan", "EDGE-miqote-ears-18")]
    [Trait("Plan", "EDGE-hair-ears-toggle-21")]
    [InlineData(1f, true, false)]      // the whole hair tagged, down the sides of the head: harmful
    [InlineData(-0.8f, false, false)]  // only the crown, which the hat covers
    [InlineData(-0.8f, false, true)]   // and with a hat shape of the author's
    public void Appended_ears_are_spared_by_a_hat(float untaggedAbove, bool harmful, bool hatShape)
    {
        var centre = Head + Offset(Miqo);
        var cap = Sphere("/mt_c0801h0130_hir_a.mtrl", centre, 0.1f, [("j_kao", 1f)]);
        // Tagged: every triangle (1), or those of the crown only.
        float cut = harmful ? -2f : -untaggedAbove * 0.1f;
        var tagged = new List<int>();
        var rest = new List<int>();
        var all = cap.Submeshes[0].Triangles;
        for (int i = 0; i < all.Length; i += 3)
            (Enumerable.Range(i, 3).All(k => cap.Positions[all[k]].Y - centre.Y > cut) ? tagged : rest).AddRange(all[i..(i + 3)]);
        var host = SyntheticModel.BuildSurface([HatCompatService.ScalpAttribute],
            cap with { Submeshes = rest.Count > 0 ? [(1u, tagged.ToArray()), (0u, rest.ToArray())] : [(1u, tagged.ToArray())] });
        if (hatShape)
        {
            var moved = HatCompatSolve.Solve(host, ModelPartReader.Read(host)!, HeadModel(Miqo), raceCode: "0801").Moved;
            Assert.NotEmpty(moved);
            host = ModelAttributeWriter.AddShape(host, HatCompatService.HatShape, moved, out _);
        }
        var eared = HairEars.AddTo(host, HairEars.Take(Miqo, Id, Game(), out _)!, out var why)!;
        Assert.Equal(hatShape, ModelAttributeWriter.DeclaresShape(eared, HatCompatService.HatShape));
        Assert.Equal("", why);

        bool Over(byte[] mdl) => HatCompatSolve.MeasureScalpTagging(mdl, HeadModel(Miqo), "0801")!.Value.HarmfulShare > HatCompatSolve.InheritedTagShare;
        Assert.Equal(harmful, Over(host));
        Assert.Equal(harmful, Over(eared));

        var solved = HatCompatSolve.Solve(eared, ModelPartReader.Read(eared)!, HeadModel(Miqo), raceCode: "0801");
        int earMesh = SecondSkinWriter.Parse(eared).MeshCount - 1;
        Assert.NotEmpty(solved.Cut);
        Assert.DoesNotContain(solved.Cut, p => p.Mesh == earMesh);
        Assert.DoesNotContain(earMesh, solved.Moved.Keys);
    }
}
