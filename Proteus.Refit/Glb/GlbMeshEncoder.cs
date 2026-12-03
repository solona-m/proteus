using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using SharpGLTF.Materials;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace Proteus.Refit.Glb;

/// <summary>One triangle corner, as the scene writer keeps it: position, unit normal, first UV set.</summary>
internal readonly record struct GlbCorner(Vector3 P, Vector3 N, Vector2 T);

/// <summary>
/// The garment's triangles grouped by material and gear item (content-equal builders on the same item share a group;
/// on two items they are two groups, KAN-42), in first-use order: what to store, filled by <see cref="GlbSceneWriter"/>
/// and written by <see cref="GlbMeshEncoder"/>.
/// </summary>
internal sealed class GlbGeometry
{
    private readonly Dictionary<(MaterialBuilder Material, GlbGearItem? Item), int> index = new(GroupKey.Comparer);

    public List<(MaterialBuilder Material, GlbGearItem? Item, List<GlbCorner> Corners)> Groups { get; } = [];

    /// <summary>The corner list of (<paramref name="material"/>, <paramref name="item"/>)'s group (created on first use):
    /// looked up once per piece, since a content-equal lookup hashes the whole material.</summary>
    public List<GlbCorner> For(MaterialBuilder material, GlbGearItem? item)
    {
        if (!index.TryGetValue((material, item), out int i))
        {
            index[(material, item)] = i = Groups.Count;
            Groups.Add((material, item, []));
        }
        return Groups[i].Corners;
    }
}

/// <summary>A (material, item) key: the material by content, the item by value.</summary>
internal static class GroupKey
{
    public static readonly IEqualityComparer<(MaterialBuilder Material, GlbGearItem? Item)> Comparer = new KeyComparer();

    private sealed class KeyComparer : IEqualityComparer<(MaterialBuilder Material, GlbGearItem? Item)>
    {
        public bool Equals((MaterialBuilder Material, GlbGearItem? Item) x, (MaterialBuilder Material, GlbGearItem? Item) y)
            => Equals(x.Item, y.Item) && MaterialBuilder.ContentComparer.Equals(x.Material, y.Material);

        public int GetHashCode((MaterialBuilder Material, GlbGearItem? Item) k)
            => HashCode.Combine(MaterialBuilder.ContentComparer.GetHashCode(k.Material), k.Item);
    }
}

/// <summary>
/// How the geometry is stored (glb-quantize): KHR_mesh_quantization where it is exact enough, 16-bit indices.
/// <list type="bullet">
/// <item>POSITION: normalized SHORT VEC3 around the bounding-box centre <c>c</c>, scaled by the largest half-extent
/// <c>s</c> (uniform); the mesh's node carries <c>scale = s</c>, <c>translation = c</c>, so a viewer computes
/// <c>c + s·q/32767</c> (error ≤ s/65534 per axis). Past <see cref="MaxHalfExtent"/> it stays float32 with an
/// identity node. The error bound is per axis.</item>
/// <item>NORMAL: normalized BYTE VEC3 (≤ ~0.4°).</item>
/// <item>TEXCOORD_0, per material: normalized USHORT when every UV is in [0,1], normalized SHORT in [−1,1], float
/// otherwise (FFXIV tiles past 1); values within half a step outside a range are clamped into it.</item>
/// <item>Indices: uint16. A material over <see cref="MaxPrimitiveVertices"/> unique vertices is split, triangle order
/// kept, into consecutive primitives on the same glTF material.</item>
/// </list>
/// Each primitive's vertices are interleaved [POSITION | pad | TEXCOORD_0 | NORMAL | pad], every element 4-byte
/// aligned with zero padding. SharpGLTF 1.0.7 writes no bounds for SHORT positions, so <see cref="Write"/> returns
/// every POSITION accessor's min/max for <see cref="GlbBoundsPatch"/>.
/// </summary>
internal static class GlbMeshEncoder
{
    /// <summary>The largest half-extent quantized: s/65534 ≤ 0.1 mm per axis.</summary>
    internal const double MaxHalfExtent = 6.5534;
    internal const int MaxPrimitiveVertices = 65_535;

    private enum UvKind { UShort, Short, Float }

