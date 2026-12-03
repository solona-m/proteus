using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;

namespace Proteus.Refit.Glb;

/// <summary>
/// What a pack serves with its Penumbra default options ticked: game path → the archive entry behind it. Penumbra's
/// <c>Mod.GetData</c> order: the groups walked in reversed array order, stable-sorted by priority, highest first (a tie
/// goes to the later group), the default data last. A Single group serves its <c>DefaultSettings</c> option (clamped to
/// the last, as <c>SingleModGroup.FixSetting</c> does); a Multi group the options its bitmask ticks, by option priority
/// (a tie to the earlier option). Within an option, files then file swaps claim paths, each only if nothing has yet.
/// <para/>
/// A swapped path is "not shipped": it names another game file, and the exporter reads nothing but the pack. Combining
/// groups and default-data swaps are not in <see cref="PenumbraPackage.Contents"/>, so they add nothing.
/// <para/>
/// It also gives the same defaults by name (<see cref="Selection"/>), which the part toggles are judged by: an Imc
/// group's default ticks and an option's IMC edit count as they do in Penumbra for a mod nobody has set.
/// </summary>
internal sealed class GlbDefaultFiles
{
    /// <summary>Game path (normalised, any case) → archive entry, or null for a path a swap claimed.</summary>
    public IReadOnlyDictionary<string, string?> Files { get; }

    /// <summary>The ticked owners' IMC entries in precedence order, default data last: the first match wins.</summary>
    public IReadOnlyList<PenumbraPackage.PackImc> Imc { get; }

    /// <summary>
    /// Group name (any case) → the option names its <c>DefaultSettings</c> ticks, in the shape Penumbra's live settings
    /// take: a Single group its clamped option, a Multi or Imc group its set bits (an empty list when none). Groups
    /// with no options and Combining groups have no entry, and neither has any group whose name another group shares
    /// in any case: a name-keyed selection would judge each by the other's ticks, so they keep reading their own
    /// defaults (an Imc twin its default entry, as before).
    /// </summary>
    public IReadOnlyDictionary<string, List<string>> Selection { get; }

    private GlbDefaultFiles(Dictionary<string, string?> files, List<PenumbraPackage.PackImc> imc,
                            Dictionary<string, List<string>> selection)
    {
        Files = files;
        Imc = imc;
        Selection = selection;
    }

    /// <summary>The option a Single group serves by default: its <c>DefaultSettings</c>, clamped to the last option.</summary>
    private static int SingleDefault(PenumbraPackage.PackGroup group)
        => (int)Math.Min(group.DefaultSettings, (ulong)(group.Options.Count - 1));

    private static bool Is(PenumbraPackage.PackGroup group, string type)
        => string.Equals(group.Type, type, StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, List<string>> DefaultSelection(PenumbraPackage.Contents pack)
    {
        var candidates = pack.Groups
            .Where(g => g.Options.Count > 0 && (Is(g, "Single") || Is(g, "Multi") || Is(g, "Imc")))
            .ToList();
        var twinned = candidates.GroupBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
                                .Where(n => n.Count() > 1).Select(n => n.Key)
                                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selection = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in candidates.Where(g => !twinned.Contains(g.Name)))
            selection[group.Name] = Is(group, "Single")
                ? [group.Options[SingleDefault(group)].Name]
                : ContentImportService.ImcGroupDefaults(group);
        return selection;
    }

    /// <summary>The archive entry served at <paramref name="gamePath"/>, or null when the pack doesn't ship it.</summary>
    public string? EntryOf(string gamePath)
        => Files.TryGetValue(PenumbraPackage.Normalize(gamePath), out var e) ? e : null;

    public static GlbDefaultFiles Resolve(PenumbraPackage.Contents pack)
    {
        var files = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var imc = new List<PenumbraPackage.PackImc>();

        void Claim(PenumbraPackage.PackOption option)
        {
            foreach (var (path, entry) in option.Files) files.TryAdd(PenumbraPackage.Normalize(path), entry);
            foreach (var path in option.Swaps) files.TryAdd(PenumbraPackage.Normalize(path), null);
            imc.AddRange(option.Imc);
        }

        var order = pack.Groups.Select((g, i) => (Group: g, Index: i)).Reverse()
                               .OrderByDescending(x => x.Group.Priority).Select(x => x.Group);
        foreach (var group in order)
        {
            if (group.Options.Count == 0) continue;
            if (Is(group, "Single"))
                Claim(group.Options[SingleDefault(group)]);
            else if (Is(group, "Multi"))
            {
                var ticked = group.Options.Select((o, i) => (Option: o, Index: i))
                    .Where(x => x.Index < 64 && (group.DefaultSettings & (1ul << x.Index)) != 0)
                    .OrderByDescending(x => x.Option.Priority).ThenBy(x => x.Index);
                foreach (var (option, _) in ticked) Claim(option);
            }
        }

        foreach (var (path, entry) in pack.DefaultFiles) files.TryAdd(PenumbraPackage.Normalize(path), entry);
        imc.AddRange(pack.DefaultImc);
        return new GlbDefaultFiles(files, imc, DefaultSelection(pack));
    }
}
