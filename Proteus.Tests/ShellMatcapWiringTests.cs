using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Interop;
using Proteus.Services;
using Proteus.Services.Matcap;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// How the shell build carries a row matcap (plan overlay-row-matcap): which shells ask, staging, the verdicts, the
/// rebuild without an empty companion, publish, the combine across hosts and the cut on the held normal — through the
/// build's <see cref="ShellMatcapLedger"/> and the service's real normal writer.
/// </summary>
public class ShellMatcapWiringTests
{
    private const int S = 16;

    private static BitMask Mask(int size, params int[] set)
    {
        var m = new BitMask(size);
        foreach (var i in set) m[i] = true;
        return m;
    }

    private static BitMask Range(int size, int from, int to)
    {
        var m = new BitMask(size);
        for (int i = from; i < to; i++) m[i] = true;
        return m;
    }

    private static ResolvedOverlay Overlay(OverlayDescriptor d, ShellMatcapPick? pick)
        => new(d, null, null, null) { MatcapPick = pick };

    private static OverlayDescriptor Cloth() => new() { Layer = OverlayLayer.Gear, Shader = OverlayDescriptor.DefaultGearShader };

    private static readonly ShellMatcapPick Gold = new(3, true, "gold.png");

    private static ShellMatcapLedger.Staged Staged(int host, string main = "/mt_main_b.mtrl", string comp = "/mt_main_a.mtrl",
                                                   SecondSkinService.DeferredShellNormal? normal = null, BitMask? row = null)
        => new()
        {
            MainLayerIdx = 0, Host = host, Pick = Gold, Owner = ("Mod", "G", "O"), Material = comp, Size = S,
            Row = row ?? Range(S, 0, S * S), SeeThrough = new BitMask(S), MainMaterial = main, RowTexels = S * S,
            MainNormal = normal ?? new SecondSkinService.DeferredShellNormal { Size = S },
        };

    private static List<SecondSkinLayer> Layers(params string[] names)
        => names.Select(n => new SecondSkinLayer { MaterialName = n }).ToList();

    private static SecondSkinWriter.MatcapReport Report(string main, MatcapFootprint fp)
        => new() { Footprints = { [main] = fp } };

    // ── Which shells ask ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void NoPick_NoCompanion_NoExtraDeferral() // [EDGE-overlay-row-matcap-22]
    {
        var (groups, refused) = ShellMatcapLedger.PlanGroups([Overlay(Cloth(), null), Overlay(Cloth(), null)], new HashSet<int> { 0, 1 });
        Assert.Empty(groups);
        Assert.Empty(refused);

        // The split leaves an overlay without a matcap the very same object, so nothing downstream sees a difference.
        var plain = new ResolvedOverlay(Cloth(), [new ColorTableRowPreset { Row = 2, SubRowA = new() { Diffuse = "#FF0000" } }], null, null);
        Assert.Same(plain, CompositorService.SplitRowMatcap(plain));
    }

    [Fact]
    public void Partition_IgnoresMatcapForPromotion() // [AC-overlay-row-matcap-8]
    {
        var skin = new OverlayDescriptor { Layer = OverlayLayer.Skin };
        var (groups, refused) = ShellMatcapLedger.PlanGroups([Overlay(skin, Gold), Overlay(Cloth(), Gold)], new HashSet<int> { 0, 1 });
        // The skin-rendered overlay is not made a shell for its matcap; it is reported as needing cloth.
        Assert.Equal([(0, ShellMatcapStatus.NeedsCloth)], refused);
        Assert.Single(groups);
        Assert.Equal([1], groups[0]);
    }

    [Fact]
    public void ContentAndMaskPaths_NeverReadMatcap() // [EDGE-overlay-row-matcap-11]
    {
        var mask = Cloth();
        mask.IsMaskShell = true;
        // A mask shell with a pick, and a pick on a shell that was not placed: neither asks nor is reported.
        var (groups, refused) = ShellMatcapLedger.PlanGroups([Overlay(mask, Gold), Overlay(Cloth(), Gold)], new HashSet<int> { 0 });
        Assert.Empty(groups);
        Assert.Empty(refused);
    }

    [Fact]
    public void RowEmpty_StagesNoCompanion() // [EDGE-overlay-row-matcap-2]
    {
        var none = new SecondSkinService.DeferredShellNormal { Size = S, MatcapRow = new BitMask(S), MatcapSee = new BitMask(S) };
        Assert.Equal(ShellMatcapStatus.RowEmpty, ShellMatcapLedger.StageRefusal(none));

        var missing = new SecondSkinService.DeferredShellNormal { Size = S };
        Assert.Equal(ShellMatcapStatus.Failed, ShellMatcapLedger.StageRefusal(missing));

        var ok = new SecondSkinService.DeferredShellNormal
        {
            Size = S, MatcapRow = Mask(S, 1), MatcapSee = new BitMask(S), MatcapRowTexels = 1, CompanionNorm = new byte[S * S * 4],
        };
        Assert.Null(ShellMatcapLedger.StageRefusal(ok));
    }

    // ── Verdicts, rebuild, publish ───────────────────────────────────────────────────────────────────

    [Fact]
    public void EmptyCompanion_TriggersHostRebuild() // [EDGE-overlay-row-matcap-20]
    {
        var ledger = new ShellMatcapLedger();
        var c = Staged(0);
        ledger.Add(c);
        var layers = Layers(c.Material, c.MainMaterial);
        var cache = new CompanionVerdictCache();

        bool rebuild = ledger.DropEmpty(0, layers, Report(c.MainMaterial, new MatcapFootprint(null, Mask(S, 4), S, 0, 3, false)),
                                        cache, _ => "k");
        Assert.True(rebuild);
        Assert.DoesNotContain(layers, l => l.MaterialName == c.Material);
        Assert.Contains(layers, l => l.MaterialName == c.MainMaterial);
        Assert.Equal(ShellMatcapStatus.NothingDrawable, c.Status);
        // Remembered with its Denied, for the next composite.
        Assert.True(cache.TryGet("k", out var v));
        Assert.True(v.Denied![4]);
    }

