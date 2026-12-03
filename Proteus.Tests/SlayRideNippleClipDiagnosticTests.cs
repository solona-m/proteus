extern alias RefitCli;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// On demand: the layer order's skin floor measured on Slay Ride and beside it — the references the Slay Ride pin holds
/// to, what the floor reaches, and other garments and big busts with the floor on and off.
/// </summary>
[Trait("Suite", "Diagnostic")]
[Trait("Speed", "Slow")]
public sealed class SlayRideNippleClipDiagnosticTests(ITestOutputHelper o) : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "proteus-slayride-diag-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private const string Yab = LocalData.Mods + ":hs-Yet Another Body+-4.2.0-tmi";
    private const string Bibo = LocalData.Mods + ":Bibo+";
    private const string Sirius = LocalData.Mods + ":Sirius - by Solona";
    private const string YabLarge = "files\\chest - smallclothes\\large\\chara\\equipment\\e0000\\model\\c0201e0000_top.mdl";
    private const string BiboLarge = "breasts - small clothes\\nude - large\\chara\\equipment\\e0000\\model\\c0201e0000_top.mdl";

    /// <summary>One headless refit, as the size set refits; the written model.</summary>
    private ModelParts Refit(string garment, string fromRoot, string from, string bodyRoot, string to, string tune)
        => ModelPartReader.Read(RefitBytes(garment, fromRoot, from, bodyRoot, to, tune))!;

    /// <summary><see cref="Refit"/>'s written file, as bytes.</summary>
    private byte[] RefitBytes(string garment, string fromRoot, string from, string bodyRoot, string to, string tune)
    {
        string outDir = Path.Combine(dir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        var args = new List<string>
        {
            "--garment", garment, "--from-root", fromRoot, "--from", from, "--body-root", bodyRoot, "--to", to + "=Out",
            "--uvmaps", LocalData.Path(LocalData.UvMaps), "--whole", "--out-dir", outDir,
        };
        if (tune.Length > 0) args.AddRange(["--tune", tune]);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var console = Console.Out;
        int exit;
        Console.SetOut(stdout);   // the report it prints is not read here
        try { exit = RefitCli::Proteus.Refit.Program.Dispatch([.. args], stdout, stderr); }
        finally { Console.SetOut(console); }
        Assert.True(exit == 0, stderr.ToString());
        return File.ReadAllBytes(Path.Combine(outDir, "Out.mdl"));
    }

    // ── laid-on-snapped ──────────────────────────────────────────────────────────────────────────────────────────────

    private (byte[] Model, int Laid, int SnappedTucked, int LiftLaid, float WorstLiftMm, int OverOneMm) Traced(string size, string tune)
    {
        var (_, mod, option) = ListedBodies.Single(b => b.Size == size);
        string root = LocalData.Path(LocalData.Mods + ":" + mod);
        string rel = BodySizeCatalog.Read(root).For("_top", "0201").First(op => op.Label == option).Rel;
        int laid = 0, snappedTucked = 0, liftLaid = 0, over = 0;
        float worst = 0f;
        BodyRetarget.HeldTrace.Value = r => { laid += r.LaidOnNodes; snappedTucked += r.SnappedTucked; };
        BodyRetarget.LaidOnLiftTrace.Value = l => { liftLaid += l.LaidOn; worst = MathF.Max(worst, l.WorstAboveAuthored); over += l.OverOneMm; };
        try
        {
            var model = RefitBytes(SlayRide, LocalData.Path(LocalData.NeolitheMod), SlayRideNippleClipLocalTests.MadeOn, root, rel, tune);
            return (model, laid, snappedTucked, liftLaid, worst, over);
        }
        finally
        {
            BodyRetarget.HeldTrace.Value = null;
            BodyRetarget.LaidOnLiftTrace.Value = null;
        }
    }

    [LocalDataTheory(LocalData.SlayRideMod, LocalData.NeolitheMod, LocalData.UvMaps)]
    [MemberData(nameof(ListedSizes))]
    [Trait("Plan", "AC-laid-on-snapped-2")]
    [Trait("Plan", "EDGE-laid-on-snapped-10")]
    public void The_snapped_exclusion_leaves_every_listed_size_as_it_was(string size)
    {
        // [AC-laid-on-snapped-2] The automatic refit's path (--whole): Slay Ride's bodice on every listed size comes out
        // byte for byte as builds 1525-1528 made it (LaidOnSnapped), the laid-on count unchanged.
        var now = Traced(size, "");
        var was = Traced(size, "LaidOnSnapped");
        o.WriteLine($"{size}: laid on {was.Laid} -> {now.Laid}, snapped tucked {now.SnappedTucked}, " +
                    $"{(now.Model.AsSpan().SequenceEqual(was.Model) ? "same bytes" : "MOVED")}");
        Assert.Equal(was.Laid, now.Laid);
        Assert.True(now.Model.AsSpan().SequenceEqual(was.Model), $"{size}: the snapped exclusion moved Slay Ride");
    }

    [LocalDataTheory(LocalData.SlayRideMod, LocalData.NeolitheMod, LocalData.UvMaps)]
    [MemberData(nameof(ListedSizes))]
    [Trait("Plan", "AC-laid-on-snapped-6")]
    public void Laid_on_lift_on_every_listed_size(string size)
    {
        // [AC-laid-on-snapped-6] Phase 0's lift table on Slay Ride: how far laid-on cloth ends above its authored depth on
        // what is written, with the exclusion and, for contrast, as builds 1525-1528 made it.
        var now = Traced(size, "");
        var was = Traced(size, "LaidOnSnapped");
        o.WriteLine($"{size}: laid on {now.LiftLaid}, worst lift {now.WorstLiftMm:F3} mm, {now.OverOneMm} over 1 mm " +
                    $"(1528: {was.LiftLaid}, {was.WorstLiftMm:F3} mm, {was.OverOneMm} over 1 mm)");
        Assert.True(now.LiftLaid > 0, $"{size}: no laid-on cloth reached");
    }

    private static string SlayRide => Path.Combine(LocalData.Path(LocalData.SlayRideMod), SlayRideNippleClipLocalTests.Garment);

    private static readonly (string Label, string Root, string Rel)[] Sizes =
    [
        ("RueS", LocalData.RueMod, SlayRideNippleClipLocalTests.Rue("small")),
        ("RueM", LocalData.RueMod, SlayRideNippleClipLocalTests.Rue("medium")),
        ("RueL", LocalData.RueMod, SlayRideNippleClipLocalTests.Rue("large")),
        ("NeoL", LocalData.NeolitheMod, SlayRideNippleClipLocalTests.NeolitheL),
    ];

    /// <summary>The bodice parts of a garment: its cloth laid on its own skin, no deeper than 2 mm through it.</summary>
    private static List<string> LaidOn(ModelParts original)
        => NippleClipMeasure.Measure(original).Deepest
                            .Where(kv => MathF.Max(kv.Value.Left, kv.Value.Right) <= SlayRideNippleClipLocalTests.LaidOn)
                            .Select(kv => kv.Key).ToList();

    /// <summary>The references <see cref="SlayRideNippleClipLocalTests.References"/> holds, printed to paste.</summary>
    [LocalDataFact(LocalData.SlayRideMod, LocalData.NeolitheMod, LocalData.RueMod, LocalData.UvMaps)]
    [Trait("Plan", "AC-bodice-nipple-clip-1")]
    [Trait("Plan", "AC-bodice-nipple-clip-2")]
    [Trait("Plan", "AC-bodice-nipple-clip-3")]
    [Trait("Plan", "AC-bodice-nipple-clip-4")]
    [Trait("Plan", "AC-bodice-nipple-clip-6")]
    [Trait("Plan", "AC-bodice-nipple-clip-7")]
    public void The_references_and_the_floor_on_Slay_Ride()
    {
        var original = ModelPartReader.Read(File.ReadAllBytes(SlayRide))!;
        var bodice = LaidOn(original);
        var pairs = NippleClipMeasure.CardPairs(original, bodice, SlayRideNippleClipLocalTests.Cards);
        o.WriteLine($"bodice parts {string.Join(", ", bodice)}; {pairs.Count} fur-over-bodice pairs");
        string from = SlayRideNippleClipLocalTests.MadeOn, neolithe = LocalData.Path(LocalData.NeolitheMod);
        foreach (var (label, root, rel) in Sizes)
        {
            var noLayer = Refit(SlayRide, neolithe, from, LocalData.Path(root), rel, "NoLayerOrder");
            var before = Refit(SlayRide, neolithe, from, LocalData.Path(root), rel, "NoLayerFloor");
            var floored = Refit(SlayRide, neolithe, from, LocalData.Path(root), rel, "");
            float Worst(ModelParts m) => NippleClipMeasure.Measure(m).Worst(bodice) * 1000f;
            var behind = NippleClipMeasure.CardsBehind(original, before, pairs, SlayRideNippleClipLocalTests.Cards);
            var behindNow = NippleClipMeasure.CardsBehind(original, floored, pairs, SlayRideNippleClipLocalTests.Cards);
            o.WriteLine($"[\"{label}\"] = ({Worst(noLayer):F1}f, {Worst(before):F1}f, {NippleClipMeasure.TurnedOver(original, before)}, " +
                        $"{behind.Count(b => b > 0.0005f)}, {behind.Max() * 1000f:F1}f),");
            o.WriteLine($"   floor: {Worst(floored):F1} mm, turned {NippleClipMeasure.TurnedOver(original, floored)}, " +
                        $"cards behind {behindNow.Count(b => b > 0.0005f)}, worst {behindNow.Max() * 1000f:F1} mm; " +
                        $"tangential {Tangential(noLayer, floored, bodice)}");
            string ByPart(ModelParts m) => string.Join(" ", NippleClipMeasure.TurnedOverByPart(original, m).Select(kv => $"{kv.Key}:{kv.Value}"));
            o.WriteLine($"   turned by part: before {ByPart(before)}; floor {ByPart(floored)}; no layer order {ByPart(noLayer)}");
            // The layer order off is the floor's reference: within 0.5 mm of it, or the floor is not the fix.
            Assert.True(Worst(floored) <= 3f && Worst(floored) <= Worst(noLayer) + 0.5f,
                        $"{label}: {Worst(floored):F1} mm with the floor, {Worst(noLayer):F1} with no layer order");
            // The pin's checks, on every size — the regular suite runs Rue+ only.
            if (label == "RueS") SlayRideNippleClipLocalTests.StaysClear(original, floored, o.WriteLine);
            else SlayRideNippleClipLocalTests.BodiceInFront(label, original, floored, o.WriteLine);
            SlayRideNippleClipLocalTests.NoMoreFolds(label, original, floored, o.WriteLine);
            if (label != "RueS") SlayRideNippleClipLocalTests.FurInFront(label, original, floored, o.WriteLine);

            // The skin the layer order measures against is the written model's own, which the pass never moves; the
            // layer order off leaves every point where the pass found it.
            var skin = new BodySurface(floored, 0.01f);
            float Standoff(ModelParts m, int v) => SkinTuckSheet.Standoff(new Vector3(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]), skin);
            // [AC-5 / amendment 2] The worst any bodice point ended deeper than it stood, or than the skin: the floor is a plane
            // at the round's start, and a curved or creased skin could take a point past it.
            float sink = 0f;
            int sinkAt = -1, sunk = 0;
            foreach (int v in NippleClipMeasure.Cloth(floored).Where(p => bodice.Contains(p.Label)).SelectMany(p => p.Triangles).Distinct())
            {
                float s0 = Standoff(noLayer, v), s1 = Standoff(floored, v);
                if (float.IsNaN(s0) || float.IsNaN(s1)) continue;
                float by = MathF.Min(s0, 0f) - s1;
                if (by > 0.0001f) sunk++;
                if (by > sink) { sink = by; sinkAt = v; }
            }
            if (sinkAt >= 0)
            {
                var at = new Vector3(floored.Positions[sinkAt * 3], floored.Positions[sinkAt * 3 + 1], floored.Positions[sinkAt * 3 + 2]);
                var was = new Vector3(noLayer.Positions[sinkAt * 3], noLayer.Positions[sinkAt * 3 + 1], noLayer.Positions[sinkAt * 3 + 2]);
                o.WriteLine($"   sink: {sunk} bodice points deeper than they stood by > 0.1 mm; worst at {at} (was {was}, standoff " +
                            $"{Standoff(noLayer, sinkAt) * 1000f:F2} -> {Standoff(floored, sinkAt) * 1000f:F2} mm), part " +
                            $"{NippleClipMeasure.Cloth(floored).First(p => p.Triangles.Contains(sinkAt)).Label}");
            }
            // [AC-7] The fur that shows — its points outside the skin with the floor and without — against where it lay without
            // the floor. (A point the floor kept out of the skin shows only because of it, and is not compared.)
            // The bodice under it, and how far the floor moved each of its points: the fur lying on the bodice rides with it.
            Vector3 At(ModelParts m, int v) => new(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);
            var under = NippleClipMeasure.Cloth(floored).Where(p => p.Label == "1.1").SelectMany(p => p.Triangles).Distinct()
                                         .Select(v => (At: At(before, v), Moved: Vector3.Distance(At(floored, v), At(before, v))))
                                         .ToArray();
            int furMoved = 0, furSeen = 0, furAstray = 0;
            float furWorst = 0f, astrayWorst = 0f;
            foreach (int v in NippleClipMeasure.Cloth(floored).Where(p => p.Label is "1.2" or "1.3").SelectMany(p => p.Triangles).Distinct())
            {
                float s1 = Standoff(floored, v), s0 = Standoff(before, v);
                if (float.IsNaN(s1) || s1 < 0f || float.IsNaN(s0) || s0 < 0f) continue;
                furSeen++;
                float d = Vector3.Distance(At(floored, v), At(before, v));
                furWorst = MathF.Max(furWorst, d);
                if (d > 0.001f) furMoved++;
                if (d <= 0.003f) continue;
                // Past 3 mm, only as far as the nearest bodice point moved, and 1 mm more.
                var p0 = At(before, v);
                float nearest = float.MaxValue, carried = 0f;
                foreach (var (at, moved) in under)
                {
                    float r = Vector3.DistanceSquared(at, p0);
                    if (r < nearest) { nearest = r; carried = moved; }
                }
                if (d > carried + 0.001f) { furAstray++; astrayWorst = MathF.Max(astrayWorst, d - carried); }
            }
            float bodiceWorst = under.Max(u => u.Moved);
            o.WriteLine($"   worst sink {sink * 1000f:F2} mm; visible fur {furSeen} points, {furMoved} moved > 1 mm by the floor, " +
                        $"worst {furWorst * 1000f:F1} mm; the bodice moved up to {bodiceWorst * 1000f:F1} mm; fur further than " +
                        $"the bodice under it {furAstray} (by up to {astrayWorst * 1000f:F1} mm)");
            Assert.True(sink <= 0.0001f, $"{label}: a bodice point ended {sink * 1000f:F2} mm deeper than it stood");
            // The fur that shows moves where the bodice moves — the floor keeps the bodice out of the breast, and the fur lying
            // on it comes out with it (on Rue+ Yiggle Medium 125 of 11,735 points, up to 6.7 mm) — and where the floor stops a
            // fur strand's own lift into the skin, which the later rounds carry on (on Rue+ Yiggle Small 22 points, up to
            // 2.0 mm, the bodice 0.4; on Rue+ Yiggle Medium 28 points further than the bodice point nearest them, by up to
            // 6.7 mm): within 3 mm, or no further than the bodice moved anywhere, and 1 mm more.
            Assert.True(furWorst <= MathF.Max(bodiceWorst + 0.001f, 0.003f),
                        $"{label}: a visible fur point moved {furWorst * 1000f:F1} mm, the bodice at most {bodiceWorst * 1000f:F1}");
        }
    }

    /// <summary>Near-tip bodice vertices' sideways move (along the skin, not off it) between two refits: worst and median.</summary>
    private static string Tangential(ModelParts a, ModelParts b, List<string> parts)
    {
        var (left, right, _) = NippleClipMeasure.Tips(b);
        var moves = new List<float>();
        foreach (var part in NippleClipMeasure.Cloth(b).Where(p => parts.Contains(p.Label)))
            foreach (int v in part.Triangles.Distinct())
            {
                var pb = new Vector3(b.Positions[v * 3], b.Positions[v * 3 + 1], b.Positions[v * 3 + 2]);
                if (Vector3.Distance(pb, left) >= NippleClipMeasure.Reach && Vector3.Distance(pb, right) >= NippleClipMeasure.Reach) continue;
                var pa = new Vector3(a.Positions[v * 3], a.Positions[v * 3 + 1], a.Positions[v * 3 + 2]);
                var n = new Vector3(b.Normals[v * 3], b.Normals[v * 3 + 1], b.Normals[v * 3 + 2]);
                var d = pb - pa;
                if (n.LengthSquared() > 1e-12f) { n = Vector3.Normalize(n); d -= n * Vector3.Dot(d, n); }
                moves.Add(d.Length());
            }
        if (moves.Count == 0) return "none";
        moves.Sort();
        return $"worst {moves[^1] * 1000f:F1} mm, median {moves[moves.Count / 2] * 1000f:F1} mm over {moves.Count}";
    }

    [LocalDataFact(LocalData.SlayRideMod, LocalData.NeolitheMod, LocalData.RueMod, LocalData.UvMaps)]
    [Trait("Plan", "AC-bodice-nipple-clip-9")]
    public void Only_the_floors_reach_changes()
    {
        // Rue+ Yiggle Large with the floor on and off: what moves is the floor's doing; most of the garment never moves.
        var off = Refit(SlayRide, LocalData.Path(LocalData.NeolitheMod), SlayRideNippleClipLocalTests.MadeOn,
                        LocalData.Path(LocalData.RueMod), SlayRideNippleClipLocalTests.Rue("large"), "NoLayerFloor");
        var on = Refit(SlayRide, LocalData.Path(LocalData.NeolitheMod), SlayRideNippleClipLocalTests.MadeOn,
                       LocalData.Path(LocalData.RueMod), SlayRideNippleClipLocalTests.Rue("large"), "");
        // The floor's reach as the plan names it — the points it held and what the pass spreads from them — needs the
        // solve's own nodes; read here off the written model instead: what moved, by part, and how far from the nipples.
        var (left, right, _) = NippleClipMeasure.Tips(on);
        bool Moved(int v) => on.Positions[v * 3] != off.Positions[v * 3] || on.Positions[v * 3 + 1] != off.Positions[v * 3 + 1]
                             || on.Positions[v * 3 + 2] != off.Positions[v * 3 + 2];
        int changed = 0, total = 0;
        float lowest = float.MaxValue;
        foreach (var part in NippleClipMeasure.Cloth(on))
        {
            var verts = part.Triangles.Distinct().ToList();
            var moved = verts.Where(Moved).ToList();
            float far = moved.Count == 0 ? 0f : moved.Max(v =>
            {
                var p = new Vector3(on.Positions[v * 3], on.Positions[v * 3 + 1], on.Positions[v * 3 + 2]);
                return MathF.Min(Vector3.Distance(p, left), Vector3.Distance(p, right));
            });
            float low = moved.Count == 0 ? float.MaxValue : moved.Min(Height);
            float Height(int v) => on.Positions[v * 3 + 1];
            o.WriteLine($"  {part.Label}: {moved.Count} of {verts.Count} moved by the floor, the farthest {far * 1000f:F0} mm from a " +
                        $"nipple, the lowest at y {low:F3}");
            changed += moved.Count;
            total += verts.Count;
            lowest = MathF.Min(lowest, low);
        }
        o.WriteLine($"{changed} of {total} cloth vertices moved by the floor; nipple tips at y {left.Y:F3}");
        Assert.True(changed > 0, "the floor should have reached the bodice");
        Assert.True(changed * 2 <= total, $"{changed} of {total} cloth vertices moved: the floor reached too far");
        // The fur trim runs round the whole top edge, so the floor reaches the back as well as the bust; never the skirt.
        Assert.True(lowest >= left.Y - 0.12f, $"the floor moved cloth down at y {lowest:F3}, {(left.Y - lowest) * 1000f:F0} mm below the nipples");
    }

    /// <summary>Bodice triangles the floor may newly turn over on another body's big bust (it turned 1 on YAB+ Large).</summary>
    private const int BigBustBodiceSlack = 2;

    public static TheoryData<string, string, string, string, string, string> Others() => new()
    {
        // garment mod, garment rel, made-on body mod, its rel or auto, target body mod, target rel
        { LocalData.SlayRideMod, SlayRideNippleClipLocalTests.Garment, LocalData.NeolitheMod, SlayRideNippleClipLocalTests.MadeOn, Yab, YabLarge },
        { LocalData.SlayRideMod, SlayRideNippleClipLocalTests.Garment, LocalData.NeolitheMod, SlayRideNippleClipLocalTests.MadeOn, Bibo, BiboLarge },
        { Sirius, "size/Sirius/L/chara/equipment/e0154/model/c0201e0154_top.mdl", Yab, "auto", LocalData.RueMod, SlayRideNippleClipLocalTests.Rue("large") },
        // This Old Thing (cloth sunk ~4 mm in its own body) is not here: its refit renames the parts this measure lines
        // up, so it would measure nothing.
    };

    [LocalDataTheory(LocalData.SlayRideMod, LocalData.NeolitheMod, LocalData.RueMod, Yab, Bibo, Sirius, LocalData.UvMaps)]
    [MemberData(nameof(Others))]
    [Trait("Plan", "AC-bodice-nipple-clip-8")]
    [Trait("Plan", "EDGE-bodice-nipple-clip-9")]
    public void Layered_garments_and_big_busts_are_no_worse(string mod, string rel, string fromMod, string from, string toMod, string to)
    {
        string garment = Path.Combine(LocalData.Path(mod), rel);
        var original = ModelPartReader.Read(File.ReadAllBytes(garment))!;
        var off = Refit(garment, LocalData.Path(fromMod), from, LocalData.Path(toMod), to, "NoLayerFloor");
        var on = Refit(garment, LocalData.Path(fromMod), from, LocalData.Path(toMod), to, "");
        var onDepths = NippleClipMeasure.Measure(on).Deepest;
        // The cloth laid on the skin, where the nipple disc is read; none on a garment its author sank into the body
        // (This Old Thing's cloth sits ~4 mm inside its own), which is judged by its folds and layers alone.
        var parts = LaidOn(original).Where(onDepths.ContainsKey).ToList();   // the refit can rename what it swaps
        float depthOff = parts.Count == 0 ? 0f : NippleClipMeasure.Measure(off).Worst(parts) * 1000f;
        float depthOn = parts.Count == 0 ? 0f : NippleClipMeasure.Measure(on).Worst(parts) * 1000f;
        var turnedOff = NippleClipMeasure.TurnedOverByPart(original, off);
        var turnedOn = NippleClipMeasure.TurnedOverByPart(original, on);
        int invOff = Inversions(original, off), invOn = Inversions(original, on);
        o.WriteLine($"{Path.GetFileName(rel)} -> {to}: nipple disc {depthOff:F1} -> {depthOn:F1} mm; turned " +
                    $"{string.Join(" ", turnedOff.Select(kv => $"{kv.Key}:{kv.Value}->{turnedOn.GetValueOrDefault(kv.Key)}"))}; " +
                    $"layer inversions {invOff} -> {invOn}");
        Assert.True(depthOn <= depthOff + 0.5f, $"nipple disc {depthOn:F1} mm with the floor, {depthOff:F1} without");
        if (mod == LocalData.SlayRideMod)
        {
            // Slay Ride's only covers are its fur cards, rooted in the body: the floor keeps the bodice out of the breast
            // where the cards held it "behind" them, so those pairs count as inverted — what was fixed, not a layer broken.
            // Its folds near what the pin holds: on YAB+ Large the floor that took the disc from 18.6 to 3.1 mm turned one
            // more of the bodice's 10,304 triangles (22 to 23) — the pin's own sizes, Rue+ M and L, turn none more.
            Assert.True(turnedOn["1.1"] <= turnedOff["1.1"] + BigBustBodiceSlack,
                        $"bodice: {turnedOn["1.1"]} turned over with the floor, {turnedOff["1.1"]} without");
            Assert.True(turnedOn["1.3"] <= turnedOff["1.3"] + SlayRideNippleClipLocalTests.RollTurnSlack,
                        $"fur roll: {turnedOn["1.3"]} turned over with the floor, {turnedOff["1.3"]} without");
            return;
        }
        Assert.True(turnedOn.Values.Sum() <= turnedOff.Values.Sum(),
                    $"{turnedOn.Values.Sum()} turned over with the floor, {turnedOff.Values.Sum()} without");
        Assert.True(invOn <= invOff, $"{invOn} layer inversions with the floor, {invOff} without");
    }

    private const string Acacia = LocalData.Mods + ":Acacia - by Solona";

    /// <summary>Turned-over triangles the held rules may add to a layered garment away from the bust (5): Sirius L on Rue+
    /// Yiggle Large turned 19 more on its centre seam at the waist and lower back and 15 fewer elsewhere, net +4 — the
    /// laid-on and authored-through holds together (either off: 65, both off: 67, both on: 71). None near the bust.</summary>
    private const int LayeredTurnSlack = 5;

    public static TheoryData<string, string, string, string, string, string> Layered() => new()
    {
        // garment mod, garment rel, made-on body mod, its rel or auto, target body mod, target rel
        { Sirius, "size/Sirius/L/chara/equipment/e0154/model/c0201e0154_top.mdl", Yab, "auto", LocalData.RueMod, SlayRideNippleClipLocalTests.Rue("large") },
        { Acacia, "size/large/chara/equipment/e0118/model/c0201e0118_top.mdl", LocalData.NeolitheMod, "auto", LocalData.RueMod, SlayRideNippleClipLocalTests.Rue("large") },
        { Acacia, "size/large/chara/equipment/e0118/model/c0201e0118_top.mdl", LocalData.NeolitheMod, "auto", Yab, YabLarge },
    };

    /// <summary>
    /// Garments with real layers refit with every slay-ride-bust-clip rule on against the same refit with them off
    /// (<see cref="GenitalSwitchesTests.HeldRulesOff"/>): no more layer inversions, no more turned-over triangles within
    /// 90 mm of a nipple tip and at most <see cref="LayeredTurnSlack"/> more overall, the nipple disc no more than 0.5 mm
    /// deeper. Each row must be reached by the holds (laid-on nodes or held faces). Sirius has nothing rooted: the holds'
    /// gate; Acacia's top has 372 rooted triangles, so the rooted crossing and margin reach it too.
    /// </summary>
    [LocalDataTheory(LocalData.NeolitheMod, LocalData.RueMod, Yab, Sirius, Acacia, LocalData.UvMaps)]
    [MemberData(nameof(Layered))]
    [Trait("Plan", "AC-slay-ride-bust-clip-8")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-34")]
    public void Layered_garments_refit_as_1495_did_or_better(string mod, string rel, string fromMod, string from, string toMod, string to)
    {
        string garment = Path.Combine(LocalData.Path(mod), rel);
        var original = ModelPartReader.Read(File.ReadAllBytes(garment))!;
        var sets = BodyRetarget.Sets.From(original);
        int coveredCount = BodyRetarget.CoveredPoints(sets, BodyRetarget.GarmentCloth(original, sets),
                                                      BodyRetarget.FacesOneWay(original, sets)).Count;
        var off = Refit(garment, LocalData.Path(fromMod), from, LocalData.Path(toMod), to, GenitalSwitchesTests.HeldRulesOff);
        int laid = 0, held = 0, rootedTris = 0;
        BodyRetarget.HeldTrace.Value = r => { laid = Math.Max(laid, r.LaidOnNodes); held = Math.Max(held, r.HeldFaces); rootedTris = Math.Max(rootedTris, r.RootedTris); };
        ModelParts on;
        try { on = Refit(garment, LocalData.Path(fromMod), from, LocalData.Path(toMod), to, ""); }
        finally { BodyRetarget.HeldTrace.Value = null; }
        o.WriteLine($"   the held rules reach {laid} laid-on nodes, {held} held faces, {rootedTris} rooted triangles");
        Assert.True(laid + held > 0, "the held rules reach nothing here: the row guards nothing of them");
        var onDepths = NippleClipMeasure.Measure(on).Deepest;
        var parts = LaidOn(original).Where(onDepths.ContainsKey).ToList();
        float depthOff = parts.Count == 0 ? 0f : NippleClipMeasure.Measure(off).Worst(parts) * 1000f;
        float depthOn = parts.Count == 0 ? 0f : NippleClipMeasure.Measure(on).Worst(parts) * 1000f;
        int turnedOff = NippleClipMeasure.TurnedOverByPart(original, off).Values.Sum();
        int turnedOn = NippleClipMeasure.TurnedOverByPart(original, on).Values.Sum();
        int invOff = Inversions(original, off), invOn = Inversions(original, on);
        o.WriteLine($"{Path.GetFileName(rel)} -> {to}: {coveredCount} covered points; nipple disc {depthOff:F2} -> {depthOn:F2} mm; " +
                    $"turned {turnedOff} -> {turnedOn}; layer inversions {invOff} -> {invOn}");
        foreach (var (label, k, centre, depth) in NewlyTurned(original, off, on))
            o.WriteLine($"   newly turned: part {label} tri {k} at ({centre.X:F3}, {centre.Y:F3}, {centre.Z:F3}), authored {depth * 1000:F2} mm off the skin");
        Assert.True(coveredCount > 50, $"only {coveredCount} covered points: not a layered garment");
        Assert.True(invOn <= invOff, $"{invOn} layer inversions with the rules, {invOff} without");
        int nearOff = NippleClipMeasure.TurnedOverByPart(original, off, 0.09f).Values.Sum();
        int nearOn = NippleClipMeasure.TurnedOverByPart(original, on, 0.09f).Values.Sum();
        o.WriteLine($"   turned within 90 mm of a tip {nearOff} -> {nearOn}");
        Assert.True(nearOn <= nearOff, $"{nearOn} turned over near the tips with the rules, {nearOff} without");
        Assert.True(turnedOn <= turnedOff + LayeredTurnSlack, $"{turnedOn} turned over with the rules, {turnedOff} without");
        Assert.True(depthOn <= depthOff + 0.5f, $"nipple disc {depthOn:F2} mm with the rules, {depthOff:F2} without");
    }

    /// <summary>Cloth triangles turned over in <paramref name="on"/> but not <paramref name="off"/>: part, index, refit centre,
    /// and how far the authored triangle's centre stood off the authored model's own skin (negative: inside).</summary>
    private static IEnumerable<(string, int, Vector3, float)> NewlyTurned(ModelParts original, ModelParts off, ModelParts on)
    {
        Vector3 P(ModelParts m, int i) => new(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]);
        var skin = new BodySurface(original, 0.03f);
        var offParts = NippleClipMeasure.Cloth(off).ToDictionary(p => p.Label);
        var onParts = NippleClipMeasure.Cloth(on).ToDictionary(p => p.Label);
        foreach (var part in NippleClipMeasure.Cloth(original))
        {
            if (!offParts.TryGetValue(part.Label, out var a) || !onParts.TryGetValue(part.Label, out var b)) continue;
            if (a.Triangles.Length != part.Triangles.Length || b.Triangles.Length != part.Triangles.Length) continue;
            var t = part.Triangles;
            bool Turned(ModelParts m, int[] u, int k)
            {
                var n0 = Vector3.Cross(P(original, t[k + 1]) - P(original, t[k]), P(original, t[k + 2]) - P(original, t[k]));
                var n1 = Vector3.Cross(P(m, u[k + 1]) - P(m, u[k]), P(m, u[k + 2]) - P(m, u[k]));
                return n0.LengthSquared() >= 1e-16f && (n1.LengthSquared() < 1e-16f || Vector3.Dot(n0, n1) <= 0f);
            }
            for (int k = 0; k + 2 < t.Length; k += 3)
                if (Turned(on, b.Triangles, k) && !Turned(off, a.Triangles, k))
                {
                    var centre = (P(on, b.Triangles[k]) + P(on, b.Triangles[k + 1]) + P(on, b.Triangles[k + 2])) / 3f;
                    var authored = (P(original, t[k]) + P(original, t[k + 1]) + P(original, t[k + 2])) / 3f;
                    yield return (part.Label, k / 3, centre, SkinTuckSheet.Standoff(authored, skin));
                }
        }
    }

    /// <summary>Cloth points the author covered with another piece that ended in front of it (beyond touching).</summary>
    private static int Inversions(ModelParts original, ModelParts refit) => Inversions(original, refit, null).Real;

    /// <summary>
    /// Covered points left in front of their cover beyond touching, split by the cover: <c>Cards</c> when all three of its
    /// corners are rooted (<paramref name="rootedNode"/>, by the original's <see cref="BodyRetarget.Sets"/> nodes: the
    /// solver's own <see cref="BodyRetarget.FaceCheck.RootedNode"/>, as <see cref="SlayRideFaceTraceDiagnosticTests.RootedNodes"/>
    /// reads it), <c>Real</c> otherwise — and every cover when it is null.
    /// </summary>
    internal static (int Real, int Cards) Inversions(ModelParts original, ModelParts refit, bool[]? rootedNode)
    {
        var sets = BodyRetarget.Sets.From(original);
        var layered = BodyRetarget.GarmentCloth(original, sets);
        var covered = BodyRetarget.CoveredPoints(sets, layered, BodyRetarget.FacesOneWay(original, sets));
        var map = NippleClipMeasure.VertexMap(original, refit);
        var at = new Vector3[sets.NodeCount];
        var known = new bool[sets.NodeCount];
        for (int v = 0; v < original.Positions.Length / 3; v++)
        {
            int n = sets.NodeOf[v], w = map[v];
            if (known[n] || w < 0) continue;
            known[n] = true;
            at[n] = new Vector3(refit.Positions[w * 3], refit.Positions[w * 3 + 1], refit.Positions[w * 3 + 2]);
        }
        var card = rootedNode ?? new bool[sets.NodeCount];
        int real = 0, cards = 0;
        foreach (var c in covered)
        {
            if (!known[c.Node] || !known[c.A] || !known[c.B] || !known[c.C]) continue;
            var normal = Vector3.Cross(at[c.B] - at[c.A], at[c.C] - at[c.A]);
            if (normal.LengthSquared() < 1e-16f) continue;
            normal = Vector3.Normalize(normal) * c.Facing;
            var hit = at[c.A] * (1f - c.U - c.V) + at[c.B] * c.U + at[c.C] * c.V;
            if (Vector3.Dot(hit - at[c.Node], normal) >= -0.0002f) continue;   // beyond touching (LayerOrderTouching)
            if (card[c.A] && card[c.B] && card[c.C]) cards++; else real++;
        }
        return (real, cards);
    }

    /// <summary>The listed sizes' bodies, as the size set chose them (body mod, option label).</summary>
    internal static readonly (string Size, string BodyMod, string Option)[] ListedBodies =
    [
        ("Neolithe M", "Neolithe [ALL IN ONE]", "DEFAULT ALMOND · SFW Almond M"),
        ("Neolithe L", "Neolithe [ALL IN ONE]", "DEFAULT ALMOND · SFW Almond L"),
        ("Bibo S", "Bibo+", "Nude - Small"), ("Bibo M", "Bibo+", "Nude - Medium"), ("Bibo L", "Bibo+", "Nude - Large"),
        ("Rue S", "hs-Rue+-2.2.7-y0f", "None · Yiggle - Small"), ("Rue M", "hs-Rue+-2.2.7-y0f", "None · Yiggle - Medium"),
        ("Rue L", "hs-Rue+-2.2.7-y0f", "None · Yiggle - Large"),
        ("YAB S", "hs-Yet Another Body+-4.2.0-tmi", "None · Yiggle - Small"),
        ("YAB Buff S", "hs-Yet Another Body+-4.2.0-tmi", "None · Yiggle - Buff - Small"),
        ("Tre S", "hs-[YAS] Tre-5.5.3-8xB", "Omit · Small"),
        ("Rosaline Coconut", "hs-Rosaline-1.1.2-hM5N", "None · Coconut"),
    ];

    public static IEnumerable<object[]> ListedSizes() => ListedBodies.Select(b => new object[] { b.Size });

    [LocalDataTheory(LocalData.SlayRideMod, LocalData.NeolitheMod, LocalData.UvMaps)]
    [MemberData(nameof(ListedSizes))]
    [Trait("Plan", "AC-slay-ride-bust-clip-3")]
    [Trait("Plan", "AC-slay-ride-bust-clip-1")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-35")]
    public void The_automatic_refit_on_every_listed_size(string size)
    {
        // [AC-slay-ride-bust-clip-3] The automatic refit's path (the new body's skin in whole: --whole), rules on against
        // off: the whole bust's skin through the bodice, and the bodice and fur roll turned over.
        var (_, mod, option) = ListedBodies.Single(b => b.Size == size);
        string root = LocalData.Path(LocalData.Mods + ":" + mod);
        var catalog = BodySizeCatalog.Read(root);
        string rel = catalog.For("_top", "0201").First(o => o.Label == option).Rel;
        var original = ModelPartReader.Read(File.ReadAllBytes(SlayRide))!;
        var off = Refit(SlayRide, LocalData.Path(LocalData.NeolitheMod), SlayRideNippleClipLocalTests.MadeOn, root, rel,
                        GenitalSwitchesTests.HeldRulesOff);
        var on = Refit(SlayRide, LocalData.Path(LocalData.NeolitheMod), SlayRideNippleClipLocalTests.MadeOn, root, rel, "");
        var bustOff = NippleClipMeasure.BustScan(off, SlayRideBustScanDiagnosticTests.Bodice);
        var bustOn = NippleClipMeasure.BustScan(on, SlayRideBustScanDiagnosticTests.Bodice);
        var tOff = NippleClipMeasure.TurnedOverByPart(original, off);
        var tOn = NippleClipMeasure.TurnedOverByPart(original, on);
        o.WriteLine($"{size} whole: bust {bustOff.Worst * 1000:F3} -> {bustOn.Worst * 1000:F3} mm, >1 mm {bustOff.Over1mm} -> {bustOn.Over1mm}; " +
                    $"bodice {tOff["1.1"]} -> {tOn["1.1"]}, roll {tOff["1.3"]} -> {tOn["1.3"]}");
        // Measured 2026-12-02: every bust better (Neolithe L 2.409 -> 0.862 mm); the bodice +15 at most (Rue L 22 -> 37);
        // the roll +107 at most (Rue S, YAB S, YAB Buff S 664 -> 771), elsewhere -87 to +68.
        var (_, bar, over) = SlayRideBustDiagnosticTests.Listed.Single(l => l.Size == size);
        Assert.True(bustOn.Worst * 1000f < bar + 0.05f && bustOn.Over1mm <= over, $"{size}: bust {bustOn.Worst * 1000:F3} mm, {bustOn.Over1mm} > 1 mm");
        Assert.True(bustOn.Worst <= bustOff.Worst, $"{size}: bust deeper than before");
        Assert.True(tOn["1.1"] <= tOff["1.1"] + SlayRideNippleClipLocalTests.BodiceTurnSlack, $"{size}: bodice {tOff["1.1"]} -> {tOn["1.1"]}");
        Assert.True(tOn["1.3"] <= tOff["1.3"] + SlayRideNippleClipLocalTests.WholeRollTurnSlack, $"{size}: roll {tOff["1.3"]} -> {tOn["1.3"]}");
    }
}
