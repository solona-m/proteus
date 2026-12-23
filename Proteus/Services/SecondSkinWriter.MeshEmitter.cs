using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Proteus.Services;
using static Proteus.Services.BodyBridge;
using static Proteus.Services.NavelBridge;
using static Proteus.Services.ToeCapSolver;

public static partial class SecondSkinWriter
{
    private sealed partial class ShellBuild
    {
        private sealed partial class MeshEmitter
        {
            private readonly ShellBuild build;
            private readonly Source src;
            private readonly int m;
            private readonly ushort materialIndex;
            private readonly float push;
            private readonly bool preserve;
            private readonly SecondSkinLayer? cov;
            private readonly bool mirrorUv1;
            private readonly IReadOnlySet<string>? hiddenAttrs;
            private readonly bool clearAttrs;
            private readonly bool dropVariantAttrs;
            private readonly IReadOnlySet<string>? dropAttrs;

            /// <summary>New skinning for this (host) mesh, per vertex; null leaves it as authored.</summary>
            private readonly (string Bone, float W)[]?[]? reskin;
            private readonly CapUvPlan? capUv;
            private byte[] s = null!;
            private int mo;
            private ushort vc;
            private ushort srcSubIdx;
            private ushort srcSubCount;
            private ushort srcBoneTbl;
            private uint[] vbo = null!;
            private byte[] bs = null!;
            private VElem[] decl = null!;
            private byte[][] outStreams = null!;
            private byte[] outStrides = null!;
            private byte[] declBlock = null!;
            private ushort[]? capBoneTable;
            private (float U, float V)[] uv = null!;
            private Vec3[]? capSrcPos;
            private Vec3[]? capOutPos;
            private ToeCapPlan? capPlan;
            private (float U, float V)[]? uvPre;
            private uint meshStartIndex;
            private Dictionary<int, ushort>? shapeReplace;
            private List<ushort[]> keptPerSub = null!;
            private bool[] used = null!;
            private bool[] cutAway = null!;
            private int cutTris;
            private int cornerCursor;
            private int streamCount;
            private ushort[] remap = null!;
            private ushort nv;
            private uint[] vOff = null!;
            private uint meshStartIdx;
            private ushort keptSubs;
            private List<byte[]> subsForMesh = null!;

            /// <summary>This mesh's switches by submesh (see <see cref="ContentGeometry.Switches"/>); null for none.</summary>
            private readonly Dictionary<int, SubmeshSwitch>? switches;

            /// <summary>
            /// A row-matcap companion's triangles, as (submesh &lt;&lt; 32 | ordinal): exactly these are kept, every other gate
            /// already having been applied by the shell they were judged from. Null for every other mesh.
            /// </summary>
            private readonly HashSet<long>? matcapKeep;

            /// <summary>This mesh's record for a row-matcap companion beneath its shell; null when nothing lies beneath.</summary>
            private MatcapMeshRecord? matcapRecord;

            /// <summary>Per submesh, the source ordinal of each triangle in <see cref="keptPerSub"/>, in step with it.</summary>
            private List<int[]> keptOrdinals = null!;

            public MeshEmitter(ShellBuild build, Source src, int m, ushort materialIndex, float push, bool preserve, SecondSkinLayer? cov, bool mirrorUv1, IReadOnlySet<string>? hiddenAttrs, bool clearAttrs, CapUvPlan? capUv, bool dropVariantAttrs = false,
                               (string Bone, float W)[]?[]? reskin = null, IReadOnlySet<string>? dropAttrs = null,
                               IReadOnlyList<SubmeshSwitch>? switches = null, HashSet<long>? matcapKeep = null)
            {
                this.matcapKeep = matcapKeep;
                var mine = switches?.Where(w => w.Mesh == m).ToList();
                if (mine is { Count: > 0 })
                {
                    // The passes that add, move or drop kept triangles after the loop (a coverage trim, the toe cap, the cap
                    // weld) would leave the ordinals behind; switches are only ever given to geometry copied exactly.
                    if (cov != null || capUv != null || !preserve)
                        throw new InvalidOperationException("switches on a mesh emitted with coverage, a cap or a push");
                    this.switches = mine.GroupBy(w => w.Submesh).ToDictionary(g => g.Key, g => g.Single());
                }
                this.reskin = reskin;
                this.dropVariantAttrs = dropVariantAttrs;
                this.dropAttrs = dropAttrs;
                this.build = build;
                this.src = src;
                this.m = m;
                this.materialIndex = materialIndex;
                this.push = push;
                this.preserve = preserve;
                this.cov = cov;
                this.mirrorUv1 = mirrorUv1;
                this.hiddenAttrs = hiddenAttrs;
                this.clearAttrs = clearAttrs;
                this.capUv = capUv;
            }

