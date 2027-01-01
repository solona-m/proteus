using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.ModelMaterialWriterTests;

namespace Proteus.Tests;

/// <summary>
/// Another model's meshes appended to a model (<see cref="ModelMeshAppendWriter"/>), on synthetic v6 and v5 hosts. What
/// it must hold: the added meshes draw exactly as they did, on their own material and bones, and the host draws exactly
/// as it did, under every shape key.
/// </summary>
public class ModelMeshAppendWriterTests
{
    private const string HostA = "/mt_c0801h0130_hir_a.mtrl", HostB = "/mt_c0801h0130_hir_b.mtrl";
    private const string EarMat = "/mt_c0801h0130_hir_a_ears0801.mtrl";

    private static (string, float)[] On(params (string, float)[] w) => w;

    /// <summary>Two hair meshes on the head and a hair bone, with a tag the ears share and one they don't.</summary>
    private static byte[] Host(uint version = SyntheticModel.V6, bool shapes = false)
    {
        SyntheticModel.Mesh[] meshes =
        [
            new(HostA, new SyntheticModel.Sub(0b01, TrianglesPerIsland: 3, Weights: On(("j_kao", 0.5f), ("j_kami_a", 0.5f))),
                       new SyntheticModel.Sub(0b10, TrianglesPerIsland: 2, OffsetY: 10f, Weights: On(("j_kao", 1f)))) { Spares = 2 },
            new(HostB, new SyntheticModel.Sub(0, TrianglesPerIsland: 2, OffsetX: 50f, Weights: On(("j_kami_a", 1f)))),
        ];
        return shapes
            ? SyntheticModel.Build(["atr_hair", "atr_kam"], meshes, version,
                [new SyntheticModel.Shape("shp_hib", 0, [(0, 15), (3, 16)]), new SyntheticModel.Shape("shp_hic", 1, [(1, 0)])])
            : SyntheticModel.Build(["atr_hair", "atr_kam"], meshes, version, (IReadOnlyList<string>?)null);
    }

    /// <summary>Ears on bones the host lacks, tagged with one attribute the host has (at another place) and one it lacks.</summary>
    private static byte[] Ears() => SyntheticModel.Build(["atr_mim", "atr_kam"],
        new SyntheticModel.Mesh(EarMat,
            new SyntheticModel.Sub(0b01, TrianglesPerIsland: 4, OffsetX: 100f, Weights: On(("j_mimi_l", 0.75f), ("j_kao", 0.25f))),
            new SyntheticModel.Sub(0b10, TrianglesPerIsland: 3, OffsetX: 120f, Weights: On(("j_mimi_r", 1f)))));

    /// <summary>Per mesh, every vertex's bones by name with the raw weight of each, in influence order.</summary>
    internal static List<string> Skinning(byte[] mdl, int fromMesh = 0, int? count = null)
    {
        var src = SecondSkinWriter.Parse(mdl);
        var list = new List<string>();
        for (int m = fromMesh; m < (count is { } n ? fromMesh + n : src.MeshCount); m++)
        {
            int mo = src.MeshStart + m * 36;
            var table = src.BoneTables[BitConverter.ToUInt16(mdl, mo + 14)];
            var w = src.Decls[m].First(e => e.Usage == SecondSkinWriter.UseBlendWeight);
            var b = src.Decls[m].First(e => e.Usage == SecondSkinWriter.UseBlendIndices);
            int At(SecondSkinWriter.VElem e, int v) => src.Vb + (int)BitConverter.ToUInt32(mdl, mo + 20 + e.Stream * 4)
                                                     + v * mdl[mo + 32 + e.Stream] + e.Offset;
            for (int v = 0; v < BitConverter.ToUInt16(mdl, mo); v++)
                list.Add($"{m - fromMesh}:{v} type {w.Type} " + string.Join(" ", Enumerable.Range(0, 4)
                    .Where(k => mdl[At(w, v) + k] != 0)
                    .Select(k => $"{src.BoneNames[table[mdl[At(b, v) + k]]]}={mdl[At(w, v) + k]}")));
        }
        return list;
    }