    [Fact]
    public void Rebuild_SurvivorsTakeTheRebuiltModelsFootprints() // [EDGE-overlay-row-matcap-42]
    {
        // Two companions on one host; one comes out empty and is taken out, which moves the layers above it (push, toe-cap
        // rim). The survivor's footprint is the rebuilt model's, not the discarded build's, so the cut never opens where the
        // rebuilt companion no longer lies.
        var ledger = new ShellMatcapLedger();
        var gone = Staged(0, main: "/mt_m1_b.mtrl", comp: "/mt_m1_a.mtrl");
        var kept = Staged(0, main: "/mt_m2_d.mtrl", comp: "/mt_m2_c.mtrl");
        ledger.Add(gone);
        ledger.Add(kept);
        var layers = Layers(gone.Material, gone.MainMaterial, kept.Material, kept.MainMaterial);
        var first = new SecondSkinWriter.MatcapReport
        {
            Footprints =
            {
                [gone.MainMaterial] = new MatcapFootprint(null, null, S, 0, 0, false),
                [kept.MainMaterial] = new MatcapFootprint(Range(S, 0, S * S), null, S, 9, 0, false),
            },
        };
        Assert.True(ledger.DropEmpty(0, layers, first, new CompanionVerdictCache(), _ => null));

        var rebuilt = Report(kept.MainMaterial, new MatcapFootprint(Range(S, 0, 8), Mask(S, 9), S, 4, 1, false));
        Assert.False(ledger.Refresh(0, layers, rebuilt, new CompanionVerdictCache(), _ => null));
        Assert.Same(rebuilt.Footprints[kept.MainMaterial], Assert.Single(ledger.FootprintsOf(kept.MainMaterial)));
        Assert.Equal(4, kept.Kept);
        Assert.Equal(ShellMatcapStatus.Drawn, kept.Status);

        // A survivor the rebuild leaves with nothing is taken out like any other, and the caller builds again.
        var empty = Report(kept.MainMaterial, new MatcapFootprint(null, null, S, 0, 0, false));
        Assert.True(ledger.Refresh(0, layers, empty, new CompanionVerdictCache(), _ => null));
        Assert.DoesNotContain(layers, l => l.MaterialName == kept.Material);
        Assert.Equal(ShellMatcapStatus.NothingDrawable, kept.Status);

        // ...its verdict remembered with the rebuilt Denied, for the next composite.
        var gone2 = Staged(0, main: "/mt_m3_f.mtrl", comp: "/mt_m3_e.mtrl");
        var cache = new CompanionVerdictCache();
        var l2 = Layers(gone2.Material, gone2.MainMaterial);
        var ledger2 = new ShellMatcapLedger();
        ledger2.Add(gone2);
        ledger2.DropEmpty(0, l2, Report(gone2.MainMaterial, new MatcapFootprint(Range(S, 0, 8), null, S, 5, 0, false)),
                          cache, _ => "k");
        Assert.True(ledger2.Refresh(0, l2, Report(gone2.MainMaterial, new MatcapFootprint(null, Mask(S, 6), S, 0, 2, false)),
                                    cache, _ => "k"));
        Assert.True(cache.TryGet("k", out var v));
        Assert.Equal(ShellMatcapStatus.NothingDrawable, v.Status);
        Assert.True(v.Denied![6]);

        // ...and one whose shell drew nothing on the rebuild is taken out, with nothing remembered and no footprint.
        var gone3 = Staged(0, main: "/mt_m4_h.mtrl", comp: "/mt_m4_g.mtrl");
        var cache3 = new CompanionVerdictCache();
        var l3 = Layers(gone3.Material, gone3.MainMaterial);
        var ledger3 = new ShellMatcapLedger();
        ledger3.Add(gone3);
        ledger3.DropEmpty(0, l3, Report(gone3.MainMaterial, new MatcapFootprint(Range(S, 0, 8), null, S, 5, 0, false)),
                          cache3, _ => "k");
        Assert.True(ledger3.Refresh(0, l3, new SecondSkinWriter.MatcapReport(), cache3, _ => "k"));
        Assert.Equal(ShellMatcapStatus.NothingDrawable, gone3.Status);
        Assert.False(cache3.TryGet("k", out _));
        Assert.Empty(ledger3.FootprintsOf(gone3.MainMaterial));

        // The host build reads every rebuild's own report.
        var src = Source(Path.Combine("Services", "SecondSkinService.HostModelBuild.cs"));
        Assert.Contains("rebuild = again != null && build.RefreshCompanions(h, again, srcs);", src);
        Assert.Contains("if (again != null) build.RefreshCompanions(h, again, srcs);", src);
    }