            public void Run()
            {
                if (!ReadMesh()) return;
                if (build.matcapRecording != null && !preserve && matcapKeep == null)
                    build.matcapRecording.Meshes.Add(matcapRecord = new MatcapMeshRecord { Src = src, M = m, Cov = cov });
                CopyStreams();
                ReskinHost();
                KeepTriangles();
                bool any = FinishTriangles();
                RecordForMatcap();
                if (any && preserve && build.matcapRecording != null) RecordCapDrawn(build.matcapRecording);
                if (!any) return;
                // A companion is never welded to the cap's rim: it keeps no triangle there (D4), and its vertices follow the
                // shell's surface one layer in, not the cap's.
                if (matcapKeep == null)
                {
                    var before = matcapRecord != null ? WeldSnapshot() : null;
                    WeldToCapRim();
                    if (before != null) RecordWeldReach(before.Value);
                }
                CompactStreams();
                RebuildBoneMap();
                WriteMesh();
            }

            private bool ReadMesh()
            {
                s = src.S;

                mo = src.MeshStart + m * 36;
                vc = U16(mo);
                if (vc == 0) return false;

                srcSubIdx = U16(mo + 10);
                srcSubCount = U16(mo + 12);
                srcBoneTbl = U16(mo + 14);
                // Up to three vertex streams (offset + stride each); a v6 MeshStruct carries all three.
                vbo = new uint[] { U32(mo + 20), U32(mo + 24), U32(mo + 28) };
                bs = new byte[] { s[mo + 32], s[mo + 33], s[mo + 34] };
                decl = m < src.Decls.Length ? src.Decls[m] : [];

                  
                // Set when the cap is reskinned: its blend indices then address THIS table.
                capBoneTable = null;
                
                capSrcPos = null;
                capOutPos = null;   // set only where a toe cap actually moved geometry
                capPlan = null;
                uvPre = null;
                return true;
            }

            private void CopyStreams()
            {
                if (preserve)
                    CopyPreservedStreams();
                else
                    CopyShellStreams();
            }

            /// <summary>Host and cap meshes: the source streams byte for byte, with the cap reskinned and its UVs written.</summary>
            private void CopyPreservedStreams()
            {
                new CapStreamCopy(this).Run();
            }

