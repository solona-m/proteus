using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services.Matcap;

namespace Proteus.Services.HairFlow;

/// <summary>
/// Which of a mod's files hold the mask of the open hair, in every option and for every port of it, and why not where there
/// are none. Reads only; any thread.
/// </summary>
internal static class HairShineFiles
{
    /// <summary>Why a hair has no mask Shine can change.</summary>
    internal enum Reason
    {
        None,
        /// <summary>Nothing of the model is drawn with the hair shader.</summary>
        NotHair,
        /// <summary>Its material names no mask, or could not be read.</summary>
        NoMask,
        /// <summary>The mask is the game's or another mod's.</summary>
        NotInMod,
        /// <summary>Every mask found was left alone; <see cref="Left"/> says why.</summary>
        AllLeft,
    }

    internal enum LeftWhy
    {
        /// <summary>A material uses it as something other than a mask.</summary>
        OtherUse,
        /// <summary>A legacy gear material uses it: there green is gloss, and lowering it dulls.</summary>
        LegacyMask,
        Unsupported,
        /// <summary>Compressed, and too large for the encoder this PC has to fall back on.</summary>
        NoEncoder,
    }

    internal readonly record struct Left(string Rel, LeftWhy Why);

    /// <param name="Files">The masks to change, relative to the mod.</param>
    internal sealed record Found(IReadOnlyList<string> Files, IReadOnlyList<Left> Left, Reason Why);

    /// <summary>The most compressed pixels, every mip level counted, the managed encoder is asked for.</summary>
    internal const long ManagedEncoderPixels = 4L << 20;

    internal static Found Find(string modRoot, string modelRel, string modelGamePath, IEnumerable<string> materialNames,
                               Func<string, byte[]?> readGameFile, bool nativeEncoder)
    {
        var isHair = HairFlowMeshes.HairShader(modRoot, modelRel, modelGamePath, readGameFile, null);
        var names = materialNames.Where(n => !SecondSkinWriter.IsBodySkinMaterial(n)).Distinct(StringComparer.OrdinalIgnoreCase)
                                 .Where(isHair).ToList();
        if (names.Count == 0) return new Found([], [], Reason.NotHair);

        var redirects = PenumbraModMeta.ReadAllRedirects(modRoot);
        var headers = new Dictionary<string, MatcapMaterial.Header?>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in redirects.Where(r => r.File.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase)))
        {
            var rel = MeshVolumeService.Rel(r.File);
            if (!headers.ContainsKey(rel)) headers[rel] = HeaderOf(modRoot, rel);
        }

        // The mask's path in every material that serves one of these names, whatever option it is in, and in the one drawn,
        // which may be the game's.
        var target = MatcapPlan.TargetOf(modelGamePath, out _);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            var tail = "/" + name.Replace('\\', '/').TrimStart('/');
            var serving = redirects.Where(r => r.GamePath.Replace('\\', '/').EndsWith(tail, StringComparison.OrdinalIgnoreCase))
                                   .Select(r => headers.GetValueOrDefault(MeshVolumeService.Rel(r.File))).ToList();
            if (target != null && MatcapStudio.SourceMaterial(modRoot, target, name, redirects, readGameFile, null, modelRel) is { } drawn)
                serving.Add(MatcapMaterial.ReadHeader(drawn));
            foreach (var header in serving)
                if (header != null && Is(header.Shader, CharacterShaderUpgrade.Hair)
                    && header.IndexOf(MatcapMaterial.SamplerMask) is >= 0 and var at && header.Textures[at].Length > 0)
                    paths.Add(header.LoadedPath(at));
        }
        if (paths.Count == 0) return new Found([], [], Reason.NoMask);

        var served = redirects.ToLookup(r => r.GamePath.Replace('\\', '/'), r => MeshVolumeService.Rel(r.File), StringComparer.OrdinalIgnoreCase);
        var masks = paths.SelectMany(p => served[p]).Distinct(StringComparer.OrdinalIgnoreCase)
                         .Where(rel => rel.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)
                                       && ModPath.TryResolve(modRoot, rel, out var full) && File.Exists(full)).ToList();
        if (masks.Count == 0) return new Found([], [], Reason.NotInMod);

        // What else the mod's materials use these same files as.
        var wrong = new Dictionary<string, LeftWhy>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in headers.Values)
        {
            if (header == null) continue;
            foreach (var (id, texture) in header.Samplers)
            {
                if (texture < 0 || texture >= header.Textures.Count) continue;
                bool mask = id == MatcapMaterial.SamplerMask;
                if (mask && !Is(header.Shader, CharacterShaderUpgrade.Legacy)) continue;
                foreach (var rel in served[header.LoadedPath(texture)])
                    wrong[rel] = mask ? LeftWhy.LegacyMask : LeftWhy.OtherUse;
            }
        }

        var files = new List<string>();
        var left = new List<Left>();
        var compressed = new List<string>();
        long pixels = 0;
        foreach (var rel in masks)
        {
            if (wrong.TryGetValue(rel, out var why)) { left.Add(new Left(rel, why)); continue; }
            var check = CheckOf(modRoot, rel);
            if (check.Refused != HairShineTexture.Refusal.None) { left.Add(new Left(rel, LeftWhy.Unsupported)); continue; }
            files.Add(rel);
            if (!check.Compressed) continue;
            compressed.Add(rel);
            pixels += check.Pixels;
        }
        if (!nativeEncoder && pixels > ManagedEncoderPixels)
        {
            files.RemoveAll(compressed.Contains);
            left.AddRange(compressed.Select(rel => new Left(rel, LeftWhy.NoEncoder)));
        }
        return new Found(files, left, files.Count == 0 ? Reason.AllLeft : Reason.None);
    }

    /// <summary>The value the slider shows for these masks: the highest known one, or null when none is known.</summary>
    internal static int? ValueOf(string modRoot, IEnumerable<string> files)
        => files.Select(rel => MeshVolumeService.ShineOf(modRoot, rel)).Max();

    private static bool Is(string shader, string name) => string.Equals(shader, name, StringComparison.OrdinalIgnoreCase);

    private static MatcapMaterial.Header? HeaderOf(string modRoot, string rel)
    {
        if (!ModPath.TryResolve(modRoot, rel, out var full)) return null;
        try { return File.Exists(full) ? MatcapMaterial.ReadHeader(File.ReadAllBytes(full)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static (HairShineTexture.Refusal Refused, bool Compressed, long Pixels) CheckOf(string modRoot, string rel)
    {
        if (!ModPath.TryResolve(modRoot, rel, out var full)) return (HairShineTexture.Refusal.NotATexture, false, 0);
        try
        {
            using var s = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[HairShineTexture.HeaderSize];
            int read = s.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            return HairShineTexture.Check(head.AsSpan(0, read), s.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (HairShineTexture.Refusal.Damaged, false, 0); }
    }
}
