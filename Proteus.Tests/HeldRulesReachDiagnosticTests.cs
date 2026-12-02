using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// Where slay-ride-bust-clip's held rules reach beyond Slay Ride, and what they do there: every golden case they moved,
/// refit with them and without (<see cref="GenitalSwitchesTests.HeldRulesOff"/>). A moved golden is re-recorded only when
/// this passes: the rules reach it, and it folds no more, lets no more skin through and inverts no more layers. That the
/// old bytes come back with the rules off is each golden's own "as it was" pin (they take the knobs).
/// </summary>
[Trait("Suite", "Diagnostic")]
[Trait("Speed", "Slow")]
public class HeldRulesReachDiagnosticTests(ITestOutputHelper o)
{
    private const string Neolithe = LocalData.Mods + ":Neolithe [ALL IN ONE]";
    private const string NeolitheChest = Neolithe + "/DEFAULT CHEST - SmallClothes";
    private const string NeolitheExtra = Neolithe + "/EXTRA CHEST BUFF - SmallClothes";
    private const string NeolitheLegs = Neolithe + "/DEFAULT LEGS - SmallClothes";

    /// <summary>Garments whose rooted pieces have been examined (Slay Ride's fur cards: SlayRideFaceTraceDiagnosticTests;
    /// Acacia's: the layered gate). Every other case must have none.</summary>
    internal static readonly HashSet<string> Examined = ["Slay Ride", "Acacia"];

    /// <summary>Skin-through area the rules may add to a case, cm² (none: the measure's own sampling is deterministic).</summary>
    private const double SkinThroughSlack = 0.0;

    private sealed record Outcome(string Name, ModelParts Original, ModelParts Refit, int Folded, int Laid, int Held, int Rooted);

    private static Outcome Run(string name, ModelParts original, Func<BodyRetarget.Planned> plan, bool off)
    {
        int laid = 0, held = 0, rooted = 0;
        BodyRetarget.HeldTrace.Value = r => { laid += r.LaidOnNodes; held += r.HeldFaces; rooted += r.RootedTris; };
        try
        {
            var planned = off ? BodyRetarget.WithTuning(RetargetInputs.ParseTune(GenitalSwitchesTests.HeldRulesOff), plan) : plan();
            return new Outcome(name, original, ModelPartReader.Read(planned.Model)!, planned.Report.Folded, laid, held, rooted);
        }
        finally { BodyRetarget.HeldTrace.Value = null; }
    }

