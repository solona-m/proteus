using System;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Which loads opt into <c>ResampleFilter.AlphaWeighted</c> (plan overlay-alpha-resample), pinned by reading the source:
/// the compositor and shell build cannot run in a test. Each pin names the call expression inside its method, so an
/// opt-in that lands on the wrong load, or a straight load that picks it up, fails here. Change these with the code.
/// </summary>
public class OverlayAlphaResampleWiringTests
{
    private const string W = "ResampleFilter.AlphaWeighted";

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

    private static string BlendPass => Source("Proteus/Services/CompositorService.OverlayBlendPass.cs");
    private static string Material => Source("Proteus/Services/CompositorService.MaterialComposite.cs");
    private static string SecondSkin => Source("Proteus/Services/SecondSkinService.cs");
    private static string ShellWrite => Source("Proteus/Services/SecondSkinService.ShellTextureWrite.cs");

    [Fact]
    [Trait("Plan", "AC-overlay-alpha-resample-5")]
    [Trait("Plan", "AC-overlay-alpha-resample-7")]
    [Trait("Plan", "EDGE-overlay-alpha-resample-16")]
    public void Wiring_overlay_art_loads_opt_in() // [AC-overlay-alpha-resample-5] [AC-overlay-alpha-resample-7] [EDGE-overlay-alpha-resample-16]
    {
        var pass = BlendPass;
        Has(Method(pass, "private void LoadDiffuseArt("), $"material.LoadRemapped(diffPath, material.wD, material.hD, srcBodyType, {W})");
        Has(Method(pass, "private void LoadNormalArt("), $"material.LoadRemapped(normPath, material.wN, material.hN, srcBodyType, {W})");
        Has(Method(pass, "private bool LoadMaskArt("), $"material.LoadRemapped(maskPath3, material.wM, material.hM, srcBodyType, {W})");
        Has(Method(pass, "private bool CompositeMask("), $"material.LoadRemapped(maskPathD, material.wM, material.hM, srcBodyType, {W})");
        Has(Method(pass, "private byte[]? CovAt("), $"material.LoadRemapped(diffPath, tw, th, srcBodyType, {W})");

        var mat = Material;
        var coverage = Method(mat, "private byte[]? CoverageOf(");
        Has(coverage, $"var n = LoadRemapped(p, tw, th, srcT, {W})");
        Assert.Equal(2, Count(coverage, $"cov = LoadRemapped(p, tw, th, srcT, {W})"));   // diffuse and mask
        Has(Method(mat, "private byte[]? ClaimCoverageOf("),
            $"LoadRemapped(Path.Combine(e.SidecarRoot, d.Normal), tw, th, SrcTypeOf(d), {W})");
        Has(Method(mat, "private byte[]? GarmentSilhouetteCore("), $"LoadRemapped(dp, w, h, gSrc, {W})");

        var load = Method(ShellWrite, "private void LoadArt(");
        Has(load, $"Png(d.Diffuse, {W})");
        Has(load, $"Png(d.Normal, {W})");
        Has(load, $"Png(d.Mask, {W})");
        Has(load, "Png(d.Index, ResampleFilter.Nearest)");

        Has(Source("Proteus/Services/SecondSkinService.ShellSetBuild.cs"),
            $"service.LoadRemapped(rd.Normal, rEntry.SidecarRoot, rSrc, rDst, texSize, texSize, {W})");
        Has(Method(SecondSkin, "private byte[]? BuildAlpha("),
            $"LoadRemapped(artPath, entry.SidecarRoot, srcType, dstType, w, h, {W})");

        // The shell chain hands the caller's filter to every resize.
        var core = Method(SecondSkin, "private byte[]? RemapPathCore(");
        Has(core, "TextureLoader.Resample(sheet.Rgba, sheet.W, sheet.H, w, h, filter)");
        Has(core, "=> TextureLoader.Resample(src, sw, sh, w, h, filter)");
        Has(core, "textureLoader.LoadPngAsRgba(path, 4096, 4096, filter)");
        Has(Method(SecondSkin, "private byte[]? RemapPath("), "var key = (path, srcType, dstType, w, h, filter)");

        // The compositor's own chains (gen2 crop, cross-body transfer map, face fold) also hand the caller's filter on,
        // so the final resize is weighted on those paths too.
        var remap = Method(mat, "private byte[]? RemapIfNeededCore(");
        Has(remap, "TextureLoader.Resample(rightHalf, 2048, 4096, w, h, filter)");
        Has(remap, "TextureLoader.Resample(remapped4k, 4096, 4096, w, h, filter)");
        Assert.Equal(2, Count(remap, "LoadPngAsRgba(overlayPath, 4096, 4096, filter)"));
        Has(Method(mat, "private byte[]? FoldFaceSplit("), "LoadPngAsRgba(path, w * 2, h, filter)");

        // Every cache of resampled art keys on the three-way filter token.
        Has(remap, "TextureLoader.FilterKey(filter)");
        Has(Source("Proteus/Services/MensOverlayRemap.cs"), "TextureLoader.FilterKey(filter)");
        Has(Method(Source("Proteus/Services/TextureLoader.cs"), "public byte[]? LoadPngAsRgba("), "\"|\" + FilterKey(filter)");
        Lacks(mat, "== ResampleFilter.Nearest ? \"n\" : \"a\"", "MaterialComposite");
        Lacks(Source("Proteus/Services/MensOverlayRemap.cs"), "== ResampleFilter.Nearest ? \"n\" : \"a\"", "MensOverlayRemap");
    }

