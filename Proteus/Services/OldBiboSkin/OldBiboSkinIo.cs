using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Proteus.Interop;
using static Proteus.Services.OldBiboSkin.OldBiboSkinPlan;

namespace Proteus.Services.OldBiboSkin;

/// <summary>The stage's worker-side reads in the plugin: files, mod manifests and the shared transfer maps.</summary>
internal sealed class OldBiboSkinFileIo(UVRemapService uvRemap) : OldBiboSkinStage.IIo
{
    public Stamp? Stat(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists ? new Stamp(info.Length, info.LastWriteTimeUtc.Ticks) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public byte[]? Read(string file)
    {
        try { return File.ReadAllBytes(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public bool Exists(string file)
    {
        try { return File.Exists(file); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return false; }
    }

    public IReadOnlyList<PenumbraModMeta.Redirect>? Redirects(string modRoot) => PenumbraModMeta.TryReadAllRedirects(modRoot);

    public IReadOnlyList<GroupInfo>? Groups(string modRoot)
    {
        var groups = PenumbraModMeta.TryReadGroups(modRoot);
        if (groups == null) return null;
        var result = new List<GroupInfo>();
        foreach (var (name, g) in groups)
        {
            bool combining = g.TryGetProperty("Type", out var t) && t.ValueKind == JsonValueKind.String
                             && string.Equals(t.GetString(), "Combining", StringComparison.OrdinalIgnoreCase);
            var options = new List<string>();
            if (g.TryGetProperty("Options", out var opts) && opts.ValueKind == JsonValueKind.Array)
                foreach (var o in opts.EnumerateArray())
                    if (o.ValueKind == JsonValueKind.Object && o.TryGetProperty("Name", out var on)
                        && on.ValueKind == JsonValueKind.String)
                        options.Add(on.GetString() ?? "");
            result.Add(new GroupInfo(name, options, combining));
        }
        return result;
    }

    public UVRemapService.UvConversion? ToGen3() => uvRemap.UvConverter("bibo", "gen3");

    /// <summary>The maps never change while the plugin runs; a missing map is never memoised.</summary>
    public Stamp? MapStamp() => new Stamp(0, 0);

    public IEnumerable<string> SizeFiles(string bodyModRoot, string race)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(bodyModRoot, $"*{race}e0000_*.mdl", SearchOption.AllDirectories).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
        var own = Path.Combine(bodyModRoot, SidecarDiscoveryService.SidecarSubdir) + Path.DirectorySeparatorChar;
        return files.Where(f => !f.StartsWith(own, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>The hop's framework-thread reads in the plugin: Penumbra and the game's own data.</summary>
internal sealed class OldBiboSkinPenumbraIo(PenumbraBridge penumbra, Func<string, bool> gameHas) : IHopIo
{
    public IReadOnlyDictionary<string, string?>? Resolve(IReadOnlyList<string> gamePaths) => penumbra.ResolvePlayerPaths(gamePaths);
    public bool GameHas(string gamePath) => gameHas(gamePath);
    public Dictionary<Guid, string>? Collections() => penumbra.GetCollections();
    public Guid? PlayerCollection() => penumbra.GetPlayerCollectionId();
    public PenumbraBridge.SettingsRead ReadSettings(Guid collection, string modDirectory)
        => penumbra.ReadModSettings(collection, modDirectory);
}
