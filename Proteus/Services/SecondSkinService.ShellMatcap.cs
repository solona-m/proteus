using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services.Matcap;

namespace Proteus.Services;

/// <summary>
/// Row matcaps on overlay shells (plan overlay-row-matcap): which shells get a companion, staging it beside its shell, and
/// the file writes and keys the build's <see cref="ShellMatcapLedger"/> calls back into.
/// </summary>
public sealed partial class SecondSkinService
{
    /// <summary>
    /// Hosts whose companion came out empty or unsafe (D19), with their Denied masks. Lives as long as the service, beside
    /// <see cref="_shellMemo"/>; any clear of that memo must clear this too (<see cref="ClearShellMemo"/>).
    /// </summary>
    internal readonly CompanionVerdictCache companionVerdicts = new();

    /// <summary>The one way to empty the built-shell memo: the verdicts go with it.</summary>
    internal void ClearShellMemo()
    {
        lock (_shellMemo) _shellMemo.Clear();
        companionVerdicts.Clear();
    }

    /// <summary>Proteus's own matcap pack, for the images a row may name; null until the plugin hands it over.</summary>
    internal IMatcapPack? MatcapPack { get; set; }

    /// <summary>What became of every overlay row matcap in the last shell build (D13); empty when none was asked for.</summary>
    internal IReadOnlyList<ShellMatcapOutcome> LastShellMatcaps { get; private set; } = [];

    private readonly PhaseCounter statsMatcapMasks = new();   // per matcap shell: the row and see-through masks
    private readonly PhaseCounter statsMatcapBake = new();    // per staged companion: image bake and material
    private readonly PhaseCounter statsMatcapCut = new();     // per matcap shell: the cut on its normal
    private readonly PhaseCounter statsMatcapRebuild = new(); // per host rebuilt without a companion

    /// <summary>The template every companion's material is made from; null when the game file can't be read.</summary>
    private byte[]? MatcapTemplate() => textureLoader.LoadRawMtrl(null, MatcapMaterial.VanillaTemplatePath);

    /// <summary>
    /// The shell's material once its companion is in the final model, under cutout alpha (D14): the shell's own
    /// threshold would draw the cut texels, so it takes the cut's. Null when the shell's material needs no change.
    /// </summary>
    internal static byte[]? MainMaterialForCut(byte[] mainMtrl, bool cutoutAlpha)
        => cutoutAlpha
            ? TextureLoader.EnsureConstantValues(mainMtrl, MatcapMaterial.ConstAlphaThreshold, MatcapRowCut.CutThreshold).data
            : null;

    /// <summary>
    /// The verdict key for one companion (D19): the host's no-companion geometry, the shell it lies beneath, the authored
    /// caps, its masks, the sheet size and the host. Null when the host can't be keyed.
    /// </summary>
    internal static string? CompanionVerdictKey(IReadOnlyList<SecondSkinWriter.SourceSpec> srcs, IReadOnlyList<SecondSkinLayer> hostLayers,
                                                byte[]? baseModel, ShellMatcapLedger.Staged c, ulong authoredCaps, string hostIdentity)
    {
        var without = hostLayers.Where(l => !string.Equals(l.MaterialName, c.Material, StringComparison.Ordinal)).ToList();
        var geometry = ShellGeometryKey(srcs, without, baseModel);
        if (geometry == null) return null;
        return CompanionVerdictCache.Key(geometry + "|for=" + c.MainMaterial, authoredCaps, c.Row.Hash(),
                                         c.SeeThrough.Hash() ^ (c.ToeRegion?.Hash() ?? 0), c.Size, hostIdentity);
    }

    /// <summary>
    /// The authored toe caps' identity (D19): loaded once per service, so the list itself names them; its count is added
    /// so an empty load and a full one never share a key.
    /// </summary>
    private ulong AuthoredCapsHash()
    {
        var caps = AuthoredCaps();
        return ((ulong)(uint)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(caps) << 32) | (uint)caps.Count;
    }

    private sealed partial class ShellSetBuild
    {
        /// <summary>Main layers granted a companion, with their pick.</summary>
        private Dictionary<int, ShellMatcapPick> companionGranted = new();
        private readonly ShellMatcapLedger matcaps = new();
        private byte[]? matcapTemplate;
        private bool matcapTemplateRead;

        internal IReadOnlyList<ShellMatcapOutcome> MatcapOutcomes() => matcaps.Outcomes.ToList();

        private (string Mod, string? Group, string? Option) OwnerOf(int layerIdx)
        {
            var (entry, ov) = gearOverlays[layerIdx];
            return (entry.ModDirectory, ov.OptionGroup, ov.Option);
        }

