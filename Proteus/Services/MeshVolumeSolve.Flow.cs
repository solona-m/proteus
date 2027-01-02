using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services.HairFlow;
using Vec3 = Proteus.Services.SecondSkinWriter.Vec3;

namespace Proteus.Services;

/// <summary>
/// The hair flow brush: the direction each strand runs, combed along a drag or blended into what is near it.
/// <para/>
/// Kept per VERTEX, unlike everything else here. A hair card is double-sided, so its welded normals cancel, and crossing cards
/// share points but not directions. Only how hard the brush reaches a vertex comes from its node. It is lighting data, so two
/// vertices at one place disagreeing opens no crack.
/// </summary>
internal sealed partial class MeshVolumeSolve
{
    /// <summary>A node's directions before a stroke first changed them, in <see cref="flowVerts"/>' order.</summary>
    private sealed record FlowWas(Vector3[] Now, bool[] Set);

    /// <summary>How wide a smoothing grid cell is against the brush.</summary>
    private const float FlowCell = 0.25f;

    private HairFlowData? flowData;
    private HashSet<int> flowMeshes = [];

    /// <summary>Every vertex of each node, shape spares aside. Fixed once read: undo records go by its order.</summary>
    private int[][] flowVerts = [];

    /// <summary>The vertices a brush may turn, locks aside.</summary>
    private bool[] flowOpen = [];
    private Vector3[] flowNow = [], flowInitial = [], flowSeed = [];
    private bool[] flowSet = [];
    private int flowSetCount;
    private Vector3[] flowBefore = [];
    private bool[] flowSetBefore = [];
    private IReadOnlyList<Vector3> flowNormals = [], flowPositions = [];

    /// <summary>The directions have been read: <see cref="UseFlow"/> was called.</summary>
    public bool FlowReady => flowData != null;

    /// <summary>Any vertex was combed.</summary>
    public bool FlowEdited => flowSetCount > 0;

    /// <summary>How many vertices were combed.</summary>
    public int FlowSetCount => flowSetCount;

    /// <summary>Bumped whenever any direction changes, so a view can tell when to rebuild what it draws.</summary>
    public int FlowVersion { get; private set; }

    /// <summary>The direction at a vertex now, tip to root, unit length; zero where there is none.</summary>
    public Vector3 FlowAt(int vertex) => flowNow.Length > 0 ? flowNow[vertex] : default;

    /// <summary>Whether the vertex was combed.</summary>
    public bool FlowSetAt(int vertex) => flowSet.Length > 0 && flowSet[vertex];

    /// <summary>Whether a brush may turn the vertex, locks aside.</summary>
    public bool FlowCombable(int vertex) => flowOpen.Length > 0 && flowOpen[vertex];

    HairFlowEdit? IMeshEdit.Flow
        => FlowEdited ? new HairFlowEdit(flowData!, flowMeshes, flowSet, flowNow, flowSeed) : null;

    /// <summary>The directions read, or null before <see cref="UseFlow(FlowStart, IReadOnlyDictionary{int, HairFlowMeshes.Answer})"/>.</summary>
    public HairFlowData? FlowData => flowData;

    /// <summary>What taking up a model's directions needs worked out first.</summary>
    /// <param name="Initial">What each vertex shows before it is combed.</param>
    /// <param name="Verts">See <see cref="flowVerts"/>.</param>
    internal sealed record FlowStart(HairFlowData Data, Vector3[] Seed, Vector3[] Initial, int[][] Verts);

    /// <summary>The slow part of taking up a model's directions. Any thread: it reads only what is fixed once the solve is
    /// built, and changes nothing.</summary>
    /// <param name="data">Read from the model this solve was built over.</param>
    public FlowStart PrepareFlow(HairFlowData data)
    {
        if (data.Count != basePos.Length) throw new ArgumentException("another model's directions", nameof(data));
        var seed = data.Seed(basePos.Select(V).ToArray(), baseNrm.Select(V).ToArray());
        // A mesh that stores none shows what it would be given; an empty spot among stored ones stays empty.
        var initial = (Vector3[])data.Stored.Clone();
        foreach (var span in data.Spans)
            if (!data.MeshesWithElement.Contains(span.Mesh))
                Array.Copy(seed, span.BaseVertex, initial, span.BaseVertex, span.Count);
        // A shape key's spare takes its base vertex's direction when it is written.
        var verts = new int[nodeCount][];
        Array.Fill(verts, []);
        foreach (var node in Enumerable.Range(0, data.Count).Where(v => data.SpareOf[v] < 0).GroupBy(v => nodeOf[v]))
            verts[node.Key] = node.ToArray();
        return new FlowStart(data, seed, initial, verts);
    }

