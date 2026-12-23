using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Proteus.Services.Matcap;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The writer's side of overlay row matcaps (plan overlay-row-matcap D4, D16, D20): a companion layer one layer beneath its
/// overlay shell, built from the shell's own kept triangles and judged per triangle at the sheet's resolution. These are the
/// Sensitive writer's own tests: every build is parsed back.
/// </summary>
public class SecondSkinWriterMatcapTests
{
    private const string Skin = "/mt_c0201b0001_a.mtrl";
    private const string Main = "/mt_c0201e0001_top_b.mtrl";
    private const string Comp = "/mt_c0201e0001_top_a.mtrl";

    /// <summary>
    /// A flat patch of skin: <paramref name="n"/>×<paramref name="n"/> quads whose uv0 spans <paramref name="u0"/>…
    /// <paramref name="u1"/> × <paramref name="v0"/>…<paramref name="v1"/>, two triangles a quad, shared corners.
    /// </summary>
    private static byte[] Grid(int n, float u0 = 0f, float u1 = 1f, float v0 = 0f, float v1 = 1f,
                               Func<Vector2, Vector2>? uvOf = null)
    {
        var pos = new List<Vector3>();
        var uv = new List<Vector2>();
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                float fu = i / (float)n, fv = j / (float)n;
                pos.Add(new Vector3(fu * 0.2f - 0.1f, 0.9f + fv * 0.5f, 0.05f));
                var t = new Vector2(u0 + (u1 - u0) * fu, v0 + (v1 - v0) * fv);
                uv.Add(uvOf?.Invoke(t) ?? t);
            }
        var tris = new List<int>();
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
                tris.AddRange([a, b, d, a, d, c]);
            }
        var normals = Enumerable.Repeat(new Vector3(0, 0, 1), pos.Count).ToArray();
        var weights = Enumerable.Repeat<(string, float)[]?>([("j_sebo_a", 1f)], pos.Count).ToArray();
        return SyntheticModel.BuildSurface([],
            new SyntheticModel.SurfaceMesh(Skin, [.. pos], normals, [.. uv], weights, [(0u, [.. tris])]));
    }

    private static BitMask Where(int size, Func<int, int, bool> f)
    {
        var m = new BitMask(size);
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) if (f(x, y)) m[y * size + x] = true;
        return m;
    }

    private sealed record Built(byte[] Model, SecondSkinWriter.MatcapReport Report, List<string> Diag);

    private static Built Build(byte[] grid, BitMask row, BitMask see, BitMask? toe = null, SecondSkinLayer? main = null)
    {
        main ??= new SecondSkinLayer { MaterialName = Main };
        var comp = ShellMatcap.CompanionLayerFor(main, Comp, row, see, toe);
        var report = new SecondSkinWriter.MatcapReport();
        var diag = new List<string>();
        var model = SecondSkinWriter.Build([new SecondSkinWriter.SourceSpec(grid)], [comp, main], null, out _,
                                           diag: diag.Add, matcapReport: report);
        SecondSkinWriterVerbatimTests.Validate(model);
        return new Built(model, report, diag);
    }

    /// <summary>One material's LOD0 triangles, by their three UVs.</summary>
    private static List<(Vector2 A, Vector2 B, Vector2 C)> Triangles(byte[] model, string material)
    {
        // A material no mesh draws reads as no geometry at all.
        if (!SecondSkinWriter.TryReadLod0Geometry(model, out _, out var uv, out var tri, keepMaterial: m => m == material))
            return [];
        var list = new List<(Vector2, Vector2, Vector2)>();
        for (int t = 0; t + 2 < tri.Length; t += 3)
            list.Add((new(uv[tri[t] * 2], uv[tri[t] * 2 + 1]), new(uv[tri[t + 1] * 2], uv[tri[t + 1] * 2 + 1]),
                      new(uv[tri[t + 2] * 2], uv[tri[t + 2] * 2 + 1])));
        return list;
    }

    private static List<Vector3> Positions(byte[] model, string material)
    {
        Assert.True(SecondSkinWriter.TryReadLod0Geometry(model, out var p, out _, out _,
                                                         keepMaterial: m => m == material));
        return [.. Enumerable.Range(0, p.Length / 3).Select(i => new Vector3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]))];
    }

    private static bool Touches((Vector2 A, Vector2 B, Vector2 C) t, BitMask m)
    {
        bool hit = false;
        SecondSkinWriter.ForEachTouched((t.A.X, t.A.Y), (t.B.X, t.B.Y), (t.C.X, t.C.Y), m.Size, 1.0, i => hit |= m[i]);
        return hit;
    }

    private static int Count((Vector2 A, Vector2 B, Vector2 C) t, BitMask m)
    {
        int n = 0;
        SecondSkinWriter.ForEachTouched((t.A.X, t.A.Y), (t.B.X, t.B.Y), (t.C.X, t.C.Y), m.Size, 1.0, i => { if (m[i]) n++; });
        return n;
    }

    /// <summary>The majority rule (D4 as loosened): a triangle the main draws that touches the row is in the companion exactly
    /// when it touches at least as many row texels as in-island see-through ones.</summary>
    private static (int Kept, int Rejected) AssertMajority(Built b, BitMask row, BitMask bad)
    {
        var comp = Triangles(b.Model, Comp).Select(Key).ToHashSet();
        int kept = 0, rejected = 0;
        foreach (var t in Triangles(b.Model, Main))
        {
            int nRow = Count(t, row);
            if (nRow == 0) { Assert.DoesNotContain(Key(t), comp); continue; }
            bool want = nRow >= Count(t, bad);
            Assert.True(want == comp.Contains(Key(t)), $"{Key(t)}: row {nRow}, see-through {Count(t, bad)}, kept {!want}");
            if (want) kept++; else rejected++;
        }
        return (kept, rejected);
    }

    /// <summary>The island at <paramref name="size"/>: texel centres inside a triangle the main draws.</summary>
    private static BitMask Island(byte[] model, int size)
    {
        var m = new BitMask(size);
        foreach (var t in Triangles(model, Main))
            SecondSkinWriter.RasterCentres(m, (t.A.X, t.A.Y), (t.B.X, t.B.Y), (t.C.X, t.C.Y));
        return m;
    }

    private static BitMask And(BitMask a, BitMask b)
    {
        var r = a.Clone();
        var notB = new BitMask(a.Size);
        for (int i = 0; i < a.Size * a.Size; i++) notB[i] = !b[i];
        r.AndNot(notB);
        return r;
    }

    private static string Key((Vector2 A, Vector2 B, Vector2 C) t)
    {
        var c = new[] { t.A, t.B, t.C }.Select(v => $"{v.X:F5},{v.Y:F5}").OrderBy(s => s, StringComparer.Ordinal);
        return string.Join("|", c);
    }

    // ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Companion_EmitsKeptTriangles_BeneathMain() // [AC-overlay-row-matcap-1] [EDGE-shell-distance-gap-6]
    {
        const int s = 64;
        var b = Build(Grid(8), Where(s, (x, _) => x < 24), new BitMask(s));

        var materials = SecondSkinWriter.MaterialNames(b.Model);
        Assert.Equal([Comp, Main], materials);                 // the companion's index is below the main's
        var fp = b.Report.Footprints[Main];
        Assert.False(fp.Unsafe);
        Assert.True(fp.Kept > 0);
        var comp = Triangles(b.Model, Comp);
        var main = Triangles(b.Model, Main);
        Assert.Equal(fp.Kept, comp.Count);
        Assert.Equal(128, main.Count);
        Assert.True(comp.Count < main.Count);
        // Every companion triangle is one of the main's and touches the row.
        var mainKeys = main.Select(Key).ToHashSet();
        Assert.All(comp, t => Assert.Contains(Key(t), mainKeys));
        // One LayerSeparation inward: the companion sits nearer the body than the main, by the gap of one layer.
        float zMain = Positions(b.Model, Main).Max(p => p.Z), zComp = Positions(b.Model, Comp).Max(p => p.Z);
        Assert.True(zComp < zMain, $"companion {zComp} not beneath main {zMain}");
        Assert.InRange(zMain - zComp, SecondSkinWriter.LayerSeparation * 0.5f, SecondSkinWriter.LayerSeparation * 1.5f);
    }

    [Fact]
    public void Companion_KeepsMostlyRowTriangles_DropsMostlySeeThrough_DilatedOneTexel() // [AC-overlay-row-matcap-4]
    {
        const int s = 64;
        // A thin see-through column (a lace thread's gap) is outvoted by the row around it; a wide band is not.
        var see = Where(s, (x, _) => x == 20 || (x >= 36 && x < 52));
        var row = Where(s, (x, _) => !see[x]);
        var b = Build(Grid(16), row, see);
        var (kept, rejected) = AssertMajority(b, row, see);
        Assert.True(kept > 0 && rejected > 0);
        // Triangles over the thin column are kept (a faint edge of matcap), those inside the band are not.
        var comp = Triangles(b.Model, Comp);
        Assert.Contains(comp, t => Touches(t, Where(s, (x, _) => x == 20)));
        Assert.DoesNotContain(comp, t => new[] { t.A.X, t.B.X, t.C.X }.Min() * s >= 37 && new[] { t.A.X, t.B.X, t.C.X }.Max() * s <= 51);
        Assert.Equal(rejected, b.Report.Footprints[Main].Rejected);
    }

    [Fact]
    public void Tie_RowEqualsSeeThrough_Kept_OneMoreSeeThrough_Dropped() // [AC-overlay-row-matcap-4]
    {
        const int s = 16;
        var grid = Grid(1, 0.25f, 0.75f, 0.25f, 0.75f);
        // The triangle's own judged texels (grown by one) that lie in the island: half row, half see-through.
        var first = Build(grid, Where(s, (_, _) => true), new BitMask(s));
        var tri = Triangles(first.Model, Main)[0];
        var island = Island(first.Model, s);
        var judged = new List<int>();
        SecondSkinWriter.ForEachTouched((tri.A.X, tri.A.Y), (tri.B.X, tri.B.Y), (tri.C.X, tri.C.Y), s, 1.0,
                                        i => { if (island[i]) judged.Add(i); });
        judged = judged.Distinct().OrderBy(i => i).ToList();
        int k = judged.Count / 2;
        Assert.True(k > 0);
        BitMask Masks(int nSee, out BitMask see)
        {
            var row = new BitMask(s); see = new BitMask(s);
            for (int j = 0; j < 2 * k; j++) { if (j < nSee) see[judged[j]] = true; else row[judged[j]] = true; }
            return row;
        }
        var rowTie = Masks(k, out var seeTie);
        Assert.Equal(Count(tri, rowTie), Count(tri, seeTie));
        Assert.Contains(Key(tri), Triangles(Build(grid, rowTie, seeTie).Model, Comp).Select(Key));
        var rowLess = Masks(k + 1, out var seeMore);
        Assert.DoesNotContain(Key(tri), Triangles(Build(grid, rowLess, seeMore).Model, Comp).Select(Key));
    }

    [Fact]
    public void Footprint_DeniesRejectedRowTriangles() // [AC-overlay-row-matcap-4]
    {
        const int s = 64;
        // A see-through patch wide enough to outvote the row in the triangles over it.
        var see = Where(s, (x, y) => x >= 32 && x < 48 && y >= 32 && y < 48);
        var b = Build(Grid(8), Where(s, (x, y) => !see[y * s + x]), see);
        var fp = b.Report.Footprints[Main];
        Assert.True(fp.Rejected > 0);
        Assert.NotNull(fp.Denied);
        Assert.True(fp.Denied![40 * s + 40]);
        // Combined alone, the denied texel never survives into the cut.
        var cut = ShellMatcap.CombineFootprints([fp])!;
        Assert.False(cut[40 * s + 40]);
        Assert.True(cut[5 * s + 5]);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(256)]
    public void Invariant_KeptTrianglesHaveARowMajority_AtSheetResolution(int s) // [AC-overlay-row-matcap-4]
    {
        var rng = new Random(7);
        var see = Where(s, (_, _) => rng.NextDouble() < 0.01);
        var row = Where(s, (x, y) => !see[y * s + x] && x < s * 3 / 4);
        var b = Build(Grid(24, 0.05f, 0.95f, 0.05f, 0.95f), row, see);
        var comp = Triangles(b.Model, Comp);
        Assert.NotEmpty(comp);
        // See-through outside the island (beyond the grid's border) never counts; inside it, the majority decides.
        AssertMajority(b, row, And(see, Island(b.Model, s)));
        Assert.All(comp, t => Assert.True(Touches(t, row)));
    }

    [Fact]
    public void Invariant_SheetResolution_4096_RemappedSynthetic() // [EDGE-overlay-row-matcap-29]
    {
        const int s = 4096;
        // A remapped layout: an island in the middle of the sheet, sheared, with alpha 0 all around it.
        var grid = Grid(12, uvOf: t => new Vector2(0.3f + t.X * 0.3f + t.Y * 0.05f, 0.35f + t.Y * 0.3f));
        var see = Where(s, (x, y) => (x / 16 + y / 16) % 37 == 0);
        var row = Where(s, (x, y) => !see[y * s + x]);
        var b = Build(grid, row, see);
        var comp = Triangles(b.Model, Comp);
        Assert.NotEmpty(comp);
        AssertMajority(b, row, And(see, Island(b.Model, s)));
    }

    [Fact]
    public void OutOfIslandAlphaZero_DoesNotRejectBorderTriangles() // [EDGE-overlay-row-matcap-29]
    {
        const int s = 64;
        // The island covers u,v 0.25–0.75; everything outside it is see-through (alpha 0 around a remapped island).
        var grid = Grid(8, 0.25f, 0.75f, 0.25f, 0.75f);
        bool inside(int x, int y) => x >= 16 && x < 48 && y >= 16 && y < 48;
        var b = Build(grid, Where(s, inside), Where(s, (x, y) => !inside(x, y)));
        Assert.Equal(128, Triangles(b.Model, Comp).Count);   // every border triangle kept
        Assert.Equal(0, b.Report.Footprints[Main].Rejected);
    }

    [Fact]
    public void AllRowTrianglesRejected_KeptZero_NoThrow() // [EDGE-overlay-row-matcap-3]
    {
        const int s = 32;
        // Two texels in three see-through: no triangle has a row majority.
        var mostly = Where(s, (x, y) => (x + y) % 3 != 0);
        var b = Build(Grid(4), Where(s, (x, y) => !mostly[y * s + x]), mostly);
        var fp = b.Report.Footprints[Main];
        Assert.Equal(0, fp.Kept);
        Assert.True(fp.Rejected > 0);
        Assert.NotNull(fp.Denied);
        Assert.Empty(Triangles(b.Model, Comp));
        Assert.Equal(32, Triangles(b.Model, Main).Count);
    }

    [Fact]
    public void EmptyCompanion_HostRebuiltWithoutIt_EveryMaterialHasMesh() // [EDGE-overlay-row-matcap-20]
    {
        const int s = 32;
        var see = Where(s, (_, _) => true);
        var grid = Grid(4);
        var b = Build(grid, new BitMask(s), see);
        Assert.Equal(0, b.Report.Footprints[Main].Kept);
        // With the companion the material list names a material no mesh draws; the service rebuilds without it.
        Assert.Contains(Comp, SecondSkinWriter.MaterialNames(b.Model));
        Assert.Empty(Triangles(b.Model, Comp));
        var rebuilt = SecondSkinWriter.Build([new SecondSkinWriter.SourceSpec(grid)], [new SecondSkinLayer { MaterialName = Main }],
                                             null, out _);
        SecondSkinWriterVerbatimTests.Validate(rebuilt);
        var names = SecondSkinWriter.MaterialNames(rebuilt);
        Assert.Equal([Main], names);
        Assert.All(names, n => Assert.NotEmpty(Triangles(rebuilt, n)));
    }

    [Fact]
    public void ToeCapRegion_SeeThroughEvenOutsideIsland() // [EDGE-overlay-row-matcap-15]
    {
        const int s = 64;
        // The toe region overlaps the island's corner; the masks mark it see-through.
        var toe = Where(s, (x, y) => x < 10 && y < 10);
        var row = Where(s, (x, y) => !toe[y * s + x]);
        var b = Build(Grid(8), row, toe.Clone(), toe);
        var comp = Triangles(b.Model, Comp);
        Assert.All(comp, t => Assert.False(Touches(t, toe)));
        Assert.True(b.Report.Footprints[Main].Denied![2 * s + 2]);
    }

    [Fact]
    public void SharedUv_RejectedTwin_DeniesTexels() // [EDGE-overlay-row-matcap-18]
    {
        const int s = 64;
        // Two patches drawing the same UVs (a mirrored pair): the left one is clear, the right one is rejected. Since they
        // share texels, the rejected twin's raster is denied and the shared texels are never cut.
        var pos = new List<Vector3>();
        var uv = new List<Vector2>();
        var tris = new List<int>();
        foreach (float side in new[] { -1f, 1f })
        {
            int b0 = pos.Count;
            pos.AddRange([new(side * 0.05f, 1f, 0.05f), new(side * 0.15f, 1f, 0.05f), new(side * 0.15f, 1.2f, 0.05f)]);
            uv.AddRange([new(0.2f, 0.2f), new(0.6f, 0.2f), new(0.6f, 0.6f)]);
            tris.AddRange([b0, b0 + 1, b0 + 2]);
        }
        // A see-through texel only the right twin's extra triangle reaches.
        int b1 = pos.Count;
        pos.AddRange([new(0.15f, 1f, 0.05f), new(0.25f, 1f, 0.05f), new(0.25f, 1.2f, 0.05f)]);
        uv.AddRange([new(0.6f, 0.2f), new(0.9f, 0.2f), new(0.9f, 0.6f)]);
        tris.AddRange([b1, b1 + 1, b1 + 2]);
        var normals = Enumerable.Repeat(new Vector3(0, 0, 1), pos.Count).ToArray();
        var weights = Enumerable.Repeat<(string, float)[]?>([("j_sebo_a", 1f)], pos.Count).ToArray();
        var grid = SyntheticModel.BuildSurface([],
            new SyntheticModel.SurfaceMesh(Skin, [.. pos], normals, [.. uv], weights, [(0u, [.. tris])]));

        // See-through over all of the right twin's extra triangle: it has no row majority.
        var see = Where(s, (x, y) => x >= 40);
        var row = Where(s, (x, y) => !see[y * s + x]);
        var b = Build(grid, row, see);
        var fp = b.Report.Footprints[Main];
        Assert.Equal(2, fp.Kept);
        Assert.Equal(1, fp.Rejected);
        // The texel at the twins' shared corner is inside a kept twin and within a texel of the rejected triangle: allowed
        // by one, denied by the other, never cut.
        Assert.True(fp.Allowed![13 * s + 37]);
        Assert.True(fp.Denied![13 * s + 37]);
        var cut = ShellMatcap.CombineFootprints([fp])!;
        Assert.False(cut[13 * s + 37]);
        Assert.True(cut[30 * s + 34]);
    }

    [Theory]
    [InlineData(float.NaN, 0f)]
    [InlineData(float.PositiveInfinity, 0f)]
    [InlineData(float.NegativeInfinity, 0f)]
    [InlineData(3.4e38f, 0f)]
    [InlineData(-3.4e38f, 0f)]
    [InlineData(20000f, 0f)]
    public void GarbageUv_NaN_Inf_3_4e38_BeyondMaxTiles_Unsafe_NoHang(float u, float v) // [EDGE-overlay-row-matcap-30]
    {
        Assert.False(SecondSkinWriter.MatcapUvSafe((u, v), (0.1f, 0.1f), (0.2f, 0.2f), 4096));
        // Through the writer: one bad vertex makes the layer unsafe; nothing drawn beneath, nothing cut.
        const int s = 64;
        var grid = Grid(4, uvOf: t => t.X > 0.99f && t.Y > 0.99f ? new Vector2(u, v) : t);
        var b = Build(grid, Where(s, (_, _) => true), new BitMask(s));
        Assert.True(b.Report.Footprints[Main].Unsafe);
        Assert.Empty(Triangles(b.Model, Comp));
        Assert.Null(ShellMatcap.CombineFootprints([b.Report.Footprints[Main]]));
    }

    [Fact]
    public void TileWideTriangle_Unsafe() // [EDGE-overlay-row-matcap-30]
    {
        Assert.False(SecondSkinWriter.MatcapUvSafe((0f, 0f), (1.2f, 0f), (0f, 0.1f), 64));
        Assert.False(SecondSkinWriter.MatcapUvSafe((0f, 0f), (0.1f, 0f), (0f, 1.0f), 64));
        Assert.True(SecondSkinWriter.MatcapUvSafe((5000f, 0f), (5000.5f, 0f), (5000f, 0.5f), 64));
        // Too many texels at a huge sheet: refused rather than rasterised.
        Assert.False(SecondSkinWriter.MatcapUvSafe((0f, 0f), (0.9f, 0f), (0f, 0.9f), 4096));
        const int s = 64;
        var b = Build(Grid(1, 0f, 1.5f), Where(s, (_, _) => true), new BitMask(s));
        Assert.True(b.Report.Footprints[Main].Unsafe);
    }

    [Fact]
    public void IslandMask_IncludesPreCutPlainAndCapUvs() // [EDGE-overlay-row-matcap-42]
    {
        // A coverage-trimmed main: triangles the coverage drops are not sampled, so their see-through does not reject a
        // kept neighbour; the triangles the main draws are.
        const int s = 64;
        var cov = new byte[256 * 256];
        for (int y = 0; y < 256; y++) for (int x = 0; x < 128; x++) cov[y * 256 + x] = 255;
        var main = new SecondSkinLayer { MaterialName = Main, Coverage = cov, CoverageWidth = 256, CoverageHeight = 256 };
        var see = Where(s, (x, _) => x >= 48);           // only in the half the coverage drops
        var row = Where(s, (x, _) => x < 48);
        var b = Build(Grid(8), row, see, main: main);
        var comp = Triangles(b.Model, Comp);
        var drawn = Triangles(b.Model, Main);
        Assert.True(drawn.Count < 128);
        // The see-through the main never samples has no vote: judged against the island only.
        var (kept, _) = AssertMajority(b, row, And(see, Island(b.Model, s)));
        Assert.Equal(kept, comp.Count);
    }

    [Fact]
    public void CapPlan_FromOverlayLayer_NotCompanionNullCoverage() // [EDGE-overlay-row-matcap-42]
    {
        // The companion is emitted from the overlay's own coverage definition (the one the overlay's toe cap rides on):
        // with a coverage-trimmed overlay, the companion never holds a triangle the overlay did not draw.
        const int s = 64;
        var cov = new byte[256 * 256];
        for (int y = 0; y < 128; y++) for (int x = 0; x < 256; x++) cov[y * 256 + x] = 255;
        var main = new SecondSkinLayer { MaterialName = Main, Coverage = cov, CoverageWidth = 256, CoverageHeight = 256 };
        var b = Build(Grid(8), Where(s, (_, _) => true), new BitMask(s), main: main);
        var mainKeys = Triangles(b.Model, Main).Select(Key).ToHashSet();
        var comp = Triangles(b.Model, Comp);
        Assert.Equal(mainKeys.Count, comp.Count);
        Assert.All(comp, t => Assert.Contains(Key(t), mainKeys));
    }

    [Fact]
    public void NoCompanion_OutputUnchanged() // [EDGE-overlay-row-matcap-22]
    {
        var grid = Grid(6);
        var a = SecondSkinWriter.Build([new SecondSkinWriter.SourceSpec(grid)], [new SecondSkinLayer { MaterialName = Main }], null, out var sa);
        var report = new SecondSkinWriter.MatcapReport();
        var b = SecondSkinWriter.Build([new SecondSkinWriter.SourceSpec(Grid(6))], [new SecondSkinLayer { MaterialName = Main }], null,
                                       out var sb, matcapReport: report);
        Assert.Equal(a, b);
        Assert.Equal(sa.ToString(), sb.ToString());
        Assert.Empty(report.Footprints);
    }
}
