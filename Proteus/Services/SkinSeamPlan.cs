using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Proteus.Services;

/// <summary>
/// What one mesh of skin needs once its uvs were converted to another body layout, vertex by vertex: which triangles lie
/// across a seam of the new layout, the corner vertices that put each of them on one side of it, and how far every
/// vertex's tangent frame must turn to follow the new uvs. Pure: no file is read or written here (see
/// <see cref="ModelSkinSeamWriter"/>).
/// <para/>
/// A crossing is a JUMP in the map between two points a pixel apart, not a stretched triangle: bodies stretch their own
/// skin between the toes as much as a seam does. A crossing triangle goes to the side its centre is on, and a corner
/// past the seam stops at the last point before it, so every uv written is one the map returned.
/// <para/>
/// The author's frame is TURNED by the angle the uvs turned, not rebuilt from the uvs: between the toes the map folds, and
/// a frame measured there is noise.
/// </summary>
internal static class SkinSeamPlan
{
    /// <summary>The transfer maps' size: uv distances are measured in its pixels.</summary>
    private const float MapPixels = 4095f;

    /// <summary>Two points a map pixel apart that land farther apart than this (in map pixels) lie across a seam. The maps'
    /// own stretch reaches about 7.</summary>
    private const float Jump = 8f;

    /// <summary>A uv more than this many sheets off its tile (or no number at all) is no place on the map: some mods ship such
    /// vertices, and a walk to one would not end.</summary>
    private const float Reach = 2f;

    /// <summary>How often each vertex's turn is averaged with its neighbours'.</summary>
    private const int SmoothPasses = 2;

    /// <param name="Source">uv0 as authored.</param>
    /// <param name="Shift">The whole sheets each vertex's uv lies off the [0,1] tile.</param>
    /// <param name="Sides">Each vertex's side of the body, as the conversion read it (0 reads as +X).</param>
    /// <param name="Slots">The mesh's index run.</param>
    /// <param name="Triangles">Each triangle's first slot in <paramref name="Slots"/>.</param>
    /// <param name="Morphs">Shape-key values: the slot each re-points, and the vertex it draws there instead.</param>
    /// <param name="Mirrored">The source layout is one side's sheet, used by both (gen2, a man's vanilla body).</param>
    internal sealed record Input(Vector3[] Positions, Vector3[] Normals, (float U, float V)[] Source, (float U, float V)[] Shift,
                                 sbyte[] Sides, ushort[] Slots, int[] Triangles,
                                 IReadOnlyList<(int Slot, ushort Replacement)> Morphs, bool Mirrored);

    /// <param name="Added">The new vertices, after the mesh's own: the vertex each copies, and its uv0.</param>
    /// <param name="Slots">The index run over the mesh's own and the added vertices.</param>
    /// <param name="Morphs">Each shape-key value's replacement vertex, in the order given.</param>
    /// <param name="Turn">Per vertex, added ones too, the turn about its normal, as a unit complex number.</param>
    /// <param name="Flip">Per vertex, whether its handedness turns over.</param>
    /// <param name="Crossing">Triangles across a seam.</param>
    /// <param name="Left">Triangles left smeared: partly off the map, or across a seam when not splitting.</param>
    /// <param name="Filled">Vertices whose turn came from their neighbours, having no measurable one of their own.</param>
    internal sealed record Result(IReadOnlyList<(int Of, float U, float V)> Added, int[] Slots, int[] Morphs, Complex32[] Turn,
                                  bool[] Flip, int Crossing, int Left, int Filled);

    /// <summary>A turn: cosine and sine.</summary>
    internal readonly record struct Complex32(float Cos, float Sin)
    {
        internal static readonly Complex32 None = new(1f, 0f);
        internal bool IsZero => Cos == 0f && Sin == 0f;
        public static Complex32 operator +(Complex32 a, Complex32 b) => new(a.Cos + b.Cos, a.Sin + b.Sin);

        /// <summary>Scaled to length 1, or zero when there is no direction in it.</summary>
        internal Complex32 Unit()
        {
            float l = MathF.Sqrt(Cos * Cos + Sin * Sin);
            return l > 1e-9f ? new(Cos / l, Sin / l) : default;
        }
    }

