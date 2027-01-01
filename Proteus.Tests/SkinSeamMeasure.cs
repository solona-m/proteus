using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>Reads a model's skin back from its bytes, and measures how it draws: how stretched its texture is, and whether its
/// stored binormals follow its uvs.</summary>
internal static class SkinSeamMeasure
{
    /// <summary>One mesh of skin as written. Bodies store the binormal pointing against dP/dv.</summary>
    internal sealed record Skin(int Index, Vector3[] Pos, Vector3[] Normal, Vector2[] Uv, Vector4[] Binormal, int[] Slots, int[] Triangles)
    {
        internal int TriangleCount => Triangles.Length / 3;
        internal float Y(int t) => (Pos[Triangles[t * 3]].Y + Pos[Triangles[t * 3 + 1]].Y + Pos[Triangles[t * 3 + 2]].Y) / 3f;
    }

    internal static List<Skin> Read(byte[] mdl, Func<string, bool>? material = null)
    {
        var src = SecondSkinWriter.Parse(mdl);
        var all = new List<Skin>();
        for (int m = src.Lod0MeshIndex; m < src.Lod0MeshIndex + src.Lod0MeshCount; m++)
        {
            int mo = src.MeshStart + m * 36, vc = BitConverter.ToUInt16(mdl, mo);
            if (vc == 0 || !(material ?? SecondSkinWriter.IsBodySkinMaterial)(src.MatNames[BitConverter.ToUInt16(mdl, mo + 8)])) continue;
            Vector4[] Channel(byte usage, bool signed)
            {
                var v = new Vector4[vc];
                if (src.Decls[m].Where(e => e.Usage == usage && e.UsageIndex == 0).Cast<SecondSkinWriter.VElem?>().FirstOrDefault() is not { } el)
                    return v;
                Span<float> f = stackalloc float[4];
                int at = src.Vb + (int)BitConverter.ToUInt32(mdl, mo + 20 + el.Stream * 4) + el.Offset;
                for (int i = 0; i < vc; i++)
                {
                    SecondSkinWriter.ReadTyped(mdl, at + i * mdl[mo + 32 + el.Stream], el.Type, f);
                    v[i] = new(f[0], f[1], f[2], f[3]);
                    if (signed && el.Type == 8) v[i] = v[i] * 2f - Vector4.One;
                }
                return v;
            }
            static Vector3 Xyz(Vector4 v) => new(v.X, v.Y, v.Z);
            int first = (int)BitConverter.ToUInt32(mdl, mo + 16), count = (int)BitConverter.ToUInt32(mdl, mo + 4);
            all.Add(new Skin(m, Channel(0, false).Select(Xyz).ToArray(), Channel(3, true).Select(Xyz).ToArray(),
                             Channel(4, false).Select(v => new Vector2(v.X, v.Y)).ToArray(), Channel(6, true),
                             Enumerable.Range(0, count).Select(i => (int)BitConverter.ToUInt16(mdl, src.Ib + (first + i) * 2)).ToArray(),
                             SecondSkinWriter.MeshTriangles(src, BitConverter.ToUInt16(mdl, mo + 10), BitConverter.ToUInt16(mdl, mo + 12))
                                             .Select(i => (int)i).ToArray()));
        }
        return all;
    }

    /// <summary>Each triangle's stretch — its longest uv edge over its longest edge — against the mesh's median.</summary>
    internal static List<(int Triangle, float Times)> Stretch(Skin s)
    {
        var all = new List<(int T, float R)>();
        for (int t = 0; t < s.TriangleCount; t++)
        {
            float e3 = 0f, e2 = 0f;
            for (int k = 0; k < 3; k++)
            {
                int a = s.Triangles[t * 3 + k], b = s.Triangles[t * 3 + (k + 1) % 3];
                e3 = MathF.Max(e3, Vector3.Distance(s.Pos[a], s.Pos[b]));
                e2 = MathF.Max(e2, Vector2.Distance(s.Uv[a], s.Uv[b]));
            }
            if (e3 > 1e-7f) all.Add((t, e2 / e3));
        }
        float median = all.Select(x => x.R).Order().ElementAt(all.Count / 2);
        return all.Select(x => (x.T, x.R / median)).ToList();
    }

    /// <summary>Triangles more than 3 times as stretched as the median, those more than 10, and how many there are.</summary>
    internal static (int Over3, int Over10, int All) Smeared(IEnumerable<Skin> skins, Func<Skin, int, bool>? of = null)
    {
        int three = 0, ten = 0, n = 0;
        foreach (var s in skins)
            foreach (var (t, x) in Stretch(s))
            {
                if (of != null && !of(s, t)) continue;
                n++;
                if (x > 3f) three++;
                if (x > 10f) ten++;
            }
        return (three, ten, n);
    }

    /// <summary>A triangle's dP/dv, and which way its uvs wind; null when they have no area.</summary>
    internal static (Vector3 AlongV, int Winding)? Frame(Skin s, int t, Vector2[]? uv = null)
    {
        int a = s.Triangles[t * 3], b = s.Triangles[t * 3 + 1], c = s.Triangles[t * 3 + 2];
        uv ??= s.Uv;
        Vector3 e1 = s.Pos[b] - s.Pos[a], e2 = s.Pos[c] - s.Pos[a];
        Vector2 d1 = uv[b] - uv[a], d2 = uv[c] - uv[a];
        float det = d1.X * d2.Y - d2.X * d1.Y;
        if (MathF.Abs(det) < 1e-12f) return null;
        var v = (e2 * d1.X - e1 * d2.X) / det;
        return v.Length() > 1e-9f ? (Vector3.Normalize(v), MathF.Sign(det)) : null;
    }

