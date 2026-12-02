extern alias RefitCli;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// The hands going along with a top (see <see cref="RefitCore.HandsAlongPair"/>), on the real garments the bug was found
/// on: the Oversized Sweater's cuff went up to 3.8 mm into Neolithe's hands (186 points), and Lisa Garland's long-skirted
/// dress reaches the hand too. Each refit is made with and without the hands, through the production helper, and judged
/// against the hands it was paired with. The bounds are measured values plus a stated margin (plan
/// <c>top-hands-along</c>, Decision 18 and the AC-3 table): if one trips, find out why rather than raise it.
/// </summary>
[Trait("Speed", "Slow")]
public class HandsAlongLocalTests(ITestOutputHelper output)
{
    internal const string Sweater = LocalData.Mods + ":Oversized Sweater - by Solona";
    internal const string Lisa = LocalData.Mods + ":{Calibur} Silent Wardrobe - Lisa Garland";
    internal const string Bibo = LocalData.Mods + ":Bibo+";
    internal const string Neolithe = LocalData.Mods + ":Neolithe [ALL IN ONE]";
    internal const string Yab = LocalData.Mods + ":hs-Yet Another Body+-4.2.0-tmi";
    internal const string Rue = LocalData.Mods + ":hs-Rue+-2.2.7-y0f";
    private const string Race = "0201";

    private const string SweaterRel = "size/medium perky/chara/equipment/e0043/model/c0201e0043_top.mdl";
    private const string LisaRel =
        "p4/torso size & skirt length/torso large - long skirt w- clearance/chara/equipment/e9149/model/c0201e9149_top.mdl";

    private static Vector3 P(ModelParts m, int v) => new(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);

    private static Vector3 Moved(ModelParts m, BodyRetarget.Planned plan, int v)
    {
        var d = plan.Edit.DeltaAt(v);
        return P(m, v) + new Vector3(d.X, d.Y, d.Z);
    }

    private static List<int> ClothVerts(ModelParts m)
    {
        var seen = new HashSet<int>();
        foreach (var part in m.Parts.Where(p => p.Island < 0 && !SecondSkinWriter.IsBodySkinMaterial(p.Material)))
            foreach (int v in part.Triangles) seen.Add(v);
        return seen.OrderBy(v => v).ToList();
    }

    private static BodySurface Surface(ModelParts m)
    {
        var s = new BodySurface(m, BodySurface.CellFor(BodyRetarget.MeanEdgeOf(m)));
        return s.IsEmpty ? BodySurface.OfCloth(m, BodySurface.CellFor(BodyRetarget.MeanEdgeOf(m))) : s;
    }

    private static BodyOption Pick(BodySizeCatalog cat, string label)
        => cat.For("_top").FirstOrDefault(o => o.Label == label)
           ?? cat.For("_top").First(o => o.Label.Contains(label, StringComparison.OrdinalIgnoreCase));

    private static bool ForearmOrHand(string b) => BodyRetarget.IsHandBone(b) || b.StartsWith("j_ude_b_", StringComparison.Ordinal)
                                                   || b.StartsWith("n_hte_", StringComparison.Ordinal);

    private static bool FingerBone(string b) => BodyRetarget.IsHandBone(b) && !b.StartsWith("j_te_", StringComparison.Ordinal)
                                                && !b.StartsWith("iv_te_", StringComparison.Ordinal);

    // ── one refit, with and without the hands ─────────────────────────────────

    /// <summary>A garment and target pair, refit both ways through the Studio's arguments.</summary>
    internal sealed record Row(string Name, ModelParts Garment, byte[] Bytes, XivLiveMesh.SkinnedMesh Skin,
                               BodySurface SourceHand, ModelParts TargetChest, ModelParts TargetHands,
                               BodyRetarget.Planned Without, BodyRetarget.Planned With, (BodyOption From, BodyOption To) Hands,
                               BodyRetarget.SlotPair TopPair);

    private static readonly ConcurrentDictionary<string, Lazy<Row>> rows = new();

    /// <summary>Per row: weight bound (measured + 0.025) and how much deeper an author's tuck may go (measured + 0.5 mm).</summary>
    private static readonly Dictionary<string, (float Weight, float Tuck)> Bounds = new()
    {
        ["sweater → Neolithe"] = (0.18f, 0.0029f), ["sweater → YAB"] = (0.06f, 0.0012f), ["sweater → Rue"] = (0.06f, 0.0012f),
        ["lisa → Neolithe"] = (0.20f, 0.0029f), ["lisa → YAB"] = (0.11f, 0.0012f), ["lisa → Rue"] = (0.11f, 0.0012f),
    };