    /// <summary>Each moved golden case, rules on then off.</summary>
    private IEnumerable<(Outcome On, Outcome Off)> MovedGoldens()
    {
        // GoldenTests.Retarget_output_matches_baseline, every case: Neolithe's own chest and legs bodies as the garments.
        foreach (var (name, garmentNeed, slot, source, target) in new[]
                 {
                     ("chest/XS-to-L", NeolitheChest + "/SFW M.mdl", "_top", NeolitheChest + "/SFW XS.mdl", NeolitheChest + "/SFW L.mdl"),
                     ("chest/default-to-buff", NeolitheChest + "/SFW M.mdl", "_top", NeolitheChest + "/SFW M.mdl", NeolitheExtra + "/SFW M.mdl"),
                     ("legs/small-to-large", NeolitheLegs + "/GEN B Medium.mdl", "_dwn", NeolitheLegs + "/SFW Small.mdl", NeolitheLegs + "/SFW Large.mdl"),
                     ("legs/sfw-to-gen-c", NeolitheLegs + "/SFW Medium.mdl", "_dwn", NeolitheLegs + "/SFW Medium.mdl", NeolitheLegs + "/GEN C Large.mdl"),
                 })
        {
            var garmentBytes = File.ReadAllBytes(LocalData.Path(garmentNeed));
            var sourceBytes = File.ReadAllBytes(LocalData.Path(source));
            var targetBytes = File.ReadAllBytes(LocalData.Path(target));
            var garment = ModelPartReader.Read(garmentBytes)!;
            var targetModel = ModelPartReader.Read(targetBytes)!;
            Assert.True(BodyCorrespondence.TryBuild(ModelPartReader.Read(sourceBytes)!, TestMeshes.Uv(sourceBytes), targetModel,
                                                    TestMeshes.Uv(targetBytes), slot, out var built, out string refusal), refusal);
            BodyRetarget.Planned Plan() => BodyRetarget.Plan(garment, garmentBytes, [new BodyRetarget.SlotPair(slot, built!, targetModel)], slot);
            yield return (Run("golden " + name, garment, Plan, false), Run("golden " + name, garment, Plan, true));
        }

        // GoldenCrossBodyLocalTests, as it is now.
        var laurel = ModelPartReader.Read(File.ReadAllBytes(
            BodySizeCatalog.ResolveCaseInsensitive(LocalData.Path(GoldenCrossBodyLocalTests.Laurel), GoldenCrossBodyLocalTests.Bottoms)))!;
        foreach (var target in new[] { "muse gen a", "bibo+" })
            foreach (var path in new[] { "studio", "auto" })
            {
                Outcome Cross(bool off)
                {
                    int laid = 0, held = 0, rooted = 0;
                    BodyRetarget.HeldTrace.Value = r => { laid += r.LaidOnNodes; held += r.HeldFaces; rooted += r.RootedTris; };
                    try
                    {
                        var (_, _, model) = GoldenCrossBodyLocalTests.Refit(target, path, current: true, heldOff: off);
                        return new Outcome($"cross-body {target} / {path}", laurel, ModelPartReader.Read(model)!, -1, laid, held, rooted);
                    }
                    finally { BodyRetarget.HeldTrace.Value = null; }
                }
                yield return (Cross(false), Cross(true));
            }

        // SkinTuckGoldenTests.A_modders_cut_on_Neolithe_plans_as_now: both its pins.
        var (bytes, _, _, pair, _) = SkinTuckGoldenTests.SetupCore("Neo-Ishgardian Top of Maiming",
                                                                   "neobelly chest - smallclothes/sfw m.mdl", _ => { });
        var maiming = ModelPartReader.Read(bytes)!;
        BodyRetarget.Planned Fitted() => SkinTuckGoldenTests.MaimingCut(maiming, bytes, pair);
        BodyRetarget.Planned Unfitted() => BodyRetarget.WithTuning(BodyRetarget.Tuned with { NoOpenEdgeFit = true, NoSeamWeights = true }, Fitted);   // composed: the outer knobs stay
        yield return (Run("maiming fitted now", maiming, Fitted, false), Run("maiming fitted now", maiming, Fitted, true));
        yield return (Run("maiming cut now", maiming, Unfitted, false), Run("maiming cut now", maiming, Unfitted, true));
    }