    [Fact]
    [Trait("Plan", "EDGE-overlay-alpha-resample-13")]
    public void Wiring_prefetch_warms_match_the_build() // [EDGE-overlay-alpha-resample-13]
    {
        var cold = Method(Source("Proteus/Services/CompositorService.CompositeRun.cs"), "private void ColdPrefetch(");
        Has(cold, $"WarmBg(Path.Combine(cEntry.SidecarRoot, cd.Diffuse), coldSize, coldSize, {W})");
        Has(cold, $"WarmBg(Path.Combine(cEntry.SidecarRoot, cd.Normal),  coldSize, coldSize, {W})");
        Lacks(Line(cold, "cd.Index"), W, "the cold index warm");

        var shell = Source("Proteus/Services/CompositorService.ShellPhase.cs");
        Has(shell, $"run.WarmBg(Path.Combine(gEntry.SidecarRoot, gd.Diffuse), gs, gs, {W})");
        Has(shell, $"run.WarmBg(Path.Combine(gEntry.SidecarRoot, gd.Normal),  gs, gs, {W})");
        Has(shell, "foreach (var mp in gMasks) run.WarmBg(mp, gs, gs);");
        Has(shell, "if (a.NormalPath != null) run.WarmBg(a.NormalPath, gs, gs);");
        Lacks(Line(shell, "gd.Index"), W, "the gear index warm");

        var ahead = Method(Material, "private void PrefetchAhead(");
        Has(ahead, $"run.WarmBg(Path.Combine(root, pd.Diffuse), wD, hD, {W})");
        Has(ahead, $"run.WarmBg(Path.Combine(root, pd.Normal),  wN, hN, {W})");
        Has(ahead, "foreach (var mp in mPaths) run.WarmBg(mp, wD, hD);");
        Has(ahead, "if (a.NormalPath != null) run.WarmBg(a.NormalPath, wD, hD);");
        Lacks(Line(ahead, "pd.Index"), W, "the look-ahead index warm");
    }

