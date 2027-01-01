using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Proteus.Services.HairFlow;
using Xunit;
using static Proteus.Tests.SyntheticHair;

namespace Proteus.Tests;

/// <summary>Writing hair directions into a model: a wrong byte outside them is a crash or someone's lost work.</summary>
public class HairFlowWriterTests
{
    private static readonly Vector3 Up = Vector3.UnitY, Front = Vector3.UnitZ;
    private static readonly Vector3 Combed = Vector3.Normalize(new Vector3(0.6f, 0.8f, 0f));

    private static Card Lock(float x = 0f, int rows = 6) => Strip(new(x, 1.6f, 0), new(x, 1.4f, 0), Front, rows);

    /// <summary>Write one direction on the chosen vertices, every mesh allowed.</summary>
    private static byte[] Write(byte[] mdl, Func<int, bool> set, out HairFlowWriter.Report report)
    {
        var (_, data, seed) = Read(mdl);
        return HairFlowWriter.Write(mdl, data, data.Spans.Select(s => s.Mesh).ToHashSet(),
                                    Enumerable.Range(0, data.Count).Select(set).ToArray(),
                                    Enumerable.Repeat(Combed, data.Count).ToArray(), seed, out report);
    }

    /// <summary>A vertex's four direction bytes, and where they are.</summary>
    private static (int At, byte[] Bytes) Stored(byte[] mdl, int mesh, int k)
    {
        var src = SecondSkinWriter.Parse(mdl);
        var e = HairFlowData.ElementOf(src, mesh)!.Value;
        int mo = src.MeshStart + mesh * 36;
        int at = (int)(src.Vb + BitConverter.ToUInt32(mdl, mo + 20 + e.Stream * 4)) + k * mdl[mo + 32 + e.Stream] + e.Offset;
        return (at, mdl[at..(at + 4)]);
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-4")]
    public void Adds_the_element_after_the_binormal_to_combed_meshes_only()
    {
        var before = Build(new HairMesh([Lock()]), new HairMesh([Lock(0.1f)]), new HairMesh([Lock(0.2f)]));
        var kept = (byte[])before.Clone();
        var after = Write(before, v => v is 12 or 13, out var report);   // the second mesh's first row

        Assert.Equal(kept, before);
        Assert.Equal(new HairFlowWriter.Report(1, 0, 2), report);
        Assert.Equal(before.Length + 12 * 4, after.Length);
        var (was, now) = (SecondSkinWriter.Parse(before), SecondSkinWriter.Parse(after));
        Assert.Equal(was.Decls[0], now.Decls[0]);
        Assert.Equal(was.Decls[2], now.Decls[2]);
        Assert.Equal([SecondSkinWriter.UseUV, SecondSkinWriter.UseTangent1, SecondSkinWriter.UseTangent2, SecondSkinWriter.UseColor],
                     now.Decls[1].Where(e => e.Stream == 1).Select(e => e.Usage));
        Assert.Equal(new SecondSkinWriter.VElem(1, 12, 8, SecondSkinWriter.UseTangent2, 0), HairFlowData.ElementOf(now, 1));

        Assert.Equal(Bytes(Combed), Stored(after, 1, 0).Bytes);
        var seed = Read(before).Seed;   // its own bytes: an x of -1e-9 sits on a rounding tie
        for (int k = 2; k < 12; k++) Assert.Equal(Bytes(seed[12 + k]), Stored(after, 1, k).Bytes);

        // Taking the new bytes back out gives the author's vertices.
        var (a, b) = (ModelPartReader.Read(before)!, ModelPartReader.Read(after)!);
        Assert.Equal(a.Positions, b.Positions);
        Assert.Equal(a.Normals, b.Normals);
        Assert.Equal(Read(before).Data.Uv, Read(after).Data.Uv);
        Assert.Equal(a.Parts.SelectMany(p => p.Triangles), b.Parts.SelectMany(p => p.Triangles));
    }

    private static byte[] Bytes(Vector3 v) => [B(v.X), B(v.Y), B(v.Z), 255];
    private static byte B(float v) => (byte)Math.Round((v + 1f) * (255f / 2f));   // TexTools, Mdl.ConvertVectorBinormalToBytes

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-4")]
    public void Encoding_equals_TexTools()
    {
        var b = new byte[4];
        for (int i = -200_000; i <= 200_000; i++) Check(i / 200_000f);
        for (int k = 0; k < 255; k++)   // every rounding tie, and the floats either side
        {
            float tie = (k + 0.5f) / 127.5f - 1f;
            Check(tie); Check(MathF.BitIncrement(tie)); Check(MathF.BitDecrement(tie));
        }
        void Check(float v)
        {
            SecondSkinWriter.WriteNormal(b, 0, 8, v, 0f, 0f);
            if (b[0] != B(v)) Assert.Fail($"{v:R}: {b[0]}, TexTools {B(v)}");
        }
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-5")]
    public void Only_combed_vertices_bytes_change()
    {
        var before = Build(new HairMesh([Lock()], k => k % 3 == 0 ? Vector3.Zero : Up), new HairMesh([Lock(0.1f)], _ => -Up));
        var after = Write(before, v => v is 3 or 4 or 20, out var report);
        Assert.Equal(new HairFlowWriter.Report(0, 0, 3), report);
        Assert.Equal(before.Length, after.Length);

        var free = new HashSet<int>();
        foreach (var (mesh, k) in new[] { (0, 3), (0, 4), (1, 8) })
        {
            var (at, bytes) = Stored(after, mesh, k);
            Assert.Equal(Bytes(Combed)[..3], bytes[..3]);
            free.UnionWith([at, at + 1, at + 2]);   // not w
        }
        for (int i = 0; i < before.Length; i++)
            if (before[i] != after[i]) Assert.Contains(i, free);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-13")]
    public void Shape_spares_follow_their_base_vertex()
    {
        // Vertex 0 fills slot 0; the mesh's 4 triangles use vertices 0-11, so its two spares are 12 and 13.
        var before = SyntheticModel.Build([], [new SyntheticModel.Mesh(HairMaterial, new SyntheticModel.Sub(0, TrianglesPerIsland: 4)) { Spares = 2 }],
                                          SyntheticModel.V6, shapes: [new SyntheticModel.Shape("shp_hat", 0, [(0, 12), (5, 13)])]);
        var (_, data, seed) = Read(before);
        Assert.Equal(0, data.SpareOf[12]);
        Assert.Equal(5, data.SpareOf[13]);
        Assert.Equal(seed[5], seed[13]);

        var after = Write(before, v => v == 0, out var report);
        Assert.Equal(1, report.MeshesAdded);
        Assert.Equal(Bytes(Combed), Stored(after, 0, 0).Bytes);
        Assert.Equal(Bytes(Combed), Stored(after, 0, 12).Bytes);
        Assert.Equal(Stored(after, 0, 5).Bytes, Stored(after, 0, 13).Bytes);
        Assert.NotEqual(Bytes(Combed), Stored(after, 0, 13).Bytes);
    }

    [Theory]
    [InlineData("slots")]
    [InlineData("stride")]
    [InlineData("buffer")]
    [Trait("Plan", "EDGE-hair-flow-brush-11")]
    public void Backstop_refuses_a_mesh_without_room(string limit)
    {
        var before = Build(new HairMesh([Lock()]), new HairMesh([Lock(0.1f)]));
        switch (limit)
        {
            case "slots":
                before = VertexElementInserter.Insert(before, [new(0, 1, 16,
                    Enumerable.Range(0, 10).Select(i => new SecondSkinWriter.VElem(1, (byte)(16 + i * 4), 8, 7, (byte)(i + 1))).ToArray(),
                    40, _ => new byte[40])]);
                Assert.Equal(17, SecondSkinWriter.Parse(before).Decls[0].Length);
                break;
            case "stride":
                before = VertexElementInserter.Insert(before, [new(0, 1, 16, [], 236, _ => new byte[236])]);
                break;
            case "buffer":
                // Room for the second mesh's 48 bytes only once the first, far bigger, is refused.
                before = Build(new HairMesh([Lock(rows: 5000)]), new HairMesh([Lock(0.1f)]));
                int size = BitConverter.ToInt32(before, 40);
                var src = SecondSkinWriter.Parse(before);
                int pad = HairFlowWriter.MaxVertexBuffer - 100 - size, at = src.Vb + size;
                before = ModelAttributeWriter.Splice(before, [(at, new byte[pad])]);
                ModelAttributeWriter.ShiftOffsets(before, src.LodStart, pad, src.Vb);
                BitConverter.TryWriteBytes(before.AsSpan(40), size + pad);
                BitConverter.TryWriteBytes(before.AsSpan(src.LodStart + 44), size + pad);
                break;
        }
        int first = SecondSkinWriter.Parse(before) is var s ? BitConverter.ToUInt16(before, s.MeshStart) : 0;
        Assert.Equal([HairFlowWriter.Room.Full, HairFlowWriter.Room.Fits], HairFlowWriter.RoomFor(before, [1, 0]).OrderBy(r => r.Key).Select(r => r.Value));

        Assert.Equal(before, Write(before, v => v == 0, out var report));
        Assert.Equal(new HairFlowWriter.Report(0, 1, 0), report);

        var after = Write(before, v => v == 0 || v == first, out report);
        Assert.Equal(new HairFlowWriter.Report(1, 1, 1), report);
        Assert.Equal(Bytes(Combed), Stored(after, 1, 0).Bytes);
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-12")]
    public void Unwritable_type_is_refused()
    {
        var before = Build(new HairMesh([Lock()], _ => Up));
        int element = Enumerable.Range(0, 17).Select(e => 0x44 + e * 8).First(at => before[at + 3] == SecondSkinWriter.UseTangent2);
        before[element + 2] = 5;   // Ubyte4: no defined scale
        Assert.Equal(HairFlowWriter.Room.Unwritable, HairFlowWriter.RoomFor(before, [0])[0]);
        Assert.Equal(before, Write(before, _ => true, out var report));
        Assert.Equal(new HairFlowWriter.Report(0, 1, 0), report);
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-8")]
    public void A_mesh_not_allowed_is_never_written_and_an_empty_direction_never_stored()
    {
        var before = Build(new HairMesh([Lock()], _ => Up), new HairMesh([Lock(0.1f)], _ => Up));
        var (_, data, seed) = Read(before);
        var all = Enumerable.Repeat(true, data.Count).ToArray();
        var directions = Enumerable.Range(0, data.Count).Select(v => v switch { 0 => Vector3.Zero, 1 => new(float.NaN), _ => Combed }).ToArray();
        var after = HairFlowWriter.Write(before, data, new HashSet<int> { 0 }, all, directions, seed, out var report);
        Assert.Equal(new HairFlowWriter.Report(0, 0, 10), report);
        foreach (var (mesh, k) in new[] { (0, 0), (0, 1), (1, 0), (1, 11) })
            Assert.Equal(Stored(before, mesh, k).Bytes, Stored(after, mesh, k).Bytes);
    }
}