            /// <summary>Shell meshes: the source streams pushed off the body, with bridge weights and UV conversion applied.</summary>
            private void CopyShellStreams()
            {
                // The toe cap smooths across the mesh's own topology, so it needs the triangle list BEFORE coverage trimming.
                bool wantCap = cov is { ToeCap: not null } && cov.ToeCapStrength > 0f;
                // Bust membership is settled from the mesh's BONE TABLE before any vertex is read. Asked of the HOST's
                // shared definition, memoised per mesh. The nipple smooth is a body-side pass and must not drag the
                // chest solve in.
                bool wantBust  = build.bridgeDef != null && cov is { } cl  && cl.BustBridgeStrength  > 0f;
                bool wantCleft = build.cleftDef  != null && cov is { } cl2 && cl2.CleftBridgeStrength > 0f;
                bool wantFold  = build.foldDef   != null && cov is { } cl3 && cl3.FoldSmoothStrength  > 0f && !preserve;
                // Only on the part that carries the navel: where the top and the legs overlap at the waist both draw a
                // copy of it, and two membranes solved apart would not lie on each other. The other copy is left under it.
                bool wantNavel = build.navelSite is { } ns && build.navelDef != null && cov is { } cl4
                              && cl4.NavelBridgeStrength > 0f && !preserve
                              && ReferenceEquals(src, build.parsed[ns.Owner]);

                float[]? bustWeights = null, cleftWeights = null, foldWeights = null;
                // The cleft's own weights — the same bones and the same thigh veto — so the two share one cache entry.
                if (wantFold && !build.cleftWeightCache.TryGetValue((src, m), out foldWeights))
                    build.cleftWeightCache[(src, m)] = foldWeights =
                        MeshRegionWeights(src, m, vc, decl, vbo, bs, [HipBone], [ThighBoneL, ThighBoneR]);
                if (wantBust)
                {
                    if (!build.bridgeWeights.TryGetValue((src, m), out bustWeights))
                        build.bridgeWeights[(src, m)] = bustWeights =
                            MeshRegionWeights(src, m, vc, decl, vbo, bs, BustBones);
                }
                // The cleft is its own seed on its own mesh (the legs part), so it never shares a call with the bust.
                if (wantCleft)
                {
                    if (!build.cleftWeightCache.TryGetValue((src, m), out cleftWeights))
                        build.cleftWeightCache[(src, m)] = cleftWeights =
                            MeshRegionWeights(src, m, vc, decl, vbo, bs, [HipBone], [ThighBoneL, ThighBoneR]);
                }
                bool anySpan = bustWeights != null || cleftWeights != null || foldWeights != null || wantNavel;
                var capTris = wantCap || anySpan
                    ? MeshTriangles(src, srcSubIdx, srcSubCount)
                    : null;
                // The spans solve on the shape-baked surface, the one the game draws: in the unshaped list the morphed
                // vertices have no triangles at all. The toe cap keeps the list it was built against.
                var spanTris = capTris is not null && anySpan && !preserve
                    && ShapeReplacements(src, U32(mo + 16), vc) is { } spanShape
                        ? ShapedTriangles(src, srcSubIdx, srcSubCount, U32(mo + 16), spanShape)
                        : capTris;

                // The solve itself, deferred until BuildVerbatim has normalised the mesh's UVs onto the
                // tile the coverage map is indexed over — it cannot run before that and must not run twice.
                Func<Vec3[], Vec3[], ushort[], (float U, float V)[], BustBridgePlan?>? bridge = null;
                if (anySpan)
                {
                    // The definitions travel with their weights: a weight array is only non-null when its definition was.
                    var bw = bustWeights;   var bDef = build.bridgeDef;
                    var cw = cleftWeights;  var cDef = build.cleftDef;
                    var fw = foldWeights;   var fDef = build.foldDef;
                    var nSite = wantNavel ? build.navelSite : null;  var nDef = build.navelDef;
                    var key = (src, m, bw != null, cw != null, fw != null, nSite != null);
                    bridge = (bPos, bNrm, bTris, bUv) =>
                    {
                        if (build.bridgePlans.TryGetValue(key, out var cached)) return cached;

                        // Each pass is gated by the union of the layers that asked for IT.
                        var tSolve = PhaseCounter.Begin();
                        var plan = bw == null || bDef == null ? null
                            : BustBridgeSolve(bPos, bNrm, bTris, bw, build.bridgeStrength, build.diag,
                                              CoveredVertices(bUv, bDef, bPos.Length), smoothStrength,
                                              openSlope: BustOpenSlope);
                        if (bw != null && bDef != null) build.timings?.Bust.Stop(tSolve);

                        if (cw != null && cDef != null)
                        {
                            tSolve = PhaseCounter.Begin();
                            // Gated on a COPY: the weights are memoised per mesh and shared by every layer of the host.
                            var backOnly = (float[])cw.Clone();
                            GateToBackFacing(backOnly, bNrm, bPos);
                            // The seed doubles as the RAMP: these weights already describe the waist and flank boundaries smoothly,
                            // where BustRegionWeights' one-ring fade would draw a seam.
                            plan = MergePlans(plan,
                                BustBridgeSolve(bPos, bNrm, bTris, backOnly, build.cleftStrength, build.diag,
                                                CoveredVertices(bUv, cDef, bPos.Length),
                                                smoothStrength: 0f, fillGap: false,
                                                ramp: backOnly, minDepthShare: CleftMinDepthShare,
                                                joinPin: JoinPins(bPos, src.JoinRing), rampFull: CleftRampFull,
                                                maxSlope: CleftMaxSlope));
                            build.timings?.Cleft.Stop(tSolve);
                        }

                        // FLAT ACROSS THE CROTCH, on the garment: the body's fold cannot bridge the notch, so the garment is
                        // laid across it. See CrotchFlatAcross.
                        if (fw != null && fDef != null)
                        {
                            tSolve = PhaseCounter.Begin();
                            plan = MergePlans(plan,
                                CrotchFlatAcross(bPos, bNrm, bTris, fw, CoveredVertices(bUv, fDef, bPos.Length),
                                                 build.foldStrength, build.diag));
                            build.timings?.Crotch.Stop(tSolve);
                        }

                        // ACROSS THE NAVEL, last: it leaves alone any vertex another span already moved. See NavelFill.
                        if (nSite != null && nDef != null)
                        {
                            tSolve = PhaseCounter.Begin();
                            var navelPlan = NavelFill(bPos, bNrm, bTris, nSite, CoveredVertices(bUv, nDef, bPos.Length),
                                                      JoinPins(bPos, src.JoinRing), build.navelStrength, build.diag,
                                                      out var navelReport);
                            build.navelOutcomes.Add(navelReport.Outcome);
                            plan = MergeNavel(plan, navelPlan, build.diag);
                            build.timings?.Navel.Stop(tSolve);
                        }

                        build.bridgePlans[key] = plan;
                        return plan;
                    };
                }
                // Which side of the body each vertex is on, read from the triangles: midline vertices sit at x ~ 0
                // and cannot answer for themselves. Only computed when a layer un-mirrors.
                sbyte[]? sides = null;
                if (src.UnmirrorSides && src.UvConv != null)
                {
                    sides = MeshSides(src, m, vc, decl, vbo, bs, out int sideConflicts, out int sideStraddling);
                    if (sideConflicts > 0 || sideStraddling > 0)
                        // Not fatal: a disputed vertex converts as if on the +X side. A mirrored layout should have neither.
                        build.diag?.Invoke($"mesh {m}: {sideConflicts} vertex(es) claimed by both sides and "
                                   + $"{sideStraddling} triangle(s) straddling the midline — those keep the +X half");
                }

                build.uvUnmapped += BuildVerbatim(s, src.Vb, 0x44 + m * DeclSize, vc, decl, vbo, bs, push,
                    out outStreams, out outStrides, out declBlock, out uv, out uvPre, src.UvConv,
                    // A companion never solves the toe cap again (it keeps none of the triangles the shell's cap reached),
                    // but keeps the shell's coverage, so its nail beds are rescued onto the same fingertip UVs.
                    out capSrcPos, out capOutPos, out capPlan, sides,
                    matcapKeep != null && cov != null ? WithCoverageAndCap(cov, cov.Coverage, null, 0, 0) : cov, capTris, build.diag,
                    buildCapGeometry: build.capSrc == null, bridge: bridge, pushSweep: build.pushSweep, spanTris: spanTris,
                    nailBeds: cov != null ? build.NailBedsOf(src, m) : null, footLift: build.footLift);
                if (src.UvConv != null) build.uvMoved += vc;

                // The tile shift brings a mesh onto [0,1] only if it sits inside one integer cell. Reported, not
                // corrected: no body model has needed a per-island fix.
                if (uv.Length > 0)
                {
                    float uLo = float.MaxValue, uHi = float.MinValue, vLo = float.MaxValue, vHi = float.MinValue;
                    foreach (var (cu, cv) in uv)
                    {
                        if (cu < uLo) uLo = cu; if (cu > uHi) uHi = cu;
                        if (cv < vLo) vLo = cv; if (cv > vHi) vHi = cv;
                    }
                    if (uHi - uLo > 1f || vHi - vLo > 1f)
                        build.diag?.Invoke($"mesh {m} straddles a UV cell (u {uLo:F2}..{uHi:F2}, v {vLo:F2}..{vHi:F2}) "
                                   + "— the per-mesh tile shift cannot bring all of it onto [0,1]");
                }
            }

