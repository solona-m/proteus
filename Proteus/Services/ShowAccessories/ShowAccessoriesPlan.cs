using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services.ShowAccessories;

/// <summary>
/// The decisions behind "Show necklaces and bracelets": whether a worn chest piece hides them only because the game's own
/// table does, what to write so they show, and how a revealed piece appears. Pure: no disk, no IPC.
/// </summary>
internal static class ShowAccessoriesPlan
{
    internal const ulong Necklace = EqpVisibility.BodyShowNecklace;
    internal const ulong Bracelets = EqpVisibility.BodyShowBracelet;
    internal const ulong Both = Necklace | Bracelets;

    /// <summary>The EQP slot name of a chest piece, as Penumbra spells it.</summary>
    internal const string BodySlot = "Body";

    /// <summary>The two accessory slots, with the chest piece's bit that shows each.</summary>
    internal static readonly IReadOnlyList<(string Slot, ulong Bit)> Slots = [("nek", Necklace), ("wrs", Bracelets)];

    internal enum Reason
    {
        AuthorHides, AuthorChoice, OtherMod, GameItem, MetaUnreadable, GameTableUnreadable, LegacyMod, ProteusPack,
        UnclearOptions, Declined, ChangedSince, RecordUnreadable, WriteFailed,
    }

    internal static string ReasonName(Reason r) => r switch
    {
        Reason.AuthorHides => "author-hides",
        Reason.AuthorChoice => "author-choice",
        Reason.OtherMod => "other-mod",
        Reason.GameItem => "game-item",
        Reason.MetaUnreadable => "meta-unreadable",
        Reason.GameTableUnreadable => "game-table-unreadable",
        Reason.LegacyMod => "legacy-mod",
        Reason.ProteusPack => "proteus-pack",
        Reason.UnclearOptions => "unclear-options",
        Reason.Declined => "declined",
        Reason.ChangedSince => "changed-since",
        Reason.RecordUnreadable => "record-unreadable",
        _ => "write-failed",
    };

    /// <summary>One Body entry of the worn mod for the worn set.</summary>
    /// <param name="Recorded">Proteus wrote it, and it is still as written: judged by <paramref name="Before"/>.</param>
    /// <param name="Before">What it held before Proteus (null: Proteus added it, so the game's value applied).</param>
    internal sealed record Own(PenumbraModMeta.ContainerRef Container, ulong Entry, bool Recorded = false, ulong? Before = null);

    /// <summary>What to write, and each slot left hidden with why.</summary>
    /// <param name="Bits">The bits the edits set.</param>
    /// <param name="Written">Bits the mod shows by an earlier edit Penumbra has not read yet.</param>
    internal sealed record Verdict(IReadOnlyList<PenumbraModMeta.EqpEdit> Edits, ulong Bits, ulong Written,
                                   IReadOnlyList<(string Slot, Reason Reason)> Left);

