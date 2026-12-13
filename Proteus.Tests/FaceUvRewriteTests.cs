using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// <see cref="FaceUvRewriter.RewriteFaceUv0"/> — moving a FACE model's uv0 into the doubled sheet layout,
/// in place, so the character's own face samples an un-mirrored texture and asymmetric makeup survives.
/// <para/>
/// The alternative it replaces is a second-skin shell, which cannot carry a face: a shell is emitted with
/// its shape block zeroed, so it is a frozen duplicate of the head riding a millimetre proud of a face that
/// is still blinking underneath.
/// <para/>
/// These assert the BYTE behaviour, which is the half no in-game look can check: that nothing but uv0 moves,
/// that every LOD is converted or none is, and that anything the walk cannot vouch for refuses outright
/// rather than leaving a half-converted face.
/// </summary>
public class FaceUvRewriteTests
{
    private const string FaceMat = "mt_c1401f0001_fac_a.mtrl";
    private const string OtherMat = "mt_c1401f0001_etc_a.mtrl";

    /// <summary>SyntheticModel's vertex layout: position float3 at 0, uv0 float2 at 12.</summary>
    private const int Stride = 20, UvAt = 12;

    private static UVRemapService.UvConversion Convert()
        => new UVRemapService(Substitute.For<IPluginLog>(), ".")
            .UvConverter(UVRemapService.FaceSpace, UVRemapService.FaceSplitSpace, unmirror: true)!;

    private static Func<string, bool> KeepFace() => n => n.TrimStart('/').Equals(FaceMat, StringComparison.OrdinalIgnoreCase);

    private static int VertexBase(byte[] mdl) => (int)BitConverter.ToUInt32(mdl, 16);
    private static int VertexCount(byte[] mdl) => (int)BitConverter.ToUInt32(mdl, 40) / Stride;
    private static float X(byte[] mdl, int i) => BitConverter.ToSingle(mdl, VertexBase(mdl) + i * Stride);
    private static float U(byte[] mdl, int i) => BitConverter.ToSingle(mdl, VertexBase(mdl) + i * Stride + UvAt);
    private static float V(byte[] mdl, int i) => BitConverter.ToSingle(mdl, VertexBase(mdl) + i * Stride + UvAt + 4);

    private static void SetX(byte[] mdl, int i, float x)
        => BitConverter.GetBytes(x).CopyTo(mdl, VertexBase(mdl) + i * Stride);
    private static void SetUv(byte[] mdl, int i, float u, float v)
    {
        BitConverter.GetBytes(u).CopyTo(mdl, VertexBase(mdl) + i * Stride + UvAt);
        BitConverter.GetBytes(v).CopyTo(mdl, VertexBase(mdl) + i * Stride + UvAt + 4);
    }

    /// <summary>
    /// One face mesh of two triangles: the first on the +X side, the second mirrored onto -X, both painted
    /// at the same UV — which is exactly what a mirrored face layout means and what the rewrite has to undo.
    /// </summary>
    private static byte[] MirroredFace(float u = 0.3f, float v = 0.6f)
    {
        var mdl = SyntheticModel.Build([], new SyntheticModel.Mesh(FaceMat, new SyntheticModel.Sub(0, Islands: 2)));
        for (int i = 0; i < 6; i++)
        {
            // Triangle 0 (vertices 0-2) keeps its +X positions; triangle 1 (3-5) is its mirror.
            if (i >= 3) SetX(mdl, i, -X(mdl, i - 3));
            SetUv(mdl, i, u, v);
        }
        return mdl;
    }

    [Fact]
    public void The_two_sides_land_in_opposite_halves()
    {
        var mdl = MirroredFace();
        var got = FaceUvRewriter.RewriteFaceUv0(mdl, KeepFace(), Convert(), out var stats);

        Assert.NotNull(got);
        Assert.Equal(6, stats.VerticesWritten);
        Assert.Equal(1, stats.MeshesTouched);
        Assert.Equal(1, stats.LodsTouched);
        Assert.Equal(0, stats.Unsided);

        for (int i = 0; i < 3; i++)
        {
            Assert.True(U(got!, i) >= 0.5f, $"+X vertex {i} landed at {U(got!, i)}");
            Assert.True(U(got!, i + 3) <= 0.5f, $"-X vertex {i + 3} landed at {U(got!, i + 3)}");
            // Reflections about the middle of the sheet — the property that gives a one-sided mark
            // somewhere to live.
            Assert.Equal(1f, U(got!, i) + U(got!, i + 3), 5);
            Assert.Equal(0.6f, V(got!, i), 5);   // v is never touched
        }
    }

