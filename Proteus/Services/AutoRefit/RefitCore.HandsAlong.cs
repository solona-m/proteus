using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// The hands beside a top whose sleeve reaches over them. A top's refit pairs the chest body alone, whose arm stops at
/// the wrist; a cuff hanging over the hand took that open wrist edge's whole move. Neolithe's wrist edge sits 4–6 mm in
/// from Bibo+'s while its hands are Bibo+'s, so the Oversized Sweater's cuff went up to 3.8 mm into the back of the hand
/// (186 points). With the hands paired for where the garment goes alone — the old body's hands to the new one's — the cuff
/// reads its move off the hands and is pushed out of them: 0 points inside.
/// </summary>
internal static partial class RefitCore
{
    /// <summary>The hands' slot.</summary>
    internal const string HandsSlot = "_glv";

    /// <summary>
    /// Whether the garment's cloth reaches the hand: any cloth point with at least <see cref="BodyRetarget.EndShare"/> of
    /// its weight on hand bones — read off the author's weights, as a glove's end is. The garment's own skin does not
    /// count. False when its weights cannot be read point for point.
    /// </summary>
    internal static bool ClothReachesHands(ModelParts garment, byte[] bytes)
    {
        var skin = ModelSkinReader.Read(bytes, null, null);
        if (skin == null || skin.VertexCount * 3 != garment.Positions.Length) return false;
        foreach (var part in garment.Parts)
        {
            if (part.Island >= 0 || SecondSkinWriter.IsBodySkinMaterial(part.Material)) continue;
            foreach (int v in part.Triangles)
                if (BodyRetarget.EndShareOf(skin, v, BodyRetarget.IsHandBone) >= BodyRetarget.EndShare) return true;
        }
        return false;
    }

    /// <summary>
    /// The slots a refit asked for: the garment's own, the other parts chosen and the parts its skin was read as made
    /// on — whether or not their pair was built. A hands part asked for and refused is never replaced by
    /// <see cref="HandsAlongPair"/>'s.
    /// </summary>
    internal static IReadOnlySet<string> AskedSlots(string primary, IEnumerable<string> otherSlots,
                                                    IEnumerable<string> readSlots)
    {
        var asked = new HashSet<string>(StringComparer.Ordinal) { primary };
        asked.UnionWith(otherSlots);
        asked.UnionWith(readSlots);
        return asked;
    }

    /// <summary>
    /// The hands pair for a top whose cloth reaches the hand (<see cref="ClothReachesHands"/>): the hands that go with
    /// its two chest sizes (<see cref="KeepEnds.EndPair"/>), for where the garment goes alone — shape-only and
    /// geometry-only, so neither swapped in nor read for weights. False, silently, for any other slot, a top that does
    /// not reach the hand, or one whose refit asked for the hands itself; false, noted, when the hands cannot go along.
    /// Either way the top is refitted as before.
    /// </summary>
    internal static bool HandsAlongPair(string garmentSlot, bool reachesHands, IReadOnlySet<string> askedSlots,
                                        string? sourceDir, BodySizeCatalog source, BodyOption topFrom,
                                        string? targetDir, BodySizeCatalog target, BodyOption topTo, string race,
                                        bool male, BodyRetarget.BodyDraw? sourceMask, BodyRetarget.BodyDraw? targetMask,
                                        UVRemapService? uvRemap, Action<string> note, out BodyRetarget.SlotPair pair,
                                        out (BodyOption From, BodyOption To)? hands, HandsPairs? memo = null)
    {
        pair = default;
        hands = null;
        if (garmentSlot != "_top" || !reachesHands || askedSlots.Contains(HandsSlot)) return false;
        if (sourceDir == VanillaBodyCatalog.Key || targetDir == VanillaBodyCatalog.Key)
        {
            note("hands left out: the game's own gear is refitted with the chest alone");
            return false;
        }
        var (from, to) = KeepEnds.EndPair(source, target, HandsSlot, race, topFrom, topTo);
        if (from == null || to == null)
        {
            note("hands left out: " + (source.For(HandsSlot, race).Count == 0
                ? "the old body has no hands"
                : "the new body has no hands"));
            return false;
        }
        if (sourceDir != null && targetDir != null && AutoRefitDecisions.SameFile(sourceDir, from, targetDir, to))
        {
            note($"hands left out: both bodies have \"{to.Label}\"");
            return false;
        }
        // The options' labels as well as their files: two hands options sharing a file may switch different attributes,
        // and the target mask is taken onto the option.
        var key = (sourceDir ?? "", from.FullLabel + "|" + Normal(from.Rel), targetDir ?? "", to.FullLabel + "|" + Normal(to.Rel));
        if (memo != null && memo.TryGetValue(key, out var known))
        {
            note(known.Note);
            if (known.Pair is not { } kept) return false;
            pair = kept;
            hands = (from, to);
            return true;
        }
        bool Remember(BodyRetarget.SlotPair? made, string said)
        {
            note(said);
            if (memo != null) memo[key] = (made, said);
            return made != null;
        }
        string? why;
        BodyRetarget.SlotPair built;
        try
        {
            why = BodyRetarget.BuildPair(HandsSlot, source.PathOf(from), target.PathOf(to),
                                         AutoRefitWatcher.SlotName(HandsSlot), male, sourceMask, targetMask?.Onto(to),
                                         uvRemap, out built);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not remembered: a file held open a moment ago may be free for the next size.
            note($"hands left out: {ex.Message}");
            return false;
        }
        if (why != null) return Remember(null, $"hands left out: {why}");
        pair = built with { ShapeOnly = true, GeometryOnly = true };
        hands = (from, to);
        return Remember(pair, $"hands along: {from.Rel} -> {to.Rel}");
    }

    /// <summary>Hands pairs built in one run, by source dir, source hands, target dir and target hands: a body mod's
    /// sizes mostly share their hands, and each pair is the same whichever size asks.</summary>
    internal sealed class HandsPairs : Dictionary<(string, string, string, string), (BodyRetarget.SlotPair? Pair, string Note)>;
}
