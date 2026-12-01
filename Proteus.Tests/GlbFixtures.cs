extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Proteus.Services;
using Xunit;
using Proteus.Services.Matcap;
using GlbCommand = RefitCli::Proteus.Refit.Glb.GlbCommand;
using GlbLimits = RefitCli::Proteus.Refit.Glb.GlbLimits;
using RefitProgram = RefitCli::Proteus.Refit.Program;

namespace Proteus.Tests;

/// <summary>
/// Garment packs for the <c>--glb</c> exporter, built in code: quads as models (<see cref="SyntheticModel.BuildSurface"/>),
/// materials with a real Dawntrail table (<see cref="SyntheticMatcapMod.Material"/>), uncompressed textures, and a
/// v4 manifest. Plus a reader for what comes out (<see cref="GlbFile"/>) and a runner for the command.
/// </summary>
internal static class GlbFixtures
{
    internal const uint SamplerDiffuse = 0x1E6FEF9Cu, SamplerNormal = 0x0C5EC1F1u, SamplerIndex = 0x565F8FD8u,
                        SamplerMask = 0x8A4E82B6u;

    internal const string TopModel = "chara/equipment/e9001/model/c0201e9001_top.mdl";
    internal const string TopMaterial = "/mt_c0201e9001_top_a.mtrl";
    internal const string TopMaterialPath = "chara/equipment/e9001/material/v0001/mt_c0201e9001_top_a.mtrl";
    internal const string NormalTex = "chara/equipment/e9001/texture/top_n.tex";
    internal const string IndexTex = "chara/equipment/e9001/texture/top_id.tex";
    internal const string DiffuseTex = "chara/equipment/e9001/texture/top_d.tex";

    /// <summary>One colour-table sub-row for <see cref="Material"/>.</summary>
    internal sealed record Row(Vector3 Diffuse, Vector3 Emissive = default, float Roughness = 0.5f, float Metalness = 0f,
                               float Field3 = 0f);

    /// <summary>A unit quad at x..x+1, y 0..1, facing +Z (counter-clockwise), uv 0..1.</summary>
    internal static SyntheticModel.SurfaceMesh Quad(string material, float x = 0f, uint mask = 0, bool flipNormals = false,
                                                    float z = 0f)
    {
        var n = flipNormals ? -Vector3.UnitZ : Vector3.UnitZ;
        return new SyntheticModel.SurfaceMesh(material,
            [new(x, 0, z), new(x + 1, 0, z), new(x + 1, 1, z), new(x, 1, z)],
            [n, n, n, n],
            [new(0, 1), new(1, 1), new(1, 0), new(0, 0)],
            [null, null, null, null],
            [(mask, [0, 1, 2, 0, 2, 3])]);
    }

    internal static byte[] Model(params SyntheticModel.SurfaceMesh[] meshes) => SyntheticModel.BuildSurface([], meshes);

    internal static byte[] Model(IReadOnlyList<string> attrs, params SyntheticModel.SurfaceMesh[] meshes)
        => SyntheticModel.BuildSurface(attrs, meshes);