    /// <param name="convert">The conversion the mesh's uvs went through.</param>
    /// <param name="split">False adds no vertex: crossing triangles stay as they are, and only the turns are worked out.</param>
    internal static Result Make(Input input, UVRemapService.UvConversion convert, bool split)
    {
        var seams = new Seams(input, convert);
        seams.Place(split);
        var (turn, filled) = Turns(input, seams);
        var flip = new bool[seams.Uv.Count];
        if (input.Mirrored)
            for (int v = 0; v < flip.Length; v++) flip[v] = seams.Side[v] < 0 && seams.Mapped[seams.Of[v]] != null;
        int n = input.Positions.Length;
        var added = Enumerable.Range(n, seams.Uv.Count - n).Select(v =>
        {
            int of = seams.Of[v];
            return (of, seams.Uv[v].X + input.Shift[of].U, seams.Uv[v].Y + input.Shift[of].V);
        }).ToList();
        return new Result(added, seams.Slots, seams.Morphs, turn, flip, seams.Crossing, seams.Left, filled);
    }

    /// <summary>One mesh's crossing triangles, and the corners given them.</summary>
    private sealed class Seams
    {
        private readonly Input input;
        private readonly UVRemapService.UvConversion convert;
        private readonly Vector2[] at;                                       // each vertex's source uv on the (doubled) sheet
        private readonly Dictionary<(int, int), bool> edges = [];
        private readonly Dictionary<int, List<int>> copies = [];

        /// <summary>Where the map sends each of the mesh's own vertices; null off the map.</summary>
        internal readonly Vector2?[] Mapped;
        internal readonly List<Vector2> Uv = [];
        internal readonly List<int> Of = [];
        internal readonly List<sbyte> Side = [];
        internal readonly int[] Slots, Morphs;
        /// <summary>Per triangle: drawn smeared, so it says nothing about the turn.</summary>
        internal readonly bool[] Smeared;
        /// <summary>Per triangle, its side of the body.</summary>
        internal readonly sbyte[] TriangleSide;
        internal int Crossing, Left;

        internal Seams(Input input, UVRemapService.UvConversion convert)
        {
            this.input = input;
            this.convert = convert;
            int n = input.Positions.Length;
            at = new Vector2[n];
            Mapped = new Vector2?[n];
            for (int v = 0; v < n; v++)
            {
                at[v] = OnSheet(v, input.Sides[v]);
                Mapped[v] = MathF.Abs(at[v].X) <= Reach && MathF.Abs(at[v].Y) <= Reach ? Map(at[v]) : null;
                Uv.Add(Mapped[v] ?? new Vector2(input.Source[v].U - input.Shift[v].U, input.Source[v].V - input.Shift[v].V));
                Of.Add(v);
                Side.Add(input.Sides[v]);
            }
            Slots = Array.ConvertAll(input.Slots, s => (int)s);
            Morphs = input.Morphs.Select(m => (int)m.Replacement).ToArray();
            Smeared = new bool[input.Triangles.Length];
            TriangleSide = new sbyte[input.Triangles.Length];
        }

        /// <summary>A vertex's source uv with its whole sheets off; of a mirrored sheet, on the half of the doubled one that
        /// <paramref name="side"/> is.</summary>
        private Vector2 OnSheet(int v, int side)
        {
            float u = input.Source[v].U - input.Shift[v].U, w = input.Source[v].V - input.Shift[v].V;
            return new(!input.Mirrored ? u : side < 0 ? 0.5f - u * 0.5f : 0.5f + u * 0.5f, w);
        }

        private Vector2? Map(Vector2 p)
        {
            var r = input.Mirrored ? convert(MathF.Abs(p.X - 0.5f) * 2f, p.Y, p.X < 0.5f ? -1 : 1) : convert(p.X, p.Y, 0);
            return r is { } q && float.IsFinite(q.U) && float.IsFinite(q.V) ? new Vector2(Math.Clamp(q.U, 0f, 1f), q.V) : null;
        }

        private static float Pixels(Vector2 a, Vector2 b) => Vector2.Distance(a, b) * MapPixels;

