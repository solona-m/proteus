using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Proteus.Services.Matcap;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The overlay row matcap's companion on shaped geometry (plan overlay-row-matcap EDGE-26, EDGE-42): a curved synthetic
/// patch on CI, and the golden bodies — their bridges, push bands and toe caps — locally. The companion must be a subset of
/// the shell it lies under, pushed inward vertex by vertex, never folded or degenerate, and never hold or let the cut reach
/// what the toe cap drops or adds. Writer tests: every build is parsed back.
/// </summary>
public class ShellMatcapLocalTests
{
    private const string Skin = "/mt_c0201b0001_a.mtrl";
    private const string Main = "/mt_c0201a0053_rir_b.mtrl";
    private const string Comp = "/mt_c0201a0053_rir_a.mtrl";

    private sealed record Tri(Vector2 A, Vector2 B, Vector2 C, Vector3 PA, Vector3 PB, Vector3 PC)
    {
        public string Key => string.Join("|", new[] { A, B, C }.Select(v => $"{v.X:F5},{v.Y:F5}").OrderBy(s => s, StringComparer.Ordinal));
        public Vector3 Centre => (PA + PB + PC) / 3f;
        public Vector3 Cross => Vector3.Cross(PB - PA, PC - PA);
        public Vector3 At(Vector2 uv) => uv == A ? PA : uv == B ? PB : PC;
    }