            private void KeepTriangles()
            {
                // Bake enabled body shape keys into the shell: a ShapeValue redirects one index entry to a morphed
                // replacement vertex already in THIS mesh's buffer. Shell layers only; a replacement >= vc is skipped.
                // BaseIndicesIndex is MESH-RELATIVE, so the lookup subtracts the mesh's StartIndex.
                meshStartIndex = U32(mo + 16);
                shapeReplace = preserve ? null : ShapeReplacements(src, meshStartIndex, vc);

                // Keep a triangle if ANY texel under its UV footprint is visible (cov null = keep all).
                keptPerSub = new List<ushort[]>();
                keptOrdinals = new List<int[]>();
                used = new bool[vc];
                // Vertices the TOE-CAP cut exposed: the weld may drag these a long way, since the cap fills that space.
                cutAway = new bool[vc];
                cutTris = 0;
                // Cursor into the cap's flattened corner list, advanced in the TRIANGLE loop in the same order the
                // projection walked. Every path that leaves a submesh without running that loop must go through
                // SkipSubmesh, or every later triangle of this mesh reads someone else's corners.
                cornerCursor = 0;
                // This mesh's flap past the joins; null for the host and cap passes and for a mesh joined to nothing.
                HashSet<ushort>? joinFlap = null;
                src.JoinFlaps?.TryGetValue(m, out joinFlap);
                // The only vertices this mesh may draw, when something cut it down — see Source.DrawOnly.
                HashSet<ushort>? drawOnly = null;
                src.DrawOnly?.TryGetValue(m, out drawOnly);
                void SkipSubmesh(uint sc)
                {
                    // The triangle loop below runs floor(sc/3) times, the same count CapTriangles walked.
                    if (capUv != null) cornerCursor += (int)(sc / 3) * 3;
                    keptPerSub.Add([]);
                    keptOrdinals.Add([]);
                }
                for (int su = 0; su < srcSubCount; su++)
                {
                    int ss = src.SubmeshStart + (srcSubIdx + su) * 16;
                    uint so = U32(ss), sc = U32(ss + 4);
                    var keep = new List<ushort>();
                    var ordinals = new List<int>();

                    // Already drawn by something else — see PlanConnectorDrops. Kept empty so every index and bone table
                    // keeps its shape.
                    if (src.DropSubmeshes is { } drops && drops.Contains((m, su)))
                    {
                        SkipSubmesh(sc);
                        continue;
                    }

                    // Switched off by one of the pack's own toggles — see ContentGeometry.HiddenAttributes — or,
                    // on a body, not drawn by the game — see SourceSpec.HiddenAttributes.
                    if ((hiddenAttrs is { Count: > 0 } && IsHidden(src, U32(ss + 8), hiddenAttrs))
                        || (src.HiddenAttrs is { } srcHidden && IsHidden(src, U32(ss + 8), srcHidden)))
                    {
                        build.hiddenSubs++;
                        SkipSubmesh(sc);
                        continue;
                    }
                    for (uint t = 0; t + 2 < sc; t += 3)
                    {
                        int p = src.Ib + (int)(so + t) * 2;
                        ushort a = BitConverter.ToUInt16(s, p), b = BitConverter.ToUInt16(s, p + 2), c = BitConverter.ToUInt16(s, p + 4);
                        // As stored, before the cap projection or a shape bake rewrites them — see the join cut below.
                        ushort rawA = a, rawB = b, rawC = c;

                        if (capUv is { } cplan)
                        {
                            if (cornerCursor + 2 < cplan.Corner.Length)
                            {
                                a = (ushort)cplan.Corner[cornerCursor];
                                b = (ushort)cplan.Corner[cornerCursor + 1];
                                c = (ushort)cplan.Corner[cornerCursor + 2];
                            }
                            cornerCursor += 3;
                        }
                        // Redirect index entries carrying a shape edit; so is absolute, the shape's keys are mesh-local.
                        if (shapeReplace != null)
                        {
                            int rel = (int)(so + t - meshStartIndex);
                            if (shapeReplace.TryGetValue(rel,     out var ra)) { a = ra; build.shapedTotal++; }
                            if (shapeReplace.TryGetValue(rel + 1, out var rb)) { b = rb; build.shapedTotal++; }
                            if (shapeReplace.TryGetValue(rel + 2, out var rc)) { c = rc; build.shapedTotal++; }
                        }
                        build.triIn++;

                        if (matcapKeep != null)
                        {
                            if (!matcapKeep.Contains(((long)su << 32) | (uint)(t / 3))) continue;
                            keep.Add(a); keep.Add(b); keep.Add(c);
                            ordinals.Add((int)(t / 3));
                            used[a] = used[b] = used[c] = true;
                            build.triOut++;
                            continue;
                        }

                        // Past the join, the neighbouring part draws this stretch of body. ANY corner in the flap drops the
                        // triangle (the flap set excludes the ring, so both parts end on the same vertices). RAW indices: a
                        // shape key redirects a corner to a morph vertex that is never in the flap set.
                        if (joinFlap != null
                            && (joinFlap.Contains(rawA) || joinFlap.Contains(rawB) || joinFlap.Contains(rawC)))
                        { build.trimmedOut++; continue; }

                        // Outside what this source was cut down to. ANY corner inside keeps it, so the kept region
                        // ends one triangle past the cut and meets whatever drew the rest. RAW indices, as above.
                        if (drawOnly != null
                            && !drawOnly.Contains(rawA) && !drawOnly.Contains(rawB) && !drawOnly.Contains(rawC))
                        { build.trimmedOut++; continue; }

                        if (cov != null && !AnyVisible(cov, uv[a], uv[b], uv[c])) continue;
                        matcapRecord?.PreCap.Add((su, (int)(t / 3), a, b, c));
                        // The toe box was replaced wholesale, so its triangles go; the cap's own are added
                        // below. Anything the cap merely nudged is dropped only if it collapsed outright.
                        if (capPlan != null && capPlan.IsCut(a, b, c))
                        { cutAway[a] = cutAway[b] = cutAway[c] = true; cutTris++; continue; }
                        if (capPlan != null && capPlan.IsDropped(a, b, c)) continue;
                        if (capOutPos != null && CapDegenerate(capSrcPos!, capOutPos, a, b, c)) continue;
                        keep.Add(a); keep.Add(b); keep.Add(c);
                        ordinals.Add((int)(t / 3));
                        used[a] = used[b] = used[c] = true;
                        build.triOut++;
                        matcapRecord?.Final.Add((su, (int)(t / 3), a, b, c));
                    }
                    keptPerSub.Add(keep.ToArray());
                    keptOrdinals.Add(ordinals.ToArray());
                }
            }

