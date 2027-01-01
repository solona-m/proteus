using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Proteus.Services;

using static Proteus.Services.SecondSkinWriter;

/// <summary>
/// Finishes skin whose uvs were converted to another body layout (<see cref="FaceUvRewriter.RewriteFaceUv0"/>): triangles
/// across a seam of the new layout get corner vertices of their own, and every tangent frame follows the new uvs. What to
/// do is <see cref="SkinSeamPlan"/>'s; this writes it.
/// <para/>
/// Growing inserts each mesh's new vertices at the end of each of its vertex streams, in multiples of 16 bytes, so every
/// later stream keeps its alignment. No table changes size. What this does not understand, or what does not read back, is
/// not grown: the frames are still turned in place, and the crossing triangles stay as the conversion left them.
/// </summary>
internal static class ModelSkinSeamWriter
{
    private const int LodSize = 60, MeshSize = 36, SubmeshSize = 16, ShapeSize = 16, ShapeMeshSize = 12, ShapeValueSize = 4;

    /// <summary>What was done, for the log line.</summary>
    internal readonly record struct Stats(int Split, int Added, int Left, int Filled, int Relit);

    /// <summary>Why a model is not grown.</summary>
    private sealed class NotGrown(string why) : Exception(why);

    /// <summary>One converted mesh: where its data is, and what to do with it.</summary>
    /// <param name="ValueAt">Each shape-key value's place in the file, as the plan's morphs are ordered.</param>
    private sealed record Job(int Mesh, int Lod, int Record, int VertexBase, VElem[] Decl, int[] ValueAt, SkinSeamPlan.Result Plan);

    /// <param name="converted">The model, its skin's uv0 converted.</param>
    /// <param name="meshes">The meshes converted, as the conversion reported them.</param>
    /// <param name="convert">That conversion.</param>
    /// <param name="mirrored">The layout converted from is one side's sheet, used by both.</param>
    /// <returns>The finished model, or the very same array when it could not be read.</returns>
    internal static byte[] Finish(byte[] converted, IReadOnlyList<FaceUvRewriter.ConvertedMesh> meshes,
                                  UVRemapService.UvConversion convert, bool mirrored, Action<string>? log, out Stats stats)
    {
        stats = default;
        try
        {
            var model = converted;
            var jobs = Plan(model, meshes, convert, mirrored, split: true, log);
            if (jobs.Any(j => j.Plan.Added.Count > 0))
            {
                try
                {
                    if (ModelLodTrimmer.LodCount(model) > 1)
                    {
                        model = ModelLodTrimmer.KeepLod0(model, out string why) ?? throw new NotGrown(why);
                        jobs = Plan(model, meshes.Where(m => m.Lod == 0).ToList(), convert, mirrored, split: true, log);
                    }
                    var grown = Grow(model, jobs);
                    stats = Count(jobs, Relight(grown, Parse(grown), jobs, log));
                    ReadBack(model, grown, jobs);
                    return grown;
                }
                catch (Exception ex) when (ex is NotGrown or ArgumentException or IndexOutOfRangeException or OverflowException)
                {
                    log?.Invoke($"skin seams: no triangle split — {ex.Message}");
                    model = converted;
                    jobs = Plan(model, meshes, convert, mirrored, split: false, log);
                    if (meshes.Any(m => m.Lod > 0))
                        log?.Invoke("skin seams: shape keys of the farther levels of detail keep their lighting");
                }
            }
            var relit = (byte[])model.Clone();
            stats = Count(jobs, Relight(relit, Parse(relit), jobs, log));
            return relit;
        }
        catch (Exception ex)
        {
            log?.Invoke($"skin seams: left as converted — {ex.Message}");
            stats = default;
            return converted;
        }
    }

    private static Stats Count(List<Job> jobs, int relit)
        => new(jobs.Sum(j => j.Plan.Crossing), jobs.Sum(j => j.Plan.Added.Count), jobs.Sum(j => j.Plan.Left),
               jobs.Sum(j => j.Plan.Filled), relit);

    // ── reading ──────────────────────────────────────────────────────────────

