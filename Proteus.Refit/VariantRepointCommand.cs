using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Proteus.Services;

namespace Proteus.Refit;

/// <summary>
/// <c>--variant-repoint &lt;pack.pmp&gt; --game &lt;FFXIV game\sqpack&gt; --out &lt;fixed.pmp&gt; [--declines k;k]</c>: the
/// in-game "Gear variants" fix applied to a .pmp offline, for every variant the game's IMC lists. SENSITIVE: it runs
/// <see cref="VariantRepointWriter"/> (Reconcile, <see cref="VariantRepointWriter.AddDeclines"/>, Apply) on a temp
/// extraction of the pack's manifests and Proteus records, read through <see cref="PackArchive"/>'s caps, and writes a
/// NEW pack; the input is opened read-only and never written.
/// <list type="bullet">
/// <item>Exit 0: <c>--out</c> written (a byte copy when nothing changed), one JSON report on stdout with labels and fixed
/// words only, never a path or a name from the pack.</item>
/// <item>Exit 1: the pack, the game or <c>--out</c> could not be read or written, or a write was refused: one sanitized
/// stderr line, <c>--out</c> untouched.</item>
/// <item>Exit 2: a usage error.</item>
/// </list>
/// </summary>
internal static class VariantRepointCommand
{
    /// <summary>The game can't be opened: exit 1.</summary>
    internal sealed class GameUnavailable() : Exception("the game could not be opened");

    private const string RecordEntry = "Proteus/variantrepoint.json";
    private const string MetadataEntry = "Proteus/metadata.json";

