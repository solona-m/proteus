using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// A body mod of its own for one part of a garment refitted in the Studio's Body size tool — a long dress's legs onto
/// another body than its chest — decided away from the panel so it can be tested without ImGui.
/// <para/>
/// The garment's own part always goes onto the body picked above ("Refit onto body"); every other part goes there too
/// unless it is given a body of its own. Only the refit-onto side: a garment is read as made on one body.
/// <para/>
/// Only the whole garment's refit takes part bodies (<see cref="Offered"/>). A shoe or glove keeping its ends, or a race
/// picked under "Refit for", was measured against one body; there the part bodies are set aside, not forgotten, and the
/// parts holding one sit out of the refit until they can be used again (<see cref="TakingPart"/>).
/// </summary>
internal static class StudioPartBodies
{
    /// <summary>The body picked for a part as kept: none when it is the body every part goes onto anyway.</summary>
    internal static string? Override(string? mainDir, string pickedDir)
        => string.Equals(mainDir, pickedDir, StringComparison.OrdinalIgnoreCase) ? null : pickedDir;

    /// <summary>Whether part bodies can be used: the whole garment refitted, with no race picked under "Refit for".</summary>
    internal static bool Offered(RetargetInputs.Layout layout, bool explicitRace) => !layout.KeepEnds && !explicitRace;

    /// <summary>The part bodies in force: those kept, while they can be used; none otherwise. Never cleared here.</summary>
    internal static IReadOnlyDictionary<string, string> Effective(IReadOnlyDictionary<string, string> stored, bool offered)
        => offered ? stored : new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Whether a part holding a body of its own sits out of the refit: part bodies cannot be used now, or its body can no
    /// longer be read (uninstalled since, or no longer a body). Its sizes are that body's, and are never read against the
    /// main body's — two body mods laid out alike (Rue and LaRue) would silently give the main body's file.
    /// </summary>
    /// <param name="readable">Whether a body mod can be read now, by folder.</param>
    internal static bool SitsOut(string slot, IReadOnlyDictionary<string, string> stored, bool offered, Func<string, bool> readable)
        => stored.TryGetValue(slot, out string? dir) && (!offered || !readable(dir));

    /// <summary>The parts taking part in the refit: <paramref name="chosen"/>, less every part that sits out (see <see cref="SitsOut"/>).</summary>
    internal static List<string> TakingPart(IEnumerable<string> chosen, IReadOnlyDictionary<string, string> stored,
                                            bool offered, Func<string, bool> readable)
        => chosen.Where(s => !SitsOut(s, stored, offered, readable)).ToList();

    /// <summary>
    /// The sizes chosen to refit onto, less those of every part that sits out (see <see cref="SitsOut"/>): what a refit is
    /// assembled, keyed and named from, so such a part leaves no trace in it.
    /// </summary>
    internal static IReadOnlyDictionary<string, List<BodyOption>> Active(IReadOnlyDictionary<string, List<BodyOption>> to,
                                                                         IReadOnlyDictionary<string, string> stored, bool offered,
                                                                         Func<string, bool> readable)
        => stored.Count == 0 || to.Keys.All(s => !SitsOut(s, stored, offered, readable))
            ? to
            : to.Where(p => !SitsOut(p.Key, stored, offered, readable))
                .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    /// <summary>
    /// Whether the rows changed so that a part holding a body of its own became the garment's own part (a shoe keeping
    /// its feet is laid out by its legs). The garment's own part always goes onto the body picked above, so that body
    /// goes, with the sizes of it — not set aside: unticking the box does not bring it back.
    /// </summary>
    internal static bool DropsForPrimary(IReadOnlyDictionary<string, string> stored, string primary) => stored.ContainsKey(primary);

    /// <summary>Whether a part's chosen size is remembered for the body picked above: never for a part on a body of its
    /// own, whose size is that body's file.</summary>
    internal static bool Remembers(string slot, IReadOnlyDictionary<string, string> stored) => !stored.ContainsKey(slot);

    /// <summary>Whether a part is set aside: it holds a body of its own that cannot be used now.</summary>
    internal static bool SetAside(string slot, IReadOnlyDictionary<string, string> stored, bool offered)
        => !offered && stored.ContainsKey(slot);

    /// <summary>A part's body to refit onto: its folder and its sizes, or null sizes when it cannot be read.</summary>
    internal readonly record struct Target(string? Dir, BodySizeCatalog? Catalog);

