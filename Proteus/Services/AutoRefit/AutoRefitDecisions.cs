using System;
using System.Collections.Generic;
using System.Linq;
using Confidence = Proteus.Services.BodySizeMatch.Confidence;

namespace Proteus.Services;

/// <summary>
/// The choices the automatic refit makes without asking — which size, which body, whether to act at all — kept apart
/// from the watcher's threading and IPC so each can be tested on plain values.
/// </summary>
internal static class AutoRefitDecisions
{
    /// <summary>The body slots the automatic refit acts on, in the order a design changing several is worked through.</summary>
    internal static readonly string[] Slots = ["_top", "_dwn", "_glv", "_sho"];

    /// <summary>The accessory slots a garment can be modded onto — a jacket on a necklace — refitted as the body part
    /// its cloth covers (see <see cref="AccessoryCover"/>). Never a body slot: every body-part loop goes over
    /// <see cref="Slots"/>.</summary>
    internal static readonly string[] AccessorySlots = ["_nek", "_ear", "_wrs", "_rir", "_ril"];

    /// <summary>Every slot a walk looks at, body slots first: a top and the jacket on its necklace put on together are
    /// worked through top first, so the jacket finds the top's reading and its outcome.</summary>
    internal static readonly string[] WornSlots = [.. Slots, .. AccessorySlots];

    internal static bool IsAccessory(string slot) => Array.IndexOf(AccessorySlots, slot) >= 0;

    /// <summary>Words in a body mod's name that name no body: shared by so many, or so generic, that an option carrying
    /// one says nothing about which body it is a size of.</summary>
    private static readonly HashSet<string> NotABody = new(StringComparer.OrdinalIgnoreCase)
    {
        "body", "bodies", "all", "one", "the", "and", "for", "nsfw", "sfw", "default", "size", "sizes", "small", "medium",
        "large", "mod", "mods", "version", "edit", "base",
    };

