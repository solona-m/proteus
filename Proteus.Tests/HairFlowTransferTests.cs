using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Proteus.Services.HairFlow;
using Xunit;
using static Proteus.Tests.SyntheticHair;

namespace Proteus.Tests;

/// <summary>Combed directions carried to the mod's other files of the same hair.</summary>
public class HairFlowTransferTests
{
    private static readonly Vector3 Up = AsStored(Vector3.UnitY), Front = Vector3.UnitZ, Right = Vector3.UnitX;

    private static Card Lock(float x = 0f, int rows = 11) => Strip(new(x, 1.6f, 0), new(x, 1.4f, 0), Front, rows);

    private static (ModelParts Parts, HairFlowData Data, Dictionary<int, HairFlowMeshes.Answer> Answers) Read(byte[] mdl)
    {
        var parts = ModelPartReader.Read(mdl)!;
        return (parts, HairFlowData.Read(mdl, parts), HairFlowMeshes.Judge(mdl, parts.MeshSpans, MeshVolumeSolve.IsHairMaterial, false));
    }

    /// <summary>The top half of the lock combed to the side.</summary>
    private static (MeshVolumeSolve Solve, ModelParts Parts) Combed()
    {
        var (parts, data, answers) = Read(Build(new HairMesh([Lock()], _ => Up)));
        var solve = new MeshVolumeSolve(parts);
        solve.UseFlow(data, answers);
        for (int i = 0; i < 20; i++) solve.CombFlow(new(0f, 1.6f, 0f), 0.1f, Right, Front, 1f);
        solve.EndStroke();
        return (solve, parts);
    }

    private static MeshVolumeSolve Carry(byte[] target, out ModelParts parts)
    {
        var (source, sourceParts) = Combed();
        (parts, var data, var answers) = Read(target);
        var edit = BrushTransfer.Edit.From(source, sourceParts.Positions.Length / 3);
        return BrushTransfer.Transfer(edit, sourceParts, parts, (data, answers));
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-9")]
    public void Combed_directions_reach_a_denser_reordered_copy()
    {
        // Another lock first, so no index matches, and the same one in 37 rows.
        var solve = Carry(Build(new HairMesh([Lock(0.5f), Lock(rows: 37)], _ => Up)), out var parts);
        var at = HairFlowData.Vectors(parts.Positions);
        for (int v = 0; v < at.Length; v++)
        {
            bool near = at[v].X < 0.2f;
            if (near && at[v].Y > 1.56f) Assert.True(solve.FlowSetAt(v) && solve.FlowAt(v).X < -0.95f, $"{at[v]}: {solve.FlowAt(v)}");
            if (!near || at[v].Y < 1.49f) Assert.True(!solve.FlowSetAt(v) && solve.FlowAt(v) == Up, $"{at[v]}: {solve.FlowAt(v)}");
        }
        Assert.True(solve.Dirty);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-22")]
    public void Target_without_the_element_gains_it_and_keeps_uncombed_areas()
    {
        var target = Build(new HairMesh([Lock(0.5f)]), new HairMesh([Lock(rows: 21)]));
        var solve = Carry(target, out var parts);
        var written = MeshVolumeService.Inflate(target, solve);
        Assert.Equal((1, 0), (written.Flow!.Value.MeshesAdded, written.Flow.Value.MeshesRefused));
        var back = HairFlowData.Read(written.Model, ModelPartReader.Read(written.Model)!);
        Assert.Equal([1], back.MeshesWithElement);
        Assert.True(back.Stored[22].X < -0.95f);
        Assert.True(back.Stored[22 + 41].Y > 0.99f);   // the tip: its own seed
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-22")]
    public void Target_meshes_are_judged_on_their_own_file()
    {
        // The same lock, drawn there with something else than hair.
        var solve = Carry(Build(new HairMesh([Lock()], _ => Up, "/mt_c0201h0001_acc_b.mtrl")), out _);
        Assert.False(solve.FlowEdited);
        Assert.False(solve.Dirty);
    }

    [Fact]
    public void Without_the_targets_own_directions_nothing_is_carried()
    {
        var (source, sourceParts) = Combed();
        var solve = BrushTransfer.Transfer(source, sourceParts, Read(Build(new HairMesh([Lock()], _ => Up))).Parts);
        Assert.False(solve.FlowEdited);
    }
}