    /// <summary>
    /// The strongest single guarantee here: the file is the same length and every byte that moved is inside
    /// a uv0 field. Positions, normals, indices, every table and the whole header are untouched, which is
    /// what makes this safe to publish as the character's own face.
    /// </summary>
    [Fact]
    public void Only_uv0_bytes_move_and_the_length_is_unchanged()
    {
        var mdl = MirroredFace();
        var got = FaceUvRewriter.RewriteFaceUv0(mdl, KeepFace(), Convert(), out _)!;

        Assert.Equal(mdl.Length, got.Length);

        int vb = VertexBase(mdl), vc = VertexCount(mdl);
        for (int i = 0; i < mdl.Length; i++)
        {
            if (mdl[i] == got[i]) continue;
            int rel = i - vb;
            Assert.True(rel >= 0 && rel < vc * Stride, $"byte {i} changed outside the vertex buffer");
            int within = rel % Stride;
            Assert.True(within >= UvAt && within < UvAt + 8,
                $"byte {i} changed at offset {within} in its vertex — outside uv0");
        }
    }

    /// <summary>
    /// One model can carry more than one face material, and a rewrite converts only the meshes its filter
    /// names. So when two of them are doubled the filter has to cover BOTH — handling the second by reusing
    /// the first's rewrite would mark it doubled while its meshes still held vanilla UVs, and those meshes
    /// would then sample the wrong half of their own sheet.
    /// </summary>
    [Fact]
    public void A_filter_naming_two_materials_converts_both()
    {
        var mdl = SyntheticModel.Build([],
            new SyntheticModel.Mesh(FaceMat, new SyntheticModel.Sub(0)),
            new SyntheticModel.Mesh(OtherMat, new SyntheticModel.Sub(0)));
        for (int i = 0; i < 6; i++) SetUv(mdl, i, 0.4f, 0.2f);

        var leaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { FaceMat, OtherMat };
        var got = FaceUvRewriter.RewriteFaceUv0(mdl, SecondSkinWriter.KeepByLeaf(leaves), Convert(),
                                                  out var stats)!;

        Assert.Equal(2, stats.MeshesTouched);
        Assert.Equal(6, stats.VerticesWritten);
        for (int i = 0; i < 6; i++) Assert.NotEqual(0.4f, U(got, i));
    }

    /// <summary>A face model draws more than the face — eyes, lashes, brows. Only the targeted material's
    /// meshes may move, or the eyes would sample the doubled sheet with the face's coordinates.</summary>
    [Fact]
    public void Meshes_of_other_materials_are_left_alone()
    {
        var mdl = SyntheticModel.Build([],
            new SyntheticModel.Mesh(FaceMat, new SyntheticModel.Sub(0)),
            new SyntheticModel.Mesh(OtherMat, new SyntheticModel.Sub(0)));
        for (int i = 0; i < 6; i++) SetUv(mdl, i, 0.4f, 0.2f);

        var got = FaceUvRewriter.RewriteFaceUv0(mdl, KeepFace(), Convert(), out var stats)!;

        Assert.Equal(1, stats.MeshesTouched);
        Assert.Equal(3, stats.VerticesWritten);
        for (int i = 0; i < 3; i++) Assert.NotEqual(0.4f, U(got, i));          // the face mesh moved
        for (int i = 3; i < 6; i++) Assert.Equal(0.4f, U(got, i), 5);          // the other one did not
    }

