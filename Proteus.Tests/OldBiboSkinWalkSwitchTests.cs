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
        => Assert.Equal(walks, SwitchRose(wasGear, wasBibo, gear, bibo));

    [Fact] // [EDGE-old-bibo-skin-26]
    public void Rising_switch_requests_a_walk_and_reconcile_only_roots_wait_for_the_refresh()
    {
        Assert.Contains("if (SwitchRose(wasGear, wasBibo, gear, bibo)) Request(ShaderUpgradePlan.Signal.Enabled);", Watcher);
        Assert.Contains("counts != null && (counts.ContainsKey(root) || biboCounts?.ContainsKey(root) != true)", Watcher);
    }

    private static string RunBody()
    {
        var start = Watcher.IndexOf("private void Run(RunKind kind, bool decline)", StringComparison.Ordinal);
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
        Assert.Contains("if (!gearStep && !biboStep) return;", run);
    }

    [Fact] // [EDGE-old-bibo-skin-25]
    public void Gear_variants_off_runs_stage_only_no_reconcile_no_manifest_write()
    {
        var run = RunBody();
        int branch = run.IndexOf("|| !gearStep)", StringComparison.Ordinal);
        int stageOnly = run.IndexOf("RunOldBibo(kind, worn, decline);", StringComparison.Ordinal);
        int reconcile = run.IndexOf("VariantRepointWriter.Reconcile(", StringComparison.Ordinal);
        int apply = run.IndexOf("VariantRepointWriter.Apply(", StringComparison.Ordinal);
        Assert.True(branch > 0 && stageOnly > branch, "a walk without the Gear variants step goes to the stage alone");
        Assert.True(reconcile > stageOnly && apply > stageOnly, "before any reconcile or manifest write");
        Assert.Contains("return;", run[stageOnly..reconcile]);
    }

    [Fact] // [EDGE-old-bibo-skin-26]
    public void Old_bibo_off_leaves_gear_variants_unchanged()
    {
        var run = RunBody();
        Assert.Contains("if (biboStep && kind == RunKind.Repoint) bibo = OldBiboStageRun(kind, worn);", run);
        // Without the stage, the reload set and the reload are Gear variants' own.
        Assert.Contains("bibo?.Changed.Keys ?? Enumerable.Empty<string>()", run);
        Assert.Contains("if (bibo != null) PublishOldBibo(", run);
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