    private static List<Tri> Read(byte[] model, string material)
    {
        if (!SecondSkinWriter.TryReadLod0Geometry(model, out var p, out var uv, out var t, keepMaterial: m => m == material))
            return [];
        Vector3 P(int i) => new(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]);
        Vector2 U(int i) => new(uv[i * 2], uv[i * 2 + 1]);
        var list = new List<Tri>();
        for (int k = 0; k + 2 < t.Length; k += 3)
            list.Add(new Tri(U(t[k]), U(t[k + 1]), U(t[k + 2]), P(t[k]), P(t[k + 1]), P(t[k + 2])));
        return list;
    }

    private static BitMask All(int size)
    {
        var m = new BitMask(size);
        for (int i = 0; i < size * size; i++) m[i] = true;
        return m;
    }

    private static (byte[] Model, SecondSkinWriter.MatcapReport Report) BuildWith(IEnumerable<byte[]> models, SecondSkinLayer main,
        List<SecondSkinWriter.AuthoredCapSet>? caps, int size = 256)
    {
        var comp = ShellMatcap.CompanionLayerFor(main, Comp, All(size), new BitMask(size), null);
        var report = new SecondSkinWriter.MatcapReport();
        var model = SecondSkinWriter.Build(models.Select(m => new SecondSkinWriter.SourceSpec(m)).ToList(), [comp, main], null,
                                           out _, matcapReport: report, authoredCaps: caps);
        SecondSkinWriterVerbatimTests.Validate(model);
        return (model, report);
    }

    /// <summary>
    /// Subset, inward and unfolded: every companion triangle is one the main draws (by its UVs; of several, the nearest), each
    /// of its vertices sits no further out than the main's along the main's face, within a hair of one layer gap, and its face
    /// neither collapses nor turns over against the main's.
    /// </summary>
    private static void AssertSubsetInwardUnfolded(byte[] model)
    {
        var main = Read(model, Main);
        var comp = Read(model, Comp);
        Assert.NotEmpty(comp);
        var byKey = main.GroupBy(t => t.Key).ToDictionary(g => g.Key, g => g.ToList());
        const float reach = SecondSkinWriter.LayerSeparation + 5e-6f;
        int checkedVerts = 0, far = 0, outside = 0, centreOut = 0, folded = 0, degenerate = 0, missing = 0;
        float worstOut = 0f, worstFar = 0f, worstCentre = 0f;
        var dists = new List<float>();
        var farY = new List<float>();
        foreach (var c in comp)
        {
            if (!byKey.TryGetValue(c.Key, out var candidates)) { missing++; continue; }
            var m = candidates.MinBy(x => Vector3.DistanceSquared(x.Centre, c.Centre))!;
            var mn = m.Cross;
            var cn = c.Cross;
            if (cn.Length() <= 1e-14f) { degenerate++; continue; }
            if (mn.Length() <= 1e-14f) continue;
            var n = Vector3.Normalize(mn);
            if (Vector3.Dot(Vector3.Normalize(cn), n) <= 0f) folded++;
            float dc = Vector3.Dot(m.Centre - c.Centre, n);
            if (dc < -1e-7f) { centreOut++; worstCentre = MathF.Min(worstCentre, dc); }
            foreach (var uv in new[] { c.A, c.B, c.C })
            {
                var d = m.At(uv) - c.At(uv);
                dists.Add(d.Length());
                if (d.Length() > reach) { far++; worstFar = MathF.Max(worstFar, d.Length()); farY.Add(c.At(uv).Y); }
                float o = Vector3.Dot(d, n);
                if (o < -1e-7f) { outside++; worstOut = MathF.Min(worstOut, o); }
                checkedVerts++;
            }
        }
        string report = $"{comp.Count} triangles, {checkedVerts} vertices: {missing} not drawn by the main, {degenerate} degenerate, "
                      + $"{folded} folded, {far} vertices beyond {reach * 1000f:F3} mm (worst {worstFar * 1000f:F4}), "
                      + $"{outside} vertices outside the main's face (worst {worstOut * 1000f:F5} mm), "
                      + $"{centreOut} centres outside (worst {worstCentre * 1000f:F5} mm); |d| median "
                      + $"{(dists.Count > 0 ? dists.OrderBy(x => x).ElementAt(dists.Count / 2) * 1000f : 0):F5} mm, p90 "
                      + $"{(dists.Count > 0 ? dists.OrderBy(x => x).ElementAt(dists.Count * 9 / 10) * 1000f : 0):F5} mm; far by height "
                      + string.Join(",", farY.GroupBy(y => MathF.Round(y * 5f) / 5f).OrderBy(g => g.Key).Select(g => $"{g.Key:F1}:{g.Count()}"));
        Assert.True(checkedVerts > 0, report);
        Assert.True(missing == 0 && degenerate == 0 && folded == 0 && far == 0 && outside == 0, report);
    }

    // ── CI: a curved patch ────────────────────────────────────────────────────────────────────────

    /// <summary>A bulging, saddled patch: positions curve in two directions, normals follow the surface.</summary>
    private static byte[] Curved(int n)
    {
        var pos = new List<Vector3>();
        var nor = new List<Vector3>();
        var uv = new List<Vector2>();
        for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                float fu = i / (float)n, fv = j / (float)n;
                float x = fu * 0.2f - 0.1f, y = 0.9f + fv * 0.3f;
                float z = 0.05f + 0.04f * MathF.Sin(fu * MathF.PI) * MathF.Cos((fv - 0.5f) * 2.5f) - 0.02f * (fv - 0.5f) * (fv - 0.5f);
                pos.Add(new Vector3(x, y, z));
                float dzdx = 0.04f * MathF.PI / 0.2f * MathF.Cos(fu * MathF.PI) * MathF.Cos((fv - 0.5f) * 2.5f);
                float dzdy = (-0.04f * 2.5f / 0.3f * MathF.Sin(fu * MathF.PI) * MathF.Sin((fv - 0.5f) * 2.5f))
                             - 0.04f * (fv - 0.5f) / 0.3f;
                nor.Add(Vector3.Normalize(new Vector3(-dzdx, -dzdy, 1f)));
                uv.Add(new Vector2(0.05f + 0.9f * fu, 0.05f + 0.9f * fv));
            }
        var tris = new List<int>();
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int a = j * (n + 1) + i, b = a + 1, c = a + n + 1, d = c + 1;
                tris.AddRange([a, b, d, a, d, c]);
            }
        var weights = Enumerable.Repeat<(string, float)[]?>([("j_sebo_b", 1f)], pos.Count).ToArray();
        return SyntheticModel.BuildSurface([],
            new SyntheticModel.SurfaceMesh(Skin, [.. pos], [.. nor], [.. uv], weights, [(0u, [.. tris])]));
    }

    [Fact]
    public void CoveredBridgedShell_CompanionHasNoSayInTheBridgeUnion() // [EDGE-overlay-row-matcap-16]
    {
        // CI's side of CoveredBridgedShell_UnchangedByItsCompanion: the bridge solves stay gated on the shell's own coverage
        // union with a companion (no coverage of its own) in the host.
        const int size = 64;
        var half = new byte[size * size];
        for (int i = 0; i < size * size / 2; i++) half[i] = 255;
        var main = new SecondSkinLayer
        {
            MaterialName = Main, Coverage = half, CoverageWidth = size, CoverageHeight = size,
            BustBridgeStrength = 1f, CleftBridgeStrength = 1f, FoldSmoothStrength = 1f, NavelBridgeStrength = 1f,
        };
        var comp = ShellMatcap.CompanionLayerFor(main, Comp, All(size), new BitMask(size), null);
        var log = new List<string>();
        SecondSkinWriter.Build([new SecondSkinWriter.SourceSpec(Curved(20))], [comp, main], null, out _, log.Add,
                               matcapReport: new SecondSkinWriter.MatcapReport());
        var unions = log.Where(l => l.StartsWith("bust bridge: one", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(unions);
        Assert.DoesNotContain(unions, l => l.Contains("union unavailable", StringComparison.Ordinal));
        Assert.All(unions, l => Assert.Contains("for 1 layer(s)", l));
    }

    [Fact]
    public void CurvedSurface_CompanionSubsetInwardUnfolded() // [EDGE-overlay-row-matcap-26] [EDGE-shell-distance-gap-6]
    {
        var main = new SecondSkinLayer
        {
            MaterialName = Main, BustBridgeStrength = 1f, CleftBridgeStrength = 1f, NippleSmoothStrength = 1f,
            FoldSmoothStrength = 1f, NavelBridgeStrength = 1f,
        };
        var (model, report) = BuildWith([Curved(20)], main, null);
        Assert.False(report.Footprints[Main].Unsafe);
        Assert.Equal(Read(model, Main).Count, Read(model, Comp).Count);   // the whole sheet is the row: all of it
        AssertSubsetInwardUnfolded(model);
    }

    // ── Local: the golden bodies ──────────────────────────────────────────────────────────────────

    private static List<SecondSkinWriter.SourceSpec> Specs(string[] parts)
        => parts.Select(p => new SecondSkinWriter.SourceSpec(File.ReadAllBytes(p))).ToList();

    /// <summary>
    /// The companion is the shell's own surface one layer in: each of its triangles is, vertex for vertex, the triangle the
    /// shell draws when built at the companion's layer (the existing stacking — bridges, foot band, nail lift — included),
    /// and none collapses.
    /// </summary>
    private static void AssertIsShellOneLayerIn(byte[] model, byte[] shellAtCompanionLayer)
    {
        var refs = Read(shellAtCompanionLayer, Main).GroupBy(t => t.Key).ToDictionary(g => g.Key, g => g.ToList());
        var comp = Read(model, Comp);
        Assert.NotEmpty(comp);
        int off = 0, degenerate = 0, missing = 0;
        float worst = 0f;
        foreach (var c in comp)
        {
            if (!refs.TryGetValue(c.Key, out var candidates)) { missing++; continue; }
            var r = candidates.MinBy(x => Vector3.DistanceSquared(x.Centre, c.Centre))!;
            if (c.Cross.Length() <= 1e-14f && r.Cross.Length() > 1e-14f) degenerate++;
            foreach (var uv in new[] { c.A, c.B, c.C })
            {
                float d = Vector3.Distance(r.At(uv), c.At(uv));
                if (d > 2e-6f) { off++; worst = MathF.Max(worst, d); }
            }
        }
        Assert.True(missing == 0 && degenerate == 0 && off == 0,
            $"{comp.Count} companion triangles: {missing} not the shell's, {degenerate} collapsed, {off} vertices off the shell's "
            + $"surface one layer in (worst {worst * 1000f:F5} mm)");
    }

    private static SecondSkinLayer Bridged() => new()
    {
        MaterialName = Main, BustBridgeStrength = 1f, CleftBridgeStrength = 1f, NippleSmoothStrength = 1f,
        FoldSmoothStrength = 1f, NavelBridgeStrength = 1f,
    };

    [LocalDataTheory(SecondSkinWriterVerbatimTests.NeolitheNeed, SecondSkinWriterVerbatimTests.BiboNeed,
                     SecondSkinWriterVerbatimTests.RueNeed)]
    [InlineData("plain")]
    [InlineData("bridges")]
    [Trait("Speed", "Slow")]
    public void GoldenBodies_CompanionIsTheShellOneLayerIn(string kind) // [EDGE-overlay-row-matcap-26]
    {
        foreach (var (body, parts) in SecondSkinWriterVerbatimTests.Bodies)
        {
            SecondSkinLayer Shell() => kind switch
            {
                "bridges" => Bridged(),
                _ => new SecondSkinLayer { MaterialName = Main },
            };
            var (model, _) = BuildWith(Specs(parts).Select(x => x.Model).ToList(), Shell(), null, 1024);
            // The shell alone sits at layer 0: the companion's own layer.
            var reference = SecondSkinWriter.Build(Specs(parts), [Shell()], null, out _);
            try { AssertIsShellOneLayerIn(model, reference); }
            catch (Exception ex) { throw new Exception($"{body}: {ex.Message}"); }
        }
    }

    /// <summary>
    /// A bridged shell that paints only part of the sheet: its bridge solves are gated on its coverage. A companion beneath
    /// it must leave that solve, and so the shell, exactly as it is (AC-7's "exactly as it was"): the shell drawn over a
    /// companion equals the shell drawn over a plain layer at the same index.
    /// </summary>
    [LocalDataFact(SecondSkinWriterVerbatimTests.NeolitheNeed, SecondSkinWriterVerbatimTests.BiboNeed,
                   SecondSkinWriterVerbatimTests.RueNeed)]
    [Trait("Speed", "Slow")]
    public void CoveredBridgedShell_UnchangedByItsCompanion() // [EDGE-overlay-row-matcap-16]
    {
        const int size = 256;
        var half = new byte[size * size];
        for (int i = 0; i < size * size / 2; i++) half[i] = 255;   // the top half of the sheet painted
        SecondSkinLayer Shell() => new()
        {
            MaterialName = Main, Coverage = half, CoverageWidth = size, CoverageHeight = size,
            BustBridgeStrength = 1f, CleftBridgeStrength = 1f, NippleSmoothStrength = 1f, FoldSmoothStrength = 1f,
            NavelBridgeStrength = 1f,
        };
        foreach (var (body, parts) in SecondSkinWriterVerbatimTests.Bodies)
        {
            var (model, _) = BuildWith(Specs(parts).Select(x => x.Model).ToList(), Shell(), null, size);
            // The same stack with a plain, unbridged layer where the companion was.
            var plain = new SecondSkinLayer { MaterialName = Comp, Coverage = half, CoverageWidth = size, CoverageHeight = size };
            var reference = SecondSkinWriter.Build(Specs(parts), [plain, Shell()], null, out _);
            var got = Read(model, Main);
            var want = Read(reference, Main);
            Assert.True(want.Count > 0, body);
            Assert.True(want.Count == got.Count, $"{body}: {got.Count} shell triangles over a companion, {want.Count} over a plain layer");
            int moved = 0;
            for (int i = 0; i < got.Count; i++)
                if (got[i].PA != want[i].PA || got[i].PB != want[i].PB || got[i].PC != want[i].PC) moved++;
            Assert.True(moved == 0, $"{body}: {moved} of {got.Count} shell triangles moved because a companion lies beneath");
        }
    }

    [LocalDataTheory(SecondSkinWriterVerbatimTests.NeolitheNeed, SecondSkinWriterVerbatimTests.RueNeed,
                     SecondSkinWriterVerbatimTests.BiboNeed)]
    [InlineData("Neolithe")]
    [InlineData("Rue+")]
    [InlineData("Bibo+")]
    [Trait("Speed", "Slow")]
    public void Glove_NailBedsRescued_CompanionFollowsTheShell(string body) // [EDGE-overlay-row-matcap-26]
    {
        // A glove: the fingers painted, the nail-bed islands not, nails covered. The shell moves each nail bed onto its
        // fingertip's UV; the companion beneath must take the same UVs, or it samples its relief somewhere else.
        var hand = SecondSkinWriterVerbatimTests.Hands(body);
        const int size = 1024;
        SecondSkinLayer Glove() => new()
        {
            MaterialName = Main, Coverage = SecondSkinWriterVerbatimTests.PaintFingersNotNailBeds(hand, size),
            CoverageWidth = size, CoverageHeight = size,
        };
        var log = new List<string>();
        var comp = ShellMatcap.CompanionLayerFor(Glove(), Comp, All(size), new BitMask(size), null);
        var model = SecondSkinWriter.Build([new SecondSkinWriter.SourceSpec(hand, CoverNails: true)], [comp, Glove()], null,
                                           out _, log.Add, matcapReport: new SecondSkinWriter.MatcapReport());
        SecondSkinWriterVerbatimTests.Validate(model);
        Assert.True(SecondSkinWriterVerbatimTests.Rescued(log) > 0, "no nail bed moved onto the fingertip: this tests nothing");
        var reference = SecondSkinWriter.Build([new SecondSkinWriter.SourceSpec(hand, CoverNails: true)], [Glove()], null, out _);
        // Every triangle the shell draws is under the matcap (the whole sheet is the row), nail beds included.
        Assert.Equal(Read(reference, Main).Count, Read(model, Comp).Count);
        AssertIsShellOneLayerIn(model, reference);
    }

    [LocalDataTheory(SecondSkinWriterVerbatimTests.NeolitheNeed, SecondSkinWriterVerbatimTests.BiboNeed,
                     SecondSkinWriterVerbatimTests.RueNeed, GoldenTests.ToeCapPng)]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Speed", "Slow")]
    public void HosieryToeCap_CompanionMatchesOverlaysActualPlan_NoCutUnderCapUvs(bool authored) // [EDGE-overlay-row-matcap-42]
    {
        var caps = authored ? TestMeshes.CapSets() : null;
        if (authored) Assert.NotEmpty(caps!);
        const int size = 1024;
        var mask = GoldenTests.ToeCapMask(LocalData.Path(GoldenTests.ToeCapPng));
        SecondSkinLayer Capped() => new()
        {
            MaterialName = Main, ToeCap = mask, ToeCapWidth = 512, ToeCapHeight = 512, ToeCapStrength = 1f,
        };
        int bodies = 0;
        foreach (var (body, parts) in SecondSkinWriterVerbatimTests.Bodies)
        {
            // The overlay capped with a companion that draws nothing (an empty row: the overlay at the same layer, so the
            // same push), and with no cap: what the cap cuts and what it adds.
            var idle = ShellMatcap.CompanionLayerFor(Capped(), Comp, new BitMask(size), new BitMask(size), null);
            var alone = SecondSkinWriter.Build(Specs(parts), [idle, Capped()], null, out _, authoredCaps: caps);
            Assert.Empty(Read(alone, Comp));
            var idlePlain = ShellMatcap.CompanionLayerFor(new SecondSkinLayer { MaterialName = Main }, Comp, new BitMask(size),
                                                          new BitMask(size), null);
            var plain = SecondSkinWriter.Build(Specs(parts), [idlePlain, new SecondSkinLayer { MaterialName = Main }], null, out _);
            var aloneTris = Read(alone, Main);
            var aloneKeys = aloneTris.Select(t => t.Key).ToHashSet();
            var plainKeys = Read(plain, Main).Select(t => t.Key).ToHashSet();
            // The cap's own geometry, at the feet (a weld split elsewhere re-keys a few plain slivers it did not add).
            var added = aloneTris.Where(t => !plainKeys.Contains(t.Key) && t.Centre.Y < 0.3f).ToList();
            if (added.Count == 0 && aloneKeys.SetEquals(plainKeys)) continue;   // no foot under the cap on this body
            bodies++;

            var (model, report) = BuildWith(Specs(parts).Select(x => x.Model).ToList(), Capped(), caps, size);
            var comp = Read(model, Comp);
            // The overlay's own plan is unchanged by its companion.
            Assert.True(aloneKeys.SetEquals(Read(model, Main).Select(t => t.Key)), $"{body}: the companion changed the overlay");
            // Nothing the cap cut (not drawn by the overlay), and nothing it added, is in the companion.
            Assert.All(comp, t => Assert.Contains(t.Key, aloneKeys));
            var addedKeys = added.Select(t => t.Key).ToHashSet();
            Assert.DoesNotContain(comp, t => addedKeys.Contains(t.Key));
            // The cut the shell's normal gets: no texel under a triangle the cap added opens.
            var fp = ShellMatcap.CombineFootprints([report.Footprints[Main]]);
            var norm = Enumerable.Repeat((byte)255, size * size * 4).ToArray();
            int opened = ShellMatcap.ApplyCut(norm, size, All(size), fp);
            var plainUvs = Read(plain, Main).SelectMany(t => new[] { t.A, t.B, t.C }).ToHashSet();
            int hits = 0, hitsPlainUv = 0, hitsNewUv = 0, texels = 0;
            var sample = new List<string>();
            foreach (var t in added)
            {
                int here = 0;
                SecondSkinWriter.ForEachTouched((t.A.X, t.A.Y), (t.B.X, t.B.Y), (t.C.X, t.C.Y), size, 0.0, i => { if (norm[i * 4 + 2] == 0) here++; });
                if (here == 0) continue;
                hits++; texels += here;
                int known = new[] { t.A, t.B, t.C }.Count(plainUvs.Contains);
                if (known == 3) hitsPlainUv++; else hitsNewUv++;
                if (sample.Count < 4) sample.Add($"{t.Key} known {known} y {t.Centre.Y:F3}");
            }
            Assert.True(hits == 0, $"{body}: the cut opens {texels} texel(s) under {hits} of {added.Count} triangle(s) the cap added "
                + $"({hitsPlainUv} with only plain UVs, {hitsNewUv} with new ones; {opened} opened in all): " + string.Join("; ", sample));
            // The contract itself: every texel the cut opens has the companion beneath it.
            var under = new BitMask(size);
            foreach (var t in comp) SecondSkinWriter.RasterCentres(under, (t.A.X, t.A.Y), (t.B.X, t.B.Y), (t.C.X, t.C.Y));
            int bare = 0;
            for (int i = 0; i < size * size; i++) if (norm[i * 4 + 2] == 0 && !under[i]) bare++;
            Assert.True(bare == 0, $"{body}: {bare} of {opened} cut texel(s) have no companion beneath");
            // And the companion is the overlay's own surface one layer in, wherever the cap did not reach.
            var reference = SecondSkinWriter.Build(Specs(parts), [Capped()], null, out _, authoredCaps: caps);
            try { AssertIsShellOneLayerIn(model, reference); }
            catch (Exception ex) { throw new Exception($"{body}: {ex.Message}"); }
        }
        Assert.True(bodies > 0, "the cap changed nothing on any body: this tests nothing");
    }
}
