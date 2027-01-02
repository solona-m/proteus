using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Dalamud.Plugin.Services;
using Proteus.Localization;

namespace Proteus.Services;

/// <summary>
/// The parts of a Body size refit that do not depend on who is asking: the Studio panel, which a user drives a
/// dropdown at a time, and <see cref="AutoRefitWatcher"/>, which runs the same refit unattended when gear goes on.
/// <para/>
/// Static and free of UI state on purpose. Each helper here was lifted out of <c>BodyRetargetPanel</c> as it stood, so
/// the two callers cannot drift apart on what a refit IS — which group it goes into, what its option is called, when a
/// garment is baked for another race — and only differ in how its inputs are chosen.
/// </summary>
internal static partial class RefitCore
{
    /// <summary>
    /// The pieces the refit moves whole, from the labels marked "keep shape". An island is one piece; a marked submesh is
    /// each of its islands separately — a chain is many links, each kept, not one rigid chain — or itself when the reader
    /// found none.
    /// </summary>
    internal static List<IReadOnlyCollection<int>> ShapePieces(ModelParts garment, IReadOnlySet<string> labels)
        => ShapePieces(garment, labels, out _);

    /// <inheritdoc cref="ShapePieces(ModelParts, IReadOnlySet{string})"/>
    /// <param name="names">Each piece's label, in the same order: the island's own label, or the submesh's where it is
    /// one piece — how the report names a piece the refit let go (see <see cref="BodyRetarget.ShapeOutcome"/>).</param>
    internal static List<IReadOnlyCollection<int>> ShapePieces(ModelParts garment, IReadOnlySet<string> labels,
                                                               out List<string> names)
    {
        var pieces = new List<IReadOnlyCollection<int>>();
        names = [];
        if (labels.Count == 0) return pieces;

        var wholeSubmesh = new HashSet<(int, int)>();
        foreach (var part in garment.Parts)
            if (part.Island < 0 && labels.Contains(part.Label))
                wholeSubmesh.Add((part.Mesh, part.Submesh));

        var covered = new HashSet<(int, int)>();
        foreach (var part in garment.Parts)
        {
            if (part.Island < 0) continue;
            if (!labels.Contains(part.Label) && !wholeSubmesh.Contains((part.Mesh, part.Submesh))) continue;
            pieces.Add(part.Triangles.Distinct().ToArray());
            names.Add(part.Label);
            covered.Add((part.Mesh, part.Submesh));
        }
        foreach (var part in garment.Parts)
            if (part.Island < 0 && labels.Contains(part.Label) && !covered.Contains((part.Mesh, part.Submesh)))
            {
                pieces.Add(part.Triangles.Distinct().ToArray());
                names.Add(part.Label);
            }
        return pieces;
    }

    /// <summary>One "keep shape" piece the refit judged: its label, how far moving it whole would have sunk it (metres),
    /// and whether it was let go for that.</summary>
    internal readonly record struct KeptPiece(string Name, float Sink, bool Released, float Share = 0f);

    /// <summary>
    /// The pieces <paramref name="report"/> judged, named from <paramref name="names"/> (the list
    /// <see cref="ShapePieces(ModelParts, IReadOnlySet{string}, out List{string})"/> gave alongside the pieces). Pieces
    /// it could not judge are left out.
    /// </summary>
    internal static List<KeptPiece> KeptPieces(BodyRetarget.Report report, IReadOnlyList<string> names)
    {
        var list = new List<KeptPiece>();
        if (report.Shapes is not { } shapes) return list;
        for (int k = 0; k < shapes.Count && k < names.Count; k++)
            if (shapes[k].Judged) list.Add(new KeptPiece(names[k], shapes[k].Sink, shapes[k].Released, shapes[k].Share));
        return list;
    }

    /// <summary>
    /// For a log line: every piece the refit let go, with how far moving it whole would have sunk it — "2.1.7 (6.5 mm),
    /// …". Null when none was.
    /// </summary>
    internal static string? ReleasedLog(BodyRetarget.Report report, IReadOnlyList<string> names)
    {
        var released = KeptPieces(report, names).Where(p => p.Released).ToList();
        return released.Count == 0
            ? null
            : string.Join(", ", released.Select(p => string.Create(System.Globalization.CultureInfo.InvariantCulture,
                                                                   $"{p.Name} ({p.Sink * 1000f:F1} mm)")));
    }

    /// <summary>The most pieces <see cref="ReleasedWarning"/> names before it counts the rest.</summary>
    internal const int ReleasedNamed = 5;

    /// <summary>
    /// For the Studio: how many kept pieces the refit let go, the deepest any would have sunk, and the first
    /// <see cref="ReleasedNamed"/> of them by name ("+N" for the rest). Null when none was.
    /// </summary>
    internal static string? ReleasedWarning(BodyRetarget.Report report, IReadOnlyList<string> names)
    {
        var released = KeptPieces(report, names).Where(p => p.Released).ToList();
        if (released.Count == 0) return null;
        string listed = string.Join(", ", released.Take(ReleasedNamed).Select(p => p.Name));
        if (released.Count > ReleasedNamed) listed += $", +{released.Count - ReleasedNamed}";
        return string.Format(Strings.Parts.RetargetShapeReleasedFmt, released.Count,
                             released.Max(p => p.Sink) * 1000f, listed);
    }

    /// <summary>
    /// The "keep shape" labels a model starts with before anyone has unticked one: its pieces that look hard
    /// (<see cref="BodyRetarget.HardPieces"/>) — rings, bands, chain links — with a row whose pieces are ALL hard
    /// ticked as the row, the way a user ticking it would leave it.
    /// </summary>
    internal static HashSet<string> DefaultKeepShape(ModelParts model)
    {
        var set = new HashSet<string>(BodyRetarget.HardPieces(model), StringComparer.Ordinal);
        foreach (var row in model.Parts.Where(p => p.Island < 0))
        {
            var pieces = model.Parts.Where(p => p.Island >= 0 && p.Mesh == row.Mesh && p.Submesh == row.Submesh).ToList();
            if (pieces.Count == 0 || !pieces.All(p => set.Contains(p.Label))) continue;
            foreach (var piece in pieces) set.Remove(piece.Label);
            set.Add(row.Label);
        }
        return set;
    }

    /// <summary>
    /// The garment without its hand or foot: every triangle touching one of <paramref name="ends"/> left out, so a reading
    /// sees only the leg or arm it reaches. The vertices themselves stay, numbered as before; parts left with nothing are
    /// dropped. See <see cref="BodyRetarget.EndVertices"/>.
    /// </summary>
    internal static ModelParts LimbView(ModelParts garment, IReadOnlySet<int> ends)
    {
        if (ends.Count == 0) return garment;
        var parts = new List<ModelPart>(garment.Parts.Count);
        foreach (var part in garment.Parts)
        {
            var tris = new List<int>(part.Triangles.Length);
            var ordinals = new List<int>(part.Ordinals.Length);
            for (int t = 0; t + 2 < part.Triangles.Length; t += 3)
            {
                int a = part.Triangles[t], b = part.Triangles[t + 1], c = part.Triangles[t + 2];
                if (ends.Contains(a) || ends.Contains(b) || ends.Contains(c)) continue;
                tris.Add(a);
                tris.Add(b);
                tris.Add(c);
                if (t / 3 < part.Ordinals.Length) ordinals.Add(part.Ordinals[t / 3]);
            }
            if (tris.Count == 0) continue;
            parts.Add(new ModelPart
            {
                Mesh = part.Mesh,
                Submesh = part.Submesh,
                Island = part.Island,
                Label = part.Label,
                Material = part.Material,
                Triangles = [.. tris],
                Ordinals = [.. ordinals],
                AttributeMask = part.AttributeMask,
                Min = part.Min,
                Max = part.Max,
                Toggleable = part.Toggleable,
                AuthorSwitched = part.AuthorSwitched,
            });
        }
        return new ModelParts
        {
            Positions = garment.Positions,
            Normals = garment.Normals,
            MeshSpans = garment.MeshSpans,
            Wind = garment.Wind,
            HasWindChannel = garment.HasWindChannel,
            FirstColorNotWhite = garment.FirstColorNotWhite,
            Parts = parts,
            AttributeNames = garment.AttributeNames,
            Min = garment.Min,
            Max = garment.Max,
            ShatteredSubmeshes = garment.ShatteredSubmeshes,
        };
    }

    /// <summary>
    /// What of its model in <paramref name="slot"/> a body mod draws under a choice of its options: the IMC attribute
    /// mask — which of the body's variant parts the game draws (see <see cref="BodyRetarget.UndrawnVariants"/>) — and the
    /// custom attributes its <c>Atr</c> options switch (see <see cref="BodyAtrSwitches"/>). Null when the mod has no say,
    /// the game's own bodies included: every part is then taken as drawn. Read once per slot; a refit onto one of its
    /// sizes takes that size as chosen with <see cref="BodyRetarget.BodyDraw.Onto"/>.
    /// </summary>
    /// <param name="selected">The mod's ticked options in the collection, as Penumbra reports them; null reads the
    /// mod's defaults.</param>
    /// <param name="race">The body's race as Penumbra codes it (<see cref="RaceNumber"/>); null when unknown, and an
    /// option limited to one race then leaves its attribute as it was.</param>
    internal static BodyRetarget.BodyDraw? MaskOf(string? dir, BodySizeCatalog? mod, string slot,
                                                  IReadOnlyDictionary<string, List<string>>? selected, ushort? race = null)
    {
        if (dir == null || dir == VanillaBodyCatalog.Key || mod == null) return null;
        if (BodyRetarget.ImcSlotName(slot) is not { } equipSlot) return null;
        ushort? imc = ImcEntrySource.MaskFor(mod.ModRoot, 0, equipSlot, selected);
        var query = BodyAtrSwitches.Manifest(mod.ModRoot) is { } manifest
            ? new BodyAtrSwitches.Query(manifest, equipSlot, selected, race)
            : null;
        var atr = query == null ? null : BodyAtrSwitches.Resolve(query);
        if (imc == null && atr == null) return null;
        return new BodyRetarget.BodyDraw(imc, atr?.Off ?? new HashSet<string>(StringComparer.Ordinal),
                                         atr?.Switched ?? new HashSet<string>(StringComparer.Ordinal), query);
    }