    /// <summary>
    /// A material on <paramref name="shader"/> naming the given textures, every table row black unless set in
    /// <paramref name="rows"/> (sub-row index 0–31). <paramref name="threshold"/> null leaves g_AlphaThreshold out.
    /// </summary>
    internal static byte[] Material(string shader = "character.shpk", string? normal = NormalTex, string? index = IndexTex,
                                    string? diffuse = null, float? threshold = null, uint flags = 0,
                                    IReadOnlyDictionary<int, Row>? rows = null, int tableBytes = 2048,
                                    uint additional = 0x534, int extraConstants = 0,
                                    IReadOnlyDictionary<int, uint>? dye = null, int? dataSetSize = null, string? mask = null)
    {
        var textures = new List<string>();
        var samplers = new List<(uint, int)>();
        void Add(string? path, uint id)
        {
            if (path == null) return;
            samplers.Add((id, textures.Count));
            textures.Add(path);
        }
        Add(normal, SamplerNormal);
        Add(index, SamplerIndex);
        Add(diffuse, SamplerDiffuse);
        Add(mask, SamplerMask);
        var consts = new List<(uint, float[])>();
        if (threshold is { } t) consts.Add((MatcapMaterial.ConstAlphaThreshold, [t]));
        for (int i = 0; i < extraConstants; i++) consts.Add((0x10000000u + (uint)i, new float[16]));
        if (consts.Count == 0) consts.Add((0x59BDA0B1, [0f]));

        if (dye != null) additional |= 0x8;
        var m = SyntheticMatcapMod.Material(shader, [.. textures], [.. samplers], [.. consts], tableBytes, additional, flags,
                                            dyeBytes: dye != null ? 128 : 0);
        if (tableBytes == 2048)
        {
            int at = GearMaterialWriter.ColorTableStart(m);
            Array.Clear(m, at, 2048);
            foreach (var (row, r) in rows ?? new Dictionary<int, Row>())
            {
                int b = at + row * 64;
                void H(int half, float v) => BitConverter.TryWriteBytes(m.AsSpan(b + half * 2), (Half)v);
                H(0, r.Diffuse.X); H(1, r.Diffuse.Y); H(2, r.Diffuse.Z);
                H(3, r.Field3);
                H(8, r.Emissive.X); H(9, r.Emissive.Y); H(10, r.Emissive.Z);
                H(16, r.Roughness); H(18, r.Metalness);
            }
            if (dye != null)
            {
                Array.Clear(m, at + 2048, 128);
                foreach (var (row, v) in dye) BitConverter.TryWriteBytes(m.AsSpan(at + 2048 + row * 4), v);
            }
            if (dataSetSize is { } ds) BitConverter.TryWriteBytes(m.AsSpan(6), (ushort)ds);
        }
        return m;
    }

    /// <summary>An uncompressed .tex, each texel from <paramref name="px"/>(x, y) as RGBA.</summary>
    internal static byte[] Tex(int w, int h, Func<int, int, (byte R, byte G, byte B, byte A)> px)
    {
        // Written by hand, in TextureLoader.WriteTex's uncompressed layout (80-byte header, B8G8R8A8, one mip): the
        // writer shrinks a solid colour to 16×16, and these tests need the size they ask for.
        var tex = new byte[80 + w * h * 4];
        BitConverter.TryWriteBytes(tex.AsSpan(0), 0x00800000u);
        BitConverter.TryWriteBytes(tex.AsSpan(4), 0x1450u);
        BitConverter.TryWriteBytes(tex.AsSpan(8), (ushort)w);
        BitConverter.TryWriteBytes(tex.AsSpan(10), (ushort)h);
        BitConverter.TryWriteBytes(tex.AsSpan(12), (ushort)1);
        tex[14] = 1;
        BitConverter.TryWriteBytes(tex.AsSpan(28), 80u);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var (r, g, b, a) = px(x, y);
                int o = 80 + (y * w + x) * 4;
                tex[o] = b; tex[o + 1] = g; tex[o + 2] = r; tex[o + 3] = a;
            }
        return tex;
    }

    internal static byte[] Flat(int w, int h, byte r, byte g, byte b, byte a = 255) => Tex(w, h, (_, _) => (r, g, b, a));

    /// <summary>A flat normal map (128, 128) with <paramref name="blue"/> as the alpha gate.</summary>
    internal static byte[] FlatNormal(int w = 4, int h = 4, byte blue = 255, byte alpha = 0)
        => Tex(w, h, (_, _) => ((byte)128, (byte)128, blue, alpha));

    /// <summary>A pack showing one quad top on <see cref="TopMaterial"/>, with these files in default data.</summary>
    internal static GlbPackBuilder Basic(byte[] material, byte[]? normal = null, byte[]? index = null, byte[]? diffuse = null)
    {
        var pack = new GlbPackBuilder()
            .File(TopModel, Model(Quad(TopMaterial)))
            .File(TopMaterialPath, material);
        if (normal != null) pack.File(NormalTex, normal);
        if (index != null) pack.File(IndexTex, index);
        if (diffuse != null) pack.File(DiffuseTex, diffuse);
        return pack;
    }

    internal sealed record Result(int Code, string Stdout, string Stderr, string Out)
    {
        public GlbFile Glb => GlbFile.Read(Out);
    }

    /// <summary>The command through <c>Program.Dispatch</c>, as the exe runs it.</summary>
    internal static Result Run(string pack, string output, params string[] extra)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = RefitProgram.Dispatch(["--glb", pack, "--out", output, .. extra], stdout, stderr);
        return new Result(code, stdout.ToString(), stderr.ToString(), output);
    }

    /// <summary>The command with lowered limits or a test fault.</summary>
    internal static Result Run(string pack, string output, GlbLimits limits, params string[] extra)
    {
        var opts = new Dictionary<string, string>(StringComparer.Ordinal) { ["glb"] = pack, ["out"] = output };
        for (int i = 0; i + 1 < extra.Length; i += 2) opts[extra[i].TrimStart('-')] = extra[i + 1];
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = GlbCommand.Run(opts, stdout, stderr, limits);
        return new Result(code, stdout.ToString(), stderr.ToString(), output);
    }
}

