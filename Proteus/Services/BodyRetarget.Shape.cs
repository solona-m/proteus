using System;
using System.Collections.Generic;
using System.Numerics;
using Vec3 = Proteus.Services.SecondSkinWriter.Vec3;

namespace Proteus.Services;

internal static partial class BodyRetarget
{
    /// <summary>
    /// Knobs a diagnostic can turn to compare refits, each defaulting to what a refit really uses.
    /// </summary>
    /// <param name="NoFollow">Switch <see cref="FollowLaidSkin"/> off.</param>
    /// <param name="NoOwnSkinWeights">Take the weight change against the old body mod everywhere, never the
    /// garment's own skin.</param>
    /// <param name="NoGiveUp">Leave folds the relax could not clear, rather than giving up their corners' movement.</param>
    /// <param name="NoSettle">Switch <see cref="Settle"/> off: leave whatever the push-out could not clear.</param>
    /// <param name="NoFaceSettle">Settle vertices only, leaving skin the push gave up on through a face's middle.</param>
    /// <param name="NoLayerGuard">Let <see cref="ClearFaces"/> push one layer of cloth through another.</param>
    /// <param name="NoWeightSmooth">Leave each cloth vertex's new weights as its own lookup gave them
    /// (see <see cref="SmoothWeights"/>).</param>
    /// <param name="NoUnderbustLift">Leave cloth resting on the underside of the breast where it lands
    /// (see <see cref="UnderbustClearance"/>).</param>
    /// <param name="NoRelax">Leave the cloth's movement as uneven as the transfer left it (see <see cref="Relax"/>).</param>
    /// <param name="NoSkinHug">Let cloth lying on the body keep the garment's own bones (see
    /// <see cref="FollowBodyNearSkin"/>). Across body mods only: within one the skin hug never runs.</param>
    /// <param name="CopyTolerance">How alike cloth and its own skin must be rigged for the copy rule (see
    /// <see cref="CopyToleranceDefault"/>). Across body mods only, as <paramref name="NoSkinHug"/>.</param>
    /// <param name="NoLayerKnit">Let each sheet of cloth take its own move from the bodies, however near another sheet
    /// it lies (see <see cref="KnitLayers"/>).</param>
    /// <param name="NoLayerOrder">Leave a covered piece wherever the passes put it, in front of its cover or not (see
    /// <see cref="KeepLayerOrder"/>).</param>
    /// <param name="LegsForAll">Let cloth its author rigged to no leg bone take the legs' weights (see
    /// <see cref="LegFill"/>).</param>
    /// <param name="CrossBodyPassesWithinBody">Run the copy rule and the skin hug within one body mod too, as builds
    /// before 1221 did (see <see cref="PlanWeights"/>).</param>
    /// <param name="NoRelease">Keep every "keep shape" piece whole even where that sinks it into the new body, as
    /// builds before this rule did: still judged and reported, never let go (see <see cref="ReleaseSink"/>).</param>
    /// <param name="NoNippleSmooth">Leave the new body's nipples as its mod made them, however far they stand through
    /// the cloth (see <see cref="SmoothCoveredNipples"/>).</param>
    /// <param name="NoOutfitOrder">Leave the garment wherever the passes put it against the other piece of its outfit,
    /// in front of it or not (see <see cref="KeepOutfitOrder"/>).</param>
    /// <param name="NoWallPair">Push a thick shell's two walls each on its own when clearing the skin out of a face, as
    /// builds before 1261 did (see <see cref="FaceCheck.WallPartner"/>).</param>
    /// <param name="NoWallCover">Never take a thick shell's inner wall for the cover over a point beneath it, as builds
    /// before 1261 did (see <see cref="CoveredPoints"/>).</param>
    /// <param name="NoRimTurnGuard">Let the rim lift turn a face past a right angle from its authored way, so long as it never
    /// flips within one lift, as builds before 1261 did (see <see cref="LiftRims"/>).</param>
    /// <param name="NoSnapPush">Leave cloth the transfer snapped onto a body vertex out of the push-out and the face clear
    /// whatever body it lands on, as builds before 1266 did (see <see cref="SnappedLandsElsewhere"/>).</param>
    /// <param name="NoTuck">Leave the new body's skin ending where the author's edge was laid, as builds before 1286 did
    /// (see <see cref="TuckUnderCloth"/>).</param>
    /// <param name="NoDeepClear">Leave a game top's cloth buried deeper than <see cref="ClearDepth"/> in the new breast
    /// where it is, as builds before 1288 did (see <see cref="DeepClearDepth"/>).</param>
    /// <param name="NoOpenSkin">Tuck the new body's skin only under the cloth, never in the open inside the author's own
    /// skin, as builds before 1289 did (see <see cref="TuckSpanShare"/>).</param>
    /// <param name="NoKeepStandoff">Leave a game top's cloth as far off the new chest as the refit carried it, as builds
    /// before 1289 did (see the standoff pass).</param>
    /// <param name="NoOpenEdgeFit">Leave cloth whose nearest authored skin is an open skin edge it lies behind out of the
    /// push-out, outside the body the garment was made on or not, as builds before 1323 did (see
    /// <see cref="TargetBody.Fitted"/>).</param>
    /// <param name="NoCrotchEase">Leave cloth between the legs on the legs' weights the reading gave it, as builds before
    /// 1335 did (see <see cref="EaseCrotch"/>).</param>
    /// <param name="NoSourceWorn">Read the old body as its skin alone, its underwear over a hole in that skin left out —
    /// cloth over the game body's bra then follows the hole's rim — as builds before 1359 did (see
    /// <see cref="SmallclothesOverHoles"/>).</param>
    /// <param name="NoSeeInside">Never tuck the new body's skin in the open where only the garment's inside would show
    /// through it, as builds before 1360 did (see <see cref="TuckSeeReach"/>).</param>
    /// <param name="NoTurnFallback">Take the polar fit's answer for every kept piece, a rotation or not, as builds before
    /// 1365 did (see <see cref="TurnOf"/>).</param>
    /// <param name="NoRelaxSinkGuard">Let <see cref="Relax"/> lay a cloth face's middle onto skin that comes through it, as
    /// builds before 1374 did (see <see cref="RelaxSinkTolerance"/>).</param>
    /// <param name="NoSeamWeights">Let a seam's split vertices take their new weights each on its own, as builds before
    /// 1382 did (see <see cref="KeepSeamsTogether"/>).</param>
    /// <param name="NoCutOpenSkin">Cut a slot the garment only reaches onto wherever its laid skin misses the new body,
    /// even in the open inside the author's own skin, as builds before 1384 did (see <see cref="GrowSpannedOpenSkin"/>).</param>
    /// <param name="NoCutInside">Cut a body triangle none of whose corners the author's skin covers, even where it covers
    /// the triangle's middle in the open, as builds before 1386 did (see <see cref="OpenInside"/>).</param>
    /// <param name="CutOpenSkinUnderCloth">Measuring only: let <see cref="GrowSpannedOpenSkin"/> keep spanned skin with
    /// cloth over it too, so long as none crowds it.</param>
    /// <param name="CutOpenSkinAnyFacing">Measuring only: let <see cref="GrowSpannedOpenSkin"/> keep skin whose laid skin
    /// faces another way (see <see cref="CutOpenSkinFacing"/>).</param>
    /// <param name="NoReshapeEnds">Make a women's glove a men's with its bare hand held as the women's and its skin kept, as
    /// builds before 1413 did, never swapped for the men's arm and hand (tests only; see <c>CrossSexRefitJob</c>).</param>
    /// <param name="NoSharedSeam">Refit a garment split at the waist as if the other piece shared no seam with it, as
    /// builds before the shared seam did (see <see cref="PinSharedSeam"/>).</param>
    /// <param name="NoLayerFloor">Let the layer order's lift, faded onto a neighbour, take that point deeper into the
    /// drawn skin than it stood, as builds before 1495 did (see <see cref="KeepLayerOrder"/>).</param>
    /// <param name="NoCoarseSag">Hold every face to the 2 mm <see cref="ClearFaceDeepest"/> however coarse, as builds before
    /// 1501 did (see <see cref="ClearFaceCap(float)"/>).</param>
    /// <param name="NoPressedSkinCut">Cut the new body's skin wherever the author's laid skin is further off it than the
    /// chord rule allows, pressed in under a band or not, as builds before 1501 did (see <see cref="PressedUnder"/>).</param>
    /// <param name="NoKneeStandoff">Leave the coarse cloth behind the knees where the face settle left it, as builds
    /// before 1504 did (see <see cref="KneeFaces"/>).</param>
    /// <param name="NoGenitalSwitches">Put the new body's genitals in untagged whatever switches the garment's own carried,
    /// and try the bulge on a garment that switches its own penis, as builds before genital-switches did (see
    /// <see cref="Bulge.GenitalSwitches"/>). A fault in the switch path is not this: the bulge was already left out for such a
    /// garment, so the fallback is the new body's penis without switches and without the bulge.</param>
    /// <param name="NoHoleRestitch">Fit the bulge only to a hole of its own point count, as builds before genital-switches
    /// did (see <c>BulgeSwap.FitHole</c>).</param>
    /// <param name="GenitalSwitchFault">Tests only: make the switched rebuild fail, to drive its fallback.</param>
    /// <param name="NoLostBoneMoves">Leave cloth on a bust bone the new body does not weight, as builds before
    /// yas-version-bust did (see <see cref="MoveLostBustBones"/>).</param>
    /// <param name="NoLooseSkinSwap">Judge and lay every skin mesh by the whole-mesh rule, as builds before
    /// skin-swap-feet-only did (see <see cref="SwappedSkinMeshes"/>).</param>
    /// <param name="NoWholeRead">Never read a sampled body pack whole when a one-size mod out-shares its samples, as builds
    /// before made-on-reading did (see <see cref="AutoRefitDecisions.ReadWhole"/>).</param>
    /// <param name="NoNearerTwin">Among the author's options read as one size, keep the first, as builds before
    /// made-on-reading did (see <see cref="SizeSetRefit.SitsNearer"/>).</param>
    /// <param name="NoAuthoredThroughHold">Leave a face the made-on skin was already through as authored wherever the
    /// passes put it, however much deeper the new body's skin comes through it, as builds before this rule did (see
    /// <see cref="FaceCheck.AuthoredDepth"/>).</param>
    /// <param name="NoLaidOnHold">Leave out of the push-out every node authored inside the made-on skin, however little,
    /// and with it every face it is a corner of, as builds before slay-ride-bust-clip did (see <see cref="LaidOnDepth"/>).</param>
    /// <param name="NoRootedCrossing">Count every cloth triangle as a layer the face settle may not push through, a fur
    /// strand rooted in the body included, as builds before slay-ride-bust-clip did (see <see cref="FaceCheck.Rooted"/>).
    /// With nothing counted as rooted, the rooted-cover margin finds no cover to act behind either, so this switches it off
    /// too (<see cref="NoRootedCoverMargin"/> alone switches off the margin only).</param>
    /// <param name="NoRootedCoverMargin">Let a point pulled back behind a strand rooted in the body go right down to the
    /// skin, as every other covered point, as builds before slay-ride-bust-clip did (see <see cref="KeepLayerOrder"/>'s
    /// rootedCover).</param>
    /// <param name="NoLaidOnSpreadGuard">Let the push-out's spread carry laid-on cloth out with its neighbours, as builds
    /// before slay-ride-bust-clip did (see <see cref="LaidOnDepth"/>).</param>
    /// <param name="LaidOnSnapped">Hold cloth the transfer snapped onto a body vertex as laid on the made-on skin when it was
    /// authored a hair inside it, as builds 1525–1528 did (see <see cref="LaidOnDepth"/>).</param>
    /// <param name="NoSkinSeams">Leave skin converted to the new body's texture layout smeared across that layout's seams and
    /// lit by the old one, as builds before 1617 did (see <see cref="ModelSkinSeamWriter"/>).</param>
    internal sealed record Tuning(bool NoFollow = false, bool NoOwnSkinWeights = false,
                                  float OwnSkinReach = OwnSkinReachDefault, float CopyReach = CopyReachDefault,
                                  float CopyTolerance = CopyToleranceDefault, bool NoGiveUp = false,
                                  bool NoSettle = false, bool NoFaceSettle = false, bool NoLayerGuard = false,
                                  bool NoWeightSmooth = false, bool NoUnderbustLift = false, bool NoRelax = false,
                                  bool NoSkinHug = false, bool NoLayerKnit = false, bool NoRimLift = false,
                                  bool NoLayerOrder = false, bool LegsForAll = false,
                                  bool CrossBodyPassesWithinBody = false, bool NoRelease = false,
                                  bool NoNippleSmooth = false, bool NoOutfitOrder = false, bool NoWallPair = false,
                                  bool NoWallCover = false, bool NoRimTurnGuard = false, bool NoSnapPush = false,
                                  bool NoTuck = false, bool NoDeepClear = false, bool NoOpenSkin = false,
                                  bool NoKeepStandoff = false, bool NoOpenEdgeFit = false, bool NoCrotchEase = false,
                                  bool NoSourceWorn = false, bool NoSeeInside = false, bool NoTurnFallback = false,
                                  bool NoRelaxSinkGuard = false, bool NoSeamWeights = false,
                                  bool NoCutOpenSkin = false, bool CutOpenSkinUnderCloth = false,
                                  bool CutOpenSkinAnyFacing = false, bool NoCutInside = false,
                                  bool NoReshapeEnds = false, bool NoSharedSeam = false, bool NoBulge = false,
                                  bool BulgeFault = false, bool BulgeForceGuard = false, bool NoLayerFloor = false,
                                  bool NoCoarseSag = false, bool NoPressedSkinCut = false, bool NoKneeStandoff = false,
                                  bool NoGenitalSwitches = false, bool NoHoleRestitch = false,
                                  SwitchFault GenitalSwitchFault = SwitchFault.None, bool NoLostBoneMoves = false,
                                  bool NoLooseSkinSwap = false, bool NoWholeRead = false, bool NoNearerTwin = false,
                                  bool NoAuthoredThroughHold = false,
                                  bool NoLaidOnHold = false, bool NoRootedCrossing = false,
                                  bool NoRootedCoverMargin = false, bool NoLaidOnSpreadGuard = false,
                                  bool LaidOnSnapped = false, bool NoSkinSeams = false);

