using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Proteus.Services.HairFlow;
using Xunit;
using static Proteus.Tests.SyntheticHair;

namespace Proteus.Tests;

/// <summary>Combing through the brush's solve: reach, locks, mirror, undo, and what a save then writes.</summary>
public class HairFlowSolveTests
{
    private const string Skin = "/mt_c0201b0001_bibo.mtrl", Other = "/mt_c0201h0001_acc_b.mtrl";
    private static readonly Vector3 Up = AsStored(Vector3.UnitY), Front = Vector3.UnitZ, Right = AsStored(Vector3.UnitX);

    private static Card Lock(float x = 0f, int rows = 11) => Strip(new(x, 1.6f, 0), new(x, 1.4f, 0), Front, rows);
    private static Vector3 Middle(float x = 0f) => new(x, 1.5f, 0);

    private static (MeshVolumeSolve Solve, ModelParts Parts, HairFlowData Data) Open(byte[] mdl)
    {
        var parts = ModelPartReader.Read(mdl)!;
        var solve = new MeshVolumeSolve(parts);
        var data = HairFlowData.Read(mdl, parts);
        solve.UseFlow(data, HairFlowMeshes.Judge(mdl, parts.MeshSpans, MeshVolumeSolve.IsHairMaterial, false));
        return (solve, parts, data);
    }

