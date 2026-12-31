using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Proteus.Localization;

namespace Proteus.Services;

/// <summary>Switching on a size the mod already has (see <see cref="ExistingSize"/>), for every kind of piece.</summary>
public sealed partial class AutoRefitWatcher
{
    /// <summary>A worn size asked to be refitted whose author's file cannot be told, or that was edited since: only another
    /// size of its own group may be switched on for it.</summary>
    /// <param name="Group">The group the size worn is in.</param>
    /// <param name="Why">Why it cannot be traced.</param>
    private sealed record Untraced(string Group, OwnRefitSource.Why Why);

    /// <summary>The size chosen per part, as <see cref="ExistingSize"/> compares them.</summary>
    private static Dictionary<string, ExistingSize.Part> ChosenParts(AutoRefitTargets targets, Func<string, BodyOption?> targetFor)
    {
        var chosen = new Dictionary<string, ExistingSize.Part>(StringComparer.Ordinal);
        foreach (string slot in AutoRefitDecisions.Slots)
            if (targets.Body(slot) != null && targetFor(slot) is { } to)
                chosen[slot] = ExistingSize.PartOf(targets.DirOf(slot), to, targets.Options(slot));
        return chosen;
    }

    /// <summary>
    /// Asked for what is worn now, a size made by hand that is already the one chosen is left alone: neither the author's
    /// own size nor a refit is put in its place.
    /// </summary>
    private bool WornSizeIsRight(Request r, BodyRetargetWriter.Record? record, string slot, BodyModIndex.Entry lead,
                                 BodyOption target, AutoRefitTargets targets, Func<string, BodyOption?> targetFor, string item)
    {
        string? ownRel = r.Remake?.OwnRel ?? (r.Untraced != null ? r.Worn.Rel : null);
        if (ownRel == null) return false;
        var worn = record?.Options.FirstOrDefault(e => RefitCore.Normal(e.File) == RefitCore.Normal(ownRel)
                                                       && string.Equals(e.GamePath, r.Worn.GamePath, StringComparison.OrdinalIgnoreCase));
        if (worn is not { Auto: false } || !ExistingSize.IsRight(worn, slot, ChosenParts(targets, targetFor))) return false;
        log.Information("[Proteus] auto refit: {0} is already on \"{1}\", which is {2} / {3}; left as it is", item, worn.Name,
                        lead.Name, target.Label);
        Outcome(r, onTarget: true, null, ownRel);
        return true;
    }

