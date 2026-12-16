using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Proteus.Services.OldBiboSkin;
using Xunit;
using static Proteus.Services.OldBiboSkin.OldBiboSkinPlan;
using static Proteus.Tests.OldBiboSkinKit;

namespace Proteus.Tests;

/// <summary>The gates of the old Bibo skin fix (plan old-bibo-skin, decisions 4–8, 15), pure or on a temp mods root.</summary>
[Collection(OldBiboSkinKit.WritesCollection)]
public class OldBiboSkinPlanTests
{
    private static readonly string[] Materials = [Cloth, OldBiboSkinKit.SkinB];

    // ── cheap gates ─────────────────────────────────────────────────────────

    [Fact] // [AC-old-bibo-skin-1]
    public void Bibo_b_skin_passing_every_gate_is_a_candidate()
    {
        Assert.Null(CheapGates(Materials, ModelPath, [ModelPath, "chara/equipment/e6109/model/c1801e6109_top.mdl"], false,
                               out var names, out var races));
        Assert.Equal([OldBiboSkinKit.SkinB], names);
        Assert.Equal(["0201", "1801"], races);
    }

    [Fact] // [AC-old-bibo-skin-3] [EDGE-old-bibo-skin-22]
    public void Mens_model_path_or_mens_name_is_never_a_candidate()
    {
        Assert.Equal(Left.NotWomens, CheapGates(Materials, "chara/equipment/e6109/model/c0101e6109_top.mdl", [], false, out _, out _));
        Assert.Equal(Left.SharedPath, CheapGates(Materials, ModelPath,
            [ModelPath, "chara/equipment/e6109/model/c0101e6109_top.mdl"], false, out _, out _));
        Assert.Equal(Left.NotWomens, CheapGates([Cloth, "/mt_c0101b0001_b.mtrl"], ModelPath, [], false, out _, out _));
    }

    [Fact] // [EDGE-old-bibo-skin-15]
    public void Mens_name_inside_womens_model_untouched()
    {
        Assert.Null(CheapGates([Cloth, OldBiboSkinKit.SkinB, "/mt_c0101b0001_b.mtrl"], ModelPath, [], false, out var names, out _));
        Assert.Equal([OldBiboSkinKit.SkinB], names);
    }

    [Fact] // [EDGE-old-bibo-skin-1]
    public void Model_naming_both_b_and_bibo_is_left_mixed()
        => Assert.Equal(Left.MixedNames, CheapGates([Cloth, OldBiboSkinKit.SkinB, SkinBibo], ModelPath, [], false, out _, out _));

    [Fact] // [EDGE-old-bibo-skin-11]
    public void Declined_file_is_left_declined()
        => Assert.Equal(Left.Declined, CheapGates(Materials, ModelPath, [], true, out _, out _));

    [Fact] // [EDGE-old-bibo-skin-17]
    public void Per_name_verdicts_and_own_stems()
    {
        Assert.Null(CheapGates([Cloth, OldBiboSkinKit.SkinB, "/mt_c0201b0101_b.mtrl"], ModelPath, [], false, out var names, out _));
        Assert.Equal(2, names.Count);
        Assert.Equal("/mt_c0201b0101_bibo.mtrl", BiboNameOf("/mt_c0201b0101_b.mtrl"));
        Assert.Equal(SkinBibo, BiboNameOf(OldBiboSkinKit.SkinB));
        var ask = AskFor(Candidate(names), []);
        Assert.Equal(2, ask.Drawn.Count);
        Assert.Contains(ask.Drawn["/mt_c0201b0101_b.mtrl"], p => p.Bibo.Contains("b0101"));
    }

    // ── served ──────────────────────────────────────────────────────────────

    private static Candidate Candidate(IReadOnlyList<string>? names = null, string root = "X:/mods/Old Top",
                                       IReadOnlyList<string>? races = null)
        => new(root, ModelRel, root + "/" + ModelRel, ModelPath, "0201", races ?? ["0201"], names ?? [OldBiboSkinKit.SkinB], "h", []);

