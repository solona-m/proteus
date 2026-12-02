using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Xunit;
using Vec3 = Proteus.Services.SecondSkinWriter.Vec3;

namespace Proteus.Tests;

/// <summary>
/// A piece of cloth the author covered with another stays behind it. Reported on a tank top over a bra: after a refit
/// onto a larger breast the bra came through the top across the front.
/// </summary>
public class LayerOrderTests
{
    private const float Gap = 0.003f;
    private const float Step = 0.005f;
    private const int Side = 5;

    /// <summary>Two flat sheets facing +Z, the second <see cref="Gap"/> in front of the first: two pieces, one model.</summary>
    private static ModelParts Layered(string innerMaterial, string outerMaterial)
    {
        var pos = new List<float>();
        var nrm = new List<float>();
        var inner = new List<int>();
        var outer = new List<int>();
        for (int layer = 0; layer < 2; layer++)
        {
            int start = pos.Count / 3;
            for (int y = 0; y < Side; y++)
                for (int x = 0; x < Side; x++)
                {
                    pos.AddRange([x * Step, y * Step, layer * Gap]);
                    nrm.AddRange([0f, 0f, 1f]);
                }
            var tris = layer == 0 ? inner : outer;
            for (int y = 0; y + 1 < Side; y++)
                for (int x = 0; x + 1 < Side; x++)
                {
                    int a = start + y * Side + x;
                    tris.AddRange([a, a + 1, a + Side + 1, a, a + Side + 1, a + Side]);
                }
        }
        var p = pos.ToArray();
        ModelPart Part(int sub, string material, int[] tris) => new()
        {
            Mesh = 0, Submesh = sub, Island = -1, Label = $"1.{sub + 1}", Material = material, Triangles = tris,
            Ordinals = Enumerable.Range(0, tris.Length / 3).ToArray(), AttributeMask = 0,
            Min = Vector3.Zero, Max = new Vector3(Side * Step, Side * Step, Gap), Toggleable = true,
        };
        return new ModelParts
        {
            Positions = p,
            Normals = nrm.ToArray(),
            MeshSpans = [new MeshSpan(0, 0, p.Length / 3)],
            Parts = [Part(0, innerMaterial, inner.ToArray()), Part(1, outerMaterial, outer.ToArray())],
            AttributeNames = [],
            Min = Vector3.Zero,
            Max = new Vector3(Side * Step, Side * Step, Gap),
            ShatteredSubmeshes = new Dictionary<string, int>(),
        };
    }

    /// <summary>The middle point of the inner sheet, as a vertex.</summary>
    private const int Middle = (Side / 2) * Side + Side / 2;

    private static Vec3[] ThroughTheTop(BodyRetarget.Sets sets)
    {
        // Every point carried 10 mm out with the body; the middle of the inner sheet 5 mm further, through the outer.
        var delta = new Vec3[sets.NodeCount];
        for (int n = 0; n < sets.NodeCount; n++) delta[n] = new Vec3(0f, 0f, 0.01f);
        delta[sets.NodeOf[Middle]] = new Vec3(0f, 0f, 0.015f);
        return delta;
    }

    [Fact]
    public void A_covered_point_brought_through_its_cover_goes_back_behind_it()
    {
        var garment = Layered("/mt_c0201e6143_top_a.mtrl", "/mt_c0201e6143_top_b.mtrl");
        var sets = BodyRetarget.Sets.From(garment);
        var layered = BodyRetarget.GarmentCloth(garment, sets);
        var covered = BodyRetarget.CoveredPoints(sets, layered);
        Assert.Contains(covered, c => c.Node == sets.NodeOf[Middle]);

        var delta = ThroughTheTop(sets);
        var outerBefore = Enumerable.Range(Side * Side, Side * Side).Select(v => delta[sets.NodeOf[v]]).ToArray();
        BodyRetarget.KeepLayerOrder(sets, covered, delta, null, layered);

        // Behind the outer sheet (which is now at 3 + 10 mm), by the kept gap; the inner sheet was authored at 0.
        float z = delta[sets.NodeOf[Middle]].Z;
        Assert.True(z <= Gap + 0.01f - BodyRetarget.LayerOrderGap + 1e-5f, $"inner middle at {z * 1000:F2} mm");
        // The cover is the piece seen, and stays where it was put.
        Assert.Equal(outerBefore, Enumerable.Range(Side * Side, Side * Side).Select(v => delta[sets.NodeOf[v]]));
    }