        /// <summary>
        /// After the layers and pieces are placed (D6, D10, D12): the shells whose rows carry a matcap that can draw get a
        /// companion in the room left over, all-or-none per material; the rest are reported.
        /// </summary>
        private void PlaceMatcapCompanions()
        {
            companionGranted = new Dictionary<int, ShellMatcapPick>();
            var placed = work.Select(w => w.LayerIdx).ToHashSet();
            var (groups, refused) = ShellMatcapLedger.PlanGroups(gearOverlays.Select(g => g.Overlay).ToList(), placed);
            foreach (var (i, why) in refused) matcaps.Report(OwnerOf(i), gearOverlays[i].Overlay.MatcapPick!, why);
            if (groups.Count == 0) return;
            ShellHostAllocation.PlaceCompanions(alloc, layerSurface, groups);
            foreach (var (main, _) in alloc.CompanionWork) companionGranted[main] = gearOverlays[main].Overlay.MatcapPick!;
            foreach (var main in alloc.CompanionDropped)
                matcaps.Report(OwnerOf(main), gearOverlays[main].Overlay.MatcapPick!, ShellMatcapStatus.NoRoom);
        }

        /// <summary>
        /// Stage <paramref name="i"/>'s companion after its shell's textures (D16): the masks came back on
        /// <paramref name="mainNormal"/>. Null — with an outcome — when there is nothing to stage. Nothing is written here.
        /// </summary>
        private ShellMatcapLedger.Staged? StageCompanion(int i, int hIdx, ShellMatcapPick pick, DeferredShellNormal mainNormal,
                                                         HostAccessory host, string hostCode, string matVariant, bool spanning)
        {
            var owner = OwnerOf(i);
            if (ShellMatcapLedger.StageRefusal(mainNormal) is { } refusal)
            {
                matcaps.Report(owner, pick, refusal, mainNormal.MatcapRowTexels);
                return null;
            }
            var t = PhaseCounter.Begin();
            try
            {
                var (entry, _) = gearOverlays[i];
                var globalFolder = Path.Combine(outputRoot, SidecarDiscoveryService.MatcapsSubdir);
                var resolved = ShellMatcapFiles.Resolve(pick.Image, entry.SidecarRoot, globalFolder, service.MatcapPack?.Available());
                if (resolved.Status is { } bad)
                {
                    matcaps.Report(owner, pick, bad, mainNormal.MatcapRowTexels);
                    service.log.Debug("[Proteus] second skin: row matcap {0} on {1} not drawn — {2}", pick.Image, owner.Mod, bad);
                    return null;
                }
                var baked = ShellMatcapFiles.BakeCached(resolved.Path!, resolved.Side,
                    (p, side) => service.textureLoader.LoadPngAsRgba(p, side, side));
                if (baked == null)
                {
                    matcaps.Report(owner, pick, ShellMatcapStatus.ImageUnreadable, mainNormal.MatcapRowTexels);
                    return null;
                }
                if (!matcapTemplateRead) { matcapTemplate = service.MatcapTemplate(); matcapTemplateRead = true; }
                if (matcapTemplate == null)
                {
                    matcaps.Report(owner, pick, ShellMatcapStatus.NoTemplate, mainNormal.MatcapRowTexels);
                    return null;
                }

                // The companion takes the material letter below its shell's and the disk letter after it.
                char compLetter = (char)('a' + host.BaseMatCount + inHost[hIdx]);
                char disk = DiskId(diskLetter + 1);
                string matName = $"mt_c{hostCode}{host.Prefix}{host.SetId:D4}_{host.Slot}_{compLetter}.mtrl";
                string matGamePath = $"chara/{host.Tree}/{host.Prefix}{host.SetId:D4}/material/{matVariant}/{matName}";
                string texPrefix = $"chara/{host.Tree}/{host.Prefix}{host.SetId:D4}/texture/ss_{disk}_";
                byte[] mtrl = MatcapMaterial.Build(matcapTemplate, texPrefix + "norm.tex", texPrefix + "mask.tex",
                                                   texPrefix + "mcap.tex", alphaThreshold: null, showBackfaces: spanning);
                return new ShellMatcapLedger.Staged
                {
                    MainLayerIdx = i, Host = hIdx, Pick = pick, Owner = owner,
                    Material = "/" + matName, MatGamePath = matGamePath, Disk = disk, TexPrefix = texPrefix,
                    Norm = mainNormal.CompanionNorm!, Size = mainNormal.Size, Mcap = baked.Rgba, McapSide = baked.Side, Mtrl = mtrl,
                    Row = mainNormal.MatcapRow!, SeeThrough = mainNormal.MatcapSee!, ToeRegion = mainNormal.MatcapToe,
                    RowTexels = mainNormal.MatcapRowTexels,
                };
            }
            catch (Exception ex)
            {
                service.log.Error(ex, "[Proteus] second skin: row matcap {0} on {1} could not be staged", pick.Image, owner.Mod);
                matcaps.Report(owner, pick, ShellMatcapStatus.Failed, mainNormal.MatcapRowTexels);
                return null;
            }
            finally { service.statsMatcapBake.Stop(t); }
        }

        private Func<ShellMatcapLedger.Staged, string?> VerdictKeys(int h, IReadOnlyList<SecondSkinWriter.SourceSpec> srcs)
        {
            var host = hosts[h];
            var identity = $"{host.Prefix}{host.SetId:D4}_{host.Slot}";
            ulong caps = service.AuthoredCapsHash();
            return c => CompanionVerdictKey(srcs, perHostLayers[h], host.BaseModel, c, caps, identity);
        }

