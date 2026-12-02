using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using static Proteus.Tests.RefitNippleSmoothPinTests;
using static Proteus.Tests.SyntheticChest;

namespace Proteus.Tests;

/// <summary>
/// Cloth the transfer snapped onto a body vertex — a skin COPY, as Laurel's tights are of the Neolithe legs — keeps its
/// source body's tessellation, and lands on a body tessellated otherwise only at its own vertices. The new skin then
/// bulges through between them. Here the source is the synthetic chest on a coarse grid (10 mm cells) and the target the
/// same shape on the fine one (5 mm): every fine vertex between two coarse ones stands up to ~0.7 mm proud of the coarse
/// cloth's flat faces near the lobes' peaks. The fine grid holds every coarse vertex, so the transfer's field is ~zero
/// and only the push decides the answer.
/// </summary>
public class SnapPushTests(ITestOutputHelper output)
{
    private static readonly BodyRetarget.Tuning Before = new(NoSnapPush: true);

    /// <summary>The cloth panel 0.05 mm off its skin: inside the snap's reach, so every cloth vertex snaps.</summary>
    private const float Copy = 0.00005f;

    private sealed record Run(byte[] Model, BodyRetarget.Report Report, int Folded, int Outside);

    private static Run Refit(byte[] garmentBytes, BodyRetarget.SlotPair pair, BodyRetarget.Tuning tuning, bool clearBody = false,
                             bool replaceSkin = true)
    {
        var garment = ModelPartReader.Read(garmentBytes)!;
        var sets = BodyRetarget.Sets.From(garment, new HashSet<int>(),
                                          BodyRetarget.PartedSkinMeshes(garment, [pair], "_top", replaceSkin, null));
        SecondSkinWriter.Vec3[]? final = null;
        var plan = BodyRetarget.WithTuning(tuning, () => BodyRetarget.Plan(
            garment, garmentBytes, [pair], "_top", held: new HashSet<int>(), replaceSkin: replaceSkin, acrossBodies: true,
            clearBody: clearBody, cutHidden: false, trace: (s, d) => { if (s == "layer-order") final = d; }));
        Assert.NotNull(final);
        var (_, outside) = SkinThroughCloth.Find(ModelPartReader.Read(plan.Model)!);
        return new Run(plan.Model, plan.Report, BodyRetarget.FoldedTriangles(sets, final!), outside.Count);
    }

    private static (byte[] Garment, BodyRetarget.SlotPair Pair) CoarseToFine(float off = Copy)
    {
        var source = Body(0f, 0f, step: 2);
        var target = Body(0f, 0f, step: 1);
        return (Garment(0f, 0f, BothCups, off: off, step: 2), Pair(source, target, atlas: true));
    }

    [Fact]
    [Trait("Plan", "AC-snap-push-1")]
    [Trait("Plan", "AC-laid-on-snapped-1")]
    [Trait("Plan", "EDGE-laid-on-snapped-1")]
    [Trait("Speed", "Slow")]
    public void Skin_copy_cloth_onto_a_finer_body_has_no_skin_through_it()
    {
        var (garment, pair) = CoarseToFine();

        var before = Refit(garment, pair, Before);
        var now = Refit(garment, pair, new BodyRetarget.Tuning());
        output.WriteLine($"skin through the cloth {before.Outside} -> {now.Outside}; folded {before.Folded} -> {now.Folded}; "
                       + $"snapped {before.Report.Snapped} -> {now.Report.Snapped}");

        Assert.True(before.Outside > 0, "the fixture must show the bulge the rule is for");
        Assert.Equal(0, now.Outside);
        Assert.Equal(0, now.Folded);
    }

    [Fact]
    [Trait("Plan", "AC-snap-push-1")]
    [Trait("Plan", "EDGE-laid-on-snapped-1")]
    [Trait("Speed", "Slow")]
    public void The_snap_itself_is_untouched()
    {
        var (garment, pair) = CoarseToFine();

        Assert.Equal(Refit(garment, pair, Before).Report.Snapped, Refit(garment, pair, new BodyRetarget.Tuning()).Report.Snapped);
    }

    [Fact]
    [Trait("Plan", "AC-snap-push-2")]
    [Trait("Plan", "EDGE-snap-push-1")]
    [Trait("Speed", "Slow")]
    [Trait("Suite", "Diagnostic")]
    public void Between_sizes_of_one_body_the_model_is_byte_identical()
    {
        // Prouder nipples on the target: the nipple smoothing runs and wraps the identity correspondence, which the gate
        // must still see through.
        var pair = Pair(Body(0f, 0f), Body(Nipple, Nipple));
        var garment = Garment(0f, 0f, BothCups, off: Copy);

        var before = Refit(garment, pair, Before);
        var now = Refit(garment, pair, new BodyRetarget.Tuning());

        Assert.True(now.Report.Smoothed > 0, "the fixture must wrap the correspondence");
        Assert.Equal(before.Model, now.Model);
        Assert.Equal(before.Report.Pushed, now.Report.Pushed);
    }

