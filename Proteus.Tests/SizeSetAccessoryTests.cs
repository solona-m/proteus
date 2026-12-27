extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Codes = Proteus.Services.SizeSetRefit.Codes;
using Outcome = Proteus.Services.SizeSetRefit.AccessoryOutcome;

namespace Proteus.Tests;

/// <summary>
/// The size set's pieces worn on the wrists slot: which are garments to size (<see cref="AccessoryCover.ShareAboveForearm"/>)
/// and how they are run. Against hand-built models; the real measurement and Alter's harness are in
/// <see cref="SizeSetFallingAlterLocalTests"/>.
/// </summary>
public class SizeSetAccessoryTests
{
    private const string Skin = "/mt_c0201b0001_bibo.mtrl";
    private const string Cloth = "/mt_c0201a0097_wrs_a.mtrl";

    // One three-vertex patch of body skin per bone mix, 100 apart: what each test's cloth lies on.
    private static readonly (string Bone, float W)[][] Patches =
    [
        [("j_sebo_b", 1f)],                       // 0: torso
        [("j_ude_a_l", 1f)],                      // 100: upper arm
        [("n_hhiji_l", 1f)],                      // 200: elbow
        [("j_ude_b_l", 1f)],                      // 300: forearm
        [("n_hte_l", 1f)],                        // 400: wrist twist
        [("j_ude_b_l", 0.6f), ("j_ude_a_l", 0.4f)], // 500: mostly forearm
        [("j_ude_b_l", 0.4f), ("j_ude_a_l", 0.6f)], // 600: mostly upper arm
    ];

    private const int Vertices = 21;

    private static (string, float)[] Renamed((string Bone, float W)[] weights)
        => weights.Select(w => (w.Bone.StartsWith("j_sebo", StringComparison.Ordinal) ? w.Bone : "x_arm_l", w.W)).ToArray();

    private static (ModelParts Parts, XivLiveMesh.SkinnedMesh Skin) Body(Func<(string, float)[], (string, float)[]>? rename = null,
                                                                       int extra = 0)
    {
        var bytes = BodyBytes(rename, extra);
        return (ModelPartReader.Read(bytes)!, ModelSkinReader.Read(bytes, null, null)!);
    }

    private static byte[] BodyBytes(Func<(string, float)[], (string, float)[]>? rename = null, int extra = 0)
    {
        var subs = Patches.Select((w, i) => new SyntheticModel.Sub(0, TrianglesPerIsland: 1, OffsetX: i * 100f,
                                                                   Weights: rename?.Invoke(w) ?? w))
                          .Concat(Enumerable.Range(0, extra).Select(i => new SyntheticModel.Sub(
                                      0, TrianglesPerIsland: 1, OffsetX: 1000f + i * 100f, Weights: [("j_sebo_b", 1f)])))
                          .ToArray();
        return SyntheticModel.Build([], new SyntheticModel.Mesh(Skin, subs));
    }

    /// <summary>Cloth lying on the patches at <paramref name="at"/> (each a multiple of 100).</summary>
    private static ModelParts ClothOn(params int[] at) => ModelPartReader.Read(ClothBytes(at))!;

    private static byte[] ClothBytes(params int[] at) => ClothBytes(null, at);

