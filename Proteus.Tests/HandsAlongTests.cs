using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// A top's hands going along with its refit (see <see cref="RefitCore.HandsAlongPair"/>), on a synthetic arm at body scale:
/// the chest body's arm is a tube that stops in an open wrist ring at x = 0.475 m, and the new chest pulls that ring 5 mm
/// in — as Neolithe's sits against Bibo+'s — while both bodies' hands are one tube. The cuff stands 4 mm off the hand, past
/// the wrist ring, as the Oversized Sweater's does.
/// </summary>
public class HandsAlongTests : IDisposable
{
    private const float AxisY = 1.0f, ArmRadius = 0.030f, HandRadius = 0.025f, Wrist = 0.475f, Gap = 0.004f;
    private const string Race = "0201";
    private static readonly string TopGamePath = "chara/equipment/e0000/model/c0201e0000_top.mdl";
    private static readonly string GlvGamePath = "chara/equipment/e0000/model/c0201e0000_glv.mdl";

    private readonly string root = Path.Combine(Path.GetTempPath(), "proteus-hands-" + Guid.NewGuid().ToString("N"));

    public HandsAlongTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // ── geometry ──────────────────────────────────────────────────────────────

    /// <summary>A tube along +X at (y, z) = (AxisY, 0): rings every 5 mm, 16 around, uvs along and around.</summary>
    private static SyntheticModel.SurfaceMesh Tube(string material, float x0, float x1, Func<float, float> radius,
                                                   Func<Vector3, (string, float)[]> bones, float uv0 = 0f, float uv1 = 1f)
    {
        const int around = 16;
        int rings = (int)MathF.Round((x1 - x0) / 0.005f) + 1;
        var pos = new List<Vector3>();
        var nrm = new List<Vector3>();
        var uv = new List<Vector2>();
        for (int r = 0; r < rings; r++)
        {
            float x = x0 + (x1 - x0) * r / (rings - 1);
            for (int k = 0; k < around; k++)
            {
                float a = k * MathF.Tau / around;
                var n = new Vector3(0, MathF.Cos(a), MathF.Sin(a));
                pos.Add(new Vector3(x, AxisY, 0) + n * radius(x));
                nrm.Add(n);
                uv.Add(new Vector2(uv0 + (uv1 - uv0) * r / (rings - 1), (k + 0.5f) / around));
            }
        }
        var tris = new List<int>();
        for (int r = 0; r + 1 < rings; r++)
            for (int k = 0; k < around; k++)
            {
                int a = r * around + k, b = r * around + (k + 1) % around, c = a + around, d = b + around;
                tris.AddRange([a, c, b, b, c, d]);
            }
        return new SyntheticModel.SurfaceMesh(material, pos.ToArray(), nrm.ToArray(), uv.ToArray(),
                                              pos.Select(p => (((string, float)[]?)bones(p))).ToArray(), [(0u, tris.ToArray())]);
    }

    /// <summary>The chest body's arm, its last 5 mm pulled <paramref name="pull"/> in.</summary>
    private static byte[] Chest(float pull)
        => SyntheticModel.BuildSurface([], Tube(SyntheticChest.Skin, 0.30f, Wrist,
                                                x => ArmRadius - (x > Wrist - 0.0051f ? pull : 0f),
                                                _ => [("j_ude_b_l", 1f)]));

    private static byte[] Hands(bool weighted = true)
        => SyntheticModel.BuildSurface([], Tube(SyntheticChest.Skin, 0.470f, 0.560f, _ => HandRadius,
                                                p => weighted ? [("j_te_l", 1f)] : []));

