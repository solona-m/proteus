using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Proteus.Services.Matcap;

namespace Proteus.Services.PartsAccessory;

/// <summary>
/// Writes a slotless accessory mod from the ticked parts of a garment: the cut model (<see cref="ModelSubsetWriter"/>),
/// copies of its materials, copies of the textures the source mod ships under paths only the accessory owns, the
/// manifest and a Proteus sidecar. Runs off the framework thread and touches no Penumbra API: registering the mod is
/// the caller's (<see cref="RefitModService.Register"/>).
/// <para/>
/// The folder is filled in a staging folder and moved into the mods root in one step, so a half-written mod is never
/// where Penumbra looks, and a folder that appeared under the chosen name meanwhile is refused rather than written into.
/// The source mod is only ever read, and only inside its own folder.
/// </summary>
internal static class PartsAccessoryWriter
{
    /// <summary>Marks a staging folder as the writer's own: the only kind <see cref="SweepStaging"/> ever deletes.</summary>
    internal const string StagingMarker = "proteus-staging.marker";

    /// <summary>The staging folder under the plugin's config directory.</summary>
    internal const string StagingFolder = "accessory-staging";

    /// <summary>The prefix of a staging folder inside the mods root, used when the config directory is on another volume.</summary>
    internal const string InRootStagingPrefix = ".proteus-staging-";

    /// <summary>Everything the writer needs, captured on the framework thread. Plain data: nothing here is the panel's.</summary>
    /// <param name="ModelBytes">The model to cut when it is the game's own gear (the bytes the panel parsed); null for a mod.</param>
    /// <param name="ModelFile">The model on disk inside <see cref="Source"/>'s folder, for a mod's model; null for game gear.</param>
    /// <param name="Parts">The part list the panel holds for this model (replaced, never edited, by the panel).</param>
    /// <param name="Kept">The labels to keep (skin already left out).</param>
    /// <param name="ModelGamePaths">Every game path the model is published at (the game's gear: its own).</param>
    /// <param name="Subject">The source's name for the mod name: the mod's, or the game item's.</param>
    /// <param name="Name">The Name box's text.</param>
    /// <param name="DefaultName">The localised "Accessory".</param>
    /// <param name="WornFolder">The material folder the worn variant uses, when known.</param>
    /// <param name="StagingRoot">The plugin's config directory, where staging goes when it shares the mods root's volume.</param>
    /// <param name="Warn">Told what went wrong without failing the save (a leftover left in place, a marker not deleted).</param>
    internal sealed record Request(
        string ModsRoot, byte[]? ModelBytes, string? ModelFile, ModelParts Parts, IReadOnlySet<string> Kept,
        IReadOnlyList<string> ModelGamePaths, PartsAccessoryPlan.SourceMod? Source, string Subject, string Name,
        string DefaultName, int? WornFolder, IReadOnlyList<int> Folders, string? StagingRoot,
        Func<string, byte[]?> ReadGameFile, Func<string, bool> GameHasFile, Action<string>? Warn = null);

    /// <summary>One copied material, for the result line and the harness.</summary>
    internal sealed record MaterialInfo(string Name, string File, PartsAccessoryPlan.From From);

    /// <summary>What a write did, or why it refused (<see cref="Code"/> non-empty).</summary>
    /// <param name="Root">The new mod's folder, moved into the mods root; empty on a refusal.</param>
    /// <param name="Files">Each file the writer authored, mod-relative with forward slashes → its SHA-256 (hex).</param>
    internal sealed record Result(
        string Code, string Message, string Root, string DirName, string ModName,
        IReadOnlyList<string> Races, IReadOnlyList<MaterialInfo> Materials, IReadOnlyList<string> OwnedTextures,
        int TexturesFromGame, IReadOnlyList<string> TexturesMissing, int Skeletons, bool ExtraBoneWithoutSkeleton,
        IReadOnlyDictionary<string, string> Files)
    {
        public bool Ok => Code.Length == 0;

        internal static Result Refuse(string code, string message)
            => new(code, message, "", "", "", [], [], [], 0, [], 0, false, new Dictionary<string, string>());
    }

    /// <summary>Test seam: runs after the free name is picked and before the folder is moved into place.</summary>
    [ThreadStatic] internal static Action<string>? BeforeMove;