    /// <inheritdoc cref="UseFlow(FlowStart, IReadOnlyDictionary{int, HairFlowMeshes.Answer})"/>
    public void UseFlow(HairFlowData data, IReadOnlyDictionary<int, HairFlowMeshes.Answer> answers) => UseFlow(PrepareFlow(data), answers);

    /// <summary>
    /// Give the brush the model's directions. Called again for the same model it only takes the new <paramref name="answers"/>;
    /// what was combed stays.
    /// </summary>
    public void UseFlow(FlowStart start, IReadOnlyDictionary<int, HairFlowMeshes.Answer> answers)
    {
        if (flowData == null)
        {
            var data = flowData = start.Data;
            (flowSeed, flowInitial, flowVerts) = (start.Seed, start.Initial, start.Verts);
            flowNow = (Vector3[])flowInitial.Clone();
            flowSet = new bool[data.Count];
            flowNormals = new View(data.Count, v => V(vertNrm[v]) is var n && n != Vector3.Zero ? n : V(nodeNormal[nodeOf[v]]));
            flowPositions = new View(data.Count, v => V(nodeAt[nodeOf[v]]) + V(nodeDelta[nodeOf[v]]));
            flowOpen = new bool[data.Count];
        }
        JudgeFlow(answers);
    }

    /// <summary>Take new answers to which meshes can be combed; what was combed stays.</summary>
    public void JudgeFlow(IReadOnlyDictionary<int, HairFlowMeshes.Answer> answers)
    {
        if (flowData is not { } data) return;
        flowMeshes = answers.Where(a => a.Value == HairFlowMeshes.Answer.Combable).Select(a => a.Key).ToHashSet();
        foreach (var span in data.Spans)
            for (int v = span.BaseVertex; v < span.BaseVertex + span.Count; v++)
                flowOpen[v] = flowMeshes.Contains(span.Mesh) && data.SpareOf[v] < 0 && !skin[nodeOf[v]];
        FlowVersion++;
    }

    /// <summary>One dab of the comb: turn the strands under it along the drag, root to tip.</summary>
    /// <param name="drag">The way the brush went, in the model's space.</param>
    /// <param name="toViewer">From the hair to the eye.</param>
    /// <param name="rate">0..1: how much of the way the middle of the brush turns.</param>
    /// <param name="mirror">Also comb the mirror image across the body's midline — see <see cref="DabWeight"/>.</param>
    /// <returns>How many vertices changed.</returns>
    public int CombFlow(Vector3 centre, float radius, Vector3 drag, Vector3 toViewer, float rate, bool mirror = false)
        => DabFlow(centre, radius, rate, mirror, (touched, mirrored) =>
        {
            HairFlowField.Comb(flowNow, flowSet, touched, drag, toViewer, flowNormals, rate);
            var flip = new Vector3(-1f, 1f, 1f);
            HairFlowField.Comb(flowNow, flowSet, mirrored, drag * flip, toViewer * flip, flowNormals, rate);
        });

    /// <summary>One dab of smoothing: blend the directions under it into each other.</summary>
    /// <inheritdoc cref="CombFlow"/>
    public int SmoothFlow(Vector3 centre, float radius, float rate, bool mirror = false)
        => DabFlow(centre, radius, rate, mirror, (touched, mirrored) =>
            HairFlowField.Smooth(flowNow, flowSet, [.. touched, .. mirrored], flowPositions, flowNormals, radius * FlowCell, rate));

    private int DabFlow(Vector3 centre, float radius, float rate, bool mirror,
                        Action<List<HairFlowField.Touch>, List<HairFlowField.Touch>> dab)
    {
        if (!FlowReady || !(radius > 0f) || !(rate > 0f)) return 0;
        var c = new Vec3(centre.X, centre.Y, centre.Z);
        mirror = MirrorAt(centre, mirror);
        var nodes = new List<int>();
        List<HairFlowField.Touch> touched = [], mirrored = [];
        for (int n = 0; n < nodeCount; n++)
        {
            if (locked[n] || !FlowOpen(n)) continue;
            float w = DabWeight(n, c, radius, mirror, out bool far);
            if (w <= 0f) continue;
            nodes.Add(n);
            foreach (int v in flowVerts[n])
                if (flowOpen[v]) (far ? mirrored : touched).Add(new(v, w));
        }
        return nodes.Count == 0 ? 0 : ChangeFlow(nodes, () => dab(touched, mirrored));
    }

