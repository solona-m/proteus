using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Vec3 = Proteus.Services.SecondSkinWriter.Vec3;

namespace Proteus.Services;

/// <summary>
/// One model's geometry under the brush: what the user has pushed out so far. Pure geometry — no files, mods or game.
/// Everything is decided per welded node, never per vertex: moving one copy of a seam and not its twin opens a crack.
/// The garment's own body skin holds still, unless the operation was begun with <see cref="MoveSkin"/> — see
/// MeshVolumeSolve.SkinMoves.cs.
/// </summary>
internal sealed partial class MeshVolumeSolve : IMeshEdit
{
    /// <summary>
    /// Bump when the geometry this produces changes, so an older build's edit is redone from the author's backup.
    /// Same contract as <c>HatCompatSolve.Version</c>.
    /// </summary>
    public const int Version = 3;   // 2: wind painted into the second vertex colour; 3: hair directions

    /// <summary>
    /// The furthest any point may end up from where its author put it (0.1 m): a held button applies hundreds of
    /// dabs a second, and without a cap would balloon a garment.
    /// </summary>
    public const float GarmentMaxDisplacement = 0.1f;

    /// <summary>The same ceiling for hair, twice as far: restyling moves strands further than clearing cloth does.</summary>
    public const float HairMaxDisplacement = 0.2f;

    /// <summary>The range the brush limit may be set within (10 mm to 1 m).</summary>
    public const float MinMaxDisplacement = 0.01f, MaxMaxDisplacement = 1f;

    /// <summary>
    /// This model's ceiling: <see cref="HairMaxDisplacement"/> for a hairstyle, else <see cref="GarmentMaxDisplacement"/>,
    /// until the user sets it — clamped to <see cref="MinMaxDisplacement"/>..<see cref="MaxMaxDisplacement"/>. Raising
    /// it lets the next dabs go further; lowering it never pulls back what is already painted, only what a dab touches
    /// next, so the surface does not jump under the slider.
    /// </summary>
    public float MaxDisplacement
    {
        get => maxDisplacement;
        set => maxDisplacement = Math.Clamp(value, MinMaxDisplacement, MaxMaxDisplacement);
    }

    private float maxDisplacement;

    /// <summary>A model is hair when it draws with a hair material (<c>mt_c0201h0162_hir_a.mtrl</c>).</summary>
    internal static bool IsHairMaterial(string material)
        => material.Contains("_hir", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Cell size (metres) of the skin grid used to aim the pull: big enough that a cloth point's 3×3×3
    /// neighbourhood holds the skin beneath it.
    /// </summary>
    private const float SkinCell = 0.03f;

    /// <summary>How many cells out the skin search reaches, in turn: a hand's width, a forearm's, a long skirt's.</summary>
    private static readonly int[] SkinReach = [1, 3, 8];

    /// <summary>
    /// Rounds of Taubin smoothing (a step toward the neighbours' average, then a slightly larger step back) run
    /// over each finished stroke — see <see cref="SmoothStroke"/>.
    /// </summary>
    private const int SmoothRounds = 2;
    private const float SmoothLambda = 0.5f, SmoothMu = -0.53f;
    private static readonly float[] TaubinSteps = [SmoothLambda, SmoothMu];

    private readonly Vec3[] basePos;
    private readonly Vec3[] baseNrm;

    /// <summary>Every LOD0 triangle, as vertex indices into <see cref="basePos"/>.</summary>
    private readonly int[] tris;

    /// <summary>The same triangles as node triples, degenerate faces dropped — what the safety passes see.</summary>
    private readonly int[] nodeTris;

    private readonly int[] nodeOf;
    private readonly int nodeCount;
    private readonly List<int>[] adj;
    private readonly Vec3[] nodeAt;

    /// <summary>
    /// Each node's authored normal (vertex normals averaged, or the faces' when there are none). What the normal
    /// rebuild blends back toward — not the pull direction, which is <see cref="pullDir"/>.
    /// </summary>
    private readonly Vec3[] nodeNormal;

    /// <summary>Whether <see cref="nodeNormal"/> means anything — false where opposite normals were welded.</summary>
    private readonly bool[] nodeNormalUsable;

    /// <summary>Each node's material id; −1 for a node no whole submesh uses.</summary>
    private readonly int[] nodeMaterial;

    /// <summary>
    /// The direction the brush moves each node: away from the nearest skin where the model carries skin, else
    /// along the node's normal. Away-from-skin gives both layers of a cloth shell and its hem one shared direction.
    /// Aimed once from the author's skin, even after "Move skin too" moved it. Aimed on first use (see <see cref="Pull"/>), not up
    /// front: a skirt hangs far from the skin and each of its nodes sums thousands of skin points, which made opening
    /// a dress take seconds on the draw thread.
    /// </summary>
    private readonly Vec3[] pullDir;

    /// <summary>Nodes whose pull was aimed from skin rather than from their normal. Valid once <see cref="aimKnown"/>.</summary>
    private readonly bool[] aimedFromSkin;

    /// <summary>Nodes <see cref="EnsureAim"/> has aimed; until then a node's pull is still its normal.</summary>
    private readonly bool[] aimKnown;

    /// <summary>The pulls as first aimed, so starting over also forgets the re-aiming strokes did.</summary>
    private readonly Vec3[] initialPull;

    /// <summary>
    /// Nodes belonging to skin (by <see cref="SecondSkinWriter.IsBodySkinMaterial"/>), which the brush moves only in an
    /// operation begun with <see cref="MoveSkin"/> (see <see cref="Held(int)"/>). A cloth vertex welded onto a skin
    /// vertex is held, or moved, with it.
    /// </summary>
    private readonly bool[] skin;

    /// <summary>
    /// Nodes the user has locked, which no brush moves; they hold still as anchors the cloth around them relaxes
    /// into. See <see cref="SetLocked"/>.
    /// </summary>
    private readonly bool[] locked;

    private Vec3[] nodeDelta;

    /// <summary>
    /// The strongest falloff weight each node has ever been brushed with, used to blend normals: a node the brush
    /// barely reached takes only a tiny share of the recomputed normal, or shading creases at the stroke's edge.
    /// </summary>
    private float[] nodeWeight;

    private Vec3[] vertDelta;
    private Vec3[] vertNrm;

    /// <summary>
    /// Each node's wind, 0..1: the red of the second vertex colour. Per node, so both copies of a seam and both
    /// faces of a double-sided hair card sway together.
    /// </summary>
    private readonly float[] nodeWind;

    /// <summary>The wind the model arrived with, for Start over and for telling whether wind was edited.</summary>
    private readonly float[] initialWind;

    /// <summary>
    /// The share of each node's displacement the Move tool put there, already included in <see cref="nodeDelta"/>;
    /// kept apart so <see cref="MaxDisplacement"/> caps only the brushes' share.
    /// </summary>
    private Vec3[] nodeMoved;

    /// <summary>A node's values before a stroke first changed it: what undo restores.</summary>
    private readonly record struct Was(Vec3 Delta, float Weight, float Wind, Vec3 Moved, NormalRebase? Rebase,
                                       FlowWas? Flow = null);

    /// <summary>
    /// How a node's normals were set by the last transform drag that carried it whole: each of its vertices' authored
    /// normal goes through <paramref name="Map"/>, then turns by however far the node's faces have turned since they
    /// summed to <paramref name="RefFace"/>. Exact where <see cref="SecondSkinWriter.TurnedNormals"/> is not — see
    /// <see cref="RebaseNormals"/>. Immutable, so undo can keep it by reference.
    /// </summary>
    private sealed record NormalRebase(Matrix4x4 Map, Vec3 RefFace);

    /// <summary>Per node, its <see cref="NormalRebase"/>; null for a node whose normals are just turned.</summary>
    private readonly NormalRebase?[] nodeRebase;

    /// <summary>The faces the normal pass sums (<see cref="LinearNormals.UniqueFaces"/>) and each node's share of
    /// them — built the first time a drag records exact normals.</summary>
    private int[]? uniqueFaces;
    private int[][]? facesOfNode;

    private readonly List<Dictionary<int, Was>> undo = [];
    private Dictionary<int, Was>? stroke;

    /// <summary>The open stroke is a relax or smooth stroke, which <see cref="EndStroke"/> does not smooth again.</summary>
    private bool strokeSmooths;

    /// <summary>The open stroke was painted by the bridge, the wind or the hair flow brush — finished as <see cref="EndStroke"/>'s
    /// flags say, whoever ends it.</summary>
    private bool strokeBridges, strokeWinds, strokeFlows;

    /// <summary>
    /// A brush stroke has been painted and not yet ended — not a move or grab drag, which end themselves. A caller whose
    /// surface let go without saying so (the tab stopped drawing mid-stroke) ends it with <see cref="EndStroke"/>,
    /// or its undo record and its settle would be lost to whatever opens the next stroke.
    /// </summary>
    public bool StrokeOpen => stroke != null && !Moving && !Grabbing;

    private Was Snapshot(int n) => new(nodeDelta[n], nodeWeight[n], nodeWind[n], nodeMoved[n], nodeRebase[n]);


    /// <summary><see cref="Here"/> as a delegate, made once: the guard's measures take the skin's positions as an
    /// accessor, and a method group would allocate one per call.</summary>
    private readonly Func<int, Vec3> hereFn;

    public MeshVolumeSolve(ModelParts model)
    {
        hereFn = Here;
        sourceModel = model;
        Spans = model.MeshSpans;

        int vc = model.Positions.Length / 3;
        basePos = new Vec3[vc];
        baseNrm = new Vec3[vc];
        for (int i = 0; i < vc; i++)
        {
            basePos[i] = new Vec3(model.Positions[i * 3], model.Positions[i * 3 + 1], model.Positions[i * 3 + 2]);
            baseNrm[i] = i * 3 + 2 < model.Normals.Length
                ? new Vec3(model.Normals[i * 3], model.Normals[i * 3 + 1], model.Normals[i * 3 + 2])
                : default;
        }

        // Whole submeshes only: islands are subsets of their submesh, so including both would count faces twice.
        tris = model.Parts.Where(p => p.Island < 0).SelectMany(p => p.Triangles).ToArray();

        nodeOf = MeshMath.WeldByPosition(basePos, out nodeCount);

        nodeAt = new Vec3[nodeCount];
        for (int i = 0; i < vc; i++) nodeAt[nodeOf[i]] = basePos[i];

        // Each triangle's part drawn with cloth rather than skin, beside it, for the skin-moving face check.
        var triCloth = model.Parts.Where(p => p.Island < 0)
                            .SelectMany(p => Enumerable.Repeat(!SecondSkinWriter.IsBodySkinMaterial(p.Material), p.Triangles.Length))
                            .ToArray();

        // Node-level faces; degenerate triples (two corners welded together) are dropped.
        var nt = new List<int>(tris.Length);
        var faceCloth = new List<bool>(tris.Length / 3);
        for (int t = 0; t + 2 < tris.Length; t += 3)
        {
            int a = tris[t], b = tris[t + 1], c = tris[t + 2];
            if (a < 0 || b < 0 || c < 0 || a >= vc || b >= vc || c >= vc) continue;
            int na = nodeOf[a], nb = nodeOf[b], nc = nodeOf[c];
            if (na == nb || nb == nc || na == nc) continue;
            nt.Add(na); nt.Add(nb); nt.Add(nc);
            faceCloth.Add(triCloth[t]);
        }
        nodeTris = nt.ToArray();
        clothFaces = faceCloth.ToArray();

        // Adjacency, deduped: a shared edge must not pull twice as hard as a boundary one. Deduped against the
        // node's own few neighbours, not a HashSet<long> of packed pairs: a long hashes as high ^ low, so neighbouring
        // indices pile into a handful of buckets, and a big garment took seconds to open on the draw thread.
        adj = new List<int>[nodeCount];
        for (int n = 0; n < nodeCount; n++) adj[n] = [];
        void Link(int a, int b)
        {
            if (adj[a].Contains(b)) return;
            adj[a].Add(b);
            adj[b].Add(a);
        }
        for (int t = 0; t + 2 < nodeTris.Length; t += 3)
        {
            Link(nodeTris[t], nodeTris[t + 1]);
            Link(nodeTris[t + 1], nodeTris[t + 2]);
            Link(nodeTris[t + 2], nodeTris[t]);
        }

        // Open edges move: a hem or neckline must be pullable; a torn seam is visible and undoable per stroke.
        locked = new bool[nodeCount];
        skin = new bool[nodeCount];
        foreach (var part in model.Parts)
        {
            if (part.Island >= 0 || !SecondSkinWriter.IsBodySkinMaterial(part.Material)) continue;
            foreach (int v in part.Triangles)
                if (v >= 0 && v < vc) skin[nodeOf[v]] = true;
        }

        // Each node's material, by the first whole submesh that uses it: what a mirrored drag matches layers by.
        nodeMaterial = new int[nodeCount];
        Array.Fill(nodeMaterial, -1);
        var materialIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in model.Parts)
        {
            if (part.Island >= 0) continue;
            if (!materialIds.TryGetValue(part.Material, out int id)) materialIds[part.Material] = id = materialIds.Count;
            foreach (int v in part.Triangles)
                if (v >= 0 && v < vc && nodeMaterial[nodeOf[v]] < 0) nodeMaterial[nodeOf[v]] = id;
        }

        nodeNormal = new Vec3[nodeCount];
        var accum = new Vec3[nodeCount];
        var count = new int[nodeCount];
        for (int i = 0; i < vc; i++)
        {
            int n = nodeOf[i];
            accum[n] = new Vec3(accum[n].X + baseNrm[i].X, accum[n].Y + baseNrm[i].Y, accum[n].Z + baseNrm[i].Z);
            count[n]++;
        }
        for (int n = 0; n < nodeCount; n++) nodeNormal[n] = Unit(accum[n]);

        // A node whose vertices' normals cancel (both faces of a double-sided card) has no facing to match by.
        nodeNormalUsable = new bool[nodeCount];
        for (int n = 0; n < nodeCount; n++)
        {
            var a = accum[n];
            nodeNormalUsable[n] = count[n] > 0 && MathF.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z) >= 0.5f * count[n];
        }

