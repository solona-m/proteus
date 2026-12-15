using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// <see cref="ModelSubsetWriter"/>: the model of a slotless accessory made from the ticked parts of a garment. Built on
/// <see cref="SyntheticModel"/>, so every arrangement (islands, shared materials, shape keys on an emptied mesh) is
/// spelled out here rather than hoped for in a real export.
/// </summary>
public class ModelSubsetWriterTests
{
    private const string MatA = "/mt_c0201e6255_top_a.mtrl";
    private const string MatB = "/mt_c0201e6255_top_b.mtrl";

    /// <summary>
    /// Mesh 1 (<see cref="MatA"/>): submesh 1.1 with two islands of two triangles, submesh 1.2 with three triangles off
    /// to the side. Mesh 2 (<see cref="MatB"/>): submesh 2.1, four triangles, one spare vertex for a shape.
    /// </summary>
    private static byte[] Garment(IReadOnlyList<string>? attrs = null, uint mask11 = 0, uint mask12 = 0,
                                  IReadOnlyList<SyntheticModel.Shape>? shapes = null)
        => SyntheticModel.Build(attrs ?? [],
            [
                new SyntheticModel.Mesh(MatA,
                    new SyntheticModel.Sub(mask11, Islands: 2, TrianglesPerIsland: 2),
                    new SyntheticModel.Sub(mask12, TrianglesPerIsland: 3, OffsetX: 5f)),
                new SyntheticModel.Mesh(MatB, new SyntheticModel.Sub(0, TrianglesPerIsland: 4, OffsetZ: 3f)) { Spares = 1 },
            ],
            SyntheticModel.V6, shapes ?? []);

    private static byte[] Cut(byte[] mdl, params string[] labels)
        => ModelSubsetWriter.Keep(mdl, ModelPartReader.Read(mdl)!, labels.ToHashSet(StringComparer.Ordinal), out _);

    private static ModelPart Part(ModelParts parts, string label) => parts.Parts.Single(p => p.Label == label);