    [Fact]
    public void PublishedButNothingCut_ShellMaterialBackOnItsUncutFile() // [AC-overlay-row-matcap-7]
    {
        // Published (its mesh and files are out) but the combined footprint opens nothing: the shell's normal stays whole,
        // so its material goes back to the uncut one — the cut material's cutout threshold belongs only over an opened normal.
        var ledger = new ShellMatcapLedger();
        var c = Staged(0);
        var drawn = Staged(1, main: "/mt_m2_d.mtrl", comp: "/mt_m2_c.mtrl");
        ledger.Add(c);
        ledger.Add(drawn);
        var layers = Layers(c.Material, c.MainMaterial);
        var layers1 = Layers(drawn.Material, drawn.MainMaterial);
        // Kept triangles, but everything Denied: nothing the cut may open.
        ledger.DropEmpty(0, layers, Report(c.MainMaterial, new MatcapFootprint(Range(S, 0, 8), Range(S, 0, S * S), S, 5, 0, false)),
                         new CompanionVerdictCache(), _ => null);
        ledger.DropEmpty(1, layers1, Report(drawn.MainMaterial, new MatcapFootprint(Range(S, 0, S * S), null, S, 5, 0, false)),
                         new CompanionVerdictCache(), _ => null);
        foreach (var x in new[] { c, drawn })
        {
            x.MainMatGamePath = x.MainMaterial + ".game";
            x.MainMtrlCut = [1];
        }
        var redirects = new Dictionary<string, string>
            { [c.MainMatGamePath] = "cut", [c.Material] = "comp", [drawn.MainMatGamePath] = "cut2" };
        Assert.False(ledger.Publish(0, layers, x =>
        {
            x.Replaced = new Dictionary<string, string?> { [x.MainMatGamePath] = "uncut", [x.Material] = null };
            return true;
        }));
        Assert.False(ledger.Publish(1, layers1, x =>
        {
            x.Replaced = new Dictionary<string, string?> { [x.MainMatGamePath] = "uncut2" };
            return true;
        }));
        ledger.Finish(new HashSet<int> { 0, 1 });
        ledger.RestoreUncutMains(redirects);

        Assert.Equal(ShellMatcapStatus.NothingDrawable, c.Status);
        Assert.Equal("uncut", redirects[c.MainMatGamePath]);
        Assert.Equal("comp", redirects[c.Material]);                 // its mesh is in the model: its material stays
        Assert.Equal(ShellMatcapStatus.Drawn, drawn.Status);
        Assert.Equal("cut2", redirects[drawn.MainMatGamePath]);      // a cut shell keeps its cut material
        Assert.Contains("matcaps.RestoreUncutMains(redirects);",
                        Source(Path.Combine("Services", "SecondSkinService.ShellMatcap.cs")));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("unsafe")]
    [InlineData("missing")]
    public void Refresh_PublishedSurvivorLeftWithNothing_StaysInModel_ShellUncut(string kind) // [AC-overlay-row-matcap-7]
    {
        // The publish rebuild: a published survivor keeps its place (its files are out, its mesh is in the model), and with
        // nothing usable its shell is left whole on its uncut material.
        var ledger = new ShellMatcapLedger();
        var c = Staged(0);
        ledger.Add(c);
        var layers = Layers(c.Material, c.MainMaterial);
        ledger.DropEmpty(0, layers, Report(c.MainMaterial, new MatcapFootprint(Range(S, 0, 8), null, S, 5, 0, false)),
                         new CompanionVerdictCache(), _ => null);
        c.MainMatGamePath = "main.game";
        c.MainMtrlCut = [1];
        Assert.False(ledger.Publish(0, layers, x =>
        {
            x.Replaced = new Dictionary<string, string?> { [x.MainMatGamePath] = "uncut" };
            return true;
        }));
        var rebuilt = kind switch
        {
            "empty" => Report(c.MainMaterial, new MatcapFootprint(null, null, S, 0, 0, false)),
            "unsafe" => Report(c.MainMaterial, new MatcapFootprint(null, null, S, 0, 0, true)),
            _ => new SecondSkinWriter.MatcapReport(),
        };
        var cache = new CompanionVerdictCache();
        Assert.False(ledger.Refresh(0, layers, rebuilt, cache, _ => "k"));
        Assert.Contains(layers, l => l.MaterialName == c.Material);
        Assert.Equal(0, c.Kept);
        Assert.False(cache.TryGet("k", out _));

        var redirects = new Dictionary<string, string> { [c.MainMatGamePath] = "cut" };
        ledger.Finish(new HashSet<int> { 0 });
        ledger.RestoreUncutMains(redirects);
        Assert.Null(c.MainNormal!.MatcapCut);
        Assert.Equal(kind == "unsafe" ? ShellMatcapStatus.UvUnsafe : ShellMatcapStatus.NothingDrawable, c.Status);
        Assert.Equal("uncut", redirects[c.MainMatGamePath]);
    }

    [Fact]
    public void RestoreUncutMains_OnlyWhileRedirected_OnlyForACutMaterial() // [AC-overlay-row-matcap-7]
    {
        ShellMatcapLedger Published(ShellMatcapLedger.Staged c, byte[]? cutMtrl)
        {
            var ledger = new ShellMatcapLedger();
            ledger.Add(c);
            var layers = Layers(c.Material, c.MainMaterial);
            ledger.DropEmpty(0, layers, Report(c.MainMaterial, new MatcapFootprint(Range(S, 0, 8), null, S, 5, 0, false)),
                             new CompanionVerdictCache(), _ => null);
            c.MainMatGamePath = "main.game";
            c.MainMtrlCut = cutMtrl;
            ledger.Publish(0, layers, x =>
            {
                x.Replaced = new Dictionary<string, string?> { [x.MainMatGamePath] = "uncut" };
                return true;
            });
            return ledger;
        }

        // The host's model could not be written: its material redirects were taken out, and none comes back.
        var a = Staged(0);
        var la = Published(a, [1]);
        la.Finish(new HashSet<int>());
        var none = new Dictionary<string, string>();
        la.RestoreUncutMains(none);
        Assert.Equal(ShellMatcapStatus.Failed, a.Status);
        Assert.Empty(none);

        // Cutout alpha off: no cut material was published, so the shell's redirect is never touched.
        var b = Staged(0);
        var lb = Published(b, null);
        lb.Finish(new HashSet<int>());
        var kept = new Dictionary<string, string> { ["main.game"] = "authored" };
        lb.RestoreUncutMains(kept);
        Assert.Equal("authored", kept["main.game"]);
    }