    /// <summary>Where the tests make the genital switches fail (see <see cref="Tuning.GenitalSwitchFault"/>).</summary>
    internal enum SwitchFault
    {
        /// <summary>Nowhere.</summary>
        None,
        /// <summary>In <see cref="Bulge.GenitalSwitches.For"/>, inside the switched rebuild.</summary>
        InFor,
        /// <summary>In the read-back of the switched rebuild, as a count that disagrees.</summary>
        ReadBack,
    }

    private static readonly Tuning DefaultTuning = new();

    /// <summary>Per logical call, not per process: two tests refitting at once on the test runner's threads each see
    /// only their own, and a task a refit starts sees its caller's.</summary>
    private static readonly System.Threading.AsyncLocal<Tuning?> tuning = new();

    /// <summary>The knobs in force for this refit.</summary>
    internal static Tuning Tuned => tuning.Value ?? DefaultTuning;

    /// <summary>Run <paramref name="refit"/> with <paramref name="with"/> in force, and only it.</summary>
    internal static T WithTuning<T>(Tuning with, Func<T> refit)
    {
        var was = tuning.Value;
        tuning.Value = with;
        try { return refit(); }
        finally { tuning.Value = was; }
    }

    /// <summary>Cloth this close to the garment's own skin follows the skin's correction completely (10 mm).</summary>
    internal const float FollowFull = 0.01f;