/// <summary>A v4 pack in the making: default-data files, groups as raw JSON, and archive entries.</summary>
internal sealed class GlbPackBuilder
{
    public string Name { get; set; } = "Synthetic";
    public string Author { get; set; } = "Tests";
    public Dictionary<string, string> DefaultFiles { get; } = new(StringComparer.Ordinal);
    public List<string> Groups { get; } = [];
    public string DefaultManipulations { get; set; } = "[]";
    public Dictionary<string, byte[]> Entries { get; } = new(StringComparer.Ordinal);

    /// <summary>A default-data redirect of <paramref name="gamePath"/> to a new entry holding <paramref name="bytes"/>.</summary>
    public GlbPackBuilder File(string gamePath, byte[] bytes, string? entry = null)
    {
        entry ??= gamePath;
        DefaultFiles[gamePath] = entry;
        Entries[entry] = bytes;
        return this;
    }

    public GlbPackBuilder Group(string json)
    {
        Groups.Add(json);
        return this;
    }

    internal static string Q(string s) => JsonSerializer.Serialize(s);

    internal static string FilesJson(IEnumerable<KeyValuePair<string, string>> files)
        => "{" + string.Join(",", files.Select(f => Q(f.Key) + ":" + Q(f.Value))) + "}";

    public string MetaJson()
        => "{\"FileVersion\":4,\"Name\":" + Q(Name) + ",\"Author\":" + Q(Author) + ",\"Description\":\"\","
         + "\"DefaultData\":{\"Files\":" + FilesJson(DefaultFiles) + ",\"FileSwaps\":{},\"Manipulations\":"
         + DefaultManipulations + "},\"Groups\":[" + string.Join(",", Groups) + "]}";

    /// <summary>Write the pack to a new temp file (or <paramref name="path"/>) and return its path.</summary>
    public string Write(string? path = null, Action<ZipArchive>? extra = null)
    {
        path ??= Path.Combine(Path.GetTempPath(), "proteus-glb-" + Guid.NewGuid().ToString("N") + ".pmp");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Put(zip, "meta.json", Encoding.UTF8.GetBytes(MetaJson()));
        foreach (var (name, bytes) in Entries) Put(zip, name, bytes);
        extra?.Invoke(zip);
        return path;
    }

    internal static void Put(ZipArchive zip, string name, byte[] bytes)
    {
        using var st = zip.CreateEntry(name).Open();
        st.Write(bytes, 0, bytes.Length);
    }
}

/// <summary>A written .glb read back: the container, the JSON chunk, images decoded to RGBA, primitives' geometry.</summary>
internal sealed class GlbFile
{
    public required byte[] Bytes { get; init; }
    public required JsonDocument Json { get; init; }
    public required int BinStart { get; init; }

    public JsonElement Root => Json.RootElement;

    public static GlbFile Read(string path)
    {
        var b = System.IO.File.ReadAllBytes(path);
        Assert.Equal("glTF"u8.ToArray(), b[..4]);
        Assert.Equal(2u, BitConverter.ToUInt32(b, 4));
        Assert.Equal((uint)b.Length, BitConverter.ToUInt32(b, 8));
        int jsonLen = (int)BitConverter.ToUInt32(b, 12);
        Assert.Equal(0x4E4F534Au, BitConverter.ToUInt32(b, 16));               // JSON
        var json = JsonDocument.Parse(b.AsMemory(20, jsonLen));
        int binHeader = 20 + jsonLen;
        Assert.Equal(0x004E4942u, BitConverter.ToUInt32(b, binHeader + 4));    // BIN
        return new GlbFile { Bytes = b, Json = json, BinStart = binHeader + 8 };
    }

