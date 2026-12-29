using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Proteus.Services;

/// <summary>
/// What switching on a model picked in the Studio takes: which of the mod's options to tick, and which item to put on.
/// Pure: <see cref="StudioWear"/> carries it out.
/// </summary>
internal static class StudioWearPlan
{
    /// <summary>One of the mod's option groups, as far as picking a model needs it.</summary>
    internal sealed record Group(string Name, string Type, IReadOnlyList<string> Options)
    {
        internal bool Multi => string.Equals(Type, "Multi", StringComparison.OrdinalIgnoreCase);
        internal bool Selectable => Multi || string.Equals(Type, "Single", StringComparison.OrdinalIgnoreCase);
    }

    internal static List<Group> GroupsOf(IEnumerable<(string Name, JsonElement Element)> groups)
        => groups.Select(g => new Group(g.Name, PenumbraModMeta.TypeOf(g.Element), PenumbraModMeta.ReadOptionNames(g.Element))).ToList();

    /// <summary>The ticks one group is given.</summary>
    internal sealed record Change(string Group, IReadOnlyList<string> Options);

    /// <param name="Changes">Empty when the ticks are right already.</param>
    /// <param name="Unclear">The option the model belongs to cannot be ticked from here — a combining group's, or a name that
    /// fits two — so nothing is changed.</param>
    internal sealed record Switch(IReadOnlyList<Change> Changes, bool Unclear = false);

    /// <summary>
    /// The ticks that make <paramref name="row"/>'s file the one its option publishes: its option selected (in a
    /// multi-choice group, in place of the others giving the same model), and a group of Proteus's own that sizes the same
    /// model set back to "Original", or it would go on winning. A group of the author's giving the same model is never
    /// touched: what else it does is not known.
    /// </summary>
    /// <param name="ownGroups">The groups Proteus made for refits (<see cref="BodyRetargetWriter.Record.OwnGroups"/>).</param>
    /// <param name="ticked">What is ticked now, per group.</param>
    internal static Switch Choose(PenumbraModMeta.Redirect row, IReadOnlyList<Group> groups,
                                  IReadOnlyList<PenumbraModMeta.Redirect> redirects, IEnumerable<string> ownGroups,
                                  IReadOnlyDictionary<string, List<string>>? ticked)
    {
        var changes = new List<Change>();
        Group? chosen = null;
        if (row.Source.Length > 0)
        {
            // By the whole "Group / Option", never split at a slash: either name may hold one.
            var fits = groups.SelectMany(g => g.Options.Where(o => Same(g.Name + " / " + o, row.Source)).Select(o => (Group: g, Option: o)))
                             .ToList();
            if (fits.Count != 1 || !fits[0].Group.Selectable) return new Switch([], Unclear: true);
            chosen = fits[0].Group;
            string option = fits[0].Option;
            var on = On(chosen.Name);
            List<string> want = !chosen.Multi ? [option]
                : [.. on.Where(o => !Same(o, option) && !Publishes(chosen.Name, o)), option];
            if (!on.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(want)) changes.Add(new Change(chosen.Name, want));
        }

        var own = ownGroups.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups)
        {
            if (g == chosen || !own.Contains(g.Name) || !On(g.Name).Any(o => Publishes(g.Name, o))) continue;
            if (g.Options.FirstOrDefault(o => Same(o, BodyRetargetWriter.OriginalOption)) is { } original)
                changes.Add(new Change(g.Name, [original]));
        }
        return new Switch(changes);