    /// <summary>
    /// Judge one chest piece, each accessory on its own. An accessory the piece shows now is never touched. One it hides is
    /// shown only when the game's table hides it and so does every entry of the mod (carried over, not chosen); all of the
    /// mod's entries are then corrected, and the default data gets one if it has none.
    /// </summary>
    /// <param name="vanilla">The game's entry for the set, masked to the body.</param>
    /// <param name="effective">Penumbra's override for the set in the player's collection; null when it has none.</param>
    /// <param name="unclear">Containers a write by name cannot tell apart.</param>
    /// <param name="settled">Penumbra has had time to read our last edit: what it serves now is no longer the value before it,
    /// so a mod that holds that same value decides.</param>
    internal static Verdict Judge(int setId, ulong vanilla, ulong? effective, IReadOnlyList<Own> own,
                                  IReadOnlySet<PenumbraModMeta.ContainerRef> unclear, bool settled = false)
    {
        vanilla &= EqpVisibility.BodyMask;
        ulong now = (effective ?? vanilla) & EqpVisibility.BodyMask;
        // The blob names no source mod, so values are compared: ours now, or ours before an edit Penumbra has not read yet.
        bool otherMod = effective != null && !own.Any(o => Body(o.Entry) == now || (!settled && o.Recorded && Body(o.Before ?? vanilla) == now));
        ulong Judged(Own o) => Body(o.Recorded ? o.Before ?? vanilla : o.Entry);

        ulong bits = 0, written = 0;
        var left = new List<(string, Reason)>();
        foreach (var (slot, bit) in Slots)
        {
            if ((now & bit) != 0) continue;
            if (otherMod) left.Add((slot, Reason.OtherMod));
            // Written already, and only waiting for Penumbra to read it: nothing to do, and nothing to report.
            else if (own.Any(o => o.Recorded) && own.All(o => (o.Entry & bit) != 0) && HasDefault(own)) written |= bit;
            else if (own.Any(o => (Judged(o) & bit) != 0)) left.Add((slot, Reason.AuthorChoice));
            else if ((vanilla & bit) != 0) left.Add((slot, Reason.AuthorHides));
            else bits |= bit;
        }
        if (bits == 0) return new Verdict([], 0, written, left);

        var edits = new List<PenumbraModMeta.EqpEdit>();
        foreach (var o in own)
            if ((o.Entry & bits) != bits)
                edits.Add(new PenumbraModMeta.EqpEdit(o.Container, setId, BodySlot, o.Entry, o.Entry | bits));
        if (!HasDefault(own))
            edits.Add(new PenumbraModMeta.EqpEdit(new PenumbraModMeta.ContainerRef(""), setId, BodySlot, null, vanilla | bits));

        bool twice = own.GroupBy(o => o.Container).Any(g => g.Count() > 1);
        if (twice || edits.Any(e => unclear.Contains(e.Container)))
        {
            foreach (var (slot, bit) in Slots)
                if ((bits & bit) != 0) left.Add((slot, Reason.UnclearOptions));
            return new Verdict([], 0, written, left);
        }
        return new Verdict(edits, bits, written, left);
    }

    private static ulong Body(ulong entry) => entry & EqpVisibility.BodyMask;

    private static bool HasDefault(IEnumerable<Own> own) => own.Any(o => o.Container.IsDefault);

    // ── how a revealed accessory appears ────────────────────────────────────

    /// <summary>
    /// How a revealed accessory is brought on. The automatic path never redraws: at most one in-place gear reload, with
    /// Auto redraw on and a real piece known to be held. The user's buttons redraw.
    /// </summary>
    /// <param name="reveals">Whether a real piece would now show (<see cref="Reveals"/>); null when that is unknown.</param>
    internal static Reveal RevealBy(bool button, bool autoRedraw, bool? reveals)
        => reveals != true ? Reveal.None
         : button ? Reveal.Redraw
         : autoRedraw ? Reveal.InPlace
         : Reveal.None;

    /// <summary>One accessory slot of the character.</summary>
    /// <param name="Held">Whether a real piece (not empty, not an Emperor's New one) is there; null when unknown.</param>
    /// <param name="Loaded">Whether a piece's model is on the character.</param>
    internal readonly record struct Accessory(bool? Held, bool Loaded);

    /// <summary>
    /// The slots among <paramref name="bits"/> whose piece is, or may be, worn and not loaded although nothing worn hides
    /// it any more: what waits for the next load.
    /// </summary>
    internal static HashSet<string> Waiting(ulong bits, IReadOnlyDictionary<string, Accessory> worn, IReadOnlySet<string> hidden)
        => Slots.Where(s => (bits & s.Bit) != 0 && !hidden.Contains(s.Slot)
                            && worn.TryGetValue(s.Slot, out var a) && !a.Loaded && a.Held != false)
                .Select(s => s.Slot).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a waiting slot is known to hold a real piece: true; only unknown ones: null; none: false.</summary>
    internal static bool? Reveals(IReadOnlySet<string> waiting, IReadOnlyDictionary<string, Accessory> worn)
        => waiting.Count == 0 ? false : waiting.Any(s => worn[s].Held == true) ? true : null;

    /// <summary>The slots the chest piece shows but the gloves or the hat still hide, and which of them does.</summary>
    internal static List<(string Slot, string By)> StillHidden(ulong body, IReadOnlySet<string> hidden)
        => Slots.Where(s => (body & s.Bit) != 0 && hidden.Contains(s.Slot))
                .Select(s => (s.Slot, s.Slot == "nek" ? "hat" : "gloves")).ToList();
}