    // Refusal codes, as the harness reports them.
    internal const string MaterialMissing = "material-missing", MaterialUnretargetable = "material-unretargetable",
        NameUnusable = "name-unusable", NoFreeName = "no-free-name", FolderExists = "folder-exists",
        NoModDir = "no-mod-dir", ModelUnreadable = "model-unreadable", WriteFailed = "write-failed",
        StudioChanged = "studio-changed";

    /// <summary>Write the accessory. Never throws for an expected failure: the result says why.</summary>
    internal static Result Write(Request r)
    {
        if (string.IsNullOrWhiteSpace(r.ModsRoot) || !Directory.Exists(r.ModsRoot))
            return Result.Refuse(NoModDir, ProteusLoc.Localize("Parts.Accessory.Fail.NoModDir", "Penumbra's mod directory isn't available."));

        // Leftovers of a crashed save first, before this save makes its own staging folder.
        SweepStaging(r.ModsRoot, r.StagingRoot, dir => r.Warn?.Invoke($"a staging folder holding a whole mod was left in place: {Path.GetFileName(dir)}"));
        try { return WriteCore(r); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // A read of a source file that vanished or is locked: nothing is staged yet at that point.
            return Result.Refuse(WriteFailed, string.Format(ProteusLoc.Localize("Parts.Accessory.Fail.Write.Fmt",
                "Failed to write the accessory: {0}"), Clean(ex.Message, r)));
        }
    }

    /// <summary>An exception's message with the mods root and staging root taken out: answers never carry an absolute path.</summary>
    private static string Clean(string message, Request r)
    {
        foreach (var root in new[] { r.StagingRoot, r.ModsRoot, r.ModelFile is { } f ? Path.GetDirectoryName(f) : null })
            if (!string.IsNullOrEmpty(root))
                foreach (var form in new[] { root, root.Replace('/', '\\'), root.Replace('\\', '/') })
                    message = message.Replace(form.TrimEnd('/', '\\'), "…", StringComparison.OrdinalIgnoreCase);
        return message;
    }

    private static Result WriteCore(Request r)
    {

        // The model: the game's gear as the panel parsed it; a mod's from disk, only if it is still the file opened.
        byte[] model;
        if (r.ModelBytes != null) model = r.ModelBytes;
        else
        {
            try { model = File.ReadAllBytes(r.ModelFile!); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return Result.Refuse(ModelUnreadable, string.Format(ProteusLoc.Localize("Parts.Accessory.Fail.Unreadable.Fmt",
                    "The model could not be read: {0}"), Clean(ex.Message, r)));
            }
            if (!SameTopology(ModelPartReader.Read(model), r.Parts))
                return Result.Refuse(StudioChanged, ProteusLoc.Localize("Parts.Accessory.Fail.Changed",
                    "The model's file changed since it was opened. Open it again, then save."));
        }

        byte[] cut;
        ModelSubsetWriter.SubsetStats stats;
        try { cut = ModelSubsetWriter.Keep(model, r.Parts, r.Kept, out stats); }
        catch (ModelAttributeWriter.ModelEditException ex)
        {
            return Result.Refuse(ModelUnreadable, string.Format(ProteusLoc.Localize("Parts.Accessory.Fail.Unreadable.Fmt",
                "The model could not be read: {0}"), Clean(ex.Message, r)));
        }

        string modName = PartsAccessoryPlan.ModName(r.Name, r.Subject, r.DefaultName);
        if (RefitModService.DirFor(modName) == null)
            return Result.Refuse(NameUnusable, ProteusLoc.Localize("Parts.Accessory.Fail.BadName",
                "That name can't be used for a mod. Type another one in the Name box."));
        if (RefitModService.FreeName(r.ModsRoot, modName) is not { } free)
            return Result.Refuse(NoFreeName, string.Format(ProteusLoc.Localize("Parts.Accessory.Fail.NoFreeName.Fmt",
                "Couldn't find a free mod name for \"{0}\"."), modName));
        var (dirName, finalName) = free;

        // ── materials and textures ──
        string modelGamePath = r.ModelGamePaths.Count > 0 ? r.ModelGamePaths[0] : "";
        var materials = new List<PartsAccessoryPlan.MaterialCopy>();
        var mtrlBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);   // rel → bytes
        var resolvedMtrls = new List<(string Name, PartsAccessoryPlan.Resolved R)>();
        foreach (var name in stats.Materials)
        {
            var candidates = PartsAccessoryPlan.MaterialGamePaths(modelGamePath, name, r.WornFolder, r.Folders);
            if (PartsAccessoryPlan.ResolveMaterial(candidates, r.Source, r.ReadGameFile) is not { } res)
                return Result.Refuse(MaterialMissing, string.Format(ProteusLoc.Localize("Parts.Accessory.Fail.MaterialMissing.Fmt",
                    "The material {0} could not be found, in the mod or in the game."), name));
            resolvedMtrls.Add((name, res));
        }