    private static List<Job> Plan(byte[] s, IReadOnlyList<FaceUvRewriter.ConvertedMesh> meshes, UVRemapService.UvConversion convert,
                                  bool mirrored, bool split, Action<string>? log)
    {
        var src = Parse(s);
        var jobs = new List<Job>();
        foreach (var m in meshes)
        {
            int mo = src.MeshStart + m.Mesh * MeshSize;
            int vb = (int)U32(s, 16 + m.Lod * 4), ib = (int)U32(s, 28 + m.Lod * 4);
            int vc = U16(s, mo), ic = (int)U32(s, mo + 4);
            uint first = U32(s, mo + 16);
            var decl = src.Decls[m.Mesh];
            if (m.Source.Length != vc) throw new NotGrown($"mesh {m.Mesh} is not the one converted");

            var slots = new ushort[ic];
            for (int i = 0; i < ic; i++) slots[i] = U16(s, ib + (int)(first + i) * 2);
            var triangles = new SortedSet<int>();
            int subIdx = U16(s, mo + 10), subCount = U16(s, mo + 12);
            for (int k = 0; k < subCount; k++)
            {
                int ss = src.SubmeshStart + (subIdx + k) * SubmeshSize;
                long from = (long)U32(s, ss) - first, count = U32(s, ss + 4);
                for (long t = from; t + 3 <= from + count; t += 3)
                    if (t >= 0 && t + 3 <= ic && slots[t] < vc && slots[t + 1] < vc && slots[t + 2] < vc) triangles.Add((int)t);
            }

            var values = m.Lod == 0 ? ShapeValues(s, src, first, ic) : [];
            var input = new SkinSeamPlan.Input(Vectors(s, mo, vb, decl, UsePosition, vc)!,
                                               Vectors(s, mo, vb, decl, UseNormal, vc) ?? new Vector3[vc],
                                               m.Source, m.Shift, m.Sides, slots, [.. triangles],
                                               values.Select(v => (v.Slot, U16(s, v.At + 2))).ToList(), mirrored);
            var plan = SkinSeamPlan.Make(input, convert, split);
            if (vc + plan.Added.Count > ushort.MaxValue)
            {
                log?.Invoke($"skin seams: mesh {m.Mesh} is not split — it would have {vc + plan.Added.Count} vertices, "
                          + $"and a mesh can have {ushort.MaxValue}");
                plan = SkinSeamPlan.Make(input, convert, split: false);
            }
            jobs.Add(new Job(m.Mesh, m.Lod, mo, vb, decl, values.Select(v => v.At).ToArray(), plan));
        }
        return jobs;
    }

    /// <summary>The shape-key values (LOD0's) that re-point a slot of the index run at <paramref name="first"/>: the slot, and
    /// where the value is in the file.</summary>
    private static List<(int Slot, int At)> ShapeValues(byte[] s, Source src, uint first, int count)
    {
        var found = new List<(int, int)>();
        foreach (var (offset, at, values) in ShapeEntries(s, src))
            for (int v = 0; v < values; v++)
            {
                long slot = (long)offset + U16(s, at + v * ShapeValueSize) - first;
                if (slot >= 0 && slot < count) found.Add(((int)slot, at + v * ShapeValueSize));
            }
        return found;
    }

    /// <summary>Every shape-mesh entry a shape of LOD0 names: its index offset, and its values' place and number.</summary>
    private static List<(uint Offset, int At, int Values)> ShapeEntries(byte[] s, Source src)
    {
        int shapes = U16(s, src.Mh + 16), meshes = U16(s, src.Mh + 18), values = U16(s, src.Mh + 20);
        int meshAt = src.ShapeBlock + shapes * ShapeSize, valueAt = meshAt + meshes * ShapeMeshSize;
        var entries = new SortedSet<int>();
        for (int i = 0; i < shapes; i++)
        {
            int at = src.ShapeBlock + i * ShapeSize, from = U16(s, at + 4), count = U16(s, at + 10);
            for (int k = from; k < from + count && k < meshes; k++) entries.Add(k);
        }
        return entries.Select(k =>
        {
            int at = meshAt + k * ShapeMeshSize;
            uint count = U32(s, at + 4), start = U32(s, at + 8);
            if ((long)start + count > values) throw new NotGrown("a shape names values it does not have");
            return (U32(s, at), valueAt + (int)start * ShapeValueSize, (int)count);
        }).ToList();
    }

