using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// What the Studio's Body size refit does with the size set's YAS box ("Use a body's YAS version where it has one"):
/// ticked, a size picked from a body mod that ships its YAS version (<see cref="YasVersion"/>) is refitted onto that
/// version. The dropdown and the remembered size stay what the user picked; the swap is made where the refit is made —
/// its inputs, its key, its labels and its pair check — so unticking the box goes straight back to the pick.
/// <para/>
/// Decided apart from the panel so it can be tested without ImGui, as <see cref="StudioPartBodies"/> is.
/// </summary>
internal static class StudioYas
{
    /// <summary>A note under a "Refit onto" row about the YAS version.</summary>
    internal enum Note
    {
        None,
        /// <summary>The box is on and the lookup is still running: Preview waits.</summary>
        Looking,
        /// <summary>Refitted onto the YAS version of the pick.</summary>
        Swapped,
        /// <summary>Refitted onto the YAS version, which is not the size the player wears there.</summary>
        SwappedFromWorn,
        /// <summary>A YAS garment, the box off, a plain size with a YAS version picked.</summary>
        YasGarmentPlainHasYas,
        /// <summary>A YAS garment onto a plain size with no YAS version in its body mod.</summary>
        YasGarmentPlainNoYas,
        /// <summary>A plain garment onto a YAS size.</summary>
        PlainGarmentOnYas,
        /// <summary>More than one YAS version: refitted onto the pick.</summary>
        Ambiguous,
    }

    /// <summary>Whether YAS versions are looked up at all for a garment of <paramref name="race"/>: never for a men's.</summary>
    internal static bool Applies(string? race) => race != null && !BodySizeCatalog.IsMaleRace(race);

    /// <summary>The size a pick is refitted onto.</summary>
    internal static BodyOption Effective(BodyOption picked, YasVersion.Result? result, bool box)
        => box && result is { Kind: YasVersion.Kind.Found, Yas: { } yas } ? yas : picked;

    /// <summary>Every slot's targets as refitted: each pick mapped (<see cref="Effective"/>), two mapping to one file kept
    /// once, the first.</summary>
    /// <param name="lookup">A slot's pick's lookup result; null while it is still being looked up.</param>
    internal static IReadOnlyDictionary<string, List<BodyOption>> EffectiveTargets(
        IReadOnlyDictionary<string, List<BodyOption>> to, Func<string, BodyOption, YasVersion.Result?> lookup, bool box)
    {
        var result = new Dictionary<string, List<BodyOption>>(StringComparer.Ordinal);
        foreach (var (slot, picks) in to)
        {
            var list = new List<BodyOption>();
            foreach (var pick in picks)
            {
                var used = Effective(pick, lookup(slot, pick), box);
                if (!list.Any(o => string.Equals(o.Rel, used.Rel, StringComparison.OrdinalIgnoreCase))) list.Add(used);
            }
            result[slot] = list;
        }
        return result;
    }

    /// <summary>Whether a refit must wait for a lookup: the box on, and a pick still being looked up.</summary>
    internal static bool Pending(IReadOnlyDictionary<string, List<BodyOption>> to, Func<string, BodyOption, YasVersion.Result?> lookup,
                                 bool box)
        => box && to.Any(p => p.Value.Any(o => lookup(p.Key, o) == null));

    /// <summary>The notes under a row for one pick.</summary>
    /// <param name="garmentYas">The garment is weighted to YAS; null while not known.</param>
    /// <param name="wornRel">The size the player wears in that slot's body, when known.</param>
    /// <param name="chest">The garment is a chest piece: the notes that say what happens to the cloth on the bust (the
    /// bust pass moves only the bust bones) are said only of it.</param>
    internal static IReadOnlyList<Note> NotesFor(YasVersion.Result? result, bool box, bool? garmentYas, string? wornRel,
                                                 bool chest = true)
    {
        if (result == null) return box ? [Note.Looking] : [];
        bool yasGarment = garmentYas == true, plainGarment = garmentYas == false;
        switch (result.Kind)
        {
            case YasVersion.Kind.Found when box:
            {
                var swapped = wornRel != null && !string.Equals(wornRel, result.Yas!.Rel, StringComparison.OrdinalIgnoreCase)
                    ? Note.SwappedFromWorn : Note.Swapped;
                return plainGarment && chest ? [swapped, Note.PlainGarmentOnYas] : [swapped];
            }
            case YasVersion.Kind.Found:
                return yasGarment ? [Note.YasGarmentPlainHasYas] : [];
            case YasVersion.Kind.PickedIsYas:
                return plainGarment && chest ? [Note.PlainGarmentOnYas] : [];
            case YasVersion.Kind.Ambiguous:
                // Never beside a note saying there is no YAS version: there are several.
                return [Note.Ambiguous];
            case YasVersion.Kind.None:
                return yasGarment && chest ? [Note.YasGarmentPlainNoYas] : [];
            default:
                // Unreadable, or never looked up: nothing is known of the size's rig, so nothing is claimed of it.
                return [];
        }
    }

