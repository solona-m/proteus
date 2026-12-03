using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Penumbra.Api.Enums;

namespace Proteus.Services;
using static Proteus.Services.OverlayBlend;

public partial class CompositorService
{
    private sealed partial class CompositeRun
    {
        private sealed partial class MaterialComposite
        {
            private sealed class OverlayBlendPass
            {
                private readonly MaterialComposite material;
                private readonly OverlayEntry entry;
                private readonly ResolvedOverlay resolved;
                private int stackIdx;
                private OverlayDescriptor desc = null!;
                private string? srcBodyType;
                private Dictionary<int, ColorTableRowOverride> rows = null!;
                private ColorTableSubRow row16A = null!;
                private bool hasPrintRows;
                private bool purePrint;
                private string optLabel = null!;
                private byte[]? diffuseOv;
                private byte[]? normalOv;
                private byte[]? covSrc;
                // The normal channel's own seed: a diffuse overlay whose stored normal has alpha of its own (null otherwise).
                private byte[]? normCovSrc;
                // Whether the stored normal has alpha of its own; null = not evaluated (no diffuse seed, or no normal).
                private bool? normalOwnAlpha;
                private int covW;
                private int covH;
                private byte[]? ovAfterArt;
                private byte[]? ovAfterMask;
                private byte[]? ovAfterOpacity;
                private bool result;

                public OverlayBlendPass(MaterialComposite material, OverlayEntry entry, ResolvedOverlay resolved)
                {
                    this.material = material;
                    this.entry = entry;
                    this.resolved = resolved;
                }

                public bool Run(ref int pairIndex)
                {
                    if (!Describe(ref pairIndex)) return result;
                    LoadDiffuseArt();
                    LoadNormalArt();
                    if (!LoadMaskArt()) return result;
                    ApplyMasksAndOpacity();
                    ReportMissingArt();
                    RemoveSeamBleed();
                    CompositeDiffuse();
                    CompositeNormal();
                    SuppressSkinColor();
                    return CompositeMask();
                }

                private bool Describe(ref int pairIndex)
                {
                    if (material.run.ct.IsCancellationRequested) { result = false; return false; }

                    material.PrefetchAhead(++pairIndex + 1);

                    // Snapshotted per iteration so local functions close over a value, not the shared counter.
                    stackIdx = pairIndex;

                    desc = resolved.Descriptor;
                    srcBodyType = desc.SourceBodyType;
                    // Infer the source UV space from the overlay's material paths when SourceBodyType is unset (older overlays, sibling
                    // entries). gen3 covers _b and _eve (same UV).
                    if (srcBodyType == null)
                    {
                        if (desc.MaterialGamePaths.Any(p => p.EndsWith("_bibo.mtrl", StringComparison.OrdinalIgnoreCase)))
                            srcBodyType = "bibo";
                        else if (desc.MaterialGamePaths.Any(p => UVRemapService.InferBodyType(p) == "gen3"))
                            srcBodyType = "gen3";
                    }
                    srcBodyType = material.SourceHere(desc, srcBodyType);
                    rows = BuildRowDict(resolved.ColorTableRows);
                    rows.TryGetValue(15, out var row16);
                    row16A = row16?.A ?? new ColorTableSubRow();

                    // Does any row print? Every print-specific behaviour below is gated on this, so other overlays keep their old path.
                    hasPrintRows = AnyBlendRow(rows);

                    // Every cell prints: colour only, no relief, shadow or skin-tone suppression. A strict early-out; AnyCoverage decides
                    // for indexed prints.
                    purePrint = AllRowsPrint(rows, desc.Index != null);

                    material.lastSrcBodyTypeByMod[entry.ModDirectory] = srcBodyType;

                    // Diagnostics label; both halves are null for a mod's default data.
                    optLabel = $"{resolved.OptionGroup ?? "(default)"}/{resolved.Option ?? "(default)"}";

                    diffuseOv = null;
                    normalOv = null;

                    // Coverage mask: the diffuse overlay's alpha defines where this overlay applies; with no diffuse, the normal's
                    // alpha. Every channel is gated by this same mask, except a normal with alpha of its own beside a diffuse: its
                    // relief follows that alpha (normCovSrc), as the same normal would shipped alone.
                    covSrc = null;  // coverage source at (covW × covH)
                    covW = 0;
                    covH = 0;
                    normCovSrc = null;  // at (wN × hN)
                    normalOwnAlpha = null;
                    return true;
                }