    /// <summary>
    /// Every LOD, or none. A face that keeps vanilla UVs at LOD1 samples the doubled sheet with the wrong
    /// coordinates the moment the camera pulls back — and that is invisible in the mirror, where a character
    /// is always at LOD0.
    /// </summary>
    [Fact]
    public void Every_lod_is_converted()
    {
        var mdl = SyntheticModel.Build([],
            new SyntheticModel.Mesh(FaceMat, new SyntheticModel.Sub(0)),
            new SyntheticModel.Mesh(FaceMat, new SyntheticModel.Sub(0)));
        for (int i = 0; i < 6; i++) SetUv(mdl, i, 0.4f, 0.2f);

        // Hand mesh 1 to LOD1, sharing LOD0's buffers: mesh offsets are relative to their LOD's own base,
        // and both LODs' bases are the same buffer here, so every offset still resolves.
        int lodStart = LodStart(mdl);
        Write16(mdl, lodStart + 2, 1);                                   // LOD0: mesh 0 only
        Write16(mdl, lodStart + 60, 1);                                  // LOD1: mesh index 1
        Write16(mdl, lodStart + 62, 1);                                  // LOD1: one mesh
        Write32(mdl, 16 + 4, BitConverter.ToUInt32(mdl, 16));            // vertexOffset[1] = [0]
        Write32(mdl, 28 + 4, BitConverter.ToUInt32(mdl, 28));            // indexOffset[1]  = [0]
        Write32(mdl, 40 + 4, BitConverter.ToUInt32(mdl, 40));            // vertexBufferSize[1]

        var got = FaceUvRewriter.RewriteFaceUv0(mdl, KeepFace(), Convert(), out var stats)!;

        Assert.Equal(2, stats.LodsTouched);
        Assert.Equal(2, stats.MeshesTouched);
        Assert.Equal(6, stats.VerticesWritten);
        for (int i = 0; i < 6; i++) Assert.NotEqual(0.4f, U(got, i));
    }

    /// <summary>No matching mesh is not a failure — it is a model this overlay does not paint. The caller
    /// falls back to folding the sheet, so it must be able to tell that from a rewrite.</summary>
    [Fact]
    public void No_matching_mesh_returns_null()
    {
        var mdl = SyntheticModel.Build([], new SyntheticModel.Mesh(OtherMat, new SyntheticModel.Sub(0)));
        Assert.Null(FaceUvRewriter.RewriteFaceUv0(mdl, KeepFace(), Convert(), out var stats));
        Assert.Equal(0, stats.VerticesWritten);
    }

    /// <summary>
    /// A uv0 type the writer cannot encode refuses the WHOLE model, not just that mesh. Half a converted
    /// face is worse than none: the converted half would sample the doubled sheet while the rest reads it
    /// at vanilla coordinates.
    /// </summary>
    [Fact]
    public void An_unwritable_uv_type_refuses_the_model()
    {
        var mdl = MirroredFace();
        // Declaration slot 1 is uv0 (see SyntheticModel); byte 2 of an element is its type. 9 = Short2n,
        // which ReadTyped decodes and WriteUv0 will not write.
        mdl[0x44 + 1 * 8 + 2] = 9;
        Assert.Null(FaceUvRewriter.RewriteFaceUv0(mdl, KeepFace(), Convert(), out _));
    }

    /// <summary>
    /// A vertex buffer too short for the elements it declares refuses the whole model. The bound is the
    /// element's OWN width — a blanket would refuse an ordinary tightly packed buffer, whose last element
    /// ends exactly where the buffer does, and the fixture below is exactly that shape one byte short.
    /// </summary>
    [Fact]
    public void A_vertex_buffer_too_short_for_its_elements_refuses_the_model()
    {
        var whole = MirroredFace();
        Assert.NotNull(FaceUvRewriter.RewriteFaceUv0(whole, KeepFace(), Convert(), out _));

        var truncated = MirroredFace();
        // vertexBufferSize[0] at 0x28: one byte less than the last uv0 needs.
        Write32(truncated, 40, (uint)(VertexCount(truncated) * Stride - 1));
        Assert.Null(FaceUvRewriter.RewriteFaceUv0(truncated, KeepFace(), Convert(), out _));
    }

