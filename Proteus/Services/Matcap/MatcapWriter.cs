using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Proteus.Services.Matcap;

/// <summary>
/// Writes matcaps into a user's mod — a Sensitive writer (a malformed model or material crashes the game, and edits
/// travel with exports). What it adds:
/// <list type="bullet">
/// <item>the split model(s), each backed up first (<see cref="BackupSubdir"/>, first edit only);</item>
/// <item>the material, a white mask and — for an own image — the baked texture, under <see cref="FilesFolder"/>;</item>
/// <item>their redirects, in the mod's DEFAULT DATA, under names no author or game file uses, so no group is ever
/// added or reordered;</item>
/// <item>for a matcap on one colour row (<see cref="RowPlan"/>): the cut copies of the part's own material
/// (<c>…_mcut&lt;token&gt;&lt;N&gt;</c>) and their cut normals, each cut redirected the way the author's material resolves
/// in that variant folder — INSIDE every author option or Combining container that redirects it, in default data for a
/// folder the game serves, in the worn folder's containers otherwise (<see cref="MatcapRowCut"/>). Adds never replace a
/// key. Undo removes every redirect to those files by file, wherever it is (a renamed option, Gear variants' copies),
/// and sweeps unclaimed cut redirects (redirects only, never files);</item>
/// <item>the record, <c>Proteus/matcaps.json</c> (version 2 once a row matcap is recorded).</item>
/// </list>
/// A library is only ever referenced by its shared texture path; nothing of a library is written here.
/// <para/>
/// Writes run under <see cref="ModManifestLock.Gate"/> then <see cref="MeshVolumeService.WriteLock"/>, as every model
/// writer's do. Any failure rolls back what this call added. Undo works on the model's apply group (every file sharing a
/// material with it), reconciling first: a material no recorded model still names is forgotten with its own files.
/// </summary>
internal static class MatcapWriter
{
    public const string RecordFile = "matcaps.json";
    public const string BackupSubdir = "matcap-backup";
    public const string SupersededSubdir = "matcap-backup-superseded";
    public const string FilesFolder = "Proteus Matcaps";

    /// <summary>Test seam: called after each step of <see cref="Apply"/> ("pending", "files", "redirects", "model").</summary>
    [ThreadStatic] internal static Action<string>? AfterStep;

    // ── where things go ─────────────────────────────────────────────────────

    public static string TextureFolder(string token) => $"chara/common/texture/proteus/matcap/{token}";
    public static string MaskGamePath(string token) => $"{TextureFolder(token)}/mask.tex";
    public static string FlatNormalGamePath(string token) => $"{TextureFolder(token)}/flatnormal.tex";
    public static string MaskFile(string token) => $"{FilesFolder}/mask_{token}.tex";
    public static string FlatNormalFile(string token) => $"{FilesFolder}/flatnormal_{token}.tex";

    /// <summary>Added to an Apply's message when a written model is one of Proteus's hair ports.</summary>
    public static string PortKeptText => ProteusLoc.Localize("Parts.Matcap.PortKept",
        "That model is one of Proteus's hair ports. While it has a matcap, Proteus keeps it as it is, and doesn't by itself remake the ports of other races that share its material, until you undo the matcap. Porting one of those races by hand in the Studio still remakes it.");

    /// <summary>An Apply of <paramref name="req"/> writes one of Proteus's hair ports (<see cref="PortKeptText"/> then applies).</summary>
    public static bool WritesHairPort(string modRoot, ApplyRequest? req) =>
        req != null && req.Models.Any(m => MatcapPlan.Regenerated(modRoot, m.Rel) == MatcapPlan.HairPortKind);