                private void LoadDiffuseArt()
                {
                    // ── Step 1: load diffuse overlay (establishes coverage) ───
                    // A material with no diffuse sampler skips this block and composites only the normal: warn about it too.
                    if (desc.Diffuse != null) material.diffuseWanted = true;

                    if (desc.Diffuse != null && material.texPaths.Diffuse == null && !material.warnedNoDiffuseSampler)
                    {
                        material.warnedNoDiffuseSampler = true;
                        material.run.compositor.log.Warning("[Proteus] Overlay declares a diffuse but the material has no diffuse "
                                  + "sampler, so it cannot be painted onto the skin: {0} (first seen on mod "
                                  + "{1}, {2}) — set the overlay to Cloth to render it on a gear shell instead",
                            material.mtrlGamePath, entry.ModDirectory, optLabel);
                    }

                    if (desc.Diffuse != null && material.texPaths.Diffuse != null)
                    {
                        if (material.EnsureBaseDiffuse() != null)
                        {
                            var diffPath = Path.Combine(entry.SidecarRoot, desc.Diffuse);
                            diffuseOv = material.LoadRemapped(diffPath, material.wD, material.hD, srcBodyType, ResampleFilter.AlphaWeighted);
                            if (diffuseOv != null)
                            {
                                // All opacity is applied after the Masks-group mask (in CovAt), so the slider scales the mask result.
                                covSrc = diffuseOv; covW = material.wD; covH = material.hD;
                            }
                            else
                            {
                                // RemapIfNeeded returns null only for a null input, so this is a LoadPng failure (TextureLoader logs it once, unprefixed).
                                material.run.compositor.log.Warning("[Proteus] Overlay diffuse failed to load: {0} (mod {1}, {2}) — "
                                          + "the skin diffuse is left untouched",
                                    diffPath, entry.ModDirectory, optLabel);
                            }
                        }
                    }
                }

                private void LoadNormalArt()
                {
                    // ── Step 2: load normal overlay; synthesize coverage if needed ──
                    // A pure print is excluded: PaintCoverage takes its relief away on purpose, so it can never bump
                    // normalContributors and would otherwise make "nothing reached the normal" fire on every composite.
                    // purePrint, not hasPrintRows — a partial print's painting rows still lay down relief.
                    if (desc.Normal != null && !purePrint) material.normalWanted = true;

                    if (desc.Normal != null && material.texPaths.Normal == null && !material.warnedNoNormalSampler)
                    {
                        material.warnedNoNormalSampler = true;
                        material.run.compositor.log.Warning("[Proteus] Overlay declares a normal but the material has no normal "
                                  + "sampler, so its relief cannot be applied: {0} (first seen on mod {1}, {2})",
                            material.mtrlGamePath, entry.ModDirectory, optLabel);
                    }

                    if (desc.Normal != null && material.texPaths.Normal != null)
                    {
                        material.baseN ??= material.LoadBaseNormalHere(material.texPaths.Normal, ref material.wN, ref material.hN);
                        if (material.baseN.Length > 0)
                        {
                            var normPath = Path.Combine(entry.SidecarRoot, desc.Normal);
                            normalOv = material.LoadRemapped(normPath, material.wN, material.hN, srcBodyType, ResampleFilter.AlphaWeighted);
                            if (normalOv == null)
                                // LoadRemapped returns null only for a null input, so this is a LoadPng failure (TextureLoader logs
                                // the path alone; this line is the one that says whose it is). Deduped: a mod that names a normal
                                // that is not there names it on every option, and it would say so on every composite for ever.
                                ReportErasure("adds no relief", $"its normal {normPath} could not be loaded", warn: true);
                        }
                        else if (!material.warnedNoBaseNormal)
                        {
                            material.warnedNoBaseNormal = true;
                            material.run.compositor.log.Warning("[Proteus] Base normal failed to load for {0} ({1}) — no overlay "
                                      + "can add relief to this material (first seen on mod {2}, {3})",
                                material.mtrlGamePath, material.texPaths.Normal, entry.ModDirectory, optLabel);
                        }

                        if (normalOv != null && covSrc == null)
                        {
                            // No diffuse overlay — coverage is the normal's own alpha (NormalCoverageSeed: alpha, never blue). One
                            // instance for both views, so RemoveSeamBleed's drop reaches them together.
                            // Opacity (indexed and flat) deferred — CovAt applies it after the Masks-group mask.
                            var synth = NormalCoverageSeed(normalOv);
                            diffuseOv = synth;
                            covSrc = synth; covW = material.wN; covH = material.hN;
                        }
                        else if (normalOv != null && desc.Diffuse != null && covSrc != null)
                        {
                            // Beside a diffuse seed: a stored normal with alpha of its own lays its relief down by that alpha, not
                            // the diffuse's — the same relief it gives shipped as a separate mod. A fully opaque one keeps the
                            // diffuse's cut-out (and ReportDiffuseScaledRelief may say so).
                            normalOwnAlpha = material.NormalOwnAlpha(entry, desc);   // null (unreadable) stays null: never reported as opaque
                            if (NormalUsesOwnCoverage(true, normalOwnAlpha == true))
                            {
                                normCovSrc = NormalCoverageSeed(normalOv);
                                if (material.run.compositor._erasureReported.TryAdd(
                                        $"own-alpha\u0001{entry.ModDirectory}\u0001{optLabel}\u0001{material.mtrlGamePath}", 0))
                                    material.run.compositor.log.Information("[Proteus] {0} ({1}) on {2}: its normal has transparency of its "
                                            + "own, so its relief follows the normal's alpha rather than the diffuse's",
                                        entry.ModDirectory, optLabel, material.mtrlGamePath);
                            }
                        }
                    }
                }

