using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Services;
using Proteus.Services.OldBiboSkin;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// Plan old-bibo-skin, step 1: every women's model under the mods root naming a women's <c>_b</c> skin, voted against
/// Bibo+, each row printed. On demand only: it reads the owner's whole mods folder.
/// </summary>
[Trait("Suite", "Diagnostic")]
[Trait("Speed", "Slow")]
public sealed class OldBiboSkinScanDiagnosticTests(ITestOutputHelper output)
{
    private static readonly Regex SkinB = new(@"mt_c(0201|0401|0601|0801|1001|1201|1401|1601|1801)b0[01]01_b\.mtrl",
                                              RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static OldBiboSkinFit.Geometry BiboPlusBody()
    {
        string root = LocalData.Path(LocalData.BiboPlusMod);
        var pieces = UvBakeInputs.BiboFiles()
            .Select(rel => Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)))
            .Where(File.Exists)
            .Select(p => OldBiboSkinFit.ReadBody(File.ReadAllBytes(p)))
            .Where(g => g != null).Select(g => g!).ToList();
        return OldBiboSkinFit.Concat(pieces);
    }

    /// <summary>Every c0201 smallclothes model of a body mod with Bibo-layout skin, as one reference.</summary>
    internal static OldBiboSkinFit.Geometry BodyUnion(string root)
    {
        var pieces = Directory.EnumerateFiles(root, "*0201e0000_*.mdl", SearchOption.AllDirectories)
            .Where(p => !p.Contains(Path.DirectorySeparatorChar + "Proteus" + Path.DirectorySeparatorChar))
            .Select(p => OldBiboSkinFit.ReadBody(File.ReadAllBytes(p)))
            .Where(g => g != null).Select(g => g!).ToList();
        return OldBiboSkinFit.Concat(pieces);
    }

    [LocalDataFact(LocalData.Mods, LocalData.BiboPlusMod, LocalData.RueMod, LocalData.NeolitheMod, LocalData.UvMaps)]
    public void Scan_against_rue_and_neolithe()
    {
        var maps = new UVRemapService(Substitute.For<IPluginLog>(), LocalData.Path(LocalData.UvMaps));
        var toGen3 = maps.UvConverter("bibo", "gen3")!;
        var refs = new[] { ("bibo+", LocalData.BiboPlusMod), ("rue+", LocalData.RueMod), ("neolithe", LocalData.NeolitheMod) }
            .Select(r => (r.Item1, Body: BodyUnion(LocalData.Path(r.Item2)))).ToList();
        foreach (var r in refs) output.WriteLine($"{r.Item1}: {r.Body.VertexCount} vertices");
        var grids = refs.Select(r => new OldBiboSkinFit.Grid(r.Body.Positions)).ToList();
        string mods = LocalData.Path(LocalData.Mods);
        foreach (var file in Directory.EnumerateFiles(mods, "*.mdl", SearchOption.AllDirectories))
        {
            if (file.Contains("e0000", StringComparison.OrdinalIgnoreCase)) continue;
            if (file.Contains(Path.DirectorySeparatorChar + "Proteus" + Path.DirectorySeparatorChar)) continue;
            if (!Regex.IsMatch(Path.GetFileName(file), @"^c\d{4}e\d{4}_", RegexOptions.IgnoreCase)) continue;
            byte[] bytes;
            try { bytes = File.ReadAllBytes(file); } catch { continue; }
            var names = SkinB.Matches(System.Text.Encoding.ASCII.GetString(bytes)).Select(m => "/" + m.Value)
                             .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var name in names)
            {
                var skin = OldBiboSkinFit.Read(bytes, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
                var cells = refs.Select((r, i) =>
                {
                    var v = skin == null ? null : OldBiboSkinFit.Measure(skin, r.Body, grids[i], toGen3);
                    return v is { } x ? $"{OldBiboSkinFit.Decide(v),-8} m={x.Matched:F2} b={x.Bibo:F2} g={x.Gen3:F2}" : "no vote";
                });
                output.WriteLine(string.Join(" | ", cells) + " " + Path.GetRelativePath(mods, file));
            }
        }
    }

    [LocalDataFact(LocalData.Mods, LocalData.BiboPlusMod, LocalData.UvMaps)]
    public void Scan()
    {
        var maps = new UVRemapService(Substitute.For<IPluginLog>(), LocalData.Path(LocalData.UvMaps));
        var toGen3 = maps.UvConverter("bibo", "gen3")!;
        var body = BiboPlusBody();
        var grid = new OldBiboSkinFit.Grid(body.Positions);
        output.WriteLine($"Bibo+ reference: {body.VertexCount} vertices");

        string mods = LocalData.Path(LocalData.Mods);
        var counts = new Dictionary<OldBiboSkinFit.Verdict, int>();
        foreach (var file in Directory.EnumerateFiles(mods, "*.mdl", SearchOption.AllDirectories))
        {
            if (file.Contains("e0000", StringComparison.OrdinalIgnoreCase)) continue;
            if (!file.Contains(Path.DirectorySeparatorChar + "equipment" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && !Regex.IsMatch(Path.GetFileName(file), @"^c\d{4}e\d{4}_", RegexOptions.IgnoreCase)) continue;
            byte[] bytes;
            try { bytes = File.ReadAllBytes(file); } catch { continue; }
            var text = System.Text.Encoding.ASCII.GetString(bytes);
            var names = SkinB.Matches(text).Select(m => "/" + m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var name in names)
            {
                var skin = OldBiboSkinFit.Read(bytes, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
                var vote = skin == null ? null : OldBiboSkinFit.Measure(skin, body, grid, toGen3);
                var verdict = OldBiboSkinFit.Decide(vote);
                counts[verdict] = counts.GetValueOrDefault(verdict) + 1;
                string rel = Path.GetRelativePath(mods, file);
                output.WriteLine(vote is { } v
                    ? $"{verdict,-13} m={v.Matched:F2} med={v.MedianNearM * 1000:F1}mm bibo={v.Bibo:F2} gen3={v.Gen3:F2} n={v.Vertices,6} {name} {rel}"
                    : $"{verdict,-13} (no vote) {name} {rel}");
            }
        }
        foreach (var (k, c) in counts) output.WriteLine($"{k}: {c}");
    }
}