    [Fact]
    public void Layers_that_kept_their_order_are_left_alone()
    {
        var garment = Layered("/mt_c0201e6143_top_a.mtrl", "/mt_c0201e6143_top_b.mtrl");
        var sets = BodyRetarget.Sets.From(garment);
        var layered = BodyRetarget.GarmentCloth(garment, sets);
        var delta = new Vec3[sets.NodeCount];
        for (int n = 0; n < sets.NodeCount; n++) delta[n] = new Vec3(0f, 0f, 0.01f);
        var was = (Vec3[])delta.Clone();

        Assert.Equal(0, BodyRetarget.KeepLayerOrder(sets, BodyRetarget.CoveredPoints(sets, layered), delta, null, layered));
        Assert.Equal(was, delta);
    }

    [Fact]
    public void A_point_facing_in_is_not_covered_by_the_layer_beneath_it()
    {
        // The outer sheet faces IN, as a lining's inside does: along its normal lies the inner sheet, which is beneath
        // it, not over it. Kept "behind" that, it would be pushed outward.
        var garment = Layered("/mt_c0201e6143_top_a.mtrl", "/mt_c0201e6143_top_b.mtrl");
        for (int v = Side * Side; v < 2 * Side * Side; v++) garment.Normals[v * 3 + 2] = -1f;
        var sets = BodyRetarget.Sets.From(garment);
        var layered = BodyRetarget.GarmentCloth(garment, sets);
        var covered = BodyRetarget.CoveredPoints(sets, layered, BodyRetarget.FacesOneWay(garment, sets));

        var outer = Enumerable.Range(Side * Side, Side * Side).Select(v => sets.NodeOf[v]).ToHashSet();
        Assert.DoesNotContain(covered, c => outer.Contains(c.Node));
    }

    // ── the skin floor: no move of the layer order takes cloth deeper into the drawn skin than it stood ────────────────
    // Slay Ride on Rue+ Yiggle Large: the fur trim's lifts, faded onto the bodice beside it, drove the bodice up to 19 mm
    // into the breast — the pull is held to the skin, the lift was not.

    /// <summary>The drawn skin under the sheets, facing +Z, <see cref="SkinBelow"/> under the inner sheet's middle.</summary>
    private static BodyRetarget.TargetBody FlatSkin() => Skin(0f);

    /// <summary>
    /// The drawn skin under the sheets, <see cref="SkinBelow"/> under the inner sheet's middle and falling away from it by
    /// <paramref name="curve"/> times the squared distance (per metre): a dome, as a breast is under the bodice.
    /// </summary>
    private static BodyRetarget.TargetBody Skin(float curve, float height = -SkinBelow)
    {
        const int count = 49;
        const float step = 0.00125f, from = -0.02f;
        const float mid = (Side - 1) * Step / 2f;
        var pos = new List<float>();
        var nrm = new List<float>();
        var tris = new List<int>();
        for (int i = 0; i < count; i++)
        for (int k = 0; k < count; k++)
        {
            float x = from + i * step, y = from + k * step, dx = x - mid, dy = y - mid;
            pos.AddRange([x, y, height - curve * (dx * dx + dy * dy)]);
            var n = Vector3.Normalize(new Vector3(2f * curve * dx, 2f * curve * dy, 1f));
            nrm.AddRange([n.X, n.Y, n.Z]);
        }
        for (int i = 0; i + 1 < count; i++)
        for (int k = 0; k + 1 < count; k++)
        {
            int a = i * count + k, b = a + count, c = a + 1, d = b + 1;
            tris.AddRange([a, b, d, a, d, c]);
        }
        var p = pos.ToArray();
        var min = new Vector3(from, from, MathF.Min(height, height - curve * 0.0008f));
        var max = new Vector3(from + (count - 1) * step, from + (count - 1) * step, MathF.Max(height, height - curve * 0.0008f));
        var body = new ModelParts
        {
            Positions = p,
            Normals = nrm.ToArray(),
            MeshSpans = [new MeshSpan(0, 0, p.Length / 3)],
            Parts =
            [
                new ModelPart
                {
                    Mesh = 0, Submesh = 0, Island = -1, Label = "0.0", Material = "/mt_c0201b0001_bibo.mtrl",
                    Triangles = tris.ToArray(), Ordinals = Enumerable.Range(0, tris.Count / 3).ToArray(),
                    AttributeMask = 0, Min = min, Max = max, Toggleable = true,
                },
            ],
            AttributeNames = [],
            Min = min,
            Max = max,
            ShatteredSubmeshes = new Dictionary<string, int>(),
        };
        Assert.True(IdentityCorrespondence.TryBuild(body, body, "chest", out var same, out string why), why);
        return BodyRetarget.TargetBody.Build([new BodyRetarget.SlotPair("_top", same!, body)], null, null, before: false);
    }

    private const float SkinBelow = 0.0005f;

