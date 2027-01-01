using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services.HairFlow;
using Xunit;

namespace Proteus.Tests;

/// <summary>The mouse's way over the hair as dabs. One pixel is a millimetre, seen from +Z.</summary>
public class CombStrokeTests
{
    private const float Radius = 0.02f;
    private static readonly Vector3 Front = Vector3.UnitZ;

    private static Vector3 World(Vector2 p, float z = 0f) => new(p.X / 1000f, -p.Y / 1000f, z);
    private static (Vector3, Vector3)? Ray(Vector2 p) => (World(p, 1f), -Front);

    /// <summary>Drag along pixels over a flat sheet, in steps of <paramref name="step"/> pixels.</summary>
    private static List<CombStroke.Dab> Drag(CombStroke s, Vector2 from, Vector2 to, float step)
    {
        var dabs = new List<CombStroke.Dab>();
        int n = (int)MathF.Round(Vector2.Distance(from, to) / step);
        for (int i = 0; i <= n; i++)
        {
            var p = Vector2.Lerp(from, to, i / (float)n);
            dabs.AddRange(s.Move(p, World(p), Front, Ray, Radius, true));
        }
        return dabs;
    }

    private static void Along(Vector3 expected, Vector3 actual, float cos = 0.999f)
        => Assert.True(Vector3.Dot(Vector3.Normalize(expected), Vector3.Normalize(actual)) > cos, $"{actual}, not along {expected}");

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-6")]
    public void Tap_or_still_mouse_gives_no_dab()
    {
        var s = new CombStroke();
        for (int i = 0; i < 60; i++)
            Assert.Empty(s.Move(new(100f + i % 2, 100f), World(new(100f + i % 2, 100f)), Front, Ray, Radius, true));   // a hand's tremble
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(7f)]
    [InlineData(40f)]
    [Trait("Plan", "EDGE-hair-flow-brush-8")]
    public void Same_path_at_any_frame_rate_gives_the_same_dabs(float step)
    {
        var dabs = Drag(new CombStroke(), new(0, 0), new(0, 280), step);
        var fine = Drag(new CombStroke(), new(0, 0), new(0, 280), 0.5f);
        Assert.InRange(dabs.Count, fine.Count - 1, fine.Count + 1);
        for (int i = 0; i < Math.Min(dabs.Count, fine.Count); i++)
        {
            Assert.True(Vector3.Distance(dabs[i].At, fine[i].At) < 1e-3f, $"dab {i}: {dabs[i].At}, {fine[i].At}");
            Along(-Vector3.UnitY, dabs[i].Drag);
        }
        Assert.InRange(new CombStroke() is var s && s.Move(default, World(default), Front, Ray, Radius, true).Count == 0
                           ? s.Move(new(0, 2000), World(new(0, 2000)), Front, Ray, Radius, true).Count : -1, 1, CombStroke.MaxPerFrame);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-7")]
    public void Depth_jump_keeps_the_screen_direction()
    {
        var s = new CombStroke();
        Drag(s, new(0, 0), new(30, 0), 2f);
        var p = new Vector2(33, 0);
        var dabs = s.Move(p, World(p, -0.2f), Front, Ray, Radius, true);   // onto a card 20 cm behind
        var dab = Assert.Single(dabs);
        Assert.Equal(World(p, -0.2f), dab.At);
        Along(Vector3.UnitX, dab.Drag);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-26")]
    public void Switching_ctrl_restarts_the_anchor()
    {
        var s = new CombStroke();
        Drag(s, new(0, 0), new(30, 0), 2f);
        for (int x = 30; x < 60; x += 2) Assert.Empty(s.Move(new(x, 0), World(new(x, 0)), Front, Ray, Radius, false));
        var dabs = Drag(s, new(60, 0), new(60, 40), 2f);
        Assert.NotEmpty(dabs);
        Assert.All(dabs, d => { Along(-Vector3.UnitY, d.Drag); Assert.Equal(0.06f, d.At.X, 1e-5f); });
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-33")]
    public void Leaving_the_hair_restarts_the_stroke_where_it_returns()
    {
        var s = new CombStroke();
        Drag(s, new(0, 0), new(30, 0), 2f);
        Assert.Empty(s.Move(new(40, 0), null, Front, Ray, Radius, true));
        var dabs = Drag(s, new(200, 0), new(200, 40), 2f);
        Assert.NotEmpty(dabs);
        Assert.All(dabs, d => { Along(-Vector3.UnitY, d.Drag); Assert.Equal(0.2f, d.At.X, 1e-5f); });
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-29")]
    public void Stroke_across_differently_turned_bones_follows_the_strand()
    {
        // A straight lock hanging down; its lower half is on a bone the pose turned 60 degrees about the joint.
        var joint = new Vector3(0f, -0.1f, 0f);
        var pose = Matrix4x4.CreateTranslation(-joint) * Matrix4x4.CreateRotationZ(MathF.PI / 3f) * Matrix4x4.CreateTranslation(joint);
        Assert.True(Matrix4x4.Invert(pose, out var unpose));

        List<(CombStroke.Dab Dab, Vector3 AsHeld)> dabs = [];
        var s = new CombStroke();
        for (float y = 0f; y > -0.2f; y -= 0.002f)
        {
            var bind = new Vector3(0f, y, 0f);
            bool lower = y < joint.Y;
            var seen = lower ? Vector3.Transform(bind, pose) : bind;
            var unskin = lower ? unpose : Matrix4x4.Identity;
            foreach (var d in s.Move(new(seen.X * 1000f, -seen.Y * 1000f), bind, Vector3.TransformNormal(Front, unskin), p =>
                     {
                         var (o, dir) = Ray(p)!.Value;
                         return (Vector3.Transform(o, unskin), Vector3.TransformNormal(dir, unskin));
                     }, Radius, true))
                dabs.Add((d, Vector3.TransformNormal(d.Drag, lower ? pose : Matrix4x4.Identity)));
        }
        Assert.Contains(dabs, d => d.Dab.At.Y < -0.15f);
        foreach (var (d, held) in dabs)
        {
            if (MathF.Abs(d.At.Y - joint.Y) < 0.025f) { Along(-Vector3.UnitY, d.Drag, 0.45f); continue; }   // the trail is still coming round the bend
            Along(-Vector3.UnitY, d.Drag, 0.995f);
            // Through the bone the stroke began on, the lower half would come out turned.
            if (d.At.Y < joint.Y) Assert.True(Vector3.Dot(Vector3.Normalize(held), -Vector3.UnitY) < 0.6f);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-29")]
    public void No_hit_or_bad_transform_gives_no_dab()
    {
        var s = new CombStroke();
        for (int y = 0; y < 60; y += 5)
            Assert.Empty(s.Move(new(0, y), World(new(0, y)), Front, _ => null, Radius, true));
        for (int y = 60; y < 120; y += 5)
            Assert.Empty(s.Move(new(0, y), World(new(0, y)), Front, _ => (new(float.NaN), -Front), Radius, true));
        for (int y = 120; y < 180; y += 5)
            Assert.Empty(s.Move(new(0, y), World(new(0, y)), Front, p => (World(p), Vector3.UnitX), Radius, true));   // along the plane
    }
}
