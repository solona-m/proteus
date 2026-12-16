using System.Collections.Generic;
using Penumbra.Api.Enums;

namespace Proteus.Services;

/// <summary>One priority write Penumbra accepted, pending the read-back in <see cref="PriorityWriteCheck.Verify"/>.</summary>
public readonly record struct PriorityWrite(string ModDirectory, int Priority, bool Already);

/// <summary>
/// Whether the priorities Proteus wrote to mods that are not its own actually stuck, so the log line naming them never
/// claims one that did not land. Shared by design restores and gear bindings.
/// </summary>
public static class PriorityWriteCheck
{
    /// <summary>
    /// Whether Penumbra accepted one priority write: <c>Success</c> or <c>NothingChanged</c> (<paramref name="already"/>).
    /// </summary>
    /// <remarks>
    /// Accepted is NOT set: Penumbra answers <c>Success</c> for a write into a collection it cannot persist and keeps the
    /// old value. Only <see cref="Verify"/> can tell the difference.
    /// </remarks>
    public static bool Accepted(PenumbraApiEc ec, out bool already)
    {
        already = ec == PenumbraApiEc.NothingChanged;
        return ec is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged;
    }

    /// <summary>
    /// Compare the accepted writes with a read-back of the collection's permanent priorities (mod → priority; null when
    /// unreadable). <c>Notes</c> name each write that stuck (<c>(already)</c> when Penumbra had nothing to change,
    /// <c>(unverified)</c> when the read failed); <c>Stuck</c> name the ones Penumbra still reports at another value.
    /// </summary>
    /// <remarks>
    /// The return code cannot answer this. Penumbra accepts a write into a temporary collection — one Mare made, say — and
    /// goes on reporting the old value. A mod absent from the read has no settings at all, so the write cannot have landed.
    /// </remarks>
    public static (List<string> Notes, List<string> Stuck) Verify(
        IReadOnlyDictionary<string, int>? livePriorities, IReadOnlyList<PriorityWrite> accepted)
    {
        var notes = new List<string>(accepted.Count);
        var stuck = new List<string>();

        foreach (var (dir, priority, already) in accepted)
        {
            // Settings unreadable as a whole: say the write is unverified rather than vouch for it or drop it.
            if (livePriorities == null) { notes.Add($"{dir}={priority} (unverified)"); continue; }

            var found = livePriorities.TryGetValue(dir, out var live);
            if (!found || live != priority)
            {
                stuck.Add(found ? $"{dir}={live}, wanted {priority}" : $"{dir}=(no settings), wanted {priority}");
                continue;
            }

            // Marked, not hidden: the mod IS at that value and Proteus asserted it, so it belongs in the answer to "what
            // set this to N?" — but Proteus did not move it.
            notes.Add(already ? $"{dir}={priority} (already)" : $"{dir}={priority}");
        }

        return (notes, stuck);
    }
}