    /// <summary>The garment: a sleeve over the forearm, a cuff over the hand, and a panel well away from both.</summary>
    /// <param name="cuffBones">The cuff's bones (default: all on the wrist).</param>
    /// <param name="cuffGap">How far off the hand the cuff stands; negative is inside it.</param>
    /// <param name="withCuff">False: no cloth past the wrist at all.</param>
    private static byte[] Garment(Func<Vector3, (string, float)[]>? cuffBones = null, float cuffGap = Gap,
                                  bool withCuff = true, string cuffMaterial = SyntheticChest.Cloth)
    {
        var meshes = new List<SyntheticModel.SurfaceMesh>
        {
            Tube(SyntheticChest.Cloth, 0.40f, 0.465f, _ => ArmRadius + 0.004f, _ => [("j_ude_b_l", 1f)]),
            Panel(),
        };
        if (withCuff)
            meshes.Add(Tube(cuffMaterial, 0.490f, 0.530f, _ => HandRadius + cuffGap, cuffBones ?? (_ => [("j_te_l", 1f)])));
        return SyntheticModel.BuildSurface([], meshes.ToArray());
    }

    /// <summary>A flat cloth panel 20 cm from the arm, on the hips.</summary>
    private static SyntheticModel.SurfaceMesh Panel()
    {
        var pos = new[] { new Vector3(0.05f, 0.95f, 0.05f), new Vector3(0.10f, 0.95f, 0.05f), new Vector3(0.05f, 1.05f, 0.05f),
                          new Vector3(0.10f, 1.05f, 0.05f) };
        return new SyntheticModel.SurfaceMesh(SyntheticChest.Cloth, pos, pos.Select(_ => Vector3.UnitZ).ToArray(),
                                              pos.Select(_ => new Vector2(0.5f, 0.5f)).ToArray(),
                                              pos.Select(_ => (((string, float)[]?)[("j_kosi", 1f)])).ToArray(),
                                              [(0u, new[] { 0, 1, 2, 2, 1, 3 })]);
    }

    // ── bodies on disk ────────────────────────────────────────────────────────

    private sealed record Bodies(string SourceDir, BodySizeCatalog Source, BodyOption TopFrom, string TargetDir,
                                 BodySizeCatalog Target, BodyOption TopTo);

    private static BodyOption Option(string name, string rel, string slot)
        => new("Size", "", name, rel, slot == "_top" ? TopGamePath : GlvGamePath, slot);

    /// <summary>Two body mods on disk: the old one, and the new one with its wrist pulled in.</summary>
    private Bodies Make(bool sourceHands = true, bool targetHands = true, byte[]? targetHandsBytes = null,
                        string glvRace = Race, bool sameDir = false)
    {
        string src = Path.Combine(root, "old"), dst = sameDir ? src : Path.Combine(root, "new");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(dst);
        File.WriteAllBytes(Path.Combine(src, "chest.mdl"), Chest(0f));
        File.WriteAllBytes(Path.Combine(dst, sameDir ? "chest2.mdl" : "chest.mdl"), Chest(0.005f));
        File.WriteAllBytes(Path.Combine(src, "hands.mdl"), Hands());
        if (!sameDir) File.WriteAllBytes(Path.Combine(dst, "hands.mdl"), targetHandsBytes ?? Hands());
        string glvPath = GlvGamePath.Replace("c0201", "c" + glvRace);
        var from = Option("M", "chest.mdl", "_top");
        var to = Option("M", sameDir ? "chest2.mdl" : "chest.mdl", "_top");
        var srcOptions = new List<BodyOption> { from };
        if (sourceHands) srcOptions.Add(Option("Hands", "hands.mdl", "_glv") with { GamePath = glvPath });
        var dstOptions = sameDir ? srcOptions.Concat([to]).ToList() : [to];
        if (!sameDir && targetHands) dstOptions.Add(Option("Hands", "hands.mdl", "_glv") with { GamePath = glvPath });
        var source = new BodySizeCatalog(src, srcOptions);
        var target = sameDir ? source with { Options = dstOptions } : new BodySizeCatalog(dst, dstOptions);
        return new Bodies(src, source, from, dst, target, to);
    }