    /// <summary>Cloth this far from the garment's own skin keeps the transfer's answer (30 mm); between the two the
    /// correction fades out smoothly.</summary>
    internal const float FollowReach = 0.03f;

    /// <summary>How far under its skin cloth may sit and still count as welded to it (0.5 mm), for
    /// <see cref="FollowLaidSkin"/>'s rule for skin laid whole.</summary>
    internal const float WeldedGap = 0.0005f;

    /// <summary>
    /// With the garment's skin being swapped for the body's, carry the cloth out with it wherever the author had pressed
    /// that skin in.
    /// <para/>
    /// The transfer carries cloth along with the SOURCE body, so it keeps its offset from that body. An author who
    /// reshapes the skin under a garment — a belt cinching the waist, an underwire lifting the breast — builds the cloth
    /// against the reshaped skin, not against the source body: "pop" (YAB Medium) sits 0.4 mm into its own waist and
    /// 3.4 mm into YAB's, and its bodice 0.9 mm into its own breasts and 10.5 mm into YAB's. The swap throws the reshaped
    /// skin away and draws the body's own full shape in its place, so the cloth came out buried by the difference.
    /// <para/>
    /// Cloth the author put OUTSIDE its skin is put back at the gap it had from that skin, measured against the new
    /// bodies it will be drawn over — out or in, never nearer than <see cref="Clearance"/>. Moving it only outward, by
    /// <see cref="LaySkin"/>'s correction, left cloth standing off wherever the author's skin stood proud of the source
    /// body: "Victoria's Secret Sauce", bikini bottoms whose own skin under the front panel is about 4 mm fuller than
    /// Bibo+ Small, had the panel 1.5-2 mm off that skin and every refit kept it 6-7 mm off the new one. Pulling cloth in
    /// WITHOUT a limit tightened it until it clipped (the reverted <c>HugBody</c>, measured in game); aimed at the author's
    /// own gap it cannot go nearer than the author had it. Inward moves are fold-guarded (<see cref="PullIn"/>).
    /// <para/>
    /// Cloth the author tucked under its skin keeps the old rule: let out by the skin's correction, never pulled in.
    /// </summary>
    /// <param name="carried">Each node's delta before the skin was laid; the skin nodes' change since is the correction.</param>
    /// <param name="held">Skin vertices kept where the author put them — a shoe's own foot — or null. Cloth whose nearest
    /// skin is one of them is left alone: its gap was measured from that foot, and the new bodies drawn here are only
    /// the legs, so asking for the same gap from them pulled an ankle strap toward the shin.</param>
    /// <param name="wholeSkin">Per garment vertex, whether its skin mesh was laid onto the new body whole (see
    /// <see cref="ConfirmWholeLay"/>), or null for none. Cloth welded to such skin (within <see cref="WeldedGap"/> of it)
    /// is put back at <see cref="Clearance"/> rather than only let out: that skin can move in by up to
    /// <see cref="SwapOverReach"/>, and a cloth rim welded to it (a gap of 0) was left standing 15 mm off the new skin.
    /// Cloth tucked further under it keeps the let-out rule.</param>
    /// <returns>How many cloth nodes were moved.</returns>
    private static int FollowLaidSkin(ModelParts garment, Sets sets, Vec3[] carried, Vec3[] nodeDelta, bool[] snapped,
                                      IReadOnlyList<SlotPair> pairs, IReadOnlySet<int>? held = null, bool[]? wholeSkin = null)
    {
        var own = new BodySurface(garment, BodySurface.CellFor(MeanEdgeOf(garment)));
        if (own.IsEmpty) return 0;
        var drawn = new List<BodySurface>(pairs.Count);
        foreach (var pair in pairs)
        {
            var surface = pair.TargetSurface();
            if (!surface.IsEmpty) drawn.Add(surface);
        }

        Vector3 Correction(int vertex)
        {
            int n = sets.NodeOf[vertex];
            return ToVector(nodeDelta[n]) - ToVector(carried[n]);
        }

        var add = new List<(int Node, Vector3 By)>();
        var pull = new List<(int Node, Vector3 By)>();
        foreach (int n in sets.ClothNodes)
        {
            if (snapped[n]) continue;
            var p = ToVector(sets.NodeAt[n]);
            if (!own.Nearest(p, FollowReach, out var hit)) continue;
            if (held is { Count: > 0 } && (held.Contains(hit.A) || held.Contains(hit.B) || held.Contains(hit.C))) continue;
            var c = Correction(hit.A) * hit.U + Correction(hit.B) * hit.V + Correction(hit.C) * hit.W;
            float along = Vector3.Dot(c, hit.Normal);
            float w = 1f - MeshMath.Smoothstep((hit.Distance - FollowFull) / (FollowReach - FollowFull));
            if (w <= 0f) continue;

            float authoredGap = Vector3.Dot(p - hit.Point, hit.Normal);
            // Cloth WELDED to skin laid whole (on it, to the weld's tolerance) is put back at Clearance like cloth outside it;
            // cloth tucked under it keeps the let-out rule, as everywhere.
            bool weldedToWhole = wholeSkin != null && authoredGap > -WeldedGap
                                 && (wholeSkin[hit.A] || wholeSkin[hit.B] || wholeSkin[hit.C]);
            if (authoredGap <= 0f && !weldedToWhole)
            {
                // Tucked under its skin by the author: only ever let out, by the skin's own move, as before.
                if (along > 0f) add.Add((n, hit.Normal * (along * w)));
                continue;
            }

            // Outside its skin: put back at the author's own gap from that skin, laid where it now is — out or in, and
            // never nearer than Clearance. Aimed at the gap rather than moved by the skin's correction, which is not the
            // author's offset alone: under the lower edge of "Victoria's Secret Sauce"'s low-poly front panel it read
            // 2.5-3.6 mm outward, and following it left the panel 4-5 mm off the new skin where its author had 1.5-2.
            // The gap now, against the skin that will be DRAWN — the new bodies themselves — not against the author's
            // skin as laid: where that skin is too far off the source body it is laid only part way (LayFull..LayReach),
            // and the panel's lower edge measured 7-8 mm inside it while 4-5 mm outside the body actually drawn.
            var at = p + ToVector(nodeDelta[n]);
            BodySurface.Hit drawnHit = default;
            bool onDrawn = false;
            float within = FollowReach;
            foreach (var surface in drawn)
            {
                if (!surface.Nearest(at, within, out var h)) continue;
                drawnHit = h;
                within = h.Distance;
                onDrawn = true;
            }
            if (!onDrawn) continue;
            float gapNow = Vector3.Dot(at - drawnHit.Point, drawnHit.Normal);
            float move = (MathF.Max(authoredGap, Clearance) - gapNow) * w;
            if (move > 0f) add.Add((n, drawnHit.Normal * move));
            else if (move < 0f) pull.Add((n, drawnHit.Normal * move));
        }
        foreach (var (n, by) in add) nodeDelta[n] = ToVec(ToVector(nodeDelta[n]) + by);
        return add.Count + PullIn(sets, nodeDelta, pull);
    }