        // Every texture the source ships gets an owned copy; one only the game ships stays on its game path.
        var shipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var retarget = new Dictionary<string, string>(StringComparer.Ordinal);
        var ownedFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // owned game path → rel
        var texBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);     // rel → bytes
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int fromGame = 0;
        var missing = new List<string>();
        foreach (var (_, res) in resolvedMtrls)
            foreach (var tex in PartsAccessoryPlan.TexturesOf(res.Bytes))
            {
                if (retarget.ContainsKey(tex) || missing.Contains(tex, StringComparer.OrdinalIgnoreCase)) continue;
                if (r.Source != null && PartsAccessoryPlan.SourceFile(r.Source, tex, r.GameHasFile) is { } disk)
                {
                    shipped.Add(tex);
                    string owned = PartsAccessoryPlan.OwnedTexturePath(tex, dirName, taken, r.GameHasFile);
                    retarget[tex] = owned;
                    ownedFiles[owned] = owned;
                    texBytes[owned] = File.ReadAllBytes(disk);
                }
                else if (r.GameHasFile(tex)) fromGame++;
                else missing.Add(tex);
            }

        foreach (var (name, res) in resolvedMtrls)
        {
            var rewritten = PartsAccessoryPlan.Retarget(res.Bytes, retarget);
            if (rewritten == null)
                return Result.Refuse(MaterialUnretargetable, string.Format(ProteusLoc.Localize("Parts.Accessory.Fail.Retarget.Fmt",
                    "The material {0} could not be pointed at the accessory's own textures."), name));
            // Post-condition: no texture of the copy still names a path the source mod serves.
            if (PartsAccessoryPlan.TexturesOf(rewritten).Any(shipped.Contains))
                return Result.Refuse(MaterialUnretargetable, string.Format(ProteusLoc.Localize("Parts.Accessory.Fail.Retarget.Fmt",
                    "The material {0} could not be pointed at the accessory's own textures."), name));

            string rel = res.GamePath.Replace('\\', '/');
            mtrlBytes[rel] = rewritten;
            materials.Add(new PartsAccessoryPlan.MaterialCopy(name, rel, res.GamePath, res.From));
        }

        // ── the sidecar ──
        var races = PartsAccessoryPlan.RaceCodes(r.ModelGamePaths);
        string modelRel = modelGamePath.Length > 0 ? modelGamePath.Replace('\\', '/') : "model/accessory.mdl";
        int setId = ContentSlot.Parse(modelGamePath) is { } slot && ContentSlot.SetIdOf(slot.SetTag) is { } id ? id : -1;
        var skeletons = PartsAccessoryPlan.Skeletons(r.Source, setId);
        var sidecar = PartsAccessoryPlan.BuildSidecar(finalName, modelRel, races, ContentSlot.Parse(modelGamePath)?.Label,
                                                      materials, ownedFiles, skeletons);
        bool exBone = skeletons.Count == 0 && stats.Bones.Any(b => b.StartsWith("j_ex_", StringComparison.Ordinal));

        string description = r.Source is { } src && !string.IsNullOrWhiteSpace(src.Manifest.Author)
            ? string.Format(ProteusLoc.Localize("Parts.Accessory.Description.Fmt",
                "Parts of {0} by {1}, saved as an accessory by Proteus."), r.Subject, src.Manifest.Author)
            : string.Format(ProteusLoc.Localize("Parts.Accessory.DescriptionNoAuthor.Fmt",
                "Parts of {0}, saved as an accessory by Proteus."), r.Subject);

        // ── write in staging, then move into place ──
        string target = Path.Combine(r.ModsRoot, dirName);
        string staging = StagingFor(r.ModsRoot, r.StagingRoot);
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            Directory.CreateDirectory(staging);
            File.WriteAllBytes(Path.Combine(staging, StagingMarker), []);

            void Put(string rel, byte[] bytes)
            {
                var full = Path.Combine(staging, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!ContentPieceResolver.IsUnder(staging, full))
                    throw new IOException($"refusing to write outside the accessory: {rel}");
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                PenumbraModMeta.AtomicWrite(full, bytes);
                files[rel] = Hash(bytes);
            }

            Put(modelRel, cut);
            foreach (var (rel, bytes) in mtrlBytes) Put(rel, bytes);
            foreach (var (rel, bytes) in texBytes) Put(rel, bytes);
            Put($"{SidecarDiscoveryService.SidecarSubdir}/metadata.json",
                JsonSerializer.SerializeToUtf8Bytes(sidecar, ProteusJson.MetadataWrite));

            // The manifest last, whole, in one atomic write: a rescan of an in-root staging folder mid-write sees no mod.
            Put(PenumbraModMeta.MetaFile, new System.Text.UTF8Encoding(false).GetBytes(
                PenumbraModMeta.NewMetaJsonWithDefaultData(finalName, "Proteus", description,
                    ownedFiles.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
                    new Dictionary<string, string> { [ModCreationService.DummySwapPath] = ModCreationService.DummySwapPath })));

            BeforeMove?.Invoke(target);
            if (Directory.Exists(target))
            {
                DeleteStaging(staging);
                return Result.Refuse(FolderExists, string.Format(ProteusLoc.Localize("Parts.Accessory.Fail.FolderExists.Fmt",
                    "A mod folder named \"{0}\" appeared while saving. Try again."), dirName));
            }
            try { Directory.Move(staging, target); }
            catch (IOException) when (Directory.Exists(target))
            {
                DeleteStaging(staging);
                return Result.Refuse(FolderExists, string.Format(ProteusLoc.Localize("Parts.Accessory.Fail.FolderExists.Fmt",
                    "A mod folder named \"{0}\" appeared while saving. Try again."), dirName));
            }
            // Only now, once it is a mod: until the move a crash leaves a marked folder the sweep may take. A marker left
            // behind harms nothing (the sweep never matches a folder not named as staging), so it only warns.
            try { File.Delete(Path.Combine(target, StagingMarker)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                r.Warn?.Invoke($"the staging marker in {dirName} could not be deleted ({ex.GetType().Name})");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException
                                       or ArgumentException or NotSupportedException)
        {
            DeleteStaging(staging);
            return Result.Refuse(WriteFailed, string.Format(ProteusLoc.Localize("Parts.Accessory.Fail.Write.Fmt",
                "Failed to write the accessory: {0}"), Clean(ex.Message, r)));
        }

        return new Result("", "", target, dirName, finalName, races,
            [.. materials.Select(m => new MaterialInfo(m.Name, m.File, m.From))], [.. ownedFiles.Keys],
            fromGame, missing, skeletons.Count, exBone, files);
    }

    /// <summary>
    /// A fresh staging folder: under the config directory's <see cref="StagingFolder"/> when it shares the mods root's
    /// volume (so the final move is a rename), else <c>&lt;mods root&gt;/.proteus-staging-&lt;guid&gt;</c>.
    /// </summary>
    internal static string StagingFor(string modsRoot, string? configDir)
    {
        string guid = Guid.NewGuid().ToString("N");
        if (!string.IsNullOrWhiteSpace(configDir)
            && string.Equals(Path.GetPathRoot(Path.GetFullPath(configDir)), Path.GetPathRoot(Path.GetFullPath(modsRoot)),
                             StringComparison.OrdinalIgnoreCase))
            return Path.Combine(configDir, StagingFolder, guid);
        return Path.Combine(modsRoot, InRootStagingPrefix + guid);
    }

    /// <summary>
    /// Remove staging leftovers from a crash: only folders holding <see cref="StagingMarker"/>, directly under the config
    /// directory's staging folder or named <c>.proteus-staging-*</c> at the top of the mods root. Never follows a
    /// junction or symbolic link.
    /// </summary>
    /// <param name="leftWithManifest">Told of an in-root leftover that already holds a manifest, which is left in place.</param>
    internal static int SweepStaging(string? modsRoot, string? configDir, Action<string>? leftWithManifest = null)
    {
        int swept = 0;
        IEnumerable<string> Candidates()
        {
            if (!string.IsNullOrWhiteSpace(configDir) && Directory.Exists(Path.Combine(configDir, StagingFolder)))
                foreach (var d in Directory.EnumerateDirectories(Path.Combine(configDir, StagingFolder))) yield return d;
            if (!string.IsNullOrWhiteSpace(modsRoot) && Directory.Exists(modsRoot))
                foreach (var d in Directory.EnumerateDirectories(modsRoot, InRootStagingPrefix + "*")) yield return d;
        }
        try
        {
            foreach (var dir in Candidates().ToList())
            {
                var info = new DirectoryInfo(dir);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (!File.Exists(Path.Combine(dir, StagingMarker))) continue;
                // A crash after the manifest went in leaves a whole mod in the mods root, which Penumbra may already
                // list: left for the owner rather than pulled out from under Penumbra.
                bool inRoot = Path.GetFileName(dir).StartsWith(InRootStagingPrefix, StringComparison.Ordinal);
                if (inRoot && File.Exists(Path.Combine(dir, PenumbraModMeta.MetaFile))) { leftWithManifest?.Invoke(dir); continue; }
                if (DeleteStaging(dir)) swept++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
        return swept;
    }

    /// <summary>Delete a staging folder, never following a reparse point inside it. False when it could not.</summary>
    private static bool DeleteStaging(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return true;
            DeleteTree(new DirectoryInfo(dir));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void DeleteTree(DirectoryInfo dir)
    {
        // A junction is removed as a link, never walked into.
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) { dir.Delete(false); return; }
        foreach (var f in dir.EnumerateFiles()) f.Delete();
        foreach (var d in dir.EnumerateDirectories()) DeleteTree(d);
        dir.Delete(false);
    }

    /// <summary>
    /// Remove an accessory this writer just moved into the mods root, before Penumbra was told about it (a refused
    /// registration, or the panel torn down meanwhile). Only a folder whose authored files all still hash as written.
    /// </summary>
    internal static bool RollBack(Result written)
    {
        if (!written.Ok || !Directory.Exists(written.Root)) return false;
        foreach (var (rel, hash) in written.Files)
        {
            var full = Path.Combine(written.Root, rel.Replace('/', Path.DirectorySeparatorChar));
            try { if (!File.Exists(full) || Hash(File.ReadAllBytes(full)) != hash) return false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        return DeleteStaging(written.Root);
    }

    /// <summary>The SHA-256 of <paramref name="bytes"/>, lower-case hex.</summary>
    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>
    /// Whether <paramref name="now"/> (the file on disk, re-read) has the topology the panel parsed: every part's label,
    /// mesh, submesh, island, triangles and ordinals. A saved brush edit moves vertices and passes; anything that
    /// renumbered the geometry does not.
    /// </summary>
    internal static bool SameTopology(ModelParts? now, ModelParts was)
    {
        if (now == null || now.Parts.Count != was.Parts.Count || now.MeshSpans.Count != was.MeshSpans.Count) return false;
        for (int i = 0; i < was.MeshSpans.Count; i++)
            if (now.MeshSpans[i] != was.MeshSpans[i]) return false;
        for (int i = 0; i < was.Parts.Count; i++)
        {
            var a = now.Parts[i];
            var b = was.Parts[i];
            if (a.Label != b.Label || a.Mesh != b.Mesh || a.Submesh != b.Submesh || a.Island != b.Island
                || !a.Triangles.AsSpan().SequenceEqual(b.Triangles) || !a.Ordinals.AsSpan().SequenceEqual(b.Ordinals))
                return false;
        }
        return true;
    }

    /// <summary>
    /// The material folders a gear item may be drawn from (see <see cref="MatcapPlan.GearFolders"/>), and the worn
    /// variant's, read from the source mod and the game. Empty for a model that is not gear.
    /// </summary>
    internal static (int? Worn, IReadOnlyList<int> Folders) FoldersFor(string modelGamePath, string? modRoot,
        IEnumerable<string> modGamePaths, int? wornVariant, Func<string, byte[]?> readGameFile)
    {
        if (MatcapPlan.TargetOf(modelGamePath, out _) is not { Kind: MatcapPlan.Kind.Gear, Item: { } item }) return (null, []);
        var game = ImcEntrySource.GameEntries(readGameFile, item.SetTag, item.SlotLabel);
        int? worn = null;
        if (modRoot != null && ImcEntrySource.FromMod(modRoot, item.SetId, item.SlotLabel) is { MaterialId: > 0 } own)
            worn = own.MaterialId;
        else if (wornVariant is int v && game != null && v >= 0 && v < game.Length && game[v].MaterialId > 0)
            worn = game[v].MaterialId;
        var mod = modRoot != null ? MatcapPlan.ModImcEntries(modRoot, item) : [];
        return (worn, [.. MatcapPlan.GearFolders(item, game, mod, modGamePaths, worn)]);
    }
}