        // Fallback for a mesh with no usable normals: face normals, so the brush still has a direction.
        if (nodeNormal.Any(n => n.X == 0f && n.Y == 0f && n.Z == 0f))
        {
            var face = new Vec3[nodeCount];
            for (int t = 0; t + 2 < nodeTris.Length; t += 3)
            {
                var fn = MeshMath.TriNormal(
                    nodeAt[nodeTris[t]], nodeAt[nodeTris[t + 1]], nodeAt[nodeTris[t + 2]]);
                for (int k = 0; k < 3; k++)
                {
                    int n = nodeTris[t + k];
                    face[n] = new Vec3(face[n].X + fn.X, face[n].Y + fn.Y, face[n].Z + fn.Z);
                }
            }
            for (int n = 0; n < nodeCount; n++)
                if (nodeNormal[n].X == 0f && nodeNormal[n].Y == 0f && nodeNormal[n].Z == 0f)
                    nodeNormal[n] = Unit(face[n]);
        }

        pullDir = (Vec3[])nodeNormal.Clone();
        aimedFromSkin = new bool[nodeCount];
        aimKnown = new bool[nodeCount];
        BuildSkinGrid();
        initialPull = (Vec3[])pullDir.Clone();

        nodeDelta = new Vec3[nodeCount];
        nodeMoved = new Vec3[nodeCount];
        nodeWeight = new float[nodeCount];
        vertDelta = new Vec3[vc];
        vertNrm = (Vec3[])baseNrm.Clone();
        nodeRebase = new NormalRebase?[nodeCount];

        // The strongest of a node's vertices, so opening a model never stills part of it.
        nodeWind = new float[nodeCount];
        for (int i = 0; i < vc && i < model.Wind.Length; i++)
            nodeWind[nodeOf[i]] = MathF.Max(nodeWind[nodeOf[i]], Math.Clamp(model.Wind[i], 0f, 1f));
        initialWind = (float[])nodeWind.Clone();
        HasWindChannel = model.HasWindChannel;

