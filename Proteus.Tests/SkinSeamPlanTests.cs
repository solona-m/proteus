using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>What converted skin needs, worked out on plain arrays with stand-in maps whose seam and turn are known.</summary>
public class SkinSeamPlanTests
{
    /// <summary>A sheet turned half way round, its two halves swapped over: a seam at u = 0.5, and every frame pointing the other
    /// way.</summary>
    internal static (float U, float V)? Turned(float u, float v, int side) => u < 0.5f ? (0.5f - u, 1f - v) : (1.5f - u, 1f - v);

    /// <summary>A flat grid facing +Z at x 1.., whose uv is its place on the sheet.</summary>
    internal static SkinSeamPlan.Input Grid(float[] us, float[] vs, bool mirrored = false, float x0 = 1f,
                                            IReadOnlyList<(int, ushort)>? morphs = null, Vector2[]? spares = null)
    {
        var uv = vs.SelectMany(v => us.Select(u => new Vector2(u, v))).Concat(spares ?? []).ToArray();
        var slots = new List<ushort>();
        for (int r = 0; r + 1 < vs.Length; r++)
            for (int c = 0; c + 1 < us.Length; c++)
            {
                ushort a = (ushort)(r * us.Length + c), b = (ushort)(a + 1), d = (ushort)(a + us.Length), e = (ushort)(d + 1);
                slots.AddRange([a, b, e, a, e, d]);
            }
        return new(uv.Select(p => new Vector3(x0 + p.X, p.Y, 0f)).ToArray(), uv.Select(_ => Vector3.UnitZ).ToArray(),
                   uv.Select(p => (p.X, p.Y)).ToArray(), new (float, float)[uv.Length],
                   uv.Select(p => (sbyte)MathF.Sign(x0 + p.X)).ToArray(), [.. slots],
                   Enumerable.Range(0, slots.Count / 3).Select(t => t * 3).ToArray(), morphs ?? [], mirrored);
    }

    /// <summary>Columns whose last edge ends a hair past the seam at 0.5, and rows.</summary>
    private static readonly float[] Us = [0.301f, 0.351f, 0.401f, 0.451f, 0.5002f], Vs = [0.3f, 0.35f, 0.4f, 0.45f];

    private static float Degrees(SkinSeamPlan.Complex32 z) => MathF.Atan2(z.Sin, z.Cos) * 180f / MathF.PI;

    private static Vector2[] FinalUvs(SkinSeamPlan.Input i, SkinSeamPlan.Result r, UVRemapService.UvConversion map)
        => i.Source.Select((s, v) => map(s.U - i.Shift[v].U, s.V - i.Shift[v].V, i.Sides[v]) is { } q
                                     ? new Vector2(q.U + i.Shift[v].U, q.V + i.Shift[v].V) : new Vector2(s.U, s.V))
            .Concat(r.Added.Select(a => new Vector2(a.U, a.V))).ToArray();

    private static float LongestEdge(SkinSeamPlan.Input i, SkinSeamPlan.Result r, UVRemapService.UvConversion map)
    {
        var uv = FinalUvs(i, r, map);
        return i.Triangles.Max(t => Enumerable.Range(0, 3).Max(k => Vector2.Distance(uv[r.Slots[t + k]], uv[r.Slots[t + (k + 1) % 3]])));
    }

