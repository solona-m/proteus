extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using static Proteus.Services.VariantRepointPlan;
using static Proteus.Tests.VariantRepointTestKit;
using PackArchive = RefitCli::Proteus.Refit.PackArchive;
using PackReadLimits = RefitCli::Proteus.Refit.PackReadLimits;
using RefitProgram = RefitCli::Proteus.Refit.Program;
using VariantRepointCommand = RefitCli::Proteus.Refit.VariantRepointCommand;

namespace Proteus.Tests;

/// <summary><c>--variant-repoint</c> on the owner's game install and solona.art's packs (skipped elsewhere).</summary>
[Trait("Speed", "Slow")]   // opens the game data; reads real packs
public sealed class VariantRepointPackLocalTests(ITestOutputHelper output) : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("proteus-vr-local-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* temp */ }
    }

    private const string OrlayaPack = LocalData.SolonaArt + ":out/orlaya/Orlaya - by Solona.pmp";

    private static string Hash(string file)
    {
        using var s = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    private static string Required(Dictionary<string, string> opts, string key)
        => opts.TryGetValue(key, out var v) && v.Length > 0 ? v : throw new RefitProgram.UsageException($"--{key} is required.");

    private static (int Code, string Out, string Err) Run(string pack, string output, Func<string, byte[]?> game)
    {
        var opts = new Dictionary<string, string>
            { ["variant-repoint"] = pack, ["game"] = LocalData.Path(LocalData.GameData), ["out"] = output };
        var o = new StringWriter();
        var e = new StringWriter();
        int code = VariantRepointCommand.Run(opts, Required, o, e, _ => game);
        return (code, o.ToString(), e.ToString());
    }

    [LocalDataFact(LocalData.GameData)]
    [Trait("Plan", "AC-refit-variant-repoint-1")]
    public void PackLocal_RealImc_CopiesToTheGamesFolders()
    {
        var read = VariantRepointCommand.OpenLumina(LocalData.Path(LocalData.GameData));
        (Item Item, int Source, SortedSet<int> Folders)? pick = null;
        for (int set = 1; set <= 300 && pick == null; set++)
        {
            var item = new Item('e', set, "top");
            if (ImcEntrySource.GameEntries(read, item.SetTag, item.SlotLabel) is not { } entries) continue;
            var folders = new SortedSet<int>(entries.Select(x => (int)x.MaterialId).Where(m => m > 0));
            if (folders.Count >= 2) pick = (item, folders.Min, folders);
        }
        Assert.True(pick != null, "no e0001–e0300 Body with two material folders");
        var (it, source, all) = pick!.Value;
        output.WriteLine($"{it.Label}: folders {string.Join(",", all)}");

        using var kit = new VariantRepointTestKit();
        var mod = kit.Mod("Real", new()
        {
            [ModelPath(it)] = "top.mdl",
            [MaterialPath(it, source)] = "top_a.mtrl",
        });
        Pack(mod, Path.Combine(dir, "in.pmp"));
        var o = new StringWriter();
        var e = new StringWriter();
        int code = RefitProgram.Dispatch(["--variant-repoint", Path.Combine(dir, "in.pmp"), "--game", LocalData.Path(LocalData.GameData),
                                          "--out", Path.Combine(dir, "out.pmp")], o, e);
        Assert.True(code == 0, o + e.ToString());
        output.WriteLine(o.ToString().Trim());
        var w = Assert.Single(JsonDocument.Parse(o.ToString()).RootElement.GetProperty("written").EnumerateArray());
        Assert.Equal(all.Where(f => f != source), w.GetProperty("folders").EnumerateArray().Select(x => x.GetInt32()));
    }

    [LocalDataFact(LocalData.GameData, OrlayaPack)]
    [Trait("Plan", "AC-refit-variant-repoint-3")]
    [Trait("Plan", "EDGE-refit-variant-repoint-1")]
    public void PackLocal_Orlaya_LeftSeveralVariants()
    {
        var pack = LocalData.Path(OrlayaPack);
        var hash = Hash(pack);
        var outPath = Path.Combine(dir, "orlaya.pmp");
        var (code, o, e) = Run(pack, outPath, VariantRepointCommand.OpenLumina(LocalData.Path(LocalData.GameData)));
        Assert.True(code == 0, o + e);
        output.WriteLine(o.Trim());
        var r = JsonDocument.Parse(o).RootElement;
        Assert.False(r.GetProperty("changed").GetBoolean());
        Assert.Contains(r.GetProperty("left").EnumerateArray(),
                        l => l.GetProperty("item").GetString() == "e6221 Body" && l.GetProperty("reason").GetString() == "several-variants");
        Assert.Equal(hash, Hash(outPath));
        Assert.Equal(hash, Hash(pack));
    }

    [LocalDataFact(LocalData.GameData, LocalData.SolonaArt + ":out")]
    [Trait("Plan", "AC-refit-variant-repoint-1")]
    public void PackLocal_RealOutPack_OneFolder()
    {
        var read = VariantRepointCommand.OpenLumina(LocalData.Path(LocalData.GameData));
        var packs = Directory.EnumerateDirectories(LocalData.Path(LocalData.SolonaArt + ":out"))
                             .SelectMany(d => Directory.EnumerateFiles(d, "*.pmp"))
                             .Order(StringComparer.Ordinal).ToList();
        string? chosen = null;
        foreach (var pack in packs)
            if (PlansAWrite(pack, read)) { chosen = pack; break; }
        Assert.True(chosen != null, $"none of {packs.Count} packs in out/ has a one-folder item the game's IMC sends elsewhere");
        output.WriteLine(Path.GetFileName(chosen));

        var hash = Hash(chosen!);
        var once = Path.Combine(dir, "once.pmp");
        var (code, o, e) = Run(chosen!, once, read);
        Assert.True(code == 0, o + e);
        output.WriteLine(o.Trim());
        var written = JsonDocument.Parse(o).RootElement.GetProperty("written").EnumerateArray().ToList();
        Assert.NotEmpty(written);
        Assert.Equal(hash, Hash(chosen!));

        // Every added key is a source key moved to a copied folder, same container, same file; every folder in the IMC.
        var before = Unpacked(chosen!, "before");
        var after = Unpacked(once, "after");
        var added = PenumbraModMeta.ReadContainerRedirects(after)
                                   .Where(a => !PenumbraModMeta.ReadContainerRedirects(before)
                                                   .Any(b => b.Container.SameAs(a.Container) && PenumbraModMeta.SameFile(b.GamePath, a.GamePath)))
                                   .ToList();
        Assert.NotEmpty(added);
        var src = PenumbraModMeta.ReadContainerRedirects(before);
        foreach (var a in added)
            Assert.Contains(src, s => s.Container.SameAs(a.Container) && PenumbraModMeta.SameFile(s.File, a.File)
                                      && PenumbraModMeta.SameFile(InFolder(s.GamePath, FolderOf(a.GamePath)), a.GamePath));
        foreach (var w in written)
        {
            var label = w.GetProperty("item").GetString()!;
            var item = ItemOfLabel(label);
            var folders = new SortedSet<int>(ImcEntrySource.GameEntries(read, item.SetTag, item.SlotLabel)!.Select(x => (int)x.MaterialId));
            Assert.All(w.GetProperty("folders").EnumerateArray(), f => Assert.Contains(f.GetInt32(), folders));
        }

        // Non-manifest entries carried over; a second run changes nothing.
        var inNames = ReadPackEntries(chosen!).Select(x => x.Name).ToList();
        Assert.Equal(inNames.Append("Proteus/variantrepoint.json"), ReadPackEntries(once).Select(x => x.Name)
                     .Where(n => inNames.Contains(n) || n == "Proteus/variantrepoint.json"));
        var twice = Path.Combine(dir, "twice.pmp");
        var second = Run(once, twice, read);
        Assert.True(second.Code == 0, second.Out + second.Err);
        Assert.False(JsonDocument.Parse(second.Out).RootElement.GetProperty("changed").GetBoolean());
        Assert.Equal(Hash(once), Hash(twice));
    }

    /// <summary>Whether the offline plan, on the pack's manifests alone, writes anything.</summary>
    private bool PlansAWrite(string pack, Func<string, byte[]?> read)
    {
        string work = Path.Combine(dir, "probe-" + Guid.NewGuid().ToString("N")[..8]);
        string mods = Path.Combine(work, "mods"), root = Path.Combine(mods, "pack");
        try
        {
            using var zip = ZipFile.OpenRead(pack);
            var entries = PackArchive.CheckEntries(zip, PackReadLimits.Default);
            foreach (var (name, bytes) in PackArchive.ReadManifests(entries, PackReadLimits.Default,
                                                                    ["Proteus/variantrepoint.json", "Proteus/metadata.json"]))
            {
                var at = Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(at)!);
                File.WriteAllBytes(at, bytes);
            }
            var inp = new Inputs { ModsRoot = mods, ManagedRoot = null, ReadGameFile = read };
            return VariantRepointOffline.Plan(root, inp).Writes.Count > 0;
        }
        catch (Exception ex) when (ex is PackArchive.NotAPack or InvalidDataException or IOException) { return false; }
        finally { try { Directory.Delete(work, recursive: true); } catch { /* temp */ } }
    }

    /// <summary>A pack's manifests unpacked into a folder of their own, read through the CLI's own guarded reader.</summary>
    private string Unpacked(string pack, string name)
    {
        var root = Path.Combine(dir, name);
        Directory.CreateDirectory(root);
        using var zip = ZipFile.OpenRead(pack);
        var entries = PackArchive.CheckEntries(zip, PackReadLimits.Default);
        foreach (var (entry, bytes) in PackArchive.ReadManifests(entries, PackReadLimits.Default))
            File.WriteAllBytes(Path.Combine(root, entry), bytes);
        return root;
    }

    private static int FolderOf(string gamePath)
    {
        var at = gamePath.Replace('\\', '/').IndexOf("/material/v", StringComparison.OrdinalIgnoreCase);
        return int.Parse(gamePath.AsSpan(at + "/material/v".Length, 4));
    }

    private static Item ItemOfLabel(string label)
    {
        var tag = label[..5];
        foreach (var s in new[] { "met", "top", "glv", "dwn", "sho", "ear", "nek", "wrs", "rir", "ril" })
            if (ItemFor(s, int.Parse(tag[1..])) is { } i && i.Kind == tag[0] && i.Label == label) return i;
        throw new InvalidOperationException(label);
    }
}