    /// <summary>
    /// The outer sheet's middle point taken for covered by the inner sheet's face under it, and dragged 5 mm down through
    /// that face into the skin: it has no room to go back, so the whole shortfall lifts the inner sheet away from it —
    /// which here is into the body, as the fur trim's lift was on the bodice beside it.
    /// </summary>
    private static (BodyRetarget.Sets Sets, bool[] Layered, List<BodyRetarget.Covered> Covered, Vec3[] Delta) LiftedInward()
    {
        var garment = Layered("/mt_c0201e6143_top_a.mtrl", "/mt_c0201e6143_top_b.mtrl");
        var sets = BodyRetarget.Sets.From(garment);
        var layered = BodyRetarget.GarmentCloth(garment, sets);
        int a = Middle, b = Middle + 1, c = Middle + Side + 1;   // the inner face under the outer middle, wound +Z
        // Facing -1: away from the covered point as authored, which lay above the face.
        var covered = new List<BodyRetarget.Covered>
        {
            new(sets.NodeOf[Side * Side + Middle], sets.NodeOf[a], sets.NodeOf[b], sets.NodeOf[c], 0f, 0f, Gap, -1f),
        };
        var delta = new Vec3[sets.NodeCount];
        delta[sets.NodeOf[Side * Side + Middle]] = new Vec3(0f, 0f, -0.005f);
        return (sets, layered, covered, delta);
    }

    private static float Standoff(BodyRetarget.Sets sets, Vec3[] delta, int vertex)
        => sets.NodeAt[sets.NodeOf[vertex]].Z + delta[sets.NodeOf[vertex]].Z + SkinBelow;

    /// <summary>How far a vertex stands off the drawn skin, signed: negative inside.</summary>
    private static float Off(BodyRetarget.TargetBody drawn, BodyRetarget.Sets sets, Vec3[] delta, int vertex)
    {
        int n = sets.NodeOf[vertex];
        var p = new Vector3(sets.NodeAt[n].X + delta[n].X, sets.NodeAt[n].Y + delta[n].Y, sets.NodeAt[n].Z + delta[n].Z);
        Assert.True(drawn.Deepest(p, 0.03f, out var hit), $"vertex {vertex} found no skin");
        return Vector3.Dot(p - hit.Point, hit.Normal);
    }