    private static VElem? Element(VElem[] decl, byte usage)
    {
        foreach (var el in decl) if (el.Usage == usage && el.UsageIndex == 0 && el.Stream < 3) return el;
        return null;
    }

    private static int At(byte[] s, int record, int vertexBase, VElem el, int vertex)
        => vertexBase + (int)U32(s, record + 20 + el.Stream * 4) + vertex * s[record + 32 + el.Stream] + el.Offset;

    private static Vector3[]? Vectors(byte[] s, int record, int vertexBase, VElem[] decl, byte usage, int count)
    {
        if (Element(decl, usage) is not { } el) return null;
        var all = new Vector3[count];
        for (int v = 0; v < count; v++)
        {
            var (x, y, z, _) = Signed(s, At(s, record, vertexBase, el, v), el.Type, biased: usage != UsePosition);
            all[v] = new Vector3(x, y, z);
        }
        return all;
    }

    private static (float X, float Y, float Z, float W) Signed(byte[] s, int at, byte type, bool biased = true)
    {
        Span<float> f = stackalloc float[4];
        ReadTyped(s, at, type, f);
        return biased && type == 8 ? (f[0] * 2 - 1, f[1] * 2 - 1, f[2] * 2 - 1, f[3] * 2 - 1) : (f[0], f[1], f[2], f[3]);
    }

    // ── growing ──────────────────────────────────────────────────────────────

    private static byte[] Grow(byte[] s, List<Job> jobs)
    {
        var src = Parse(s);
        CheckLayout(s, src);
        int vb = src.Vb, ib = src.Ib, vSize = (int)U32(s, 40);
        CheckStreams(s, src, vSize);
        int end = 0;
        foreach (var (_, at, values) in ShapeEntries(s, src).Where(e => e.Values > 0).OrderBy(e => e.At))
        {
            if (at < end) throw new NotGrown("its shapes share values");
            end = at + values * ShapeValueSize;
        }

        // The new vertices of each stream: each a copy of the vertex it stands in for, at its own uv.
        var inserts = new List<(int At, byte[] Bytes)>();
        foreach (var job in jobs.Where(j => j.Plan.Added.Count > 0))
        {
            int vc = U16(s, job.Record);
            if (Element(job.Decl, UseUV) is not { } uv) throw new NotGrown($"mesh {job.Mesh} has no uv");
            for (int j = 0; j < 3; j++)
            {
                int stride = s[job.Record + 32 + j];
                if (stride == 0) continue;
                int start = (int)U32(s, job.Record + 20 + j * 4);
                var bytes = new byte[(job.Plan.Added.Count * stride + 15) / 16 * 16];
                for (int i = 0; i < job.Plan.Added.Count; i++)
                {
                    var (of, u, v) = job.Plan.Added[i];
                    Array.Copy(s, vb + start + of * stride, bytes, i * stride, stride);
                    if (uv.Stream == j && !WriteUv0(bytes, i * stride + uv.Offset, uv.Type, u, v))
                        throw new NotGrown($"mesh {job.Mesh} stores its uvs as type {uv.Type}");
                }
                inserts.Add((start + vc * stride, bytes));
            }
        }
        inserts.Sort((a, b) => a.At.CompareTo(b.At));
        int grown = inserts.Sum(i => i.Bytes.Length);

        using var ms = new MemoryStream(s.Length + grown);
        int done = 0;
        foreach (var (at, bytes) in inserts)
        {
            ms.Write(s, done, vb + at - done);
            ms.Write(bytes);
            done = vb + at;
        }
        ms.Write(s, done, s.Length - done);
        var o = ms.ToArray();

        // A later stream moves by all that was put in before it.
        for (int m = 0; m < src.MeshCount; m++)
            for (int j = 0; j < 3; j++)
            {
                int mo = src.MeshStart + m * MeshSize, at = mo + 20 + j * 4;
                if (s[mo + 32 + j] == 0) continue;
                uint start = U32(s, at);
                W32(o, at, start + (uint)inserts.Where(i => i.At <= start).Sum(i => i.Bytes.Length));
            }
        int indices = ib + grown;
        foreach (var job in jobs)
        {
            int at = indices + (int)U32(s, job.Record + 16) * 2;
            W16(o, job.Record, (ushort)(U16(s, job.Record) + job.Plan.Added.Count));
            for (int i = 0; i < job.Plan.Slots.Length; i++) W16(o, at + i * 2, (ushort)job.Plan.Slots[i]);
            for (int i = 0; i < job.ValueAt.Length; i++) W16(o, job.ValueAt[i] + 2, (ushort)job.Plan.Morphs[i]);
        }

        W32(o, 28, (uint)indices);
        W32(o, 40, (uint)(vSize + grown));
        // One level of detail is left: the other slots point at nothing, so no reader follows a stale offset.
        for (int l = 1; l < 3; l++)
            foreach (int field in (ReadOnlySpan<int>)[16, 28, 40, 52]) W32(o, field + l * 4, 0);
        W32(o, src.LodStart + 44, (uint)(vSize + grown));
        W32(o, src.LodStart + 56, (uint)indices);
        return o;
    }