    public IEnumerable<JsonElement> Primitives
        => Root.GetProperty("meshes").EnumerateArray().SelectMany(m => m.GetProperty("primitives").EnumerateArray());

    public JsonElement[] Materials => Root.TryGetProperty("materials", out var m) ? [.. m.EnumerateArray()] : [];

    public int ImageCount => Root.TryGetProperty("images", out var i) ? i.GetArrayLength() : 0;

    private ReadOnlySpan<byte> View(int bufferView)
    {
        var bv = Root.GetProperty("bufferViews")[bufferView];
        int off = bv.TryGetProperty("byteOffset", out var o) ? o.GetInt32() : 0;
        return Bytes.AsSpan(BinStart + off, bv.GetProperty("byteLength").GetInt32());
    }

    /// <summary>Image <paramref name="index"/> as RGBA.</summary>
    public StbImageSharp.ImageResult Image(int index)
    {
        var img = Root.GetProperty("images")[index];
        return StbImageSharp.ImageResult.FromMemory(View(img.GetProperty("bufferView").GetInt32()).ToArray(),
                                                    StbImageSharp.ColorComponents.RedGreenBlueAlpha);
    }

    /// <summary>The image a material's texture slot (e.g. <c>pbrMetallicRoughness.baseColorTexture</c>) uses, or null.</summary>
    public StbImageSharp.ImageResult? TextureOf(JsonElement material, params string[] path)
    {
        var e = material;
        foreach (var p in path)
            if (!e.TryGetProperty(p, out e)) return null;
        int tex = e.GetProperty("index").GetInt32();
        return Image(Root.GetProperty("textures")[tex].GetProperty("source").GetInt32());
    }

    /// <summary>Per-component tolerance for positions read back from a quantized export (0.1 mm, plus float slack).</summary>
    public const float PositionTolerance = 1e-4f + 1e-6f;

    /// <summary>Tolerance for UVs read back from a USHORT/SHORT export (half a step, plus slack).</summary>
    public const float UvTolerance = 2e-5f;

    /// <summary>
    /// An accessor decoded to floats: FLOAT as stored; BYTE/UNSIGNED_BYTE/SHORT/UNSIGNED_SHORT as glTF reads them
    /// (normalized: max(c/127,−1), c/255, max(c/32767,−1), c/65535; otherwise the integer value), honouring byteOffset and
    /// the view's byteStride.
    /// </summary>
    public float[] Accessor(int accessor, int width)
    {
        var a = Root.GetProperty("accessors")[accessor];
        int count = a.GetProperty("count").GetInt32();
        int type = a.GetProperty("componentType").GetInt32();
        bool normalized = a.TryGetProperty("normalized", out var nz) && nz.GetBoolean();
        var span = View(a.GetProperty("bufferView").GetInt32());
        int off = a.TryGetProperty("byteOffset", out var o) ? o.GetInt32() : 0;
        int size = type switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
        var bv = Root.GetProperty("bufferViews")[a.GetProperty("bufferView").GetInt32()];
        int stride = bv.TryGetProperty("byteStride", out var s) ? s.GetInt32() : width * size;
        var r = new float[count * width];
        for (int i = 0; i < count; i++)
            for (int k = 0; k < width; k++)
            {
                var at = span[(off + i * stride + k * size)..];
                r[i * width + k] = type switch
                {
                    5120 => normalized ? MathF.Max((sbyte)at[0] / 127f, -1f) : (sbyte)at[0],
                    5121 => normalized ? at[0] / 255f : at[0],
                    5122 => normalized ? MathF.Max(BitConverter.ToInt16(at) / 32767f, -1f) : BitConverter.ToInt16(at),
                    5123 => normalized ? BitConverter.ToUInt16(at) / 65535f : BitConverter.ToUInt16(at),
                    _ => BitConverter.ToSingle(at),
                };
            }
        return r;
    }

