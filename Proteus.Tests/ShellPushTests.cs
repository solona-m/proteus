using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// How far each shell sits off the skin, read back from built models. Body heights come from the constants; the foot's and
/// the first eye layer's are written as numbers, because those must not move when the body's change.
/// </summary>
public class ShellPushTests
{
    private const string Skin = "/mt_c0201b0001_a.mtrl";
    private const float SkinZ = 0.05f;
    private const float Tolerance = 2e-7f;

    private static string Layer(int k) => $"/mt_c0201e0001_top_{(char)('a' + k)}.mtrl";

    /// <summary>A flat patch facing +Z from <paramref name="y0"/> to <paramref name="y1"/>, stored as Float3: Half4 steps by
    /// more than the heights measured here.</summary>
    private static byte[] Patch(float y0, float y1, string material = Skin)
    {
        const int n = 4;
        var pos = new List<Vector3>();
        var uv = new List<Vector2>();
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                float fu = i / (float)n, fv = j / (float)n;
                pos.Add(new Vector3(fu * 0.1f - 0.05f, y0 + (y1 - y0) * fv, SkinZ));
                uv.Add(new Vector2(0.1f + 0.8f * fu, 0.1f + 0.8f * fv));
            }
        var tris = new List<int>();
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
                tris.AddRange([a, b, d, a, d, c]);
            }
        return SyntheticModel.BuildSurface([], new SyntheticModel.SurfaceMesh(material, [.. pos],
            [.. pos.Select(_ => Vector3.UnitZ)], [.. uv],
            [.. pos.Select(_ => ((string, float)[]?)[("j_sebo_a", 1f)])], [(0u, [.. tris])]));
    }

    private static byte[] Build(byte[] body, IReadOnlyList<SecondSkinLayer> layers, PushSweep? sweep = null)
    {
        var model = SecondSkinWriter.Build([new SecondSkinWriter.SourceSpec(body)], layers, null, out _, pushSweep: sweep);
        SecondSkinWriterVerbatimTests.Validate(model);
        return model;
    }

    private static byte[] Stack(float y0, float y1, int count, float scale = 1f, PushSweep? sweep = null)
        => Build(Patch(y0, y1), [.. Enumerable.Range(0, count).Select(k => new SecondSkinLayer
        {
            MaterialName = Layer(k), PushScale = scale,
        })], sweep);

    private static void AssertHeight(byte[] model, string material, float expected)
    {
        Assert.True(SecondSkinWriter.TryReadLod0Geometry(model, out var p, out _, out var tri, keepMaterial: m => m == material));
        Assert.NotEmpty(tri);
        for (int i = 2; i < p.Length; i += 3)
            Assert.InRange(p[i] - SkinZ, expected - Tolerance, expected + Tolerance);
    }

    [Fact] // [AC-shell-distance-gap-2] [EDGE-shell-distance-gap-12]
    public void Stacked_layers_above_the_ankle_sit_one_gap_apart()
    {
        var model = Stack(0.8f, 1.0f, 5);
        for (int k = 0; k < 5; k++)
            AssertHeight(model, Layer(k), SecondSkinWriter.BaseOffset + k * SecondSkinWriter.LayerSeparation);
    }

    /// <summary>The value the first shell was measured clean at from 14 and 20 m; 0.2 mm still speckled at 20.</summary>
    [Fact] // [AC-shell-distance-gap-1]
    public void The_first_shell_clears_the_skin_by_what_was_measured_clean_at_a_distance()
        => Assert.Equal(4e-4f, SecondSkinWriter.BaseOffset, 7);

    /// <summary>The gap two stacked shells were measured clean at from 14 m; 0.1 mm speckled there, 0.01 mm at 8.</summary>
    [Fact] // [AC-shell-distance-gap-2] [AC-shell-distance-gap-7]
    public void Stacked_shells_clear_each_other_by_what_was_measured_clean_at_a_distance()
        => Assert.Equal(2e-4f, SecondSkinWriter.LayerSeparation, 7);

    [Fact] // [AC-shell-distance-gap-3] [EDGE-shell-distance-gap-1]
    public void Stacked_layers_on_the_foot_keep_their_heights()
    {
        var model = Stack(0f, 0.15f, 5);
        for (int k = 0; k < 5; k++) AssertHeight(model, Layer(k), 1.0e-3f + k * 2e-4f);
    }

    /// <summary>For every index a host can hold, whatever the gap between layers above the ankle is. Read at the height the
    /// toe cap asks at, which its own height and its clearance floor are both taken from.</summary>
    [Fact] // [EDGE-shell-distance-gap-1] [EDGE-shell-distance-gap-4]
    public void The_lift_makes_up_the_foot_s_height_at_every_layer()
    {
        for (int k = 0; k < 10; k++)
        {
            float body = SecondSkinWriter.BaseOffset + k * SecondSkinWriter.LayerSeparation;
            float lift = SecondSkinWriter.FootLiftOf(k, 1f) * SecondSkinWriter.FootTaperAt(SecondSkinWriter.ToeBandHeight);
            Assert.Equal(1.0e-3f + k * 2e-4f, body + lift, 7);
        }
    }

    [Fact] // [AC-shell-distance-gap-4] [EDGE-shell-distance-gap-5]
    public void The_first_eye_layer_stays_where_it_was()
    {
        float scale = new ShellSurfaceKey(ShellSurfaceKind.Iris, "f0001").PushScale;
        var model = Stack(1.4f, 1.5f, 4, scale);
        AssertHeight(model, Layer(0), 5e-5f);
        for (int k = 0; k < 4; k++)
            AssertHeight(model, Layer(k), (SecondSkinWriter.BaseOffset + k * SecondSkinWriter.LayerSeparation) * scale);
    }

    [Fact] // [EDGE-shell-distance-gap-16]
    public void A_scaled_surface_gets_the_same_share_of_the_foot_lift()
    {
        var model = Stack(0f, 0.15f, 3, 0.125f);
        for (int k = 0; k < 3; k++) AssertHeight(model, Layer(k), (1.0e-3f + k * 2e-4f) * 0.125f);
    }

    /// <summary>A taller nail bed steps away from the finger at its rim, so this does not follow the shell outward.</summary>
    [Fact] // [AC-shell-distance-gap-5]
    public void The_clearance_over_a_nail_does_not_follow_the_shell()
        => Assert.Equal(5e-5f, SecondSkinWriter.NailClearance);

    [Theory] // [AC-shell-distance-gap-6] [EDGE-shell-distance-gap-11]
    [InlineData(0f)]
    [InlineData(0.0001f)]
    [InlineData(0.0006f)]
    [InlineData(0.0008f)]
    [InlineData(0.002f)]
    public void Over_a_bridge_the_first_layer_is_never_nearer_than_it_was_nor_past_a_millimetre(float moved)
    {
        // A strip of four nodes; the first moved, the others get what spreads: half a ring on, a quarter two on.
        ushort[] tris = [0, 1, 2, 1, 3, 2];
        var plan = new BodyBridge.BustBridgePlan
        {
            Delta = [new SecondSkinWriter.Vec3(0, 0, moved), default, default, default],
            NodeOf = [0, 1, 2, 3], NodeWeight = [1, 0, 0, 0], NodeNormal = new SecondSkinWriter.Vec3[4],
        };
        var extra = SecondSkinWriter.BridgedClearance(plan, tris);
        float before = MathF.Min(moved, 0.00095f);
        float[] share = [1f, 0.5f, 0.5f, 0.25f];
        for (int i = 0; i < 4; i++)
        {
            float now = SecondSkinWriter.BaseOffset + extra[i];
            Assert.True(now >= 5e-5f + before * share[i] - 1e-8f, $"node {i}: {now * 1000f} mm, was {(5e-5f + before * share[i]) * 1000f}");
            Assert.True(now <= 1e-3f + 1e-8f, $"node {i}: {now * 1000f} mm");
        }
        Assert.Equal(MathF.Min(moved, SecondSkinWriter.BridgedSkinClearance), extra[0], 8);
    }

    [Fact] // [EDGE-shell-distance-gap-9]
    public void A_sweep_replaces_the_foot_lift()
    {
        var model = Stack(0f, 0.15f, 2, sweep: PushSweep.Parse("0 2"));
        for (int k = 0; k < 2; k++)
            AssertHeight(model, Layer(k), (SecondSkinWriter.BaseOffset + k * SecondSkinWriter.LayerSeparation) * 2f);
    }

    [Theory] // [EDGE-shell-distance-gap-10]
    [InlineData(false)]
    [InlineData(true)]
    public void Imported_content_at_foot_height_is_not_moved(bool sweeping)
    {
        const string piece = "/mt_c0201e0002_sho_a.mtrl";
        var model = Build(Patch(0f, 0.15f),
        [
            new SecondSkinLayer { MaterialName = Layer(0) },
            new SecondSkinLayer { MaterialName = Layer(1), Geometry = [new ContentGeometry(Patch(0f, 0.15f, piece), m => m == piece)] },
        ], sweeping ? PushSweep.Parse("0 2") : null);
        AssertHeight(model, Layer(1), 0f);
    }
}