    private static Vector3[] All(MeshVolumeSolve s, ModelParts p) => Enumerable.Range(0, p.Positions.Length / 3).Select(s.FlowAt).ToArray();
    private static bool[] Set(MeshVolumeSolve s, ModelParts p) => Enumerable.Range(0, p.Positions.Length / 3).Select(s.FlowSetAt).ToArray();
    private static Vector3 At(ModelParts p, int v) => HairFlowData.Vectors(p.Positions)[v];
    private static void Near(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-2f, $"{actual}, not {expected}");

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-1")]
    public void Comb_turns_strands_along_the_drag_with_falloff()
    {
        var (solve, parts, _) = Open(Build(new HairMesh([Lock()], _ => Up)));
        Assert.True(solve.CombFlow(Middle(), 0.06f, Right, Front, 1f) > 0);
        float last = -1f;
        for (int row = 5; row < 11; row++)
        {
            float turned = MathF.Acos(Math.Clamp(Vector3.Dot(solve.FlowAt(row * 2), Up), -1f, 1f));
            if (row == 5) { Assert.True(turned > 1.5f); Assert.True(solve.FlowAt(10).X < -0.99f); }   // against the drag: tip to root
            else Assert.True(turned < last || turned == 0f);
            last = turned;
        }
        Assert.Equal(Up, solve.FlowAt(20));   // past the rim
        Assert.False(solve.FlowSetAt(20));
        Assert.True(solve.Dirty);
        Assert.Equal(Set(solve, parts).Count(s => s), solve.FlowSetCount);
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-3")]
    public void Set_from_uvs_covers_every_unlocked_hair_part()
    {
        var (solve, parts, _) = Open(Build(new HairMesh([Lock()], _ => Right), new HairMesh([Lock(0.1f)]), new HairMesh([Lock(0.2f)])));
        solve.SetLocked(parts.Parts.Where(p => p.Mesh == 2).SelectMany(p => p.Triangles));
        Assert.Equal(44, solve.FlowFromUv());
        for (int v = 0; v < 44; v++) Near(Up, solve.FlowAt(v) * MathF.Sign(solve.FlowAt(v).Y));
        Assert.All(Enumerable.Range(44, 22), v => Assert.False(solve.FlowSetAt(v)));
        solve.Undo();
        Assert.False(solve.FlowEdited);
        Assert.Equal(Right, solve.FlowAt(0));
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-3")]
    public void Set_from_uvs_keeps_the_sign_a_piece_already_stores()
    {
        var down = Vector3.Normalize(new Vector3(0.5f, -0.9f, 0f));
        var (solve, _, _) = Open(Build(new HairMesh([Lock()], _ => down)));
        solve.FlowFromUv();
        for (int v = 0; v < 22; v++) Near(-Up, solve.FlowAt(v));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-17")]
    public void Set_from_uvs_counts_as_an_edit_on_a_mesh_without_directions()
    {
        var mdl = Build(new HairMesh([Lock()]));
        var (solve, _, _) = Open(mdl);
        solve.FlowFromUv();
        Assert.True(solve.Dirty);
        Assert.True(solve.CanUndo);
        Assert.Equal(1, MeshVolumeService.Inflate(mdl, solve).Flow!.Value.MeshesAdded);
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-7")]
    public void Undo_reset_and_mirror_work_for_combing()
    {
        var mdl = Build(new HairMesh([Lock(-0.1f), Lock(0.1f)], _ => Up));
        var (solve, parts, _) = Open(mdl);
        var start = All(solve, parts);

        solve.CombFlow(Middle(0.1f), 0.05f, Right, Front, 0.5f, mirror: true);
        solve.CombFlow(Middle(0.1f), 0.05f, Right, Front, 0.5f, mirror: true);
        Assert.True(solve.EndStroke());
        var first = All(solve, parts);
        Assert.NotEqual(Up, solve.FlowAt(10));
        solve.CombFlow(Middle(0.1f), 0.05f, -Right, Front, 1f);
        Assert.True(solve.EndStroke());

        solve.Undo();
        Assert.Equal(first, All(solve, parts));
        solve.Undo();
        Assert.Equal(start, All(solve, parts));
        Assert.False(solve.Dirty);
        Assert.Equal(0, solve.FlowSetCount);

        solve.CombFlow(Middle(0.1f), 0.05f, Right, Front, 1f);
        solve.EndStroke();
        solve.Reset();
        Assert.Equal(start, All(solve, parts));
        Assert.False(solve.Dirty);
        Assert.False(solve.FlowEdited);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-18")]
    public void Mirror_reflects_direction_and_paints_the_midline_once()
    {
        var drag = Vector3.Normalize(new Vector3(1f, -0.5f, 0f));
        var (solve, _, _) = Open(Build(new HairMesh([Lock(-0.1f), Lock(0.1f)], _ => Up)));
        solve.CombFlow(Middle(0.1f), 0.05f, drag, new(0.2f, 0f, 1f), 1f, mirror: true);
        var painted = solve.FlowAt(33);   // the near lock's point whose mirror image is the far lock's 10
        Assert.True(painted.X < -0.85f && painted.Y > 0.4f, $"{painted}");
        Near(painted * new Vector3(-1f, 1f, 1f), solve.FlowAt(10));

        (solve, _, _) = Open(Build(new HairMesh([Lock()], _ => Up)));
        var (plain, _, _) = Open(Build(new HairMesh([Lock()], _ => Up)));
        solve.CombFlow(Middle(), 0.05f, drag, Front, 0.5f, mirror: true);
        plain.CombFlow(Middle(), 0.05f, drag, Front, 0.5f);
        Assert.Equal(plain.FlowAt(10), solve.FlowAt(10));
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-8")]
    public void Every_action_obeys_the_mesh_answer()
    {
        var (solve, parts, _) = Open(Build(new HairMesh([Lock()], _ => Up), new HairMesh([Lock(0.005f)], _ => Up, Other)));
        foreach (var act in new Action[]
                 {
                     () => solve.CombFlow(Middle(), 0.3f, Right, Front, 1f), () => solve.SmoothFlow(Middle(), 0.3f, 1f), () => solve.FlowFromUv(),
                 })
        {
            act();
            Assert.All(Enumerable.Range(22, 22), v => Assert.True(!solve.FlowSetAt(v) && !solve.FlowCombable(v) && solve.FlowAt(v) == Up));
        }
        Assert.True(solve.FlowSetAt(0));
        Assert.True(solve.FlowCombable(0));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-19")]
    public void Locked_skin_and_other_shader_vertices_are_untouched()
    {
        var (solve, parts, _) = Open(Build(new HairMesh([Lock()], _ => Up), new HairMesh([Lock(0.02f)], _ => Up),
                                           new HairMesh([Lock(0.04f)], _ => Up, Skin), new HairMesh([Lock(0.06f)], _ => Up, Other)));
        solve.SetLocked(parts.Parts.Where(p => p.Mesh == 1).SelectMany(p => p.Triangles));
        solve.CombFlow(Middle(), 0.3f, Right, Front, 1f);
        solve.SmoothFlow(Middle(), 0.3f, 1f);
        solve.EndStroke();
        Assert.True(solve.FlowSetAt(0));
        for (int v = 22; v < 88; v++) Assert.True(solve.FlowAt(v) == Up && !solve.FlowSetAt(v), $"vertex {v}");
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-3")]
    public void Zero_vectors_are_replaced_when_combed_and_kept_otherwise()
    {
        var mdl = Build(new HairMesh([Lock()], k => k is 10 or 20 ? Vector3.Zero : Up));
        var (solve, _, _) = Open(mdl);
        Assert.Equal(Vector3.Zero, solve.FlowAt(20));
        solve.CombFlow(Middle(), 0.05f, Right, Front, 0.5f);
        solve.EndStroke();
        Near(-Right, solve.FlowAt(10));   // nothing to turn from, so the whole way
        Assert.Equal(Vector3.Zero, solve.FlowAt(20));

        var after = MeshVolumeService.Inflate(mdl, solve).Model;
        var src = SecondSkinWriter.Parse(mdl);
        int at = src.Vb + BitConverter.ToInt32(mdl, src.MeshStart + 24) + 20 * mdl[src.MeshStart + 33] + 12;
        Assert.Equal(mdl[at..(at + 4)], after[at..(at + 4)]);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-5")]
    public void Both_faces_of_a_card_agree()
    {
        var back = Lock() with { Normal = -Front };
        var (solve, _, _) = Open(Build(new HairMesh([Lock(), back], _ => Up)));
        solve.CombFlow(Middle(), 0.05f, Vector3.Normalize(new Vector3(1f, -1f, 0f)), Vector3.Normalize(new Vector3(0.3f, 0f, 1f)), 0.6f);
        for (int v = 0; v < 22; v++) Near(solve.FlowAt(v), solve.FlowAt(v + 22));
        Assert.NotEqual(Up, solve.FlowAt(10));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-6")]
    public void Empty_stroke_leaves_no_undo()
    {
        var (solve, _, _) = Open(Build(new HairMesh([Lock()], _ => Up)));
        Assert.Equal(0, solve.CombFlow(new(3f, 3f, 3f), 0.05f, Right, Front, 1f));
        Assert.Equal(0, solve.CombFlow(Middle(), 0.05f, default, Front, 1f));
        solve.EndStroke();
        Assert.False(solve.CanUndo);
        Assert.False(solve.Dirty);

        // Nor does one before the directions are read.
        var mdl = Build(new HairMesh([Lock()], _ => Up));
        var unread = new MeshVolumeSolve(ModelPartReader.Read(mdl)!);
        Assert.Equal(0, unread.CombFlow(Middle(), 0.05f, Right, Front, 1f) + unread.FlowFromUv());
        Assert.False(unread.Dirty);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-21")]
    public void Interrupted_stroke_ends_as_flow()
    {
        // Ended by something that knows nothing of the brush: no geometry smoothing, and the undo is kept.
        var (solve, parts, _) = Open(Build(new HairMesh([Lock()], _ => Up)));
        solve.CombFlow(Middle(), 0.05f, Right, Front, 1f);
        Assert.True(solve.StrokeOpen);
        var combed = All(solve, parts);
        Assert.True(solve.EndStroke());
        Assert.Equal(combed, All(solve, parts));
        Assert.Equal(0f, solve.Worst);
        Assert.True(solve.CanUndo);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-25")]
    public void Undo_restores_directions_and_dirty_state_after_mixed_strokes()
    {
        var (solve, parts, _) = Open(Build(new HairMesh([Lock()], _ => Up)));
        solve.CombFlow(Middle(), 0.05f, Right, Front, 1f); solve.EndStroke();
        var combed = All(solve, parts);
        solve.PaintWind(Middle(), 0.05f, 1f, 1f); solve.EndStroke(wind: true);
        solve.Paint(Middle(), 0.05f, 0.002f, Front); solve.EndStroke();
        int version = solve.FlowVersion;
        solve.Undo();
        solve.Undo();
        Assert.Equal(combed, All(solve, parts));
        Assert.Equal(version, solve.FlowVersion);
        Assert.True(solve.Dirty);
        solve.Undo();
        Assert.All(All(solve, parts), d => Assert.Equal(Up, d));
        Assert.NotEqual(version, solve.FlowVersion);
        Assert.False(solve.Dirty);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-26")]
    public void Comb_and_smooth_in_one_stroke_undo_together()
    {
        var (solve, parts, _) = Open(Build(new HairMesh([Lock()], _ => Up)));
        solve.CombFlow(Middle(), 0.05f, Right, Front, 1f);
        solve.SmoothFlow(new(0f, 1.47f, 0f), 0.08f, 0.5f);
        solve.CombFlow(Middle(), 0.05f, -Right, Front, 0.3f);
        solve.EndStroke();
        solve.Undo();
        Assert.All(All(solve, parts), d => Assert.Equal(Up, d));
        Assert.False(solve.CanUndo);
        Assert.Equal(0, solve.FlowSetCount);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-31")]
    public void Combing_after_rotate_or_inflate_uses_the_edited_surface()
    {
        var (solve, parts, _) = Open(Build(new HairMesh([Lock()], _ => Up)));
        solve.BeginMove(parts.Parts.First(p => p.Island < 0).Triangles, false, 0f);
        solve.TransformTo(Matrix4x4.CreateTranslation(-Middle()) * Matrix4x4.CreateRotationX(0.8f) * Matrix4x4.CreateTranslation(Middle()));
        solve.EndMove();
        var n = solve.NormalAt(10);
        var normal = new Vector3(n.X, n.Y, n.Z);
        Assert.True(MathF.Abs(Vector3.Dot(normal, Up)) > 0.5f, $"the lock did not turn: {normal}");

        solve.CombFlow(Middle(), 0.05f, Vector3.Normalize(new Vector3(1f, -1f, 0f)), Front, 0.5f);
        Assert.True(MathF.Abs(Vector3.Dot(solve.FlowAt(10), normal)) < 1e-3f);
        solve.EndStroke();
        solve.FlowFromUv();
        Assert.True(MathF.Abs(Vector3.Dot(solve.FlowAt(10), normal)) < 1e-3f);
    }

    [Fact]
    public void Judging_again_keeps_what_was_combed_and_its_undo()
    {
        var mdl = Build(new HairMesh([Lock()], _ => Up), new HairMesh([Lock(0.1f)], _ => Up));
        var (solve, parts, data) = Open(mdl);
        solve.CombFlow(Middle(), 0.05f, Right, Front, 1f); solve.EndStroke();
        var combed = All(solve, parts);
        solve.UseFlow(data, new Dictionary<int, HairFlowMeshes.Answer> { [0] = HairFlowMeshes.Answer.NoRoom, [1] = HairFlowMeshes.Answer.Combable });
        Assert.Equal(combed, All(solve, parts));
        Assert.Equal(0, solve.CombFlow(Middle(), 0.05f, -Right, Front, 1f));
        var written = MeshVolumeService.Inflate(mdl, solve);
        Assert.Equal(1, written.Flow!.Value.MeshesRefused);
        Assert.Equal(mdl, written.Model);
        solve.Undo();
        Assert.Equal(Up, solve.FlowAt(10));
    }

    // ── saving ──────────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-15")]
    public void Geometry_wind_and_flow_save_together_without_stacking()
    {
        var mdl = Build(new HairMesh([Lock()]), new HairMesh([Lock(0.3f)]));
        var (solve, parts, _) = Open(mdl);
        solve.Paint(Middle(), 0.05f, 0.002f, Front); solve.EndStroke();
        solve.PaintWind(Middle(), 0.05f, 1f, 1f); solve.EndStroke(wind: true);
        solve.CombFlow(Middle(), 0.05f, Right, Front, 1f); solve.EndStroke();

        var once = MeshVolumeService.Inflate(mdl, solve).Model;
        Assert.Equal(once, MeshVolumeService.Inflate(mdl, solve).Model);
        var back = ModelPartReader.Read(once)!;
        var flow = HairFlowData.Read(once, back);
        Assert.Equal([0], flow.MeshesWithElement);
        Assert.Equal(solve.WindAt(10), back.Wind[10], 0.005f);
        for (int v = 0; v < 22; v++)
        {
            Assert.True(Vector3.Distance(flow.Stored[v], solve.FlowAt(v)) < 0.01f);
            var d = solve.DeltaAt(v);
            Assert.True(Vector3.Distance(At(parts, v) + new Vector3(d.X, d.Y, d.Z), At(back, v)) < 1e-4f);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-27")]
    public void Wind_in_the_same_edit_takes_the_room_first_and_the_save_says_so()
    {
        // Two meshes of 22 vertices: room for both directions (176 bytes), or for wind (176) and one.
        var mdl = HairFlowMeshesTests.FillBuffer(Build(new HairMesh([Lock()]), new HairMesh([Lock(0.3f)])), 176 + 100);
        var (solve, _, _) = Open(mdl);
        solve.CombFlow(Middle(), 0.05f, Right, Front, 1f); solve.EndStroke();
        solve.CombFlow(Middle(0.3f), 0.05f, Right, Front, 1f); solve.EndStroke();
        var both = MeshVolumeService.Inflate(mdl, solve);
        Assert.Equal((2, 0), (both.Flow!.Value.MeshesAdded, both.Flow.Value.MeshesRefused));

        solve.PaintWind(Middle(), 0.05f, 1f, 1f); solve.EndStroke(wind: true);
        var written = MeshVolumeService.Inflate(mdl, solve);
        Assert.Equal((1, 1), (written.Flow!.Value.MeshesAdded, written.Flow.Value.MeshesRefused));
        Assert.Equal(2, written.WindChannel!.Value.MeshesAdded);
        Assert.Equal([0], HairFlowData.Read(written.Model, ModelPartReader.Read(written.Model)!).MeshesWithElement);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [Trait("Plan", "EDGE-hair-flow-brush-27")]
    public void Writer_never_refuses_what_was_judged_combable(int which)
    {
        var mdl = HairFlowMeshesTests.FillBuffer(Build(new HairMesh([Lock(rows: 50)]), new HairMesh([Lock(0.3f)]), new HairMesh([Lock(0.6f)])), 200);
        var (solve, _, _) = Open(mdl);
        solve.CombFlow(Middle(), 0.05f, Right, Front, 1f);   // no room for this one
        if ((which & 1) != 0) solve.CombFlow(Middle(0.3f), 0.05f, Right, Front, 1f);
        if ((which & 2) != 0) solve.CombFlow(Middle(0.6f), 0.05f, Right, Front, 1f);
        solve.EndStroke();
        var report = MeshVolumeService.Inflate(mdl, solve).Flow!.Value;
        Assert.Equal((which == 3 ? 2 : 1, 0), (report.MeshesAdded, report.MeshesRefused));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-16")]
    public void Undoing_everything_saves_the_original_bytes()
    {
        var mdl = Build(new HairMesh([Lock()]));
        var (solve, _, _) = Open(mdl);
        solve.CombFlow(Middle(), 0.05f, Right, Front, 1f); solve.EndStroke();
        Assert.NotEqual(mdl, MeshVolumeService.Inflate(mdl, solve).Model);
        solve.Undo();
        Assert.Equal(mdl, MeshVolumeService.Inflate(mdl, solve).Model);
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-7")]
    public void Undo_saved_changes_restores_the_authors_file()
    {
        var root = Path.Combine(Path.GetTempPath(), "proteus-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var mdl = Build(new HairMesh([Lock()]));
            var file = Path.Combine(root, "hair.mdl");
            File.WriteAllBytes(file, mdl);
            var (solve, _, _) = Open(mdl);
            solve.CombFlow(Middle(), 0.05f, Right, Front, 1f); solve.EndStroke();
            Assert.True(MeshVolumeService.Apply(root, "hair.mdl", mdl, solve).Ok);
            Assert.Single(HairFlowData.Read(File.ReadAllBytes(file), ModelPartReader.Read(File.ReadAllBytes(file))!).MeshesWithElement);
            Assert.True(MeshVolumeService.Revert(root).Ok);
            Assert.Equal(mdl, File.ReadAllBytes(file));
        }
        finally { Directory.Delete(root, true); }
    }
}