    /// <summary>
    /// The affine reads u as a position in the [0,1] sheet, so a mesh tiled outside it would be sent
    /// somewhere this has no business sending the player's own face. Refused, and the sheet is folded
    /// instead.
    /// </summary>
    // [AC-skin-uv-tiles-5]
    [Fact]
    [Trait("Plan", "AC-skin-uv-tiles-5")]
    public void A_mesh_outside_the_uv_tile_refuses_the_model()
    {
        var mdl = MirroredFace();
        SetUv(mdl, 2, 3.25f, 0.5f);
        Assert.Null(FaceUvRewriter.RewriteFaceUv0(mdl, KeepFace(), Convert(), out _));
    }

    /// <summary>
    /// A vertex whose triangles disagree about its side keeps the documented +X default rather than being
    /// overruled, and a vertex NO triangle names — a morph replacement, which is how every facial expression
    /// is delivered — is placed by its own X instead of silently taking that default.
    /// </summary>
    [Fact]
    public void A_vertex_no_triangle_names_is_placed_by_its_own_x()
    {
        var mdl = MirroredFace();
        // Vertices 3-5 are the -X triangle. Move the LAST one somewhere no triangle references it: the
        // index buffer still names it, so instead make a NEW unreferenced vertex by pointing the triangle's
        // third slot at vertex 3 and leaving 5 orphaned on the -X side.
        int ib = (int)BitConverter.ToUInt32(mdl, 28);
        Write16(mdl, ib + 5 * 2, 3);

        var got = FaceUvRewriter.RewriteFaceUv0(mdl, KeepFace(), Convert(), out var stats)!;

        Assert.Equal(0, stats.Unsided);
        Assert.True(X(mdl, 5) < 0f);
        Assert.True(U(got, 5) <= 0.5f, $"an orphaned -X vertex landed at {U(got, 5)}");
    }

    // ── a garment's own skin laid out across UV tiles (skin-uv-tiles) ──

    private const string SkinMat = "mt_c0201b0001_bibo.mtrl";

