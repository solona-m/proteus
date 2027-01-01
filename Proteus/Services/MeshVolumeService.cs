using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using CheapLoc;
using Vec3 = Proteus.Services.SecondSkinWriter.Vec3;

using Proteus.Services.HairFlow;

namespace Proteus.Services;

/// <summary>What the brush changed in a mod, so it can be put back.</summary>
internal sealed class MeshVolumeRecord
{
    /// <summary>Model files that were edited, relative to the mod root, with forward slashes.</summary>
    [JsonPropertyName("Files")] public List<string> Files { get; set; } = [];

    /// <summary>Which generation of <see cref="MeshVolumeSolve"/> wrote each file.</summary>
    [JsonPropertyName("Versions")] public Dictionary<string, int> Versions { get; set; }
        = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The furthest anything was moved, in metres, per file — for the panel to report.</summary>
    [JsonPropertyName("Worst")] public Dictionary<string, float> Worst { get; set; }
        = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the Shine slider wrote into each hair mask; null when it wrote none.</summary>
    [JsonPropertyName("Shine")] public Dictionary<string, ShineEntry>? Shine { get; set; }

    /// <summary>Everything the record holds about one file.</summary>
    internal readonly record struct Entry(List<string> Files, int? Version, float? Worst, ShineEntry? Shine);

    [JsonIgnore] internal bool IsEmpty => Files.Count == 0 && Versions.Count == 0 && Worst.Count == 0 && Shine is not { Count: > 0 };

    internal bool Names(string rel)
        => Files.Contains(rel, StringComparer.OrdinalIgnoreCase) || Versions.ContainsKey(rel) || Worst.ContainsKey(rel)
        || ShineOf(rel) != null;

    internal ShineEntry? ShineOf(string rel) => Shine != null && Shine.TryGetValue(rel, out var s) ? s : null;

    /// <summary>Take everything about <paramref name="rel"/> out of the record.</summary>
    internal Entry Take(string rel)
    {
        var taken = new Entry(Files.Where(f => f.Equals(rel, StringComparison.OrdinalIgnoreCase)).ToList(),
                              Versions.TryGetValue(rel, out var v) ? v : null, Worst.TryGetValue(rel, out var w) ? w : null, ShineOf(rel));
        Files.RemoveAll(f => f.Equals(rel, StringComparison.OrdinalIgnoreCase));
        Versions.Remove(rel);
        Worst.Remove(rel);
        Shine?.Remove(rel);
        if (Shine is { Count: 0 }) Shine = null;
        return taken;
    }

    /// <summary>Put back what <see cref="Take"/> took out.</summary>
    internal void PutBack(string rel, Entry entry)
    {
        Files.AddRange(entry.Files);
        if (entry.Version is { } v) Versions[rel] = v;
        if (entry.Worst is { } w) Worst[rel] = w;
        if (entry.Shine is { } s) SetShine(rel, s);
    }

    internal void SetShine(string rel, ShineEntry entry)
        => (Shine ??= new(StringComparer.OrdinalIgnoreCase))[rel] = entry;
}

/// <summary>One hair mask the Shine slider wrote.</summary>
/// <param name="Percent">The slider's value; null where it isn't known (an older Proteus dropped the entry).</param>
/// <param name="Hash">The file's SHA-256 with that value, in hex.</param>
/// <param name="Previous">Only while a write is under way: what the file held before it. A stop between the record and the
/// texture then still leaves a file that is recognised as ours.</param>
internal sealed record ShineEntry(int? Percent, string Hash,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ShineEntry? Previous = null);

/// <summary>
/// Writes a brush edit into a mod's own model file, and puts it back.
/// <para/>
/// The edit is positions and normals IN PLACE. Nothing changes the file's length, so no offset in the header
/// moves and none of <see cref="ModelAttributeWriter"/>'s splice-and-shift machinery is needed — the bytes
/// are copied and overwritten where they sit. That is the same property
/// <c>BodyBridge.SmoothBodyNipples</c> relies on, and it is what makes this safe to do to somebody
/// else's mod.
/// <para/>
/// Arranged the way the other two writers in this project are: the model is patched in memory and only
/// written once it has succeeded, so a refusal leaves the mod untouched rather than half-edited. The
/// author's file is copied aside before the first write and the record names what was done.
/// </summary>
internal static partial class MeshVolumeService
{
    public const string RecordFile = "meshvolume.json";
    public const string BackupSubdir = "meshvolume-backup";

    /// <summary>
    /// Held around every backup, write and record update. Apply to other sizes saves from a worker thread while the
    /// framework thread goes on saving the open model, and the record is read, changed and written back: unguarded,
    /// one save's rewrite drops the other's entry — and an entry missing from the record is a file Undo saved changes
    /// never restores, whose backup it then deletes with the folder. Two backups of one shared material racing is the
    /// same story: the loser can copy the file the winner has already patched and keep that as "the original".
    /// Only the writing is held, never the edit's computation, so the framework thread waits at most one file's write.
    /// The gear shader upgrade (<see cref="ShaderUpgradeWriter"/>) takes it too, inside <see cref="ModManifestLock.Gate"/>;
    /// nothing here takes the Gate, so the two cannot deadlock.
    /// </summary>
    internal static readonly object WriteLock = new();

    /// <param name="UnmappedSpares">Distinct shape-key replacement vertices whose base vertex could not be found
    /// from any slot naming them, so they keep the author's position. Enabling that shape reverts the edit on the slots it rewires, which
    /// looks exactly like the brush having missed a patch — hence a count rather than silence.</param>
    /// <param name="WindMeshesRefused">Meshes wind could not be written to because the wind channel could not
    /// be added — every declaration slot used, or a vertex record already at the format's size limit.</param>
    /// <param name="FlowMeshesRefused">Meshes whose combed directions were left out: the file has no room for them.</param>
    /// <param name="TexturesKept">An undo's: hair masks left as they are, because they changed since Shine was set.</param>
    /// <param name="TexturesStuck">An undo's: of those, how many it couldn't settle, and stay recorded.</param>
    public sealed record Outcome(bool Ok, string Message, int FilesWritten, int UnmappedSpares = 0,
                                 int WindMeshesRefused = 0, int FlowMeshesRefused = 0, int TexturesKept = 0, int TexturesStuck = 0);

