using System;
using System.Collections.Generic;

namespace Proteus.Services;

/// <summary>
/// What changed between the shell redirect map the last composite PUBLISHED and the one this composite built. With
/// content-addressed output (<see cref="ShellOutputNames"/>) "did we write a file" no longer means "something changed":
/// going back to an earlier look reuses files still on disk and writes nothing, yet every redirect it changes needs the
/// character reloaded. A model or effect change needs a full redraw; anything else an in-place reload.
/// </summary>
internal static class ShellRedirectDiff
{
    internal readonly record struct Result(bool ModelChanged, bool AnyChanged, string? FirstChange);

    /// <summary>
    /// Compare <paramref name="previous"/> (null = nothing published) with <paramref name="current"/>. Keys and values
    /// are compared case-insensitively, with <c>\</c> and <c>/</c> alike. <c>.mdl</c> and <c>.avfx</c> keys added,
    /// removed or retargeted are a model change.
    /// </summary>
    internal static Result Compare(IReadOnlyDictionary<string, string>? previous, IReadOnlyDictionary<string, string> current)
    {
        var prev = Normalize(previous);
        var cur = Normalize(current);
        bool model = false, any = false;
        string? first = null;

        void Note(string key, string what)
        {
            any = true;
            first ??= $"{key} {what}";
            if (IsModelKey(key)) model = true;
        }

        foreach (var (key, value) in cur)
        {
            if (!prev.TryGetValue(key, out var was)) Note(key, "added");
            else if (!string.Equals(was, value, StringComparison.Ordinal)) Note(key, "now " + value);
        }
        foreach (var key in prev.Keys)
            if (!cur.ContainsKey(key)) Note(key, "removed");

        return new Result(model, any, first);
    }

    private static bool IsModelKey(string key)
        => key.EndsWith(".mdl", StringComparison.Ordinal) || key.EndsWith(".avfx", StringComparison.Ordinal);

    private static Dictionary<string, string> Normalize(IReadOnlyDictionary<string, string>? map)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        if (map == null) return d;
        foreach (var (k, v) in map)
            d[k.Replace('\\', '/').ToLowerInvariant()] = (v ?? "").Replace('\\', '/').ToLowerInvariant();
        return d;
    }
}