                private bool LoadMaskArt()
                {
                    // ── Step 3: mask-only overlay — coverage from the mask's own alpha ──
                    // No diffuse or normal defines the silhouette, so the mask PNG's alpha is the coverage.
                    if (covSrc == null && desc.Mask != null && material.texPaths.Mask != null)
                    {
                        // Into the doubled layout too (inside EnsureBaseMask): the mask is sampled with the rewritten model's uv0.
                        material.EnsureBaseMask();
                        if (material.baseM!.Length > 0)
                        {
                            var maskPath3 = Path.Combine(entry.SidecarRoot, desc.Mask);
                            var maskOv = material.LoadRemapped(maskPath3, material.wM, material.hM, srcBodyType, ResampleFilter.AlphaWeighted);
                            if (maskOv != null)
                            {
                                // Flat opacity deferred — CovAt applies it after the Masks-group mask.
                                covSrc = maskOv; covW = material.wM; covH = material.hM;
                            }
                        }
                    }
                    else if (covSrc == null && desc.Mask != null && material.texPaths.Mask == null)
                    {
                        material.run.compositor.log.Warning("[Proteus] Mask-only overlay but material has no mask texture: {0}", material.mtrlGamePath);
                    }

                    if (covSrc == null)
                    {
                        // Nothing to composite: log that this overlay contributed nothing (any specific reason was warned above).
                        material.run.compositor.log.Debug("[Proteus] No coverage for {0} on {1} ({2}) — overlay contributes nothing",
                            entry.ModDirectory, material.mtrlGamePath, optLabel);
                        { result = true; return false; }
                    }
                    return true;
                }

                private void ApplyMasksAndOpacity()
                {
                    // ── Per-mod transparency masks + opacity ─────────────────
                    // diffuseOv is consumed directly by Phase A, so apply mask then opacity here; covSrc stays raw for CovAt.
                    // Each stage returns a new buffer, so the erasure report can say which one emptied the overlay.
                    ovAfterArt = diffuseOv;
                    ovAfterMask = diffuseOv;
                    ovAfterOpacity = diffuseOv;
                    if (desc.Diffuse != null && diffuseOv != null)
                    {
                        var msk = material.CombinedMaskAt(entry.ModDirectory, covW, covH, srcBodyType);
                        if (msk != null)
                            diffuseOv = ApplyCoverageMask(diffuseOv, msk.Value.W, msk.Value.T, MaskAdds(entry, resolved));
                        ovAfterMask = diffuseOv;
                        if (desc.Index != null && rows.Values.Any(r => r.A.Opacity != 0 || r.B.Opacity != 0))
                        {
                            var idxPath = Path.Combine(entry.SidecarRoot, desc.Index);
                            var idD = material.LoadIndexMerged(idxPath, covW, covH, srcBodyType, entry.ModDirectory);
                            if (idD != null) diffuseOv = ApplyIndexedOpacity(diffuseOv, idD, rows);
                        }
                        else if (desc.Index == null && row16A.Opacity != 0)
                            diffuseOv = ScaleOverlayAlpha(diffuseOv, row16A.Opacity);
                        ovAfterOpacity = diffuseOv;
                    }

                    // Phase A reads diffuseOv directly, so it needs the same fade from above; Suppress() clones, leaving covSrc raw.
                    // Only when there IS a diffuse: for a normal-only overlay diffuseOv is the synthesized blue-channel buffer,
                    // which nothing past this point reads, and since claims became channel-scoped this would build a whole
                    // Diffuse suffix-union chain to throw away.
                    if (desc.Diffuse != null)
                        diffuseOv = material.Suppress(diffuseOv, entry, resolved, stackIdx, covW, covH, OverlayChannel.Diffuse);
                }

