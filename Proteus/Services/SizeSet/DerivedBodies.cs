using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using Proteus.Localization;

namespace Proteus.Services;

/// <summary>
/// The size set's bodies that have no table of their own (<see cref="SupportedBodies"/>): any other installed body mod,
/// with a small, predictable set of sizes read off its own options — never every option. Neolithe alone has 114 chests;
/// a body here gets at most one size each of XS, S, M, L and XL from one family of its options and one rig, else just the
/// option the mod draws by default.
/// <para/>
/// Keyed <c>mod:women:&lt;folder&gt;</c> / <c>mod:men:&lt;folder&gt;</c>: the Penumbra folder, lower-cased. A key is only
/// ever resolved by looking its folder up among the installed body mods (<see cref="BodyModIndex.Entry.Dir"/>), never
/// joined into a path. The body's label — the row, and the body word of the options saved — is that installed folder as
/// spelled on disk.
/// <para/>
/// Only reads: the tables are built from the body mod's manifest and its size models' rigs, cached per catalog instance
/// (a body updated is a new instance, read again), and the run saves through the same writers as any table's sizes.
/// </summary>
internal static class DerivedBodies
{
    internal const string Prefix = "mod:";
    private const string Women = "mod:women:";
    private const string Men = "mod:men:";

    /// <summary>One body without a table, for one sex: its tables per slot (null for a slot it has nothing in), and which
    /// of its options each size is taken from, for the row's tooltip.</summary>
    internal sealed record Derived(string Key, string Label, bool Male, string Dir, SupportedBodies.Body? Top,
                                   SupportedBodies.Body? Dwn, IReadOnlyList<string> From)
    {
        internal SupportedBodies.Body? Of(string slot) => slot == "_top" ? Top : slot == "_dwn" ? Dwn : null;
    }

    /// <summary>How many bodies' tables have been built: for tests proving a run of known bodies builds none.</summary>
    internal static int Derivations;

    /// <summary>Whether a key is a derived body's (well formed or not).</summary>
    internal static bool IsKey(string key) => key.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>The key of a folder's body of one sex: lower-cased.</summary>
    internal static string KeyOf(string dir, bool male) => (male ? Men : Women) + dir.ToLowerInvariant();

    /// <summary>
    /// A derived key's race and folder; false for one that is not well formed: no sex, an empty folder, a separator, or
    /// "." / "..". Case aside — a key is stored lower-cased.
    /// </summary>
    internal static bool TryParse(string key, out string race, out string folder)
    {
        race = folder = "";
        string k = key.Trim();
        bool male;
        if (k.StartsWith(Women, StringComparison.OrdinalIgnoreCase)) male = false;
        else if (k.StartsWith(Men, StringComparison.OrdinalIgnoreCase)) male = true;
        else return false;
        string f = k[(male ? Men : Women).Length..].Trim();
        if (f.Length == 0 || f is "." or ".." || f.IndexOfAny(['\\', '/', ',']) >= 0) return false;
        race = male ? "0101" : "0201";
        folder = f;
        return true;
    }

    /// <summary>A derived key's race, from its sex alone: "0201", "0101", or null for one not well formed.</summary>
    internal static string? RaceOf(string key) => TryParse(key, out string race, out _) ? race : null;

    /// <summary>A derived key's folder as the key spells it (lower-cased): only for the note saying it is not installed.
    /// An installed body is always called by its folder as spelled on disk.</summary>
    internal static string LabelOf(string key) => TryParse(key, out _, out string folder) ? folder : key;

    /// <summary>
    /// The installed body <paramref name="key"/> names: its folder looked up among <paramref name="installed"/>, case
    /// aside, of the key's sex, and not one of the known bodies (<see cref="Excluded"/>). Null for any other.
    /// </summary>
    internal static Derived? Resolve(string key, IReadOnlyList<BodyModIndex.Entry> installed)
    {
        if (!TryParse(key, out string race, out string folder)) return null;
        var entry = installed.FirstOrDefault(e => string.Equals(e.Dir, folder, StringComparison.OrdinalIgnoreCase));
        if (entry == null || Excluded(entry, installed) != null) return null;
        bool male = race == "0101";
        return TablesOf(entry).FirstOrDefault(d => d.Male == male);
    }