    /// <summary>Cloth on the patches at <paramref name="at"/>, rigged to <paramref name="weights"/> when given.</summary>
    private static byte[] ClothBytes((string Bone, float W)[]? weights, params int[] at)
        => SyntheticModel.Build([], new SyntheticModel.Mesh(
               Cloth, at.Select(x => new SyntheticModel.Sub(0, TrianglesPerIsland: 1, OffsetX: x, Weights: weights)).ToArray()));

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-4")]
    [Trait("Plan", "AC-refit-ends-accessories-5")]
    [Trait("Plan", "EDGE-refit-ends-accessories-31")]
    [Trait("Plan", "EDGE-refit-ends-accessories-32")]
    public void ShareAboveForearm_counts_only_cover_off_the_forearm() // [AC-refit-ends-accessories-4] [AC-refit-ends-accessories-5] [EDGE-refit-ends-accessories-31] [EDGE-refit-ends-accessories-32]
    {
        var (body, skin) = Body();
        Assert.Equal(Vertices, body.Positions.Length / 3);

        // A bracelet: round the elbow, forearm and wrist. Share counts it; off the forearm, nothing.
        var ring = ClothOn(200, 300, 400);
        Assert.Equal(9f / Vertices, AccessoryCover.Share(ring, body), 4);
        Assert.Equal(0f, AccessoryCover.ShareAboveForearm(ring, body, skin, chest: true));

        // A harness: over the torso and upper arm. Every covered vertex counts.
        var harness = ClothOn(0, 100);
        Assert.Equal(6f / Vertices, AccessoryCover.Share(harness, body), 4);
        Assert.Equal(AccessoryCover.Share(harness, body), AccessoryCover.ShareAboveForearm(harness, body, skin, chest: true));

        // 60% forearm is the forearm's; 40% is not.
        Assert.Equal(0f, AccessoryCover.ShareAboveForearm(ClothOn(500), body, skin, chest: true));
        Assert.Equal(3f / Vertices, AccessoryCover.ShareAboveForearm(ClothOn(600), body, skin, chest: true), 4);

        Assert.True(AccessoryCover.IsForearmOrHand("j_ude_b_l"));
        Assert.True(AccessoryCover.IsForearmOrHand("n_hhiji_r"));
        Assert.True(AccessoryCover.IsForearmOrHand("n_hte_l"));
        Assert.True(AccessoryCover.IsForearmOrHand("j_te_l"));
        Assert.True(AccessoryCover.IsForearmOrHand("iv_hito_a_l"));
        foreach (string bone in new[] { "j_ude_a_l", "n_hkata_l", "j_sako_l", "j_sebo_c", "j_kosi" })
            Assert.False(AccessoryCover.IsForearmOrHand(bone), bone);
        Assert.Equal(BodyRetarget.EndShare, AccessoryCover.ForearmShare);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-31")]
    public void ShareAboveForearm_is_zero_without_the_bodys_weights() // [EDGE-refit-ends-accessories-31]
    {
        var (body, _) = Body();
        var harness = ClothOn(0, 100);
        Assert.True(AccessoryCover.Share(harness, body) > 0f);
        var notes = new List<string>();
        Assert.Equal(0f, AccessoryCover.ShareAboveForearm(harness, body, null, chest: true, notes.Add));
        Assert.Contains(notes, n => n.Contains("could not be read"));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-31")]
    public void ShareAboveForearm_is_zero_when_the_weights_do_not_match_the_body() // [EDGE-refit-ends-accessories-31]
    {
        var (body, _) = Body();
        var (_, longer) = Body(extra: 1);
        var harness = ClothOn(0, 100);
        var notes = new List<string>();
        Assert.Equal(0f, AccessoryCover.ShareAboveForearm(harness, body, longer, chest: true, notes.Add));
        Assert.Contains(notes, n => n.Contains("do not match"));

        var (bigger, _) = Body(extra: 1);
        var (_, shorter) = Body();
        notes.Clear();
        Assert.Equal(0f, AccessoryCover.ShareAboveForearm(harness, bigger, shorter, chest: true, notes.Add));
        Assert.Contains(notes, n => n.Contains("do not match"));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-31")]
    public void ShareAboveForearm_is_zero_on_a_chest_with_no_forearm() // [EDGE-refit-ends-accessories-31]
    {
        var (body, skin) = Body(Renamed);
        var ring = ClothOn(200, 300, 400);
        var notes = new List<string>();
        Assert.Equal(0f, AccessoryCover.ShareAboveForearm(ring, body, skin, chest: true, notes.Add));
        Assert.Contains(notes, n => n.Contains("no forearm found"));

        // A legs body has no forearm bones at all: measured, never refused for it.
        notes.Clear();
        Assert.Equal(AccessoryCover.Share(ring, body), AccessoryCover.ShareAboveForearm(ring, body, skin, chest: false, notes.Add));
        Assert.Empty(notes);
    }

    // ── pieces, runs and wiring ────────────────────────────────────────────────────────────────────────────────

    private const string Wrists = "chara/accessory/a0097/model/c0201a0097_wrs.mdl";
    private const string MensWrists = "chara/accessory/a0097/model/c0101a0097_wrs.mdl";
    private const string Top = "chara/equipment/e6000/model/c0201e6000_top.mdl";
    private const string Shoe = "chara/equipment/e6000/model/c0201e6000_sho.mdl";

    private static readonly IPluginLog Log = Substitute.For<IPluginLog>();

    private static string Temp(string what)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"proteus-{what}-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Json(IEnumerable<(string GamePath, string File)> files)
        => "{ " + string.Join(", ", files.Select(f => $"\"{f.GamePath}\": \"{f.File.Replace("\\", "\\\\")}\"")) + " }";

    /// <summary>A v4 mod: its default files, and groups of (name, type, options of (name, files)). Writes each file given
    /// bytes for; the others are left absent (only the manifest is read).</summary>
    private static string Mod(IEnumerable<(string GamePath, string File)> defaults,
                              IEnumerable<(string Name, string Type, (string Name, (string GamePath, string File)[] Files)[] Options)>? groups = null,
                              IReadOnlyDictionary<string, byte[]>? content = null)
    {
        string root = Temp("sizeset-acc");
        string groupsJson = string.Join(", ", (groups ?? []).Select(g =>
            $"{{ \"Version\": 0, \"Name\": \"{g.Name}\", \"Type\": \"{g.Type}\", \"Priority\": 0, \"DefaultSettings\": 0, "
            + "\"Options\": [ " + string.Join(", ", g.Options.Select(o => $"{{ \"Name\": \"{o.Name}\", \"Files\": {Json(o.Files)} }}"))
            + " ] }"));
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile),
            $"{{ \"FileVersion\": 4, \"Name\": \"Outfit\", \"DefaultData\": {{ \"Files\": {Json(defaults)}, \"FileSwaps\": {{}}, "
            + $"\"Manipulations\": [] }}, \"Groups\": [ {groupsJson} ] }}");
        foreach (var (rel, bytes) in content ?? new Dictionary<string, byte[]>())
        {
            string path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }
        return root;
    }

    /// <summary>A Rue body mod holding only the table's first chest size, written as the skinned body above (torso, upper
    /// arm, forearm and wrist patches) — or, <paramref name="legsOnly"/>, only its first legs size, unwritten.</summary>
    /// <param name="withLegs">Also its first legs size, written as the same body.</param>
    /// <param name="yas">Its YAS chest table's first size instead.</param>
    /// <param name="unwritten">The chest size listed but no file written.</param>
    /// <param name="rename">Rename the body's bones as <see cref="BodyBytes"/> does.</param>
    /// <param name="chestBytes">The chest written instead of <see cref="BodyBytes"/>.</param>
    private static BodyModIndex.Entry RueBody(string dir, bool legsOnly = false, bool withLegs = false, bool yas = false,
                                              bool unwritten = false,
                                              Func<(string, float)[], (string, float)[]>? rename = null,
                                              byte[]? chestBytes = null)
    {
        var options = new List<BodyOption>();
        void Add(string slot, bool write)
        {
            var size = SupportedBodies.Of("rue", slot, slot == "_top" && yas)!.Sizes[0];
            if (write)
            {
                string path = Path.Combine(dir, size.Rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, slot == "_top" && chestBytes != null ? chestBytes : BodyBytes(rename));
            }
            options.Add(new BodyOption("Size", "", size.Name, size.Rel, $"chara/equipment/e0000/model/c0201e0000{slot}.mdl", slot));
        }
        if (legsOnly) Add("_dwn", false);
        else
        {
            Add("_top", !unwritten);
            if (withLegs) Add("_dwn", true);
        }
        return new BodyModIndex.Entry(dir, "Rue Test", new BodySizeCatalog(dir, options));
    }

    /// <summary>The first chest size's name of the Rue table <see cref="RueBody"/> writes.</summary>
    private static string RueFirst(bool yas = false) => SupportedBodies.Of("rue", "_top", yas)!.Sizes[0].Name;

    private static (SizeSetRefit.RunLog Log, int Made) Run(string root, IReadOnlyList<BodyModIndex.Entry> bodies,
                                                           string? madeOn = null, string? madeOnSize = null,
                                                           IPluginLog? log = null)
    {
        var runLog = new SizeSetRefit.RunLog();
        int made = SizeSetRefit.Run(new SizeSetRefit.Request(root, ["rue"], false, false, bodies, MadeOn: madeOn,
                                                             MadeOnSize: madeOnSize, Accessories: true), runLog,
                                    null, log ?? Log, _ => { }, default);
        return (runLog, made);
    }

    private static void Delete(params string[] dirs)
    {
        foreach (string dir in dirs)
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-4")]
    [Trait("Plan", "EDGE-refit-ends-accessories-18")]
    public void Wrists_models_are_pieces_only_when_asked() // [AC-refit-ends-accessories-4] [EDGE-refit-ends-accessories-18]
    {
        const string Upper = "chara/accessory/a0098/model/C0201A0098_WRS.MDL";
        string root = Mod([(Top, "top.mdl"), (Shoe, "shoe.mdl"), (Wrists, "wrs.mdl"), (MensWrists, "wrs_m.mdl"), (Upper, "upper.mdl"),
                           ("chara/accessory/a0097/model/c1501a0097_wrs.mdl", "x.mdl"),
                           ("chara/accessory/a0021/model/c0201a0021_nek.mdl", "nek.mdl"),
                           ("chara/accessory/a0021/model/c0201a0021_ear.mdl", "ear.mdl"),
                           ("chara/accessory/a0021/model/c0201a0021_rir.mdl", "rir.mdl"),
                           ("chara/accessory/a0021/model/c0201a0021_ril.mdl", "ril.mdl")]);
        try
        {
            var pieces = SizeSetRefit.PiecesOf(root, includeAccessories: true);
            var wrists = pieces.Where(p => p.Slot == "_wrs").ToList();
            Assert.Equal(new[] { Wrists, MensWrists, Upper }.Order(StringComparer.OrdinalIgnoreCase),
                         wrists.Select(p => p.GamePath).Order(StringComparer.OrdinalIgnoreCase));
            Assert.Equal("0101", wrists.Single(p => p.GamePath == MensWrists).Race);
            Assert.Equal("0201", wrists.Single(p => p.GamePath == Upper).Race);
            Assert.Equal(["_top", "_sho", "_wrs", "_wrs", "_wrs"], pieces.Select(p => p.Slot));
            Assert.All(wrists, p => Assert.False(p.Unpaired || p.FollowsChest || p.FollowsLegs));

            var before = SizeSetRefit.PiecesOf(root);
            Assert.Equal(["_top", "_sho"], before.Select(p => p.Slot));
            Assert.Equal(before.Select(Shown), pieces.Where(p => p.Slot != "_wrs").Select(Shown));
        }
        finally
        {
            Delete(root);
        }
    }

    /// <summary>Everything a piece record says, its options included, as one comparable line.</summary>
    private static string Shown(SizeSetRefit.Piece p)
        => $"{p.GamePath}|{p.Slot}|{p.Group}|{p.GroupName}|{p.Label}|{p.Race}|{p.Unpaired}|{p.FollowsChest}|{p.FollowsLegs}|"
           + string.Join(",", p.Options.Select(o => $"{o.Option}={o.File}"));

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-3")]
    [Trait("Plan", "AC-refit-ends-accessories-7")]
    public void A_glove_or_shoe_beside_a_wrists_model_is_read_as_before() // [AC-refit-ends-accessories-3] [AC-refit-ends-accessories-7]
    {
        const string Glove = "chara/equipment/e6000/model/c0201e6000_glv.mdl";
        string root = Mod([], [("Hands", "Single", [("Gloves", [(Glove, "g/glv.mdl"), (Wrists, "g/wrs.mdl")]),
                                                     ("Bare", [(Glove, "b/glv.mdl")])]),
                               ("Feet", "Single", [("Shoes", [(Shoe, "s/sho.mdl"), (Wrists, "s/wrs.mdl")]),
                                                    ("Boots", [(Shoe, "b/sho.mdl")])])]);
        try
        {
            var with = SizeSetRefit.PiecesOf(root, includeAccessories: true);
            var without = SizeSetRefit.PiecesOf(root);
            Assert.Equal(without.Select(Shown), with.Where(p => p.Slot != "_wrs").Select(Shown));
            Assert.All(with.Where(p => p.Slot != "_wrs"), p => Assert.False(p.Unpaired, p.GamePath));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-11")]
    public void AccessorySource_prefers_its_own_options_piece_then_the_outfits() // [EDGE-refit-ends-accessories-11]
    {
        static AutoRefitDecisions.Pick Pick(string dir, BodySizeMatch.Confidence confidence = BodySizeMatch.Confidence.Likely)
            => new(dir, new BodyOption("Size", "", "S", "s.mdl", "chara/equipment/e0000/model/c0201e0000_top.mdl", "_top"),
                   confidence, false);
        var own = new SiblingPiece.Candidate(Top, "own.mdl", "Outfit / A");
        var other = new SiblingPiece.Candidate(Top, "other.mdl", "Outfit / B");
        var outfit = new SiblingPiece.Candidate(Top, "outfit.mdl", "");
        var readings = new Dictionary<string, AutoRefitDecisions.Pick?>
        {
            ["own.mdl"] = Pick("own body"), ["other.mdl"] = Pick("other body"), ["outfit.mdl"] = Pick("outfit body"),
        };
        var asked = new List<string>();
        AutoRefitDecisions.Pick? Read(SiblingPiece.Candidate c)
        {
            asked.Add(c.File);
            return readings[c.File];
        }
        var notes = new List<string>();

        // Its own option's piece wins; the outfit's is never read.
        Assert.Equal("own body", SizeSetRefit.AccessorySource([own], () => outfit, Read, "chest", notes.Add)!.Dir);
        Assert.Equal(["own.mdl"], asked);

        // Its own pieces disagree, or read unclearly: the outfit's.
        Assert.Equal("outfit body", SizeSetRefit.AccessorySource([own, other], () => outfit, Read, "chest", notes.Add)!.Dir);
        readings["own.mdl"] = Pick("own body", BodySizeMatch.Confidence.Ambiguous);
        Assert.Equal("outfit body", SizeSetRefit.AccessorySource([own], () => outfit, Read, "chest", notes.Add)!.Dir);

        // None of its own: the outfit's; none read clearly: no source.
        Assert.Equal("outfit body", SizeSetRefit.AccessorySource([], () => outfit, Read, "chest", notes.Add)!.Dir);
        Assert.Null(SizeSetRefit.AccessorySource([own], () => null, Read, "chest", notes.Add));
        readings["outfit.mdl"] = null;
        Assert.Null(SizeSetRefit.AccessorySource([], () => outfit, Read, "chest", notes.Add));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-32")]
    public void A_bracelet_beside_a_chest_is_not_a_garment() // [EDGE-refit-ends-accessories-32]
    {
        string bodyDir = Temp("rue");
        string ring = Mod([(Top, "top.mdl"), (Wrists, "wrs.mdl")],
                          content: new Dictionary<string, byte[]> { ["top.mdl"] = BodyBytes(), ["wrs.mdl"] = ClothBytes(200, 300, 400) });
        try
        {
            // A chest in its own option: the bar is the same, and a bracelet's cover is all on the forearm.
            var (log, made) = Run(ring, [RueBody(bodyDir)]);
            Assert.Equal(0, made);
            Assert.Equal(Codes.NotAGarment, log.Sizes.Single(s => s.GamePath == Wrists).ReasonCode);
            string label = SizeSetRefit.PiecesOf(ring, includeAccessories: true).Single(p => p.GamePath == Wrists).Label;
            Assert.DoesNotContain(string.Format(Strings.SizeSet.UnreadableFmt, label), log.Notes);
        }
        finally
        {
            Delete(bodyDir, ring);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-16")]
    public void A_mens_wrists_piece_with_womens_bodies_only_is_left_quietly() // [EDGE-refit-ends-accessories-16]
    {
        string bodyDir = Temp("rue");
        string root = Mod([(MensWrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(0, 100) });
        try
        {
            var (log, made) = Run(root, [RueBody(bodyDir)]);
            Assert.Equal(0, made);
            Assert.Equal(Codes.NoBodyForRace, log.Sizes.Single(s => s.GamePath == MensWrists).ReasonCode);
            Assert.Empty(log.Notes);
        }
        finally
        {
            Delete(bodyDir, root);
        }
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-6")]
    public void A_wrists_piece_in_a_group_with_a_chest_is_unpaired() // [AC-refit-ends-accessories-6]
    {
        string root = Mod([], [("Size", "Single", [("S", [(Top, "s/top.mdl"), (Wrists, "s/wrs.mdl")]),
                                                    ("M", [(Top, "m/top.mdl"), (Wrists, "m/wrs.mdl")])])]);
        try
        {
            var wrists = SizeSetRefit.PiecesOf(root, includeAccessories: true).Single(p => p.Slot == "_wrs");
            Assert.True(wrists.Unpaired);
            Assert.False(wrists.FollowsChest);

            var (log, made) = Run(root, []);
            var outcome = log.Sizes.Single(s => s.GamePath == Wrists);
            Assert.Equal(Codes.Unpaired, outcome.ReasonCode);
            Assert.Contains(string.Format(Strings.SizeSet.UnpairedFmt, wrists.Label), log.Notes);
            Assert.Equal(0, made);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-4")]
    [Trait("Plan", "EDGE-refit-ends-accessories-9")]
    [Trait("Plan", "EDGE-refit-ends-accessories-10")]
    public void OutfitPiece_is_the_only_one_file_piece_of_the_part() // [AC-refit-ends-accessories-4] [EDGE-refit-ends-accessories-9] [EDGE-refit-ends-accessories-10]
    {
        static SizeSetRefit.Piece P(string gamePath, params string[] files)
            => new(gamePath, SizeSetRefit.PieceSlotOf(gamePath)!, files.Length > 1 ? "Size" : null,
                   files.Select((f, i) => (files.Length > 1 ? (string?)$"O{i}" : null, f)).ToList(), "label", "group",
                   BodySizeCatalog.RaceOf(gamePath)!);
        var wrists = P(Wrists, "wrs.mdl");
        var top = P(Top, "top.mdl");
        var candidate = SizeSetRefit.OutfitPiece([top, wrists], wrists, "_top");
        Assert.Equal((Top, "top.mdl", ""), (candidate!.GamePath, candidate.File, candidate.Source));
        Assert.Null(SizeSetRefit.OutfitPiece([top, wrists], wrists, "_dwn"));

        Assert.Null(SizeSetRefit.OutfitPiece([P(Top, "s.mdl", "m.mdl"), wrists], wrists, "_top"));
        Assert.Equal("top.mdl", SizeSetRefit.OutfitPiece([P(Top, "top.mdl", "TOP.mdl"), wrists], wrists, "_top")!.File);
        Assert.Null(SizeSetRefit.OutfitPiece([top, P("chara/equipment/e6001/model/c0201e6001_top.mdl", "b.mdl"), wrists], wrists, "_top"));
        Assert.Null(SizeSetRefit.OutfitPiece([P("chara/equipment/e6000/model/c0101e6000_top.mdl", "m.mdl"), wrists], wrists, "_top"));
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-5")]
    [Trait("Plan", "AC-refit-ends-accessories-6")]
    [Trait("Plan", "EDGE-refit-ends-accessories-11")]
    [Trait("Plan", "EDGE-refit-ends-accessories-12")]
    [Trait("Plan", "EDGE-refit-ends-accessories-13")]
    [Trait("Plan", "EDGE-refit-ends-accessories-14")]
    [Trait("Plan", "EDGE-refit-ends-accessories-29")]
    public void AccessoryVerdict_applies_the_right_threshold_and_source_rules() // [AC-refit-ends-accessories-5] [AC-refit-ends-accessories-6] [EDGE-refit-ends-accessories-11] [EDGE-refit-ends-accessories-12] [EDGE-refit-ends-accessories-13] [EDGE-refit-ends-accessories-14] [EDGE-refit-ends-accessories-29]
    {
        var option = new BodyOption("Size", "", "S", "s.mdl", "chara/equipment/e0000/model/c0201e0000_top.mdl", "_top");
        var pick = new AutoRefitDecisions.Pick("body", option, BodySizeMatch.Confidence.Likely, false);
        AutoRefitDecisions.Pick? Has(string _) => pick;
        AutoRefitDecisions.Pick? None(string _) => null;
        float at = AccessoryCover.SizeSetGarment;
        Assert.True(at > 0.01f && at < 0.0842f);

        Assert.Equal((Outcome.Size, "_top"), SizeSetRefit.AccessoryVerdict(new(at, 0), Has, _ => true));
        Assert.Equal((Outcome.NotAGarment, null), SizeSetRefit.AccessoryVerdict(new(at * 0.9f, 0), Has, _ => true));
        Assert.Equal((Outcome.Size, "_dwn"), SizeSetRefit.AccessoryVerdict(new(0, at), Has, _ => true));
        Assert.Equal((Outcome.BothParts, null), SizeSetRefit.AccessoryVerdict(new(at, at), Has, _ => true));
        Assert.Equal((Outcome.NoSource, "_top"), SizeSetRefit.AccessoryVerdict(new(at, 0), None, _ => true));
        Assert.Equal((Outcome.OffBody, "_top"), SizeSetRefit.AccessoryVerdict(new(at, 0), Has, _ => false));
        Assert.Equal((Outcome.NotAGarment, null), SizeSetRefit.AccessoryVerdict(new(0, 0), None, _ => false));
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-6")]
    [Trait("Plan", "EDGE-refit-ends-accessories-9")]
    [Trait("Plan", "EDGE-refit-ends-accessories-24")]
    [Trait("Plan", "EDGE-refit-ends-accessories-30")]
    [Trait("Plan", "AC-wrists-jacket-made-on-6")]
    public void A_readable_lone_wrists_garment_with_no_source_is_noted() // [AC-refit-ends-accessories-6] [EDGE-refit-ends-accessories-9] [EDGE-refit-ends-accessories-24] [EDGE-refit-ends-accessories-30]
    {
        string bodyDir = Temp("rue"), legsDir = Temp("rue-legs");
        string harness = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(0, 100) });
        string ring = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(300, 400) });
        try
        {
            var rue = RueBody(bodyDir);
            var request = new SizeSetRefit.Request(harness, ["rue"], false, false, [rue], Accessories: true);
            Assert.Equal(rue.Catalog.PathOf(rue.Catalog.Options[0]), SizeSetRefit.AccessoryStandIn(request, "_top", "0201")!.Value.Path);

            var (log, made) = Run(harness, [rue]);
            var label = SizeSetRefit.PiecesOf(harness, includeAccessories: true).Single().Label;
            Assert.Equal(0, made);
            Assert.Equal([string.Format(Strings.SizeSet.UnreadableFmt, label)], log.Notes);
            Assert.Equal(Codes.Unreadable, log.Sizes.Single().ReasonCode);
            Assert.Equal(SizeSetRefit.Summary.SeeLeftOut, SizeSetRefit.Summarize(log, made));

            var (bracelet, none) = Run(ring, [rue]);
            Assert.Empty(bracelet.Notes);
            Assert.Equal(Codes.NotAGarment, bracelet.Sizes.Single().ReasonCode);
            Assert.Equal(SizeSetRefit.Summary.HadEverySize, SizeSetRefit.Summarize(bracelet, none));

            var noChest = RueBody(legsDir, legsOnly: true);
            Assert.Null(SizeSetRefit.AccessoryStandIn(request with { Bodies = [noChest] }, "_top", "0201"));
            var (bare, _) = Run(harness, [noChest]);
            Assert.Equal(Codes.NotAGarment, bare.Sizes.Single().ReasonCode);
        }
        finally
        {
            Delete(bodyDir, legsDir, harness, ring);
        }
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-5")]
    public void A_bracelet_counts_as_nothing_to_do() // [AC-refit-ends-accessories-5]
    {
        var piece = new SizeSetRefit.Piece(Wrists, "_wrs", null, [(null, "wrs.mdl")], "label", "group", "0201");
        var log = new SizeSetRefit.RunLog();
        log.Add(piece, SizeSetRefit.SizeStatus.Skipped, Codes.NotAGarment, "not a garment");
        log.Add(piece, SizeSetRefit.SizeStatus.Skipped, Codes.AlreadyThere, "already there");
        Assert.Equal(SizeSetRefit.Summary.HadEverySize, SizeSetRefit.Summarize(log, 0));
        Assert.Contains(Codes.NotAGarment, SizeSetRefit.NothingToDo);
        Assert.DoesNotContain(Codes.AccessoryLeftOut, SizeSetRefit.NothingToDo);
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-7")]
    [Trait("Plan", "EDGE-refit-ends-accessories-20")]
    [Trait("Plan", "AC-wrists-jacket-made-on-6")]
    public void The_studio_never_sizes_accessories_and_the_flag_turns_them_off() // [AC-refit-ends-accessories-7] [EDGE-refit-ends-accessories-20]
    {
        var prepared = SizeSetLaunch.Prepare(new Dictionary<string, string>(), @"C:\mods", _ => null, @"C:\mods\Outfit", ["rue"],
                                             true, false, true, false, false, null, "retired", _ => null, Log);
        Assert.False(prepared.Request.Accessories);
        Assert.False(new SizeSetRefit.Request("mod", [], true, false, []).Accessories);
        var inputs = new SizeSetBatch.Inputs("mod", "mods", ["rue"], false, true, _ => null, null, Log);
        Assert.False(inputs.Accessories);

        string root = Mod([(Top, "top.mdl"), (Shoe, "shoe.mdl"), (Wrists, "wrs.mdl")]);
        try
        {
            Assert.DoesNotContain(SizeSetRefit.ReadPieces(root, null, ends: true).Pieces, p => p.Slot == "_wrs");
            var noEnds = SizeSetRefit.ReadPieces(root, null, ends: false, accessories: true);
            Assert.Contains(noEnds.Pieces, p => p.Slot == "_wrs");
            Assert.DoesNotContain(noEnds.Pieces, p => p.Slot == "_sho");
            Assert.DoesNotContain(noEnds.EndsLeftOut, p => p.Slot == "_wrs");
        }
        finally
        {
            Delete(root);
        }

        var last = RefitCli::Proteus.Refit.Program.Parse(["--size-set", "x", "--men", "--no-accessories"]);
        Assert.Equal("", last["no-accessories"]);
        var between = RefitCli::Proteus.Refit.Program.Parse(["--size-set", "x", "--no-accessories", "--men"]);
        Assert.Equal(("", ""), (between["no-accessories"], between["men"]));
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-8")]
    [Trait("Plan", "EDGE-refit-ends-accessories-19")]
    public void A_womens_wrists_piece_gets_no_mens_version() // [AC-refit-ends-accessories-8] [EDGE-refit-ends-accessories-19]
    {
        var piece = new SizeSetRefit.Piece(Wrists, "_wrs", null, [(null, "wrs.mdl")], "label", "group", "0201");
        Assert.False(SizeSetRefit.Crossable(piece));
        Assert.Empty(SizeSetRefit.AcrossPieces([piece]));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-23")]
    public void An_unreadable_wrists_model_is_noted() // [EDGE-refit-ends-accessories-23]
    {
        string bodyDir = Temp("rue");
        string root = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = [] });
        try
        {
            var (log, made) = Run(root, [RueBody(bodyDir)]);
            Assert.Equal(0, made);
            Assert.Equal(Codes.Unreadable, log.Sizes.Single().ReasonCode);
            Assert.Single(log.Notes);
        }
        finally
        {
            Delete(bodyDir, root);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-17")]
    public void The_games_own_wrists_model_is_no_piece() // [EDGE-refit-ends-accessories-17]
    {
        var bytes = ClothBytes(0, 100);
        string root = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = bytes });
        try
        {
            Assert.Single(SizeSetRefit.PiecesOf(root, includeAccessories: true));
            Assert.Empty(SizeSetRefit.PiecesOf(root, path => path == Wrists ? bytes : null, includeAccessories: true));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-27")]
    public void KnownSlots_is_untouched() // [EDGE-refit-ends-accessories-27]
    {
        Assert.Null(BodySizeCatalog.SlotOf(Wrists));
        Assert.Equal("_wrs", SizeSetRefit.PieceSlotOf(Wrists));
        Assert.Equal("_top", SizeSetRefit.PieceSlotOf(Top));
        Assert.Null(SizeSetRefit.PieceSlotOf("chara/accessory/a0021/model/c0201a0021_nek.mdl"));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-28")]
    public void An_accessory_needs_the_chest_table() // [EDGE-refit-ends-accessories-28]
    {
        var piece = new SizeSetRefit.Piece(Wrists, "_wrs", null, [(null, "wrs.mdl")], "label", "group", "0201");
        Assert.Equal("_top", SizeSetRefit.SizeSlotOf(piece));
        Assert.Contains(("0201", "_top"), SizeSetRefit.Basis([piece]).Needs);
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-ends-accessories-15")]
    public void A_wrists_piece_with_several_models_is_left_out() // [EDGE-refit-ends-accessories-15]
    {
        string bodyDir = Temp("rue");
        string root = Mod([], [("Style", "Single", [("A", [(Wrists, "a/wrs.mdl")]), ("B", [(Wrists, "b/wrs.mdl")])])]);
        try
        {
            var (log, made) = Run(root, [RueBody(bodyDir)]);
            var outcome = log.Sizes.Single();
            Assert.Equal(Codes.AccessoryLeftOut, outcome.ReasonCode);
            Assert.Contains("several models of it (sizes or styles)", outcome.Reason);
            Assert.Empty(log.Notes);
            Assert.Equal(0, made);
        }
        finally
        {
            Delete(bodyDir, root);
        }
    }

    // ── a lone jacket on the wrists slot, placed on "Made on" ──────────────────────────────────────────────────

    /// <summary>Over the torso and both arm patches: 9 of 21 (42.9%), at least the jacket gate.</summary>
    private static readonly int[] JacketAt = [0, 100, 600];

    private static bool Logged(IPluginLog log, string text)
        => log.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IPluginLog.Information)
                                        && c.GetArguments().SelectMany(a => a is object[] many ? many : [a])
                                            .Any(a => a?.ToString()?.Contains(text, StringComparison.Ordinal) == true));

    private static int LoggedCount(IPluginLog log, string text)
        => log.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IPluginLog.Information)
                                          && c.GetArguments().SelectMany(a => a is object[] many ? many : [a])
                                              .Any(a => a?.ToString()?.Contains(text, StringComparison.Ordinal) == true));

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-1")]
    [Trait("Plan", "AC-wrists-jacket-made-on-3")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-13")]
    public void A_lone_wrists_jacket_is_placed_on_made_on_by_the_given_size() // [AC-wrists-jacket-made-on-1] [AC-wrists-jacket-made-on-3] [EDGE-wrists-jacket-made-on-13]
    {
        var (body, _) = Body();
        Assert.Equal(9f / Vertices, AccessoryCover.Share(ClothOn(JacketAt), body), 4);
        Assert.True(SizeSetRefit.CoversChest(AccessoryCover.Share(ClothOn(JacketAt), body)));

        string bodyDir = Temp("rue");
        string root = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(JacketAt) });
        try
        {
            var log = Substitute.For<IPluginLog>();
            var rue = RueBody(bodyDir);
            var (runLog, made) = Run(root, [rue], madeOn: bodyDir, madeOnSize: RueFirst(), log: log);
            string label = SizeSetRefit.PiecesOf(root, includeAccessories: true).Single().Label;
            Assert.Equal(0, made);
            var madeOnIt = runLog.Sizes.Single(s => s.ReasonCode == Codes.MadeOnIt);
            Assert.Contains(RueFirst(), madeOnIt.Option);
            Assert.All(runLog.Sizes.Where(s => s != madeOnIt), s => Assert.Equal(Codes.NoSuchSize, s.ReasonCode));
            Assert.DoesNotContain(runLog.Sizes, s => s.ReasonCode is Codes.Unreadable or Codes.NotMadeOn);
            Assert.DoesNotContain(string.Format(Strings.SizeSet.UnreadableFmt, label), runLog.Notes);
            Assert.Equal(1, LoggedCount(log, "by --made-on-size"));
            Assert.True(Logged(log, "tried on Made on as a jacket"));
        }
        finally
        {
            Delete(bodyDir, root);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-5")]
    public void A_lone_wrists_jacket_is_placed_by_its_option_name() // [EDGE-wrists-jacket-made-on-5]
    {
        string bodyDir = Temp("rue");
        string root = Mod([], [("Size", "Single", [(RueFirst(), [(Wrists, "wrs.mdl")])])],
                          new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(JacketAt) });
        try
        {
            var log = Substitute.For<IPluginLog>();
            var (runLog, _) = Run(root, [RueBody(bodyDir)], madeOn: bodyDir, madeOnSize: "XXL", log: log);
            Assert.Contains(RueFirst(), runLog.Sizes.Single(s => s.ReasonCode == Codes.MadeOnIt).Option);
            Assert.True(Logged(log, "by its name"));
            Assert.False(Logged(log, "by --made-on-size"));
        }
        finally
        {
            Delete(bodyDir, root);
        }
    }

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-6")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-20")]
    public void A_lone_harness_under_the_jacket_gate_is_not_placed() // [AC-wrists-jacket-made-on-6] [EDGE-wrists-jacket-made-on-20]
    {
        var (body, skin) = Body();
        Assert.Equal(3f / Vertices, AccessoryCover.Share(ClothOn(0), body), 4);
        Assert.False(SizeSetRefit.CoversChest(AccessoryCover.Share(ClothOn(0), body)));
        Assert.True(AccessoryCover.ShareAboveForearm(ClothOn(0), body, skin, chest: true) >= AccessoryCover.SizeSetGarment);

        string bodyDir = Temp("rue");
        string root = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(0) });
        try
        {
            var log = Substitute.For<IPluginLog>();
            var (runLog, made) = Run(root, [RueBody(bodyDir)], madeOn: bodyDir, madeOnSize: RueFirst(), log: log);
            string label = SizeSetRefit.PiecesOf(root, includeAccessories: true).Single().Label;
            Assert.Equal(0, made);
            Assert.Equal(Codes.Unreadable, runLog.Sizes.Single().ReasonCode);
            Assert.Equal([string.Format(Strings.SizeSet.UnreadableFmt, label)], runLog.Notes);
            Assert.True(Logged(log, "not a jacket, not placed on Made on"));
            Assert.False(Logged(log, "taken as"));
        }
        finally
        {
            Delete(bodyDir, root);
        }
    }

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-6")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-2")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-3")]
    public void Made_on_never_places_a_wrists_piece_beside_a_chest_piece() // [AC-wrists-jacket-made-on-6] [EDGE-wrists-jacket-made-on-2] [EDGE-wrists-jacket-made-on-3]
    {
        string bodyDir = Temp("rue");
        // The outfit's chest piece, unwritten: unreadable, and still a chest piece of the mod.
        string outfit = Mod([(Top, "top.mdl"), (Wrists, "wrs.mdl")],
                            content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(JacketAt) });
        // A chest piece in its own option, unwritten.
        string beside = Mod([], [("Style", "Single", [("A", [(Top, "a/top.mdl"), (Wrists, "a/wrs.mdl")])])],
                            new Dictionary<string, byte[]> { ["a/wrs.mdl"] = ClothBytes(JacketAt) });
        try
        {
            var rue = RueBody(bodyDir);
            foreach (string root in new[] { outfit, beside })
            {
                var log = Substitute.For<IPluginLog>();
                var (runLog, made) = Run(root, [rue], madeOn: bodyDir, madeOnSize: RueFirst(), log: log);
                var wrists = runLog.Sizes.Where(s => s.GamePath == Wrists).ToList();
                Assert.Equal(0, made);
                Assert.DoesNotContain(wrists, s => s.ReasonCode is Codes.MadeOnIt or Codes.NotMadeOn);
                // The outfit's chest: today's "couldn't tell". Beside it in one group: unpaired before any reading
                // (WristsMadeOnBody's chest-sibling rule is proved on its own in SizeSetMadeOnJacketTests).
                Assert.Contains(wrists, s => s.ReasonCode == (root == outfit ? Codes.Unreadable : Codes.Unpaired));
                Assert.False(Logged(log, "taken as"));
            }
        }
        finally
        {
            Delete(bodyDir, outfit, beside);
        }
    }

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-5")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-6")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-8")]
    public void An_unplaced_wrists_jacket_says_why_as_a_made_on_piece() // [AC-wrists-jacket-made-on-5] [EDGE-wrists-jacket-made-on-6] [EDGE-wrists-jacket-made-on-8]
    {
        string bodyDir = Temp("rue");
        string root = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(JacketAt) });
        try
        {
            var rue = RueBody(bodyDir);
            string label = SizeSetRefit.PiecesOf(root, includeAccessories: true).Single().Label;
            foreach (string? given in new[] { null, "XXL" })
            {
                var (runLog, made) = Run(root, [rue], madeOn: bodyDir, madeOnSize: given);
                Assert.Equal(0, made);
                Assert.Equal(Codes.NotMadeOn, runLog.Sizes.Single().ReasonCode);
                Assert.Equal([string.Format(Strings.SizeSet.MadeOnNoSizeNameFmt, label, "Rue Test")], runLog.Notes);
            }
        }
        finally
        {
            Delete(bodyDir, root);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-1")]
    public void Made_on_not_installed_keeps_todays_note() // [EDGE-wrists-jacket-made-on-1]
    {
        string bodyDir = Temp("rue");
        string root = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(JacketAt) });
        try
        {
            var (runLog, _) = Run(root, [RueBody(bodyDir)], madeOn: "missing body", madeOnSize: RueFirst());
            string label = SizeSetRefit.PiecesOf(root, includeAccessories: true).Single().Label;
            Assert.Equal(Codes.Unreadable, runLog.Sizes.Single().ReasonCode);
            Assert.Equal([string.Format(Strings.SizeSet.UnreadableFmt, label)], runLog.Notes);
        }
        finally
        {
            Delete(bodyDir, root);
        }
    }

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-6")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-9")]
    public void A_bracelet_with_made_on_is_still_not_a_garment() // [AC-wrists-jacket-made-on-6] [EDGE-wrists-jacket-made-on-9]
    {
        var (body, _) = Body();
        Assert.True(SizeSetRefit.CoversChest(AccessoryCover.Share(ClothOn(200, 300, 400), body)));

        string bodyDir = Temp("rue");
        string root = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(200, 300, 400) });
        try
        {
            var log = Substitute.For<IPluginLog>();
            var (runLog, made) = Run(root, [RueBody(bodyDir)], madeOn: bodyDir, madeOnSize: RueFirst(), log: log);
            Assert.Equal(0, made);
            Assert.Equal(Codes.NotAGarment, runLog.Sizes.Single().ReasonCode);
            Assert.Empty(runLog.Notes);
            Assert.Empty(runLog.Warnings);
            Assert.False(Logged(log, "taken as"));
        }
        finally
        {
            Delete(bodyDir, root);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-10")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-21")]
    public void A_placed_jacket_whose_hem_covers_the_legs_is_still_sized() // [EDGE-wrists-jacket-made-on-10] [EDGE-wrists-jacket-made-on-21]
    {
        string bodyDir = Temp("rue");
        string root = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(JacketAt) });
        try
        {
            // The legs body is the same skinned body: the cloth covers as much of it as of the chest.
            var rue = RueBody(bodyDir, withLegs: true);
            var log = Substitute.For<IPluginLog>();
            var (placed, made) = Run(root, [rue], madeOn: bodyDir, madeOnSize: RueFirst(), log: log);
            Assert.Equal(0, made);
            Assert.Contains(placed.Sizes, s => s.ReasonCode == Codes.MadeOnIt);
            Assert.DoesNotContain(placed.Sizes, s => s.ReasonCode == Codes.AccessoryLeftOut);
            Assert.True(Logged(log, "its hem on the legs rides onto each size's hips"));

            // Not placed on "Made on": covering both is left out, as before.
            var (unplaced, _) = Run(root, [rue]);
            var outcome = unplaced.Sizes.Single();
            Assert.Equal(Codes.AccessoryLeftOut, outcome.ReasonCode);
            Assert.Contains("covers both chest and legs", outcome.Reason);
        }
        finally
        {
            Delete(bodyDir, root);
        }
    }

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-1")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-10")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-21")]
    public void A_placed_jacket_is_sized_whatever_body_comes_first() // [AC-wrists-jacket-made-on-1] [EDGE-wrists-jacket-made-on-10] [EDGE-wrists-jacket-made-on-21]
    {
        string bodyDir = Temp("rue"), otherDir = Temp("bibo-legs");
        string root = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(JacketAt) });
        try
        {
            // Another table's legs body, listed first, which the jacket's cloth covers as much as the chest.
            var legs = SupportedBodies.Of("bibo", "_dwn", false)!.Sizes[0];
            string path = Path.Combine(otherDir, legs.Rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, BodyBytes());
            var other = new BodyModIndex.Entry(otherDir, "Bibo Test", new BodySizeCatalog(otherDir,
                [new BodyOption("Size", "", legs.Name, legs.Rel, "chara/equipment/e0000/model/c0201e0000_dwn.mdl", "_dwn")]));
            var rue = RueBody(bodyDir, withLegs: true);
            foreach (var bodies in new[] { new[] { rue }, new[] { other, rue } })
            {
                var log = Substitute.For<IPluginLog>();
                var (runLog, _) = Run(root, bodies, madeOn: bodyDir, madeOnSize: RueFirst(), log: log);
                Assert.Contains(runLog.Sizes, s => s.ReasonCode == Codes.MadeOnIt);
                Assert.DoesNotContain(runLog.Sizes, s => s.ReasonCode == Codes.AccessoryLeftOut);
                Assert.False(Logged(log, "(no source: a stand-in)"));
            }
        }
        finally
        {
            Delete(bodyDir, otherDir, root);
        }
    }

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-6")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-10")]
    public void A_wrists_piece_not_placed_on_made_on_over_both_parts_is_still_left_out() // [AC-wrists-jacket-made-on-6] [EDGE-wrists-jacket-made-on-10]
    {
        string bodyDir = Temp("rue");
        // A harness under the jacket gate, but over a little of the arm and the torso: both parts, past the bar.
        string harness = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(0, 100) });
        try
        {
            var (body, _) = Body();
            Assert.False(SizeSetRefit.CoversChest(AccessoryCover.Share(ClothOn(0, 100), body)));
            var rue = RueBody(bodyDir, withLegs: true);
            var (runLog, _) = Run(harness, [rue], madeOn: bodyDir, madeOnSize: RueFirst());
            Assert.Equal(Codes.AccessoryLeftOut, runLog.Sizes.Single().ReasonCode);
            Assert.Contains("covers both chest and legs", runLog.Sizes.Single().Reason);
        }
        finally
        {
            Delete(bodyDir, harness);
        }
    }

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-6")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-11")]
    public void A_jacket_whose_chest_reading_fails_is_said_as_before() // [AC-wrists-jacket-made-on-6] [EDGE-wrists-jacket-made-on-11]
    {
        string bodyDir = Temp("rue");
        string root = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(JacketAt) });
        try
        {
            // No forearm bones on the chest: its reading off the forearm fails closed to 0, so the legs decide, as
            // before — and nothing "Made on" is said or done for a piece that is not sized as the chest.
            var log = Substitute.For<IPluginLog>();
            var (runLog, made) = Run(root, [RueBody(bodyDir, withLegs: true, rename: Renamed)], madeOn: bodyDir,
                                     madeOnSize: RueFirst(), log: log);
            string label = SizeSetRefit.PiecesOf(root, includeAccessories: true).Single().Label;
            Assert.Equal(0, made);
            Assert.Equal(Codes.Unreadable, runLog.Sizes.Single().ReasonCode);
            Assert.Equal([string.Format(Strings.SizeSet.UnreadableFmt, label)], runLog.Notes);
            Assert.Empty(runLog.Warnings);
            Assert.False(Logged(log, "taken as"));
            Assert.False(Logged(log, "its hem on the legs"));
            Assert.False(Logged(log, "hips"));
        }
        finally
        {
            Delete(bodyDir, root);
        }
    }

    /// <summary>A flat square of 2·n² triangles, <paramref name="half"/> m each way about (0, 1), at depth z.</summary>
    private static (float X, float Y, float Z)[] Sheet(float half, float z, int n)
    {
        var corners = new List<(float, float, float)>();
        float step = 2 * half / n;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                float x = -half + i * step, y = 1f - half + j * step;
                corners.AddRange([(x, y, z), (x + step, y, z), (x, y + step, z)]);
                corners.AddRange([(x + step, y, z), (x + step, y + step, z), (x, y + step, z)]);
            }
        return corners.ToArray();
    }

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-5")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-19")]
    public void A_placed_jacket_inside_its_size_says_it_was_not_made_on_it() // [AC-wrists-jacket-made-on-5] [EDGE-wrists-jacket-made-on-19]
    {
        // A torso sheet (and a forearm), and the jacket's cloth over all of it 3 mm off — on whichever side is inside.
        byte[] chest = SyntheticModel.Build([], new SyntheticModel.Mesh(
            Skin, new SyntheticModel.Sub(0, Weights: [("j_sebo_b", 1f)], Corners: Sheet(0.05f, 0f, 12)),
            // A forearm patch far off, so the chest has an arm to tell the forearm by.
            new SyntheticModel.Sub(0, TrianglesPerIsland: 1, OffsetX: 1f, Weights: [("j_ude_b_l", 1f)])));
        byte[] Cloth(float z) => SyntheticModel.Build([], new SyntheticModel.Mesh(
            SizeSetAccessoryTests.Cloth, new SyntheticModel.Sub(0, Corners: Sheet(0.05f, z, 12))));
        string bodyDir = Temp("rue");
        try
        {
            var rue = RueBody(bodyDir, chestBytes: chest);
            string chestPath = rue.Catalog.PathOf(rue.Catalog.Options[0]);
            byte[] inside = new[] { -0.003f, 0.003f }.Select(Cloth)
                                .First(c => !AccessoryCover.ClearsSource(ModelPartReader.Read(c)!, chestPath));
            Assert.True(SizeSetRefit.CoversChest(AccessoryCover.Share(ModelPartReader.Read(inside)!, ModelPartReader.Read(chest)!)));

            string root = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = inside });
            try
            {
                var (runLog, made) = Run(root, [rue], madeOn: bodyDir, madeOnSize: RueFirst());
                string label = SizeSetRefit.PiecesOf(root, includeAccessories: true).Single().Label;
                Assert.Equal(0, made);
                Assert.Equal(Codes.NotMadeOn, runLog.Sizes.Single().ReasonCode);
                Assert.Equal([string.Format(Strings.SizeSet.NotMadeOnFmt, label, "Rue Test")], runLog.Notes);
            }
            finally
            {
                Delete(root);
            }
        }
        finally
        {
            Delete(bodyDir);
        }
    }

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-3")]
    [Trait("Plan", "AC-wrists-jacket-made-on-6")]
    public void A_made_on_placement_counts_only_for_a_piece_sized_as_the_chest() // [AC-wrists-jacket-made-on-3] [AC-wrists-jacket-made-on-6]
    {
        (int Body, string Why)? placed = (1, "taken as");
        Assert.Equal(placed, SizeSetRefit.ChestOnly("_top", placed));
        Assert.Null(SizeSetRefit.ChestOnly("_dwn", placed));
        Assert.Null(SizeSetRefit.ChestOnly(null, placed));
        Assert.Null(SizeSetRefit.ChestOnly<(int, string)>("_top", null));
    }

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-6")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-10")]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-21")]
    public void WristsCover_never_reads_the_legs_of_a_placed_jacket() // [AC-wrists-jacket-made-on-6] [EDGE-wrists-jacket-made-on-10] [EDGE-wrists-jacket-made-on-21]
    {
        Assert.Equal(new AccessoryCover.Cover(0.4f, 0f),
                     SizeSetRefit.WristsCover(0.4f, () => throw new InvalidOperationException("legs read"), jacket: true));
        Assert.Equal(new AccessoryCover.Cover(0.4f, 0.1f), SizeSetRefit.WristsCover(0.4f, () => 0.1f, jacket: false));
    }

    [Fact]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-12")]
    public void A_yas_rigged_wrists_jacket_is_placed_on_the_yas_table() // [EDGE-wrists-jacket-made-on-12]
    {
        string bodyDir = Temp("rue");
        string root = Mod([(Wrists, "wrs.mdl")],
                          content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes([("iv_c_mune_l", 1f)], JacketAt) });
        try
        {
            var rue = RueBody(bodyDir, yas: true);
            var (runLog, _) = Run(root, [rue], madeOn: bodyDir, madeOnSize: RueFirst(yas: true));
            var placed = runLog.Sizes.Single(s => s.ReasonCode == Codes.MadeOnIt);
            Assert.True(placed.Yas);
            Assert.Contains(RueFirst(yas: true), placed.Option);
        }
        finally
        {
            Delete(bodyDir, root);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-17")]
    public void An_unreadable_made_on_chest_is_not_measured() // [EDGE-wrists-jacket-made-on-17]
    {
        string bodyDir = Temp("rue");
        string root = Mod([(Wrists, "wrs.mdl")], content: new Dictionary<string, byte[]> { ["wrs.mdl"] = ClothBytes(JacketAt) });
        try
        {
            var log = Substitute.For<IPluginLog>();
            var (runLog, _) = Run(root, [RueBody(bodyDir, unwritten: true)], madeOn: bodyDir, madeOnSize: RueFirst(), log: log);
            Assert.Equal(Codes.NotAGarment, runLog.Sizes.Single().ReasonCode);
            Assert.True(Logged(log, "its cover not measured"));
            Assert.False(Logged(log, "taken as"));
        }
        finally
        {
            Delete(bodyDir, root);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-wrists-jacket-made-on-18")]
    public void Made_on_changes_nothing_before_the_cover_reading() // [EDGE-wrists-jacket-made-on-18]
    {
        string bodyDir = Temp("rue");
        string unpaired = Mod([], [("Body", "Single", [("A", [(Top, "a/top.mdl"), (Wrists, "a/wrs.mdl")]),
                                                      ("B", [(Top, "b/top.mdl")])])]);
        string several = Mod([], [("Style", "Single", [("A", [(Wrists, "a/wrs.mdl")]), ("B", [(Wrists, "b/wrs.mdl")])])]);
        try
        {
            var rue = RueBody(bodyDir);
            var (one, _) = Run(unpaired, [rue], madeOn: bodyDir, madeOnSize: RueFirst());
            var (other, _) = Run(unpaired, [rue]);
            Assert.Equal(other.Sizes.Where(s => s.GamePath == Wrists).Select(s => s.ReasonCode),
                         one.Sizes.Where(s => s.GamePath == Wrists).Select(s => s.ReasonCode));
            var (many, _) = Run(several, [rue], madeOn: bodyDir, madeOnSize: RueFirst());
            Assert.Equal(Codes.AccessoryLeftOut, many.Sizes.Single().ReasonCode);
            Assert.Contains("several models of it", many.Sizes.Single().Reason);
        }
        finally
        {
            Delete(bodyDir, unpaired, several);
        }
    }

    [Fact]
    [Trait("Plan", "AC-wrists-jacket-made-on-7")]
    public void Cli_usage_says_a_lone_wrists_jacket_is_placed_on_made_on() // [AC-wrists-jacket-made-on-7]
    {
        string usage = System.Text.RegularExpressions.Regex.Replace(RefitCli::Proteus.Refit.Program.Usage, @"\s+", " ");
        Assert.Contains("one covering the chest with no chest piece in the mod is, with --made-on, placed on that body's "
                        + "chest size as a glove-slot jacket is", usage);
        Assert.Contains("its hem carried onto each size's hips", usage);
    }

    [Fact]
    [Trait("Plan", "AC-refit-ends-accessories-10")]
    public void Cli_usage_says_wrists_garments_are_sized() // [AC-refit-ends-accessories-10]
    {
        string usage = System.Text.RegularExpressions.Regex.Replace(RefitCli::Proteus.Refit.Program.Usage, @"\s+", " ");
        Assert.Contains("[--no-accessories]", usage);
        Assert.Contains("a garment modded onto the wrists slot (_wrs), such as a shoulder harness on a bracelet, is sized as "
                        + "the chest or legs it covers", usage);
        Assert.Contains("--no-accessories leaves wrists pieces out", usage);
    }
}
