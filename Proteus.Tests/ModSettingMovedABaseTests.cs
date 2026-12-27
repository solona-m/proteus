using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Proteus.Services;
using Xunit;
using MaterialsMark = Proteus.Services.CompositorService.MaterialsMark;

namespace Proteus.Tests;

/// <summary>
/// #154: a body mod's settings change whose only "move" is the Studio's live preview standing in for the mod's own file
/// moves no base, and an ambient re-assert of that kind (the first Studio save after a load) owes no materials reload.
/// The comparison and the decisions are pure; the compositor's wiring is pinned by reading its source, as
/// <see cref="IdleDiskIoWiringTests"/> does. Textual on purpose: change these with the code.
/// </summary>
public class ModSettingMovedABaseTests
{
    private const string ManagedRoot = @"C:\Penumbra\Proteus";
    private const string Body = "chara/human/c0201/obj/body/b0001/texture/c0201b0001_base.tex";
    private const string Body2 = "chara/human/c0201/obj/body/b0001/texture/c0201b0001_norm.tex";
    private const string ModFile = @"C:\Penumbra\Bibo\tex\base.tex";
    private const string ModFile2 = @"C:\Penumbra\Bibo\tex\norm.tex";
    private static readonly string PrivatePreview = Path.Combine(Path.GetTempPath(), "proteus-live-brush", "1-ab12cd34-000001.tex");
    private const string SharedPreview = @"C:\Penumbra\Proteus\LivePreview\1-ab12cd34-000002.tex";

    private static bool IsPreview(string p) => LiveBrushPreview.IsPreviewFile(p, ManagedRoot);
    private static bool IsOwn(string p) => ManagedModPaths.IsPublishedOutput(p, ManagedRoot);

    private static bool Moved(IReadOnlyDictionary<string, string>? known, IReadOnlyDictionary<string, string?> now,
                              out string detail, out int held, IReadOnlyCollection<string>? supplied = null,
                              IReadOnlySet<string>? bases = null)
        => CompositorService.MovedABase(supplied ?? [.. now.Keys], known, bases ?? new HashSet<string>(now.Keys),
                                        p => now.TryGetValue(p, out var r) ? r : throw new IOException("no answer for " + p),
                                        IsOwn, IsPreview, c => c, out detail, out held);

