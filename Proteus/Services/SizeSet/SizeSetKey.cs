using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services;

/// <summary>What a ticked body makes of the open mod.</summary>
internal enum SizeSetKeyKind
{
    /// <summary>Sizes of the mod's own pieces of the body's sex: "rue", "tbse", "mod:women:&lt;folder&gt;".</summary>
    Own,
    /// <summary>Men's versions of a women's mod's pieces: "tbse@women".</summary>
    ForMen,
    /// <summary>Women's versions of the shoes and gloves women borrow from the men's model: "rue@men".</summary>
    ForWomen,
}

/// <summary>
/// A size set tick's key, read in this one place: the body, and what is made on it. Ticks are saved across mods, so a
/// body that crosses the sexes carries a suffix naming the pieces it is made FROM: a tick left on "rue" by a women's mod
/// never writes women's shoes into the next men's mod opened, nor one on "tbse" men's versions into a women's.
/// </summary>
/// <param name="Body">The size table's key ("rue"), or the whole key of a body without a table.</param>
internal readonly record struct SizeSetKey(string Body, SizeSetKeyKind Kind)
{
    internal const string ForMenSuffix = "@women";
    internal const string ForWomenSuffix = "@men";

    /// <summary>The key as it is saved and passed about.</summary>
    public override string ToString() => Kind switch
    {
        SizeSetKeyKind.ForMen => Body + ForMenSuffix,
        SizeSetKeyKind.ForWomen => Body + ForWomenSuffix,
        _ => Body,
    };

    internal static SizeSetKey Parse(string key)
    {
        // A body without a table is never crossed, and its folder's name may hold anything.
        if (DerivedBodies.IsKey(key)) return new SizeSetKey(key, SizeSetKeyKind.Own);
        if (key.EndsWith(ForMenSuffix, StringComparison.Ordinal))
            return new SizeSetKey(key[..^ForMenSuffix.Length], SizeSetKeyKind.ForMen);
        if (key.EndsWith(ForWomenSuffix, StringComparison.Ordinal))
            return new SizeSetKey(key[..^ForWomenSuffix.Length], SizeSetKeyKind.ForWomen);
        return new SizeSetKey(key, SizeSetKeyKind.Own);
    }

    /// <summary>Whether a key as typed ends in either suffix.</summary>
    internal static bool HasSuffix(string key)
        => key.EndsWith(ForMenSuffix, StringComparison.Ordinal) || key.EndsWith(ForWomenSuffix, StringComparison.Ordinal);

    /// <summary>Whether this is a known body that may be ticked this way: "@women" on a men's body, "@men" on a women's.</summary>
    internal bool IsKnown
    {
        get
        {
            var (body, kind) = (Body, Kind);
            return SupportedBodies.Choices.Any(c => c.Key == body && kind switch
            {
                SizeSetKeyKind.ForMen => c.Male,
                SizeSetKeyKind.ForWomen => !c.Male,
                _ => true,
            });
        }
    }

    /// <summary>The bodies ticked as <paramref name="kind"/>, by the table's keys, in the table's order.</summary>
    internal static IReadOnlyList<string> Bodies(IReadOnlyList<string> keys, SizeSetKeyKind kind)
    {
        var asked = keys.Select(Parse).Where(k => k.Kind == kind && k.IsKnown).Select(k => k.Body).ToHashSet(StringComparer.Ordinal);
        return SupportedBodies.Choices.Select(c => c.Key).Where(asked.Contains).ToList();
    }
}