    [Fact]
    public void CutOpeningNoTexel_ReportedNothingDrawable_ShellUncut() // [AC-overlay-row-matcap-7]
    {
        // A footprint that lies wholly outside the row opens nothing: the shell is left whole and the matcap says so.
        var ledger = new ShellMatcapLedger();
        var c = Staged(0, row: Range(S, 0, 4));
        ledger.Add(c);
        var layers = Layers(c.Material, c.MainMaterial);
        ledger.DropEmpty(0, layers, Report(c.MainMaterial, new MatcapFootprint(Range(S, S * S - 8, S * S), null, S, 5, 0, false)),
                         new CompanionVerdictCache(), _ => null);
        ledger.Publish(0, layers, _ => true);
        ledger.Finish(new HashSet<int> { 0 });
        Assert.Null(c.MainNormal!.MatcapCut);
        Assert.Equal(ShellMatcapStatus.NothingDrawable, c.Status);
    }

    [Fact]
    public void HostBuildCatch_NeverBlamesAnEmptyShellOnTheMatcaps() // [AC-overlay-row-matcap-7]
    {
        var src = Source(Path.Combine("Services", "SecondSkinService.HostModelBuild.cs"));
        Assert.Contains("catch (Exception ex) when (ex is not EmptyShellException)", src);
        var verdicts = Source(Path.Combine("Services", "SecondSkinService.ShellMatcap.cs"));
        Assert.Contains("while ((pass = matcaps.ApplyCachedVerdicts(", verdicts);
    }

    [Fact]
    public void DroppedLayer_HeldNormal_NeverRegistered() // [EDGE-overlay-row-matcap-32]
    {
        // A layer dropped after its normal was held gives its disk letter to the next; registering its held normal would
        // let the deferred write put it over the next layer's normal. It is registered only once the material is in.
        var src = Source(Path.Combine("Services", "SecondSkinService.ShellTextureBake.cs"));
        int material = src.IndexOf("build.redirects[matGamePath] = Rel(build.outputRoot, matDisk);", StringComparison.Ordinal);
        int register = src.IndexOf("build.pendingNormals.Add(", StringComparison.Ordinal);
        Assert.True(material > 0 && register > material, "the held normal is registered before the layer is in");
        Assert.Equal(register, src.LastIndexOf("build.pendingNormals.Add(", StringComparison.Ordinal));
    }

    [Fact]
    public void AssignSlots_ConsultsVerdictBeforeStaging() // [EDGE-overlay-row-matcap-38]
    {
        // Deviation (recorded): the verdict is consulted before the host's writer runs — the host key is known only once
        // all of its layers are assigned — so a remembered verdict means the companion is never built.
        var cache = new CompanionVerdictCache();
        cache.Put("k", new CompanionVerdictCache.Verdict(ShellMatcapStatus.NothingDrawable, Mask(S, 7), S, 2));
        var ledger = new ShellMatcapLedger();
        var c = Staged(0);
        ledger.Add(c);
        var layers = Layers(c.Material, c.MainMaterial);

        Assert.Equal(1, ledger.ApplyCachedVerdicts(0, layers, cache, _ => "k"));
        Assert.Equal([c.MainMaterial], layers.Select(l => l.MaterialName));
        Assert.Equal(ShellMatcapStatus.NothingDrawable, c.Status);
        // Its Denied still reaches the combine.
        Assert.True(ledger.FootprintsOf(c.MainMaterial).Single().Denied![7]);
        // A key the cache doesn't hold leaves the companion in.
        var other = new ShellMatcapLedger();
        var d = Staged(0);
        other.Add(d);
        var keep = Layers(d.Material, d.MainMaterial);
        Assert.Equal(0, other.ApplyCachedVerdicts(0, keep, cache, _ => "elsewhere"));
        Assert.Equal(2, keep.Count);
    }

    [Fact]
    public void VerdictHit_HostKeyEqualsNoCompanionKey() // [EDGE-overlay-row-matcap-38]
    {
        // With the companion taken out by a verdict, the host's geometry key is the one it had with no matcap at all, so
        // the memo serves the no-companion shell and the writer does not run.
        var model = new byte[4096];
        new Random(5).NextBytes(model);
        var srcs = new List<SecondSkinWriter.SourceSpec> { new(model, DelegateKey: "keep:-|uv:-") };
        var main = new SecondSkinLayer { MaterialName = "/mt_main_b.mtrl" };
        var comp = ShellMatcap.CompanionLayerFor(main, "/mt_main_a.mtrl", Mask(S, 1), new BitMask(S), null);
        var without = SecondSkinService.ShellGeometryKey(srcs, [main], null);
        var with = SecondSkinService.ShellGeometryKey(srcs, [comp, main], null);
        Assert.NotNull(without);
        Assert.NotEqual(without, with);

        var cache = new CompanionVerdictCache();
        cache.Put("k", new CompanionVerdictCache.Verdict(ShellMatcapStatus.NothingDrawable, null, S, 0));
        var ledger = new ShellMatcapLedger();
        ledger.Add(Staged(0, main.MaterialName, comp.MaterialName));
        var layers = new List<SecondSkinLayer> { comp, main };
        ledger.ApplyCachedVerdicts(0, layers, cache, _ => "k");
        Assert.Equal(without, SecondSkinService.ShellGeometryKey(srcs, layers, null));
    }