    /// <summary>Per submesh: its triangle count and the names of its attributes.</summary>
    internal static List<string> Tags(byte[] mdl)
    {
        var src = SecondSkinWriter.Parse(mdl);
        return Enumerable.Range(0, src.SubmeshCount).Select(i =>
        {
            int at = src.SubmeshStart + i * 16;
            uint mask = BitConverter.ToUInt32(mdl, at + 8);
            return $"{BitConverter.ToUInt32(mdl, at + 4)} [{string.Join(",", src.AttrNames.Where((_, b) => (mask & (1u << b)) != 0))}]";
        }).ToList();
    }

    private static int Mh(byte[] mdl) => SecondSkinWriter.Parse(mdl).Mh;

    private static void W16(byte[] b, int at, ushort v) => BitConverter.GetBytes(v).CopyTo(b, at);
    private static void W32(byte[] b, int at, uint v) => BitConverter.GetBytes(v).CopyTo(b, at);
    private static void WF(byte[] b, int at, float v) => BitConverter.GetBytes(v).CopyTo(b, at);

    [Fact]
    [Trait("Plan", "AC-miqote-ears-2")]
    public void Appended_mesh_keeps_its_data_and_the_host_is_unchanged()
    {
        var host = Host();
        var ears = Ears();
        // Culled by these: the larger of each is kept, whichever model has it.
        WF(host, Mh(host), 2f); WF(ears, Mh(ears), 3f);
        WF(host, Mh(host) + 28, 5f); WF(ears, Mh(ears) + 28, 4f);
        WF(host, Mh(host) + 32, 6f); WF(ears, Mh(ears) + 32, 7f);
        // A box of the ears' own per bone, and one at model level past the host's.
        var earSrc = SecondSkinWriter.Parse(ears);
        int mimi = Array.IndexOf(earSrc.BoneNames, "j_mimi_r");
        WF(ears, earSrc.BoneBBoxAt + mimi * 32, 42f);
        WF(ears, earSrc.ModelBBoxAt + 16, 9f);

        var joined = ModelMeshAppendWriter.Append(host, ears);
        var was = SecondSkinWriter.Parse(host);
        var now = SecondSkinWriter.Parse(joined);

        Assert.Equal(Drawn(host, allElements: true).Concat(Drawn(ears, allElements: true)).Order(StringComparer.Ordinal),
                     Drawn(joined, allElements: true));
        Assert.Equal(Skinning(host), Skinning(joined, 0, was.MeshCount));
        Assert.Equal(Skinning(ears), Skinning(joined, was.MeshCount));
        Assert.Equal([.. Tags(host), .. Tags(ears)], Tags(joined));
        Assert.Equal([HostA, HostB, EarMat], now.MatNames);
        Assert.Equal([.. was.BoneNames, "j_mimi_l", "j_mimi_r"], now.BoneNames);
        Assert.Equal(["atr_hair", "atr_kam", "atr_mim"], now.AttrNames);
        Assert.Equal(3f, now.Radius); Assert.Equal(5f, now.ModelClip); Assert.Equal(7f, now.ShadowClip);
        Assert.Equal(42f, BitConverter.ToSingle(now.BoneBBoxes, Array.IndexOf(now.BoneNames, "j_mimi_r") * 32));
        Assert.Equal(9f, BitConverter.ToSingle(now.ModelBBoxes, 16));

        // The host's own data, byte for byte where it was.
        int vSize = (int)BitConverter.ToUInt32(host, 40), iSize = (int)BitConverter.ToUInt32(host, 52);
        Assert.Equal(host.AsSpan(was.Vb, vSize).ToArray(), joined.AsSpan(now.Vb, vSize).ToArray());
        Assert.Equal(host.AsSpan(was.Ib, iSize).ToArray(), joined.AsSpan(now.Ib, iSize).ToArray());
        Assert.Equal(host.AsSpan(was.MeshStart, was.MeshCount * 36).ToArray(), joined.AsSpan(now.MeshStart, was.MeshCount * 36).ToArray());

        // Aligned as the game's are.
        int mo = now.MeshStart + was.MeshCount * 36;
        Assert.Equal(0, now.Vb % 16);
        Assert.Equal(0u, BitConverter.ToUInt32(joined, mo + 16) % 8);
        for (int j = 0; j < 2; j++) Assert.Equal(0u, BitConverter.ToUInt32(joined, mo + 20 + j * 4) % 16);
        // Every submesh's window holds bones its own model named there.
        Assert.All(now.SubmeshBoneMap, b => Assert.True(b < now.BoneCount));
    }

