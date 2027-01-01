using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;

namespace Proteus.Services.HairFlow;

/// <summary>
/// Turning hair directions: combing them along a drag, and blending them into their neighbours. Always by rotation within the
/// surface, since averaging two opposite vectors leaves nothing and nothing is not a direction (<see cref="HairFlowData"/>).
/// <para/>
/// Pure: <c>current</c> holds one direction per vertex (zero = none) and <c>set</c> which ones were ever changed.
/// </summary>
internal static class HairFlowField
{
    /// <summary>A turn past this goes the same way round for every vertex of a dab, or neighbours would part and leave a swirl.</summary>
    private const float ReverseTurn = 150f * MathF.PI / 180f;

    /// <summary>Seen this edge-on, a surface is no longer projected onto along the view: the result would run off.</summary>
    private const float EdgeOn = 0.25f;

    /// <summary>A blend this weak against what went into it is neighbours cancelling out.</summary>
    private const float Cancels = 0.1f;

    /// <param name="Vertex">Index into the directions.</param>
    /// <param name="Weight">How strongly the brush reaches it, 0..1.</param>
    internal readonly record struct Touch(int Vertex, float Weight);

    /// <summary>
    /// Turn the strands under the brush along a drag from root to tip.
    /// </summary>
    /// <param name="drag">The way the mouse went, in the model's space. Stored negated: directions point to the root.</param>
    /// <param name="toViewer">From the hair to the eye. The result is parallel to the drag as seen from there.</param>
    /// <param name="normals">The surface as edited now.</param>
    /// <param name="rate">How much of the way a fully touched vertex turns, 0..1.</param>
    internal static void Comb(Vector3[] current, bool[] set, IReadOnlyList<Touch> touched, Vector3 drag, Vector3 toViewer,
                              IReadOnlyList<Vector3> normals, float rate)
    {
        if (HairFlowData.Unit(drag) is not { } along || HairFlowData.Unit(toViewer) is not { } eye) return;
        along = -along;
        foreach (var (v, weight) in touched)
        {
            float amount = Math.Clamp(weight * rate, 0f, 1f);
            if (!(amount > 0f) || HairFlowData.Unit(normals[v]) is not { } n) continue;
            float facing = Vector3.Dot(n, eye);
            var flat = MathF.Abs(facing) >= EdgeOn ? along - eye * (Vector3.Dot(along, n) / facing) : along;
            if (HairFlowData.InSurface(flat, n) is not { } target) continue;   // the drag runs straight into the surface
            Turn(current, set, v, n, target, amount, facing < 0f ? -1f : 1f);
        }
    }

    /// <summary>
    /// Blend the directions under the brush into each other, by place alone: hair is separate cards and split UVs, so a
    /// neighbour is whatever is near. Each grid cell is summed once and every point blends the cells around it, so the cost
    /// follows the number of points, not its square.
    /// </summary>
    /// <param name="cell">The grid's size: about how far a direction reaches in one go.</param>
    internal static void Smooth(Vector3[] current, bool[] set, IReadOnlyList<Touch> touched, IReadOnlyList<Vector3> positions,
                                IReadOnlyList<Vector3> normals, float cell, float rate)
    {
        if (!(cell > 0f)) return;
        var index = new Dictionary<(int, int, int), int>();
        var cells = new List<(Vector3 Directions, Vector3 Places, int Count, (int X, int Y, int Z) Key)>();
        var cellOf = new int[touched.Count];
        for (int i = 0; i < touched.Count; i++)
        {
            var p = positions[touched[i].Vertex];
            cellOf[i] = -1;
            if (!float.IsFinite(p.X + p.Y + p.Z)) continue;
            var key = ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));
            if (!index.TryGetValue(key, out int at))
            {
                index[key] = at = cells.Count;
                cells.Add((Vector3.Zero, Vector3.Zero, 0, key));
            }
            cellOf[i] = at;
            var d = current[touched[i].Vertex];
            if (d == Vector3.Zero) continue;
            var c = cells[at];
            cells[at] = (c.Directions + d, c.Places + p, c.Count + 1, c.Key);
        }

        var around = new int[cells.Count][];
        for (int i = 0; i < around.Length; i++)
        {
            var (x, y, z) = cells[i].Key;
            var near = new List<int>(27);
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dz = -1; dz <= 1; dz++)
                if (index.TryGetValue((x + dx, y + dy, z + dz), out int at) && cells[at].Count > 0) near.Add(at);
            around[i] = near.ToArray();
        }

        // Every target from the directions as they were, and only then the turning.
        var targets = new Vector3[touched.Count];
        float reach = 4f * cell * cell;
        void Target(int i)
        {
            if (cellOf[i] < 0 || !(touched[i].Weight > 0f)) return;
            var p = positions[touched[i].Vertex];
            var sum = Vector3.Zero;
            float total = 0f;
            foreach (int at in around[cellOf[i]])
            {
                var c = cells[at];
                float w = 1f - Vector3.DistanceSquared(p, c.Places / c.Count) / reach;
                if (w <= 0f) continue;
                w *= w;
                sum += c.Directions * w;
                total += c.Count * w;
            }
            if (sum.Length() > Cancels * total) targets[i] = sum;
        }
        if (touched.Count < 4096) for (int i = 0; i < touched.Count; i++) Target(i);
        else Parallel.For(0, touched.Count, Target);

        for (int i = 0; i < touched.Count; i++)
        {
            int v = touched[i].Vertex;
            if (targets[i] == Vector3.Zero || HairFlowData.Unit(normals[v]) is not { } n
                || HairFlowData.InSurface(targets[i], n) is not { } target) continue;
            Turn(current, set, v, n, target, Math.Clamp(touched[i].Weight * rate, 0f, 1f), 0f);
        }
    }

    /// <summary>Turn one direction towards <paramref name="target"/> about its surface's normal. Laid into the surface first:
    /// a stored one may lean out of it after the hair was reshaped, and turning alone would keep the lean.</summary>
    /// <param name="side">Which way a near reversal goes round the normal; 0 for the shorter way.</param>
    private static void Turn(Vector3[] current, bool[] set, int v, Vector3 n, Vector3 target, float amount, float side)
    {
        if (!(amount > 0f)) return;
        set[v] = true;
        if (HairFlowData.InSurface(current[v], n) is not { } from) { current[v] = target; return; }
        float angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(from, target), n), Vector3.Dot(from, target));
        if (side != 0f && MathF.Abs(angle) > ReverseTurn && angle * side < 0f) angle += side * MathF.Tau;
        var (sin, cos) = MathF.SinCos(angle * amount);
        current[v] = Vector3.Normalize(from * cos + Vector3.Cross(n, from) * sin);
    }
}
