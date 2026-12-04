using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Proteus.Services;

namespace Proteus.Refit;

/// <summary>
/// The bounds kept on a stranger's <c>.pmp</c> while its entries are listed and its manifests read
/// (<see cref="PackArchive"/>). <c>--glb</c> projects its own <c>GlbLimits</c> onto it; <c>--variant-repoint</c> also
/// uses <see cref="MaxCarriedBytes"/> when it rebuilds a pack.
/// </summary>
internal sealed record PackReadLimits
{
    public static readonly PackReadLimits Default = new();

    /// <summary>Most entries an archive may list.</summary>
    public int MaxEntries { get; init; } = 65_536;

    /// <summary>Most bytes one manifest (or Proteus record) may inflate to.</summary>
    public long MaxManifestBytes { get; init; } = 16L << 20;

    /// <summary>Most bytes all the manifests (and records) together may inflate to.</summary>
    public long MaxManifestTotalBytes { get; init; } = 64L << 20;

    /// <summary>Most v3 group files a pack may carry.</summary>
    public int MaxGroupFiles { get; init; } = 1024;

    /// <summary>Most bytes carried over, every entry together, when a pack is rebuilt.</summary>
    public long MaxCarriedBytes { get; init; } = 4L << 30;

    /// <summary>Test seam: counts the bytes read from each capped entry.</summary>
    public Action<string, long>? BytesRead { get; init; }
}

/// <summary>
/// Reading a <c>.pmp</c> only through its own archive, under caps: the entry list checked (count, names that could lead
/// outside, repeated manifests), the manifests read each under a cap and all under one total, an entry that inflates past
/// what it declares stopped. Anything it refuses throws <see cref="NotAPack"/>. Shared by <c>--glb</c> and
/// <c>--variant-repoint</c>.
/// </summary>
internal static class PackArchive
{
    /// <summary>The archive is not a pack this tool will read (malformed, hostile, or over a cap).</summary>
    internal sealed class NotAPack() : Exception("not-a-pack");

