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
/// </summary>
internal sealed class GlbDefaultFiles
{
    /// <summary>Game path (normalised, any case) → archive entry, or null for a path a swap claimed.</summary>
    public IReadOnlyDictionary<string, string?> Files { get; }

    /// <summary>The ticked owners' IMC entries in precedence order, default data last: the first match wins.</summary>
    public IReadOnlyList<PenumbraPackage.PackImc> Imc { get; }

    private GlbDefaultFiles(Dictionary<string, string?> files, List<PenumbraPackage.PackImc> imc)
    {
        Files = files;
        Imc = imc;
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
            if (string.Equals(group.Type, "Single", StringComparison.OrdinalIgnoreCase))
            {
                int pick = (int)Math.Min(group.DefaultSettings, (ulong)(group.Options.Count - 1));
                Claim(group.Options[pick]);
            }
            else if (string.Equals(group.Type, "Multi", StringComparison.OrdinalIgnoreCase))
            {
                var ticked = group.Options.Select((o, i) => (Option: o, Index: i))
                    .Where(x => x.Index < 64 && (group.DefaultSettings & (1ul << x.Index)) != 0)
                    .OrderByDescending(x => x.Option.Priority).ThenBy(x => x.Index);
                foreach (var (option, _) in ticked) Claim(option);
            }
        }

        foreach (var (path, entry) in pack.DefaultFiles) files.TryAdd(PenumbraPackage.Normalize(path), entry);
        imc.AddRange(pack.DefaultImc);
        return new GlbDefaultFiles(files, imc);
    }
}