    [Fact] // [AC-old-bibo-skin-4] [EDGE-old-bibo-skin-32]
    public void Echoed_path_is_not_served()
    {
        using var m = new Mods();
        var file = m.File("x", "a.mtrl");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, [1]);
        foreach (var asked in new[] { BiboPath, BodyTopPath, "chara/equipment/e6109/model/c0201e6109_top.mdl" })
        {
            Assert.False(IsServed(asked, asked, File.Exists));
            Assert.False(IsServed(asked, asked.ToUpperInvariant().Replace('/', '\\'), File.Exists));
            Assert.False(IsServed(asked, "relative/path.mtrl", File.Exists));
            Assert.False(IsServed(asked, m.File("x", "missing.mtrl"), File.Exists));
            Assert.False(IsServed(asked, null, File.Exists));
            Assert.True(IsServed(asked, file, File.Exists));
            Assert.True(IsServed(asked, "|prefix|" + file, File.Exists));
        }
    }

    [Fact] // [EDGE-old-bibo-skin-32]
    public void Bibo_swap_counts_only_when_target_resolves_strictly()
    {
        using var m = new Mods();
        var file = m.File("x", "a.mtrl");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, [1]);
        const string target = "chara/human/c0201/obj/body/b0001/material/v0002/mt_c0201b0001_bibo.mtrl";
        Assert.True(ServesBibo(BiboPath, target, new Dictionary<string, string?> { [target] = file }, File.Exists));
        Assert.False(ServesBibo(BiboPath, target, new Dictionary<string, string?> { [target] = target }, File.Exists));
        Assert.False(ServesBibo(BiboPath, target, new Dictionary<string, string?> { [target] = "chara/other.mtrl" }, File.Exists));
        Assert.False(ServesBibo(BiboPath, target, null, File.Exists));
        Assert.False(ServesBibo(BiboPath, null, null, File.Exists));
    }

    [Fact] // [EDGE-old-bibo-skin-32]
    public void B_side_echo_loads_only_when_game_ships_it()
    {
        Assert.False(LoadsB(BPath, BPath, _ => false));
        Assert.True(LoadsB(BPath, BPath, _ => true));
        Assert.True(LoadsB(BPath, null, _ => false));
        Assert.True(LoadsB(BPath, "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_a.mtrl", _ => false));
        Assert.True(LoadsB(BPath, "E:/mods/Bibo/b.mtrl", _ => false));
    }

    // ── after the hop, on a temp mods root ──────────────────────────────────

    private static Gate GateOf(Mods m, FakeHop hop, Candidate c, IReadOnlyCollection<string>? drawn = null)
    {
        var io = new FakeIo();
        var ask = AskFor(c, drawn ?? [BiboPath, BPath]);
        var result = Hop(hop, [ask], m.ModsRoot, File.Exists);
        return GateAfterHop(ask, result, m.ModsRoot, File.Exists, io.Redirects, io.Groups);
    }

    private static Candidate SceneCandidate(Mods m, IReadOnlyList<string>? races = null)
        => Candidate(root: m.Mod("Old Top"), races: races);

    [Fact] // [AC-old-bibo-skin-4]
    public void Unserved_exact_bibo_path_is_left()
    {
        var (m, _, _) = Scene();
        using (m)
        {
            var hop = HopFor(m);
            hop.Answers.Remove(BiboPath);
            Assert.Equal(Left.BiboNotServed, GateOf(m, hop, SceneCandidate(m)).Reason);
            Assert.Null(GateOf(m, HopFor(m), SceneCandidate(m)).Reason);
        }
    }

    [Fact] // [AC-old-bibo-skin-4] [EDGE-old-bibo-skin-22]
    public void Race_probe_with_b_but_no_bibo_is_shared_path()
    {
        var (m, _, _) = Scene();
        using (m)
        {
            var hop = HopFor(m);
            var viera = SkinPath("1801", "0001", 1, "b");
            hop.Answers[viera] = m.File("Bibo", "b.mtrl");   // _b loads for c1801, its _bibo echoes
            Assert.Equal(Left.SharedPath, GateOf(m, hop, SceneCandidate(m, ["0201", "1801"])).Reason);
            hop.Answers[SkinPath("1801", "0001", 1, "bibo")] = m.File("Bibo", "bibo.mtrl");
            Assert.Null(GateOf(m, hop, SceneCandidate(m, ["0201", "1801"])).Reason);
        }
    }

    [Fact] // [EDGE-old-bibo-skin-22]
    public void Swapped_b_counts_as_loading_and_needs_bibo()
    {
        var (m, _, _) = Scene();
        using (m)
        {
            var hop = HopFor(m);
            var vieraB = SkinPath("1801", "0001", 1, "b");
            hop.Answers[vieraB] = SkinPath("1801", "0001", 1, "a");   // a FileSwap: counts as loading
            Assert.Equal(Left.SharedPath, GateOf(m, hop, SceneCandidate(m, ["0201", "1801"])).Reason);
            hop.Answers[SkinPath("1801", "0001", 1, "bibo")] = m.File("Bibo", "bibo.mtrl");
            Assert.Null(GateOf(m, hop, SceneCandidate(m, ["0201", "1801"])).Reason);
        }
    }

    [Fact] // [AC-old-bibo-skin-4] [EDGE-old-bibo-skin-18]
    public void Mod_shipping_its_own_b_skin_is_left()
    {
        var (m, _, _) = Scene();
        using (m)
        {
            var own = m.File("Old Top", "skin_b.mtrl");
            File.WriteAllBytes(own, [9]);
            var hop = HopFor(m);
            hop.Answers[BPath] = own;
            Assert.Equal(Left.ModShipsSkin, GateOf(m, hop, SceneCandidate(m)).Reason);
        }
    }

    [Fact] // [EDGE-old-bibo-skin-27]
    public void B_served_by_bibo_plus_is_not_mod_ships_skin()
    {
        var (m, _, _) = Scene();
        using (m) Assert.Null(GateOf(m, HopFor(m), SceneCandidate(m)).Reason);
    }

    private static readonly Guid Other = Guid.Parse("00000000-0000-0000-0000-000000000002");

    [Fact] // [AC-old-bibo-skin-4] [EDGE-old-bibo-skin-23]
    public void Other_collection_without_owner_option_is_left()
    {
        var (m, _, _) = Scene();
        using (m)
        {
            var hop = HopFor(m);
            hop.CollectionList![Other] = "Other";
            hop.Settings[(Other, "Old Top")] = FakeHop.On();
            hop.Settings[(Other, "Bibo")] = FakeHop.Off();
            Assert.Equal(Left.OtherCollections, GateOf(m, hop, SceneCandidate(m)).Reason);

            hop.Settings[(Other, "Bibo")] = FakeHop.On();   // default data: enabled is enough
            Assert.Null(GateOf(m, hop, SceneCandidate(m)).Reason);

            hop.Settings[(Other, "Old Top")] = FakeHop.Off();   // the garment off there: passed over
            hop.Settings[(Other, "Bibo")] = FakeHop.Off();
            Assert.Null(GateOf(m, hop, SceneCandidate(m)).Reason);
        }
    }

    [Fact] // [EDGE-old-bibo-skin-23]
    public void Option_source_needs_that_option_selected()
    {
        using var m = new Mods();
        m.Add("Old Top", new Dictionary<string, byte[]> { [ModelRel] = OldBiboGarment() },
              new Dictionary<string, string> { [ModelPath] = ModelRel });
        m.Add("Bibo", new Dictionary<string, byte[]> { ["b.mtrl"] = [1], ["bibo.mtrl"] = [2], ["body_top.mdl"] = Body() },
              new Dictionary<string, string> { [BodyTopPath] = "body_top.mdl" },
              "[{\"Name\":\"Skin\",\"Type\":\"Single\",\"Options\":[{\"Name\":\"Smooth\",\"Files\":{\"" + BiboPath
            + "\":\"bibo.mtrl\",\"" + BPath + "\":\"b.mtrl\"}},{\"Name\":\"Rough\",\"Files\":{}}]}]");
        var hop = HopFor(m);
        hop.CollectionList![Other] = "Other";
        hop.Settings[(Other, "Old Top")] = FakeHop.On();
        hop.Settings[(Other, "Bibo")] = FakeHop.On(("Skin", "Rough"));
        Assert.Equal(Left.OtherCollections, GateOf(m, hop, SceneCandidate(m)).Reason);
        hop.Settings[(Other, "Bibo")] = FakeHop.On(("Skin", "Smooth"));
        Assert.Null(GateOf(m, hop, SceneCandidate(m)).Reason);
    }

    [Fact] // [EDGE-old-bibo-skin-23]
    public void Combining_container_source_refuses()
    {
        var groups = new[] { new GroupInfo("Skin", ["A", "B"], Combining: true) };
        Assert.Equal(SourceKind.Refused, ParseSource("Skin / #1", groups).Kind);
        Assert.Equal(SourceKind.Refused, ParseSource("Skin / A", groups).Kind);
        Assert.Equal(SourceKind.Default, ParseSource("", groups).Kind);
    }

    [Fact] // [EDGE-old-bibo-skin-33]
    public void Ambiguous_slash_source_refuses()
    {
        var groups = new[] { new GroupInfo("A / B", ["C"], false), new GroupInfo("A", ["B / C"], false) };
        Assert.Equal(SourceKind.Refused, ParseSource("A / B / C", groups).Kind);
        var one = new[] { new GroupInfo("A / B", ["C"], false) };
        Assert.Equal((SourceKind.Option, "A / B", "C"), ParseSource("A / B / C", one));
        Assert.Equal(SourceKind.Refused, ParseSource("A / X", one).Kind);
    }

    [Fact] // [AC-old-bibo-skin-4] [EDGE-old-bibo-skin-36]
    public void Failed_settings_read_refuses_settings_unreadable()
    {
        var (m, _, _) = Scene();
        using (m)
        {
            var hop = HopFor(m);
            hop.CollectionList![Other] = "Other";
            hop.Settings[(Other, "Old Top")] = FakeHop.Failed();
            var g = GateOf(m, hop, SceneCandidate(m));
            Assert.Equal(Left.SettingsUnreadable, g.Reason);
            Assert.False(g.Memoisable);
            Assert.Contains("garment", g.Cause);

            hop.Settings[(Other, "Old Top")] = FakeHop.On();
            hop.Settings[(Other, "Bibo")] = FakeHop.Failed();
            g = GateOf(m, hop, SceneCandidate(m));
            Assert.Equal(Left.SettingsUnreadable, g.Reason);
            Assert.Contains("owner", g.Cause);

            hop.CollectionList = null;
            g = GateOf(m, hop, SceneCandidate(m));
            Assert.Equal(Left.SettingsUnreadable, g.Reason);
            Assert.False(g.Memoisable);

            // None for the garment: that collection never configured it, so it is passed over.
            hop.CollectionList = new() { [FakeHop.Player] = "P", [Other] = "O" };
            hop.Settings.Remove((Other, "Old Top"));
            Assert.Null(GateOf(m, hop, SceneCandidate(m)).Reason);
        }
    }

    [Fact] // [EDGE-old-bibo-skin-9]
    public void One_file_many_paths_one_candidate_every_path_gated()
    {
        Assert.Null(CheapGates(Materials, ModelPath,
            [ModelPath, "chara/equipment/e6109/model/c0401e6109_top.mdl", "chara/equipment/e6109/model/c0401e6109_top.mdl"],
            false, out _, out var races));
        Assert.Equal(["0201", "0401"], races);
        var ask = AskFor(Candidate(races: races), []);
        Assert.Contains(ask.Probes, p => p.B.Contains("c0401"));
        Assert.Contains(ask.Probes, p => p.B.Contains("c0201"));
    }

    [Fact] // [EDGE-old-bibo-skin-28]
    public void Unloaded_b_takes_bibo_path_from_wearers_body()
    {
        // The _b loads nothing, so the map has none; the wearer's own skin (here folder v0003) says which folder.
        var drawn = new[] { "chara/human/c0201/obj/body/b0001/material/v0003/mt_c0201b0001_bibo.mtrl" };
        var ask = AskFor(Candidate(), drawn);
        var pair = Assert.Single(ask.Drawn[OldBiboSkinKit.SkinB]);
        Assert.EndsWith("v0003/mt_c0201b0001_bibo.mtrl", pair.Bibo);
        Assert.EndsWith("v0003/mt_c0201b0001_b.mtrl", pair.B);
    }

    [Fact] // [EDGE-old-bibo-skin-4]
    public void Game_own_pack_glasses_and_set0_are_skipped()
    {
        var (m, garment, _) = Scene();
        using (m)
        {
            var io = new FakeIo();
            var hop = HopFor(m);
            var stage = Stage(io, hop);
            var basis = InputsFor(m, garment);
            OldBiboSkinStage.Inputs With(OldBiboSkinStage.WornSlot slot, Func<string, bool>? pack = null)
                => basis with { Worn = [slot], IsProteusPack = pack ?? (_ => false) };

            // Game file (the resolve echoes), glasses, set 0, a Proteus pack: no candidate, nothing written.
            foreach (var inp in new[]
            {
                With(new(ModelPath, ModelPath, "e6109", "top", false)),
                With(new(ModelPath, garment, "e6109", "top", Glasses: true)),
                With(new(ModelPath, garment, "e0000", "top", false)),
                With(new(ModelPath, garment, "e6109", "top", false), _ => true),
            })
            {
                var outcome = stage.Run(inp, () => true, false);
                Assert.Empty(outcome.Changed);
                Assert.Empty(outcome.Left);
            }
            Assert.Equal(0, hop.Resolves);
        }
    }

    [Fact] // [EDGE-old-bibo-skin-28]
    public void Slot_without_model_in_map_resolves_along_race_fallback()
    {
        var (m, garment, _) = Scene();
        using (m)
        {
            var io = new FakeIo();
            var hop = HopFor(m);
            // A Viera woman: her own model echoes (not redirected), the c0201 one is the mod's.
            hop.Answers["chara/equipment/e6109/model/c1801e6109_top.mdl"] = "chara/equipment/e6109/model/c1801e6109_top.mdl";
            hop.Answers[ModelPath] = garment;
            var inp = InputsFor(m, garment) with
            {
                Worn = [new OldBiboSkinStage.WornSlot(null, null, "e6109", "top", false)],
                ResourceMap = new(StringComparer.OrdinalIgnoreCase)
                {
                    [m.File("Bibo", "bibo.mtrl")] = new(StringComparer.OrdinalIgnoreCase)
                        { "chara/human/c1801/obj/body/b0001/material/v0001/mt_c1801b0001_bibo.mtrl" },
                },
            };
            var files = Stage(io, hop).WornModFiles(inp);
            var f = Assert.Single(files);
            Assert.Equal(ModelRel, f.Rel);
        }
    }

    [Fact] // [EDGE-old-bibo-skin-19]
    public void Corrupt_model_is_left_unreadable()
    {
        var (m, garment, _) = Scene([1, 2, 3, 4]);
        using (m)
        {
            var hop = HopFor(m);
            var outcome = Stage(new FakeIo(), hop).Run(InputsFor(m, garment), () => true, false);
            Assert.Equal("unreadable", Assert.Single(outcome.Left).Reason);
            Assert.Empty(outcome.Changed);
            Assert.Equal(0, hop.Resolves);
        }
    }

    [Fact] // [AC-old-bibo-skin-5]
    public void Fix_now_clears_declines_then_plans()
    {
        var (m, garment, _) = Scene();
        using (m)
        {
            var root = m.Mod("Old Top");
            var stage = Stage(new FakeIo(), HopFor(m));
            Assert.Single(stage.Run(InputsFor(m, garment), () => true, false).Changed);
            OldBiboSkinWriter.RevertOrForget(root, ModelRel, decline: true, out _);
            Assert.True(OldBiboSkinWriter.IsDeclined(root, ModelRel));

            var again = stage.Run(InputsFor(m, garment), () => true, false);
            Assert.Equal("declined", Assert.Single(again.Left).Reason);

            var fixedNow = stage.Run(InputsFor(m, garment), () => true, fixNow: true);
            Assert.Single(fixedNow.Changed);
            Assert.False(OldBiboSkinWriter.IsDeclined(root, ModelRel));
        }
    }

    // ── the wearer's race, not the model's (review 1, finding 1) ───────────

    private const string MiqoB = "chara/human/c0801/obj/body/b0001/material/v0001/mt_c0801b0001_b.mtrl";
    private const string MiqoBibo = "chara/human/c0801/obj/body/b0001/material/v0001/mt_c0801b0001_bibo.mtrl";

    [Fact] // [AC-old-bibo-skin-4] [EDGE-old-bibo-skin-22]
    public void Wearer_of_another_race_needs_her_own_races_bibo()
    {
        var (m, _, _) = Scene();
        using (m)
        {
            // A Miqo'te woman on a mod that ships only c0201: the game draws c0801's _b, not c0201's.
            var ask = AskFor(SceneCandidate(m), [MiqoB]);
            var pair = Assert.Single(ask.Drawn[OldBiboSkinKit.SkinB]);
            Assert.Equal((MiqoB, MiqoBibo), pair);

            var hop = HopFor(m);                       // c0201's _b and _bibo served, as before
            hop.Answers[MiqoB] = m.File("Bibo", "b.mtrl");
            Assert.Equal(Left.BiboNotServed, GateOf(m, hop, SceneCandidate(m), [MiqoB]).Reason);

            hop.Answers[MiqoBibo] = m.File("Bibo", "bibo.mtrl");
            Assert.Null(GateOf(m, hop, SceneCandidate(m), [MiqoB]).Reason);
        }
    }

    [Fact] // [EDGE-old-bibo-skin-22]
    public void Race_probes_cover_every_womens_race()
    {
        var ask = AskFor(Candidate(), []);
        foreach (var race in new[] { "0201", "0401", "0601", "0801", "1001", "1201", "1401", "1601", "1801" })
            Assert.Contains(ask.Probes, p => p.B.Contains($"/c{race}/"));
        Assert.DoesNotContain(ask.Probes, p => p.B.Contains("/c0101/"));

        // A race the mod never redirects at but that loads a _b without a _bibo: shared-path.
        var (m, _, _) = Scene();
        using (m)
        {
            var hop = HopFor(m);
            hop.Answers[SkinPath("1401", "0001", 1, "b")] = m.File("Bibo", "b.mtrl");
            Assert.Equal(Left.SharedPath, GateOf(m, hop, SceneCandidate(m)).Reason);
        }
    }

    [Fact] // [AC-old-bibo-skin-4] [EDGE-old-bibo-skin-23]
    public void Every_drawn_pair_owner_is_judged_in_other_collections()
    {
        var (m, _, _) = Scene();
        using (m)
        {
            // Two wearer races drawn: c0201's _bibo from "Bibo", c0801's from a second body mod, "Miqo Bibo".
            m.Add("Miqo Bibo", new Dictionary<string, byte[]> { ["b.mtrl"] = [1], ["bibo.mtrl"] = [2] },
                  new Dictionary<string, string> { [MiqoB] = "b.mtrl", [MiqoBibo] = "bibo.mtrl" });
            var hop = HopFor(m);
            hop.Answers[MiqoB] = m.File("Miqo Bibo", "b.mtrl");
            hop.Answers[MiqoBibo] = m.File("Miqo Bibo", "bibo.mtrl");
            string[] drawn = [BPath, MiqoB];
            Assert.Equal(2, AskFor(SceneCandidate(m), drawn).Drawn[OldBiboSkinKit.SkinB].Count);
            Assert.Null(GateOf(m, hop, SceneCandidate(m), drawn).Reason);

            // Another collection enables the garment and the first owner, but not the second.
            hop.CollectionList![Other] = "Other";
            hop.Settings[(Other, "Old Top")] = FakeHop.On();
            hop.Settings[(Other, "Bibo")] = FakeHop.On();
            Assert.Equal(Left.OtherCollections, GateOf(m, hop, SceneCandidate(m), drawn).Reason);

            hop.Settings[(Other, "Miqo Bibo")] = FakeHop.On();
            Assert.Null(GateOf(m, hop, SceneCandidate(m), drawn).Reason);
        }
    }

    [Fact] // [AC-old-bibo-skin-4] [EDGE-old-bibo-skin-23]
    public void Bibo_served_through_a_swap_refuses_when_another_collection_enables_the_garment()
    {
        var (m, _, _) = Scene();
        using (m)
        {
            const string target = "chara/human/c0201/obj/body/b0001/material/v0002/mt_c0201b0001_bibo.mtrl";
            var hop = HopFor(m);
            hop.Answers[BiboPath] = target;
            hop.Answers[target] = m.File("Bibo", "bibo.mtrl");
            var g = GateOf(m, hop, SceneCandidate(m));
            Assert.Null(g.Reason);
            Assert.True(g.ServedByName[OldBiboSkinKit.SkinB].Swapped);

            hop.CollectionList![Other] = "Other";
            hop.Settings[(Other, "Old Top")] = FakeHop.On();
            hop.Settings[(Other, "Bibo")] = FakeHop.On();
            Assert.Equal(Left.OtherCollections, GateOf(m, hop, SceneCandidate(m)).Reason);
        }
    }
}
