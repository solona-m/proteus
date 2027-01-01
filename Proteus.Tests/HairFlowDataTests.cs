using System;
using System.Linq;
using System.Numerics;
using Proteus.Services.HairFlow;
using Xunit;
using static Proteus.Tests.SyntheticHair;

namespace Proteus.Tests;

/// <summary>Reading hair directions, and guessing them from the UVs where a model stores none.</summary>
public class HairFlowDataTests
{
    private static readonly Vector3 Up = Vector3.UnitY, Front = Vector3.UnitZ;

    private static void AllNear(Vector3 expected, Vector3[] got)
        => Assert.All(got, g => Assert.True(Vector3.Distance(expected, g) < 1e-3f, $"{g}, not {expected}"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Plan", "AC-hair-flow-brush-3")]
    public void Seed_runs_along_v_from_tip_to_root(bool flipV)
    {
        var (_, data, seed) = Read(Build(new HairMesh([Strip(new(0, 1.6f, 0), new(0, 1.4f, 0), Front, flipV: flipV)])));
        Assert.Empty(data.MeshesWithElement);
        AllNear(Up, seed);

        // A lock that turns outward: the direction turns with it.
        Vector3[] curl = [new(0, 1.6f, 0), new(0, 1.55f, 0), new(0.03f, 1.51f, 0), new(0.08f, 1.5f, 0)];
        (_, _, seed) = Read(Build(new HairMesh([new Card(curl, new(0.004f, 0.004f, 0), Front, flipV)])));
        AllNear(Up, seed[..2]);
        Assert.True(seed[^1].X < -0.8f, $"the tip runs back along the curl, got {seed[^1]}");
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-9")]
    public void Flat_pieces_take_the_mesh_sign()
    {
        // The hanging strip's v runs upward, so this mesh is laid out backwards; the flat one is read the same way.
        var (_, _, seed) = Read(Build(new HairMesh([
            Strip(new(0, 1.6f, 0), new(0, 1.2f, 0), Front, flipV: true),
            Strip(new(0, 1.6f, 0), new(0, 1.6f, -0.1f), Up, flipV: true)])));
        AllNear(Up, seed[..12]);
        AllNear(Front, seed[12..]);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-9")]
    public void Bad_uvs_still_give_valid_seeds()
    {
        var (parts, _, seed) = Read(Build(
            new HairMesh([Strip(new(0, 1.6f, 0), new(0.1f, 1.4f, 0), Front)], NoUv: true),
            new HairMesh([Strip(new(0, 1.6f, 0), new(0.1f, 1.6f, 0), Up)], NoUv: true)));
        AssertValid(seed, HairFlowData.Vectors(parts.Normals));
        AllNear(Up, seed[..12]);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-10")]
    public void Missing_normals_never_give_an_invalid_direction()
    {
        // Normals missing: the faces stand in. Then also no area at all: still a direction.
        var (_, _, seed) = Read(Build(new HairMesh([Strip(new(0, 1.6f, 0), new(0, 1.4f, 0), Front)], NoNormals: true)));
        AllNear(Up, seed);

        var dot = Enumerable.Repeat(new Vector3(0, 1.5f, 0), 4).ToArray();
        (_, _, seed) = Read(Build(new HairMesh([new Card(dot, default, Front)], NoNormals: true)));
        AssertValid(seed, new Vector3[seed.Length]);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-32")]
    public void Empty_points_match_the_directions_stored_in_their_piece()
    {
        // This author points root to tip, against the up guess, and left every other point empty.
        var (_, data, seed) = Read(Build(new HairMesh(
            [Strip(new(0, 1.6f, 0), new(0, 1.4f, 0), Front), Strip(new(0.1f, 1.6f, 0), new(0.1f, 1.4f, 0), Front)],
            k => k < 12 && k % 2 == 0 ? -Up : Vector3.Zero)));
        Assert.Equal([0], data.MeshesWithElement);
        Assert.Equal(Vector3.Zero, data.Stored[1]);
        Assert.True(Vector3.Distance(-Up, data.Stored[0]) < 0.01f);
        AllNear(-Up, seed[..12]);
        AllNear(Up, seed[12..]);   // the other piece says nothing, so up decides
    }

    private static void AssertValid(Vector3[] seed, Vector3[] normals)
    {
        for (int v = 0; v < seed.Length; v++)
        {
            Assert.Equal(1f, seed[v].Length(), 1e-3f);
            Assert.Equal(0f, Vector3.Dot(seed[v], normals[v]), 1e-3f);
        }
    }
}