            /// <summary>Where each of the SOURCE mesh's vertices is on the body, before the push; a vertex added to the shell since
            /// has none. Empty with no position element.</summary>
            private Vec3[] SkinPositions()
            {
                foreach (var el in decl)
                {
                    if (el.Usage != UsePosition) continue;
                    var at = new Vec3[U16(mo)];
                    Span<float> tmp = stackalloc float[4];
                    for (int i = 0; i < at.Length; i++)
                    {
                        ReadTyped(s, src.Vb + (int)vbo[el.Stream] + i * bs[el.Stream] + el.Offset, el.Type, tmp);
                        at[i] = new Vec3(tmp[0], tmp[1], tmp[2]);
                    }
                    return at;
                }
                return [];
            }

            private bool FinishTriangles()
            {
                // The two walks must agree: a desync leaves every index in range and the cap wired to the wrong vertices.
                if (capUv is { } capPlanned && cornerCursor != capPlanned.Corner.Length)
                    build.diag?.Invoke($"toe cap: mesh {m} — corner cursor ended at {cornerCursor} against "
                               + $"{capPlanned.Corner.Length} projected corner(s); the cap's UVs are misaligned");
                if (cov?.ToeCap != null)
                    build.diag?.Invoke($"toe cap: mesh {m} — plan {(capPlan == null ? "NULL" : "present")}, "
                               + $"the cut removed {cutTris} triangle(s)");

                // The rebuilt cap joins the submesh that lost the most to the cut: its vertices already skin through
                // that bone window.
                // A companion adds nothing of its own: no rebuilt cap, no closed sockets (D4 b2).
                if (matcapKeep == null && capPlan is { NewTriangles.Count: > 0 })
                {
                    int host = 0;
                    for (int su = 1; su < keptPerSub.Count; su++)
                        if (keptPerSub[su].Length > keptPerSub[host].Length) host = su;

                    var grown = new List<ushort>(keptPerSub[host]);
                    foreach (var (a, b, c) in capPlan.NewTriangles)
                    {
                        if (a >= vc || b >= vc || c >= vc) continue;
                        grown.Add(a); grown.Add(b); grown.Add(c);
                        used[a] = used[b] = used[c] = true;
                        build.triOut++;
                    }
                    keptPerSub[host] = grown.ToArray();
                }

                // Close the body's sockets in the garment: small holes on hip-owned skin are filled, only for a layer
                // smoothing the fold and only for holes the BODY has (see CloseHipSockets). Toenail sockets stay open.
                if (!preserve && matcapKeep == null && cov is { FoldSmoothStrength: > 0f })
                {
                    var hipW = MeshRegionWeights(src, m, vc, decl, vbo, bs, [HipBone]);
                    if (hipW != null)
                    {
                        var bodyTris = shapeReplace != null
                            ? ShapedTriangles(src, srcSubIdx, srcSubCount, meshStartIndex, shapeReplace)
                            : MeshTriangles(src, srcSubIdx, srcSubCount);
                        int shut = CloseHipSockets(keptPerSub, bodyTris, decl, outStreams, outStrides, vc, SkinPositions(), hipW,
                                                   ref used, out int shutTris);
                        if (shut > 0)
                        {
                            build.triOut += shutTris;
                            build.diag?.Invoke($"mesh {m}: closed {shut} socket hole(s) on hip-owned skin with {shutTris} triangle(s)");
                        }
                    }
                }

                // WATERTIGHT THE JOIN: the shell's lip landed part-way along rim EDGES, so each landing is a T-junction.
                // Splitting the cap's rim at each landing puts a vertex there without moving anything.
                if (preserve && capUv != null && build.capRimLandings.Count > 0)
                {
                    int added = SplitCapRim(build.capRimLandings, decl, ref outStreams, outStrides, ref vc,
                                            keptPerSub, ref used, out int onVert, out int offEdge);
                    build.diag?.Invoke($"authored cap: split the CAP's rim at {added} of {build.capRimLandings.Count} "
                               + $"shell landing(s) — {onVert} snapped onto, {offEdge} off the boundary");
                    JoinAudit("CAP rim", build.capRimLandings, keptPerSub, decl, outStreams, outStrides, vc, build.diag);
                }
                if (keptPerSub.All(k => k.Length == 0)) return false;   // paints nothing here

                // The UVs moved to another layout, so the tangent frame no longer describes them. Re-fit BEFORE the
                // weld, whose mirror split grows `vc` past `uv`/`uvPre`. Only runs for a UV-converted SHELL mesh.
                if (uvPre != null && uvPre.Length >= vc && uv.Length >= vc
                    && RetangentMesh(outStreams, outStrides, decl, vc, uvPre, uv, keptPerSub))
                    build.uvRetangented++;
                return true;
            }