        /// <summary>Before host <paramref name="h"/> is built: companions a remembered verdict rules out are left out (D19).</summary>
        internal void ApplyCachedVerdicts(int h, IReadOnlyList<SecondSkinWriter.SourceSpec> srcs)
        {
            // Until none applies: a verdict is keyed on the layers left when it was taken, so one taken after another
            // companion was dropped only matches once that one is out again.
            int n = 0, pass;
            while ((pass = matcaps.ApplyCachedVerdicts(h, perHostLayers[h], service.companionVerdicts, VerdictKeys(h, srcs))) > 0)
                n += pass;
            if (n > 0)
                service.log.Debug("[Proteus] second skin: {0} row matcap(s) on host {1} came out empty before — not built", n, h);
        }

        /// <summary>After host <paramref name="h"/>'s build: companions it came out empty or unsafe for are taken out.</summary>
        internal bool DropEmptyCompanions(int h, SecondSkinWriter.MatcapReport report, IReadOnlyList<SecondSkinWriter.SourceSpec> srcs)
            => matcaps.DropEmpty(h, perHostLayers[h], report, service.companionVerdicts, VerdictKeys(h, srcs));

        /// <summary>Host <paramref name="h"/> was rebuilt: its surviving companions take the rebuilt model's footprints.</summary>
        internal bool RefreshCompanions(int h, SecondSkinWriter.MatcapReport report, IReadOnlyList<SecondSkinWriter.SourceSpec> srcs)
            => matcaps.Refresh(h, perHostLayers[h], report, service.companionVerdicts, VerdictKeys(h, srcs));

        /// <summary>Host <paramref name="h"/>'s model is final: write and redirect the companions it draws (D16).</summary>
        internal bool PublishCompanions(int h) => matcaps.Publish(h, perHostLayers[h], c => WriteCompanion(h, c));

        /// <summary>Host <paramref name="h"/>'s build threw with companions in it: take them all out (failed), so it builds without.</summary>
        internal bool FailCompanions(int h)
        {
            matcaps.RestoreRedirects(h, redirects);
            return matcaps.FailAll(h, perHostLayers[h]);
        }

        /// <summary>One companion's files and redirects, all or nothing: no redirect is added unless every file is in place.</summary>
        private bool WriteCompanion(int h, ShellMatcapLedger.Staged c)
        {
            try
            {
                bool compress = service.config.EnableCompression && service.textureLoader.CompressionAffordable();
                var local = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (slot, data, side) in new[]
                         {
                             ("norm", c.Norm, c.Size),
                             ("mask", MatcapMaterial.Solid(MatcapMaterial.WhiteRgba), 16),
                             ("mcap", c.Mcap, c.McapSide),
                         })
                {
                    if (service.WriteShellSlot(slot, data, side, side, texturesDir, c.Disk, compress, ref shellChanged,
                                               out var disk) != WriteOutcome.Written)
                    {
                        CountWriteFailure(h);
                        return false;
                    }
                    local[c.TexPrefix + slot + ".tex"] = Rel(outputRoot, disk);
                }
                var matDisk = Path.Combine(materialsDir, ShellOutputNames.Material(c.Disk, ShellOutputNames.ContentHash(c.Mtrl)));
                shellChanged |= WriteIfChanged(matDisk, c.Mtrl);
                local[c.MatGamePath] = Rel(outputRoot, matDisk);
                if (c.MainMtrlCut is { } cutMtrl && c.MainNormal != null)
                {
                    var mainDisk = Path.Combine(materialsDir, ShellOutputNames.Material(c.MainNormal.Letter, ShellOutputNames.ContentHash(cutMtrl)));
                    shellChanged |= WriteIfChanged(mainDisk, cutMtrl);
                    local[c.MainMatGamePath] = Rel(outputRoot, mainDisk);
                }
                c.Replaced = local.Keys.ToDictionary(k => k, k => redirects.TryGetValue(k, out var was) ? was : null,
                                                     StringComparer.OrdinalIgnoreCase);
                foreach (var (gp, rel) in local) redirects[gp] = rel;
                return true;
            }
            catch (Exception ex)
            {
                CountWriteFailure(h);
                service.log.Error("[Proteus] second skin: the row matcap beneath {0} could not be written ({1}) — left out",
                    c.MainMaterial, ex.Message);
                return false;
            }
        }

        /// <summary>Every host is built: each shell's cut goes to its held normal, and every companion is reported (D13).</summary>
        private void FinishMatcaps(IReadOnlySet<int> builtHosts)
        {
            matcaps.Finish(builtHosts);
            matcaps.RestoreUncutMains(redirects);
            if (matcaps.Outcomes.Count > 0)
                service.log.Debug("[Proteus] second skin: {0} row matcap(s) — {1}", matcaps.Outcomes.Count,
                    string.Join(", ", matcaps.Outcomes.Select(o => $"{o.ModDirectory}:{o.Row}{o.Sub}={o.Status}")));
        }
    }
}
