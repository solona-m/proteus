using System;
using System.Collections.Generic;
using System.IO;
using Proteus.Services;
using Xunit;
using static Proteus.Services.LivePreviewPolicy;

namespace Proteus.Tests;

/// <summary>#186: the Studio's live preview is never a base, and a drawn check with one in its window concludes nothing.</summary>
public class UpstreamPreviewTests
{
    private const string Real = @"C:\Penumbra\Rings\ring.mdl", Older = @"C:\Penumbra\Rings\older.mdl";
    private static readonly string Managed = @"C:\Penumbra\Proteus";
    private static readonly string Shared = Path.Combine(Managed, ManagedModPaths.LivePreviewSubdir, "1-ab-000002.mdl");

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-15")]
    public void FallbackOrder()
    {
        // [EDGE-issue-sweep-e-15]
        Assert.Equal(Real, CompositorService.BehindPreview(Real, Older, _ => true));
        Assert.Equal(Older, CompositorService.BehindPreview(null, Older, _ => true));
        Assert.Equal(Older, CompositorService.BehindPreview(Real, Older, f => f != Real));
        Assert.Null(CompositorService.BehindPreview(Real, Older, _ => false));
        Assert.Null(CompositorService.BehindPreview(null, null, _ => true));
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-10")]
    public void Preview_NeverRemembered()
    {
        // [AC-issue-sweep-e-10] The preview branch comes first, and writes the memo only from the file behind it.
        string up = IssueSweepEWiringTests.Source("Services/CompositorService.Upstream.cs");
        string core = IssueSweepEWiringTests.Member(up, "private string? ResolveUpstreamCore(");
        int preview = core.IndexOf("if (disk != null && LiveBrushPreview.IsPreviewFile(disk))", StringComparison.Ordinal);
        int own = core.IndexOf("if (disk != null && !IsOwnOutput(disk))", StringComparison.Ordinal);
        Assert.True(preview >= 0 && preview < own);
        string branch = core[preview..own];
        Assert.DoesNotContain("_upstreamByGamePath[gamePath] = disk", branch);
        Assert.Contains("_upstreamByGamePath[gamePath] = behind;", branch);
        Assert.Contains("_upstreamUnsettled[gamePath] = 0;", branch);
        Assert.Contains("&& !ShowsPreview(p))", IssueSweepEWiringTests.Member(up, "private List<string> PrimeUpstreamCache("));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-26")]
    public void Settle_PreviewPath_DroppedAndMissed()
    {
        // [EDGE-issue-sweep-e-26] A shared preview is in our own folder, yet is not "still masked".
        bool Own(string p) => p.StartsWith(Managed, StringComparison.OrdinalIgnoreCase);
        bool Preview(string p) => LiveBrushPreview.IsPreviewFile(p, Managed);
        Assert.Equal(CompositorService.SettleRead.Preview, CompositorService.ReadForSettle(Shared, Own, Preview));
        Assert.Equal(CompositorService.SettleRead.Masked, CompositorService.ReadForSettle(Managed + @"\models\x.mdl", Own, Preview));
        Assert.Equal(CompositorService.SettleRead.Masked, CompositorService.ReadForSettle(null, Own, Preview));
        Assert.Equal(CompositorService.SettleRead.Upstream, CompositorService.ReadForSettle(Real, Own, Preview));

        string settle = IssueSweepEWiringTests.Member(IssueSweepEWiringTests.Source("Services/CompositorService.Upstream.cs"),
                                          "private Dictionary<string, string> SettleUpstreams(");
        int at = settle.IndexOf("if (read == SettleRead.Preview)", StringComparison.Ordinal);
        Assert.True(at >= 0);
        Assert.Contains("pending.RemoveAt(i);", settle[at..settle.IndexOf("continue;", at, StringComparison.Ordinal)]);
        // Missing from the settled answers: missed, and tried again.
        Assert.Equal(((string?)null, false), CompositorService.PrimeResult("chara/x.mdl", new Dictionary<string, string>(),
                                                                          false, true, false));
    }

    [Theory]
    [Trait("Plan", "AC-issue-sweep-e-10")]
    // seen, up now, ended in the window, with a redraw
    [InlineData(false, false, false, false, "Judge")]
    [InlineData(true, true, false, false, "Keep")]
    [InlineData(true, false, false, false, "Keep")]     // gone, its end not noted yet
    [InlineData(true, false, true, false, "Keep")]
    [InlineData(true, false, true, true, "Restart")]
    [InlineData(true, true, true, true, "Keep")]        // a newer preview took over
    public void AfterWindow_EveryCase(bool seen, bool up, bool ended, bool redraw, string expected)
        // [AC-issue-sweep-e-10]
        => Assert.Equal(expected, AfterWindow(seen, up, ended, redraw).ToString());

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-10")]
    public void MissingBeside_OnlyHostsNoPreviewCovers()
    {
        // [AC-issue-sweep-e-10] A ring's preview excuses the ring's shell, not the one on the glasses.
        const string ring = "chara/accessory/a0031/model/c0201a0031_ril.mdl", met = "chara/equipment/e5521/model/c0201e5521_met.mdl";
        const string onRing = "chara/accessory/a0031/material/v0001/mt_c0201a0031_ril_c.mtrl",
                     onMet = "chara/equipment/e5521/material/v0003/mt_c0201e5521_met_a.mtrl", nowhere = "chara/x/material/v0001/mt_x.mtrl";
        string[] all = [onRing, onMet, nowhere];
        Assert.Equal([onMet], CompositorService.MissingBeside(all, [ring, met], new HashSet<string> { ring }));
        Assert.Empty(CompositorService.MissingBeside(all, [ring, met], new HashSet<string> { ring, met }));
        Assert.Empty(CompositorService.MissingBeside([onRing], [ring, met], new HashSet<string> { ring }));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-24")]
    public void AfterWindow_EndedInside()
        // [EDGE-issue-sweep-e-24] Ended before the first read: the reads may still be of the preview's model.
        => Assert.Equal(DrawnVerdict.Restart, AfterWindow(false, false, true, true));

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-25")]
    public void AfterWindow_EndedWithoutRedraw_KeepsProbe()
        // [EDGE-issue-sweep-e-25]
        => Assert.Equal(DrawnVerdict.Keep, AfterWindow(false, false, true, false));
}
