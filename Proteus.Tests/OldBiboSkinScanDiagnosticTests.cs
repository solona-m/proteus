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

    /// <summary>Every c0201 smallclothes size the body mod redirects to, with Bibo-layout skin, as one reference (the
    /// stage's size fallback).</summary>
    internal static OldBiboSkinFit.Geometry BodyUnion(string root)
    {
        var pieces = OldBiboSkinFileIo.BodySizeFiles(root, "0201")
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

    /// <summary>Every women's <c>_b</c> skin name of every author model under the mods root, with its Bibo+ verdict.</summary>
    private List<(string Rel, OldBiboSkinFit.Verdict Verdict)> AllVotes()
    {
        var maps = new UVRemapService(Substitute.For<IPluginLog>(), LocalData.Path(LocalData.UvMaps));
        var toGen3 = maps.UvConverter("bibo", "gen3")!;
        var body = BodyUnion(LocalData.Path(LocalData.BiboPlusMod));
        var grid = new OldBiboSkinFit.Grid(body.Positions);
        string mods = LocalData.Path(LocalData.Mods);
        var rows = new List<(string, OldBiboSkinFit.Verdict)>();
        foreach (var file in Directory.EnumerateFiles(mods, "*.mdl", SearchOption.AllDirectories))
        {
            if (file.Contains("e0000", StringComparison.OrdinalIgnoreCase)) continue;
            if (file.Contains(Path.DirectorySeparatorChar + "Proteus" + Path.DirectorySeparatorChar)) continue;
            if (file.Contains("Body Retarget", StringComparison.OrdinalIgnoreCase)) continue;
            if (!Regex.IsMatch(Path.GetFileName(file), @"^c\d{4}e\d{4}_", RegexOptions.IgnoreCase)) continue;
            byte[] bytes;
            try { bytes = File.ReadAllBytes(file); } catch { continue; }
            foreach (var name in SkinB.Matches(System.Text.Encoding.ASCII.GetString(bytes)).Select(m => "/" + m.Value)
                                      .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var skin = OldBiboSkinFit.Read(bytes, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
                var verdict = OldBiboSkinFit.Decide(skin == null ? null : OldBiboSkinFit.Measure(skin, body, grid, toGen3));
                var rel = Path.GetRelativePath(mods, file);
                output.WriteLine($"{verdict,-13} {name} {rel}");
                rows.Add((rel, verdict));
            }
        }
        return rows;
    }

    /// <summary>Hand labels by the author's own option names: "legacy" Bibo options are old Bibo, "gen3"/"TF3"/Tight&amp;Firm
    /// options are gen3.</summary>
    private static bool LabelledOldBibo(string rel)
        => rel.Contains("legacy", StringComparison.OrdinalIgnoreCase) && rel.Contains("bibo", StringComparison.OrdinalIgnoreCase)
           || rel.StartsWith("Araneidae", StringComparison.OrdinalIgnoreCase);

    private static bool LabelledGen3(string rel)
        => Regex.IsMatch(rel, @"gen ?3|TF3|Tight&Firm|\[Cry\] AB Body", RegexOptions.IgnoreCase)
           && !rel.Contains("bibo", StringComparison.OrdinalIgnoreCase);

    [LocalDataFact(LocalData.Mods, LocalData.BiboPlusMod, LocalData.UvMaps)]
    public void Recall() // [AC-old-bibo-skin-1]
    {
        var labelled = AllVotes().Where(r => LabelledOldBibo(r.Rel)).ToList();
        if (labelled.Count < 5)
        {
            output.WriteLine($"recall unmeasured: {labelled.Count} old-Bibo labels");
            return;
        }
        var fired = labelled.Count(r => r.Verdict == OldBiboSkinFit.Verdict.Bibo);
        output.WriteLine($"recall: {fired}/{labelled.Count}");
        Assert.True(fired * 2 > labelled.Count, $"recall {fired}/{labelled.Count}");
    }

    [LocalDataFact(LocalData.Mods, LocalData.BiboPlusMod, LocalData.UvMaps)]
    public void Precision_no_gen3_garment_fires() // [AC-old-bibo-skin-2]
    {
        var gen3 = AllVotes().Where(r => LabelledGen3(r.Rel)).ToList();
        output.WriteLine($"gen3 labelled: {gen3.Count}");
        Assert.DoesNotContain(gen3, r => r.Verdict == OldBiboSkinFit.Verdict.Bibo);
    }
}