    /// <summary>The bytes of one edited model, plus what the caller needs to warn about.</summary>
    /// <param name="UnmappedSpares">As <see cref="Outcome"/>'s: distinct spares, not the slots naming them.</param>
    /// <param name="WindChannel">What adding the wind channel did, when wind was painted; null otherwise.</param>
    /// <param name="Flow">What writing the hair directions did, when any were combed; null otherwise.</param>
    internal sealed record Written(byte[] Model, int UnmappedSpares, bool HasOtherLods,
                                   VertexColorWriter.Report? WindChannel = null, HairFlowWriter.Report? Flow = null);

    private const int BBoxSize = 32;   // min Vec4 then max Vec4

    /// <summary>
    /// Apply the brush to one model and write it into the mod.
    /// </summary>
    /// <param name="mdl">The bytes the solve was BUILT FROM — not whatever is on disk now. The panel saves
    /// repeatedly as strokes come in, and each save is those bytes plus the whole edit so far; starting from
    /// the file on disk would apply every earlier stroke a second time on every save.</param>
    /// <param name="writeUntouched">Write even when nothing is painted. An autosave after undoing back to
    /// nothing has to put the unpainted model back, or the last saved edit stays in the mod.</param>
    public static Outcome Apply(string modRoot, string rel, byte[] mdl, MeshVolumeSolve solve,
                                bool writeUntouched = false)
    {
        rel = Rel(rel);
        if (!solve.Dirty && !writeUntouched)
            return new Outcome(false, ProteusLoc.Localize("MeshVolume.Apply.Nothing",
                "Nothing has been painted, so there is nothing to save."), 0);

        Written written;
        try { written = Inflate(mdl, solve); }
        catch (ModelAttributeWriter.ModelEditException ex)
        {
            // Nothing is on disk yet, which is the whole point of editing in memory first.
            return new Outcome(false, string.Format(ProteusLoc.Localize("MeshVolume.Apply.EditFailed.Fmt",
                "{0} could not be edited: {1}. Nothing has been written."), rel, ex.Message), 0);
        }
        catch (Exception ex)
        {
            return new Outcome(false, string.Format(ProteusLoc.Localize("MeshVolume.Apply.EditFailed.Fmt",
                "{0} could not be edited: {1}. Nothing has been written."), rel, ex.Message), 0);
        }

        // ── from here on the mod is being changed ───────────────────────────
        bool modelWritten = false;   // a failure after it leaves our own bytes in the file, and says so
        try
        {
            lock (WriteLock)
            {
                // Both resolved before anything is copied: a rel outside the mod throws here, with nothing on disk.
                var target = ModPath.Resolve(modRoot, rel);
                var backup = ModPath.Backup(modRoot, BackupSubdir, rel);
                // A record that is there and cannot be read is never written over: the new one would name only this file,
                // and the brush's Undo and a size set would no longer know the others.
                // Read once: a second read, after the model is written, could fail where this one did not.
                var record = ReadRecord(modRoot);
                if (record == null && HasRecordFile(modRoot)) return new Outcome(false, RecordUnreadableText(), 0);
                Backup(target, backup);
                // Stamped only when the save changes the file (ModelBackupOrder). Lengths first: a stat, no read; the
                // equal-length read hits the OS cache the previous save's write just filled.
                bool changed = !File.Exists(target) || new FileInfo(target).Length != written.Model.Length
                            || !File.ReadAllBytes(target).AsSpan().SequenceEqual(written.Model);
                PenumbraModMeta.AtomicWrite(target, written.Model);
                modelWritten = true;
                if (changed) ModelBackupOrder.NoteChanged(modRoot, BackupSubdir, rel);

                record ??= new MeshVolumeRecord();
                if (!record.Files.Contains(rel, StringComparer.OrdinalIgnoreCase)) record.Files.Add(rel);
                record.Versions[rel] = MeshVolumeSolve.Version;
                record.Worst[rel] = solve.Worst;
                WriteRecord(modRoot, record);
            }
        }
        catch (Exception ex)
        {
            return new Outcome(false, string.Format(
                ProteusLoc.Localize("MeshVolume.Apply.Failed.Fmt", "Writing failed: {0}"), ex.Message), modelWritten ? 1 : 0);
        }

        return new Outcome(true, "", 1, written.UnmappedSpares, written.WindChannel?.MeshesRefused ?? 0,
                           written.Flow?.MeshesRefused ?? 0);
    }