            /// <summary>
            /// For a shell a companion lies beneath: its UVs, and every triangle it kept that is not a plain one (the rebuilt
            /// cap, closed sockets) — those sample the sheet with nothing beneath them.
            /// </summary>
            private void RecordForMatcap()
            {
                if (matcapRecord == null) return;
                matcapRecord.Uv = uv;
                // What the cap reached: a corner on the cut's lip (the weld below moves it onto the cap's rim), or one the
                // cap moved.
                float eps2 = DegenerateMoveEpsilon * DegenerateMoveEpsilon;
                bool Reached(ushort v)
                {
                    if (v < cutAway.Length && cutAway[v]) return true;
                    if (capSrcPos == null || capOutPos == null || v >= capSrcPos.Length || v >= capOutPos.Length) return false;
                    var (p, q) = (capSrcPos[v], capOutPos[v]);
                    float dx = p.X - q.X, dy = p.Y - q.Y, dz = p.Z - q.Z;
                    return dx * dx + dy * dy + dz * dz > eps2;
                }
                foreach (var t in matcapRecord.Final)
                    if (Reached(t.A) || Reached(t.B) || Reached(t.C)) matcapRecord.CapReached.Add((t.Su, t.Ord));
                var plain = new HashSet<(ushort, ushort, ushort)>(matcapRecord.Final.Select(t => (t.A, t.B, t.C)));
                foreach (var tris in keptPerSub)
                    for (int i = 0; i + 2 < tris.Length; i += 3)
                    {
                        var t = (tris[i], tris[i + 1], tris[i + 2]);
                        if (plain.Contains(t)) continue;
                        if (t.Item1 >= uv.Length || t.Item2 >= uv.Length || t.Item3 >= uv.Length) continue;
                        matcapRecord.Extra.Add(t);
                    }
            }

            /// <summary>
            /// The triangles of <see cref="keptPerSub"/> that <paramref name="want"/> accepts, with the UVs read back from the
            /// written stream (a vertex a split or stitch added has no entry in <see cref="uv"/>).
            /// </summary>
            private IEnumerable<((float U, float V) A, (float U, float V) B, (float U, float V) C)> DrawnWithStreamUvs(
                Func<ushort, ushort, ushort, bool> want)
            {
                VElem? uvEl = null;
                foreach (var el in decl)
                    if (el.Usage == UseUV && el.UsageIndex == 0) { uvEl ??= el; }
                if (uvEl is not { } ue) yield break;
                var st = outStreams[ue.Stream];
                int stride = outStrides[ue.Stream];
                var f = new float[4];
                (float U, float V) Uv(ushort v)
                {
                    ReadTyped(st, v * stride + ue.Offset, ue.Type, f);
                    return (f[0], f[1]);
                }
                foreach (var tris in keptPerSub)
                    for (int i = 0; i + 2 < tris.Length; i += 3)
                    {
                        ushort a = tris[i], b = tris[i + 1], c = tris[i + 2];
                        if ((Math.Max(a, Math.Max(b, c)) + 1) * stride > st.Length || !want(a, b, c)) continue;
                        yield return (Uv(a), Uv(b), Uv(c));
                    }
            }

