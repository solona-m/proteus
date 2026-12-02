using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// Traces a worn own refit back to the author's file it was cut from (#122), so a forced "Refit what I'm wearing now"
/// can remake an out-of-date refit — one made before the split-waist seam was held, from another body reading, and so
/// on — instead of leaving it worn forever. Pure and read-only, in the style of <see cref="AutoRefitUndo"/>: it never
/// throws and never waits, so the walk on the framework thread can ask it.
/// </summary>
internal static class OwnRefitSource
{
    internal enum Why { Found, MadeByHand, ProteusMod, Unrecorded, Unreadable, Edited, NoBefore, NoSourceOption, NoAuthorFile, Ambiguous, UnsafePath }

    /// <param name="Rel">The author's file, as the mod's redirect names it.</param>
    /// <param name="Full">That file on disk, contained in the mod.</param>
    /// <param name="Group">The group the refit option is in.</param>
    /// <param name="OwnOption">The refit option worn.</param>
    /// <param name="AuthorOption">The option of <paramref name="Group"/> publishing the author's file, or null.</param>
    /// <param name="AuthorGroup">Whether <paramref name="Group"/> is the author's (else Proteus's own).</param>
    /// <param name="BackTo">What to tick in <paramref name="Group"/> in place of the refit on a switch-back — never
    /// "Original" in an author group, which has none.</param>
    internal sealed record Source(string Rel, string Full, string Group, string OwnOption, string? AuthorOption,
                                  bool AuthorGroup, IReadOnlyList<string> BackTo);

    /// <summary>The code a harness outcome and the log say for <paramref name="why"/>.</summary>
    internal static string Code(Why why) => why switch
    {
        Why.Found => "found",
        Why.MadeByHand => "made-by-hand",
        Why.ProteusMod => "proteus-mod",
        Why.Unrecorded => "unrecorded",
        Why.Unreadable => "unreadable",
        Why.Edited => "edited",
        Why.NoBefore => "no-before",
        Why.NoSourceOption => "no-source-option",
        Why.NoAuthorFile => "no-author-file",
        Why.Ambiguous => "ambiguous",
        Why.UnsafePath => "unsafe-path",
        _ => why.ToString(),
    };

