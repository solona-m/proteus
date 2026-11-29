using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The bust bones a refit must not leave the garment on (see <c>BodyRetarget.LostBones</c>): skin and cloth on the same
/// bust bones, <c>iv_c_mune</c> (YAS) or <c>j_mune</c> (plain), whatever the old body was.
/// </summary>
public class BodyRetargetLostBonesTests
{
    private const string Skin = "/mt_c0201b0001_bibo.mtrl";
    private const string Cloth = "/mt_c0201e6125_top_a.mtrl";

    private static readonly (string, float)[] Yas = [("iv_c_mune_l", 1f)];
    private static readonly (string, float)[] Plain = [("j_mune_l", 1f)];

    private static byte[] Body(params (string, float)[] weights) => BodyAt(0f, weights);

    private static byte[] BodyAt(float x, params (string, float)[] weights)
        => SyntheticModel.Build([], new SyntheticModel.Mesh(Skin, new SyntheticModel.Sub(0, TrianglesPerIsland: 3,
                                                                                         OffsetX: x, Weights: weights)));

    private static BodyRetarget.SlotPair Pair(byte[] source, byte[] target, string slot = "_top")
    {
        var t = ModelPartReader.Read(target)!;
        Assert.True(IdentityCorrespondence.TryBuild(t, t, "chest", out var built, out string why), why);
        return new BodyRetarget.SlotPair(slot, built!, t, target, source);
    }

    private static SyntheticModel.Sub ClothAt(float z, params (string, float)[] weights)
        => new(0, TrianglesPerIsland: 3, OffsetZ: z, Weights: weights);

    private static List<(string Bone, float W)>[] Weights(byte[] mdl)
    {
        var skin = ModelSkinReader.Read(mdl, null, null)!;
        var all = new List<(string, float)>[skin.VertexCount];
        for (int v = 0; v < skin.VertexCount; v++)
        {
            all[v] = [];
            for (int k = 0; k < XivLiveMesh.SkinnedMesh.MaxInfluences; k++)
            {
                float w = skin.BoneWeights[v * 8 + k];
                if (w > 0f) all[v].Add((skin.BoneNames[skin.BoneIndices[v * 8 + k]], w));
            }
        }
        return all;
    }

    private static int[] VerticesOf(byte[] mdl, string material, int sub)
        => ModelPartReader.Read(mdl)!.Parts.Where(p => p.Island < 0 && p.Material == material)
                                          .ElementAt(sub).Triangles.Distinct().ToArray();

    /// <summary>The plan's weight for <paramref name="bone"/> on vertex <paramref name="v"/> (the part reader's numbering,
    /// in mesh <paramref name="mesh"/>), as planned, or as authored where the plan leaves it.</summary>
    private static float PlannedOn(BodyRetarget.WeightPlan? plan, byte[] garment, int mesh, int v, string bone)
    {
        var span = ModelPartReader.Read(garment)!.MeshSpans.Single(s => s.Mesh == mesh);
        var w = plan?.For(mesh)?[v - span.BaseVertex];
        if (w != null) return w.Where(i => i.Bone == bone).Sum(i => i.W);
        return Weights(garment)[v].Where(i => i.Bone == bone).Sum(i => i.W);
    }

    private static void AssertSane(byte[] rebuilt)
    {
        Assert.NotNull(ModelPartReader.Read(rebuilt));
        foreach (var w in Weights(rebuilt))
        {
            Assert.True(w.Count <= 8);
            if (w.Count > 0) Assert.Equal(1f, w.Sum(i => i.W), 2);
        }
    }