    [Fact]
    [Trait("Plan", "EDGE-snap-push-2")]
    public void Only_a_swapped_pair_of_another_tessellation_lets_snapped_cloth_be_pushed()
    {
        var coarse = Body(0f, 0f, step: 2);
        var fine = Body(0f, 0f);
        var identity = Pair(fine, Body(Nipple, Nipple));
        var atlas = Pair(coarse, fine, atlas: true);
        var smoothed = identity with
        {
            Correspondence = new SmoothedCorrespondence(identity.Correspondence, identity.Target,
                                                        new System.Numerics.Vector3[identity.Target.Positions.Length / 3]),
        };

        Assert.False(BodyRetarget.SnappedLandsElsewhere([identity], replaceSkin: true));
        Assert.False(BodyRetarget.SnappedLandsElsewhere([smoothed], replaceSkin: true));
        Assert.True(BodyRetarget.SnappedLandsElsewhere([atlas], replaceSkin: true));
        Assert.True(BodyRetarget.SnappedLandsElsewhere([identity, atlas with { Slot = "_dwn" }], replaceSkin: true));
        // Nothing swapped: the skin under the cloth is the garment's own, moved by the same field — no bulge.
        Assert.False(BodyRetarget.SnappedLandsElsewhere([atlas], replaceSkin: false));
        Assert.False(BodyRetarget.SnappedLandsElsewhere([atlas with { TargetModel = null }], replaceSkin: true));
        Assert.False(BodyRetarget.SnappedLandsElsewhere([atlas with { ShapeOnly = true }], replaceSkin: true));
    }

    [Fact]
    [Trait("Plan", "EDGE-snap-push-3")]
    [Trait("Speed", "Slow")]
    public void Clearing_the_body_leaves_snapped_cloth_as_before()
    {
        var (garment, pair) = CoarseToFine();

        Assert.Equal(Refit(garment, pair, Before, clearBody: true).Model,
                     Refit(garment, pair, new BodyRetarget.Tuning(), clearBody: true).Model);
    }

    [Fact]
    [Trait("Plan", "EDGE-snap-push-4")]
    [Trait("Speed", "Slow")]
    public void Snapped_cloth_the_author_tucked_under_the_skin_stays_and_pins_nothing()
    {
        // One panel: its left half a hair INSIDE its own skin (still snapping), its right half 0.3 mm off it — not
        // snapped, and pushed where the finer skin bulges through, as before this rule. The tucked half moves only as
        // the transfer moves it, and does not hold the other half back where they meet.
        var source = Body(0f, 0f, step: 2);
        var target = Body(0f, 0f, step: 1);
        var tucked = Garment(0f, 0f, BothCups, step: 2, offAt: x => x < 0f ? -Copy : 0.0003f);
        var pair = Pair(source, target, atlas: true);

        var before = Refit(tucked, pair, Before);
        var now = Refit(tucked, pair, new BodyRetarget.Tuning());

        Assert.True(before.Report.Pushed > 0, "the right half must need the push");
        Assert.Equal(before.Model, now.Model);
    }

    // ── laid-on-snapped: snapped skin-copy cloth is never laid on (builds 1525-1528 held it: LaidOnSnapped) ─────────

    private static readonly BodyRetarget.Tuning Held1528 = new(LaidOnSnapped: true);

    /// <summary>How far below its authored depth laid-on cloth may end (mm): the push-out targets that depth, never deeper.</summary>
    private const float SinkMostMm = 0.05f;

    /// <summary>A refit with what the held rules and the laid-on lift reported.</summary>
    private static (Run Run, int Laid, int SnappedTucked, int LiftLaid, float WorstLiftMm, float WorstSinkMm) Traced(
        byte[] garment, BodyRetarget.SlotPair pair, BodyRetarget.Tuning tuning)
    {
        int laid = 0, snappedTucked = 0, liftLaid = 0;
        float worst = 0f, sink = 0f;
        BodyRetarget.HeldTrace.Value = r => { laid += r.LaidOnNodes; snappedTucked += r.SnappedTucked; };
        BodyRetarget.LaidOnLiftTrace.Value = l =>
        {
            liftLaid += l.LaidOn;
            worst = MathF.Max(worst, l.WorstAboveAuthored);
            sink = MathF.Max(sink, l.WorstBelowAuthored);
        };
        try { return (Refit(garment, pair, tuning), laid, snappedTucked, liftLaid, worst, sink); }
        finally
        {
            BodyRetarget.HeldTrace.Value = null;
            BodyRetarget.LaidOnLiftTrace.Value = null;
        }
    }