        IReadOnlyList<string> On(string group)
            => ticked?.FirstOrDefault(t => Same(t.Key, group)).Value ?? [];
        bool Publishes(string group, string option)
            => redirects.Any(r => Same(r.Source, group + " / " + option) && SamePath(r.GamePath, row.GamePath));
    }

    /// <summary>An item of the game's that wears a model: who may wear it, and what it is called.</summary>
    /// <param name="Races">The races (1 Hyur … 8 Viera, as the character's appearance counts them) that may wear it.</param>
    internal sealed record Item(uint Row, int Variant, string Name, IReadOnlySet<int> Races, bool Men, bool Women)
    {
        internal bool Fits(int race, bool male) => Races.Contains(race) && (male ? Men : Women);
    }

    /// <summary>The item put on to show a model: one the character may wear, the lowest variant of it, then the lowest row —
    /// always the same one. Null when none may be worn.</summary>
    internal static Item? ItemFor(IReadOnlyList<Item> items, int race, bool male)
        => items.Where(i => i.Fits(race, male)).OrderBy(i => i.Variant).ThenBy(i => i.Row).FirstOrDefault();

    /// <summary>Whether the piece a model belongs to is on the character, whichever race's model of it is drawn.</summary>
    internal static bool IsWorn(string gamePath, IEnumerable<string> drawn)
        => ContentSlot.Parse(gamePath) is { } p
           && drawn.Any(d => ContentSlot.Parse(d) is { } w && w.SetTag == p.SetTag && w.Label == p.Label);

    /// <summary>The race code ("0801") of the character drawing these models, by its face or hair: gear and bare skin are
    /// often another race's. Null when neither is drawn.</summary>
    internal static string? RaceOf(IEnumerable<string> drawn)
        => DrawnModelPaths.HumanPartModelsFromModels(drawn.ToHashSet(StringComparer.OrdinalIgnoreCase)) is [var part, ..]
            ? part.Substring(part.IndexOf("/c", StringComparison.OrdinalIgnoreCase) + 2, 4)
            : null;

    /// <summary>
    /// The model of the same piece a character of <paramref name="race"/> draws in place of <paramref name="gamePath"/>: the
    /// nearest of its fall-through (<see cref="ModelRace.Fallback"/>) the game ships or the character draws. Null when the
    /// model asked about is the one drawn, or nothing says it isn't.
    /// </summary>
    internal static string? DrawnInstead(string gamePath, string race, IReadOnlyCollection<string> drawn, Func<string, bool> gameHas)
    {
        if (GearOf(gamePath) == null || ContentSlot.Parse(gamePath) is not { } p || drawn.Any(d => SamePath(d, gamePath))) return null;
        for (int n = ModelRace.Index(race) ?? 0; n > 0; n = ModelRace.Fallback(n))
        {
            string code = $"{n:00}01";
            if (code == p.RaceCode) return null;
            string path = gamePath.Replace("/c" + p.RaceCode, "/c" + code, StringComparison.OrdinalIgnoreCase);
            if (drawn.Any(d => SamePath(d, path)) || gameHas(path)) return path;
        }
        return null;
    }

    /// <summary>Whether a mod's own metadata says which races have a model of the set (an EQDP entry, anywhere in
    /// <paramref name="json"/>): what the game ships then no longer tells which one is drawn.</summary>
    internal static bool ChangesRaces(JsonElement json, int set) => json.ValueKind switch
    {
        JsonValueKind.Array => json.EnumerateArray().Any(e => ChangesRaces(e, set)),
        JsonValueKind.Object => json.TryGetProperty("Type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "Eqdp"
            ? json.TryGetProperty("Manipulation", out var m) && m.ValueKind == JsonValueKind.Object
              && m.TryGetProperty("SetId", out var id) && id.ToString() == set.ToString()
            : json.EnumerateObject().Any(e => ChangesRaces(e.Value, set)),
        _ => false,
    };

    /// <summary>The gear slot (Glamourer's name) and model set a model is worn by; null for hair, a face, a tail or ears.</summary>
    internal static (string Slot, string Label, int Set)? GearOf(string gamePath)
        => ContentSlot.Parse(gamePath) is { Category: > 0 } p && p.SetTag[0] is 'e' or 'a'
           && ContentSlot.EquipSlotForLabel(p.Label) is { } slot && ContentSlot.SetIdOf(p.SetTag) is { } set
            ? (slot, p.Label, set)
            : null;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    internal static bool SamePath(string a, string b) => Same(a.Replace('\\', '/'), b.Replace('\\', '/'));
}
