using System;
using System.IO;
using Proteus.Services;
using Xunit;
using static Proteus.Services.VariantRepointPlan;

namespace Proteus.Tests;

/// <summary>
/// The old Bibo skin stage shares Gear variants' walk; each stage obeys its own switch (plan old-bibo-skin, decision 14).
/// The step choice is pure; the wiring around it (reconcile, counters, mid-run checks) is pinned on the watcher's source.
/// </summary>
public class OldBiboSkinWalkSwitchTests
{
    private static readonly string Watcher = File.ReadAllText(
        OldBiboSkinStageTests.SourcePath("Proteus/Services/VariantRepoint/VariantRepointWatcher.cs"));

    [Theory] // [AC-old-bibo-skin-7] [EDGE-old-bibo-skin-26]
    [InlineData(true, false, true, true, true)]    // old Bibo switched on while Gear variants was on: walks
    [InlineData(false, true, true, true, true)]    // Gear variants switched back on while old Bibo was on: walks
    [InlineData(false, false, true, false, true)]  // the walk as a whole switched on
    [InlineData(true, true, true, true, false)]    // nothing changed
    [InlineData(true, true, false, true, false)]   // a switch went off: nothing to look at
    public void Either_switch_turned_on_walks(bool wasGear, bool wasBibo, bool gear, bool bibo, bool walks)
        => Assert.Equal(walks, SwitchRose(On(wasGear, wasBibo), On(gear, bibo)));

    private static Stages On(bool gear, bool bibo) => (gear ? Stages.Gear : 0) | (bibo ? Stages.OldBibo : 0);

    [Fact] // [EDGE-old-bibo-skin-26]
    public void Rising_switch_requests_a_walk_and_reconcile_only_roots_wait_for_the_refresh()
    {
        Assert.Contains("if (SwitchRose(wasOn, on)) Request(ShaderUpgradePlan.Signal.Enabled);", Watcher);
        var none = new System.Collections.Generic.Dictionary<string, int>();
        var renamed = new System.Collections.Generic.Dictionary<string, int> { ["B"] = 1 };
        var roots = PlanReload([GearResult(RunKind.Repoint, true, none, ["A"]), OldBiboResult(RunKind.Repoint, true, renamed)]).Roots;
        Assert.Equal([("A", true), ("B", false)], System.Linq.Enumerable.Order(System.Linq.Enumerable.Select(roots, x => (x.Root, x.JoinsRefreshPending))));
        Assert.Contains("if (root.JoinsRefreshPending)", Watcher);
    }

    private static string RunBody()
    {
        var start = Watcher.IndexOf("private Action? Run(RunKind kind, bool decline)", StringComparison.Ordinal);
        var end = Watcher.IndexOf("// ── the old Bibo skin stage", start, StringComparison.Ordinal);
        return Watcher[start..end];
    }

    [Theory] // [AC-old-bibo-skin-7]
    [InlineData("Repoint", false, false, false, false)]
    [InlineData("Repoint", true, false, true, false)]
    [InlineData("Repoint", false, true, false, true)]
    [InlineData("Repoint", true, true, true, true)]
    [InlineData("RepointNow", false, false, true, false)]
    [InlineData("RepointNow", false, true, true, false)]
    [InlineData("UndoWorn", false, false, true, false)]
    [InlineData("UndoWorn", true, true, true, false)]
    [InlineData("OldBiboFixNow", false, false, false, true)]
    [InlineData("OldBiboFixNow", true, true, false, true)]
    [InlineData("OldBiboUndoWorn", false, false, false, true)]
    [InlineData("OldBiboUndoWorn", true, true, false, true)]
    public void Truth_table_over_run_kinds_and_switches(string kindName, bool gearOn, bool biboOn, bool gear, bool bibo)
    {
        var kind = Enum.Parse<RunKind>(kindName);
        Assert.Equal(gear, RunsGearStep(kind, gearOn));
        Assert.Equal(bibo, RunsOldBiboStep(kind, biboOn));
    }

    [Fact] // [AC-old-bibo-skin-7]
    public void Counters_and_reconcile_follow_their_steps()
    {
        var run = RunBody();
        Assert.Contains("if (gearStep) Io?.Count(IoCounters.GearVariantsRuns);", run);
        Assert.Contains("if (biboStep) Io?.Count(IoCounters.OldBiboSkinRuns);", run);
        Assert.Contains("if (stages == Stages.None) return null;", run);
    }

    [Fact] // [EDGE-old-bibo-skin-25]
    public void Gear_variants_off_runs_stage_only_no_reconcile_no_manifest_write()
    {
        var run = RunBody();
        int step = run.IndexOf("private StageRun? GearStep(", StringComparison.Ordinal);
        Assert.True(step > 0);
        // Every reconcile and manifest write is inside Gear variants' own step, which only its switch or button runs.
        Assert.Contains("if (gearStep && GearStep(kind, worn, decline, meta) is { } gear) runs.Add(gear);", run[..step]);
        Assert.DoesNotContain("VariantRepointWriter.", run[..step]);
        Assert.Contains("VariantRepointWriter.Reconcile(", run[step..]);
        Assert.Contains("VariantRepointWriter.Apply(", run[step..]);
    }

    [Fact] // [EDGE-old-bibo-skin-26]
    public void Old_bibo_off_leaves_gear_variants_unchanged()
    {
        var run = RunBody();
        // Without the stage, the reload set, the reload and what is published are Gear variants' own
        // (ShowAccessoriesWalkTests compares the reload with how it was).
        Assert.Contains("if (biboStep) runs.Add(OldBiboStep(kind, worn, decline));", run);
        Assert.Contains("foreach (var x in runs) x.Publish(brought);", run);
        Assert.False(RunsOldBiboStep(RunKind.Repoint, false));
        Assert.True(RunsGearStep(RunKind.Repoint, true));
    }

    [Fact] // [AC-old-bibo-skin-7] [EDGE-old-bibo-skin-13] [EDGE-old-bibo-skin-34]
    public void Switch_flipped_mid_run_stops_only_its_stage()
    {
        var run = RunBody();
        // Gear variants' writes check its own switch, never the stage's.
        Assert.Contains("if (stopped || (kind == RunKind.Repoint && !GearOn)) break;", run);
        Assert.Contains("() => !stopped && (kind != RunKind.Repoint || GearOn));", run);
        // The stage's writes check its own switch, never Gear variants'.
        Assert.Contains("() => !stopped && (kind != RunKind.Repoint || BiboOn),", Watcher);
        // The buttons are not stopped by the switch.
        Assert.True(RunsOldBiboStep(RunKind.OldBiboFixNow, false));
    }
}
