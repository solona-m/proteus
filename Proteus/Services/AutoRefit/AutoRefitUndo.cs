using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// Undoing the automatic refit of a piece being worn, on disk: the size it saved into the piece's mod taken out again,
/// and a mod it made for the game's own gear marked for deletion once that leaves it empty. The Penumbra side —
/// reloading, deleting, putting the selection back, and leaving the piece alone from then on — belongs to
/// <see cref="AutoRefitWatcher.UndoWorn"/>.
/// <para/>
/// Pure filesystem, so it is testable without the game.
/// </summary>
internal static class AutoRefitUndo
{
    /// <summary>What undoing did to one mod.</summary>
    /// <param name="Dir">The mod's folder under Penumbra's mods root.</param>
    /// <param name="Groups">The groups options were taken out of.</param>
    /// <param name="Removed">Options taken out.</param>
    /// <param name="Failed">Options that could not be, with why.</param>
    /// <param name="Empty">A mod Proteus made that now carries nothing at all: delete it.</param>
    /// <param name="Paths">Every piece the options taken out served — what the record said of them, and the chest and
    /// legs of an option publishing both. An option sizing the chest and the legs together goes once, with the first
    /// piece undone; the second finds nothing left to undo, and has to be named here to be left alone after.</param>
    /// <param name="Recorded">Of <paramref name="Paths"/>, those the record had a refit of.</param>
    internal sealed record ModResult(string Dir, List<string> Groups, List<string> Removed, List<string> Failed, bool Empty,
                                     IReadOnlySet<string> Paths, IReadOnlySet<string> Recorded);

    /// <summary>The chest and legs models: what an undone option's published files are read for.</summary>
    private static readonly System.Text.RegularExpressions.Regex PairModel = new(
        @"_(top|dwn)\.mdl$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// The pieces to leave alone from now on after an undo: of <paramref name="paths"/> (see <see cref="ModResult.Paths"/>),
    /// those the record had a refit of, or that are being worn. A piece the option merely published — the panty of a pair
    /// option, never put on — would stay declined until "Refit what I'm wearing now", and putting it on later would do
    /// nothing.
    /// </summary>
    internal static List<string> ToDecline(IReadOnlySet<string> paths, IReadOnlySet<string> recorded,
                                           IEnumerable<string> worn)
    {
        var wearing = new HashSet<string>(worn, StringComparer.OrdinalIgnoreCase);
        return paths.Where(p => recorded.Contains(p) || wearing.Contains(p)).ToList();
    }

    /// <summary>
    /// Which of a mod's recorded refits of the piece at <paramref name="gamePath"/> the automatic refit made: those
    /// marked <see cref="BodyRetargetWriter.Entry.Auto"/>. A size made by hand, or by the size set, is never one — nor is
    /// an option holding one beside a refit, since an option is taken out whole: that one is only switched back. A group
    /// the automatic refit once switched on says nothing: a size of the player's own stands in it as well. (Refits saved
    /// before the mark was kept, by testing-568 to 570, are therefore left to the Studio's own Undo.)
    /// <para/>
    /// By the piece, not by the file it draws: a refit saved but not drawn — another size picked, or a design holding
    /// the mod in the author's size with a temporary setting — is the piece's refit all the same. Matching the drawn
    /// file found nothing to undo on "Thorn Princess", whose design held it in the author's small size.
    /// </summary>
    /// <returns>Each (group, option) once, however many slots the option covers.</returns>
    internal static List<(string Group, string Option)> Automatic(BodyRetargetWriter.Record record, string gamePath)
        => record.Options
                 .Where(e => string.Equals(e.GamePath, gamePath, StringComparison.OrdinalIgnoreCase))
                 .Where(e => e.Auto && !record.Options.Any(o => !o.Auto
                                                               && string.Equals(o.Name, e.Name, StringComparison.OrdinalIgnoreCase)
                                                               && string.Equals(record.GroupOf(o), record.GroupOf(e),
                                                                                StringComparison.OrdinalIgnoreCase)))
                 .Select(e => (Group: record.GroupOf(e), Option: e.Name))
                 .DistinctBy(p => (p.Group.ToUpperInvariant(), p.Option.ToUpperInvariant()))
                 .ToList();

    /// <summary>
    /// Take the automatic refit of the piece at <paramref name="gamePath"/> out of the mod at <paramref name="root"/>.
    /// </summary>
    /// <returns>What was done; null when the piece has no automatic refit there — only sizes made by hand, or none.</returns>
    internal static ModResult? Undo(string root, string gamePath)
    {
        string dir = Path.GetFileName(root);
        if (BodyRetargetWriter.ReadRecord(root) is not { } record) return null;
        var going = Automatic(record, gamePath);
        if (going.Count == 0) return null;

        // What the options served, read before they go.
        var recorded = record.Options.Where(e => going.Any(g => string.Equals(g.Group, record.GroupOf(e), StringComparison.OrdinalIgnoreCase)
                                                                && string.Equals(g.Option, e.Name, StringComparison.OrdinalIgnoreCase)))
                                     .Select(e => e.GamePath)
                                     .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // And the chest and legs an option sizing both together published, refitted or not: the gloves or shoes an
        // option merely carried from the one it was cut from keep their own way.
        var paths = new HashSet<string>(recorded, StringComparer.OrdinalIgnoreCase);
        foreach (var (group, option) in going)
            foreach (var o in PenumbraModMeta.TryReadFileOptions(root, group) ?? [])
                if (string.Equals(o.Name, option, StringComparison.OrdinalIgnoreCase))
                {
                    paths.UnionWith(PairIn(o.Files.Keys));
                }

        var removed = new List<string>();
        var failed = new List<string>();
        foreach (var (group, option) in going)
        {
            var outcome = BodyRetargetWriter.Undo(root, group, option);
            if (outcome.Ok) removed.Add(option);
            else failed.Add($"{option}: {outcome.Message}");
        }
        var groups = going.Select(g => g.Group).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new ModResult(dir, groups, removed, failed, removed.Count > 0 && failed.Count == 0 && IsEmptyRefitMod(root),
                             paths, recorded);
    }

    /// <summary>The chest and legs models among <paramref name="files"/> when both are there; none otherwise.</summary>
    private static List<string> PairIn(IEnumerable<string> files)
    {
        var pair = files.Where(path => PairModel.IsMatch(path)).ToList();
        return pair.Any(p => p.EndsWith("_top.mdl", StringComparison.OrdinalIgnoreCase))
               && pair.Any(p => p.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase)) ? pair : [];
    }