    private static (string Mod, string Label) TargetOf(string body) => body switch
    {
        "Neolithe" => (Neolithe, "DEFAULT · NSFW M"),
        "YAB" => (Yab, "None · Yiggle - Medium"),
        _ => (Rue, "None · Yiggle - Medium"),
    };

    internal static Row RowFor(string garment, string body) => rows.GetOrAdd(garment + " → " + body, key => new Lazy<Row>(() =>
    {
        var bibo = BodySizeCatalog.Read(LocalData.Path(Bibo));
        var bytes = File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(
            LocalData.Path(garment == "sweater" ? Sweater : Lisa), garment == "sweater" ? SweaterRel : LisaRel));
        var parts = ModelPartReader.Read(bytes)!;
        var skin = ModelSkinReader.Read(bytes, null, null)!;
        BodyOption from;
        if (garment == "sweater") from = Pick(bibo, "Perky - Medium");
        else
        {
            var bones = new HashSet<string>(SecondSkinWriter.Parse(bytes).BoneNames, StringComparer.Ordinal);
            from = BodySizeMatch.Rank(parts, bibo.For("_top"), bibo.PathOf, bones).Best!.Value.Option;
        }
        var (mod, label) = TargetOf(body);
        var target = BodySizeCatalog.Read(LocalData.Path(mod));
        var to = Pick(target, label);
        Assert.Null(BodyRetarget.BuildPair("_top", bibo.PathOf(from), target.PathOf(to), "_top", false, null, null, null,
                                           out var top));
        var notes = new List<string>();
        Assert.True(RefitCore.HandsAlongPair("_top", RefitCore.ClothReachesHands(parts, bytes), RefitCore.AskedSlots("_top", [], []),
                                             LocalData.Path(Bibo), bibo, from, LocalData.Path(mod), target, to, Race, false,
                                             RefitCore.MaskOf(LocalData.Path(Bibo), bibo, RefitCore.HandsSlot, null),
                                             RefitCore.MaskOf(LocalData.Path(mod), target, RefitCore.HandsSlot, null,
                                                              RefitCore.RaceNumber(Race)),
                                             null, notes.Add, out var hands, out var picked), string.Join("; ", notes));
        var sourceHand = Surface(ModelPartReader.Read(File.ReadAllBytes(bibo.PathOf(picked!.Value.From)))!);
        var targetHands = ModelPartReader.Read(File.ReadAllBytes(target.PathOf(picked.Value.To)))!;
        return new Row(key, parts, bytes, skin, sourceHand, ModelPartReader.Read(File.ReadAllBytes(target.PathOf(to)))!,
                       targetHands, Studio(parts, bytes, [top]), Studio(parts, bytes, [top, hands]), picked.Value, top);
    })).Value;

    private static BodyRetarget.Planned Studio(ModelParts garment, byte[] bytes, List<BodyRetarget.SlotPair> pairs)
    {
        var pieces = RefitCore.ShapePieces(garment, RefitCore.DefaultKeepShape(garment), out _);
        var rule = RetargetInputs.StudioSkin(replaceSkin: true, cutHidden: true, clearBody: false, gameGear: false, "_top", false);
        return RetargetInputs.StudioPlan(garment, bytes, pairs, "_top", new HashSet<int>(), true, true, rule, true, pieces,
                                         false, true);
    }

    private static List<int> Cuff(Row r)
        => ClothVerts(r.Garment).Where(v => BodyRetarget.EndShareOf(r.Skin, v, BodyRetarget.IsHandBone) >= BodyRetarget.EndShare)
                                .ToList();

    /// <summary>Distances off a hand of the points within 30 mm of it and outside; how many are inside, and how deep.</summary>
    private static (List<float> Out, int Inside, float Deep) Gaps(IEnumerable<Vector3> pts, BodySurface hand)
    {
        var outs = new List<float>();
        int inside = 0;
        float deep = 0f;
        foreach (var p in pts)
        {
            if (!hand.Nearest(p, 0.03f, out var h)) continue;
            if (Vector3.Dot(p - h.Point, h.Normal) < 0f) { inside++; deep = MathF.Max(deep, h.Distance); }
            else outs.Add(h.Distance);
        }
        return (outs, inside, deep);
    }

    private static float Pct(List<float> xs, float q)
    {
        var o = xs.OrderBy(x => x).ToList();
        return o[Math.Min(o.Count - 1, (int)(q * o.Count))];
    }

    // ── AC-1 ──────────────────────────────────────────────────────────────────

    [LocalDataFact(Sweater, Bibo, Neolithe)]
    [Trait("Plan", "AC-top-hands-along-1")]
    [Trait("Plan", "EDGE-top-hands-along-18")]
    public void Sweater_cuff_stays_out_of_Neolithes_hands()
    {
        // [AC-top-hands-along-1] Bibo+ "Perky - Medium" onto Neolithe "DEFAULT · NSFW M", with Neolithe's real hand masks
        // [EDGE-top-hands-along-18]: through the Studio's arguments (RowFor) and the size set's (BodyRetarget.Plan).
        var r = RowFor("sweater", "Neolithe");
        output.WriteLine($"hands along: {r.Hands.From.Rel} -> {r.Hands.To.Rel}");
        var hand = Surface(r.TargetHands);
        var cloth = ClothVerts(r.Garment);
        var before = Gaps(cloth.Where(v => MathF.Abs(P(r.Garment, v).X) >= 0.25f).Select(v => Moved(r.Garment, r.Without, v)), hand);
        Assert.True(before.Inside > 0, "the bug no longer shows without the hands: the fixture moved");

        var source = Gaps(cloth.Where(v => MathF.Abs(P(r.Garment, v).X) >= 0.25f).Select(v => P(r.Garment, v)), r.SourceHand);
        int sourceNear = source.Out.Count(d => d < 0.001f);

        var studio = Gaps(cloth.Where(v => MathF.Abs(P(r.Garment, v).X) >= 0.25f).Select(v => Moved(r.Garment, r.With, v)), hand);
        output.WriteLine($"Studio: inside {before.Inside} -> {studio.Inside} (deep {studio.Deep * 1000f:F2} mm); within 1 mm "
                         + $"{studio.Out.Count(d => d < 0.001f)} (source {sourceNear})");
        Assert.Equal(0, studio.Inside);
        Assert.True(studio.Out.Count(d => d < 0.001f) <= Math.Max(sourceNear, 17));

        var neo = BodySizeCatalog.Read(LocalData.Path(Neolithe));
        var bibo = BodySizeCatalog.Read(LocalData.Path(Bibo));
        Assert.True(RefitCore.HandsAlongPair("_top", true, RefitCore.AskedSlots("_top", [], []), LocalData.Path(Bibo), bibo,
                                             Pick(bibo, "Perky - Medium"), LocalData.Path(Neolithe), neo,
                                             Pick(neo, "DEFAULT · NSFW M"), Race, false,
                                             RefitCore.MaskOf(LocalData.Path(Bibo), bibo, RefitCore.HandsSlot, null),
                                             RefitCore.MaskOf(LocalData.Path(Neolithe), neo, RefitCore.HandsSlot, null,
                                                              RefitCore.RaceNumber(Race)), null, _ => { },
                                             out var hands, out _));
        var sizeSet = BodyRetarget.Plan(r.Garment, r.Bytes, [r.TopPair, hands], "_top", held: new HashSet<int>(),
                                        replaceSkin: true, acrossBodies: true, clearBody: false, cutHidden: true,
                                        keepShape: RefitCore.ShapePieces(r.Garment, RefitCore.DefaultKeepShape(r.Garment), out _));
        var set = Gaps(cloth.Where(v => MathF.Abs(P(r.Garment, v).X) >= 0.25f).Select(v => Moved(r.Garment, sizeSet, v)), hand);
        output.WriteLine($"size set: inside {set.Inside}; within 1 mm {set.Out.Count(d => d < 0.001f)}");
        Assert.Equal(0, set.Inside);
        Assert.True(set.Out.Count(d => d < 0.001f) <= Math.Max(sourceNear, 17));
    }

    [LocalDataFact(Sweater, Bibo, Neolithe)]
    [Trait("Plan", "AC-top-hands-along-1")]
    public void Cli_refit_takes_the_hands_along()
    {
        // [AC-top-hands-along-1] The CLI pairs the same hands, says so, and its model keeps the cuff out of them; with
        // --no-hands it is today's refit, cuff and all.
        var bibo = BodySizeCatalog.Read(LocalData.Path(Bibo));
        var neo = BodySizeCatalog.Read(LocalData.Path(Neolithe));
        var r = RowFor("sweater", "Neolithe");
        var hand = Surface(r.TargetHands);
        string garmentPath = BodySizeCatalog.ResolveCaseInsensitive(LocalData.Path(Sweater), SweaterRel);
        foreach (bool noHands in new[] { false, true })
        {
            string outDir = Path.Combine(Path.GetTempPath(), "proteus-hands-cli-" + Guid.NewGuid().ToString("N"));
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var console = Console.Out;
            Console.SetOut(stdout);
            int exit;
            try
            {
                string[] args =
                [
                    "--garment", garmentPath, "--from-root", LocalData.Path(Bibo), "--body-root", LocalData.Path(Neolithe),
                    "--from", Pick(bibo, "Perky - Medium").Rel, "--to", Pick(neo, "DEFAULT · NSFW M").Rel + "=M",
                    "--out-dir", outDir, "--whole", .. noHands ? new[] { "--no-hands" } : [],
                ];
                exit = RefitCli::Proteus.Refit.Program.Dispatch(args, stdout, stderr);
            }
            finally { Console.SetOut(console); }
            try
            {
                Assert.True(exit == 0, stderr.ToString());
                var size = Assert.Single(JsonNode.Parse(stdout.ToString())!["sizes"]!.AsArray())!;
                output.WriteLine($"{(noHands ? "--no-hands" : "default")}: hands {size["hands"]?.ToJsonString()} note {size["handsNote"]}");
                var made = ModelPartReader.Read(File.ReadAllBytes((string)size["written"]!))!;
                var cuff = ClothVerts(made).Where(v => MathF.Abs(P(made, v).X) >= 0.25f).Select(v => P(made, v));
                int inside = Gaps(cuff, hand).Inside;
                if (noHands)
                {
                    Assert.Null(size["hands"]);
                    Assert.True(inside > 0);
                }
                else
                {
                    Assert.Equal(r.Hands.From.Rel, (string?)size["hands"]!["from"]);
                    Assert.Equal(r.Hands.To.Rel, (string?)size["hands"]!["to"]);
                    Assert.Null(size["handsNote"]);
                    Assert.Equal(0, inside);
                }
            }
            finally
            {
                if (Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true);
            }
        }
    }

    // ── AC-3 ──────────────────────────────────────────────────────────────────

    public static TheoryData<string, string> Refits => new()
    {
        { "sweater", "Neolithe" }, { "sweater", "YAB" }, { "sweater", "Rue" },
        { "lisa", "Neolithe" }, { "lisa", "YAB" }, { "lisa", "Rue" },
    };

    [LocalDataTheory(Sweater, Lisa, Bibo, Neolithe, Yab, Rue)]
    [MemberData(nameof(Refits))]
    [Trait("Plan", "AC-top-hands-along-3")]
    [Trait("Plan", "EDGE-top-hands-along-15")]
    [Trait("Plan", "EDGE-top-hands-along-26")]
    public void Long_sleeved_tops_change_only_at_the_hand(string garment, string body)
    {
        // [AC-top-hands-along-3] [EDGE-top-hands-along-15] the author's tucks (Lisa's 14.9 mm one) kept, not dragged out.
        var r = RowFor(garment, body);
        var bound = Bounds[r.Name];
        if (body == "YAB") AssertYas();
        int n = r.Garment.Positions.Length / 3;

        // Containment: nothing without forearm or hand weight moves; nothing on the torso; every change near the hands.
        var newHand = Surface(r.TargetHands);
        float far = 0f, torso = 0f, reach = 0f;
        for (int v = 0; v < n; v++)
        {
            float d = Vector3.Distance(Moved(r.Garment, r.With, v), Moved(r.Garment, r.Without, v));
            if (d <= 0.00005f) continue;
            if (BodyRetarget.EndShareOf(r.Skin, v, ForearmOrHand) < 0.01f) far = MathF.Max(far, d);
            if (MathF.Abs(P(r.Garment, v).X) < 0.30f) torso = MathF.Max(torso, d);
            reach = MathF.Max(reach, newHand.Nearest(Moved(r.Garment, r.With, v), 0.5f, out var h) ? h.Distance : 0.5f);
        }
        output.WriteLine($"{r.Name}: no forearm/hand weight {far * 1000f:F3} mm; |x| < 0.30 {torso * 1000f:F3} mm; farthest change {reach * 1000f:F0} mm from the hand");
        Assert.True(far <= 0.00005f, $"{far * 1000f:F3} mm");
        Assert.True(torso <= 0.00005f, $"{torso * 1000f:F3} mm");
        Assert.True(reach <= BodyRetarget.FarBand, $"{reach * 1000f:F0} mm");

        // The cuff's gap to the new hands, against the source's to Bibo+'s.
        var cuff = Cuff(r);
        var src = Gaps(cuff.Select(v => P(r.Garment, v)), r.SourceHand);
        var with = Gaps(cuff.Select(v => Moved(r.Garment, r.With, v)), newHand);
        output.WriteLine($"   gap p50/p95: source {Pct(src.Out, 0.5f) * 1000f:F2}/{Pct(src.Out, 0.95f) * 1000f:F2}, "
                         + $"with {Pct(with.Out, 0.5f) * 1000f:F2}/{Pct(with.Out, 0.95f) * 1000f:F2} mm");
        Assert.True(Pct(with.Out, 0.5f) <= Pct(src.Out, 0.5f) + 0.0005f);
        Assert.True(Pct(with.Out, 0.95f) <= Pct(src.Out, 0.95f) + 0.0005f);

        // Per point: new clips and deeper tucks; points on the hand's open wrist ring rechecked against the chest.
        var handEdges = BodyRetarget.SkinEdges.Of(r.TargetHands);
        var chest = Surface(r.TargetChest);
        var chestEdges = BodyRetarget.SkinEdges.Of(r.TargetChest);
        var oldChest = new BodySurface(r.TopPair.Correspondence.Source, BodySurface.CellFor(0.01f));
        int Ring(BodyRetarget.Planned plan, out int undecided, List<string>? fails)
        {
            int ring = 0;
            undecided = 0;
            foreach (int v in cuff)
            {
                var q = Moved(r.Garment, plan, v);
                var p0 = P(r.Garment, v);
                if (!newHand.Nearest(q, 0.03f, out var hq) || Vector3.Dot(q - hq.Point, hq.Normal) >= 0f) continue;
                bool wasIn = r.SourceHand.Nearest(p0, 0.03f, out var h0) && Vector3.Dot(p0 - h0.Point, h0.Normal) < 0f;
                if (!(handEdges.OnBoundary(hq.A) || handEdges.OnBoundary(hq.B) || handEdges.OnBoundary(hq.C)))
                {
                    if (fails == null) continue;
                    if (!wasIn && hq.Distance > 0.00025f) fails.Add($"new clip v{v} {hq.Distance * 1000f:F2} mm");
                    if (wasIn && hq.Distance > h0.Distance + bound.Tuck)
                        fails.Add($"tuck v{v} {h0.Distance * 1000f:F2} -> {hq.Distance * 1000f:F2} mm");
                    continue;
                }
                ring++;
                // No chest within 50 mm to judge it by: as undecided as one on both open edges.
                bool nearChest = chest.Nearest(q, 0.05f, out var hc);
                if (!nearChest || chestEdges.OnBoundary(hc.A) || chestEdges.OnBoundary(hc.B) || chestEdges.OnBoundary(hc.C))
                {
                    undecided++;
                    output.WriteLine($"   open ring v{v}: hand {-hq.Distance * 1000f:F2} mm, new chest "
                                     + (nearChest ? $"{Vector3.Dot(q - hc.Point, hc.Normal) * 1000f:F2} mm" : "none within 50 mm"));
                    continue;
                }
                if (fails == null) continue;
                float signed = Vector3.Dot(q - hc.Point, hc.Normal);
                bool wasInChest = oldChest.Nearest(p0, 0.05f, out var ho) && Vector3.Dot(p0 - ho.Point, ho.Normal) < 0f;
                if (!wasInChest && signed < -0.00025f) fails.Add($"ring v{v} {-signed * 1000f:F2} mm into the chest");
                if (wasInChest && -signed > ho.Distance + 0.0005f) fails.Add($"ring tuck v{v} deeper into the chest");
            }
            return ring;
        }
        var fails = new List<string>();
        int ringWith = Ring(r.With, out int undecided, fails);
        int ringWithout = Ring(r.Without, out _, null);
        output.WriteLine($"   open-ring points with {ringWith} without {ringWithout}; undecided {undecided}");
        Assert.True(fails.Count == 0, string.Join("\n", fails));
        Assert.True(ringWith <= ringWithout + 3, $"{ringWith} against {ringWithout}");
        Assert.True(undecided <= 3, $"{undecided}");

        // Edges at the cuff: neither stretched nor shrunk much.
        var cuffSet = new HashSet<int>(cuff);
        float grow = 0f, shrink = 0f;
        foreach (var part in r.Garment.Parts.Where(p => p.Island < 0 && !SecondSkinWriter.IsBodySkinMaterial(p.Material)))
            for (int t = 0; t + 2 < part.Triangles.Length; t += 3)
                for (int e = 0; e < 3; e++)
                {
                    int a = part.Triangles[t + e], b = part.Triangles[t + (e + 1) % 3];
                    if (!cuffSet.Contains(a) && !cuffSet.Contains(b)) continue;
                    float l0 = Vector3.Distance(P(r.Garment, a), P(r.Garment, b));
                    float l1 = Vector3.Distance(Moved(r.Garment, r.With, a), Moved(r.Garment, r.With, b));
                    grow = MathF.Max(grow, l1 - l0);
                    shrink = MathF.Max(shrink, l0 - l1);
                }
        output.WriteLine($"   cuff edges: stretch {grow * 1000f:F2} shrink {shrink * 1000f:F2} mm; folded {r.Without.Report.Folded} -> {r.With.Report.Folded}");
        Assert.True(grow <= 0.0035f, $"{grow * 1000f:F2} mm");
        Assert.True(shrink <= 0.0045f, $"{shrink * 1000f:F2} mm");
        Assert.True(r.With.Report.Folded <= r.Without.Report.Folded);
    }

    private static void AssertYas()
    {
        // [EDGE-top-hands-along-26] YAB's Yiggle M is itself YAS-rigged: the YAS case is covered.
        var yab = BodySizeCatalog.Read(LocalData.Path(Yab));
        var m = Pick(yab, "None · Yiggle - Medium");
        var found = YasVersion.Find(yab.For("_top"), m, "_top",
                                    o => SecondSkinWriter.Parse(File.ReadAllBytes(yab.PathOf(o))).BoneNames.ToList());
        Assert.Equal(YasVersion.Kind.PickedIsYas, found.Kind);
    }

    [LocalDataTheory(Sweater, Lisa, Bibo, Neolithe, Yab, Rue)]
    [MemberData(nameof(Refits))]
    [Trait("Plan", "AC-top-hands-along-3")]
    public void Hands_never_feed_the_weights(string garment, string body)
    {
        // [AC-top-hands-along-3] The weights come out as the move alone makes them: no finger bones from the hands.
        var r = RowFor(garment, body);
        if (body == "YAB") AssertYas();
        float bound = Bounds[r.Name].Weight;
        var with = ModelSkinReader.Read(r.With.Model, null, null)!;
        var without = ModelSkinReader.Read(r.Without.Model, null, null)!;
        Assert.Equal(without.VertexCount, with.VertexCount);
        var cloth = ClothVerts(ModelPartReader.Read(r.Without.Model)!);
        float worst = 0f, worstFar = 0f;
        int fingersWith = 0, fingersWithout = 0;
        foreach (int v in cloth)
        {
            var a = BodyRetarget.Influences(without, v).GroupBy(t => t.Bone).ToDictionary(g => g.Key, g => g.Sum(t => t.W));
            var b = BodyRetarget.Influences(with, v).GroupBy(t => t.Bone).ToDictionary(g => g.Key, g => g.Sum(t => t.W));
            float sa = MathF.Max(a.Values.Sum(), 1e-6f), sb = MathF.Max(b.Values.Sum(), 1e-6f);
            float w = a.Keys.Union(b.Keys).Select(k => MathF.Abs(a.GetValueOrDefault(k) / sa - b.GetValueOrDefault(k) / sb))
                       .DefaultIfEmpty(0f).Max();
            worst = MathF.Max(worst, w);
            if (BodyRetarget.EndShareOf(without, v, ForearmOrHand) < 0.01f) worstFar = MathF.Max(worstFar, w);
            if (BodyRetarget.EndShareOf(without, v, FingerBone) > 0.05f) fingersWithout++;
            if (BodyRetarget.EndShareOf(with, v, FingerBone) > 0.05f) fingersWith++;
        }
        output.WriteLine($"{r.Name}: worst bone share change {worst:F3} (bound {bound:F3}); without forearm/hand {worstFar:F3}; "
                         + $"finger-weighted cloth {fingersWithout} -> {fingersWith}");
        Assert.True(worstFar <= 0.01f, $"{worstFar:F3}");
        Assert.True(worst <= bound, $"{worst:F3}");
        Assert.True(fingersWith <= fingersWithout, $"{fingersWithout} -> {fingersWith}");
    }
}
