using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using static Proteus.Services.VariantRepointPlan;

namespace Proteus.Tests;

/// <summary>
/// The shared walk with its third stage: which stages run, and what is reloaded, said and brought on after them
/// (plan show-accessories, decision 13).
/// </summary>
public class ShowAccessoriesWalkTests
{
    // ── how the walk reloaded with two stages, kept as it was ───────────────

    private sealed record Seen(List<(string Root, string Label, bool Pending, string Chats)> Roots, bool Redraw, string Cause);

    /// <summary>The reload as it was before the third stage (VariantRepointWatcher.ReloadChanged at 945e665b), recorded.</summary>
    private static Seen Before(RunKind kind, bool autoRedraw, Dictionary<string, int>? counts, Dictionary<string, int>? biboCounts,
                               IEnumerable<string> changed, IEnumerable<string> reconciled)
    {
        var modRoots = changed.Union(reconciled, StringComparer.OrdinalIgnoreCase).ToList();
        var roots = new List<(string, string, bool, string)>();
        foreach (var root in modRoots)
        {
            bool bibo = biboCounts?.ContainsKey(root) == true || kind is RunKind.OldBiboFixNow or RunKind.OldBiboUndoWorn;
            var label = bibo && counts?.ContainsKey(root) != true ? "old Bibo skin" : "gear variants";
            bool pending = false;
            var chats = new List<string>();
            if (counts != null && (counts.ContainsKey(root) || biboCounts?.ContainsKey(root) != true))
            {
                pending = true;
                if (counts.TryGetValue(root, out var n)) chats.Add("gear " + n);
            }
            if (biboCounts != null && biboCounts.TryGetValue(root, out var files) && files > 0) chats.Add("bibo " + files);
            roots.Add((root, label, pending, string.Join(",", chats)));
        }
        if (modRoots.Count == 0) return new Seen(roots, false, "");
        bool redraw = RedrawAfter(kind, autoRedraw, true);
        bool biboOnly = kind is RunKind.OldBiboFixNow or RunKind.OldBiboUndoWorn
                        || (biboCounts is { Count: > 0 } && (counts == null || counts.Count == 0));
        return new Seen(roots, redraw, redraw ? biboOnly ? "old Bibo skin" : "gear variants" : "");
    }

    private static Seen Now(ReloadPlan p)
        => new(p.Roots.Select(r => (r.Root, r.Owner, r.JoinsRefreshPending,
                                    string.Join(",", r.Chats.Select(c => c.Stage.ChatLine!(c.Count, ""))))).ToList(),
               p.Reveal == Reveal.Redraw, p.Reveal == Reveal.Redraw ? p.Cause : "");

    private static void Same(Seen expected, Seen actual, string why)
    {
        Assert.True(expected.Roots.SequenceEqual(actual.Roots),
                    $"{why}: expected {string.Join(" ", expected.Roots)}, got {string.Join(" ", actual.Roots)}");
        Assert.True(expected.Redraw == actual.Redraw && expected.Cause == actual.Cause, $"{why}: {expected.Cause} / {actual.Cause}");
    }

    private static string GearChat(int n, string _) => "gear " + n;
    private static string BiboChat(int n, string _) => "bibo " + n;

    /// <summary>Every way two mods can each be written or reconciled by the two stages.</summary>
    public static IEnumerable<(Dictionary<string, int> Gear, List<string> Reconciled, Dictionary<string, int> Bibo)> Cases()
    {
        string[] mods = ["A", "B"];
        for (int mask = 0; mask < 64; mask++)
        {
            var gear = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var bibo = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var reconciled = new List<string>();
            for (int m = 0; m < 2; m++)
            {
                int bits = mask >> (m * 3);
                if ((bits & 1) != 0) gear[mods[m]] = m + 1;
                if ((bits & 2) != 0) reconciled.Add(mods[m]);
                if ((bits & 4) != 0) bibo[mods[m]] = m + 3;
            }
            yield return (gear, reconciled, bibo);
        }
    }