    /// <summary>
    /// The edit itself, on bytes alone — no mod folder, no record. Separate so it can be tested against a
    /// model without a folder on disk around it.
    /// </summary>
    /// <param name="carrySpares">
    /// Move each shape key's spare vertices by their BASE vertex's delta (see <see cref="CarrySpares"/>). False moves
    /// every vertex by its own delta, spares included — right for an edit that is a function of each vertex's own
    /// weights, as the racial bend is: the game skins a spare with its own weights too.
    /// </param>
    internal static Written Inflate(byte[] mdl, IMeshEdit solve, bool carrySpares = true)
    {
        SecondSkinWriter.Source src;
        try { src = SecondSkinWriter.Parse(mdl); }
        catch (Exception ex)
        {
            throw new ModelAttributeWriter.ModelEditException(string.Format(
                ProteusLoc.Localize("Service.ModelEdit.Unreadable.Fmt", "this model could not be read ({0})"), ex.Message));
        }

        // A face's neck morph table is NOT refused. It is a handful of per-bone adjustments (position, normal,
        // bone indices), not a copy of the vertices, so moving vertices does not put it out of step; every write
        // here is in place or in the vertex buffer, and Parse now walks past it and the Patch 7.2 face table to
        // find the bounding boxes. Faces are sculpted with small brushes.

        if (src.ModelBBoxAt <= 0 || src.ModelBBoxAt + 4 * BBoxSize > mdl.Length)
            throw new ModelAttributeWriter.ModelEditException(ProteusLoc.Localize("Service.ModelEdit.BoundingBoxes",
                "this model's bounding boxes are not where the format says they are"));

        var o = (byte[])mdl.Clone();

        // Every mesh the concatenated arrays came from, in the order they were read — the only route back
        // from a vertex the brush moved to the bytes that describe it.
        var spanOf = new Dictionary<int, MeshSpan>();
        foreach (var span in solve.Spans) spanOf[span.Mesh] = span;

        // Shape replacement vertices are found FIRST and then excluded from the main pass, because a spare
        // must be displaced exactly once and by its base vertex's delta — not by its own.
        //
        // Two ways the naive order goes wrong, both silent. A spare is an ordinary vertex as far as the
        // reader is concerned, so it welds by POSITION like any other — and it sits at the shape's target
        // pose, which may coincide with a node the brush moved, giving it a displacement that has nothing to
        // do with the vertex it stands in for. And where a model names the same vertex as both a base and a
        // replacement, the two passes would each add the delta, moving it twice as far as anything around it.
        var spares = carrySpares ? SpareVertices(mdl, src) : [];

        foreach (var span in solve.Spans)
        {
            int mo = src.MeshStart + span.Mesh * 36;
            if (mo + 36 > mdl.Length) continue;

            var decl = span.Mesh < src.Decls.Length ? src.Decls[span.Mesh] : [];
            SecondSkinWriter.VElem? posEl = null, nrmEl = null;
            foreach (var el in decl)
            {
                if (el.Usage == SecondSkinWriter.UsePosition) posEl = el;
                else if (el.Usage == SecondSkinWriter.UseNormal) nrmEl = el;
            }
            if (posEl is not { } pe) continue;

            // WriteXYZ has no default arm: handed a type it does not know it writes nothing and returns,
            // leaving the vertex exactly where it was. The edit would then be structurally perfect and move
            // the model nowhere, which is the worst kind of bug to go looking for.
            if (Array.IndexOf(ModelAttributeWriter.PositionTypes, pe.Type) < 0)
                throw new ModelAttributeWriter.ModelEditException(string.Format(
                    ProteusLoc.Localize("Service.ModelEdit.PositionFormat.Fmt",
                        "mesh {0} stores its positions in a format this cannot write (type {1})"), span.Mesh, pe.Type));

            WriteSpan(o, src, mo, span, pe, nrmEl, solve, spares);
        }

        int unmapped = carrySpares ? CarrySpares(o, mdl, src, spanOf, solve) : 0;
        GrowExtents(o, src, solve.Worst);

        // WIND LAST, because adding the channel changes the file's length and every in-place write above
        // addresses the original layout. Only when wind was actually painted: a model the user only pulled keeps
        // its vertex layout exactly as the author shipped it.
        VertexColorWriter.Report? wind = null;
        if (solve.WindEdited)
        {
            o = VertexColorWriter.EnsureSecondColor(o, out var report);
            VertexColorWriter.WriteWind(o, solve.Spans, solve.WindAt);
            wind = report;
        }

        // After the wind, whose channel may have taken the room some of these needed.
        HairFlowWriter.Report? flow = null;
        if (solve.Flow is { } combed)
        {
            o = HairFlowWriter.Write(o, combed, out var report);
            flow = report;
        }

        // One byte: the next is Flags1, and reading both as a u16 called every model with a flag set multi-level.
        return new Written(o, unmapped, mdl[src.Mh + 22] > 1, wind, flow);
    }

    /// <summary>
    /// Every vertex named as a shape's replacement, per mesh — the spares, which the main pass must leave
    /// alone. Keyed <c>(mesh &lt;&lt; 32) | localVertex</c>.
    /// </summary>
    internal static HashSet<long> SpareVertices(byte[] mdl, SecondSkinWriter.Source src)
    {
        var spares = new HashSet<long>();
        if (src.Shapes.Count == 0) return spares;

        int end = Math.Min(src.Lod0MeshIndex + src.Lod0MeshCount, src.MeshCount);
        foreach (var (_, entries) in src.Shapes)
        foreach (var entry in entries)
        for (int m = src.Lod0MeshIndex; m < end; m++)
        {
            int mo = src.MeshStart + m * 36;
            if (mo + 36 > mdl.Length) continue;
            uint start = BitConverter.ToUInt32(mdl, mo + 16), count = BitConverter.ToUInt32(mdl, mo + 4);
            if (entry.MeshIndexOffset < start || entry.MeshIndexOffset >= start + count) continue;

            foreach (var (_, replace) in entry.Values) spares.Add(((long)m << 32) | replace);
            break;
        }
        return spares;
    }

    private static void WriteSpan(byte[] o, SecondSkinWriter.Source src, int mo, MeshSpan span,
                                  SecondSkinWriter.VElem pe, SecondSkinWriter.VElem? nrmEl,
                                  IMeshEdit solve, HashSet<long> spares)
    {
        uint[] vbo =
        {
            BitConverter.ToUInt32(o, mo + 20), BitConverter.ToUInt32(o, mo + 24),
            BitConverter.ToUInt32(o, mo + 28),
        };
        byte[] bs = { o[mo + 32], o[mo + 33], o[mo + 34] };
        if (pe.Stream > 2 || bs[pe.Stream] == 0) return;

        Span<float> tmp = stackalloc float[4];
        for (int k = 0; k < span.Count; k++)
        {
            if (spares.Contains(((long)span.Mesh << 32) | (uint)k)) continue;

            var d = solve.DeltaAt(span.BaseVertex + k);
            if (d.X == 0f && d.Y == 0f && d.Z == 0f) continue;

            int pa = (int)(src.Vb + vbo[pe.Stream]) + k * bs[pe.Stream] + pe.Offset;
            if (pa < 0 || pa + 16 > o.Length) continue;

            // Read the stored position and add the displacement, rather than writing the solve's own idea of
            // where the vertex started. They agree today — the solve decoded these very bytes — but only one
            // of the two is what the game will read, and a half-float position round-trips lossily.
            SecondSkinWriter.ReadTyped(o, pa, pe.Type, tmp);
            SecondSkinWriter.WriteXYZ(o, pa, pe.Type, tmp[0] + d.X, tmp[1] + d.Y, tmp[2] + d.Z);

            // Normals too. A stale normal does not merely mis-shade: anything that cuts a shell from this
            // surface offsets along it, so the garment above would splay where the normal still describes
            // the shape before the edit.
            if (nrmEl is not { } ne || ne.Stream > 2 || bs[ne.Stream] == 0) continue;
            int na = (int)(src.Vb + vbo[ne.Stream]) + k * bs[ne.Stream] + ne.Offset;
            if (na < 0 || na + 16 > o.Length) continue;

            var n = solve.NormalAt(span.BaseVertex + k);
            if (n.X == 0f && n.Y == 0f && n.Z == 0f) continue;
            SecondSkinWriter.WriteNormal(o, na, ne.Type, n.X, n.Y, n.Z);
        }
    }