    [Fact]
    public void CompanionWriteFails_TakenOut_ShellNotCut() // [EDGE-overlay-row-matcap-19]
    {
        // A companion whose files can't be written leaves the host's layers (the caller rebuilds), and its shell is not cut.
        var ledger = new ShellMatcapLedger();
        var c = Staged(0);
        ledger.Add(c);
        var layers = Layers(c.Material, c.MainMaterial);
        ledger.DropEmpty(0, layers, Report(c.MainMaterial, new MatcapFootprint(Range(S, 0, 8), null, S, 5, 0, false)),
                         new CompanionVerdictCache(), _ => null);
        Assert.Equal(ShellMatcapStatus.Drawn, c.Status);

        Assert.True(ledger.Publish(0, layers, _ => false));
        Assert.DoesNotContain(layers, l => l.MaterialName == c.Material);
        ledger.Finish(new HashSet<int> { 0 });
        Assert.Null(c.MainNormal!.MatcapCut);
        Assert.Equal(ShellMatcapStatus.Failed, ledger.Outcomes.Single().Status);
    }

    [Fact]
    public void CompanionFailure_NotStaged_MainUncut() // [EDGE-overlay-row-matcap-19]
    {
        // A write that throws is a failure like any other: no redirect, out of the model, shell whole.
        var ledger = new ShellMatcapLedger();
        var c = Staged(0);
        ledger.Add(c);
        var layers = Layers(c.Material, c.MainMaterial);
        ledger.DropEmpty(0, layers, Report(c.MainMaterial, new MatcapFootprint(Range(S, 0, 8), null, S, 5, 0, false)),
                         new CompanionVerdictCache(), _ => null);
        Assert.True(ledger.Publish(0, layers, _ => throw new IOException("disk full")));
        ledger.Finish(new HashSet<int> { 0 });
        Assert.False(c.Published);
        Assert.Null(c.MainNormal!.MatcapCut);
    }

    [Fact]
    public void DroppedCompanion_NoRedirect_EveryModelMaterialResolves() // [EDGE-overlay-row-matcap-39]
    {
        // Publish is called only for companions that drew; one dropped before it is never written.
        var ledger = new ShellMatcapLedger();
        var empty = Staged(0);
        ledger.Add(empty);
        var layers = Layers(empty.Material, empty.MainMaterial);
        ledger.DropEmpty(0, layers, Report(empty.MainMaterial, new MatcapFootprint(null, null, S, 0, 0, false)),
                         new CompanionVerdictCache(), _ => null);
        int writes = 0;
        Assert.False(ledger.Publish(0, layers, _ => { writes++; return true; }));
        Assert.Equal(0, writes);
        Assert.Equal([empty.MainMaterial], layers.Select(l => l.MaterialName));
    }

    // ── The combine and the cut ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void NoCut_UnlessCompanionInFinalModelAndFootprintUsable() // [AC-overlay-row-matcap-7]
    {
        var fp = new MatcapFootprint(Range(S, 0, 8), null, S, 3, 0, false);
        var c = Staged(0);
        Assert.Null(ShellMatcapLedger.CutFor(c, hostBuilt: true, [fp]));          // not published
        c.Published = true;
        Assert.Null(ShellMatcapLedger.CutFor(c, hostBuilt: false, [fp]));         // host never published
        Assert.Null(ShellMatcapLedger.CutFor(c, hostBuilt: true, []));            // no footprint
        Assert.Null(ShellMatcapLedger.CutFor(c, true, [fp with { Unsafe = true }]));                         // unsafe member
        Assert.Null(ShellMatcapLedger.CutFor(c, true, [new MatcapFootprint(Range(8, 0, 4), null, 8, 1, 0, false)])); // other size
        Assert.Null(ShellMatcapLedger.CutFor(c, true, [fp with { Denied = Range(S, 0, 8) }]));              // all denied
        Assert.NotNull(ShellMatcapLedger.CutFor(c, true, [fp]));
    }

    [Fact]
    public void HostModelBuild_CollectsFootprintsPerHost_NotUnioned() // [EDGE-overlay-row-matcap-40]
    {
        var ledger = new ShellMatcapLedger();
        var a = Staged(0);
        var b = Staged(1);
        ledger.Add(a);
        ledger.Add(b);
        ledger.DropEmpty(0, Layers(a.Material, a.MainMaterial), Report(a.MainMaterial, new MatcapFootprint(Range(S, 0, 8), null, S, 2, 0, false)),
                         new CompanionVerdictCache(), _ => null);
        ledger.DropEmpty(1, Layers(b.Material, b.MainMaterial), Report(b.MainMaterial, new MatcapFootprint(Range(S, 8, 16), null, S, 2, 0, false)),
                         new CompanionVerdictCache(), _ => null);
        Assert.Equal(2, ledger.FootprintsOf(a.MainMaterial).Count);
    }

    [Fact]
    public void CachedVerdictHost_DeniedFedToCombine_NoCutTexelItDraws() // [EDGE-overlay-row-matcap-43]
    {
        // Two hosts share the shell's sheet. Host 0 builds its companion; host 1's companion is remembered empty, its
        // rejected row triangles' texels Denied. No texel under them may be cut, though host 0 allows it.
        var normal = new SecondSkinService.DeferredShellNormal { Size = S };
        var ledger = new ShellMatcapLedger();
        var built = Staged(0, normal: normal);
        var remembered = Staged(1, normal: normal);
        ledger.Add(built);
        ledger.Add(remembered);
        var cache = new CompanionVerdictCache();
        var denied = Range(S, 4, 12);
        cache.Put("h1", new CompanionVerdictCache.Verdict(ShellMatcapStatus.NothingDrawable, denied, S, 3));

        var l1 = Layers(remembered.Material, remembered.MainMaterial);
        ledger.ApplyCachedVerdicts(1, l1, cache, c => c.Host == 1 ? "h1" : null);
        var l0 = Layers(built.Material, built.MainMaterial);
        ledger.DropEmpty(0, l0, Report(built.MainMaterial, new MatcapFootprint(Range(S, 0, S * S), null, S, 6, 0, false)),
                         cache, _ => null);
        ledger.Publish(0, l0, _ => true);
        ledger.Finish(new HashSet<int> { 0, 1 });

        var cut = normal.MatcapCut;
        Assert.NotNull(cut);
        // The real cut opens texels, and none within its window of a Denied one.
        var norm = Enumerable.Repeat((byte)255, S * S * 4).ToArray();
        Assert.True(ShellMatcap.ApplyCut(norm, S, built.Row, cut) > 0);
        for (int i = 0; i < S * S; i++)
            if (denied[i]) Assert.Equal(255, norm[i * 4 + 2]);
        for (int i = 0; i < S * S; i++)
            if (denied[i]) Assert.False(cut![i]);
        Assert.True(cut![0]);
    }