    /// <summary>
    /// The geometry into <paramref name="root"/>: one scene, one node, one mesh. Returns POSITION min/max by accessor
    /// index: raw integers when quantized, metres otherwise. <paramref name="floatGeometry"/> (a test seam) stores
    /// every attribute as float32 and every index as uint32, through the same grouping, order and chunking.
    /// <paramref name="groupMaterial"/> gets each geometry group's glTF material index (one material per group).
    /// </summary>
    public static Dictionary<int, (double[] Min, double[] Max)> Write(ModelRoot root, GlbGeometry geometry, bool floatGeometry,
                                                                      out int[] groupMaterial)
    {
        groupMaterial = new int[geometry.Groups.Count];
        int group = 0;
        var bounds = new Dictionary<int, (double[] Min, double[] Max)>();
        double[] lo = [double.MaxValue, double.MaxValue, double.MaxValue], hi = [double.MinValue, double.MinValue, double.MinValue];
        foreach (var (_, _, corners) in geometry.Groups)
            foreach (var c in corners)
                for (int k = 0; k < 3; k++)
                {
                    double v = k == 0 ? c.P.X : k == 1 ? c.P.Y : c.P.Z;
                    lo[k] = Math.Min(lo[k], v); hi[k] = Math.Max(hi[k], v);
                }
        double sD = Math.Max((hi[0] - lo[0]) / 2, Math.Max((hi[1] - lo[1]) / 2, (hi[2] - lo[2]) / 2));
        if (!(sD > 0) || !double.IsFinite(sD)) sD = 1;
        bool quantize = !floatGeometry && sD <= MaxHalfExtent;
        var centre = new Vector3((float)((lo[0] + hi[0]) / 2), (float)((lo[1] + hi[1]) / 2), (float)((lo[2] + hi[2]) / 2));
        float s = (float)sD;

        var mesh = root.CreateMesh();
        // One glTF material per group: groups are already distinct by (content, item), and two items' content-equal
        // materials must stay two materials so each can be dyed alone (their images are still shared through UseImage).
        foreach (var (builder, _, corners) in geometry.Groups)
        {
            var material = root.CreateMaterial(builder);
            groupMaterial[group++] = material.LogicalIndex;
            var uvKind = floatGeometry ? UvKind.Float : Classify(corners);
            var layout = new Layout(quantize, uvKind, floatGeometry);
            foreach (var (vertices, indices) in Split(corners, c => Encode(layout, c, centre, s)))
                AddPrimitive(root, mesh, material, layout, vertices, indices, floatGeometry, bounds);
        }

        var scene = root.UseScene(0);
        root.DefaultScene = scene;
        var node = scene.CreateNode();
        node.Mesh = mesh;
        if (quantize)
            node.LocalTransform = new SharpGLTF.Transforms.AffineTransform(new Vector3(s), Quaternion.Identity, centre);
        return bounds;
    }

    /// <summary>The byte layout of one interleaved vertex.</summary>
    private sealed record Layout(bool QuantizedPosition, UvKind Uv, bool FloatNormal)
    {
        public int PositionSize => QuantizedPosition ? 8 : 12;   // SHORT×3 + 2 zero bytes
        public int UvSize => Uv == UvKind.Float ? 8 : 4;
        public int NormalSize => FloatNormal ? 12 : 4;            // BYTE×3 + 1 zero byte
        public int UvOffset => PositionSize;
        public int NormalOffset => PositionSize + UvSize;
        public int Stride => PositionSize + UvSize + NormalSize;
    }