    /// <summary>
    /// Move each shape key's replacement vertices with the base vertices they stand in for.
    /// <para/>
    /// A shape does not store offsets: every <c>ShapeValue</c> rewires one index-buffer slot to a whole
    /// spare vertex living in the same mesh's buffer. Those spares carry the shape's target pose and are
    /// named by no triangle, so the brush never sees them — and left behind, enabling the shape puts the
    /// slots it rewires back exactly where the author had them. On a garment that means turning a body
    /// slider on undoes the clipping fix along whatever the slider touches, which is most of the garment.
    /// <para/>
    /// The spare takes its BASE vertex's displacement rather than being solved for itself, because the shape
    /// is a difference from the base pose and that difference is what has to survive the edit.
    /// <para/>
    /// ONCE per spare, however many values name it. A value rewires one SLOT, and exporters name a spare from every
    /// slot its base vertex fills — one per triangle around it, and again in every size shape that moves it. Adding
    /// the delta per value moved each spare that many times as far, and turning the shape on tore the surface into
    /// spikes. The first slot that resolves decides: every slot naming one spare stands on the same point, or on a
    /// welded seam copy of it that the edit moved identically. (The wind write in
    /// <see cref="VertexColorWriter"/> lets the LAST slot win instead; it writes a value rather than adding one, so
    /// on that same layout the two agree.)
    /// </summary>
    /// <returns>How many distinct spares no slot could place.</returns>
    private static int CarrySpares(byte[] o, byte[] mdl, SecondSkinWriter.Source src,
                                   Dictionary<int, MeshSpan> spanOf, IMeshEdit solve)
    {
        if (src.Shapes.Count == 0) return 0;
        Span<float> tmp = stackalloc float[4];

        // Keyed (mesh << 32) | localVertex, as SpareVertices is. A spare is CARRIED once a slot has resolved it, moved
        // or not — a zero delta is an answer, and a later slot must not overrule it. A spare no owning mesh can be found
        // for keeps its entry offset in place of the mesh, so two such spares are not counted as one.
        var carried = new HashSet<long>();
        var missed = new HashSet<(int Mesh, uint Offset, ushort Replace)>();

        // Which mesh owns an index-buffer window, by the mesh's own index range.
        var meshes = new List<(int Mesh, uint Start, uint Count)>();
        int end = Math.Min(src.Lod0MeshIndex + src.Lod0MeshCount, src.MeshCount);
        for (int m = src.Lod0MeshIndex; m < end; m++)
        {
            int mo = src.MeshStart + m * 36;
            if (mo + 36 > mdl.Length) continue;
            meshes.Add((m, BitConverter.ToUInt32(mdl, mo + 16), BitConverter.ToUInt32(mdl, mo + 4)));
        }

        foreach (var (_, entries) in src.Shapes)
        foreach (var entry in entries)
        {
            int ownerMesh = -1;
            foreach (var (m, start, count) in meshes)
                if (entry.MeshIndexOffset >= start && entry.MeshIndexOffset < start + count)
                { ownerMesh = m; break; }

            if (ownerMesh < 0 || !spanOf.TryGetValue(ownerMesh, out var span))
            {
                foreach (var (_, replace) in entry.Values)
                    missed.Add(ownerMesh < 0 ? (-1, entry.MeshIndexOffset, replace) : (ownerMesh, 0, replace));
                continue;
            }

            int mo = src.MeshStart + ownerMesh * 36;
            var decl = ownerMesh < src.Decls.Length ? src.Decls[ownerMesh] : [];
            SecondSkinWriter.VElem? posEl = null, nrmEl = null;
            foreach (var el in decl)
            {
                if (el.Usage == SecondSkinWriter.UsePosition) posEl = el;
                else if (el.Usage == SecondSkinWriter.UseNormal) nrmEl = el;
            }
            if (posEl is not { } pe) { MissAll(entry); continue; }

            uint[] vbo =
            {
                BitConverter.ToUInt32(mdl, mo + 20), BitConverter.ToUInt32(mdl, mo + 24),
                BitConverter.ToUInt32(mdl, mo + 28),
            };
            byte[] bs = { mdl[mo + 32], mdl[mo + 33], mdl[mo + 34] };
            if (pe.Stream > 2 || bs[pe.Stream] == 0) { MissAll(entry); continue; }

            foreach (var (baseIdx, replace) in entry.Values)
            {
                long key = ((long)ownerMesh << 32) | replace;
                if (carried.Contains(key)) continue;

                long slot = entry.MeshIndexOffset + baseIdx;
                if (src.Ib + slot * 2 + 2 > mdl.Length) { missed.Add((ownerMesh, 0, replace)); continue; }
                int baseVertex = BitConverter.ToUInt16(mdl, src.Ib + (int)slot * 2);
                if (baseVertex >= span.Count || replace >= span.Count) { missed.Add((ownerMesh, 0, replace)); continue; }

                int pa = (int)(src.Vb + vbo[pe.Stream]) + replace * bs[pe.Stream] + pe.Offset;
                if (pa < 0 || pa + 16 > o.Length) { missed.Add((ownerMesh, 0, replace)); continue; }

                carried.Add(key);
                var d = solve.DeltaAt(span.BaseVertex + baseVertex);
                if (d.X == 0f && d.Y == 0f && d.Z == 0f) continue;

                SecondSkinWriter.ReadTyped(o, pa, pe.Type, tmp);
                SecondSkinWriter.WriteXYZ(o, pa, pe.Type, tmp[0] + d.X, tmp[1] + d.Y, tmp[2] + d.Z);

                if (nrmEl is not { } ne || ne.Stream > 2 || bs[ne.Stream] == 0) continue;
                int na = (int)(src.Vb + vbo[ne.Stream]) + replace * bs[ne.Stream] + ne.Offset;
                if (na < 0 || na + 16 > o.Length) continue;
                var n = solve.NormalAt(span.BaseVertex + baseVertex);
                if (n.X == 0f && n.Y == 0f && n.Z == 0f) continue;
                SecondSkinWriter.WriteNormal(o, na, ne.Type, n.X, n.Y, n.Z);
            }

            void MissAll(SecondSkinWriter.ShapeMeshEntry e)
            {
                foreach (var (_, replace) in e.Values) missed.Add((ownerMesh, 0, replace));
            }
        }

        // A spare one slot could not place and another did is not lost.
        int unmapped = 0;
        foreach (var m in missed)
            if (m.Mesh < 0 || !carried.Contains(((long)m.Mesh << 32) | m.Replace)) unmapped++;
        return unmapped;
    }