    /// <summary>
    /// Apply moves backed off wherever one would turn a triangle over: halved on every corner of such a triangle for
    /// <c>PushUnfoldPasses</c> passes, then given up outright, as the push-out's own guard does. Any direction: made for
    /// <see cref="FollowLaidSkin"/>'s inward moves — neighbours pulled in by different amounts step past each other;
    /// measured on "Victoria's Secret Sauce" without this, YAB+ Skull Crushers went from 8 turned-over triangles to 33 —
    /// and the guard for <see cref="KeepOutfitOrder"/>'s outward lifts too.
    /// </summary>
    /// <returns>How many nodes moved.</returns>
    private static int PullIn(Sets sets, Vec3[] nodeDelta, List<(int Node, Vector3 By)> pull)
    {
        if (pull.Count == 0) return 0;
        var by = new Vector3[sets.NodeCount];
        var scale = new float[sets.NodeCount];
        foreach (var (n, v) in pull) { by[n] = v; scale[n] = 1f; }

        Vector3 Trial(int n) => Placed(sets, nodeDelta, n) + by[n] * scale[n];
        for (int pass = 0; ; pass++)
        {
            bool giveUp = pass >= PushUnfoldPasses;
            int folded = 0;
            for (int t = 0; t + 2 < sets.Tris.Length; t += 3)
            {
                int va = sets.Tris[t], vb = sets.Tris[t + 1], vc = sets.Tris[t + 2];
                if (va < 0 || vb < 0 || vc < 0
                    || va >= sets.NodeOf.Length || vb >= sets.NodeOf.Length || vc >= sets.NodeOf.Length) continue;
                int a = sets.NodeOf[va], b = sets.NodeOf[vb], c = sets.NodeOf[vc];
                if (a == b || b == c || c == a) continue;
                if (scale[a] <= 0f && scale[b] <= 0f && scale[c] <= 0f) continue;

                var was = ToVector(sets.NodeAt[a]);
                var n0 = Vector3.Cross(ToVector(sets.NodeAt[b]) - was, ToVector(sets.NodeAt[c]) - was);
                if (n0.LengthSquared() <= 1e-24f) continue;
                var now = Trial(a);
                if (Vector3.Dot(n0, Vector3.Cross(Trial(b) - now, Trial(c) - now)) > 0f) continue;

                // Turned over already, before this pull: not its doing, and backing off cannot help.
                var before = Placed(sets, nodeDelta, a);
                if (Vector3.Dot(n0, Vector3.Cross(Placed(sets, nodeDelta, b) - before, Placed(sets, nodeDelta, c) - before)) <= 0f)
                    continue;

                float keep = giveUp ? 0f : 0.5f;
                scale[a] *= keep;
                scale[b] *= keep;
                scale[c] *= keep;
                folded++;
            }
            if (folded == 0) break;
        }

        int moved = 0;
        foreach (var (n, _) in pull)
        {
            if (scale[n] <= 0f) continue;
            nodeDelta[n] = ToVec(ToVector(nodeDelta[n]) + by[n] * scale[n]);
            moved++;
        }
        return moved;
    }