    internal static Vector3 Dir(Vector4 v) => Vector3.Normalize(new Vector3(v.X, v.Y, v.Z));

    /// <summary>Corners whose binormal points away from where its triangle's uvs put it, of all with a say.</summary>
    internal static (int Wrong, int All) WrongWay(IEnumerable<Skin> skins, Func<Skin, int, bool>? of = null)
    {
        int wrong = 0, n = 0;
        foreach (var s in skins)
            for (int t = 0; t < s.TriangleCount; t++)
            {
                if (of != null && !of(s, t) || Frame(s, t) is not { } f) continue;
                for (int k = 0; k < 3; k++)
                {
                    n++;
                    if (Vector3.Dot(Dir(s.Binormal[s.Triangles[t * 3 + k]]), -f.AlongV) < 0f) wrong++;
                }
            }
        return (wrong, n);
    }

    /// <summary>Whether two corners of a triangle hold binormals more than 90° apart.</summary>
    internal static bool Scattered(Skin s, int t)
    {
        Vector3 a = Dir(s.Binormal[s.Triangles[t * 3]]), b = Dir(s.Binormal[s.Triangles[t * 3 + 1]]), c = Dir(s.Binormal[s.Triangles[t * 3 + 2]]);
        return Vector3.Dot(a, b) < 0f || Vector3.Dot(b, c) < 0f || Vector3.Dot(c, a) < 0f;
    }

    /// <summary>
    /// The skin of a model before and after <see cref="RefitCore.MatchSkinToBody"/> is the same surface: the same triangles,
    /// each corner where it was; every mesh's own vertices first, unmoved; and every added one a copy of the vertex it is
    /// drawn in place of, on the sheet. Returns how many were added.
    /// </summary>
    internal static int AssertSameSurface(byte[] before, byte[] after, Func<string, bool> was, Func<string, bool> now)
    {
        var (a, b) = (Read(before, was), Read(after, now));
        int added = 0;
        foreach (var x in a)
        {
            var y = b.Single(s => s.Index == x.Index);
            Assert.Equal(x.Slots.Length, y.Slots.Length);
            Assert.Equal(x.Triangles.Length, y.Triangles.Length);
            Assert.Equal(x.Pos, y.Pos[..x.Pos.Length]);
            Assert.Equal(Carried(before, x), Carried(after, y));
            added += y.Pos.Length - x.Pos.Length;
            for (int i = 0; i < x.Slots.Length; i++)
            {
                if (y.Slots[i] < x.Pos.Length) { Assert.Equal(x.Slots[i], y.Slots[i]); continue; }
                Assert.Equal(x.Pos[x.Slots[i]], y.Pos[y.Slots[i]]);
                // On the sheet its original was authored on: no farther out of that tile than half a percent.
                var (own, copy) = (x.Uv[x.Slots[i]], y.Uv[y.Slots[i]]);
                static bool Within(float tile, float at) => at >= tile - 0.005f && at <= tile + 1.005f;
                Assert.True(Within(MathF.Floor(own.X), copy.X) && Within(MathF.Floor(own.Y), copy.Y),
                            $"an added vertex lies off the sheet, at {copy}, a copy of one authored at {own}");
            }
        }
        return added;
    }

    /// <summary>What a corner holds besides its first uv and its binormal — position, normal, weights, bones, colour, second uv, flow —
    /// for every corner drawn, byte for byte.</summary>
    private static List<string> Carried(byte[] mdl, Skin s)
    {
        var src = SecondSkinWriter.Parse(mdl);
        int mo = src.MeshStart + s.Index * 36;
        var fields = src.Decls[s.Index].Where(e => e.Usage != 6 && !(e.Usage == 4 && e.UsageIndex == 0 && e.Type is 1 or 13))
                        .Select(e =>
                        {
                            int size = e.Type switch { 0 => 4, 1 => 8, 2 => 12, 3 => 16, 14 or 16 or 17 => 8, _ => 4 };
                            bool pair = e.Usage == 4 && e.UsageIndex == 0;       // uv0 and uv1 in one element: the second half
                            return (e.Stream, Offset: e.Offset + (pair ? size / 2 : 0), Size: pair ? size / 2 : size);
                        }).ToList();
        return s.Slots.Select(v => string.Concat(fields.Select(f => Convert.ToHexString(mdl,
            src.Vb + (int)BitConverter.ToUInt32(mdl, mo + 20 + f.Stream * 4) + v * mdl[mo + 32 + f.Stream] + f.Offset, f.Size)))).ToList();
    }

    /// <summary>uv0 of each mesh's own vertices, in order, as <see cref="SecondSkinWriter.TryReadLod0Geometry"/> gives a model
    /// nothing was added to.</summary>
    internal static float[] OwnUvs(byte[] before, byte[] after, Func<string, bool> was, Func<string, bool> now)
    {
        var b = Read(after, now);
        return Read(before, was).SelectMany(x => b.Single(s => s.Index == x.Index).Uv.Take(x.Pos.Length)).SelectMany(u => new[] { u.X, u.Y }).ToArray();
    }
}