    /// <summary>
    /// Widen every stored extent by the furthest anything moved.
    /// <para/>
    /// Nothing in this project ever recomputed a bounding box, and an inflate is the one edit that makes
    /// that matter: it moves geometry monotonically outward, which is exactly the direction that understates
    /// a box. Understating a radius or a clip distance makes the game cull the model while the body it
    /// belongs to is still on screen — blinking out at an angle or a distance, with nothing in any log.
    /// <para/>
    /// Grown by a known amount rather than re-measured from the vertices. Re-measuring would also quietly
    /// correct extents that were already understated for unrelated reasons, which is a different change than
    /// the one the user asked for, on a file that is not ours.
    /// </summary>
    private static void GrowExtents(byte[] o, SecondSkinWriter.Source src, float by)
    {
        if (by <= 0f) return;

        for (int box = 0; box < 4; box++) Grow(src.ModelBBoxAt + box * BBoxSize);
        for (int b = 0; b < src.BoneCount; b++) Grow(src.BoneBBoxAt + b * BBoxSize);

        // Only a value already in use. A zero or negative radius is a sentinel rather than a measurement,
        // and adding a millimetre to it would change what it means rather than widening it.
        Bump(src.Mh);          // Radius
        Bump(src.Mh + 28);     // ModelClipOutDistance
        Bump(src.Mh + 32);     // ShadowClipOutDistance

        void Grow(int at)
        {
            if (at < 0 || at + BBoxSize > o.Length) return;

            // An all-zero box is unused — the water and vertical-fog boxes on a character model are — and
            // turning one into a tiny box around the origin is inventing a volume, not widening one.
            bool any = false;
            for (int c = 0; c < 8 && !any; c++) any = BitConverter.ToSingle(o, at + c * 4) != 0f;
            if (!any) return;

            for (int c = 0; c < 3; c++)
            {
                int lo = at + c * 4, hi = at + 16 + c * 4;
                BitConverter.GetBytes(BitConverter.ToSingle(o, lo) - by).CopyTo(o, lo);
                BitConverter.GetBytes(BitConverter.ToSingle(o, hi) + by).CopyTo(o, hi);
            }
        }

        void Bump(int at)
        {
            if (at < 0 || at + 4 > o.Length) return;
            float v = BitConverter.ToSingle(o, at);
            if (v > 0f) BitConverter.GetBytes(v + by).CopyTo(o, at);
        }
    }

    // ── wind: the garment's materials ───────────────────────────────────────

    /// <summary>character.shpk's <c>g_VertexMovementScale</c>: how far the wind moves a vertex, times its wind.</summary>
    public const uint VertexMovementScaleId = 0x641E0F22;

    /// <summary>character.shpk's <c>g_VertexMovementMaxLength</c>: the furthest the wind may move a vertex.</summary>
    public const uint VertexMovementMaxLengthId = 0xD26FF0AE;

    public const float WindMovementScale = 100f, WindMovementMaxLength = 1f;

    /// <summary>
    /// The shaders that move a vertex by its wind and whose material parameters include both movement constants
    /// (read from the game's own shader packages, each with a default of 1). Only on these is a missing constant
    /// added. <c>characterlegacy.shpk</c> declares the constants too but has no wind at all: its materials are
    /// upgraded instead (<see cref="CharacterShaderUpgrade"/>).
    /// </summary>
    private static readonly HashSet<string> WindShaders = new(StringComparer.OrdinalIgnoreCase)
    {
        CharacterShaderUpgrade.Character,
    };

    /// <param name="Changed">Material files rewritten.</param>
    /// <param name="Missing">Material files that do not carry the movement constants and could not be given them,
    /// left unchanged.</param>
    /// <param name="NotInMod">Materials the model uses that this mod does not ship, which only the game has.</param>
    /// <param name="Upgraded">Of <paramref name="Changed"/>, files moved from the legacy character shader to
    /// Dawntrail's, which is the only one with wind.</param>
    /// <param name="Legacy">Files still on the legacy character shader, which could not be upgraded: they will not
    /// sway.</param>
    public sealed record MaterialOutcome(int Changed, int Missing, int NotInMod, int Upgraded = 0, int Legacy = 0);

    /// <summary>
    /// Set the vertex movement constants on every material the painted wind is drawn with: the wind channel alone
    /// moves nothing where a material holds the movement at 0, which is how many mods ship their gear materials.
    /// <para/>
    /// Found by NAME among the mod's own redirects — every variant and option that ships it — because the model
    /// only names <c>/mt_….mtrl</c> and the variant folder is the IMC's to choose. Each file is backed up and
    /// recorded like the models, so Undo saved changes puts it back too.
    /// <para/>
    /// A material on the legacy character shader is first upgraded to Dawntrail's (<see cref="CharacterShaderUpgrade"/>):
    /// the legacy shader has no wind, so painted wind on Iris — like most pre-Dawntrail mods — moved nothing whatever
    /// its constants said. A constant the material does not declare is then ADDED on <see cref="WindShaders"/>. Left
    /// out, it falls back to the shader's default of 1, a hundredth of <see cref="WindMovementScale"/>, and the 5% the
    /// brush paints by default sways too little to see.
    /// </summary>
    /// <param name="materialNames">The cloth materials the brushed model uses, as the model names them.</param>
    public static MaterialOutcome ApplyWindMaterials(string modRoot, IEnumerable<string> materialNames,
                                                     IReadOnlyList<PenumbraModMeta.Redirect> redirects)
    {
        lock (WriteLock) return ApplyWindMaterialsLocked(modRoot, materialNames, redirects);
    }

