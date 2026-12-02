using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

public partial class BodyRetargetTests
{
    /// <summary>A fine grid of cloth, <paramref name="cells"/> x <paramref name="cells"/> quads of <paramref name="step"/>,
    /// centred on the +Z face at height <paramref name="z"/>, wound to face +Z.</summary>
    private static ModelParts Grid(float z, int cells = 10, float step = 0.01f, string material = ClothMaterial)
    {
        var pos = new List<float>();
        var nrm = new List<float>();
        var tris = new List<int>();
        for (int j = 0; j <= cells; j++)
        for (int i = 0; i <= cells; i++)
        {
            pos.AddRange([(i - cells / 2f) * step, (j - cells / 2f) * step, z]);
            nrm.AddRange([0f, 0f, 1f]);
        }
        for (int j = 0; j < cells; j++)
        for (int i = 0; i < cells; i++)
        {
            int p00 = j * (cells + 1) + i, p10 = p00 + 1, p01 = p00 + cells + 1, p11 = p01 + 1;
            tris.AddRange([p00, p10, p11, p00, p11, p01]);
        }
        return Build(pos.ToArray(), nrm.ToArray(), tris.ToArray(), material);
    }

    /// <summary>How far the target's +Z skin stands over a point along +Z (metres): positive when the point is inside it.</summary>
    private static float Under(ModelParts target, Vector3 p)
    {
        float t = NippleClipMeasure.NearestHit(target, target.Parts[0].Triangles, p, Vector3.UnitZ, -0.02f, 0.02f);
        return float.IsNaN(t) ? float.NaN : t;
    }

    /// <summary>Where every vertex of <paramref name="garment"/> ends.</summary>
    private static Vector3[] Placed(ModelParts garment, BodyRetarget.Solved solved)
        => Enumerable.Range(0, garment.Positions.Length / 3).Select(v => At(garment, v) + Delta(solved, v)).ToArray();

    /// <summary>Each node of the grid's depth inside the target where the refit left it (positive: inside).</summary>
    private static float[] Depths(ModelParts garment, BodyRetarget.Solved solved, ModelParts target)
        => Enumerable.Range(0, garment.Positions.Length / 3).Select(v => Under(target, At(garment, v) + Delta(solved, v))).ToArray();

    /// <summary>The cone the tests sink laid-on cloth into: the cube's +Z face with its centre raised 3 mm, so a grid
    /// laid 0.5 mm inside the flat face is carried up less than the skin rises under it (by 1.25 mm at its corners).</summary>
    private static ModelParts Cone() => Bumped(0.003f);

