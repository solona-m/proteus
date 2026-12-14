using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// <see cref="PenumbraModMeta.NewMetaJsonWithDefaultData"/>: a whole v4 manifest with its default data, written in one
/// go as the accessory's last file. It must read back through Proteus's own readers exactly as the scaffold-then-
/// redirects pair it replaces would.
/// </summary>
public class PenumbraModMetaManifestTests : IDisposable
{
    private readonly string temp = Path.Combine(Path.GetTempPath(), "proteus-manifest-tests", Guid.NewGuid().ToString("N"));

    public PenumbraModMetaManifestTests() => Directory.CreateDirectory(temp);
    public void Dispose() { try { Directory.Delete(temp, true); } catch { /* best effort */ } }

    private static readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chara/equipment/e0051/texture/v01_c0201e0051_top_n_pacc0a1b2c3d.tex"] = "chara/equipment/e0051/texture/v01_c0201e0051_top_n_pacc0a1b2c3d.tex",
        ["chara/equipment/e0051/texture/v01_c0201e0051_top_m_pacc0a1b2c3d.tex"] = "chara/equipment/e0051/texture/v01_c0201e0051_top_m_pacc0a1b2c3d.tex",
    };

    private static Dictionary<string, string> Swaps => new() { [ModCreationService.DummySwapPath] = ModCreationService.DummySwapPath };

    [Fact]
    [Trait("Plan", "AC-parts-accessory-1")]
    [Trait("Plan", "EDGE-parts-accessory-40")]
    public void NewMetaJsonWithDefaultData_reads_back()
    {
        var dir = Path.Combine(temp, "Belt (Robe)");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "meta.json"),
            PenumbraModMeta.NewMetaJsonWithDefaultData("Belt (Robe)", "Proteus", "Parts of Robe.", Files, Swaps));

        var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "meta.json"))).RootElement;
        Assert.Equal(4, doc.GetProperty("FileVersion").GetInt32());
        Assert.Equal("Belt (Robe)", doc.GetProperty("Name").GetString());
        Assert.Equal("Proteus", doc.GetProperty("Author").GetString());
        Assert.True(Guid.TryParse(doc.GetProperty("Identifier").GetString(), out _));
        Assert.Equal(ModCreationService.DummySwapPath,
            doc.GetProperty("DefaultData").GetProperty("FileSwaps").GetProperty(ModCreationService.DummySwapPath).GetString());

        var data = PenumbraModMeta.TryReadDefaultData(dir)!.Value;
        Assert.Equal(Files.Keys.OrderBy(k => k), data.Files.Keys.OrderBy(k => k));
        var redirects = PenumbraModMeta.ReadAllRedirects(dir);
        Assert.All(Files.Keys, k => Assert.Contains(redirects, r => string.Equals(r.GamePath, k, StringComparison.OrdinalIgnoreCase)));
        Assert.False(PenumbraModMeta.IsLegacyFolder(dir));
        Assert.Null(PenumbraModMeta.TryReadGroups(dir) is { Count: > 0 } ? "groups" : null);
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-1")]
    public void NewMetaJsonWithDefaultData_matches_scaffold_plus_WriteRedirects()
    {
        var a = Path.Combine(temp, "a");
        Directory.CreateDirectory(a);
        File.WriteAllText(Path.Combine(a, "meta.json"),
            PenumbraModMeta.NewMetaJsonWithDefaultData("Belt (Robe)", "Proteus", "Parts of Robe.", Files, Swaps));

        var b = Path.Combine(temp, "b");
        Directory.CreateDirectory(b);
        File.WriteAllText(Path.Combine(b, "meta.json"), PenumbraModMeta.NewMetaJson("Belt (Robe)", "Proteus", "Parts of Robe."));
        PenumbraModMeta.WriteRedirects(b, "b", Files, swaps: Swaps);

        static JsonElement Without(string dir, params string[] keys)
        {
            var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "meta.json"))).RootElement;
            var o = new Dictionary<string, JsonElement>();
            foreach (var p in doc.EnumerateObject()) if (!keys.Contains(p.Name)) o[p.Name] = p.Value.Clone();
            return JsonSerializer.SerializeToElement(o.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key, kv => kv.Value));
        }
        Assert.Equal(Without(b, "Identifier").GetRawText(), Without(a, "Identifier").GetRawText());
    }
}