    private static MaterialOutcome ApplyWindMaterialsLocked(string modRoot, IEnumerable<string> materialNames,
                                                            IReadOnlyList<PenumbraModMeta.Redirect> redirects)
    {
        int changed = 0, missing = 0, notInMod = 0, upgraded = 0, legacy = 0;
        MeshVolumeRecord? record = null;

        foreach (var name in materialNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var file = "/" + name.TrimStart('/');
            var matching = redirects
                .Where(r => r.GamePath.EndsWith(file, StringComparison.OrdinalIgnoreCase)
                         && r.File.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase))
                .Select(r => Rel(r.File))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (matching.Count == 0) { notInMod++; continue; }
            // Classified BEFORE the loop's first write: a redirect is the author's to write, and one outside the mod is
            // skipped (ModPath) — never a throw part-way, which would leave edits written but not recorded.
            var rels = new List<(string Rel, string Path, string Backup)>();
            foreach (var r in matching)
                if (ModPath.TryResolve(modRoot, r, out var full) && ModPath.TryBackup(modRoot, BackupSubdir, r, out var bak))
                    rels.Add((r, full, bak));

            foreach (var (rel, path, backupPath) in rels)
            {
                if (!File.Exists(path)) continue;
                var before = File.ReadAllBytes(path);
                var start = before;
                bool isLegacy = string.Equals(CharacterShaderUpgrade.ShaderOf(before), CharacterShaderUpgrade.Legacy,
                                              StringComparison.OrdinalIgnoreCase);
                // The old diffuse/specular layout is left alone entirely: upgraded without a mask derived from its _s,
                // the grey specular map read as a Dawntrail mask and drew the garment dark. The gear shader upgrade
                // moves it properly; after that it is character.shpk here and takes its constants.
                if (isLegacy && ShaderUpgradePlan.FormOf(before) == LegacyForm.Diffuse) { legacy++; continue; }
                if (isLegacy && CharacterShaderUpgrade.Upgrade(before) is { } up) start = up;
                bool upgradedHere = !ReferenceEquals(start, before);
                if (isLegacy && !upgradedHere) legacy++;

                bool canAdd = WindShaders.Contains(CharacterShaderUpgrade.ShaderOf(start) ?? "");
                (byte[], bool) Set(byte[] mtrl, uint id, float value) => canAdd
                    ? TextureLoader.EnsureConstantValues(mtrl, id, value)
                    : TextureLoader.PatchConstantValues(mtrl, id, value);
                var (withScale, hasScale) = Set(start, VertexMovementScaleId, WindMovementScale);
                var (after, hasMax) = Set(withScale, VertexMovementMaxLengthId, WindMovementMaxLength);
                if (!hasScale || !hasMax) missing++;
                if (after.AsSpan().SequenceEqual(before)) continue;
                if (upgradedHere) upgraded++;

                // Before the first write: an unreadable record is refused here, as in Apply.
                record ??= ReadRecord(modRoot)
                           ?? (HasRecordFile(modRoot) ? throw new IOException(RecordUnreadableText()) : new MeshVolumeRecord());
                Backup(path, backupPath);
                PenumbraModMeta.AtomicWrite(path, after);
                ModelBackupOrder.NoteChanged(modRoot, BackupSubdir, rel);   // after differs from before (checked above)
                if (!record.Files.Contains(rel, StringComparer.OrdinalIgnoreCase)) record.Files.Add(rel);
                record.Versions[rel] = MeshVolumeSolve.Version;
                changed++;
            }
        }