    /// <summary>An accessor's stored component values, not normalized (integers as integers, floats as stored).</summary>
    public double[] RawValues(int accessor, int width)
    {
        var a = Root.GetProperty("accessors")[accessor];
        int count = a.GetProperty("count").GetInt32();
        int type = a.GetProperty("componentType").GetInt32();
        var span = View(a.GetProperty("bufferView").GetInt32());
        int off = a.TryGetProperty("byteOffset", out var o) ? o.GetInt32() : 0;
        int size = type switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
        var bv = Root.GetProperty("bufferViews")[a.GetProperty("bufferView").GetInt32()];
        int stride = bv.TryGetProperty("byteStride", out var s) ? s.GetInt32() : width * size;
        var r = new double[count * width];
        for (int i = 0; i < count; i++)
            for (int k = 0; k < width; k++)
            {
                var at = span[(off + i * stride + k * size)..];
                r[i * width + k] = type switch
                {
                    5120 => (sbyte)at[0], 5121 => at[0], 5122 => BitConverter.ToInt16(at), 5123 => BitConverter.ToUInt16(at),
                    _ => BitConverter.ToSingle(at),
                };
            }
        return r;
    }

    /// <summary>Every POSITION accessor is normalized SHORT: the quantized path was taken.</summary>
    public void AssertQuantized()
    {
        foreach (var p in Primitives)
        {
            var a = RawAccessor(p, "POSITION");
            Assert.Equal(5122, a.GetProperty("componentType").GetInt32());
            Assert.True(a.GetProperty("normalized").GetBoolean());
        }
    }

    /// <summary>One triangle: its material, and each corner's pack-space position, unit normal and uv.</summary>
    public readonly record struct Tri(int Material, Vector3 PA, Vector3 PB, Vector3 PC, Vector3 NA, Vector3 NB, Vector3 NC,
                                      Vector2 TA, Vector2 TB, Vector2 TC);

    /// <summary>Each material's triangles in order across its primitives (split primitives concatenated), by material.</summary>
    public List<Tri> MaterialSequence()
    {
        var r = new List<Tri>();
        foreach (var p in Primitives)
        {
            int m = p.GetProperty("material").GetInt32();
            var pos = Positions(p); var nrm = Normals(p); var uv = Uvs(p); var idx = Indices(p);
            for (int i = 0; i + 2 < idx.Length; i += 3)
            {
                int a = idx[i], b = idx[i + 1], c = idx[i + 2];
                r.Add(new Tri(m, pos[a], pos[b], pos[c], nrm[a], nrm[b], nrm[c], uv[a], uv[b], uv[c]));
            }
        }
        return [.. r.OrderBy(t => t.Material)];   // stable: each material keeps its own order
    }

    /// <summary>The longest run of printable bytes (0x20–0x7E).</summary>
    public static int LongestPrintableRun(ReadOnlySpan<byte> bytes)
    {
        int run = 0, longest = 0;
        foreach (var b in bytes) { run = b is >= 0x20 and <= 0x7E ? run + 1 : 0; longest = Math.Max(longest, run); }
        return longest;
    }

    /// <summary>The bytes of a buffer view.</summary>
    public ReadOnlySpan<byte> ViewBytes(int bufferView) => View(bufferView);

    /// <summary>
    /// The longest printable run in the vertex data, as written (interleaved views) and per attribute as the site's
    /// sanitiser rebuilds it (each accessor's elements packed, every element padded to 4 bytes with zeros).
    /// </summary>
    public (int AsWritten, int PerAttribute) VertexPrintableRuns()
    {
        int written = 0, packed = 0;
        foreach (var p in Primitives)
        {
            var pa = RawAccessor(p, "POSITION");
            written = Math.Max(written, LongestPrintableRun(View(pa.GetProperty("bufferView").GetInt32())));
            foreach (var attr in new[] { "POSITION", "NORMAL", "TEXCOORD_0" })
            {
                var a = RawAccessor(p, attr);
                int count = a.GetProperty("count").GetInt32();
                int type = a.GetProperty("componentType").GetInt32();
                int width = a.GetProperty("type").GetString() == "VEC2" ? 2 : 3;
                int size = type switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
                int element = width * size, padded = (element + 3) & ~3;
                var span = View(a.GetProperty("bufferView").GetInt32());
                int off = a.TryGetProperty("byteOffset", out var o) ? o.GetInt32() : 0;
                var bv = Root.GetProperty("bufferViews")[a.GetProperty("bufferView").GetInt32()];
                int stride = bv.TryGetProperty("byteStride", out var s) ? s.GetInt32() : element;
                var buf = new byte[count * padded];
                for (int i = 0; i < count; i++) span.Slice(off + i * stride, element).CopyTo(buf.AsSpan(i * padded));
                packed = Math.Max(packed, LongestPrintableRun(buf));
            }
        }
        return (written, packed);
    }