    [Fact]
    [Trait("Plan", "AC-laid-on-snapped-1")]
    [Trait("Plan", "EDGE-laid-on-snapped-4")]
    [Trait("Speed", "Slow")]
    public void The_knob_brings_back_the_hold_on_snapped_cloth()
    {
        // EDGE-snap-push-4's panel: with LaidOnSnapped the tucked half is laid on again (323 nodes at 1528) and the output
        // leaves NoSnapPush's; by default none is, though as many snapped nodes met the test. The trace hooks never
        // change what is written.
        var tucked = Garment(0f, 0f, BothCups, step: 2, offAt: x => x < 0f ? -Copy : 0.0003f);
        var pair = Pair(Body(0f, 0f, step: 2), Body(0f, 0f, step: 1), atlas: true);

        var held = Traced(tucked, pair, Held1528);
        var now = Traced(tucked, pair, new BodyRetarget.Tuning());
        var before = Refit(tucked, pair, Before);
        output.WriteLine($"laid on {held.Laid} -> {now.Laid}; snapped tucked {held.SnappedTucked} / {now.SnappedTucked}; " +
                         $"worst lift {held.WorstLiftMm:F3} mm at 1528");

        Assert.Equal(323, held.Laid);
        Assert.True(held.SnappedTucked > 0);
        Assert.NotEqual(before.Model, held.Run.Model);
        Assert.Equal(0, now.Laid);
        Assert.Equal(held.SnappedTucked, now.SnappedTucked);
        Assert.Equal(Refit(tucked, pair, new BodyRetarget.Tuning()).Model, now.Run.Model);   // hooks unset: same bytes
    }

    [Fact]
    [Trait("Plan", "EDGE-laid-on-snapped-2")]
    [Trait("Speed", "Slow")]
    public void Same_mesh_sizes_are_untouched_by_the_snapped_exclusion()
    {
        // The same mesh on both sides (the identity correspondence): snap-push stays off, snapped cloth never reaches the
        // push-out (no snapped node meets the laid-on test), and the knob cannot matter.
        var tucked = Garment(0f, 0f, BothCups, step: 2, offAt: _ => -Copy);
        var pair = Pair(Body(0f, 0f, step: 2), Body(0f, 0f, step: 2));
        Assert.False(BodyRetarget.SnappedLandsElsewhere([pair], replaceSkin: true));

        var held = Traced(tucked, pair, Held1528);
        var now = Traced(tucked, pair, new BodyRetarget.Tuning());
        Assert.Equal(0, held.SnappedTucked);
        Assert.Equal(0, now.SnappedTucked);
        Assert.Equal(held.Run.Model, now.Run.Model);
    }

    [Fact]
    [Trait("Plan", "AC-laid-on-snapped-3")]
    [Trait("Plan", "EDGE-laid-on-snapped-3")]
    [Trait("Speed", "Slow")]
    public void Unsnapped_laid_on_cloth_beside_snapped_cloth_is_still_held()
    {
        // Three bands: the left cup a skin copy a hair inside (snaps), the right cup's inner half 0.5 mm inside (past the
        // snap's reach: laid on), its outer half 0.3 mm off (pushed). Only the snapped band leaves the hold.
        var garment = Garment(0f, 0f, BothCups, step: 2, offAt: x => x < 0f ? -Copy : x < Centre ? -0.0005f : 0.0003f);
        var pair = Pair(Body(0f, 0f, step: 2), Body(0f, 0f, step: 1), atlas: true);

        var held = Traced(garment, pair, Held1528);
        var now = Traced(garment, pair, new BodyRetarget.Tuning());
        output.WriteLine($"laid on {held.Laid} -> {now.Laid}; snapped tucked {now.SnappedTucked}");

        Assert.True(now.Laid > 0, "the 0.5 mm band must still be laid on");
        Assert.True(now.SnappedTucked > 0, "the copy band must snap and meet the laid-on test");
        // Exactly the snapped nodes leave the hold: none of the 0.5 mm band goes with them.
        Assert.Equal(held.Laid - now.SnappedTucked, now.Laid);
        Assert.True(now.WorstSinkMm <= SinkMostMm, $"laid-on cloth {now.WorstSinkMm:F3} mm below its authored depth");
    }