            /// <summary>A grafted cap mesh under a shell a companion lies beneath: what it draws, as written.</summary>
            private void RecordCapDrawn(MatcapMainRecord rec) => rec.CapDrawn.AddRange(DrawnWithStreamUvs((_, _, _) => true));

            /// <summary>Every vertex stream before the cap's weld, for a shell a companion lies beneath.</summary>
            private (int Vc, byte[][] Streams)? WeldSnapshot()
            {
                if (build.weldRim is not { Length: > 0 } || preserve) return null;   // the weld runs only then
                return (vc, outStreams.Select(st => (byte[])st.Clone()).ToArray());
            }

            /// <summary>
            /// What the cap's weld changed (a vertex moved, re-UV'd, or added by a split): the plain triangles on such a vertex
            /// are kept out of the companion (it does not follow the weld), and every triangle the shell draws on one is
            /// denied to the cut, with the UVs it is drawn with.
            /// </summary>
            private void RecordWeldReach((int Vc, byte[][] Streams) before)
            {
                if (matcapRecord == null) return;
                // Any byte of a vertex the weld rewrote (position, UV, normal, weights): conservative, the companion simply
                // keeps fewer triangles next to the cap.
                var reached = new bool[Math.Max(vc, before.Vc)];
                for (int i = 0; i < reached.Length; i++)
                {
                    if (i >= before.Vc) { reached[i] = true; continue; }
                    for (int st = 0; st < outStreams.Length && st < before.Streams.Length && !reached[i]; st++)
                    {
                        int stride = outStrides[st], o = i * stride;
                        var now = outStreams[st];
                        var was = before.Streams[st];
                        if (o + stride > now.Length || o + stride > was.Length
                            || !now.AsSpan(o, stride).SequenceEqual(was.AsSpan(o, stride)))
                            reached[i] = true;
                    }
                }
                // A plain triangle the weld re-pointed at other vertices, or dropped, is gone from what the shell draws.
                var drawn = new HashSet<(ushort, ushort, ushort)>();
                foreach (var tris in keptPerSub)
                    for (int i = 0; i + 2 < tris.Length; i += 3) drawn.Add((tris[i], tris[i + 1], tris[i + 2]));
                foreach (var t in matcapRecord.Final)
                    if (reached[t.A] || reached[t.B] || reached[t.C] || !drawn.Contains((t.A, t.B, t.C)))
                        matcapRecord.CapReached.Add((t.Su, t.Ord));
                bool Reached(ushort v) => v >= reached.Length || reached[v];   // past the array: added after it was sized
                matcapRecord.Welded.AddRange(DrawnWithStreamUvs((a, b, c) => Reached(a) || Reached(b) || Reached(c)));
            }

            private void WeldToCapRim()
            {
                new CapWeld(this).Run();
            }

            private void CompactStreams()
            {
                // Recounted: the weld drops collapsed triangles after `used` was filled, and a vertex nothing points
                // at would still be emitted.
                Array.Clear(used);
                foreach (var sub in keptPerSub)
                    foreach (var i in sub) used[i] = true;

                // Compact each vertex stream down to the vertices the surviving triangles reference.
                streamCount = outStreams.Length;
                remap = new ushort[vc];
                nv = 0;
                var comp = new MemoryStream[streamCount];
                for (int st = 0; st < streamCount; st++) comp[st] = new MemoryStream();
                for (int i = 0; i < vc; i++)
                {
                    if (!used[i]) continue;
                    remap[i] = nv++;
                    for (int st = 0; st < streamCount; st++)
                        comp[st].Write(outStreams[st], i * outStrides[st], outStrides[st]);
                }
                build.vertOut += nv;

                vOff = new uint[streamCount];
                for (int st = 0; st < streamCount; st++)
                {
                    vOff[st] = (uint)build.vBuf.Position;
                    build.vBuf.Write(comp[st].GetBuffer(), 0, (int)comp[st].Length);
                }

                meshStartIdx = build.idxCursor;
                keptSubs = 0;
                subsForMesh = new List<byte[]>();
            }