    [Fact]
    public void MainFailsAfterCompanion_CompanionUnstaged_LetterReturned() // [EDGE-overlay-row-matcap-32]
    {
        // The main shell's own material or files fail after its companion was staged: the companion is reported failed,
        // never added to the ledger or the host's layers, and neither the host's material slot nor the disk letter moves
        // for either. The bake's failure paths return before the success tail that adds and advances.
        var src = Source(Path.Combine("Services", "SecondSkinService.ShellTextureBake.cs"));
        int stage = src.IndexOf("staged = build.StageCompanion(", StringComparison.Ordinal);
        int add = src.IndexOf("build.matcaps.Add(staged);", StringComparison.Ordinal);
        int layer = src.IndexOf("Matcap.ShellMatcap.CompanionLayerFor(shellLayer", StringComparison.Ordinal);
        Assert.True(stage > 0 && add > stage && layer > stage);
        var between = src[stage..add];
        // Every failure between staging and the add reports the companion failed and leaves (return or continue).
        int failures = 0;
        foreach (var marker in new[] { "catch (Exception ex)", "catch (OutputWriteException ex)" })
        {
            int at = between.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(at >= 0, marker);
            var block = between[at..between.IndexOf('}', between.IndexOf("Failed", at, StringComparison.Ordinal))];
            Assert.Contains("staged.Owner, staged.Pick, Matcap.ShellMatcapStatus.Failed", block);
            // ...and leaves the layer: no fall-through into the success tail.
            Assert.Matches(@"Matcap\.ShellMatcapStatus\.Failed[^;]*;\s*continue;", block + "}");
            failures++;
        }
        Assert.Equal(2, failures);
        // Slots and letters advance only after the add.
        Assert.DoesNotContain("build.inHost[hIdx]++", between);
        Assert.DoesNotContain("build.diskLetter++", between);
    }

    [Fact]
    public void Finish_PublishedButHostNotBuilt_ReportsFailed() // [AC-overlay-row-matcap-7]
    {
        // The host's model write threw after its companion was published: failed, not "nothing drawable", and no cut.
        var ledger = new ShellMatcapLedger();
        var c = Staged(0);
        ledger.Add(c);
        var layers = Layers(c.Material, c.MainMaterial);
        ledger.DropEmpty(0, layers, Report(c.MainMaterial, new MatcapFootprint(Range(S, 0, 8), null, S, 5, 0, false)),
                         new CompanionVerdictCache(), _ => null);
        ledger.Publish(0, layers, _ => true);
        ledger.Finish(new HashSet<int>());
        Assert.Equal(ShellMatcapStatus.Failed, ledger.Outcomes.Single().Status);
        Assert.Null(c.MainNormal!.MatcapCut);
    }

    [Fact]
    public void BuildThrowsWithCompanions_AllTakenOut_HostBuildsWithout() // [AC-overlay-row-matcap-7]
    {
        var ledger = new ShellMatcapLedger();
        var a = Staged(0);
        var other = Staged(1);
        ledger.Add(a);
        ledger.Add(other);
        var layers = Layers(a.Material, a.MainMaterial);
        Assert.True(ledger.FailAll(0, layers));
        Assert.Equal([a.MainMaterial], layers.Select(l => l.MaterialName));
        Assert.Equal(ShellMatcapStatus.Failed, a.Status);
        Assert.Equal(ShellMatcapLedger.Pending, other.Status);   // another host's: untouched
        Assert.False(ledger.FailAll(0, layers));                 // nothing left of ours: the failure isn't the matcap's

        // A published companion's redirects are put back first: its own gone, the shell's material on its uncut file.
        var pub = new ShellMatcapLedger();
        var p = Staged(3);
        var elsewhere = Staged(4);
        pub.Add(p);
        pub.Add(elsewhere);
        p.Published = elsewhere.Published = true;
        p.Replaced = new Dictionary<string, string?> { ["main.mtrl"] = "uncut", ["comp.mtrl"] = null };
        elsewhere.Replaced = new Dictionary<string, string?> { ["main4.mtrl"] = "uncut4" };
        var redirects = new Dictionary<string, string>
            { ["main.mtrl"] = "cut", ["comp.mtrl"] = "comp", ["main4.mtrl"] = "cut4", ["other"] = "x" };
        pub.RestoreRedirects(3, redirects);
        // Host 4's published companion is left as it is.
        Assert.Equal(new Dictionary<string, string> { ["main.mtrl"] = "uncut", ["main4.mtrl"] = "cut4", ["other"] = "x" }, redirects);

        // The wiring: what a publish replaces is read before it is overwritten, and put back before FailAll clears Published.
        var write = Source(Path.Combine("Services", "SecondSkinService.ShellMatcap.cs"));
        int replaced = write.IndexOf("c.Replaced = local.Keys", StringComparison.Ordinal);
        int set = write.IndexOf("foreach (var (gp, rel) in local) redirects[gp] = rel;", StringComparison.Ordinal);
        Assert.True(replaced > 0 && set > replaced, "Replaced must be captured before the redirects are set");
        int restore = write.IndexOf("matcaps.RestoreRedirects(h, redirects);", StringComparison.Ordinal);
        int fail = write.IndexOf("return matcaps.FailAll(h, perHostLayers[h]);", StringComparison.Ordinal);
        Assert.True(restore > 0 && fail > restore, "FailCompanions must restore before FailAll");
        // And the service rethrows in that case, so the host fails as before.
        var src = Source(Path.Combine("Services", "SecondSkinService.HostModelBuild.cs"));
        Assert.Contains("if (!build.FailCompanions(h)) throw;", src);
    }