    /// <summary>The layout this can grow: one level of detail holding every mesh, as <see cref="ModelMaterialWriter"/> takes.</summary>
    private static void CheckLayout(byte[] s, Source src)
    {
        int mh = src.Mh, lod = src.LodStart;
        if (s[mh + 22] != 1 || s[64] != 1 || (s[mh + 27] & 0x10) != 0) throw new NotGrown("it has more than one level of detail");
        if (s[mh + 26] != 0 || U16(s, mh + 38) != 0) throw new NotGrown("it has terrain shadow meshes");
        if (U16(s, 12) != src.MeshCount) throw new NotGrown("its vertex declarations do not match its meshes");
        if (U16(s, lod) != 0 || U16(s, lod + 2) != src.MeshCount) throw new NotGrown("some of its meshes are not in its first level of detail");
        if (U16(s, lod + 14) != 0 || U16(s, lod + 18) != 0 || U16(s, lod + 22) != 0 || U16(s, lod + 26) != 0)
            throw new NotGrown("it has special-purpose meshes");
        if (U32(s, lod + 28) != 0) throw new NotGrown("it has edge geometry");
        long vb = U32(s, 16), ib = U32(s, 28), vSize = U32(s, 40), iSize = U32(s, 52);
        if (vb != src.Vb || ib != src.Ib || ib < vb + vSize || ib + iSize > s.Length || src.ModelBBoxAt > vb)
            throw new NotGrown("its vertex data is not laid out in order");
        if (U32(s, lod + 44) != vSize || U32(s, lod + 52) != vb || U32(s, lod + 56) != ib)
            throw new NotGrown("its level of detail does not agree with its header");
        // A part drawing another mesh's run would read, in its own vertices, the indices given that mesh's added ones.
        for (int m = 0; m < src.MeshCount; m++)
        {
            int mo = src.MeshStart + m * MeshSize;
            long first = U32(s, mo + 16), end = first + U32(s, mo + 4);
            for (int k = 0; k < U16(s, mo + 12); k++)
            {
                int ss = src.SubmeshStart + (U16(s, mo + 10) + k) * SubmeshSize;
                long from = U32(s, ss), count = U32(s, ss + 4);
                if (count > 0 && (from < first || from + count > end)) throw new NotGrown($"mesh {m} draws triangles that are not its own");
            }
        }
    }

