using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// The bust bones a refit must not leave the garment on: skin and cloth that ride two different bust bones part as soon
/// as the bust moves.
/// <para/>
/// YAS bodies weight the bust to <c>iv_c_mune_l/r</c>, the game's skeleton and plain bodies to <c>j_mune_l/r</c>, and the
/// YAS skeleton keeps <c>j_mune</c> as <c>iv_c_mune</c>'s parent, which its physics never move. A Tre YAS top refitted
/// onto LavaBod+'s plain "Sugar" took Sugar's skin, on <c>j_mune</c>, while a cloth part kept the author's
/// <c>iv_c_mune</c>: posed, the bust's physics moved the cloth and not the skin under it. The made-for body there was
/// plain Tre, which weights no <c>iv_c_mune</c>, so the weight pass took the bone for one of the garment's own and left
/// it as the author had it (see <see cref="PlanWeights"/>).
/// <para/>
/// So, last in the weight pass:
/// <list type="bullet">
/// <item>Forward: a vertex carrying <c>iv_c_mune_x</c>, when the new body weights no <c>iv_c_mune_x</c> but does weight
/// <c>j_mune_x</c>, takes <c>j_mune_x</c> in its place — whatever the old body was, so a skinless garment whose made-for
/// was read as a plain size is covered too.</item>
/// <item>Reverse: a vertex carrying <c>j_mune_x</c>, when an OLD body weighted <c>j_mune_x</c> and the new body weights
/// <c>iv_c_mune_x</c> and not <c>j_mune_x</c> — a plain garment going onto a YAS body — takes <c>iv_c_mune_x</c>. Never
/// between two YAS bodies: neither weights <c>j_mune</c>, and an author's weight on it is a valid choice there.</item>
/// </list>
/// Only these four bones, never any other: TBSE-X's pecs, the buttocks and the thigh physics are rigged as they are on
/// purpose, and nothing here was measured for them.
/// </summary>
internal static partial class BodyRetarget
{
    /// <summary>Each bust bone and its counterpart on the other skeleton.</summary>
    internal static readonly IReadOnlyDictionary<string, string> BustTwins = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["iv_c_mune_l"] = "j_mune_l",
        ["iv_c_mune_r"] = "j_mune_r",
        ["j_mune_l"] = "iv_c_mune_l",
        ["j_mune_r"] = "iv_c_mune_r",
    };

    private static bool IsYasBust(string bone) => bone is "iv_c_mune_l" or "iv_c_mune_r";

    private static bool IsPlainBust(string bone) => bone is "j_mune_l" or "j_mune_r";

    /// <summary>The bust bones a refit moves, each onto its twin.</summary>
    /// <param name="Forward"><c>iv_c_mune_x</c> → <c>j_mune_x</c>.</param>
    /// <param name="Reverse"><c>j_mune_x</c> → <c>iv_c_mune_x</c>.</param>
    /// <param name="Unmoved"><c>j_mune_x</c> carried onto a YAS body that the reverse move left, because no old body
    /// weighted it.</param>
    internal sealed record BustMoveMap(IReadOnlyDictionary<string, string> Forward, IReadOnlyDictionary<string, string> Reverse,
                                       IReadOnlyList<string> Unmoved)
    {
        public bool Any => Forward.Count > 0 || Reverse.Count > 0;
    }

    /// <summary>
    /// The moves for the bust bones the garment <paramref name="carried"/>, given what the old bodies and the new ones
    /// weight.
    /// </summary>
    internal static BustMoveMap LostBustMoves(IEnumerable<string> carried, IReadOnlySet<string> oldWeighted,
                                              IReadOnlySet<string> newWeighted)
    {
        var forward = new Dictionary<string, string>(StringComparer.Ordinal);
        var reverse = new Dictionary<string, string>(StringComparer.Ordinal);
        var unmoved = new List<string>();
        foreach (string bone in carried.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!BustTwins.TryGetValue(bone, out var twin) || newWeighted.Contains(bone) || !newWeighted.Contains(twin))
                continue;
            if (IsYasBust(bone)) forward[bone] = twin;
            else if (IsPlainBust(bone))
            {
                if (oldWeighted.Contains(bone)) reverse[bone] = twin;
                else unmoved.Add(bone);
            }
        }
        return new BustMoveMap(forward, reverse, unmoved);
    }

    /// <summary>
    /// <paramref name="weights"/> with each bone of <paramref name="moves"/> renamed and influences of one name added up,
    /// heaviest first: the sum is kept and the count never grows.
    /// </summary>
    internal static (string Bone, float W)[] ApplyMoves(IReadOnlyList<(string Bone, float W)> weights,
                                                        IReadOnlyDictionary<string, string> moves)
    {
        var sum = new Dictionary<string, float>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var (bone, w) in weights)
        {
            if (w <= 0f) continue;
            string name = moves.TryGetValue(bone, out var to) ? to : bone;
            if (!sum.ContainsKey(name)) order.Add(name);
            sum[name] = sum.GetValueOrDefault(name) + w;
        }
        return order.Select(b => (b, sum[b])).OrderByDescending(i => i.Item2).ThenBy(i => i.b, StringComparer.Ordinal)
                    .Select(i => (i.b, i.Item2)).ToArray();
    }

    /// <summary>The bones a skinned mesh weights (weight above zero) on <paramref name="vertices"/>, or on all of them.</summary>
    internal static HashSet<string> WeightedBones(XivLiveMesh.SkinnedMesh skin, IEnumerable<int>? vertices = null)
    {
        var bones = new HashSet<string>(StringComparer.Ordinal);
        IEnumerable<int> which = vertices ?? Enumerable.Range(0, skin.VertexCount);
        foreach (int v in which)
        {
            if (v < 0 || v >= skin.VertexCount) continue;
            for (int k = 0; k < XivLiveMesh.SkinnedMesh.MaxInfluences; k++)
            {
                int at = v * XivLiveMesh.SkinnedMesh.MaxInfluences + k;
                if (skin.BoneWeights[at] > 0f && skin.BoneIndices[at] < skin.BoneNames.Length)
                    bones.Add(skin.BoneNames[skin.BoneIndices[at]]);
            }
        }
        return bones;
    }

    /// <summary>What the bust pass did, for the plan and the log.</summary>
    private sealed record BustPass(BustMoveMap Map, int Moved, int MovedRigKept, IReadOnlyList<string> HeldOn,
                                   IReadOnlyList<(string Bone, int Points)> Unmoved);

    /// <summary>
    /// The last step of the weight pass: every vertex outside <paramref name="userHeld"/> moved off the bust bones the new
    /// body does not weight (see the class remarks). The reverse move also leaves <paramref name="rigKept"/> alone: a slot
    /// that kept its rig keeps the author's weights there, and only a bone the forward rule takes off a body that lost it
    /// is moved on those.
    /// </summary>
    private static BustPass? MoveLostBustBones(ModelParts model, XivLiveMesh.SkinnedMesh own, (string Bone, float W)[]?[] result,
                                               IReadOnlySet<int>? userHeld, IReadOnlySet<int>? rigKept,
                                               IReadOnlySet<string> oldWeighted, IReadOnlySet<string> newWeighted)
    {
        var vertices = ClothVertices(model).Concat(SkinVertices(model)).Distinct().ToList();
        var carried = new HashSet<string>(StringComparer.Ordinal);
        var heldOn = new List<(int Vertex, string Bone)>();
        foreach (int v in vertices)
        {
            IReadOnlyList<(string Bone, float W)> w = result[v] is { } r ? r : Influences(own, v);
            bool held = userHeld != null && userHeld.Contains(v);
            foreach (var (bone, weight) in w)
            {
                if (weight <= 0f || !BustTwins.ContainsKey(bone)) continue;
                if (held) heldOn.Add((v, bone));
                else carried.Add(bone);
            }
        }

        var map = LostBustMoves(carried, oldWeighted, newWeighted);
        // Held parts still on a bone the new body does not weight, while it weights the twin: said by part, never moved.
        var heldLeft = HeldPartsOn(model, heldOn.Where(h => !newWeighted.Contains(h.Bone) && newWeighted.Contains(BustTwins[h.Bone])));
        if (!map.Any && map.Unmoved.Count == 0 && heldLeft.Count == 0) return null;

        int moved = 0, movedRigKept = 0;
        var unmovedPoints = map.Unmoved.ToDictionary(b => b, _ => 0, StringComparer.Ordinal);
        foreach (int v in vertices)
        {
            if (userHeld != null && userHeld.Contains(v)) continue;
            bool kept = rigKept != null && rigKept.Contains(v);
            IReadOnlyList<(string Bone, float W)> w = result[v] is { } r ? r : Influences(own, v);
            var moves = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (bone, weight) in w)
            {
                if (weight <= 0f) continue;
                if (map.Forward.TryGetValue(bone, out var f)) moves[bone] = f;
                else if (!kept && map.Reverse.TryGetValue(bone, out var rv)) moves[bone] = rv;
                else if (unmovedPoints.ContainsKey(bone)) unmovedPoints[bone]++;
            }
            if (moves.Count == 0) continue;
            result[v] = ApplyMoves(w, moves);
            moved++;
            if (kept) movedRigKept++;
        }
        return new BustPass(map, moved, movedRigKept, heldLeft,
                            unmovedPoints.Where(p => p.Value > 0).Select(p => (p.Key, p.Value)).ToList());
    }

    /// <summary>The parts the given vertices belong to, each named by its material file and its place among that
    /// material's parts ("mt_c0201e6125_top_a.mtrl #2"), with the bust bones they ride: "… #2 (iv_c_mune_l)".</summary>
    private static IReadOnlyList<string> HeldPartsOn(ModelParts model, IEnumerable<(int Vertex, string Bone)> on)
    {
        var bonesOf = new Dictionary<int, SortedSet<string>>();
        foreach (var (v, bone) in on)
            (bonesOf.TryGetValue(v, out var set) ? set : bonesOf[v] = new SortedSet<string>(StringComparer.Ordinal)).Add(bone);
        if (bonesOf.Count == 0) return [];

        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var named = new List<string>();
        foreach (var part in model.Parts.Where(p => p.Island < 0))
        {
            string file = part.Material.TrimStart('/');
            int n = seen[file] = seen.GetValueOrDefault(file) + 1;
            var bones = part.Triangles.Distinct().Where(bonesOf.ContainsKey).SelectMany(v => bonesOf[v])
                            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            if (bones.Count > 0) named.Add($"{file} #{n} ({string.Join(", ", bones)})");
        }
        return named;
    }

    /// <summary>
    /// What the old bodies weighted and what the new ones weight, for the bust pass: read from the files and the garment's
    /// own skin directly, never from the pass's readings of them, which drop out whenever a correspondence or the authored
    /// garment does not line up.
    /// </summary>
    private static (HashSet<string> Old, HashSet<string> New) BustBoneSets(
        IReadOnlyList<SlotPair> pairs, IEnumerable<XivLiveMesh.SkinnedMesh> targetSkins, ModelParts model,
        XivLiveMesh.SkinnedMesh own, byte[]? before)
    {
        var newWeighted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var skin in targetSkins) newWeighted.UnionWith(WeightedBones(skin));
        var oldWeighted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in pairs)
            if (ModelSkinReader.Read(pair.SourceModel!, null, null) is { } sourceSkin)
                oldWeighted.UnionWith(WeightedBones(sourceSkin));
        oldWeighted.UnionWith(WeightedBones(own, SkinVertices(model)));
        if (before != null && ModelPartReader.Read(before) is { } beforeParts
            && ModelSkinReader.Read(before, null, null) is { } beforeSkin
            && beforeSkin.VertexCount * 3 == beforeParts.Positions.Length)
            oldWeighted.UnionWith(WeightedBones(beforeSkin, SkinVertices(beforeParts)));
        return (oldWeighted, newWeighted);
    }

    /// <summary>
    /// The bust pass's lines: the moves to <paramref name="log"/>; what it left — parts the user held still on a bust bone
    /// the new body does not weight, and <c>j_mune</c> no old body weighted — to <paramref name="warn"/>, else the log.
    /// </summary>
    internal static void LogBust(WeightPlan plan, Action<string>? log, Action<string>? warn)
    {
        if (DescribeBustMoves(plan) is { } moved) log?.Invoke(moved);
        var say = warn ?? log;
        if (plan.HeldOnLostBust is { Count: > 0 } held)
            say?.Invoke($"held parts still on bust bones the new body doesn't weight: {string.Join(", ", held)}");
        if (plan.UnmovedJMune is { Count: > 0 } unmoved)
            say?.Invoke("carried j_mune not moved: no old body weighted it ("
                        + string.Join(", ", unmoved.Select(u => $"{u.Bone} on {u.Points} points")) + ")");
    }

    /// <summary>The bust pass as the log says it, or null when it did nothing worth a line.</summary>
    internal static string? DescribeBustMoves(WeightPlan plan)
    {
        // Moves planned but no point moved (only rig-kept points carried the bone, which the reverse move leaves): no line.
        if (plan.BustMoves is not { Count: > 0 } moves || plan.BustMoved == 0) return null;
        string list = string.Join(", ", moves.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => $"{m.Key} → {m.Value}"));
        return $"bust bones the new body doesn't weight: {list} on {plan.BustMoved} points ({plan.BustMovedRigKept} rig-kept)";
    }
}