    private static BodyRetarget.SlotPair TopPair(Bodies b)
    {
        Assert.Null(BodyRetarget.BuildPair("_top", b.Source.PathOf(b.TopFrom), b.Target.PathOf(b.TopTo), "_top", false,
                                           null, null, null, out var pair));
        return pair;
    }

    private static bool Along(Bodies b, byte[] garment, out BodyRetarget.SlotPair pair, List<string>? notes = null,
                              string slot = "_top", IReadOnlySet<string>? asked = null, bool male = false,
                              RefitCore.HandsPairs? memo = null)
        => RefitCore.HandsAlongPair(slot, RefitCore.ClothReachesHands(ModelPartReader.Read(garment)!, garment),
                                    asked ?? RefitCore.AskedSlots(slot, [], []), b.SourceDir, b.Source, b.TopFrom,
                                    b.TargetDir, b.Target, b.TopTo, Race, male, null, null, null,
                                    n => notes?.Add(n), out pair, out _, memo);

    private static BodyRetarget.Planned Plan(byte[] garment, IReadOnlyList<BodyRetarget.SlotPair> pairs)
        => BodyRetarget.Plan(ModelPartReader.Read(garment)!, garment, pairs, "_top", held: new HashSet<int>(),
                             acrossBodies: true);

    /// <summary>Each output cloth point past the wrist (the cuff): its distance off the hand's surface, signed.</summary>
    private static List<float> CuffGaps(byte[] model)
    {
        var m = ModelPartReader.Read(model)!;
        var gaps = new List<float>();
        for (int v = 0; v * 3 < m.Positions.Length; v++)
        {
            var p = new Vector3(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);
            if (p.X < 0.485f) continue;
            gaps.Add(new Vector2(p.Y - AxisY, p.Z).Length() - HandRadius);
        }
        return gaps;
    }