    /// <summary>A model race code as Penumbra numbers races ("0201" is 201); null when it is not one.</summary>
    internal static ushort? RaceNumber(string? code)
        => code != null && ushort.TryParse(code, System.Globalization.NumberStyles.None,
                                           System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>The mod's single-choice groups, in the author's order.</summary>
    internal static List<string> SingleGroups(string modRoot) => GroupsOfType(modRoot, "Single", int.MaxValue);

    /// <summary>
    /// Penumbra keeps a multi-choice group's selection as a bitmask, so it holds at most this many options. A refit is
    /// only added to one with room left.
    /// </summary>
    internal const int MaxMultiOptions = 32;

    /// <summary>The mod's multi-choice groups with room for another option, in the author's order.</summary>
    internal static List<string> MultiGroups(string modRoot) => GroupsOfType(modRoot, "Multi", MaxMultiOptions - 1);

    private static List<string> GroupsOfType(string modRoot, string type, int maxOptions)
        => (PenumbraModMeta.TryReadGroups(modRoot) ?? [])
            .Where(g => string.Equals(PenumbraModMeta.TypeOf(g.Group), type, StringComparison.OrdinalIgnoreCase)
                        && (PenumbraModMeta.FileOptionsOf(g.Group)?.Count ?? 0) <= maxOptions)
            .Select(g => g.Name).ToList();

    /// <summary>
    /// The author's group a new size of <paramref name="gamePath"/> belongs in, or null when there is none and the
    /// refit gets a group of its own.
    /// <para/>
    /// First a single-choice group that already switches the model — the author's size group, where a new size sits
    /// beside theirs. Failing that, the group whose option the drawn model comes from, even a multi-choice one: an
    /// outfit whose pieces are ticked in one "Items" list gets the new size in that same list, beside the piece it is a
    /// size of, rather than in a group of its own (see <see cref="SelectionFor"/> for how it is then worn).
    /// </summary>
    /// <param name="modelRel">The drawn model's file in the mod, or null when unknown.</param>
    /// <param name="ownGroups">The groups a refit made itself (<see cref="BodyRetargetWriter.Record.OwnGroups"/>):
    /// never the author's size group, even though they switch the model too.</param>
    /// <param name="multiGroups">The mod's multi-choice groups with room for one more option.</param>
    /// <remarks>The first such group in the mod's order, not the one Penumbra draws from: where two single-choice groups
    /// switch the model (Equinox's legs in "Top Size" and "Bottom Size"), the size set sizes it in the drawn one instead
    /// (<see cref="SizeSetRefit.SizeGroupOf"/>). The Studio and the automatic refit still take this one, so they do not see
    /// those sizes and may save a new one where it is outranked — a known issue, not yet moved over.</remarks>
    internal static string? SwitchingGroup(IEnumerable<PenumbraModMeta.Redirect> redirects, string gamePath,
                                           IEnumerable<string>? ownGroups, IReadOnlyCollection<string> singleGroups,
                                           string? modelRel = null, IReadOnlyCollection<string>? multiGroups = null)
    {
        var own = new HashSet<string>(ownGroups ?? [], StringComparer.OrdinalIgnoreCase);
        var list = redirects.ToList();
        foreach (var r in list)
        {
            if (!string.Equals(r.GamePath, gamePath, StringComparison.OrdinalIgnoreCase)) continue;
            if (GroupOf(r) is { } group && !own.Contains(group)
                && singleGroups.Contains(group, StringComparer.OrdinalIgnoreCase))
                return group;
        }

        if (modelRel == null || multiGroups is not { Count: > 0 }) return null;
        string want = Normal(modelRel);
        foreach (var r in list)
        {
            if (!string.Equals(r.GamePath, gamePath, StringComparison.OrdinalIgnoreCase) || Normal(r.File) != want) continue;
            if (GroupOf(r) is { } group && !own.Contains(group)
                && multiGroups.Contains(group, StringComparer.OrdinalIgnoreCase))
                return group;
        }
        return null;

        static string? GroupOf(PenumbraModMeta.Redirect r)
        {
            int split = r.Source.IndexOf(" / ", StringComparison.Ordinal);
            return split > 0 ? r.Source[..split] : null;
        }
    }

    /// <summary>
    /// The group of ours already holding a model at the path an up bake is saved to, where a new group's name would
    /// otherwise be made up: the name hangs on the language and on the option worn, so one piece would end up in two of
    /// our groups. The latest recorded one still in the mod, never an author's. Null for any other route.
    /// </summary>
    /// <param name="wornPath">Where the garment is drawn.</param>
    /// <param name="singleGroups">The mod's single-choice groups now: what ours are.</param>
    internal static string? OwnGroupAt(BodyRetargetWriter.Record? record, RacialModelBake.Route route, string wornPath,
                                       IReadOnlyCollection<string> singleGroups)
    {
        if (record == null || !route.BakesUp) return null;
        string savePath = route.SavePath(wornPath);
        for (int i = record.Options.Count - 1; i >= 0; i--)
            if (record.Options[i] is { InAuthorGroup: false } e
                && string.Equals(Normal(e.GamePath), Normal(savePath), StringComparison.Ordinal)
                && singleGroups.FirstOrDefault(g => string.Equals(g, record.GroupOf(e), StringComparison.OrdinalIgnoreCase)) is { } group)
                return group;
        return null;
    }

    /// <summary>
    /// What to tick in <paramref name="group"/> to wear a refit saved as <paramref name="option"/>. In a single-choice
    /// group, just that. In a multi-choice group, everything already ticked stays ticked — the choker, the jacket —
    /// except the option the refit was cut from, which it replaces: both ticked would draw two models of one piece.
    /// </summary>
    /// <param name="multi">The group is multi-choice.</param>
    /// <param name="ticked">What the collection has ticked in the group now; null for nothing.</param>
    /// <param name="cutFrom">The option the refitted model came from, or null.</param>
    /// <param name="alsoOff">Another option to take off too in a multi-choice group — a remade refit's old option (#122),
    /// so a group never keeps the old refit ticked beside the new one. Ignored single-choice.</param>
    internal static List<string> SelectionFor(bool multi, string option, IReadOnlyCollection<string>? ticked,
                                              string? cutFrom, string? alsoOff = null)
    {
        if (!multi) return [option];
        var selection = (ticked ?? [])
            .Where(t => !string.Equals(t, cutFrom, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(t, alsoOff, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(t, option, StringComparison.OrdinalIgnoreCase))
            .ToList();
        selection.Add(option);
        return selection;
    }

    /// <summary>
    /// What a switch-back ticks (#122): single-choice, the one option (exactly one, checked when the refit was traced);
    /// multi-choice, what is ticked less <paramref name="cutFrom"/> (the refit option), plus <paramref name="options"/>.
    /// </summary>
    internal static List<string> SwitchBackSelection(bool multi, IReadOnlyCollection<string>? ticked,
                                                     IReadOnlyList<string> options, string? cutFrom)
    {
        if (!multi) return options.Take(1).ToList();
        return (ticked ?? []).Where(t => !string.Equals(t, cutFrom, StringComparison.OrdinalIgnoreCase))
                             .Concat(options).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Whether the mod's group of that name is a multi-choice one.</summary>
    internal static bool IsMulti(string modRoot, string group) => PenumbraModMeta.IsMulti(modRoot, group);

    /// <summary>
    /// The option's name for one refitted size: what the user will pick in Penumbra, so it says which body and which
    /// size — the garment's own slot's size first, then each other part's.
    /// </summary>
    internal static string OptionName(string bodyName, IEnumerable<string> targetLabels)
        => $"{bodyName} — {string.Join(" + ", targetLabels)}";

    /// <summary>Whether a size made by hand, or by the size set, of the piece at <paramref name="gamePath"/> is saved as
    /// <paramref name="option"/> of <paramref name="group"/>.</summary>
    internal static bool HeldByHand(BodyRetargetWriter.Record record, string group, string option, string gamePath)
        => record.Options.Any(e => !e.Auto && string.Equals(e.Name, option, StringComparison.OrdinalIgnoreCase)
                                   && string.Equals(e.GamePath, gamePath, StringComparison.OrdinalIgnoreCase)
                                   && string.Equals(record.GroupOf(e), group, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The name an automatic refit of the piece at <paramref name="gamePath"/> is saved under: <paramref name="option"/>,
    /// or "… (2)", "… (3)" where a size of this piece made by hand has that name — which is never saved over: marked
    /// automatic, the automatic undo would delete it. By the piece, not the option: in a group sizing an outfit together,
    /// a name of its own would switch the other pieces' size off.
    /// </summary>
    internal static string AutomaticName(BodyRetargetWriter.Record? record, string group, string option, string gamePath)
    {
        if (record == null) return option;
        string name = option;
        for (int n = 2; HeldByHand(record, group, name, gamePath); n++) name = $"{option} ({n})";
        return name;
    }

    /// <summary>
    /// The option's name for a refit whose parts may go onto different bodies: with one body, exactly
    /// <see cref="OptionName(string, IEnumerable{string})"/>; with several, each run of parts on one body named by it —
    /// "Bibo+ — Medium + YAB+ — Large".
    /// </summary>
    internal static string OptionName(IEnumerable<(string Body, string Label)> parts)
    {
        var list = parts.ToList();
        if (list.Count == 0) return "";
        if (list.Select(p => p.Body).Distinct(StringComparer.Ordinal).Count() == 1)
            return OptionName(list[0].Body, list.Select(p => p.Label));
        var runs = new List<string>();
        for (int i = 0; i < list.Count;)
        {
            int j = i;
            while (j < list.Count && list[j].Body == list[i].Body) j++;
            runs.Add(OptionName(list[i].Body, list.Skip(i).Take(j - i).Select(p => p.Label)));
            i = j;
        }
        return string.Join(" + ", runs);
    }

    /// <summary>
    /// The key a glove's or shoe's record keeps the hands or feet it rode on under, in
    /// <see cref="BodyRetargetWriter.Entry.Targets"/> — only where they are not plainly matched on the arms' or legs'
    /// own body, so a refit of today's kind records exactly what it always did. Never a part of its own: joining options
    /// goes by those (<see cref="JoinOption"/>).
    /// </summary>
    internal static string EndKey(string slot) => "end:" + slot;

    /// <summary>Whether a record's key is a part of the refit's own (not the chest beneath, nor a kept end).</summary>
    internal static bool IsOwnPart(string key) => key != ChestBeneathKey && !key.StartsWith("end:", StringComparison.Ordinal);

    /// <summary>
    /// Whether reading a <paramref name="primary"/> garment against the <paramref name="slot"/> bodies is a chest piece's
    /// HEM read against the legs — the one reading that takes the tucked-hem rule (<see cref="BodySizeMatch.RankByCloth"/>
    /// with <c>hem</c>). Every caller that reads a chest piece's legs asks this, so they all read the hem the same way.
    /// </summary>
    internal static bool HemReading(string primary, string slot) => primary == "_top" && slot == "_dwn";

    /// <summary>The model of a body part or an accessory — the pieces a size group can hold several of.</summary>
    private static readonly System.Text.RegularExpressions.Regex PieceModel = new(
        @"_(top|dwn|glv|sho|nek|ear|wrs|rir|ril)\.mdl$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Whether <paramref name="group"/> is one of the author's single-choice groups that sizes several pieces together —
    /// Geometric's "Chest Size", every option of which serves its top and its jacket — where two refits saved as two
    /// options would switch each other off (see <see cref="JoinOption"/>). Counted by piece models only: a size group
    /// serving one model and its materials sizes one piece.
    /// </summary>
    internal static bool IsSharedSingleGroup(IEnumerable<PenumbraModMeta.Redirect> redirects,
                                             BodyRetargetWriter.Record? record, string group,
                                             IReadOnlyCollection<string> singleGroups)
    {
        if (!singleGroups.Contains(group, StringComparer.OrdinalIgnoreCase)) return false;
        var ours = new HashSet<string>(record?.Options.Where(e => string.Equals(record.GroupOf(e), group,
                                                                                StringComparison.OrdinalIgnoreCase))
                                                      .Select(e => e.Name) ?? [],
                                       StringComparer.OrdinalIgnoreCase);
        string prefix = group + " / ";
        return redirects.Where(d => d.Source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                                    && !ours.Contains(d.Source[prefix.Length..])
                                    && PieceModel.IsMatch(d.GamePath))
                        .Select(d => d.GamePath)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Skip(1).Any();
    }

    /// <summary>
    /// The option a refit of <paramref name="gamePath"/> is saved as in a group that sizes several pieces together
    /// (<see cref="IsSharedSingleGroup"/>): an automatic refit of another piece already there onto the same sizes, joined,
    /// so switching one on does not switch the other off; otherwise <paramref name="proposed"/>.
    /// <para/>
    /// Joined only where every entry of the option is the automatic refit's (undoing it removes them all — never a size
    /// made by hand), none is for this game path (but in a numbered one, its own from before), the two share a part, and every part the option records went onto the
    /// size chosen for it now. A top saved onto "XS + legs S" is not joined once legs M is chosen.
    /// </summary>
    /// <param name="chosen">The target body's file chosen now, per slot; a slot with none is left out.</param>
    /// <param name="own">The slots this refit goes onto, each with its target's file.</param>
    internal static string JoinOption(BodyRetargetWriter.Record? record, string group, string gamePath, string bodyMod,
                                      IReadOnlyDictionary<string, string> chosen, IReadOnlyDictionary<string, string> own,
                                      string proposed)
        => JoinOption(record, group, gamePath,
                      chosen.ToDictionary(c => c.Key, c => (bodyMod, c.Value), StringComparer.Ordinal), own, proposed);

    /// <inheritdoc cref="JoinOption(BodyRetargetWriter.Record?, string, string, string, IReadOnlyDictionary{string, string}, IReadOnlyDictionary{string, string}, string)"/>
    /// <param name="chosen">The target body and its file chosen now, per slot: an entry's part goes onto it only when
    /// both are the same — a fork can share another body's file names.</param>
    internal static string JoinOption(BodyRetargetWriter.Record? record, string group, string gamePath,
                                      IReadOnlyDictionary<string, (string Dir, string Rel)> chosen,
                                      IReadOnlyDictionary<string, string> own, string proposed)
    {
        if (record == null) return proposed;
        var inGroup = record.Options.Where(e => string.Equals(record.GroupOf(e), group, StringComparison.OrdinalIgnoreCase))
                                    .ToList();
        // The same refit saved before keeps its own name: Existing decides whether it is put back or made again. Not where a
        // size made by hand has the name: the refits beside it are numbered (see AutomaticName), and it goes in with them.
        var named = inGroup.Where(e => string.Equals(e.Name, proposed, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count > 0 && named.All(e => e.Auto)) return proposed;

        foreach (var option in inGroup.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            var entries = option.ToList();
            bool numbered = named.Count > 0 && option.Key.StartsWith(proposed + " (", StringComparison.OrdinalIgnoreCase);
            if (entries.Any(e => !e.Auto || e.Targets == null
                                 || !chosen.Values.Any(c => string.Equals(c.Dir, e.BodyMod, StringComparison.OrdinalIgnoreCase))
                                 || (!numbered && string.Equals(e.GamePath, gamePath, StringComparison.OrdinalIgnoreCase))))
                continue;
            // The chest beneath a legs refit, and the hands a glove rode on, are no parts of its own: never joined on.
            var recorded = entries.SelectMany(e => e.Targets!.Where(t => IsOwnPart(t.Key)).Select(t => (Entry: e, t.Key, t.Value)))
                                  .ToList();
            bool current = recorded.All(t => chosen.TryGetValue(t.Key, out var to) && Normal(to.Rel) == Normal(t.Value)
                                             && string.Equals(t.Entry.BodyOf(t.Key), to.Dir, StringComparison.OrdinalIgnoreCase));
            bool shares = recorded.Any(t => own.ContainsKey(t.Key));
            if (current && shares) return option.Key;
        }
        return proposed;
    }

    /// <summary>The chest and legs models: the two pieces one author option can size together (see <see cref="PlanOption"/>).</summary>
    private static readonly System.Text.RegularExpressions.Regex PairModel = new(
        @"_(top|dwn)\.mdl$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// The chest and legs models of <paramref name="race"/> that <paramref name="option"/> of <paramref name="group"/>
    /// publishes, by slot ("_top", "_dwn") with each one's game path. Empty for no option. Only the one race: an option
    /// shipping a woman's top and only a man's legs does not size a woman's legs.
    /// </summary>
    internal static Dictionary<string, string> BodySlotsOf(IEnumerable<PenumbraModMeta.Redirect> redirects, string group,
                                                           string? option, string? race)
    {
        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
        if (option == null) return slots;
        string source = group + " / " + option;
        foreach (var r in redirects)
        {
            if (!string.Equals(r.Source, source, StringComparison.OrdinalIgnoreCase)) continue;
            if (PairModel.Match(r.GamePath) is not { Success: true } m) continue;
            if (!string.Equals(BodySizeCatalog.RaceOf(r.GamePath), race, StringComparison.Ordinal)) continue;
            slots.TryAdd("_" + m.Groups[1].Value.ToLowerInvariant(), r.GamePath);
        }
        return slots;
    }

    /// <summary>
    /// What a refit's option is called and which option it is cut from (see <see cref="PlanOption"/>).
    /// </summary>
    /// <param name="Option">When paired, the one option both refits share; null otherwise, the caller naming the refit
    /// as it would anyway.</param>
    /// <param name="Paired">The option sizes the chest and the legs together, so the refits of both share it.</param>
    /// <param name="PairPaths">When paired, the chest's and the legs' game paths by slot.</param>
    /// <param name="Note">Why a pair option was not used as one, for the log; null otherwise.</param>
    internal sealed record PairPlan(string? Option, string? CutFrom, bool Paired, IReadOnlyDictionary<string, string> PairPaths,
                                    string? Note);

    /// <summary>
    /// The option a refit of the piece drawn at <paramref name="drawnPath"/> is saved as, and the option it is cut from.
    /// <para/>
    /// Cut from what the group selects NOW, where that publishes the very file drawn: a job sees the piece as it was when
    /// it went on, and the first option in the manifest to publish a file is not always the one worn — several of an
    /// author's options can share one legs model. Failing that, from the first option publishing it.
    /// <para/>
    /// Where that option sizes the chest AND the legs — Arabella's "Body Options", each option a top and a bottom — the
    /// refits of both pieces share ONE option, named for both sizes chosen: two options, one per piece, would each switch
    /// the other off, as single-choice options do. Only in a single-choice group, only with both sizes CHOSEN (a legs refit
    /// refuses without one, so a name built on a fallback legs size would carry the author's legs for good), and never
    /// over a size made by hand of that name. Otherwise unpaired, with no option: the caller names the refit as it does
    /// for one piece alone.
    /// </summary>
    /// <param name="single">The group is single-choice.</param>
    /// <param name="selected">What the collection ticks in the group now; null for nothing.</param>
    /// <param name="drawnPath">The game path the piece is drawn at — not the path a racial bake saves it at.</param>
    /// <param name="drawnRel">The file drawn there, in the mod.</param>
    /// <param name="chosen">Whether the player chose a size for a slot.</param>
    /// <param name="targetFor">The size a slot is refitted onto.</param>
    internal static PairPlan PlanOption(IReadOnlyList<PenumbraModMeta.Redirect> redirects, BodyRetargetWriter.Record? record,
                                        string group, bool single, IReadOnlyCollection<string>? selected,
                                        string drawnPath, string drawnRel, string bodyName, Func<string, bool> chosen,
                                        Func<string, BodyOption?> targetFor)
        => PlanOption(redirects, record, group, single, selected, drawnPath, drawnRel, _ => bodyName, chosen, targetFor);

    /// <inheritdoc cref="PlanOption(IReadOnlyList{PenumbraModMeta.Redirect}, BodyRetargetWriter.Record?, string, bool, IReadOnlyCollection{string}?, string, string, string, Func{string, bool}, Func{string, BodyOption?})"/>
    /// <param name="bodyNameOf">The name of the body a slot is refitted onto: the merged option names each.</param>
    internal static PairPlan PlanOption(IReadOnlyList<PenumbraModMeta.Redirect> redirects, BodyRetargetWriter.Record? record,
                                        string group, bool single, IReadOnlyCollection<string>? selected,
                                        string drawnPath, string drawnRel, Func<string, string> bodyNameOf,
                                        Func<string, bool> chosen, Func<string, BodyOption?> targetFor)
    {
        var none = new Dictionary<string, string>(StringComparer.Ordinal);
        string want = Normal(drawnRel);
        string? cutFrom = (selected ?? []).FirstOrDefault(o => redirects.Any(
                              d => string.Equals(d.Source, group + " / " + o, StringComparison.OrdinalIgnoreCase)
                                   && string.Equals(d.GamePath, drawnPath, StringComparison.OrdinalIgnoreCase)
                                   && Normal(d.File) == want))
                          ?? BodyRetargetWriter.OptionOfFile(redirects, drawnRel, group);
        if (!single) return new PairPlan(null, cutFrom, false, none, null);

        var pair = BodySlotsOf(redirects, group, cutFrom, BodySizeCatalog.RaceOf(drawnPath));
        if (!pair.ContainsKey("_top") || !pair.ContainsKey("_dwn") || !chosen("_top") || !chosen("_dwn")
            || targetFor("_top") is not { } chest || targetFor("_dwn") is not { } legs)
            return new PairPlan(null, cutFrom, false, none, null);

        string merged = OptionName([(bodyNameOf("_top"), chest.Label), (bodyNameOf("_dwn"), legs.Label)]);
        bool handMade = record?.Options.Any(e => !e.Auto
                                                 && string.Equals(record.GroupOf(e), group, StringComparison.OrdinalIgnoreCase)
                                                 && string.Equals(e.Name, merged, StringComparison.OrdinalIgnoreCase)) ?? false;
        if (handMade)
            return new PairPlan(null, cutFrom, false, none, $"\"{merged}\" is held by a size made by hand");
        return new PairPlan(merged, cutFrom, true, pair, null);
    }

    /// <summary>
    /// Whether a piece of the pair other than the one at <paramref name="ownPath"/> is drawn now. Only then must an author
    /// size fit both: with the legs not worn, switching to the author's exact chest switches nothing worn off, and keeps
    /// the author's own model — the legs' refit, when they go on, is cut from that option, its chest and all.
    /// </summary>
    internal static bool OtherPieceWorn(IReadOnlyDictionary<string, string> pairPaths, string ownPath,
                                        IReadOnlySet<string>? drawn)
        => drawn != null && pairPaths.Values.Any(p => !string.Equals(p, ownPath, StringComparison.OrdinalIgnoreCase)
                                                      && drawn.Contains(p));

    /// <summary>
    /// The options of <paramref name="group"/> that publish <paramref name="file"/> at <paramref name="gamePath"/>, in the
    /// author's order, less <paramref name="exclude"/> — every option a size found by its file is, since an author's
    /// options can share one model.
    /// </summary>
    internal static List<string> OptionsWithFile(IEnumerable<PenumbraModMeta.Redirect> redirects, string group,
                                                 string gamePath, string file, IReadOnlySet<string> exclude)
    {
        string prefix = group + " / ", want = Normal(file);
        return redirects.Where(d => d.Source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                                    && string.Equals(d.GamePath, gamePath, StringComparison.OrdinalIgnoreCase)
                                    && Normal(d.File) == want)
                        .Select(d => d.Source[prefix.Length..])
                        .Where(o => !exclude.Contains(o))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
    }

    /// <summary>
    /// The author's sizes of the piece at <paramref name="gamePath"/> in <paramref name="group"/>: each option publishing
    /// it, with its file, less <paramref name="exclude"/> — refits Proteus saved there, which are copies of ours.
    /// </summary>
    internal static List<(string Option, string File)> SizesOf(IEnumerable<PenumbraModMeta.Redirect> redirects, string group,
                                                               string gamePath, IReadOnlySet<string> exclude)
    {
        string prefix = group + " / ";
        return redirects.Where(d => string.Equals(d.GamePath, gamePath, StringComparison.OrdinalIgnoreCase)
                                    && d.Source.StartsWith(prefix, StringComparison.Ordinal))
                        .Select(d => (Option: d.Source[prefix.Length..], d.File))
                        .Where(s => !exclude.Contains(s.Option))
                        .ToList();
    }

    /// <summary>
    /// Whether switching <paramref name="sizeGroup"/> to an author's size must fit every piece of a pair: the option the
    /// refit is cut from sizes the chest and the legs together, the other piece is worn, and it is that very group.
    /// </summary>
    internal static bool PairMustFitAll(PairPlan? plan, bool otherWorn, string? planGroup, string sizeGroup)
        => plan is { Paired: true } && otherWorn && string.Equals(planGroup, sizeGroup, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The author's option that is the size chosen for every piece of a pair at once, or null when none is: this piece's
    /// size (<paramref name="ownAuthored"/>, found by its file) and, for each other piece of
    /// <paramref name="pairPaths"/>, what <paramref name="authoredOf"/> finds among that piece's sizes — each widened to
    /// every option sharing the file found, and the first common to all taken (<see cref="AuthorOptionForPair"/>).
    /// </summary>
    /// <param name="authoredOf">The author's option among a piece's sizes that is the size chosen for it, given its slot,
    /// its game path and its sizes; null for none.</param>
    /// <param name="worn">Whether a piece, by game path, is worn: one that is not has no size to switch off, and need not
    /// fit — a glove shipped with the pair, worn under the top alone, is not held to the legs.</param>
    internal static string? AuthorOptionForPieces(IReadOnlyList<PenumbraModMeta.Redirect> redirects, string sizeGroup,
                                                  string ownPath, string ownAuthored,
                                                  IReadOnlyDictionary<string, string> pairPaths,
                                                  Func<string, string, IReadOnlyList<(string Option, string File)>, string?> authoredOf,
                                                  IReadOnlySet<string> exclude, Func<string, bool> worn)
    {
        IReadOnlyList<string>? Fitting(string path, IReadOnlyList<(string Option, string File)> sizes, string? authored)
            => sizes.FirstOrDefault(s => string.Equals(s.Option, authored, StringComparison.OrdinalIgnoreCase)) is
                   { File: { } file }
                ? OptionsWithFile(redirects, sizeGroup, path, file, exclude)
                : null;

        var fitting = new List<IReadOnlyList<string>?> { Fitting(ownPath, SizesOf(redirects, sizeGroup, ownPath, exclude), ownAuthored) };
        foreach (var (slot, path) in pairPaths)
        {
            if (string.Equals(path, ownPath, StringComparison.OrdinalIgnoreCase) || !worn(path)) continue;
            var sizes = SizesOf(redirects, sizeGroup, path, exclude);
            fitting.Add(Fitting(path, sizes, authoredOf(slot, path, sizes)));
        }
        return AuthorOptionForPair(fitting);
    }

    /// <summary>
    /// The author's option that is the size chosen for EVERY piece of a pair at once — the first, in the author's order,
    /// that each piece's list of fitting options (<see cref="OptionsWithFile"/>) holds — or null when none is. Switching
    /// the group to an option that fits only one piece would switch the other piece's size off.
    /// </summary>
    /// <param name="fitting">Per piece, the options carrying its chosen size; null for a piece no option carries.</param>
    internal static string? AuthorOptionForPair(IReadOnlyList<IReadOnlyList<string>?> fitting)
    {
        if (fitting.Count == 0 || fitting.Any(f => f == null)) return null;
        return fitting[0]!.FirstOrDefault(o => fitting.Skip(1).All(f => f!.Contains(o, StringComparer.OrdinalIgnoreCase)));
    }

    /// <summary>What the record says a refit was made from: the sizes, behind the body mod's name when it was another.</summary>
    internal static string LabelFrom(string? sourceBodyName, IEnumerable<string> sourceLabels)
    {
        string sizes = string.Join(" + ", sourceLabels);
        return sourceBodyName != null ? sourceBodyName + " — " + sizes : sizes;
    }

    /// <summary>The races a body mod has bodies of, as <c>"0201"</c> codes.</summary>
    internal static HashSet<string> RacesOf(BodySizeCatalog? catalog)
        => (catalog?.Options ?? []).Select(o => BodySizeCatalog.RaceOf(o.GamePath))
                                   .OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The race to bake a garment drawn at <paramref name="gamePath"/> into before it is refitted for a wearer of
    /// <paramref name="wearerRace"/> — or 0 to refit it as drawn. See <see cref="RacialModelBake.Target"/>.
    /// <para/>
    /// Never over a model the mod already has for that race: an author who ships both a man's and a woman's model made
    /// the woman's on purpose, and a bake of the man's saved at her path would take its place in the option. A size this
    /// tool saved there is not the author's, or the first save would switch the bake off for the next.
    /// </summary>
    /// <param name="redirects">The garment mod's redirects; empty for the game's own gear, which has no author.</param>
    /// <param name="ownRecord">The garment mod's refit record, which says which of those redirects are refits.</param>
    internal static ushort BakeTarget(string gamePath, ushort wearerRace, Func<ushort, bool> hasBodies,
                                      IEnumerable<PenumbraModMeta.Redirect> redirects,
                                      BodyRetargetWriter.Record? ownRecord)
    {
        ushort drawn = ModelSkinReader.RaceOf(gamePath);
        ushort target = RacialModelBake.Target(drawn, wearerRace, hasBodies);
        if (target != 0 && BodyRetargetWriter.AuthorProvides(redirects, ownRecord,
                                                             RacialModelBake.WithRace(gamePath, target)))
            return 0;
        return target;
    }

    /// <summary>
    /// Which way a garment drawn at <paramref name="gamePath"/> goes before it is refitted for a wearer of
    /// <paramref name="wearerRace"/>: baked up into the wearer's race (<see cref="BakeTarget"/>) — or, when it is her
    /// race's own model and there are no bodies of that race to refit between, bent down into the shared shape the
    /// bodies are made for (<see cref="RacialModelBake.SharedShape"/>).
    /// </summary>
    /// <param name="targetHas">Whether the refit-onto body mod has bodies of exactly this race.</param>
    /// <param name="bothHave">Whether the bodies on BOTH sides — the one the garment was made on as well — are of this
    /// race: down is decided by both, since a garment refitted from the game's body needs the game's body of that race.</param>
    internal static RacialModelBake.Route Route(string gamePath, ushort wearerRace, Func<ushort, bool> targetHas,
                                                Func<ushort, bool> bothHave,
                                                IEnumerable<PenumbraModMeta.Redirect> redirects,
                                                BodyRetargetWriter.Record? ownRecord)
    {
        ushort drawn = ModelSkinReader.RaceOf(gamePath);
        if (BakeTarget(gamePath, wearerRace, targetHas, redirects, ownRecord) is var up and not 0)
            return new RacialModelBake.Route(drawn, up, Down: false);
        // Only her race's own model: one of another race the game would not draw on her, so is none of this refit's.
        if (drawn == 0 || drawn / 100 != wearerRace / 100) return RacialModelBake.Route.None;
        return RacialModelBake.SharedShape(drawn, bothHave) is var down and not 0
            ? new RacialModelBake.Route(drawn, down, Down: true)
            : RacialModelBake.Route.None;
    }

    /// <summary>
    /// A refit of a routed garment, made ready to save: up, its kept skin drawn with the body's material
    /// (<see cref="WithBodySkin"/>), and the preview bent back into the drawn race from the model BEFORE that rename —
    /// the preview goes on the drawn race's path, where the garment's own material is the one that loads. A lowered
    /// route (a Highlander model made a Midlander's) is finished the same way: saved in the race below, previewed bent
    /// back up. Down, bent forward into the drawn race, which is both what is saved and what is previewed.
    /// </summary>
    /// <returns>The plan to save; the preview to push on the drawn path, null for the plan's own model; and why, when
    /// the plan is null, it could not be bent back. A down refit never comes back in the shared shape: saved at the
    /// racial path, the game would draw it there unbent.</returns>
    internal static (BodyRetarget.Planned? Saved, byte[]? Preview, string Refusal) Finish(
        BodyRetarget.Planned plan, RacialModelBake.Route route, RacialModelBake.Wearer? who, string targetPath,
        IPluginLog log)
        => Finish(plan, route, who, [targetPath], log);

    /// <inheritdoc cref="Finish(BodyRetarget.Planned, RacialModelBake.Route, RacialModelBake.Wearer?, string, IPluginLog)"/>
    /// <param name="targetPaths">Every body the refit went onto, the lead's first (see <see cref="WithBodySkin(BodyRetarget.Planned, IReadOnlyList{string}, IPluginLog)"/>).</param>
    internal static (BodyRetarget.Planned? Saved, byte[]? Preview, string Refusal) Finish(
        BodyRetarget.Planned plan, RacialModelBake.Route route, RacialModelBake.Wearer? who,
        IReadOnlyList<string> targetPaths, IPluginLog log)
    {
        if (!route.Any) return (plan, null, "");
        if (route.Down)
        {
            string why = Strings.Parts.RetargetBakeNoWearer;
            var back = who != null ? route.Back(plan.Model, who, out why) : null;
            if (back == null)
                return (null, null, string.Format(Strings.Parts.RetargetBendBackFmt,
                                                  ModelRace.Describe($"{route.Drawn:D4}"), why));
            SayDuplicateBones(back, log);
            return (plan with { Model = back }, null, "");
        }
        // Without the character to bend it back by, the preview is pushed unbent; the save itself needs no wearer.
        var preview = who != null ? route.Back(plan.Model, who, out _) : null;
        var saved = WithBodySkin(plan, targetPaths, log);
        // Never saved naming a skin material the new body does not use: the game renames a skin material after the
        // wearer's race, and one no mod ships for it is a null material the renderer reads through — a male Viera crashed
        // drawing women's legs that still named Bibo+'s _bibo (mt_c1701b0001_bibo.mtrl, 2026-10-28). WithBodySkin renames
        // every one it can; what is left is a body whose own skin it could not read.
        if (ForeignSkin(saved.Model, targetPaths) is { Count: > 0 } foreign)
        {
            log.Warning("[Proteus] retarget: refused to save — the model still names skin {0}, which the new body does "
                      + "not use", string.Join(", ", foreign));
            return (null, null, string.Format(Strings.Parts.RetargetForeignSkinFmt, string.Join(", ", foreign)));
        }
        SayDuplicateBones(saved.Model, log);
        return (saved, preview, "");
    }

    /// <summary>The skin materials <paramref name="model"/> names that none of <paramref name="targetPaths"/>' bodies use.</summary>
    internal static List<string> ForeignSkin(byte[] model, IReadOnlyList<string> targetPaths)
    {
        var bodies = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in targetPaths.Distinct(StringComparer.OrdinalIgnoreCase))
            bodies.UnionWith(SecondSkinWriter.Parse(File.ReadAllBytes(path)).MatNames.Where(SecondSkinWriter.IsBodySkinMaterial));
        return SecondSkinWriter.Parse(model).MatNames
                               .Where(m => SecondSkinWriter.IsBodySkinMaterial(m) && !bodies.Contains(m))
                               .Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// A model saved with two bones of one name — a bone moved onto one the race has (<see cref="SkeletonRemap"/>), kept
    /// as two entries where nothing rebuilt the model — said in the log: the game follows both with that bone.
    /// </summary>
    private static void SayDuplicateBones(byte[] model, IPluginLog log)
    {
        if (SkeletonRemap.DuplicateBones(model) is { Count: > 0 } twice)
            log.Information("[Proteus] retarget: saved with duplicate bone names {0}", string.Join(", ", twice));
    }

    /// <summary>
    /// A refit of a BAKED garment, with the skin the refit kept of the garment's own drawn with the body's material.
    /// A bake names its skin after the new race, where the old race's material may not exist; without this the model
    /// is not drawn.
    /// </summary>
    internal static BodyRetarget.Planned WithBodySkin(BodyRetarget.Planned plan, string targetPath, IPluginLog log)
        => WithBodySkin(plan, [targetPath], log);

    /// <inheritdoc cref="WithBodySkin(BodyRetarget.Planned, string, IPluginLog)"/>
    /// <param name="targetPaths">Every body the refit went onto, the lead's first: the skin of any of them is the body's,
    /// and only the garment's own is drawn with the lead's.</param>
    internal static BodyRetarget.Planned WithBodySkin(BodyRetarget.Planned plan, IReadOnlyList<string> targetPaths,
                                                      IPluginLog log)
    {
        var model = WithBodySkin(plan.Model, targetPaths, log);
        return ReferenceEquals(model, plan.Model) ? plan : plan with { Model = model };
    }

    /// <inheritdoc cref="WithBodySkin(BodyRetarget.Planned, IReadOnlyList{string}, IPluginLog)"/>
    /// <returns>The model, or the very same array when there was nothing to rename.</returns>
    internal static byte[] WithBodySkin(byte[] model, IReadOnlyList<string> targetPaths, IPluginLog log)
    {
        var drawn = RacialModelBake.SkinLikeBody(model, targetPaths.Select(File.ReadAllBytes).ToList(), out var renamed);
        if (renamed.Count == 0) return model;
        log.Information("[Proteus] retarget: baked garment's own skin {0} drawn with the body's",
                        string.Join(", ", renamed));
        return drawn;
    }

    /// <summary>
    /// Draw whatever skin a refit LEFT in the garment the way the new body draws its own: in the new body's texture
    /// layout, with the new body's skin material.
    /// <para/>
    /// Replacing the skin swaps a garment's skin meshes for the new body's — but only the meshes lying wholly on the new
    /// body (see <see cref="BodyRetarget.SwapSkin"/>). A mesh partly off it, a posed foot, a sculpted piece, is kept, and
    /// so was its material: a garment made for the game's body or a gen3 one kept naming <c>_a</c> or <c>_b</c> on a
    /// Rue character, whose body is <c>_bibo</c>. That draws a different skin texture from the body's — the wrong skin,
    /// and none of the tattoos Proteus composites into the body's own. Players reported exactly that.
    /// <para/>
    /// The material NAME cannot say which layout the kept skin is in — Araneidae is a Bibo garment naming
    /// <c>_b</c>, which gen3 uses too — so the layout is read off the body the garment was MADE on, whose mesh its
    /// author copied. Where that differs from the new body's, the kept skin's texture coordinates are converted first;
    /// where they cannot be, it is left exactly as it was, since a renamed material over unconverted coordinates draws
    /// the wrong part of the sheet. Converted skin is then split at the new layout's seams and lit along it
    /// (<see cref="ModelSkinSeamWriter"/>), so the model can come back with more vertices than it had. A material only a skin by the shape of its name is touched: an author's own skin
    /// material (a tattoo baked into it) is not a body-skin name, and stands.
    /// </summary>
    /// <param name="sourcePath">The body the garment was made on (its own slot's).</param>
    /// <param name="targetPath">The body it was refitted onto.</param>
    /// <param name="male">The bodies are a man's, whose layouts are named apart (see <c>BodyCorrespondence.LayoutOf</c>).</param>
    /// <param name="targetMale">The new body's sex when it is not the garment's (a refit for the other sex); null reads
    /// both as <paramref name="male"/>.</param>
    internal static BodyRetarget.Planned MatchSkinToBody(BodyRetarget.Planned plan, string sourcePath, string targetPath,
                                                         UVRemapService? uvRemap, bool male, IPluginLog log,
                                                         bool? targetMale = null)
        => MatchSkinToBody(plan, sourcePath, [targetPath], uvRemap, male, log, targetMale);

    /// <inheritdoc cref="MatchSkinToBody(BodyRetarget.Planned, string, string, UVRemapService?, bool, IPluginLog)"/>
    /// <param name="targetPaths">Every body the refit went onto, the lead's first — a chest on one body mod and the legs
    /// on another. Skin of any of them is the body's own and stays as it is; only the garment's own leftover skin is
    /// drawn the way the lead draws its skin.</param>
    internal static BodyRetarget.Planned MatchSkinToBody(BodyRetarget.Planned plan, string sourcePath,
                                                         IReadOnlyList<string> targetPaths, UVRemapService? uvRemap,
                                                         bool male, IPluginLog log, bool? targetMale = null)
    {
        var model = MatchSkinToBody(plan.Model, sourcePath, targetPaths, uvRemap, male, log, targetMale);
        return ReferenceEquals(model, plan.Model) ? plan : plan with { Model = model };
    }

    /// <inheritdoc cref="MatchSkinToBody(BodyRetarget.Planned, string, string, UVRemapService?, bool, IPluginLog)"/>
    /// <returns>The model with its kept skin redrawn, or the very same array when there was nothing to do.</returns>
    internal static byte[] MatchSkinToBody(byte[] model, string sourcePath, string targetPath, UVRemapService? uvRemap,
                                           bool male, IPluginLog log, bool? targetMale = null)
        => MatchSkinToBody(model, sourcePath, [targetPath], uvRemap, male, log, targetMale);

    /// <inheritdoc cref="MatchSkinToBody(BodyRetarget.Planned, string, IReadOnlyList{string}, UVRemapService?, bool, IPluginLog)"/>
    internal static byte[] MatchSkinToBody(byte[] model, string sourcePath, IReadOnlyList<string> targetPaths,
                                           UVRemapService? uvRemap, bool male, IPluginLog log, bool? targetMale = null)
    {
        var plan = model;
        try
        {
            var target = File.ReadAllBytes(targetPaths[0]);
            var bodySkins = SecondSkinWriter.Parse(target).MatNames.Where(SecondSkinWriter.IsBodySkinMaterial).ToList();
            if (bodySkins.Count == 0) return plan;
            // Every other body's skin is the body's too: the legs swapped in from a second body keep their own.
            var everyBody = new HashSet<string>(bodySkins, StringComparer.Ordinal);
            foreach (string other in targetPaths.Skip(1).Distinct(StringComparer.OrdinalIgnoreCase))
                everyBody.UnionWith(SecondSkinWriter.Parse(File.ReadAllBytes(other)).MatNames
                                                    .Where(SecondSkinWriter.IsBodySkinMaterial));
            var left = SecondSkinWriter.Parse(model).MatNames
                                       .Where(m => SecondSkinWriter.IsBodySkinMaterial(m) && !everyBody.Contains(m))
                                       .ToHashSet(StringComparer.Ordinal);
            if (left.Count == 0) return plan;

            string? from = ModelPartReader.Read(File.ReadAllBytes(sourcePath)) is { } source
                ? BodyCorrespondence.LayoutOf(source, male) : null;
            string? to = ModelPartReader.Read(target) is { } body ? BodyCorrespondence.LayoutOf(body, targetMale ?? male) : null;
            if (from == null || to == null)
            {
                log.Information("[Proteus] retarget: left the garment's own skin {0} as it is — the bodies' layouts are "
                              + "unknown", string.Join(", ", left));
                return plan;
            }
            // Only skin a mesh still DRAWS has coordinates to convert. A material the swap left in the table with no mesh
            // under it (the Scion Adventurer's Jacket keeps its "_a" so) is only renamed, so the model loads one skin.
            var drawn = (ModelPartReader.Read(model)?.Parts ?? [])
                        .Where(p => p.Island < 0 && left.Contains(p.Material)).Select(p => p.Material)
                        .ToHashSet(StringComparer.Ordinal);
            if (drawn.Count > 0 && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
            {
                var meshes = new List<FaceUvRewriter.ConvertedMesh>();
                void Say(string m) => log.Information("[Proteus] retarget: {0}", m);
                if (uvRemap?.UvConverter(from, to, unmirror: true) is not { } convert
                    || FaceUvRewriter.RewriteFaceUv0(model, drawn.Contains, convert, out var stats, Say, tiled: true, meshes)
                       is not { } converted)
                {
                    log.Information("[Proteus] retarget: left the garment's own skin {0} as it is — no way to convert {1} "
                                  + "to {2}", string.Join(", ", left), from, to);
                    return plan;
                }
                model = converted;
                log.Information("[Proteus] retarget: the garment's own skin converted {0} → {1} ({2} vertices)", from, to,
                                stats.VerticesWritten);
                // Each vertex went to its own place on the new sheet: a triangle across one of its seams is smeared over the
                // sheet, and the lighting still follows the old one. (Into a mirrored layout half the skin is not converted
                // at all, so there is no new layout to follow.)
                if (!BodyRetarget.Tuned.NoSkinSeams && UVRemapService.DoubledSpaceOf(to) == null
                    && uvRemap.UvConverter(from, to, unmirror: true, remember: false) is { } walk)
                {
                    var took = System.Diagnostics.Stopwatch.StartNew();
                    model = ModelSkinSeamWriter.Finish(model, meshes, walk, UVRemapService.DoubledSpaceOf(from) != null, Say,
                                                       out var seams);
                    log.Information("[Proteus] retarget: {0} triangles across the new layout's seams, {1} vertices added, {2} "
                                  + "triangles left smeared; {3} vertices relit, {4} of them from their neighbours ({5} ms)",
                                    seams.Split, seams.Added, seams.Left, seams.Relit, seams.Filled, took.ElapsedMilliseconds);
                }
            }
            foreach (string name in left) model = ModelAttributeWriter.RenameMaterial(model, name, bodySkins[0]);
            log.Information("[Proteus] retarget: the garment's own skin {0} now drawn with the body's {1}",
                            string.Join(", ", left), bodySkins[0]);
            return model;
        }
        catch (Exception ex)
        {
            // A cosmetic step on a refit that is otherwise done: failing it leaves the skin as it was, not the refit lost.
            log.Warning(ex, "[Proteus] retarget: could not redraw the garment's own skin like the body's");
            return plan;
        }
    }

    /// <summary>
    /// The option of <paramref name="slot"/> whose file the collection resolves the body model to — which size the
    /// character is wearing there.
    /// <para/>
    /// Matched by FILE, not by name: Neolithe has eight options all called "SFW M" and only the file each one points at
    /// tells them apart. It also answers the question actually being asked — which body is being drawn — rather than
    /// which options happen to be ticked in some group.
    /// </summary>
    /// <param name="resolve">Resolves a game path through the player's collection (Penumbra IPC, so whatever thread
    /// the caller is allowed to ask from).</param>
    /// <param name="selected">The body mod's ticked options, when known: of a chest model's chests
    /// (<see cref="BodySizeCatalog.IsShape"/>) the one ticked is worn, else the default one.</param>
    /// <remarks>A body's physics variant of a chest model (NIRÆ's "Squish", #59, see <see cref="BodySizeCatalog.Variants"/>)
    /// is read as its build's model: wearing it is wearing the build's chest.</remarks>
    internal static BodyOption? WornOption(BodySizeCatalog catalog, string slot, string? race,
                                           Func<string, string?> resolve,
                                           IReadOnlyDictionary<string, List<string>>? selected = null)
    {
        var options = catalog.For(slot, race);
        foreach (string gamePath in options.Select(o => o.GamePath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (resolve(gamePath) is not { } resolved) continue;
            string full = Path.GetFullPath(resolved);
            var worn = options.Where(o => string.Equals(o.GamePath, gamePath, StringComparison.OrdinalIgnoreCase)
                                          && string.Equals(Path.GetFullPath(catalog.PathOf(o)), full, StringComparison.OrdinalIgnoreCase))
                              .ToList();
            if (worn.Count > 0) return BodySizeCatalog.PickShape(worn, selected);

            // A physics variant of a build's chest (NIRÆ's "Squish", #59) is not a size: wearing it is wearing the build.
            if (catalog.Variants.FirstOrDefault(v => string.Equals(v.GamePath, gamePath, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Path.GetFullPath(BodySizeCatalog.ResolveCaseInsensitive(catalog.ModRoot, v.Rel)), full,
                                     StringComparison.OrdinalIgnoreCase)) is { } variant)
            {
                var build = options.Where(o => string.Equals(o.GamePath, gamePath, StringComparison.OrdinalIgnoreCase)
                                               && Normal(BodySizeCatalog.FileOf(o.Rel)) == Normal(variant.BuildRel))
                                   .ToList();
                if (build.Count > 0) return BodySizeCatalog.PickShape(build, selected);
            }
        }
        return null;
    }

    /// <summary>
    /// The body mod — and which of its sizes — a garment was made on, out of every mod in <paramref name="mods"/>.
    /// <para/>
    /// In three steps, cheapest first, because ranking every size of every body mod froze the game (see
    /// <see cref="AutoRefitDecisions.Family"/>): a few sizes of each mod place the garment in a body family; every size of
    /// the family's mods picks the one mod (<see cref="AutoRefitDecisions.Choose"/>); and only that mod's sizes are
    /// ranked, exactly as the Studio's Body size tool ranks them. Worker thread: it reads models.
    /// <para/>
    /// Between the first two steps, when a mod read whole (a one-size copy of a pack's size) clearly out-shares the packs'
    /// samples, the related packs are read whole too (<see cref="AutoRefitDecisions.ReadWhole"/>, #143), so a pack's own
    /// size is never lost to its copy.
    /// </summary>
    /// <param name="mods">Every body to consider, the preferred one first; order breaks the last ties.</param>
    /// <param name="preferredDir">The body mod refitted onto.</param>
    /// <param name="enabled">Whether a body mod is switched on in the collection.</param>
    /// <param name="note">Where to say what was decided, for the log.</param>
    internal static AutoRefitDecisions.Pick? DetectSource(ModelParts garment, IReadOnlySet<string> bones, string slot,
                                                          string race, IReadOnlyList<(string Dir, BodySizeCatalog Catalog)> mods,
                                                          string preferredDir, Func<string, bool> enabled,
                                                          Action<string>? note = null)
        => Detect(garment, bones, slot, race, mods, preferredDir, enabled, note, byNearness: true, onNearness: null);

    /// <summary>
    /// What <see cref="DetectSource"/> reads a garment as, beside what the exact reading alone would have — the
    /// comparison that shows which garments the nearness reading changes. The exact reading is run a second time only
    /// for a garment that went to nearness; for any other the two are one reading.
    /// </summary>
    internal static (AutoRefitDecisions.Pick? Exact, AutoRefitDecisions.Pick? Now) CompareReadings(
        ModelParts garment, IReadOnlySet<string> bones, string slot, string race,
        IReadOnlyList<(string Dir, BodySizeCatalog Catalog)> mods, string preferredDir, Func<string, bool> enabled,
        Action<string>? note = null)
    {
        bool near = false;
        var now = Detect(garment, bones, slot, race, mods, preferredDir, enabled, note, byNearness: true,
                         onNearness: () => near = true);
        var exact = near ? Detect(garment, bones, slot, race, mods, preferredDir, enabled, null, byNearness: false, null)
                         : now;
        return (exact, now);
    }

    /// <summary>Tests only (the made-on-reading A/B diagnostic): what step 2 chose among — every family mod's share at full
    /// precision, the chosen mod, the rule that decided and the mods read whole — on this async flow. Never set by the
    /// plugin; the log carries the same for people.</summary>
    internal static readonly AsyncLocal<Action<IReadOnlyList<AutoRefitDecisions.ModShare>, string?, string, IReadOnlySet<string>>?> ChoiceSeen = new();

    /// <param name="byNearness">Read a garment no body matches exactly by nearness (<see cref="DetectByNearness"/>).
    /// Off only to measure what the exact reading alone would have said.</param>
    /// <param name="onNearness">Called when the garment is read by nearness.</param>
    private static AutoRefitDecisions.Pick? Detect(ModelParts garment, IReadOnlySet<string> bones, string slot,
                                                   string race, IReadOnlyList<(string Dir, BodySizeCatalog Catalog)> mods,
                                                   string preferredDir, Func<string, bool> enabled, Action<string>? note,
                                                   bool byNearness, Action? onNearness)
    {
        // A body that switches its shapes by option (NIRÆ) is never a source: read as every shape at once, one of them
        // lies near almost any garment's skin, and garments made on other bodies were taken for it.
        var switching = mods.Where(m => BodyAtrSwitches.SwitchesShapes(m.Catalog.ModRoot)).Select(m => m.Dir).ToList();
        if (switching.Count > 0)
        {
            note?.Invoke($"left out as sources, switching their shapes by option: {string.Join(", ", switching)}");
            mods = mods.Where(m => !switching.Contains(m.Dir)).ToList();
        }
        using var reading = BodySizeMatch.BeginReading();
        var skinPoints = BodySizeMatch.SkinPoints(garment);
        var probes = BodySizeMatch.ProbeKeys(skinPoints);
        if (probes.Length == 0)
        {
            var any = mods.Select(m => m.Catalog.For(slot, race).FirstOrDefault()).FirstOrDefault(o => o != null);
            return any == null ? null
                : new AutoRefitDecisions.Pick(preferredDir, any, BodySizeMatch.Confidence.NoBodyMesh, false);
        }

        var catalogs = mods.ToDictionary(o => o.Dir, o => o.Catalog, StringComparer.OrdinalIgnoreCase);
        AutoRefitDecisions.ModShare ShareOf(string dir, float share)
            => new(dir, share, string.Equals(dir, preferredDir, StringComparison.OrdinalIgnoreCase), enabled(dir),
                   catalogs[dir].For(slot, race).Count);

        // 1. A few sizes of every mod: which family. Each mod's samples also say what its skin IS, so a fork shipping
        //    the same bodies under other file names is recognised before its every size is read a second time.
        var sampled = new List<AutoRefitDecisions.ModShare>();
        var geometry = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (dir, catalog) in mods)
        {
            var options = catalog.For(slot, race);
            if (options.Count == 0) continue;
            var contents = new List<string?>();
            float share = 0f;
            foreach (var option in AutoRefitDecisions.SamplesOf(options))
            {
                share = Math.Max(share, BodySizeMatch.Shared(probes, catalog.PathOf(option), out string? content));
                contents.Add(content);
            }
            sampled.Add(ShareOf(dir, share));
            if (contents.All(c => c != null)) geometry[dir] = options.Count + "|" + string.Join("|", contents);
        }
        // 1b. A mod read whole that clearly out-shares a body pack's samples may be a copy of one of the pack's sizes
        //     (#143): read those packs whole, one member per fork, so the pack's own size is in the running.
        var wholeRead = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The shares before any whole read: the reading earlier builds made, kept for the guard below.
        var before = sampled.ToList();
        // In Prefer's own order (preferred, switched on, larger pack, first given): once a size shares 100% nothing can
        // share more, and anything still unread would lose a tie to it, so the rest are not read (measured: Slay Ride read
        // Neolithe YAS's 114 sizes to 99.5% before Neolithe's own hit 100% at its 9th).
        bool fullMatch = false;
        var leader = sampled.Where(m => m.Sizes <= AutoRefitDecisions.Samples
                                        && !string.Equals(m.Dir, VanillaBodyCatalog.Key, StringComparison.OrdinalIgnoreCase))
                            .OrderByDescending(m => m.Share).FirstOrDefault();
        string? fullDir = null;
        if (!BodyRetarget.Tuned.NoWholeRead)
            foreach (var read in AutoRefitDecisions.ReadWhole(sampled, geometry))
            {
                if (fullMatch)
                {
                    // Unread: keeps its sampled share and is sampled in step 2 as before.
                    note?.Invoke($"read whole: {read.Dir} not read: {fullDir} already shares 100%");
                    continue;
                }
                var options = catalogs[read.Dir].For(slot, race);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                float share = 0f;
                int count = 0;
                foreach (var option in options)
                {
                    count++;
                    share = Math.Max(share, BodySizeMatch.Shared(probes, catalogs[read.Dir].PathOf(option), out _));
                    if (share >= 1f) break;
                }
                var dirs = new[] { read.Dir }.Concat(read.Forks).ToList();
                for (int i = 0; i < sampled.Count; i++)
                    if (dirs.Contains(sampled[i].Dir, StringComparer.OrdinalIgnoreCase))
                        sampled[i] = sampled[i] with { Share = share };
                wholeRead.UnionWith(dirs);
                fullMatch = share >= 1f;
                if (fullMatch) fullDir = read.Dir;
                note?.Invoke($"read whole, as {leader.Dir} ({leader.Share:P1}) read whole shares more than their samples: {read.Dir} {share:P1} "
                             + $"({count} of {options.Count} sizes read in {clock.ElapsedMilliseconds} ms)"
                             + string.Concat(read.Forks.Select(f => $", {f} {share:P1} (copied)")));
            }

        // 2. More sizes of the family's mods, one of each fork: which mod. A mod whose every size was sampled already has
        //    its answer. Inputs only through its parameters: the guard runs it again on the shares before the whole read.
        (List<string> Family, List<AutoRefitDecisions.ModShare> Full, string? Chosen, string DecidedBy) StepTwo(
            IReadOnlyList<AutoRefitDecisions.ModShare> shares, IReadOnlySet<string> readWhole)
        {
            var fam = AutoRefitDecisions.Family(shares);
            if (fam.Count == 0) return (fam, [], null, "share");
            var kept = fam.Select(dir => shares.First(m => m.Dir == dir))
                          .GroupBy(m => geometry.TryGetValue(m.Dir, out var g) ? g : m.Dir, StringComparer.Ordinal)
                          .Select(g => g.OrderByDescending(m => m.Preferred).ThenByDescending(m => m.Enabled).First())
                          .ToList();
            var all = kept.Select(m => m.Sizes <= AutoRefitDecisions.Samples || readWhole.Contains(m.Dir)
                                           ? m
                                           : m with
                                           {
                                               Share = AutoRefitDecisions.SamplesOf(catalogs[m.Dir].For(slot, race),
                                                                                    AutoRefitDecisions.ChoiceSamples)
                                                   .Select(o => BodySizeMatch.Shared(probes, catalogs[m.Dir].PathOf(o), out _))
                                                   .Max(),
                                           })
                          .ToList();
            return (fam, all, AutoRefitDecisions.Choose(all, out string by), by);
        }

        // 3. The chosen mod's sizes, ranked as the Studio ranks them.
        AutoRefitDecisions.Pick? StepThree(string dir, bool doubtedPick)
        {
            var source = catalogs[dir];
            var ranking = BodySizeMatch.Rank(garment, source.For(slot, race), source.PathOf, bones, skinPoints);
            if (ranking.Best is not { } best) return null;
            return new AutoRefitDecisions.Pick(dir, best.Option,
                                               doubtedPick ? AutoRefitDecisions.Sure(ranking.Confidence) : ranking.Confidence,
                                               ranking.FromCloth);
        }

        // A whole read must never turn a reading that can be refitted from into one that can't, where the two tie
        // (AutoRefitDecisions.KeepEarlier): the reading before it — steps 2 and 3 on the shares before the whole read,
        // exactly what earlier builds made — stands then. Outside the tie band the refusal stands.
        AutoRefitDecisions.Pick? Guard(AutoRefitDecisions.Pick? now, string nowDir, List<AutoRefitDecisions.ModShare> nowFull,
                                       float nowBest)
        {
            if (wholeRead.Count == 0 || (now != null && AutoRefitDecisions.Proceed(now.Confidence))) return now;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var (earlierFamily, earlierFull, earlierDir, _) = StepTwo(before, new HashSet<string>());
            if (earlierFamily.Count == 0 || earlierDir == null || string.Equals(earlierDir, nowDir, StringComparison.OrdinalIgnoreCase)
                || AutoRefitDecisions.Weak(earlierFull.Max(m => m.Share)))
                return now;
            int at = nowFull.FindIndex(m => string.Equals(m.Dir, earlierDir, StringComparison.OrdinalIgnoreCase));
            float? inNow = at < 0 ? null : nowFull[at].Share;
            string nowText = now == null ? $"{nowDir} ranks no size" : $"{now.Dir} / {now.Option.Label} ranks {now.Confidence}";
            if (inNow is not { } share || share < nowBest - AutoRefitDecisions.TieMargin - 1e-6f)
            {
                note?.Invoke($"read whole: {nowText}, too unsure to refit from unattended; the reading before the whole read, "
                             + $"{earlierDir}, shares {(inNow is { } s ? s.ToString("P1") : "nothing")} against {nowBest:P1}, "
                             + $"outside the tie margin: not kept (guard {clock.ElapsedMilliseconds} ms)");
                return now;
            }
            var earlier = StepThree(earlierDir, false);
            if (!AutoRefitDecisions.KeepEarlier(now, earlier, inNow, nowBest)) return now;
            note?.Invoke($"read whole: {nowText}, too unsure to refit from unattended; the reading before the whole read "
                         + $"stands: {earlier!.Dir} / {earlier.Option.Label} ({earlier.Confidence}), tied within the margin "
                         + $"({share:P1} vs {nowBest:P1}) (guard {clock.ElapsedMilliseconds} ms)");
            return earlier;
        }

        var (family, full, chosen, decidedBy) = StepTwo(sampled, wholeRead);
        if (family.Count == 0)
        {
            // Matching no installed body at all is not a weak match: a garment made for a body the player lacks lies a few
            // millimetres from some unrelated body, and nearness would take that body for its own.
            note?.Invoke($"the garment's skin matches no installed body (best {sampled.Select(m => m.Share).DefaultIfEmpty(0f).Max():P0})");
            return null;
        }

        // Weak only over every size read, not the first three: a Tight&Firm top shared 22% with three of its body's sizes
        // and 35% with the one it was made on.
        float bestShare = full.Max(m => m.Share);
        ChoiceSeen.Value?.Invoke(full, chosen, decidedBy, wholeRead);
        // Kept after nearness found no body clearly, the exact answer has been doubted: its size must then be at least
        // Likely, as nearness's own would have to be. Kept because nearness had nothing to say, it stands as it was.
        bool doubted = false;
        if (byNearness && AutoRefitDecisions.Weak(bestShare))
        {
            onNearness?.Invoke();
            var (outcome, near) = DetectByNearness(garment, skinPoints, bones, slot, race, mods, catalogs, preferredDir,
                                                   enabled, note, bestShare, family, chosen);
            if (outcome is not (AutoRefitDecisions.NearOutcome.KeepExact or AutoRefitDecisions.NearOutcome.KeepDoubted))
                return near;
            doubted = outcome == AutoRefitDecisions.NearOutcome.KeepDoubted;
        }
        if (chosen == null)
        {
            note?.Invoke($"family {string.Join(", ", full.Select(m => $"{m.Dir} {m.Share:P1}"))}; "
                       + (bestShare < AutoRefitDecisions.MinShared
                              ? $"none shares enough to choose (best {bestShare:P1})"
                              : "no one mod among them"));
            return null;
        }
        note?.Invoke($"family {string.Join(", ", full.Select(m => $"{m.Dir} {m.Share:P1}"))}; made on {chosen}"
                     + (decidedBy == "share" ? "" : $" (tie: {decidedBy})"));

        // A null Best is defensive here: after a whole read the chosen pack had a readable size, so Rank has a body.
        return Guard(StepThree(chosen, doubted), chosen, full, bestShare);
    }

    /// <summary>
    /// Every body <see cref="DetectSource"/> searches, in the order it breaks ties by: the body refitted onto first, every
    /// other installed body mod, and the game's own body last.
    /// </summary>
    /// <param name="vanilla">The game's own body, or null to leave it out (outside the game, where it cannot be read).</param>
    internal static List<(string Dir, BodySizeCatalog Catalog)> SearchOrder(
        string targetDir, BodySizeCatalog target, IEnumerable<(string Dir, BodySizeCatalog Catalog)> bodies,
        BodySizeCatalog? vanilla)
    {
        var order = new List<(string Dir, BodySizeCatalog Catalog)> { (targetDir, target) };
        order.AddRange(bodies.Where(b => !string.Equals(b.Dir, targetDir, StringComparison.OrdinalIgnoreCase)));
        if (vanilla is { IsBody: true }) order.Add((VanillaBodyCatalog.Key, vanilla));
        return order;
    }

    /// <summary>
    /// <see cref="DetectSource"/> for a garment no installed body shares much with exactly — one made on an earlier release
    /// of its body mod (see <see cref="AutoRefitDecisions.WeakShare"/>). The same three steps, read by how close the
    /// garment's skin lies to each body (<see cref="BodySizeMatch.Near"/>) instead of how much of it lies exactly on one.
    /// <para/>
    /// Unattended, a guess is not good enough where the readings disagree: a wrong source body is what pushes a bust 13 mm
    /// through a sweater. Where nearness overrules the exact answer, a ranking of the new body's sizes that is not at least
    /// Likely is returned as Ambiguous, which the watcher does not refit from; where the two agree, the size is read as it
    /// always was. A reading that finds no body clearly refuses, unless the exact answer is not clearly further than the
    /// nearest (<see cref="AutoRefitDecisions.Settle"/>) — then it stands, its size held to Likely.
    /// </summary>
    /// <param name="exactFamily">The exact reading's family: read again here over more sizes, so a mod whose three
    /// sampled sizes missed the garment's is still weighed.</param>
    /// <param name="exactChosen">The exact reading's answer, or null.</param>
    /// <param name="skinPoints">The garment's skin points, as the exact reading took them (BodySizeMatch.SkinPoints).</param>
    /// <returns>What becomes of the garment (<see cref="AutoRefitDecisions.Settle"/>), and the body to refit from when
    /// that is <see cref="AutoRefitDecisions.NearOutcome.Refit"/>.</returns>
    private static (AutoRefitDecisions.NearOutcome Outcome, AutoRefitDecisions.Pick? Pick) DetectByNearness(
        ModelParts garment, List<System.Numerics.Vector3> skinPoints, IReadOnlySet<string> bones, string slot, string race,
        IReadOnlyList<(string Dir, BodySizeCatalog Catalog)> mods, Dictionary<string, BodySizeCatalog> catalogs,
        string preferredDir, Func<string, bool> enabled, Action<string>? note, float bestShare,
        IReadOnlyList<string> exactFamily, string? exactChosen)
    {
        var probes = BodySizeMatch.NearProbePoints(skinPoints);

        // Each body measured once, by the FILE it is: the twelve sizes of step 2 include the three of step 1, and two
        // forks ship the same files under other names.
        var measured = new Dictionary<string, float[]?>(StringComparer.Ordinal);
        var skinOf = new Dictionary<string, string>(StringComparer.Ordinal);   // file → what its skin is
        var readBy = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        void Read(string dir, IEnumerable<BodyOption> options)
        {
            if (!readBy.TryGetValue(dir, out var files)) readBy[dir] = files = new HashSet<string>(StringComparer.Ordinal);
            foreach (var option in options)
            {
                string path = catalogs[dir].PathOf(option);
                // A file measured already under another mod's name is not measured again; one not read at all yet is read
                // and parsed once, for its keys and its distances together.
                if (BodySizeMatch.CachedFile(path) is { } known && measured.ContainsKey(known.File))
                {
                    skinOf[known.File] = known.Body;
                    files.Add(known.File);
                    continue;
                }
                var distances = BodySizeMatch.Near(probes, path, out string? file, out string? skin);
                if (file == null) continue;
                measured.TryAdd(file, distances);
                if (skin != null) skinOf[file] = skin;
                files.Add(file);
            }
        }

        // The points weighed: those some body reaches at all. A neck or hand the chest bodies lack lies beyond the cap
        // from every one of them, and counted, a tenth of the skin there would hold every body's 90th percentile at the
        // cap — the reading would say nothing, and the exact reading's ancestor would be refitted from after all.
        bool[] Reached()
        {
            var reached = new bool[probes.Length];
            foreach (var d in measured.Values)
                if (d != null)
                    for (int i = 0; i < d.Length; i++)
                        reached[i] |= d[i] < BodySizeMatch.NearCap;
            return reached;
        }
        List<AutoRefitDecisions.ModNear> Weigh(bool[] reached)
        {
            var p90 = measured.ToDictionary(kv => kv.Key,
                                            kv => kv.Value is { } d ? BodySizeMatch.NearP90(d, reached) : float.MaxValue,
                                            StringComparer.Ordinal);
            return readBy.Select(kv =>
                         {
                             string? closest = kv.Value.OrderBy(c => p90[c]).ThenBy(c => c, StringComparer.Ordinal)
                                                 .FirstOrDefault();
                             // Bodies compared by what their skin IS, not by file: a fork re-saving one mesh with other
                             // materials is another file of the same body.
                             string Skin(string file) => skinOf.GetValueOrDefault(file, file);
                             return new AutoRefitDecisions.ModNear(
                                 kv.Key, closest == null ? float.MaxValue : p90[closest],
                                 string.Equals(kv.Key, preferredDir, StringComparison.OrdinalIgnoreCase), enabled(kv.Key),
                                 catalogs[kv.Key].For(slot, race).Count, closest == null ? null : Skin(closest));
                         })
                         .ToList();
        }

        // Nearness has nothing to say: the exact answer stands as it was.
        (AutoRefitDecisions.NearOutcome, AutoRefitDecisions.Pick?) NothingToTell(string head, int weighed,
                                                                                 IReadOnlyList<AutoRefitDecisions.ModNear> read)
        {
            string why = AutoRefitDecisions.TooFewReached(weighed, probes.Length)
                ? $"only {weighed} of {probes.Length} points lie near any body"
                : $"the nearest body is {Mm(read.Min(m => m.Distance))} off, on none of them";
            note?.Invoke($"{head}; {why}, too little to tell by; "
                       + (exactChosen != null ? $"the exact reading's {exactChosen} stands" : "and the exact reading has none"));
            return (AutoRefitDecisions.NearOutcome.KeepExact, null);
        }

        // 1. A few sizes of every mod: which family.
        foreach (var (dir, catalog) in mods)
            if (catalog.For(slot, race).Count > 0) Read(dir, AutoRefitDecisions.SamplesOf(catalog.For(slot, race)));
        var firstReached = Reached();
        var sampled = Weigh(firstReached);

        // Nothing to measure already: more sizes will not change that, and reading twelve of every mod — every mod is
        // "near" the best when all are at the cap — is the sweep that once froze the game.
        int firstWeighed = firstReached.Count(r => r);
        if (AutoRefitDecisions.TooFewReached(firstWeighed, probes.Length)
            || AutoRefitDecisions.ChooseNear(sampled, BodySizeMatch.NearCap, out _, out _) == AutoRefitDecisions.NearVerdict.NoReading)
            return NothingToTell($"no body matches exactly (best {bestShare:P1})", firstWeighed, sampled);
        var family = AutoRefitDecisions.NearFamily(sampled)
                                       .Union(exactFamily, StringComparer.OrdinalIgnoreCase)
                                       .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 2. More sizes of the family's mods: which mod. Every other mod is weighed too, at its sampled distance, so a
        //    body nearly as close is never left out of the clarity check for having been sampled badly.
        foreach (string dir in family)
            if (catalogs[dir].For(slot, race).Count > AutoRefitDecisions.Samples)
                Read(dir, AutoRefitDecisions.SamplesOf(catalogs[dir].For(slot, race), AutoRefitDecisions.ChoiceSamples));
        BodySizeMatch.NeedNear(measured.Count);
        var reached = Reached();
        int weighed = reached.Count(r => r);
        var full = Weigh(reached);
        string reading = string.Join(", ", full.Where(m => family.Contains(m.Dir))
                                               .Select(m => $"{m.Dir} {Mm(m.Distance)}"));
        var verdict = AutoRefitDecisions.ChooseNear(full, BodySizeMatch.NearCap, out string? chosen, out var closestBody);
        float? exactDistance = exactChosen == null ? null
            : full.Where(m => string.Equals(m.Dir, exactChosen, StringComparison.OrdinalIgnoreCase))
                  .Select(m => (float?)m.Distance).FirstOrDefault();
        var outcome = AutoRefitDecisions.Settle(verdict, weighed, probes.Length, closestBody, exactChosen,
                                                full.Count > 0 ? full.Min(m => m.Distance) : float.MaxValue, exactDistance);
        string head = $"no body matches exactly (best {bestShare:P1}); nearest {reading}";
        if (outcome == AutoRefitDecisions.NearOutcome.KeepExact) return NothingToTell(head, weighed, full);
        if (outcome == AutoRefitDecisions.NearOutcome.KeepDoubted)
        {
            note?.Invoke($"{head}; no body clearly, and the exact reading's {exactChosen} is not clearly further than the "
                       + "nearest, so it stands if its size is sure");
            return (outcome, null);
        }
        if (outcome == AutoRefitDecisions.NearOutcome.Refuse || chosen == null)
        {
            note?.Invoke(head + (verdict == AutoRefitDecisions.NearVerdict.NoneClose
                                     ? "; none close enough to refit from"
                                     : "; two bodies about as close, so neither is sure"));
            return (AutoRefitDecisions.NearOutcome.Refuse, null);
        }
        note?.Invoke($"{head}; made on {chosen}");

        // 3. The chosen mod's sizes, ranked as the Studio ranks them.
        var source = catalogs[chosen];
        var ranking = BodySizeMatch.Rank(garment, source.For(slot, race), source.PathOf, bones, skinPoints);
        // Where nearness overrules the exact reading, its answer must be sure of its size; where the two agree on the body —
        // whichever of its forks each picked — the size is read as it always was.
        string? BodyOf(string? dir) => full.FirstOrDefault(m => string.Equals(m.Dir, dir, StringComparison.OrdinalIgnoreCase)).Body;
        bool overruled = !string.Equals(chosen, exactChosen, StringComparison.OrdinalIgnoreCase)
                         && (BodyOf(chosen) is not { } chosenBody || chosenBody != BodyOf(exactChosen));
        return ranking.Best is { } best
            ? (outcome, new AutoRefitDecisions.Pick(chosen, best.Option,
                                                    overruled ? AutoRefitDecisions.Sure(ranking.Confidence) : ranking.Confidence,
                                                    ranking.FromCloth))
            : (AutoRefitDecisions.NearOutcome.Refuse, null);
    }

    /// <summary>A nearness distance for the log: millimetres, or "unreadable" for a body none of whose files could be read.</summary>
    private static string Mm(float metres) => metres >= 1f ? "unreadable" : $"{metres * 1000f:0.0} mm";

    /// <summary>
    /// The automatic refit of a chest or legs piece, its skin as <see cref="AutoRefitDecisions.SkinFor"/> says: shaped
    /// pieces kept whole, nothing held, the skin replaced across bodies.
    /// </summary>
    /// <param name="pieceNames">The kept pieces' labels, in order — for <see cref="ReleasedLog"/>.</param>
    /// <param name="trace">For a diagnostic: the solve's stages (see <see cref="BodyRetarget.Solve"/>). Null for every
    /// refit.</param>
    /// <param name="carryPiercings">Bring the new body's piercings in with its skin (see <see cref="BodyRetarget.Rebuild"/>):
    /// <see cref="Configuration.AutoRefitPiercings"/>. Off by default.</param>
    /// <param name="carryPubes">Bring the new body's pubes in with its skin: <see cref="Configuration.AutoRefitPubes"/>.
    /// Off by default.</param>
    internal static BodyRetarget.Planned PlanRefit(ModelParts garment, byte[] bytes, IReadOnlyList<BodyRetarget.SlotPair> pairs,
                                                   string primary, bool across, bool gameGear, out List<string> pieceNames,
                                                   Action<string>? log = null, Action<string>? warn = null,
                                                   Action<string, SecondSkinWriter.Vec3[]>? trace = null,
                                                   bool carryPiercings = false, bool carryPubes = false,
                                                   BodyRetarget.SharedSeam? sharedSeam = null)
    {
        var skin = AutoRefitDecisions.SkinFor(gameGear);
        var pieces = ShapePieces(garment, DefaultKeepShape(garment), out pieceNames);
        return BodyRetarget.Plan(garment, bytes, pairs, primary, held: new HashSet<int>(),
                                 replaceSkin: across, acrossBodies: across, clearBody: skin.ClearBody,
                                 cutHidden: skin.CutHidden, keepShape: pieces, log: log, warn: warn, trace: trace,
                                 tuckSlot: TuckSlot(skin.TuckUnderCloth, primary),
                                 deepClear: DeepClearFor(skin.DeepClear, primary),
                                 keepStandoff: KeepStandoffFor(skin.KeepStandoff, primary),
                                 carryPiercings: carryPiercings, seeInside: SeeInsideFor(skin.SeeInside, primary),
                                 relaxSinkGuard: skin.RelaxSinkGuard, openSkin: true, carryPubes: carryPubes,
                                 sharedSeam: sharedSeam);
    }

    /// <summary>
    /// Which slot's cut skin is tucked in under the cloth (see <see cref="BodyRetarget.TuckUnderCloth"/>): a top's own
    /// chest, when the rule asks for it. Measured on tops only — a pair of legs, a skirt or a long top's hips is not tucked.
    /// </summary>
    internal static string? TuckSlot(bool tuck, string garmentSlot) => tuck && garmentSlot == "_top" ? "_top" : null;

    /// <summary>
    /// Whether a top's cloth buried in a far larger new breast is cleared out of it from deeper than usual (see
    /// <see cref="BodyRetarget.DeepClearDepth"/>): the game's own top, in the automatic refit and in the Studio (see
    /// <see cref="RetargetInputs.StudioSkin"/>), whose refit is written into Proteus's own mod. Never a modder's top in the
    /// Studio — it moves cloth up to 30 mm, and that refit is written into the modder's own mod.
    /// </summary>
    internal static bool DeepClearFor(bool rule, string garmentSlot) => rule && garmentSlot == "_top";

    /// <summary>
    /// Whether a top's cloth the refit carried further off the new chest than its author put it comes back toward the
    /// author's standoff (see <see cref="BodyRetarget.KeepStandoff"/>): the game's own top, in the automatic refit and in
    /// the Studio (see <see cref="RetargetInputs.StudioSkin"/>). Never a modder's top in the Studio — it moves a modder's
    /// cloth toward the body.
    /// </summary>
    internal static bool KeepStandoffFor(bool rule, string garmentSlot) => rule && garmentSlot == "_top";

    /// <summary>
    /// Whether a top's tuck also draws open skin through which its inside would show (see
    /// <see cref="BodyRetarget.TuckSeeReach"/>): the game's own top, in the automatic refit and in the Studio (see
    /// <see cref="RetargetInputs.StudioSkin"/>). Never a modder's top — measured on the game's tops alone, and that refit is
    /// written into the modder's own mod.
    /// </summary>
    internal static bool SeeInsideFor(bool rule, string garmentSlot) => rule && garmentSlot == "_top";

    /// <summary>
    /// The automatic refit of a garment worn on an accessory slot — a jacket on a necklace — over the body part(s) its
    /// cloth covers (see <see cref="AccessoryCover"/>). Unlike <see cref="PlanRefit"/>: no slot of the body is left out of
    /// the push-out, since the body is drawn beneath an accessory as it is; the cloth is cleared of the body wherever it
    /// is buried in it, since every clip shows; its skin, if any, is kept, since the body beneath is drawn anyway; and the
    /// underside of the breast is cleared as a top's is when it covers the chest.
    /// </summary>
    /// <param name="chestSlot">"_top" when the cloth covers the chest; null otherwise.</param>
    /// <param name="outfit">The piece the garment was authored over, as drawn now, which it stays outside (see
    /// <see cref="BodyRetarget.KeepOutfitOrder"/>). Null for none.</param>
    internal static BodyRetarget.Planned PlanAccessoryRefit(ModelParts garment, byte[] bytes,
                                                            IReadOnlyList<BodyRetarget.SlotPair> pairs, string? chestSlot,
                                                            bool across, out List<string> pieceNames,
                                                            Action<string>? log = null, Action<string>? warn = null,
                                                            BodyRetarget.Outfit? outfit = null)
    {
        var pieces = ShapePieces(garment, DefaultKeepShape(garment), out pieceNames);
        return BodyRetarget.Plan(garment, bytes, pairs, garmentSlot: null, held: new HashSet<int>(), replaceSkin: false,
                                 acrossBodies: across, clearBody: true, cutHidden: false, keepShape: pieces, log: log,
                                 warn: warn, chestSlot: chestSlot, outfit: outfit);
    }

    /// <summary>
    /// Whether the garment at <paramref name="gamePath"/> of the mod at <paramref name="modRoot"/> (null: the game's own
    /// file) is the game's own garment, read off the mod on disk — what a save records as
    /// <see cref="BodyRetargetWriter.Entry.FromGame"/>, so a game item's own mod stays one however it is refitted. See
    /// <see cref="AutoRefitDecisions.IsGameGear"/>.
    /// </summary>
    internal static bool IsGameGear(string? modRoot, string gamePath)
        => modRoot == null
           || AutoRefitDecisions.IsGameGear(modRoot, gamePath, PenumbraModMeta.ReadAllRedirects(modRoot),
                                            BodyRetargetWriter.ReadRecord(modRoot), RefitModService.IsMadeByProteus(modRoot));

    /// <summary>A relative path the way Penumbra compares them: forward slashes, no leading slash, any case.</summary>
    internal static string Normal(string rel) => rel.Replace('\\', '/').Trim('/').ToLowerInvariant();
}