        /// <summary>Whether a seam lies between two vertices: halve the edge, keeping the half with the larger jump, down to a
        /// map pixel.</summary>
        private bool Crosses(int p, int q)
        {
            var key = p < q ? (p, q) : (q, p);
            if (edges.TryGetValue(key, out bool known)) return known;
            return edges[key] = Measure();

            bool Measure()
            {
                var (a, b) = (at[key.Item1], at[key.Item2]);
                var (fa, fb) = (Mapped[key.Item1]!.Value, Mapped[key.Item2]!.Value);
                // Half a doubled sheet apart is the back of the body, where the two sides' outer edges meet.
                if (input.Mirrored && MathF.Abs(a.X - b.X) > 0.5f) return true;
                if (!(Pixels(fa, fb) > Jump)) return false;
                for (float left = Pixels(a, b); left > 1f; left *= 0.5f)
                {
                    var m = (a + b) * 0.5f;
                    if (Map(m) is not { } fm) return true;
                    if (Vector2.DistanceSquared(fa, fm) >= Vector2.DistanceSquared(fm, fb)) (b, fb) = (m, fm);
                    else (a, fa) = (m, fm);
                }
                return Pixels(fa, fb) > Jump;
            }
        }

        internal void Place(bool split)
        {
            var slotTriangle = new Dictionary<int, int>();
            int n = input.Positions.Length;
            for (int t = 0; t < input.Triangles.Length; t++)
            {
                int slot = input.Triangles[t];
                int a = input.Slots[slot], b = input.Slots[slot + 1], c = input.Slots[slot + 2];
                TriangleSide[t] = SideOf(a, b, c);
                for (int k = 0; k < 3; k++) slotTriangle.TryAdd(slot + k, t);
                int mapped = (Mapped[a] != null ? 1 : 0) + (Mapped[b] != null ? 1 : 0) + (Mapped[c] != null ? 1 : 0);
                if (mapped < 3)
                {
                    Smeared[t] = true;
                    if (mapped > 0) Left++;                                   // wholly off the map, it is drawn as authored
                    continue;
                }
                if (!Crosses(a, b) && !Crosses(b, c) && !Crosses(c, a)) continue;
                Crossing++;
                var centre = Centre(t);
                if (!split || Map(centre) is not { } from) { Smeared[t] = true; Left++; continue; }
                for (int k = 0; k < 3; k++)
                    Slots[slot + k] = Corner(input.Slots[slot + k], centre, from, TriangleSide[t]);
            }

            if (!split) return;
            for (int i = 0; i < Morphs.Length; i++)
            {
                var (slot, r) = input.Morphs[i];
                if (r >= n || Mapped[r] == null || !slotTriangle.TryGetValue(slot, out int t) || Smeared[t]) continue;
                int first = input.Triangles[t], k = slot - first;
                int p = input.Slots[first + (k + 1) % 3], q = input.Slots[first + (k + 2) % 3];
                bool moved = Slots[first] >= n || Slots[first + 1] >= n || Slots[first + 2] >= n;
                if (!moved && !Crosses(r, p) && !Crosses(r, q)) continue;
                var centre = Centre(t);
                if (Map(centre) is { } from) Morphs[i] = Corner(r, centre, from, TriangleSide[t]);
            }
        }

        /// <summary>The side a triangle's corners off the midline are on; where they disagree, or none is, its centre's.</summary>
        private sbyte SideOf(int a, int b, int c)
        {
            float x = input.Positions[a].X, y = input.Positions[b].X, z = input.Positions[c].X;
            bool plus = MathF.Max(x, MathF.Max(y, z)) > SurfaceMirror.Midline, minus = MathF.Min(x, MathF.Min(y, z)) < -SurfaceMirror.Midline;
            return plus != minus ? plus ? (sbyte)1 : (sbyte)-1 : x + y + z >= 0f ? (sbyte)1 : (sbyte)-1;
        }

        /// <summary>A corner's source uv as a triangle on <paramref name="side"/> reads it. Over the front midline a doubled
        /// sheet is one surface, so a corner past it stays past it; over the back it is the sheet's other edge.</summary>
        private Vector2 Read(int v, int side)
        {
            if (!input.Mirrored) return at[v];
            var own = OnSheet(v, side);
            return MathF.Abs(at[v].X - own.X) > 0.5f ? own : at[v];
        }

        private Vector2 Centre(int t)
        {
            int slot = input.Triangles[t], side = TriangleSide[t];
            return (Read(input.Slots[slot], side) + Read(input.Slots[slot + 1], side) + Read(input.Slots[slot + 2], side)) / 3f;
        }

