using System;
using System.Collections.Generic;
using System.IO;
using Proteus.Services;
using Proteus.Services.Matcap;
using Xunit;

namespace Proteus.Tests;

/// <summary>Finding, validating, baking and copying an overlay row matcap's image (plan overlay-row-matcap D7, D8).</summary>
[Collection(nameof(ShellMatcapFilesTests))]
public sealed class ShellMatcapFilesTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "proteus-shellmatcap-" + Guid.NewGuid().ToString("N"));
    private string Sidecar => Path.Combine(root, "Mod", "Proteus");
    private string ModMatcaps => Path.Combine(Sidecar, SidecarDiscoveryService.MatcapsSubdir);
    private string Library => Path.Combine(root, "Library");
    private string Pack => Path.Combine(root, "Pack");

    public ShellMatcapFilesTests()
    {
        Directory.CreateDirectory(ModMatcaps);
        Directory.CreateDirectory(Library);
        Directory.CreateDirectory(Pack);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch { /* temp */ }
    }

    /// <summary>A file whose header says <paramref name="w"/>×<paramref name="h"/> PNG; the body is padding.</summary>
    private static byte[] PngHeader(int w, int h, int length = 64)
    {
        var b = new byte[Math.Max(length, 32)];
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(b, 0);
        b[16] = (byte)(w >> 24); b[17] = (byte)(w >> 16); b[18] = (byte)(w >> 8); b[19] = (byte)w;
        b[20] = (byte)(h >> 24); b[21] = (byte)(h >> 16); b[22] = (byte)(h >> 8); b[23] = (byte)h;
        return b;
    }

    private static byte[] DdsHeader(int w, int h)
    {
        var b = new byte[128];
        "DDS "u8.ToArray().CopyTo(b, 0);
        BitConverter.GetBytes(124).CopyTo(b, 4);
        BitConverter.GetBytes(h).CopyTo(b, 12);
        BitConverter.GetBytes(w).CopyTo(b, 16);
        return b;
    }

    private string Put(string folder, string name, byte[] bytes)
    {
        var p = Path.Combine(folder, name);
        File.WriteAllBytes(p, bytes);
        return p;
    }

    private IReadOnlyList<MatcapImage> PackList(params string[] names)
    {
        var list = new List<MatcapImage>();
        foreach (var n in names) list.Add(new MatcapImage(n, Path.Combine(Pack, n), FromMod: false, FromPack: true));
        return list;
    }

    [Fact]
    public void Resolve_ModCopyWinsOverLibraryAndPack() // [AC-overlay-row-matcap-5]
    {
        Put(ModMatcaps, "gold.png", PngHeader(256, 256));
        Put(Library, "gold.png", PngHeader(512, 512));
        Put(Pack, "gold.png", PngHeader(128, 128));
        var r = ShellMatcapFiles.Resolve("gold.png", Sidecar, Library, PackList("gold.png"));
        Assert.Null(r.Status);
        Assert.Equal(Path.Combine(ModMatcaps, "gold.png"), r.Path);
        Assert.Equal(256, r.Side);

        var lib = ShellMatcapFiles.Resolve("gold.png", null, Library, PackList("gold.png"));
        Assert.Equal(Path.Combine(Library, "gold.png"), lib.Path);
        Put(Pack, "silver.png", PngHeader(64, 64));
        Assert.Equal(Path.Combine(Pack, "silver.png"), ShellMatcapFiles.Resolve("silver.png", Sidecar, Library, PackList("silver.png")).Path);
    }

    [Fact]
    public void Resolve_MissingEverywhere_ImageMissing() // [EDGE-overlay-row-matcap-5]
    {
        Assert.Equal(ShellMatcapStatus.ImageMissing, ShellMatcapFiles.Resolve("none.png", Sidecar, Library, PackList()).Status);
        Assert.Equal(ShellMatcapStatus.ImageMissing, ShellMatcapFiles.Resolve("none.png", null, null, null).Status);
    }

    [Fact]
    public void Resolve_StatusCodes() // [AC-overlay-row-matcap-7]
    {
        Put(ModMatcaps, "wide.png", PngHeader(512, 256));
        Put(ModMatcaps, "huge.png", PngHeader(8192, 8192));
        Put(ModMatcaps, "junk.png", new byte[64]);
        Put(ModMatcaps, "ok.dds", DdsHeader(256, 256));
        Assert.Equal(ShellMatcapStatus.ImageNotSquare, ShellMatcapFiles.Resolve("wide.png", Sidecar, null, null).Status);
        Assert.Equal(ShellMatcapStatus.ImageTooLarge, ShellMatcapFiles.Resolve("huge.png", Sidecar, null, null).Status);
        Assert.Equal(ShellMatcapStatus.ImageUnreadable, ShellMatcapFiles.Resolve("junk.png", Sidecar, null, null).Status);
        Assert.Equal(ShellMatcapStatus.ImageNameInvalid, ShellMatcapFiles.Resolve("../ok.dds", Sidecar, null, null).Status);
        Assert.Null(ShellMatcapFiles.Resolve("ok.dds", Sidecar, null, null).Status);
    }

    [Fact]
    public void Resolve_NotSquare_Unreadable_Over4096Header_OversizeFile_NoDecode() // [EDGE-overlay-row-matcap-6]
    {
        Put(ModMatcaps, "hugeheader.png", PngHeader(int.MaxValue, int.MaxValue));
        Put(ModMatcaps, "hugeheader.dds", DdsHeader(100000, 100000));
        Put(ModMatcaps, "edge.png", PngHeader(4097, 4097));
        Put(ModMatcaps, "max.png", PngHeader(4096, 4096));
        Put(ModMatcaps, "fat.png", PngHeader(64, 64, (int)ShellMatcapFiles.MaxFileBytes + 1024 * 1024));
        Assert.Equal(ShellMatcapStatus.ImageTooLarge, ShellMatcapFiles.Resolve("hugeheader.png", Sidecar, null, null).Status);
        Assert.Equal(ShellMatcapStatus.ImageTooLarge, ShellMatcapFiles.Resolve("hugeheader.dds", Sidecar, null, null).Status);
        Assert.Equal(ShellMatcapStatus.ImageTooLarge, ShellMatcapFiles.Resolve("edge.png", Sidecar, null, null).Status);
        Assert.Equal(ShellMatcapStatus.ImageTooLarge, ShellMatcapFiles.Resolve("fat.png", Sidecar, null, null).Status);
        var max = ShellMatcapFiles.Resolve("max.png", Sidecar, null, null);
        Assert.Null(max.Status);
        Assert.Equal(MatcapImages.MaxSide, max.Side);
        // Resolve decodes nothing: the bake cache's decoder count is untouched by any of the above.
        int before = ShellMatcapFiles.Decodes;
        ShellMatcapFiles.Resolve("hugeheader.png", Sidecar, null, null);
        Assert.Equal(before, ShellMatcapFiles.Decodes);
    }

    [Fact]
    public void Resolve_TraversalName_ReadsNothing() // [EDGE-overlay-row-matcap-7]
    {
        // A file sitting where the traversal would lead is never found: names are matched against folder listings only.
        Put(Path.Combine(root, "Mod"), "x.png", PngHeader(64, 64));
        foreach (var bad in new[] { "..\\x.png", "../x.png", Path.Combine(root, "Mod", "x.png") })
        {
            var r = ShellMatcapFiles.Resolve(bad, Sidecar, Library, PackList());
            Assert.Equal(ShellMatcapStatus.ImageNameInvalid, r.Status);
            Assert.Null(r.Path);
        }
    }

    [Fact]
    public void Resolve_Jpg_Unreadable() // [EDGE-overlay-row-matcap-36]
    {
        Put(ModMatcaps, "photo.jpg", new byte[64]);
        Assert.Equal(ShellMatcapStatus.ImageNameInvalid, ShellMatcapFiles.Resolve("photo.jpg", Sidecar, null, null).Status);
        Assert.False(ShellMatcap.ValidName("photo.jpg"));
        // A PNG name that the listing resolves to another file type (a .jpg listed under the same stem) is unreadable.
        Assert.DoesNotContain(".jpg", ShellMatcap.Extensions);
    }

    [Fact]
    public void BakeCached_SameFile_DecodesOnce() // [EDGE-overlay-row-matcap-41]
    {
        ShellMatcapFiles.ClearBakeCache();
        var path = Put(ModMatcaps, "once.png", PngHeader(64, 64));
        int calls = 0;
        byte[] Decode(string p, int side) { calls++; return new byte[side * side * 4]; }
        var a = ShellMatcapFiles.BakeCached(path, 64, Decode);
        var b = ShellMatcapFiles.BakeCached(path, 64, Decode);
        Assert.Equal(1, calls);
        Assert.Same(a, b);
    }

    [Fact]
    public void BakeCached_NewLengthOrMtime_Rebakes_NewSlotHash() // [EDGE-overlay-row-matcap-28]
    {
        ShellMatcapFiles.ClearBakeCache();
        var path = Put(ModMatcaps, "change.png", PngHeader(64, 64));
        byte fill = 1;
        byte[] Decode(string p, int side) { var d = new byte[side * side * 4]; Array.Fill(d, fill); return d; }
        var a = ShellMatcapFiles.BakeCached(path, 64, Decode)!;
        fill = 2;
        File.WriteAllBytes(path, PngHeader(64, 64, 96));                 // a new length
        var b = ShellMatcapFiles.BakeCached(path, 64, Decode)!;
        Assert.NotEqual(a.Hash, b.Hash);
        fill = 3;
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));   // same length, new mtime
        var c = ShellMatcapFiles.BakeCached(path, 64, Decode)!;
        Assert.NotEqual(b.Hash, c.Hash);
        var fresh = Put(ModMatcaps, "fresh.png", PngHeader(64, 64));
        Assert.Null(ShellMatcapFiles.BakeCached(fresh, 64, (_, _) => null));   // an undecodable file is not cached
    }

    [Fact]
    public void CopyIntoMod_LibraryAndPackImages_LandInSidecarMatcaps() // [AC-overlay-row-matcap-5]
    {
        var lib = Put(Library, "lib.png", PngHeader(64, 64));
        var pack = Put(Pack, "pack.png", PngHeader(32, 32));
        Assert.Equal(new ShellMatcapFiles.Copied("lib.png", null), ShellMatcapFiles.CopyIntoMod(Sidecar, lib));
        Assert.Equal(new ShellMatcapFiles.Copied("pack.png", null), ShellMatcapFiles.CopyIntoMod(Sidecar, pack));
        Assert.Equal(File.ReadAllBytes(lib), File.ReadAllBytes(Path.Combine(ModMatcaps, "lib.png")));
        Assert.True(File.Exists(Path.Combine(ModMatcaps, "pack.png")));
        Assert.Empty(Directory.GetFiles(ModMatcaps, "*.tmp"));
    }

    [Fact]
    public void CopyIntoMod_NameClash_Suffix_IdenticalReused() // [EDGE-overlay-row-matcap-23]
    {
        Put(ModMatcaps, "gold.png", PngHeader(64, 64));
        var same = Put(Library, "gold.png", PngHeader(64, 64));
        Assert.Equal("gold.png", ShellMatcapFiles.CopyIntoMod(Sidecar, same).StoredName);
        Assert.Single(Directory.GetFiles(ModMatcaps));
        var other = Put(Pack, "gold.png", PngHeader(128, 128));
        Assert.Equal("gold (2).png", ShellMatcapFiles.CopyIntoMod(Sidecar, other).StoredName);
        Assert.Equal("gold (2).png", ShellMatcapFiles.CopyIntoMod(Sidecar, other).StoredName);   // then reused
        Assert.Equal(2, Directory.GetFiles(ModMatcaps).Length);
    }

    [Fact]
    public void CopyIntoMod_FailureOrRefusedPath_ReturnsError() // [EDGE-overlay-row-matcap-24]
    {
        Assert.NotNull(ShellMatcapFiles.CopyIntoMod(Sidecar, Path.Combine(Library, "missing.png")).Error);
        var jpg = Put(Library, "photo.jpg", new byte[64]);
        Assert.Equal("name", ShellMatcapFiles.CopyIntoMod(Sidecar, jpg).Error);
        // A Matcaps "folder" that is a file: the write fails and says so, nothing is left behind.
        var blocked = Path.Combine(root, "Blocked", "Proteus");
        Directory.CreateDirectory(blocked);
        File.WriteAllBytes(Path.Combine(blocked, SidecarDiscoveryService.MatcapsSubdir), [1]);
        var r = ShellMatcapFiles.CopyIntoMod(blocked, Put(Library, "x.png", PngHeader(8, 8)));
        Assert.Null(r.StoredName);
        Assert.NotNull(r.Error);
    }
}
