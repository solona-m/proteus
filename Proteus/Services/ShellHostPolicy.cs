using System;
using System.Collections.Generic;

namespace Proteus.Services;
using static Proteus.Services.PenumbraManipulations;

/// <summary>
/// Which accessories may host the second skin, and in what order: the host policy of <c>HostChooser</c>, apart from
/// the game and Penumbra so it can be tested (the pattern of <see cref="ShellHostAllocation"/>). The chooser loads and
/// logs; this decides roles, the fill order, the earring gate, the last-resort fallback and the claim-probe codes.
/// </summary>
internal static class ShellHostPolicy
{
    /// <summary>What a worn accessory may carry, from the code its model loads at.</summary>
    internal enum WornRole
    {
        /// <summary>Loads in the cut code (or the code is unknown): an append host for anything but native-only surfaces.</summary>
        CutSpace,
        /// <summary>Loads at the wearer's own race but not the cut code: that race's native pieces only.</summary>
        WearerRaceOnly,
        /// <summary>Loads at some other code: only the last-resort fallback.</summary>
        HeldBack,
    }

    /// <summary>
    /// The role of a worn accessory. An unparseable code stays a cut-space host, as before (only a PARSED foreign code
    /// was ever held back). The cut code is tested first, so a wearer whose race IS the cut code is never native-only.
    /// </summary>
    internal static WornRole Classify(string? loadCode, string cutCode, string wearerCode)
    {
        if (loadCode == null || string.Equals(loadCode, cutCode, StringComparison.OrdinalIgnoreCase)) return WornRole.CutSpace;
        return string.Equals(loadCode, wearerCode, StringComparison.OrdinalIgnoreCase) ? WornRole.WearerRaceOnly : WornRole.HeldBack;
    }

    internal enum Kind { Worn, Carrier, ClaimedCarrier }

    /// <summary>
    /// First actor-slice equipment append host whitelist: a worn e6252 top model only. Local builds never call this
    /// (HostChooser's allowEquipmentPartHosts defaults false), so the existing local host policy is unchanged.
    /// </summary>
    internal static bool IsSupportedEquipmentPartHost(string slot, string? gamePath)
        => string.Equals(slot, "top", StringComparison.OrdinalIgnoreCase)
        && gamePath != null
        && ParseSetId(gamePath, 'e') == 6252;

    /// <summary>One host the chooser could use. <paramref name="Role"/> matters for a worn accessory only.</summary>
    internal readonly record struct Candidate(string Slot, Kind Kind, WornRole Role = WornRole.CutSpace);

    /// <param name="Candidate">Index into the candidates.</param>
    /// <param name="NativeOnly">May carry its own race's native pieces only.</param>
    /// <param name="Fallback">The last-resort host taken although it loads under a foreign code (warn the player).</param>
    internal readonly record struct Placed(int Candidate, bool NativeOnly, bool Fallback);

    /// <summary>
    /// The fill order after the facewear host: worn cut-space rings/bracelet/necklace (append) → free-slot carriers →
    /// the earring (carrier, worn cut-space, or worn at the wearer's race) → worn rings/bracelet/necklace at the wearer's
    /// race (native-only) → when nothing can carry the body: the first held-back or wearer-race accessory, promoted in
    /// place → when still nothing: every claimed carrier. The prefix up to the carriers is the order before earrings
    /// were hosts. With <paramref name="earringsShown"/> false (the hat hides earrings) no earring candidate of any kind
    /// is used, not even as the fallback: pieces there would never draw.
    /// </summary>
    /// <param name="facewearHost">The facewear step produced a host (it can carry the body).</param>
    internal static List<Placed> Order(IReadOnlyList<Candidate> candidates, bool facewearHost, bool earringsShown)
        => Order(candidates, facewearHost, earringsShown ? NoSlots : EarOnly);

    private static readonly IReadOnlySet<string> NoSlots = new HashSet<string>();
    private static readonly IReadOnlySet<string> EarOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ear" };

