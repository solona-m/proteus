using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>Converted skin finished in the file: read back from the bytes, as the game and everything downstream reads it.</summary>
public class ModelSkinSeamWriterTests
{
    private const string SkinMaterial = "/mt_c0201b0001_b.mtrl", Cloth = "/mt_c0201e0377_sho_a.mtrl";

    private static readonly float[] Us = [0.301f, 0.351f, 0.401f, 0.451f, 0.5002f], Vs = [0.3f, 0.35f, 0.4f, 0.45f];

    /// <summary>A flat grid of skin facing +Z in two submeshes, lit as bodies are: the binormal against dP/dv, which is +Y.</summary>
    private static SyntheticModel.SurfaceMesh Grid(string material = SkinMaterial, float[]? us = null, float[]? vs = null,
                                                   Vector2[]? spares = null)
    {
        us ??= Us;
        vs ??= Vs;
        var uv = vs.SelectMany(v => us.Select(u => new Vector2(u, v))).Concat(spares ?? []).ToArray();
        var rows = Enumerable.Range(0, vs.Length - 1).Select(r => Enumerable.Range(0, us.Length - 1).SelectMany(c =>
        {
            int a = r * us.Length + c, d = a + us.Length;
            return new[] { a, a + 1, d + 1, a, d + 1, d };
        }).ToArray()).ToList();
        return new(material, uv.Select(p => new Vector3(1f + p.X, p.Y, 0f)).ToArray(), uv.Select(_ => Vector3.UnitZ).ToArray(), uv,
                   uv.Select((_, i) => new[] { (i % 2 == 0 ? "n_root" : "j_asi_a_l", 1f) }).ToArray(),
                   [(0u, rows[0]), (1u, rows.Skip(1).SelectMany(r => r).ToArray())])
        {
            Binormals = uv.Select(_ => new Vector4(0f, -1f, 0f, 1f)).ToArray(),
        };
    }

    private static byte[] Model(params SyntheticModel.SurfaceMesh[] meshes) => SyntheticModel.BuildSurface(["atr_shoes"], meshes);

    /// <summary>The conversion every refit made until now, and the finished model.</summary>
    private static (byte[] Today, byte[] Now, ModelSkinSeamWriter.Stats Stats, List<string> Log) Run(byte[] model,
        UVRemapService.UvConversion? map = null, Func<byte[], byte[]>? damage = null, UVRemapService.UvConversion? walk = null,
        bool levels = false, bool mirrored = false)
    {
        map ??= SkinSeamPlanTests.Turned;
        var (meshes, log) = (new List<FaceUvRewriter.ConvertedMesh>(), new List<string>());
        var today = FaceUvRewriter.RewriteFaceUv0(model, SecondSkinWriter.IsBodySkinMaterial, map, out _, null, tiled: true, meshes)!;
        Assert.NotNull(today);
        today = damage?.Invoke(today) ?? today;
        if (levels) meshes[1] = meshes[1] with { Lod = 1 };
        var now = ModelSkinSeamWriter.Finish(today, meshes, walk ?? map, mirrored, log.Add, out var stats);
        return (today, now, stats, log);
    }

    private static uint U32(byte[] b, int at) => BitConverter.ToUInt32(b, at);
    private static ushort U16(byte[] b, int at) => BitConverter.ToUInt16(b, at);
    private static void W32(byte[] b, int at, uint v) => BitConverter.GetBytes(v).CopyTo(b, at);

    private static float LongestUvEdge(SkinSeamMeasure.Skin s)
        => Enumerable.Range(0, s.TriangleCount).Max(t => Enumerable.Range(0, 3)
            .Max(k => Vector2.Distance(s.Uv[s.Triangles[t * 3 + k]], s.Uv[s.Triangles[t * 3 + (k + 1) % 3]])));

    private static void AssertLitAlongItsUvs(SkinSeamMeasure.Skin s)
    {
        int seen = 0;
        for (int t = 0; t < s.TriangleCount; t++)
        {
            if (SkinSeamMeasure.Frame(s, t) is not { } f) continue;
            for (int k = 0; k < 3; k++, seen++)
                Assert.True(Vector3.Dot(SkinSeamMeasure.Dir(s.Binormal[s.Triangles[t * 3 + k]]), -f.AlongV) > 0.9659f,   // 15 degrees
                            $"triangle {t} is lit {s.Binormal[s.Triangles[t * 3 + k]]}, its uvs run {f.AlongV}");
        }
        Assert.True(seen > 0);
    }