    /// <summary>
    /// The body a part's sizes are of: its own, when it has one in <paramref name="bodies"/> (null sizes when that cannot
    /// be read — the part then sits out, see <see cref="SitsOut"/>); else the main one. The one place a part's body is
    /// looked up, so no lookup can miss it. The garment's own part never has one (see <see cref="DropsForPrimary"/>).
    /// </summary>
    internal static Target Resolve(string slot, string? mainDir, BodySizeCatalog? main,
                                   IReadOnlyDictionary<string, string> bodies, Func<string, BodySizeCatalog?> catalogOf)
        => bodies.TryGetValue(slot, out string? dir) ? new Target(dir, catalogOf(dir)) : new Target(mainDir, main);

    /// <summary>
    /// Each part's sizes at a new race on the body KEPT for it, set aside or not — what a race change keeps a chosen size
    /// by (see <see cref="RetargetInputs.StillOffered"/>).
    /// </summary>
    internal static Func<string, IReadOnlyList<BodyOption>> SizesAtRace(string? mainDir, BodySizeCatalog? main,
                                                                        IReadOnlyDictionary<string, string> stored,
                                                                        Func<string, BodySizeCatalog?> catalogOf, string? race)
        => slot => Resolve(slot, mainDir, main, stored, catalogOf).Catalog?.For(slot, race) ?? [];

    /// <summary>
    /// Whether the refit is one between body mods: some part goes onto another body mod than the garment was made on,
    /// or a race was picked (its bent bodies are another rig). With no part bodies this is the rule the tool always had:
    /// a "made for" body other than the refit-onto one.
    /// </summary>
    internal static bool Across(string? sourceDir, string? mainDir, IEnumerable<string?> partDirs, bool explicitRace)
        => explicitRace || AutoRefitTargets.Across(sourceDir ?? "", partDirs.Prepend(mainDir).Select(d => d ?? ""));

    /// <summary>
    /// The shapes of a garment kept on the body mod it was made on, with another part on another body, that the Studio
    /// refits: the garment's own part, the moved part, and whether a moved part that takes some of the garment's skin
    /// was measured too. Only a chest-led garment's legs were measured (2026-12-19, plan keep-own-body): with the chest on
    /// its own file or on another size of its body, against refitting onto one body. A garment whose skin goes down its
    /// legs was not shown to work, and Black Ivy's kind was shown to fail.
    /// </summary>
    internal static readonly IReadOnlyList<(string Garment, string Moved, bool SpanMeasured)> KeptOnOwnLifted =
        [("_top", "_dwn", false)];

    /// <summary>
    /// Whether <paramref name="movedSlot"/> can go onto another body while the garment's own
    /// <paramref name="garmentSlot"/> stays on the body it was made on: the shape was measured, and the moved part takes
    /// none of the garment's skin (see <see cref="KeptOnOwnSkin.Claim"/>) unless that was measured too.
    /// </summary>
    internal static bool Lifts(string garmentSlot, string movedSlot, bool claimsSkin)
        => KeptOnOwnLifted.Any(e => e.Garment == garmentSlot && e.Moved == movedSlot && (!claimsSkin || e.SpanMeasured));

    /// <summary>Why a part of a garment kept on its own body is held.</summary>
    internal enum KeptOnOwnReason
    {
        /// <summary>A shape not shown to work: never measured, or measured and failing (Black Ivy's kind).</summary>
        NotMeasured,

        /// <summary>The refit is done only with the new body's skin, and "Use the new body's skin" is off.</summary>
        NeedsNewSkin,
    }

    /// <summary>A part held, and why.</summary>
    internal readonly record struct KeptOnOwnHeld(string Slot, KeptOnOwnReason Why);

    /// <summary>
    /// The part that holds the refit of a garment whose own part stays on the body mod it was made on while another
    /// part taking part goes onto another (null when nothing holds): first a moved part that does not
    /// <see cref="Lifts"/>; then, with the new body's skin off, the first moved part. Never one when the garment
    /// moves off the body it was made on: that refit is supported as it always was.
    /// </summary>
    /// <param name="parts">Every other part taking part, with its body (see <see cref="TakingPart"/>).</param>
    /// <param name="claimsSkin">The moved parts that take some of the garment's skin (<see cref="KeptOnOwnSkin.Claim"/>).</param>
    /// <param name="layOnBody">Whether the refit uses the new body's skin, as it will run.</param>
    internal static KeptOnOwnHeld? HeldPart(string? sourceDir, string? mainDir, string garmentSlot,
                                            IEnumerable<(string Slot, string? Dir)> parts, IReadOnlySet<string> claimsSkin,
                                            bool layOnBody)
    {
        if (sourceDir == null || !string.Equals(sourceDir, mainDir, StringComparison.OrdinalIgnoreCase)) return null;
        var moved = parts.Where(p => p.Slot != garmentSlot && !string.Equals(p.Dir, mainDir, StringComparison.OrdinalIgnoreCase))
                         .Select(p => p.Slot).ToList();
        foreach (string slot in moved)
            if (!Lifts(garmentSlot, slot, claimsSkin.Contains(slot)))
                return new KeptOnOwnHeld(slot, KeptOnOwnReason.NotMeasured);
        return !layOnBody && moved.Count > 0 ? new KeptOnOwnHeld(moved[0], KeptOnOwnReason.NeedsNewSkin) : null;
    }