    [Theory]
    [InlineData(0f)]    // flat
    [InlineData(8f)]    // a dome falling 0.8 mm to the sheet's edges (1.6 mm to its corners), as a breast under a bodice
    [InlineData(-100f)] // a bowl, as the crease under a breast: a move along it, held only by the plane at its start, sinks
    [Trait("Plan", "AC-bodice-nipple-clip-5")]
    [Trait("Plan", "EDGE-bodice-nipple-clip-5")]
    public void A_cover_lift_spread_inward_never_sinks_cloth_into_the_skin(float curve)
    {
        var drawn = Skin(curve);
        var (_, _, _, start) = LiftedInward();

        // Without the floor, the inner sheet is lifted into the skin: the mechanism, reproduced.
        var (sets, layered, covered, delta) = LiftedInward();
        var startOff = Enumerable.Range(0, Side * Side).Select(v => Off(drawn, sets, start, v)).ToArray();
        BodyRetarget.WithTuning(BodyRetarget.Tuned with { NoLayerFloor = true },
                                () => BodyRetarget.KeepLayerOrder(sets, covered, delta, null, layered, drawn, floor: true));
        float sunk = Enumerable.Range(0, Side * Side).Min(v => Off(drawn, sets, delta, v));
        Assert.True(sunk < -0.001f, $"without the floor the inner sheet should sink into the skin, lowest {sunk * 1000:F2} mm");

        // With it, over all three rounds, no inner point ends deeper than it stood or the skin, whichever is less deep.
        (sets, layered, covered, delta) = LiftedInward();
        BodyRetarget.KeepLayerOrder(sets, covered, delta, null, layered, drawn, floor: true);
        for (int v = 0; v < Side * Side; v++)
        {
            float off = Off(drawn, sets, delta, v);
            Assert.True(off >= MathF.Min(startOff[v], 0f) - 0.0001f,
                        $"inner vertex {v} at {off * 1000:F2} mm off the skin, from {startOff[v] * 1000:F2}");
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-bodice-nipple-clip-2")]
    public void A_node_without_a_skin_reading_is_not_floored()
    {
        // The skin 50 mm below the sheets, past the push-out's probe: no reading anywhere, so nothing to floor.
        var (sets, layered, covered, floored) = LiftedInward();
        for (int n = 0; n < sets.NodeCount; n++) floored[n] = new Vec3(floored[n].X, floored[n].Y, floored[n].Z + 0.05f);
        var unfloored = (Vec3[])floored.Clone();
        var drawn = FlatSkin();
        BodyRetarget.KeepLayerOrder(sets, covered, floored, null, layered, drawn, floor: true);
        BodyRetarget.KeepLayerOrder(sets, covered, unfloored, null, layered, drawn, floor: false);
        Assert.Equal(unfloored, floored);
    }

    [Fact]
    [Trait("Plan", "AC-bodice-nipple-clip-6")]
    public void The_floor_turns_no_triangle_over()
    {
        var (sets, layered, covered, delta) = LiftedInward();
        BodyRetarget.KeepLayerOrder(sets, covered, delta, null, layered, FlatSkin(), floor: true);
        Assert.Equal(0, BodyRetarget.FoldedTriangles(sets, delta));
    }

    [Fact]
    [Trait("Plan", "EDGE-bodice-nipple-clip-1")]
    public void A_point_already_inside_is_never_moved_further_in()
    {
        // The inner middle — a corner of the lifted face — already 2 mm inside the skin when the pass begins.
        var (sets, layered, covered, delta) = LiftedInward();
        delta[sets.NodeOf[Middle]] = new Vec3(0f, 0f, -0.0025f);
        float start = Standoff(sets, delta, Middle);
        Assert.True(start < 0f);

        BodyRetarget.KeepLayerOrder(sets, covered, delta, null, layered, FlatSkin(), floor: true);
        Assert.True(Standoff(sets, delta, Middle) >= start - 1e-5f,
                    $"moved from {start * 1000:F2} to {Standoff(sets, delta, Middle) * 1000:F2} mm off the skin");
    }

    [Fact]
    [Trait("Plan", "EDGE-bodice-nipple-clip-6")]
    [Trait("Plan", "AC-bodice-nipple-clip-8")]
    public void A_pull_within_room_is_unchanged_by_the_floor()
    {
        // A covered point brought through its cover and pulled back behind it, far off the skin: no lift, nothing to floor.
        var garment = Layered("/mt_c0201e6143_top_a.mtrl", "/mt_c0201e6143_top_b.mtrl");
        var sets = BodyRetarget.Sets.From(garment);
        var layered = BodyRetarget.GarmentCloth(garment, sets);
        var covered = BodyRetarget.CoveredPoints(sets, layered);
        var drawn = FlatSkin();

        var floored = ThroughTheTop(sets);
        BodyRetarget.KeepLayerOrder(sets, covered, floored, null, layered, drawn, floor: true);
        var unfloored = ThroughTheTop(sets);
        BodyRetarget.WithTuning(BodyRetarget.Tuned with { NoLayerFloor = true },
                                () => BodyRetarget.KeepLayerOrder(sets, covered, unfloored, null, layered, drawn, floor: true));
        Assert.Equal(unfloored, floored);
        Assert.True(floored[sets.NodeOf[Middle]].Z < 0.015f, "the covered point should still have gone back behind");
    }

    [Theory]
    [InlineData(8f, 0.009f)]      // a dome, the bra's middle carried to 15 mm standing ~6 mm off it
    [InlineData(-100f, 0.0115f)]  // a bowl rising round the bra's middle to its edges
    [Trait("Plan", "EDGE-bodice-nipple-clip-6")]
    public void A_pull_alone_over_curved_skin_is_unchanged_by_the_floor(float curve, float height)
    {
        // A bra brought through its top and pulled back behind it over a curved skin: the floor and its read where a
        // lifted point's move ends leave a pull alone as it was, however the skin curves under it.
        var garment = Layered("/mt_c0201e6143_top_a.mtrl", "/mt_c0201e6143_top_b.mtrl");
        var sets = BodyRetarget.Sets.From(garment);
        var layered = BodyRetarget.GarmentCloth(garment, sets);
        var covered = BodyRetarget.CoveredPoints(sets, layered);
        var drawn = Skin(curve, height);
        var floored = ThroughTheTop(sets);
        BodyRetarget.KeepLayerOrder(sets, covered, floored, null, layered, drawn, floor: true);
        var unfloored = ThroughTheTop(sets);
        BodyRetarget.WithTuning(BodyRetarget.Tuned with { NoLayerFloor = true },
                                () => BodyRetarget.KeepLayerOrder(sets, covered, unfloored, null, layered, drawn, floor: true));
        Assert.Equal(unfloored, floored);
        Assert.NotEqual(ThroughTheTop(sets), floored);   // it did pull
    }

    [Fact]
    [Trait("Plan", "EDGE-bodice-nipple-clip-3")]
    public void Without_a_drawn_skin_or_the_flag_the_floor_does_nothing()
    {
        // No skin to floor against (no push-out); the outfit order's lift-only call, even over skin; the flag off: as before.
        foreach (var (drawn, liftOnly, floor) in new (BodyRetarget.TargetBody? Drawn, bool LiftOnly, bool Floor)[]
                 { (null, false, true), (FlatSkin(), true, true), (FlatSkin(), false, false) })
        {
            var (sets, layered, covered, floored) = LiftedInward();
            BodyRetarget.KeepLayerOrder(sets, covered, floored, null, layered, drawn, liftOnly, floor);
            var (_, _, _, unfloored) = LiftedInward();
            BodyRetarget.WithTuning(BodyRetarget.Tuned with { NoLayerFloor = true },
                                    () => BodyRetarget.KeepLayerOrder(sets, covered, unfloored, null, layered, drawn, liftOnly, floor));
            Assert.Equal(unfloored, floored);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-bodice-nipple-clip-4")]
    [Trait("Plan", "AC-bodice-nipple-clip-9")]
    public void A_game_tops_refit_keeps_the_layer_order_as_it_was()
    {
        // A game top's refit clears its body (clearBody): Solve passes the floor off, and the inward lift is as before.
        Assert.False(BodyRetarget.LayerFloorFor(clearBody: true));
        Assert.True(BodyRetarget.LayerFloorFor(clearBody: false));
        var drawn = FlatSkin();
        var (sets, layered, covered, cleared) = LiftedInward();
        BodyRetarget.KeepLayerOrder(sets, covered, cleared, null, layered, drawn, floor: BodyRetarget.LayerFloorFor(clearBody: true));
        var (_, _, _, before) = LiftedInward();
        BodyRetarget.WithTuning(BodyRetarget.Tuned with { NoLayerFloor = true },
                                () => BodyRetarget.KeepLayerOrder(sets, covered, before, null, layered, drawn, floor: true));
        Assert.Equal(before, cleared);
        Assert.True(Enumerable.Range(0, Side * Side).Min(v => Off(drawn, sets, cleared, v)) < -0.001f,
                    "the inward lift should have run unfloored, or this proves nothing");
    }

    [Fact]
    [Trait("Plan", "AC-bodice-nipple-clip-8")]
    public void A_cover_lifted_outward_is_not_held_back_by_the_floor()
    {
        // A bra under a top, brought through it by the refit, its middle a hair off the skin: it cannot go back, so the
        // top is lifted off it — outward, which the floor never takes back.
        var garment = Layered("/mt_c0201e6143_top_a.mtrl", "/mt_c0201e6143_top_b.mtrl");
        var sets = BodyRetarget.Sets.From(garment);
        var layered = BodyRetarget.GarmentCloth(garment, sets);
        var covered = BodyRetarget.CoveredPoints(sets, layered);
        var drawn = Skin(0f, 0.0149f);   // 0.1 mm under the bra's middle, carried to 15 mm

        var floored = ThroughTheTop(sets);
        BodyRetarget.KeepLayerOrder(sets, covered, floored, null, layered, drawn, floor: true);
        var unfloored = ThroughTheTop(sets);
        BodyRetarget.WithTuning(BodyRetarget.Tuned with { NoLayerFloor = true },
                                () => BodyRetarget.KeepLayerOrder(sets, covered, unfloored, null, layered, drawn, floor: true));
        Assert.Equal(unfloored, floored);
        // The top over the bra's middle was lifted: in front of the bra again.
        int topOverMiddle = sets.NodeOf[Side * Side + Middle];
        Assert.True(floored[topOverMiddle].Z + Gap > floored[sets.NodeOf[Middle]].Z,
                    "the top should have been lifted in front of the bra");
        Assert.True(floored[topOverMiddle].Z > 0.01f + 1e-5f, "the top should have been lifted");
    }

    [Fact]
    public void A_body_mods_alternatives_are_not_layers()
    {
        // Two pubic hair meshes on the same skin, one switched on at a time: keeping one behind the other would sink
        // whichever is drawn into the skin.
        var garment = Layered("/mt_c0201b0001_bibopube.mtrl", "/mt_c0201b0001_betterpube.mtrl");
        var sets = BodyRetarget.Sets.From(garment);
        var layered = BodyRetarget.GarmentCloth(garment, sets);
        Assert.Empty(BodyRetarget.CoveredPoints(sets, layered));

        var delta = ThroughTheTop(sets);
        var was = (Vec3[])delta.Clone();
        BodyRetarget.KeepLayerOrder(sets, BodyRetarget.CoveredPoints(sets, layered), delta, null, layered);
        Assert.Equal(was, delta);
    }

    // ── a cover rooted in the body (slay-ride-bust-clip) ─────────────────────────────────────────────────────────────
    //
    // Slay Ride's fur cards are rooted in the chest and stand through the bodice as authored. Pulled back behind them down
    // to the skin under each corner, the bodice's large faces sagged through the breast between corners: a point pulled
    // back behind a strand rooted on all three corners stops RootedCoverMargin short of the skin.

    /// <summary>The outer sheet's nodes as rooted strands (all of them, or only those for which <paramref name="which"/>
    /// holds).</summary>
    private static bool[] RootedOuter(BodyRetarget.Sets sets, Func<int, bool>? which = null)
    {
        var rooted = new bool[sets.NodeCount];
        for (int v = Side * Side; v < 2 * Side * Side; v++)
            if (which == null || which(v)) rooted[sets.NodeOf[v]] = true;
        return rooted;
    }

    /// <summary>The cover face over the inner middle: the outer sheet's corners of the covered pair.</summary>
    private static int[] CoverOf(BodyRetarget.Sets sets, List<BodyRetarget.Covered> covered)
    {
        var c = covered.First(p => p.Node == sets.NodeOf[Middle]);
        return [c.A, c.B, c.C];
    }

    /// <summary>
    /// The inner sheet standing <paramref name="off"/> off flat skin, the outer sheet's nodes for which
    /// <paramref name="sunk"/> holds (by vertex, 0..Side²) brought <paramref name="past"/> behind it: the inner sheet comes
    /// through. Returns the moves, after <see cref="BodyRetarget.KeepLayerOrder"/> with the floor and
    /// <paramref name="rooted"/> (or none), under <paramref name="tuning"/> when given.
    /// </summary>
    private static Vec3[] SunkTop(float off, float past, Func<int, bool> sunk, Func<BodyRetarget.Sets, bool[]?> rooted,
                                  out BodyRetarget.Sets sets, BodyRetarget.Tuning? tuning = null, bool floor = true,
                                  bool withSkin = true, bool liftOnly = false)
    {
        var garment = Layered("/mt_c0201e6143_top_a.mtrl", "/mt_c0201e6143_top_b.mtrl");
        var s = BodyRetarget.Sets.From(garment);
        var layered = BodyRetarget.GarmentCloth(garment, s);
        var covered = BodyRetarget.CoveredPoints(s, layered);
        var delta = new Vec3[s.NodeCount];
        for (int v = 0; v < Side * Side; v++)
            if (sunk(v)) delta[s.NodeOf[Side * Side + v]] = new Vec3(0f, 0f, -(Gap + past));
        var drawn = withSkin ? Skin(0f, height: -off) : null;
        var cover = rooted(s);
        int Run() => BodyRetarget.KeepLayerOrder(s, covered, delta, null, layered, drawn, liftOnly, floor, cover);
        if (tuning != null) BodyRetarget.WithTuning(tuning, Run); else Run();
        sets = s;
        return delta;
    }

    /// <summary>Where vertex <paramref name="v"/> of the inner sheet (or, with <paramref name="outer"/>, the outer) ends.</summary>
    private static float Z(BodyRetarget.Sets sets, Vec3[] delta, int v, bool outer = false)
    {
        int n = sets.NodeOf[(outer ? Side * Side : 0) + v];
        return sets.NodeAt[n].Z + delta[n].Z;
    }

    private static readonly BodyRetarget.Tuning NoMargin = new(NoRootedCoverMargin: true);

    [Fact]
    [Trait("Plan", "AC-slay-ride-bust-clip-7")]
    public void A_cloth_behind_a_rooted_strand_is_held_off_the_skin_by_the_margin()
    {
        // [AC-slay-ride-bust-clip-7] The inner sheet 2 mm off the skin, a rooted outer sheet sunk 2.9 mm behind it: the
        // inner sheet is not pulled down to the skin (it stands within the margin already). The strand is lifted only by
        // what the pull could not give before the margin, so it may end behind the cloth, by no more than the margin took
        // (a fur root behind the bodice). Without the margin (the knob, or no rooted cover), the 1495 pull takes the cloth
        // down toward the skin.
        var held = SunkTop(0.002f, 0.0029f, _ => true, s => RootedOuter(s), out var sets);
        Assert.True(Z(sets, held, Middle) >= -1e-4f, $"inner middle {Z(sets, held, Middle) * 1000:F2} mm, pulled into the margin");
        float front = Z(sets, held, Middle, outer: true) - Z(sets, held, Middle);
        Assert.True(front >= BodyRetarget.LayerOrderGap - 0.002f - 2e-4f, $"the strand {front * 1000:F2} mm in front of the cloth");
        var knob = SunkTop(0.002f, 0.0029f, _ => true, s => RootedOuter(s), out _, NoMargin);
        var plain = SunkTop(0.002f, 0.0029f, _ => true, _ => null, out _);
        Assert.Equal(plain, knob);
        Assert.True(Z(sets, knob, Middle) < -0.001f, $"without the margin, {Z(sets, knob, Middle) * 1000:F2} mm");
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-33")]
    public void A_rooted_strand_can_end_behind_the_cloth_the_margin_held_off()
    {
        // [EDGE-slay-ride-bust-clip-33] Intended: the strand's lift is taken from the pull before the margin, so behind an
        // all-rooted cover the strand ends behind the cloth by what the margin held back (here about 1.5 mm) — on Slay
        // Ride a fur root inside the chest, behind the bodice. Without the margin the order holds.
        var held = SunkTop(0.002f, 0.0029f, _ => true, s => RootedOuter(s), out var sets);
        float front = Z(sets, held, Middle, outer: true) - Z(sets, held, Middle);
        Assert.InRange(front, -0.002f, -0.001f);
        var knob = SunkTop(0.002f, 0.0029f, _ => true, s => RootedOuter(s), out _, NoMargin);
        Assert.True(Z(sets, knob, Middle, outer: true) - Z(sets, knob, Middle) >= -2e-4f);
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-28")]
    public void A_cloth_behind_a_rooted_strand_within_the_margin_is_not_pulled_closer()
    {
        // [EDGE-slay-ride-bust-clip-28] Standing 5 mm off the skin and 4.9 mm through a rooted strand: pulled back only
        // as far as 3 mm off the skin, never closer; without the margin it goes on toward the skin.
        var held = SunkTop(0.005f, 0.0049f, _ => true, s => RootedOuter(s), out var sets);
        float stood = 0.005f + Z(sets, held, Middle);
        Assert.True(stood >= BodyRetarget.RootedCoverMargin - 1e-4f, $"{stood * 1000:F2} mm off the skin");
        Assert.True(stood < 0.005f - 0.001f, "still pulled back as far as the margin allows");
        var knob = SunkTop(0.005f, 0.0049f, _ => true, s => RootedOuter(s), out _, NoMargin);
        Assert.True(0.005f + Z(sets, knob, Middle) < BodyRetarget.RootedCoverMargin - 0.001f);
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-29")]
    public void The_margin_needs_the_floor_and_a_skin()
    {
        // [EDGE-slay-ride-bust-clip-29] No floor, no drawn skin, or the lift-only pass: the rooted cover changes nothing.
        foreach (var (floor, skin, liftOnly) in new[] { (false, true, false), (true, false, false), (true, true, true) })
        {
            var rooted = SunkTop(0.002f, 0.0029f, _ => true, s => RootedOuter(s), out _, floor: floor, withSkin: skin, liftOnly: liftOnly);
            var plain = SunkTop(0.002f, 0.0029f, _ => true, _ => null, out _, floor: floor, withSkin: skin, liftOnly: liftOnly);
            Assert.Equal(plain, rooted);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-14")]
    public void A_game_tops_refit_is_unchanged_by_the_margin()
    {
        // [EDGE-slay-ride-bust-clip-14] A game top's refit keeps the order without the floor (LayerFloorFor): no margin.
        Assert.False(BodyRetarget.LayerFloorFor(clearBody: true));
        var rooted = SunkTop(0.002f, 0.0029f, _ => true, s => RootedOuter(s), out _, floor: BodyRetarget.LayerFloorFor(true));
        var plain = SunkTop(0.002f, 0.0029f, _ => true, _ => null, out _, floor: BodyRetarget.LayerFloorFor(true));
        Assert.Equal(plain, rooted);
    }

    /// <summary>Strand rooted on the outer sheet's last two columns only: the faces over the inner middle are not all rooted.</summary>
    private static bool[] RootedEdge(BodyRetarget.Sets sets) => RootedOuter(sets, v => (v - Side * Side) % Side >= 3);

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-30")]
    public void A_real_layer_beside_a_rooted_strand_gets_no_margin()
    {
        // [EDGE-slay-ride-bust-clip-30] The whole top sunk through the cloth 2 mm off the skin; only its last two columns
        // are a rooted strand. The inner middle, whose own cover is not all rooted, ends behind that cover, and as close to
        // the skin as without the margin.
        var now = SunkTop(0.002f, 0.0029f, _ => true, RootedEdge, out var sets);
        var knob = SunkTop(0.002f, 0.0029f, _ => true, RootedEdge, out _, NoMargin);
        Assert.True(Z(sets, now, Middle, outer: true) - Z(sets, now, Middle) >= -2e-4f, "the middle in front of its cover");
        float stood = 0.002f + Z(sets, now, Middle), stoodKnob = 0.002f + Z(sets, knob, Middle);
        if (stoodKnob < BodyRetarget.RootedCoverMargin)
            Assert.True(stood < BodyRetarget.RootedCoverMargin, $"given the margin: {stood * 1000:F2} mm off the skin");
        // And the rooted columns do take it.
        Assert.True(0.002f + Z(sets, now, Side - 1) > 0.002f + Z(sets, knob, Side - 1) + 0.0005f, "the rooted columns kept off the skin");
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-30")]
    public void A_bra_beside_a_rooted_strand_stays_behind_the_top()
    {
        // [EDGE-slay-ride-bust-clip-30] Lumme's bra beside a rooted strand: every bra point under a part of the top that
        // is not all rooted ends behind the top above it.
        var now = SunkTop(0.002f, 0.0029f, _ => true, RootedEdge, out var sets);
        for (int v = 0; v < Side * Side; v++)
        {
            if (v % Side >= 2) continue;   // under the columns a face rooted on all three corners can cover
            Assert.True(Z(sets, now, v, outer: true) - Z(sets, now, v) >= -2e-4f,
                        $"vertex {v}: the bra {(Z(sets, now, v) - Z(sets, now, v, outer: true)) * 1000:F2} mm in front of the top");
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-13")]
    public void A_partly_rooted_cover_pulls_as_before()
    {
        // [EDGE-slay-ride-bust-clip-13] Two of the cover's three corners rooted: an ordinary cover, bit for bit.
        var garment = Layered("/mt_c0201e6143_top_a.mtrl", "/mt_c0201e6143_top_b.mtrl");
        var sets = BodyRetarget.Sets.From(garment);
        var layered = BodyRetarget.GarmentCloth(garment, sets);
        var covered = BodyRetarget.CoveredPoints(sets, layered);
        int left = CoverOf(sets, covered)[0];
        var partly = RootedOuter(sets, v => sets.NodeOf[v] != left);
        var now = ThroughTheTop(sets);
        BodyRetarget.KeepLayerOrder(sets, covered, now, null, layered, FlatSkin(), floor: true, rootedCover: partly);
        var plain = ThroughTheTop(sets);
        BodyRetarget.KeepLayerOrder(sets, covered, plain, null, layered, FlatSkin(), floor: true);
        Assert.Equal(plain[sets.NodeOf[Middle]], now[sets.NodeOf[Middle]]);
    }

    [Fact]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-15")]
    public void Without_rooted_covers_the_layer_order_is_unchanged()
    {
        // [EDGE-slay-ride-bust-clip-15] No rooted node (null or all false), or the knob: byte for byte what it was, floor
        // included.
        var garment = Layered("/mt_c0201e6143_top_a.mtrl", "/mt_c0201e6143_top_b.mtrl");
        var sets = BodyRetarget.Sets.From(garment);
        var layered = BodyRetarget.GarmentCloth(garment, sets);
        var covered = BodyRetarget.CoveredPoints(sets, layered);
        var none = ThroughTheTop(sets);
        BodyRetarget.KeepLayerOrder(sets, covered, none, null, layered, Skin(8f), floor: true);
        var allFalse = ThroughTheTop(sets);
        BodyRetarget.KeepLayerOrder(sets, covered, allFalse, null, layered, Skin(8f), floor: true,
                                    rootedCover: new bool[sets.NodeCount]);
        Assert.Equal(none, allFalse);
        var knob = ThroughTheTop(sets);
        BodyRetarget.WithTuning(NoMargin, () => BodyRetarget.KeepLayerOrder(sets, covered, knob, null, layered, Skin(8f),
                                                                           floor: true, rootedCover: RootedOuter(sets)));
        Assert.Equal(none, knob);
    }

    /// <summary>
    /// Lumme's case near the skin: the inner sheet standing 2 mm off flat skin, its middle brought 2.9 mm through the outer
    /// sheet (the bra through the tank top). Returns how far the inner middle ends behind the outer sheet above it
    /// (positive: behind).
    /// </summary>
    private static float BraBehindTop(BodyRetarget.Tuning? tuning = null)
    {
        var delta = SunkTop(0.002f, 0.0029f,
                            v => v is Middle or Middle + 1 or Middle + Side + 1 or Middle - 1 or Middle - Side or Middle + Side or Middle - Side - 1,
                            _ => null, out var sets, tuning);
        return Z(sets, delta, Middle, outer: true) - Z(sets, delta, Middle);
    }

    [Fact]
    [Trait("Plan", "AC-slay-ride-bust-clip-7")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-15")]
    public void A_bra_near_the_skin_stays_behind_the_top_it_came_through()
    {
        // [AC-slay-ride-bust-clip-7] [EDGE-slay-ride-bust-clip-15] Lumme's bra and tank top, 2 mm off the skin: the bra ends
        // behind the top (0.50 mm, as 1495; a margin for every cover put it 1.5 mm in front), the same with the knob.
        float behind = BraBehindTop();
        Assert.True(behind >= 0.00045f, $"the bra {behind * 1000:F2} mm behind the top");
        Assert.Equal(behind, BraBehindTop(NoMargin));
    }
}