    // ── the map ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-5")]
    [Trait("Plan", "EDGE-yas-version-bust-13")]
    public void LostBustMoves_is_asymmetric_and_only_the_four_bones()
    {
        // [AC-yas-version-bust-5] [EDGE-yas-version-bust-13]
        HashSet<string> S(params string[] b) => new(b, StringComparer.Ordinal);
        var carried = new[] { "iv_c_mune_l", "iv_c_mune_r", "j_mune_l", "iv_kyokin_phys_l", "iv_mune_x", "iv_shiri_l" };

        var toPlain = BodyRetarget.LostBustMoves(carried, S("j_mune_l"), S("j_mune_l", "j_mune_r", "j_kosi"));
        Assert.Equal("j_mune_l", toPlain.Forward["iv_c_mune_l"]);
        Assert.Equal("j_mune_r", toPlain.Forward["iv_c_mune_r"]);
        Assert.Empty(toPlain.Reverse);                                         // the new body weights j_mune

        var toYas = BodyRetarget.LostBustMoves(carried, S("j_mune_l"), S("iv_c_mune_l", "iv_c_mune_r"));
        Assert.Empty(toYas.Forward);                                          // the new body weights iv_c_mune
        Assert.Equal("iv_c_mune_l", toYas.Reverse["j_mune_l"]);

        // Reverse only off an old body that weighted j_mune: never YAS to YAS.
        var yasToYas = BodyRetarget.LostBustMoves(carried, S("iv_c_mune_l"), S("iv_c_mune_l", "iv_c_mune_r"));
        Assert.Empty(yasToYas.Reverse);
        Assert.Equal(["j_mune_l"], yasToYas.Unmoved);

        // A legs-only new body weights neither: nothing to move onto.
        Assert.False(BodyRetarget.LostBustMoves(carried, S("j_mune_l"), S("j_asi_a_l", "j_kosi")).Any);

        foreach (var map in new[] { toPlain, toYas, yasToYas })
            Assert.All(map.Forward.Concat(map.Reverse), m =>
            {
                Assert.Contains(m.Key, BodyRetarget.BustTwins.Keys);
                Assert.Equal(BodyRetarget.BustTwins[m.Key], m.Value);
                Assert.NotEqual(m.Key, m.Value);
            });
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-15")]
    public void Both_bust_bones_on_one_vertex_merge_within_eight()
    {
        // [EDGE-yas-version-bust-15]
        var w = new List<(string, float)>
        {
            ("iv_c_mune_l", 0.3f), ("j_mune_l", 0.2f), ("j_kosi", 0.1f), ("j_sebo_c", 0.1f),
            ("j_sebo_b", 0.1f), ("j_sk_a", 0.1f), ("j_sk_b", 0.05f), ("j_sk_c", 0.05f),
        };
        var moved = BodyRetarget.ApplyMoves(w, new Dictionary<string, string> { ["iv_c_mune_l"] = "j_mune_l" });

        Assert.Equal(7, moved.Length);
        Assert.Equal(("j_mune_l", 0.5f), (moved[0].Bone, MathF.Round(moved[0].W, 4)));
        Assert.Equal(1f, moved.Sum(i => i.W), 4);
        Assert.DoesNotContain(moved, i => i.Bone == "iv_c_mune_l");
    }

    // ── through the weight pass ────────────────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-5")]
    [Trait("Plan", "EDGE-yas-version-bust-16")]
    public void Yas_cloth_onto_a_plain_body_moves_iv_c_mune_to_j_mune()
    {
        // [AC-yas-version-bust-5] [EDGE-yas-version-bust-16] On the skin, 3 cm off (faded), half a metre off (out of
        // reach), and weighted more than the old body would give: none keeps iv_c_mune.
        var source = Body(Yas);
        var target = Body(Plain);
        var garment = SyntheticModel.Build([],
            new SyntheticModel.Mesh(Skin, new SyntheticModel.Sub(0, TrianglesPerIsland: 3, Weights: Yas)),
            new SyntheticModel.Mesh(Cloth, ClothAt(0.001f, Yas), ClothAt(0.03f, Yas), ClothAt(0.5f, Yas),
                                    ClothAt(0.001f, ("iv_c_mune_l", 0.8f), ("j_kosi", 0.2f))));
        var pairs = new[] { Pair(source, target) };

        var plan = BodyRetarget.PlanWeights(garment, pairs, acrossBodies: true)!;
        Assert.Equal("j_mune_l", plan.BustMoves!["iv_c_mune_l"]);
        var rebuilt = BodyRetarget.Rebuild(garment, pairs, swapSkin: false, plan, out _, acrossBodies: true)!;

        Assert.DoesNotContain(Weights(rebuilt).SelectMany(w => w), i => i.Bone.StartsWith("iv_c_mune", StringComparison.Ordinal));
        foreach (int v in VerticesOf(garment, Cloth, 2)) Assert.Equal(1f, Weights(rebuilt)[v].Single(i => i.Bone == "j_mune_l").W, 3);
        AssertSane(rebuilt);

        // Without the pass the cloth out of reach keeps the author's bone: the test sees the defect.
        var without = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoLostBoneMoves: true),
                                              () => BodyRetarget.PlanWeights(garment, pairs, acrossBodies: true));
        Assert.Contains(VerticesOf(garment, Cloth, 2), v => PlannedOn(without, garment, 1, v, "iv_c_mune_l") > 0f);
    }

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-5")]
    public void Plain_cloth_onto_a_yas_body_moves_j_mune_to_iv_c_mune()
    {
        // [AC-yas-version-bust-5]
        var pairs = new[] { Pair(Body(Plain), Body(Yas)) };
        var garment = SyntheticModel.Build([],
            new SyntheticModel.Mesh(Cloth, ClothAt(0.001f, Plain), ClothAt(0.5f, Plain)));

        var plan = BodyRetarget.PlanWeights(garment, pairs, acrossBodies: true)!;
        Assert.Equal("iv_c_mune_l", plan.BustMoves!["j_mune_l"]);
        var rebuilt = BodyRetarget.Rebuild(garment, pairs, swapSkin: false, plan, out _, acrossBodies: true)!;

        Assert.DoesNotContain(Weights(rebuilt).SelectMany(w => w), i => i.Bone == "j_mune_l");
        AssertSane(rebuilt);
    }

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-5")]
    [Trait("Plan", "EDGE-yas-version-bust-31")]
    public void Yas_cloth_carrying_j_mune_onto_a_yas_body_is_untouched()
    {
        // [AC-yas-version-bust-5] [EDGE-yas-version-bust-31] Neither YAS body weights j_mune; the author's is valid.
        var pairs = new[] { Pair(Body(Yas), Body(("iv_c_mune_l", 0.9f), ("j_sebo_c", 0.1f))) };
        var garment = SyntheticModel.Build([],
            new SyntheticModel.Mesh(Cloth, ClothAt(0.5f, ("iv_c_mune_l", 0.6f), ("j_mune_l", 0.4f))));

        var plan = BodyRetarget.PlanWeights(garment, pairs, acrossBodies: true);

        Assert.Equal(0, plan?.BustMoved ?? 0);
        Assert.All(VerticesOf(garment, Cloth, 0), v => Assert.Equal(0.4f, PlannedOn(plan, garment, 0, v, "j_mune_l"), 3));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-13")]
    public void No_counterpart_or_non_bust_bones_are_untouched()
    {
        // [EDGE-yas-version-bust-13] Pecs, buttocks, thigh physics: never moved by this, the new body weighting none.
        var pairs = new[] { Pair(Body(("j_kosi", 1f)), Body(("j_kosi", 0.5f), ("j_sebo_c", 0.5f))) };
        (string, float)[] own = [("iv_kyokin_phys_l", 0.4f), ("iv_shiri_l", 0.3f), ("iv_c_mune_l", 0.3f)];
        var garment = SyntheticModel.Build([], new SyntheticModel.Mesh(Cloth, ClothAt(0.5f, own)));

        var plan = BodyRetarget.PlanWeights(garment, pairs, acrossBodies: true);

        Assert.Equal(0, plan?.BustMoved ?? 0);                                 // no j_mune to put iv_c_mune on either
        foreach (int v in VerticesOf(garment, Cloth, 0))
        {
            Assert.Equal(0.4f, PlannedOn(plan, garment, 0, v, "iv_kyokin_phys_l"), 2);   // as stored, a byte
            Assert.Equal(0.3f, PlannedOn(plan, garment, 0, v, "iv_shiri_l"), 2);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-12")]
    [Trait("Plan", "AC-yas-version-bust-7")]
    [Trait("Plan", "EDGE-yas-version-bust-35")]
    public void The_plan_reports_moved_bust_bones_rig_kept_and_held_leftovers()
    {
        // [AC-yas-version-bust-7] [EDGE-yas-version-bust-12] A held part keeps its bust bone, and is named. Both out of
        // reach, where only the bust pass moves anything.
        var pairs = new[] { Pair(Body(Yas), Body(Plain)) };
        var garment = SyntheticModel.Build([],
            new SyntheticModel.Mesh(Cloth, ClothAt(0.5f, Yas), ClothAt(0.6f, Yas)));
        var heldPart = VerticesOf(garment, Cloth, 1).ToHashSet();

        var plan = BodyRetarget.PlanWeights(garment, pairs, acrossBodies: true, held: heldPart)!;

        Assert.True(plan.BustMoved > 0);
        Assert.Equal(0, plan.BustMovedRigKept);
        Assert.Equal(["mt_c0201e6125_top_a.mtrl #2 (iv_c_mune_l)"], plan.HeldOnLostBust);
        Assert.All(heldPart, v => Assert.Null(plan.For(0)?[v]));

        // [EDGE-yas-version-bust-35] Skinless cloth on j_mune onto YAS, the made-for weighting no j_mune: left, and said.
        var yasPairs = new[] { Pair(Body(Yas), Body(Yas)) };
        var plainCloth = SyntheticModel.Build([], new SyntheticModel.Mesh(Cloth, ClothAt(0.5f, Plain)));
        var unmoved = BodyRetarget.PlanWeights(plainCloth, yasPairs, acrossBodies: true)!;
        Assert.Equal("j_mune_l", Assert.Single(unmoved.UnmovedJMune!).Bone);
        Assert.Null(unmoved.BustMoves);

        var lines = new List<string>();
        var warned = new List<string>();
        BodyRetarget.LogBust(plan, lines.Add, warned.Add);
        BodyRetarget.LogBust(unmoved, lines.Add, warned.Add);
        Assert.Contains(lines, l => l.StartsWith("bust bones the new body doesn't weight: iv_c_mune_l → j_mune_l", StringComparison.Ordinal));
        Assert.Contains(warned, l => l.Contains("held parts still on bust bones", StringComparison.Ordinal)
                                     && l.Contains("#2 (iv_c_mune_l)", StringComparison.Ordinal));
        Assert.Contains(warned, l => l.StartsWith("carried j_mune not moved: no old body weighted it (j_mune_l on", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-17")]
    [Trait("Plan", "EDGE-yas-version-bust-23")]
    public void Skinless_yas_cloth_with_a_plain_made_for_moves_to_j_mune()
    {
        // [EDGE-yas-version-bust-17] [EDGE-yas-version-bust-23] The Midnight Mirage's case: a plain made-for, so
        // iv_c_mune is no body bone and the pass used to take it for the garment's own. Off the skin, as the Mirage's
        // part that kept it: cloth ON the skin is taken off the garment's own bones by the skin hug already.
        var pairs = new[] { Pair(Body(Plain), Body(("j_mune_l", 0.8f), ("j_kosi", 0.2f))) };
        var garment = SyntheticModel.Build([], new SyntheticModel.Mesh(Cloth, ClothAt(0.5f, Yas)));

        float[]? kept = null;
        BodyRetarget.WeightPlan? without;
        try
        {
            BodyRetarget.PushTrace.Value = (k, v) => { if (k == "weights-kept") kept = v; };
            without = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoLostBoneMoves: true),
                                              () => BodyRetarget.PlanWeights(garment, pairs, acrossBodies: true));
        }
        finally { BodyRetarget.PushTrace.Value = null; }

        Assert.NotNull(kept);
        Assert.All(VerticesOf(garment, Cloth, 0), v =>
        {
            Assert.Equal(BodyRetarget.KeptBustAsOwn, kept![v]);
            Assert.Equal(1f, PlannedOn(without, garment, 0, v, "iv_c_mune_l"), 3);
        });

        var plan = BodyRetarget.PlanWeights(garment, pairs, acrossBodies: true)!;
        Assert.All(VerticesOf(garment, Cloth, 0), v =>
        {
            Assert.Equal(0f, PlannedOn(plan, garment, 0, v, "iv_c_mune_l"));
            Assert.Equal(1f, PlannedOn(plan, garment, 0, v, "j_mune_l"), 3);
        });
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-19")]
    public void Seam_fade_cannot_bring_a_lost_bust_bone_back()
    {
        // [EDGE-yas-version-bust-19] The shared seam's fade puts the author's weights back in full — then the bust pass.
        var pairs = new[] { Pair(Body(Yas), Body(Plain)) };
        var garment = SyntheticModel.Build([], new SyntheticModel.Mesh(Cloth, ClothAt(0.001f, Yas)));
        int vc = ModelPartReader.Read(garment)!.Positions.Length / 3;
        var fade = Enumerable.Repeat(1f, vc).ToArray();

        var plan = BodyRetarget.PlanWeights(garment, pairs, acrossBodies: true, seamFade: fade)!;

        Assert.All(VerticesOf(garment, Cloth, 0), v => Assert.Equal(0f, PlannedOn(plan, garment, 0, v, "iv_c_mune_l")));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-14")]
    public void Within_one_body_mod_the_rule_applies_by_direction_and_same_rig_plans_nothing()
    {
        // [EDGE-yas-version-bust-14] Rue+ plain to Yiggle and back, as within one body mod (acrossBodies false).
        var plainBody = Body(("j_mune_l", 0.6f), ("j_kosi", 0.4f));
        var yiggleBody = Body(("iv_c_mune_l", 0.6f), ("j_kosi", 0.4f));
        var plainCloth = SyntheticModel.Build([], new SyntheticModel.Mesh(Cloth, ClothAt(0.5f, ("j_mune_l", 0.5f), ("j_kosi", 0.5f))));
        var yasCloth = SyntheticModel.Build([], new SyntheticModel.Mesh(Cloth, ClothAt(0.5f, ("iv_c_mune_l", 0.5f), ("j_kosi", 0.5f))));

        var up = BodyRetarget.PlanWeights(plainCloth, [Pair(plainBody, yiggleBody)])!;
        Assert.Equal("iv_c_mune_l", up.BustMoves!["j_mune_l"]);

        var down = BodyRetarget.PlanWeights(yasCloth, [Pair(yiggleBody, plainBody)])!;
        Assert.Equal("j_mune_l", down.BustMoves!["iv_c_mune_l"]);
        Assert.DoesNotContain("j_mune_l", down.BustMoves.Keys);

        Assert.Null(BodyRetarget.PlanWeights(yasCloth, [Pair(yiggleBody, yiggleBody)]));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-28")]
    public void Rig_kept_vertices_move_forward_but_never_reverse()
    {
        // [EDGE-yas-version-bust-28] Within one body mod: the chest keeps its rig, the hands change theirs, so the chest's
        // cloth is rig-kept. Forward still takes a bone no new body weights off it; reverse never touches it.
        var forwardGarment = SyntheticModel.Build([], new SyntheticModel.Mesh(Cloth, ClothAt(0.001f, ("iv_c_mune_l", 0.5f), ("j_kosi", 0.5f))));
        var plainChest = Pair(Body(("j_mune_l", 0.5f), ("j_kosi", 0.5f)), Body(("j_mune_l", 0.6f), ("j_kosi", 0.4f)));
        var hands = Pair(BodyAt(20f, ("j_te_l", 1f)), BodyAt(20f, ("j_te_l", 0.5f), ("iv_hito_c_l", 0.5f)), "_glv");

        var forward = BodyRetarget.PlanWeights(forwardGarment, [plainChest, hands])!;
        Assert.Equal("j_mune_l", forward.BustMoves!["iv_c_mune_l"]);
        Assert.True(forward.BustMovedRigKept > 0);
        Assert.Equal(forward.BustMoved, forward.BustMovedRigKept);

        // Reverse: the hands' old body weighted j_mune (contrived, to make the reverse rule fire), the chest is YAS.
        var reverseGarment = SyntheticModel.Build([], new SyntheticModel.Mesh(Cloth, ClothAt(0.001f, ("j_mune_l", 0.5f), ("j_kosi", 0.5f))));
        var yasChest = Pair(Body(("iv_c_mune_l", 0.5f), ("j_kosi", 0.5f)), Body(("iv_c_mune_l", 0.6f), ("j_kosi", 0.4f)));
        var oddHands = Pair(BodyAt(20f, ("j_mune_l", 1f)), BodyAt(20f, ("j_te_l", 1f)), "_glv");

        var reverse = BodyRetarget.PlanWeights(reverseGarment, [yasChest, oddHands])!;
        Assert.Equal("iv_c_mune_l", reverse.BustMoves!["j_mune_l"]);
        Assert.Equal(0, reverse.BustMoved);
        Assert.Null(BodyRetarget.DescribeBustMoves(reverse));                  // nothing moved: no "on 0 points" line
        Assert.All(VerticesOf(reverseGarment, Cloth, 0), v => Assert.Equal(0.5f, PlannedOn(reverse, reverseGarment, 0, v, "j_mune_l"), 2));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-34")]
    public void Reverse_move_applies_when_the_old_body_s_correspondence_does_not_line_up()
    {
        // [EDGE-yas-version-bust-34] The old body's reading drops out of the pass (its correspondence is another mesh's),
        // and the authored garment does not line up either: what the old body weighted is read from its file regardless.
        // The old body's file is another mesh than the one the correspondence was read from.
        var source = SyntheticModel.Build([], new SyntheticModel.Mesh(Skin, new SyntheticModel.Sub(0, TrianglesPerIsland: 5,
                                                                                                   Weights: Plain)));
        var pairs = new[] { Pair(source, Body(Yas)) };
        var garment = SyntheticModel.Build([], new SyntheticModel.Mesh(Cloth, ClothAt(0.5f, Plain)));
        var unaligned = SyntheticModel.Build([], new SyntheticModel.Mesh(Cloth, new SyntheticModel.Sub(0, TrianglesPerIsland: 7,
                                                                                                        Weights: Plain)));

        foreach (var before in new[] { null, unaligned })
        {
            var plan = BodyRetarget.PlanWeights(garment, pairs, acrossBodies: true, before: before)!;
            Assert.Equal("iv_c_mune_l", plan.BustMoves!["j_mune_l"]);
            Assert.All(VerticesOf(garment, Cloth, 0), v => Assert.Equal(1f, PlannedOn(plan, garment, 0, v, "iv_c_mune_l"), 3));
        }
    }
}