    private static readonly System.Text.RegularExpressions.Regex Word = new(@"[\p{L}\p{N}]{3,}",
        System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The words of a name as <see cref="NamesABody"/> compares them: letters and digits, three or more, any case.</summary>
    internal static IEnumerable<string> Words(string name)
        => Word.Matches(name).Select(m => m.Value.ToLowerInvariant()).Where(w => !w.All(char.IsDigit));

    /// <summary>
    /// Whether an author's option names a body — Scarlet's "Neolithe XS", "Bibo+ M" — so the piece already comes in the
    /// author's sizes for bodies and is left to them. By a word of an installed body mod's name or folder, never a word
    /// any body's sizes use: "Puffy" and "Gen C" are Neolithe sizes, and a mod named "puffy …" must not make every
    /// option called "Puffy" a body's. "Small", "Medium", "Large" name no body.
    /// </summary>
    /// <param name="bodyNames">Every installed body mod's name and folder.</param>
    /// <param name="sizeWords">Every word of every installed body's size labels and sections.</param>
    internal static bool NamesABody(string option, IEnumerable<string> bodyNames, IReadOnlySet<string> sizeWords)
    {
        var bodies = bodyNames.SelectMany(Words).Where(w => !NotABody.Contains(w) && !sizeWords.Contains(w))
                              .ToHashSet(StringComparer.Ordinal);
        return Words(option).Any(bodies.Contains);
    }

    /// <summary>
    /// The part of the body a piece worn in <paramref name="slot"/> is refitted on when it keeps its own end: the legs
    /// for shoes, the chest model for gloves (it carries the arms to the wrists). Null for every other slot, which is
    /// refitted as it always was. See <see cref="KeepEnds"/>.
    /// </summary>
    internal static string? LimbOf(string slot) => slot switch
    {
        "_sho" => "_dwn",
        "_glv" => "_top",
        _ => null,
    };

    /// <summary>How the new body's skin goes into an unattended refit: cut to where the garment drew its own, whether
    /// the cloth is pushed clear of the body wherever it is buried in it, and whether a top's cut skin is carried on in
    /// under its cloth (see <see cref="BodyRetarget.TuckUnderCloth"/>), and whether a top's cloth buried in a far larger
    /// new breast is cleared out of it from deeper than usual (see <see cref="BodyRetarget.DeepClearDepth"/>), and whether a
    /// top's cloth the refit carried further off the new chest than its author put it comes back toward the author's
    /// standoff (see <see cref="BodyRetarget.KeepStandoff"/>), and whether the tuck also draws open skin through which the
    /// top's inside would show (see <see cref="BodyRetarget.TuckSeeReach"/>), and whether a relax round may never lay the
    /// cloth's faces onto skin through their middles (see <see cref="BodyRetarget.RelaxSinkTolerance"/>).</summary>
    internal readonly record struct SkinRule(bool CutHidden, bool ClearBody, bool TuckUnderCloth, bool DeepClear,
                                             bool KeepStandoff, bool SeeInside, bool RelaxSinkGuard);

    /// <summary>
    /// The new body's skin goes in whole: nobody is watching an unattended refit to catch the holes an author's cut can
    /// leave on another body. The game's own gear is the exception. Its cloth is buried in the game's body on purpose —
    /// the game draws no chest skin under a worn top, only the skin the top carries at its openings — so the skin goes
    /// where the game puts it, and the cloth is cleared of the body. The Neo-Ishgardian Top of Maiming on Neolithe's
    /// neobelly SFW M: 679 cm² of skin through the cloth whole, 224 cut, 193 cut and cleared.
    /// <para/>
    /// And a top's cut skin is tucked in under its cloth: the game ends its skin at the neckline, turned in under the
    /// cloth, and laid onto a fuller bust that edge lands on top of the breast while the neckline rides out with it — Dirndl's
    /// Bodice on Neolithe's Almond XS showed the inside of its back through the bust.
    /// </summary>
    /// <param name="gameGear">The piece is drawn from the game's own file, not a mod's.</param>
    internal static SkinRule SkinFor(bool gameGear)
        => gameGear ? new SkinRule(true, true, true, true, true, true, true)
                    : new SkinRule(false, false, false, false, false, false, false);

    /// <summary>
    /// The piece is the game's own: no mod serves it, or the mod serving it is one Proteus made for a game item — it
    /// serves nothing, at any path, but refits recorded as made from the game's own garment. Refitted again onto another
    /// body it is still the game's garment underneath. The whole mod is judged, not the worn path: a modder's male-only
    /// top baked to the wearer's race serves only the refit at the wearer's path, its own model sitting at another. A
    /// mod Proteus made to hold a hand refit of a modder's garment holds nothing but refits too, but none from the game.
    /// A mod shipping the game's model (a recolour, a "— Proteus edit" copy) serves its own file, and is a mod.
    /// </summary>
    /// <param name="madeByProteus">The mod's manifest names Proteus as its author — see
    /// <see cref="RefitModService.IsMadeByProteus"/>.</param>
    internal static bool IsGameGear(string? modRoot, string gamePath, IReadOnlyList<PenumbraModMeta.Redirect> redirects,
                                    BodyRetargetWriter.Record? record, bool madeByProteus)
    {
        if (modRoot == null) return true;
        if (record == null || !madeByProteus) return false;
        var fromGame = record.Options.Where(e => e.FromGame).Select(e => RefitCore.Normal(e.File))
                             .ToHashSet(StringComparer.Ordinal);
        return redirects.Any(d => RefitCore.Normal(d.GamePath) == RefitCore.Normal(gamePath))
               && redirects.All(d => fromGame.Contains(RefitCore.Normal(d.File)));
    }

    /// <summary>
    /// Whether a mod's own sizes are looked at before refitting: only for a mod's garment refitted as the race it is
    /// drawn as. The author's sizes are of the drawn race; a garment baked or bent into another is measured against
    /// bodies of that one, which those sizes were never made between.
    /// </summary>
    internal static bool AuthorSizesApply(string? modRoot, RacialModelBake.Route route) => modRoot != null && !route.Any;

    /// <summary>
    /// Whether BOTH sides of an automatic refit have bodies of a race — what <see cref="RefitCore.Route"/> bends racial
    /// gear down by. The refit-onto mod's side is <paramref name="targetHas"/>. The made-for side is the game's own
    /// bodies for the game's own gear, which most races have none of (<paramref name="gameBodyRaces"/>, as
    /// <c>"0201"</c> codes); a mod's garment was made on some body mod, and is read on whichever it is.
    /// </summary>
    internal static Func<ushort, bool> ShapeBodies(Func<ushort, bool> targetHas, bool gameMade,
                                                   IReadOnlySet<string>? gameBodyRaces)
        => code => targetHas(code) && (!gameMade || gameBodyRaces?.Contains($"{code:D4}") == true);

    /// <summary>Whether a reading is sure enough to refit from unattended.</summary>
    internal static bool Proceed(Confidence confidence)
        => confidence is Confidence.Exact or Confidence.Likely or Confidence.Guess;

    /// <summary>
    /// Whether the reading from before the whole read (<paramref name="earlier"/>) stands in place of the one after it
    /// (<paramref name="now"/>): a whole read must never turn a reading that can be refitted from unattended into one that
    /// can't, where the two tie. With "fix pubes" (a one-size copy of a Bibo+ legs size) installed, Geometric's Small skirt
    /// shares 60.4% with it and 60.3% with Bibo+ read whole; <see cref="Prefer"/> gives that tie to the larger pack, and
    /// Bibo+ ranks its Type A/B/C Small sizes Ambiguous — too close for the garment to tell apart — where builds before
    /// the whole read refitted it from the copy at Guess. That Guess is no better evidence: a one-size mod has no
    /// runner-up, so it ranks at least Guess whenever its file reads and at least <see cref="BodySizeMatch.MinEvidence"/>
    /// garment points touch it (else TooLittle, or Ambiguous through a cloth reading or an unreadable file). Kept anyway,
    /// as every earlier build did, over a refusal.
    /// <para/>
    /// Only inside the tie band: the earlier mod's share in the new reading's family (<paramref name="earlierShareInNow"/>,
    /// null when not in it) must be within <see cref="TieMargin"/> of that family's best (<paramref name="bestInNow"/>).
    /// Outside it the whole read showed the earlier mod sharing clearly less, and the refusal stands.
    /// </summary>
    internal static bool KeepEarlier(Pick? now, Pick? earlier, float? earlierShareInNow, float bestInNow)
        => earlier != null && Proceed(earlier.Confidence)
           && (now == null || (!Proceed(now.Confidence) && !string.Equals(now.Dir, earlier.Dir, StringComparison.OrdinalIgnoreCase)))
           && earlierShareInNow is { } share && share >= bestInNow - TieMargin - 1e-6f;

    /// <summary>The less sure of two readings: Exact, then Likely, Guess, Ambiguous, and no evidence below all of them.</summary>
    internal static Confidence Lower(Confidence a, Confidence b) => Rank(a) >= Rank(b) ? a : b;

    private static int Rank(Confidence c) => c switch
    {
        Confidence.Exact => 0,
        Confidence.Likely => 1,
        Confidence.Guess => 2,
        Confidence.Ambiguous => 3,
        Confidence.TooLittle => 4,
        _ => 5,
    };

    /// <summary>
    /// The option a remembered size names, among <paramref name="options"/> (one slot, one race): the same file, or
    /// failing that the same option by group, heading and name — the same size at another race.
    /// <para/>
    /// A size kept before a body's chests were sizes (<see cref="BodySizeCatalog.IsShape"/>) names only the model: of
    /// that model's chests, the one worn, else the one ticked, else the default.
    /// </summary>
    internal static BodyOption? Resolve(IReadOnlyList<BodyOption> options, BodySizeRef? size, BodyOption? worn = null,
                                        IReadOnlyDictionary<string, List<string>>? selected = null)
    {
        if (size == null) return null;
        string rel = RefitCore.Normal(size.Rel);
        if (options.FirstOrDefault(o => RefitCore.Normal(o.Rel) == rel) is { } exact) return exact;
        string file = RefitCore.Normal(BodySizeCatalog.FileOf(size.Rel));
        var sameFile = options.Where(o => RefitCore.Normal(BodySizeCatalog.FileOf(o.Rel)) == file).ToList();
        if (sameFile.Count > 0)
            return worn != null && sameFile.Contains(worn) ? worn : BodySizeCatalog.PickShape(sameFile, selected);
        return options.FirstOrDefault(o => Same(o.Group, size.Group) && Same(o.Section, size.Section)
                                           && Same(o.Name, size.Name));
    }

    /// <summary>
    /// The size to start a part on when none is known: the first the author lists — of a body whose chests are sizes,
    /// the first model's default chest, not whatever chest happens to come first.
    /// </summary>
    internal static BodyOption FirstSize(IReadOnlyList<BodyOption> options)
    {
        var first = options[0];
        if (!BodySizeCatalog.IsShape(first)) return first;
        string file = RefitCore.Normal(BodySizeCatalog.FileOf(first.Rel));
        return BodySizeCatalog.PickShape(
            options.Where(o => RefitCore.Normal(BodySizeCatalog.FileOf(o.Rel)) == file).ToList(), null);
    }

    /// <summary>A size to remember, from the option picked.</summary>
    internal static BodySizeRef RefOf(BodyOption option)
        => new() { Rel = option.Rel, Group = option.Group, Section = option.Section, Name = option.Name };

    // ── choosing a body per part (Settings) ─────────────────────────────────

    /// <summary>
    /// <paramref name="body"/> picked for <paramref name="slot"/> in Settings.
    /// <para/>
    /// The first body a collection is given goes onto every part it has, so one pick still sets everything up: the chest
    /// and legs wait for the size the character wears in it (<see cref="ApplySnapshot"/>), else take its first size for
    /// the race — a deliberate exception to never guessing a size, asked for, and said in Settings — and hands and feet
    /// are matched. Picked again later for one part, only that part changes: a chest or legs then waits for the size
    /// worn in the new body and is left unchosen without one; hands and feet are matched. That holds across the Rue line
    /// too (see <see cref="AutoRefitTargets.IsRue"/>): a Rue part beside another body's keeps its own pick, and the refit
    /// leaves a part across that line out of a garment's (<see cref="AutoRefitTargets.TargetFor"/>,
    /// <see cref="AutoRefitTargets.CoveredAcrossRue"/>), which Settings says (<see cref="AutoRefitTargets.RueSides"/>).
    /// "Forget this collection's body" and one pick still put one body on every part. A part set to None is filled only
    /// by a body picked for itself.
    /// </summary>
    /// <param name="race">The player's race; null while it cannot be told, when sizes wait for it.</param>
    /// <param name="canReadWorn">The collection is the one the player wears, so what is worn in it can be read.</param>
    /// <returns>The parts given the body's first size there and then, for Settings to say so.</returns>
    internal static List<string> ChooseBody(AutoRefitPreference pref, string slot, BodyModIndex.Entry body, string? race,
                                            bool canReadWorn)
    {
        var prefilled = new List<string>();
        if (!pref.HasAnyBody())
        {
            foreach (string part in Slots)
            {
                if (body.Catalog.For(part, race).Count == 0) continue;
                if (part != slot && pref.IsNone(part)) continue;   // the player's choice, not a part still to fill
                pref.SetBody(part, body.Dir);
                pref.SetSize(part, null);
                if (part is not ("_top" or "_dwn")) continue;
                if (!canReadWorn && race != null)
                {
                    pref.SetSize(part, RefOf(FirstSize(body.Catalog.For(part, race))));
                    prefilled.Add(part);
                }
                else pref.PendingFill[part] = true;
            }
            return prefilled;
        }

        if (string.Equals(pref.BodyOf(slot), body.Dir, StringComparison.OrdinalIgnoreCase)) return prefilled;
        pref.SetBody(slot, body.Dir);
        pref.SetSize(slot, null);
        if (slot is "_top" or "_dwn" && canReadWorn) pref.PendingFill[slot] = false;
        return prefilled;
    }

    /// <summary>
    /// Whether a piece worn in <paramref name="slot"/> is left alone because of a part set to None: its own, or the one it
    /// is sized by — the chest for gloves and for gear on accessory slots, the legs for shoes.
    /// </summary>
    internal static bool LeftByNone(AutoRefitPreference pref, string slot)
        => pref.IsNone(slot) || pref.IsNone(AutoRefitTargets.LeadSlot(slot)) || (IsAccessory(slot) && pref.IsNone("_top"));

    /// <summary>
    /// Fill the parts waiting for a size (<see cref="AutoRefitPreference.PendingFill"/>) from what the character wears in
    /// each one's body: the size worn; else, for the first body picked, its first size for the race; else nothing, the
    /// part left unchosen. A part whose body has no sizes for the race stops waiting. Nothing is filled before the race is
    /// known, and a part whose body changed since <paramref name="wornIn"/> was read keeps waiting for the next reading.
    /// </summary>
    /// <param name="targets">The preference's parts and bodies at the race (see <see cref="AutoRefitTargets"/>), with what
    /// is worn in each.</param>
    /// <param name="wornIn">The body each part's worn size was read in; null when nothing worn could be read, which
    /// settles every waiting part by its fallback.</param>
    /// <param name="prefilled">The parts given a first size.</param>
    /// <returns>Whether anything changed — the only time the settings need saving.</returns>
    internal static bool ApplySnapshot(AutoRefitPreference pref, AutoRefitTargets targets,
                                       IReadOnlyDictionary<string, string>? wornIn, out List<string> prefilled)
    {
        prefilled = [];
        if (pref.PendingFill.Count == 0 || targets.Race == null) return false;
        bool changed = false;
        foreach (var (slot, firstIfNone) in pref.PendingFill.ToList())
        {
            if (wornIn != null && (!wornIn.TryGetValue(slot, out string? readIn)
                                   || !string.Equals(readIn, pref.BodyOf(slot), StringComparison.OrdinalIgnoreCase)))
                continue;
            var options = targets.Options(slot);
            if (wornIn != null && targets.Worn(slot) is { } worn && options.Contains(worn))
                pref.SetSize(slot, RefOf(worn));
            else if (firstIfNone && options.Count > 0)
            {
                pref.SetSize(slot, RefOf(FirstSize(options)));
                prefilled.Add(slot);
            }
            else pref.PendingFill.Remove(slot);
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// The size of a part nobody chose — hands or feet — to go with the size that was: the option in the same heading
    /// with the same name ("SFW M" under "--- DEFAULT ---" beside the chest's own), then by name alone, then the first
    /// of the same heading. Failing all of those, the size the character already wears there, and then the first the
    /// author lists — a body mod with one pair of hands has exactly one answer.
    /// </summary>
    /// <remarks>A body whose chests are sizes (<see cref="BodySizeCatalog.IsShape"/>, NIRÆ) names its chests by build
    /// ("Slim · Small Perky") and its legs by build and hips ("Slim · Small hips"): the two go together by build, the
    /// worn one first, else the build's first legs or default chest. A chest drawn from a physics variant of a build's
    /// model (NIRÆ's "Squish", #59) is that build's chest, so legs nobody chose follow its build — even when the legs worn
    /// are another build's.</remarks>
    internal static BodyOption? Companion(IReadOnlyList<BodyOption> options, BodyOption? anchor, BodyOption? worn)
    {
        if (options.Count == 0) return null;
        if (anchor != null && OfBuild(options, anchor) is { Count: > 0 } build)
            return worn != null && build.Contains(worn) ? worn : BodySizeCatalog.PickShape(build, null);
        if (anchor != null && ByAnchor(options, anchor) is { } matched) return matched;
        if (worn != null && options.Contains(worn)) return worn;
        return FirstSize(options);
    }

    /// <summary>The options of <paramref name="anchor"/>'s build, across a chest entry and its legs; null when neither
    /// side is a chest entry.</summary>
    private static List<BodyOption>? OfBuild(IReadOnlyList<BodyOption> options, BodyOption anchor)
    {
        if (BodySizeCatalog.IsShape(anchor) && anchor.Section.Length > 0)
            return options.Where(o => !BodySizeCatalog.IsShape(o)
                                      && o.Label.StartsWith(anchor.Section + " · ", StringComparison.OrdinalIgnoreCase))
                          .ToList();
        if (!BodySizeCatalog.IsShape(anchor) && options.Any(BodySizeCatalog.IsShape))
            return options.Where(o => BodySizeCatalog.IsShape(o) && o.Section.Length > 0
                                      && anchor.Label.StartsWith(o.Section + " · ", StringComparison.OrdinalIgnoreCase))
                          .ToList();
        return null;
    }

    /// <summary>The part of <see cref="Companion"/> that goes by the size chosen alone; null when nothing is named for it.</summary>
    internal static BodyOption? ByAnchor(IReadOnlyList<BodyOption> options, BodyOption anchor)
        => options.FirstOrDefault(o => Same(o.Section, anchor.Section) && Same(o.Name, anchor.Name))
           ?? options.FirstOrDefault(o => Same(o.Name, anchor.Name))
           ?? (anchor.Section.Length > 0 ? options.FirstOrDefault(o => Same(o.Section, anchor.Section)) : null);

    /// <summary>
    /// Whether a reading of ANOTHER part than the garment's own slot is good enough to refit that part too. A clear
    /// reading is; so is a guess that lands on the same size, under the same heading, as the garment's own slot — the
    /// author built the outfit on one body, and the two readings agree on which.
    /// </summary>
    internal static bool AcceptOther(BodySizeMatch.Ranking ranking, BodyOption primarySource)
        => ranking.Best is { } best
           && (ranking.Preselect
               || (ranking.Confidence == Confidence.Guess && Same(best.Option.Section, primarySource.Section)
                   && Same(best.Option.Name, primarySource.Name)));

    /// <summary>The two options are the same model of the same body mod — a refit between them has nothing to do.</summary>
    internal static bool SameFile(string sourceDir, BodyOption source, string targetDir, BodyOption target)
        => string.Equals(sourceDir, targetDir, StringComparison.OrdinalIgnoreCase)
           && RefitCore.Normal(source.Rel) == RefitCore.Normal(target.Rel);

    /// <summary>The body a garment was made on, and how sure the reading is.</summary>
    internal sealed record Pick(string Dir, BodyOption Option, Confidence Confidence, bool FromCloth);

    // ── which body mod it was made on ────────────────────────────────────────
    //
    // Measured over 28 installed body mods: ranking every size of every mod (BodySizeMatch.Rank) to find a chest's body
    // took 14 s and allocated 3.4 GB — the garbage collector's pauses froze the game for the length of it. So the mod
    // is chosen first from a far cheaper reading (BodySizeMatch.Shared: the share of the garment's skin points lying
    // exactly on a body's vertices), and only the chosen mod is ranked. That reading tells body FAMILIES apart
    // cleanly — a Neolithe chest shares 41% with Neolithe's sizes and at most 1% with any other body mod — and, across
    // every size, the mod within a family: a LaRue chest shares 56% with LavaBod+'s own LaRue sizes and 41% with Rue's.
    // It cannot tell sizes of one mod apart (all of Neolithe's chests share the same 42%), which is Rank's job.

    /// <summary>How many of a mod's sizes are read to place it in a family.</summary>
    internal const int Samples = 3;

    /// <summary>
    /// How many of a family mod's sizes are read to choose between the family's mods. Not every size: Neolithe has 114
    /// chests, and reading them all for each of its forks cost a gigabyte to settle what a dozen settle as well.
    /// </summary>
    internal const int ChoiceSamples = 12;

    /// <summary>Below this share with every body, the garment's skin matches no installed body at all.</summary>
    internal const float MinShared = 0.05f;

    /// <summary>
    /// A mod within this of the best sampled share is in the garment's family. Generous: three samples can miss the
    /// sizes that share the most.
    /// </summary>
    internal const float FamilyMargin = 0.10f;

    /// <summary>Mods within this of the best share over every size are the same answer — usually one body and its fork.</summary>
    internal const float TieMargin = 0.02f;

    /// <param name="Share">The best share of any size read.</param>
    /// <param name="Preferred">The body mod refitted onto: among equals, a garment that already fits it stays on it.</param>
    /// <param name="Enabled">Switched on in the collection — what the player wears is what their gear was likely made for.</param>
    /// <param name="Sizes">How many sizes it offers: among equals, a body pack before a one-body copy of it.</param>
    internal readonly record struct ModShare(string Dir, float Share, bool Preferred, bool Enabled, int Sizes);

    /// <summary>
    /// <paramref name="count"/> of a mod's sizes spread evenly over the author's order, first and last included — with
    /// the default, the first, the middle and the last.
    /// </summary>
    internal static List<BodyOption> SamplesOf(IReadOnlyList<BodyOption> options, int count = Samples)
    {
        if (options.Count <= count) return options.ToList();
        var picked = new List<BodyOption>(count);
        for (int i = 0; i < count; i++)
            picked.Add(options[(int)Math.Round(i * (options.Count - 1) / (double)(count - 1))]);
        return picked.Distinct().ToList();
    }

    /// <summary>The mods in the garment's family, from their sampled shares, in the order given. Empty when the garment
    /// matches no installed body.</summary>
    internal static List<string> Family(IReadOnlyList<ModShare> sampled)
    {
        if (sampled.Count == 0) return [];
        float best = sampled.Max(m => m.Share);
        if (best < MinShared) return [];
        return sampled.Where(m => m.Share >= best - FamilyMargin).Select(m => m.Dir).ToList();
    }

    /// <summary>A body mod to read every size of (<see cref="ReadWhole"/>); its share also stands for each fork.</summary>
    internal sealed record WholeRead(string Dir, IReadOnlyList<string> Forks);

    /// <summary>
    /// Which sampled mods to read every size of before the family is formed (#143): those a mod read whole clearly
    /// out-shares. Three samples of Neolithe's 114 chests shared 61.2% with Slay Ride's top, while ProteusDress — a
    /// one-size copy of Neolithe's SFW smallclothes body — was read whole and shared 97.8%, so Neolithe never entered the
    /// family and the copy was taken for the body the top was made on (its own Almond XS shares 100%).
    /// <para/>
    /// A leader is a mod every size of which was sampled: never the game's body (one size per race: every game garment
    /// would trigger, and its reading is exact already). It must share at least <see cref="WeakShare"/> (so the best
    /// share after the read stays non-weak and nearness is reached exactly as before), more than <see cref="TieMargin"/>
    /// above every partly-sampled mod, and — when the game's body is in the search order — more than the tie margin above
    /// it: a copy that only ties the game's own body proves no sampling miss. A tie between a copy and its pack goes to
    /// <see cref="Prefer"/> as before; triggering on ties would read Neolithe whole for every Neolithe garment.
    /// <para/>
    /// Read whole: every partly-sampled mod whose samples share at least <paramref name="floor"/> — by default
    /// <see cref="WeakShare"/> (25%): with a lower floor Geometric's skirts read Tre (16.9% sampled) and lithe (6.9%) whole
    /// for nothing, changing no answer — one member per step-1 geometry
    /// key (forks: the preferred, then the switched-on, then the first given); groups in the order <see cref="Prefer"/>
    /// ranks their read member — preferred, switched on, larger pack, first given — so a caller stopping at a 100% share
    /// never loses a tie to a pack it did not read. Empty when nothing leads.
    /// </summary>
    internal static List<WholeRead> ReadWhole(IReadOnlyList<ModShare> sampled, IReadOnlyDictionary<string, string> geometry,
                                              float floor = WeakShare, int samples = Samples)
    {
        var leaders = sampled.Where(m => m.Sizes <= samples
                                         && !string.Equals(m.Dir, VanillaBodyCatalog.Key, StringComparison.OrdinalIgnoreCase))
                             .ToList();
        var partial = sampled.Where(m => m.Sizes > samples).ToList();
        if (leaders.Count == 0 || partial.Count == 0) return [];
        float lead = leaders.Max(m => m.Share);
        // "At most the tie margin above" is inclusive: 1e-6 absorbs float rounding at the boundary (0.612 + 0.02).
        if (lead < WeakShare || lead <= partial.Max(m => m.Share) + TieMargin + 1e-6f) return [];
        foreach (var m in sampled)
            if (string.Equals(m.Dir, VanillaBodyCatalog.Key, StringComparison.OrdinalIgnoreCase) && lead <= m.Share + TieMargin + 1e-6f)
                return [];

        // Groups in the order Prefer ranks their read member (preferred, switched on, larger pack, first given): the caller
        // stops once one shares 100%, and anything still unread would have lost a tie to it, so the answer is unchanged.
        return partial.Where(m => m.Share >= floor)
                      .Select((m, i) => (m, i))
                      .GroupBy(x => geometry.TryGetValue(x.m.Dir, out var g) ? g : "\0" + x.m.Dir, StringComparer.Ordinal)
                      .Select(g => (g, first: g.Min(x => x.i),
                                    read: g.OrderByDescending(x => x.m.Preferred).ThenByDescending(x => x.m.Enabled)
                                           .ThenBy(x => x.i).First()))
                      // The last tie by the group's FIRST member: step 2 keeps one member per fork group where its first
                      // member stood, and Prefer's last tie-break is that position.
                      .OrderByDescending(x => x.read.m.Preferred).ThenByDescending(x => x.read.m.Enabled)
                      .ThenByDescending(x => x.read.m.Sizes).ThenBy(x => x.first)
                      .Select(x => new WholeRead(x.read.m.Dir, x.g.Select(y => y.m.Dir)
                                                               .Where(d => !string.Equals(d, x.read.m.Dir, StringComparison.OrdinalIgnoreCase))
                                                               .ToList()))
                      .ToList();
    }

    /// <summary>
    /// The one mod to rank the garment's sizes in, from each family mod's best share over every size: the highest, and
    /// among those within <see cref="TieMargin"/> of it, the preferred body, then one switched on, then the larger pack.
    /// </summary>
    internal static string? Choose(IReadOnlyList<ModShare> full) => Choose(full, out _);

    /// <inheritdoc cref="Choose(IReadOnlyList{ModShare})"/>
    /// <param name="decidedBy">What decided: "share" when one mod alone is in the tie band, else the rule that broke the
    /// tie — "preferred", "switched on", "larger pack" or "order".</param>
    internal static string? Choose(IReadOnlyList<ModShare> full, out string decidedBy)
    {
        decidedBy = "share";
        if (full.Count == 0) return null;
        float best = full.Max(m => m.Share);
        if (best < MinShared) return null;
        var (dir, rule) = Prefer(full.Select((m, i) => (m.Dir, m.Preferred, m.Enabled, m.Sizes, i, m.Share >= best - TieMargin)));
        decidedBy = rule;
        return dir;
    }

    /// <summary>
    /// Among equal answers: the preferred body, then one switched on, then the larger pack, then the first given. The
    /// one order both readings break ties in.
    /// <para/>
    /// "Switched on" is what the caller says it is: the automatic refit passes the player's collection, the size set a
    /// mod the size table resolves a body to (<see cref="SizeSetRefit.Request.KnownBody"/>), since it has no collection.
    /// Not yet handled: in the automatic refit, a tie between a body mod and an outfit or underwear mod shipping the same
    /// skin with both switched on still goes to the larger pack (Rue+ against "Elegy - Sylvie Bra &amp; Panties"), and in
    /// either reading so does a tie between two mods the table does not resolve to.
    /// </summary>
    private static (string Dir, string Rule) Prefer(IEnumerable<(string Dir, bool Preferred, bool Enabled, int Sizes, int Index, bool Equal)> all)
    {
        var band = all.Where(x => x.Equal).ToList();
        var ranked = band.OrderByDescending(x => x.Preferred)
                         .ThenByDescending(x => x.Enabled)
                         .ThenByDescending(x => x.Sizes)
                         .ThenBy(x => x.Index)
                         .ToList();
        if (ranked.Count == 1) return (ranked[0].Dir, "share");
        // The first rule on which the winner differs from the runner-up decided.
        var (w, r) = (ranked[0], ranked[1]);
        string rule = w.Preferred != r.Preferred ? "preferred"
                    : w.Enabled != r.Enabled ? "switched on"
                    : w.Sizes != r.Sizes ? "larger pack"
                    : "order";
        return (w.Dir, rule);
    }

    // ── when no body matches exactly ─────────────────────────────────────────
    //
    // A garment made on an earlier release of its body mod shares next to nothing exactly with what is installed now:
    // "Yet Another Too Tight Top+" (2023, YAB) shared 1.2% with YAB+ 4.2 — and 12.2% with Bibo+, which YAB descends
    // from. Bibo+ won the family, the top was refitted from Bibo+ Nude Small, and the bust came through it by 13 mm. Below
    // WeakShare the family is read by how close the garment's skin lies to each body instead (BodySizeMatch.Near).

    /// <summary>
    /// Below this best exact share the exact reading cannot place the garment. A garment cut from an installed body
    /// shares 40–56% with its family; the YAB top's best, an ancestor's, was 12%.
    /// </summary>
    internal const float WeakShare = 0.25f;

    /// <summary>
    /// Closer than this to the best sampled body — metres, at the 90th percentile — a mod is in the family. Generous, as
    /// <see cref="FamilyMargin"/> is: three samples can miss the size the garment was made on.
    /// </summary>
    internal const float NearFamilyMargin = 0.0015f;

    /// <summary>
    /// Further than this from even the closest body, the garment matches none of them closely enough to be refitted
    /// unattended. The YAB top lay 0.8 mm from an old YAB S and 2.8 mm from YAB+ 4.2; Bibo+, the wrong answer, 4.3.
    /// </summary>
    internal const float NearMax = 0.003f;

    /// <summary>
    /// The closest body must be this much closer than the closest OTHER body, or the reading is no clearer than two
    /// bodies' guesses: an old Bibo+ top lay 2.5 mm from Tre and 2.7 from Bibo+ (0.93). The YAB top, with no copy of its
    /// own old body installed, lay 2.8 mm from YAB+ 4.2 and 3.4 from the next (0.82). The ratio Rank calls Likely.
    /// </summary>
    internal const float NearClearRatio = 0.85f;

    /// <summary>
    /// Fewer than this share of the garment's skin points within reach of any body, and the nearness reading has nothing
    /// to say (<see cref="NearVerdict.NoReading"/>): what little it measured is not the garment.
    /// </summary>
    internal const float NearReached = 0.5f;

    /// <summary>Too few of the garment's <paramref name="points"/> lie near any body to tell by (<see cref="NearReached"/>).</summary>
    internal static bool TooFewReached(int reached, int points) => reached < points * NearReached;

    /// <summary>
    /// A centimetre off at the 90th percentile, the garment's skin lies on none of the bodies, and being nearer one of
    /// them says nothing about which it was made on (<see cref="NearVerdict.NoReading"/>). A Tre top read 20 mm from Tre
    /// and 15 from LavaBod+.
    /// </summary>
    internal const float NearNone = 0.01f;

    /// <summary>
    /// The exact answer is kept on nearness's doubt only while the nearest body lies within this: a sculpt moves a
    /// garment's skin a few millimetres off its body, not the best part of a centimetre. Further, the garment lies near
    /// none of them, and is not refitted from any.
    /// </summary>
    internal const float NearDoubtMax = 0.005f;

    /// <param name="Distance">How far the garment's skin lies from the closest size read (see BodySizeMatch.Near).</param>
    /// <param name="Body">What that closest size IS — its skin's geometry, so a fork that re-saved the same mesh with other
    /// materials is still the same body. Two mods are one answer only when their closest is the same skin. A mod that
    /// read the nearest body's skin among its sizes has that skin as its closest, so a fork sharing the file is caught;
    /// a pack whose own closest is another body nearly as near is a rival, never hidden behind a file it shares. A fork
    /// whose samples missed that size reads as another body, and the reading is refused rather than guessed.</param>
    internal readonly record struct ModNear(string Dir, float Distance, bool Preferred, bool Enabled, int Sizes,
                                            string? Body = null);

    /// <summary>What the nearness reading said.</summary>
    internal enum NearVerdict
    {
        /// <summary>One mod, clearly.</summary>
        Chosen,

        /// <summary>Nothing to measure: most of the garment's skin lies further than the cap from every body, or even the
        /// closest body is a centimetre off. The reading says nothing, and the exact reading's answer stands.</summary>
        NoReading,

        /// <summary>Measured, and no body lies within <see cref="NearMax"/>.</summary>
        NoneClose,

        /// <summary>Two different bodies nearly as close as each other.</summary>
        Unclear,
    }

    /// <summary>
    /// The one mod to rank the garment's sizes in: the closest — when it is within <see cref="NearMax"/> and clear of
    /// every other BODY by <see cref="NearClearRatio"/> — and among the mods whose closest is that same file (its
    /// forks), the order of preference <see cref="Choose"/> uses. Two different bodies are never a tie, however close: the
    /// refit target winning a tie by preference is how a wrong body would slip through.
    /// </summary>
    /// <param name="cap">The distance a point further than every body counts as (BodySizeMatch.NearCap).</param>
    /// <param name="closest">Every mod sharing the closest body, whatever the verdict — what the exact reading's own answer
    /// is checked against.</param>
    internal static NearVerdict ChooseNear(IReadOnlyList<ModNear> full, float cap, out string? chosen,
                                           out IReadOnlyList<string> closest)
    {
        chosen = null;
        closest = [];
        if (full.Count == 0) return NearVerdict.NoReading;
        var top = full.MinBy(m => m.Distance);
        float best = top.Distance;
        if (best >= MathF.Min(cap, NearNone)) return NearVerdict.NoReading;
        bool SameBody(ModNear m) => m.Dir == top.Dir || (top.Body != null && m.Body == top.Body);
        closest = full.Where(SameBody).Select(m => m.Dir).ToList();
        if (best > NearMax) return NearVerdict.NoneClose;
        float runnerUp = full.Where(m => !SameBody(m)).Select(m => m.Distance).DefaultIfEmpty(float.MaxValue).Min();
        if (best > runnerUp * NearClearRatio) return NearVerdict.Unclear;
        chosen = Prefer(full.Select((m, i) => (m.Dir, m.Preferred, m.Enabled, m.Sizes, i, SameBody(m)))).Dir;
        return NearVerdict.Chosen;
    }

    /// <summary>Whether the exact reading's best share is too weak to stand alone (see <see cref="WeakShare"/>).</summary>
    internal static bool Weak(float bestShare) => bestShare < WeakShare;

    /// <summary>What becomes of a garment the exact reading could not place, once nearness has measured it.</summary>
    internal enum NearOutcome
    {
        /// <summary>Refit from the body nearness chose.</summary>
        Refit,

        /// <summary>Keep the exact reading's answer as it is: nearness had nothing to say.</summary>
        KeepExact,

        /// <summary>Keep the exact reading's answer, its size held to <see cref="Sure"/>: nearness found no body clearly,
        /// though that answer is the nearest.</summary>
        KeepDoubted,

        /// <summary>Leave the garment as it is.</summary>
        Refuse,
    }

    /// <summary>
    /// The outcome of a nearness reading. Fewer than <see cref="NearReached"/> of the points reaching any body says nothing,
    /// as does <see cref="NearVerdict.NoReading"/>, and the exact answer stands as it was; a clear body is refitted from.
    /// Otherwise nearness found no body clearly, and overrules the exact answer only where it clearly disagrees with it:
    /// that answer stands, doubted, when it is among the nearest or not clearly further than they are
    /// (<see cref="NearClearRatio"/>), and nothing is refitted when it is clearly further.
    /// </summary>
    /// <param name="closest">The mods sharing the nearest body (<see cref="ChooseNear"/>).</param>
    /// <param name="best">The nearest body's distance.</param>
    /// <param name="exactDistance">The exact answer's own distance, or null when it was not measured.</param>
    /// <example>
    /// The YAB top with no YAB installed: the exact answer, its ancestor Bibo+, lies 4.3 mm off and Lithe 3.4 — clearly
    /// further (3.4 / 4.3 = 0.79), so nothing is refitted. A garment cut from Tre and lightly sculpted: Tre 3.2 mm, Lithe
    /// 3.0 — no clearer than a guess (0.94), so Tre, the exact answer, stands.
    /// </example>
    internal static NearOutcome Settle(NearVerdict verdict, int reached, int points, IReadOnlyList<string> closest,
                                       string? exactChosen, float best = float.MaxValue, float? exactDistance = null)
    {
        if (verdict == NearVerdict.NoReading || TooFewReached(reached, points)) return NearOutcome.KeepExact;
        if (verdict == NearVerdict.Chosen) return NearOutcome.Refit;
        if (exactChosen == null || best > NearDoubtMax) return NearOutcome.Refuse;
        bool nearest = closest.Contains(exactChosen, StringComparer.OrdinalIgnoreCase);
        // Not clearly further only counts where nothing is close: two bodies about as close (Unclear) is the very case
        // where the runner-up must not be refitted from.
        bool notClearlyFurther = verdict == NearVerdict.NoneClose && exactDistance is { } d && best > d * NearClearRatio;
        return nearest || notClearlyFurther ? NearOutcome.KeepDoubted : NearOutcome.Refuse;
    }

    /// <summary>A reading that has already been doubted once: Likely or better, else Ambiguous, which is not refitted.</summary>
    internal static Confidence Sure(Confidence confidence)
        => confidence is Confidence.Exact or Confidence.Likely ? confidence : Confidence.Ambiguous;

    /// <summary>The mods in the garment's family from their sampled distances, in the order given.</summary>
    internal static List<string> NearFamily(IReadOnlyList<ModNear> sampled)
    {
        if (sampled.Count == 0) return [];
        float best = sampled.Min(m => m.Distance);
        return sampled.Where(m => m.Distance <= best + NearFamilyMargin).Select(m => m.Dir).ToList();
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    // ── what a walk of the character asks for ──────────────────────────────

    /// <summary>
    /// Which mod draws a slot, and from which file: the identity a change of gear is noticed by.
    /// </summary>
    /// <param name="ModDir">The mod supplying the model, or null for the game's own gear.</param>
    /// <param name="Rel">The model's file relative to that mod, forward slashes; null for the game's own gear.</param>
    internal readonly record struct Worn(string GamePath, string? ModDir, string? Rel)
    {
        /// <summary>What has to change for the slot to count as newly equipped: the item, or the mod drawing it — but
        /// not which of the mod's own options does, which is the player's choice to make.</summary>
        public string Key => GamePath.ToLowerInvariant() + "|" + (ModDir ?? "").ToLowerInvariant();
    }

    /// <summary>
    /// A forced remake of a worn own refit (#122), traced back by <see cref="OwnRefitSource"/>: the refit's file and
    /// option, its group and whose, the author's option it was cut from (if known) and what to tick in its place on a
    /// switch-back.
    /// </summary>
    internal sealed record Remake(string OwnRel, string Group, string OwnOption, string? AuthorOption, bool AuthorGroup,
                                  IReadOnlyList<string> BackTo)
    {
        internal static Remake From(OwnRefitSource.Source s, string ownRel)
            => new(ownRel, s.Group, s.OwnOption, s.AuthorOption, s.AuthorGroup, s.BackTo);
    }

    /// <summary>
    /// The remake a piece's job keeps once its file is read again (#122): only while it goes on (<see cref="Reread.Proceed"/>)
    /// and the slot still draws the refit being remade. Retargeted, or found drawing the author's file itself, it is a
    /// plain forced refit of what is drawn — a remake there would switch back the player's own pick.
    /// </summary>
    internal static Remake? RemakeAfterReread(Remake? remake, Reread reread, Worn now)
        => remake != null && reread == Reread.Proceed && now.Rel != null
           && RefitCore.Normal(now.Rel) == RefitCore.Normal(remake.OwnRel)
            ? remake : null;

    /// <summary>One group to switch back on a remake: what to tick there in place of <paramref name="CutFrom"/>.</summary>
    internal readonly record struct SwitchBack(string Group, IReadOnlyList<string> Options, string? CutFrom);

    /// <summary>
    /// The groups a remake switches back when the author's garment needs no refit (#122): the refit's group to its
    /// <see cref="Remake.BackTo"/> ("Original" only in Proteus's own group); or, with the author's size for the body
    /// known, that size — in the refit's group, or in its own group with the refit's group switched back too.
    /// </summary>
    internal static IReadOnlyList<SwitchBack> SwitchBacks(Remake remake, (string Group, string Option, string? WornOption)? authorSize = null)
    {
        if (authorSize is not { } a) return [new SwitchBack(remake.Group, remake.BackTo, remake.OwnOption)];
        if (string.Equals(a.Group, remake.Group, StringComparison.OrdinalIgnoreCase))
            return [new SwitchBack(remake.Group, [a.Option], remake.OwnOption)];
        return [new SwitchBack(a.Group, [a.Option], a.WornOption), new SwitchBack(remake.Group, remake.BackTo, remake.OwnOption)];
    }

    /// <summary>
    /// The mods' settings as if the remake's group were switched back (#122): where <paramref name="dir"/>'s selection in
    /// the refit's group holds the refit option, a copy with it replaced by <see cref="Remake.BackTo"/> (others kept,
    /// none twice). Replace-only: unchanged when the refit isn't ticked there, or the mod or group is absent. Null in,
    /// null out; the input is never changed.
    /// </summary>
    internal static IReadOnlyDictionary<string, Proteus.Interop.PenumbraBridge.ModSettingsSnapshot>? AsSwitchedBack(
        IReadOnlyDictionary<string, Proteus.Interop.PenumbraBridge.ModSettingsSnapshot>? settings, string dir, Remake remake)
    {
        if (settings == null || !settings.TryGetValue(dir, out var mod)
            || mod.Options.FirstOrDefault(kv => string.Equals(kv.Key, remake.Group, StringComparison.OrdinalIgnoreCase)) is not
               { Key: not null } group
            || !group.Value.Contains(remake.OwnOption, StringComparer.OrdinalIgnoreCase))
            return settings;
        var selection = group.Value.Where(o => !string.Equals(o, remake.OwnOption, StringComparison.OrdinalIgnoreCase))
                                   .Concat(remake.BackTo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var options = new Dictionary<string, List<string>>(mod.Options, StringComparer.OrdinalIgnoreCase) { [group.Key] = selection };
        var copy = new Dictionary<string, Proteus.Interop.PenumbraBridge.ModSettingsSnapshot>(settings, StringComparer.OrdinalIgnoreCase)
        {
            [dir] = mod with { Options = options },
        };
        return copy;
    }

    /// <summary>What a queued piece's job does once the file is read again as it starts (see <see cref="Reresolved"/>).</summary>
    internal enum Reread
    {
        /// <summary>The file it was queued with: refit it.</summary>
        Proceed,

        /// <summary>Another file of the same mod — the group switched under it: refit what is drawn now.</summary>
        Retarget,

        /// <summary>A refit of ours is drawn now: nothing to do.</summary>
        OwnRefit,

        /// <summary>Another mod or the game's own: no longer this request's; the next look decides.</summary>
        Abandon,
    }

    /// <summary>
    /// A piece queued as <paramref name="queued"/>, read again as <paramref name="now"/> when its job starts. A job was
    /// queued by one look at everything worn, and the chest's job may have switched the group the legs are drawn from
    /// since — a legs job working on the file it was queued with would cut its refit from an option no longer on.
    /// </summary>
    internal static Reread Reresolved(Worn queued, Worn now) => Reresolved(queued, now, null);

    /// <inheritdoc cref="Reresolved(Worn, Worn)"/>
    /// <param name="remaking">A forced remake's own refit file (#122): still drawn, the job goes on — the refit it was
    /// queued to replace, not someone else's refit.</param>
    internal static Reread Reresolved(Worn queued, Worn now, string? remaking)
    {
        if (!string.Equals(queued.ModDir ?? "", now.ModDir ?? "", StringComparison.OrdinalIgnoreCase)) return Reread.Abandon;
        if (remaking != null && now.Rel != null && RefitCore.Normal(now.Rel) == RefitCore.Normal(remaking)) return Reread.Proceed;
        if (RefitCore.Normal(queued.Rel ?? "") == RefitCore.Normal(now.Rel ?? "")) return Reread.Proceed;
        if (now.ModDir == null || now.Rel == null) return Reread.Abandon;
        return RefitCore.Normal(now.Rel).StartsWith(RefitCore.Normal(BodyRetargetWriter.Subfolder) + "/", StringComparison.Ordinal)
            ? Reread.OwnRefit
            : Reread.Retarget;
    }

    /// <summary>
    /// For the log, when a queued piece is <see cref="Reread.Abandon"/>ed: what draws it now, and the settings of the mod
    /// it was queued from and of the one that won it. Tells a mod that took the slot by priority from a group switch in
    /// the garment's own mod that left the piece out.
    /// </summary>
    /// <param name="garmentBefore">The garment mod's settings when the piece was queued, if read: what changed since is
    /// named.</param>
    internal static string AbandonDetail(Worn now, string? garmentDir,
                                         Interop.PenumbraBridge.ModSettingsSnapshot? garment,
                                         Interop.PenumbraBridge.ModSettingsSnapshot? winner,
                                         Interop.PenumbraBridge.ModSettingsSnapshot? garmentBefore = null)
    {
        var sb = new System.Text.StringBuilder("now drawn from ");
        sb.Append(now.ModDir == null ? "the game" : $"{now.ModDir} ({now.Rel})");
        if (garmentDir != null)
        {
            sb.Append("; ").Append(garmentDir).Append(": ").Append(Describe(garment));
            if (garmentBefore is { } before && garment is { } after)
                sb.Append("; since it was queued: ").Append(SettingsChange(before, after));
        }
        if (now.ModDir != null && !string.Equals(now.ModDir, garmentDir, StringComparison.OrdinalIgnoreCase))
            sb.Append("; ").Append(now.ModDir).Append(": ").Append(Describe(winner));
        return sb.ToString();

        static string Describe(Interop.PenumbraBridge.ModSettingsSnapshot? s)
        {
            if (s is not { } m) return "not set in this collection";
            var parts = new List<string> { m.Enabled ? "on" : "off", $"priority {m.Priority}" };
            if (m.Temporary) parts.Add("temporary");
            parts.AddRange(m.Options.OrderBy(o => o.Key, StringComparer.Ordinal)
                                    .Select(o => $"{o.Key} = {string.Join(" + ", o.Value)}"));
            return string.Join(", ", parts);
        }
    }

    /// <summary>What changed between two readings of one mod's settings, group by group; "unchanged" when nothing did.</summary>
    internal static string SettingsChange(Interop.PenumbraBridge.ModSettingsSnapshot before,
                                          Interop.PenumbraBridge.ModSettingsSnapshot after)
    {
        var parts = new List<string>();
        if (before.Enabled != after.Enabled) parts.Add(after.Enabled ? "switched on" : "switched off");
        if (before.Priority != after.Priority) parts.Add($"priority {before.Priority} → {after.Priority}");
        static string Ticked(Dictionary<string, List<string>> o, string g)
            => o.TryGetValue(g, out var t) && t.Count > 0 ? string.Join(" + ", t) : "(none)";
        foreach (string group in before.Options.Keys.Union(after.Options.Keys).OrderBy(g => g, StringComparer.Ordinal))
        {
            string was = Ticked(before.Options, group), now = Ticked(after.Options, group);
            if (was != now) parts.Add($"{group} {was} → {now}");
        }
        return parts.Count == 0 ? "unchanged" : string.Join(", ", parts);
    }

    // ── the redraw hold a batch takes (see RedrawHold) ──────────────────────

    /// <summary>The hold key of runner <paramref name="id"/>: one per runner, so an old runner can only let go its own.</summary>
    internal static string RunnerKey(int id) => $"auto-refit#{id}";

    /// <summary>
    /// The grace a runner's last word lets its key go with: none when it already let go at drain (with its grace),
    /// at once when it ended any other way — faulted, cancelled or disposed.
    /// </summary>
    internal static int? RunnerExitRelease(bool releasedAtDrain) => releasedAtDrain ? null : 0;

    /// <summary>
    /// Until when the walk leaves a piece this batch switched on alone: the redraw it waited for comes only when the
    /// batch lets go, so the quiet runs from then — never ends at it, which the walk after that redraw would miss.
    /// </summary>
    internal static long QuietUntil(long quietFromSwitch, long releaseAt, int quietMs)
        => Math.Max(quietFromSwitch, releaseAt + quietMs);

    /// <summary>Why a newly worn piece is not refitted; <see cref="Skip.None"/> when it is.</summary>
    internal enum Skip
    {
        None,

        /// <summary>Proteus's own managed mod: a composite, never gear an author made.</summary>
        Managed,

        /// <summary>A refit this feature or the Studio already made — refitting it again would compound.</summary>
        OwnRefit,

        /// <summary>The game's own gear, with its switch off.</summary>
        VanillaOff,

        /// <summary>A file served from outside the mods folder that is not the game's either.</summary>
        Unknown,

        /// <summary>The game's own accessory: jewellery, never a garment, whatever the switch for the game's gear.</summary>
        GameAccessory,

        /// <summary>Drawn from the Studio's live preview (#100): it stands in for the mod's own file and comes down again,
        /// so the piece is left until it does.</summary>
        Previewed,

        /// <summary>A shoe, glove or accessory whose chest or legs piece is drawn from the Studio's live preview: it is
        /// sized or kept outside that piece, so it waits until the preview comes down.</summary>
        PartnerPreviewed,
    }

    /// <summary>Whether a slot resolves to a Studio live-preview file. Null — the game's own gear — never asks, so a
    /// predicate that throws on null (<c>PathKey</c>) is never reached.</summary>
    internal static bool DrawnFromPreview(string? resolved, Func<string, bool> isPreview)
        => resolved != null && isPreview(resolved);

    /// <summary>The slots drawn from a Studio live-preview file.</summary>
    internal static HashSet<string> PreviewedSlots(IEnumerable<(string Slot, string? Resolved)> resolved, Func<string, bool> isPreview)
        => resolved.Where(r => DrawnFromPreview(r.Resolved, isPreview)).Select(r => r.Slot).ToHashSet(StringComparer.Ordinal);

    /// <summary>Whether a shoe, glove or accessory waits for its chest or legs piece, drawn from a live preview: it is
    /// sized off, or kept outside, what that piece draws, and the preview is not what it will draw.</summary>
    internal static bool WaitsForPartner(string slot, IReadOnlySet<string> previewed)
        => (IsAccessory(slot) || slot is "_glv" or "_sho") && (previewed.Contains("_top") || previewed.Contains("_dwn"));

    /// <param name="Look">The look to keep: previewed slots as the last look saw them, or left out.</param>
    /// <param name="Changed">The slots to walk.</param>
    /// <param name="NoteOnly">Slots first seen behind a preview, by the game path seen: their first real reading is
    /// noted, not refitted.</param>
    /// <param name="Previewed">Every previewed slot read, sorted.</param>
    /// <param name="Deferred">Changed dependents left for once their partner's preview is down.</param>
    internal sealed record PreviewStepResult(Dictionary<string, Worn> Look, List<string> Changed,
                                             Dictionary<string, string> NoteOnly, List<string> Previewed, List<string> Deferred);

    /// <summary>
    /// One walk's look through the Studio's live previews (#100). A preview stands in for the mod's own file and comes
    /// down again, so neither putting it up nor taking it down is a change: a previewed slot keeps the last look's piece,
    /// or is left out of the look if the last look never saw it. A slot first seen behind a preview at a first look is
    /// noted by its game path, and its first real reading with that game path is noted, not refitted, as a first look
    /// does; another item there counts. A refittable (<paramref name="mayRefit"/>) shoe, glove or accessory that changed
    /// while its chest or legs piece is previewed waits, left out of the look so it counts once the preview is down.
    /// </summary>
    internal static PreviewStepResult PreviewStep(IReadOnlyDictionary<string, Worn>? before, IReadOnlyDictionary<string, Worn> read,
                                                  IReadOnlySet<string> previewed, IReadOnlyDictionary<string, string> noteOnly,
                                                  bool all, Func<string, bool> mayRefit)
    {
        bool first = before == null;
        var note = first
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : noteOnly.Where(kv => read.ContainsKey(kv.Key) || previewed.Contains(kv.Key))
                      .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var look = new Dictionary<string, Worn>(StringComparer.Ordinal);
        foreach (var (slot, worn) in read)
        {
            if (!previewed.Contains(slot)) { look[slot] = worn; continue; }
            if (before != null && before.TryGetValue(slot, out var was)) look[slot] = was;
            else if (first) note[slot] = worn.GamePath;
        }
        var noted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var slot in look.Keys.Where(s => !previewed.Contains(s) && note.ContainsKey(s)).ToList())
        {
            if (string.Equals(note[slot], look[slot].GamePath, StringComparison.OrdinalIgnoreCase)) noted.Add(slot);
            note.Remove(slot);
        }
        var changed = all ? look.Keys.Where(s => !previewed.Contains(s)).ToList()
                          : Changed(before, look).Where(s => !noted.Contains(s)).ToList();
        var deferred = changed.Where(s => WaitsForPartner(s, previewed) && mayRefit(s)).ToList();
        foreach (var s in deferred) { changed.Remove(s); look.Remove(s); }
        return new PreviewStepResult(look, changed, note,
                                     read.Keys.Where(previewed.Contains).Order(StringComparer.Ordinal).ToList(), deferred);
    }

    /// <summary>Whether a newly worn piece in <paramref name="slot"/> may be refitted: as any piece, but the game's own
    /// accessories never are.</summary>
    internal static Skip ShouldRefit(string slot, Worn worn, bool vanillaEnabled, bool resolvedOutsideMods)
        => IsAccessory(slot) && worn.ModDir == null && !resolvedOutsideMods
            ? Skip.GameAccessory
            : ShouldRefit(worn, vanillaEnabled, resolvedOutsideMods);

    /// <summary>Whether a newly worn piece may be refitted.</summary>
    /// <param name="resolvedOutsideMods">The file the game draws is not under Penumbra's mods folder and is not the
    /// game path itself — some other plugin's redirect.</param>
    internal static Skip ShouldRefit(Worn worn, bool vanillaEnabled, bool resolvedOutsideMods)
    {
        if (worn.ModDir == null)
            return resolvedOutsideMods ? Skip.Unknown : vanillaEnabled ? Skip.None : Skip.VanillaOff;
        if (string.Equals(worn.ModDir, SidecarDiscoveryService.ManagedModDir, StringComparison.OrdinalIgnoreCase))
            return Skip.Managed;
        if (worn.Rel != null && RefitCore.Normal(worn.Rel).StartsWith(
                RefitCore.Normal(BodyRetargetWriter.Subfolder) + "/", StringComparison.Ordinal))
            return Skip.OwnRefit;
        return Skip.None;
    }

    /// <summary>The key a mod group is remembered by in <see cref="AutoRefitPreference.SwitchedOn"/>.</summary>
    internal static string GroupKey(string modDir, string group) => modDir + "|" + group;

    /// <summary>
    /// Whether the player has chosen something other than the refit for this piece: a refit was switched on in this
    /// group before, and the group now holds none of the mod's refits. Picking the made mod's "Original" — the game's own
    /// model showing again — or one of the author's sizes reads as the piece newly put on, and switching the refit back
    /// on would undo the choice the moment Penumbra redraws. Never true for a group no refit was switched on in here: a
    /// refit made in another collection, worn here for the first time, still goes on.
    /// </summary>
    /// <param name="switchedOnBefore">The group is in <see cref="AutoRefitPreference.SwitchedOn"/>.</param>
    /// <param name="ticked">The group's selected options in this collection; null when the mod has no setting here.</param>
    /// <param name="refits">The options of the group that are refits (the mod's retarget record).</param>
    internal static bool ChoseOtherwise(bool switchedOnBefore, IEnumerable<string>? ticked, IEnumerable<string> refits)
    {
        if (!switchedOnBefore) return false;
        var ours = new HashSet<string>(refits, StringComparer.OrdinalIgnoreCase);
        return !(ticked ?? []).Any(ours.Contains);
    }

    /// <summary>
    /// The slots whose piece is newly worn since <paramref name="before"/>, with a missing slot counting as bare. Empty
    /// when <paramref name="before"/> is null — the first look after loading, enabling or a collection change is a
    /// baseline, so logging in refits nothing.
    /// </summary>
    internal static List<string> Changed(IReadOnlyDictionary<string, Worn>? before, IReadOnlyDictionary<string, Worn> now)
    {
        var changed = new List<string>();
        if (before == null) return changed;
        foreach (string slot in WornSlots)
        {
            if (!now.TryGetValue(slot, out var worn)) continue;
            if (before.TryGetValue(slot, out var was) && was.Key == worn.Key) continue;
            changed.Add(slot);
        }
        return changed;
    }

    /// <summary>
    /// Whether an undo redraws: only when it touched a mod (removed a size, deleted a mod, or failed trying) or switched a
    /// group back. The redraw shows the undo's result; an undo that found nothing has none.
    /// </summary>
    internal static bool UndoRedraws(int modsTouched, int groupsSwitchedBack) => modsTouched > 0 || groupsSwitchedBack > 0;
}