    /// <summary>A primitive's raw accessor for <paramref name="attribute"/>.</summary>
    public JsonElement RawAccessor(JsonElement primitive, string attribute)
        => Root.GetProperty("accessors")[primitive.GetProperty("attributes").GetProperty(attribute).GetInt32()];

    /// <summary>
    /// The local transform of the one root node that holds the mesh (the exporter writes a flat scene: one node, no
    /// parent, scale and translation only). Asserted, so a node hierarchy fails loudly instead of being misread.
    /// </summary>
    public Matrix4x4 MeshNodeMatrix
    {
        get
        {
            var nodes = Root.GetProperty("nodes").EnumerateArray().Where(n => n.TryGetProperty("mesh", out _)).ToList();
            var node = Assert.Single(nodes);
            Assert.False(node.TryGetProperty("children", out _));
            int nodeIndex = Root.GetProperty("nodes").EnumerateArray().ToList().FindIndex(n => n.TryGetProperty("mesh", out _));
            int scene = Root.TryGetProperty("scene", out var sc0) ? sc0.GetInt32() : 0;
            Assert.Contains(nodeIndex, Root.GetProperty("scenes")[scene].GetProperty("nodes").EnumerateArray().Select(n => n.GetInt32()));
            Assert.False(node.TryGetProperty("matrix", out _));
            Assert.False(node.TryGetProperty("rotation", out _));
            var sc = node.TryGetProperty("scale", out var sv) ? new Vector3(sv[0].GetSingle(), sv[1].GetSingle(), sv[2].GetSingle()) : Vector3.One;
            var tr = node.TryGetProperty("translation", out var tv) ? new Vector3(tv[0].GetSingle(), tv[1].GetSingle(), tv[2].GetSingle()) : Vector3.Zero;
            return Matrix4x4.CreateScale(sc) * Matrix4x4.CreateTranslation(tr);
        }
    }

    /// <summary>The binary chunk's length minus every image's buffer view: what the geometry costs.</summary>
    public long GeometryBytes
    {
        get
        {
            long images = Root.TryGetProperty("images", out var im)
                ? im.EnumerateArray().Sum(i => (long)Root.GetProperty("bufferViews")[i.GetProperty("bufferView").GetInt32()].GetProperty("byteLength").GetInt32())
                : 0;
            return Bytes.Length - BinStart - images;
        }
    }

    public int[] Indices(JsonElement primitive)
    {
        var a = Root.GetProperty("accessors")[primitive.GetProperty("indices").GetInt32()];
        int count = a.GetProperty("count").GetInt32();
        int type = a.GetProperty("componentType").GetInt32();
        var span = View(a.GetProperty("bufferView").GetInt32());
        int off = a.TryGetProperty("byteOffset", out var o) ? o.GetInt32() : 0;
        var r = new int[count];
        for (int i = 0; i < count; i++)
            r[i] = type switch
            {
                5121 => span[off + i],
                5123 => BitConverter.ToUInt16(span[(off + i * 2)..]),
                _ => (int)BitConverter.ToUInt32(span[(off + i * 4)..]),
            };
        return r;
    }