            private void RebuildBoneMap()
            {
                // Every mesh publishes its own bone map: one window per submesh, holding that mesh's bone table as
                // bone indices into the output's name list. It is the layout every game and author model has.
                //
                // Never the source's map carried over with its windows rebased. A source's windows commonly reach
                // further than its own map — harmless in that file, where a reader falls back to the bone table —
                // but rebased into a MERGED map those same windows land inside another source's entries, and the
                // mesh comes out wearing another mesh's bones. That is what sent a refitted body's parts to the
                // wrong joints in every tool that reads this map, while the game, which skins from the bone table,
                // drew it correctly.
                //
                // Not the local slots 0..n-1 either: that names the wrong bone for every vertex the same way.
                var window = OutputBoneTable();
                for (int su = 0; su < srcSubCount; su++)
                {
                    var keep = keptPerSub[su];
                    if (keep.Length == 0) continue;
                    int ss = src.SubmeshStart + (srcSubIdx + su) * 16;
                    // Cleared when Proteus owns this geometry's visibility (ContentGeometry.OwnAttributes), or the HOST's
                    // IMC mask could cull it.
                    // With dropVariantAttrs, the variant bits go and every other tag stays (ContentGeometry.DropVariantAttributes).
                    uint mask = dropVariantAttrs ? U32(ss + 8) & ~VariantBits(src) : U32(ss + 8);
                    // With dropAttrs, the named tags go too (ContentGeometry.DropAttributes).
                    mask &= ~NamedBits(src, dropAttrs);
                    uint outMask = clearAttrs ? 0 : build.RemapAttrs(src, mask);
                    if (switches == null || !switches.TryGetValue(su, out var sw))
                    {
                        WriteSubmesh(keep, outMask, window);
                        continue;
                    }
                    // Switched (ContentGeometry.Switches): the listed triangles leave the submesh and are written again once
                    // per tag set, each copy tagged as the submesh is plus the set's names, on the same vertices.
                    var ords = keptOrdinals[su];
                    if (ords.Length * 3 != keep.Length)
                        throw new InvalidOperationException($"mesh {m} submesh {su}: switched triangles out of step with their ordinals");
                    var rest = new List<ushort>();
                    var switched = new List<ushort>();
                    for (int k = 0; k < ords.Length; k++)
                        (sw.Ordinals == null || sw.Ordinals.Contains(ords[k]) ? switched : rest).AddRange(keep.AsSpan(k * 3, 3));
                    if (rest.Count > 0) WriteSubmesh(rest.ToArray(), outMask, window);
                    if (switched.Count == 0) continue;
                    var copy = switched.ToArray();
                    foreach (var set in sw.TagSets)
                    {
                        uint bits = 0;
                        foreach (string name in set)
                            bits |= build.attrIndex.TryGetValue(name, out int at)
                                ? 1u << at
                                : throw new InvalidOperationException($"switch tag {name} has no attribute slot");
                        WriteSubmesh(copy, outMask | bits, window);
                        build.switchCopies++;
                        build.switchTriangles += copy.Length / 3;
                    }
                }
            }

            /// <summary>One output submesh: its indices, its tags and a bone window of its own.</summary>
            private void WriteSubmesh(ushort[] keep, uint outMask, ushort[] window)
            {
                uint subStart = build.idxCursor;
                var idxBytes = new byte[keep.Length * 2];
                for (int k = 0; k < keep.Length; k++)
                    BitConverter.TryWriteBytes(idxBytes.AsSpan(k * 2), remap[keep[k]]);
                build.iBuf.Write(idxBytes);
                build.idxCursor += (uint)keep.Length;

                var ns = new byte[16];
                W32(ns, 0, subStart);
                W32(ns, 4, (uint)keep.Length);
                W32(ns, 8, outMask);
                // A window of its OWN, never one shared by every submesh of the mesh: of 275 game and author
                // models measured, every one gives each submesh its own and not one shares.
                W16(ns, 12, (ushort)build.submeshBoneMap.Count);
                W16(ns, 14, (ushort)window.Length);
                foreach (var bn in window) build.submeshBoneMap.Add(bn);
                subsForMesh.Add(ns);
                keptSubs++;
            }

            /// <summary>
            /// This mesh's OWN bone table, entries remapped onto the union list. Never merged with other meshes'
            /// tables — ubyte4 vertex indices cap a table at 255 entries. The rebuilt table when a reskin or a cap
            /// weld made one, otherwise the source's own, by name.
            /// </summary>
            private ushort[] OutputBoneTable()
            {
                if (outTable != null) return outTable;
                if (capBoneTable != null) return outTable = capBoneTable;

                var srcTable = srcBoneTbl < src.BoneTables.Length ? src.BoneTables[srcBoneTbl] : [];
                var t = new ushort[srcTable.Length];
                for (int i = 0; i < srcTable.Length; i++)
                {
                    var name = srcTable[i] < src.BoneNames.Length ? src.BoneNames[srcTable[i]] : null;
                    t[i] = name != null && build.boneIndex.TryGetValue(name, out var ui) ? ui : (ushort)0;
                }
                return outTable = t;
            }

            private ushort[]? outTable;

            private void WriteMesh()
            {
                var table = OutputBoneTable();

                var nm = new byte[36];
                W16(nm, 0, nv);
                W32(nm, 4, build.idxCursor - meshStartIdx);
                W16(nm, 8, materialIndex);
                W16(nm, 10, build.subCursor);
                W16(nm, 12, keptSubs);
                W16(nm, 14, (ushort)build.boneTables.Count);  // this mesh's own table
                W32(nm, 16, meshStartIdx);
                W32(nm, 20, vOff[0]);
                W32(nm, 24, streamCount > 1 ? vOff[1] : 0);
                W32(nm, 28, streamCount > 2 ? vOff[2] : 0);
                nm[32] = outStrides[0];
                nm[33] = streamCount > 1 ? outStrides[1] : (byte)0;
                nm[34] = streamCount > 2 ? outStrides[2] : (byte)0;
                nm[35] = (byte)streamCount;

                build.meshOut.Add(nm);
                build.declOut.Add(declBlock);
                build.boneTables.Add(table);
                build.subOut.AddRange(subsForMesh);
                build.subCursor += keptSubs;
            }

            private uint U32(int o) => BitConverter.ToUInt32(s, o);

            private ushort U16(int o) => BitConverter.ToUInt16(s, o);
        }
    }
}