                private void ReportMissingArt()
                {
                    // ── "Where did my overlay go?" ────────────────────────────
                    // Art that loaded but came out with no covered texel is a silent failure: name the stage that emptied it.
                    // Only the failing overlay pays; the healthy path is one AnyCoverage.
                    if (desc.Diffuse != null && ovAfterArt != null && !AnyCoverage(diffuseOv))
                    {
                        string why;
                        if (!AnyCoverage(ovAfterArt))
                            why = "its own art has no opaque texel";
                        else if (!AnyCoverage(ovAfterMask))
                            why = "the Masks group leaves nothing of it";
                        else if (!AnyCoverage(ovAfterOpacity))
                        {
                            var neg = rows.Where(kv => kv.Value.A.Opacity < 0 || kv.Value.B.Opacity < 0)
                                .Select(kv => $"row {kv.Key + 1}"
                                    + (kv.Value.A.Opacity < 0 ? $" A={kv.Value.A.Opacity}" : "")
                                    + (kv.Value.B.Opacity < 0 ? $" B={kv.Value.B.Opacity}" : ""))
                                .ToList();
                            why = neg.Count > 0
                                ? $"a negative colour-row opacity fades it away ({string.Join(", ", neg)})"
                                : "its colour-row opacity leaves nothing";
                        }
                        else
                        {
                            var above = CoveredAboveBy(OverlayChannel.Diffuse, covW, covH);
                            why = above.Count > 0
                                ? $"it is fully covered by {string.Join(", ", above)} above it in the stack"
                                : "it was suppressed by another overlay in the same mod";
                        }

                        // Once per (overlay, material, reason) per session; a new cause is still reported.
                        if (material.run.compositor._erasureReported.TryAdd($"{entry.ModDirectory} {optLabel} {material.mtrlGamePath} {why}", 0))
                            material.run.compositor.log.Information("[Proteus] {0} ({1}) paints nothing on {2}: {3}",
                                entry.ModDirectory, optLabel, material.mtrlGamePath, why);
                    }
                }

                /// <summary>
                /// The same-mod overlays above this one that claim <paramref name="ch"/> and have the coverage to claim it with
                /// — the ones a suppression can actually be blamed on. Pure prints and failed loads fall out on the coverage
                /// test. Recomputed, since it runs only for an overlay already known to be empty.
                /// </summary>
                private List<string> CoveredAboveBy(OverlayChannel ch, int tw, int th)
                {
                    var above = new List<string>();
                    for (int j = stackIdx + 1; j < material.pairs.Count; j++)
                    {
                        var (e2, o2) = material.pairs[j];
                        if (!string.Equals(e2.ModDirectory, entry.ModDirectory,
                                           StringComparison.OrdinalIgnoreCase)) continue;
                        if (!Supplies(o2.Descriptor, ch)) continue;
                        if (!AnyCoverage(material.ClaimCoverageOf(e2, o2, tw, th, ch))) continue;
                        above.Add(o2.OptionGroup != null && o2.Option != null
                            ? $"{o2.OptionGroup}/{o2.Option}"
                            : o2.Option ?? o2.OptionGroup ?? "an overlay with no option group");
                    }
                    return above;
                }

                // Zero the dropped texels of a coverage buffer (and of its paired diffuse view, if any).
                private static void ZeroDropped(bool[] drop, byte[] cov, byte[]? dif)
                {
                    ParallelPixels(0, drop.Length, 1, (fromDi, toDi) =>
                    {
                        for (int di = fromDi; di < toDi; di++)
                        {
                            if (!drop[di]) continue;
                            int o = di * 4;
                            cov[o] = cov[o + 1] = cov[o + 2] = cov[o + 3] = 0;
                            if (dif != null)
                                dif[o] = dif[o + 1] = dif[o + 2] = dif[o + 3] = 0;
                        }
                    });
                }