    /// <summary>
    /// The size the mod already has for the piece, switched on instead of a refit — made by the size set or by hand, for the
    /// very body and sizes chosen (see <see cref="ExistingSize"/>).
    /// </summary>
    /// <param name="slot">The part the piece is sized by; <paramref name="target"/> is a size of it.</param>
    /// <param name="others">The other parts a refit would change, each with its size and body; null when what the piece was
    /// made on, and so what it reaches, is not known.</param>
    /// <param name="source">What the piece was made on, for an accessory worn over it; null when not known.</param>
    /// <param name="view">What of the piece is compared with a body (see <see cref="SwitchToAuthorSize"/>).</param>
    /// <returns>True when nothing more is to be done: the size is on, or its group was switched away from.</returns>
    private async Task<bool> SwitchToExisting(Request r, Gathered g, string item, IReadOnlyList<PenumbraModMeta.Redirect> redirects,
                                              BodyRetargetWriter.Record? record, BodyModIndex.State state, BodyModIndex.Entry lead,
                                              BodyOption target, string slot, string race, string savePath, AutoRefitTargets targets,
                                              Func<string, BodyOption?> targetFor,
                                              IReadOnlyList<(string Slot, BodyOption To, BodyModIndex.Entry Body)>? others,
                                              AutoRefitDecisions.Pick? source, CancellationToken ct, PairContext? pair = null,
                                              (Func<byte[], ModelParts, ModelParts?> Of, string CacheSlot)? view = null)
    {
        if (r.ModRoot is not { } root || record == null) return false;
        string dir = Path.GetFileName(root);
        var chosen = ChosenParts(targets, targetFor);
        chosen[slot] = ExistingSize.PartOf(lead.Dir, target, lead.Catalog.For(slot, race));
        foreach (var other in others ?? [])
            chosen[other.Slot] = ExistingSize.PartOf(other.Body.Dir, other.To, other.Body.Catalog.For(other.Slot, race));

        // A size of the mod's own worn (untraced) stands for what it was itself cut from, as far as its record says.
        var wornSize = record.Options.FirstOrDefault(e => RefitCore.Normal(e.File) == RefitCore.Normal(r.Worn.Rel!)
                                                          && string.Equals(e.GamePath, r.Worn.GamePath, StringComparison.OrdinalIgnoreCase));
        string? NameOf(string body) => body == VanillaBodyCatalog.Key ? Strings.Parts.RetargetFromVanilla : state.Find(body)?.Name;
        string? madeOn = source == null ? null
            : ExistingSize.MadeOnOf(RefitCore.LabelFrom(NameOf(source.Dir), [source.Option.Label]), null);
        var garment = wornSize == null ? new ExistingSize.Garment(r.Worn.Rel!, madeOn)
                    : wornSize.GarmentRel is { } cutFrom ? new ExistingSize.Garment(cutFrom, ExistingSize.MadeOnOf(wornSize.From, NameOf(wornSize.BodyMod))) : null;

        var ticked = OptionsOf(g.Settings, dir);
        var drawn = g.Drawn?.Select(AutoRefitUndo.PieceOf).ToHashSet();
        string? WornIn(string group) => ExistingSize.WornOption(redirects, group, TickedNow(r, g, dir, group), r.Worn.Rel!);
        // A remake's own option goes off, and what its group reads as switched back to is not on.
        List<string> GoesOff(string group)
            => [.. WornIn(group) is { } worn ? [worn] : Array.Empty<string>(),
                .. r.Remake is { } remake && string.Equals(remake.Group, group, StringComparison.OrdinalIgnoreCase)
                    ? remake.BackTo.Append(remake.OwnOption) : []];
        var none = await NoneGuardFor(r, root);
        var found = ExistingSize.Find(root, record, redirects, new ExistingSize.Query(slot, savePath, chosen, others?.Select(o => o.Slot).ToList())
        {
            Ticked = group => ticked?.FirstOrDefault(o => string.Equals(o.Key, group, StringComparison.OrdinalIgnoreCase)).Value,
            DrawnFrom = group => TickedNow(r, g, dir, group),
            GoesOff = GoesOff,
            Drawn = path => drawn?.Contains(AutoRefitUndo.PieceOf(path)) != false,
            MustCover = pair is { Plan: { Paired: true } plan } ? plan.PairPaths.Values.ToList() : [],
            Installed = body => state.Find(body) != null,
            SameSkin = file => AuthorSizeCached(root, "", [("size", file)], lead, target, slot, race, state.Version, view) != null,
            Worn = garment,
            NameOf = NameOf,
            NoneSlots = none?.Slots ?? [],
            Allows = (group, option) => (r.Remake is { } remake
                ? SwitchBackWouldChange(none, root, remake, (group, option, WornIn(group)))
                : WouldChange(none, group, ticks => RefitCore.SelectionFor(RefitCore.IsMulti(root, group), option, ticks,
                                                                           WornIn(group)))).Count == 0,
            OnlyGroup = r.Untraced?.Group,
            Automatic = r.Untraced != null,
        });
        if (found == null) return false;

        string? wornThere = WornIn(found.Group);
        if (r.Remake != null)
            return await SwitchBackToSource(r, item, lead.Name, "the mod already has the size chosen", ct,
                                            (found.Group, found.Option, wornThere), found.File);
        if (RefitCore.Normal(found.File) == RefitCore.Normal(r.Worn.Rel!))
        {
            log.Information("[Proteus] auto refit: {0} is already on \"{1}\", the size chosen", item, found.Option);
            Outcome(r, onTarget: true, source, found.File);
            return true;
        }
        if (!r.Forced && ChoseOtherwise(g, root, found.Group))
        {
            log.Information("[Proteus] auto refit: {0} / {1} was switched away in this collection, left as chosen", dir, found.Group);
            Outcome(r, onTarget: false, null);
            return true;
        }
        if (await Apply(r, root, found.Group, found.Option, wornThere, false, ct, authorSize: !found.Automatic) is { } off)
        {
            Fail(r, string.Format(ProteusLoc.Localize("Chat.AutoRefit.Failed.Fmt", "[Proteus] Couldn't refit {0}: {1}"), item, off));
            return true;
        }
        Outcome(r, onTarget: true, source, found.File);
        Say(string.Format(ProteusLoc.Localize("Chat.AutoRefit.Author.Fmt",
                "[Proteus] {0} already comes in {1}; its own \"{2}\" is switched on."),
                item, lead.Name + " — " + target.Label, found.Option));
        Finished(item, lead.Name);
        return true;
    }