    /// <summary>Every vertex stream lies inside the vertex data, and none shares a byte with another.</summary>
    private static void CheckStreams(byte[] s, Source src, long vSize)
    {
        var streams = new List<(long From, long To)>();
        for (int m = 0; m < src.MeshCount; m++)
            for (int j = 0; j < 3; j++)
            {
                int mo = src.MeshStart + m * MeshSize, stride = s[mo + 32 + j];
                long from = U32(s, mo + 20 + j * 4), to = from + (long)U16(s, mo) * stride;
                if (to == from) continue;
                if (to > vSize) throw new NotGrown($"mesh {m}'s vertices run past the vertex data");
                streams.Add((from, to));
            }
        streams.Sort();
        for (int i = 1; i < streams.Count; i++)
            if (streams[i].From < streams[i - 1].To) throw new NotGrown("its meshes share vertex data");
    }

    // ── lighting ─────────────────────────────────────────────────────────────

    /// <summary>Turn each converted mesh's stored tangent and binormal about the vertex's own normal. In place; returns how
    /// many vertices were written. A frame two meshes read (levels of detail can share their vertices) turns once.</summary>
    private static int Relight(byte[] o, Source src, List<Job> jobs, Action<string>? log)
    {
        int written = 0;
        var turned = new HashSet<int>();
        foreach (var job in jobs)
        {
            if (Element(job.Decl, UseNormal) is not { } normal) continue;
            var frames = new[] { Element(job.Decl, UseTangent1), Element(job.Decl, UseTangent2) }.OfType<VElem>().ToList();
            if (frames.Count == 0) continue;
            if (frames.FirstOrDefault(f => f.Type is not (2 or 3 or 8 or 10 or 14)) is { Usage: not 0 } odd)
            {
                log?.Invoke($"skin seams: mesh {job.Mesh} keeps its lighting — it is stored as type {odd.Type}");
                continue;
            }
            if (frames.Append(normal).Any(el => !Fits(o, job, el)))
            {
                log?.Invoke($"skin seams: mesh {job.Mesh} keeps its lighting — it is not stored where the mesh says");
                continue;
            }
            int vc = U16(o, job.Record);
            for (int v = 0; v < vc; v++)
            {
                var (cos, sin) = job.Plan.Turn[v];
                bool flip = job.Plan.Flip[v];
                if (!flip && cos > 0f && MathF.Abs(sin) < 2e-3f) continue;     // within what a stored byte can say
                var (nx, ny, nz, _) = Signed(o, At(o, job.Record, job.VertexBase, normal, v), normal.Type);
                var n = new Vector3(nx, ny, nz);
                if (!Measurable(n)) continue;
                n = Vector3.Normalize(n);
                bool wrote = false;
                foreach (var el in frames)
                {
                    int at = At(o, job.Record, job.VertexBase, el, v);
                    var (x, y, z, w) = Signed(o, at, el.Type);
                    var was = new Vector3(x, y, z);
                    if (!Measurable(was) || !turned.Add(at)) continue;
                    var now = was * cos + Vector3.Cross(n, was) * sin + n * (Vector3.Dot(n, was) * (1f - cos));
                    // A mirrored sheet runs u the other way on one side: the tangent turns round, the binormal does not.
                    if (flip && el.Usage == UseTangent2) now = -now;
                    WriteVec4Typed(o, at, el.Type, now.X, now.Y, now.Z, flip ? -w : w);
                    wrote = true;
                }
                if (wrote) written++;
            }
        }
        return written;
    }

    private static bool Measurable(Vector3 v) => v.LengthSquared() is > 1e-12f and < float.PositiveInfinity;

    /// <summary>Whether an element lies, for every vertex, inside its own vertex record, clear of the record's other elements,
    /// and inside its level's vertex data, clear of every level's indices: only then can it be written.</summary>
    private static bool Fits(byte[] o, Job job, VElem el)
    {
        int stride = o[job.Record + 32 + el.Stream], width = FaceUvRewriter.TypeWidth(el.Type);
        if (el.Offset + width > stride) return false;
        if (job.Decl.Any(x => x.Stream == el.Stream && x != el && x.Offset < el.Offset + width && el.Offset < x.Offset + FaceUvRewriter.TypeWidth(x.Type)))
            return false;
        long from = job.VertexBase + (long)U32(o, job.Record + 20 + el.Stream * 4), to = from + (long)U16(o, job.Record) * stride;
        long size = U32(o, 40 + job.Lod * 4);
        if (to > o.Length || size > 0 && to > job.VertexBase + size) return false;
        for (int l = 0; l < 3; l++)
        {
            long ib = U32(o, 28 + l * 4), end = ib + Math.Max(U32(o, 52 + l * 4), l == job.Lod ? 1u : 0u);
            if (end > ib && from < end && ib < to) return false;
        }
        return true;
    }