    /// <summary>Pack-space positions: decoded, with the mesh node's transform applied.</summary>
    public Vector3[] Positions(JsonElement primitive)
    {
        var f = Accessor(primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32(), 3);
        var m = MeshNodeMatrix;
        return [.. Enumerable.Range(0, f.Length / 3).Select(i => Vector3.Transform(new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2]), m))];
    }

    /// <summary>Decoded unit normals (a uniform node scale doesn't turn them).</summary>
    public Vector3[] Normals(JsonElement primitive)
    {
        var f = Accessor(primitive.GetProperty("attributes").GetProperty("NORMAL").GetInt32(), 3);
        return [.. Enumerable.Range(0, f.Length / 3).Select(i => Vector3.Normalize(new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2])))];
    }

    public Vector2[] Uvs(JsonElement primitive)
    {
        var f = Accessor(primitive.GetProperty("attributes").GetProperty("TEXCOORD_0").GetInt32(), 2);
        return [.. Enumerable.Range(0, f.Length / 2).Select(i => new Vector2(f[i * 2], f[i * 2 + 1]))];
    }

    public int TriangleCount => Primitives.Sum(p => Indices(p).Length / 3);

    /// <summary>Every triangle's corner positions across all primitives.</summary>
    public IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> Triangles()
    {
        foreach (var p in Primitives)
        {
            var pos = Positions(p);
            var idx = Indices(p);
            for (int i = 0; i + 2 < idx.Length; i += 3) yield return (pos[idx[i]], pos[idx[i + 1]], pos[idx[i + 2]]);
        }
    }

    /// <summary>Every key name anywhere in the JSON.</summary>
    public IEnumerable<string> Keys()
    {
        var stack = new Stack<JsonElement>([Root]);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (e.ValueKind == JsonValueKind.Object)
                foreach (var p in e.EnumerateObject()) { yield return p.Name; stack.Push(p.Value); }
            else if (e.ValueKind == JsonValueKind.Array)
                foreach (var x in e.EnumerateArray()) stack.Push(x);
        }
    }
}

/// <summary>A legs body for the genital rule: <see cref="SyntheticCrotch"/>'s skin with a penis cap merged into its skin
/// submesh (rule b), and a pouch on a gear material wholly inside the crotch window standing in for garment cloth.</summary>
internal static class SyntheticGlbBody
{
    internal static (byte[] Model, int CapTriangles, int ClothTriangles) LegsWithMergedPenis(bool cap, bool skinned = true)
    {
        var s = SyntheticCrotch.Build();
        var pos = s.Pos.ToList();
        var nrm = s.Nrm.ToList();
        var weights = s.Weights.Select(w => skinned ? w : [("n_root", 1f)]).ToList();
        var tris = s.Tris.ToList();
        int capTris = 0;
        (Vector3[] P, int[] T) Fan(float y, float z)
        {
            var p = new List<Vector3> { new(0f, y - 0.02f, z) };
            for (int k = 0; k < 8; k++)
            {
                float a = k * MathF.Tau / 8;
                p.Add(new Vector3(0.02f * MathF.Cos(a), y, z + 0.02f * MathF.Sin(a)));
            }
            var t = new List<int>();
            for (int k = 0; k < 8; k++) t.AddRange([0, 1 + k, 1 + (k + 1) % 8]);
            return (p.ToArray(), t.ToArray());
        }
        if (cap)
        {
            var (cp, ct) = Fan(SyntheticCrotch.Crotch - 0.01f, 0.04f);
            int start = pos.Count;
            pos.AddRange(cp);
            nrm.AddRange(cp.Select(_ => Vector3.UnitZ));
            weights.AddRange(cp.Select(_ => skinned ? new[] { ("iv_kintama", 1f) } : [("n_root", 1f)]));
            tris.AddRange(ct.Select(i => i + start));
            capTris = ct.Length / 3;
        }
        var (pp, pt) = Fan(SyntheticCrotch.Crotch - 0.03f, 0.06f);
        var meshes = new[]
        {
            new SyntheticModel.SurfaceMesh(SyntheticCrotch.Skin, [.. pos], [.. nrm], [.. pos.Select(p => new Vector2(p.X + 0.5f, p.Y))],
                                           [.. weights.Select(w => ((string, float)[]?)w)], [(0u, tris.ToArray())]),
            new SyntheticModel.SurfaceMesh(SyntheticCrotch.Pouch, pp, [.. pp.Select(_ => -Vector3.UnitY)],
                                           [.. pp.Select(p => new Vector2(p.X, p.Z))],
                                           [.. pp.Select(_ => ((string, float)[]?)[("iv_kintama", 0.7f), ("j_asi_a_l", 0.15f), ("j_asi_a_r", 0.15f)])],
                                           [(0u, pt)]),
        };
        return (SyntheticModel.BuildSurface([], meshes), capTris, pt.Length / 3);
    }
}