    /// <summary>A size worn that cannot be traced to the author's file, with no other of its group to switch on: left, and
    /// said why under the setting.</summary>
    private void LeftUntraced(Request r, string item)
    {
        log.Information("[Proteus] auto refit: {0} left as it is ({1})", item, OwnRefitSource.Code(r.Untraced!.Why));
        Outcome(r, onTarget: false, null);
        SayUntraced(r.Untraced.Why, item);
    }

    private void SayUntraced(OwnRefitSource.Why why, string item)
        => Say(string.Format(why == OwnRefitSource.Why.Edited
                   ? ProteusLoc.Localize("Chat.AutoRefit.LeftEdited.Fmt",
                         "[Proteus] {0} was left as it is: the size it's on was edited after it was made. Undo those edits first, "
                       + "then use \"Refit what I'm wearing now\" again.")
                   : ProteusLoc.Localize("Chat.AutoRefit.LeftUntraced.Fmt",
                         "[Proteus] {0} was left as it is: Proteus can't tell which of the mod's files the size it's on was made "
                       + "from. Pick the author's own size in Penumbra, then use \"Refit what I'm wearing now\" again."),
                   item), problem: true);

    /// <summary>The size the mod already had, switched on for the chest or legs, that this piece's refit goes into (see
    /// <see cref="ExistingSize.JoinSwitchedOn"/>); null for none.</summary>
    private static string? SwitchedOnToJoin(Request r, Gathered g, string root, string group, string savePath,
                                            BodyRetargetWriter.Record? record, AutoRefitTargets targets,
                                            Func<string, BodyOption?> targetFor)
    {
        string dir = Path.GetFileName(root);
        return ExistingSize.JoinSwitchedOn(record, group, savePath,
                                           g.Preference.AuthorSwitchedOn.GetValueOrDefault(AutoRefitDecisions.GroupKey(dir, group)),
                                           TickedNow(r, g, dir, group), ChosenParts(targets, targetFor));
    }

    /// <summary>What a group of the mod has ticked, a remake's own option included: a remake reads it as switched back (see
    /// <see cref="Gather"/>), and it is still the one the other pieces are on.</summary>
    private static List<string> TickedNow(Request r, Gathered g, string dir, string group)
    {
        var ticked = OptionsOf(g.Settings, dir)?
                     .FirstOrDefault(o => string.Equals(o.Key, group, StringComparison.OrdinalIgnoreCase)).Value?.ToList() ?? [];
        if (r.Remake is { } remake && string.Equals(remake.Group, group, StringComparison.OrdinalIgnoreCase)) ticked.Add(remake.OwnOption);
        return ticked;
    }
}