    /// <summary>The share of a piece's edges that may be open and still count as a closed solid (5%): the underwire of
    /// "pop" leaves its two ends open, 40 edges of 1,460.</summary>
    internal const float HardOpenShare = 0.05f;

    /// <summary>
    /// The largest a piece may be and still be taken for hard without asking (13 cm): a ring, a band round the arm, a
    /// buckle. Past this a closed piece is more likely thickened cloth that has to drape. Measured: the largest hard
    /// pieces seen are 12.2-12.4 cm ("pop"'s arm bands, a hoodie's drawstrings, a skirt's side straps); the smallest
    /// closed cloth is 13.9 cm (the upper tiers of "Ruffles", solidified ruffles round the hips). Neither how a piece is
    /// rigged nor how far it sits off the skin tells the two apart — the bands blend three bones, the ruffles follow one.
    /// The gap is not clean: "Ash by Succubi"'s 11.3 cm solidified cup cover is cloth, and neither topology nor a hole
    /// through the middle told it from metal across the installed mods. The refit lets go of such a piece when moving it
    /// whole would sink it (see <see cref="ReleaseSink"/>).
    /// </summary>
    internal const float HardMaxSize = 0.13f;

    /// <summary>
    /// The pieces of a garment that look hard — metal, not cloth — and so should keep their shape through a refit
    /// unless the user says otherwise: a separate piece (an island the reader split off its submesh), closed or all but
    /// closed, and no bigger than <see cref="HardMaxSize"/>.
    /// <para/>
    /// Cloth is a sheet with hems, so its open edges run all round it; a ring, a band, a chain link or a buckle is
    /// modelled as a solid. Material says nothing: "pop" draws its arm bands with the shirt's own material. Measured on
    /// "pop": its four arm bands, 176 chain links and underwire pieces are closed or 3% open; its cloth is not split
    /// into pieces at all, and its belt is one whole submesh 21 cm across.
    /// <para/>
    /// Not every closed piece is metal: "Ash by Succubi"'s left cup cover is solidified cloth. Ticked here, it is let go
    /// by the refit when moving it whole would sink it into the new body (see <see cref="ReleaseSink"/>).
    /// </summary>
    /// <returns>The labels of the pieces that look hard.</returns>
    internal static List<string> HardPieces(ModelParts garment)
    {
        var labels = new List<string>();
        foreach (var part in garment.Parts)
        {
            if (part.Island < 0 || SecondSkinWriter.IsBodySkinMaterial(part.Material)) continue;
            if (IsHard(garment, part)) labels.Add(part.Label);
        }
        return labels;
    }

