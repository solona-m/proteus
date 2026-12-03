using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Proteus.Services;

/// <summary>
/// The YAS version of a body mod's size: the same size rigged to Yet Another Skeleton, shipped in the same body mod
/// beside the plain one — LavaBod+'s "Yiggle - Sugar" beside "Sugar", Rue+'s "Yiggle - Small" beside "Small".
/// <para/>
/// Found by name and confirmed by rig, never by a word list: another option of the same group, heading and game path
/// whose name is the picked name with words added, the added words a marker the body mod uses for more than this one
/// size, and whose model weights YAS bones (a chest: a weighted <c>iv_c_mune</c>). In order:
/// <list type="number">
/// <item>The candidates in tiers by how many words they add, fewest first; the first tier with a candidate whose rig is
/// YAS decides, and no later tier is read.</item>
/// <item>Inside it, only those whose added words are systematic: some other size of the group pairs with a name that
/// adds the same words.</item>
/// <item>None left: none. One: found. More: ambiguous, and nothing is swapped.</item>
/// </list>
/// A heuristic can only fall to none or ambiguous, never to a wrong swap: every swap is onto a model whose weights are
/// YAS, and ties refuse.
/// </summary>
internal static partial class YasVersion
{
    /// <summary>How a lookup ended. <see cref="NotLooked"/>: a size never looked up (a NIRÆ chest entry, the mod's own
    /// body), whose rig was not read either.</summary>
    internal enum Kind { PickedIsYas, Found, None, Ambiguous, Unreadable, NotLooked }

    /// <param name="Yas">The YAS version, when found.</param>
    /// <param name="Tied">The candidates that tied, when ambiguous.</param>
    /// <param name="Marker">The words the YAS version adds ("yiggle"), when found.</param>
    internal sealed record Result(Kind Kind, BodyOption Picked, BodyOption? Yas = null,
                                  IReadOnlyList<BodyOption>? Tied = null, string? Marker = null);

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonWord();

    /// <summary>A name's words, lower-cased, split on everything that is not a letter or digit.</summary>
    internal static IReadOnlyList<string> Words(string name)
        => NonWord().Split(name.ToLowerInvariant()).Where(w => w.Length > 0).ToList();

    /// <summary>
    /// The words <paramref name="longer"/> adds to <paramref name="shorter"/>, in order, when <paramref name="shorter"/>'s
    /// words are an ordered subsequence of its; null otherwise, or when it adds none.
    /// </summary>
    internal static IReadOnlyList<string>? Added(IReadOnlyList<string> shorter, IReadOnlyList<string> longer)
    {
        if (longer.Count <= shorter.Count) return null;
        var added = new List<string>();
        int i = 0;
        foreach (string w in longer)
        {
            if (i < shorter.Count && w == shorter[i]) i++;
            else added.Add(w);
        }
        return i == shorter.Count ? added : null;
    }

    /// <summary>Whether a model of <paramref name="slot"/> weighting <paramref name="weighted"/> is rigged to YAS: a chest
    /// weights <c>iv_c_mune</c>; anything else a YAS physics bone (<c>ya_</c>: the thighs, the buttocks). Never an
    /// <c>iv_</c> bone alone there: plain NSFW legs and IVCS bodies weight IVCS genital and buttock bones without
    /// YAS.</summary>
    internal static bool Rig(string slot, IReadOnlyCollection<string> weighted)
        => slot == "_top"
            ? weighted.Contains("iv_c_mune_l") || weighted.Contains("iv_c_mune_r")
            : weighted.Any(b => b.StartsWith("ya_", StringComparison.Ordinal));