        /// <summary>The vertex to draw for <paramref name="v"/> in a triangle centred at <paramref name="centre"/>: itself where
        /// no seam lies between, else a copy of it at the last point before the seam.</summary>
        private int Corner(int v, Vector2 centre, Vector2 from, sbyte side)
        {
            var to = Read(v, side);
            int steps = Math.Max(1, (int)MathF.Ceiling(Pixels(centre, to)));
            var last = from;
            for (int i = 1; i <= steps; i++)
            {
                if (Map(Vector2.Lerp(centre, to, i / (float)steps)) is not { } next || Pixels(next, last) > Jump) break;
                last = next;
            }
            if (Pixels(last, Mapped[v]!.Value) <= Jump) return v;
            if (!copies.TryGetValue(v, out var mine)) copies[v] = mine = [];
            foreach (int w in mine)
                if (Side[w] == side && Pixels(Uv[w], last) <= Jump) return w;
            Uv.Add(last);
            Of.Add(v);
            Side.Add(side);
            mine.Add(Uv.Count - 1);
            return Uv.Count - 1;
        }
    }

    /// <summary>How far each vertex's frame turns about its normal, and how many vertices took theirs from others.</summary>
    private static (Complex32[] Turn, int Filled) Turns(Input input, Seams seams)
    {
        int n = seams.Uv.Count;
        var turn = new Complex32[n];
        var used = new bool[n];
        // Skin the map has no place for kept its uvs, so it keeps its frame, and says nothing about its neighbours'.
        bool Pinned(int v) => seams.Mapped[seams.Of[v]] == null;
        var links = new List<ulong>(input.Triangles.Length * 6);

        for (int t = 0; t < input.Triangles.Length; t++)
        {
            int slot = input.Triangles[t];
            int a = seams.Slots[slot], b = seams.Slots[slot + 1], c = seams.Slots[slot + 2];
            used[a] = used[b] = used[c] = true;
            Link(a, b); Link(b, c); Link(c, a);
            if (seams.Smeared[t] || TriangleTurn(input, seams, t, a, b, c) is not { } z) continue;
            turn[a] += z; turn[b] += z; turn[c] += z;
        }
        void Link(int p, int q)
        {
            if (p == q || Pinned(p) || Pinned(q)) return;
            links.Add((ulong)(uint)p << 32 | (uint)q);
            links.Add((ulong)(uint)q << 32 | (uint)p);
        }

        // Each vertex's neighbours, once each: the sorted links, and where each vertex's begin.
        links.Sort();
        var to = new List<int>(links.Count);
        var start = new int[n + 1];
        for (int i = 0; i < links.Count; i++)
        {
            if (i > 0 && links[i] == links[i - 1]) continue;
            to.Add((int)(uint)links[i]);
            start[(int)(links[i] >> 32) + 1]++;
        }
        for (int v = 0; v < n; v++) start[v + 1] += start[v];
        Complex32 Around(int v)
        {
            var sum = default(Complex32);
            for (int i = start[v]; i < start[v + 1]; i++) sum += turn[to[i]];
            return sum;
        }

        for (int v = 0; v < n; v++) turn[v] = turn[v].Unit();
        var empty = Enumerable.Range(0, n).Where(v => used[v] && !Pinned(v) && turn[v].IsZero).ToList();
        int filled = empty.Count;
        if (filled > 0) Fill(input, seams, turn, used, empty, Around);

        for (int pass = 0; pass < SmoothPasses; pass++)
        {
            var next = (Complex32[])turn.Clone();
            for (int v = 0; v < n; v++)
                if (used[v] && !Pinned(v) && (turn[v] + Around(v)).Unit() is { IsZero: false } mean) next[v] = mean;
            turn = next;
        }

        // A shape key's vertex is in no triangle of its own: it turns with the vertex it is drawn in place of.
        var morphed = new Dictionary<int, Complex32>();
        for (int i = 0; i < seams.Morphs.Length; i++)
        {
            int r = seams.Morphs[i], slot = input.Morphs[i].Slot;
            if (r >= n || used[r] || Pinned(r) || slot < 0 || slot >= seams.Slots.Length) continue;
            int drawn = seams.Slots[slot];
            var z = drawn < n && used[drawn] && !Pinned(drawn) ? turn[drawn] : default;
            morphed[r] = morphed.GetValueOrDefault(r) + z;
        }
        // One drawn in place of skin that is off the map has no such vertex, and takes its side of the body's.
        foreach (var (r, sum) in morphed) turn[r] = sum.IsZero ? SideMean(input, seams, turn, used, r) : sum.Unit();
        for (int v = 0; v < n; v++) if (turn[v].IsZero) turn[v] = Complex32.None;
        return (turn, filled);
    }