    /// <summary>The worst lift above its authored depth unsnapped laid-on cloth beside a push takes on the synthetic
    /// chest, mm (Phase 0, laid-on-snapped): the known overshoot past the hold's 1 mm bar (EDGE-slay-ride-bust-clip-40),
    /// filed as #189; it must not grow. Measured 2.734 mm at build 1530, rounded up to 0.1 mm.</summary>
    private const float UnsnappedLiftCeilingMm = 2.8f;

    [Fact]
    [Trait("Plan", "AC-laid-on-snapped-6")]
    [Trait("Plan", "EDGE-laid-on-snapped-7")]
    [Trait("Speed", "Slow")]
    public void Unsnapped_laid_on_cloth_beside_a_push_keeps_its_measured_lift()
    {
        // Characterisation of the overshoot the exclusion does not touch: the face settle lifts faces mixing laid-on and
        // pushed corners, and its smoothing can leave laid-on corners above their authored depth. Measured here, never
        // to grow.
        var garment = Garment(0f, 0f, BothCups, step: 2, offAt: x => x < 0f ? -0.0005f : 0.0003f);
        var pair = Pair(Body(0f, 0f, step: 2), Body(0f, 0f, step: 1), atlas: true);

        var now = Traced(garment, pair, new BodyRetarget.Tuning());
        output.WriteLine($"laid on {now.LiftLaid}; worst lift {now.WorstLiftMm:F3} mm, sink {now.WorstSinkMm:F3} mm; " +
                         $"snapped tucked {now.SnappedTucked}");

        Assert.True(now.LiftLaid > 0);
        Assert.Equal(0, now.SnappedTucked);
        Assert.True(now.WorstSinkMm <= SinkMostMm, $"laid-on cloth {now.WorstSinkMm:F3} mm below its authored depth");
        Assert.True(now.WorstLiftMm <= UnsnappedLiftCeilingMm, $"worst lift {now.WorstLiftMm:F3} mm");
    }

    [Fact]
    [Trait("Plan", "AC-laid-on-snapped-3")]
    [Trait("Plan", "EDGE-laid-on-snapped-12")]
    [Trait("Speed", "Slow")]
    public void An_interleaved_skin_copy_holds_its_unsnapped_half()
    {
        // A skin copy denser than the skin it copies: the garment on the fine grid a hair inside the shape, the source
        // body coarse. Every other cloth node coincides with a source vertex and snaps; the ones between do not. The
        // half-held patch must fold no more and let no more skin through than builds 1525-1528 did.
        var garment = Garment(0f, 0f, BothCups, step: 1, offAt: _ => -Copy);
        var pair = Pair(Body(0f, 0f, step: 2), Body(0f, 0f, step: 1), atlas: true);

        var held = Traced(garment, pair, Held1528);
        var now = Traced(garment, pair, new BodyRetarget.Tuning());
        var heldOff = Refit(garment, pair, GenitalSwitchesTests.HeldOff(new BodyRetarget.Tuning()));
        output.WriteLine($"laid on {held.Laid} -> {now.Laid}; snapped tucked {now.SnappedTucked}; folded {held.Run.Folded} -> " +
                         $"{now.Run.Folded}; skin through {held.Run.Outside} -> {now.Run.Outside} (held rules off {heldOff.Outside}); " +
                         $"worst lift {now.WorstLiftMm:F3} mm, sink {now.WorstSinkMm:F3} mm");

        Assert.True(now.SnappedTucked > 0, "the coinciding nodes must snap");
        Assert.True(now.Laid > 0, "the nodes between must still be laid on");
        Assert.Equal(held.Laid - now.SnappedTucked, now.Laid);
        Assert.True(now.WorstSinkMm <= SinkMostMm, $"laid-on cloth {now.WorstSinkMm:F3} mm below its authored depth");
        Assert.True(now.Run.Folded <= held.Run.Folded, $"folded {held.Run.Folded} -> {now.Run.Folded}");
        Assert.True(now.Run.Outside <= held.Run.Outside, $"skin through {held.Run.Outside} -> {now.Run.Outside}");
        Assert.True(now.Run.Outside <= heldOff.Outside, $"skin through {now.Run.Outside} against {heldOff.Outside} held rules off");
    }

    [Fact]
    [Trait("Plan", "EDGE-snap-push-8")]
    public void The_experiments_knob_name_is_gone()
    {
        var names = typeof(BodyRetarget.Tuning).GetProperties().Select(p => p.Name).ToList();

        Assert.Contains("NoSnapPush", names);
        Assert.DoesNotContain("SnapFaces", names);
    }
}