    [Fact]
    [Trait("Plan", "AC-parts-accessory-2")]
    public void Only_ticked_triangles_draw()
    {
        var mdl = Garment();
        var before = ModelPartReader.Read(mdl)!;
        var cut = Cut(mdl, "1.2");

        var after = ModelPartReader.Read(cut)!;
        Assert.Equal(["1.2"], after.Parts.Select(p => p.Label));
        Assert.Equal(Part(before, "1.2").TriangleCount, Part(after, "1.2").TriangleCount);

        Assert.Equal([MatA], ContentPieceResolver.UsedMaterialNames(cut, SecondSkinWriter.MaterialNames(cut)));
        Assert.Equal(mdl.Length, cut.Length);   // nothing moved
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-1")]
    public void Island_vs_whole_submesh()
    {
        var mdl = Garment();
        var before = ModelPartReader.Read(mdl)!;
        var island = Part(before, "1.1.1");

        var oneIsland = ModelPartReader.Read(Cut(mdl, "1.1.1"))!;
        Assert.Equal(["1.1"], oneIsland.Parts.Select(p => p.Label));
        Assert.Equal(island.TriangleCount, Part(oneIsland, "1.1").TriangleCount);

        var whole = ModelPartReader.Read(Cut(mdl, "1.1"))!;
        Assert.Equal(Part(before, "1.1").TriangleCount, Part(whole, "1.1").TriangleCount);
        Assert.Equal(4, Part(whole, "1.1").TriangleCount);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-2")]
    public void Unticked_mesh_is_emptied_and_its_material_unused()
    {
        var mdl = Garment();
        var cut = ModelSubsetWriter.Keep(mdl, ModelPartReader.Read(mdl)!, new HashSet<string> { "1.1" }, out var stats);

        Assert.Equal([MatA], SecondSkinWriter.DrawnMaterialNames(cut));
        Assert.Equal([MatA], ContentPieceResolver.UsedMaterialNames(cut, SecondSkinWriter.MaterialNames(cut)));
        Assert.Equal([MatA], stats.Materials);

        var src = SecondSkinWriter.Parse(cut);   // still a model the production parser reads
        int mesh2 = src.MeshStart + 1 * 36;
        Assert.Equal(0, BitConverter.ToUInt16(cut, mesh2));
        Assert.Equal(0u, BitConverter.ToUInt32(cut, mesh2 + 4));
        Assert.Equal([1], stats.EmptiedMeshes);
        Assert.False(SecondSkinWriter.TryReadLod0Geometry(cut, out var pos, out _, out _,
                         SecondSkinWriter.KeepByLeaf(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { MatB.TrimStart('/') }))
                     && pos.Length >= 3);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-3")]
    public void Shared_material_collapses_unticked_triangles()
    {
        var mdl = Garment();
        var cut = ModelSubsetWriter.Keep(mdl, ModelPartReader.Read(mdl)!, new HashSet<string> { "1.1" }, out var stats);

        var after = ModelPartReader.Read(cut)!;
        Assert.Equal(["1.1", "1.1.1", "1.1.2"], after.Parts.Select(p => p.Label));   // 1.2 drew with MatA too: gone
        Assert.Equal(4, stats.Kept);
        Assert.Equal(3 + 4, stats.Collapsed);   // 1.2 and all of mesh 2
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-5")]
    public void Variant_attributes_cleared()
    {
        string[] attrs = ["atr_tv_a", "atrx_keep"];
        var mdl = Garment(attrs, mask11: 0b11, mask12: 0b01);
        var cut = Cut(mdl, "1.1", "1.2");

        var src = SecondSkinWriter.Parse(cut);
        int mo = src.MeshStart;
        ushort subIdx = BitConverter.ToUInt16(cut, mo + 10);
        uint m11 = BitConverter.ToUInt32(cut, src.SubmeshStart + subIdx * 16 + 8);
        uint m12 = BitConverter.ToUInt32(cut, src.SubmeshStart + (subIdx + 1) * 16 + 8);
        Assert.Equal(0b10u, m11);   // the IMC part switch is off, the other attribute kept
        Assert.Equal(0u, m12);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-21")]
    public void Unreadable_or_nothing_kept_throws()
    {
        var mdl = Garment();
        var parts = ModelPartReader.Read(mdl)!;

        Assert.Throws<ModelAttributeWriter.ModelEditException>(
            () => ModelSubsetWriter.Keep(mdl, parts, new HashSet<string>(), out _));
        Assert.Throws<ModelAttributeWriter.ModelEditException>(
            () => ModelSubsetWriter.Keep(mdl, parts, new HashSet<string> { "9.9" }, out _));
        Assert.Throws<ModelAttributeWriter.ModelEditException>(
            () => ModelSubsetWriter.Keep(new byte[64], parts, new HashSet<string> { "1.1" }, out _));
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-31")]
    public void Shape_keys_on_emptied_mesh_never_reach_kept_indices()
    {
        // Mesh 2 has 12 vertices (4 triangles, each corner its own vertex) and a spare at 12; the shape opens slot 0
        // and slot 4 onto it.
        var mdl = Garment(shapes: [new SyntheticModel.Shape("shp_chest", 1, [(0, 12), (4, 12)])]);
        var before = SecondSkinWriter.Parse(mdl);
        var cut = Cut(mdl, "1.2");
        var after = SecondSkinWriter.Parse(cut);

        // Every mesh keeps its start index and vertex-buffer offsets, so no two meshes alias.
        for (int m = 0; m < before.MeshCount; m++)
        {
            int mo = before.MeshStart + m * 36;
            Assert.Equal(BitConverter.ToUInt32(mdl, mo + 16), BitConverter.ToUInt32(cut, mo + 16));
            for (int k = 0; k < 3; k++)
                Assert.Equal(BitConverter.ToUInt32(mdl, mo + 20 + k * 4), BitConverter.ToUInt32(cut, mo + 20 + k * 4));
        }

        // The emptied mesh's shape values sit inside its own original index range and point at its collapsed corner.
        int mesh2 = before.MeshStart + 36;
        uint start2 = BitConverter.ToUInt32(mdl, mesh2 + 16), ic2 = BitConverter.ToUInt32(mdl, mesh2 + 4);
        int mesh1 = before.MeshStart;
        uint start1 = BitConverter.ToUInt32(mdl, mesh1 + 16), ic1 = BitConverter.ToUInt32(mdl, mesh1 + 4);
        Assert.True(start2 >= start1 + ic1 || start2 + ic2 <= start1);

        var entries = after.Shapes["shp_chest"];
        Assert.NotEmpty(entries);
        foreach (var e in entries)
        {
            Assert.Equal(start2, e.MeshIndexOffset);
            foreach (var (b, rep) in e.Values)
            {
                Assert.True(b < ic2);
                ushort corner = BitConverter.ToUInt16(cut, after.Ib + (int)(start2 + b) * 2);
                Assert.Equal(corner, rep);   // rewired onto the collapse's corner: nothing can open again
            }
        }

        // The kept mesh is untouched by the shape.
        var kept = ModelPartReader.Read(cut)!;
        Assert.Equal(["1.2"], kept.Parts.Select(p => p.Label));
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-2")]
    public void Subset_builds_a_valid_carrier()
    {
        var mdl = Garment();
        var cut = Cut(mdl, "1.1.2");

        var outBytes = SecondSkinWriter.Build(
            Array.Empty<SecondSkinWriter.SourceSpec>(),
            [new SecondSkinLayer
            {
                MaterialName = "/mt_c0201a0053_rir_a.mtrl",
                Geometry = [new ContentGeometry(cut, SecondSkinWriter.KeepByLeaf(
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase) { MatA.TrimStart('/') }))],
            }],
            null, out _);

        SecondSkinWriterVerbatimTests.Validate(outBytes);
        var carrier = ModelPartReader.Read(outBytes)!;
        Assert.Equal(2, carrier.Parts.Where(p => p.Island < 0).Sum(p => p.TriangleCount));
    }
}