    [Fact]
    [Trait("Plan", "AC-gen3-skin-seams-3")]
    public void Every_drawn_vertex_gets_the_maps_turn()
    {
        var input = Grid([.. Us, 0.5011f], Vs);                     // the last column is so thin that its clamped corners meet
        var r = SkinSeamPlan.Make(input, Turned, split: true);
        Assert.NotEmpty(r.Added);
        foreach (int v in r.Slots.Distinct()) Assert.Equal(180f, MathF.Abs(Degrees(r.Turn[v])), 1f);
        Assert.DoesNotContain(true, r.Flip);

        // Unsplit, every crossing triangle is smeared and says nothing, and its vertices still turn.
        var flat = SkinSeamPlan.Make(input, Turned, split: false);
        Assert.Empty(flat.Added);
        Assert.Equal(flat.Crossing, flat.Left);
        foreach (int v in flat.Slots.Distinct()) Assert.Equal(180f, MathF.Abs(Degrees(flat.Turn[v])), 1f);
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-1")]
    public void A_replacement_turns_with_its_slot()
    {
        // Slot 1 of a triangle well inside the sheet re-pointed to a spare; slot 19 is the seam column's far corner.
        var still = SkinSeamPlan.Make(Grid(Us, Vs, spares: [new(0.351f, 0.301f), new(0.501f, 0.301f)]), Turned, split: true);
        var input = Grid(Us, Vs, morphs: [(1, 20), (19, 21)], spares: [new(0.351f, 0.301f), new(0.501f, 0.301f)]);
        var r = SkinSeamPlan.Make(input, Turned, split: true);

        Assert.Equal(20, r.Morphs[0]);                                            // no seam near: itself
        Assert.Equal(180f, MathF.Abs(Degrees(r.Turn[20])), 1f);
        int copy = r.Morphs[1];
        Assert.True(copy >= 22, "the replacement past the seam was not given a corner of its own");
        Assert.Equal(21, r.Added[copy - 22].Of);
        Assert.InRange(r.Added[copy - 22].U, 0f, 0.01f);                           // on the triangle's side: 0.5 - 0.4999
        Assert.Equal(180f, MathF.Abs(Degrees(r.Turn[copy])), 1f);
        for (int v = 0; v < 20; v++) Assert.Equal(still.Turn[v], r.Turn[v]);      // and no base vertex noticed
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-5")]
    public void Duplicates_stay_in_their_own_tile()
    {
        var at = Grid(Us, Vs);
        var moved = at with { Source = at.Source.Select(s => (s.U + 2f, s.V - 1f)).ToArray(), Shift = at.Source.Select(_ => (2f, -1f)).ToArray() };
        var (a, b) = (SkinSeamPlan.Make(at, Turned, true), SkinSeamPlan.Make(moved, Turned, true));
        Assert.NotEmpty(a.Added);
        Assert.Equal(a.Added.Count, b.Added.Count);
        foreach (var (x, y) in a.Added.Zip(b.Added))
        {
            Assert.Equal(x.Of, y.Of);
            Assert.Equal(x.U + 2f, y.U, 2e-3f);
            Assert.Equal(x.V - 1f, y.V, 2e-3f);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-6")]
    public void Skin_off_the_map_keeps_its_uv_and_frame()
    {
        static (float, float)? Hole(float u, float v, int side) => u < 0.38f ? null : Turned(u, v, side);
        var input = Grid(Us, Vs);
        var r = SkinSeamPlan.Make(input, Hole, split: true);
        foreach (var t in input.Triangles.Where(t => Enumerable.Range(0, 3).All(k => input.Source[input.Slots[t + k]].U < 0.38f)))
            for (int k = 0; k < 3; k++)
            {
                Assert.Equal(input.Slots[t + k], r.Slots[t + k]);
                Assert.Equal(SkinSeamPlan.Complex32.None, r.Turn[r.Slots[t + k]]);
            }
        Assert.Equal(6, r.Left);                                                 // the column over the hole's edge: 3 quads
    }

    [Theory]
    [Trait("Plan", "EDGE-gen3-skin-seams-6")]
    [InlineData(false)]
    [InlineData(true)]
    public void Unmapped_vertices_are_pinned_and_not_a_source(bool mirrored)
    {
        // A mirrored source on the -X side: converted vertices flip, these must not.
        static (float, float)? Hole(float u, float v, int side) => u < 0.38f ? null : (1f - u, 1f - v);
        var input = Grid(Us, Vs, mirrored, x0: -3f);
        var r = SkinSeamPlan.Make(input, Hole, split: true);
        var bare = input with { Triangles = input.Triangles.Where(t => Enumerable.Range(0, 3).All(k => input.Source[input.Slots[t + k]].U >= 0.38f)).ToArray() };
        var alone = SkinSeamPlan.Make(bare, Hole, split: true);
        for (int v = 0; v < input.Source.Length; v++)
            if (input.Source[v].U < 0.38f)
            {
                Assert.Equal(SkinSeamPlan.Complex32.None, r.Turn[v]);
                Assert.False(r.Flip[v]);
            }
            else
            {
                Assert.Equal(Degrees(alone.Turn[v]), Degrees(r.Turn[v]), 0.01f);
                Assert.Equal(mirrored, r.Flip[v]);
            }
    }

    [Theory]
    [Trait("Plan", "EDGE-gen3-skin-seams-6")]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NaN)]
    [InlineData(1e9f)]
    public async System.Threading.Tasks.Task A_uv_that_is_no_place_ends_and_is_left_as_it_was(float v)
    {
        // The seam column's second vertex, in triangles that cross.
        var input = Grid(Us, Vs);
        input.Source[9] = (0.5002f, v);
        static (float, float)? Clamped(float u, float w, int side) => Turned(u, Math.Clamp(w, 0f, 1f), side);
        var r = await System.Threading.Tasks.Task.Run(() => SkinSeamPlan.Make(input, Clamped, split: true))
                                                 .WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(SkinSeamPlan.Complex32.None, r.Turn[9]);
        Assert.DoesNotContain(r.Added, a => a.Of == 9);
        Assert.Equal([14, 19], r.Added.Select(a => a.Of).Order());               // row 0's corner is only in a triangle with the lost one
        Assert.All(r.Turn, t => Assert.True(float.IsFinite(t.Cos) && float.IsFinite(t.Sin)));
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-7")]
    public void Tiny_and_huge_crossing_triangles_are_both_split()
    {
        const float pixel = 1f / 4095f;
        var tiny = Grid([0.5f - 0.6f * pixel, 0.5f + 0.2f * pixel], [0.4f, 0.4f + 0.5f * pixel]);
        var huge = Grid([0.05f, 0.95f], [0.1f, 0.9f]);
        foreach (var input in new[] { tiny, huge })
        {
            Assert.True(LongestEdge(input, SkinSeamPlan.Make(input, Turned, split: false), Turned) > 0.8f, "the fixture does not cross the seam");
            var r = SkinSeamPlan.Make(input, Turned, split: true);
            Assert.Equal(2, r.Crossing);
            Assert.Equal(0, r.Left);
            var uv = FinalUvs(input, r, Turned);
            foreach (int t in input.Triangles)
            {
                var sides = Enumerable.Range(0, 3).Select(k => uv[r.Slots[t + k]].X > 0.5f).Distinct();
                Assert.Single(sides);                                            // all three corners in one half of the sheet
            }
        }
    }

    /// <summary>A mirrored sheet doubled: the affine alone.</summary>
    private static (float U, float V)? Doubled(float u, float v, int side) => (side < 0 ? 0.5f - u * 0.5f : 0.5f + u * 0.5f, v);

    /// <summary>A band around the body's midline, -X columns to +X ones, its uv u growing away from the front (or to the back).</summary>
    private static SkinSeamPlan.Input Midline(bool front)
    {
        float[] xs = [-0.2f, -0.1f, 0f, 0.1f, 0.2f];
        var grid = Grid(xs, Vs, mirrored: true, x0: 0f);
        return grid with
        {
            Source = grid.Source.Select(s => (front ? MathF.Abs(s.U) : 1f - MathF.Abs(s.U), s.V)).ToArray(),
            Sides = grid.Positions.Select(p => (sbyte)(MathF.Abs(p.X) < 1e-4f ? 0 : MathF.Sign(p.X))).ToArray(),
        };
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-8")]
    public void A_mirrored_sheet_splits_behind_and_flips_one_side()
    {
        var front = Midline(front: true);
        var f = SkinSeamPlan.Make(front, Doubled, split: true);
        Assert.Empty(f.Added);                                                   // one surface across the front
        Assert.Equal(0, f.Crossing);

        var back = Midline(front: false);
        var b = SkinSeamPlan.Make(back, Doubled, split: true);
        Assert.Equal(Vs.Length, b.Added.Count);                                  // the midline column, once more for -X
        Assert.All(b.Added, a => Assert.InRange(a.U, 0f, 0.003f));
        Assert.True(LongestEdge(back, b, Doubled) < 0.2f);

        foreach (var (input, r) in new[] { (front, f), (back, b) })
        {
            for (int v = 0; v < input.Sides.Length; v++) Assert.Equal(input.Sides[v] < 0, r.Flip[v]);
            for (int v = input.Sides.Length; v < r.Flip.Length; v++) Assert.True(r.Flip[v]);
            foreach (int v in r.Slots.Distinct()) Assert.Equal(0f, Degrees(r.Turn[v]), 1f);   // v runs as it did
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-8")]
    public void A_front_midline_triangle_across_a_seam_is_not_folded_back()
    {
        // A seam at u 0.56 on the +X half; one triangle reaches from past it over the midline to -X.
        static (float, float)? Seam(float u, float v, int side)
        {
            float d = side < 0 ? 0.5f - u * 0.5f : 0.5f + u * 0.5f;
            return (d > 0.56f ? d - 0.5f : d, v);
        }
        var one = Grid([0f, 1f], [0f, 1f], mirrored: true) with
        {
            Positions = [new(-0.02f, 1f, 0f), new(0.14f, 1f, 0f), new(0.02f, 1.1f, 0f), default],
            Source = [(0.02f, 0.3f), (0.14f, 0.3f), (0.02f, 0.4f), (0f, 0f)],
            Sides = [-1, 1, 1, 0], Slots = [0, 1, 2], Triangles = [0],
        };
        var r = SkinSeamPlan.Make(one, Seam, split: true);
        Assert.Equal(1, r.Crossing);
        Assert.Equal(0, r.Slots[0]);                                             // at 0.49, next to the rest: not folded onto 0.51
        var copy = Assert.Single(r.Added);
        Assert.Equal(1, copy.Of);
        Assert.InRange(copy.U, 0.55f, 0.5601f);
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-9")]
    public void Neighbours_on_one_side_share_duplicates()
    {
        var input = Grid(Us, Vs);
        var r = SkinSeamPlan.Make(input, Turned, split: true);
        Assert.Equal(6, r.Crossing);
        Assert.Equal(Vs.Length, r.Added.Count);                                  // one per row, however many triangles meet there
        Assert.Equal(Vs.Length, r.Added.Select(a => a.Of).Distinct().Count());
        Assert.True(LongestEdge(input, r, Turned) < 0.1f);
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-13")]
    public void A_folded_patch_does_not_scatter_frames()
    {
        // A patch in the middle where the map turns a further 120 degrees, as the real one does between the toes.
        static (float, float)? Folded(float u, float v, int side)
        {
            if (MathF.Abs(u - 0.25f) > 0.012f || MathF.Abs(v - 0.25f) > 0.012f) return (1f - u, 1f - v);
            float a = 2f * MathF.PI / 3f, x = u - 0.25f, y = v - 0.25f;
            return (0.75f - (x * MathF.Cos(a) - y * MathF.Sin(a)), 0.75f - (x * MathF.Sin(a) + y * MathF.Cos(a)));
        }
        var steps = Enumerable.Range(0, 21).Select(i => 0.15f + i * 0.01f).ToArray();
        var input = Grid(steps, steps);
        var r = SkinSeamPlan.Make(input, Folded, split: true);
        float worst = input.Triangles.Max(t => Enumerable.Range(0, 3).Max(k =>
        {
            var (a, b) = (r.Turn[r.Slots[t + k]], r.Turn[r.Slots[t + (k + 1) % 3]]);
            return MathF.Acos(Math.Clamp(a.Cos * b.Cos + a.Sin * b.Sin, -1f, 1f)) * 180f / MathF.PI;
        }));
        Assert.True(worst < 90f, $"two corners of a triangle turn {worst:F0} degrees apart");
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-19")]
    public void Sixty_thousand_triangles_finish_in_time()
    {
        var steps = Enumerable.Range(0, 174).Select(i => 0.2f + i * 0.0035f).ToArray();
        var input = Grid(steps, steps);
        Assert.True(input.Triangles.Length > 59000);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var r = SkinSeamPlan.Make(input, Turned, split: true);
        Assert.NotEmpty(r.Added);
        Assert.True(clock.ElapsedMilliseconds < 5000, $"took {clock.ElapsedMilliseconds} ms");   // 1 s is the budget; CI is slow
    }
}