    /// <summary>One corner's vertex bytes under <paramref name="layout"/>; equal bytes are one vertex.</summary>
    private static byte[] Encode(Layout layout, GlbCorner c, Vector3 centre, float s)
    {
        var v = new byte[layout.Stride];
        var span = v.AsSpan();
        if (layout.QuantizedPosition)
        {
            var q = (c.P - centre) / s;
            BitConverter.TryWriteBytes(span[0..], QuantizeSigned(q.X, 32767));
            BitConverter.TryWriteBytes(span[2..], QuantizeSigned(q.Y, 32767));
            BitConverter.TryWriteBytes(span[4..], QuantizeSigned(q.Z, 32767));
        }
        else
        {
            BitConverter.TryWriteBytes(span[0..], c.P.X);
            BitConverter.TryWriteBytes(span[4..], c.P.Y);
            BitConverter.TryWriteBytes(span[8..], c.P.Z);
        }
        var uv = span[layout.UvOffset..];
        switch (layout.Uv)
        {
            case UvKind.UShort:
                BitConverter.TryWriteBytes(uv[0..], QuantizeUnsigned(c.T.X));
                BitConverter.TryWriteBytes(uv[2..], QuantizeUnsigned(c.T.Y));
                break;
            case UvKind.Short:
                BitConverter.TryWriteBytes(uv[0..], QuantizeSigned(c.T.X, 32767));
                BitConverter.TryWriteBytes(uv[2..], QuantizeSigned(c.T.Y, 32767));
                break;
            default:
                BitConverter.TryWriteBytes(uv[0..], c.T.X);
                BitConverter.TryWriteBytes(uv[4..], c.T.Y);
                break;
        }
        var n = span[layout.NormalOffset..];
        if (layout.FloatNormal)
        {
            BitConverter.TryWriteBytes(n[0..], c.N.X);
            BitConverter.TryWriteBytes(n[4..], c.N.Y);
            BitConverter.TryWriteBytes(n[8..], c.N.Z);
        }
        else
        {
            n[0] = unchecked((byte)(sbyte)QuantizeSigned(c.N.X, 127));
            n[1] = unchecked((byte)(sbyte)QuantizeSigned(c.N.Y, 127));
            n[2] = unchecked((byte)(sbyte)QuantizeSigned(c.N.Z, 127));
        }
        return v;
    }

    /// <summary>Round-to-nearest of <paramref name="x"/> in [−1,1] to a signed normalized integer, clamped.</summary>
    internal static short QuantizeSigned(float x, int max)
        => (short)Math.Clamp((int)MathF.Round(x * max, MidpointRounding.AwayFromZero), -max, max);

    /// <summary>Round-to-nearest of <paramref name="x"/> in [0,1] to an unsigned normalized short, clamped.</summary>
    internal static ushort QuantizeUnsigned(float x)
        => (ushort)Math.Clamp((int)MathF.Round(x * 65535f, MidpointRounding.AwayFromZero), 0, 65535);

    /// <summary>The smallest exact UV type for every corner of one material (half a step of slack at the edges).</summary>
    private static UvKind Classify(List<GlbCorner> corners)
    {
        const float U = 0.5f / 65535f, S = 0.5f / 32767f;
        bool unsigned = true, signed = true;
        foreach (var c in corners)
        {
            float x = c.T.X, y = c.T.Y;
            if (x < -U || x > 1 + U || y < -U || y > 1 + U) unsigned = false;
            if (x < -1 - S || x > 1 + S || y < -1 - S || y > 1 + S) { signed = false; break; }
        }
        return unsigned ? UvKind.UShort : signed ? UvKind.Short : UvKind.Float;
    }

    /// <summary>
    /// One material's corners as primitives of at most <see cref="MaxPrimitiveVertices"/> unique vertices: triangles in
    /// order, a triangle whose new vertices would overflow the chunk starts the next one whole (its shared vertices are
    /// repeated there), and corners with equal encoded bytes share a vertex.
    /// </summary>
    private static IEnumerable<(List<byte[]> Vertices, List<int> Indices)> Split(List<GlbCorner> corners, Func<GlbCorner, byte[]> encode)
    {
        var vertices = new List<byte[]>();
        var indices = new List<int>();
        var seen = new Dictionary<byte[], int>(ByteKey.Instance);
        var slot = new int[3];
        for (int t = 0; t + 2 < corners.Count; t += 3)
        {
            var keys = new[] { encode(corners[t]), encode(corners[t + 1]), encode(corners[t + 2]) };
            int fresh = keys.Distinct(ByteKey.Instance).Count(k => !seen.ContainsKey(k));
            if (vertices.Count + fresh > MaxPrimitiveVertices)
            {
                yield return (vertices, indices);
                vertices = []; indices = []; seen = new Dictionary<byte[], int>(ByteKey.Instance);
            }
            for (int k = 0; k < 3; k++)
            {
                if (!seen.TryGetValue(keys[k], out slot[k]))
                {
                    seen[keys[k]] = slot[k] = vertices.Count;
                    vertices.Add(keys[k]);
                }
                indices.Add(slot[k]);
            }
        }
        if (indices.Count > 0) yield return (vertices, indices);
    }

