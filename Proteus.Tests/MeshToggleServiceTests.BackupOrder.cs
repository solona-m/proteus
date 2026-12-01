using System;
using System.IO;
using System.Numerics;
using System.Threading;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// #146 through the real writers: the brush's save and the part switches' write stamp the file, and the issue's own
/// repro (brush, switches, brush, Undo switches) is refused with no hand-made stamps.
/// </summary>
public partial class MeshToggleServiceTests
{
    private static string StampOf(Mod mod, string subdir) => Path.Combine(mod.Root, "Proteus",
        ModelBackupOrder.EditTimesSubdir, subdir, ModelRel.Replace('/', Path.DirectorySeparatorChar) + ".edit");

    /// <summary>A brush solve with a painted dab, on the tetra model the brush tests use.</summary>
    private static (byte[] Mdl, MeshVolumeSolve Solve) Painted(float amount = 0.002f)
    {
        var (mdl, solve, model) = MeshVolumeServiceTests.Setup();
        var centre = new Vector3(model.Positions[0], model.Positions[1], model.Positions[2]);
        Assert.True(solve.Paint(centre, 10f, amount) > 0);
        solve.EndStroke();
        return (mdl, solve);
    }

    private static MeshToggleService.Plan Toggle(ModelParts parts, string name = "Bow") => new(name, [parts.Parts[0]]);

    [Fact]
    [Trait("Plan", "AC-146-backup-order-1")]
    [Trait("Plan", "AC-146-backup-order-2")]
    public void Undo_after_real_brush_switch_brush_is_refused_and_keeps_the_later_brush()
    {
        var (mdl, solve) = Painted();
        using var mod = new Mod(mdl);
        Assert.True(MeshVolumeService.Apply(mod.Root, ModelRel, mod.Model(), solve).Ok);
        Thread.Sleep(20);
        var parts = ModelPartReader.Read(mod.Model())!;
        Assert.True(Write(mod, parts, Toggle(parts)).Ok);
        Thread.Sleep(20);
        Assert.True(MeshVolumeService.Apply(mod.Root, ModelRel, mod.Model(), solve).Ok);   // the brush saves again
        var after = mod.Model();

        var toggles = MeshToggleService.Revert(mod.Root);
        var brush = MeshVolumeService.Revert(mod.Root);

        Assert.False(toggles.Ok);
        Assert.False(brush.Ok);
        Assert.Contains("in turns", toggles.Message);
        Assert.Equal(after, mod.Model());
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-4")]
    public void Write_stamps_each_changed_model()
    {
        using var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        var parts = ModelPartReader.Read(mod.Model())!;
        Assert.True(Write(mod, parts, new MeshToggleService.Plan("Bow", [parts.Parts[1]])).Ok);

        var stamp = StampOf(mod, MeshToggleService.BackupSubdir);
        Assert.True(ModelBackupOrder.TryParse(File.ReadAllText(stamp), out var b, out var w));
        var backup = Path.Combine(mod.Root, "Proteus", MeshToggleService.BackupSubdir, ModelRel.Replace('/', Path.DirectorySeparatorChar));
        Assert.Equal(File.GetLastWriteTimeUtc(backup).Ticks, b);
        Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(mod.Root, ModelRel)).Ticks, w);
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-6")]
    public void Repeated_switch_writes_never_block_own_undo()
    {
        using var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        var parts = ModelPartReader.Read(mod.Model())!;
        Assert.True(Write(mod, parts, new MeshToggleService.Plan("Bow", [parts.Parts[1]])).Ok);
        Thread.Sleep(20);
        var again = ModelPartReader.Read(mod.Model())!;
        var second = Write(mod, again, new MeshToggleService.Plan("Lace", [again.Parts[0]]));
        Assert.True(second.Ok, second.Message);
        Assert.Null(ModelBackupOrder.LaterEdit(mod.Root, MeshToggleService.BackupSubdir, ModelRel));
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-4")]
    public void Brush_save_stamps_on_equal_length_and_on_a_length_change()
    {
        var (mdl, solve) = Painted();
        using var mod = new Mod(mdl);
        Assert.True(MeshVolumeService.Apply(mod.Root, ModelRel, mod.Model(), solve).Ok);   // equal length, other bytes
        var stamp = StampOf(mod, MeshVolumeService.BackupSubdir);
        Assert.True(File.Exists(stamp));

        // The file on disk has another length (an author's re-save): the save stamps without reading it.
        File.Delete(stamp);
        File.WriteAllBytes(Path.Combine(mod.Root, ModelRel), [.. mdl, 0]);
        Assert.True(MeshVolumeService.Apply(mod.Root, ModelRel, mdl, solve).Ok);
        Assert.True(File.Exists(stamp));
    }

    [Fact]
    [Trait("Plan", "AC-146-backup-order-6")]
    [Trait("Plan", "EDGE-146-backup-order-16")]
    public void Unchanged_brush_autosave_makes_no_stamp_and_repeated_saves_never_block_own_undo()
    {
        var (mdl, solve) = Painted();
        using var mod = new Mod(mdl);
        Assert.True(MeshVolumeService.Apply(mod.Root, ModelRel, mdl, solve).Ok);
        var stamp = StampOf(mod, MeshVolumeService.BackupSubdir);
        var text = File.ReadAllText(stamp);
        Thread.Sleep(20);
        Assert.True(MeshVolumeService.Apply(mod.Root, ModelRel, mdl, solve).Ok);   // same output: no edit
        Assert.Equal(text, File.ReadAllText(stamp));
        Assert.Null(ModelBackupOrder.LaterEdit(mod.Root, MeshVolumeService.BackupSubdir, ModelRel));
        Assert.True(MeshVolumeService.Revert(mod.Root).Ok);
    }
}