    /// <summary>Every installed body mod without a table, each sex apart (a mod with both gives two).</summary>
    internal static IReadOnlyList<Derived> All(IReadOnlyList<BodyModIndex.Entry> installed)
        => installed.Where(e => Excluded(e, installed) == null).SelectMany(TablesOf).ToList();

    /// <summary>
    /// The body mods whose folder is a known body's label ("Rue"), taken as that body and so never a body of their own:
    /// for the scan to log, since nothing else would say why such a folder is not listed.
    /// </summary>
    internal static List<(string Dir, string Label)> NamedLikeKnown(IReadOnlyList<BodyModIndex.Entry> installed)
        => installed.Select(e => (e.Dir, Known: KnownByLabel(e.Dir)))
                    .Where(x => x.Known != null).Select(x => (x.Dir, x.Known!.Value.Label)).ToList();

    /// <summary>The known body whose label a folder is ("Rue", case and spaces aside), or null: the one rule both the
    /// exclusion and its log line use.</summary>
    private static (string Key, string Label)? KnownByLabel(string dir)
    {
        foreach (var (choiceKey, choiceLabel, _) in SupportedBodies.Choices)
            if (string.Equals(choiceLabel, dir.Trim(), StringComparison.OrdinalIgnoreCase)) return (choiceKey, choiceLabel);
        return null;
    }

    // ── which body mods are known bodies, per installed list ──

    private static readonly ConditionalWeakTable<IReadOnlyList<BodyModIndex.Entry>, Dictionary<string, (string Key, string Label)?>>
        Exclusions = new();

    /// <summary>
    /// The known body (<see cref="SupportedBodies.Choices"/>) a body mod is, as its key and label; null for one that is no
    /// known body's. It is when (a) it holds files of a known table and either its name or folder carries that body's name
    /// as a whole word, or it is the mod that table resolves to (<see cref="SupportedBodies.Find"/>) and holds every one
    /// of its files — the known body's own mod, an old copy keeping its name, a renamed full copy; never a different body
    /// that merely holds the same numbered paths (Rosaline's <c>files/common/5</c>). Or (b) its folder is a known body's
    /// label. Worked out once per installed list.
    /// </summary>
    internal static (string Key, string Label)? Excluded(BodyModIndex.Entry entry, IReadOnlyList<BodyModIndex.Entry> installed)
    {
        var map = Exclusions.GetValue(installed, list =>
            new Dictionary<string, (string, string)?>(StringComparer.OrdinalIgnoreCase));
        lock (map)
        {
            if (map.TryGetValue(entry.Dir, out var known)) return known;
            known = Known(entry, installed);
            map[entry.Dir] = known;
            return known;
        }
    }

    private static (string Key, string Label)? Known(BodyModIndex.Entry entry, IReadOnlyList<BodyModIndex.Entry> installed)
    {
        if (KnownByLabel(entry.Dir) is { } named) return named;
        var held = entry.Catalog.Options.Select(o => RefitCore.Normal(o.Rel)).ToHashSet(StringComparer.Ordinal);
        foreach (var table in SupportedBodies.Tables)
        {
            var files = table.Sizes.SelectMany(s => new[] { s.Rel, s.LegsRel }).OfType<string>()
                             .Select(RefitCore.Normal).Distinct(StringComparer.Ordinal).ToList();
            int count = files.Count(held.Contains);
            if (count == 0) continue;
            var hints = SupportedBodies.NameHints.GetValueOrDefault(table.Key, []);
            bool says = hints.Any(h => SupportedBodies.HasWord(entry.Name, h) || SupportedBodies.HasWord(entry.Dir, h));
            bool whole = count == files.Count
                         && SupportedBodies.Find(table, installed) is { } picked
                         && string.Equals(picked.Dir, entry.Dir, StringComparison.OrdinalIgnoreCase);
            if (says || whole) return (table.Key, SupportedBodies.Choices.First(c => c.Key == table.Key).Label);
        }
        return null;
    }

