using System;
using System.Collections.Generic;

namespace Proteus.Services;

/// <summary>
/// The normal-map side of <see cref="ShellOutputNames"/>. A shell normal is published content-addressed as
/// <c>ss_{letter}_norm_{16 hex}.tex</c> (the game caches textures by path); the legacy <c>ss_{letter}_norm.tex</c>
/// still parses, because the game may hold last session's handles. Everything that recognises a shell normal, or
/// finds its index or material from it, must go through here.
/// </summary>
internal static class ShellTextureNames
{
    private const int HashHexLength = 16;

    /// <summary>The content-addressed name for a shell normal whose content hash is <paramref name="hash"/>.</summary>
    public static string ContentAddressedNormal(char letter, ulong hash) => ShellOutputNames.Texture(letter, "norm", hash);

    /// <summary>
    /// The shell stem (<c>ss_{letter}</c>) of a normal map's file name, in either form. False for anything
    /// that is not a shell normal.
    /// </summary>
    public static bool TryNormalStem(string leaf, out string stem)
    {
        stem = "";
        if (string.IsNullOrEmpty(leaf)
         || !leaf.StartsWith("ss_", StringComparison.OrdinalIgnoreCase)
         || !leaf.EndsWith(".tex", StringComparison.OrdinalIgnoreCase))
            return false;

        var body = leaf[..^".tex".Length];
        if (body.EndsWith("_norm", StringComparison.OrdinalIgnoreCase))
        {
            stem = body[..^"_norm".Length];
        }
        else
        {
            int at = body.LastIndexOf("_norm_", StringComparison.OrdinalIgnoreCase);
            if (at < 0) return false;
            var hex = body[(at + "_norm_".Length)..];
            if (hex.Length != HashHexLength) return false;
            foreach (var c in hex)
                if (!Uri.IsHexDigit(c)) return false;
            stem = body[..at];
        }

        // "ss_" and at least the one-character letter.
        if (stem.Length < "ss_".Length + 1) { stem = ""; return false; }
        return true;
    }

    /// <summary>
    /// <paramref name="path"/> with a shell normal's file name replaced by its stem, so that every revision of
    /// one shell's normal shares a key. Anything that is not a shell normal comes back unchanged.
    /// </summary>
    public static string ShellKey(string path)
    {
        // Sliced on the trimmed path, which the leaf's length was measured on.
        var p = path.Trim().Trim('"');
        var leaf = LeafOf(p);
        return TryNormalStem(leaf, out var stem) ? p[..^leaf.Length] + stem : path;
    }

    /// <summary>
    /// The shell's index texture among the live material's own textures (<paramref name="siblingPaths"/>): the one
    /// with the normal's stem and slot <c>id</c>, in either name form. Null when there is none. Read off the live
    /// handle rather than derived, because the index is content-addressed and only the drawn material knows which
    /// generation the game holds.
    /// </summary>
    public static string? PickIndexSibling(string normalLeaf, IEnumerable<string> siblingPaths)
    {
        if (!TryNormalStem(normalLeaf, out var stem)) return null;
        foreach (var sibling in siblingPaths)
        {
            if (string.IsNullOrEmpty(sibling)) continue;
            var leaf = LeafOf(sibling);
            if (ShellOutputNames.TryShellSlot(leaf, out var s, out var slot)
             && string.Equals(s, stem, StringComparison.OrdinalIgnoreCase)
             && string.Equals(slot, "id", StringComparison.OrdinalIgnoreCase))
                return sibling.Trim().Trim('"');
        }
        return null;
    }

    /// <summary>The material leaf a shell normal belongs to: <c>ss_{letter}.mtrl</c>.</summary>
    public static string MaterialLeaf(string normalLeaf)
        => TryNormalStem(normalLeaf, out var stem) ? stem + ".mtrl" : normalLeaf;

    /// <summary>The file name at the end of a path written with either separator.</summary>
    private static string LeafOf(string path)
    {
        var trimmed = path.Trim().Trim('"');
        int cut = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        return cut >= 0 ? trimmed[(cut + 1)..] : trimmed;
    }
}
