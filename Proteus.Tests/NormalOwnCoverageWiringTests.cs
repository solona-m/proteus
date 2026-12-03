using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// How the compositor routes a normal's own coverage (plan normal-own-coverage), pinned by reading the source: the
/// compositor cannot run in a test. Behaviour of the helpers it routes through is in <see cref="NormalOwnCoverageTests"/>.
/// Change these with the code.
/// </summary>
public class NormalOwnCoverageWiringTests
{
    private static string Root([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");
    private static string Source(string relative) => File.ReadAllText(Path.Combine(Root(), relative));

    private static string Method(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        int open = source.IndexOf('{', at), depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[open..(i + 1)];
        }
        Assert.Fail($"unbalanced {signature}");
        return "";
    }

    private static void Has(string body, string expression) =>
        Assert.True(body.Contains(expression, StringComparison.Ordinal), $"missing: {expression}");

    private static void Lacks(string body, string text, string where) =>
        Assert.False(body.Contains(text, StringComparison.Ordinal), $"{where} must not contain {text}");

    private static int Count(string body, string text) => Regex.Matches(body, Regex.Escape(text)).Count;

    private static string BlendPass => Source("Proteus/Services/CompositorService.OverlayBlendPass.cs");
    private static string Material => Source("Proteus/Services/CompositorService.MaterialComposite.cs");

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-1")]
    [Trait("Plan", "AC-normal-own-coverage-3")]
    [Trait("Plan", "EDGE-normal-own-coverage-5")]
    public void Wiring_load_normal_art_picks_the_seed() // [AC-normal-own-coverage-1] [AC-normal-own-coverage-3] [EDGE-normal-own-coverage-5]
    {
        var body = Method(BlendPass, "private void LoadNormalArt(");
        Has(body, "normalOv != null && desc.Diffuse != null && covSrc != null");
        Has(body, "normalOwnAlpha = material.NormalOwnAlpha(entry, desc);");   // bool?: unreadable stays null
        Has(body, "NormalUsesOwnCoverage(true, normalOwnAlpha == true)");
        Has(body, "normCovSrc = NormalCoverageSeed(normalOv)");
        Assert.True(body.IndexOf("normalOv = material.LoadRemapped(normPath", StringComparison.Ordinal)
                  < body.IndexOf("material.NormalOwnAlpha(entry, desc)", StringComparison.Ordinal));
        Has(BlendPass, "private bool? normalOwnAlpha;");
    }

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-4")]
    [Trait("Plan", "EDGE-normal-own-coverage-6")]
    public void Wiring_normal_only_fallback_one_instance() // [AC-normal-own-coverage-4] [EDGE-normal-own-coverage-6]
    {
        var body = Method(BlendPass, "private void LoadNormalArt(");
        Has(body, "var synth = NormalCoverageSeed(normalOv);");
        Has(body, "diffuseOv = synth;");
        Has(body, "covSrc = synth; covW = material.wN; covH = material.hN;");
        Assert.Equal(2, Count(body, "NormalCoverageSeed(normalOv)"));   // the fallback's one instance + the own seed
        Lacks(body, "synth[si] = synth[si + 1] = synth[si + 2] = 255;", "LoadNormalArt");
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-14")]
    public void Wiring_flag_wrapper_reads_the_stored_file() // [EDGE-normal-own-coverage-14]
    {
        var mat = Material;
        int at = mat.IndexOf("internal bool? NormalOwnAlpha(", StringComparison.Ordinal);
        Assert.True(at >= 0);
        var reader = mat[at..mat.IndexOf(';', at)];
        Has(reader, "d.Normal == null ? null : run.compositor.textureLoader.HasOwnAlpha(Path.Combine(e.SidecarRoot, d.Normal))");
        Lacks(reader, "LoadRemapped", "NormalOwnAlpha");
        int bt = mat.IndexOf("internal bool NormalHasOwnAlpha(", StringComparison.Ordinal);
        Assert.True(bt >= 0);
        Has(mat[bt..mat.IndexOf(';', bt)], "=> NormalOwnAlpha(e, d) == true");
    }

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-1")]
    [Trait("Plan", "AC-normal-own-coverage-5")]
    [Trait("Plan", "EDGE-normal-own-coverage-13")]
    public void Wiring_covat_order() // [AC-normal-own-coverage-1] [AC-normal-own-coverage-5] [EDGE-normal-own-coverage-13]
    {
        var pass = BlendPass;
        var body = Method(pass, "private byte[]? CovAt(");
        const string pick = "PickCoverageSeed(ch, normCovSrc != null, tw == covW && th == covH, desc.Diffuse != null)";
        Has(body, pick);
        int p = body.IndexOf(pick, StringComparison.Ordinal);
        Assert.True(p < body.IndexOf("cov = covSrc;", StringComparison.Ordinal));
        Assert.True(p < body.IndexOf("material.LoadRemapped(diffPath, tw, th, srcBodyType, ResampleFilter.AlphaWeighted)", StringComparison.Ordinal));
        Has(body, "case CoverageSeed.Normal:");
        Assert.EndsWith("return cov;\n                }", body.TrimEnd().Replace("\r", ""));
        Has(body, "cov = material.Suppress(cov, entry, resolved, stackIdx, tw, th, ch);");
        Has(Method(pass, "private void CompositeNormal("), "PaintCovAt(material.wN, material.hN, OverlayChannel.Normal)");
    }

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-6")]
    [Trait("Plan", "EDGE-normal-own-coverage-24")]
    public void Wiring_claims_union_and_nulls() // [AC-normal-own-coverage-6] [EDGE-normal-own-coverage-24]
    {
        var mat = Material;
        var claim = Method(mat, "private byte[]? ClaimCoverageOf(");
        Has(claim, "NormalHasOwnAlpha(e, d)");
        Has(claim, "CoverageOf(e, o, tw, th, normalSeed: true)");
        Has(claim, "UnionAlpha(cov, own)");
        Has(claim, "ReliefPresence(");
        Has(claim, "blendOwnClaimStats");
        Has(claim, "if (cov == null || ch != OverlayChannel.Normal || d.Normal == null) return cov;");
        Has(claim, "if (own == null) return cov;");
        Has(Method(mat, "private byte[]? CoverageOf("), "d.Diffuse != null && !normalSeed");
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-23")]
    public void Wiring_ownclaim_on_timeline() // [EDGE-normal-own-coverage-23]
    {
        var stats = Source("Proteus/Services/CompositorService.BlendStats.cs");
        Has(stats, "private readonly PhaseCounter blendOwnClaimStats = new();");
        Has(stats, "blendOwnClaimStats.Reset();");
        Has(stats, "ownclaim {65:F0}/{66}");
        Has(stats, "blendOwnClaimStats.Ms, blendOwnClaimStats.Calls");
        int g = stats.IndexOf("var overlayGlueMs", StringComparison.Ordinal);
        var glue = stats[g..stats.IndexOf(';', g)];
        Lacks(glue, "blendOwnClaimStats", "overlayGlueMs");
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-12")]
    public void Wiring_seam_drop_covers_the_normal_seed() // [EDGE-normal-own-coverage-12]
    {
        var body = Method(BlendPass, "private void RemoveSeamBleed(");
        Has(body, "ComputeSeamDropMask(decision, covW, covH, seamSrc, seamDst)");
        Has(body, "var nDecision = CovAt(material.wN, material.hN, OverlayChannel.Normal);");
        Has(body, "ComputeSeamDropMask(nDecision, material.wN, material.hN, seamSrc, seamDst)");
        Has(body, "ZeroDropped(nDrop, normCovSrc, null)");
        Lacks(body, "normalOv[", "RemoveSeamBleed");               // never written ...
        Lacks(body, "ZeroDropped(nDrop, normalOv", "RemoveSeamBleed"); // ... nor zeroed
        Lacks(body, "ZeroDropped(dropMask, normalOv", "RemoveSeamBleed");
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-16")]
    public void Wiring_skin_colour_stays_diffuse() // [EDGE-normal-own-coverage-16]
    {
        var body = Method(BlendPass, "private void SuppressSkinColor(");
        Has(body, "PaintCovAt(material.wN, material.hN, OverlayChannel.Diffuse)");
        Lacks(body, "normCovSrc", "SuppressSkinColor");
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-17")]
    public void Wiring_shells_untouched() // [EDGE-normal-own-coverage-17]
    {
        foreach (var f in new[] { "SecondSkinService.cs", "SecondSkinService.ShellSetBuild.cs", "SecondSkinService.ShellTextureWrite.cs" })
        {
            var s = Source("Proteus/Services/" + f);
            Lacks(s, "NormalHasOwnAlpha", f);
            Lacks(s, "NormalCoverageSeed", f);
            Lacks(s, "HasOwnAlpha", f);
        }
        Has(Source("Proteus/Services/SecondSkinService.ShellSetBuild.cs"), "rNormal[p * 4 + 3] = rAlpha[p]");
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-18")]
    public void Wiring_output_naming_unchanged() // [EDGE-normal-own-coverage-18]
    {
        Has(Source("Proteus/Services/CompositorService.ManagedMod.cs"), "OutputFormatVersion = 1");
        Has(Material, "TimedContentTag(baseN, wN, hN, encSalt, OutputFormatVersion)");
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-20")]
    public void Wiring_new_path_diagnostics() // [EDGE-normal-own-coverage-20]
    {
        var pass = BlendPass;
        Has(Method(pass, "private void ReportEmptyNormal("), "AnyCoverage(normCovSrc ?? covSrc)");
        var load = Method(pass, "private void LoadNormalArt(");
        Has(load, "_erasureReported.TryAdd(");
        Has(load, "own, so its relief follows the normal's alpha rather than the diffuse's");
    }

    [Fact]
    [Trait("Plan", "AC-normal-own-coverage-8")]
    [Trait("Plan", "EDGE-normal-own-coverage-22")]
    public void Wiring_legacy_diagnostic() // [AC-normal-own-coverage-8] [EDGE-normal-own-coverage-22]
    {
        var pass = BlendPass;
        Has(Method(pass, "private void CompositeNormal("), "if (normalOwnAlpha == false) ReportDiffuseScaledRelief();");
        var report = Method(pass, "private void ReportDiffuseScaledRelief(");
        Assert.True(report.IndexOf("_erasureReported.TryAdd(", StringComparison.Ordinal)
                  < report.IndexOf("DiffuseScalesRelief(", StringComparison.Ordinal));   // key claimed before the scan
        Has(report, "if its relief looks flattened, give the normal transparency of its own to show it at full strength");
        Has(Source("For Creators.md"), "give the normal transparency of its own (alpha 0 where there is no relief)");
    }

    [Fact]
    [Trait("Plan", "EDGE-normal-own-coverage-11")]
    public void Wiring_prints_unchanged() // [EDGE-normal-own-coverage-11]
    {
        var pass = BlendPass;
        Has(Method(pass, "private void LoadNormalArt("), "if (desc.Normal != null && !purePrint) material.normalWanted = true;");
        Has(Method(pass, "private void CompositeNormal("), "if (!hasPrintRows || AnyCoverage(nCov))");
    }
}