    [Fact]
    [Trait("Plan", "AC-slay-ride-bust-clip-6")]
    public void Laid_on_cloth_the_refit_sinks_comes_back_to_its_authored_depth()
    {
        // [AC-slay-ride-bust-clip-6] Laid 0.5 mm inside the skin it was made on, and taken deeper by the refit: back to no
        // deeper than 0.5 mm, never off the skin (the settle may smooth it shallower: EDGE-31); without the rule it is left
        // where the refit sank it.
        var garment = Grid(0.1995f);
        var target = Cone();
        var held = Depths(garment, Solve(garment, Cube(0.20f, SkinMaterial), target), target);
        var left = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoLaidOnHold: true),
            () => Depths(garment, Solve(garment, Cube(0.20f, SkinMaterial), Cone()), target));
        // On the skin at worst: the grid's edge, smoothed with its pushed neighbours, ends 0.06 mm out of it.
        Assert.All(held, d => Assert.InRange(d, -0.0001f, 0.0005f + 0.00005f));
        Assert.True(left.Max() > 0.0015f, $"without the rule the refit should leave it deeper, at most {left.Max() * 1000:F2} mm");
    }

    [Theory]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-1")]
    [InlineData(0.00199f, true)]
    [InlineData(0.0021f, false)]
    public void Laid_on_depth_is_inclusive_and_deeper_is_left_out(float depth, bool held)
    {
        // [EDGE-slay-ride-bust-clip-1] At LaidOnDepth inside (the limit is inclusive) cloth is laid on, held no deeper than
        // its depth and inside the skin (the settle may smooth it shallower);
        // deeper is buried on purpose and left out as before, bit for bit. Read either side of the limit, not on it: a grid
        // at z = 0.2 - 0.002 is a float hair either side of 2 mm.
        Assert.Equal(0.002f, BodyRetarget.LaidOnDepth);
        var garment = Grid(0.2f - depth);
        var target = Cone();
        var now = Solve(garment, Cube(0.20f, SkinMaterial), target);
        var before = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoLaidOnHold: true),
            () => Solve(garment, Cube(0.20f, SkinMaterial), Cone()));
        if (held) Assert.All(Depths(garment, now, target), d => Assert.InRange(d, 0f, depth + 0.0001f));
        else Assert.Equal(Placed(garment, before), Placed(garment, now));
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-3")]
    [Trait("Plan", "EDGE-laid-on-snapped-11")]
    public void Unwitnessed_cloth_inside_is_not_laid_on()
    {
        // [EDGE-slay-ride-bust-clip-3] Legs cloth inside the chest's skin can't be the author's doing (TargetBody's
        // witnessed): not laid on, so as before.
        var garment = Grid(0.1995f);
        Assert.True(IdentityCorrespondence.TryBuild(Cube(0.20f, SkinMaterial), Cone(), "chest", out var built, out string r), r);
        BodyRetarget.Solved Run() => BodyRetarget.Solve(garment, [new BodyRetarget.SlotPair("_top", built!, Cone())], garmentSlot: "_dwn");
        var off = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoLaidOnHold: true), Run);
        Assert.Equal(Placed(garment, off), Placed(garment, Run()));
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-4")]
    public void Laid_on_cloth_the_refit_leaves_alone_is_not_moved()
    {
        // [EDGE-slay-ride-bust-clip-4] Onto the very body it was made on: nothing sank it, so nothing moves it.
        var garment = Grid(0.1995f);
        var solved = Solve(garment, Cube(0.20f, SkinMaterial), Cube(0.20f, SkinMaterial));
        for (int v = 0; v < garment.Positions.Length / 3; v++)
            Assert.True(Delta(solved, v).Length() < 1e-6f, $"vertex {v} moved {Delta(solved, v)}");
        Assert.Equal(0, solved.Pushed);
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-12")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-14")]
    public void A_game_tops_refit_is_unchanged_by_the_held_rules()
    {
        // [EDGE-slay-ride-bust-clip-12] A game top's refit clears its body: no laid-on admission, no rooted pieces.
        var garment = Grid(0.1995f);
        var now = Solve(garment, Cube(0.20f, SkinMaterial), Cone(), clearBody: true);
        var off = BodyRetarget.WithTuning(RetargetInputs.ParseTune(GenitalSwitchesTests.HeldRulesOff),
            () => Solve(garment, Cube(0.20f, SkinMaterial), Cone(), clearBody: true));
        Assert.Equal(Placed(garment, off), Placed(garment, now));
    }

    /// <summary>
    /// <see cref="FaceSetup"/> with laid-on corners: the face test as the push-out builds it, every node in, those in
    /// <paramref name="laid"/> laid on at their authored depth (the made-on skin is the cube's flat +Z face at 0.2).
    /// <paramref name="unwitnessed"/> builds it as legs cloth on a chest, whose authored depth through faces is never read.
    /// </summary>
    private static (BodyRetarget.FaceCheck Check, SecondSkinWriter.Vec3[] Delta, BodyRetarget.Sets Sets) LaidOnSetup(
        ModelParts garment, ModelParts target, Func<int, bool> laid, bool[]? buried = null, bool unwitnessed = false,
        ModelParts? source = null)
    {
        source ??= Cube(0.20f, SkinMaterial);
        Assert.True(IdentityCorrespondence.TryBuild(source, target, "chest", out var built, out string refusal), refusal);
        BodyRetarget.SlotPair[] pairs = [new("_top", built!, target)];
        var sets = BodyRetarget.Sets.From(garment);
        string? slot = unwitnessed ? "_dwn" : null;
        var before = BodyRetarget.TargetBody.Build(pairs, slot, null, before: true);
        var after = BodyRetarget.TargetBody.Build(pairs, slot, null, before: false);
        var authored = new float[sets.NodeCount];
        var laidOn = new bool[sets.NodeCount];
        for (int n = 0; n < sets.NodeCount; n++)
        {
            laidOn[n] = laid(n);
            authored[n] = laidOn[n] ? sets.NodeAt[n].Z - 0.2f : float.MaxValue;
        }
        var check = new BodyRetarget.FaceCheck(sets, sets.ClothNodes, before, after, authored, clearBody: false,
                                               buried: buried, laidOn: laidOn);
        return (check, new SecondSkinWriter.Vec3[sets.NodeCount], sets);
    }

    [Fact]
    [Trait("Plan", "AC-slay-ride-bust-clip-6")]
    public void A_face_with_laid_on_corners_is_held_to_its_authored_depth()
    {
        // [AC-slay-ride-bust-clip-6] A coarse face laid 0.5 mm into the skin it was made on, the new skin's bump 2.3 mm
        // through its middle: the face settle lifts it back to 0.5 mm, not clear — the author's own depth.
        var garment = Sheet(new(-0.15f, -0.15f, 0.1995f), new(0.15f, -0.15f, 0.1995f), new(0f, 0.15f, 0.1995f));
        var (check, delta, sets) = LaidOnSetup(garment, Bumped(SagBump), _ => true);
        Assert.Single(check.Faces);
        Assert.True(check.HeldAsAuthored(0));
        float authored = check.AuthoredDepth[0];
        Assert.InRange(authored, 0.0004f, 0.0006f);
        float worst = 0f;
        Assert.Equal(3, BodyRetarget.ClearFaces(check, delta, new float[sets.NodeCount], ref worst));
        float depth = check.Depth(0, delta);
        Assert.InRange(depth, authored - 0.0001f, authored + 0.0001f + 0.0001f);
    }

    /// <summary>
    /// One corner laid 0.5 mm in, two clear by 1 mm, the bump through the middle, face-settled. The push target is the
    /// laid-on corner's -0.5 mm (Need's standoff, the least authored corner): no corner ends deeper than it began, and the
    /// face is never pulled out past that corner's depth.
    /// </summary>
    private static void SettleMixedFace(bool unwitnessed)
    {
        var garment = Sheet(new(-0.15f, -0.15f, 0.1995f), new(0.15f, -0.15f, 0.201f), new(0f, 0.15f, 0.201f));
        var (check, delta, sets) = LaidOnSetup(garment, Bumped(0.003f), n => n == 0, unwitnessed: unwitnessed);
        Assert.True(check.HeldAsAuthored(0));
        if (unwitnessed) Assert.Equal(0f, check.AuthoredDepth[0]);
        float worst = 0f;
        BodyRetarget.ClearFaces(check, delta, new float[sets.NodeCount], ref worst);
        var moved = Enumerable.Range(0, 3).Select(v => delta[sets.NodeOf[v]].Z).ToArray();
        Assert.All(moved, z => Assert.True(z >= -1e-7f, $"a corner went deeper: {z * 1000:F3} mm"));
        float depth = check.Depth(0, delta);
        Assert.True(depth >= 0.0005f - 0.0002f, $"the face was pulled out past its laid-on corner's depth: skin {depth * 1000:F3} mm through");
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-9")]
    public void A_mixed_laid_on_face_is_settled_without_deepening_or_pulling_out() => SettleMixedFace(unwitnessed: false);

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-9")]
    public void A_held_face_with_no_authored_depth_follows_its_laid_on_corners()
    {
        // [EDGE-slay-ride-bust-clip-9] Built as legs cloth on a chest, the face reads no authored depth through it (0): it
        // is held by its laid-on corner alone, to the same target.
        SettleMixedFace(unwitnessed: true);
    }

    /// <summary>
    /// The coarse <see cref="Sheet"/> 1 mm over the cube's +Z face, and beside its first corner a strand: a thin upright
    /// triangle of its own (no vertex shared, so its own piece), <paramref name="span"/> tall from 5 mm inside the skin,
    /// standing through the sheet where that corner's push goes — a fur card through the cloth over its root. The
    /// strand's root is vertex 3; with <paramref name="weld"/> its top shares the sheet's first corner.
    /// </summary>
    private static ModelParts SheetWithStrand(float span = 0.0172f, bool weld = false)
    {
        // Rooted 5 mm in at x = -0.155, leaning out over the corner to its tip: over the corner it stands at z = 0.202,
        // across the corner's way out (it starts at 0.201 and the face needs it near 0.2038).
        const float y = -0.15f;
        float run = span * 0.581f, rise = span * 0.814f;   // the 0.01 x 0.014 lean, scaled to the strand's length
        float[] pos =
        [
            -0.15f, -0.15f, SheetZ, 0.15f, -0.15f, SheetZ, 0f, 0.15f, SheetZ,
            -0.155f, y - 0.003f, 0.195f, -0.155f, y + 0.003f, 0.195f, -0.155f + run, y, 0.195f + rise,
        ];
        if (weld) { pos[15] = -0.15f; pos[16] = -0.15f; pos[17] = SheetZ; }
        float[] nrm = [0, 0, 1, 0, 0, 1, 0, 0, 1, -0.8f, 0, 0.6f, -0.8f, 0, 0.6f, -0.8f, 0, 0.6f];
        return Build(pos, nrm, [0, 1, 2, 3, 4, 5], ClothMaterial);
    }

    /// <summary>Buried, per node: the strand's two root vertices, 5 mm inside the skin.</summary>
    private static bool[] StrandRoot(BodyRetarget.Sets sets)
    {
        var buried = new bool[sets.NodeCount];
        buried[sets.NodeOf[3]] = buried[sets.NodeOf[4]] = true;
        return buried;
    }

    [Fact]
    [Trait("Plan", "AC-slay-ride-bust-clip-7")]
    public void A_rooted_strand_through_the_cloth_does_not_hold_back_its_clearing()
    {
        // [AC-slay-ride-bust-clip-7] The bump through the sheet's middle; the strand stands across its first corner's way
        // out. Rooted, the strand is no layer and the face clears; without the rule the layer guard puts that corner back.
        var garment = SheetWithStrand();
        var sets = BodyRetarget.Sets.From(garment);
        (float CornerA, float Depth) Run()
        {
            var (check, delta, s2) = LaidOnSetup(garment, Bumped(SagBump), _ => false, StrandRoot(sets));
            float worst = 0f;
            BodyRetarget.ClearFaces(check, delta, new float[s2.NodeCount], ref worst);
            return (delta[s2.NodeOf[0]].Z, check.Depth(0, delta));
        }
        var (moved, cleared) = Run();
        var (held, _) = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoRootedCrossing: true), Run);
        Assert.True(cleared < 0.0001f, $"rooted: the skin should be cleared, but is {cleared * 1000:F2} mm through");
        Assert.True(moved > 0.001f, $"rooted: the corner under the strand should go out with its face, moved {moved * 1000:F2} mm");
        Assert.True(held < 0.0001f, $"without the rule the layer guard should put that corner back, moved {held * 1000:F2} mm");
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-12")]
    public void A_tucked_piece_larger_than_a_strand_is_still_a_layer()
    {
        // [EDGE-slay-ride-bust-clip-12] Buried at its root but 120 mm tall: a garment's piece, not a strand — no rooted
        // triangle, and the same face settle as without the rule.
        var garment = SheetWithStrand(span: 0.12f);
        var sets = BodyRetarget.Sets.From(garment);
        var (check, _, _) = LaidOnSetup(garment, Bumped(SagBump), _ => false, StrandRoot(sets));
        Assert.DoesNotContain(true, check.Rooted);
        Assert.DoesNotContain(true, check.RootedNode);
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-12")]
    public void A_small_piece_not_buried_is_still_a_layer()
    {
        // [EDGE-slay-ride-bust-clip-12] A strand-sized piece with no buried vertex — a bow laid on the cloth — is a layer.
        var garment = SheetWithStrand();
        var sets = BodyRetarget.Sets.From(garment);
        var (check, _, _) = LaidOnSetup(garment, Bumped(SagBump), _ => false, new bool[sets.NodeCount]);
        Assert.DoesNotContain(true, check.Rooted);
        var (rooted, _, _) = LaidOnSetup(garment, Bumped(SagBump), _ => false, StrandRoot(sets));
        Assert.Equal([false, true], rooted.Rooted);
        Assert.True(rooted.RootedNode[sets.NodeOf[5]] && rooted.RootedNode[sets.NodeOf[3]]);
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-13")]
    public void A_node_shared_with_a_rooted_piece_is_not_rooted()
    {
        // [EDGE-slay-ride-bust-clip-13] The strand's top welded onto the sheet's corner: the strand's own triangle is still
        // rooted, but that node is the sheet's too, and is not.
        var garment = SheetWithStrand(weld: true);
        var sets = BodyRetarget.Sets.From(garment);
        Assert.Equal(sets.NodeOf[0], sets.NodeOf[5]);
        var (check, _, _) = LaidOnSetup(garment, Bumped(SagBump), _ => false, StrandRoot(sets));
        Assert.False(check.RootedNode[sets.NodeOf[0]]);
        Assert.True(check.RootedNode[sets.NodeOf[3]]);
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-5")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-40")]
    public void Laid_on_cloth_beside_a_push_is_not_dragged_out()
    {
        // [EDGE-slay-ride-bust-clip-5] Hidden_cloth_beside_a_fresh_clip_is_not_dragged_out with the tucked vertex laid on
        // (0.5 mm in, not 2): now in the push set at its authored depth, it still takes none of the clip's spread.
        var (_, pairs) = CreatedClip(ClothMaterial);
        var pos = new List<float>
        {
            0.228f, -0.002f, 0f,
            0.232f, -0.002f, 0f,
            0.230f,  0.002f, 0f,
            0.1995f, 0f,     0f,
        };
        var tris = new List<int> { 0, 1, 2, 0, 2, 3 };
        for (int k = 0; k < 40; k++)
        {
            int b = pos.Count / 3;
            float x = 5f + k * 0.01f;
            pos.AddRange([x, 5f, 5f, x + 0.001f, 5f, 5f, x, 5.001f, 5f]);
            tris.AddRange([b, b + 1, b + 2]);
        }
        var nrm = new float[pos.Count];
        for (int k = 0; k < nrm.Length; k += 3) nrm[k + 2] = 1f;
        var garment = Build(pos.ToArray(), nrm, tris.ToArray(), ClothMaterial);

        var solved = BodyRetarget.Solve(garment, pairs);

        Assert.True(Delta(solved, 0).Length() > 0f, "the clip beside it should have been pushed, or this proves nothing");
        Assert.Equal(0f, Delta(solved, 3).Length(), 6);
        var dragged = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoLaidOnSpreadGuard: true), () => BodyRetarget.Solve(garment, pairs));
        Assert.True(Delta(dragged, 3).Length() > 1e-5f, "without the guard the spread should drag it, or this proves nothing");
    }

    /// <summary>A grid 0.5 mm off the +Z face with every other vertex laid 0.5 mm inside it, refit onto a face whose centre
    /// stands 8 mm out: the push leaves the grid inside around the bump, and the settle smooths it there.</summary>
    private static ModelParts HalfLaidOn()
    {
        var garment = Grid(0.2005f);
        for (int v = 0; v < garment.Positions.Length / 3; v += 2) garment.Positions[v * 3 + 2] = 0.1995f;
        return garment;
    }

    [Fact]
    [Trait("Plan", "AC-slay-ride-bust-clip-6")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-31")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-40")]
    public void A_laid_on_node_takes_the_settle_no_deeper_than_authored()
    {
        // [AC-slay-ride-bust-clip-6] [EDGE-slay-ride-bust-clip-31] Laid-on nodes in the settle region move with their
        // neighbours (the settle is the only difference from NoSettle here; up to 1.5 mm) — but none ends deeper than it
        // was authored. The settle moves them most of all: in this checkerboard each is a dimple between cloth standing
        // out, which is what it smooths (1.5 mm, the ordinary cloth 1.1 mm).
        var garment = HalfLaidOn();
        var target = Bumped(0.008f);
        var on = Solve(garment, Cube(0.20f, SkinMaterial), target);
        var off = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoSettle: true), () => Solve(garment, Cube(0.20f, SkinMaterial), Bumped(0.008f)));
        int count = garment.Positions.Length / 3;
        float settled = Enumerable.Range(0, count / 2 + 1).Select(i => 2 * i).Where(v => v < count)
                                  .Max(v => (Delta(on, v) - Delta(off, v)).Length());
        Assert.True(settled > 1e-5f, "the settle should move laid-on nodes here, or this proves nothing");
        Assert.True(settled <= 0.0016f, $"the settle moved a laid-on node {settled * 1000:F3} mm");
        var depths = Depths(garment, on, target);
        for (int v = 0; v < count; v += 2)
        {
            // No deeper than authored. [EDGE-slay-ride-bust-clip-40] Outward it goes with the pushed cloth beside it, no more
            // than 1 mm off this 8 mm bump; the Slay Ride standoff gates bound it on the real bodice.
            if (float.IsNaN(depths[v])) continue;
            Assert.True(depths[v] <= 0.0005f + 0.00005f, $"vertex {v} {depths[v] * 1000:F3} mm inside");
            Assert.True(depths[v] >= -0.001f - 0.00005f, $"vertex {v} {-depths[v] * 1000:F3} mm off the skin");
        }
    }

    [Fact]
    [Trait("Plan", "AC-slay-ride-bust-clip-9")]
    public void Every_new_knob_restores_the_previous_output()
    {
        // [AC-slay-ride-bust-clip-9] Each knob reaches its rule (the output moves with it where the rule acts), and all of
        // them together are the refit before the change: here on a laid-on grid, where the spread guard has nothing left to
        // guard once the laid-on hold is off. The byte-for-byte proof on real refits is the release's: Slay Ride's 21 sizes
        // with every knob on matched the build before (and GenitalSwitchesTests pins the synthetic refits).
        var garment = HalfLaidOn();
        string Run(string tune) => string.Join(",", BodyRetarget.WithTuning(RetargetInputs.ParseTune(tune.Length == 0 ? null : tune),
            () => { var s = Solve(garment, Cube(0.20f, SkinMaterial), Bumped(0.008f)); return Enumerable.Range(0, garment.Positions.Length / 3).Select(v => Delta(s, v)).ToArray(); }));
        string all = Run("");
        string off = Run(GenitalSwitchesTests.HeldRulesOff);
        Assert.NotEqual(all, off);
        Assert.NotEqual(all, Run("NoLaidOnHold"));
        Assert.Equal(off, Run(GenitalSwitchesTests.HeldRulesOff + ",NoLaidOnSpreadGuard"));
        Assert.Equal(off, Run("NoLaidOnHold,NoRootedCrossing,NoRootedCoverMargin"));   // nothing authored through, nothing rooted
    }

    [Theory]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-6")]
    [InlineData(0.0025f, false)]
    [InlineData(0.0015f, true)]
    public void A_face_authored_deeper_than_the_settle_cap_is_still_left(float through, bool held)
    {
        // [EDGE-slay-ride-bust-clip-6] The made-on skin's bump through a face's middle as authored: up to ClearFaceDeepest
        // the face is held at that depth; deeper, it is the author's and left out of the face settle, as before.
        var garment = Sheet(new(-0.15f, -0.15f, SheetZ), new(0.15f, -0.15f, SheetZ), new(0f, 0.15f, SheetZ));
        var traced = new List<string>();
        BodyRetarget.FaceTrace.Value = (_, why) => traced.Add(why);
        try
        {
            var made = Bumped(SheetZ - 0.2f + through);
            var (check, _, _) = LaidOnSetup(garment, Bumped(0.006f), _ => false, source: made);
            if (held)
            {
                Assert.Single(check.Faces);
                Assert.InRange(check.AuthoredDepth[0], through - 0.0006f, through + 0.0001f);
                Assert.True(check.HeldAsAuthored(0));
            }
            else
            {
                Assert.Empty(check.Faces);
                Assert.Contains("authored-through", traced);
            }
        }
        finally { BodyRetarget.FaceTrace.Value = null; }
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-7")]
    public void Held_faces_are_left_to_the_face_settle()
    {
        // [EDGE-slay-ride-bust-clip-7] A held face (authored through 1.5 mm) takes no underbust lift and no skin-through
        // push of its own: the face settle alone brings it back to its authored depth, never clear.
        var garment = Sheet(new(-0.15f, -0.15f, SheetZ), new(0.15f, -0.15f, SheetZ), new(0f, 0.15f, SheetZ));
        var made = Bumped(SheetZ - 0.2f + 0.0015f);
        Assert.True(IdentityCorrespondence.TryBuild(made, Bumped(0.006f), "chest", out var built, out string r), r);
        var solved = BodyRetarget.Solve(garment, [new BodyRetarget.SlotPair("_top", built!, Bumped(0.006f))]);
        var (check, _, sets) = LaidOnSetup(garment, Bumped(0.006f), _ => false, source: made);
        var delta = new SecondSkinWriter.Vec3[sets.NodeCount];
        for (int v = 0; v < 3; v++)
        {
            var d = solved.Edit.DeltaAt(v);
            delta[sets.NodeOf[v]] = new SecondSkinWriter.Vec3(d.X, d.Y, d.Z);
        }
        float depth = check.Depth(0, delta);
        Assert.InRange(depth, check.AuthoredDepth[0] - 0.0002f, check.AuthoredDepth[0] + 0.0002f);
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-11")]
    public void The_knee_pass_never_sinks_a_held_face()
    {
        // [EDGE-slay-ride-bust-clip-11] A grid half laid 0.5 mm into the made-on skin, half 0.5 mm clear of it, every face
        // but the held ones the knee pass's: it holds the clear half off the skin, and no held face beside it (the row
        // across the step shares corners with it) ends deeper than it began.
        var garment = Grid(0.1995f);
        for (int v = 0; v < garment.Positions.Length / 3; v++)
            if (garment.Positions[v * 3] >= 0f) garment.Positions[v * 3 + 2] = 0.2005f;
        var laid = BodyRetarget.Sets.From(garment);
        var (check, delta, sets) = LaidOnSetup(garment, Cube(0.20f, SkinMaterial), n => laid.NodeAt[n].Z < 0.2f);
        var held = Enumerable.Range(0, check.Faces.Count).Where(check.HeldAsAuthored).ToList();
        Assert.NotEmpty(held);
        var was = held.ToDictionary(f => f, f => check.Depth(TriOf(check, f), delta));
        var goal = new BodyRetarget.FaceGoal(Enumerable.Range(0, check.Faces.Count).Where(f => !check.HeldAsAuthored(f)).ToHashSet(),
                                             BodyRetarget.KneeStandoff, BodyRetarget.KneeBudget);
        float worst = 0f;
        BodyRetarget.ClearFaces(check, delta, new float[sets.NodeCount], ref worst, null, goal, out var tally);
        Assert.True(tally.Moved > 0, "the knee pass should move the clear half, or this proves nothing");
        Assert.All(held, f => Assert.True(check.Depth(TriOf(check, f), delta) <= was[f] + 1e-5f,
                                          $"held face {f} sank: {was[f] * 1000:F3} -> {check.Depth(TriOf(check, f), delta) * 1000:F3} mm"));
    }

    /// <summary>The triangle of <see cref="BodyRetarget.FaceCheck.Tris"/> face <paramref name="f"/> was made from.</summary>
    private static int TriOf(BodyRetarget.FaceCheck check, int f) => check.FaceOfTri.IndexOf(f);
}
