using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Gui;

/// <summary>
/// The size set's "Made on" choice: the body mod the open mod was made on, always used for its chest and legs (see
/// <see cref="Services.SizeSetRefit.Request.MadeOn"/>), and which of its sizes, for a piece that shows none itself and
/// whose option names don't say (<see cref="Services.SizeSetRefit.Request.MadeOnSize"/>). Kept for the open mod alone and never saved — a
/// choice left over from one mod would read the next one's sizes on the wrong body.
/// </summary>
internal sealed class SizeSetMadeOn
{
    private string? openMod;

    /// <summary>The body mod's folder, or null to find it automatically.</summary>
    internal string? Dir { get; private set; }

    /// <summary>The size of that body, or null to go by the option names. Never one without a body.</summary>
    internal string? Size { get; private set; }

    /// <summary>The sizes to choose from: none without a body, or for one with no named size the mod's pieces can use.</summary>
    internal IReadOnlyList<string> Sizes { get; private set; } = [];

    /// <summary>A mod is open: another than before starts again from "find it for me".</summary>
    internal void Open(string modDir)
    {
        if (string.Equals(openMod, modDir, StringComparison.OrdinalIgnoreCase)) return;
        openMod = modDir;
        Choose(null);
    }

    /// <summary>Another body's sizes are not this one's: the size goes with the body it was chosen for.</summary>
    internal void Choose(string? dir)
    {
        if (string.Equals(Dir, dir, StringComparison.OrdinalIgnoreCase)) return;
        (Dir, Size, Sizes) = (dir, null, []);
    }

    internal void ChooseSize(string? size) => Size = Dir == null ? null : size;

    /// <summary>The sizes the open mod's pieces can use of the chosen body now: one chosen and no longer among them is let
    /// go.</summary>
    internal void OfferSizes(IReadOnlyList<string> sizes)
    {
        Sizes = Dir == null ? [] : sizes;
        if (Size != null && !Sizes.Contains(Size, StringComparer.OrdinalIgnoreCase)) Size = null;
    }

    /// <summary>The body mods installed now: one chosen that is no longer among them is let go.</summary>
    internal void Prune(IEnumerable<string> installedDirs)
    {
        if (Dir != null && !installedDirs.Contains(Dir, StringComparer.OrdinalIgnoreCase)) Choose(null);
    }

    /// <summary>The body mods to choose from, by name: every installed one but the open mod itself.</summary>
    internal static List<(string Dir, string Name)> Choices(IEnumerable<(string Dir, string Name)> bodies, string openModDir)
        => bodies.Where(b => !string.Equals(b.Dir, openModDir, StringComparison.OrdinalIgnoreCase))
                 .OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
                 .ToList();
}