    private static void AddPrimitive(ModelRoot root, Mesh mesh, Material material, Layout layout, List<byte[]> vertices,
                                     List<int> indices, bool floatGeometry, Dictionary<int, (double[] Min, double[] Max)> bounds)
    {
        int stride = layout.Stride;
        var vb = new byte[vertices.Count * stride];
        for (int i = 0; i < vertices.Count; i++) vertices[i].CopyTo(vb, i * stride);
        var view = root.UseBufferView(vb, 0, vb.Length, stride, BufferMode.ARRAY_BUFFER);

        var position = root.CreateAccessor();
        position.SetData(view, 0, vertices.Count, layout.QuantizedPosition
            ? new AttributeFormat(DimensionType.VEC3, EncodingType.SHORT, true)
            : new AttributeFormat(DimensionType.VEC3, EncodingType.FLOAT, false));
        var uv = root.CreateAccessor();
        uv.SetData(view, layout.UvOffset, vertices.Count, layout.Uv switch
        {
            UvKind.UShort => new AttributeFormat(DimensionType.VEC2, EncodingType.UNSIGNED_SHORT, true),
            UvKind.Short => new AttributeFormat(DimensionType.VEC2, EncodingType.SHORT, true),
            _ => new AttributeFormat(DimensionType.VEC2, EncodingType.FLOAT, false),
        });
        var normal = root.CreateAccessor();
        normal.SetData(view, layout.NormalOffset, vertices.Count, layout.FloatNormal
            ? new AttributeFormat(DimensionType.VEC3, EncodingType.FLOAT, false)
            : new AttributeFormat(DimensionType.VEC3, EncodingType.BYTE, true));

        // POSITION bounds: raw integer extremes when quantized (glTF's convention for normalized accessors), else metres.
        var min = new double[] { double.MaxValue, double.MaxValue, double.MaxValue };
        var max = new double[] { double.MinValue, double.MinValue, double.MinValue };
        foreach (var v in vertices)
            for (int k = 0; k < 3; k++)
            {
                double x = layout.QuantizedPosition ? BitConverter.ToInt16(v, k * 2) : BitConverter.ToSingle(v, k * 4);
                min[k] = Math.Min(min[k], x); max[k] = Math.Max(max[k], x);
            }
        bounds[position.LogicalIndex] = (min, max);

        bool wide = floatGeometry;
        var ib = new byte[indices.Count * (wide ? 4 : 2)];
        for (int i = 0; i < indices.Count; i++)
            if (wide) BitConverter.TryWriteBytes(ib.AsSpan(i * 4), (uint)indices[i]);
            else BitConverter.TryWriteBytes(ib.AsSpan(i * 2), (ushort)indices[i]);
        var iview = root.UseBufferView(ib, 0, ib.Length, 0, BufferMode.ELEMENT_ARRAY_BUFFER);
        var index = root.CreateAccessor();
        index.SetIndexData(iview, 0, indices.Count, wide ? IndexEncodingType.UNSIGNED_INT : IndexEncodingType.UNSIGNED_SHORT);

        var primitive = mesh.CreatePrimitive();
        primitive.SetVertexAccessor("POSITION", position);
        primitive.SetVertexAccessor("NORMAL", normal);
        primitive.SetVertexAccessor("TEXCOORD_0", uv);
        primitive.SetIndexAccessor(index);
        primitive.Material = material;
    }

    /// <summary>Byte arrays compared by content.</summary>
    private sealed class ByteKey : IEqualityComparer<byte[]>
    {
        public static readonly ByteKey Instance = new();
        public bool Equals(byte[]? x, byte[]? y) => x.AsSpan().SequenceEqual(y);
        public int GetHashCode(byte[] obj)
        {
            var h = new HashCode();
            h.AddBytes(obj);
            return h.ToHashCode();
        }
    }
}