    private static Func<string, bool> KeepSkin() => n => n.TrimStart('/').Equals(SkinMat, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A stand-in for a transfer-map converter: like <see cref="UVRemapService"/>'s lookup it CLAMPS u and v to the
    /// sheet before reading, so a vertex handed to it off the tile lands at the sheet's edge, exactly the tear the game
    /// showed. The map itself is non-linear, so a wrong tile cannot pass by luck. Records every input, in call order.
    /// </summary>
    private sealed class ClampingMap
    {
        internal readonly List<(float U, float V)> Seen = [];
        internal Func<float, float, bool>? Unplaceable;

        internal (float U, float V)? Convert(float u, float v, int side)
        {
            Seen.Add((u, v));
            if (Unplaceable?.Invoke(u, v) == true) return null;
            u = Math.Clamp(u, 0f, 1f);
            v = Math.Clamp(v, 0f, 1f);
            return (0.2f + 0.6f * u * u, 1f - 0.9f * v);
        }
    }

    /// <summary>One skin mesh of <paramref name="tris"/>.Length triangles, each over its own three vertices, at these
    /// uvs (one triangle = one island).</summary>
    private static byte[] Skin(params ((float U, float V) A, (float U, float V) B, (float U, float V) C)[] tris)
    {
        var mdl = SyntheticModel.Build([], new SyntheticModel.Mesh(SkinMat, new SyntheticModel.Sub(0, Islands: tris.Length)));
        for (int t = 0; t < tris.Length; t++)
        {
            SetUv(mdl, t * 3, tris[t].A.U, tris[t].A.V);
            SetUv(mdl, t * 3 + 1, tris[t].B.U, tris[t].B.V);
            SetUv(mdl, t * 3 + 2, tris[t].C.U, tris[t].C.V);
        }
        return mdl;
    }

    private static readonly ((float, float), (float, float), (float, float)) Upper = ((0.3f, 0.2f), (0.4f, 0.3f), (0.35f, 0.4f));
    private static readonly ((float, float), (float, float), (float, float)) Lower = ((0.3f, -0.8f), (0.4f, -0.7f), (0.35f, -0.6f));

    private static float Frac(float f) => f - MathF.Floor(f);

    // [AC-skin-uv-tiles-1]
    [Fact]
    [Trait("Plan", "AC-skin-uv-tiles-1")]
    public void A_skin_in_two_v_tiles_converts_like_the_same_skin_in_one()
    {
        var mapX = new ClampingMap();
        var mapY = new ClampingMap();
        var x = FaceUvRewriter.RewriteFaceUv0(Skin(Upper, Lower), KeepSkin(), mapX.Convert, out _, tiled: true)!;
        var y = FaceUvRewriter.RewriteFaceUv0(Skin(Upper, Upper), KeepSkin(), mapY.Convert, out _, tiled: true)!;

        for (int i = 0; i < 6; i++)
        {
            Assert.Equal(Frac(U(y, i)), Frac(U(x, i)), 5);
            Assert.Equal(Frac(V(y, i)), Frac(V(x, i)), 5);
        }
        for (int i = 3; i < 6; i++) Assert.InRange(V(x, i), -1f, 0f);   // the lower island stays in its own tile
        for (int i = 0; i < 3; i++) Assert.InRange(V(x, i), 0f, 1f);
        Assert.All(mapX.Seen, p => Assert.InRange(p.V, -0.01f, 1.01f));
    }

    // [AC-skin-uv-tiles-2]
    [Fact]
    [Trait("Plan", "AC-skin-uv-tiles-2")]
    public void A_skin_straddling_u_tiles_is_converted_not_refused()
    {
        var right = ((1.3f, 0.5f), (1.4f, 0.6f), (1.5f, 0.55f));
        var left = ((0.3f, 0.5f), (0.4f, 0.6f), (0.5f, 0.55f));
        var x = FaceUvRewriter.RewriteFaceUv0(Skin(Upper, right), KeepSkin(), new ClampingMap().Convert, out _, tiled: true);
        var y = FaceUvRewriter.RewriteFaceUv0(Skin(Upper, left), KeepSkin(), new ClampingMap().Convert, out _, tiled: true)!;

        Assert.NotNull(x);
        for (int i = 0; i < 6; i++) Assert.Equal(Frac(U(y, i)), Frac(U(x!, i)), 5);
        for (int i = 3; i < 6; i++) Assert.InRange(U(x!, i), 1f, 2f);
        for (int i = 0; i < 3; i++) Assert.InRange(U(x!, i), 0f, 1f);
    }

    // [AC-skin-uv-tiles-3] [EDGE-skin-uv-tiles-8]
    [Fact]
    [Trait("Plan", "AC-skin-uv-tiles-3")]
    [Trait("Plan", "EDGE-skin-uv-tiles-8")]
    public void A_skin_in_one_tile_is_rewritten_exactly_as_before()
    {
        // Wholly in v -1..0, with a vertex on each end of the tile: the per-mesh shift reads v 0 as 1.0 and v -1 as 0.
        var below = Skin(((0.3f, -1f), (0.4f, -0.5f), (0.35f, 0f)), ((0.2f, -0.7f), (0.3f, -0.2f), (0.25f, -0.4f)));
        var inTile = Skin(Upper, ((0.5f, 0.6f), (0.6f, 0.7f), (0.55f, 0.9f)));
        foreach (var (mdl, vShift) in new[] { (below, -1f), (inTile, 0f) })
        {
            var map = new ClampingMap();
            var got = FaceUvRewriter.RewriteFaceUv0(mdl, KeepSkin(), map.Convert, out _, tiled: true)!;
            var model = new ClampingMap();
            for (int i = 0; i < 6; i++)
            {
                var r = model.Convert(U(mdl, i), V(mdl, i) - vShift, 0)!.Value;
                Assert.Equal(Math.Clamp(r.U, 0f, 1f), U(got, i));
                Assert.Equal(r.V + vShift, V(got, i));
            }
        }
    }

    // [AC-skin-uv-tiles-4]
    [Fact]
    [Trait("Plan", "AC-skin-uv-tiles-4")]
    public void A_straddling_mesh_is_named_in_the_log()
    {
        var lines = new List<string>();
        FaceUvRewriter.RewriteFaceUv0(Skin(Upper, Lower), KeepSkin(), new ClampingMap().Convert, out _, lines.Add, tiled: true);
        var named = Assert.Single(lines, l => l.Contains("lies across UV tiles"));
        Assert.Contains("mesh 0", named);
        Assert.Contains("1 island(s) converted in their own tile, 0 crossing a tile line", named);

        lines.Clear();
        FaceUvRewriter.RewriteFaceUv0(Skin(Upper, Upper), KeepSkin(), new ClampingMap().Convert, out _, lines.Add, tiled: true);
        Assert.DoesNotContain(lines, l => l.Contains("lies across UV tiles"));
    }

    // [EDGE-skin-uv-tiles-1]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-1")]
    public void A_lower_island_vertex_just_below_the_tile_line_reads_its_own_tile()
    {
        var map = new ClampingMap();
        var got = FaceUvRewriter.RewriteFaceUv0(Skin(Upper, ((0.3f, -0.6f), (0.4f, -0.3f), (0.35f, -0.005f))), KeepSkin(),
                                                map.Convert, out _, tiled: true)!;
        Assert.Equal(0.995f, map.Seen[5].V, 5);
        for (int i = 3; i < 6; i++) Assert.InRange(V(got, i), -1f, 0f);
    }

    // [EDGE-skin-uv-tiles-2]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-2")]
    public void A_tile0_islands_rounding_below_zero_stays_in_tile0()
    {
        var map = new ClampingMap();
        var got = FaceUvRewriter.RewriteFaceUv0(Skin(((0.3f, -0.0001f), (0.4f, 0.2f), (0.35f, 0.4f)), Lower), KeepSkin(),
                                                map.Convert, out _, tiled: true)!;
        Assert.Equal(-0.0001f, map.Seen[0].V);
        for (int i = 0; i < 3; i++) Assert.InRange(V(got, i), 0f, 1f);
    }

    // [EDGE-skin-uv-tiles-4]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-4")]
    public void An_island_crossing_a_tile_line_is_converted_counted_and_logged()
    {
        var map = new ClampingMap();
        var lines = new List<string>();
        var got = FaceUvRewriter.RewriteFaceUv0(Skin(((0.3f, 0.5f), (0.4f, 0.6f), (0.35f, 0.7f)),
                                                     ((0.3f, -0.3f), (0.4f, 0.2f), (0.35f, 0f))),
                                                KeepSkin(), map.Convert, out _, lines.Add, tiled: true);
        Assert.NotNull(got);
        Assert.Equal(-0.3f, map.Seen[3].V);   // shift 0: read as authored, clamped at the edge (the known exception)
        Assert.Contains(lines, l => l.Contains("1 island(s) cross a tile line"));
    }

    /// <summary>An island crossing a U tile line has no tile to be read in, and the affine would pin its far side to the
    /// sheet's edge: the model is refused, so the skin stays as authored — what such a mesh always got.</summary>
    // [EDGE-skin-uv-tiles-4]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-4")]
    public void An_island_crossing_a_u_tile_line_refuses_the_model()
    {
        var lines = new List<string>();
        var got = FaceUvRewriter.RewriteFaceUv0(Skin(Upper, ((0.8f, 0.5f), (1.3f, 0.6f), (1.0f, 0.7f))), KeepSkin(),
                                                new ClampingMap().Convert, out _, lines.Add, tiled: true);
        Assert.Null(got);
        Assert.Contains(lines, l => l.Contains("1 island(s) cross a U tile line"));
    }

    // [EDGE-skin-uv-tiles-5]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-5")]
    public void A_morph_replacement_near_the_tile_line_takes_its_bases_tile()
    {
        // Triangle 0 in tile 0, triangle 1 (vertices 3-5) in tile -1 up to v -0.005; vertex 6 is a spare a shape key
        // swaps in for vertex 5, at the same uv. No triangle names it.
        var mesh = new SyntheticModel.Mesh(SkinMat, new SyntheticModel.Sub(0, Islands: 2)) { Spares = 1 };
        var mdl = SyntheticModel.Build([], [mesh], SyntheticModel.V6, [new SyntheticModel.Shape("shp_a", 0, [(5, 6)])]);
        SetUv(mdl, 0, 0.3f, 0.2f); SetUv(mdl, 1, 0.4f, 0.3f); SetUv(mdl, 2, 0.35f, 0.4f);
        SetUv(mdl, 3, 0.3f, -0.8f); SetUv(mdl, 4, 0.4f, -0.5f); SetUv(mdl, 5, 0.35f, -0.005f);
        SetUv(mdl, 6, 0.35f, -0.005f);

        var map = new ClampingMap();
        var got = FaceUvRewriter.RewriteFaceUv0(mdl, KeepSkin(), map.Convert, out _, tiled: true)!;

        Assert.Equal(0.995f, map.Seen[6].V, 5);
        Assert.InRange(V(got, 6), -1f, 0f);
        Assert.Equal(V(got, 5), V(got, 6));
    }

    // [EDGE-skin-uv-tiles-6]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-6")]
    public void A_lod1_orphan_just_below_zero_stays_in_tile0()
    {
        var mdl = SyntheticModel.Build([],
            new SyntheticModel.Mesh(SkinMat, new SyntheticModel.Sub(0)),
            new SyntheticModel.Mesh(SkinMat, new SyntheticModel.Sub(0, Islands: 2)));
        HandSecondMeshToLod1(mdl);
        SetUv(mdl, 0, 0.3f, 0.2f); SetUv(mdl, 1, 0.4f, 0.3f); SetUv(mdl, 2, 0.35f, 0.4f);
        // LOD1's mesh: vertices 3-8. Triangle B (7-8, plus 6 rewired below) is in tile -1; vertex 8 is orphaned.
        SetUv(mdl, 3, 0.3f, 0.2f); SetUv(mdl, 4, 0.4f, 0.3f); SetUv(mdl, 5, 0.35f, 0.4f);
        SetUv(mdl, 6, 0.3f, -0.8f); SetUv(mdl, 7, 0.4f, -0.7f); SetUv(mdl, 8, 0.35f, -0.0001f);
        int ib = (int)BitConverter.ToUInt32(mdl, 28);
        Write16(mdl, ib + (3 + 5) * 2, 3);     // mesh 1's last index slot names its vertex 3, leaving its vertex 5 alone

        var map = new ClampingMap();
        var got = FaceUvRewriter.RewriteFaceUv0(mdl, KeepSkin(), map.Convert, out _, tiled: true)!;

        Assert.Equal(-0.0001f, map.Seen[3 + 5].V);
        Assert.InRange(V(got, 8), 0f, 1f);
    }

    // [EDGE-skin-uv-tiles-7]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-7")]
    public void Only_the_straddling_axis_is_retiled()
    {
        var mdl = Skin(((1.2f, 0.2f), (1.3f, 0.3f), (1.4f, 0.4f)), ((1.3f, -0.8f), (1.4f, -0.7f), (1.5f, -0.6f)));
        var got = FaceUvRewriter.RewriteFaceUv0(mdl, KeepSkin(), new ClampingMap().Convert, out _, tiled: true)!;
        var model = new ClampingMap();
        for (int i = 0; i < 6; i++)
        {
            var r = model.Convert(U(mdl, i) - 1f, 0.5f, 0)!.Value;
            Assert.Equal(Math.Clamp(r.U, 0f, 1f) + 1f, U(got, i));
        }
    }

    // [EDGE-skin-uv-tiles-9]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-9")]
    public void A_face_is_never_retiled()
    {
        var mdl = SyntheticModel.Build([], new SyntheticModel.Mesh(FaceMat, new SyntheticModel.Sub(0, Islands: 2)));
        SetUv(mdl, 0, 0.3f, 0.2f); SetUv(mdl, 1, 0.4f, 0.3f); SetUv(mdl, 2, 0.35f, 0.4f);
        SetUv(mdl, 3, 0.3f, -0.8f); SetUv(mdl, 4, 0.4f, -0.7f); SetUv(mdl, 5, 0.35f, -0.6f);
        var map = new ClampingMap();
        var lines = new List<string>();
        FaceUvRewriter.RewriteFaceUv0(mdl, KeepFace(), map.Convert, out _, lines.Add);
        Assert.Equal(-0.8f, map.Seen[3].V);
        Assert.DoesNotContain(lines, l => l.Contains("lies across UV tiles"));
    }

    // [EDGE-skin-uv-tiles-10]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-10")]
    public void An_unplaceable_vertex_in_a_retiled_island_keeps_its_authored_uv()
    {
        var mdl = Skin(Upper, Lower);
        var map = new ClampingMap { Unplaceable = (u, _) => MathF.Abs(u - 0.4f) < 1e-6f };
        var got = FaceUvRewriter.RewriteFaceUv0(mdl, KeepSkin(), map.Convert, out _, tiled: true)!;
        Assert.Equal(0.4f, U(got, 4));
        Assert.Equal(-0.7f, V(got, 4));
    }

    // [EDGE-skin-uv-tiles-11]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-11")]
    public void Every_lod_is_retiled()
    {
        byte[] Two(bool lowerInTileMinus1)
        {
            var mdl = SyntheticModel.Build([],
                new SyntheticModel.Mesh(SkinMat, new SyntheticModel.Sub(0, Islands: 2)),
                new SyntheticModel.Mesh(SkinMat, new SyntheticModel.Sub(0, Islands: 2)));
            HandSecondMeshToLod1(mdl);
            float d = lowerInTileMinus1 ? 0f : 1f;
            for (int m = 0; m < 2; m++)
            {
                int o = m * 6;
                SetUv(mdl, o, 0.3f, 0.2f); SetUv(mdl, o + 1, 0.4f, 0.3f); SetUv(mdl, o + 2, 0.35f, 0.4f);
                SetUv(mdl, o + 3, 0.3f, -0.8f + d); SetUv(mdl, o + 4, 0.4f, -0.7f + d); SetUv(mdl, o + 5, 0.35f, -0.6f + d);
            }
            return mdl;
        }
        var x = FaceUvRewriter.RewriteFaceUv0(Two(true), KeepSkin(), new ClampingMap().Convert, out var stats, tiled: true)!;
        var y = FaceUvRewriter.RewriteFaceUv0(Two(false), KeepSkin(), new ClampingMap().Convert, out _, tiled: true)!;
        Assert.Equal(2, stats.LodsTouched);
        for (int i = 0; i < 12; i++) Assert.Equal(Frac(V(y, i)), Frac(V(x, i)), 5);
        foreach (int i in new[] { 3, 4, 5, 9, 10, 11 }) Assert.InRange(V(x, i), -1f, 0f);
    }

    // [EDGE-skin-uv-tiles-12]
    [Fact]
    [Trait("Plan", "EDGE-skin-uv-tiles-12")]
    public void A_straddling_mesh_with_an_out_of_range_index_does_not_throw()
    {
        var mdl = Skin(Upper, Lower);
        int ib = (int)BitConverter.ToUInt32(mdl, 28);
        Write16(mdl, ib + 4 * 2, 6 + 5);
        var ex = Record.Exception(() => FaceUvRewriter.RewriteFaceUv0(mdl, KeepSkin(), new ClampingMap().Convert, out _,
                                                                       tiled: true));
        Assert.Null(ex);
    }

    /// <summary>As <see cref="Every_lod_is_converted"/>: mesh 1 becomes LOD1's only mesh, sharing LOD0's buffers.</summary>
    private static void HandSecondMeshToLod1(byte[] mdl)
    {
        int lodStart = LodStart(mdl);
        Write16(mdl, lodStart + 2, 1);
        Write16(mdl, lodStart + 60, 1);
        Write16(mdl, lodStart + 62, 1);
        Write32(mdl, 16 + 4, BitConverter.ToUInt32(mdl, 16));
        Write32(mdl, 28 + 4, BitConverter.ToUInt32(mdl, 28));
        Write32(mdl, 40 + 4, BitConverter.ToUInt32(mdl, 40));
    }

    private static int LodStart(byte[] mdl)
    {
        // Mirrors Parse: declarations, then the string block, then the 56-byte model header, then the LODs.
        int declCount = BitConverter.ToUInt16(mdl, 12);
        int declEnd = 0x44 + declCount * 17 * 8;
        uint strSize = BitConverter.ToUInt32(mdl, declEnd + 4);
        int mh = declEnd + 8 + (int)strSize;
        return mh + 56 + BitConverter.ToUInt16(mdl, mh + 24) * 32;   // elemCount * 32
    }

    private static void Write16(byte[] a, int at, ushort v) => BitConverter.GetBytes(v).CopyTo(a, at);
    private static void Write32(byte[] a, int at, uint v) => BitConverter.GetBytes(v).CopyTo(a, at);
}
