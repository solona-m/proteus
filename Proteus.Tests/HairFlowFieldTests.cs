using System;
using System.Linq;
using System.Numerics;
using Proteus.Services.HairFlow;
using Xunit;
using static Proteus.Services.HairFlow.HairFlowField;

namespace Proteus.Tests;

/// <summary>Turning hair directions: along a drag, and into their neighbours.</summary>
public class HairFlowFieldTests
{
    private static readonly Vector3 Up = Vector3.UnitY, Right = Vector3.UnitX, Eye = Vector3.UnitZ;

    private static Touch[] All(int n, float weight = 1f) => Enumerable.Range(0, n).Select(i => new Touch(i, weight)).ToArray();
    private static Vector3[] Same(int n, Vector3 v) => Enumerable.Repeat(v, n).ToArray();
    private static float Degrees(Vector3 a, Vector3 b) => MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1f, 1f)) * 180f / MathF.PI;

    private static void Near(Vector3 expected, Vector3 got) => Assert.True(Vector3.Distance(expected, got) < 1e-3f, $"{got}, not {expected}");

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-1")]
    public void Combed_direction_looks_parallel_to_the_drag_on_a_tilted_card()
    {
        // A card turned 60 degrees from the eye, either way, and combed down and to the right.
        var drag = Vector3.Normalize(new Vector3(1, -1, 0));
        foreach (float tilt in new[] { 60f, -60f, 0f })
        {
            var n = Vector3.Transform(Vector3.UnitZ, Matrix4x4.CreateRotationY(tilt * MathF.PI / 180f));
            var (current, set) = (new[] { Up }, new bool[1]);
            Comb(current, set, All(1), drag, Eye, [n], 1f);
            Assert.True(set[0]);
            Assert.Equal(0f, Vector3.Dot(current[0], n), 1e-4f);
            var seen = Vector3.Normalize(current[0] with { Z = 0 });
            Near(-drag, seen);   // stored tip to root
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-1")]
    public void Opposite_stroke_turns_neighbours_the_same_way()
    {
        // Strands a few degrees either side of straight against the comb, on both faces of a card.
        var current = new[] { -3f, -1f, 0f, 1f, 3f, -3f, 3f }.Select(a => Vector3.Transform(-Up, Matrix4x4.CreateRotationZ(a * MathF.PI / 180f))).ToArray();
        Vector3[] normals = [Eye, Eye, Eye, Eye, Eye, -Eye, -Eye];
        var set = new bool[7];
        for (int dab = 0; dab < 3; dab++)
        {
            Comb(current, set, All(7), -Up, Eye, normals, 0.3f);
            Assert.All(current, c => Assert.Equal(1f, c.Length(), 1e-4f));
            if (dab == 0) Assert.Single(current.Select(c => MathF.Sign(c.X)).Distinct());
            for (int i = 1; i < 7; i++) Assert.True(Degrees(current[i - 1], current[i]) < 8f, $"dab {dab}: {current[i - 1]} beside {current[i]}");
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-4")]
    public void Stroke_into_the_surface_changes_nothing()
    {
        var (current, set) = (new[] { Right, Right }, new bool[2]);
        Comb(current, set, All(2), Up, Eye, [Up, Vector3.Zero], 1f);   // edge-on to the eye and square to the drag; no normal
        Assert.Equal([Right, Right], current);
        Assert.Equal([false, false], set);
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-2")]
    public void Smooth_turns_a_hard_edge_into_a_gradient()
    {
        // A strip 20 mm long, the left half pointing up and the right half sideways.
        const int N = 41;
        var places = Enumerable.Range(0, N).Select(i => new Vector3(i * 0.0005f, 0, 0)).ToArray();
        var current = Enumerable.Range(0, N).Select(i => i < N / 2 ? Up : Right).ToArray();
        var set = new bool[N];
        float last = 91f;
        for (int dab = 0; dab < 6; dab++)
        {
            Smooth(current, set, All(N), places, Same(N, Eye), 0.004f, 0.5f);
            float worst = Enumerable.Range(1, N - 1).Max(i => Degrees(current[i - 1], current[i]));
            Assert.True(worst < last, $"dab {dab}: {worst} degrees between neighbours, {last} before");
            Assert.All(current, c => Assert.Equal(1f, c.Length(), 1e-4f));
            last = worst;
        }
        Assert.True(last < 20f, $"still {last} degrees");
        Assert.InRange(Degrees(Up, current[N / 2]), 20f, 70f);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-2")]
    public void Cancelling_neighbours_leave_the_vertex_alone()
    {
        var current = Enumerable.Range(0, 20).Select(i => i % 2 == 0 ? Up : -Up).ToArray();
        var before = current.ToArray();
        var set = new bool[20];
        Smooth(current, set, All(20), Same(20, Vector3.Zero), Same(20, Eye), 0.004f, 1f);
        Assert.Equal(before, current);
        Assert.DoesNotContain(true, set);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-30")]
    public void Smooth_blends_two_unconnected_cards()
    {
        // Two cards 1 mm apart, crossing, each with its own facing.
        var places = Enumerable.Range(0, 20).Select(i => new Vector3(i % 10 * 0.0005f, 0, i < 10 ? 0 : 0.001f)).ToArray();
        var current = Enumerable.Range(0, 20).Select(i => i < 10 ? Up : Right).ToArray();
        var normals = Enumerable.Range(0, 20).Select(i => i < 10 ? Eye : -Eye).ToArray();
        for (int dab = 0; dab < 10; dab++) Smooth(current, new bool[20], All(20), places, normals, 0.004f, 0.5f);
        Assert.True(Degrees(current[5], current[15]) < 5f, $"{current[5]} beside {current[15]}");
        Assert.InRange(Degrees(Up, current[5]), 30f, 60f);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-30")]
    public void Smooth_gives_both_sides_of_a_uv_split_one_direction()
    {
        var places = new[] { new Vector3(0, 0, 0), new(0.001f, 0, 0), new(0.001f, 0, 0), new(0.002f, 0, 0) };
        var current = new[] { Up, Up, Right, Right };
        for (int dab = 0; dab < 20; dab++) Smooth(current, new bool[4], All(4), places, Same(4, Eye), 0.002f, 1f);
        Near(current[1], current[2]);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-31")]
    public void Comb_and_smooth_remove_the_part_along_the_normal()
    {
        // Directions from before the hair was turned: leaning out of the surface, and straight out of it.
        var leaning = Vector3.Normalize(new Vector3(0.5f, 0.5f, 0.7f));
        foreach (float rate in new[] { 0.2f, 1f })
        {
            var current = new[] { leaning, Eye };
            Comb(current, new bool[2], All(2), -Up, Eye, Same(2, Eye), rate);
            Assert.All(current, c => Assert.Equal(0f, Vector3.Dot(c, Eye), 1e-4f));
            Near(Up, current[1]);   // nothing of it lay in the surface, so the comb decides outright

            current = [leaning, leaning, Eye];
            Smooth(current, new bool[3], All(3), Same(3, Vector3.Zero), Same(3, Eye), 0.004f, rate);
            Assert.All(current, c => Assert.Equal(0f, Vector3.Dot(c, Eye), 1e-4f));
            Near(Vector3.Normalize(new(1, 1, 0)), current[2]);
        }
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-1")]
    public void The_rim_of_the_brush_changes_nothing_and_the_middle_most()
    {
        var current = Same(3, Right);
        var set = new bool[3];
        Comb(current, set, [new(0, 1f), new(1, 0.5f), new(2, 0f)], -Up, Eye, Same(3, Eye), 0.8f);
        Assert.Equal(72f, Degrees(Right, current[0]), 0.1f);
        Assert.Equal(36f, Degrees(Right, current[1]), 0.1f);
        Assert.Equal(Right, current[2]);
        Assert.Equal([true, true, false], set);
    }
}
