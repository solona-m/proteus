using System;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// <see cref="FaceUvRewriter.IslandShifts"/> — which whole UV tile each island of a garment's own skin sits in, so a skin
/// laid out across tiles (Romper's: some islands at v -1..0, the rest at 0..1) is converted island by island where the
/// game draws it, instead of being clamped to the sheet's edge and torn into stripes.
/// </summary>
public class FaceUvIslandShiftsTests
{
    /// <summary>Triangles over their own vertices: <c>n</c> triangles, vertices 3t..3t+2.</summary>
    private static ushort[] Separate(int n)
    {
        var t = new ushort[n * 3];
        for (int i = 0; i < t.Length; i++) t[i] = (ushort)i;
        return t;
    }

    private static (float U, float V)[] Tri(params (float U, float V)[] uv) => uv;

    // [EDGE-skin-uv-tiles-3]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-3")]
    public void A_vertex_on_the_tile_line_takes_its_islands_tile()
    {
        var uv = Tri((0.3f, -0.5f), (0.4f, -0.2f), (0.35f, 0f));
        var s = FaceUvRewriter.IslandShifts(uv, Separate(1), 0f, 0f);
        for (int i = 0; i < 3; i++) Assert.Equal(-1f, s[i].V);
    }

    // [EDGE-skin-uv-tiles-5]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-5")]
    public void A_replacement_never_widens_its_bases_island()
    {
        // Vertices 0-2: an island wholly in tile -1. Vertex 3: a morph replacement of vertex 0, named by no triangle,
        // whose own uv (bad data, or a UV morph) is far up in tile 0.
        var uv = Tri((0.3f, -0.8f), (0.4f, -0.7f), (0.35f, -0.6f), (0.3f, 0.5f));
        var s = FaceUvRewriter.IslandShifts(uv, Separate(1), 0f, 0f, [(0, 3)]);
        for (int i = 0; i < 3; i++) Assert.Equal(-1f, s[i].V);
        Assert.Equal(-1f, s[3].V);
    }

    // [EDGE-skin-uv-tiles-6]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-6")]
    public void A_one_point_island_keeps_the_slack_rule()
    {
        var uv = Tri((0.3f, 0.2f), (0.4f, 0.3f), (0.35f, 0.4f), (0.3f, -0.0001f), (0.3f, -0.5f));
        var s = FaceUvRewriter.IslandShifts(uv, Separate(1), 0f, 0f);
        Assert.Equal(0f, s[3].V);    // a rounding step below the line is still on the tile
        Assert.Equal(-1f, s[4].V);   // well inside the tile below
    }

    // [EDGE-skin-uv-tiles-12]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-12")]
    public void Indices_and_morph_pairs_past_the_vertex_count_are_ignored()
    {
        var uv = Tri((0.3f, -0.8f), (0.4f, -0.7f), (0.35f, -0.6f));
        var s = FaceUvRewriter.IslandShifts(uv, [0, 1, 7, 0, 1, 2], 0f, 0f, [(9, 1), (0, 12)]);
        Assert.Equal(3, s.Length);
        for (int i = 0; i < 3; i++) Assert.Equal(-1f, s[i].V);
    }

    // [EDGE-skin-uv-tiles-13]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-13")]
    public void Morph_precedence_is_own_island_then_first_pair()
    {
        var uv = Tri(
            (0.3f, 0.2f), (0.4f, 0.3f), (0.35f, 0.4f),        // 0-2: an island in tile 0
            (0.3f, -0.8f), (0.4f, -0.7f), (0.35f, -0.6f),     // 3-5: an island in tile -1
            (0.3f, 0.6f), (0.4f, 0.7f), (0.35f, 0.8f),        // 6-8: another island in tile 0
            (0.3f, -0.005f));                                  // 9: a replacement no triangle names
        var pairs = new (ushort Base, ushort Replacement)[]
        {
            (3, 1),   // (i) vertex 1 is named by a triangle: its own island's tile wins over its base's
            (4, 9),   // (ii) the first pair for vertex 9: a base in tile -1 ...
            (6, 9),   //      ... wins over a later one in tile 0
        };
        var s = FaceUvRewriter.IslandShifts(uv, Separate(3), 0f, 0f, pairs);
        Assert.Equal(0f, s[1].V);
        Assert.Equal(-1f, s[9].V);
    }

    [Fact]
    public void Islands_follow_triangles()
    {
        // Triangles 0 and 1 share vertex 2, so they are one island; alone, triangle 1 would sit wholly in tile -1, but
        // joined to triangle 0 the island crosses the line and keeps 0. Triangle 2 is its own island, in tile -1.
        var uv = Tri(
            (0.3f, 0.2f), (0.4f, 0.3f), (0.35f, -0.005f),
            (0.3f, -0.8f), (0.4f, -0.7f),
            (0.3f, -0.6f), (0.4f, -0.5f), (0.35f, -0.4f));
        ushort[] tris = [0, 1, 2, 2, 3, 4, 5, 6, 7];
        var s = FaceUvRewriter.IslandShifts(uv, tris, 0f, 0f);
        for (int i = 0; i < 5; i++) Assert.Equal(0f, s[i].V);
        for (int i = 5; i < 8; i++) Assert.Equal(-1f, s[i].V);
    }

    [Fact]
    public void Each_islands_shift_follows_the_slack_rule()
    {
        var uv = Tri(
            (0.3f, 0.2f), (0.4f, 0.3f), (0.35f, 0.4f),        // on the tile
            (0.3f, -0.8f), (0.4f, -0.7f), (0.35f, -0.6f),     // wholly in -1
            (1.3f, 0.2f), (1.4f, 0.3f), (1.35f, 0.4f),        // wholly in u 1..2
            (0.3f, -0.3f), (0.4f, 0.2f), (0.35f, 0f));        // crossing a tile line
        var s = FaceUvRewriter.IslandShifts(uv, Separate(4), 0f, 0f);
        Assert.Equal((0f, 0f), s[0]);
        Assert.Equal((0f, -1f), s[3]);
        Assert.Equal((1f, 0f), s[6]);
        Assert.Equal((0f, 0f), s[9]);
    }

    [Fact]
    public void The_counts_say_what_moved_what_crossed_and_what_stood_alone()
    {
        var uv = Tri(
            (0.3f, 0.2f), (0.4f, 0.3f), (0.35f, 0.4f),        // on the tile
            (0.3f, -0.8f), (0.4f, -0.7f), (0.35f, -0.6f),     // moved
            (0.3f, -0.3f), (0.4f, 0.2f), (0.35f, 0f),         // crossing
            (0.5f, 0.5f));                                     // one point
        var counts = new FaceUvRewriter.IslandCounts();
        FaceUvRewriter.IslandShifts(uv, Separate(3), 0f, 0f, null, counts);
        Assert.Equal(1, counts.Moved);
        Assert.Equal(1, counts.Crossing);
        Assert.Equal(0, counts.CrossingU);
        Assert.Equal(1, counts.OnePoint);
    }
}
