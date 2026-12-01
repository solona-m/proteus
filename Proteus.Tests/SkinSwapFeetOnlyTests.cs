using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Only feet keep the whole-mesh-on-body rule (plan skin-swap-feet-only). Every other garment skin mesh mostly on the body
/// — Starlight Tunic's sculpted bust standing up to 24 mm proud of a smaller chest — is laid onto the new body whole and
/// swapped, rather than kept and its uvs converted vertex by vertex across the new layout's seams. Built on a flat body
/// plate at real scale: 16 × 21 points 20 mm apart, the garment's skin the same grid with a block displaced off it.
/// </summary>
public class SkinSwapFeetOnlyTests
{
    private const string Skin = SkinTuckSheet.Skin;
    private const string Cloth = SkinTuckSheet.Cloth;
    private const int Cols = 16, Rows = 21;
    private const float Step = 0.02f, Y0 = 1.0f;

    private static float X(int i) => (i - (Cols - 1) / 2f) * Step;
    private static float Y(int j) => Y0 + j * Step;

    /// <summary>The proud block: 8 × 10 of the 336 points (24%), the share Starlight's bust has (815 / 3140).</summary>
    private static bool Bust(int i, int j) => i is >= 4 and <= 11 && j is >= 5 and <= 14;

    private static int[] GridTris(int cols, int rows, int first = 0)
    {
        var tris = new List<int>();
        for (int j = 0; j + 1 < rows; j++)
            for (int i = 0; i + 1 < cols; i++)
            {
                int a = first + j * cols + i, b = a + 1, d = a + cols, e = d + 1;
                tris.AddRange([a, b, e, a, e, d]);
            }
        return tris.ToArray();
    }

    private static SyntheticModel.SurfaceMesh Mesh(string material, IReadOnlyList<Vector3> pos, int[] tris)
        => new(material, pos.ToArray(), pos.Select(_ => Vector3.UnitZ).ToArray(), pos.Select(_ => Vector2.Zero).ToArray(),
               new (string Bone, float W)[]?[pos.Count], [(0u, tris)]);

    private static List<Vector3> Grid(Func<int, int, float> z, float scale = 1f)
    {
        var pos = new List<Vector3>();
        for (int j = 0; j < Rows; j++)
            for (int i = 0; i < Cols; i++)
                pos.Add(new Vector3(X(i) * scale, Y0 + (Y(j) - Y0) * scale, z(i, j)));
        return pos;
    }

    /// <summary>The body: the plate, flat, as skin (scaled about its bottom middle for a new body of another size).</summary>
    private static byte[] Body(float scale = 1f)
        => SyntheticModel.BuildSurface([], Mesh(Skin, Grid((_, _) => 0f, scale), GridTris(Cols, Rows)));

    /// <summary>A garment: its skin the plate at <paramref name="skinZ"/>, cloth 3 mm over it, and any extra skin meshes.</summary>
    private static byte[] Garment(Func<int, int, float> skinZ, params List<Vector3>[] extraSkin)
    {
        var meshes = new List<SyntheticModel.SurfaceMesh> { Mesh(Skin, Grid(skinZ), GridTris(Cols, Rows)) };
        foreach (var strip in extraSkin) meshes.Add(Mesh(Skin, strip, GridTris(Cols, strip.Count / Cols)));
        meshes.Add(Mesh(Cloth, Grid((i, j) => skinZ(i, j) + 0.003f), GridTris(Cols, Rows)));
        return SyntheticModel.BuildSurface([], meshes.ToArray());
    }

    private static Func<int, int, float> Proud(float by) => (i, j) => Bust(i, j) ? by : 0f;

    /// <param name="drawn">The new body as drawn, when it is not <paramref name="target"/> whole: the correspondence is
    /// built onto the whole body, the swap and the snap read this one.</param>
    private static BodyRetarget.SlotPair Pair(string slot, byte[] source, byte[] target, byte[]? drawn = null)
    {
        var s = ModelPartReader.Read(source)!;
        var t = ModelPartReader.Read(target)!;
        Assert.True(IdentityCorrespondence.TryBuild(s, t, slot, out var built, out string refusal), refusal);
        return drawn == null ? new BodyRetarget.SlotPair(slot, built!, t, target)
                             : new BodyRetarget.SlotPair(slot, built!, ModelPartReader.Read(drawn)!, drawn);
    }

    private static BodyRetarget.Planned PlanIt(byte[] garment, IReadOnlyList<BodyRetarget.SlotPair> pairs, string? slot,
                                               string? swapSlot = null, bool reshape = false, IReadOnlySet<int>? held = null,
                                               List<string>? log = null)
        => BodyRetarget.Plan(ModelPartReader.Read(garment)!, garment, pairs, slot, replaceSkin: true, swapSlot: swapSlot,
                             rebuildSwapsShapeOnly: reshape, held: held, log: log == null ? null : log.Add);