    /// <summary>The file stem of a material name: <c>/mt_x_mcapabc1.mtrl</c> → <c>mt_x_mcapabc1</c>.</summary>
    public static string StemOf(string materialName)
    {
        var n = materialName.Replace('\\', '/');
        n = n[(n.LastIndexOf('/') + 1)..];
        return n.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase) ? n[..^5] : n;
    }

    public static string MaterialFile(string materialName) => $"{FilesFolder}/{StemOf(materialName)}.mtrl";
    public static string ImageTexFile(string materialName) => $"{FilesFolder}/{StemOf(materialName)}.tex";
    public static string ImageTexGamePath(string token, string materialName) => $"{TextureFolder(token)}/{StemOf(materialName).ToLowerInvariant()}.tex";

    // ── requests and outcomes ───────────────────────────────────────────────

    /// <summary>One model file the apply rewrites: the bytes planned against, and the bytes after every split.</summary>
    public sealed record ModelEdit(string Rel, string GamePath, byte[] SourceBytes, byte[] NewBytes, bool Lod0Cut);

    /// <summary>
    /// One new matcap material: its bytes and game paths, the normal and alpha threshold it took from its source
    /// material, where its matcap comes from (and the baked texture for an image), and the meshes that draw it.
    /// </summary>
    public sealed record MaterialPlan(string Name, byte[] Bytes, IReadOnlyList<string> GamePaths, string Normal,
                                      float? AlphaThreshold, MatcapRecord.SourceRef Source, string? ImageTexTemp,
                                      IReadOnlyList<(string Rel, int Source, int Drawn)> Meshes)
    {
        /// <summary>A row matcap's cut, or null for a whole-part matcap.</summary>
        public RowPlan? Row { get; init; }
    }

    /// <summary>
    /// A row matcap's cut, prepared: the row, the cut copy name the row triangles were moved onto, the planned cut files
    /// and normals (<see cref="MatcapRowCut.Plan"/>), the meshes that now draw the cut, and whether their vertex alpha
    /// was raised to 1.
    /// </summary>
    public sealed record RowPlan(int Row, SubRowPick Sub, string CutName, MatcapRowCut.Plan Cut,
                                 IReadOnlyList<(string Rel, int Source, int Drawn)> CutMeshes, bool CutAlphaSet);

    /// <summary>
    /// Everything an apply needs, prepared on a worker (<see cref="MatcapStudio"/>): one material per source material
    /// among the ticked parts, and every model file after all of their splits.
    /// </summary>
    public sealed record ApplyRequest(string Token, IReadOnlyList<MaterialPlan> Materials, IReadOnlyList<ModelEdit> Models,
                                      string MaskTemp, string? FlatNormalTemp)
    {
        /// <summary>The first material's name (most applies have one).</summary>
        public string MaterialName => Materials[0].Name;
        public string Normal => Materials[0].Normal;
        public float? AlphaThreshold => Materials[0].AlphaThreshold;
    }

    /// <summary>What a call did. <see cref="Code"/> is empty on success, else a stable refusal code.</summary>
    public sealed record Outcome(string Code, string Message, IReadOnlyList<string> Files)
    {
        public bool Ok => Code.Length == 0;
        public static Outcome Done(string message, IReadOnlyList<string> files) => new("", message, files);
        public static Outcome Refuse(string code, string message) => new(code, message, []);
    }

    /// <summary>The refusal for an unreadable <c>Proteus/matcaps.json</c> (also the gear shader upgrade's, which then holds).</summary>
    internal static string RecordUnreadableMessage => ProteusLoc.Localize("Matcap.Refused.RecordUnreadable",
        "Proteus's record of this mod's matcaps (Proteus/matcaps.json) could not be read, so nothing was changed.");

    public const string CodeLegacy = "legacy-mod", CodeEdited = "edited", CodeLaterFeature = "later-feature",
                        CodeNothing = "nothing-to-undo", CodeCrossKind = "cross-kind-change", CodeUnreadable = "record-unreadable",
                        CodeFailed = "failed", CodeManaged = "imported-piece";


    // ── apply ───────────────────────────────────────────────────────────────

    public static Outcome Apply(string modRoot, ApplyRequest req)
    {
        lock (ModManifestLock.Gate)
        lock (MeshVolumeService.WriteLock)
        {
            if (string.Equals(Path.GetFileName(modRoot.TrimEnd('\\', '/')), SidecarDiscoveryService.ManagedModDir, StringComparison.OrdinalIgnoreCase))
                return Outcome.Refuse(CodeManaged, ProteusLoc.Localize("Matcap.Refused.ImportedPiece",
                    "This piece belongs to an imported pack, which Proteus rebuilds itself. Put the matcap on the pack's own mod instead."));
            if (PenumbraModMeta.IsLegacyFolder(modRoot))
                return Outcome.Refuse(CodeLegacy, ProteusLoc.Localize("Matcap.Refused.Legacy",
                    "This mod is still in Penumbra's old folder layout. Open it in Penumbra once so it is updated, then try again."));
            var record = MatcapRecord.Read(modRoot);
            if (record.Unreadable)
                return Outcome.Refuse(CodeUnreadable, RecordUnreadableMessage);

            // Every place this call will write, checked before anything is: a model, a material or a file name from a mod's
            // own data that would land outside the mod (ModPath) refuses the whole apply with nothing written.
            var effectiveToken = string.IsNullOrEmpty(record.Token) ? req.Token : record.Token;
            if (Outside(modRoot, req, effectiveToken) is { } outside)
                return Outcome.Refuse(CodeFailed, string.Format(ProteusLoc.Localize("Matcap.Refused.Failed.Fmt",
                    "The matcap could not be written ({0}). Nothing was changed."), new UnsafeModPathException(outside).Message));

            foreach (var m in req.Models)
            {
                var full = Full(modRoot, m.Rel);
                var now = File.Exists(full) ? File.ReadAllBytes(full) : [];
                if (!now.AsSpan().SequenceEqual(m.SourceBytes))
                    return Outcome.Refuse(CodeEdited, string.Format(ProteusLoc.Localize("Matcap.Refused.Changed.Fmt",
                        "{0} changed while the matcap was being prepared, so nothing was written. Try again."), m.Rel));
            }
            // A row cut's mod-file sources must still be what it was cut from (the gear shader upgrade may have undone
            // one since Prepare): size and write time first, a hash only when either differs or the time wasn't captured.
            foreach (var src in req.Materials.Where(p => p.Row != null)
                                    .SelectMany(p => p.Row!.Cut.Files)
                                    .SelectMany(f => new[] { f.Source, f.Normal, f.Index }))
                if (src is { Game: false, File: { Length: > 0 } sf } && !SourceUnchanged(modRoot, src))
                    return Outcome.Refuse(CodeEdited, string.Format(ProteusLoc.Localize("Matcap.Refused.Changed.Fmt",
                        "{0} changed while the matcap was being prepared, so nothing was written. Try again."), sf));

            if (string.IsNullOrEmpty(record.Token)) record.Token = req.Token;
            var created = new List<string>();          // files this call created
            var backups = new List<string>();          // backups this call took
            var addedKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var written = new List<ModelEdit>();
            var entries = req.Materials.Select(p => new MatcapRecord.MaterialEntry
            {
                Name = p.Name, File = MaterialFile(p.Name), GamePaths = [.. p.GamePaths],
                Normal = p.Normal, AlphaThreshold = p.AlphaThreshold, Pending = true, Source = p.Source,
                Meshes = p.Meshes.Select(x => new MatcapRecord.MeshRef { Model = x.Rel, Mesh = x.Drawn, From = x.Source }).ToList(),
                Row = p.Row is { } row ? RowEntry(row) : null,
            }).ToList();
            // A row matcap's cut files and normals with their redirects, by container (default data's join addedKeys).
            var rowEdits = new Dictionary<PenumbraModMeta.ContainerRef, Dictionary<string, string>>();
            void RowAdd(PenumbraModMeta.ContainerRef c, string gamePath, string file)
            {
                if (c.IsDefault) { addedKeys[gamePath] = file; return; }
                foreach (var (k, v) in rowEdits) if (k.SameAs(c)) { v[gamePath] = file; return; }
                rowEdits[c] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [gamePath] = file };
            }
            // A backup is the original only while the file still carries one of our matcaps (as written, or edited on
            // top by a later feature such as the brush, which keeps its own backup in the order). A backup over a file
            // that names none of them — left by a failed retire or a deleted record, the author's update since — is
            // stale: retired, and a fresh one taken, so an Undo never brings back an older model. A refit must also still
            // be as we wrote it: a remake writes it again from its source, which can carry one of our matcaps too.
            var staleBackups = new List<string>();
            foreach (var m in req.Models)
            {
                var backup = BackupPath(modRoot, BackupSubdir, m.Rel);
                if (!File.Exists(backup)) continue;
                var names = TryNames(m.SourceBytes);
                if (record.Model(m.Rel) is { } known && names != null && record.Materials.Any(x => names.Contains(x.Name))
                    && !RemadeRegenerated(modRoot, m.Rel, record, known, m.SourceBytes)) continue;
                staleBackups.Add(m.Rel);
            }

            // Everything this call will place, recorded before anything is placed: a crash at any later step leaves
            // a record Undo can act on (the model's new hash is known; shared files are named).
            var addedShas = new List<(string Rel, string Sha)>();
            bool maskSet = false, flatSet = false;
            byte[]? maskBytes = null, flatBytes = null;
            try
            {
                foreach (var rel in staleBackups)
                    if (!Retire(modRoot, rel)) throw new IOException($"could not retire the old backup of {rel}");

                // Backups, the first time a model is edited only: the original is the original.
                foreach (var m in req.Models)
                {
                    var backup = BackupPath(modRoot, BackupSubdir, m.Rel);
                    if (File.Exists(backup)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(Full(modRoot, m.Rel), backup);
                    backups.Add(backup);
                }

                record.Materials.AddRange(entries);
                for (int i = 0; i < req.Materials.Count; i++)
                {
                    entries[i].Sha8 = HairPortPlan.Sha8(req.Materials[i].Bytes);
                    if (entries[i].Source.Tex is { } tex && req.Materials[i].ImageTexTemp is { } tt)
                        tex.Sha8 = HairPortPlan.Sha8(File.ReadAllBytes(tt));
                }
                foreach (var m in req.Models)
                {
                    if (record.Model(m.Rel) == null)
                        record.Models.Add(new MatcapRecord.ModelEntry { File = m.Rel, GamePath = m.GamePath });
                    var me = record.Model(m.Rel)!;
                    var sha = HairPortPlan.Sha8(m.NewBytes);
                    if (!me.WrittenSha8s.Contains(sha)) { me.WrittenSha8s.Add(sha); addedShas.Add((m.Rel, sha)); }
                }
                if (record.Shared.Mask == null || !File.Exists(Full(modRoot, record.Shared.Mask.File)))
                {
                    maskBytes = File.ReadAllBytes(req.MaskTemp);
                    record.Shared.Mask = new MatcapRecord.FileRef { File = MaskFile(record.Token), GamePath = MaskGamePath(record.Token), Sha8 = HairPortPlan.Sha8(maskBytes) };
                    maskSet = true;
                }
                if (req.FlatNormalTemp != null && (record.Shared.FlatNormal == null || !File.Exists(Full(modRoot, record.Shared.FlatNormal.File))))
                {
                    flatBytes = File.ReadAllBytes(req.FlatNormalTemp);
                    record.Shared.FlatNormal = new MatcapRecord.FileRef { File = FlatNormalFile(record.Token), GamePath = FlatNormalGamePath(record.Token), Sha8 = HairPortPlan.Sha8(flatBytes) };
                    flatSet = true;
                }
                MatcapRecord.Write(modRoot, record);
                AfterStep?.Invoke("pending");

                // Files: each material and its baked texture, and the shared mask and flat normal on first need.
                for (int i = 0; i < req.Materials.Count; i++)
                {
                    var plan = req.Materials[i];
                    var entry = entries[i];
                    Place(modRoot, entry.File, plan.Bytes, created);
                    foreach (var p in plan.GamePaths) addedKeys[p] = entry.File;
                    if (entry.Source.Tex is { } tex && plan.ImageTexTemp != null)
                    {
                        Place(modRoot, tex.File, File.ReadAllBytes(plan.ImageTexTemp), created);
                        addedKeys[tex.GamePath] = tex.File;
                    }
                    // A row matcap: each cut copy at every redirect it mirrors, and the cut normals in default data.
                    if (plan.Row is { } row && entry.Row is { } rowEntry)
                    {
                        for (int k = 0; k < row.Cut.Files.Count; k++)
                        {
                            var cf = row.Cut.Files[k];
                            var file = rowEntry.Files[k].File;
                            Place(modRoot, file, cf.Bytes, created);
                            foreach (var (c, gp) in cf.Redirects) RowAdd(c, gp, file);
                        }
                        for (int k = 0; k < row.Cut.Bakes.Count; k++)
                        {
                            var n = rowEntry.Normals[k];
                            Place(modRoot, n.File, File.ReadAllBytes(row.Cut.Bakes[k].Temp), created);
                            RowAdd(new PenumbraModMeta.ContainerRef(""), n.GamePath, n.File);
                        }
                    }
                }
                if (maskSet)
                {
                    Place(modRoot, record.Shared.Mask!.File, maskBytes!, created);
                    addedKeys[record.Shared.Mask.GamePath] = record.Shared.Mask.File;
                }
                if (flatSet)
                {
                    Place(modRoot, record.Shared.FlatNormal!.File, flatBytes!, created);
                    addedKeys[record.Shared.FlatNormal.GamePath] = record.Shared.FlatNormal.File;
                }
                AfterStep?.Invoke("files");

                PenumbraModMeta.EditContainers(modRoot, [new PenumbraModMeta.ContainerEdit(
                    new PenumbraModMeta.ContainerRef(""), addedKeys, new Dictionary<string, string>()),
                    .. rowEdits.Select(kv => new PenumbraModMeta.ContainerEdit(kv.Key, kv.Value, new Dictionary<string, string>()))]);
                AfterStep?.Invoke("redirects");

                foreach (var m in req.Models)
                {
                    PenumbraModMeta.AtomicWrite(Full(modRoot, m.Rel), m.NewBytes);
                    written.Add(m);
                    record.Model(m.Rel)!.Lod0Cut |= m.Lod0Cut;
                }
                AfterStep?.Invoke("model");

                foreach (var e in entries) e.Pending = false;
                MatcapRecord.Write(modRoot, record);
                var applied = string.Format(ProteusLoc.Localize("Parts.Matcap.Applied.Fmt", "Matcap applied: {0} on {1} model file(s)."),
                    string.Join(", ", req.Materials.Select(p => StemOf(p.Name))), req.Models.Count);
                // A hair port with a matcap is kept as it is (HairPortWriter.EditedBy): say so, since nothing else would
                // until the hairstyle it was made from changes.
                if (WritesHairPort(modRoot, req)) applied += " " + PortKeptText;
                // Stamped only here, once nothing can roll the models back (ModelBackupOrder).
                foreach (var m in written) ModelBackupOrder.NoteEdit(modRoot, BackupSubdir, m.Rel, m.SourceBytes, m.NewBytes);
                return Outcome.Done(applied, [.. req.Models.Select(m => m.Rel), .. created]);
            }
            catch (Exception ex)
            {
                // Roll back exactly what this call added.
                foreach (var m in written)
                    try { PenumbraModMeta.AtomicWrite(Full(modRoot, m.Rel), m.SourceBytes); } catch { }
                try
                {
                    if (addedKeys.Count > 0 || rowEdits.Count > 0)
                        PenumbraModMeta.EditContainers(modRoot, [new PenumbraModMeta.ContainerEdit(
                            new PenumbraModMeta.ContainerRef(""), new Dictionary<string, string>(), addedKeys),
                            .. rowEdits.Select(kv => new PenumbraModMeta.ContainerEdit(kv.Key, new Dictionary<string, string>(), kv.Value))]);
                }
                catch { }
                foreach (var f in created) TryDelete(Full(modRoot, f));
                foreach (var b in backups) TryDelete(b);
                try
                {
                    var fresh = MatcapRecord.Read(modRoot);
                    if (!fresh.Unreadable)
                    {
                        fresh.Materials.RemoveAll(x => req.Materials.Any(p => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase)));
                        foreach (var (rel, sha) in addedShas) fresh.Model(rel)?.WrittenSha8s.Remove(sha);
                        fresh.Models.RemoveAll(x => !fresh.MaterialsOf(x.File).Any() && req.Models.Any(r => PenumbraModMeta.SameFile(r.Rel, x.File)) && x.WrittenSha8s.Count == 0);
                        if (maskSet) fresh.Shared.Mask = null;
                        if (flatSet) fresh.Shared.FlatNormal = null;
                        MatcapRecord.Write(modRoot, fresh);
                    }
                }
                catch { }
                return Outcome.Refuse(CodeFailed, string.Format(ProteusLoc.Localize("Matcap.Refused.Failed.Fmt",
                    "The matcap could not be written ({0}). Nothing was changed."), ex.Message));
            }
        }
    }

    /// <summary>A row source still as it was cut: same size and write time, or (either differs, or no time was captured)
    /// the same hash. A missing or unreadable file has changed.</summary>
    internal static bool SourceUnchanged(string modRoot, MatcapRecord.RowSource s)
    {
        try
        {
            if (s.File == null || !ModPath.TryResolve(modRoot, s.File, out var full)) return false;
            var fi = new FileInfo(full);
            if (!fi.Exists) return false;
            if (s.MtimeUtc != 0 && fi.Length == s.Size && fi.LastWriteTimeUtc.Ticks == s.MtimeUtc) return true;
            return HairPortPlan.Sha8(File.ReadAllBytes(full)) == s.Sha8;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// The record of a prepared row matcap: its cut files (<c>Proteus Matcaps/&lt;cut stem&gt;[_k].mtrl</c>) with every
    /// redirect and source, its cut normals (named as their game paths, under our folder) and the per-folder fingerprint.
    /// </summary>
    private static MatcapRecord.RowRef RowEntry(RowPlan row)
    {
        var stem = StemOf(row.CutName);
        var entry = new MatcapRecord.RowRef
        {
            Row = row.Row,
            Sub = row.Sub switch { SubRowPick.A => MatcapRecord.RowRef.SubA, SubRowPick.B => MatcapRecord.RowRef.SubB, _ => MatcapRecord.RowRef.SubBoth },
            Cut = row.CutName, CutAlphaSet = row.CutAlphaSet,
            CutMeshes = row.CutMeshes.Select(x => new MatcapRecord.MeshRef { Model = x.Rel, Mesh = x.Drawn, From = x.Source }).ToList(),
            Fingerprint = new MatcapRecord.RowFingerprint { Folders = [.. row.Cut.Folders], SwapsSha8 = row.Cut.SwapsSha8 },
        };
        for (int k = 0; k < row.Cut.Files.Count; k++)
        {
            var cf = row.Cut.Files[k];
            entry.Files.Add(new MatcapRecord.RowFileRef
            {
                File = k == 0 ? $"{FilesFolder}/{stem}.mtrl" : $"{FilesFolder}/{stem}_{k + 1}.mtrl",
                Sha8 = cf.Sha8, ThresholdZero = cf.ThresholdZero, Source = cf.Source, Normal = cf.Normal, Index = cf.Index,
                Redirects = cf.Redirects.Select(r => new MatcapRecord.RowRedirect
                {
                    Group = r.Container.Group, Option = r.Container.Option, Index = r.Container.Index, GamePath = r.GamePath,
                }).ToList(),
            });
        }
        foreach (var b in row.Cut.Bakes)
            entry.Normals.Add(new MatcapRecord.FileRef
            {
                File = $"{FilesFolder}/{Path.GetFileName(b.GamePath)}", GamePath = b.GamePath,
                Sha8 = File.Exists(b.Temp) ? HairPortPlan.Sha8(File.ReadAllBytes(b.Temp)) : "",
            });
        return entry;
    }

    // ── change ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Point an existing matcap at another matcap of the SAME kind, without splitting again: an image's texture is
    /// re-baked in place; a library's material is repointed when the slot path differs (an option alone changes nothing
    /// here — the collection setting does that). Refused across kinds, and when our file was edited by hand.
    /// </summary>
    public static Outcome Change(string modRoot, string materialName, MatcapRecord.SourceRef source,
                                 byte[]? newMaterialBytes, string? imageTexTemp)
    {
        lock (ModManifestLock.Gate)
        lock (MeshVolumeService.WriteLock)
        {
            var record = MatcapRecord.Read(modRoot);
            if (record.Unreadable)
                return Outcome.Refuse(CodeUnreadable, RecordUnreadableMessage);
            var entry = record.Materials.FirstOrDefault(m => string.Equals(m.Name, materialName, StringComparison.OrdinalIgnoreCase));
            if (entry == null) return Outcome.Refuse(CodeNothing, ProteusLoc.Localize("Matcap.Refused.NoEntry", "That matcap is not in this mod's record."));
            if (entry.Source.Kind != source.Kind)
                return Outcome.Refuse(CodeCrossKind, ProteusLoc.Localize("Parts.Matcap.ChangeKindTip",
                    "A matcap from your images can only change to another image, and a library's to another library option. Undo it to switch kinds."));

            // The record is read contained, so this only guards a future caller: our files are inside the mod or untouched.
            foreach (var rel in new[] { entry.File, entry.Source.Tex?.File })
                if (rel != null && !ModPath.TryResolve(modRoot, rel, out _))
                    return Outcome.Refuse(CodeFailed, new UnsafeModPathException(rel).Message);

            var files = new List<string>();
            if (source.IsLibrary)
            {
                if (newMaterialBytes != null && !string.Equals(entry.Source.Library?.Texture, source.Library?.Texture, StringComparison.OrdinalIgnoreCase))
                {
                    if (Edited(modRoot, entry.File, entry.Sha8)) return HandEdited(entry.File);
                    PenumbraModMeta.AtomicWrite(Full(modRoot, entry.File), newMaterialBytes);
                    entry.Sha8 = HairPortPlan.Sha8(newMaterialBytes);
                    files.Add(entry.File);
                }
                entry.Source = source;
            }
            else
            {
                var tex = entry.Source.Tex;
                if (tex == null || imageTexTemp == null) return Outcome.Refuse(CodeFailed, ProteusLoc.Localize("Matcap.Refused.NoEntry", "That matcap is not in this mod's record."));
                if (Edited(modRoot, tex.File, tex.Sha8)) return HandEdited(tex.File);
                var bytes = File.ReadAllBytes(imageTexTemp);
                PenumbraModMeta.AtomicWrite(Full(modRoot, tex.File), bytes);
                tex.Sha8 = HairPortPlan.Sha8(bytes);
                entry.Source = new MatcapRecord.SourceRef { Kind = source.Kind, Image = source.Image, ImageSha8 = source.ImageSha8, Tex = tex };
                files.Add(tex.File);
            }
            MatcapRecord.Write(modRoot, record);
            return Outcome.Done(string.Format(ProteusLoc.Localize("Parts.Matcap.Changed.Fmt", "Matcap changed: {0}."), StemOf(materialName)), files);
        }
    }

    // ── undo, forget, reconcile ─────────────────────────────────────────────

    /// <summary>Whether <paramref name="rel"/> still names one of the record's materials — what keeps its backup counting
    /// in <see cref="ModelBackupOrder"/>. A superseded matcap (the author updated the model) never blocks another undo.</summary>
    public static bool StillApplies(string modRoot, string rel)
    {
        var record = MatcapRecord.Read(modRoot);
        if (record.Unreadable) return true;                // can't tell: keep counting it, never unblock by mistake
        if (record.Model(rel) == null) return false;
        var names = NamesIn(modRoot, rel);
        return names != null && record.Materials.Any(m => names.Contains(m.Name));
    }

    /// <summary>
    /// Whether <paramref name="rel"/> still draws one of its OWN matcaps (a material whose meshes are in it) — not merely
    /// one carried in from the file it was remade from. An unreadable record counts: never unblock by mistake. What makes
    /// a hair port count as edited (<see cref="HairPortWriter.EditedBy"/>).
    /// </summary>
    public static bool NamesOwnMatcap(string modRoot, string rel)
    {
        var record = MatcapRecord.Read(modRoot);
        if (record.Unreadable) return true;
        var names = NamesIn(modRoot, rel);
        // A file that is there but can't be read counts too (never overwritten by mistake); a missing one does not.
        if (names == null) return ModPath.TryResolve(modRoot, rel, out var full) && File.Exists(full) && record.MaterialsOf(rel).Any();
        return record.MaterialsOf(rel).Any(m => names.Contains(m.Name));
    }

    /// <summary>One entry's state, read-only: what opening a model shows. Writes nothing.</summary>
    /// <remarks><see cref="State.RowStale"/>: a row matcap's cut no longer resolves from the same source as the author's
    /// material (it changed, or an option or variant now serves it differently) — Undo and Apply again.</remarks>
    public enum State { Ok, Superseded, Edited, RowStale }

    /// <summary>
    /// Every entry's state. Reads files (and hashes changed row sources), so the panel runs it on a worker, never on the
    /// framework thread. <paramref name="readGameFile"/> lets row matcaps cut from game files be checked too.
    /// </summary>
    public static IReadOnlyDictionary<string, State> Detect(string modRoot, Func<string, byte[]?>? readGameFile = null)
    {
        var result = new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase);
        var record = MatcapRecord.Read(modRoot);
        if (record.Unreadable) return result;
        foreach (var mat in record.Materials)
        {
            var models = mat.Meshes.Select(x => x.Model).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            bool named = false, edited = false;
            foreach (var rel in models)
            {
                var full = Full(modRoot, rel);
                if (!File.Exists(full)) continue;
                var bytes = File.ReadAllBytes(full);
                var names = TryNames(bytes);
                if (names == null || !names.Contains(mat.Name)) continue;
                named = true;
                if (record.Model(rel) is { } me && !me.WrittenSha8s.Contains(HairPortPlan.Sha8(bytes))) edited = true;
            }
            var state = !named ? State.Superseded : edited ? State.Edited : State.Ok;
            if (state == State.Ok && mat.Row != null
                && record.Model(models.FirstOrDefault() ?? "") is { } me2 && MatcapPlan.TargetOf(me2.GamePath, out _) is { } target
                && MatcapRowCut.Stale(modRoot, mat, target, readGameFile) != null)
                state = State.RowStale;
            result[mat.Name] = state;
        }
        return result;
    }

    /// <summary>
    /// Undo every matcap on <paramref name="rel"/>'s apply group: restore each file byte for byte from its first-edit
    /// backup and remove everything Proteus added. Refused whole when any file was changed by a later feature or edited
    /// on top of ours.
    /// </summary>
    /// <param name="readGameFile">The game's own files: given, a game piece's edit mod drops a file that is the game's
    /// own again (see EDGE-59).</param>
    public static Outcome Undo(string modRoot, string rel, Func<string, byte[]?>? readGameFile = null) =>
        UndoOrForget(modRoot, rel, forgetOnly: false, readGameFile);

    /// <summary>Forget matcaps the model no longer names (the author updated it): retire their backups, remove their
    /// files and redirects. Changes no model.</summary>
    public static Outcome Forget(string modRoot, string rel) => UndoOrForget(modRoot, rel, forgetOnly: true);

    private static Outcome UndoOrForget(string modRoot, string rel, bool forgetOnly, Func<string, byte[]?>? readGameFile = null)
    {
        lock (ModManifestLock.Gate)
        lock (MeshVolumeService.WriteLock)
        {
            var record = MatcapRecord.Read(modRoot);
            if (record.Unreadable)
                return Outcome.Refuse(CodeUnreadable, RecordUnreadableMessage);
            if (record.Model(rel) == null && !record.MaterialsOf(rel).Any())
                return Outcome.Refuse(CodeNothing, ProteusLoc.Localize("Parts.Matcap.NothingToUndo", "There is no matcap on this model to undo."));

            var removeKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var removeFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var kept = new List<string>();
            var touched = new List<string>();
            // Refits, hair ports and earless copies remade from a file carrying one of our matcaps draw it too: its files
            // stay while one names it.
            var refitUsers = new List<string>();
            var portUsers = new List<string>();
            // Their material names, read once per pass (a size set can hold hundreds of refits).
            var refits = new Lazy<List<Regenerated>>(() => RegeneratedNames(modRoot));

            // ── reconcile: a material no recorded model still names is forgotten with its own files ──
            foreach (var mat in record.Materials.ToList())
            {
                bool named = mat.Meshes.Select(x => x.Model).Distinct(StringComparer.OrdinalIgnoreCase)
                                .Any(m => NamesIn(modRoot, m) is { } ns && (ns.Contains(mat.Name) || (mat.Row != null && ns.Contains(mat.Row.Cut))));
                if (named) continue;
                if (DropMaterial(modRoot, mat, removeKeys, kept, refitUsers, portUsers, refits.Value, removeFiles)) record.Materials.Remove(mat);
            }

            // ── the group: this model plus every model sharing a remaining material with it ──
            var group = ApplyGroupOf(record, rel);

            var restore = new List<(string Rel, string Backup)>();
            var forget = new List<string>();
            // #96: a model an earlier Undo already restored — no longer recorded, no backup left — that a kept material
            // still lists: nothing to restore, retire or forget. It leaves with the rest, but is no work done.
            var alreadyUndone = new List<string>();
            foreach (var g in group)
            {
                switch (ClassifyForUndo(modRoot, record, g, forgetOnly, out var later, out var backup))
                {
                    case UndoClass.AlreadyUndone: alreadyUndone.Add(g); break;
                    case UndoClass.Forget: case UndoClass.Remade: forget.Add(g); break;
                    case UndoClass.Keep: break;
                    case UndoClass.LaterFeature: return Outcome.Refuse(CodeLaterFeature, ModelBackupOrder.BlockedMessage(later!.Value));
                    case UndoClass.Restore: restore.Add((g, backup!)); break;
                    default:
                        return Outcome.Refuse(CodeEdited, string.Format(ProteusLoc.Localize("Matcap.Refused.Edited.Fmt",
                            "{0} was changed after its matcap was applied, so it was not undone. Its original is kept at {1}."),
                            g, Path.GetRelativePath(modRoot, backup!)));
                }
            }

            // Nothing to restore, forget or remove — the model was undone already and what is left is kept for refits or
            // ports (#96): said so, and nothing is written, reloaded or redrawn.
            if (restore.Count == 0 && forget.Count == 0 && removeKeys.Count == 0 && removeFiles.Count == 0)
                return Outcome.Refuse(CodeNothing, (forgetOnly
                    ? ProteusLoc.Localize("Parts.Matcap.NothingToForget", "Every matcap on this model is still in use; there is nothing to forget.")
                    : ProteusLoc.Localize("Parts.Matcap.NothingToUndo", "There is no matcap on this model to undo."))
                    + KeptLines(refitUsers, portUsers));

            // ── write ──
            foreach (var (g, backup) in restore)
            {
                PenumbraModMeta.AtomicWrite(Full(modRoot, g), File.ReadAllBytes(backup));
                TryDelete(backup);
                touched.Add(g);
            }
            var unretired = forget.Where(g => !Retire(modRoot, g)).ToList();
            ModelBackupOrder.ForgetUndone(modRoot, BackupSubdir);

            var gone = new HashSet<string>(restore.Select(r => r.Rel).Concat(forget).Concat(alreadyUndone), StringComparer.OrdinalIgnoreCase);
            // Read again after the restores: a restored refit or port no longer names what it drew.
            var refitsNow = restore.Count > 0 ? new Lazy<List<Regenerated>>(() => RegeneratedNames(modRoot)) : refits;
            foreach (var mat in record.Materials.ToList())
            {
                // A material leaves with its models: every model it draws in was restored or forgotten.
                if (!mat.Meshes.All(x => gone.Contains(x.Model))) continue;
                if (DropMaterial(modRoot, mat, removeKeys, kept, refitUsers, portUsers, refitsNow.Value, removeFiles)) record.Materials.Remove(mat);
            }
            record.Models.RemoveAll(m => gone.Contains(m.File));

            // A game piece's "— Proteus edit" mod: a file that is the game's own again leaves the mod, so the copy stops
            // outranking face mods installed later (EDGE-59). Only when nothing else edited it (VanillaEditCopy.HoldsEdit).
            var dropped = new List<string>();
            if (readGameFile != null && Path.GetFileName(modRoot.TrimEnd('\\', '/')).Contains(RefitModService.EditQualifier, StringComparison.OrdinalIgnoreCase))
                foreach (var (g, _) in restore)
                {
                    var gamePath = g.Replace('\\', '/');
                    if (readGameFile(gamePath) is not { } game || VanillaEditCopy.HoldsEdit(modRoot, gamePath, game)) continue;
                    if (PenumbraModMeta.TryReadDefaultData(modRoot) is not { } data || !data.Files.TryGetValue(gamePath, out var target)
                        || !PenumbraModMeta.SameFile(target, g)) continue;
                    removeKeys[gamePath] = target;
                    dropped.Add(g);
                }

            // Shared files go with the last material.
            if (record.Materials.Count == 0)
            {
                foreach (var shared in new[] { record.Shared.Mask, record.Shared.FlatNormal })
                {
                    if (shared == null) continue;
                    removeKeys[shared.GamePath] = shared.File;
                    if (Edited(modRoot, shared.File, shared.Sha8)) kept.Add(shared.File); else TryDeleteIn(modRoot, shared.File);
                }
                record.Shared = new MatcapRecord.SharedFiles();
            }

            // One manifest write: default-data keys, every redirect to a dropped row's files wherever it sits, and unclaimed cut redirects.
            var removals = RemovalEdits(modRoot, record, removeKeys, removeFiles);
            if (removals.Count > 0) PenumbraModMeta.EditContainers(modRoot, removals);
            foreach (var g in dropped) TryDeleteIn(modRoot, g);
            MatcapRecord.Write(modRoot, record);

            var msg = forgetOnly
                ? string.Format(ProteusLoc.Localize("Parts.Matcap.Forgotten.Fmt", "Forgot the matcaps this model no longer uses ({0} file(s))."), forget.Count)
                : string.Format(ProteusLoc.Localize("Parts.Matcap.Undone.Fmt", "Matcaps undone on {0} model file(s)."), restore.Count + forget.Count);
            if (kept.Count > 0)
                msg += " " + string.Format(ProteusLoc.Localize("Parts.Matcap.KeptEdited.Fmt", "Left in place because they were edited by hand: {0}."),
                    string.Join(", ", kept.Distinct()));
            msg += KeptLines(refitUsers, portUsers);
            if (unretired.Count > 0)
                msg += " " + string.Format(ProteusLoc.Localize("Parts.Matcap.BackupKept.Fmt",
                    "Their old backups could not be moved aside: {0}. The next matcap there moves them first."), string.Join(", ", unretired));
            return Outcome.Done(msg, touched);
        }
    }

    /// <summary>What an Undo (or, with <c>forgetOnly</c>, a Forget) does with one model of the apply group.</summary>
    internal enum UndoClass
    {
        /// <summary>No work of ours: outside the mod, or restored by an earlier Undo (#96).</summary>
        AlreadyUndone,
        /// <summary>(e) gone, or (c) superseded: names none of our matcaps — forgotten.</summary>
        Forget,
        /// <summary>A Forget only: the model still draws its matcap, so it stays.</summary>
        Keep,
        /// <summary>(a) a later feature (the brush…) changed it after us: the Undo is refused.</summary>
        LaterFeature,
        /// <summary>(b) still as we wrote it: restored from the backup.</summary>
        Restore,
        /// <summary>(f) a refit or hair port remade from its source since: forgotten.</summary>
        Remade,
        /// <summary>(d) edited on top: the Undo is refused.</summary>
        Edited,
    }

    /// <summary>
    /// The one place an Undo's per-model decision is made, in its order — also asked by the gear shader upgrade, so what it
    /// tells the user to undo first matches what this Undo then does. Reads the model; writes nothing.
    /// </summary>
    /// <param name="later">What blocks it, for <see cref="UndoClass.LaterFeature"/> (name, in turns, the copy from before both).</param>
    /// <param name="backup">The model's backup path, when it is inside the mod.</param>
    internal static UndoClass ClassifyForUndo(string modRoot, MatcapRecord record, string g, bool forgetOnly,
                                              out ModelBackupOrder.Later? later, out string? backup)
    {
        later = null;
        backup = null;
        // A model outside the mod is no work of ours: nothing to restore, retire or forget there.
        if (!ModPath.TryResolve(modRoot, g, out var full) || !ModPath.TryBackup(modRoot, BackupSubdir, g, out var b))
            return UndoClass.AlreadyUndone;
        backup = b;
        bool undoneBefore = record.Model(g) == null && !File.Exists(b);
        if (!File.Exists(full)) return undoneBefore ? UndoClass.AlreadyUndone : UndoClass.Forget;      // (e) gone
        var names = NamesIn(modRoot, g);
        bool namesOurs = names != null && record.Materials.Any(m => names.Contains(m.Name));
        if (!namesOurs) return undoneBefore ? UndoClass.AlreadyUndone : UndoClass.Forget;              // (c) superseded
        if (forgetOnly)
            // A refit or hair port written again from its source since (naming none of its own matcaps): forgotten too,
            // its backup retired — as Undo does.
            return record.Model(g) is { } w && RemadeRegenerated(modRoot, g, record, w, File.ReadAllBytes(full))
                ? UndoClass.Remade : UndoClass.Keep;
        if (ModelBackupOrder.LaterEdit(modRoot, BackupSubdir, g) is { } l) { later = l; return UndoClass.LaterFeature; }
        var bytes = File.ReadAllBytes(full);
        var sha = HairPortPlan.Sha8(bytes);
        if (record.Model(g) is { } me && me.WrittenSha8s.Contains(sha) && File.Exists(b)) return UndoClass.Restore;
        if (record.Model(g) is { } was && RemadeRegenerated(modRoot, g, record, was, bytes)) return UndoClass.Remade;
        return UndoClass.Edited;
    }

    /// <summary>The sentences naming the refits and the hair ports / earless copies that keep a matcap's files, each with a
    /// leading space; empty when there are none.</summary>
    private static string KeptLines(List<string> refitUsers, List<string> portUsers)
    {
        var msg = "";
        if (refitUsers.Count > 0)
            msg += " " + string.Format(ProteusLoc.Localize("Parts.Matcap.KeptForRefits.Fmt",
                "Refits made from it still draw the matcap, so its files stay until the sizes are remade: {0}."),
                string.Join(", ", refitUsers));
        if (portUsers.Count > 0)
            msg += " " + string.Format(ProteusLoc.Localize("Parts.Matcap.KeptForPorts.Fmt",
                "Hair ports or earless copies made from it still draw the matcap, so its files stay until they are remade: {0}."),
                string.Join(", ", portUsers));
        return msg;
    }

    /// <summary>
    /// Removes the material's files and redirects — unless a refit, hair port or earless copy on disk still names it
    /// (remade from a file that carried it), which would then draw a missing material: kept, the file noted in
    /// <paramref name="refitUsers"/> or <paramref name="portUsers"/>, and false returned so the record keeps it until
    /// nothing names it (a later Undo or Forget checks again).
    /// </summary>
    /// <param name="removeFiles">A row matcap's cut files and normals: every redirect to one of them, in any container,
    /// is taken out (by file, so a renamed option or Gear variants' copies are found too).</param>
    private static bool DropMaterial(string modRoot, MatcapRecord.MaterialEntry mat, Dictionary<string, string> removeKeys,
                                     List<string> kept, List<string> refitUsers, List<string> portUsers, List<Regenerated> regenerated,
                                     HashSet<string> removeFiles)
    {
        var users = regenerated.Where(r => Draws(r, mat)).ToList();
        if (users.Count > 0)
        {
            foreach (var u in users)
            {
                var into = u.Port ? portUsers : refitUsers;
                if (!into.Contains(u.Rel, StringComparer.OrdinalIgnoreCase)) into.Add(u.Rel);
            }
            return false;
        }
        foreach (var p in mat.GamePaths) removeKeys[p] = mat.File;
        if (Edited(modRoot, mat.File, mat.Sha8) && mat.Sha8.Length > 0) kept.Add(mat.File); else TryDeleteIn(modRoot, mat.File);
        if (mat.Source.Tex is { } tex)
        {
            removeKeys[tex.GamePath] = tex.File;
            if (Edited(modRoot, tex.File, tex.Sha8) && tex.Sha8.Length > 0) kept.Add(tex.File); else TryDeleteIn(modRoot, tex.File);
        }
        if (mat.Row is { } row)
        {
            foreach (var f in row.Files)
            {
                removeFiles.Add(f.File);
                if (Edited(modRoot, f.File, f.Sha8) && f.Sha8.Length > 0) kept.Add(f.File); else TryDeleteIn(modRoot, f.File);
            }
            foreach (var n in row.Normals)
            {
                removeFiles.Add(n.File);
                if (Edited(modRoot, n.File, n.Sha8) && n.Sha8.Length > 0) kept.Add(n.File); else TryDeleteIn(modRoot, n.File);
            }
        }
        return true;
    }

    /// <summary>
    /// The container edits that take out every redirect to <paramref name="removeFiles"/> (by file, wherever it is), plus
    /// <paramref name="removeKeys"/> from default data, and — unless the record is unreadable — the orphan sweep: redirects
    /// to a <c>Proteus Matcaps/*_mcut*</c> file no record entry claims and no model the mod draws or Proteus regenerated
    /// names (a record an older Proteus rewrote without its rows). The sweep removes redirects only, never files.
    /// </summary>
    private static List<PenumbraModMeta.ContainerEdit> RemovalEdits(string modRoot, MatcapRecord record,
                                                                      Dictionary<string, string> removeKeys, HashSet<string> removeFiles)
    {
        var removals = new Dictionary<PenumbraModMeta.ContainerRef, Dictionary<string, string>>();
        Dictionary<string, string> Of(PenumbraModMeta.ContainerRef c)
        {
            foreach (var (k, v) in removals) if (k.SameAs(c)) return v;
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            removals[c] = d;
            return d;
        }
        foreach (var (k, v) in removeKeys) Of(new PenumbraModMeta.ContainerRef(""))[k] = v;

        // Unreadable: only the default-data keys go (and EditContainers refuses an unreadable manifest anyway) — never
        // "no redirects", which would leave a row's cut redirects behind silently.
        if (PenumbraModMeta.TryReadContainerRedirects(modRoot) is not { } all)
            return removals.Select(kv => new PenumbraModMeta.ContainerEdit(kv.Key, new Dictionary<string, string>(), kv.Value)).ToList();
        var claimed = new HashSet<string>(record.Materials.Where(m => m.Row != null)
            .SelectMany(m => m.Row!.Files.Select(f => f.File).Concat(m.Row.Normals.Select(n => n.File)))
            .Select(f => f.Replace('\\', '/')), StringComparer.OrdinalIgnoreCase);
        HashSet<string>? drawn = null;
        foreach (var r in all)
        {
            var file = r.File.Replace('\\', '/');
            bool ours = removeFiles.Any(f => PenumbraModMeta.SameFile(f, file));
            if (!ours && !record.Unreadable && IsCutFile(file) && !claimed.Contains(file))
            {
                drawn ??= DrawnNames(modRoot, record);
                ours = !drawn.Contains(CutNameOf(file));
            }
            if (ours) Of(r.Container)[r.GamePath] = r.File;
        }
        return removals.Select(kv => new PenumbraModMeta.ContainerEdit(kv.Key, new Dictionary<string, string>(), kv.Value)).ToList();
    }

    /// <summary>A file in our folder that is a row matcap's cut copy or cut normal.</summary>
    private static bool IsCutFile(string rel)
    {
        var f = rel.Replace('\\', '/');
        return f.StartsWith(FilesFolder + "/", StringComparison.OrdinalIgnoreCase)
               && f.Contains(MatcapPlan.CutMarker, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The cut name a cut file stands for: <c>Proteus Matcaps/mt_x_mcutabc1_2.mtrl</c> → <c>mt_x_mcutabc1.mtrl</c>.</summary>
    private static string CutNameOf(string rel)
    {
        var stem = Path.GetFileNameWithoutExtension(rel.Replace('\\', '/'));
        var m = System.Text.RegularExpressions.Regex.Match(stem, @"^(.*_mcut[0-9a-f]{6}\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return (m.Success ? m.Groups[1].Value : stem) + ".mtrl";
    }

    /// <summary>The material file names the mod's recorded models and Proteus's remade files draw.</summary>
    private static HashSet<string> DrawnNames(string modRoot, MatcapRecord record)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddAll(IEnumerable<string> ns) { foreach (var n in ns) names.Add(n.Replace('\\', '/')[(n.Replace('\\', '/').LastIndexOf('/') + 1)..]); }
        foreach (var m in record.Models) if (NamesIn(modRoot, m.File) is { } n) AddAll(n);
        foreach (var r in RegeneratedNames(modRoot)) AddAll(r.Names);
        return names;
    }

    /// <summary>
    /// <paramref name="bytes"/> (the file at <paramref name="rel"/>) as it was before our matcap: the backup while the
    /// file is still as the matcap wrote it, else the bytes themselves. What the auto refit compares a partner by.
    /// </summary>
    internal static byte[] AsWrittenBeforeMatcap(string modRoot, string rel, byte[] bytes)
    {
        try
        {
            var record = MatcapRecord.Read(modRoot);
            var backup = BackupPath(modRoot, BackupSubdir, rel);
            return !record.Unreadable && record.Model(rel) is { } me && me.WrittenSha8s.Contains(HairPortPlan.Sha8(bytes))
                   && File.Exists(backup) ? File.ReadAllBytes(backup) : bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return bytes;
        }
    }

    /// <summary>A file Proteus remakes from a source (a refit, or a hair port / earless copy when <see cref="Port"/>)
    /// naming at least one matcap material, with the material names it uses — and, for a file at a hairstyle's game path,
    /// that hairstyle's race and number (0 otherwise).</summary>
    /// <param name="Redirects">For a hair port, the files its own redirects point at (<see cref="HairPortRecord.Entry.Materials"/>):
    /// a port to a race that reads its own material folder publishes the source's material there — the matcap's file.</param>
    /// <param name="RedirectsUnknown">The ports record could not be read: which file the port redirects to is unknown, so
    /// it is taken to draw every matcap it names one of — kept rather than deleted under a port still using it.</param>
    private readonly record struct Regenerated(string Rel, HashSet<string> Names, bool Port, ushort Race = 0, int Id = 0,
                                               IReadOnlyList<string>? Redirects = null, bool RedirectsUnknown = false);

    /// <summary>
    /// Whether <paramref name="r"/> draws <paramref name="mat"/>: it names it, or — a hair port renames its materials for
    /// its own race (c0201… → c0401…) — one of its names is loaded, for that race's hairstyle, from a game path the
    /// matcap publishes (#87: the game reads a race's hair material from the folder its hairstyle shares).
    /// </summary>
    private static bool Draws(Regenerated r, MatcapRecord.MaterialEntry mat)
        => r.Names.Contains(mat.Name)
           // A row matcap's cut copy: a refit remade from the model draws the cut too.
           || mat.Row is { } row && r.Names.Contains(row.Cut)
           || r.Race > 0 && r.Names.Any(n => HairMaterialPath.GamePath(r.Race, r.Id, n) is { } gp
                                             && mat.GamePaths.Contains(gp, StringComparer.OrdinalIgnoreCase))
           // A port into a race with its own material folder redirects its own path to the source's file: the matcap's.
           || r.Redirects is { } to && to.Any(t => PenumbraModMeta.SameFile(t, mat.File))
           // No record to tell: a port naming a matcap material may redirect to this one's file.
           || r.RedirectsUnknown;

    /// <summary>The hairstyle a file of the mod stands for, from the game path its rel ends in (a port's place:
    /// <c>Hair Ports/&lt;option&gt;/chara/human/c0401/obj/hair/h0108/model/c0401h0108_hir.mdl</c>).</summary>
    private static (ushort Race, int Id)? HairOf(string rel)
    {
        int at = rel.IndexOf("chara/", StringComparison.OrdinalIgnoreCase);
        return at >= 0 ? HairPortPlan.Parse(rel[at..]) : null;
    }

    /// <summary>The mod's remade files on disk that name a matcap material: its refits (the refit record's, and any under
    /// the refit folder), its hair ports (under <see cref="HairPortPlan.Folder"/>) and its earless copies (under
    /// <see cref="EarlessHairPlan.Folder"/>) — #87: a port or copy remade from a matcapped hairstyle names its material.</summary>
    private static List<Regenerated> RegeneratedNames(string modRoot)
    {
        var refitFiles = SizeSetRefit.OurFiles(BodyRetargetWriter.ReadRecord(modRoot));
        AddModels(modRoot, BodyRetargetWriter.Subfolder, refitFiles);
        // Ports and earless copies keep their own spelling: the message names them as the user finds them on disk.
        var portFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddModels(modRoot, HairPortPlan.Folder, portFiles, normalise: false);
        AddModels(modRoot, EarlessHairPlan.Folder, portFiles, normalise: false);
        // Each port file's own redirects, from the record. Unreadable, they are unknown — see Regenerated.RedirectsUnknown.
        var portRecord = portFiles.Count > 0 ? HairPortRecord.Read(modRoot) : null;
        bool unknown = portRecord is { Unreadable: true };
        IReadOnlyList<string>? RedirectsOf(string rel)
            => portRecord is { Unreadable: false } rec
                ? rec.Ports.Where(e => PenumbraModMeta.SameFile(e.File, rel)).SelectMany(e => e.Materials.Values).ToList()
                : null;
        var found = new List<Regenerated>();
        var all = refitFiles.Select(r => (Rel: r, Port: false)).Concat(portFiles.Select(r => (Rel: r, Port: true)));
        foreach (var (rel, port) in all.OrderBy(x => x.Rel, StringComparer.Ordinal))
            if (NamesIn(modRoot, rel) is { Count: > 0 } names && names.Any(n => n.Contains("_mcap", StringComparison.OrdinalIgnoreCase)))
                found.Add(!port ? new Regenerated(rel, names, false)
                        : HairOf(rel) is { } hair ? new Regenerated(rel, names, true, hair.Race, hair.Id, RedirectsOf(rel), unknown)
                        : new Regenerated(rel, names, true, Redirects: RedirectsOf(rel), RedirectsUnknown: unknown));
        return found;
    }

    /// <summary>Every <c>.mdl</c> under <paramref name="folder"/> of the mod into <paramref name="into"/>: as normalised rels
    /// (lower case, the refit record's form), or with <paramref name="normalise"/> off as spelled on disk, forward slashes.</summary>
    private static void AddModels(string modRoot, string folder, ISet<string> into, bool normalise = true)
    {
        var dir = Path.Combine(modRoot, folder);
        try
        {
            if (Directory.Exists(dir))
                foreach (var f in Directory.EnumerateFiles(dir, "*.mdl", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(modRoot, f);
                    into.Add(normalise ? RefitCore.Normal(rel) : rel.Replace('\\', '/'));
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// A refit or hair port Proteus wrote again since our matcap went on (a remake from its source): not as we wrote it, and not an
    /// edit on top of ours either — the remake replaced the file whole, so its old backup is stale.
    /// </summary>
    /// (A refit or a hair port.) A remake writes the file from its source, so it never carries the file's own matcaps: one still naming one
    /// was edited on top (the brush, a hand edit) and keeps the old path — its backup, the later-feature order, a refusal.
    private static bool RemadeRegenerated(string modRoot, string rel, MatcapRecord record, MatcapRecord.ModelEntry known, byte[] bytes)
    {
        if (known.WrittenSha8s.Contains(HairPortPlan.Sha8(bytes)) || MatcapPlan.Regenerated(modRoot, rel) is not (MatcapPlan.RefitKind or MatcapPlan.HairPortKind))
            return false;
        var names = TryNames(bytes);
        return names != null && !record.MaterialsOf(rel).Any(m => names.Contains(m.Name));
    }

    /// <summary>
    /// <paramref name="rel"/>'s apply group: it plus every model sharing one of the record's materials with it, closed
    /// over. What an Undo restores together, and what the panel and the harness show as "the group".
    /// </summary>
    public static HashSet<string> ApplyGroupOf(MatcapRecord record, string rel)
    {
        var group = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { record.Model(rel)?.File ?? rel };
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var mat in record.Materials)
                if (mat.Meshes.Any(x => group.Contains(x.Model)))
                    foreach (var x in mat.Meshes)
                        grew |= group.Add(x.Model);
        }
        return group;
    }

    /// <summary>The record's materials drawn in <paramref name="rel"/>'s apply group.</summary>
    public static List<MatcapRecord.MaterialEntry> GroupMaterials(MatcapRecord record, string rel)
    {
        var group = ApplyGroupOf(record, rel);
        return record.Materials.Where(m => m.Meshes.Any(x => group.Contains(x.Model))).ToList();
    }

    /// <summary>A backup no longer needed for an undo is retired, not deleted: moved to <see cref="SupersededSubdir"/>.</summary>
    /// <returns>False when the backup is still in place (the move failed).</returns>
    private static bool Retire(string modRoot, string rel)
    {
        // Outside the mod's backup folders is no backup of ours: nothing to retire.
        if (!ModPath.TryBackup(modRoot, BackupSubdir, rel, out var from) || !ModPath.TryBackup(modRoot, SupersededSubdir, rel, out var to))
            return true;
        if (!File.Exists(from)) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (File.Exists(to)) File.Delete(to);
            File.Move(from, to);
            return true;
        }
        catch { return false; }
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private static Outcome HandEdited(string file) => Outcome.Refuse(CodeEdited, string.Format(ProteusLoc.Localize("Matcap.Refused.HandEdited.Fmt",
        "{0} was edited by hand since Proteus wrote it, so it was left alone."), file));

    /// <summary><paramref name="rel"/> inside the mod; throws <see cref="UnsafeModPathException"/> (an IOException) for one
    /// that would land outside it (<see cref="ModPath"/>). Every caller here checked it first; the panel's and the preview's
    /// read-only callers already catch an IOException.</summary>
    internal static string Full(string modRoot, string rel) => ModPath.Resolve(modRoot, rel.Replace('\\', '/'));

    /// <summary>A feature backup of <paramref name="rel"/>, never outside <c>Proteus/&lt;subdir&gt;</c> (see <see cref="Full"/>).</summary>
    internal static string BackupPath(string modRoot, string subdir, string rel) => ModPath.Backup(modRoot, subdir, rel.Replace('\\', '/'));

    /// <summary>
    /// The first place <paramref name="req"/> would write that lands outside the mod, or null: every model and its
    /// backup, every material and baked texture, and the shared mask and flat normal named by <paramref name="token"/>.
    /// A material name carrying a ':' (a stream) is caught here too.
    /// </summary>
    private static string? Outside(string modRoot, ApplyRequest req, string token)
    {
        foreach (var m in req.Models)
            if (!ModPath.TryResolve(modRoot, m.Rel.Replace('\\', '/'), out _) || !ModPath.TryBackup(modRoot, BackupSubdir, m.Rel.Replace('\\', '/'), out _))
                return m.Rel;
        foreach (var p in req.Materials)
        {
            if (!ModPath.TryResolve(modRoot, MaterialFile(p.Name), out _)) return MaterialFile(p.Name);
            if (p.Source.Tex is { } tex && !ModPath.TryResolve(modRoot, tex.File, out _)) return tex.File;
            foreach (var x in p.Meshes)
                if (!ModPath.TryResolve(modRoot, x.Rel.Replace('\\', '/'), out _)) return x.Rel;
            // A row matcap's cut files and cut normals (named from the cut and its normals' game paths).
            if (p.Row is { } row)
            {
                var entry = RowEntry(row);
                foreach (var f in entry.Files.Select(f => f.File).Concat(entry.Normals.Select(n => n.File)))
                    if (!ModPath.TryResolve(modRoot, f, out _)) return f;
                foreach (var x in row.CutMeshes)
                    if (!ModPath.TryResolve(modRoot, x.Rel.Replace('\\', '/'), out _)) return x.Rel;
            }
        }
        if (!ModPath.TryResolve(modRoot, MaskFile(token), out _)) return MaskFile(token);
        if (req.FlatNormalTemp != null && !ModPath.TryResolve(modRoot, FlatNormalFile(token), out _)) return FlatNormalFile(token);
        return null;
    }

    /// <summary>Deletes <paramref name="rel"/> of the mod; one outside it is never ours to delete.</summary>
    private static void TryDeleteIn(string modRoot, string rel)
    {
        if (ModPath.TryResolve(modRoot, rel.Replace('\\', '/'), out var full)) TryDelete(full);
    }

    private static void Place(string modRoot, string rel, byte[] bytes, List<string> created)
    {
        var full = Full(modRoot, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        bool existed = File.Exists(full);
        PenumbraModMeta.AtomicWrite(full, bytes);
        if (!existed) created.Add(rel);
    }

    /// <summary>Whether our file was changed since we wrote it. One outside the mod counts as edited: kept, never deleted.</summary>
    private static bool Edited(string modRoot, string rel, string sha8)
    {
        if (!ModPath.TryResolve(modRoot, rel.Replace('\\', '/'), out var full)) return true;
        try { return File.Exists(full) && sha8.Length > 0 && HairPortPlan.Sha8(File.ReadAllBytes(full)) != sha8; }
        catch { return true; }
    }

    private static HashSet<string>? NamesIn(string modRoot, string rel)
    {
        if (!ModPath.TryResolve(modRoot, rel.Replace('\\', '/'), out var full)) return null;
        try { return File.Exists(full) ? TryNames(File.ReadAllBytes(full)) : null; }
        catch { return null; }
    }

    private static HashSet<string>? TryNames(byte[] mdl)
    {
        try { return new HashSet<string>(SecondSkinWriter.MaterialNames(mdl), StringComparer.OrdinalIgnoreCase); }
        catch { return null; }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