    /// <summary>A root manifest: <c>meta.json</c>, <c>default_mod.json</c> or a v3 <c>group_*.json</c>.</summary>
    public static bool IsManifest(string name)
        => !name.Contains('/')
        && (name.Equals("meta.json", StringComparison.OrdinalIgnoreCase)
            || name.Equals("default_mod.json", StringComparison.OrdinalIgnoreCase)
            || (name.StartsWith("group_", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Every entry by normalised name. Too many entries, or any name that could lead outside → <see cref="NotAPack"/>.
    /// A repeated name is refused for a manifest, and for any name <paramref name="noRepeat"/> also names; otherwise the
    /// last copy wins, as an extraction in order keeps it. A malformed central directory throws
    /// <see cref="InvalidDataException"/> (it is read lazily).
    /// </summary>
    public static Dictionary<string, ZipArchiveEntry> CheckEntries(ZipArchive zip, PackReadLimits limits,
                                                                   Func<string, bool>? noRepeat = null)
    {
        if (zip.Entries.Count > limits.MaxEntries) throw new NotAPack();
        var result = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            var raw = e.FullName.Replace('\\', '/');
            if (raw.EndsWith('/')) continue;   // directory markers
            if (!ModPath.IsSafeRel(raw)) throw new NotAPack();
            var name = PenumbraPackage.Normalize(raw);
            if (result.ContainsKey(name) && (IsManifest(name) || noRepeat?.Invoke(name) == true)) throw new NotAPack();
            result[name] = e;
        }
        return result;
    }

    /// <summary>
    /// The manifests, and any <paramref name="extra"/> entries that are there (Proteus records), each read under
    /// <see cref="PackReadLimits.MaxManifestBytes"/> and all under <see cref="PackReadLimits.MaxManifestTotalBytes"/>.
    /// Too many group files, an entry over a cap or unreadable, or no <c>meta.json</c> → <see cref="NotAPack"/>.
    /// </summary>
    public static Dictionary<string, byte[]> ReadManifests(Dictionary<string, ZipArchiveEntry> entries, PackReadLimits limits,
                                                           IEnumerable<string>? extra = null)
    {
        var read = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var names = entries.Keys.Where(IsManifest).ToList();
        if (names.Count(n => n.StartsWith("group_", StringComparison.OrdinalIgnoreCase)) > limits.MaxGroupFiles)
            throw new NotAPack();
        foreach (var x in extra ?? [])
            if (entries.ContainsKey(x) && !names.Contains(x, StringComparer.OrdinalIgnoreCase)) names.Add(x);
        long total = 0;
        foreach (var name in names)
        {
            // Each under its own cap, and all of them under one total: a pack of padded group files can't make the parse
            // start from gigabytes.
            long cap = Math.Min(limits.MaxManifestBytes, limits.MaxManifestTotalBytes - total);
            read[name] = ReadCapped(entries[name], name, cap, limits.BytesRead, out long n) ?? throw new NotAPack();
            total += n;
        }
        if (!read.ContainsKey("meta.json")) throw new NotAPack();
        return read;
    }

    /// <summary>
    /// An entry's bytes, or null when it declares or inflates past <paramref name="cap"/> or can't be read.
    /// <paramref name="read"/> is how many bytes were inflated, kept or not. The declared size is checked first, but an
    /// entry can inflate past what it declares: the <c>total &gt; cap</c> stop below is what bounds it.
    /// </summary>
    public static byte[]? ReadCapped(ZipArchiveEntry entry, string name, long cap, Action<string, long>? bytesRead, out long read)
    {
        read = 0;
        if (entry.Length > cap) return null;
        try
        {
            using var src = entry.Open();
            using var mem = new MemoryStream(entry.Length is > 0 and < int.MaxValue ? (int)Math.Min(entry.Length, cap) : 0);
            var buf = new byte[81920];
            long total = 0;
            int n;
            while ((n = src.Read(buf, 0, (int)Math.Min(buf.Length, cap + 1 - total))) > 0)
            {
                total += n;
                read = total;
                if (total > cap)
                {
                    bytesRead?.Invoke(name, total);
                    return null;
                }
                mem.Write(buf, 0, n);
            }
            bytesRead?.Invoke(name, total);
            return mem.ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { return null; }
    }

    /// <summary>
    /// Copy one entry's content into <paramref name="to"/>, as it inflates: never past what it declares, and never so far
    /// that <paramref name="carried"/> (every entry copied so far) passes <see cref="PackReadLimits.MaxCarriedBytes"/>.
    /// The bytes must be exactly what the entry declares, length and CRC-32: .NET stops an entry at its declared length,
    /// so one that holds more reads back cut short, and would otherwise be carried over truncated. Any of these, or an
    /// unreadable entry → <see cref="NotAPack"/>.
    /// </summary>
    public static void CopyEntry(ZipArchiveEntry entry, Stream to, PackReadLimits limits, ref long carried)
    {
        if (entry.Length > limits.MaxCarriedBytes - carried) throw new NotAPack();
        try
        {
            using var src = entry.Open();
            var buf = new byte[81920];
            long total = 0;
            uint crc = Crc32.Start;
            int n;
            // A damaged input (cut short, unreadable) is the pack's fault, not --out's: its read errors are NotAPack.
            int Next()
            {
                try { return src.Read(buf, 0, buf.Length); }
                catch (IOException) { throw new NotAPack(); }
            }
            while ((n = Next()) > 0)
            {
                total += n;
                if (total > entry.Length || carried + total > limits.MaxCarriedBytes) throw new NotAPack();
                crc = Crc32.Update(crc, buf.AsSpan(0, n));
                to.Write(buf, 0, n);
            }
            if (total != entry.Length || Crc32.Finish(crc) != entry.Crc32) throw new NotAPack();
            carried += total;
        }
        catch (Exception ex) when (ex is InvalidDataException) { throw new NotAPack(); }
    }

    /// <summary>Whether bytes read from an entry are exactly what it declares (length and CRC-32).</summary>
    public static bool Matches(ZipArchiveEntry entry, ReadOnlySpan<byte> bytes)
        => bytes.Length == entry.Length && Crc32.Finish(Crc32.Update(Crc32.Start, bytes)) == entry.Crc32;

    /// <summary>The zip format's CRC-32 (IEEE, reflected 0xEDB88320).</summary>
    private static class Crc32
    {
        public const uint Start = 0xFFFFFFFF;

        private static readonly uint[] Table = Enumerable.Range(0, 256).Select(i =>
        {
            uint c = (uint)i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            return c;
        }).ToArray();

        public static uint Update(uint crc, ReadOnlySpan<byte> bytes)
        {
            foreach (byte b in bytes) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc;
        }

        public static uint Finish(uint crc) => crc ^ 0xFFFFFFFF;
    }
}