    /// <summary>
    /// The picks of every slot that still need a lookup: neither answered nor running. Asked every frame, so a pick whose
    /// answer a rescan or a refill of the rows dropped is looked up again rather than left waiting for good.
    /// </summary>
    internal static IReadOnlyList<(string Slot, BodyOption Pick)> ToLookUp(IReadOnlyDictionary<string, List<BodyOption>> to,
                                                                       Func<string, BodyOption, bool> knownOrRunning)
        => to.SelectMany(p => p.Value.Select(o => (Slot: p.Key, Pick: o))).Where(x => !knownOrRunning(x.Slot, x.Pick)).ToList();

    /// <summary>A note drawn in the warning colour, rather than muted.</summary>
    internal static bool IsWarning(Note note)
        => note is Note.SwappedFromWorn or Note.YasGarmentPlainHasYas or Note.YasGarmentPlainNoYas;

    /// <summary>Whether the box is drawn in the row: whenever a YAS version exists or is in force.</summary>
    internal static bool ShowsBox(IEnumerable<Note> notes)
        => notes.Any(n => n is Note.Swapped or Note.SwappedFromWorn or Note.YasGarmentPlainHasYas or Note.Ambiguous);

    /// <summary>A refusal of the pair check, with the YAS version named first when it was the one checked.</summary>
    internal static string RefusalText(BodyOption picked, BodyOption effective, string why)
        => string.Equals(picked.Rel, effective.Rel, StringComparison.OrdinalIgnoreCase) ? why : $"{effective.Label}: {why}";

    /// <summary>The slots whose targets as refitted differ between two frames.</summary>
    internal static IReadOnlyList<string> ChangedSlots(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
        => before.Keys.Union(after.Keys, StringComparer.Ordinal)
                 .Where(s => !string.Equals(before.GetValueOrDefault(s), after.GetValueOrDefault(s), StringComparison.OrdinalIgnoreCase))
                 .Order(StringComparer.Ordinal).ToList();

    /// <summary>A slot's targets as refitted, as one string to compare frames by.</summary>
    internal static IReadOnlyDictionary<string, string> Signature(IReadOnlyDictionary<string, List<BodyOption>> effective)
        => effective.ToDictionary(p => p.Key, p => string.Join("|", p.Value.Select(o => o.Rel)), StringComparer.Ordinal);

    /// <summary>A rescan of the body mods: what was looked up and asked of them is looked up and asked again.</summary>
    internal static void OnRescan<TKey>(IDictionary<TKey, YasVersion.Result> found, WornCache worn)
    {
        found.Clear();
        worn.InvalidateAll();
    }

    /// <summary>Whether a pair check's answer is for the target refitted onto now.</summary>
    internal static bool ValidationCurrent(string checkedRel, BodyOption currentEffective)
        => string.Equals(checkedRel, currentEffective.Rel, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The size the player wears in a body mod's slot, asked of Penumbra once per body and slot — the answer "none"
    /// included — until something that could change it happens: another garment, another body, a part's own body
    /// picked, a rescan. Independent of whatever filled the row (a pick, the memory, the worn preset).
    /// </summary>
    internal sealed class WornCache
    {
        private readonly Dictionary<(string Dir, string Slot), string?> worn = new();

        /// <summary>The worn size's Rel; null when it is none, or not asked yet.</summary>
        public string? Get(string dir, string slot) => worn.GetValueOrDefault((dir, slot));

        public bool Has(string dir, string slot) => worn.ContainsKey((dir, slot));

        public void Set(string dir, string slot, string? rel) => worn[(dir, slot)] = rel;

        /// <summary>The keys still to ask, for every slot with a target.</summary>
        public IReadOnlyList<(string Dir, string Slot)> Missing(IEnumerable<string> slotsWithTargets, Func<string, string?> dirOf)
            => slotsWithTargets.Select(s => (Dir: dirOf(s), Slot: s)).Where(k => k.Dir != null && !Has(k.Dir, k.Slot))
                               .Select(k => (k.Dir!, k.Slot)).Distinct().ToList();

        /// <summary>Asks <paramref name="resolve"/> for every missing key, once.</summary>
        public void Ensure(IEnumerable<string> slotsWithTargets, Func<string, string?> dirOf, Func<string, string, string?> resolve)
        {
            foreach (var (dir, slot) in Missing(slotsWithTargets, dirOf)) Set(dir, slot, resolve(dir, slot));
        }

        public void InvalidateAll() => worn.Clear();

        public void Invalidate(string slot)
        {
            foreach (var key in worn.Keys.Where(k => k.Slot == slot).ToList()) worn.Remove(key);
        }
    }
}
