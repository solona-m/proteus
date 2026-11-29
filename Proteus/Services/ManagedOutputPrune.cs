using System;
using System.Collections.Generic;
using System.IO;

namespace Proteus.Services;

/// <summary>
/// Deletes managed-mod output nothing can still point at. Every shell output is content-addressed
/// (<see cref="ShellOutputNames"/>), so each real change leaves the previous generation's files behind; this collects
/// them. A file goes only when (1) no manifest that could still be live names it, (2) it is older than
/// <see cref="Grace"/> (an overlapping composite may be about to publish it), and (3) no other composite has started
/// since the prune began (one that did may have chosen to reuse an old file, whose write time a skipped write does not
/// refresh). Top-level files of <see cref="Folders"/> only: subfolders such as <c>models/upstream/</c> are never touched.
/// </summary>
internal static class ManagedOutputPrune
{
    internal static readonly string[] Folders = ["textures", "materials", "models", "vfx"];

    internal static readonly TimeSpan Grace = TimeSpan.FromSeconds(120);

    /// <summary>What a prune did, and what the folders hold afterwards.</summary>
    internal readonly record struct PruneReport(int Deleted, int FilesLeft, long BytesLeft, bool StoppedEarly);

    /// <summary>
    /// Whether the file at <paramref name="relSubLeaf"/> (<c>sub/name</c>, either separator) may be deleted:
    /// unnamed by <paramref name="keep"/> (forward-slash keys, case-insensitive) and past the grace.
    /// </summary>
    internal static bool ShouldDelete(string relSubLeaf, DateTime writeUtc, ISet<string> keep, DateTime nowUtc)
        => !keep.Contains(relSubLeaf.Replace('\\', '/'))
        && nowUtc - writeUtc >= Grace;

    /// <summary>
    /// Prune <paramref name="managedModDir"/>. <paramref name="stillAlone"/> is asked before every delete; once it
    /// answers false the prune stops deleting (and still reports). Delete failures (a file the game or a harness lock
    /// holds) are skipped and retried by the next prune.
    /// </summary>
    internal static PruneReport Run(string managedModDir, ISet<string> keep, DateTime nowUtc, Func<bool> stillAlone)
    {
        int deleted = 0, filesLeft = 0;
        long bytesLeft = 0;
        bool stopped = false;
        foreach (var sub in Folders)
        {
            var dir = Path.Combine(managedModDir, sub);
            string[] files;
            try
            {
                if (!Directory.Exists(dir)) continue;
                files = Directory.GetFiles(dir);
            }
            catch { continue; }

            foreach (var f in files)
            {
                FileInfo info;
                try { info = new FileInfo(f); if (!info.Exists) continue; }
                catch { continue; }

                if (!stopped && ShouldDelete(sub + "/" + info.Name, info.LastWriteTimeUtc, keep, nowUtc))
                {
                    if (!stillAlone()) stopped = true;
                    else
                    {
                        try
                        {
                            File.Delete(f);
                            deleted++;
                            continue;
                        }
                        catch { /* held open: kept, retried next prune */ }
                    }
                }

                filesLeft++;
                bytesLeft += info.Length;
            }
        }
        return new PruneReport(deleted, filesLeft, bytesLeft, stopped);
    }
}