    /// <summary>
    /// <see cref="Order(IReadOnlyList{Candidate}, bool, bool)"/> with every slot the worn gear hides
    /// (<paramref name="hiddenSlots"/>: the earring under a hat, the necklace/bracelet/rings per EQP, #160) unusable —
    /// no candidate of any kind there, not even the fallback: pieces there would never draw.
    /// </summary>
    internal static List<Placed> Order(IReadOnlyList<Candidate> candidates, bool facewearHost, IReadOnlySet<string> hiddenSlots)
    {
        bool Usable(int i) => !hiddenSlots.Contains(candidates[i].Slot);
        bool Ear(int i) => candidates[i].Slot == "ear";

        var order = new List<Placed>();
        void AddWhere(Func<Candidate, bool> keep, bool nativeOnly, bool ear)
        {
            for (int i = 0; i < candidates.Count; i++)
                if (Usable(i) && Ear(i) == ear && keep(candidates[i])) order.Add(new Placed(i, nativeOnly, false));
        }

        AddWhere(c => c.Kind == Kind.Worn && c.Role == WornRole.CutSpace, false, ear: false);
        AddWhere(c => c.Kind == Kind.Carrier, false, ear: false);
        AddWhere(c => c.Kind == Kind.Carrier, false, ear: true);
        AddWhere(c => c.Kind == Kind.Worn && c.Role == WornRole.CutSpace, false, ear: true);
        AddWhere(c => c.Kind == Kind.Worn && c.Role == WornRole.WearerRaceOnly, true, ear: true);
        AddWhere(c => c.Kind == Kind.Worn && c.Role == WornRole.WearerRaceOnly, true, ear: false);

        bool BodyCapable() => facewearHost || order.Exists(p => !p.NativeOnly);

        // The last resort: a shell a race-size wrong beats no shell. Slot order (the candidates' order), ear last.
        if (!BodyCapable())
        {
            int pick = -1;
            for (int i = 0; i < candidates.Count && pick < 0; i++)
                if (Usable(i) && !Ear(i) && candidates[i].Kind == Kind.Worn && candidates[i].Role != WornRole.CutSpace) pick = i;
            for (int i = 0; i < candidates.Count && pick < 0; i++)
                if (Usable(i) && Ear(i) && candidates[i].Kind == Kind.Worn && candidates[i].Role != WornRole.CutSpace) pick = i;
            if (pick >= 0)
            {
                int at = order.FindIndex(p => p.Candidate == pick);
                if (at >= 0) order[at] = new Placed(pick, NativeOnly: false, Fallback: true);   // promoted in place, never twice
                else order.Add(new Placed(pick, NativeOnly: false, Fallback: true));
            }
        }

        // Nothing else at all: the carriers another mod lives on.
        if (!BodyCapable())
            for (int i = 0; i < candidates.Count; i++)
                if (Usable(i) && candidates[i].Kind == Kind.ClaimedCarrier) order.Add(new Placed(i, false, false));

        return order;
    }

    /// <summary>What a free-looking carrier slot may be offered as.</summary>
    internal enum Offer
    {
        /// <summary>Free: a carrier may go on (after the claim probe).</summary>
        Offer,
        /// <summary>The worn gear's EQP hides the slot: nothing there would draw.</summary>
        Hidden,
        /// <summary>A real piece is walked there: a worn host, not a carrier slot.</summary>
        Worn,
        /// <summary>A real piece is held there (Glamourer, else the draw object) that the walk can't see — still loading,
        /// or hidden — so it is the player's, never a carrier slot (#145, #160).</summary>
        HeldUnseen,
    }

    /// <summary>
    /// The offer for one carrier slot: hidden first; a walked real piece is worn (today); a held real piece the walk shows
    /// no model for, or only an Emperor's New model for (a stale walk), is the player's; everything else is offered — an
    /// Emperor's New walk that isn't held stays "ours counts as free".
    /// </summary>
    internal static Offer CarrierOffer(bool hidden, string? walkedModel, bool walkedIsEmperor, bool? heldReal)
    {
        if (hidden) return Offer.Hidden;
        if (walkedModel != null && !walkedIsEmperor) return Offer.Worn;
        if (heldReal == true) return Offer.HeldUnseen;
        return Offer.Offer;
    }

    /// <summary>The message suffix naming why slots can't host, or "" when none is hidden or held.</summary>
    internal static string NoHostCause(IReadOnlyCollection<string> hidden, IReadOnlyCollection<string> heldUnseen)
    {
        var parts = new List<string>();
        if (hidden.Count > 0) parts.Add("hidden by the worn gear: " + string.Join(", ", hidden));
        if (heldUnseen.Count > 0) parts.Add("holding a piece the walk can't see: " + string.Join(", ", heldUnseen));
        return parts.Count == 0 ? "" : " — " + string.Join("; ", parts);
    }

    /// <summary>
    /// The codes to probe for another mod's model on a carrier slot, the same for every slot: the cut, equipment and
    /// wearer codes, then the wearer's EQDP fall-through chain, since the game reaches a c0101-only model from a Miqo'te
    /// by falling through (#162). A carrier claimed only through the chain is spared like any other, and stays the last
    /// resort (<see cref="Order(IReadOnlyList{Candidate}, bool, IReadOnlySet{string})"/>). Distinct, in order.
    /// </summary>
    internal static IReadOnlyList<string> ClaimProbeCodes(string cutCode, string equipCode, string wearerCode)
    {
        var codes = new List<string>();
        void Add(string c)
        {
            if (!codes.Exists(x => string.Equals(x, c, StringComparison.OrdinalIgnoreCase))) codes.Add(c);
        }
        Add(cutCode);
        Add(equipCode);
        Add(wearerCode);
        if (ModelRace.Index(wearerCode) is { } n)
            for (int f = ModelRace.Fallback(n); f > 0; f = ModelRace.Fallback(f))
                Add($"{f:D2}01");
        return codes;
    }
}