    [LocalDataFact(Neolithe, GoldenCrossBodyLocalTests.Laurel, LocalData.Mods + ":Bibo+", LocalData.MusePack, LocalData.GameData)]
    [Trait("Plan", "AC-slay-ride-bust-clip-8")]
    public void Golden_moves_are_explained()
    {
        // [AC-slay-ride-bust-clip-8] Golden gate: (a) the held rules reach the case; (c) no more folds or turned
        // triangles and no more skin through the cloth; (d) no more layer inversions. (b), the old bytes with the rules
        // off, is each golden's own "as it was" pin.
        var failures = new List<string>();
        foreach (var (on, off) in MovedGoldens())
        {
            int turnedOn = NippleClipMeasure.TurnedOver(on.Original, on.Refit), turnedOff = NippleClipMeasure.TurnedOver(off.Original, off.Refit);
            double skinOn = VanillaGearRefitLocalTests.SkinThrough(on.Refit), skinOff = VanillaGearRefitLocalTests.SkinThrough(off.Refit);
            int invOn = SlayRideNippleClipDiagnosticTests.Inversions(on.Original, on.Refit, null).Real;
            int invOff = SlayRideNippleClipDiagnosticTests.Inversions(off.Original, off.Refit, null).Real;
            o.WriteLine($"{on.Name}: reach {on.Laid} laid-on, {on.Held} held faces, {on.Rooted} rooted; folded {off.Folded} -> {on.Folded}; " +
                        $"turned {turnedOff} -> {turnedOn}; skin through {skinOff:F4} -> {skinOn:F4} cm²; inversions {invOff} -> {invOn}");
            if (on.Laid + on.Held + on.Rooted == 0) failures.Add($"{on.Name}: moved, yet the held rules reach nothing");
            if (on.Folded > off.Folded) failures.Add($"{on.Name}: folded {off.Folded} -> {on.Folded}");
            if (turnedOn > turnedOff) failures.Add($"{on.Name}: turned {turnedOff} -> {turnedOn}");
            if (skinOn > skinOff + SkinThroughSlack) failures.Add($"{on.Name}: skin through {skinOff:F4} -> {skinOn:F4} cm²");
            if (invOn > invOff) failures.Add($"{on.Name}: inversions {invOff} -> {invOn}");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    /// <summary>The golden cases a rooted piece turned up in, each as a plan run under the knobs in force.</summary>
    private static IEnumerable<(string Name, ModelParts Original, Func<BodyRetarget.Planned> Plan)> RootedGoldens()
    {
        foreach (var (name, garmentNeed, slot, source, target) in new[]
                 {
                     ("chest/XS-to-L", NeolitheChest + "/SFW M.mdl", "_top", NeolitheChest + "/SFW XS.mdl", NeolitheChest + "/SFW L.mdl"),
                     ("chest/default-to-buff", NeolitheChest + "/SFW M.mdl", "_top", NeolitheChest + "/SFW M.mdl", NeolitheExtra + "/SFW M.mdl"),
                     ("legs/small-to-large", NeolitheLegs + "/GEN B Medium.mdl", "_dwn", NeolitheLegs + "/SFW Small.mdl", NeolitheLegs + "/SFW Large.mdl"),
                 })
        {
            var garmentBytes = File.ReadAllBytes(LocalData.Path(garmentNeed));
            var sourceBytes = File.ReadAllBytes(LocalData.Path(source));
            var targetBytes = File.ReadAllBytes(LocalData.Path(target));
            var garment = ModelPartReader.Read(garmentBytes)!;
            var targetModel = ModelPartReader.Read(targetBytes)!;
            Assert.True(BodyCorrespondence.TryBuild(ModelPartReader.Read(sourceBytes)!, TestMeshes.Uv(sourceBytes), targetModel,
                                                    TestMeshes.Uv(targetBytes), slot, out var built, out string refusal), refusal);
            yield return ("golden " + name, garment,
                          () => BodyRetarget.Plan(garment, garmentBytes, [new BodyRetarget.SlotPair(slot, built!, targetModel)], slot));
        }
        var (bytes, _, _, pair, _) = SkinTuckGoldenTests.SetupCore("Neo-Ishgardian Top of Maiming",
                                                                   "neobelly chest - smallclothes/sfw m.mdl", _ => { });
        var maiming = ModelPartReader.Read(bytes)!;
        yield return ("maiming fitted now", maiming, () => SkinTuckGoldenTests.MaimingCut(maiming, bytes, pair));
        yield return ("maiming cut now", maiming, () => BodyRetarget.WithTuning(BodyRetarget.Tuned with { NoOpenEdgeFit = true, NoSeamWeights = true },
                                                                                () => SkinTuckGoldenTests.MaimingCut(maiming, bytes, pair)));
    }

    [LocalDataFact(Neolithe, GoldenCrossBodyLocalTests.Laurel, LocalData.Mods + ":Bibo+", LocalData.MusePack, LocalData.GameData)]
    [Trait("Plan", "AC-slay-ride-bust-clip-8")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-36")]
    public void Rooted_pieces_only_where_examined()
    {
        // [AC-slay-ride-bust-clip-8] The rooted rules (crossing, margin) change the output only of garments whose rooted
        // pieces were examined: on every other golden case with a rooted piece they are inert — the same bytes with both
        // knobs off.
        foreach (var (name, _, plan) in RootedGoldens())
        {
            var parts = new Dictionary<string, int>();
            void Trace((int, int, int) tri, string why) { if (why == "rooted") parts["any"] = parts.GetValueOrDefault("any") + 1; }
            BodyRetarget.FaceTrace.Value = Trace;
            byte[] on;
            try { on = plan().Model; }
            finally { BodyRetarget.FaceTrace.Value = null; }
            var off = BodyRetarget.WithTuning(RetargetInputs.ParseTune("NoRootedCrossing,NoRootedCoverMargin"), plan).Model;
            bool same = on.AsSpan().SequenceEqual(off);
            o.WriteLine($"{name}: {parts.GetValueOrDefault("any")} rooted triangles; rooted rules {(same ? "inert" : "MOVE IT")}");
            Assert.False(Examined.Any(name.Contains));
            Assert.True(same, $"{name}: the rooted rules move a garment whose rooted pieces were never examined");
        }
    }

}