    [Fact]
    [Trait("Plan", "AC-overlay-alpha-resample-6")]
    [Trait("Plan", "EDGE-overlay-alpha-resample-14")]
    public void Wiring_masks_group_stays_straight() // [AC-overlay-alpha-resample-6] [EDGE-overlay-alpha-resample-14]
    {
        var mat = Material;
        var combined = Method(mat, "private (byte[] W, byte[] T)? CombinedMaskAt(");
        Has(combined, "LoadRemapped(paths[pidx], w, h, srcBodyType);");
        Lacks(combined, W, "CombinedMaskAt");

        var relief = Method(mat, "private void BlendMaskRelief(");
        Has(relief, "LoadRemapped(maskPath, wN, hN, maskSrcBodyType);");
        Has(relief, "LoadRemapped(normalPath, wN, hN, maskSrcBodyType);");
        Lacks(relief, W, "BlendMaskRelief");

        var diffuse = Method(mat, "private void BlendMaskDiffuse(");
        Has(diffuse, "LoadRemapped(maskPath, wD, hD, maskSrcBodyType);");
        Lacks(diffuse, W, "BlendMaskDiffuse");

        var index = Method(mat, "private byte[]? LoadIndexMerged(");
        Has(index, "LoadRemapped(maskPath, w, h, srcType);");
        Lacks(index, W, "LoadIndexMerged");

        var merge = Method(ShellWrite, "private void MergeMasks(");
        Has(merge, "service.RemapPath(maskPath, srcType, dstType, texSize, texSize);");
        Has(merge, "service.RemapPath(maskNormalPath, srcType, dstType, texSize, texSize);");
        Lacks(merge, W, "MergeMasks");

        var alpha = Method(SecondSkin, "private byte[]? BuildAlpha(");
        Has(alpha, "RemapPath(masks[p], srcType, dstType, w, h);");
        Assert.Equal(1, Count(alpha, W));   // the art load only
    }

    [Fact]
    [Trait("Plan", "AC-overlay-alpha-resample-6")]
    [Trait("Plan", "EDGE-overlay-alpha-resample-15")]
    public void Bases_and_other_callers_stay_straight() // [AC-overlay-alpha-resample-6] [EDGE-overlay-alpha-resample-15]
    {
        var loader = Source("Proteus/Services/TextureLoader.cs");
        var clone = ExpressionBody(loader, "private static (byte[] rgba, int width, int height) CloneOrUpscaleBase(");
        Has(clone, "UVRemapService.ResizeBilinear(rgba, width, height, BaseTargetSize, BaseTargetSize)");
        var cache = ExpressionBody(loader, "private static (byte[] rgba, int width, int height)? UpscaleForCache(");
        Has(cache, "UVRemapService.ResizeBilinear(v.rgba, v.width, v.height, BaseTargetSize, BaseTargetSize)");
        Lacks(clone + cache, "alphaWeighted", "the base upscale");

        foreach (var file in new[]
                 {
                     "Proteus.Refit/Glb/GlbMaterialBaker.cs",
                     "Proteus/Services/EmissiveSkinImportService.cs",
                     "Proteus/Services/ShaderUpgrade/ShaderUpgradePlan.cs",
                 })
        {
            var src = Source(file);
            Lacks(src, "AlphaWeighted", file);
            Lacks(src, "alphaWeighted", file);
        }
        Has(Source("Proteus/Services/EmissiveSkinImportService.cs"), "UVRemapService.ResizeBilinear(rgba, width, height, w, h)");
        Has(Source("Proteus/Services/ShaderUpgrade/ShaderUpgradePlan.cs"), "UVRemapService.ResizeBilinear(rgba, w, h, cw, ch)");
    }

    [Fact]
    [Trait("Plan", "EDGE-overlay-alpha-resample-18")]
    public void Wiring_outputs_are_content_addressed() // [EDGE-overlay-alpha-resample-18]
    {
        var mat = Material;
        Has(mat, "TimedContentTag(baseN, wN, hN, encSalt, OutputFormatVersion)");
        Has(mat, "TimedContentTag(baseD, ");
    }

    /// <summary>An expression-bodied member: from its signature to the blank line that ends it.</summary>
    private static string ExpressionBody(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        var end = System.Text.RegularExpressions.Regex.Match(source[at..], @"\r?\n[ \t]*\r?\n");
        Assert.True(end.Success, $"no end for {signature}");
        var body = source.Substring(at, end.Index);
        Assert.Contains("=>", body);
        return body;
    }

    private static int Count(string body, string text)
    {
        int n = 0;
        for (int at = body.IndexOf(text, StringComparison.Ordinal); at >= 0; at = body.IndexOf(text, at + text.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    /// <summary>The source line holding <paramref name="marker"/>, plus the next (a warm can wrap its filter argument).</summary>
    private static string Line(string body, string marker)
    {
        int at = body.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {marker}");
        int start = body.LastIndexOf('\n', at) + 1;
        int end = body.IndexOf('\n', at);
        int next = end < 0 ? body.Length : body.IndexOf('\n', end + 1);
        return body[start..(next < 0 ? body.Length : next)];
    }
}