    /// <summary>Whether the refit is held (see <see cref="HeldPart"/>).</summary>
    internal static bool KeptOnOwnBody(string? sourceDir, string? mainDir, string garmentSlot,
                                       IEnumerable<(string Slot, string? Dir)> parts, IReadOnlySet<string> claimsSkin, bool layOnBody)
        => HeldPart(sourceDir, mainDir, garmentSlot, parts, claimsSkin, layOnBody) != null;

    /// <summary>
    /// The log line for a Studio refit of a garment kept on its own body that dropped the extras it carried from that
    /// body (piercings, nails, pubic hair): refitted whole between bodies, as every mixed refit is. Null when none were
    /// dropped.
    /// </summary>
    internal static string? ExtrasDroppedNote(int dropped, string bodyName, IEnumerable<string> movedParts)
        => dropped <= 0
            ? null
            : $"Kept on {bodyName} with {string.Join(", ", movedParts)} on another body: refitted whole between bodies, "
              + $"so {dropped} triangle{(dropped == 1 ? "" : "s")} of {bodyName}'s piercings, nails and pubic hair were dropped.";

    /// <summary>
    /// Whether a part's body is on the other side of the Rue line from the main one (see <see cref="AutoRefitTargets.IsRue"/>).
    /// Only warned of in the Studio: the refit is watched there, and previewed before it is saved.
    /// </summary>
    internal static bool RueApart(string mainDir, string? mainName, string partDir, string? partName)
        => AutoRefitTargets.IsRue(mainDir, mainName) != AutoRefitTargets.IsRue(partDir, partName);

    /// <summary>
    /// Every body the garment's skin may be drawn by, the lead's first (RefitCore.MatchSkinToBody with a list of bodies,
    /// as the automatic refit calls it):
    /// the lead's file, then each other part's on a body other than the main one, once.
    /// </summary>
    internal static List<string> TargetPaths(string leadPath, string? mainDir, IEnumerable<(string? Dir, string Path)> parts)
    {
        var paths = new List<string> { leadPath };
        foreach (var (dir, path) in parts)
            if (!string.Equals(dir, mainDir, StringComparison.OrdinalIgnoreCase)
                && !paths.Contains(path, StringComparer.OrdinalIgnoreCase))
                paths.Add(path);
        return paths;
    }

    /// <summary>
    /// One refit's sizes, each with the name of the body it goes onto, for RefitCore.OptionName's list of parts.
    /// The labels are the option's own (see <see cref="RetargetInputs.ToLabels"/>); when they are not one per part (a
    /// skin-only redraw) they are all the main body's.
    /// </summary>
    internal static List<(string Body, string Label)> NamedParts(IReadOnlyList<string> chosen, IReadOnlyList<string> labels,
                                                                 string mainName, Func<string, string> bodyNameOf)
        => labels.Count == chosen.Count
            ? chosen.Select((s, i) => (bodyNameOf(s), labels[i])).ToList()
            : labels.Select(l => (mainName, l)).ToList();

    /// <summary>
    /// Whether a part already has its choice, which a remembered size never fills over (see
    /// <see cref="RememberedTargets.Fillable"/>): a size chosen, or a body of its own — the remembered sizes are the main
    /// body's files, never that one's.
    /// </summary>
    internal static bool HasChoice<T>(string slot, IReadOnlyDictionary<string, T> to, IReadOnlyDictionary<string, string> stored)
        => to.ContainsKey(slot) || stored.ContainsKey(slot);

    /// <summary>The part bodies with <paramref name="slot"/>'s taken out: the part is left out of the refit.</summary>
    internal static Dictionary<string, string> Without(IReadOnlyDictionary<string, string> stored, string slot)
        => stored.Where(p => p.Key != slot).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
}