    // ── read-back ────────────────────────────────────────────────────────────

    /// <summary>The grown model read the way everything downstream reads it: the same tables, and every corner drawn with the
    /// very bytes it had, but for its uv and frame where it was converted.</summary>
    private static void ReadBack(byte[] before, byte[] after, List<Job> jobs)
    {
        Source a = Parse(before), b = Parse(after);
        if (b.MeshCount != a.MeshCount || b.MeshStart != a.MeshStart || b.ShapeBlock != a.ShapeBlock || b.Vb != a.Vb)
            throw new NotGrown("the grown model did not read back");
        CheckLayout(after, b);
        CheckStreams(after, b, U32(after, 40));
        for (int m = 0; m < a.MeshCount; m++)
        {
            int mo = a.MeshStart + m * MeshSize;
            var job = jobs.FirstOrDefault(j => j.Mesh == m);
            var masks = Enumerable.Range(0, 3).Select(j => Mask(a.Decls[m], j, before[mo + 32 + j], job != null)).ToArray();
            uint first = U32(before, mo + 16), count = U32(before, mo + 4);
            if (U32(after, mo + 16) != first || U32(after, mo + 4) != count) throw new NotGrown($"mesh {m}'s triangles did not read back");
            for (uint i = 0; i < count; i++)
                Same(U16(before, a.Ib + (int)(first + i) * 2), U16(after, b.Ib + (int)(first + i) * 2));
            foreach (var (_, at) in ShapeValues(before, a, first, (int)count)) Same(U16(before, at + 2), U16(after, at + 2));

            void Same(int p, int q)
            {
                // A stray index one past the end would name the first vertex added.
                if (p >= U16(before, mo) || q >= U16(after, mo)) throw new NotGrown($"mesh {m} names a vertex it does not have");
                for (int j = 0; j < 3; j++)
                {
                    int stride = before[mo + 32 + j];
                    int x = a.Vb + (int)U32(before, mo + 20 + j * 4) + p * stride, y = b.Vb + (int)U32(after, mo + 20 + j * 4) + q * stride;
                    for (int k = 0; k < stride; k++)
                        if (masks[j][k] && before[x + k] != after[y + k]) throw new NotGrown($"mesh {m}'s vertices did not read back");
                }
            }
        }
        if (ModelPartReader.Read(after) == null) throw new NotGrown("the grown model did not read back");
    }

    /// <summary>Which bytes of a vertex must not change: all of them, but uv0 and the frame of a converted mesh.</summary>
    private static bool[] Mask(VElem[] decl, int stream, int stride, bool converted)
    {
        var keep = Enumerable.Repeat(true, stride).ToArray();
        if (!converted) return keep;
        foreach (var usage in (ReadOnlySpan<byte>)[UseUV, UseTangent1, UseTangent2])
            if (Element(decl, usage) is { } el && el.Stream == stream)
            {
                int width = usage == UseUV ? el.Type is 13 or 14 ? 4 : 8          // uv1 shares the element
                          : el.Type switch { 2 => 12, 3 => 16, 10 or 14 => 8, _ => 4 };
                for (int k = el.Offset; k < el.Offset + width && k < stride; k++) keep[k] = false;
            }
        return keep;
    }

    private static ushort U16(byte[] b, int o) => BitConverter.ToUInt16(b, o);

    private static uint U32(byte[] b, int o) => BitConverter.ToUInt32(b, o);

    private static void W16(byte[] b, int o, ushort v) => BitConverter.TryWriteBytes(b.AsSpan(o), v);

    private static void W32(byte[] b, int o, uint v) => BitConverter.TryWriteBytes(b.AsSpan(o), v);
}
