using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// A size a mod already has from the size set or the Body size tool, found instead of making it again: "Rue S" beside the
/// author's sizes is the size chosen, whatever the automatic refit would have called its own. Told by Proteus's own record
/// alone — the body, and the very labels of the sizes chosen — never by an option's name, so anything unsure is refitted
/// as before. Pure but for looking whether a recorded file is there.
/// </summary>
internal static class ExistingSize
{
    private const string Joint = " + ";

    /// <summary>A size chosen for a part: its body and label, and whether no other size of that body reads the same.</summary>
    internal sealed record Part(string Dir, string Label, bool Unique);

    /// <summary>The size of a part as <see cref="Part"/>, told apart among the sizes its body has there.</summary>
    internal static Part PartOf(string dir, BodyOption size, IReadOnlyList<BodyOption> sizes)
        => new(dir, size.Label, sizes.Count(o => o.Label == size.Label) == 1);

    /// <param name="Slot">The part the piece is sized by: its own, or the legs or arms a shoe or glove reaches.</param>
    /// <param name="GamePath">The game path a size of the piece is saved at.</param>
    /// <param name="Chosen">The size each part goes onto.</param>
    /// <param name="Others">The other parts a refit would change now; null when what the piece reaches is not known.</param>
    internal sealed record Query(string Slot, string GamePath, IReadOnlyDictionary<string, Part> Chosen,
                                 IReadOnlyList<string>? Others)
    {
        /// <summary>The ticked options of a group; null for none.</summary>
        public Func<string, IReadOnlyCollection<string>?> Ticked { get; init; } = _ => null;

        /// <summary>The options of a group the worn pieces are drawn from, where that is more than <see cref="Ticked"/> says:
        /// a remake reads its own as switched back.</summary>
        public Func<string, IReadOnlyCollection<string>?>? DrawnFrom { get; init; }

        /// <summary>The options of a multi-choice group that go off as a size of it goes on (see <see cref="WornOption"/>); in
        /// a single-choice one they all do.</summary>
        public Func<string, IReadOnlyCollection<string>> GoesOff { get; init; } = _ => [];

        /// <summary>Whether a model is drawn on the character now, for whichever race.</summary>
        public Func<string, bool> Drawn { get; init; } = _ => true;

        /// <summary>Models the option must size as well: the other piece of an option sizing the chest and the legs, worn
        /// with this one.</summary>
        public IReadOnlyCollection<string> MustCover { get; init; } = [];

        /// <summary>Whether a body mod is installed.</summary>
        public Func<string, bool> Installed { get; init; } = _ => true;

        /// <summary>Whether a file's skin is exactly the size chosen for the piece's own part: asked of an option made on a
        /// body mod that is not installed here, whose labels alone say too little.</summary>
        public Func<string, bool> SameSkin { get; init; } = _ => false;

        /// <summary>The author's file worn and the size of the body it was made on, where known; null when the file is not.</summary>
        public Garment? Worn { get; init; }

        /// <summary>A body mod's name by its folder; null when not known.</summary>
        public Func<string, string?> NameOf { get; init; } = _ => null;

        /// <summary>Whether an option of a group may be switched on: one that would change a worn piece set to None may not.</summary>
        public Func<string, string, bool> Allows { get; init; } = (_, _) => true;

        /// <summary>The slots of the worn pieces set to None: no size is chosen for them to be in, and <see cref="Allows"/>
        /// answers for them.</summary>
        public IReadOnlyCollection<string> NoneSlots { get; init; } = [];

        /// <summary>Only this group; null for any.</summary>
        public string? OnlyGroup { get; init; }

        /// <summary>The automatic refit's own sizes too — it looks its own up by name otherwise.</summary>
        public bool Automatic { get; init; }
    }

    /// <summary>A file of the author's: where it is in the mod, and the body and size it was made on (see
    /// <see cref="MadeOnOf"/>), or null.</summary>
    internal sealed record Garment(string Rel, string? MadeOn);

    /// <summary>
    /// Whether a size was cut from the garment worn, in this size or another of it — "Rue S" cut from the author's M is as
    /// good over their L. Two files made on one size of one body are two garments, a cropped coat and a long one; and once the
    /// record shows the mod has two for the piece, only the very file worn will do. True when nothing says otherwise: a
    /// mod's other files of a piece are nearly always its other sizes, or the same size for another body.
    /// </summary>
    /// <param name="nameOf">A body mod's name by its folder; null when it is not known, which says nothing.</param>
    internal static bool SameGarment(BodyRetargetWriter.Record record, BodyRetargetWriter.Entry e, Garment? worn,
                                     Func<string, string?> nameOf)
    {
        if (worn == null || e.GarmentRel == null || SameFile(e, worn)) return true;
        return !record.Options.Where(o => o.GarmentRel != null && o.From.Length > 0 && Same(o.GamePath, e.GamePath))
                              .Select(o => (Rel: RefitCore.Normal(o.GarmentRel!), On: MadeOnOf(o.From, nameOf(o.BodyMod))))
                              .Append((Rel: RefitCore.Normal(worn.Rel), On: worn.MadeOn))
                              .Where(f => f.On != null)
                              .GroupBy(f => f.On, StringComparer.Ordinal)
                              .Any(size => size.Select(f => f.Rel).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1);
    }