    /// <summary>The bones a model file weights; null when it cannot be read. Moved here from the Studio's Body size
    /// panel, unchanged, so the size set can read a body's rig too.</summary>
    internal static IReadOnlyCollection<string>? WeightedBonesAt(string path)
    {
        try
        {
            return ModelSkinReader.Read(System.IO.File.ReadAllBytes(path), null, null) is { } skin
                ? BodyRetarget.WeightedBones(skin) : null;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException
                                       or System.IO.InvalidDataException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Whether a size takes part at all: never a NIRÆ chest entry, nor the mod's own body.</summary>
    private static bool Lookable(BodyOption o)
        => !BodySizeCatalog.IsShape(o) && o.Group != BodySizeCatalog.DefaultGroupName;

    /// <summary>Same group, heading and game path: the sizes one pick could be swapped among.</summary>
    private static bool Alongside(BodyOption a, BodyOption b)
        => string.Equals(a.Group, b.Group, StringComparison.OrdinalIgnoreCase)
           && string.Equals(a.Section, b.Section, StringComparison.OrdinalIgnoreCase)
           && string.Equals(a.GamePath, b.GamePath, StringComparison.OrdinalIgnoreCase);

    /// <summary>The candidates for <paramref name="picked"/>, in tiers by how many words they add, fewest first.</summary>
    internal static IReadOnlyList<IReadOnlyList<(BodyOption Option, IReadOnlyList<string> Added)>> NameTiers(
        IReadOnlyList<BodyOption> options, BodyOption picked)
    {
        if (!Lookable(picked)) return [];
        var words = Words(picked.Name);
        return options.Where(o => o.Rel != picked.Rel && Lookable(o) && Alongside(o, picked))
                      .Select(o => (Option: o, Added: Added(words, Words(o.Name))))
                      .Where(c => c.Added != null)
                      .Select(c => (c.Option, Added: c.Added!))
                      .GroupBy(c => c.Added.Count).OrderBy(g => g.Key)
                      .Select(g => (IReadOnlyList<(BodyOption, IReadOnlyList<string>)>)g.ToList())
                      .ToList();
    }

    /// <summary>Whether <paramref name="added"/> is a marker the body mod uses beyond <paramref name="picked"/>: some other
    /// size alongside it pairs with a name adding exactly those words.</summary>
    internal static bool Systematic(IReadOnlyList<BodyOption> options, BodyOption picked, IReadOnlyList<string> added)
    {
        var group = options.Where(o => Lookable(o) && Alongside(o, picked)).ToList();
        foreach (var x in group)
        {
            if (x.Rel == picked.Rel) continue;
            var xw = Words(x.Name);
            foreach (var y in group)
                if (y.Rel != x.Rel && Added(xw, Words(y.Name)) is { } a && a.SequenceEqual(added)) return true;
        }
        return false;
    }

    /// <summary>The YAS version of <paramref name="picked"/> among <paramref name="options"/> (see the class remarks).</summary>
    /// <param name="weightedBonesOf">The bones a size's model weights; null when it cannot be read. Never asked of a
    /// size the decision does not need.</param>
    internal static Result Find(IReadOnlyList<BodyOption> options, BodyOption picked, string slot,
                                Func<BodyOption, IReadOnlyCollection<string>?> weightedBonesOf)
    {
        if (!Lookable(picked)) return new Result(Kind.NotLooked, picked);
        if (weightedBonesOf(picked) is not { } own) return new Result(Kind.Unreadable, picked);
        if (Rig(slot, own)) return new Result(Kind.PickedIsYas, picked);

        foreach (var tier in NameTiers(options, picked))
        {
            var confirmed = new List<(BodyOption Option, IReadOnlyList<string> Added)>();
            bool unread = false;
            foreach (var c in tier)
            {
                if (weightedBonesOf(c.Option) is not { } bones) { unread = true; continue; }
                if (Rig(slot, bones)) confirmed.Add(c);
            }
            // A tier with a size that could not be read decides nothing further on: the unread one may be the YAS
            // version, and a later tier's longer name would be the wrong swap.
            if (confirmed.Count == 0 && unread) return new Result(Kind.Unreadable, picked);
            if (confirmed.Count == 0) continue;

            var survivors = confirmed.Where(c => Systematic(options, picked, c.Added)).ToList();
            return survivors.Count switch
            {
                0 => new Result(Kind.None, picked),
                1 => new Result(Kind.Found, picked, survivors[0].Option, Marker: string.Join(" ", survivors[0].Added)),
                _ => new Result(Kind.Ambiguous, picked, Tied: survivors.Select(s => s.Option).ToList()),
            };
        }
        return new Result(Kind.None, picked);
    }
}
