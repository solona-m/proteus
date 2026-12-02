using System;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// #100: how <c>AutoRefitWatcher</c> runs the live-preview rules of <see cref="Proteus.Services.AutoRefitDecisions"/>.
/// The watcher cannot be built in a test, so its wiring is pinned by reading the source, as
/// <see cref="AutoRefitRunNowForTests"/> does. Textual on purpose: change these with the code.
/// </summary>
public class AutoRefitPreviewWiringTests
{
    private static string Dir([CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus", "Services", "AutoRefit");

    private static string Watcher() => File.ReadAllText(Path.Combine(Dir(), "AutoRefitWatcher.cs"));

    private static string Harness() => File.ReadAllText(Path.Combine(Dir(), "AutoRefitWatcher.Harness.cs"));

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

    private static int At(string body, string what)
    {
        int i = body.IndexOf(what, StringComparison.Ordinal);
        Assert.True(i >= 0, $"no {what}");
        return i;
    }

    private static string Walk() => Method(Watcher(), "private void Walk()");

    private static string WalkSlot() => Method(Watcher(), "private string WalkSlot(");

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-1")]
    [Trait("Plan", "AC-100-154-preview-redirects-2")]
    public void Walk_runs_the_preview_step()
    {
        var walk = Walk();
        Assert.Matches(@"PreviewedSlots\([^;]*LiveBrushPreview\.IsPreviewFile\)", walk);
        Assert.Contains("PreviewStep(lastSeen, read, previewed, unseenBehindPreview, all,", walk);
        Assert.Contains("lastSeen = step.Look", walk);
        Assert.Contains("unseenBehindPreview = step.NoteOnly", walk);
        Assert.Matches(@"bool MayRefit\(string s\) => AutoRefitDecisions\.ShouldRefit\(", walk);
        Assert.Contains("var changed = step.Changed", walk);
        Assert.DoesNotContain("AutoRefitDecisions.Changed(lastSeen", walk);
    }

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-6")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-5")]
    public void Forced_walk_logs_every_previewed_slot_at_Information()
    {
        var walk = Walk();
        var loop = Method(walk, "foreach (string slot in step.Previewed)");
        int forced = At(loop, "if (all)");
        int info = At(loop, "log.Information(");
        int debug = At(loop, "log.Debug(");
        Assert.True(forced < info && info < debug, "forced: Information; otherwise Debug");
        Assert.Contains("live preview", loop);
    }

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-7")]
    public void Walk_logs_each_deferred_dependent()
    {
        var walk = Walk();
        int loop = At(walk, "foreach (string slot in step.Deferred)");
        var after = walk[loop..];
        Assert.Contains("log.Information(", after[..after.IndexOf(';')]);
        Assert.Contains("waits for the chest/legs piece", after[..after.IndexOf(';')]);
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-24")]
    public void WalkSlot_checks_previews_before_ShouldRefit()
    {
        var body = WalkSlot();
        int preview = At(body, "DrawnFromPreview(resolved");
        Assert.True(preview < At(body, "ShouldRefit("));
        if (body.Contains("OwnRefitSource.Resolve", StringComparison.Ordinal))
            Assert.True(preview < At(body, "OwnRefitSource.Resolve"));

        int partner = At(body, "WaitsForPartner(");
        Assert.True(At(body, "if (skip != AutoRefitDecisions.Skip.None)") < partner);
        Assert.True(partner < At(body, "new Beside("));
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-16")]
    [Trait("Plan", "AC-100-154-preview-redirects-7")]
    public void WalkSlot_skips_a_dependent_whose_partner_is_previewed()
    {
        Assert.Contains("AutoRefitDecisions.Skip.PartnerPreviewed", WalkSlot());
        Assert.Contains("AutoRefitDecisions.Skip.Previewed", WalkSlot());
        Assert.Contains("WalkSlot(", Method(Harness(), "RunNowFor(string modRoot)"));
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-6")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-25")]
    public void Abandon_on_a_preview_forgets_the_slot_with_a_null_guard()
    {
        var src = Watcher();
        int from = At(src, "case AutoRefitDecisions.Reread.Abandon:");
        int to = src.IndexOf("case AutoRefitDecisions.Reread.Retarget:", from, StringComparison.Ordinal);
        Assert.True(to > from);
        var abandon = src[from..to];
        Assert.Contains("DrawnFromPreview(now.Resolved", abandon);
        Assert.Contains("await OnFramework(() =>", abandon);
        int forget = At(abandon, "lastSeen?.Remove(r.Slot)");
        Assert.True(At(abandon, "await OnFramework(() =>") < forget);
        // A walk is asked for: the preview may already be down, its walk having carried the piece.
        Assert.True(forget < At(abandon, "RequestWalkIn("));

        Assert.DoesNotContain("IsPreviewFile(now.Resolved", src);
        Assert.DoesNotContain("IsPreviewFile(resolved", src);
    }
}