    private static bool SameFile(BodyRetargetWriter.Entry e, Garment? worn)
        => worn != null && e.GarmentRel != null && RefitCore.Normal(e.GarmentRel) == RefitCore.Normal(worn.Rel);

    /// <summary>The body and the size of the piece's own part in a recorded source: "Bibo+ — Medium" of
    /// "Bibo+ — Medium + Legs A". The body is named there only when it changed (see <see cref="RefitCore.LabelFrom"/>), so
    /// otherwise it is <paramref name="ontoBody"/>, the one refitted onto: bodies name their sizes alike. Null when the body
    /// is not known.</summary>
    internal static string? MadeOnOf(string from, string? ontoBody)
    {
        int at = from.IndexOf(" — ", StringComparison.Ordinal);
        string? body = at < 0 ? ontoBody : from[..at];
        string sizes = at < 0 ? from : from[(at + 3)..];
        int joint = sizes.IndexOf(Joint, StringComparison.Ordinal);
        return body is { Length: > 0 } && sizes.Length > 0 ? body + " — " + (joint < 0 ? sizes : sizes[..joint]) : null;
    }

    /// <summary>The option of a group that is the size chosen, and its file of the piece.</summary>
    internal sealed record Found(string Group, string Option, string File, bool Automatic);

    /// <summary>
    /// The option holding the piece in the sizes chosen, or null. Of several: the one cut from the very file worn, else the
    /// one ticked, else one in a group of the author's, else the newest file, else the last recorded.
    /// </summary>
    internal static Found? Find(string modRoot, BodyRetargetWriter.Record? record,
                                IReadOnlyList<PenumbraModMeta.Redirect> redirects, Query q)
    {
        if (record == null) return null;
        var labels = Labels(q.Slot, q.Chosen, q.Others);
        if (labels.Count == 0) return null;
        string own = q.Chosen[q.Slot].Dir;

        var found = new List<(Found Found, bool SameFile, bool Ticked, bool Authors, DateTime Written, int Order)>();
        for (int i = 0; i < record.Options.Count; i++)
        {
            var e = record.Options[i];
            string group = record.GroupOf(e);
            if (e.Auto && !q.Automatic) continue;
            if (q.OnlyGroup != null && !Same(group, q.OnlyGroup)) continue;
            if (!Same(e.GamePath, q.GamePath) || !labels.Contains(e.To, StringComparer.Ordinal)) continue;
            if (!Same(e.BodyMod, own) && q.Installed(e.BodyMod)) continue;
            if (!SameGarment(record, e, q.Worn, q.NameOf)) continue;
            // Still what the option publishes, and there, inside the mod.
            if (!Publishes(redirects, group, e.Name, e.GamePath, e.File)) continue;
            if (!ModPath.TryResolve(modRoot, e.File, out string full) || !File.Exists(full)) continue;
            if (!FitsTheRest(record, redirects, group, e, q) || !KeepsTheRest(modRoot, record, redirects, group, e, q)) continue;
            if (!q.Allows(group, e.Name)) continue;
            if (!Same(e.BodyMod, own) && !q.SameSkin(e.File)) continue;
            found.Add((new Found(group, e.Name, e.File, e.Auto), SameFile(e, q.Worn),
                       q.Ticked(group)?.Contains(e.Name, StringComparer.OrdinalIgnoreCase) == true,
                       e.InAuthorGroup, File.GetLastWriteTimeUtc(full), i));
        }
        return found.OrderByDescending(f => f.SameFile).ThenByDescending(f => f.Ticked).ThenByDescending(f => f.Authors)
                    .ThenByDescending(f => f.Written).ThenByDescending(f => f.Order).Select(f => f.Found).FirstOrDefault();
    }