    /// <summary>A reader that walks the string block as a list gets every name where the format puts it.</summary>
    [Fact]
    [Trait("Plan", "AC-miqote-ears-2")]
    public void The_string_block_lists_names_in_the_formats_order()
    {
        var joined = ModelMeshAppendWriter.Append(Host(shapes: true), Ears());
        var src = SecondSkinWriter.Parse(joined);
        int count = BitConverter.ToUInt16(joined, src.DeclEnd);
        var names = System.Text.Encoding.ASCII.GetString(joined, src.StrBlock, (int)src.StrSize).Split('\0').Take(count);
        Assert.Equal([.. src.AttrNames, .. src.BoneNames, .. src.MatNames, "shp_hib", "shp_hic"], names);
    }

    [Theory]
    [Trait("Plan", "EDGE-miqote-ears-5")]
    [InlineData(SyntheticModel.V6)]
    [InlineData(SyntheticModel.V5)]
    public void Host_shapes_keep_their_values_and_targets(uint version)
    {
        var host = Host(version, shapes: true);
        var joined = ModelMeshAppendWriter.Append(host, Ears());
        foreach (var shape in new[] { "shp_hib", "shp_hic" })
        {
            Assert.NotEqual(Drawn(host), Drawn(host, shape));   // the shape does something, or this proves nothing
            Assert.Equal(Drawn(host, shape).Concat(Drawn(Ears())).Order(StringComparer.Ordinal), Drawn(joined, shape));
        }
        Assert.Equal(["shp_hib", "shp_hic"], SecondSkinWriter.Parse(joined).Shapes.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [Trait("Plan", "EDGE-miqote-ears-6")]
    [InlineData(SyntheticModel.V6)]
    [InlineData(SyntheticModel.V5)]
    public void A_v5_host_with_byte_weights_becomes_v6(uint version)
    {
        // The table in another order than the name list, so a slot taken for a bone shows.
        var host = SyntheticModel.Build([],
            [new SyntheticModel.Mesh(HostA, new SyntheticModel.Sub(0, TrianglesPerIsland: 3,
                Weights: On(("j_kao", 0.5f), ("j_kami_a", 0.5f))))], version, null, ["j_kami_a", "n_root", "j_kao"]);
        // Weights as normalised bytes (type 8), as old hair stores them; the ears' are type 5.
        int weight = Enumerable.Range(0, 17).Select(i => 0x44 + i * 8).First(at => host[at + 3] == SecondSkinWriter.UseBlendWeight);
        host[weight + 2] = 8;

        var joined = ModelMeshAppendWriter.Append(host, Ears());
        Assert.Equal(SyntheticModel.V6, BitConverter.ToUInt32(joined, 0));
        Assert.Equal(Skinning(host), Skinning(joined, 0, 1));
        Assert.Equal(Skinning(Ears()), Skinning(joined, 1));
        Assert.Contains("type 8", Skinning(joined)[0]);
        Assert.Contains("type 5", Skinning(joined, 1)[0]);
        // The pool's size, which a v6 reader steps over to reach the shapes.
        var src = SecondSkinWriter.Parse(joined);
        Assert.Equal(src.BoneTables.Sum(t => (t.Length + 1) & ~1), BitConverter.ToUInt16(joined, src.Mh + 44));
    }

    /// <summary>Header bytes only version 6 reads: as v6 they would be taken for two more tables.</summary>
    [Theory]
    [Trait("Plan", "EDGE-miqote-ears-31")]
    [InlineData(43)]
    [InlineData(48)]
    public void A_v5_host_with_v6_only_bytes_set_is_refused(int at)
    {
        var host = Host(SyntheticModel.V5);
        Assert.NotNull(ModelMeshAppendWriter.Append(host, Ears()));
        host[Mh(host) + at] = 1;
        Refuses(host, Ears(), ModelMaterialWriter.CodeLayout);
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-7")]
    public void Several_lods_are_cut_to_the_first()
    {
        // Mesh 1 becomes LOD1's only mesh, with data of its own past LOD0's.
        var host = Host();
        var src = SecondSkinWriter.Parse(host);
        W16(host, src.LodStart + 2, 1);
        W16(host, src.LodStart + 60, 1); W16(host, src.LodStart + 62, 1);
        host[64] = 2; host[src.Mh + 22] = 2;

        var joined = ModelMeshAppendWriter.Append(host, Ears());
        Assert.Equal(1, ModelLodTrimmer.LodCount(joined));
        Assert.Equal([HostA, EarMat], Drawn(joined).Select(d => d[..d.IndexOf('|')]).Distinct());
        Assert.Equal(2, BitConverter.ToUInt16(joined, SecondSkinWriter.Parse(joined).LodStart + 2));
    }

    [Fact]
    [Trait("Plan", "EDGE-miqote-ears-8")]
    public void Full_tables_and_unknown_layouts_are_refused()
    {
        static SyntheticModel.Mesh Plain(string mat) => new(mat, new SyntheticModel.Sub(0, Weights: On(("j_kao", 1f))));

        var full = SyntheticModel.Build([], [.. Enumerable.Range(0, SecondSkinWriter.MaxMaterials).Select(i => Plain($"/mt_{i}.mtrl"))]);
        Refuses(full, Ears(), ModelMaterialWriter.CodeMaterialCap);
        var room = SyntheticModel.Build([], [.. Enumerable.Range(0, SecondSkinWriter.MaxMaterials - 1).Select(i => Plain($"/mt_{i}.mtrl"))]);
        Assert.NotNull(ModelMeshAppendWriter.Append(room, Ears()));

        // 31 tags leave room for one of the ears' two; 30 for both.
        Refuses(SyntheticModel.Build([.. Enumerable.Range(0, 31).Select(i => $"atr_{i}")], Plain(HostA)), Ears(), ModelMaterialWriter.CodeLayout);
        Assert.NotNull(ModelMeshAppendWriter.Append(
            SyntheticModel.Build([.. Enumerable.Range(0, 30).Select(i => $"atr_{i}")], Plain(HostA)), Ears()));

        // Past 32, even when the ears' own names are among them: no bit is left to say so.
        Refuses(SyntheticModel.Build([.. Enumerable.Range(0, 32).Select(i => $"atr_{i}"), .. SecondSkinWriter.Parse(Ears()).AttrNames],
                                     Plain(HostA)), Ears(), ModelMaterialWriter.CodeLayout);

        Refuses(SyntheticModel.Build([], Plain(EarMat)), Ears(), ModelMaterialWriter.CodeLayout);

        var terrain = Host();
        terrain[Mh(terrain) + 26] = 1;
        Refuses(terrain, Ears(), ModelMaterialWriter.CodeLayout);
        var edges = Host();
        W32(edges, SecondSkinWriter.Parse(edges).LodStart + 28, 8);
        Refuses(edges, Ears(), ModelMaterialWriter.CodeLayout);
        Refuses(Host()[..^200], Ears(), ModelMaterialWriter.CodeLayout);
        Refuses([1, 2, 3], Ears(), ModelMaterialWriter.CodeLayout);
    }

    private static void Refuses(byte[] host, byte[] donor, string code)
    {
        var before = (byte[])host.Clone();
        var ex = Assert.Throws<ModelMaterialWriter.Refused>(() => ModelMeshAppendWriter.Append(host, donor));
        Assert.Equal(code, ex.Code);
        Assert.Equal(before, host);
    }
}
