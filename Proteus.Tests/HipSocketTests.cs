using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// A hole the body has on the hips is closed in every layer of the shell, however far out the layer sits. Its rim is traced
/// over vertices welded by position, and the two copies of a seam vertex can carry different normals: pushed along them they
/// part, so the weld has to read where they were on the skin.
/// </summary>
public class HipSocketTests
{
    private const string Skin = "/mt_c0201b0001_a.mtrl";
    private const int Cells = 20;           // of 5 mm: a patch 100 mm across
    private const float Cell = 0.005f;
    private const float MidY = 0.9f;
    private const int Sheet = 256;
    private const float Fine = 0.012f;      // the 12 mm hole at 0.14 mm, its rim's vertices 0.06 mm apart

    private static string Layer(int k) => $"/mt_c0201e0001_top_{(char)('a' + k)}.mtrl";

    // The body's own hole: 10 mm across on the midline, so the seam at x = 0 crosses its rim twice.
    private static bool Socket(int cx, int cy) => cx is 9 or 10 && cy is 9 or 10;

    // What the garment's coverage cuts away: the same size, off to the right, otherwise as fillable.
    private static bool Cut(int cx, int cy) => cx is 15 or 16 && cy is 9 or 10;

    // Rows whose two seam copies are 0.2 micrometres apart, as real bodies' are, and either side of a half hundredth of a
    // millimetre, where rounding would part them: two on the hole's rim, two on the closed seam above it.
    private static bool Apart(int row) => row is 9 or 11 or 14 or 15;

    private static Vector2 UvAt(float x, float y, bool right)
    {
        float u = (right ? 0.52f : 0.02f) + 0.46f * (right ? x : x + 0.05f) / 0.05f;
        return new Vector2(u, 0.02f + 0.96f * (y - MidY + 0.05f) / 0.1f);
    }

    /// <summary>Two halves meeting on a uv seam at x = 0, each half's normals tilted 15 degrees away from it.
    /// <paramref name="fine"/>: the hole drawn in to a tenth of a millimetre across, and the normals upright, so that
    /// only how finely its rim is told apart decides whether it is closed.</summary>
    private static byte[] Body(bool fine)
    {
        var pos = new List<Vector3>();
        var nor = new List<Vector3>();
        var uv = new List<Vector2>();
        var tris = new List<int>();
        const int half = Cells / 2;
        foreach (bool right in new[] { false, true })
        {
            int first = pos.Count;
            float tilt = fine ? 0f : (right ? 1f : -1f) * MathF.PI / 12f;
            for (int j = 0; j <= Cells; j++)
                for (int i = 0; i <= half; i++)
                {
                    float x = (i - (right ? 0 : half)) * Cell, y = MidY + (j - half) * Cell;
                    // Rounded: the middle of each side bows out 1 mm, so no three neighbours on the rim are in line.
                    int gx = i + (right ? half : 0);
                    if (j == half && gx is half - 1 or half + 1) x += MathF.Sign(gx - half) * 0.001f;
                    if (gx == half && j is half - 1 or half + 1) y += MathF.Sign(j - half) * 0.001f;
                    if (fine && gx is >= half - 1 and <= half + 1 && j is >= half - 1 and <= half + 1)
                    {
                        x *= Fine;
                        y = MidY + (y - MidY) * Fine;
                    }
                    if (!fine && gx == half && Apart(j)) x = right ? 5.1e-6f : 4.9e-6f;
                    pos.Add(new Vector3(x, y, 0.05f));
                    nor.Add(new Vector3(MathF.Sin(tilt), 0f, MathF.Cos(tilt)));
                    uv.Add(UvAt(x, y, right));
                }
            for (int j = 0; j < Cells; j++)
                for (int i = 0; i < half; i++)
                {
                    if (Socket(right ? i + half : i, j)) continue;
                    int a = first + j * (half + 1) + i, b = a + 1, c = a + half + 1, d = c + 1;
                    tris.AddRange([a, b, d, a, d, c]);
                }
        }
        return SyntheticModel.BuildSurface([], new SyntheticModel.SurfaceMesh(Skin, [.. pos], [.. nor], [.. uv],
            [.. pos.Select(_ => ((string, float)[]?)[("j_kosi", 1f)])], [(0u, [.. tris])]));
    }

    /// <summary>Opaque but for the cut's cells, unpainted a few texels past them: a triangle is kept when any texel it
    /// touches is painted.</summary>
    private static byte[] Coverage()
    {
        const int past = 3;
        var lo = UvAt(5 * Cell, MidY - Cell, right: true) * Sheet;
        var hi = UvAt(7 * Cell, MidY + Cell, right: true) * Sheet;
        var mask = new byte[Sheet * Sheet];
        for (int y = 0; y < Sheet; y++)
            for (int x = 0; x < Sheet; x++)
                mask[y * Sheet + x] = x >= lo.X - past && x <= hi.X + past && y >= lo.Y - past && y <= hi.Y + past
                    ? (byte)0 : (byte)255;
        return mask;
    }

    private static readonly Lazy<(byte[] Model, List<string> Diag)> Built = new(() => Build(fine: false)), BuiltFine = new(() => Build(fine: true));