        MeanEdge = MeshMath.MeanEdgeLength(nodeAt, adj, Enumerable.Range(0, nodeCount).ToList());
        MaxDisplacement = model.Parts.Any(p => IsHairMaterial(p.Material)) ? HairMaxDisplacement : GarmentMaxDisplacement;
    }

    /// <summary>Bucket the skin nodes into <see cref="skinGrid"/>.</summary>
    private void BuildSkinGrid()
    {
        var grid = skinGrid;
        for (int n = 0; n < nodeCount; n++)
        {
            if (!skin[n]) continue;
            var key = Cell(nodeAt[n]);
            if (!grid.TryGetValue(key, out var list)) grid[key] = list = [];
            list.Add(n);
        }
    }

    /// <summary>The direction the brush moves node <paramref name="n"/>, aiming it first if nothing has yet.</summary>
    private Vec3 Pull(int n)
    {
        EnsureAim(n);
        return pullDir[n];
    }

    /// <summary>
    /// Point a cloth node's pull away from the skin around it — see <see cref="pullDir"/>. The direction is the
    /// inverse-square field of nearby skin points (smooth, unlike nearest-point), searched outward in rings.
    /// A model with no skin leaves every direction on its normal. Each node depends only on the skin and its own
    /// authored place, so aiming one when first needed gives what aiming all of them up front did.
    /// </summary>
    private void EnsureAim(int n)
    {
        if (aimKnown[n]) return;
        aimKnown[n] = true;
        var grid = skinGrid;
        if (grid.Count == 0 || skin[n]) return;

        {
            var p = nodeAt[n];
            var (cx, cy, cz) = Cell(p);
            double fx = 0, fy = 0, fz = 0;
            bool found = false;

            foreach (int reach in SkinReach)
            {
                for (int x = cx - reach; x <= cx + reach; x++)
                for (int y = cy - reach; y <= cy + reach; y++)
                for (int z = cz - reach; z <= cz + reach; z++)
                {
                    if (!grid.TryGetValue((x, y, z), out var near)) continue;
                    foreach (int s in near)
                    {
                        double dx = p.X - nodeAt[s].X, dy = p.Y - nodeAt[s].Y, dz = p.Z - nodeAt[s].Z;
                        double d2 = dx * dx + dy * dy + dz * dz;
                        if (d2 < 1e-12) continue;
                        double w = 1.0 / (d2 * Math.Sqrt(d2));      // unit direction over distance squared
                        fx += dx * w; fy += dy * w; fz += dz * w;
                        found = true;
                    }
                }
                if (found) break;
                fx = fy = fz = 0;
            }
            if (!found) return;

            var dir = Unit(new Vec3((float)fx, (float)fy, (float)fz));
            if (dir.X == 0f && dir.Y == 0f && dir.Z == 0f) return;
            pullDir[n] = dir;
            initialPull[n] = dir;
            aimedFromSkin[n] = true;
        }
    }

    /// <summary>Skin nodes bucketed by <see cref="SkinCell"/> where the author put them, filled once by
    /// <see cref="BuildSkinGrid"/>. Moved skin is found through its binding instead (<see cref="KeepAboveBoundSkin"/>).</summary>
    private readonly Dictionary<(int, int, int), List<int>> skinGrid = [];

    private static (int, int, int) Cell(Vec3 v)
        => ((int)MathF.Floor(v.X / SkinCell), (int)MathF.Floor(v.Y / SkinCell), (int)MathF.Floor(v.Z / SkinCell));

    /// <summary>The clearance (metres) relax keeps between cloth and the skin under it.</summary>
    private const float SkinFloorGap = 0.001f;

    /// <summary>
    /// Each cloth node's authored height above the skin beneath it, or NaN where none is in reach; computed on first
    /// use. A node the author had closer than <see cref="SkinFloorGap"/> keeps that as its floor.
    /// </summary>
    private float[]? restClearance;

    /// <summary>
    /// The nearest skin node to <paramref name="p"/> within one grid cell each way (at least
    /// <see cref="SkinCell"/>), and the point's height above it along that skin's outward normal.
    /// </summary>
    private bool SkinBeneath(Vec3 p, out int skinNode, out float height)
    {
        skinNode = -1;
        height = 0f;
        if (skinGrid.Count == 0) return false;

        var (cx, cy, cz) = Cell(p);
        float best = float.MaxValue;
        for (int x = cx - 1; x <= cx + 1; x++)
        for (int y = cy - 1; y <= cy + 1; y++)
        for (int z = cz - 1; z <= cz + 1; z++)
        {
            if (!skinGrid.TryGetValue((x, y, z), out var near)) continue;
            foreach (int s in near)
            {
                float dx = p.X - nodeAt[s].X, dy = p.Y - nodeAt[s].Y, dz = p.Z - nodeAt[s].Z;
                float d2 = dx * dx + dy * dy + dz * dz;
                if (d2 < best) { best = d2; skinNode = s; }
            }
        }
        if (skinNode < 0) return false;

        var nrm = nodeNormal[skinNode];
        if (nrm.X == 0f && nrm.Y == 0f && nrm.Z == 0f) { skinNode = -1; return false; }
        height = (p.X - nodeAt[skinNode].X) * nrm.X + (p.Y - nodeAt[skinNode].Y) * nrm.Y
               + (p.Z - nodeAt[skinNode].Z) * nrm.Z;
        return true;
    }

    /// <summary>
    /// Lift a relaxed cloth node back above the skin under it if it sank below the floor. Where the model carries no
    /// skin beneath the point, the node is left to sink.
    /// </summary>
    private Vec3 KeepAboveSkin(int n, Vec3 delta)
    {
        // Cloth riding skin that has moved is held above that skin where it now is.
        if ((opSkin || skinMoved) && KeepAboveBoundSkin(n, delta, out var kept)) return kept;

        var p =new Vec3(nodeAt[n].X + delta.X, nodeAt[n].Y + delta.Y, nodeAt[n].Z + delta.Z);
        if (!SkinBeneath(p, out int s, out float height)) return delta;

        if (restClearance == null)
        {
            restClearance = new float[nodeCount];
            Array.Fill(restClearance, float.NaN);
        }
        if (float.IsNaN(restClearance[n]))
            restClearance[n] = SkinBeneath(nodeAt[n], out _, out float rest) ? rest : SkinFloorGap;

        float floor = MathF.Min(SkinFloorGap, restClearance[n]);
        if (height >= floor) return delta;

        var nrm = nodeNormal[s];
        float lift = floor - height;
        return new Vec3(delta.X + nrm.X * lift, delta.Y + nrm.Y * lift, delta.Z + nrm.Z * lift);
    }

    public IReadOnlyList<MeshSpan> Spans { get; }

    /// <summary>
    /// Lock exactly these vertices (indexed like <see cref="ModelParts.Positions"/>) and unlock the rest. A node is
    /// locked when any of its welded vertices is. Moves nothing and touches neither undo nor <see cref="Dirty"/>.
    /// </summary>
    public void SetLocked(IEnumerable<int> vertices)
    {
        Array.Clear(locked);
        foreach (int v in vertices)
            if (v >= 0 && v < nodeOf.Length) locked[nodeOf[v]] = true;
        LockVersion++;
    }

    /// <summary>Bumped by every <see cref="SetLocked"/>, so a view can tell when to rebuild what it greys out.</summary>
    public int LockVersion { get; private set; }

    /// <summary>Whether the node at vertex <paramref name="vertex"/> is locked.</summary>
    public bool IsLocked(int vertex) => vertex >= 0 && vertex < nodeOf.Length && locked[nodeOf[vertex]];

    /// <summary>
    /// A dab's weight at node <paramref name="n"/>: the falloff from <paramref name="c"/>, or with
    /// <paramref name="mirror"/> the max (not sum) of that and the falloff from <c>(−x, y, z)</c>. 0 outside both.
    /// </summary>
    /// <param name="mirrored">The mirrored disc gave the weight.</param>
    private float DabWeight(int n, Vec3 c, float radius, bool mirror, out bool mirrored)
    {
        mirrored = false;
        float r2 = radius * radius;
        var at = Reach(n);
        float dy = at.Y - c.Y, dz = at.Z - c.Z;
        float yz = dy * dy + dz * dz;
        if (yz >= r2) return 0f;

        float dx = at.X - c.X;
        float d2 = dx * dx + yz;
        float w = d2 < r2 ? Falloff(MathF.Sqrt(d2) / radius) : 0f;
        if (!mirror) return w;

        float mx = at.X + c.X;
        float m2 = mx * mx + yz;
        if (m2 >= r2) return w;
        float wm = Falloff(MathF.Sqrt(m2) / radius);
        if (wm > w) { mirrored = true; return wm; }
        return w;
    }

    /// <summary>
    /// Where a brush finds node <paramref name="n"/>: the author's position plus any move, but not what brushes did,
    /// so reach is steady under a stroke yet follows a moved part.
    /// </summary>
    private Vec3 Reach(int n)
        => new(nodeAt[n].X + nodeMoved[n].X, nodeAt[n].Y + nodeMoved[n].Y, nodeAt[n].Z + nodeMoved[n].Z);

    /// <summary>
    /// A brush's proposed displacement for node <paramref name="n"/>, with the BRUSHES' share — everything but
    /// the move — held within <see cref="MaxDisplacement"/>. See <see cref="nodeMoved"/>.
    /// </summary>
    private Vec3 CapBrush(int n, Vec3 next)
    {
        var m = nodeMoved[n];
        var own = new Vec3(next.X - m.X, next.Y - m.Y, next.Z - m.Z);
        float len = MathF.Sqrt(own.X * own.X + own.Y * own.Y + own.Z * own.Z);
        if (len <= MaxDisplacement) return next;
        float k = MaxDisplacement / len;
        return new Vec3(m.X + own.X * k, m.Y + own.Y * k, m.Z + own.Z * k);
    }

    /// <summary>Whether a dab should also paint its mirror: asked for, and not already on the midline.</summary>
    private bool MirrorAt(Vector3 centre, bool mirror) => mirror && MathF.Abs(centre.X) >= MirrorMinX;

    /// <summary>The mesh's own resolution, so a radius can be judged against what it will actually reach.</summary>
    public float MeanEdge { get; }

    public bool Dirty { get; private set; }

    /// <summary>The model already carried the wind channel when it was opened.</summary>
    public bool HasWindChannel { get; }

    /// <summary>Any node's wind differs from what the model arrived with.</summary>
    public bool WindEdited
    {
        get
        {
            for (int n = 0; n < nodeCount; n++)
                if (nodeWind[n] != initialWind[n]) return true;
            return false;
        }
    }

    /// <summary>Bumped whenever any wind value changes, so a view can tell when to rebuild what it draws.</summary>
    public int WindVersion { get; private set; }

    /// <summary>Wind at vertex <paramref name="vertex"/> (indexed like <see cref="ModelParts.Positions"/>), 0..1.</summary>
    public float WindAt(int vertex) => nodeWind[nodeOf[vertex]];

    /// <summary>
    /// One dab of the wind brush: move each node's wind toward <paramref name="target"/> by
    /// <paramref name="rate"/>, scaled by the falloff — strongest in the middle, nothing at the rim. Skin is never
    /// painted: it is not what sways.
    /// </summary>
    /// <param name="target">0..1: the amount being painted; 0 erases.</param>
    /// <param name="rate">0..1: how much of the remaining difference each dab closes at the middle of the brush.</param>
    /// <param name="mirror">Also paint the mirror image across the body's midline — see <see cref="DabWeight"/>.</param>
    /// <param name="dabs">How many dabs land here at once — a slow frame's share of the brush's clock. The brush is
    /// found once for all of them.</param>
    /// <returns>How many nodes changed.</returns>
    public int PaintWind(Vector3 centre, float radius, float target, float rate, bool mirror = false, int dabs = 1)
    {
        if (radius <= 0f || rate <= 0f || dabs <= 0) return 0;
        if (stroke == null) BeginOp(skinMay: false);
        stroke ??= [];
        strokeWinds = true;
        target = Math.Clamp(target, 0f, 1f);
        rate = Math.Clamp(rate, 0f, 1f);

        var c = new Vec3(centre.X, centre.Y, centre.Z);
        mirror = MirrorAt(centre, mirror);
        int changed = 0;
        for (int n = 0; n < nodeCount; n++)
        {
            if (skin[n] || locked[n]) continue;
            float w = DabWeight(n, c, radius, mirror, out _);
            if (w <= 0f) continue;

            float next = nodeWind[n];
            for (int d = 0; d < dabs; d++)
            {
                next = Math.Clamp(next + (target - next) * rate * w, 0f, 1f);
                // Settle exactly on the target within a 255th: the file stores a byte.
                if (MathF.Abs(next - target) < 0.5f / 255f) { next = target; break; }
            }
            if (next == nodeWind[n]) continue;

            stroke.TryAdd(n, Snapshot(n));   // before the first change — see Paint
            nodeWind[n] = next;
            changed++;
        }

        if (changed > 0)
        {
            WindVersion++;
            Dirty = true;
        }
        return changed;
    }

    /// <summary>The largest distance any point has been moved, in metres.</summary>
    public float Worst { get; private set; }

    public bool CanUndo => undo.Count > 0;

    /// <summary>
    /// The brush's weight at a normalised distance from its centre: 1 in the middle, 0 at the rim. Smoothstep, so the
    /// slope also reaches zero and no ring is left. Shared with the viewport preview so the two cannot disagree.
    /// </summary>
    public static float Falloff(float t)
    {
        if (t <= 0f) return 1f;
        if (t >= 1f) return 0f;
        float u = 1f - t;
        return u * u * (3f - 2f * u);
    }

    /// <summary>
    /// One dab: push every node inside the brush out along its pull direction, by <paramref name="strength"/>
    /// scaled by the falloff. Negative strength pulls in.
    /// </summary>
    /// <param name="toViewer">Unit direction toward the viewer in model space: the "out" for a node with no direction
    /// of its own (double-sided surfaces whose normals cancel). Zero leaves such nodes where they are.</param>
    /// <param name="mirror">Also paint the mirror image across the body's midline — see <see cref="DabWeight"/>.</param>
    /// <param name="dabs">How many dabs land here at once — see <see cref="PaintWind"/>. A pull is linear, so they are
    /// one step of <paramref name="strength"/> times as many.</param>
    /// <returns>How many nodes moved.</returns>
    public int Paint(Vector3 centre, float radius, float strength, Vector3 toViewer = default, bool mirror = false,
                     int dabs = 1)
    {
        if (radius <= 0f || strength == 0f || dabs <= 0) return 0;
        strength *= dabs;
        if (stroke == null) BeginOp();
        stroke ??= [];
        var viewer = Unit(new Vec3(toViewer.X, toViewer.Y, toViewer.Z));
        var viewerMirrored = new Vec3(-viewer.X, viewer.Y, viewer.Z);

        var c = new Vec3(centre.X, centre.Y, centre.Z);
        mirror = MirrorAt(centre, mirror);
        int moved = 0;
        dabSkin.Clear();

        for (int n = 0; n < nodeCount; n++)
        {
            if (Held(n)) continue;

            float w = DabWeight(n, c, radius, mirror, out bool mirrored);
            if (w <= 0f) continue;
            if (opSkin && (w *= OpScale(n)) <= 0f) continue;

            var dir = Pull(n);
            if (dir.X == 0f && dir.Y == 0f && dir.Z == 0f) dir = mirrored ? viewerMirrored : viewer;   // double-sided: see toViewer
            if (dir.X == 0f && dir.Y == 0f && dir.Z == 0f) continue;

            // Recorded before the first change of this stroke: undo returns a node to where the stroke found it.
            stroke.TryAdd(n, Snapshot(n));

            float step = strength * w;
            var next = new Vec3(nodeDelta[n].X + dir.X * step,
                                nodeDelta[n].Y + dir.Y * step,
                                nodeDelta[n].Z + dir.Z * step);

            // Clamped by total magnitude, so holding the button cannot walk a vertex away indefinitely. A node the cap
            // holds where it was has not moved: counted, it would have the caller redraw and re-preview for nothing.
            next = CapBrush(n, next);
            if (next == nodeDelta[n]) continue;
            nodeDelta[n] = next;
            nodeWeight[n] = MathF.Max(nodeWeight[n], w);
            if (skin[n]) dabSkin.Add(n);
            moved++;
        }

        if (moved > 0)
        {
            CarryRiders(dabSkin, stroke);
            Dirty = true;
            // The per-vertex view follows now, since the preview draws it; normals are only needed at write time.
            Spread();
        }
        return moved;
    }

    /// <summary>The skin nodes the dab under way moved, whose riders it carries; reused.</summary>
    private readonly List<int> dabSkin = [];

    /// <summary>
    /// One dab of the relax brush: a plain average toward the neighbours of the surface as it now is, strongest in the
    /// middle. It shrinks deliberately, like 3ds Max's relax, but stops <see cref="SkinFloorGap"/> above skin the
    /// model carries (<see cref="KeepAboveSkin"/>). Reads every node before writing any, so node order does not matter.
    /// </summary>
    /// <param name="rate">0..1: how far each dab moves toward the average, at the middle of the brush.</param>
    /// <param name="mirror">Also relax the mirror image across the body's midline — see <see cref="DabWeight"/>.</param>
    /// <returns>How many nodes moved.</returns>
    /// <param name="dabs">How many dabs land here at once — see <see cref="PaintWind"/>.</param>
    public int Relax(Vector3 centre, float radius, float rate, bool mirror = false, int dabs = 1)
    {
        if (radius <= 0f || rate <= 0f || dabs <= 0 || GatherDab(centre, radius, mirror) == 0) return 0;

        // Half the way at full rate, Max's default relax value of 0.5. Capped after every dab, as separate dabs are, so
        // a slow frame's batch settles exactly where the same dabs one frame apart would.
        for (int d = 0; d < dabs; d++)
        {
            TowardNeighbours(SmoothLambda * rate);
            CapGathered();
        }
        CarryGathered();
        return FinishDab();
    }

    /// <summary>
    /// One dab of the smooth brush: Blender's and ZBrush's smooth, which irons out lumps WITHOUT the shrink
    /// <see cref="Relax"/> has. Each dab is a Taubin pair — a step toward the neighbours' average, then a slightly
    /// larger step back — so ripples go and the bulk of a curve stays where it was. Stops above skin the model carries,
    /// as relax does.
    /// </summary>
    /// <param name="rate">0..1: how strong each dab is at the middle of the brush.</param>
    /// <param name="mirror">Also smooth the mirror image across the body's midline — see <see cref="DabWeight"/>.</param>
    /// <param name="dabs">How many dabs land here at once — see <see cref="PaintWind"/>.</param>
    /// <returns>How many nodes moved.</returns>
    public int Smooth(Vector3 centre, float radius, float rate, bool mirror = false, int dabs = 1)
    {
        if (radius <= 0f || rate <= 0f || dabs <= 0 || GatherDab(centre, radius, mirror) == 0) return 0;
        rate = MathF.Min(rate, 1f);

        var nodes = brushNodes;
        var start = Scratch(ref smoothStart, nodes.Count);
        for (int d = 0; d < dabs; d++)
        {
            // The FULL pair, then each node taken only its share of the way there. Scaling the two steps themselves
            // does not keep the filter from growing anything: with a small step the pair gains above 1 at the highest
            // frequency, and the faint rim of the brush would roughen the cloth it was meant to iron.
            for (int i = 0; i < nodes.Count; i++) start[i] = nodeDelta[nodes[i]];
            // The skin floor only on the result below, not on these in-between states — each check is a grid search.
            TowardNeighbours(SmoothLambda, weighted: false, keepAboveSkin: false);
            TowardNeighbours(SmoothMu, weighted: false, keepAboveSkin: false);
            for (int i = 0; i < nodes.Count; i++)
            {
                int n = nodes[i];
                float k = rate * brushWeights[i];
                var s = start[i];
                var full = nodeDelta[n];
                var smoothed = new Vec3(s.X + (full.X - s.X) * k, s.Y + (full.Y - s.Y) * k, s.Z + (full.Z - s.Z) * k);
                // Skin is not held above itself: that would lift every step it takes inward straight back.
                nodeDelta[n] = skin[n] ? smoothed : KeepAboveSkin(n, smoothed);
            }
            CapGathered();   // per dab, as for relax
        }
        CarryGathered();
        return FinishDab();
    }

    /// <summary>Carry the riders of the skin a smoothing dab gathered — see <see cref="CarryRiders"/>.</summary>
    private void CarryGathered()
    {
        if (!opSkin) return;
        dabSkin.Clear();
        foreach (int n in brushNodes)
            if (skin[n]) dabSkin.Add(n);
        CarryRiders(dabSkin, stroke!);
    }

    /// <summary>Hold every gathered node's brush share within <see cref="MaxDisplacement"/> — see <see cref="CapBrush"/>.</summary>
    private void CapGathered()
    {
        foreach (int n in brushNodes) nodeDelta[n] = CapBrush(n, nodeDelta[n]);
    }

    private Vec3[]? smoothStart;

    /// <summary>
    /// Fill <see cref="brushNodes"/> and <see cref="brushWeights"/> with the movable nodes a smoothing dab reaches,
    /// and record them for undo before anything changes them — see <see cref="Paint"/>.
    /// </summary>
    /// <returns>How many it reaches.</returns>
    private int GatherDab(Vector3 centre, float radius, bool mirror)
    {
        if (stroke == null) BeginOp();
        stroke ??= [];
        strokeSmooths = true;
        var c = new Vec3(centre.X, centre.Y, centre.Z);
        mirror = MirrorAt(centre, mirror);

        var nodes = brushNodes;
        var weights = brushWeights;
        nodes.Clear();
        weights.Clear();
        for (int n = 0; n < nodeCount; n++)
        {
            if (Held(n) || adj[n].Count == 0) continue;
            float w = DabWeight(n, c, radius, mirror, out _);
            if (w <= 0f) continue;
            if (opSkin && (w *= OpScale(n)) <= 0f) continue;
            nodes.Add(n);
            weights.Add(w);
        }

        foreach (int n in nodes) stroke.TryAdd(n, Snapshot(n));
        var before = Scratch(ref dabBefore, nodes.Count);
        for (int i = 0; i < nodes.Count; i++) before[i] = nodeDelta[nodes[i]];
        return nodes.Count;
    }

    /// <summary>Each gathered node's displacement before the dab, so <see cref="FinishDab"/> counts only what it moved.</summary>
    private Vec3[]? dabBefore;

    /// <summary>
    /// Move every gathered node <paramref name="factor"/> of the way toward its neighbours' average, scaled by its
    /// weight unless <paramref name="weighted"/> is off; negative moves it away. Reads every node before writing any,
    /// so node order does not matter.
    /// </summary>
    /// <param name="keepAboveSkin">Hold each result above skin the model carries; off for a caller that does so itself.</param>
    private void TowardNeighbours(float factor, bool weighted = true, bool keepAboveSkin = true)
    {
        var nodes = brushNodes;
        var weights = brushWeights;
        var next = Scratch(ref relaxNext, nodes.Count);
        for (int i = 0; i < nodes.Count; i++)
        {
            int n = nodes[i];
            float sx = 0f, sy = 0f, sz = 0f;
            foreach (int k in adj[n])
            {
                sx += nodeAt[k].X + nodeDelta[k].X;
                sy += nodeAt[k].Y + nodeDelta[k].Y;
                sz += nodeAt[k].Z + nodeDelta[k].Z;
            }
            float inv = 1f / adj[n].Count;
            var d = nodeDelta[n];
            float px = nodeAt[n].X + d.X, py = nodeAt[n].Y + d.Y, pz = nodeAt[n].Z + d.Z;

            float f = weighted ? factor * weights[i] : factor;
            var moved = new Vec3(d.X + (sx * inv - px) * f, d.Y + (sy * inv - py) * f, d.Z + (sz * inv - pz) * f);
            // Never skin above itself — see Smooth.
            next[i] = keepAboveSkin && !skin[n] ? KeepAboveSkin(n, moved) : moved;
        }
        for (int i = 0; i < nodes.Count; i++) nodeDelta[nodes[i]] = next[i];
    }

    /// <summary>
    /// Weigh the nodes a smoothing dab moved — each dab capped them already — and show the result. Only what moved: a
    /// smooth over cloth already smooth reaches nodes without moving them, and must not have its caller redraw and
    /// re-preview the whole model every frame for nothing.
    /// </summary>
    /// <returns>How many nodes the dab moved.</returns>
    private int FinishDab()
    {
        var nodes = brushNodes;
        var before = dabBefore!;
        int moved = 0;
        for (int i = 0; i < nodes.Count; i++)
        {
            int n = nodes[i];
            if (nodeDelta[n] == before[i]) continue;
            nodeWeight[n] = MathF.Max(nodeWeight[n], brushWeights[i]);
            moved++;
        }
        if (moved == 0) return 0;

        Dirty = true;
        Spread();
        return moved;
    }

    // Per-dab working storage for Relax and Bridge, reused to avoid per-frame garbage.
    private readonly List<int> brushNodes = [];
    private readonly List<float> brushWeights = [];
    private Vec3[]? relaxNext;
    private float[]? bridgePx, bridgePy, bridgePh, bridgeGx, bridgeGy, bridgeHc, bridgeLift, bridgeS, bridgeGap;
    private int[]? bridgePrevOut;
    private bool[]? bridgeOutward;
    private readonly Dictionary<int, List<int>> bridgeStrips = [];
    private readonly List<int> bridgeHull = [];
    private Comparison<int>? bridgeOrder;

    /// <summary>The current bridge stroke's outward axis, fixed on its first dab; null between strokes.</summary>
    private Vec3? bridgeAxis;

    /// <summary>A buffer at least <paramref name="count"/> long with its first <paramref name="count"/> entries
    /// cleared, reusing <paramref name="buffer"/> when it is big enough.</summary>
    private static T[] Scratch<T>(ref T[]? buffer, int count)
    {
        if (buffer == null || buffer.Length < count)
            buffer = new T[Math.Max(count, (buffer?.Length ?? 0) * 2)];
        else
            Array.Clear(buffer, 0, count);
        return buffer;
    }

    /// <summary>Directions the bridge reads chords along, half a turn in eight steps.</summary>
    private static readonly (float Cos, float Sin)[] BridgeDirections =
        [.. Enumerable.Range(0, 8).Select(i => (MathF.Cos(i * MathF.PI / 8f), MathF.Sin(i * MathF.PI / 8f)))];

    /// <summary>
    /// One dab of the bridge brush: stretch the cloth straight across a hollow instead of following the body into it.
    /// Only ever lifts. A construction, not a relaxation: a cleft is a saddle, which isotropic smoothing cannot span.
    /// The target is the upper convex hull of the outward-facing cloth along a held outward axis, read as 1-D chords in
    /// eight directions; inward-facing points (linings) take the lift of the nearest outward point, keeping thickness.
    /// The axis is the average pull direction on the stroke's first dab, falling back to <paramref name="toViewer"/>.
    /// </summary>
    /// <param name="rate">0..1: how much of the remaining gap each dab closes, at the middle of the brush.</param>
    /// <param name="toViewer">Unit direction from the model toward the camera.</param>
    /// <param name="mirror">Also bridge the mirror image across the midline, along the mirrored held axis; a node
    /// the first disc lifted this dab is not lifted again.</param>
    /// <returns>How many nodes moved.</returns>
    public int Bridge(Vector3 centre, float radius, float rate, Vector3 toViewer, bool mirror = false)
    {
        if (radius <= 0f || rate <= 0f) return 0;
        if (stroke == null) BeginOp(skinMay: false);
        stroke ??= [];
        strokeBridges = true;

        var c = new Vec3(centre.X, centre.Y, centre.Z);
        bool both = MirrorAt(centre, mirror);
        bridgeLifted.Clear();
        int moved = BridgeDab(c, radius, rate, toViewer, ref bridgeAxis, both ? bridgeLifted : null, null);
        if (both)
        {
            // The mirrored side holds the mirror of the first side's axis, so the two lift symmetrically.
            if (bridgeMirrorAxis == null && bridgeAxis is { } held) bridgeMirrorAxis = new Vec3(-held.X, held.Y, held.Z);
            moved += BridgeDab(new Vec3(-c.X, c.Y, c.Z), radius, rate, new Vector3(-toViewer.X, toViewer.Y, toViewer.Z),
                               ref bridgeMirrorAxis, null, bridgeLifted);
        }

        if (moved > 0)
        {
            Dirty = true;
            Spread();
        }
        return moved;
    }

    /// <summary>The mirrored half of a mirrored bridge stroke's held axis; null between strokes.</summary>
    private Vec3? bridgeMirrorAxis;

    /// <summary>Nodes the first disc of a mirrored bridge dab lifted, which the second leaves alone.</summary>
    private readonly HashSet<int> bridgeLifted = [];

    /// <summary>One disc of <see cref="Bridge"/>.</summary>
    /// <param name="heldAxis">The stroke's held outward axis for this disc: read, or set on its first dab.</param>
    /// <param name="lifted">Receives every node this disc moves; null for none.</param>
    /// <param name="skip">Nodes this disc must not move; null for none.</param>
    private int BridgeDab(Vec3 c, float radius, float rate, Vector3 toViewer, ref Vec3? heldAxis,
                          HashSet<int>? lifted, HashSet<int>? skip)
    {
        float r2 = radius * radius;

        var nodes = brushNodes;
        var weights = brushWeights;
        nodes.Clear();
        weights.Clear();
        float ax = 0f, ay = 0f, az = 0f, wsum = 0f;
        for (int n = 0; n < nodeCount; n++)
        {
            if (skin[n] || locked[n]) continue;
            var at = Reach(n);
            float dx = at.X - c.X, dy = at.Y - c.Y, dz = at.Z - c.Z;
            float d2 = dx * dx + dy * dy + dz * dz;
            if (d2 >= r2) continue;
            float w = Falloff(MathF.Sqrt(d2) / radius);
            if (w <= 0f) continue;
            nodes.Add(n);
            weights.Add(w);
            var pull = Pull(n);
            ax += pull.X * w; ay += pull.Y * w; az += pull.Z * w;
            wsum += w;
        }
        if (nodes.Count < 3) return 0;

        // The outward axis, taken on the stroke's first dab and held: re-read per dab it swings, and lifting
        // along several directions can turn a triangle over.
        if (heldAxis is not { } axis)
        {
            float alen = MathF.Sqrt(ax * ax + ay * ay + az * az);
            axis = alen >= 0.5f * wsum
                ? new Vec3(ax / alen, ay / alen, az / alen)
                : Unit(new Vec3(toViewer.X, toViewer.Y, toViewer.Z));
            if (axis.X == 0f && axis.Y == 0f && axis.Z == 0f) return 0;
            heldAxis = axis;
        }

        // Two directions across the axis, so each point has a place on the brush's face and a height along it.
        var seed = MathF.Abs(axis.X) < 0.9f ? new Vec3(1f, 0f, 0f) : new Vec3(0f, 1f, 0f);
        var u = Unit(new Vec3(seed.Y * axis.Z - seed.Z * axis.Y,
                              seed.Z * axis.X - seed.X * axis.Z,
                              seed.X * axis.Y - seed.Y * axis.X));
        var v = new Vec3(axis.Y * u.Z - axis.Z * u.Y, axis.Z * u.X - axis.X * u.Z, axis.X * u.Y - axis.Y * u.X);

        int count = nodes.Count;
        var px = Scratch(ref bridgePx, count);
        var py = Scratch(ref bridgePy, count);
        var ph = Scratch(ref bridgePh, count);
        var outward = Scratch(ref bridgeOutward, count);
        int outwardCount = 0;
        for (int i = 0; i < count; i++)
        {
            int n = nodes[i];
            var p = new Vec3(nodeAt[n].X + nodeDelta[n].X, nodeAt[n].Y + nodeDelta[n].Y, nodeAt[n].Z + nodeDelta[n].Z);
            px[i] = p.X * u.X + p.Y * u.Y + p.Z * u.Z;
            py[i] = p.X * v.X + p.Y * v.Y + p.Z * v.Z;
            ph[i] = p.X * axis.X + p.Y * axis.Y + p.Z * axis.Z;

            // Facing out of the body, from the authored normal (pullDir points away from skin on both layers).
            // Generous, so a cleft's near-sideways walls still count.
            var nn = nodeNormal[n];
            outward[i] = nn.X * axis.X + nn.Y * axis.Y + nn.Z * axis.Z > -0.2f;
            if (outward[i]) outwardCount++;
        }
        // A model whose normals are all flipped, or that has none, would leave nothing to build a hull from.
        if (outwardCount < 3) Array.Fill(outward, true, 0, count);

        // Strips one mesh edge wide. Each point's height is corrected back to its strip's centre line along the
        // fitted surface slope, or a sloped surface reads its upper rows as chords and inflates.
        float strip = MathF.Max(MeanEdge, 1e-4f);
        float tolerance = 0.05f * strip;

        // Each point's height gradient over the brush's face, least squares over its mesh neighbours.
        var gx = Scratch(ref bridgeGx, count);
        var gy = Scratch(ref bridgeGy, count);
        for (int i = 0; i < count; i++)
        {
            int n = nodes[i];
            float sxx = 0f, sxy = 0f, syy = 0f, sxh = 0f, syh = 0f;
            foreach (int k in adj[n])
            {
                var q = new Vec3(nodeAt[k].X + nodeDelta[k].X, nodeAt[k].Y + nodeDelta[k].Y, nodeAt[k].Z + nodeDelta[k].Z);
                float dx = q.X * u.X + q.Y * u.Y + q.Z * u.Z - px[i];
                float dy = q.X * v.X + q.Y * v.Y + q.Z * v.Z - py[i];
                float dh = q.X * axis.X + q.Y * axis.Y + q.Z * axis.Z - ph[i];
                sxx += dx * dx; sxy += dx * dy; syy += dy * dy; sxh += dx * dh; syh += dy * dh;
            }
            float det = sxx * syy - sxy * sxy;
            if (MathF.Abs(det) < 1e-18f) continue;
            // Clamped: on a near-vertical wall the fit runs to huge slopes, which are noise.
            gx[i] = Math.Clamp((sxh * syy - syh * sxy) / det, -3f, 3f);
            gy[i] = Math.Clamp((syh * sxx - sxh * sxy) / det, -3f, 3f);
        }
        var hc = Scratch(ref bridgeHc, count);
        var lift = Scratch(ref bridgeLift, count);
        var s = Scratch(ref bridgeS, count);
        var gapOf = Scratch(ref bridgeGap, count);
        var prevOut = Scratch(ref bridgePrevOut, count);
        var strips = bridgeStrips;
        var hull = bridgeHull;
        // Built once: a lambda over this dab's arrays would be a fresh delegate for every strip of every dab.
        bridgeOrder ??= (a, b) => bridgeS![a] != bridgeS[b]
            ? bridgeS[a].CompareTo(bridgeS[b])
            : bridgeHc![a].CompareTo(bridgeHc[b]);

        foreach (var (cos, sin) in BridgeDirections)
        {
            // The lists are kept and emptied rather than dropped, so a dab allocates nothing once warm.
            foreach (var list in strips.Values) list.Clear();
            for (int i = 0; i < count; i++)
            {
                s[i] = px[i] * cos + py[i] * sin;
                float t = -px[i] * sin + py[i] * cos;
                int bin = (int)MathF.Floor(t / strip);

                // Height carried back to the strip's centre line along the surface's slope across the strip —
                // see the tolerance above.
                float slopeAcross = -gx[i] * sin + gy[i] * cos;
                hc[i] = ph[i] - slopeAcross * (t - (bin + 0.5f) * strip);

                if (!strips.TryGetValue(bin, out var list)) strips[bin] = list = [];
                list.Add(i);
            }

            foreach (var (_, members) in strips)
            {
                if (members.Count < 3) continue;
                members.Sort(bridgeOrder);

                // Upper hull of (along, height), left to right, over the OUTWARD-facing cloth only.
                hull.Clear();
                foreach (int i in members)
                {
                    if (!outward[i]) continue;
                    while (hull.Count >= 2)
                    {
                        int o = hull[^2], a = hull[^1];
                        float cross = (s[a] - s[o]) * (hc[i] - hc[o]) - (hc[a] - hc[o]) * (s[i] - s[o]);
                        if (cross < 0f) break;   // a clockwise turn keeps the hull upper
                        hull.RemoveAt(hull.Count - 1);
                    }
                    hull.Add(i);
                }
                if (hull.Count < 2) continue;

                // Each outward point's gap to its chord.
                Array.Clear(gapOf, 0, members.Count);
                int seg = 0;
                for (int m = 0; m < members.Count; m++)
                {
                    int i = members[m];
                    if (!outward[i]) continue;
                    while (seg < hull.Count - 2 && s[hull[seg + 1]] < s[i]) seg++;
                    int h0 = hull[seg], h1 = hull[seg + 1];
                    float span = s[h1] - s[h0];
                    float chord = span > 1e-9f
                        ? hc[h0] + (hc[h1] - hc[h0]) * Math.Clamp((s[i] - s[h0]) / span, 0f, 1f)
                        : MathF.Max(hc[h0], hc[h1]);

                    // Never above the chord ends' real heights: a slope fit at its clamp would otherwise feed a
                    // phantom rim that rises every dab.
                    float roof = MathF.Max(ph[h0], ph[h1]);
                    gapOf[m] = MathF.Max(0f, MathF.Min(chord - hc[i], roof - ph[i]) - tolerance);
                }

                // An inward-facing point takes the gap of the nearest outward point along the chord, so both
                // layers move together.
                for (int m = 0, last = -1; m < members.Count; m++)
                {
                    if (outward[members[m]]) last = m;
                    prevOut[m] = last;
                }
                for (int m = members.Count - 1, next = -1; m >= 0; m--)
                {
                    int i = members[m];
                    if (outward[i]) { next = m; continue; }
                    int p = prevOut[m];
                    int pick = p < 0 ? next
                             : next < 0 ? p
                             : s[i] - s[members[p]] <= s[members[next]] - s[i] ? p : next;
                    if (pick >= 0) gapOf[m] = gapOf[pick];
                }

                for (int m = 0; m < members.Count; m++)
                    if (gapOf[m] > lift[members[m]]) lift[members[m]] = gapOf[m];
            }
        }

        int moved = 0;
        for (int i = 0; i < count; i++)
        {
            float step = lift[i] * rate * weights[i];
            if (step <= 1e-7f) continue;
            int n = nodes[i];
            if (skip != null && skip.Contains(n)) continue;
            lifted?.Add(n);

            stroke!.TryAdd(n, Snapshot(n));   // before the first change — see Paint

            var next = new Vec3(nodeDelta[n].X + axis.X * step,
                                nodeDelta[n].Y + axis.Y * step,
                                nodeDelta[n].Z + axis.Z * step);
            // As for Paint: a node the cap holds where it was has not moved, and is not counted.
            next = CapBrush(n, next);
            if (next == nodeDelta[n]) continue;
            nodeDelta[n] = next;
            nodeWeight[n] = MathF.Max(nodeWeight[n], weights[i]);
            moved++;
        }

        return moved;
    }

    /// <summary>
    /// Finish a stroke: smooth, pull back anything that folded, rebuild the normals, and re-aim the brush. Runs at
    /// the end rather than per dab, or the unfold would fight the user while they push.
    /// </summary>
    /// <param name="bridge">The stroke was the bridge brush, which is not smoothed and may collapse triangles.</param>
    /// <param name="wind">The stroke only painted wind: it is recorded for undo and nothing else.</param>
    /// <param name="bridge">The stroke was the bridge brush, which is finished differently — see below.</param>
    /// <param name="wind">The stroke only painted wind: nothing moved, so there is nothing to smooth, unfold or
    /// re-light — it is recorded for undo and that is all.</param>
    /// <returns>Whether the stroke changed anything. One that reached nothing — a tap, or dabs only over locked cloth
    /// or skin — is not settled, and its caller has nothing to show again or save.</returns>
    public bool EndStroke(bool bridge = false, bool wind = false)
    {
        try
        {
            return FinishStroke(bridge, wind);
        }
        finally
        {
            opSkin = false;
        }
    }

    private bool FinishStroke(bool bridge, bool wind)
    {
        var touched = stroke;
        stroke = null;
        // The brush that painted it knows best: a stroke ended for it by a grab or move must finish the same way.
        bool smoothing = strokeSmooths;
        bridge |= strokeBridges;
        wind |= strokeWinds || strokeFlows;   // neither moves anything, so there is nothing to smooth or settle
        strokeSmooths = strokeBridges = strokeWinds = strokeFlows = false;
        bridgeAxis = bridgeMirrorAxis = null;
        // Nothing changed — a tap, dabs only over locked cloth or skin, or a smooth over cloth already smooth (relax and
        // smooth record every node they reach, moved or not): no undo step and no settle.
        if (touched is not { Count: > 0 }) return false;
        if (!ChangedSince(touched))
        {
            // The dabs still raised the normal-rebuild weights of what they reached, and marked the model edited. Put
            // both back, or the next settle re-lights cloth this stroke never moved and an untouched model reads edited.
            foreach (var (n, was) in touched) nodeWeight[n] = was.Weight;
            Dirty = AnyEdit();
            return false;
        }
        undo.Add(touched);
        if (wind) return true;

        // A bridge stroke is not smoothed and may collapse triangles: smoothing flattens its narrow band of lift,
        // and filling a steep crack is meant to lay its walls flat. Nor is a relax or smooth stroke: what it added is
        // the lump turned upside down, a spike as sharp as the lump was, and smoothing THAT put half the lump back.
        if (!bridge && !smoothing) SmoothStroke(touched);
        Settle(touched, allowCollapse: bridge);
        return true;
    }

    /// <summary>Whether there is anything to save, or to undo.</summary>
    private bool AnyEdit()
        => undo.Count > 0 || FlowEdited || nodeDelta.Any(d => d.X != 0f || d.Y != 0f || d.Z != 0f) || WindEdited;

    /// <summary>Whether any node a stroke recorded is not as the stroke found it.</summary>
    private bool ChangedSince(Dictionary<int, Was> strokeStart)
    {
        foreach (var (n, was) in strokeStart)
            if (nodeDelta[n] != was.Delta || nodeWind[n] != was.Wind || FlowChanged(n, was.Flow)) return true;
        return false;
    }

    /// <summary>
    /// Lightly smooth what this stroke added, with Taubin pairs so the bulk does not shrink. Only the stroke's own
    /// nodes are written, so earlier strokes stay intact and undo stays exact. Skin is written only by a stroke that
    /// moved it; the cloth riding it is not smoothed on its own, but carried after the skin is (<see cref="Settle"/>).
    /// </summary>
    private void SmoothStroke(Dictionary<int, Was> strokeStart)
    {
        var nodes = strokeStart.Keys.Where(n => !(skin[n] && !opSkin) && !RidesSkin(n) && adj[n].Count > 0).ToArray();
        if (nodes.Length == 0) return;

        var added = new Vec3[nodeCount];
        foreach (var (n, was) in strokeStart)
            added[n] = new Vec3(nodeDelta[n].X - was.Delta.X, nodeDelta[n].Y - was.Delta.Y, nodeDelta[n].Z - was.Delta.Z);

        var next = new Vec3[nodes.Length];
        for (int round = 0; round < SmoothRounds; round++)
        foreach (float step in TaubinSteps)
        {
            for (int i = 0; i < nodes.Length; i++)
            {
                int n = nodes[i];
                float sx = 0f, sy = 0f, sz = 0f;
                foreach (int k in adj[n]) { sx += added[k].X; sy += added[k].Y; sz += added[k].Z; }
                float inv = 1f / adj[n].Count;
                var d = added[n];
                next[i] = new Vec3(d.X + (sx * inv - d.X) * step,
                                   d.Y + (sy * inv - d.Y) * step,
                                   d.Z + (sz * inv - d.Z) * step);
            }
            for (int i = 0; i < nodes.Length; i++) added[nodes[i]] = next[i];
        }

        foreach (int n in nodes)
        {
            var was = strokeStart[n].Delta;
            nodeDelta[n] = new Vec3(was.X + added[n].X, was.Y + added[n].Y, was.Z + added[n].Z);
        }
    }

    public void Undo()
    {
        if (undo.Count == 0) return;
        var last = undo[^1];
        undo.RemoveAt(undo.Count - 1);
        bool moved = false;
        foreach (var (n, was) in last)
        {
            moved |= nodeDelta[n] != was.Delta;
            nodeDelta[n] = was.Delta;
            nodeMoved[n] = was.Moved;
            nodeWeight[n] = was.Weight;
            nodeWind[n] = was.Wind;
            nodeRebase[n] = was.Rebase;
            RestoreFlow(n, was.Flow);
        }
        WindVersion++;
        // No unfold: the restored displacement was settled when its own stroke ended.
        if (moved) Settle(null);
        Dirty = AnyEdit();
    }

    public void Reset()
    {
        Array.Clear(nodeDelta);
        Array.Clear(nodeMoved);
        Array.Clear(nodeWeight);
        Array.Clear(nodeRebase);
        Array.Copy(initialWind, nodeWind, nodeCount);
        WindVersion++;
        ResetFlow();
        Array.Copy(initialPull, pullDir, nodeCount);
        undo.Clear();
        stroke = null;
        strokeSmooths = strokeBridges = strokeWinds = strokeFlows = false;
        bridgeAxis = bridgeMirrorAxis = null;
        Grabbing = false;
        grabTerms.Clear();
        grabRiders.Clear();
        opSkin = false;
        DragMirror = PreviewMirror = null;
        Dirty = false;
        Settle(null);
    }

    // ── move ────────────────────────────────────────────────────────────────

    /// <summary>Which tool a move drag comes from — what a centred mirror keeps of it (<see cref="MirrorMotion.CentredLinear"/>).</summary>
    public enum MoveKind { Translate, Rotate, Scale }

    /// <summary>A move drag mirrored across X = 0: the tool, and the pivot its gizmo's matrix is about.</summary>
    public readonly record struct MoveMirror(MoveKind Kind, Vector3 Pivot);

    /// <summary>
    /// How a mirrored drag moves the other side. <see cref="Off"/>: nothing matched, so it is a plain drag.
    /// <see cref="Sides"/>: this side takes the drag, the other its mirror image, blended across a strip at the centre.
    /// <see cref="Centred"/>: the selection is its own mirror, so all of it takes the drag's symmetric part.
    /// </summary>
    public enum MirrorMode { Off, Sides, Centred }

    /// <summary>What a mirrored drag or its preview found: how many selected nodes, how many of them matched a node on
    /// the other side, how many of those matches are locked and stay put, and the mode.</summary>
    public readonly record struct MirrorReport(int Selected, int Paired, int Held, MirrorMode Mode);

    /// <summary>Each node a move drag carries, with how much of the offset it takes; empty between drags.</summary>
    private readonly Dictionary<int, float> moveWeights = [];

    /// <summary>A move drag is under way: <see cref="BeginMove"/> was called and <see cref="EndMove"/> not yet.</summary>
    public bool Moving { get; private set; }

    /// <summary>
    /// Start dragging one part: its nodes take the whole offset and, with <paramref name="adjacent"/>, every other
    /// node within <paramref name="falloffRadius"/> (through space, joined or not) takes a fading share.
    /// Locked nodes never move, nor does skin unless <see cref="MoveSkin"/> is on — then the cloth riding moved skin
    /// goes with it (<see cref="AddMoveRiders"/>). A part node welded to a neighbour moves both copies.
    /// </summary>
    /// <param name="partVertices">The part's triangle corners, indexed like <see cref="ModelParts.Positions"/>.</param>
    /// <param name="alongSurface">Measure the falloff ALONG the surface, through joined polygons only, instead of
    /// straight through space. What a polygon selection wants: the fade follows the garment, and a separate piece that
    /// merely sits nearby — the other cup, a strap over the cloth — takes none of the move.</param>
    /// <param name="mirror">Mirror the drag across X = 0 onto the matching cloth (and, with <see cref="MoveSkin"/>, skin) on
    /// the other side — see <see cref="PlanMirror"/>. Null for a plain drag.</param>
    /// <returns>How many nodes the drag will move; 0 when there is nothing it may.</returns>
    public int BeginMove(IEnumerable<int> partVertices, bool adjacent, float falloffRadius, bool alongSurface = false,
                         MoveMirror? mirror = null)
    {
        if (Moving) EndMove();
        if (Grabbing) EndGrab();
        if (StrokeOpen) EndStroke();
        BeginOp();
        int count = CollectMoveWeights(partVertices, adjacent, falloffRadius, alongSurface, moveWeights,
                                       mirror?.Pivot, mirror != null, opSkin, out var plan);
        DragMirror = plan?.Report;
        if (count == 0)
        {
            opSkin = false;
            return 0;
        }

        StartMirror(plan, mirror);
        stroke = [];
        foreach (int n in moveWeights.Keys) stroke[n] = Snapshot(n);
        moveMatrix = null;
        dirtyBeforeMove = Dirty;
        Moving = true;
        moveDrag++;
        return moveWeights.Count;
    }

    /// <summary>
    /// Fill <paramref name="into"/> with each node a move of these part vertices carries and how much of it — see
    /// <see cref="BeginMove"/>. Mirrored, the selection is joined by its match on the other side first, and the
    /// falloff is measured from both.
    /// </summary>
    /// <param name="pivot">The gizmo's pivot, for a mirrored drag; null for the middle of the selection.</param>
    /// <param name="skinMoves">Skin may move: it is carried like cloth, and the cloth riding it goes with it.</param>
    /// <param name="plan">The mirror's plan when <paramref name="mirror"/>, else null.</param>
    /// <returns>How many nodes that is; 0 when the part has nothing that may move.</returns>
    private int CollectMoveWeights(IEnumerable<int> partVertices, bool adjacent, float falloffRadius, bool alongSurface,
                                   Dictionary<int, float> into, Vector3? pivot, bool mirror, bool skinMoves,
                                   out MirrorPlan? plan)
    {
        into.Clear();
        plan = null;
        var seeds = new HashSet<int>();
        foreach (int v in partVertices)
            if (v >= 0 && v < nodeOf.Length && !Held(nodeOf[v], skinMoves)) seeds.Add(nodeOf[v]);
        if (seeds.Count == 0) return 0;

        if (mirror)
        {
            // Selected skin (with "Move skin too") is mirrored as cloth is: the pairing matches skin with skin and cloth
            // with cloth, so skin's reflection never finds the cloth lying on the other side's skin.
            plan = PlanMirror(seeds, pivot ?? SeedCentre(seeds));
            seeds = plan.Seeds;
        }

        foreach (int n in seeds) into[n] = 1f;

        if (adjacent && falloffRadius > 0f)
            foreach (var (n, d, from) in alongSurface ? AlongSurface(seeds, falloffRadius, skinMoves)
                                                      : NearPart(seeds, falloffRadius, skinMoves))
            {
                float w = Falloff(d / falloffRadius);
                if (w <= 0f) continue;
                into[n] = w;
                // Cloth carried by a piece with no mirror image goes the way that piece goes, or the two would tear apart.
                if (plan != null && plan.DirectOnly.Contains(from)) plan.DirectOnly.Add(n);
            }
        if (skinMoves && follow != null)
        {
            AddMoveRiders(into);
            // Cloth riding skin of a piece with no mirror image goes that skin's way, or the two would tear apart — unless
            // the mirror has it: cloth selected, or matched to the selection, is mirrored as ever. Cloth riding mirrored
            // skin takes its own side's motion, as that skin does.
            if (plan is { } planned)
                foreach (int n in into.Keys)
                    if (!skin[n] && !planned.Seeds.Contains(n)
                        && follow.CornersOf(n).Any(c => planned.DirectOnly.Contains(c.Skin)))
                        planned.DirectOnly.Add(n);
        }
        return into.Count;
    }

    /// <summary>
    /// How much of a move each vertex would take if these part vertices were dragged now with the falloff on — 1 on
    /// the part, fading to 0 at <paramref name="falloffRadius"/> — indexed like <see cref="ModelParts.Positions"/>.
    /// What the view shows before a drag; nothing changes and no drag opens.
    /// </summary>
    /// <param name="into">A buffer from an earlier call to fill again rather than allocate; null for a new one.</param>
    /// <param name="mirror">Measure the drag as mirrored, and say what the mirror would do in <see cref="PreviewMirror"/>.</param>
    /// <returns>Null when nothing would move; otherwise <paramref name="into"/> when it was big enough.</returns>
    public float[]? MoveFalloff(IEnumerable<int> partVertices, float falloffRadius, bool alongSurface, float[]? into = null,
                                bool mirror = false)
    {
        bool skinMoves = MoveSkin && follow != null;
        int count = CollectMoveWeights(partVertices, adjacent: true, falloffRadius, alongSurface, previewWeights,
                                       null, mirror, skinMoves, out var plan);
        PreviewMirror = count == 0 ? null : plan?.Report;
        if (count == 0) return null;
        return PerVertex(previewWeights, into);
    }

    private readonly Dictionary<int, float> previewWeights = [];

    /// <summary>
    /// The share of the move each vertex is taking in the drag under way — the weights <see cref="BeginMove"/> measured,
    /// whatever the view last showed. Null between drags. Filled once per drag.
    /// </summary>
    public float[]? DragFalloff()
    {
        if (!Moving) return null;
        if (dragFalloffFor != moveDrag) { dragFalloff = PerVertex(moveWeights, dragFalloff); dragFalloffFor = moveDrag; }
        return dragFalloff;
    }

    private float[]? dragFalloff;
    private int dragFalloffFor = -1, moveDrag;

    private float[] PerVertex(Dictionary<int, float> weights, float[]? into)
    {
        var perVertex = into is { } buffer && buffer.Length == nodeOf.Length ? buffer : new float[nodeOf.Length];
        for (int v = 0; v < nodeOf.Length; v++)
            perVertex[v] = weights.TryGetValue(nodeOf[v], out float w) ? w : 0f;
        return perVertex;
    }

    /// <summary>
    /// Every movable node outside <paramref name="seeds"/> reachable within <paramref name="radius"/> by walking the
    /// mesh's edges from one of them, with the shortest such walk, measured on the surface as it now stands. Dijkstra
    /// over the welded adjacency, so a walk crosses uv seams but never a gap between pieces. Held nodes (locked, and skin
    /// unless <paramref name="skinMoves"/>) are walls: nothing that may not move is walked through to reach cloth beyond
    /// it. Each comes with the seed its walk began at.
    /// </summary>
    private List<(int Node, float Distance, int Seed)> AlongSurface(HashSet<int> seeds, float radius, bool skinMoves)
    {
        var dist = new Dictionary<int, float>();
        var from = new Dictionary<int, int>();
        var queue = new PriorityQueue<int, float>();
        foreach (int s in seeds)
        {
            dist[s] = 0f;
            from[s] = s;
            queue.Enqueue(s, 0f);
        }

        while (queue.TryDequeue(out int n, out float d))
        {
            if (d > dist[n]) continue;                     // a stale entry: a shorter walk already settled it
            var here = Here(n);
            foreach (int m in adj[n])
            {
                if (Held(m, skinMoves)) continue;
                var there = Here(m);
                float dx = there.X - here.X, dy = there.Y - here.Y, dz = there.Z - here.Z;
                float next = d + MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                if (next > radius) continue;
                if (dist.TryGetValue(m, out float was) && was <= next) continue;
                dist[m] = next;
                from[m] = from[n];
                queue.Enqueue(m, next);
            }
        }

        var found = new List<(int, float, int)>(dist.Count);
        foreach (var (n, d) in dist)
            if (!seeds.Contains(n)) found.Add((n, d, from[n]));
        return found;
    }

    /// <summary>
    /// Every movable node outside <paramref name="seeds"/> within <paramref name="radius"/> of one of them, with its
    /// distance to the nearest and that nearest seed, measured on the current surfaces. Grid-bucketed with a ring search.
    /// </summary>
    private List<(int Node, float Distance, int Seed)> NearPart(HashSet<int> seeds, float radius, bool skinMoves)
    {
        var found = new List<(int, float, int)>();
        float cell = Math.Clamp(MathF.Max(MeanEdge * 2f, radius / 4f), 1e-4f, radius);
        int reach = (int)MathF.Ceiling(radius / cell);

        var grid = new Dictionary<(int, int, int), List<(Vec3 At, int Seed)>>();
        var lo = new Vec3(float.MaxValue, float.MaxValue, float.MaxValue);
        var hi = new Vec3(float.MinValue, float.MinValue, float.MinValue);
        (int, int, int) CellOf(Vec3 p)
            => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));

        foreach (int s in seeds)
        {
            var p = Here(s);
            var key = CellOf(p);
            if (!grid.TryGetValue(key, out var list)) grid[key] = list = [];
            list.Add((p, s));
            lo = new Vec3(MathF.Min(lo.X, p.X), MathF.Min(lo.Y, p.Y), MathF.Min(lo.Z, p.Z));
            hi = new Vec3(MathF.Max(hi.X, p.X), MathF.Max(hi.Y, p.Y), MathF.Max(hi.Z, p.Z));
        }

        float r2 = radius * radius;
        for (int n = 0; n < nodeCount; n++)
        {
            if (seeds.Contains(n) || Held(n, skinMoves)) continue;
            var p = Here(n);
            if (p.X < lo.X - radius || p.Y < lo.Y - radius || p.Z < lo.Z - radius
                || p.X > hi.X + radius || p.Y > hi.Y + radius || p.Z > hi.Z + radius)
                continue;

            var (cx, cy, cz) = CellOf(p);
            float best = r2;
            int nearest = -1;
            for (int ring = 0; ring <= reach; ring++)
            {
                for (int x = -ring; x <= ring; x++)
                for (int y = -ring; y <= ring; y++)
                for (int z = -ring; z <= ring; z++)
                {
                    if (Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))) != ring) continue;   // this shell only
                    if (!grid.TryGetValue((cx + x, cy + y, cz + z), out var near)) continue;
                    foreach (var (q, s) in near)
                    {
                        float dx = q.X - p.X, dy = q.Y - p.Y, dz = q.Z - p.Z;
                        float d2 = dx * dx + dy * dy + dz * dz;
                        if (d2 < best) { best = d2; nearest = s; }
                    }
                }
                // Every cell of the next ring is at least `ring` cells away, so nothing there can be nearer.
                float shell = ring * cell;
                if (nearest >= 0 && best <= shell * shell) break;
            }
            if (nearest >= 0) found.Add((n, MathF.Sqrt(best), nearest));
        }
        return found;
    }

    /// <summary>
    /// Place the dragged part at <paramref name="offset"/> from where the drag found it. Absolute, so rounding cannot
    /// walk the part off the mouse. Not capped: a move goes exactly as far as the user drags.
    /// </summary>
    public void MoveTo(Vector3 offset)
    {
        if (!Moving || stroke == null) return;
        moveMatrix = null;
        if (moveMode != MirrorMode.Off)
        {
            MirroredMove(offset, null);
            return;
        }
        foreach (var (n, w) in moveWeights)
        {
            var was = stroke[n];
            var step = new Vec3(offset.X * w, offset.Y * w, offset.Z * w);
            nodeDelta[n] = new Vec3(was.Delta.X + step.X, was.Delta.Y + step.Y, was.Delta.Z + step.Z);
            nodeMoved[n] = new Vec3(was.Moved.X + step.X, was.Moved.Y + step.Y, was.Moved.Z + step.Z);
        }
        Dirty = true;
        Spread();
    }

    /// <summary>
    /// Turn or scale the dragged part by <paramref name="transform"/> — a model-space matrix about the part's pivot —
    /// from where the drag found it. The part's nodes take the whole transform; each nearby node carried by
    /// <see cref="BeginMove"/> takes its share of the way there. Absolute and not capped, like <see cref="MoveTo"/>.
    /// </summary>
    public void TransformTo(Matrix4x4 transform)
    {
        if (!Moving || stroke == null) return;
        moveMatrix = transform;
        if (moveMode != MirrorMode.Off)
        {
            MirroredMove(null, transform);
            return;
        }
        foreach (var (n, w) in moveWeights)
        {
            var was = stroke[n];
            var start = new Vector3(nodeAt[n].X + was.Delta.X, nodeAt[n].Y + was.Delta.Y, nodeAt[n].Z + was.Delta.Z);
            var goal = Vector3.Transform(start, transform);
            var step = new Vec3((goal.X - start.X) * w, (goal.Y - start.Y) * w, (goal.Z - start.Z) * w);
            nodeDelta[n] = new Vec3(was.Delta.X + step.X, was.Delta.Y + step.Y, was.Delta.Z + step.Z);
            nodeMoved[n] = new Vec3(was.Moved.X + step.X, was.Moved.Y + step.Y, was.Moved.Z + step.Z);
            // Unlike a move, a turn changes which way the surface faces: the normal rebuild at release has to reach
            // these nodes (a translation leaves the part's own nodes at weight 0 and its normals as they were).
            // The undo snapshot taken by BeginMove restores the weight with everything else.
            nodeWeight[n] = MathF.Max(nodeWeight[n], w);
        }
        Dirty = true;
        Spread();
    }

    /// <summary>The matrix the open drag last placed its part with (<see cref="TransformTo"/>); null for a
    /// translation, or before the first.</summary>
    private Matrix4x4? moveMatrix;

    /// <summary><see cref="Dirty"/> as the open move drag found it, for a drag that ends having moved nothing.</summary>
    private bool dirtyBeforeMove;

    /// <summary>
    /// Finish a move drag: record it for undo and re-light the neighbours it stretched. No smoothing or unfold, which
    /// would take back part of the move. A drag that stretched or turned its part (not one that only slid or evenly
    /// scaled it) gives the part's inside exact normals — see <see cref="RebaseNormals"/>.
    /// </summary>
    /// <returns>Whether the drag moved anything. A tap on a handle, or a drag brought back where it began, did not:
    /// it leaves no undo entry and the edit exactly as it was — weights and <see cref="Dirty"/> included — so the
    /// caller has nothing to save.</returns>
    public bool EndMove()
    {
        try
        {
            return FinishMove();
        }
        finally
        {
            opSkin = false;
        }
    }

    private bool FinishMove()
    {
        if (!Moving) return false;
        Moving = false;
        var touched = stroke;
        stroke = null;

        bool moved = false;
        if (touched != null)
            foreach (var (n, was) in touched)
                if (nodeDelta[n] != was.Delta) { moved = true; break; }

        if (!moved)
        {
            // TransformTo raised the part's weights as it went; nothing moved, so nothing is to be relit.
            if (touched != null)
                foreach (var (n, was) in touched)
                {
                    nodeWeight[n] = was.Weight;
                    nodeMoved[n] = was.Moved;
                }
            moveWeights.Clear();
            moveMatrix = null;
            EndMirror();
            Dirty = dirtyBeforeMove;
            return false;
        }

        undo.Add(touched!);
        foreach (var (n, w) in moveWeights)
            if (w < 1f) nodeWeight[n] = MathF.Max(nodeWeight[n], w);
        KeepRidersAboveSkin(touched!, RiderGuard.SinceFace, holdCentre: moveMode == MirrorMode.Sides);
        RebaseNormals(touched!);
        moveWeights.Clear();
        moveMatrix = null;
        EndMirror();
        Settle(null);
        return true;
    }

    /// <summary>
    /// Give the dragged part's inside the normals its transform really gives it: each normal through the transform's
    /// inverse-transpose (<see cref="LinearNormals.NormalMap"/>), on top of whatever had set it before.
    /// <para/>
    /// <see cref="SecondSkinWriter.TurnedNormals"/> turns all of a node's normals by one rotation, from the turn of the
    /// node's summed face normal. Right for a brush dent and for soft cloth; wrong for a stretch along one axis, where
    /// a hard edge's split normals share a node and no one rotation keeps them all — stretch a box on Y and its corner
    /// sums tilt, so its flat sides' shading would skew.
    /// <para/>
    /// Only nodes the drag carried WHOLE and whose every face it carried whole: only there is the surface's local
    /// change exactly the matrix. Seam and falloff-band nodes keep the turned normals, a smooth approximation.
    /// Recorded rather than written once, so the next settle (any brush, move or undo) keeps it: see
    /// <see cref="ApplyRebase"/>. An even scale or a translation records nothing; their normals stay as they were.
    /// <para/>
    /// Mirrored, each node takes the map of the transform it was carried by — the drag's, its mirror image's, or the
    /// centred part of it — and only where every node around it was carried by that same one.
    /// </summary>
    /// <param name="start">Each node the drag carried, as it was before the drag.</param>
    private void RebaseNormals(Dictionary<int, Was> start)
    {
        if (moveMatrix is not { } m) return;
        var maps = NodeMaps(m);
        if (maps[MapDirect] == null && maps[MapMirror] == null && maps[MapCentred] == null) return;
        uniqueFaces ??= LinearNormals.UniqueFaces(tris, nodeOf);
        facesOfNode ??= LinearNormals.FacesOfNode(uniqueFaces, nodeOf, nodeCount);

        Vec3[]? before = null;
        foreach (var (n, w) in moveWeights)
        {
            int id = MapIdOf(n);
            if (w < 1f || maps[id] is not { } map || !CarriedWhole(n, id)) continue;

            // The surface as the drag found it: the snapshot's displacement on every node the drag carried.
            if (before == null)
            {
                before = (Vec3[])vertDelta.Clone();
                for (int i = 0; i < before.Length; i++)
                    if (start.TryGetValue(nodeOf[i], out var s)) before[i] = s.Delta;
            }

            var was = start[n];
            var faces = facesOfNode[n];
            var facePre = LinearNormals.FaceSum(uniqueFaces, faces, basePos, before);

            // The map that produced the node's normals as they stood — exactly what the normal pass did: a record,
            // turned since; else the authored normals, turned only if the node had weight.
            var stood = was.Rebase is { } r
                ? r.Map * LinearNormals.TurnMatrix(r.RefFace, facePre)
                : was.Weight <= 0f
                    ? Matrix4x4.Identity
                    : LinearNormals.TurnMatrix(LinearNormals.FaceSum(uniqueFaces, faces, basePos, null), facePre);

            nodeRebase[n] = new NormalRebase(stood * map, LinearNormals.FaceSum(uniqueFaces, faces, basePos, vertDelta));
        }
    }

    /// <summary>The open drag carries the node and every face around it whole, by the one map <paramref name="id"/>.</summary>
    private bool CarriedWhole(int n, int id)
    {
        var faces = facesOfNode![n];
        if (faces.Length == 0) return false;
        foreach (int f in faces)
            for (int k = 0; k < 3; k++)
            {
                int c = nodeOf[uniqueFaces![f + k]];
                if (!moveWeights.TryGetValue(c, out float w) || w < 1f || MapIdOf(c) != id) return false;
            }
        return true;
    }

    /// <summary>
    /// The recorded nodes' normals (<see cref="RebaseNormals"/>) over the turned ones: through the record's map, then
    /// turned by however far the node's faces have turned since. Nothing moved since the record ⇒ the faces sum to it
    /// bit for bit ⇒ no turn, and the exact normals stand. A normal that comes out with no direction keeps the turned one.
    /// </summary>
    private void ApplyRebase()
    {
        if (uniqueFaces == null || facesOfNode == null) return;
        Vec3[]? now = null;
        bool[]? known = null;
        for (int i = 0; i < vertNrm.Length; i++)
        {
            int n = nodeOf[i];
            if (nodeRebase[n] is not { } r) continue;
            now ??= new Vec3[nodeCount];
            known ??= new bool[nodeCount];
            if (!known[n]) { now[n] = LinearNormals.FaceSum(uniqueFaces, facesOfNode[n], basePos, vertDelta); known[n] = true; }

            var turned = LinearNormals.Turn(r.RefFace, now[n], LinearNormals.Apply(r.Map, baseNrm[i]));
            if (MeshMath.Normalize(turned) is { } u && float.IsFinite(u.X) && float.IsFinite(u.Y) && float.IsFinite(u.Z))
                vertNrm[i] = u;
        }
    }

    // ── elastic grab ────────────────────────────────────────────────────────

    /// <summary>
    /// How much the grabbed cloth keeps its volume, as a Poisson ratio (0..0.5): Blender's default for its elastic
    /// brushes. Higher bulges the cloth around the grab more, sideways to the drag.
    /// </summary>
    private const float GrabPoisson = 0.4f;

    /// <summary>
    /// The grab's inner regularisation radius as a share of the brush radius. The outer is twice it, as in Blender:
    /// the difference of the two Kelvinlets falls off as 1/r³ rather than 1/r, so the field is nearly spent at the
    /// brush's rim instead of dragging the whole garment.
    /// </summary>
    private const float GrabScale = 1f / 2.5f;

    /// <summary>How far past the brush rim the grab still reaches, fading to nothing, as a share of the radius.</summary>
    private const float GrabFade = 0.5f;

    /// <summary>
    /// One node a grab carries: its offset from the grab centre and its two Kelvinlet coefficients, and the same for
    /// the mirrored centre, with <see cref="Side"/> the share of the direct field (1 without mirror).
    /// </summary>
    private readonly record struct GrabTerm(int Node, Vector3 R, float A, float B,
                                            Vector3 MirrorR, float MirrorA, float MirrorB, float Side);

    private readonly List<GrabTerm> grabTerms = [];

    /// <summary>The offset the grab was last placed at; what the normal rebuild at release is weighed against.</summary>
    private Vector3 grabOffset;

    /// <summary>Whether the model was edited before the grab began — what a grab that moved nothing leaves it as.</summary>
    private bool dirtyBeforeGrab;

    /// <summary>A grab is under way: <see cref="BeginGrab"/> was called and <see cref="EndGrab"/> not yet.</summary>
    public bool Grabbing { get; private set; }

    /// <summary>
    /// The regularised Kelvinlet's two coefficients at distance <paramref name="r"/> from a grab of brush radius
    /// <paramref name="radius"/>: a point offset <c>R</c> from the centre moves <c>A·f + B·R(R·f)</c> when the centre
    /// moves <c>f</c>. Bi-scale (de Goes and James, "Regularized Kelvinlets", 2017), normalised so the centre itself
    /// follows the drag exactly, and faded to nothing over <see cref="GrabFade"/> past the rim so the field ends.
    /// The shear modulus cancels in the normalisation, so only <see cref="GrabPoisson"/> shapes it.
    /// </summary>
    internal static (float A, float B) Kelvinlet(float r, float radius)
    {
        float reach = radius * (1f + GrabFade);
        if (radius <= 0f || r >= reach) return (0f, 0f);

        const float a = 1f, b = a / (4f * (1f - GrabPoisson));
        float e1 = radius * GrabScale, e2 = e1 * 2f;

        static (float A, float B) One(float r2, float e)
        {
            float re = MathF.Sqrt(r2 + e * e);
            float re3 = re * re * re;
            return ((a - b) / re + a * e * e / (2f * re3), b / re3);
        }

        float r2 = r * r;
        var (a1, b1) = One(r2, e1);
        var (a2, b2) = One(r2, e2);
        float atCentre = (1.5f * a - b) * (1f / e1 - 1f / e2);
        float fade = r <= radius ? 1f : Falloff((r - radius) / (radius * GrabFade));
        return ((a1 - a2) / atCentre * fade, (b1 - b2) / atCentre * fade);
    }

    /// <summary>
    /// How far a brush of <paramref name="radius"/> reaches: the radius itself, or for the grab, the radius and its
    /// fade beyond (<see cref="GrabFade"/>). What a view draws its falloff out to.
    /// </summary>
    public static float BrushReach(float radius, bool grab) => grab ? radius * (1f + GrabFade) : radius;

    /// <summary>
    /// How strongly a brush moves a point at distance <paramref name="d"/> from its centre, 0..1, as a view should show
    /// it: <see cref="Falloff"/> for the painting brushes, and for the grab the share its Kelvinlet gives a point in
    /// line with the drag — the most any point at that distance follows, so cloth past the ring that still comes along
    /// shows as coming along.
    /// </summary>
    public static float BrushWeight(float d, float radius, bool grab)
    {
        if (radius <= 0f) return 0f;
        if (!grab) return Falloff(d / radius);
        var (a, b) = Kelvinlet(d, radius);
        return Math.Clamp(a + b * d * d, 0f, 1f);
    }

    /// <summary>
    /// How much of a mirrored grab's own side's drag a point at <paramref name="x"/> follows, 0..1 — the rest is the
    /// mirror's. 1 on the grab's side, 0 on the other, blended across a narrow band at the midline so the centre line
    /// stays on it. The band is never wider than the grab is from the midline: the point taken hold of must follow its
    /// own side's drag alone, or a sideways drag is half cancelled by the mirror's and the cloth slides from the mouse.
    /// Shared by the grab and the views that preview it.
    /// </summary>
    /// <param name="meshEdge">The mesh's own resolution — <see cref="MirrorMinX"/>.</param>
    public static float GrabSide(float x, float centreX, float radius, float meshEdge)
    {
        float band = MathF.Min(MathF.Max(meshEdge, radius * 0.05f), MathF.Abs(centreX));
        if (band <= 0f) return 1f;
        return Math.Clamp(0.5f + x * MathF.Sign(centreX) / (2f * band), 0f, 1f);
    }

    /// <summary>
    /// Start an elastic grab at <paramref name="centre"/>, Blender's Elastic Deform brush: the surface around it
    /// follows the drag like rubber, with no hard edge. Every node within reach is measured once, from where it is
    /// now, so the drag is absolute and cannot creep. Locked nodes never move, nor does skin unless
    /// <see cref="MoveSkin"/> is on — then the cloth riding it is carried with it (<see cref="CarryGrabRiders"/>).
    /// </summary>
    /// <param name="mirror">Also grab the mirror image across the body's midline. Each node follows the grab on its own
    /// side, blended across a narrow band at the midline so the centre line stays on it.</param>
    /// <returns>How many nodes the grab can move; the grab is open either way, until <see cref="EndGrab"/>.</returns>
    public int BeginGrab(Vector3 centre, float radius, bool mirror = false)
    {
        if (Moving) EndMove();
        if (Grabbing) EndGrab();
        if (StrokeOpen) EndStroke();
        BeginOp();
        dirtyBeforeGrab = Dirty;
        grabTerms.Clear();
        grabRiders.Clear();
        grabOffset = Vector3.Zero;
        Grabbing = true;
        stroke = [];
        if (radius <= 0f)
        {
            grabFalloff = null;   // nothing held, so nothing to show
            return 0;
        }

        mirror = MirrorAt(centre, mirror);
        var mc = new Vector3(-centre.X, centre.Y, centre.Z);
        float reach = radius * (1f + GrabFade);

        grabWeights.Clear();
        for (int n = 0; n < nodeCount; n++)
        {
            if (Held(n)) continue;
            var h = Here(n);
            var p = new Vector3(h.X, h.Y, h.Z);
            var r = p - centre;
            var rm = p - mc;
            float d = r.Length(), dm = mirror ? rm.Length() : float.MaxValue;
            if (d >= reach && dm >= reach) continue;

            var (ka, kb) = Kelvinlet(d, radius);
            var (ma, mb) = mirror ? Kelvinlet(dm, radius) : (0f, 0f);
            if (opSkin)
            {
                // Skin fades in from its open edges; a rider takes from the grab only what its skin does not bring.
                float k = OpScale(n);
                ka *= k; kb *= k; ma *= k; mb *= k;
            }
            float t = mirror ? GrabSide(p.X, centre.X, radius, MirrorMinX) : 1f;
            grabTerms.Add(new GrabTerm(n, r, ka, kb, rm, ma, mb, t));
            stroke[n] = Snapshot(n);

            // What the view shows while the grab is held: the cloth it took hold of, as it was weighed now — the in-line
            // share BrushWeight gives, from the coefficients just worked out, each side blended exactly as GrabTo
            // blends the two drags.
            float w = t * Math.Clamp(ka + kb * d * d, 0f, 1f);
            if (t < 1f) w += (1f - t) * Math.Clamp(ma + mb * dm * dm, 0f, 1f);
            if (w > 0f) grabWeights[n] = w;
        }
        CollectGrabRiders();
        grabFalloff = PerVertex(grabWeights, grabFalloff);
        return grabTerms.Count;
    }

    private readonly Dictionary<int, float> grabWeights = [];
    private float[]? grabFalloff;

    /// <summary>
    /// How strongly the grab under way carries each vertex (indexed like <see cref="ModelParts.Positions"/>), as weighed
    /// when it took hold — the cloth it holds, wherever the mouse has since gone. Null between grabs.
    /// </summary>
    public float[]? GrabFalloff() => Grabbing ? grabFalloff : null;

    /// <summary>
    /// Place the grab with its centre moved <paramref name="offset"/> from where it was taken. Absolute, like
    /// <see cref="MoveTo"/>, and not capped: the cloth goes where the mouse takes it.
    /// </summary>
    /// <returns>How many nodes it moved.</returns>
    public int GrabTo(Vector3 offset)
    {
        // A mouse held still: nothing to rewrite, re-spread or redraw.
        if (!Grabbing || stroke == null || grabTerms.Count == 0 || offset == grabOffset) return 0;
        grabOffset = offset;
        var mf = new Vector3(-offset.X, offset.Y, offset.Z);
        foreach (var g in grabTerms)
        {
            var u = g.A * offset + g.B * Vector3.Dot(g.R, offset) * g.R;
            if (g.Side < 1f)
                u = g.Side * u + (1f - g.Side) * (g.MirrorA * mf + g.MirrorB * Vector3.Dot(g.MirrorR, mf) * g.MirrorR);

            var was = stroke[g.Node];
            nodeDelta[g.Node] = new Vec3(was.Delta.X + u.X, was.Delta.Y + u.Y, was.Delta.Z + u.Z);
            // The Move tool's share, not the brushes': uncapped, and found where it now is by every later dab.
            nodeMoved[g.Node] = new Vec3(was.Moved.X + u.X, was.Moved.Y + u.Y, was.Moved.Z + u.Z);
        }
        if (grabRiders.Count > 0)
        {
            grabPlaced ??= [];
            grabPlaced.Clear();
            foreach (var g in grabTerms) grabPlaced.Add(g.Node);
            CarryGrabRiders(grabPlaced);
        }
        Dirty = true;
        Spread();
        return grabTerms.Count;
    }

    /// <summary>
    /// Finish a grab: record it for undo and re-light what it bent, each node as strongly as it followed the drag. No
    /// smoothing or unfold, which would take back part of a drag the user placed on purpose — as for a move. A grab
    /// that ends where it began — a tap, or a drag brought back — leaves the model exactly as it found it, edited or not.
    /// </summary>
    /// <returns>Whether the grab moved anything; when not, there is nothing to show again or save.</returns>
    public bool EndGrab()
    {
        try
        {
            return FinishGrab();
        }
        finally
        {
            opSkin = false;
        }
    }

    private HashSet<int>? grabPlaced;

    private bool FinishGrab()
    {
        if (!Grabbing) return false;
        Grabbing = false;
        var touched = stroke;
        stroke = null;

        bool moved = false;
        if (touched != null)
            foreach (var (n, was) in touched)
                if (nodeDelta[n] != was.Delta) { moved = true; break; }

        if (!moved)
        {
            grabTerms.Clear();
            grabRiders.Clear();
            Dirty = dirtyBeforeGrab;
            return false;
        }

        undo.Add(touched!);
        float len = grabOffset.Length();
        // Every node the grab recorded — its own terms, and the riders its skin carried.
        foreach (var (n, was) in touched!)
        {
            var d = nodeDelta[n];
            float went = MathF.Sqrt((d.X - was.Delta.X) * (d.X - was.Delta.X) + (d.Y - was.Delta.Y) * (d.Y - was.Delta.Y)
                                    + (d.Z - was.Delta.Z) * (d.Z - was.Delta.Z));
            float w = len > 1e-9f ? Math.Clamp(went / len, 0f, 1f) : 0f;
            nodeWeight[n] = MathF.Max(nodeWeight[n], w);
        }
        KeepRidersAboveSkin(touched!, RiderGuard.SinceFace);
        grabTerms.Clear();
        grabRiders.Clear();
        Settle(null);
        return true;
    }

    /// <summary>A node's position as it now stands: the author's plus every edit.</summary>
    private Vec3 Here(int n)
        => new(nodeAt[n].X + nodeDelta[n].X, nodeAt[n].Y + nodeDelta[n].Y, nodeAt[n].Z + nodeDelta[n].Z);

    /// <param name="strokeStart">The stroke just ending — each node it moved, with the displacement it had
    /// before — whose own movement gets the fold check; null for none.</param>
    /// <param name="allowCollapse">The stroke was a bridge — see <see cref="UnfoldStroke"/>.</param>
    private void Settle(Dictionary<int, Was>? strokeStart, bool allowCollapse = false)
    {
        // Skin a stroke that does not move skin somehow recorded goes back where the stroke found it: nothing is meant to
        // reach it (Held), and this is the edit written into the user's mod. A defence, not a step: it finds nothing.
        if (strokeStart != null && !opSkin)
            foreach (var (n, was) in strokeStart)
                if (skin[n]) { nodeDelta[n] = was.Delta; nodeMoved[n] = was.Moved; nodeWeight[n] = was.Weight; }

        // No slope limit: it pulled painted displacement back on release. Smoothing is SmoothStroke's job.
        if (strokeStart is { Count: > 0 })
        {
            if (opSkin) SettleSkinStroke(strokeStart, allowCollapse);
            else UnfoldStroke(strokeStart, allowCollapse);
        }

        // Skin is never in an operation that does not move it, so nothing here puts it back: skin a stroke moved with
        // "Move skin too" stays where it was moved, whatever the stroke after.
        if (follow != null) skinMoved = SkinEdited;

        Spread();

        // Turned, not recomputed — see TurnedNormals. The brush edits somebody's finished garment, whose normals the
        // author smoothed or copied off the body; replacing them with the triangles' own reshades flat fabric that
        // barely moved, which is what the falloff of every stroke covers.
        vertNrm = SecondSkinWriter.TurnedNormals(basePos, baseNrm, vertDelta, nodeOf, nodeWeight, tris);

        // The exact normals a stretch or turn recorded — before the pulls below are aimed from the normals.
        ApplyRebase();

        // Re-aim normal-following pulls from the current surface: inside a concavity the old directions drive the
        // walls apart. Pulls aimed from skin stay aimed from where the author put it.
        var accum = new Vec3[nodeCount];
        for (int i = 0; i < vertDelta.Length; i++)
        {
            int n = nodeOf[i];
            if (nodeWeight[n] <= 0f) continue;
            EnsureAim(n);
            if (aimedFromSkin[n]) continue;
            accum[n] = new Vec3(accum[n].X + vertNrm[i].X, accum[n].Y + vertNrm[i].Y, accum[n].Z + vertNrm[i].Z);
        }
        for (int n = 0; n < nodeCount; n++)
        {
            if (nodeWeight[n] <= 0f || aimedFromSkin[n]) continue;
            var u = Unit(accum[n]);
            if (u.X != 0f || u.Y != 0f || u.Z != 0f) pullDir[n] = u;
        }
    }

    /// <summary>
    /// Take back as much of one stroke's movement as it takes for none of the triangles it touched to fold, judged
    /// against the surface as the stroke found it; earlier strokes are never scaled. A bridge stroke
    /// (<paramref name="allowCollapse"/>) is checked only for triangles that turned over and still have area.
    /// </summary>
    private void UnfoldStroke(Dictionary<int, Was> strokeStart, bool allowCollapse)
    {
        var around = new List<int>();
        for (int t = 0; t + 2 < nodeTris.Length; t += 3)
        {
            int a = nodeTris[t], b = nodeTris[t + 1], c = nodeTris[t + 2];
            if (strokeStart.ContainsKey(a) || strokeStart.ContainsKey(b) || strokeStart.ContainsKey(c))
                around.AddRange([a, b, c]);
        }
        if (around.Count == 0) return;
        // The surface as the stroke found it, and what the stroke added to it. Nodes it never moved add zero.
        var found = new Vec3[nodeCount];
        var added = new Vec3[nodeCount];
        for (int n = 0; n < nodeCount; n++)
            found[n] = new Vec3(nodeAt[n].X + nodeDelta[n].X, nodeAt[n].Y + nodeDelta[n].Y, nodeAt[n].Z + nodeDelta[n].Z);
        foreach (var (n, was) in strokeStart)
        {
            found[n] = new Vec3(nodeAt[n].X + was.Delta.X, nodeAt[n].Y + was.Delta.Y, nodeAt[n].Z + was.Delta.Z);
            added[n] = new Vec3(nodeDelta[n].X - was.Delta.X, nodeDelta[n].Y - was.Delta.Y, nodeDelta[n].Z - was.Delta.Z);
        }

        BodyBridge.UnfoldTriangles(found, added, around.ToArray(), null, allowCollapse);

        // Back onto the displacement; the MaxDisplacement cap still holds.
        foreach (var (n, was) in strokeStart)
            nodeDelta[n] = new Vec3(was.Delta.X + added[n].X, was.Delta.Y + added[n].Y, was.Delta.Z + added[n].Z);
    }

    /// <summary>Push the node displacements out to every vertex, and re-measure the worst of them.</summary>
    private void Spread()
    {
        float worst = 0f;
        for (int i = 0; i < vertDelta.Length; i++)
        {
            var d = nodeDelta[nodeOf[i]];
            vertDelta[i] = d;
            float len = MathF.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
            if (len > worst) worst = len;
        }
        Worst = worst;
        positionsStale = true;
        EditVersion++;
    }

    /// <summary>Bumped whenever any position changes, so a view can tell when what it measured from them is stale.</summary>
    public int EditVersion { get; private set; }

    private float[]? positionCache;
    private bool positionsStale = true;

    /// <summary>
    /// The deformed model, laid out exactly like <see cref="ModelParts.Positions"/>. One buffer, refilled every call
    /// that follows a change; the caller only reads it.
    /// </summary>
    public float[] Positions()
    {
        positionCache ??= new float[basePos.Length * 3];
        if (!positionsStale) return positionCache;

        for (int i = 0; i < basePos.Length; i++)
        {
            positionCache[i * 3] = basePos[i].X + vertDelta[i].X;
            positionCache[i * 3 + 1] = basePos[i].Y + vertDelta[i].Y;
            positionCache[i * 3 + 2] = basePos[i].Z + vertDelta[i].Z;
        }
        positionsStale = false;
        return positionCache;
    }

    /// <summary>Per-vertex displacement, indexed as <see cref="ModelParts.Positions"/> is.</summary>
    public Vec3 DeltaAt(int vertex) => vertDelta[vertex];

    /// <summary>The share of <see cref="DeltaAt"/> the Move tool put there — see <see cref="nodeMoved"/>.</summary>
    public Vec3 MovedAt(int vertex) => nodeMoved[nodeOf[vertex]];

    /// <summary>Per-vertex normal-blend weight — see <see cref="nodeWeight"/>.</summary>
    public float WeightAt(int vertex) => nodeWeight[nodeOf[vertex]];

    /// <summary>
    /// Take an edit made on another size of this garment (<see cref="BrushTransfer"/>) as this model's whole edit:
    /// per node the average displacement (brushes' share capped), strongest weight and, when <paramref name="wind"/>,
    /// strongest wind. Skin is left alone unless <see cref="MoveSkin"/> is on: then the other size's skin takes its edit
    /// too. Settled with no undo history.
    /// </summary>
    /// <param name="samples">Per vertex; null where the vertex has no counterpart and keeps nothing. Moved is the
    /// share of Delta that came from the Move tool.</param>
    /// <param name="wind">Carry wind too. Off when the source's wind was never painted, so a size keeps its author's.</param>
    public void ImportEdit(IReadOnlyList<(Vector3 Delta, float Weight, float Wind, Vector3 Moved)?> samples, bool wind)
    {
        var sum = new Vec3[nodeCount];
        var movedSum = new Vec3[nodeCount];
        var count = new int[nodeCount];
        var weight = new float[nodeCount];
        var windMax = new float[nodeCount];
        var windSeen = new bool[nodeCount];
        for (int v = 0; v < samples.Count && v < nodeOf.Length; v++)
        {
            if (samples[v] is not { } s) continue;
            int n = nodeOf[v];
            sum[n] = new Vec3(sum[n].X + s.Delta.X, sum[n].Y + s.Delta.Y, sum[n].Z + s.Delta.Z);
            movedSum[n] = new Vec3(movedSum[n].X + s.Moved.X, movedSum[n].Y + s.Moved.Y, movedSum[n].Z + s.Moved.Z);
            count[n]++;
            weight[n] = MathF.Max(weight[n], s.Weight);
            windMax[n] = windSeen[n] ? MathF.Max(windMax[n], s.Wind) : s.Wind;
            windSeen[n] = true;
        }

        undo.Clear();
        stroke = null;
        strokeSmooths = strokeBridges = strokeWinds = strokeFlows = false;
        // A move or grab open on this solve is over too, as for Reset: its snapshots belong to the edit being replaced.
        Moving = Grabbing = false;
        moveWeights.Clear();
        moveMatrix = null;
        grabTerms.Clear();
        grabRiders.Clear();
        opSkin = false;
        // Exact normals stay with the size they were made on: this size's own faces turn its normals.
        Array.Clear(nodeRebase);
        for (int n = 0; n < nodeCount; n++)
        {
            if ((skin[n] && !MoveSkin) || count[n] == 0) continue;
            var d = new Vec3(sum[n].X / count[n], sum[n].Y / count[n], sum[n].Z / count[n]);
            nodeMoved[n] = new Vec3(movedSum[n].X / count[n], movedSum[n].Y / count[n], movedSum[n].Z / count[n]);
            nodeDelta[n] = CapBrush(n, d);
            nodeWeight[n] = Math.Clamp(weight[n], 0f, 1f);
            if (wind && windSeen[n]) nodeWind[n] = Math.Clamp(MathF.Round(windMax[n] * 255f) / 255f, 0f, 1f);
        }

        WindVersion++;
        Dirty = AnyEdit();
        Settle(null);
    }

    /// <summary>Per-vertex normal after the edit, indexed as <see cref="ModelParts.Positions"/> is: the author's turned
    /// with the surface, or, inside a part a drag stretched or turned, exactly as the drag took them.</summary>
    public Vec3 NormalAt(int vertex) => vertNrm[vertex];

    /// <summary>The vertex's normal as the model's author made it, before any edit turned it.</summary>
    public Vec3 AuthoredNormalAt(int vertex) => baseNrm[vertex];

    /// <summary>The vertex's position as the model's author made it — the same file as <see cref="AuthoredNormalAt"/>.</summary>
    public Vec3 AuthoredPositionAt(int vertex) => basePos[vertex];

    /// <summary>
    /// How far off the midline a brush's centre must be for its mirror to paint: closer, it is its own mirror. What
    /// a view tests before drawing a mirrored disc, so it shows exactly when the brush will mirror.
    /// </summary>
    public float MirrorMinX => MathF.Max(MeanEdge, 1e-4f);

    private static Vec3 Unit(Vec3 v)
    {
        float len = MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
        return len > 1e-6f ? new Vec3(v.X / len, v.Y / len, v.Z / len) : default;
    }
}