    /// <summary>
    /// Whether the size worn is already right: made on the body chosen, its own part's label the size chosen, and every
    /// other part it names in a size chosen for another part. One naming any other size is not.
    /// </summary>
    internal static bool IsRight(BodyRetargetWriter.Entry worn, string slot, IReadOnlyDictionary<string, Part> chosen)
    {
        if (!chosen.TryGetValue(slot, out var own) || !own.Unique || !Same(worn.BodyMod, own.Dir)) return false;
        if (worn.To == own.Label) return true;
        return worn.To.StartsWith(own.Label + Joint, StringComparison.Ordinal)
               && MadeOf(worn.To[(own.Label.Length + Joint.Length)..],
                         chosen.Where(c => c.Key != slot && c.Value.Unique && Same(c.Value.Dir, own.Dir))
                               .Select(c => c.Value.Label).ToList());
    }

    /// <summary>
    /// The option of a group sizing several pieces together that a refit of the piece at <paramref name="gamePath"/> goes
    /// into: the size the mod already had that was switched on for the chest or legs — a refit in an option of its own would
    /// switch that size off again. Null unless it is still ticked, every chest and legs size it holds is the one chosen,
    /// and it holds no size of this piece made by hand.
    /// </summary>
    /// <param name="switchedOn">The option Proteus switched on in the group (<see cref="AutoRefitPreference.AuthorSwitchedOn"/>).</param>
    internal static string? JoinSwitchedOn(BodyRetargetWriter.Record? record, string group, string gamePath, string? switchedOn,
                                           IReadOnlyCollection<string>? ticked, IReadOnlyDictionary<string, Part> chosen)
    {
        if (record == null || switchedOn == null || ticked?.Contains(switchedOn, StringComparer.OrdinalIgnoreCase) != true) return null;
        var entries = record.Options.Where(e => Same(e.Name, switchedOn) && Same(record.GroupOf(e), group)).ToList();
        if (entries.Any(e => !e.Auto && Same(e.GamePath, gamePath))) return null;
        var sized = entries.Where(e => !Same(e.GamePath, gamePath) && PairSlot(e.GamePath) != null).ToList();
        return sized.Count > 0 && sized.All(e => IsChosen(e, PairSlot(e.GamePath)!, chosen)) ? sized[0].Name : null;
    }

    /// <summary>The labels a size of the piece may be recorded under: its own and every other part changed with it — or,
    /// what it reaches unknown, its own alone or with the other of chest and legs. None when one cannot be told apart.</summary>
    private static List<string> Labels(string slot, IReadOnlyDictionary<string, Part> chosen, IReadOnlyList<string>? others)
    {
        if (!chosen.TryGetValue(slot, out var own) || !own.Unique) return [];
        Part? On(string s) => chosen.TryGetValue(s, out var p) && p.Unique && Same(p.Dir, own.Dir) ? p : null;
        if (others != null)
        {
            var parts = others.Select(On).ToList();
            return parts.Contains(null) ? [] : [string.Join(Joint, parts.Select(p => p!.Label).Prepend(own.Label))];
        }
        var labels = new List<string> { own.Label };
        string? other = slot == "_top" ? "_dwn" : slot == "_dwn" ? "_top" : null;
        if (other != null && On(other) is { } with) labels.Add(own.Label + Joint + with.Label);
        return labels;
    }

    /// <summary>Whether an entry is a size of <paramref name="slot"/> on the very sizes chosen.</summary>
    private static bool IsChosen(BodyRetargetWriter.Entry e, string slot, IReadOnlyDictionary<string, Part> chosen)
        => chosen.TryGetValue(slot, out var part) && Same(e.BodyMod, part.Dir)
           && Labels(slot, chosen, null).Contains(e.To, StringComparer.Ordinal);

    /// <summary>The other of chest and legs, where worn: switched with the piece by the same option, so it must be in its
    /// own chosen size there, unless set to None; and one the option leaves out would lose the size it has. Pieces are told apart whatever race
    /// they are for: a size saved for the wearer's own race carries the author's file for the other along.</summary>
    private static bool FitsTheRest(BodyRetargetWriter.Record record, IReadOnlyList<PenumbraModMeta.Redirect> redirects,
                                    string group, BodyRetargetWriter.Entry option, Query q)
    {
        string source = group + " / " + option.Name;
        var served = redirects.Where(r => Same(r.Source, source)).Select(r => r.GamePath.Replace('\\', '/'))
                              .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (q.MustCover.Any(p => !AutoRefitUndo.SamePiece(p, q.GamePath) && q.Drawn(p) && !served.Any(s => AutoRefitUndo.SamePiece(s, p)))) return false;
        return served.Where(p => !AutoRefitUndo.SamePiece(p, q.GamePath) && PairSlot(p) is { } slot
                                 && !q.NoneSlots.Contains(slot) && q.Drawn(p))
                     .All(p => EntryOf(record, group, option.Name, p) is { } e && IsChosen(e, PairSlot(p)!, q.Chosen));
    }