    [Fact]
    public void Finish_PendingHostNeverBuilt_ReportsFailed() // [AC-overlay-row-matcap-7]
    {
        var ledger = new ShellMatcapLedger();
        ledger.Add(Staged(2));
        ledger.Finish(new HashSet<int>());
        Assert.Equal(ShellMatcapStatus.Failed, ledger.Outcomes.Single().Status);
    }

    // ── The shell's material under cutout alpha ──────────────────────────────────────────────────────

    [Fact]
    public void CutoutAlpha_RaisesThresholdOnlyWithBuiltCompanion() // [EDGE-overlay-row-matcap-17]
    {
        var mtrl = TextureLoader.PatchConstantValues(SyntheticMatcapMod.Reflection(), MatcapMaterial.ConstAlphaThreshold, 0f).data;
        Assert.Null(SecondSkinService.MainMaterialForCut(mtrl, cutoutAlpha: false));
        var cut = SecondSkinService.MainMaterialForCut(mtrl, cutoutAlpha: true)!;
        Assert.Equal(MatcapRowCut.CutThreshold, TextureLoader.ConstantValue(cut, MatcapMaterial.ConstAlphaThreshold));

        // The raised material is published only with a companion that drew and was written.
        var ledger = new ShellMatcapLedger();
        var c = Staged(0);
        c.MainMtrlCut = cut;
        ledger.Add(c);
        var layers = Layers(c.Material, c.MainMaterial);
        ledger.DropEmpty(0, layers, Report(c.MainMaterial, new MatcapFootprint(null, null, S, 0, 0, false)),
                         new CompanionVerdictCache(), _ => null);
        var written = new List<ShellMatcapLedger.Staged>();
        ledger.Publish(0, layers, s => { written.Add(s); return true; });
        Assert.Empty(written);
    }

    // ── The held normal: cut, and its write failures (the service's real writer) ─────────────────────

    private sealed class Service : IDisposable
    {
        public readonly string Dir = Path.Combine(Path.GetTempPath(), "proteus-mcap-wiring-" + Guid.NewGuid().ToString("N"));
        public readonly SecondSkinService Skin;