    /// <summary>Give every vertex without a turn its neighbours', round by round; a patch with none at all takes its
    /// vertices' other copies', and failing that the average of its side of the body.</summary>
    private static void Fill(Input input, Seams seams, Complex32[] turn, bool[] used, List<int> empty,
                             Func<int, Complex32> around)
    {
        var copies = new Dictionary<int, Complex32>();
        while (empty.Count > 0)
        {
            var found = Found(around);
            if (found.Count == 0)
            {
                copies.Clear();
                for (int v = 0; v < turn.Length; v++)
                    if (used[v] && !turn[v].IsZero) copies[seams.Of[v]] = copies.GetValueOrDefault(seams.Of[v]) + turn[v];
                found = Found(v => copies.GetValueOrDefault(seams.Of[v]));
            }
            if (found.Count == 0)
            {
                // The average is the same for every vertex of a side.
                var mean = empty.GroupBy(v => Minus(input, seams, v)).ToDictionary(g => g.Key, g => SideMean(input, seams, turn, used, g.First()));
                found = empty.Select(v => (v, mean[Minus(input, seams, v)])).ToList();
            }
            foreach (var (v, z) in found) turn[v] = z;
            empty.RemoveAll(v => !turn[v].IsZero);
        }

        List<(int V, Complex32 Turn)> Found(Func<int, Complex32> from)
            => empty.Select(v => (V: v, Turn: from(v).Unit())).Where(x => !x.Turn.IsZero).ToList();
    }

    private static bool Minus(Input input, Seams seams, int v) => input.Positions[seams.Of[v]].X < 0f;

    /// <summary>The average turn of the drawn, converted vertices on <paramref name="like"/>'s side of the body; no turn when
    /// there is none to average.</summary>
    private static Complex32 SideMean(Input input, Seams seams, Complex32[] turn, bool[] used, int like)
    {
        var sum = default(Complex32);
        for (int v = 0; v < turn.Length; v++)
            if (used[v] && seams.Mapped[seams.Of[v]] != null && Minus(input, seams, v) == Minus(input, seams, like)) sum += turn[v];
        return sum.Unit() is { IsZero: false } mean ? mean : Complex32.None;
    }

    /// <summary>The angle, about its outward normal, from a triangle's dP/dv under the old uvs to that under the new, weighted
    /// by its area; null where either is unmeasurable, or the map turned the triangle over where it should not have.</summary>
    private static Complex32? TriangleTurn(Input input, Seams seams, int t, int a, int b, int c)
    {
        int oa = seams.Of[a], ob = seams.Of[b], oc = seams.Of[c];
        Vector3 e1 = input.Positions[ob] - input.Positions[oa], e2 = input.Positions[oc] - input.Positions[oa];
        var face = Vector3.Cross(e1, e2);
        float area = face.Length();
        if (area < 1e-14f) return null;
        Vector2 Old(int v) => new(input.Source[v].U - input.Shift[v].U, input.Source[v].V - input.Shift[v].V);
        if (AlongV(e1, e2, Old(oa), Old(ob), Old(oc)) is not { } was) return null;
        if (AlongV(e1, e2, seams.Uv[a], seams.Uv[b], seams.Uv[c]) is not { } now) return null;
        bool over = was.Over != now.Over, expected = input.Mirrored && seams.TriangleSide[t] < 0;
        if (over != expected) return null;                                     // a fold in the map
        face /= area;
        if (Vector3.Dot(face, input.Normals[oa] + input.Normals[ob] + input.Normals[oc]) < 0f) face = -face;
        var z = new Complex32(Vector3.Dot(was.Dir, now.Dir), Vector3.Dot(Vector3.Cross(was.Dir, now.Dir), face)).Unit();
        return new Complex32(z.Cos * area, z.Sin * area);
    }

    /// <summary>A triangle's unit dP/dv, and whether its uvs wind against it; null for uvs with no area.</summary>
    private static (Vector3 Dir, bool Over)? AlongV(Vector3 e1, Vector3 e2, Vector2 a, Vector2 b, Vector2 c)
    {
        Vector2 d1 = b - a, d2 = c - a;
        float det = d1.X * d2.Y - d2.X * d1.Y;
        if (MathF.Abs(det) < 1e-12f) return null;
        var dir = (e2 * d1.X - e1 * d2.X) / det;
        float l = dir.Length();
        return l > 1e-9f ? (dir / l, det < 0f) : null;
    }
}