    /// <summary>
    /// Give every hair part that is not locked the direction its UVs run in, on the hair as it is shaped now. Its own undo step.
    /// </summary>
    /// <returns>How many vertices changed.</returns>
    public int FlowFromUv()
    {
        if (!FlowReady) return 0;
        if (StrokeOpen) EndStroke();
        var nodes = Enumerable.Range(0, nodeCount).Where(n => !locked[n] && FlowOpen(n)).ToList();
        if (nodes.Count == 0) return 0;
        var seed = flowData!.Seed(flowPositions, flowNormals);
        int changed = ChangeFlow(nodes, () =>
        {
            foreach (int n in nodes)
            foreach (int v in flowVerts[n])
                if (flowOpen[v]) (flowNow[v], flowSet[v]) = (seed[v], true);
        });
        EndStroke();
        return changed;
    }

    /// <summary>Take another size's combed directions: see <see cref="BrushTransfer"/>. Not an undo step.</summary>
    /// <param name="samples">Per vertex; null where the other size was not combed.</param>
    public void ImportFlow(IReadOnlyList<Vector3?> samples)
    {
        for (int v = 0; v < flowOpen.Length; v++)
        {
            if (!flowOpen[v] || samples[v] is not { } s || HairFlowData.InSurface(s, flowNormals[v]) is not { } d) continue;
            flowNow[v] = d;
            if (!flowSet[v]) { flowSet[v] = true; flowSetCount++; }
        }
        FlowVersion++;
        Dirty = AnyEdit();
    }

    /// <summary>Run <paramref name="change"/> as part of a stroke, recording what it may touch first.</summary>
    private int ChangeFlow(List<int> nodes, Action change)
    {
        if (stroke == null) BeginOp(skinMay: false);
        stroke ??= [];
        strokeFlows = true;

        // Flat and reused: a wide brush reaches every strand there is, and a record of its own for each on every dab
        // cost more than the combing.
        int size = 0;
        foreach (int n in nodes) size += flowVerts[n].Length;
        if (flowBefore.Length < size) (flowBefore, flowSetBefore) = (new Vector3[size], new bool[size]);
        int at = 0;
        foreach (int n in nodes)
        foreach (int v in flowVerts[n]) { flowBefore[at] = flowNow[v]; flowSetBefore[at++] = flowSet[v]; }
        change();

        int changed = 0;
        at = 0;
        foreach (int n in nodes)
        {
            var verts = flowVerts[n];
            int first = at, was = changed;
            foreach (int v in verts)
            {
                if (flowSet[v] != flowSetBefore[at]) { flowSetCount++; changed++; }
                else if (flowNow[v] != flowBefore[at]) changed++;
                at++;
            }
            if (changed == was) continue;
            // As the stroke found it, so undo is exact: a dab before this one may have recorded it already.
            var start = stroke.TryGetValue(n, out var recorded) ? recorded : Snapshot(n);
            if (start.Flow == null)
                stroke[n] = start with { Flow = new FlowWas(flowBefore[first..(first + verts.Length)], flowSetBefore[first..(first + verts.Length)]) };
        }
        if (changed > 0)
        {
            FlowVersion++;
            Dirty = true;
        }
        return changed;
    }

    private bool FlowOpen(int n)
    {
        foreach (int v in flowVerts[n])
            if (flowOpen[v]) return true;
        return false;
    }

    private bool FlowChanged(int n, FlowWas? was)
    {
        for (int k = 0; was != null && k < was.Now.Length; k++)
            if (flowNow[flowVerts[n][k]] != was.Now[k] || flowSet[flowVerts[n][k]] != was.Set[k]) return true;
        return false;
    }

    private void RestoreFlow(int n, FlowWas? was)
    {
        if (was == null) return;
        for (int k = 0; k < was.Now.Length; k++)
        {
            int v = flowVerts[n][k];
            if (flowSet[v] && !was.Set[k]) flowSetCount--;
            (flowNow[v], flowSet[v]) = (was.Now[k], was.Set[k]);
        }
        FlowVersion++;
    }

    private void ResetFlow()
    {
        if (!FlowReady) return;
        Array.Copy(flowInitial, flowNow, flowNow.Length);
        Array.Clear(flowSet);
        flowSetCount = 0;
        FlowVersion++;
    }

    private static Vector3 V(Vec3 v) => new(v.X, v.Y, v.Z);

    /// <summary>A per-vertex value as the edit has it now, worked out when asked for.</summary>
    private sealed class View(int count, Func<int, Vector3> at) : IReadOnlyList<Vector3>
    {
        public int Count => count;
        public Vector3 this[int index] => at(index);
        public IEnumerator<Vector3> GetEnumerator() => Enumerable.Range(0, count).Select(at).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