    // ── the tables, per catalog ──

    private static readonly ConditionalWeakTable<BodySizeCatalog, IReadOnlyList<Derived>> Cache = new();

    /// <summary>A body mod's tables, one per sex it has Midlander body models of: built once per catalog instance.</summary>
    internal static IReadOnlyList<Derived> TablesOf(BodyModIndex.Entry entry)
        => Cache.GetValue(entry.Catalog, _ => Build(entry));

    private static IReadOnlyList<Derived> Build(BodyModIndex.Entry entry)
    {
        Interlocked.Increment(ref Derivations);
        var defaults = DefaultOptions(entry.Catalog.ModRoot);
        var result = new List<Derived>();
        foreach (var (race, male) in new[] { ("0201", false), ("0101", true) })
        {
            string key = KeyOf(entry.Dir, male);
            var from = new List<string>();
            var dwn = Table(entry, key, "_dwn", race, defaults, null, from);
            var top = Table(entry, key, "_top", race, defaults, dwn, from);
            if (top == null && dwn == null) continue;
            // Chest lines first, as the tooltip reads them; each part's lines kept in size order (a stable sort).
            var lines = from.OrderBy(l => l.StartsWith(Strings.Parts.RetargetChest, StringComparison.Ordinal) ? 0 : 1).ToList();
            result.Add(new Derived(key, entry.Dir, male, entry.Dir, top, dwn, lines));
        }
        return result;
    }

    /// <summary>The option each Single group starts on, as Penumbra counts (headings included): its group, heading and
    /// name, in group order. Empty when the manifest can't be read.</summary>
    private static List<(string Group, string Section, string Name)> DefaultOptions(string modRoot)
    {
        var list = new List<(string, string, string)>();
        if (PenumbraModMeta.TryReadGroups(modRoot) is not { } groups) return list;
        foreach (var (name, group) in groups)
        {
            if (!group.TryGetProperty("Options", out var options) || options.ValueKind != JsonValueKind.Array) continue;
            bool single = group.TryGetProperty("Type", out var type) && type.ValueKind == JsonValueKind.String
                          && string.Equals(type.GetString(), "Single", StringComparison.OrdinalIgnoreCase);
            if (!single || BodySizeCatalog.DefaultIndex(group, options.GetArrayLength()) is not int at) continue;
            string section = "";
            int i = 0;
            foreach (var option in options.EnumerateArray())
            {
                string optionName = option.ValueKind == JsonValueKind.Object && option.TryGetProperty("Name", out var n)
                                    && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                bool anyFile = option.ValueKind == JsonValueKind.Object && option.TryGetProperty("Files", out var files)
                               && files.ValueKind == JsonValueKind.Object && files.EnumerateObject().Any();
                if (i == at)
                {
                    list.Add((name, anyFile ? section : optionName, optionName));
                    break;
                }
                if (!anyFile) section = optionName;
                i++;
            }
        }
        return list;
    }