    // ── what a group goes back to ───────────────────────────────────────────

    /// <summary>One group an undo puts back, as its options stood before anything was taken out.</summary>
    /// <param name="Off">Its options that go off: those serving an undone piece that a record or the automatic refit's
    /// own switch says are Proteus's to have put on.</param>
    /// <param name="Undone">The models of the undone pieces.</param>
    /// <param name="Models">Per option of the group, every game path it publishes.</param>
    /// <param name="Ours">Every option of it that is Proteus's, whichever piece it serves.</param>
    /// <param name="Pieces">Per option of <paramref name="Off"/>, the models it switches with the undone piece: every one
    /// its record names, the chest and the legs where it publishes both, and every one of the author's own size.</param>
    internal sealed record GroupPlan(string Key, string Group, bool Multi, IReadOnlySet<string> Off,
                                     IReadOnlyCollection<string> Undone,
                                     IReadOnlyDictionary<string, IReadOnlyList<string>> Models, IReadOnlySet<string> Ours,
                                     IReadOnlyDictionary<string, IReadOnlyList<string>> Pieces);

    /// <summary>The race a model's file is named for. A refit baked for the wearer's own race is served at another path than
    /// the option it replaced: the same piece all the same.</summary>
    private static readonly System.Text.RegularExpressions.Regex RaceOf = new(
        @"/c\d{4}(?=[ea]\d{4}_)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>A model's path without its race: what tells one piece of gear from another.</summary>
    internal static string PieceOf(string gamePath) => RaceOf.Replace(gamePath.Replace('\\', '/'), "/").ToLowerInvariant();

    /// <summary>Whether two model paths are one piece of gear, whichever races they are for.</summary>
    internal static bool SamePiece(string a, string b) => PieceOf(a) == PieceOf(b);

    /// <summary>
    /// How <paramref name="group"/> stands to the pieces at <paramref name="gamePaths"/>, read before the undo edits the
    /// mod. Null when the mod has no such group.
    /// </summary>
    /// <param name="authorSwitched">The option the automatic refit switched the group to (see
    /// <see cref="AutoRefitPreference.AuthorSwitchedOn"/>), or null.</param>
    internal static GroupPlan? PlanGroup(string root, string group, IReadOnlyCollection<string> gamePaths, string? authorSwitched)
    {
        if (PenumbraModMeta.TryReadFileOptions(root, group) is not { } options) return null;
        var record = BodyRetargetWriter.ReadRecord(root);
        var entries = record?.Options.Where(e => string.Equals(record.GroupOf(e), group, StringComparison.OrdinalIgnoreCase))
                                     .ToList() ?? [];
        var ours = entries.Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (authorSwitched != null) ours.Add(authorSwitched);

        var published = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var off = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pieces = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in options)
        {
            published[o.Name] = o.Files.Keys.ToList();
            if (!o.Files.Keys.Any(path => gamePaths.Any(g => SamePiece(path, g)))) continue;
            if (!ours.Contains(o.Name)) continue;
            off.Add(o.Name);
            var recorded = entries.Where(e => string.Equals(e.Name, o.Name, StringComparison.OrdinalIgnoreCase))
                                  .Select(e => e.GamePath).ToList();
            var models = o.Files.Keys.Where(path => path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)).ToList();
            pieces[o.Name] = recorded.Count == 0 ? models : recorded.Concat(PairIn(models)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        return new GroupPlan(AutoRefitDecisions.GroupKey(Path.GetFileName(root), group), group, RefitCore.IsMulti(root, group),
                             off, gamePaths, published, ours, pieces);
    }

    /// <summary>
    /// What a group has ticked once the undone pieces are put back. A single-choice group goes back whole. In a
    /// multi-choice one only the undone pieces' options change: theirs go off, what was ticked for them before comes back,
    /// and another piece's size — or anything the player ticked since — stays. A piece sized by the same option goes off
    /// with it, worn or not, so what was ticked for that one comes back too, unless another size of it, or one
    /// ticked for it since, stays on.
    /// </summary>
    /// <param name="now">Ticked before the undo touched the mod, by name: an option taken out moves the ones after it.
    /// Null when it could not be read, which takes what was ticked before.</param>
    /// <param name="removed">Options taken out of the mod, never ticked again.</param>
    internal static List<string> TicksAfter(GroupPlan plan, IReadOnlyCollection<string>? now, IReadOnlyCollection<string> before,
                                            IReadOnlySet<string> removed)
    {
        var back = before.Where(o => !removed.Contains(o));
        if (!plan.Multi || now == null) return back.ToList();
        var stays = now.Where(o => !plan.Off.Contains(o) && !removed.Contains(o)).ToList();
        var stillSized = stays.Where(o => plan.Ours.Contains(o) || !before.Contains(o, StringComparer.OrdinalIgnoreCase))
                              .SelectMany(o => plan.Models.GetValueOrDefault(o) ?? []).ToList();
        var lost = plan.Pieces.Where(p => now.Contains(p.Key, StringComparer.OrdinalIgnoreCase)).SelectMany(p => p.Value)
                       .Where(p => !stillSized.Any(s => SamePiece(s, p)))
                       .Concat(plan.Undone).ToList();
        return stays.Concat(back.Where(o => plan.Models.TryGetValue(o, out var models)
                                            && models.Any(m => lost.Any(l => SamePiece(l, m)))))
                  .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>What <see cref="PutBack"/> leaves one group at.</summary>
    /// <param name="Own">The collection's own selection to write; null writes nothing.</param>
    /// <param name="Held">The design hold's, where one holds the mod; null writes nothing.</param>
    internal readonly record struct Restored(List<string>? Own, List<string>? Held);

    /// <summary>
    /// Take one group's undo into the preference, and say what to tick. While another piece's size stays on in the group,
    /// the group stays recorded as switched, with what it had before, for that piece's own undo; only then is the size
    /// switched on by name forgotten where it was the undone piece's.
    /// </summary>
    /// <param name="own">What the collection itself had ticked before the undo, or null.</param>
    /// <param name="held">What a design's hold had ticked before the undo; null when Proteus holds nothing there.</param>
    internal static Restored PutBack(AutoRefitPreference pref, GroupPlan plan, IReadOnlyCollection<string>? own,
                                     IReadOnlyCollection<string>? held, IReadOnlySet<string> removed)
    {
        bool hadBefore = pref.Before.TryGetValue(plan.Key, out var before);
        // A refit switched before the hold's own "before" was kept recorded the hold's selection as Before.
        var heldBefore = pref.HeldBefore.TryGetValue(plan.Key, out var hb) ? hb : hadBefore ? before : null;
        // With nothing recorded, a multi-choice group is still written again where an option went: the ones after it moved.
        bool moved = plan.Multi && own != null && removed.Count > 0;
        var ownNext = hadBefore || moved ? TicksAfter(plan, own, before ?? [], removed) : null;
        var heldNext = held != null && heldBefore != null ? TicksAfter(plan, held, heldBefore, removed) : null;

        bool Stays(List<string>? ticks, IReadOnlyCollection<string>? was)
            => ticks?.Any(o => plan.Ours.Contains(o) && was?.Contains(o, StringComparer.OrdinalIgnoreCase) != true) == true;
        if (plan.Multi && (Stays(ownNext, before) || Stays(heldNext, heldBefore)))
        {
            if (pref.AuthorSwitchedOn.TryGetValue(plan.Key, out string? named) && plan.Off.Contains(named))
                pref.AuthorSwitchedOn.Remove(plan.Key);
            return new Restored(ownNext, heldNext);
        }
        // Out of the record of groups switched on, so a refit asked for again records its "before" afresh — left in, a
        // second undo of it had nothing to put back.
        pref.SwitchedOn.Remove(plan.Key);
        pref.AuthorSwitchedOn.Remove(plan.Key);
        pref.Before.Remove(plan.Key);
        pref.HeldBefore.Remove(plan.Key);
        return new Restored(ownNext, heldNext);
    }

    // ── what is listed ──────────────────────────────────────────────────────

    /// <summary>A worn piece the automatic refit sized, as Settings lists it.</summary>
    /// <param name="Option">The size it is in: the refit's option, or the one of the mod's switched on for it.</param>
    /// <param name="With">The slots of the other worn pieces that go back with it: sized by the same option.</param>
    /// <param name="GamePath">The model worn: another of the mod's put on in the slot since is not the piece listed.</param>
    internal sealed record Row(string Slot, string ModDir, string Option, IReadOnlyList<string> With, string GamePath);

    /// <summary>
    /// The worn pieces the undo has something to put back for, in the order given: one with an automatic refit in its mod,
    /// and one drawing an option Proteus switched on for it. A size the player had ticked before is theirs, and not listed.
    /// </summary>
    /// <param name="worn">Every worn piece drawn from a mod: its slot, the mod's folder and the model's game path.</param>
    /// <param name="ticked">What a mod's group has ticked, as it applies now; null when unknown.</param>
    internal static List<Row> Rows(string modsRoot, IReadOnlyList<(string Slot, string ModDir, string GamePath)> worn,
                                   AutoRefitPreference pref, Func<string, string, IReadOnlyCollection<string>?> ticked)
    {
        var rows = new List<Row>();
        foreach (var (slot, dir, gamePath) in worn)
        {
            string root = Path.Combine(modsRoot, dir);
            var plans = PlansFor(root, [gamePath], pref, g => ticked(dir, g));
            if (plans.Count == 0) continue;
            // The size on now, else the refit that would be taken out.
            var options = plans.SelectMany(p => p.Off.Select(o => (Plan: p, Option: o,
                                                                    On: ticked(dir, p.Group)?.Contains(o, StringComparer.OrdinalIgnoreCase) == true)))
                               .OrderByDescending(o => o.On).ToList();
            if (options.Count == 0) continue;
            var (plan, option, _) = options[0];
            var with = worn.Where(w => w.Slot != slot && string.Equals(w.ModDir, dir, StringComparison.OrdinalIgnoreCase)
                                       && plan.Pieces[option].Any(p => SamePiece(p, w.GamePath)))
                           .Select(w => w.Slot).ToList();
            rows.Add(new Row(slot, dir, option, with, gamePath));
        }
        return rows;
    }

    /// <summary>
    /// The groups undoing the pieces at <paramref name="gamePaths"/> puts back, read before it edits the mod: those of their
    /// automatic refits, and those Proteus switched to a size serving one that is on now and was not before. Another
    /// piece's groups are not among them: undoing an outfit's top must not switch the legs back.
    /// </summary>
    /// <param name="unread">Given the refits' groups that are there but can't be read now, which have no plan.</param>
    internal static List<GroupPlan> PlansFor(string root, IReadOnlyCollection<string> gamePaths, AutoRefitPreference pref,
                                             Func<string, IReadOnlyCollection<string>?> ticked, ICollection<string>? unread = null)
    {
        string prefix = Path.GetFileName(root) + "|";
        var refits = BodyRetargetWriter.ReadRecord(root) is { } record
            ? gamePaths.SelectMany(g => Automatic(record, g)).Select(a => a.Group).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        var switched = pref.SwitchedOn.Concat(pref.AuthorSwitchedOn.Keys)
                                      .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                                      .Select(k => k[prefix.Length..]);
        var plans = new List<GroupPlan>();
        foreach (string group in refits.Concat(switched).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string key = AutoRefitDecisions.GroupKey(Path.GetFileName(root), group);
            if (PlanGroup(root, group, gamePaths, pref.AuthorSwitchedOn.GetValueOrDefault(key)) is not { } plan)
            {
                // Deleted in Penumbra it has nothing to put back; the manifest held or broken, that isn't known.
                if (PenumbraModMeta.TryReadGroups(root)?.Any(g => string.Equals(g.Name, group, StringComparison.OrdinalIgnoreCase)) != false)
                    unread?.Add(group);
                continue;
            }
            var before = pref.Before.GetValueOrDefault(key);
            bool on = ticked(group)?.Any(o => plan.Off.Contains(o)
                                              && before?.Contains(o, StringComparer.OrdinalIgnoreCase) != true) == true;
            if (on || refits.Contains(group)) plans.Add(plan);
        }
        return plans;
    }

    /// <summary>The worn pieces an undo is for: every one, one mod's, or one mod's piece in one slot. A piece taken off
    /// since it was listed is not among them, and nothing is undone for it.</summary>
    internal static List<string> SlotsToUndo(IEnumerable<(string Slot, string? ModDir)> worn, string? onlyModDir, string? onlySlot)
        => worn.Where(w => (onlyModDir == null || string.Equals(w.ModDir, onlyModDir, StringComparison.OrdinalIgnoreCase))
                           && (onlySlot == null || w.Slot == onlySlot))
               .Select(w => w.Slot).ToList();

    /// <summary>The other worn pieces of the mod that go back with an undone group, by game path: sized by an option that
    /// was on and goes off.</summary>
    internal static List<string> GoingAlong(GroupPlan plan, IReadOnlyCollection<string>? ticked, IEnumerable<string> wornHere)
        => wornHere.Where(w => plan.Pieces.Any(p => ticked?.Contains(p.Key, StringComparer.OrdinalIgnoreCase) == true
                                                     && p.Value.Any(path => SamePiece(path, w))))
                   .ToList();

    /// <summary>
    /// A mod Proteus made — for the game's own gear, by <see cref="RefitModService"/> — that carries nothing now: no
    /// groups, no files, no metadata. Deleting it changes nothing the game draws. A mod with anything left in it — a
    /// size saved by hand, an edit — is never empty, and stays.
    /// </summary>
    internal static bool IsEmptyRefitMod(string root)
    {
        try
        {
            if (!RefitModService.IsMadeByProteus(root)) return false;
            // A Proteus content pack (an accessory saved from ticked parts) draws through its sidecar, not its groups.
            if (File.Exists(Path.Combine(root, SidecarDiscoveryService.SidecarSubdir, "metadata.json"))) return false;

            if (PenumbraModMeta.TryReadGroups(root) is not { } groups || groups.Count > 0) return false;
            // A mod made fresh has no default data at all, which reads as unknown; the manifest was readable, so that
            // is empty (as RefitModService.AddGameModel reads it).
            if (PenumbraModMeta.TryReadDefaultData(root) is not { } data) return true;
            // Metadata "Show necklaces and bracelets" added to it is no content of the mod's own.
            return data.Files.Count == 0
                && data.Manipulations.All(m => m is System.Text.Json.JsonElement e
                                               && ShowAccessories.ShowAccessoriesWriter.AddedByUs(root, e));
        }
        catch (Exception)
        {
            return false;
        }
    }
}