    private static Dictionary<string, string> Known(params (string Path, string File)[] k)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (p, f) in k) d[p] = f;
        return d;
    }

    private static Dictionary<string, string?> Now(params (string Path, string? File)[] k)
    {
        var d = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (p, f) in k) d[p] = f;
        return d;
    }

    // ── the comparison ──────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-4")]
    public void A_private_preview_resolve_is_not_a_move()
    {
        Assert.False(Moved(Known((Body, ModFile)), Now((Body, PrivatePreview)), out var detail, out int held));
        Assert.Equal(1, held);
        Assert.Contains("shown from the live brush preview", detail);
    }

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-4")]
    public void A_shared_preview_resolve_is_not_a_move()
    {
        Assert.False(Moved(Known((Body, ModFile)), Now((Body, SharedPreview)), out var detail, out int held));
        Assert.Equal(1, held);
        Assert.Contains("shown from the live brush preview", detail);
    }

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-4")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-13")]
    public void Every_shared_path_held_answers_false_and_says_why()
    {
        Assert.False(Moved(Known((Body, ModFile), (Body2, ModFile2)), Now((Body, PrivatePreview), (Body2, SharedPreview)),
                           out var detail, out int held));
        Assert.Equal(2, held);
        Assert.Equal("2 shared base path(s) still resolve to the same file (2 shown from the live brush preview)", detail);
    }

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-5")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-10")]
    public void Another_supplied_path_moving_still_counts_with_a_preview_held()
    {
        const string moved = @"C:\Penumbra\Bibo\tex\norm_alt.tex";
        Assert.True(Moved(Known((Body, ModFile), (Body2, ModFile2)), Now((Body, PrivatePreview), (Body2, moved)),
                          out var detail, out int held));
        Assert.Equal(1, held);
        Assert.Contains(ModFile2 + " -> " + moved, detail);
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-11")]
    public void A_base_remembered_as_a_preview_now_a_mod_file_counts()
    {
        Assert.True(Moved(Known((Body, PrivatePreview)), Now((Body, ModFile)), out var detail, out int held));
        Assert.Equal(0, held);
        Assert.Contains(PrivatePreview + " -> " + ModFile, detail);
    }

    public static TheoryData<string, bool, string> Rules => new()
    {
        { "no composite yet", true, "no composite to compare against" },
        { "not resolved last time", true, " was not resolved by the last composite" },
        { "cannot resolve", true, " could not be resolved" },
        { "resolves to nothing", true, "resolves to our own output" },
        { "resolves to our output", true, "resolves to our own output" },
        { "same file", false, "1 shared base path(s) still resolve to the same file" },
        { "another file", true, ModFile + " -> " },
        { "not a base", false, "0 shared base path(s) still resolve to the same file" },
    };

    [Theory]
    [Trait("Plan", "EDGE-100-154-preview-redirects-12")]
    [MemberData(nameof(Rules))]
    public void Existing_rules_are_unchanged(string rule, bool moved, string says)
    {
        bool answer;
        string detail;
        int held;
        switch (rule)
        {
            case "no composite yet":
                answer = Moved(null, Now((Body, ModFile)), out detail, out held);
                break;
            case "not resolved last time":
                answer = Moved(Known(), Now((Body, ModFile)), out detail, out held);
                break;
            case "cannot resolve":
                answer = Moved(Known((Body, ModFile)), Now(), out detail, out held, supplied: [Body],
                               bases: new HashSet<string> { Body });
                break;
            case "resolves to nothing":
                answer = Moved(Known((Body, ModFile)), Now((Body, null)), out detail, out held);
                break;
            case "resolves to our output":
                answer = Moved(Known((Body, ModFile)), Now((Body, @"C:\Penumbra\Proteus\out\base.tex")), out detail, out held);
                break;
            case "same file":
                answer = Moved(Known((Body, ModFile)), Now((Body, ModFile)), out detail, out held);
                break;
            case "another file":
                answer = Moved(Known((Body, ModFile)), Now((Body, ModFile2)), out detail, out held);
                break;
            default:
                answer = Moved(Known((Body, ModFile)), Now((Body, ModFile2)), out detail, out held,
                               bases: new HashSet<string>());
                break;
        }
        Assert.Equal(moved, answer);
        Assert.Contains(says, detail);
        Assert.Equal(0, held);
    }

    // ── when the materials reload is marked ─────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-4")]
    public void Materials_wait_for_the_recheck_when_the_first_check_moved_nothing()
        => Assert.Equal(MaterialsMark.AtRecheck,
            CompositorService.WhenToMarkMaterials(CompositorService.DecideSettingChange(true, true, true, false, false, false)));

    [Fact]
    [Trait("Plan", "EDGE-sweep-e-followup-9")]
    public void Materials_wait_for_the_recheck_when_only_a_running_composite_may_know_the_mod()
        => Assert.Equal(MaterialsMark.AtRecheck, CompositorService.WhenToMarkMaterials(
            CompositorService.DecideSettingChange(true, false, true, false, false, false, composing: true)));

    [Theory]
    [Trait("Plan", "EDGE-100-154-preview-redirects-20")]
    [InlineData(true, true, true, false, true, false)]    // shapes moved, with a re-check: recomposited now
    [InlineData(true, true, true, true, false, false)]    // a base moved
    [InlineData(true, false, true, false, false, false)]  // not affecting
    [InlineData(true, true, false, false, false, false)]  // no base check
    public void Immediate_mark_cases_are_unchanged(bool surface, bool affects, bool check, bool baseMoved, bool shapes, bool force)
        => Assert.Equal(MaterialsMark.Now,
            CompositorService.WhenToMarkMaterials(CompositorService.DecideSettingChange(surface, affects, check, baseMoved, shapes, force)));

    [Theory]
    [Trait("Plan", "AC-100-154-preview-redirects-4")]
    [Trait("Plan", "AC-100-154-preview-redirects-5")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-18")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-19")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-26")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-27")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-21")]
    [InlineData(false, 1, true, false, false)]   // AC-4: the preview's own redirect, ambient
    [InlineData(true, 0, true, false, true)]     // EDGE-18: a base moved at the re-check
    [InlineData(false, 0, true, false, true)]    // EDGE-19: nothing held, nothing moved
    [InlineData(false, 1, false, false, true)]   // EDGE-27, AC-5: deliberate
    [InlineData(true, 0, false, true, false)]    // EDGE-26: a redraw since answered it
    [InlineData(false, 0, true, true, false)]    // EDGE-26/19
    [InlineData(true, 0, false, false, true)]    // EDGE-21: an unjudged leftover
    public void MaterialsOwedAtRecheck_table(bool moved, int held, bool ambient, bool redrawSince, bool owed)
        => Assert.Equal(owed, CompositorService.MaterialsOwedAtRecheck(moved, held, ambient, redrawSince));

    // ── the compositor's wiring (textual) ───────────────────────────────────

    private static string Events([CallerFilePath] string here = "")
        => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus", "Services", "CompositorService.Events.cs"));

    private static string Method(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        int open = source.IndexOf('{', at + signature.Length), depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[open..(i + 1)];
        }
        Assert.Fail($"unbalanced {signature}");
        return "";
    }

    private static void Before(string body, string first, string then)
    {
        int a = body.IndexOf(first, StringComparison.Ordinal), b = body.IndexOf(then, StringComparison.Ordinal);
        Assert.True(a >= 0, $"no {first}");
        Assert.True(b >= 0, $"no {then}");
        Assert.True(a < b, $"{first} should come before {then}");
    }

    [Fact]
    [Trait("Plan", "AC-100-154-preview-redirects-4")]
    public void The_first_check_and_the_recheck_share_the_preview_aware_comparison()
    {
        var src = Events();
        var wrapper = src[src.IndexOf("private bool ModSettingMovedABase(", StringComparison.Ordinal)..];
        wrapper = wrapper[..wrapper.IndexOf(';')];
        Assert.Contains("MovedABase(", wrapper);
        Assert.Contains("LiveBrushPreview.IsPreviewFile", wrapper);

        Assert.Contains("ModSettingMovedABase(supplied, out why, out _)", Method(src, "void EvaluateSurfaceModOffThread("));
        Assert.Contains("supplied.Count > 0 && ModSettingMovedABase(supplied, out why, out held)", Method(src, "void ScheduleMovedBaseRecheck("));
        Assert.Equal(2, Regex.Matches(src, @"ModSettingMovedABase\(supplied").Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-21")]
    [Trait("Plan", "EDGE-100-154-preview-redirects-29")]
    [Trait("Plan", "AC-100-154-preview-redirects-4")]
    public void Recheck_owns_its_debt()
    {
        var src = Events();
        var eval = Method(src, "void EvaluateSurfaceModOffThread(");
        int decide = eval.IndexOf("DecideSettingChange(", StringComparison.Ordinal);
        Assert.True(decide > 0);
        Assert.DoesNotContain("MarkMaterialsDirty(", eval[..decide]);
        Assert.Matches(@"ScheduleMovedBaseRecheck\([^;]*\bdebt\);\s*markOwed = false;", eval);
        // The debt stays owed until the hand-off: created with markOwed still set, stamped when created.
        var created = Regex.Match(eval, @"else if \(markOwed\)(?<body>[^;]*;)");
        Assert.True(created.Success, "no debt creation");
        Assert.Contains("new RecheckDebt.Debt(Environment.TickCount64,", created.Groups["body"].Value);
        Assert.DoesNotContain("changedAt", eval);

        var schedule = Method(src, "void ScheduleMovedBaseRecheck(");
        Assert.Contains("TryAdd(modDir, mine)", schedule);
        Assert.Contains("pending.TryMerge(", schedule);
        Assert.Contains("mine.Take()", schedule);
        Assert.Contains("MaterialsOwedAtRecheck(moved, held,", schedule);
        Assert.Contains("RedrawSince(", schedule);

        // The finally: Close and pay inside an inner try, the removal of this holder alone in its own inner finally.
        var outer = schedule[schedule.LastIndexOf("finally", StringComparison.Ordinal)..];
        var inner = Regex.Match(schedule,
            @"finally\s*\{\s*try\s*\{(?<pay>[^{}]*(\{[^{}]*\}[^{}]*)*)\}\s*finally\s*\{(?<remove>[^{}]*)\}\s*\}");
        Assert.True(inner.Success, "no nested try/finally in the re-check's finally");
        Assert.Contains("mine.Close()", inner.Groups["pay"].Value);
        Assert.Contains("MarkMaterialsDirty(", inner.Groups["pay"].Value);
        var remove = inner.Groups["remove"].Value;
        Assert.Contains("TryRemove(new KeyValuePair<string, RecheckDebt>(modDir, mine))", remove);
        Assert.DoesNotContain("return", remove);
        Assert.DoesNotContain("throw", remove);
        Assert.Contains("TryRemove(new KeyValuePair<string, RecheckDebt>(modDir, mine))", outer);
        Assert.DoesNotContain("_pendingMoveRecheck.TryRemove(modDir", src);
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-32")]
    public void The_schedule_spin_is_bounded_and_pays_the_debt()
    {
        var src = Events();
        Assert.Matches(@"const int RecheckSpinLimit = \d+;", src);
        var schedule = Method(src, "void ScheduleMovedBaseRecheck(");
        Before(Method(schedule, "if (spin >= RecheckSpinLimit)"), "MarkMaterialsDirty(", "return;");
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-28")]
    public void An_evaluation_that_throws_still_marks()
    {
        var eval = Method(Events(), "void EvaluateSurfaceModOffThread(");
        // The evaluation's own catch: the last one, after the inner shape read's.
        var c = Method(eval[eval.LastIndexOf("catch (Exception ex)", StringComparison.Ordinal)..], "catch (Exception ex)");
        Assert.Contains("if (markOwed) MarkMaterialsDirty(", c);
    }

    [Fact]
    [Trait("Plan", "EDGE-100-154-preview-redirects-26")]
    public void A_snapshot_refreshing_redraw_stamps_the_tick()
    {
        var src = Events();
        var redrawn = Method(src, "void OnLocalPlayerRedrawn(");
        var block = Method(redrawn, "if (snapshot is { Count: > 0 })");
        Before(block, "_activeMtrlSnapshotDirty = false", "_lastSnapshotRefreshTick");
        Assert.DoesNotContain("_lastSnapshotRefreshTick", redrawn.Replace(block, ""));

        Assert.Matches(@"bool RedrawSince\(long tick\) => Interlocked\.Read\(ref _lastSnapshotRefreshTick\) > tick", src);
    }
}