    /// <summary>
    /// One slot's table of one race: one option → a body of one size; named sizes in one group (at least two left after
    /// one family and one rig) → those, XS to XL; otherwise the option the mod draws by default. Null for a slot with no
    /// option of that race. Legs a chest size moves its hem onto come from <paramref name="legs"/> (see
    /// <see cref="LegsFor"/>).
    /// </summary>
    private static SupportedBodies.Body? Table(BodyModIndex.Entry entry, string key, string slot, string race,
                                               List<(string Group, string Section, string Name)> defaults,
                                               SupportedBodies.Body? legs, List<string> from)
    {
        var catalog = entry.Catalog;
        var options = catalog.For(slot).Where(o => BodySizeCatalog.RaceOf(o.GamePath) == race)
                             .GroupBy(o => RefitCore.Normal(o.Rel), StringComparer.Ordinal).Select(g => g.First()).ToList();
        if (options.Count == 0) return null;

        var dflt = DefaultOf(options, slot, defaults);
        var picked = options.Count == 1 ? null : Named(catalog, options, slot, dflt);
        bool yas;
        List<(string Name, BodyOption Option)> sizes;
        if (picked is { } named) (sizes, yas) = named;
        else
        {
            sizes = [("", dflt)];
            yas = RigOf(catalog, dflt, slot);
        }

        string slotWord = slot == "_top" ? Strings.Parts.RetargetChest : Strings.Parts.RetargetLegs;
        var table = new List<SupportedBodies.Size>();
        foreach (var (name, option) in sizes)
        {
            string? legsRel = slot == "_top" ? LegsFor(catalog, option, name, race, legs) : null;
            table.Add(new SupportedBodies.Size(name, option.Rel, legsRel));
            from.Add($"{slotWord}: {(name.Length > 0 ? entry.Dir + " " + name : entry.Dir)} ← {option.FullLabel}");
        }
        return new SupportedBodies.Body(key, entry.Dir, slot, yas, table, Race: race, Dir: entry.Dir);
    }

    private static readonly string[] SizeOrder = ["XS", "S", "M", "L", "XL"];

    /// <summary>The named sizes, from one group, one family and one rig, with that rig; null for fewer than two.</summary>
    private static (List<(string Name, BodyOption Option)> Sizes, bool Yas)? Named(
        BodySizeCatalog catalog, List<BodyOption> options, string slot, BodyOption dflt)
    {
        // The group (and heading) naming the most distinct sizes; on a tie the first.
        var groups = options.Select(o => (Option: o, Size: SupportedBodies.SizeToken(o.Name)))
                            .Where(t => t.Size != null)
                            .GroupBy(t => (t.Option.Group, t.Option.Section))
                            .Select(g => g.ToList())
                            .ToList();
        var best = groups.OrderByDescending(g => g.Select(t => t.Size).Distinct().Count()).FirstOrDefault();
        if (best == null || best.Select(t => t.Size).Distinct().Count() < 2) return null;

        // One family: the name without its size words; the one covering most sizes, then the default's, then the first.
        var families = best.GroupBy(t => Family(t.Option.Name)).Select(g => g.ToList()).ToList();
        string dfltFamily = Family(dflt.Name);
        var family = families.Select((f, i) => (Family: f, Order: i))
                             .OrderByDescending(f => f.Family.Select(t => t.Size).Distinct().Count())
                             .ThenByDescending(f => Family(f.Family[0].Option.Name) == dfltFamily
                                                    && f.Family.Any(t => SameGroup(t.Option, dflt)))
                             .ThenBy(f => f.Order)
                             .First().Family;
        var chosen = SizeOrder.Select(s => family.FirstOrDefault(t => t.Size == s))
                              .Where(t => t.Option != null)
                              .Select(t => (Name: t.Size!, t.Option))
                              .ToList();

        // One rig: all alike, else plain — each YAS one swapped for its plain twin, or left out.
        var rigs = chosen.Select(c => RigOf(catalog, c.Option, slot)).ToList();
        bool yas = rigs.Count > 0 && rigs.All(r => r);
        if (rigs.Distinct().Count() > 1)
        {
            yas = false;
            var plain = new List<(string, BodyOption)>();
            for (int i = 0; i < chosen.Count; i++)
                if (!rigs[i]) plain.Add(chosen[i]);
                else if (PlainTwin(catalog, options, chosen[i].Option, slot) is { } twin) plain.Add((chosen[i].Name, twin));
            chosen = plain;
        }
        return chosen.Count >= 2 ? (chosen, yas) : null;
    }