    private static bool IsHard(ModelParts garment, ModelPart part)
    {
        var verts = new List<int>();
        var local = new Dictionary<int, int>();
        foreach (int v in part.Triangles)
            if (v >= 0 && v * 3 + 2 < garment.Positions.Length && local.TryAdd(v, verts.Count)) verts.Add(v);
        if (verts.Count < 4) return false;

        var at = new Vec3[verts.Count];
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        for (int i = 0; i < verts.Count; i++)
        {
            int v = verts[i];
            var p = new Vector3(garment.Positions[v * 3], garment.Positions[v * 3 + 1], garment.Positions[v * 3 + 2]);
            at[i] = ToVec(p);
            lo = Vector3.Min(lo, p);
            hi = Vector3.Max(hi, p);
        }
        var size = hi - lo;
        if (MathF.Max(size.X, MathF.Max(size.Y, size.Z)) > HardMaxSize) return false;

        // Open edges once welded by position: a uv seam splits vertices without opening the surface.
        var node = MeshMath.WeldByPosition(at, out _);
        var uses = new Dictionary<(int, int), int>();
        for (int t = 0; t + 2 < part.Triangles.Length; t += 3)
            for (int k = 0; k < 3; k++)
            {
                if (!local.TryGetValue(part.Triangles[t + k], out int ia)
                    || !local.TryGetValue(part.Triangles[t + (k + 1) % 3], out int ib)) continue;
                int a = node[ia], b = node[ib];
                if (a == b) continue;
                var key = a < b ? (a, b) : (b, a);
                uses[key] = uses.GetValueOrDefault(key) + 1;
            }
        if (uses.Count == 0) return false;
        int open = 0;
        foreach (int c in uses.Values)
            if (c == 1) open++;
        return open <= HardOpenShare * uses.Count;
    }

    /// <summary>
    /// The turn that carries a kept piece's points about <paramref name="cFrom"/> onto where the refit sent them about
    /// <paramref name="cTo"/>: the polar fit's (<see cref="SecondSkinWriter.BestRotation"/>) where it is a rotation, and
    /// Horn's quaternion fit (<see cref="TurnFit.HornTurn"/>) where it is not — a flat piece's, mostly, on which the polar
    /// fit diverges (see <see cref="TurnFit.TurnTolerance"/>). A piece whose polar answer is a rotation comes out exactly as
    /// it always did.
    /// </summary>
    /// <param name="fellBack">Set when Horn's fit was taken.</param>
    internal static float[] TurnOf(IReadOnlyList<Vec3> from, IReadOnlyList<Vec3> to, Vector3 cFrom, Vector3 cTo,
                                   out bool fellBack)
    {
        var r = SecondSkinWriter.BestRotation(from, to, ToVec(cFrom), ToVec(cTo));
        fellBack = !Tuned.NoTurnFallback && !TurnFit.IsTurn(r);
        return fellBack ? TurnFit.HornTurn(from, to, cFrom, cTo) : r;
    }

