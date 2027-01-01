using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Proteus.Services.HairFlow;
using Xunit;
using static Proteus.Services.HairFlow.HairFlowMeshes;
using static Proteus.Tests.SyntheticHair;

namespace Proteus.Tests;

/// <summary>Which meshes can be combed, and the reason for the others.</summary>
public class HairFlowMeshesTests
{
    private const string Skin = "/mt_c0201b0001_bibo.mtrl", Other = "/mt_c0201h0001_acc_b.mtrl";

    private static Card Lock(float x = 0f, int rows = 6) => Strip(new(x, 1.6f, 0), new(x, 1.4f, 0), Vector3.UnitZ, rows);

    private static Answer[] Judge(byte[] mdl, bool wind = false)
    {
        var answers = HairFlowMeshes.Judge(mdl, ModelPartReader.Read(mdl)!.MeshSpans, MeshVolumeSolve.IsHairMaterial, wind);
        return answers.OrderBy(a => a.Key).Select(a => a.Value).ToArray();
    }

    /// <summary>Unread bytes at the end of LOD0's vertices, leaving <paramref name="room"/> before the limit.</summary>
    internal static byte[] FillBuffer(byte[] mdl, int room)
    {
        int size = BitConverter.ToInt32(mdl, 40);
        var src = SecondSkinWriter.Parse(mdl);
        int pad = HairFlowWriter.MaxVertexBuffer - room - size;
        mdl = ModelAttributeWriter.Splice(mdl, [(src.Vb + size, new byte[pad])]);
        ModelAttributeWriter.ShiftOffsets(mdl, src.LodStart, pad, src.Vb);
        BitConverter.TryWriteBytes(mdl.AsSpan(40), size + pad);
        BitConverter.TryWriteBytes(mdl.AsSpan(src.LodStart + 44), size + pad);
        return mdl;
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-8")]
    public void Each_mesh_gets_one_answer_with_its_reason()
    {
        var mdl = Build(new HairMesh([Lock()]), new HairMesh([Lock(0.1f)], Material: Other),
                        new HairMesh([Lock(0.2f)], Material: Skin), new HairMesh([Lock(0.3f)], _ => Vector3.UnitY));
        Assert.Equal([Answer.Combable, Answer.NotHair, Answer.Skin, Answer.Combable], Judge(mdl));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-11")]
    public void Mesh_without_room_is_not_combable()
    {
        // 12 vertices of 4 bytes each: one mesh fits, two do not. A mesh that stores directions needs no room.
        var mdl = FillBuffer(Build(new HairMesh([Lock()]), new HairMesh([Lock(0.1f)]), new HairMesh([Lock(0.2f)], _ => Vector3.UnitY)), 60);
        Assert.Equal([Answer.Combable, Answer.NoRoom, Answer.Combable], Judge(mdl));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-12")]
    public void Unwritable_type_is_not_combable()
    {
        var mdl = Build(new HairMesh([Lock()], _ => Vector3.UnitY));
        int element = Enumerable.Range(0, 17).Select(e => 0x44 + e * 8).First(at => mdl[at + 3] == SecondSkinWriter.UseTangent2);
        mdl[element + 2] = 5;
        Assert.Equal([Answer.UnwritableType], Judge(mdl));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-27")]
    public void Shared_buffer_limit_is_given_out_in_file_order()
    {
        // The big first mesh does not fit; the small ones after it still do, and what gets combed changes nothing.
        var mdl = FillBuffer(Build(new HairMesh([Lock(rows: 50)]), new HairMesh([Lock(0.1f)]), new HairMesh([Lock(0.2f)])), 100);
        Assert.Equal([Answer.NoRoom, Answer.Combable, Answer.Combable], Judge(mdl));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Plan", "EDGE-hair-flow-brush-27")]
    public void Wind_growth_counts_every_mesh_it_will_touch(bool firstColourMissing)
    {
        var mdl = Build(new HairMesh([Lock()]), new HairMesh([Lock(0.1f)], Material: Other));
        if (firstColourMissing)
        {
            // Called usage 7.3 instead, the second mesh's first colour is no longer one: wind then adds both.
            int colour = Enumerable.Range(0, 17).Select(e => 0x44 + 136 + e * 8).First(at => mdl[at + 3] == SecondSkinWriter.UseColor);
            mdl[colour + 4] = 3;
        }
        int before = BitConverter.ToInt32(mdl, 40);
        int wind = BitConverter.ToInt32(VertexColorWriter.EnsureSecondColor(mdl, out _), 40) - before;
        Assert.Equal(12 * 4 + 12 * (firstColourMissing ? 8 : 4), wind);

        Assert.Equal(Answer.Combable, Judge(FillBuffer(mdl, wind + 48), wind: true)[0]);
        Assert.Equal(Answer.NoRoom, Judge(FillBuffer(mdl, wind + 47), wind: true)[0]);
        Assert.Equal(Answer.Combable, Judge(FillBuffer(mdl, wind + 47))[0]);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-20")]
    public void Options_game_fallback_and_hostile_redirects()
    {
        const string model = "chara/human/c0201/obj/hair/h0001/model/c0201h0001_hir.mdl";
        string At(string name) => HairMaterialPath.GamePath(201, 1, name)!;
        var hair = SyntheticMatcapMod.Gear("chara/x/n.tex", 0.5f, "hair.shpk");
        var gear = SyntheticMatcapMod.Gear("chara/x/n.tex", 0.5f, "character.shpk");

        var outer = Path.Combine(Path.GetTempPath(), "proteus-flow-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(outer, "mod");
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "meta.json"), """{"FileVersion":3,"Name":"Flow"}""");
            void Options(string file, params (string, Dictionary<string, string>)[] options)
                => File.WriteAllText(Path.Combine(root, file), System.Text.Json.JsonSerializer.Serialize(new
                {
                    Name = file, Type = "Single", Options = options.Select(x => new { Name = x.Item1, Files = x.Item2 }),
                }));
            File.WriteAllText(Path.Combine(root, "default_mod.json"), System.Text.Json.JsonSerializer.Serialize(new
            {
                Files = new Dictionary<string, string>
                {
                    [At("/mt_c0201h0001_hir_a.mtrl")] = "gear.mtrl",
                    [At("/mt_c0201h0001_hir_b.mtrl")] = "hair.mtrl",
                    [At("/mt_c0201h0001_hir_c.mtrl")] = "..\\outside.mtrl",
                },
            }));
            Options("group_001_cut.json", ("Long", new() { [model] = "long.mdl", [At("/mt_c0201h0001_hir_a.mtrl")] = "hair.mtrl" }),
                                          ("Short", new() { [model] = "short.mdl", [At("/mt_c0201h0001_hir_b.mtrl")] = "gear.mtrl" }));
            File.WriteAllBytes(Path.Combine(root, "hair.mtrl"), hair);
            File.WriteAllBytes(Path.Combine(root, "gear.mtrl"), gear);
            File.WriteAllBytes(Path.Combine(outer, "outside.mtrl"), hair);

            byte[]? Game(string path) => path == At("/mt_c0201h0001_hir_c.mtrl") || path == At("/mt_c0201h0001_hir_d.mtrl") ? gear : null;
            var of = HairShader(root, "long.mdl", model, Game, null);
            Assert.True(of("/mt_c0201h0001_hir_a.mtrl"));    // the model's own option, over the default data
            Assert.True(of("/mt_c0201h0001_hir_b.mtrl"));    // the default data, over another option
            Assert.False(of("/mt_c0201h0001_hir_c.mtrl"));   // never the file outside the mod: the game's
            Assert.False(of("/mt_c0201h0001_hir_d.mtrl"));   // the game's
            Assert.True(of("/mt_c0201h0001_hir_e.mtrl"));    // nowhere: by its name
            Assert.False(of("/mt_c0201h0001_acc_b.mtrl"));
        }
        finally { Directory.Delete(outer, true); }
    }
}