        public Service()
        {
            Directory.CreateDirectory(Dir);
            var log = Substitute.For<IPluginLog>();
            var (pi, _) = ContribSpecTests.PluginInterfaceProxy.Create(throwing: true);
            var bridge = new PenumbraBridge(pi, log);
            Skin = new SecondSkinService(bridge, new TextureLoader(Substitute.For<IDataManager>(), log),
                                         new SidecarDiscoveryService(bridge, log), new UVRemapService(log, Dir),
                                         new Configuration { EnableCompression = false }, log);
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, true); } catch { /* best effort */ }
        }
    }

    private static (SecondSkinService.DeferredShellNormal N, List<(string, int, SecondSkinService.DeferredShellNormal)> Pending)
        Held(string dir, bool withCut)
    {
        var norm = new byte[S * S * 4];
        for (int i = 0; i < S * S; i++) { norm[i * 4] = 128; norm[i * 4 + 1] = 128; norm[i * 4 + 2] = 255; norm[i * 4 + 3] = 255; }
        var n = new SecondSkinService.DeferredShellNormal
        {
            Norm = norm, Size = S, Letter = 'c', TexturesDir = dir, OutputRoot = dir, GamePath = "chara/x/ss_c_norm.tex",
            MatcapWant = (3, true),
        };
        if (withCut)
        {
            n.MatcapRowForCut = Range(S, 0, S * S);
            n.MatcapCut = Range(S, 0, S * S);
        }
        return (n, [("/mt_main_b.mtrl", 0, n)]);
    }

    [Fact]
    public void CutNormal_Written_OpensTheRow() // [AC-overlay-row-matcap-1]
    {
        using var svc = new Service();
        var (n, pending) = Held(svc.Dir, withCut: true);
        var redirects = new Dictionary<string, string>();
        bool changed = false;
        svc.Skin.WriteDeferredNormals(pending, new(), redirects, ref changed);
        Assert.True(redirects.ContainsKey(n.GamePath));

        // The uncut normal, written the same way, lands under another name: the redirect serves the cut one.
        var (u, uncut) = Held(Path.Combine(svc.Dir, "u"), withCut: false);
        Directory.CreateDirectory(u.TexturesDir);
        var r2 = new Dictionary<string, string>();
        svc.Skin.WriteDeferredNormals(uncut, new(), r2, ref changed);
        Assert.NotEqual(Path.GetFileName(redirects[n.GamePath]), Path.GetFileName(r2[u.GamePath]));
        // The held bytes themselves are never cut in place.
        Assert.All(Enumerable.Range(0, S * S), i => Assert.Equal(255, n.Norm![i * 4 + 2]));
    }

    [Fact]
    public void CutNormalWriteFails_ServesUncut_NeverLastNormalFor() // [EDGE-overlay-row-matcap-33]
    {
        using var svc = new Service();
        bool changed = false;

        // Learn the cut and uncut names, then block the cut one with a directory of that name.
        var (n, pending) = Held(svc.Dir, withCut: true);
        var first = new Dictionary<string, string>();
        svc.Skin.WriteDeferredNormals(pending, new(), first, ref changed);
        var cutFile = Path.Combine(svc.Dir, Path.GetFileName(first[n.GamePath]));
        File.Delete(cutFile);
        Directory.CreateDirectory(cutFile);

        int failures = 0;
        var second = new Dictionary<string, string>();
        svc.Skin.WriteDeferredNormals(pending, new(), second, ref changed, () => failures++);
        Assert.True(second.ContainsKey(n.GamePath));
        Assert.NotEqual(Path.GetFileName(cutFile), Path.GetFileName(second[n.GamePath]));   // served uncut
        Assert.True(failures >= 1);

        // Both blocked: no redirect at all — an older normal of the same letter (cut for an older footprint) is never served.
        var uncutFile = Path.Combine(svc.Dir, Path.GetFileName(second[n.GamePath]));
        File.Delete(uncutFile);
        Directory.CreateDirectory(uncutFile);
        var old = Path.Combine(svc.Dir, "ss_c_norm_0123456789abcdef.tex");
        File.WriteAllBytes(old, new byte[64]);
        var third = new Dictionary<string, string>();
        svc.Skin.WriteDeferredNormals(pending, new(), third, ref changed);
        Assert.False(third.ContainsKey(n.GamePath));
    }

    // ── Wiring order, read off the source (the build itself needs the game) ─────────────────────────

    private static string Source(string relative)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "Proteus", "Proteus.csproj"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!, "Proteus", relative));
    }

    [Fact]
    public void ShellMemoClear_AlwaysPairedWithVerdictClear() // [EDGE-overlay-row-matcap-43]
    {
        var services = Directory.GetFiles(Path.Combine(FindRoot(), "Proteus"), "*.cs", SearchOption.AllDirectories);
        foreach (var f in services)
        {
            var text = File.ReadAllText(f);
            int at = 0;
            while ((at = text.IndexOf("_shellMemo.Clear()", at, StringComparison.Ordinal)) >= 0)
            {
                // The only clear is ClearShellMemo, which empties the verdicts on its next line.
                Assert.EndsWith("SecondSkinService.ShellMatcap.cs", f);
                Assert.Contains("companionVerdicts.Clear()", text.Substring(at, 120));
                at++;
            }
        }
    }

    private static string FindRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "Proteus", "Proteus.csproj"))) dir = Path.GetDirectoryName(dir);
        return dir!;
    }

    [Fact]
    public void MemoReuse_CarriesMatcapFootprints() // [EDGE-overlay-row-matcap-27]
    {
        // The memo keeps the build's footprints, and a hit hands them back: a reused shell still says where to cut.
        var field = typeof(SecondSkinService).GetField("_shellMemo", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Assert.Contains(typeof(SecondSkinWriter.MatcapReport), field.FieldType.GetGenericArguments()[1].GetGenericArguments());
        var host = Source(Path.Combine("Services", "SecondSkinService.HostModelBuild.cs"));
        Assert.Contains("return companions ? memo.Matcap ?? new SecondSkinWriter.MatcapReport() : null;", host);
    }

    [Fact]
    public void Masks_AfterApplyRowOpacity_FromUnrepairedIndex() // [EDGE-overlay-row-matcap-14]
    {
        var src = Source(Path.Combine("Services", "SecondSkinService.ShellTextureWrite.cs"));
        int opacity = src.IndexOf("ApplyRowOpacity();", StringComparison.Ordinal);
        int masks = src.IndexOf("MatcapMasks();", StringComparison.Ordinal);
        Assert.True(opacity > 0 && masks > opacity);
        Assert.Contains("ShellMatcap.Masks(a, index, texSize", src);
    }

    [Fact]
    public void AssignSlots_StagesCompanionBeforeMain_AndDefersMainNormal() // [AC-overlay-row-matcap-1]
    {
        var src = Source(Path.Combine("Services", "SecondSkinService.ShellTextureBake.cs"));
        // The normal is held for a matcap shell, the companion is staged after the shell's textures, and goes into the
        // host's layers before the shell (one layer beneath it).
        Assert.Contains("DeferredShellNormal? deferredNormal = reinforce || wantsMatcap", src);
        int stage = src.IndexOf("build.StageCompanion(", StringComparison.Ordinal);
        int compLayer = src.IndexOf("CompanionLayerFor(shellLayer", StringComparison.Ordinal);
        int mainLayer = src.IndexOf("build.perHostLayers[hIdx].Add(shellLayer);", StringComparison.Ordinal);
        Assert.True(stage > 0 && compLayer > stage && mainLayer > compLayer);
    }

    [Fact]
    public void SpanningMain_CompanionShowsBackfaces() // [EDGE-overlay-row-matcap-25]
    {
        var src = Source(Path.Combine("Services", "SecondSkinService.ShellMatcap.cs"));
        Assert.Contains("showBackfaces: spanning", src);
    }

    [Fact]
    public void NoLetterArithmeticAssumesGapFree() // [EDGE-overlay-row-matcap-39]
    {
        // Material names come from the layers, never from a count: a dropped companion leaves a gap, not a renaming.
        var writer = string.Join("\n", Directory.GetFiles(Path.Combine(FindRoot(), "Proteus", "Services"), "SecondSkinWriter*.cs")
                                                .Select(File.ReadAllText));
        Assert.DoesNotContain("(char)('a' + ", writer);
    }
}