        if (record != null) WriteRecord(modRoot, record);
        return new MaterialOutcome(changed, missing, notInMod, upgraded, legacy);
    }

    // ── #65: diffuse materials a 1290–1424 wind save darkened ───────────────

    /// <summary>
    /// What a 1290–1424 wind save made of <paramref name="backup"/>, the author's legacy diffuse/specular file, with the
    /// movement constants at <paramref name="scale"/> and <paramref name="max"/>: recipe A (a save on the pristine file:
    /// upgrade, then the constants) and recipe B (a 1289 save put the constants on the legacy file first, then a 1290
    /// save upgraded it and patched them). Null for a recipe that can't be applied.
    /// </summary>
    private static IEnumerable<byte[]> WindRecipes(byte[] backup, float scale, float max)
    {
        byte[] Constants(byte[] m)
            => TextureLoader.EnsureConstantValues(TextureLoader.EnsureConstantValues(m, VertexMovementScaleId, scale).data,
                                                  VertexMovementMaxLengthId, max).data;
        if (CharacterShaderUpgrade.Upgrade(backup) is { } a) yield return Constants(a);
        if (CharacterShaderUpgrade.Upgrade(Constants(backup)) is { } b) yield return Constants(b);
    }

    /// <summary>
    /// Whether <paramref name="current"/> is exactly what an older wind save made of the backed-up diffuse/specular
    /// original (either recipe), the movement constants' values aside: such a file was moved to character.shpk without
    /// its diffuse and draws dark (#65). Anything else — edited since, re-authored — is not, so a repair is lossless.
    /// </summary>
    internal static bool IsWindDamagedDiffuse(byte[] current, byte[] backup) => WindRecipeMismatch(current, backup) == null;

    /// <summary>Why <paramref name="current"/> is not a wind-darkened copy of <paramref name="backup"/> (null when it is).</summary>
    internal static string? WindRecipeMismatch(byte[] current, byte[] backup)
    {
        if (!string.Equals(CharacterShaderUpgrade.ShaderOf(backup), CharacterShaderUpgrade.Legacy, StringComparison.OrdinalIgnoreCase))
            return "the backup is not characterlegacy.shpk";
        if (ShaderUpgradePlan.FormOf(backup) != LegacyForm.Diffuse) return "the backup is not the diffuse/specular form";
        if (!string.Equals(CharacterShaderUpgrade.ShaderOf(current), CharacterShaderUpgrade.Character, StringComparison.OrdinalIgnoreCase))
            return "the file is not character.shpk";
        if (TextureLoader.ConstantValue(current, VertexMovementScaleId) is not { } scale
            || TextureLoader.ConstantValue(current, VertexMovementMaxLengthId) is not { } max)
            return "the file has no movement constants";
        int firstDiff = -1;
        foreach (var recipe in WindRecipes(backup, scale, max))
        {
            if (recipe.AsSpan().SequenceEqual(current)) return null;
            if (firstDiff < 0)
                firstDiff = recipe.Length != current.Length ? Math.Min(recipe.Length, current.Length)
                          : recipe.AsSpan().CommonPrefixLength(current);
        }
        return firstDiff < 0 ? "no recipe applies to the backup" : $"differs from the recipe at byte {firstDiff}";
    }

    /// <summary>
    /// Put back the author's diffuse/specular original of every listed material an older wind save darkened
    /// (<see cref="IsWindDamagedDiffuse"/>), so the gear shader upgrade can move it properly. Each is then no longer the
    /// brush's: its record entry goes, then (last) its backup; the wind must be saved again for sway. Left alone: a file
    /// not in the record, without a backup, not exactly the recipe, or one a later feature holds a backup of.
    /// </summary>
    /// <returns>The rels restored.</returns>
    public static IReadOnlyList<string> RepairWindDiffuse(string modRoot, IEnumerable<string> rels, Action<string>? warn = null)
    {
        lock (WriteLock)
        {
            var repaired = new List<string>();
            var record = ReadRecord(modRoot);
            if (record == null) return repaired;
            foreach (var rel in rels.Select(Rel).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!rel.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase)
                    || !record.Files.Contains(rel, StringComparer.OrdinalIgnoreCase))
                    continue;
                // Outside the mod is nothing of ours to repair (ModPath).
                if (!ModPath.TryBackup(modRoot, BackupSubdir, rel, out var backup) || !ModPath.TryResolve(modRoot, rel, out var path))
                    continue;
                try
                {
                    if (!File.Exists(backup) || !File.Exists(path)) continue;
                    var original = File.ReadAllBytes(backup);
                    bool damaged;
                    // A malformed file must not abort the repair of every other worn mod, on every run.
                    try { damaged = IsWindDamagedDiffuse(File.ReadAllBytes(path), original); }
                    catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException
                                                     or InvalidOperationException or OverflowException)
                    {
                        warn?.Invoke($"{rel} could not be judged ({ex.Message}); left as it is");
                        continue;
                    }
                    if (!damaged) continue;
                    if (ModelBackupOrder.LaterFeature(modRoot, BackupSubdir, rel) != null) continue;
                    PenumbraModMeta.AtomicWrite(path, original);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warn?.Invoke($"{rel} could not be restored ({ex.Message}); the next walk tries again");
                    continue;
                }
                record.Take(rel);
                repaired.Add(rel);
            }
            if (repaired.Count == 0) return repaired;

            // The record first, the backups last: a backup goes only once the record no longer names it. When the record
            // can't be written, every backup stays (a record entry whose file is legacy again only over-reports, and the
            // detector rejects it; a record naming a backup that is gone would be the worse state).
            var recordPath = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile);
            try
            {
                if (record.Files.Count == 0) File.Delete(recordPath);
                else WriteRecord(modRoot, record);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warn?.Invoke($"the wind brush's record could not be updated ({ex.Message}); its backups are kept");
                return repaired;
            }
            var backupDir = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, BackupSubdir);
            void Delete(Action delete)
            {
                try { delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warn?.Invoke($"a wind brush backup could not be deleted ({ex.Message}); it is no longer recorded");
                }
            }
            if (record.Files.Count == 0) Delete(() => { if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true); });
            else foreach (var rel in repaired)
                    if (ModPath.TryBackup(modRoot, BackupSubdir, rel, out var backup)) Delete(() => File.Delete(backup));
            if (repaired.Count > 0) ModelBackupOrder.ForgetUndone(modRoot, BackupSubdir);
            return repaired;
        }
    }

    // ── the record, the backup and the way back ─────────────────────────────

    public static int PatchedCount(string modRoot) => ReadRecord(modRoot)?.Files.Count ?? 0;

    /// <summary>A texture is among the files the record would put back: too much to read and write in one frame.</summary>
    internal static bool HasTextures(string modRoot)
        => ReadRecord(modRoot)?.Files.Any(f => f.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)) == true;

    public static bool IsPatched(string modRoot, string rel)
        => ReadRecord(modRoot)?.Files.Contains(Rel(rel), StringComparer.OrdinalIgnoreCase) == true;

    private static string RecordUnreadableText()
        => string.Format(ProteusLoc.Localize("MeshVolume.Apply.RecordUnreadable.Fmt",
            "Not saved: the brush's record in this mod (Proteus/{0}) could not be read. " +
            "Close any program using the mod's files."), RecordFile);

    /// <summary>Whether the brush's record file is there, readable or not.</summary>
    internal static bool HasRecordFile(string modRoot)
        => File.Exists(Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile));

    /// <summary>
    /// <see cref="IsPatched"/>, but a record that is there and cannot be read (held, garbled) counts as naming the file
    /// when the brush holds a backup of it: for whoever is about to replace the file, and must not guess (#182).
    /// </summary>
    internal static bool MayBePatched(string modRoot, string rel)
        => ReadRecord(modRoot) is { } record
            ? record.Files.Contains(Rel(rel), StringComparer.OrdinalIgnoreCase)
            : HasRecordFile(modRoot) && ModPath.TryBackup(modRoot, BackupSubdir, Rel(rel), out var backup) && File.Exists(backup);

    /// <summary>
    /// Put every brushed model back the way its author shipped it.
    /// <para/>
    /// Refuses while a LATER feature still holds a backup of the same file, and that guard is the whole
    /// reason this method is more than a copy. Toggles, hat compatibility and the brush each back the file
    /// up separately, so every feature's idea of "the original" is whatever the previous one left. Undoing
    /// out of order restores bytes from before a change that has already been undone — a Penumbra switch
    /// left pointing at an attribute the restore removed, which silently does nothing.
    /// </summary>
    public static Outcome Revert(string modRoot)
    {
        lock (WriteLock) return RevertLocked(modRoot);
    }

    private static Outcome RevertLocked(string modRoot)
    {
        var record = ReadRecord(modRoot);
        if (record == null || record.Files.Count == 0)
            return new Outcome(false, ProteusLoc.Localize("MeshVolume.Revert.Nothing",
                "The brush has not changed anything in this mod."), 0);

        // A file edited in turns with another feature is reported first, over every file: that undo can never succeed.
        if (ModelBackupOrder.FirstBlocker(modRoot, BackupSubdir, record.Files) is { } other)
            return new Outcome(false, other.InTurns
                ? ModelBackupOrder.InTurnsMessage(other)
                : string.Format(ProteusLoc.Localize("MeshVolume.Revert.Blocked.Fmt",
                    "Undo {0} first: it was applied to the same model after the brush was, so putting the "
                  + "brush back now would also undo it."), other.Name), 0);

        int restored = 0, kept = 0, stuck = 0, gone = 0;
        var reason = "";
        var rels = record.Files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Every target and backup classified before the first write: one outside the mod is skipped, never touched.
        var at = new Dictionary<string, (string File, string Backup)>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in rels)
            if (ModPath.TryResolve(modRoot, rel, out var file) && ModPath.TryBackup(modRoot, BackupSubdir, rel, out var bak))
                at[rel] = (file, bak);
        foreach (var rel in rels)
        {
            if (!at.TryGetValue(rel, out var where)) { reason = rel; continue; }
            var backup = where.Backup;
            try
            {
                // A mask updated since Shine was set is the author's: the old copy is moved out of the way, never put back
                // over it. Before the restores, as the backup folder goes after the last one.
                if (rel.EndsWith(".tex", StringComparison.OrdinalIgnoreCase) && File.Exists(where.File))
                {
                    PenumbraModMeta.ClearTempsOf(where.File);
                    if (JudgeShine(record, rel, where.File, backup).State == ShineState.Changed)
                    {
                        if (!SetAside(modRoot, rel, backup)) { stuck++; continue; }
                        record.Take(rel);
                        kept++;
                        continue;
                    }
                }
                // A hair port's own texture, deleted with the port: nothing is left to put back, here or later.
                if (rel.EndsWith(".tex", StringComparison.OrdinalIgnoreCase) && !File.Exists(where.File)
                    && rel.StartsWith(HairPortPlan.Folder + "/", StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(backup)) File.Delete(backup);
                    record.Take(rel);
                    gone++;
                    continue;
                }
                if (!File.Exists(backup)) { reason = rel; continue; }
                PenumbraModMeta.AtomicWrite(where.File, File.ReadAllBytes(backup));
                record.Take(rel);
                restored++;
            }
            catch { reason = rel; }
        }

        if (restored == 0 && kept == 0 && gone == 0 && stuck > 0)
            return new Outcome(false, ProteusLoc.Localize("MeshVolume.Revert.TextureStuck",
                "A hair texture has changed since Shine was set, and its old backup could not be moved aside. Nothing was changed."),
                0, TexturesStuck: stuck);
        if (restored == 0 && kept == 0 && gone == 0)
            return new Outcome(false, ProteusLoc.Localize("MeshVolume.Revert.NoBackups",
                "None of the original files could be found to restore."), 0);

        // The record goes only when it has nothing left to describe, and the backups go LAST — a throw
        // between the two would otherwise leave a record naming backups that no longer exist.
        var recordPath = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile);
        try
        {
            if (record.Files.Count == 0) File.Delete(recordPath);
            else WriteRecord(modRoot, record);
        }
        catch { /* the models are already back; a stale record only over-reports */ }

        if (record.Files.Count == 0)
            foreach (var dir in new[] { Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, BackupSubdir) })
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* harmless */ }
        ModelBackupOrder.ForgetUndone(modRoot, BackupSubdir);

        _ = reason;
        return new Outcome(true, "", restored, TexturesKept: kept, TexturesStuck: stuck);
    }

    /// <summary>Copy the author's file aside, ONCE — a second pass must not overwrite the pristine copy.</summary>
    /// <param name="file">The file, resolved inside the mod (<see cref="ModPath"/>).</param>
    /// <param name="backup">Its backup, resolved inside <see cref="BackupSubdir"/>.</param>
    private static void Backup(string file, string backup)
    {
        if (File.Exists(backup)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.Copy(file, backup);
    }

    internal static MeshVolumeRecord? ReadRecord(string modRoot)
    {
        var at = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile);
        try
        {
            if (!File.Exists(at)) return null;
            var record = JsonSerializer.Deserialize<MeshVolumeRecord>(File.ReadAllText(at));
            if (record == null) return null;

            // Canonicalised on the way in, the one choke point — a record written with native separators
            // still names the same file, and every comparison here is a plain string compare. The record ships inside
            // the mod, so its author controls it: a path outside the mod is dropped (ModPath), counted once.
            int dropped = 0;
            bool Inside(string rel)
            {
                if (ModPath.TryResolve(modRoot, rel, out _)) return true;
                dropped++;
                return false;
            }
            record.Files = record.Files.Select(Rel).Where(Inside).ToList();
            record.Versions = record.Versions.Where(kv => Inside(Rel(kv.Key)))
                                             .ToDictionary(kv => Rel(kv.Key), kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            record.Worst = record.Worst.Where(kv => Inside(Rel(kv.Key)))
                                       .ToDictionary(kv => Rel(kv.Key), kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            record.Shine = CleanShine(record, Inside);
            ModPath.NoteDropped("brush", modRoot, dropped);
            return record;
        }
        catch { return null; }
    }

    /// <summary>The record's Shine entries that can be ours: a texture inside the mod that the record also names as a
    /// changed file, with a hash, its percentage in range. Null when none are left.</summary>
    private static Dictionary<string, ShineEntry>? CleanShine(MeshVolumeRecord record, Func<string, bool> inside)
    {
        if (record.Shine == null) return null;
        static int? Clamped(int? percent) => percent is { } p ? Math.Clamp(p, 0, 100) : null;
        var clean = new Dictionary<string, ShineEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, entry) in record.Shine)
        {
            var rel = Rel(key);
            if (!inside(rel) || entry?.Hash is not { Length: > 0 } || !rel.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)
                || !record.Files.Contains(rel, StringComparer.OrdinalIgnoreCase))
                continue;
            var previous = entry.Previous is { Hash.Length: > 0 } p ? new ShineEntry(Clamped(p.Percent), p.Hash) : null;
            clean[rel] = new ShineEntry(Clamped(entry.Percent), entry.Hash, previous);
        }
        return clean.Count > 0 ? clean : null;
    }

    private static void WriteRecord(string modRoot, MeshVolumeRecord record)
    {
        var at = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile);
        Directory.CreateDirectory(Path.GetDirectoryName(at)!);
        PenumbraModMeta.AtomicWrite(at, JsonSerializer.Serialize(record, new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        }));
    }

    /// <summary>The one spelling of a mod-relative path this class compares, records and looks up by.</summary>
    internal static string Rel(string rel) => rel.Replace('\\', '/').TrimStart('/');
}