                private void RemoveSeamBleed()
                {
                    // ── UV-seam bleed removal ─────────────────────────────────
                    // Only for coverage that was cross-UV converted; native overlays are verbatim. Decided on final coverage and dropped
                    // from covSrc and diffuseOv so channels stay consistent. Skip gen2: a right-half crop has no transfer-map seams.
                    // A men's route drops by the map it ends on (bibo→TBSE); onto the men's vanilla half, a crop, nothing.
                    var (seamSrc, seamDst) = UVRemapService.ParseMensKey(srcBodyType) is { } men
                        ? (men.Route.Dst == UVRemapService.TbseSpace ? ("bibo", UVRemapService.TbseSpace) : (null, null))
                        : (srcBodyType, material.dstBodyType);
                    if (seamSrc != null && seamDst != null
                        && !string.Equals(seamSrc, seamDst, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(seamDst, "gen2", StringComparison.OrdinalIgnoreCase))
                    {
                        // The drop is applied to covSrc, which feeds every channel, so it is decided on the overlay's own
                        // silhouette channel rather than any one gated channel.
                        var decision = CovAt(covW, covH, PrimaryChannel(desc) ?? OverlayChannel.Diffuse);
                        // Timed separately: ComputeSeamDropMask's summed-area table is not in uvRemap.RemapStats.
                        var tSeamDrop = PhaseCounter.Begin();
                        var dropMask = decision != null
                            ? material.run.compositor.uvRemap.ComputeSeamDropMask(decision, covW, covH, seamSrc, seamDst)
                            : null;
                        material.run.compositor.blendSeamDropStats.Stop(tSeamDrop);
                        if (dropMask != null)
                        {
                            var cov = covSrc!;
                            var dif = diffuseOv != null && diffuseOv.Length == cov.Length ? diffuseOv : null;
                            ZeroDropped(dropMask, cov, dif);
                        }

                        // The normal's own seed is decided on its own coverage, as a normal-only overlay's is. normCovSrc is always a
                        // fresh buffer; the shared, cached normalOv is never written.
                        if (normCovSrc != null)
                        {
                            var nDecision = CovAt(material.wN, material.hN, OverlayChannel.Normal);
                            var tSeamDropN = PhaseCounter.Begin();
                            var nDrop = nDecision != null
                                ? material.run.compositor.uvRemap.ComputeSeamDropMask(nDecision, material.wN, material.hN, seamSrc, seamDst)
                                : null;
                            material.run.compositor.blendSeamDropStats.Stop(tSeamDropN);
                            if (nDrop != null) ZeroDropped(nDrop, normCovSrc, null);
                        }
                    }
                }

                private void CompositeDiffuse()
                {
                    // ── Phase A: diffuse composite ────────────────────────────
                    if (desc.Diffuse != null && diffuseOv != null && material.baseD is { Length: > 0 })
                    {
                        material.SnapshotBaseDiffuse();

                        // The clip a print is multiplied through: everything this mod already painted on this material; null ⇒ print shows nothing.
                        material.paintedByMod.TryGetValue(entry.ModDirectory, out var clip);
                        if (hasPrintRows && clip == null
                            && rows.Values.Any(r => (r.A.Blend != RowBlend.Paint && !r.A.OntoBeneath)
                                                 || (r.B.Blend != RowBlend.Paint && !r.B.OntoBeneath)))
                            material.run.compositor.log.Debug("[Proteus] {0} ({1}) prints onto {2}, but this mod has painted nothing "
                                    + "here yet — a print colours its own mod's fabric, and on bare skin "
                                    + "there is nothing to print on", entry.ModDirectory, optLabel, material.mtrlGamePath);

                        byte[]? idD = null;
                        if (desc.Index != null)
                            idD = material.LoadIndexMerged(Path.Combine(entry.SidecarRoot, desc.Index), material.wD, material.hD,
                                                  srcBodyType, entry.ModDirectory);

                        // An indexed print whose _id did not load falls back to all-paint; warn once.
                        if (hasPrintRows && desc.Index != null && idD == null)
                            material.run.compositor.log.Warning("[Proteus] {0} ({1}) declares blend rows and an index, but the index "
                                      + "did not load for {2} — the rows fall back to painting, so nothing "
                                      + "prints. Check the _id texture.",
                                        entry.ModDirectory, optLabel, material.mtrlGamePath);

                        // What this overlay paints, as opposed to prints; the same buffer when nothing prints.
                        var paintCov = PaintCoverage(diffuseOv, idD, rows, material.wD, material.hD, desc.Index != null);

                        if (idD != null)
                        {
                            ApplyIndexedOverlay(material.baseD, diffuseOv, idD, rows, false, material.wD, material.hD, clip);

                            // Glow recipe: which pixels resolve to each row (red/17 = pair, green≥128 = sub-row A), gated by painted coverage,
                            // downsampled. One byte/pixel: 0 = no glow, else 0x80 | (A?0x40) | pairIdx.
                            int gw = Math.Min(material.wD, glowMapCap), gh = Math.Min(material.hD, glowMapCap);
                            var gmap = new byte[gw * gh];
                            for (int my = 0; my < gh; my++)
                            {
                                int sy = gh == material.hD ? my : (int)((long)my * material.hD / gh);
                                for (int mx = 0; mx < gw; mx++)
                                {
                                    int sx = gw == material.wD ? mx : (int)((long)mx * material.wD / gw);
                                    int si = (sy * material.wD + sx) * 4;
                                    if (paintCov[si + 3] == 0) continue;   // outside what this overlay painted
                                    gmap[my * gw + mx] = (byte)(0x80 | (idD[si + 1] >= 128 ? 0x40 : 0) | ((idD[si] / 17) & 0x0F));
                                }
                            }
                            material.glowMaps.Add((entry.ModDirectory, resolved.OptionGroup, resolved.Option, gmap, gw, gh));
                        }
                        else ApplyFlatOverlay(material.baseD, diffuseOv, row16A, material.wD, material.hD, clip);
                        material.diffuseBlended = true; material.diffuseContributors++;

                        // Hand what this overlay painted to the layers above. A print contributes nothing, so prints never print onto prints.
                        if (!material.paintedByMod.TryGetValue(entry.ModDirectory, out var acc))
                            material.paintedByMod[entry.ModDirectory] = acc = new byte[material.wD * material.hD];
                        UnionAlphaInto(acc, paintCov);
                    }
                    else if (desc.Diffuse == null && normalOv != null)
                    {
                        // Deliberate, but indistinguishable in the log from a failed diffuse: say which.
                        material.run.compositor.log.Debug("[Proteus] Normal-only overlay {0} ({1}) on {2} — skin diffuse left "
                                + "untouched by design",
                            entry.ModDirectory, optLabel, material.mtrlGamePath);
                    }
                }

                private void CompositeNormal()
                {
                    // Normal-only (and mask-only) overlays no longer synthesize a diffuse tint. The synthesis below is disabled but kept
                    // current (EnsureBaseDiffuse, diffuseBlended) so it still works if revived.
                    /*
                    else if (desc.Diffuse == null && normalOv != null && texPaths.Diffuse != null && desc.GenerateDiffuse)
                    {
                        // Normal-only overlay: apply synthesized tint (Row 16 color) to the diffuse
                        // channel. Skipped when GenerateDiffuse is false — the author wants the normal
                        // (and any mask) applied without altering the skin diffuse.
                        if (EnsureBaseDiffuse() is { } tintBaseD)
                        {
                            var tint = CovAt(wD, hD, OverlayChannel.Diffuse);
                            if (tint != null)
                            {
                                SnapshotBaseDiffuse();
                                ApplyFlatOverlay(tintBaseD, tint, row16A, wD, hD);
                                diffuseBlended = true; diffuseContributors++;
                            }
                        }
                    }
                    */

                    // ── Phase B: normal composite ─────────────────────────────
                    // PaintCovAt, not CovAt: a print has no relief of its own, and Suppress does not fade prints.
                    if (normalOv != null && material.baseN is { Length: > 0 })
                    {
                        var nCov = PaintCovAt(material.wN, material.hN, OverlayChannel.Normal);

                        // Prints are exempt from the whole diagnostic, on the same test the blend below uses: PaintCoverage
                        // strips a print's relief deliberately, so an empty nCov there is the design working, not a fault.
                        if (!hasPrintRows)
                        {
                            // Both blend modes gate on the overlay's OWN alpha as well as the mask, so a normal PNG saved with
                            // a zero alpha channel writes nothing however healthy its coverage is — a common trap when a .tex
                            // normal (whose alpha is a wetness mask, not opacity) is converted to PNG. AnyCoverage
                            // short-circuits on the first covered texel: instant for a full-sheet normal, and for a decal it
                            // scans as far as the art, still small beside the decode and remap of the same PNG just above.
                            if (!AnyCoverage(normalOv))
                                ReportErasure("adds no relief", "its normal PNG is fully transparent — every texel has alpha 0, "
                                    + "and both normal blend modes are gated by it");
                            // Null coverage is "no mask" — full strength, healthy. Only a buffer that exists and covers nothing is a fault.
                            else if (nCov != null && !AnyCoverage(nCov)) ReportEmptyNormal();
                        }
                        if (!hasPrintRows || AnyCoverage(nCov))
                        {
                            // Replace mode is a plain alpha-over: at full coverage the base is gone (no doubled slopes), and RGB includes blue,
                            // so the author's skin-colour influence survives.
                            if (desc.NormalMode == NormalMode.Replace)
                                AlphaComposite(material.baseN, normalOv, material.wN, material.hN, nCov);
                            else
                                CompoundNormal(material.baseN, normalOv, material.wN, material.hN, nCov);
                            material.normalBlended = true; material.normalContributors++;
                        }
                    }

                    // A fully opaque stored normal beside a diffuse keeps the diffuse's cut-out; say once when a genuinely soft
                    // diffuse is what scales its relief.
                    if (normalOwnAlpha == false) ReportDiffuseScaledRelief();
                }

                /// <summary>
                /// The legacy path's diagnostic: this overlay's stored normal is fully opaque, so the diffuse's alpha scales its
                /// relief. Once per session per (mod, option, material) — the key is claimed before the scan, so the scan runs
                /// at most once whatever it finds — and only when a genuinely soft diffuse sits under the relief
                /// (<see cref="OverlayBlend.DiffuseScalesRelief"/>), never for an anti-aliased silhouette.
                /// </summary>
                private void ReportDiffuseScaledRelief()
                {
                    if (normalOv == null || desc.Diffuse == null) return;
                    if (!material.run.compositor._erasureReported.TryAdd(
                            $"diffuse-scales-relief\u0001{entry.ModDirectory}\u0001{optLabel}\u0001{material.mtrlGamePath}", 0)) return;

                    var diffuseAtN = covW == material.wN && covH == material.hN
                        ? covSrc
                        : material.LoadRemapped(Path.Combine(entry.SidecarRoot, desc.Diffuse), material.wN, material.hN,
                                                srcBodyType, ResampleFilter.AlphaWeighted);
                    if (diffuseAtN == null || !DiffuseScalesRelief(diffuseAtN, normalOv, material.wN, material.hN)) return;

                    material.run.compositor.log.Information("[Proteus] {0} ({1}) on {2}: its normal is fully opaque and the "
                            + "diffuse is partly transparent where it has relief, so the diffuse's alpha scales that relief; "
                            + "if its relief looks flattened, give the normal transparency of its own to show it at full strength",
                        entry.ModDirectory, optLabel, material.mtrlGamePath);
                }

                /// <summary>
                /// The normal's half of <see cref="ReportMissingArt"/>: relief that loaded but reaches no texel. A normal-only
                /// overlay never had a diffuse to trip that reporter, so without this the commonest way for a normal to vanish
                /// — a higher group in the same mod claiming the channel — is completely silent.
                /// </summary>
                private void ReportEmptyNormal()
                {
                    // covSrc is the raw seed, before mask, opacity and suppression; AnyCoverage is a presence test, so its
                    // resolution differing from the normal's does not matter.
                    string why;
                    if (!AnyCoverage(normCovSrc ?? covSrc))
                        why = "its own art has no opaque texel";
                    else
                    {
                        var above = CoveredAboveBy(OverlayChannel.Normal, material.wN, material.hN);
                        why = above.Count > 0
                            ? $"its relief is fully covered by {string.Join(", ", above)} above it in the stack"
                            : "a Masks-group mask or a colour-row opacity leaves none of it";
                    }

                    ReportErasure("adds no relief", why);
                }

                /// <summary>Say once per (overlay, material, fault, reason) per session that a channel came out empty, and why;
                /// a new cause on the same overlay is still reported. <paramref name="warn"/> for a fault the author has to
                /// fix (a file that is not there), as against art that loaded and was then covered.</summary>
                private void ReportErasure(string what, string why, bool warn = false)
                {
                    if (!material.run.compositor._erasureReported.TryAdd(
                            $"{entry.ModDirectory}\0{optLabel}\0{material.mtrlGamePath}\0{what}\0{why}", 0)) return;

                    const string fmt = "[Proteus] {0} ({1}) {2} to {3}: {4}";
                    if (warn) material.run.compositor.log.Warning(fmt, entry.ModDirectory, optLabel, what, material.mtrlGamePath, why);
                    else      material.run.compositor.log.Information(fmt, entry.ModDirectory, optLabel, what, material.mtrlGamePath, why);
                }

                private void SuppressSkinColor()
                {
                    // ── Phase B2: suppress skin-color influence under the overlay ──
                    // skin.shpk reads the normal's blue channel as skin colour influence, which re-tints overlay pixels by skin tone.
                    // Fade it by diffuse coverage so opaque fabric keeps its authored colour. Diffuse overlays only; strength = global
                    // setting × SkinToneMask (null = full); 0 disables it. Pure prints are excluded, or they would strip skin tone body-wide.
                    float skinMask = material.run.compositor.config.SkinColorSuppression * (desc.SkinToneMask ?? 1f);
                    if (desc.Diffuse != null && material.texPaths.Normal != null && skinMask > 0f && !purePrint)
                    {
                        material.baseN ??= material.LoadBaseNormalHere(material.texPaths.Normal, ref material.wN, ref material.hN);
                        if (material.baseN.Length > 0)
                        {
                            // AnyCoverage, not a null check: most prints arrive here as a non-null all-zero mask. Diffuse, not
                            // Normal: this asks where THIS overlay's colour is visible, and colour is hidden by a diffuse above.
                            var scMask = PaintCovAt(material.wN, material.hN, OverlayChannel.Diffuse);
                            if (scMask != null && (!hasPrintRows || AnyCoverage(scMask)))
                            {
                                // Weight by the composited overlay colour, so dark dyes keep skin tone and bright dyes are fully de-tinted.
                                byte[]? diffAtN = material.baseD is { Length: > 0 }
                                    ? (material.wD == material.wN && material.hD == material.hN ? material.baseD : material.run.compositor.textureLoader.ScaleRgba(material.baseD, material.wD, material.hD, material.wN, material.hN))
                                    : null;
                                SuppressSkinColorInfluence(material.baseN, scMask, diffAtN, material.wN, material.hN, skinMask);
                                // A real rewrite of the normal buffer, so it is ours to publish; not a contributor bump.
                                material.normalBlended = true;
                            }
                        }
                    }
                }

                private bool CompositeMask()
                {
                    // ── Phase D: mask texture composite ───────────────────────
                    if (desc.Mask != null && material.texPaths.Mask != null)
                    {
                        material.EnsureBaseMask();
                        if (material.baseM!.Length > 0)
                        {
                            var maskPathD = Path.Combine(entry.SidecarRoot, desc.Mask);
                            var ov = material.LoadRemapped(maskPathD, material.wM, material.hM, srcBodyType, ResampleFilter.AlphaWeighted);
                            // PaintCovAt as in Phase B: gloss and specular describe a surface, which a print lacks.
                            var mCov = ov != null ? PaintCovAt(material.wM, material.hM, OverlayChannel.Mask) : null;
                            if (ov != null && (!hasPrintRows || AnyCoverage(mCov)))
                            {
                                AlphaComposite(material.baseM, ov, material.wM, material.hM, mCov);
                                material.maskBlended = true; material.maskContributors++;
                            }
                        }
                    }
                    return true;
                }

                // Returns coverage at (tw × th): mask first, then opacity (indexed or flat). covSrc is raw.
                private byte[]? CovAt(int tw, int th, OverlayChannel ch)
                {
                    byte[]? cov;
                    switch (PickCoverageSeed(ch, normCovSrc != null, tw == covW && th == covH, desc.Diffuse != null))
                    {
                        case CoverageSeed.Normal:
                            // A normal with alpha of its own: its relief follows that alpha, not the diffuse's.
                            cov = tw == material.wN && th == material.hN
                                ? normCovSrc
                                : material.run.compositor.textureLoader.ScaleRgba(normCovSrc!, material.wN, material.hN, tw, th);
                            break;
                        case CoverageSeed.Raw:
                            cov = covSrc; // raw seed
                            break;
                        case CoverageSeed.ReloadDiffuse:
                        {
                            // Reload at the requested size and remap into the destination UV space; without the remap coverage lands in the
                            // source space and fringes at UV-island boundaries.
                            var diffPath = Path.Combine(entry.SidecarRoot, desc.Diffuse!);
                            cov = material.LoadRemapped(diffPath, tw, th, srcBodyType, ResampleFilter.AlphaWeighted);
                            break;
                        }
                        default:
                            cov = material.run.compositor.textureLoader.ScaleRgba(covSrc!, covW, covH, tw, th);
                            break;
                    }
                    // Mask first.
                    if (cov != null)
                    {
                        var mask = material.CombinedMaskAt(entry.ModDirectory, tw, th, srcBodyType);
                        if (mask != null)
                            cov = ApplyCoverageMask(cov, mask.Value.W, mask.Value.T, MaskAdds(entry, resolved));
                    }
                    // Opacity after mask (TextureLoader cache deduplicates the index-texture load).
                    if (cov != null && desc.Index != null && rows.Values.Any(r => r.A.Opacity != 0 || r.B.Opacity != 0))
                    {
                        var idxPath = Path.Combine(entry.SidecarRoot, desc.Index);
                        var idxCov = material.LoadIndexMerged(idxPath, tw, th, srcBodyType, entry.ModDirectory);
                        if (idxCov != null) cov = ApplyIndexedOpacity(cov, idxCov, rows);
                    }
                    else if (cov != null && desc.Index == null && row16A.Opacity != 0)
                        cov = ScaleOverlayAlpha(cov, row16A.Opacity);

                    // Finally, fade by what this mod already claims above it in the stack, in this channel only.
                    cov = material.Suppress(cov, entry, resolved, stackIdx, tw, th, ch);
                    return cov;
                }

                // CovAt with print rows removed: the coverage that laid down a surface. Phase B2 and the AO silhouette read this,
                // since a print must neither bleach skin tone nor cast a shadow.
                private byte[]? PaintCovAt(int tw, int th, OverlayChannel ch)
                {
                    var cov = CovAt(tw, th, ch);
                    if (cov == null || !AnyBlendRow(rows)) return cov;
                    byte[]? pIdx = desc.Index != null
                        ? material.LoadIndexMerged(Path.Combine(entry.SidecarRoot, desc.Index), tw, th,
                                          srcBodyType, entry.ModDirectory)
                        : null;
                    return PaintCoverage(cov, pIdx, rows, tw, th, desc.Index != null);
                }
            }
        }
    }
}