    /// <summary>
    /// Move each hard piece as ONE piece: the turn, shift and uniform scale that best carry its points where the refit
    /// sent them, in place of the refit's point-by-point answer.
    /// <para/>
    /// Each point of a garment follows the body under it on its own, which is right for cloth and wrong for metal: the
    /// underwire ring of "pop" follows the underbust of a smaller body point by point and comes out 18% shorter than it
    /// is wide, bent by up to 8 mm; its chain links came out anywhere from 0.88 to 1.5 times their size.
    /// <para/>
    /// The turn is always a true rotation (<see cref="TurnOf"/>), so the scale fitted with it is the piece's own and is
    /// safe to keep for the second pass. Before build 1365 a flat card's turn could be a matrix with entries in the
    /// millions, the scale fitted to it as much as 177, and kept, it threw Virtu Dancer's cards metres off Tre; pop's chain
    /// links, turned by such answers, came out sheared by a median 4.5%.
    /// </summary>
    /// <param name="pieces">The vertices of each piece to keep, one set per piece.</param>
    /// <param name="scales">Each piece's scale, by index. NaN on the way in means work it out, and it is written back;
    /// a number is used as it is. The push-out moves points by millimetres, which across a 3 mm chain link reads as a
    /// scale of 0.8 or 1.3; so the scale is taken once, from the transfer's smooth answer, and kept after the push.</param>
    /// <param name="fallbacks">How many pieces were turned by Horn's fit (see <see cref="TurnOf"/>).</param>
    /// <param name="placed">When given, set for each piece that was moved whole.</param>
    /// <param name="owner">When given, each node's piece index: the LAST piece that placed it, which is where it ends up
    /// — a node two pieces share is put by the later one.</param>
    /// <returns>How many pieces were moved whole.</returns>
    private static int KeepShape(Sets sets, IReadOnlyList<IReadOnlyCollection<int>> pieces, Vec3[] nodeDelta,
                                 float[] scales, out int fallbacks, bool[]? placed = null, int[]? owner = null)
    {
        var mayMove = new bool[sets.NodeCount];
        foreach (int n in sets.AllNodes) mayMove[n] = true;

        fallbacks = 0;
        int kept = 0;
        var seen = new HashSet<int>();
        for (int k = 0; k < pieces.Count; k++)
        {
            var piece = pieces[k];
            seen.Clear();
            var nodes = new List<int>();
            foreach (int v in piece)
            {
                if (v < 0 || v >= sets.NodeOf.Length) continue;
                int n = sets.NodeOf[v];
                if (mayMove[n] && seen.Add(n)) nodes.Add(n);
            }
            if (nodes.Count < 3) continue;

            var from = new List<Vec3>(nodes.Count);
            var to = new List<Vec3>(nodes.Count);
            Vector3 cFrom = Vector3.Zero, cTo = Vector3.Zero;
            foreach (int n in nodes)
            {
                var a = ToVector(sets.NodeAt[n]);
                var b = a + ToVector(nodeDelta[n]);
                from.Add(ToVec(a));
                to.Add(ToVec(b));
                cFrom += a;
                cTo += b;
            }
            cFrom /= nodes.Count;
            cTo /= nodes.Count;

            var r = TurnOf(from, to, cFrom, cTo, out bool fellBack);
            if (fellBack) fallbacks++;
            Vector3 Turn(Vector3 q) => new(r[0] * q.X + r[1] * q.Y + r[2] * q.Z,
                                           r[3] * q.X + r[4] * q.Y + r[5] * q.Z,
                                           r[6] * q.X + r[7] * q.Y + r[8] * q.Z);
            float det = r[0] * (r[4] * r[8] - r[5] * r[7]) - r[1] * (r[3] * r[8] - r[5] * r[6])
                      + r[2] * (r[3] * r[7] - r[4] * r[6]);
            // A reflection, or no answer: a piece too flat to say how it turned. Only the polar fit's answer under
            // Tuning.NoTurnFallback can be one; Horn's never is.
            if (det < 0.5f) continue;

            // The uniform scale that best explains the spread of the refit's answer about the turned piece.
            float s = scales[k];
            if (float.IsNaN(s))
            {
                double num = 0, den = 0;
                for (int i = 0; i < nodes.Count; i++)
                {
                    var a = Turn(ToVector(from[i]) - cFrom);
                    var b = ToVector(to[i]) - cTo;
                    num += Vector3.Dot(a, b);
                    den += a.LengthSquared();
                }
                scales[k] = s = den > 1e-18 ? (float)(num / den) : 1f;
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                var a = ToVector(from[i]);
                var at = cTo + Turn(a - cFrom) * s;
                nodeDelta[nodes[i]] = ToVec(at - a);
                if (owner != null) owner[nodes[i]] = k;
            }
            if (placed != null) placed[k] = true;
            kept++;
        }
        return kept;
    }

    /// <summary>
    /// How much deeper a kept piece may sink into the new body, moved whole, than the push-out's own point-by-point
    /// answer leaves it, and still be kept whole (5 mm): past this it is let go and bends with the body like cloth.
    /// <para/>
    /// "Keep shape" is ticked by default on every closed piece up to <see cref="HardMaxSize"/>, and size alone cannot tell
    /// metal from thickened cloth: the left cup cover of "Ash by Succubi" (e0460, island 2.1.7) is a closed, solidified
    /// 11.3 cm sheet of cloth, smaller than "pop"'s 12.2 cm arm bands. Moved whole from Rue+ Yiggle Large onto Uranus
    /// Redux it sank 173 of its 893 vertices up to 6.4 mm into the breast, where bent it sank none. Whatever the piece
    /// is, a whole move that buries it is the wrong answer, so the rule judges the outcome rather than the piece.
    /// <para/>
    /// Measured (build 1230, NoRelease, every kept piece of 43 installed tops onto Rue+ Yiggle L, YAB+ Yiggle L and
    /// Neolithe Almond XS: 12,973 judged pieces, 94% sinking nothing): the pieces past 5 mm and at least
    /// <see cref="ReleaseMinSize"/> are cloth — Ash's cup cover 6.4 mm, Rhinestone Cowgirl's scarf knot 7.4, Huntress's
    /// side panel 14.4 — and the metal stays under it: "pop"'s arm bands up to 3.6 mm (onto Neolithe XS) and its
    /// underwire 2.1, Heart to Get's heart ring 2.5, La Vie en Rose's rose 4.8. 2 mm, the first guess, let go of pop's
    /// bands and underwire; share-of-points sunk did not separate them either (pop's band 8%, the scarf 3%). Cloth that
    /// sinks less (Cultist's pasties 4.0 mm, a corset's lacing 3.6) stays whole, as before this rule.
    /// </summary>
    internal const float ReleaseSink = 0.005f;

    /// <summary>
    /// The smallest a piece may be across and still be let go (3 cm). Under it — studs, pearls, beads, little roses —
    /// a piece sinks deeper than its own size (La Vie en Rose's 1.7 cm roses 16.5 mm, Cultist's 0.8 cm studs 6.6 mm),
    /// and bent point by point it comes out squashed flat on the skin rather than buried in it; it stays whole, as
    /// before this rule.
    /// </summary>
    internal const float ReleaseMinSize = 0.03f;

