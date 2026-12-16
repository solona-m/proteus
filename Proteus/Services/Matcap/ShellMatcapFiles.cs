using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Proteus.Services.Matcap;

/// <summary>
/// The file side of overlay row matcaps (plan overlay-row-matcap, D7, D8): finding a named image safely, baking it once per
/// file identity, and copying a picked image into the overlay mod's own <c>Proteus/Matcaps</c>.
/// </summary>
public static class ShellMatcapFiles
{
    /// <summary>The largest file read at all: anything bigger is refused before it is opened as an image.</summary>
    public const long MaxFileBytes = 32L * 1024 * 1024;

    /// <summary>The largest side an overlay matcap's header may declare (D7): refused before decoding.</summary>
    public const int MaxImageSide = 4096;

    /// <summary>Where a name resolved, or why not.</summary>
    public sealed record Resolved(string? Path, string? Status, int Side = 0);

    /// <summary>
    /// Resolve <paramref name="name"/> (D7), in order: a valid bare name, the folder listings (the mod's, the global
    /// library's, then <paramref name="pack"/>), the file size, the header's size (≤ <see cref="MaxImageSide"/>; an
    /// unreadable header is <see cref="ShellMatcapStatus.ImageUnreadable"/>), and square. Nothing is decoded here.
    /// </summary>
    /// <param name="sidecarRoot">The overlay mod's <c>Proteus</c> folder.</param>
    public static Resolved Resolve(string? name, string? sidecarRoot, string? globalFolder, IReadOnlyList<MatcapImage>? pack)
    {
        if (!ShellMatcap.ValidName(name)) return new(null, ShellMatcapStatus.ImageNameInvalid);
        var modFolder = sidecarRoot == null ? null : Path.Combine(sidecarRoot, SidecarDiscoveryService.MatcapsSubdir);
        var found = MatcapImages.Find(name!, globalFolder, modFolder, pack);
        if (found == null) return new(null, ShellMatcapStatus.ImageMissing);
        // Listed under another extension set (the library lists jpg and friends): only PNG, DDS and .tex can be probed.
        if (!ShellMatcap.Extensions.Contains(Path.GetExtension(found.Path), StringComparer.OrdinalIgnoreCase))
            return new(null, ShellMatcapStatus.ImageUnreadable);
        long length;
        try { length = new FileInfo(found.Path).Length; }
        catch { return new(null, ShellMatcapStatus.ImageMissing); }
        if (length > MaxFileBytes) return new(null, ShellMatcapStatus.ImageTooLarge);
        if (TextureLoader.ProbeSize(found.Path) is not { } size) return new(null, ShellMatcapStatus.ImageUnreadable);
        if (size.Width > MaxImageSide || size.Height > MaxImageSide) return new(null, ShellMatcapStatus.ImageTooLarge);
        if (size.Width <= 0 || size.Height <= 0) return new(null, ShellMatcapStatus.ImageUnreadable);
        if (size.Width != size.Height) return new(null, ShellMatcapStatus.ImageNotSquare);
        if (MatcapImages.BakeSide(size.Width, size.Height, out _) is not { } side)
            return new(null, ShellMatcapStatus.ImageUnreadable);
        return new(found.Path, null, side);
    }

    // ── bake cache (D7, EDGE-41) ─────────────────────────────────────────────────────────────────────────────
    /// <summary>One baked image: the RGBA at its bake side, and the content hash of those bytes.</summary>
    public sealed record Baked(byte[] Rgba, int Side, ulong Hash);

    private const int BakeCacheEntries = 8;
    private static readonly LinkedList<((string Path, long Length, DateTime Mtime) Key, Baked Value)> bakeOrder = new();
    private static readonly object bakeGate = new();

    /// <summary>How many times <see cref="BakeCached"/> has decoded a file (for the tests).</summary>
    internal static int Decodes;