    private static Vector3[] Points(byte[] model)
    {
        var m = ModelPartReader.Read(model)!;
        return Enumerable.Range(0, m.Positions.Length / 3)
                         .Select(v => new Vector3(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2])).ToArray();
    }

    // ── the fix ───────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-top-hands-along-1")]
    public void A_cuff_over_the_hand_stays_out_of_the_new_hands()
    {
        // [AC-top-hands-along-1]
        var b = Make();
        var garment = Garment();
        var top = TopPair(b);

        // Without the hands the cuff follows the wrist ring 5 mm in, into the hand: the bug.
        var before = CuffGaps(Plan(garment, [top]).Model);
        Assert.Contains(before, g => g < 0f);

        var notes = new List<string>();
        Assert.True(Along(b, garment, out var hands, notes), string.Join("; ", notes));
        Assert.True(hands.ShapeOnly && hands.GeometryOnly);
        Assert.Contains(notes, n => n.StartsWith("hands along:", StringComparison.Ordinal));
        var after = CuffGaps(Plan(garment, [top, hands]).Model);
        Assert.NotEmpty(after);
        Assert.All(after, g => Assert.True(g >= 0f, $"cuff point {g * 1000:F2} mm inside the hand"));
        // The rows nearest the wrist ring are within SlotBlend of it and take a share of its 5 mm move (about 1 mm here,
        // where the ring steps in all at once); the author's gap is otherwise kept, never pulled through.
        Assert.All(after, g => Assert.InRange(g, Gap - 0.0015f, Gap + 0.0005f));
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-2")]
    public void A_top_not_reaching_the_hand_refits_byte_for_byte_as_before()
    {
        // [AC-top-hands-along-2]
        var b = Make();
        var garment = Garment(withCuff: false);
        var notes = new List<string>();
        Assert.False(Along(b, garment, out _, notes));
        // No pair is added, so the plan is given the very list it always was: BodyRetarget.Plan hands PlanWeights that same
        // list when no pair is geometry-only, and the golden baselines pin that output at release.
        Assert.Empty(notes);
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-2")]
    [Trait("Plan", "EDGE-top-hands-along-8")]
    public void Geometry_only_never_moves_a_point_and_unread_hands_weights_never_null_the_top_weights()
    {
        // [AC-top-hands-along-2] The flag only keeps a pair out of the weights: where the garment goes is the same whether
        // or not a shape-only pair is read for them. [EDGE-top-hands-along-8] Hands with no bone of their own (every point
        // on n_root) still leave the top weighted, exactly as hands with weights do.
        var b = Make();
        var garment = Garment();
        var top = TopPair(b);
        Assert.True(Along(b, garment, out var hands));
        var geometryOnly = Plan(garment, [top, hands]);
        var shapeOnly = Plan(garment, [top, hands with { GeometryOnly = false }]);
        Assert.Equal(Points(shapeOnly.Model), Points(geometryOnly.Model));

        File.WriteAllBytes(b.Target.PathOf(b.Target.For("_glv", Race)[0]), Hands(weighted: false));
        File.WriteAllBytes(b.Source.PathOf(b.Source.For("_glv", Race)[0]), Hands(weighted: false));
        Assert.True(Along(b, garment, out var bare));
        var unweighted = Plan(garment, [top, bare]);
        Assert.NotNull(ModelSkinReader.Read(unweighted.Model, null, null));
        Assert.Equal(geometryOnly.Model, unweighted.Model);
    }

    private static byte[] Weighted(params (string, float)[] bones) => Garment(cuffBones: _ => bones);

    [Fact]
    [Trait("Plan", "AC-top-hands-along-2")]
    public void Gate_reads_hand_bone_weights_on_cloth()
    {
        // [AC-top-hands-along-2]
        foreach (var bones in new[] { new[] { ("j_te_l", 1f) }, [("j_hito_a_l", 1f)], [("iv_naka_c_l", 0.6f), ("j_ude_b_l", 0.4f)] })
        {
            var g = Weighted(bones);
            Assert.True(RefitCore.ClothReachesHands(ModelPartReader.Read(g)!, g), bones[0].Item1);
        }
        var forearm = Weighted(("j_ude_b_l", 1f));
        Assert.False(RefitCore.ClothReachesHands(ModelPartReader.Read(forearm)!, forearm));
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-3")]
    public void Hands_pair_changes_nothing_far_from_the_hand()
    {
        // [AC-top-hands-along-3] The hip panel, 20 cm from the arm, lands in the same place with or without the hands.
        var b = Make();
        var garment = Garment();
        var top = TopPair(b);
        Assert.True(Along(b, garment, out var hands));
        var without = Points(Plan(garment, [top]).Model);
        var with = Points(Plan(garment, [top, hands]).Model);
        Assert.Equal(without.Length, with.Length);
        for (int v = 0; v < with.Length; v++)
            if (with[v].X < 0.2f) Assert.True(Vector3.Distance(with[v], without[v]) < 1e-6f, $"point {v} moved");
    }

    // ── left out ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false, true, "the old body has no hands")]
    [InlineData(true, false, "the new body has no hands")]
    [Trait("Plan", "AC-top-hands-along-4")]
    [Trait("Plan", "EDGE-top-hands-along-4")]
    [Trait("Plan", "EDGE-top-hands-along-5")]
    public void No_hands_option_on_either_side_refits_as_before(bool sourceHands, bool targetHands, string said)
    {
        // [AC-top-hands-along-4] [EDGE-top-hands-along-4] [EDGE-top-hands-along-5]
        var b = Make(sourceHands, targetHands);
        var notes = new List<string>();
        Assert.False(Along(b, Garment(), out _, notes));
        Assert.Equal(["hands left out: " + said], notes);
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-4")]
    [Trait("Plan", "EDGE-top-hands-along-6")]
    public void Same_hands_file_is_left_out()
    {
        // [EDGE-top-hands-along-6] Within one body mod the hands are one file.
        var b = Make(sameDir: true);
        var notes = new List<string>();
        Assert.False(Along(b, Garment(), out _, notes));
        Assert.Single(notes);
        Assert.StartsWith("hands left out: both bodies have", notes[0]);
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-4")]
    [Trait("Plan", "EDGE-top-hands-along-7")]
    public void Refused_hands_pair_is_left_out()
    {
        // [EDGE-top-hands-along-7] The new hands are not a model: BuildPair refuses, and the top goes alone.
        var b = Make(targetHandsBytes: [1, 2, 3, 4]);
        var notes = new List<string>();
        Assert.False(Along(b, Garment(), out _, notes));
        Assert.Single(notes);
        Assert.StartsWith("hands left out: ", notes[0]);
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-4")]
    [Trait("Plan", "EDGE-top-hands-along-10")]
    public void Game_gear_source_is_left_out()
    {
        // [EDGE-top-hands-along-10]
        var b = Make() with { SourceDir = VanillaBodyCatalog.Key };
        var notes = new List<string>();
        Assert.False(Along(b, Garment(), out _, notes));
        Assert.Equal(["hands left out: the game's own gear is refitted with the chest alone"], notes);
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-4")]
    [Trait("Plan", "EDGE-top-hands-along-20")]
    public void Missing_or_locked_hands_file_is_left_out()
    {
        // [EDGE-top-hands-along-20] Listed, but locked, then gone: caught and said, never thrown.
        var b = Make();
        var garment = Garment();
        string hands = b.Target.PathOf(b.Target.For("_glv", Race)[0]);
        var notes = new List<string>();
        using (new FileStream(hands, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(Along(b, garment, out _, notes));
        File.Delete(hands);
        Assert.False(Along(b, garment, out _, notes));
        Assert.Equal(2, notes.Count);
        Assert.All(notes, n => Assert.StartsWith("hands left out: ", n));
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-4")]
    [Trait("Plan", "EDGE-top-hands-along-23")]
    public void Bent_catalog_has_no_hands()
    {
        // [EDGE-top-hands-along-23] A racial bake's bent catalog lists only the slots it bent: the chest, no hands.
        var b = Make();
        var bent = b with { Target = b.Target with { Options = b.Target.For("_top") } };
        var notes = new List<string>();
        Assert.False(Along(bent, Garment(), out _, notes));
        Assert.Equal(["hands left out: the new body has no hands"], notes);
    }

    // ── asked for ─────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-top-hands-along-5")]
    [Trait("Plan", "EDGE-top-hands-along-9")]
    [Trait("Plan", "EDGE-top-hands-along-21")]
    public void Hands_asked_for_are_never_added_again_even_refused()
    {
        // [EDGE-top-hands-along-9] chosen as a part; [EDGE-top-hands-along-21] read off the garment's skin — whether or not
        // that pair was built, no shape-only hands replace it.
        var b = Make();
        var garment = Garment();
        var notes = new List<string>();
        Assert.False(Along(b, garment, out _, notes, asked: RefitCore.AskedSlots("_top", ["_glv"], [])));
        Assert.False(Along(b, garment, out _, notes, asked: RefitCore.AskedSlots("_top", [], ["_glv"])));
        Assert.Empty(notes);
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-5")]
    [Trait("Plan", "EDGE-top-hands-along-27")]
    public void Studio_hands_sitting_out_still_count_as_asked()
    {
        // [EDGE-top-hands-along-27] The hands chosen, on a body of their own that cannot be read: they sit out of the refit,
        // but they were asked for.
        var from = new Dictionary<string, BodyOption> { ["_top"] = Option("M", "c.mdl", "_top"), ["_glv"] = Option("H", "h.mdl", "_glv") };
        var to = new Dictionary<string, List<BodyOption>> { ["_top"] = [from["_top"]], ["_glv"] = [from["_glv"]] };
        var chosen = RetargetInputs.Chosen(["_top", "_glv"], from, to);
        var stored = new Dictionary<string, string> { ["_glv"] = "elsewhere" };
        Assert.DoesNotContain("_glv", StudioPartBodies.TakingPart(chosen, stored, offered: true, readable: _ => false));
        var asked = RefitCore.AskedSlots("_top", chosen, []);
        Assert.Contains("_glv", asked);
        Assert.False(Along(Make(), Garment(), out _, asked: asked));
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-6")]
    public void Records_and_option_names_are_unchanged()
    {
        // [AC-top-hands-along-6] A top's record names its chest alone, as before; a refit saved before the fix is put back.
        var to = Option("M", "chest.mdl", "_top");
        var targets = AutoRefitWatcher.TargetsOf("_top", to, []);
        Assert.Equal(["_top"], targets.Keys);
        Assert.True(RefitCore.IsOwnPart("_top"));
        Assert.False(RefitCore.IsOwnPart(RefitCore.ChestBeneathKey));

        string mod = Path.Combine(root, "mod");
        Directory.CreateDirectory(mod);
        File.WriteAllText(Path.Combine(mod, PenumbraModMeta.MetaFile), PenumbraModMeta.NewMetaJson("Sweater", "Someone", ""));
        const string path = "chara/equipment/e0043/model/c0201e0043_top.mdl";
        Assert.True(BodyRetargetWriter.Save(mod, "Size", path, "neolithe", "Bibo+ — Perky - Medium",
                                            [new BodyRetargetWriter.Refit("Neolithe M", Garment(), "M")], auto: true,
                                            provenance: new BodyRetargetWriter.Provenance("Perky - Medium", "perky.mdl",
                                                                                          targets)).Ok);
        Assert.True(AutoRefitWatcher.Existing(mod, "Size", "Neolithe M", path));
    }

    // ── which hands ───────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-top-hands-along-1")]
    public void Gate_false_without_readable_skin()
    {
        // [EDGE-top-hands-along-1] Bytes that are not this model: its weights cannot be read point for point.
        var garment = ModelPartReader.Read(Garment())!;
        Assert.False(RefitCore.ClothReachesHands(garment, [1, 2, 3]));
        Assert.False(RefitCore.ClothReachesHands(garment, Garment(withCuff: false)));
    }

    [Fact]
    [Trait("Plan", "EDGE-top-hands-along-2")]
    public void Gate_ignores_hand_weighted_skin()
    {
        // [EDGE-top-hands-along-2] The hand-weighted tube is the garment's own skin, not cloth.
        var g = Garment(cuffMaterial: SyntheticChest.Skin);
        Assert.False(RefitCore.ClothReachesHands(ModelPartReader.Read(g)!, g));
    }

    [Fact]
    [Trait("Plan", "EDGE-top-hands-along-3")]
    public void Gate_false_below_end_share()
    {
        // [EDGE-top-hands-along-3] A model stores weights as bytes, so an even split is written 127/128 one way or the
        // other: just under and just over half stand for "below" and "at" EndShare.
        var under = Weighted(("j_te_l", 0.48f), ("j_ude_b_l", 0.52f));
        var half = Weighted(("j_te_l", 0.52f), ("j_ude_b_l", 0.48f));
        Assert.False(RefitCore.ClothReachesHands(ModelPartReader.Read(under)!, under));
        Assert.True(RefitCore.ClothReachesHands(ModelPartReader.Read(half)!, half));
    }

    [Theory]
    [InlineData("_dwn")]
    [InlineData("_glv")]
    [InlineData("_sho")]
    [InlineData("_ear")]
    [Trait("Plan", "EDGE-top-hands-along-12")]
    public void Only_tops_take_the_hands(string slot)
    {
        // [EDGE-top-hands-along-12]
        var notes = new List<string>();
        Assert.False(Along(Make(), Garment(), out _, notes, slot: slot));
        Assert.Empty(notes);
    }

    [Fact]
    [Trait("Plan", "EDGE-top-hands-along-13")]
    public void Mens_tops_take_the_mens_hands()
    {
        // [EDGE-top-hands-along-13] Men's chests with men's hands: those go along. Men's chests with women's hands only:
        // none, said.
        var b = Make(glvRace: "0101");
        var mens = b with
        {
            Source = b.Source with { Options = b.Source.Options.Select(o => o with { GamePath = o.GamePath.Replace("c0201", "c0101") }).ToList() },
            Target = b.Target with { Options = b.Target.Options.Select(o => o with { GamePath = o.GamePath.Replace("c0201", "c0101") }).ToList() },
        };
        Assert.True(RefitCore.HandsAlongPair("_top", true, RefitCore.AskedSlots("_top", [], []), mens.SourceDir, mens.Source,
                                             mens.TopFrom, mens.TargetDir, mens.Target, mens.TopTo, "0101", true, null, null,
                                             null, _ => { }, out _, out var hands));
        Assert.EndsWith("c0101e0000_glv.mdl", hands!.Value.To.GamePath);

        var notes = new List<string>();
        Assert.False(RefitCore.HandsAlongPair("_top", true, RefitCore.AskedSlots("_top", [], []), b.SourceDir, b.Source,
                                              b.TopFrom with { GamePath = TopGamePath.Replace("c0201", "c0101") },
                                              b.TargetDir, b.Target with { Options = b.Target.For("_top") }, b.TopTo, "0101",
                                              true, null, null, null, notes.Add, out _, out _));
        Assert.Single(notes);
    }

    [Fact]
    [Trait("Plan", "EDGE-top-hands-along-14")]
    public void Shared_hands_pair_gives_the_same_plan()
    {
        // [EDGE-top-hands-along-14] Built once for every size sharing the hands; the plan is the one a fresh pair gives.
        var b = Make();
        var garment = Garment();
        var top = TopPair(b);
        var memo = new RefitCore.HandsPairs();
        var notes = new List<string>();
        Assert.True(Along(b, garment, out var first, notes, memo: memo));
        Assert.True(Along(b, garment, out var again, notes, memo: memo));
        Assert.Single(memo);
        Assert.Equal(2, notes.Count(n => n.StartsWith("hands along:", StringComparison.Ordinal)));
        Assert.True(Along(b, garment, out var fresh));
        Assert.Equal(Plan(garment, [top, fresh]).Model, Plan(garment, [top, again]).Model);
        Assert.Equal(Plan(garment, [top, first]).Model, Plan(garment, [top, again]).Model);

        // Two hands options on one file are two pairs: each is taken onto its own option's attributes.
        var nails = b.Target with { Options = [.. b.Target.Options, Option("Long", "hands.mdl", "_glv")] };
        Assert.True(RefitCore.HandsAlongPair("_top", true, RefitCore.AskedSlots("_top", [], []), b.SourceDir, b.Source,
                                             b.TopFrom, b.TargetDir, nails, b.TopTo with { Name = "Long" }, Race, false,
                                             null, null, null, _ => { }, out _, out var picked, memo));
        Assert.Equal("Long", picked!.Value.To.Name);
        Assert.Equal(2, memo.Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-8")]
    public void A_deeper_authored_tuck_is_held_at_its_depth()
    {
        // [EDGE-slay-ride-bust-clip-8] Tucked 1.5 mm into the hand (laid on, within LaidOnDepth): held at its own 1.5 mm,
        // neither pulled out nor taken deeper by the hands' move.
        var b = Make();
        var garment = Garment(cuffGap: -0.0015f);
        var top = TopPair(b);
        Assert.True(Along(b, garment, out var hands));
        var gaps = CuffGaps(Plan(garment, [top, hands]).Model);
        Assert.NotEmpty(gaps);
        Assert.All(gaps, g => Assert.InRange(g, -0.0015f - 0.00005f, -0.0015f + 0.00005f));
    }

    [Fact]
    [Trait("Plan", "EDGE-top-hands-along-15")]
    public void Authored_clip_into_the_hand_is_not_deepened()
    {
        // [EDGE-top-hands-along-15] A cuff its author tucked 0.5 mm into the hand stays tucked, never pulled out, and goes
        // no deeper than Decision 18's bound for a Neolithe-like wrist (authored + 2.9 mm; a tuck stays hidden in the
        // hand) — where without the hands it follows the wrist's whole 5 mm.
        var b = Make();
        var garment = Garment(cuffGap: -0.0005f);
        var top = TopPair(b);
        Assert.True(Along(b, garment, out var hands));
        var gaps = CuffGaps(Plan(garment, [top, hands]).Model);
        Assert.All(gaps, g => Assert.InRange(g, -0.0005f - 0.0029f, 0f));
        Assert.True(CuffGaps(Plan(garment, [top]).Model).Min() < gaps.Min() - 0.002f);
    }

    [Fact]
    [Trait("Plan", "EDGE-top-hands-along-19")]
    public void Hands_choice_follows_the_chest_size()
    {
        // [EDGE-top-hands-along-19] The hands named for the chest size, whatever is worn — as KeepEnds.EndPair picks them.
        var b = Make();
        var shortNails = Option("Short", "hands.mdl", "_glv") with { Section = "DEFAULT" };
        var longNails = Option("Long", "hands.mdl", "_glv") with { Section = "DEFAULT" };
        var target = b.Target with { Options = [b.TopTo with { Section = "DEFAULT", Name = "NSFW M" }, shortNails, longNails] };
        var ends = KeepEnds.EndPair(b.Source, target, RefitCore.HandsSlot, Race, b.TopFrom, target.For("_top")[0]);
        Assert.True(RefitCore.HandsAlongPair("_top", true, RefitCore.AskedSlots("_top", [], []), b.SourceDir, b.Source,
                                             b.TopFrom, b.TargetDir, target, target.For("_top")[0], Race, false, null, null,
                                             null, _ => { }, out _, out var hands));
        Assert.Equal(ends.To, hands!.Value.To);
        Assert.Equal(ends.From, hands.Value.From);
    }

    [Fact]
    [Trait("Plan", "EDGE-top-hands-along-25")]
    public void Finger_weighted_cuff_keeps_its_weights()
    {
        // [EDGE-top-hands-along-25] A cuff the author weighted to the fingers: the hands never feed its weights, so they
        // come out as a plan that only moved it does.
        var b = Make();
        var garment = Weighted(("j_hito_a_l", 0.6f), ("iv_naka_c_l", 0.4f));
        var top = TopPair(b);
        Assert.True(Along(b, garment, out var hands));
        var with = ModelSkinReader.Read(Plan(garment, [top, hands]).Model, null, null)!;
        var without = ModelSkinReader.Read(Plan(garment, [top]).Model, null, null)!;
        Assert.Equal(without.VertexCount, with.VertexCount);
        static bool Finger(string bone) => BodyRetarget.IsHandBone(bone) && !bone.StartsWith("j_te_", StringComparison.Ordinal);
        int fingersWith = 0, fingersWithout = 0;
        for (int v = 0; v < with.VertexCount; v++)
        {
            float a = BodyRetarget.EndShareOf(with, v, Finger), c = BodyRetarget.EndShareOf(without, v, Finger);
            Assert.True(MathF.Abs(a - c) <= 0.01f, $"vertex {v}: {c:F3} -> {a:F3}");
            if (a > 0.05f) fingersWith++;
            if (c > 0.05f) fingersWithout++;
        }
        Assert.Equal(fingersWithout, fingersWith);
    }
}