    private static readonly Regex DeclineKey = new(@"^(Equipment|Accessory)/\d{1,5}/[A-Za-z]+$",
                                                   RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions ReportJson = new() { WriteIndented = false };

    /// <param name="openGame">Test seam: opens <c>--game</c> and returns its file reader (null for a file it lacks);
    /// throws when the game can't be opened. Called at most once, and only when an item needs the game's IMC.</param>
    /// <param name="limits">Test seam: the pack read caps.</param>
    internal static int Run(Dictionary<string, string> opts, Func<Dictionary<string, string>, string, string> required,
                            TextWriter stdout, TextWriter stderr,
                            Func<string, Func<string, byte[]?>>? openGame = null, PackReadLimits? limits = null)
    {
        string pack = required(opts, "variant-repoint");
        string game = required(opts, "game");
        string output = required(opts, "out");
        foreach (var key in opts.Keys)
            if (key is not ("variant-repoint" or "game" or "out" or "declines"))
                throw new Program.UsageException($"--{Clip(key)} is not a --variant-repoint option.");
        string packFull, outFull;
        try
        {
            packFull = Path.GetFullPath(pack);
            outFull = Path.GetFullPath(output);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new Program.UsageException("--variant-repoint and --out must be file paths.");
        }
        if (string.Equals(packFull.TrimEnd('\\', '/'), outFull.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new Program.UsageException("--out must not be the pack itself: the pack is never written.");
        var declines = new List<string>();
        if (opts.TryGetValue("declines", out var d))
            foreach (var k in d.Split(';').Select(s => s.Trim()).Where(s => s.Length > 0))
            {
                if (!DeclineKey.IsMatch(k))
                    throw new Program.UsageException($"--declines wants Equipment|Accessory/<set>/<slot>, got \"{Clip(k)}\".");
                if (!declines.Contains(k, StringComparer.OrdinalIgnoreCase)) declines.Add(k);
            }

        limits ??= PackReadLimits.Default;
        string work = Path.Combine(Path.GetTempPath(), "proteus-variantrepoint-" + Guid.NewGuid().ToString("N"));
        try
        {
            return Fix(packFull, game, outFull, declines, stdout, stderr, openGame ?? OpenLumina, limits, work);
        }
        catch (Exception ex) when (ex is not (Program.UsageException or OutOfMemoryException))
        {
            // The boundary: whatever else a hostile pack makes the writer throw is one sanitized line with the type only
            // (an exception's message can carry the pack's own text), never Dispatch's stack trace. --out was never
            // touched: it is only ever replaced by the last step's move.
            stderr.WriteLine(Glb.GlbCommand.Sanitize("error: the fix could not be made (" + ex.GetType().Name + "); nothing was written."));
            return 1;
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp, this run's own */ }
        }
    }

    private static int Fix(string pack, string game, string output, List<string> declines, TextWriter stdout,
                           TextWriter stderr, Func<string, Func<string, byte[]?>> openGame, PackReadLimits limits, string work)
    {
        int Fail(string why)
        {
            stderr.WriteLine(Glb.GlbCommand.Sanitize("error: " + why + "; nothing was written."));
            return 1;
        }

        // A directory is an installed mod, never read in place.
        if (Directory.Exists(pack) || !File.Exists(pack)) return Fail("the pack is not a file");
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(pack); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                      or NotSupportedException or ArgumentException)
        { return Fail("the pack could not be read (not-a-pack)"); }

        using (zip)
        {
            Dictionary<string, ZipArchiveEntry> entries;
            Dictionary<string, byte[]> read;
            try
            {
                entries = PackArchive.CheckEntries(zip, limits, IsRecord);
                read = PackArchive.ReadManifests(entries, limits, [RecordEntry, MetadataEntry]);
                // What is read must be what the entry declares: one cut short at its declared length is refused.
                if (read.Any(r => !PackArchive.Matches(entries[r.Key], r.Value))) throw new PackArchive.NotAPack();
                // A meta.json that isn't a JSON object is a pack Penumbra can't import: never "nothing to fix".
                if (!IsJsonObject(read["meta.json"])) throw new PackArchive.NotAPack();
            }
            catch (Exception ex) when (ex is PackArchive.NotAPack or InvalidDataException)
            { return Fail("the pack could not be read (not-a-pack)"); }

            // The manifests and records, laid out as an installed mod: <work>/mods/pack/…
            string mods = Path.Combine(work, "mods");
            string modRoot = Path.Combine(mods, "pack");
            var original = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var (name, bytes) in read)
                {
                    var at = Path.Combine(modRoot, name.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(at)!);
                    File.WriteAllBytes(at, bytes);
                    original[name] = bytes;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return Fail("the temp folder could not be written (" + ex.GetType().Name + ")"); }

            Lazy<Func<string, byte[]?>> reader = new(() =>
            {
                try { return openGame(game); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { throw new GameUnavailable(); }
            });
            byte[]? ReadGameFile(string path)
            {
                var r = reader.Value;   // GameUnavailable when the game can't be opened at all
                try { return r(path); }
                catch (Exception ex) when (ex is not (OutOfMemoryException or GameUnavailable)) { return null; }
            }

            List<(string Item, int From, List<int> Folders, List<int> Variants, int Copies)> written = [];
            List<(string Item, string Reason)> left;
            bool reconciled;
            try
            {
                VariantRepointWriter.Reconcile(modRoot);
                reconciled = Differs(modRoot, original);
                if (declines.Count > 0 && !VariantRepointWriter.AddDeclines(modRoot, declines))
                    return Fail("the pack's Proteus/variantrepoint.json can't be read, so its declines were not changed");
                var inp = new VariantRepointPlan.Inputs { ModsRoot = mods, ManagedRoot = null, ReadGameFile = ReadGameFile };
                var (writes, planLeft) = VariantRepointOffline.Plan(modRoot, inp);
                left = planLeft;
                if (writes.Count > 0)
                {
                    var outcome = VariantRepointWriter.Apply(modRoot, writes, () => true);
                    if (outcome.Left.Count > 0) return Fail("the fix could not be written (write-failed)");
                    foreach (var w in outcome.Written)
                        written.Add((w.Item.Label, writes.First(x => x.Item == w.Item).Folder, w.Folders, w.Variants, w.Copies));
                }
            }
            catch (GameUnavailable) { return Fail("the game could not be opened (--game)"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                          or InvalidOperationException)
            { return Fail("the fix could not be made (" + ex.GetType().Name + ")"); }

            bool changed = Differs(modRoot, original);
            try
            {
                var dir = Path.GetDirectoryName(output);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string temp = Path.Combine(dir ?? ".", "." + Path.GetFileName(output) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
                try
                {
                    if (changed) Rebuild(zip, entries, modRoot, original, temp, limits);
                    else File.Copy(pack, temp, overwrite: false);
                    File.Move(temp, output, overwrite: true);
                }
                finally
                {
                    try { if (File.Exists(temp)) File.Delete(temp); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
                }
            }
            catch (PackArchive.NotAPack) { return Fail("an entry of the pack could not be carried over (not-a-pack)"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                          or NotSupportedException or InvalidDataException)
            { return Fail("--out could not be written (" + ex.GetType().Name + ")"); }

            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                changed,
                reconciled,
                written = written.Select(w => new { item = w.Item, from = w.From, folders = w.Folders, variants = w.Variants, copies = w.Copies }),
                left = left.Select(l => new { item = l.Item, reason = l.Reason }),
            }, ReportJson));
            return 0;
        }
    }

    /// <summary>A Proteus record the command reads and may rewrite: a repeated copy of one is refused, like a manifest.</summary>
    private static bool IsRecord(string name)
        => name.Equals(RecordEntry, StringComparison.OrdinalIgnoreCase) || name.Equals(MetadataEntry, StringComparison.OrdinalIgnoreCase);

    /// <summary>The files the command may change: the manifests and the Gear variants record (never another Proteus record).</summary>
    private static bool Rewritable(string name) => PackArchive.IsManifest(name) || name.Equals(RecordEntry, StringComparison.OrdinalIgnoreCase);

    /// <summary>The work folder's files now, by entry name, for the allowlist only.</summary>
    private static Dictionary<string, byte[]> Current(string modRoot, IEnumerable<string> names)
    {
        var now = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names.Append(RecordEntry).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var at = Path.Combine(modRoot, name.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(at)) now[name] = File.ReadAllBytes(at);
        }
        return now;
    }

    private static bool Differs(string modRoot, Dictionary<string, byte[]> original)
    {
        var now = Current(modRoot, original.Keys);
        if (now.Keys.Any(k => !original.ContainsKey(k))) return true;
        return original.Any(o => !now.TryGetValue(o.Key, out var b) || !b.AsSpan().SequenceEqual(o.Value));
    }

    /// <summary>
    /// A new pack at <paramref name="temp"/>: every entry of the input in its order and name, content carried over stream
    /// to stream (stopped past its declared length or the carried total), except the rewritable files that changed
    /// (replaced) or are gone (left out); a new Gear variants record is appended.
    /// </summary>
    private static void Rebuild(ZipArchive zip, Dictionary<string, ZipArchiveEntry> entries, string modRoot,
                                Dictionary<string, byte[]> original, string temp, PackReadLimits limits)
    {
        var now = Current(modRoot, original.Keys);
        long carried = 0;
        using var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
        using var outZip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var e in zip.Entries)
        {
            var raw = e.FullName.Replace('\\', '/');
            if (raw.EndsWith('/'))
            {
                // A pack this command writes never carries a marker that could lead outside, whatever the input held.
                if (!ModPath.IsSafeRel(raw.TrimEnd('/'))) throw new PackArchive.NotAPack();
                outZip.CreateEntry(e.FullName).LastWriteTime = e.LastWriteTime;
                continue;
            }
            var name = PenumbraPackage.Normalize(raw);
            bool winner = entries.TryGetValue(name, out var w) && ReferenceEquals(w, e);
            if (winner && Rewritable(name) && original.ContainsKey(name))
            {
                if (!now.TryGetValue(name, out var bytes)) continue;   // removed (an emptied record)
                var replaced = outZip.CreateEntry(e.FullName, CompressionLevel.Optimal);
                replaced.LastWriteTime = e.LastWriteTime;
                using var s = replaced.Open();
                s.Write(bytes);
                continue;
            }
            var copy = outZip.CreateEntry(e.FullName, e.CompressedLength >= e.Length ? CompressionLevel.NoCompression
                                                                                       : CompressionLevel.Fastest);
            copy.LastWriteTime = e.LastWriteTime;
            using (var to = copy.Open()) PackArchive.CopyEntry(e, to, limits, ref carried);
        }
        if (!original.ContainsKey(RecordEntry) && now.TryGetValue(RecordEntry, out var record))
        {
            var added = outZip.CreateEntry(RecordEntry, CompressionLevel.Optimal);
            using var s = added.Open();
            s.Write(record);
        }
    }

    /// <summary>The game's files through Lumina, as <c>--size-set</c> reads them.</summary>
    internal static Func<string, byte[]?> OpenLumina(string game)
    {
        if (!Directory.Exists(game)) throw new DirectoryNotFoundException("no game folder");
        var data = new Lumina.GameData(game);
        return path => data.GetFile(path)?.Data;
    }

    /// <summary>Whether bytes (a UTF-8 BOM allowed) parse as one JSON object, comments and trailing commas allowed.</summary>
    private static bool IsJsonObject(byte[] bytes)
    {
        var span = bytes.AsMemory();
        if (span.Span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) span = span[3..];
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(span, new System.Text.Json.JsonDocumentOptions
                { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object;
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    /// <summary>User-given text echoed in a usage message: control characters out, at most 64 characters.</summary>
    private static string Clip(string text)
    {
        var s = Glb.GlbCommand.Sanitize(text).Replace('\n', '?');
        return s.Length > 64 ? s[..64] + "…" : s;
    }
}