    [Theory] // [EDGE-show-accessories-37] [EDGE-show-accessories-44]
    [InlineData(true)]
    [InlineData(false)]
    public void PlanReload_keeps_todays_two_stage_behaviour(bool autoRedraw)
    {
        foreach (var (gear, reconciled, bibo) in Cases())
        {
            var why = $"gear [{string.Join(",", gear.Keys)}] reconciled [{string.Join(",", reconciled)}] bibo [{string.Join(",", bibo.Keys)}]";
            foreach (var kind in new[] { RunKind.Repoint, RunKind.RepointNow })
            {
                // Gear variants, with the old Bibo skin stage on the automatic walk only.
                var b = kind == RunKind.Repoint ? bibo : null;
                Same(Before(kind, autoRedraw, gear, b, gear.Keys.Union(b?.Keys ?? Enumerable.Empty<string>()), reconciled),
                     Now(PlanReload(b == null ? [GearResult(kind, autoRedraw, gear, reconciled, GearChat)]
                         : [GearResult(kind, autoRedraw, gear, reconciled, GearChat), OldBiboResult(kind, autoRedraw, b, BiboChat)])),
                     $"{kind} {why}");
            }
            Same(Before(RunKind.UndoWorn, autoRedraw, null, null, gear.Keys, reconciled),
                 Now(PlanReload([GearResult(RunKind.UndoWorn, autoRedraw, gear, reconciled, GearChat)])), $"undo {why}");
            // The old Bibo skin stage alone: automatic with Gear variants off, and its buttons.
            foreach (var kind in new[] { RunKind.Repoint, RunKind.OldBiboFixNow, RunKind.OldBiboUndoWorn })
                Same(Before(kind, autoRedraw, null, kind == RunKind.OldBiboUndoWorn ? null : bibo, bibo.Keys, []),
                     Now(PlanReload([OldBiboResult(kind, autoRedraw, bibo, BiboChat)])), $"{kind} alone {why}");
        }
    }

    // ── with the third stage ────────────────────────────────────────────────

    private static StageResult Show(Reveal wants, params string[] roots)
        => new("show accessories", roots.ToDictionary(r => r, _ => 1), wants, ChatLine: (n, _) => "show " + n, YieldsToReconcile: true);

    private static Dictionary<string, int> On(params string[] roots) => roots.ToDictionary(r => r, _ => 1);

    [Fact] // [EDGE-show-accessories-37] [EDGE-show-accessories-44]
    public void A_mod_two_stages_touched_keeps_gear_variants_name_and_both_chat_lines()
    {
        var reconciled = Assert.Single(PlanReload([GearResult(RunKind.Repoint, false, On(), ["A"], GearChat), Show(Reveal.None, "A")]).Roots);
        Assert.Equal(("gear variants", true), (reconciled.Owner, reconciled.JoinsRefreshPending));
        Assert.Equal(["show accessories"], reconciled.Chats.Select(c => c.Stage.Label));

        var both = Assert.Single(PlanReload([GearResult(RunKind.Repoint, false, On("A"), [], GearChat), Show(Reveal.None, "a")]).Roots);
        Assert.Equal(("gear variants", true), (both.Owner, both.JoinsRefreshPending));
        Assert.Equal(["gear variants", "show accessories"], both.Chats.Select(c => c.Stage.Label));

        var bibo = Assert.Single(PlanReload([OldBiboResult(RunKind.Repoint, false, On("A"), BiboChat), Show(Reveal.None, "A")]).Roots);
        Assert.Equal(("old Bibo skin", false), (bibo.Owner, bibo.JoinsRefreshPending));

        var alone = Assert.Single(PlanReload([GearResult(RunKind.Repoint, false, On(), [], GearChat), Show(Reveal.None, "A")]).Roots);
        Assert.Equal(("show accessories", false), (alone.Owner, alone.JoinsRefreshPending));
    }

    [Fact] // [EDGE-show-accessories-24]
    public void PlanReload_takes_the_strongest_request()
    {
        var p = PlanReload([GearResult(RunKind.Repoint, true, On("A"), []), Show(Reveal.InPlace, "B")]);
        Assert.Equal((Reveal.Redraw, "gear variants"), (p.Reveal, p.Cause));
        p = PlanReload([GearResult(RunKind.Repoint, true, On(), []), Show(Reveal.InPlace, "B")]);
        Assert.Equal((Reveal.InPlace, "show accessories"), (p.Reveal, p.Cause));
        // A button brings on what an earlier edit showed, with nothing written now.
        p = PlanReload([Show(Reveal.Redraw)]);
        Assert.Empty(p.Roots);
        Assert.Equal((Reveal.Redraw, "show accessories"), (p.Reveal, p.Cause));
        Assert.Equal(Reveal.None, PlanReload([]).Reveal);
    }

    [Fact] // [AC-show-accessories-5]
    public void Every_run_kind_against_all_eight_switch_combinations()
    {
        for (int i = 0; i < 8; i++)
        {
            var on = (Stages)i;
            Assert.Equal(on, StagesFor(RunKind.Repoint, on));
            foreach (var kind in new[] { RunKind.RepointNow, RunKind.UndoWorn }) Assert.Equal(Stages.Gear, StagesFor(kind, on));
            foreach (var kind in new[] { RunKind.OldBiboFixNow, RunKind.OldBiboUndoWorn }) Assert.Equal(Stages.OldBibo, StagesFor(kind, on));
            foreach (var kind in new[] { RunKind.ShowNow, RunKind.ShowUndoWorn }) Assert.Equal(Stages.Show, StagesFor(kind, on));
            for (int was = 0; was < 8; was++)
                Assert.Equal(new[] { 1, 2, 4 }.Any(b => (was & b) == 0 && (i & b) != 0), SwitchRose((Stages)was, on));
        }
    }
}