    private static BodyRetarget.Planned Today(Func<BodyRetarget.Planned> plan)
        => BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoLooseSkinSwap: true), plan);

    private static string Hash(BodyRetarget.Planned plan) => Convert.ToHexString(SHA256.HashData(plan.Model));

    private static int SkinTriangles(byte[] garment, int mesh)
        => ModelPartReader.Read(garment)!.Parts.Where(p => p.Island < 0 && p.Mesh == mesh).Sum(p => p.TriangleCount);

    private static void AssertSwappedAndCovered(byte[] garment, BodyRetarget.Planned plan, params ModelParts[] targets)
    {
        var swap = Assert.NotNull(plan.Report.Swap);
        Assert.Equal(0, swap.Posed);
        Assert.Equal(0, swap.Kept);
        Assert.Equal(SkinTriangles(garment, 0), swap.Removed);
        Assert.True(swap.Added > 0);
        Assert.Equal(0, plan.Report.LooseRefused);
        Assert.Equal(0, plan.Report.WholeUnlanded);
        var parts = ModelPartReader.Read(garment)!;
        var dropped = new HashSet<int> { 0 };
        Assert.True(SkinSwapCoverage.AllVerticesCovered(parts, plan, targets, dropped, out int judged, out float worst),
                    $"worst {worst * 1000f:0.0} mm");
        Assert.True(judged > 0);
        Assert.True(SkinSwapCoverage.FootprintUncut(parts, plan, targets, dropped, out int inside, out int cut), $"{cut} cut");
        Assert.True(inside > 0);
    }

    // ── the non-feet rule ──────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0.02f)]
    [InlineData(-0.02f)]
    [Trait("Plan", "AC-skin-swap-feet-only-1")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-1")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-10")]
    public void A_non_foot_skin_mesh_standing_proud_or_sunk_is_swapped_and_laid(float by)
    {
        var body = Body();
        var garment = Garment(Proud(by));
        var pair = Pair("_top", body, body);
        var plan = PlanIt(garment, [pair], "_top");
        AssertSwappedAndCovered(garment, plan, pair.Target);
        Assert.Equal(0, plan.Report.Folded);

        // Laid whole before the rebuild: every displaced point ends on the body.
        var parts = ModelPartReader.Read(garment)!;
        foreach (int v in SkinSwapCoverage.VerticesOf(parts, new HashSet<int> { 0 }))
            Assert.True(MathF.Abs(SkinSwapCoverage.Final(parts, plan, v).Z) < 0.0005f);

        // Today's rule keeps it, posed.
        var today = Today(() => PlanIt(garment, [pair], "_top"));
        Assert.Equal(1, today.Report.Swap!.Value.Posed);
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-3")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-5")]
    public void A_shoes_skin_mesh_partly_off_the_body_is_kept_exactly_as_today()
    {
        var body = Body();
        var garment = Garment(Proud(0.02f));
        var legs = Pair("_dwn", body, body);
        var plan = PlanIt(garment, [legs], "_sho", swapSlot: "_dwn");
        Assert.Equal(1, plan.Report.Swap!.Value.Posed);
        Assert.Equal(Hash(Today(() => PlanIt(garment, [legs], "_sho", swapSlot: "_dwn"))), Hash(plan));
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-3")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-4")]
    public void A_swapped_feet_body_keeps_the_feet_rule()
    {
        var body = Body();
        var feetBody = Body(scale: 0.3f);
        var garment = Garment(Proud(0.02f));
        var pairs = new[] { Pair("_dwn", body, body), Pair("_sho", feetBody, feetBody) };
        Assert.True(BodyRetarget.FeetRule("_dwn", pairs));
        var plan = PlanIt(garment, pairs, "_dwn");
        Assert.Equal(Hash(Today(() => PlanIt(garment, pairs, "_dwn"))), Hash(plan));
        Assert.Equal(0, plan.Report.Swap?.Removed ?? 0);
    }

    /// <summary>Two extra rows past the plate's bottom edge, 12 and 24 mm out, flaring <paramref name="degrees"/> off its
    /// plane: 32 of 368 points (8.7%).</summary>
    private static List<Vector3> PastEdge(float degrees)
    {
        var strip = new List<Vector3>();
        float a = degrees * MathF.PI / 180f;
        for (int k = 2; k >= 0; k--)
            for (int i = 0; i < Cols; i++)
                strip.Add(new Vector3(X(i), Y0 - k * 0.012f * MathF.Cos(a), k * 0.012f * MathF.Sin(a)));
        return strip;
    }

    /// <summary>The garment's skin mesh with the strip welded on as more rows of the same mesh.</summary>
    private static byte[] WithStrip(List<Vector3> strip, Func<int, int, float> skinZ)
    {
        var pos = strip.Take(2 * Cols).Concat(Grid(skinZ)).ToList();   // the strip's last row is the plate's first
        var skin = Mesh(Skin, pos, GridTris(Cols, Rows + 2));
        return SyntheticModel.BuildSurface([], skin, Mesh(Cloth, Grid((i, j) => skinZ(i, j) + 0.003f), GridTris(Cols, Rows)));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(45f)]
    [InlineData(60f)]
    [Trait("Plan", "AC-skin-swap-feet-only-4")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-3")]
    public void Skin_past_the_resized_body_s_edge_is_kept(float degrees)
    {
        var body = Body();
        var garment = WithStrip(PastEdge(degrees), Proud(0.02f));
        var pair = Pair("_top", body, body);
        Assert.Empty(BodyRetarget.SwappedSkinMeshes(ModelPartReader.Read(garment)!, [pair], feetRule: false));
        var plan = PlanIt(garment, [pair], "_top");
        Assert.Equal(1, plan.Report.Swap!.Value.Posed);
        Assert.Equal(Hash(Today(() => PlanIt(garment, [pair], "_top"))), Hash(plan));
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-4")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-3")]
    public void A_strip_flaring_at_75_degrees_counts_on_the_body()
    {
        // The documented limit of LooseOverBody: past the edge but rising almost straight off it (cos 0.97).
        var body = Body();
        var garment = WithStrip(PastEdge(75f), (_, _) => 0f);
        var pair = Pair("_top", body, body);
        Assert.Contains(0, BodyRetarget.SwappedSkinMeshes(ModelPartReader.Read(garment)!, [pair], feetRule: false));
        AssertSwappedAndCovered(garment, PlanIt(garment, [pair], "_top"), pair.Target);
    }

    [Theory]
    [InlineData(0.045f)]
    [Trait("Plan", "AC-skin-swap-feet-only-5")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-8")]
    public void A_mesh_standing_further_than_the_reach_keeps_today_s_outcome(float by)
    {
        var body = Body();
        var garment = Garment(Proud(by));
        var pair = Pair("_top", body, body);
        var plan = PlanIt(garment, [pair], "_top");
        Assert.Equal(1, plan.Report.Swap!.Value.Posed);
        Assert.Equal(Hash(Today(() => PlanIt(garment, [pair], "_top"))), Hash(plan));
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-5")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-8")]
    public void A_graded_bust_crossing_the_reach_keeps_today_s_outcome()
    {
        // 10 → 40 mm across the block: well over 5% of the mesh past 30 mm, over the body.
        var body = Body();
        var garment = Garment((i, j) => Bust(i, j) ? 0.01f + 0.03f * (j - 5) / 9f : 0f);
        var pair = Pair("_top", body, body);
        Assert.Equal(Hash(Today(() => PlanIt(garment, [pair], "_top"))), Hash(PlanIt(garment, [pair], "_top")));
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-5")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-24")]
    public void A_vertex_over_the_body_beyond_the_reach_blocks_the_loose_rule()
    {
        // The bust at 20 mm, and 10 points (3%) of it at 40 mm: inside the footprint, so the cut would hole the new skin.
        var body = Body();
        bool Tip(int i, int j) => j == 10 && i is >= 4 and <= 11 || j == 11 && i is 7 or 8;
        var garment = Garment((i, j) => Tip(i, j) ? 0.04f : Bust(i, j) ? 0.02f : 0f);
        var pair = Pair("_top", body, body);
        Assert.Empty(BodyRetarget.SwappedSkinMeshes(ModelPartReader.Read(garment)!, [pair], feetRule: false));
        Assert.Equal(Hash(Today(() => PlanIt(garment, [pair], "_top"))), Hash(PlanIt(garment, [pair], "_top")));

        // The same few points carried on past the plate's edge instead are within the 5% allowance: admitted.
        var past = new List<Vector3>();
        for (int i = 0; i < Cols; i++) past.Add(new Vector3(X(i), Y0 - 0.012f, 0f));
        past.AddRange(Grid(Proud(0.02f)).Take(Cols));
        var stripGarment = SyntheticModel.BuildSurface([],
            Mesh(Skin, past.Take(Cols).Concat(Grid(Proud(0.02f))).ToList(), GridTris(Cols, Rows + 1)),
            Mesh(Cloth, Grid((i, j) => Proud(0.02f)(i, j) + 0.003f), GridTris(Cols, Rows)));
        Assert.Contains(0, BodyRetarget.SwappedSkinMeshes(ModelPartReader.Read(stripGarment)!, [pair], feetRule: false));
        // Through the whole refit: the strip, inside the allowance and never laid whole, leaves no hole.
        AssertSwappedAndCovered(stripGarment, PlanIt(stripGarment, [pair], "_top"), pair.Target);
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-5")]
    public void A_mesh_mostly_off_the_body_fails_the_anchor()
    {
        var body = Body();
        var garment = Garment((i, j) => j <= 12 ? 0.02f : 0f);   // 62% proud
        var pair = Pair("_top", body, body);
        Assert.Empty(BodyRetarget.SwappedSkinMeshes(ModelPartReader.Read(garment)!, [pair], feetRule: false));
        Assert.Equal(Hash(Today(() => PlanIt(garment, [pair], "_top"))), Hash(PlanIt(garment, [pair], "_top")));
    }

    [Theory]
    [InlineData(0.005f)]
    [InlineData(0.012f)]
    [InlineData(0.015f)]
    [Trait("Plan", "AC-skin-swap-feet-only-5")]
    [Trait("Plan", "AC-skin-swap-feet-only-7")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-2")]
    public void Floating_meshes_are_judged_as_before(float off)
    {
        // A separate skin mesh floating wholly off the body, onto a new body 10% bigger: the anchor fails (or, at 5 mm, the
        // old rule holds), so the outcome is today's, the +12 mm quirk of the strict fallback included.
        var source = Body();
        var target = Body(scale: 1.1f);
        var floating = Grid((_, j) => j is >= 5 and <= 9 ? off : 0f).Skip(5 * Cols).Take(5 * Cols).ToList();
        var garment = Garment((_, _) => 0f, floating);
        var pair = Pair("_top", source, target);
        Assert.Equal(Hash(Today(() => PlanIt(garment, [pair], "_top"))), Hash(PlanIt(garment, [pair], "_top")));
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-6")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-16")]
    public void A_two_slot_dress_with_proud_legs_gets_both_skins()
    {
        // The chest plate above y 1.0 and a legs plate below it; one skin mesh over both, its legs part 20 mm proud.
        var chest = Body();
        var legsPos = Grid((_, _) => 0f).Select(p => p with { Y = p.Y - (Rows - 1) * Step - Step }).ToList();
        var legs = SyntheticModel.BuildSurface([], Mesh(Skin, legsPos, GridTris(Cols, Rows)));
        var dressPos = legsPos.Select((p, k) => Bust(k % Cols, k / Cols) ? p with { Z = 0.02f } : p)
                              .Concat(Grid((_, _) => 0f)).ToList();
        var dress = SyntheticModel.BuildSurface([], Mesh(Skin, dressPos, GridTris(Cols, 2 * Rows)),
            Mesh(Cloth, dressPos.Select(p => p with { Z = p.Z + 0.003f }).ToList(), GridTris(Cols, 2 * Rows)));
        var top = Pair("_top", chest, chest);
        var dwn = Pair("_dwn", legs, legs);
        var plan = PlanIt(dress, [top, dwn], "_top");
        var swap = Assert.NotNull(plan.Report.Swap);
        Assert.Equal(0, swap.Posed);
        Assert.Equal(SkinTriangles(dress, 0), swap.Removed);
        Assert.Equal(0, plan.Report.Folded);
        var parts = ModelPartReader.Read(dress)!;
        Assert.True(SkinSwapCoverage.AllVerticesCovered(parts, plan, [top.Target, dwn.Target], new HashSet<int> { 0 },
                                                        out _, out float worst), $"worst {worst * 1000f:0.0} mm");
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-2")]
    [Trait("Plan", "AC-skin-swap-feet-only-7")]
    public void Cloth_welded_to_a_mesh_laid_whole_follows_it_onto_the_new_skin()
    {
        // A cup of cloth over the proud bust, its rim welded to the skin all round the bust's edge (the same points), its
        // middle 3 mm over the bust. The solve parts the rim from the swapped skin and the cloth follows the laid skin in.
        var body = Body();
        var skinPos = Grid(Proud(0.02f));
        var cup = new List<Vector3>();
        for (int j = 5; j <= 14; j++)
            for (int i = 4; i <= 11; i++)
            {
                bool rim = i is 4 or 11 || j is 5 or 14;
                var p = skinPos[j * Cols + i];
                cup.Add(rim ? p : p with { Z = p.Z + 0.003f });
            }
        var garment = SyntheticModel.BuildSurface([], Mesh(Skin, skinPos, GridTris(Cols, Rows)), Mesh(Cloth, cup, GridTris(8, 10)));
        var pair = Pair("_top", body, body);
        var plan = PlanIt(garment, [pair], "_top");
        AssertSwappedAndCovered(garment, plan, pair.Target);
        float rimGap = StarlightTunicSkinSwapLocalTests.RimGap(ModelPartReader.Read(garment)!, plan, new HashSet<int> { 0 },
                                                               out int rimPoints);
        Assert.True(rimPoints > 0);
        Assert.True(rimGap <= 0.003f, $"the cloth once welded to the skin ends {rimGap * 1000f:0.0} mm off the new skin");
        Assert.Equal(0, plan.Report.Folded);
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-7")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-1")]
    public void Cloth_tucked_under_a_sunk_mesh_laid_whole_stays_under_the_new_skin()
    {
        // The bust sunk 20 mm into the body, a lining tucked 2 mm under it: the skin is laid 20 mm out onto the body, and
        // the lining is let out with it, never put outside the new skin where it would show.
        var body = Body();
        var skinPos = Grid(Proud(-0.02f));
        var lining = new List<Vector3>();
        for (int j = 6; j <= 13; j++)
            for (int i = 5; i <= 10; i++) lining.Add(skinPos[j * Cols + i] with { Z = -0.022f });
        var garment = SyntheticModel.BuildSurface([], Mesh(Skin, skinPos, GridTris(Cols, Rows)), Mesh(Cloth, lining, GridTris(6, 8)));
        var pair = Pair("_top", body, body);
        var plan = PlanIt(garment, [pair], "_top");
        AssertSwappedAndCovered(garment, plan, pair.Target);
        var parts = ModelPartReader.Read(garment)!;
        int first = parts.MeshSpans.First(s => s.Mesh == 1).BaseVertex;
        for (int v = first; v < first + lining.Count; v++)
            Assert.True(SkinSwapCoverage.Final(parts, plan, v).Z < 0f, $"lining point {v - first} came out over the new skin");
    }

    [Theory]
    [InlineData(168, true)]
    [InlineData(169, false)]
    [Trait("Plan", "EDGE-skin-swap-feet-only-9")]
    public void The_anchor_holds_at_exactly_half(int proudPoints, bool admitted)
    {
        // 336 points, the first proudPoints of them 20 mm proud: on by the old rule at 168 (50%, >=) admits, at 167 not.
        var body = Body();
        var garment = Garment((i, j) => j * Cols + i < proudPoints ? 0.02f : 0f);
        var pair = Pair("_top", body, body);
        var swapped = BodyRetarget.SwappedSkinMeshes(ModelPartReader.Read(garment)!, [pair], feetRule: false);
        Assert.Equal(admitted, swapped.Contains(0));
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-7")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-11")]
    public void With_no_parted_set_the_rebuild_stays_strict()
    {
        // The rebuild judging on its own (no set from the solve): today's rule, the proud mesh kept.
        var body = Body();
        BodyRetarget.Rebuild(Garment(Proud(0.02f)), [Pair("_top", body, body)], true, null, out var report, cutHidden: false);
        Assert.Equal(0, report.Removed);
        Assert.Equal(1, report.Posed);
    }

    // ── the confirmation ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-7")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-27")]
    public void Nothing_admitted_by_the_loose_rule_skips_the_confirmation()
    {
        var body = Body();
        var pair = Pair("_top", body, body);
        var flat = ModelPartReader.Read(Garment((_, _) => 0f))!;
        Assert.Equal(0, BodyRetarget.Solve(flat, [pair], "_top", replaceSkin: true).WholeRounds);
        var proud = ModelPartReader.Read(Garment(Proud(0.02f)))!;
        var solved = BodyRetarget.Solve(proud, [pair], "_top", replaceSkin: true);
        Assert.Equal(1, solved.WholeRounds);
        Assert.Contains(0, solved.SwapSet!);
    }

    /// <summary>The body with no skin over the quads whose lower-left corner <paramref name="hole"/> picks: a new body
    /// with nothing to snap a landing onto there. (A gap in the correspondence itself cannot refuse: the source body fills
    /// its field's holes from around them — see SourceBody.Whole.)</summary>
    private static byte[] HoledBody(Func<int, int, bool> hole)
    {
        var tris = new List<int>();
        for (int j = 0; j + 1 < Rows; j++)
            for (int i = 0; i + 1 < Cols; i++)
            {
                if (hole(i, j)) continue;
                int a = j * Cols + i, b = a + 1, d = a + Cols, e = d + 1;
                tris.AddRange([a, b, e, a, e, d]);
            }
        return SyntheticModel.BuildSurface([], Mesh(Skin, Grid((_, _) => 0f), tris.ToArray()));
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-10")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-18")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-19")]
    public void A_proud_mesh_with_no_new_skin_to_snap_onto_is_refused()
    {
        var garment = Garment(Proud(0.02f));
        var pair = Pair("_top", Body(), Body(), HoledBody((i, j) => i is >= 6 and <= 8 && j is >= 8 and <= 10));
        var log = new List<string>();
        var plan = PlanIt(garment, [pair], "_top", log: log);
        Assert.Equal(1, plan.Report.LooseRefused);
        Assert.Equal(0, plan.Report.WholeUnlanded);
        Assert.Contains(log, l => l.Contains("left to today's rule", StringComparison.Ordinal) && l.EndsWith("NoSnap", StringComparison.Ordinal));
        Assert.Equal(Hash(Today(() => PlanIt(garment, [pair], "_top"))), Hash(plan));
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-10")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-19")]
    public void A_proud_mesh_landing_on_a_shape_only_pair_is_refused()
    {
        // A body read for its shape only lies 5 mm under the bust, nearer than the chest 20 mm under it: the bust lands
        // there, on skin the rebuild does not swap in.
        var garment = Garment(Proud(0.02f));
        var chest = Pair("_top", Body(), Body());
        var under = Grid((_, _) => 0.015f).Where((_, k) => Bust(k % Cols, k / Cols)).ToList();
        var plate = SyntheticModel.BuildSurface([], Mesh(Skin, under, GridTris(8, 10)));
        var shape = Pair("_glv", plate, plate) with { ShapeOnly = true };
        var log = new List<string>();
        var plan = PlanIt(garment, [chest, shape], "_top", log: log);
        Assert.Equal(1, plan.Report.LooseRefused);
        Assert.Contains(log, l => l.EndsWith("NotSwappingSlot", StringComparison.Ordinal));
        Assert.Equal(Hash(Today(() => PlanIt(garment, [chest, shape], "_top"))), Hash(plan));
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-7")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-23")]
    public void A_refusal_reaches_a_fixed_point_and_keeps_the_other_loose_mesh()
    {
        // Two proud skin meshes welded along row 10: A (rows 0..10) over a hole in the new skin, refused; B (rows 10..20)
        // laid whole and swapped, its row along the seam with A no longer laid whole once A is today's.
        var a = Grid(Proud(0.02f)).Take(11 * Cols).ToList();
        var b = Grid(Proud(0.02f)).Skip(10 * Cols).ToList();
        var garment = SyntheticModel.BuildSurface([], Mesh(Skin, a, GridTris(Cols, 11)), Mesh(Skin, b, GridTris(Cols, 11)),
            Mesh(Cloth, Grid((i, j) => Proud(0.02f)(i, j) + 0.003f), GridTris(Cols, Rows)));
        var pair = Pair("_top", Body(), Body(), HoledBody((i, j) => i is >= 6 and <= 8 && j is >= 5 and <= 7));
        var solved = BodyRetarget.Solve(ModelPartReader.Read(garment)!, [pair], "_top", replaceSkin: true);
        Assert.Equal(1, solved.LooseRefused);
        Assert.Equal(0, solved.WholeUnlanded);
        Assert.True(solved.WholeRounds >= 2);
        Assert.DoesNotContain(0, solved.SwapSet!);
        Assert.Contains(1, solved.SwapSet!);
        Assert.All(solved.Refusals!, r => Assert.Equal(0, r.Mesh));
        Assert.Equal("NoSnap", solved.Refusals![0].Reason);
    }


    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-9")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-17")]
    public void A_kept_mesh_welded_to_a_loose_mesh_is_untouched()
    {
        // The loose mesh's proud block reaches its top row; a kept skin mesh carries on from that row past the plate's top
        // edge, 20 mm off, sharing the seam.
        var body = Body();
        Func<int, int, float> z = (i, j) => Bust(i, j) || (j >= 15 && i is >= 4 and <= 11) ? 0.02f : 0f;
        var past = new List<Vector3>();
        for (int k = 0; k < 3; k++)
            for (int i = 0; i < Cols; i++) past.Add(new Vector3(X(i), Y(Rows - 1) + k * 0.012f, z(i, Rows - 1)));
        var garment = Garment(z, past);
        var pair = Pair("_top", body, body);
        var plan = PlanIt(garment, [pair], "_top");
        var today = Today(() => PlanIt(garment, [pair], "_top"));
        Assert.Equal(1, plan.Report.Swap!.Value.Kept);
        Assert.Equal(SkinTriangles(garment, 0), plan.Report.Swap!.Value.Removed);   // the loose neighbour really went
        Assert.Equal(0, plan.Report.LooseRefused);
        var parts = ModelPartReader.Read(garment)!;
        foreach (int v in SkinSwapCoverage.VerticesOf(parts, new HashSet<int> { 1 }))
            Assert.Equal(SkinSwapCoverage.Final(parts, today, v), SkinSwapCoverage.Final(parts, plan, v));
        Assert.True(plan.Report.Folded <= today.Report.Folded);
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-8")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-6")]
    public void The_reshaped_glove_and_the_hand_gate_keep_today_s_rule()
    {
        var body = Body();
        var garment = Garment(Proud(0.02f));
        var pair = Pair("_top", body, body);
        Assert.Equal(Hash(Today(() => PlanIt(garment, [pair], "_top", reshape: true))),
                     Hash(PlanIt(garment, [pair], "_top", reshape: true)));
        var parts = ModelPartReader.Read(garment)!;
        Assert.Empty(BodyRetarget.SwappedSkinMeshes(parts, [pair], feetRule: true));
        Assert.Contains(0, BodyRetarget.SwappedSkinMeshes(parts, [pair], feetRule: false));
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-7")]
    [Trait("Plan", "AC-skin-swap-feet-only-10")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-6")]
    public void A_kept_end_glove_s_proud_arm_mesh_is_laid_whole_or_refused_as_today()
    {
        // The KeepEnds route: a glove (_glv) whose arm is refitted on the chest's body (swapSlot _top) and whose hand goes in
        // for its shape only. There the solve's set is final for the rebuild, so a refused mesh must leave it too.
        var body = Body();
        var hand = Body(scale: 0.2f);
        var garment = Garment(Proud(0.02f));
        var top = Pair("_top", body, body);
        var glv = Pair("_glv", hand, hand) with { ShapeOnly = true };
        var plan = PlanIt(garment, [top, glv], "_glv", swapSlot: "_top");
        AssertSwappedAndCovered(garment, plan, top.Target);
        Assert.Equal(0, plan.Report.Folded);

        var holed = Pair("_top", body, body, HoledBody((i, j) => i is >= 6 and <= 8 && j is >= 8 and <= 10));
        var refused = PlanIt(garment, [holed, glv], "_glv", swapSlot: "_top");
        Assert.Equal(1, refused.Report.LooseRefused);
        Assert.Equal(Hash(Today(() => PlanIt(garment, [holed, glv], "_glv", swapSlot: "_top"))), Hash(refused));
    }

    [Fact]
    [Trait("Plan", "EDGE-skin-swap-feet-only-22")]
    public void A_held_part_inside_a_loose_swapped_mesh_is_swapped_with_it()
    {
        // Pinned as it is: the held points are never laid, and the mesh still goes.
        var body = Body();
        var garment = Garment(Proud(0.02f));
        var pair = Pair("_top", body, body);
        var held = new HashSet<int> { 9 * Cols + 7, 9 * Cols + 8 };
        var plan = PlanIt(garment, [pair], "_top", held: held);
        Assert.Equal(SkinTriangles(garment, 0), plan.Report.Swap!.Value.Removed);
        var parts = ModelPartReader.Read(garment)!;
        Assert.All(held, v => Assert.Equal(0.02f, SkinSwapCoverage.Final(parts, plan, v).Z, 4));
    }

    [Fact]
    [Trait("Plan", "EDGE-skin-swap-feet-only-15")]
    public void A_garment_with_no_slot_uses_the_non_feet_rule()
    {
        Assert.False(BodyRetarget.FeetRule(null, []));
        var body = Body();
        var pair = Pair("_top", body, body);
        Assert.False(BodyRetarget.FeetRule(null, [pair]));
        Assert.True(BodyRetarget.FeetRule(null, [pair, Pair("_sho", body, body)]));
        Assert.False(BodyRetarget.FeetRule(null, [pair, Pair("_sho", body, body) with { TargetModel = null }]));
    }

    // ── over the body, and the sides ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-skin-swap-feet-only-26")]
    public void Points_over_inner_edges_and_corners_of_coarse_skin_are_over_the_body()
    {
        // A coarse plate, 40 mm facets: a point 40 mm over an inner corner or inner edge lands on it, not inside a
        // triangle, and is still over the body; past the plate's rim it is not.
        var pos = new List<Vector3>();
        for (int j = 0; j < 6; j++)
            for (int i = 0; i < 6; i++) pos.Add(new Vector3(i * 0.04f, 1f + j * 0.04f, 0f));
        var coarse = ModelPartReader.Read(SyntheticModel.BuildSurface([], Mesh(Skin, pos, GridTris(6, 6))))!;
        var surface = new BodySurface(coarse, BodySurface.CellFor(0.04f));
        var edges = BodyRetarget.SkinEdges.Of(coarse);
        var corner = new Vector3(0.08f, 1.08f, 0.04f);
        var edge = new Vector3(0.10f, 1.08f, 0.04f);
        var pastRim = new Vector3(-0.02f, 1.08f, 0.04f);
        foreach (var p in new[] { corner, edge })
        {
            Assert.True(surface.Nearest(p, 0.1f, out var hit));
            Assert.True(hit.U < 0.01f || hit.V < 0.01f || hit.W < 0.01f, "the point should land on an edge or corner");
            Assert.True(BodyRetarget.OverBodyLanding(edges, hit));
            Assert.True(BodyRetarget.StandsOverBeyondReach(surface, edges, p));
        }
        Assert.True(surface.Nearest(pastRim, 0.1f, out var rim));
        Assert.False(BodyRetarget.OverBodyLanding(edges, rim));
    }

    [Fact]
    [Trait("Plan", "AC-skin-swap-feet-only-1")]
    [Trait("Plan", "EDGE-skin-swap-feet-only-21")]
    public void A_proud_shell_over_a_coarse_cylinder_counts_on_the_body()
    {
        // Radius 0.1 m in 16 facets (39 mm across), a shell 20 mm out over facet middles, edges and corners.
        const int around = 16, rows = 5;
        var pos = new List<Vector3>();
        var nrm = new List<Vector3>();
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < around; i++)
            {
                float a = i * MathF.Tau / around;
                pos.Add(new Vector3(0.1f * MathF.Cos(a), 1f + j * 0.04f, 0.1f * MathF.Sin(a)));
                nrm.Add(new Vector3(MathF.Cos(a), 0f, MathF.Sin(a)));
            }
        var tris = new List<int>();
        for (int j = 0; j + 1 < rows; j++)
            for (int i = 0; i < around; i++)
            {
                int a = j * around + i, b = j * around + (i + 1) % around, d = a + around, e = b + around;
                tris.AddRange([a, e, b, a, d, e]);
            }
        var mesh = new SyntheticModel.SurfaceMesh(Skin, pos.ToArray(), nrm.ToArray(), pos.Select(_ => Vector2.Zero).ToArray(),
                                                  new (string, float)[]?[pos.Count], [(0u, tris.ToArray())]);
        var cylinder = ModelPartReader.Read(SyntheticModel.BuildSurface([], mesh))!;
        var surface = new BodySurface(cylinder, BodySurface.CellFor(0.04f));
        for (int k = 0; k < 4 * around; k++)
        {
            float a = k * MathF.Tau / (4 * around);
            var p = new Vector3(0.12f * MathF.Cos(a), 1.06f, 0.12f * MathF.Sin(a));
            Assert.True(BodyRetarget.OnBodyLoose(surface, p), $"angle {a:0.000}");
        }
    }


    [Fact]
    [Trait("Plan", "EDGE-skin-swap-feet-only-20")]
    public void Landing_keeps_to_the_points_own_side_of_the_body()
    {
        // Two facing plates 30 mm apart, the one at z 0 rigged left, the one at z 30 mm rigged right. A point 18 mm off the
        // left plate is nearer the right one: side 0 lands it there, its own (left) side on the left plate. Past the right
        // plate, 35 mm off its own, it does not land on its own side at all, though it would across — the case
        // ConfirmWholeLay reports as OwnSideOutOfReach.
        var pos = new List<Vector3>();
        var weights = new List<(string, float)[]?>();
        foreach (var (z, bone) in new[] { (0f, "j_asi_a_l"), (0.03f, "j_asi_a_r") })
            for (int j = 0; j < 6; j++)
                for (int i = 0; i < 6; i++)
                {
                    pos.Add(new Vector3(i * 0.02f, 1f + j * 0.02f, z));
                    weights.Add([(bone, 1f)]);
                }
        var tris = GridTris(6, 6).Concat(GridTris(6, 6, 36)).ToArray();
        var nrm = pos.Select(p => p.Z == 0f ? Vector3.UnitZ : -Vector3.UnitZ).ToArray();
        var both = SyntheticModel.BuildSurface([], new SyntheticModel.SurfaceMesh(Skin, pos.ToArray(), nrm,
            pos.Select(_ => Vector2.Zero).ToArray(), weights.ToArray(), [(0u, tris)]));
        var pair = Pair("_dwn", both, both) with { SourceModel = both };
        var source = BodyRetarget.SourceBody.Build([pair]);
        int leftSide = BodyRetarget.BodySides(ModelSkinReader.Read(both, null, null)!)[0];
        Assert.NotEqual(0, leftSide);

        var p = new Vector3(0.05f, 1.05f, 0.018f);
        Assert.True(source.TryLand(p, BodyRetarget.SwapOverReach, out var any, out _, out _, side: 0));
        Assert.Equal(0.03f, any.Z, 3);
        Assert.True(source.TryLand(p, BodyRetarget.SwapOverReach, out var own, out _, out _, side: leftSide));
        Assert.Equal(0f, own.Z, 3);

        var past = new Vector3(0.05f, 1.05f, 0.035f);
        Assert.True(source.TryLand(past, BodyRetarget.SwapOverReach, out _, out _, out _, side: 0));
        Assert.False(source.TryLand(past, BodyRetarget.SwapOverReach, out _, out _, out _, side: leftSide));
    }
}