    [Fact]
    [Trait("Plan", "AC-gen3-skin-seams-3")]
    public void The_written_binormal_follows_the_new_uvs()
    {
        var model = Model(Grid());
        AssertLitAlongItsUvs(SkinSeamMeasure.Read(model).Single());
        var (today, now, stats, _) = Run(model);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertLitAlongItsUvs(SkinSeamMeasure.Read(today).Single()));
        var skin = SkinSeamMeasure.Read(now).Single();
        AssertLitAlongItsUvs(skin);
        foreach (int v in skin.Triangles) Assert.True(SkinSeamMeasure.Dir(skin.Binormal[v]).Y > 0.99f && skin.Binormal[v].W > 0.99f);
        Assert.True(stats is { Split: 6, Left: 0 }, stats.ToString());
    }

    [Fact]
    [Trait("Plan", "AC-gen3-skin-seams-4")]
    public void Split_keeps_every_corner_as_it_was()
    {
        var model = Model(Grid());
        var (today, now, stats, log) = Run(model);
        Assert.Empty(log);
        Assert.Equal(stats.Added, SkinSeamMeasure.AssertSameSurface(model, now, SecondSkinWriter.IsBodySkinMaterial, SecondSkinWriter.IsBodySkinMaterial));
        Assert.Equal(Vs.Length, stats.Added);                                    // one a row, shared across the submeshes too
        var (was, smeared, skin) = (SkinSeamMeasure.Read(model).Single(), SkinSeamMeasure.Read(today).Single(), SkinSeamMeasure.Read(now).Single());
        Assert.True(LongestUvEdge(smeared) > 0.5f, "the fixture does not smear");
        Assert.True(LongestUvEdge(skin) < 0.1f);
        for (int i = 0; i < was.Slots.Length; i++) Assert.Equal(was.Normal[was.Slots[i]], skin.Normal[skin.Slots[i]]);

        // Stream 0 (position, normal, weights, bones) of every corner, byte for byte; and the parts a switch names.
        Assert.Equal(Corners(today), Corners(now));
        static List<string> Corners(byte[] m)
        {
            var src = SecondSkinWriter.Parse(m);
            int mo = src.MeshStart, at = src.Vb + (int)U32(m, mo + 20), stride = m[mo + 32];
            return Enumerable.Range(0, (int)U32(m, mo + 4)).Select(i => Convert.ToHexString(m, at + U16(m, src.Ib + i * 2) * stride, stride)).ToList();
        }
        static byte[] Parts(byte[] m) { var s = SecondSkinWriter.Parse(m); return m[s.SubmeshStart..(s.SubmeshStart + s.SubmeshCount * 16)]; }
        Assert.Equal(Parts(model), Parts(now));
        for (int t = 0; t < skin.TriangleCount; t++)
            Assert.Equal(3, Enumerable.Range(0, 3).Select(k => skin.Triangles[t * 3 + k]).Distinct().Count());
    }

    [Fact]
    [Trait("Plan", "AC-gen3-skin-seams-5")]
    public void Skin_without_a_crossing_gains_no_vertex()
    {
        var (today, now, stats, _) = Run(Model(Grid(us: [0.1f, 0.15f, 0.2f])));
        Assert.Equal(today.Length, now.Length);
        Assert.Equal(0, stats.Added + stats.Split + stats.Left);
        AssertLitAlongItsUvs(SkinSeamMeasure.Read(now).Single());
    }

    [Fact]
    [Trait("Plan", "AC-gen3-skin-seams-5")]
    public void Faces_rewrite_to_the_same_bytes()
    {
        var model = Model(Grid());
        Assert.Equal(FaceUvRewriter.RewriteFaceUv0(model, _ => true, SkinSeamPlanTests.Turned, out var a),
                     FaceUvRewriter.RewriteFaceUv0(model, _ => true, SkinSeamPlanTests.Turned, out var b, converted: []));
        Assert.Equal(a, b);
    }

    [Theory]
    [Trait("Plan", "AC-gen3-skin-seams-6")]
    [Trait("Plan", "EDGE-gen3-skin-seams-4")]
    [InlineData("streams", "share vertex data")]
    [InlineData("shapes", "shapes share values")]
    [InlineData("edge", "edge geometry")]
    [InlineData("lod", "does not agree")]
    [InlineData("submesh", "not its own")]
    public void What_it_cannot_grow_is_relit_not_split(string how, string why)
    {
        var skin = Grid(spares: [new(0.351f, 0.301f)]) with { Shapes = [("shp_a", [(1, 20)]), ("shp_b", [(1, 20)])] };
        var (today, now, stats, log) = Run(Model(skin, Grid(Cloth)), damage: m =>
        {
            m = (byte[])m.Clone();
            var src = SecondSkinWriter.Parse(m);
            int mo = src.MeshStart, shapes = U16(m, src.Mh + 16);
            switch (how)
            {
                case "streams": W32(m, mo + 36 + 20, U32(m, mo + 20)); break;                       // the cloth reads the skin's own
                case "shapes": W32(m, src.ShapeBlock + shapes * 16 + 12 + 8, 0); break;             // both shapes, one value
                case "submesh": W32(m, src.SubmeshStart + 2 * 16, 0); break;                        // the cloth draws the skin's run
                case "edge": W32(m, src.LodStart + 28, 1); break;
                case "lod": W32(m, src.LodStart + 44, U32(m, src.LodStart + 44) - 4); break;
            }
            return m;
        });
        Assert.Contains(log, l => l.Contains(why, StringComparison.Ordinal));
        Assert.Equal(today.Length, now.Length);
        Assert.Equal(0, stats.Added);
        Assert.Equal(6, stats.Left);
        var lit = SkinSeamMeasure.Read(now).First();
        foreach (int v in lit.Triangles) Assert.True(SkinSeamMeasure.Dir(lit.Binormal[v]).Y > 0.99f);
        Assert.Equal(SkinSeamMeasure.Read(today).First().Uv, lit.Uv);
    }

    [Theory]
    [Trait("Plan", "AC-gen3-skin-seams-3")]
    [Trait("Plan", "EDGE-gen3-skin-seams-3")]
    [Trait("Plan", "EDGE-gen3-skin-seams-4")]
    [InlineData(false)]
    [InlineData(true)]
    public void Vertices_two_meshes_share_turn_once(bool levels)
    {
        // Two skin meshes, or two levels of detail, reading the very same records: turned twice they would be as they were.
        var (today, now, stats, log) = Run(Model(Grid(), Grid()), damage: m =>
        {
            m = levels ? SharedLevels(m) : (byte[])m.Clone();
            int mo = SecondSkinWriter.Parse(m).MeshStart;
            for (int j = 0; j < 2; j++) W32(m, mo + 36 + 20 + j * 4, U32(m, mo + 20 + j * 4));
            return m;
        }, levels: levels);
        Assert.Contains(log, l => l.Contains("share", StringComparison.Ordinal));
        Assert.Equal(today.Length, now.Length);
        Assert.Equal(20, stats.Relit);
        var lit = SkinSeamMeasure.Read(now).First();
        foreach (int v in lit.Triangles) Assert.True(SkinSeamMeasure.Dir(lit.Binormal[v]).Y > 0.99f);
    }

    [Theory]
    [Trait("Plan", "AC-gen3-skin-seams-6")]
    [Trait("Plan", "EDGE-gen3-skin-seams-4")]
    [InlineData("into the indices")]
    [InlineData("past its record")]
    [InlineData("over its uv")]
    [InlineData("as whole numbers")]
    public void Frames_stored_out_of_place_are_not_written(string how)
    {
        var (today, now, stats, log) = Run(Model(Grid()), damage: m =>
        {
            m = (byte[])m.Clone();
            int mo = SecondSkinWriter.Parse(m).MeshStart, binormal = 68 + 5 * 8;
            switch (how)
            {
                case "into the indices": W32(m, mo + 24, U32(m, 40) - 19 * 12); break;              // the last vertex lies past the data
                case "past its record": m[binormal + 2] = 14; break;                                // 8 bytes where 4 are left
                case "as whole numbers": m[binormal + 2] = 5; break;                                // no type a direction is written in
                case "over its uv": m[binormal + 1] = 4; break;
            }
            return m;
        });
        Assert.Contains(log, l => l.Contains("keeps its lighting", StringComparison.Ordinal));
        Assert.Equal(0, stats.Relit);
        if (how == "as whole numbers") Assert.Contains(log, l => l.Contains("stored as type 5", StringComparison.Ordinal));
        if (how == "into the indices") Assert.Equal(today, now);
        else Assert.Equal(SkinSeamMeasure.Read(today).Single().Uv, SkinSeamMeasure.Read(now).Single().Uv[..20]);
    }

    [Fact]
    [Trait("Plan", "AC-gen3-skin-seams-6")]
    [Trait("Plan", "EDGE-gen3-skin-seams-4")]
    public void A_stray_index_never_comes_to_name_an_added_vertex()
    {
        var (today, now, stats, log) = Run(Model(Grid()), damage: m =>
        {
            m = (byte[])m.Clone();
            BitConverter.GetBytes((ushort)20).CopyTo(m, SecondSkinWriter.Parse(m).Ib);               // one past the last
            return m;
        });
        Assert.Contains(log, l => l.Contains("names a vertex it does not have", StringComparison.Ordinal));
        Assert.Equal(today.Length, now.Length);
        Assert.Equal(0, stats.Added);
        Assert.True(stats.Relit > 0);
    }

    [Fact]
    [Trait("Plan", "AC-gen3-skin-seams-6")]
    [Trait("Plan", "EDGE-gen3-skin-seams-4")]
    public void What_it_cannot_read_is_returned_as_it_was()
    {
        var (today, now, stats, log) = Run(Model(Grid()), walk: (_, _, _) => throw new InvalidOperationException("no map"));
        Assert.Same(today, now);
        Assert.Equal(default, stats);
        Assert.Contains(log, l => l.Contains("no map", StringComparison.Ordinal));

        (today, now, _, log) = Run(Model(Grid()), damage: m => m[..(SecondSkinWriter.Parse(m).Vb + 40)]);
        Assert.Same(today, now);
        Assert.NotEmpty(log);
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-1")]
    public void A_shape_key_reads_back_on_its_triangles_side()
    {
        // One value inside the sheet; one on the seam column's far corner (slot 19), whose replacement is past the seam too.
        var skin = Grid(spares: [new(0.351f, 0.301f), new(0.501f, 0.301f)]) with { Shapes = [("shp_a", [(1, 20), (19, 21)])] };
        var (_, now, _, log) = Run(Model(skin));
        Assert.Empty(log);
        var back = SkinSeamMeasure.Read(now).Single();
        var values = SecondSkinWriter.Parse(now).Shapes["shp_a"].Single().Values;
        Assert.Equal((1, 20), ((int)values[0].Base, (int)values[0].Replace));
        Assert.Equal(19, values[1].Base);
        int copy = values[1].Replace;
        Assert.True(copy >= 22);
        Assert.Equal(back.Pos[21], back.Pos[copy]);
        Assert.InRange(back.Uv[copy].X, 0f, 0.01f);
        Assert.True(SkinSeamMeasure.Dir(back.Binormal[20]).Y > 0.99f && SkinSeamMeasure.Dir(back.Binormal[copy]).Y > 0.99f);
    }

    [Theory]
    [Trait("Plan", "AC-gen3-skin-seams-3")]
    [Trait("Plan", "EDGE-gen3-skin-seams-8")]
    [InlineData(false)]
    [InlineData(true)]
    public void A_mirrored_sheets_far_side_changes_hand_only(bool minus)
    {
        // One side's sheet used by both, onto one turned half round: every binormal turns half round, and only the -X side's
        // handedness turns over. Its flow direction, and its shape key's vertex, go the same way as the rest or not at all.
        var flow = new Vector4(0.6f, 0.8f, 0f, 1f);
        var skin = Grid(spares: [new(0.351f, 0.301f)]) with { Shapes = [("shp_a", [(1, 20)])] };
        skin = skin with
        {
            Positions = skin.Positions.Select(p => minus ? new Vector3(-p.X, p.Y, p.Z) : p).ToArray(),
            Flow = skin.Positions.Select(_ => flow).ToArray(),
        };
        static (float, float)? HalfRound(float u, float v, int side) => (side < 0 ? 0.5f + u * 0.5f : 0.5f - u * 0.5f, 1f - v);
        var model = Model(skin);
        var (_, now, stats, _) = Run(model, HalfRound, mirrored: true);
        Assert.True(stats is { Left: 0, Relit: 21 }, stats.ToString());
        Assert.Equal(stats.Added, SkinSeamMeasure.AssertSameSurface(model, now, SecondSkinWriter.IsBodySkinMaterial, SecondSkinWriter.IsBodySkinMaterial));
        var lit = SkinSeamMeasure.Read(now).Single();
        foreach (int v in lit.Triangles.Append(20))
        {
            Assert.True(SkinSeamMeasure.Dir(lit.Binormal[v]).Y > 0.99f);
            Assert.Equal(minus ? -1f : 1f, lit.Binormal[v].W, 0.01f);
        }
    }

    [Fact]
    [Trait("Plan", "AC-gen3-skin-seams-3")]
    [Trait("Plan", "EDGE-gen3-skin-seams-12")]
    public void A_flow_direction_stays_as_it_was()
    {
        // Usage 5 is a direction in model space, not dP/du: an added corner has its original's, and none turns.
        var skin = Grid();
        skin = skin with { Flow = skin.Positions.Select((_, i) => new Vector4(0.6f, 0.8f, 0f, i % 2 == 0 ? 1f : -1f)).ToArray() };
        var model = Model(skin);
        var (_, now, stats, _) = Run(model);
        Assert.Equal(Vs.Length, stats.Added);
        SkinSeamMeasure.AssertSameSurface(model, now, SecondSkinWriter.IsBodySkinMaterial, SecondSkinWriter.IsBodySkinMaterial);
        AssertLitAlongItsUvs(SkinSeamMeasure.Read(now).Single());
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-2")]
    public void A_mesh_at_the_cap_is_relit_but_not_split()
    {
        var full = Grid(spares: Enumerable.Repeat(new Vector2(0.3f, 0.3f), ushort.MaxValue - 22).ToArray());
        var (_, now, stats, log) = Run(Model(full, Grid()));
        Assert.Contains(log, l => l.Contains("mesh 0 is not split", StringComparison.Ordinal));
        var skins = SkinSeamMeasure.Read(now);
        Assert.Equal(ushort.MaxValue - 2, skins[0].Pos.Length);
        Assert.True(LongestUvEdge(skins[0]) > 0.5f);
        foreach (int v in skins[0].Triangles) Assert.True(SkinSeamMeasure.Dir(skins[0].Binormal[v]).Y > 0.99f);
        Assert.Equal(20 + stats.Added, skins[1].Pos.Length);
        Assert.True(LongestUvEdge(skins[1]) < 0.1f);
        AssertLitAlongItsUvs(skins[1]);
    }

    /// <summary>The model saying its second mesh is a farther level of detail, sharing the first's buffers, which no cut can part.</summary>
    private static byte[] SharedLevels(byte[] m)
    {
        m = (byte[])m.Clone();
        var src = SecondSkinWriter.Parse(m);
        int lod = src.LodStart;
        m[64] = m[src.Mh + 22] = 2;
        BitConverter.GetBytes((ushort)1).CopyTo(m, lod + 2);
        BitConverter.GetBytes((ushort)1).CopyTo(m, lod + 60);
        BitConverter.GetBytes((ushort)1).CopyTo(m, lod + 62);
        foreach (int field in new[] { 16, 28, 40, 52 }) W32(m, field + 4, U32(m, field));
        return m;
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-3")]
    public void Levels_that_cannot_be_cut_are_all_relit()
    {
        var model = SharedLevels(Model(Grid(), Grid()));
        var (today, now, stats, log) = Run(model);
        Assert.Contains(log, l => l.Contains("share data", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("farther levels of detail", StringComparison.Ordinal));
        Assert.Equal(today.Length, now.Length);
        Assert.Equal(0, stats.Added);
        now[SecondSkinWriter.Parse(now).LodStart + 2] = 2;                      // read both levels' meshes back
        var skins = SkinSeamMeasure.Read(now);
        Assert.Equal(2, skins.Count);
        foreach (var s in skins)
            foreach (int v in s.Triangles) Assert.True(SkinSeamMeasure.Dir(s.Binormal[v]).Y > 0.99f);
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-6")]
    public void A_frame_that_does_not_turn_keeps_its_bytes()
    {
        // A map that only slides the sheet: nothing to split or turn, so the finished model is the converted one.
        var (today, now, stats, _) = Run(Model(Grid()), (u, v, _) => (u + 0.1f, v));
        Assert.Equal(today, now);
        Assert.Equal(0, stats.Relit);
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-10")]
    public void Meshes_after_the_grown_one_read_back_unchanged()
    {
        var cloth = Grid(Cloth, spares: [new(0.4f, 0.4f)]) with { Shapes = [("shp_b", [(2, 20)])] };
        var model = Model(Grid(Cloth), Grid(), cloth, Grid());
        var (_, now, stats, _) = Run(model);
        Assert.True(stats.Added > 0);
        Assert.Equal(2, SkinSeamMeasure.Read(now).Count(s => s.Pos.Length > 20));
        var (a, b) = (SkinSeamMeasure.Read(model, m => m == Cloth), SkinSeamMeasure.Read(now, m => m == Cloth));
        Assert.Equal(2, b.Count);
        foreach (var (x, y) in a.Zip(b))
        {
            Assert.Equal(x.Pos, y.Pos);
            Assert.Equal(x.Normal, y.Normal);
            Assert.Equal(x.Uv, y.Uv);
            Assert.Equal(x.Binormal, y.Binormal);
            Assert.Equal(x.Slots, y.Slots);
        }
        Assert.Equal((2, 20), ((int)SecondSkinWriter.Parse(now).Shapes["shp_b"].Single().Values[0].Base, (int)SecondSkinWriter.Parse(now).Shapes["shp_b"].Single().Values[0].Replace));

        // Every stream still starts on the boundary it did.
        var (p, q) = (SecondSkinWriter.Parse(model), SecondSkinWriter.Parse(now));
        for (int m = 0; m < 4; m++)
            for (int j = 0; j < 2; j++)
                Assert.Equal(U32(model, p.MeshStart + m * 36 + 20 + j * 4) % 16, U32(now, q.MeshStart + m * 36 + 20 + j * 4) % 16);
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-12")]
    public void No_tangents_and_half_uvs_still_split()
    {
        var (_, now, stats, _) = Run(Model(Grid() with { Binormals = null, HalfUv = true }));
        Assert.True(stats is { Added: > 0, Relit: 0, Left: 0 }, stats.ToString());
        Assert.True(LongestUvEdge(SkinSeamMeasure.Read(now).Single()) < 0.1f);
        (_, now, stats, _) = Run(Model(Grid() with { HalfUv = true }));
        Assert.True(stats.Added > 0);
        AssertLitAlongItsUvs(SkinSeamMeasure.Read(now).Single());
    }

    [Fact]
    [Trait("Plan", "EDGE-gen3-skin-seams-16")]
    public void Leftover_level_slots_are_zeroed_when_the_file_grows()
    {
        var (_, now, stats, _) = Run(Model(Grid()), damage: m =>
        {
            m = (byte[])m.Clone();
            for (int l = 1; l < 3; l++) { W32(m, 16 + l * 4, (uint)m.Length); W32(m, 28 + l * 4, (uint)m.Length); }
            return m;
        });
        Assert.True(stats.Added > 0);
        for (int l = 1; l < 3; l++)
            foreach (int field in new[] { 16, 28, 40, 52 }) Assert.Equal(0u, U32(now, field + l * 4));
        var src = SecondSkinWriter.Parse(now);
        Assert.Equal(U32(now, 40), U32(now, src.LodStart + 44));
        Assert.Equal(U32(now, 28), U32(now, src.LodStart + 56));
        Assert.Equal(U32(now, 16) + U32(now, 40), U32(now, 28));
    }
}
