using System;
using System.Collections.Generic;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// Whether switching a mod's option for one piece would change another worn piece whose part is set to None in Settings:
/// one option can size several pieces. Judged by the file each None piece really draws. When it can't be told, the answer
/// is that it would change: leaving a piece alone is the harmless mistake. Pure.
/// </summary>
/// <param name="redirects">Everything the mod publishes; null when it could not be read.</param>
/// <param name="ticked">The options a group has ticked now, as drawn.</param>
/// <param name="pieces">The worn pieces whose part is None.</param>
internal sealed class NoneGuard(IReadOnlyList<PenumbraModMeta.Redirect>? redirects,
                                Func<string, IReadOnlyCollection<string>?> ticked, IReadOnlyList<NoneGuard.Piece> pieces)
{
    /// <param name="GamePath">The model the character draws in the slot.</param>
    /// <param name="File">The mod's own file it is drawn from; null when that is not in this mod.</param>
    /// <param name="Unsure">Which file of the mod is behind it can't be told: drawn from a copy of Proteus's own, or no
    /// file on disk was named for it.</param>
    internal sealed record Piece(string Slot, string GamePath, string? File, bool Unsure = false);

    /// <param name="options">What the mod's groups have ticked; null when Penumbra gave no answer, which counts as a mod
    /// that could not be read. A group missing from it has nothing ticked.</param>
    public static NoneGuard Over(IReadOnlyList<PenumbraModMeta.Redirect>? redirects,
                                 IReadOnlyDictionary<string, List<string>>? options, IReadOnlyList<Piece> pieces)
        => new(options == null ? null : redirects,
               group => options?.FirstOrDefault(o => string.Equals(o.Key, group, StringComparison.OrdinalIgnoreCase)).Value,
               pieces);

    /// <summary>The mod or its settings could not be read, so every None piece counts as changed.</summary>
    public bool Unreadable => redirects == null;

    /// <summary>The slots of the pieces kept.</summary>
    public IReadOnlyCollection<string> Slots => pieces.Select(p => p.Slot).ToList();

    public IReadOnlyCollection<string>? Ticked(string group) => ticked(group);

    /// <summary>The slots of the None pieces that <paramref name="group"/> with <paramref name="after"/> ticked would
    /// change; empty when none would.</summary>
    /// <param name="saving">An option about to be saved and the one it is cut from: it keeps the files it has, and takes
    /// the other's at every path it lacks (see <see cref="BodyRetargetWriter"/>). An unchanged selection can so change
    /// what is drawn too.</param>
    public IReadOnlyList<string> Changed(string group, IReadOnlyCollection<string> after,
                                         (string Option, string? CutFrom)? saving = null)
        => pieces.Where(p => Changes(p, group, after, saving)).Select(p => p.Slot).ToList();

    private bool Changes(Piece piece, string group, IReadOnlyCollection<string> after, (string Option, string? CutFrom)? saving)
    {
        if (redirects == null) return true;
        var was = Given(piece, group, ticked(group) ?? [], null);
        var next = Given(piece, group, after, saving);

        // The same piece at another race's path: the game may draw that one instead.
        string path = RefitCore.Normal(piece.GamePath);
        if (next.Keys.Any(p => p != path && !was.ContainsKey(p))) return true;

        var filesWas = was.GetValueOrDefault(path) ?? [];
        var filesNext = next.GetValueOrDefault(path) ?? [];
        string? drawn = piece is { Unsure: false, File: { } file } ? RefitCore.Normal(file) : null;
        // The group gives the piece a file and another is drawn: another group or mod outranks it, whatever it gives.
        if (!piece.Unsure && filesWas.Count > 0 && (drawn == null || !filesWas.Contains(drawn))) return false;
        if (filesNext.SetEquals(filesWas)) return false;
        if (drawn == null) return true;
        if (filesNext.Count > 0) return filesNext.Any(f => f != drawn);

        // The group stops giving it: the mod's default data takes over, or another group, whichever that is.
        var rest = redirects.Where(r => !InGroup(r, group) && RefitCore.Normal(r.GamePath) == path).ToList();
        return !rest.Any(r => r.Source.Length == 0) || rest.Any(r => RefitCore.Normal(r.File) != drawn);
    }

    /// <summary>The files a selection gives a piece, by the game path of each race.</summary>
    private Dictionary<string, HashSet<string>> Given(Piece piece, string group, IReadOnlyCollection<string> options,
                                                      (string Option, string? CutFrom)? saving)
    {
        var given = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (string option in options)
        {
            var files = FilesOf(piece, group, option);
            if (saving is { CutFrom: { } cutFrom } s && Same(s.Option, option))
                foreach (var (path, file) in FilesOf(piece, group, cutFrom))
                    files.TryAdd(path, file);
            foreach (var (path, file) in files)
                (given.TryGetValue(path, out var at) ? at : given[path] = new(StringComparer.Ordinal)).Add(file);
        }
        return given;
    }

    private Dictionary<string, string> FilesOf(Piece piece, string group, string option)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in redirects!)
            if (Same(r.Source, group + " / " + option) && AutoRefitUndo.SamePiece(r.GamePath, piece.GamePath))
                files[RefitCore.Normal(r.GamePath)] = RefitCore.Normal(r.File);
        return files;
    }

    private static bool InGroup(PenumbraModMeta.Redirect r, string group)
        => Same(r.Source, group) || r.Source.StartsWith(group + " / ", StringComparison.OrdinalIgnoreCase);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