    private static (byte[] Model, List<string> Diag) Build(bool fine)
    {
        var coverage = Coverage();
        var diag = new List<string>();
        var model = SecondSkinWriter.Build([new SecondSkinWriter.SourceSpec(Body(fine))],
            [.. Enumerable.Range(0, 5).Select(k => new SecondSkinLayer
            {
                MaterialName = Layer(k), FoldSmoothStrength = 1f,
                Coverage = coverage, CoverageWidth = Sheet, CoverageHeight = Sheet,
            })], null, out _, diag: diag.Add);
        SecondSkinWriterVerbatimTests.Validate(model);
        return (model, diag);
    }

    /// <summary>How many of the layer's triangles face the front over the point. One facing the other way, which the game
    /// does not draw, is not counted.</summary>
    private static int Over(int layer, float x, float y, bool fine = false)
    {
        Assert.True(SecondSkinWriter.TryReadLod0Geometry((fine ? BuiltFine : Built).Value.Model, out var p, out _, out var t,
                                                         keepMaterial: m => m == Layer(layer)));
        int n = 0;
        for (int k = 0; k + 2 < t.Length; k += 3)
        {
            float Side(int a, int b) => (p[b * 3] - p[a * 3]) * (y - p[a * 3 + 1]) - (p[b * 3 + 1] - p[a * 3 + 1]) * (x - p[a * 3]);
            float s0 = Side(t[k], t[k + 1]), s1 = Side(t[k + 1], t[k + 2]), s2 = Side(t[k + 2], t[k]);
            if (s0 > 0 && s1 > 0 && s2 > 0) n++;
        }
        return n;
    }

    [Theory] // [EDGE-shell-distance-gap-14]
    [InlineData(0)]
    [InlineData(4)]
    public void A_socket_across_a_uv_seam_is_closed_at_every_height(int layer)
    {
        // Inside the hole on both sides of the seam, off any fan edge.
        foreach (var (dx, dy) in new[] { (-0.0031f, 0.0017f), (0.0029f, -0.0013f), (0.0033f, 0.0021f), (-0.0027f, -0.0023f) })
            Assert.True(Over(layer, dx, MidY + dy) == 1,
                        $"layer {layer}: the socket is open at {dx * 1000f:F1}, {dy * 1000f:F1} mm; " + string.Join(" | ", Built.Value.Diag));
        // Only the hole: skin beside it is still drawn once, so no fan ran across the patch from its outer edge.
        foreach (var (dx, dy) in new[] { (-0.0212f, 0.0113f), (0.0111f, 0.0312f), (0.0412f, -0.0313f) })
            Assert.Equal(1, Over(layer, dx, MidY + dy));
    }

    /// <summary>A seam whose copies are a hair apart is no hole: a patch over it would lie on skin the shell already
    /// draws.</summary>
    [Fact] // [EDGE-shell-distance-gap-14]
    public void Only_the_hole_is_closed_not_a_seam_whose_copies_are_a_hair_apart()
    {
        var lines = Built.Value.Diag.Where(d => d.Contains("socket hole")).ToList();
        Assert.Equal(5, lines.Count);
        Assert.All(lines, l => Assert.Contains("closed 1 socket hole(s) on hip-owned skin with 6 triangle(s)", l));
        for (int k = 0; k < 5; k++)
            foreach (float dy in new[] { 0.0187f, 0.0213f, 0.0262f })
                foreach (float dx in new[] { -0.0011f, 0.0011f })
                    Assert.Equal(1, Over(k, dx, MidY + dy));
    }

    /// <summary>As Rue+'s in the fold: the weld that joins a seam's copies must not join the rim's own neighbours.</summary>
    [Theory] // [EDGE-shell-distance-gap-14]
    [InlineData(0)]
    [InlineData(4)]
    public void A_socket_whose_rim_is_finer_than_a_tenth_of_a_millimetre_is_closed(int layer)
    {
        foreach (var (dx, dy) in new[] { (-0.0031f, 0.0017f), (0.0029f, -0.0013f), (0.0033f, 0.0021f), (-0.0027f, -0.0023f) })
            Assert.Equal(1, Over(layer, dx * Fine, MidY + dy * Fine, fine: true));
    }

    /// <summary>Every triangle, the patches' included, has an area and faces the way the skin does.</summary>
    [Theory] // [EDGE-shell-distance-gap-14]
    [InlineData(0)]
    [InlineData(4)]
    public void No_triangle_is_folded_or_degenerate(int layer)
    {
        Assert.True(SecondSkinWriter.TryReadLod0Geometry(Built.Value.Model, out var p, out _, out var t,
                                                         keepMaterial: m => m == Layer(layer)));
        Vector3 P(int i) => new(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]);
        Assert.NotEmpty(t);
        for (int k = 0; k + 2 < t.Length; k += 3)
        {
            var cross = Vector3.Cross(P(t[k + 1]) - P(t[k]), P(t[k + 2]) - P(t[k]));
            // Twice the area, facing front: over a square millimetre on a 5 mm grid.
            Assert.True(cross.Z > 1e-6f, $"triangle {k / 3}: {P(t[k])} {P(t[k + 1])} {P(t[k + 2])}");
        }
    }

    /// <summary>Under the length a socket may be and as much on the hips, so only being the garment's own cut keeps it open.</summary>
    [Theory] // [EDGE-shell-distance-gap-15]
    [InlineData(0)]
    [InlineData(4)]
    public void A_hole_the_garment_cut_stays_open(int layer)
    {
        foreach (var (dx, dy) in new[] { (0.0269f, 0.0017f), (0.0329f, -0.0013f), (0.0333f, 0.0021f), (0.0273f, -0.0023f) })
            Assert.Equal(0, Over(layer, dx, MidY + dy));
    }
}