    /// <summary>The option of a group a worn file is drawn from, the ticked ones first: an author's options can share a file.
    /// In a multi-choice group it is the one the size switched on takes the place of.</summary>
    internal static string? WornOption(IReadOnlyList<PenumbraModMeta.Redirect> redirects, string group,
                                       IReadOnlyCollection<string>? ticked, string file)
        => ticked?.FirstOrDefault(o => redirects.Any(r => Same(r.Source, group + " / " + o)
                                                          && RefitCore.Normal(r.File) == RefitCore.Normal(file)))
           ?? BodyRetargetWriter.OptionOfFile(redirects, file, group);

    /// <summary>The size an option records for a piece: at its own path, else at the one it was saved at for another race.</summary>
    private static BodyRetargetWriter.Entry? EntryOf(BodyRetargetWriter.Record record, string group, string option, string gamePath)
        => record.Options.Where(e => Same(e.Name, option) && Same(record.GroupOf(e), group) && AutoRefitUndo.SamePiece(e.GamePath, gamePath))
                         .OrderByDescending(e => Same(e.GamePath, gamePath)).FirstOrDefault();

    /// <summary>
    /// Whether switching the option on leaves the other worn pieces what the group gives them now. None that an option going
    /// off gives may be left out, whichever piece it is, unless one staying on gives it too: its model would go. And a glove goes on after the top, whose own refit it
    /// must not switch off again for a size naming less than the one on ("Small" for "Small + Legs A"), or for one cut from
    /// another garment.
    /// </summary>
    private static bool KeepsTheRest(string modRoot, BodyRetargetWriter.Record record, IReadOnlyList<PenumbraModMeta.Redirect> redirects,
                                     string group, BodyRetargetWriter.Entry option, Query q)
    {
        var ticked = (q.DrawnFrom ?? q.Ticked)(group) ?? [];
        var goesOff = RefitCore.IsMulti(modRoot, group) ? q.GoesOff(group) : ticked;
        var after = ticked.Where(o => !goesOff.Contains(o, StringComparer.OrdinalIgnoreCase)).Append(option.Name)
                          .Select(o => group + " / " + o).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var served = redirects.Where(r => after.Contains(r.Source)).Select(r => AutoRefitUndo.PieceOf(r.GamePath)).ToHashSet();
        foreach (string on in ticked)
        {
            bool off = goesOff.Contains(on, StringComparer.OrdinalIgnoreCase);
            if (Same(on, option.Name)) continue;
            foreach (var r in redirects.Where(r => Same(r.Source, group + " / " + on)))
            {
                string path = r.GamePath.Replace('\\', '/');
                // The piece itself may be saved for another race than the one it is drawn in.
                if (!path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) || AutoRefitUndo.SamePiece(path, q.GamePath)
                    || !q.Drawn(path)) continue;
                if (off && !served.Contains(AutoRefitUndo.PieceOf(path))) return false;
                if (PairSlot(path) is not { } slot) continue;
                var now = EntryOf(record, group, on, path);
                var then = EntryOf(record, group, option.Name, path);
                if (then == null) continue;
                bool right = now != null && IsChosen(now, slot, q.Chosen);
                if (right && then.To != now!.To && !then.To.StartsWith(now.To + Joint, StringComparison.Ordinal)) return false;
                var garment = now == null ? new Garment(r.File, null)
                            : now.GarmentRel is { } cutFrom ? new Garment(cutFrom, MadeOnOf(now.From, q.NameOf(now.BodyMod))) : null;
                if (!SameGarment(record, then, garment, q.NameOf)) return false;
            }
        }
        return true;
    }

    private static bool Publishes(IReadOnlyList<PenumbraModMeta.Redirect> redirects, string group, string option,
                                  string gamePath, string file)
        => redirects.Any(r => Same(r.Source, group + " / " + option) && Same(r.GamePath.Replace('\\', '/'), gamePath)
                              && RefitCore.Normal(r.File) == RefitCore.Normal(file));

    /// <summary>Whether <paramref name="text"/> is some of the labels, joined; each is used once.</summary>
    private static bool MadeOf(string text, IReadOnlyList<string> labels)
    {
        for (int i = 0; i < labels.Count; i++)
        {
            if (text == labels[i]) return true;
            if (text.StartsWith(labels[i] + Joint, StringComparison.Ordinal)
                && MadeOf(text[(labels[i].Length + Joint.Length)..], labels.Where((_, at) => at != i).ToList()))
                return true;
        }
        return false;
    }

    private static string? PairSlot(string gamePath)
        => gamePath.EndsWith("_top.mdl", StringComparison.OrdinalIgnoreCase) ? "_top"
         : gamePath.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase) ? "_dwn" : null;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