    /// <summary>A size name's family: its words without the size words ("XS - Erect" → "erect").</summary>
    internal static string Family(string name)
        => string.Join(" ", YasVersion.Words(SupportedBodies.FoldSizes(name)).Where(w => SupportedBodies.SizeToken(w) == null));

    private static bool SameGroup(BodyOption a, BodyOption b)
        => string.Equals(a.Group, b.Group, StringComparison.Ordinal) && string.Equals(a.Section, b.Section, StringComparison.Ordinal);

    /// <summary>The plain option whose YAS version <paramref name="yasOption"/> is (<see cref="YasVersion.Find"/>), or null.</summary>
    private static BodyOption? PlainTwin(BodySizeCatalog catalog, List<BodyOption> options, BodyOption yasOption, string slot)
    {
        var words = YasVersion.Words(yasOption.Name);
        foreach (var c in options.Where(o => !ReferenceEquals(o, yasOption) && SameGroup(o, yasOption)
                                             && string.Equals(o.GamePath, yasOption.GamePath, StringComparison.OrdinalIgnoreCase)
                                             && YasVersion.Added(YasVersion.Words(o.Name), words) != null))
            if (YasVersion.Find(options, c, slot, o => YasVersion.WeightedBonesAt(catalog.PathOf(o))) is
                { Kind: YasVersion.Kind.Found, Yas: { } found } && ReferenceEquals(found, yasOption))
                return c;
        return null;
    }

    /// <summary>Whether a size's model is rigged to YAS; an unreadable one counts as plain.</summary>
    private static bool RigOf(BodySizeCatalog catalog, BodyOption option, string slot)
        => YasVersion.WeightedBonesAt(catalog.PathOf(option)) is { } bones && YasVersion.Rig(slot, bones);

    /// <summary>
    /// The option the mod draws by default for a slot: the option the first Single group carrying it starts on; else a
    /// chest entry the mod draws by default; else the slot's first.
    /// </summary>
    private static BodyOption DefaultOf(List<BodyOption> options, string slot,
                                        List<(string Group, string Section, string Name)> defaults)
    {
        foreach (var (group, section, name) in defaults)
        {
            var inGroup = options.Where(o => string.Equals(o.Group, group, StringComparison.Ordinal)).ToList();
            if (inGroup.Count == 0) continue;
            // A body picking its chest by option ("|" entries, NIRÆ) files each entry under its build ("Curvy"), not
            // under the manifest's heading: the same name in the group, the one drawn by default first, is the default.
            var named = inGroup.Where(o => string.Equals(o.Name, name, StringComparison.Ordinal)).ToList();
            return named.FirstOrDefault(o => string.Equals(o.Section, section, StringComparison.Ordinal))
                   ?? named.FirstOrDefault(o => o.DefaultShape) ?? named.FirstOrDefault()
                   ?? inGroup.FirstOrDefault(o => o.DefaultShape) ?? options[0];
        }
        return options.FirstOrDefault(o => o.DefaultShape) ?? options[0];
    }

    /// <summary>
    /// The legs a chest size moves its hem onto: those the chest's own option carries; else the legs size of the same
    /// name; else the legs' only size; else none (the hips are left as they are).
    /// </summary>
    private static string? LegsFor(BodySizeCatalog catalog, BodyOption chest, string name, string race, SupportedBodies.Body? legs)
    {
        if (catalog.For("_dwn").FirstOrDefault(o => SameGroup(o, chest) && string.Equals(o.Name, chest.Name, StringComparison.Ordinal)
                                                    && BodySizeCatalog.RaceOf(o.GamePath) == race) is { } own)
            return own.Rel;
        if (legs == null) return null;
        if (name.Length > 0 && legs.Sizes.FirstOrDefault(s => s.Name == name) is { } same) return same.Rel;
        return legs.Sizes.Count == 1 ? legs.Sizes[0].Rel : null;
    }
}