    /// <summary>
    /// The RGBA of <paramref name="path"/> resampled to its bake side, decoded once while (path, length, last write) is
    /// unchanged. Null when it cannot be read. <paramref name="decode"/> is the loader's decode, injectable for tests.
    /// </summary>
    public static Baked? BakeCached(string path, int side, Func<string, int, byte[]?> decode)
    {
        (string, long, DateTime) key;
        try
        {
            var info = new FileInfo(path);
            key = (Path.GetFullPath(path), info.Length, info.LastWriteTimeUtc);
        }
        catch { return null; }
        lock (bakeGate)
        {
            for (var node = bakeOrder.First; node != null; node = node.Next)
                if (node.Value.Key == key && node.Value.Value.Side == side)
                {
                    bakeOrder.Remove(node);
                    bakeOrder.AddFirst(node);
                    return node.Value.Value;
                }
        }
        System.Threading.Interlocked.Increment(ref Decodes);
        var rgba = decode(path, side);
        if (rgba == null || rgba.Length < side * side * 4) return null;
        var baked = new Baked(rgba, side, Hash(rgba));
        lock (bakeGate)
        {
            bakeOrder.AddFirst((key, baked));
            while (bakeOrder.Count > BakeCacheEntries) bakeOrder.RemoveLast();
        }
        return baked;
    }

    internal static void ClearBakeCache() { lock (bakeGate) bakeOrder.Clear(); }

    private static ulong Hash(byte[] data)
    {
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(data, digest);
        return BitConverter.ToUInt64(digest);
    }

    // ── copy on pick (D8) ────────────────────────────────────────────────────────────────────────────────────
    /// <summary>The name stored after a copy, or why it failed.</summary>
    public sealed record Copied(string? StoredName, string? Error);

    /// <summary>
    /// Copy <paramref name="sourcePath"/> into <c>&lt;sidecarRoot&gt;/Matcaps</c> (D8): an identical file already there is
    /// reused; a different file under the name gets <c>&lt;stem&gt; (2)&lt;ext&gt;</c> and so on; written to a temp file, then
    /// moved into place. The destination goes through <see cref="ModPath.TryResolve"/>, inside <c>Matcaps</c> only.
    /// Heavy: call on a worker.
    /// </summary>
    public static Copied CopyIntoMod(string sidecarRoot, string sourcePath)
    {
        try
        {
            var name = Path.GetFileName(sourcePath);
            if (!ShellMatcap.ValidName(name)) return new(null, "name");
            if (new FileInfo(sourcePath).Length > MaxFileBytes) return new(null, "size");   // before reading any of it
            var bytes = File.ReadAllBytes(sourcePath);
            if (bytes.LongLength > MaxFileBytes) return new(null, "size");
            var stem = Path.GetFileNameWithoutExtension(name);
            var ext = Path.GetExtension(name);
            for (int n = 1; n < 100; n++)
            {
                var candidate = n == 1 ? name : $"{stem} ({n}){ext}";
                if (candidate.Length > ShellMatcap.MaxNameLength) return new(null, "name");
                var rel = SidecarDiscoveryService.MatcapsSubdir + "/" + candidate;
                if (!ModPath.TryResolve(sidecarRoot, rel, out var full, within: SidecarDiscoveryService.MatcapsSubdir))
                    return new(null, "path");
                if (File.Exists(full))
                {
                    // The same picture already there is reused; read only one of the same length.
                    if (new FileInfo(full).Length == bytes.LongLength && bytes.AsSpan().SequenceEqual(File.ReadAllBytes(full)))
                        return new(candidate, null);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                var tmp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(tmp, bytes);
                    File.Move(tmp, full, overwrite: false);
                    return new(candidate, null);
                }
                catch (IOException) when (File.Exists(full))
                {
                    continue;   // another file took the name meanwhile: never overwritten, try the next
                }
                finally
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                }
            }
            return new(null, "clash");
        }
        catch (Exception ex)
        {
            return new(null, ex.Message);
        }
    }
}