    /// <summary>What became of one "keep shape" piece in a refit.</summary>
    /// <param name="Judged">Moved whole and measured against the drawn skin. False for a piece KeepShape could not place
    /// (too few free points, too flat to turn) and for every piece when there is no push-out.</param>
    /// <param name="Sink">How much deeper, moved whole, its worst point lay in the drawn skin than in the bending answer
    /// (metres; see <see cref="PieceSink"/>).</param>
    /// <param name="Released">Let go: it bends with the body instead, exactly as if it had not been ticked.</param>
    /// <param name="Share">The share of its points that sink more than <see cref="Clearance"/> deeper moved whole.</param>
    internal readonly record struct ShapeOutcome(bool Judged, float Sink, bool Released, float Share = 0f);

    /// <summary>Whether a piece that sinks <paramref name="sink"/> moved whole is let go — strictly past
    /// <see cref="ReleaseSink"/>.</summary>
    internal static bool Buries(float sink) => sink > ReleaseSink;

    /// <summary>Whether a piece <paramref name="size"/> across that sinks <paramref name="sink"/> moved whole is let go:
    /// it <see cref="Buries"/>, and is at least <see cref="ReleaseMinSize"/> across.</summary>
    internal static bool Releases(float sink, float size) => Buries(sink) && size >= ReleaseMinSize;

    /// <summary>
    /// The most any of <paramref name="nodes"/> lies deeper in the drawn skin moved whole (<paramref name="kept"/>) than
    /// in the push-out's answer (<paramref name="pushed"/>) — both deltas from <paramref name="at"/>.
    /// <para/>
    /// The push-out leaves cloth the author put inside the skin where it is, so its answer counts no authored tuck as
    /// sinking. With Clear body on it lifts those too; so a point is never charged for depth it already had as authored
    /// (<paramref name="before"/>, the skin the garment was made on). A point with no finite position does not count.
    /// </summary>
    /// <param name="after">How far a point is outside the skin drawn after the refit (negative inside).</param>
    /// <param name="before">The same for the skin as authored; null charges authored depth too.</param>
    internal static float PieceSink(IReadOnlyList<int> nodes, Vector3[] at, Vector3[] kept, Vector3[] pushed,
                                    Func<Vector3, float> after, Func<Vector3, float>? before)
        => PieceSink(nodes, at, kept, pushed, after, before, out _);

    /// <inheritdoc cref="PieceSink(IReadOnlyList{int}, Vector3[], Vector3[], Vector3[], Func{Vector3, float}, Func{Vector3, float}?)"/>
    /// <param name="share">The share of the counted points that sink more than <see cref="Clearance"/> deeper.</param>
    internal static float PieceSink(IReadOnlyList<int> nodes, Vector3[] at, Vector3[] kept, Vector3[] pushed,
                                    Func<Vector3, float> after, Func<Vector3, float>? before, out float share)
    {
        static float Depth(Func<Vector3, float> off, Vector3 p)
        {
            float d = -off(p);
            return d > 0f ? d : 0f;   // NaN and "nowhere near skin" (+infinity off) read as clear
        }
        static bool Finite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);

        float worst = 0f;
        int counted = 0, sunk = 0;
        foreach (int n in nodes)
        {
            var whole = at[n] + kept[n];
            var bent = at[n] + pushed[n];
            if (!Finite(whole) || !Finite(bent)) continue;
            float allowed = Depth(after, bent);
            if (before != null && Finite(at[n])) allowed = MathF.Max(allowed, Depth(before, at[n]));
            float excess = Depth(after, whole) - allowed;
            worst = MathF.Max(worst, excess);
            counted++;
            if (excess > Clearance) sunk++;
        }
        share = counted == 0 ? 0f : (float)sunk / counted;
        return worst;
    }

    /// <summary>The widest a piece's points spread along any axis, as authored.</summary>
    internal static float PieceSize(IReadOnlyList<int> nodes, Vector3[] at)
    {
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (int n in nodes)
        {
            lo = Vector3.Min(lo, at[n]);
            hi = Vector3.Max(hi, at[n]);
        }
        return nodes.Count == 0 ? 0f : MathF.Max(hi.X - lo.X, MathF.Max(hi.Y - lo.Y, hi.Z - lo.Z));
    }

    /// <summary>Each kept piece judged after the push-out: its <see cref="ShapeOutcome"/>, released when
    /// <see cref="Buries"/>, it is at least <see cref="ReleaseMinSize"/> across, and <see cref="Tuning.NoRelease"/> is
    /// off.</summary>
    private static ShapeOutcome[] JudgeShapes(Sets sets, bool[] placed, int[] owner, Vec3[] pushedDelta, Vec3[] keptDelta,
                                              Func<Vector3, float> after, Func<Vector3, float> before)
    {
        var byPiece = new List<int>[placed.Length];
        for (int n = 0; n < owner.Length; n++)
            if (owner[n] >= 0) (byPiece[owner[n]] ??= []).Add(n);

        var at = new Vector3[sets.NodeCount];
        var kept = new Vector3[sets.NodeCount];
        var pushed = new Vector3[sets.NodeCount];
        for (int n = 0; n < sets.NodeCount; n++)
        {
            at[n] = ToVector(sets.NodeAt[n]);
            kept[n] = ToVector(keptDelta[n]);
            pushed[n] = ToVector(pushedDelta[n]);
        }

        var outcomes = new ShapeOutcome[placed.Length];
        for (int k = 0; k < placed.Length; k++)
        {
            if (!placed[k]) continue;
            var nodes = byPiece[k] ?? [];
            float sink = PieceSink(nodes, at, kept, pushed, after, before, out float share);
            outcomes[k] = new ShapeOutcome(true, sink, Releases(sink, PieceSize(nodes, at)) && !Tuned.NoRelease, share);
        }
        return outcomes;
    }
}