    private static string Normal(string rel) => rel.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    /// <summary>
    /// The author's file the own refit at <paramref name="ownRel"/> (worn at <paramref name="gamePath"/>) was cut from,
    /// or why it can't be told. In order: never a mod Proteus made; the record's entry for that file, made by the
    /// automatic refit; no other feature's edit standing in it (<see cref="ModelBackupOrder.EditedBy"/>); the manifest
    /// read whole without waiting; then the file: the entry's <c>GarmentRel</c>, else the option the group had ticked
    /// before the first refit (author group), else the author redirect the mod serves outside Proteus's own groups
    /// (ticked options first, then default data). The file must be served at <paramref name="gamePath"/>, inside the
    /// mod, not one of ours, and on disk.
    /// </summary>
    /// <param name="before">The preference's <c>Before</c>, keyed <c>"modDir|group"</c>.</param>
    /// <param name="heldBefore">The preference's <c>HeldBefore</c>, the same keys.</param>
    /// <param name="ticked">The collection's ticked options per group of this mod, or null.</param>
    internal static (Source? Source, Why Why, string? Feature) Resolve(
        string modRoot, string gamePath, string ownRel,
        IReadOnlyDictionary<string, List<string>> before, IReadOnlyDictionary<string, List<string>> heldBefore,
        IReadOnlyDictionary<string, List<string>>? ticked)
    {
        try
        {
            if (RefitModService.IsMadeByProteus(modRoot)) return (null, Why.ProteusMod, null);

            var recordPath = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, BodyRetargetWriter.RecordFile);
            var record = BodyRetargetWriter.ReadRecord(modRoot);
            if (record == null) return (null, File.Exists(recordPath) ? Why.Unreadable : Why.Unrecorded, null);
            var entry = record.Options.FirstOrDefault(e => string.Equals(e.GamePath, gamePath, StringComparison.OrdinalIgnoreCase)
                                                           && Normal(e.File) == Normal(ownRel));
            if (entry == null) return (null, Why.Unrecorded, null);
            if (!entry.Auto) return (null, Why.MadeByHand, null);
            if (ModelBackupOrder.EditedBy(modRoot, ownRel) is { } feature) return (null, Why.Edited, feature);

            var redirects = PenumbraModMeta.TryReadAllRedirectsNow(modRoot);
            if (redirects == null) return (null, Why.Unreadable, null);

            string group = record.GroupOf(entry);
            string modDir = Path.GetFileName(modRoot.TrimEnd('/', '\\'));
            string key = modDir + "|" + group;
            var ownGroups = record.OwnGroups.ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool unsafeSeen = false;

            // Every author redirect at the game path that resolves to a file inside the mod, on disk, and not ours.
            var candidates = new List<(PenumbraModMeta.Redirect Redirect, string Full)>();
            foreach (var r in redirects.Where(r => string.Equals(r.GamePath.Replace('\\', '/'), gamePath.Replace('\\', '/'),
                                                                 StringComparison.OrdinalIgnoreCase)))
            {
                if (BodyRetargetWriter.IsOwnFile(r.File)) continue;
                if (!ModPath.TryResolve(modRoot, r.File, out var full)) { unsafeSeen = true; continue; }
                if (File.Exists(full)) candidates.Add((r, full));
            }
            static string GroupOfSource(string source)
            {
                int split = source.IndexOf(" / ", StringComparison.Ordinal);
                return split < 0 ? source : source[..split];
            }

            (PenumbraModMeta.Redirect Redirect, string Full)? chosen = null;
            if (entry.GarmentRel is { Length: > 0 } garment
                && candidates.FirstOrDefault(c => Normal(c.Redirect.File) == Normal(garment)) is { Full: not null } byRecord)
                chosen = byRecord;
            else if (entry.InAuthorGroup)
            {
                var was = heldBefore.TryGetValue(key, out var h) ? h : before.TryGetValue(key, out var b) ? b : null;
                if (was == null) return (null, Why.NoBefore, null);
                var sources = was.Select(o => $"{group} / {o}").ToHashSet(StringComparer.OrdinalIgnoreCase);
                var hits = candidates.Where(c => sources.Contains(c.Redirect.Source)).ToList();
                var files = hits.Select(c => Normal(c.Redirect.File)).Distinct().ToList();
                if (files.Count > 1) return (null, Why.Ambiguous, null);
                if (files.Count == 0) return (null, unsafeSeen ? Why.UnsafePath : Why.NoAuthorFile, null);
                chosen = hits[0];
            }
            else
            {
                var outside = candidates.Where(c => !ownGroups.Contains(GroupOfSource(c.Redirect.Source))).ToList();
                bool Ticked((PenumbraModMeta.Redirect Redirect, string Full) c)
                {
                    int split = c.Redirect.Source.IndexOf(" / ", StringComparison.Ordinal);
                    if (split < 0 || ticked == null) return false;
                    return ticked.TryGetValue(c.Redirect.Source[..split], out var on)
                           && on.Contains(c.Redirect.Source[(split + 3)..], StringComparer.OrdinalIgnoreCase);
                }
                var tiers = new[]
                {
                    outside.Where(Ticked).ToList(),
                    outside.Where(c => c.Redirect.Source.Length == 0).ToList(),   // default data (an option without a name is not)
                };
                var tier = tiers.FirstOrDefault(t => t.Count > 0);
                if (tier == null) return (null, unsafeSeen ? Why.UnsafePath : Why.NoAuthorFile, null);
                if (tier.Select(c => Normal(c.Redirect.File)).Distinct().Count() > 1) return (null, Why.Ambiguous, null);
                chosen = tier[0];
            }

            var (redirect, fullPath) = chosen!.Value;
            string? authorOption = BodyRetargetWriter.OptionOfFile(redirects, redirect.File, group);

            IReadOnlyList<string> backTo;
            if (!entry.InAuthorGroup) backTo = [BodyRetargetWriter.OriginalOption];
            else if (authorOption != null) backTo = [authorOption];
            else
            {
                var ours = record.Options.Where(e => e.InAuthorGroup
                                                     && string.Equals(record.GroupOf(e), group, StringComparison.OrdinalIgnoreCase))
                                         .Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var was = heldBefore.TryGetValue(key, out var h) ? h : before.TryGetValue(key, out var b) ? b : [];
                backTo = was.Where(o => !ours.Contains(o)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            if (backTo.Count == 0 || (entry.InAuthorGroup && !PenumbraModMeta.IsMulti(modRoot, group) && backTo.Count != 1))
                return (null, Why.NoSourceOption, null);

            return (new Source(redirect.File.Replace('\\', '/'), fullPath, group, entry.Name, authorOption,
                               entry.InAuthorGroup, backTo), Why.Found, null);
        }
        catch (Exception ex)
        {
            // Never throws: an unexpected failure is "can't tell" — said, so a bug here leaves a trace.
            Plugin.Log?.Warning(ex, "[Proteus] auto refit: tracing the own refit {0} failed", ownRel);
            return (null, Why.Unreadable, null);
        }
    }
}
