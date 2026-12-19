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
/// The vote on real garments (plan old-bibo-skin, AC-1/AC-2): old Bibo garments that name <c>_b</c> vote Bibo against
/// Bibo+, Rue+ and Neolithe; gen3 garments naming <c>_b</c> never do; garments already naming <c>_bibo</c> vote Bibo.
/// Each row is printed. Reads the owner's installed mods only.
/// </summary>
[Trait("Speed", "Slow")]
public sealed class OldBiboSkinFitLocalTests(ITestOutputHelper output)
{
    private const string Araneidae = LocalData.Mods + ":Araneidae - by Solona";
    private const string Pleaser = LocalData.Mods + ":Pleaser Butterfly/high heels - skin assignment";
    private const string RebelGirl = LocalData.Mods + ":Tight&Firm-RebelGirl (2)";

    private static readonly Regex Skin = new(@"/mt_c(0201|0401|0601|0801|1001|1201|1401|1601|1801)b0[01]01_(b|bibo)\.mtrl$",
                                             RegexOptions.IgnoreCase);

    private static UVRemapService.UvConversion ToGen3()
        => new UVRemapService(Substitute.For<IPluginLog>(), LocalData.Path(LocalData.UvMaps)).UvConverter("bibo", "gen3")!;

    /// <summary>Every author model (no Proteus output, no refits) of a women's race under <paramref name="dir"/>.</summary>
    private static IEnumerable<string> Models(string dir)
        => Directory.EnumerateFiles(dir, "c*e*.mdl", SearchOption.AllDirectories)
                    .Where(p => !p.Contains(Path.DirectorySeparatorChar + "Proteus" + Path.DirectorySeparatorChar)
                             && !p.Contains("Body Retarget", StringComparison.OrdinalIgnoreCase)
                             && !Path.GetFileName(p).Contains("e0000", StringComparison.OrdinalIgnoreCase));

    /// <summary>The verdict for each skin name of <paramref name="suffix"/> in each model, against <paramref name="body"/>.</summary>
    private List<(string File, string Name, OldBiboSkinFit.Verdict Verdict)> Votes(
        IEnumerable<string> files, string suffix, OldBiboSkinFit.Geometry body, UVRemapService.UvConversion toGen3, string label)
    {
        var grid = new OldBiboSkinFit.Grid(body.Positions);
        var rows = new List<(string, string, OldBiboSkinFit.Verdict)>();
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            List<string> names;
            try { names = SecondSkinWriter.Parse(bytes).MatNames.ToList(); }
            catch (Exception) { continue; }
            foreach (var name in names.Where(n => Skin.Match(n) is { Success: true } m
                                                  && string.Equals(m.Groups[2].Value, suffix, StringComparison.OrdinalIgnoreCase)))
            {
                var skin = OldBiboSkinFit.Read(bytes, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
                var vote = skin == null ? null : OldBiboSkinFit.Measure(skin, body, grid, toGen3);
                var verdict = OldBiboSkinFit.Decide(vote);
                output.WriteLine(vote is { } v
                    ? $"{label,-9} {verdict,-13} m={v.Matched:F2} bibo={v.Bibo:F2} gen3={v.Gen3:F2} n={v.Vertices,6} {name} {file}"
                    : $"{label,-9} {verdict,-13} (no vote) {name} {file}");
                rows.Add((file, name, verdict));
            }
        }
        return rows;
    }

    [LocalDataFact(Araneidae, Pleaser, LocalData.BiboPlusMod, LocalData.RueMod, LocalData.NeolitheMod, LocalData.UvMaps)]
    public void Old_bibo_garments_vote_bibo() // [AC-old-bibo-skin-1]
    {
        var toGen3 = ToGen3();
        var files = new[]
        {
            Path.Combine(LocalData.Path(Araneidae), "southern seas shirt", "chara", "equipment", "e6109", "model", "c0201e6109_top.mdl"),
            Path.Combine(LocalData.Path(Araneidae), "common", "4", "c0201e6110_dwn.mdl"),
            Path.Combine(LocalData.Path(Pleaser), "high heels [bibo+ legacy]", "chara", "equipment", "e6035", "model", "c0201e6035_sho.mdl"),
        }.Where(File.Exists).ToList();
        Assert.NotEmpty(files);
        foreach (var (label, mod) in new[] { ("bibo+", LocalData.BiboPlusMod), ("rue+", LocalData.RueMod), ("neolithe", LocalData.NeolitheMod) })
        {
            var rows = Votes(files, "b", OldBiboSkinScanDiagnosticTests.BodyUnion(LocalData.Path(mod)), toGen3, label);
            Assert.NotEmpty(rows);
            Assert.All(rows, r => Assert.Equal(OldBiboSkinFit.Verdict.Bibo, r.Verdict));
        }
    }

    /// <summary>The models of whichever of these gen3 mods are installed (each optional).</summary>
    private static IEnumerable<string> InstalledModels(params string[] keys)
        => keys.Select(k => { try { return LocalData.Path(k); } catch (Exception) { return null; } })
               .Where(Directory.Exists).SelectMany(d => Models(d!));

    [LocalDataFact(Pleaser, LocalData.BiboPlusMod, LocalData.UvMaps)]
    public void Gen3_garments_never_vote_bibo() // [AC-old-bibo-skin-2]
    {
        var toGen3 = ToGen3();
        var body = OldBiboSkinScanDiagnosticTests.BodyUnion(LocalData.Path(LocalData.BiboPlusMod));
        var files = InstalledModels(RebelGirl, LocalData.StarlightTunicMod, LocalData.CryAbBodyMod)
            .Append(Path.Combine(LocalData.Path(Pleaser), "high heels [gen3]", "chara", "equipment", "e6035", "model", "c0201e6035_sho.mdl"))
            .Where(File.Exists).ToList();
        var rows = Votes(files, "b", body, toGen3, "gen3");
        Assert.NotEmpty(rows);
        Assert.DoesNotContain(rows, r => r.Verdict == OldBiboSkinFit.Verdict.Bibo);
    }

    [LocalDataFact(Araneidae, Pleaser, LocalData.BiboPlusMod, LocalData.UvMaps)]
    public void Bibo_named_controls_vote_bibo() // [AC-old-bibo-skin-2]
    {
        var toGen3 = ToGen3();
        var body = OldBiboSkinScanDiagnosticTests.BodyUnion(LocalData.Path(LocalData.BiboPlusMod));
        var files = Models(LocalData.Path(Pleaser)).Where(p => p.Contains("[bibo+]", StringComparison.OrdinalIgnoreCase))
            .Concat(Directory.EnumerateFiles(Path.Combine(LocalData.Path(Araneidae), "Body Retarget", "Bibo M"), "c0201e*.mdl",
                                             SearchOption.AllDirectories))
            .ToList();
        var rows = Votes(files, "bibo", body, toGen3, "control");
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.Equal(OldBiboSkinFit.Verdict.Bibo, r.Verdict));
    }
}
