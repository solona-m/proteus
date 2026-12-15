using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Proteus.Services.Matcap;

namespace Proteus.Services.PartsAccessory;

/// <summary>
/// The pure decisions behind "Save the selected parts to an accessory mod": what the new mod is called, which file
/// each kept material and texture comes from, the paths the accessory owns, and the Proteus sidecar that makes the
/// mod a slotless content pack. Plain data in, plain data out, so it runs without the game.
/// </summary>
internal static class PartsAccessoryPlan
{
    /// <summary>The source of the parts: an installed mod (its root, manifest and the player's live selection).</summary>
    /// <param name="Selection">Group → selected option names, temporary settings included; null for none known.</param>
    internal sealed record SourceMod(string Root, PenumbraPackage.Contents Manifest,
                                     IReadOnlyDictionary<string, List<string>>? Selection);

    /// <summary>Where a file of the accessory came from.</summary>
    internal enum From { Mod, Game }

    /// <summary>One file resolved for the accessory: its bytes, where it came from, and the game path it answers.</summary>
    internal sealed record Resolved(byte[] Bytes, From From, string GamePath);

    /// <summary>The marker every texture path the accessory owns carries: <c>&lt;stem&gt;_pacc&lt;token&gt;.tex</c>.</summary>
    internal const string OwnedMarker = "_pacc";

    // ── names ───────────────────────────────────────────────────────────────

    /// <summary>
    /// "<paramref name="name"/> (<paramref name="subject"/>)": the Name box's text, else <paramref name="fallback"/> (the
    /// localised "Accessory"), then the source. Never <c>&lt;item&gt; — &lt;body&gt;</c>, the shape refit lookup matches.
    /// </summary>
    internal static string ModName(string? name, string subject, string fallback)
    {
        string first = string.IsNullOrWhiteSpace(name) ? fallback : name.Trim();
        return string.IsNullOrWhiteSpace(subject) ? first : $"{first} ({subject.Trim()})";
    }

    /// <summary>The equipment model code ("0201") of each game path the model is published at, distinct, in order.</summary>
    internal static List<string> RaceCodes(IEnumerable<string> gamePaths)
        => [.. gamePaths.Select(gp => ContentSlot.Parse(gp)?.RaceCode).OfType<string>()
                        .Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    // ── materials ───────────────────────────────────────────────────────────

    /// <summary>
    /// The game paths a material the model names may be read from, best first: an absolute name as it is; a relative one
    /// (<c>/mt_…</c>) under the item's material folders, <paramref name="wornFolder"/> first, then
    /// <paramref name="folders"/> ascending. Empty for a model that is not gear.
    /// </summary>
    internal static List<string> MaterialGamePaths(string modelGamePath, string name, int? wornFolder, IEnumerable<int> folders)
    {
        if (!name.StartsWith('/')) return [name.Replace('\\', '/').ToLowerInvariant()];
        if (MatcapPlan.TargetOf(modelGamePath, out _) is not { Kind: MatcapPlan.Kind.Gear } target) return [];
        var order = folders.Where(f => f > 0).Distinct().OrderBy(f => f == wornFolder ? 0 : 1).ThenBy(f => f).ToList();
        if (wornFolder is > 0 && !order.Contains(wornFolder.Value)) order.Insert(0, wornFolder.Value);
        if (order.Count == 0) order.Add(1);
        return [.. order.SelectMany(f => MatcapPlan.MaterialGamePaths(target, name, [], [f])).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Every file the source mod puts behind <paramref name="gamePath"/>, with its option: default data first, then the
    /// options in declaration order. Paths compared slash- and case-insensitively.
    /// </summary>
    internal static List<ContentMaterialSource> SourcesFor(PenumbraPackage.Contents manifest, string gamePath)
    {
        var list = new List<ContentMaterialSource>();
        foreach (var (gp, file) in manifest.DefaultFiles)
            if (PenumbraModMeta.SameFile(gp, gamePath)) list.Add(new ContentMaterialSource { File = file });
        foreach (var g in manifest.Groups)
            foreach (var o in g.Options)
                foreach (var (gp, file) in o.Files)
                    if (PenumbraModMeta.SameFile(gp, gamePath))
                        list.Add(new ContentMaterialSource { Group = g.Name, Option = o.Name, File = file });
        return list;
    }

    /// <summary>
    /// The file the source mod supplies for <paramref name="gamePath"/>: what the player's selection picks, else the
    /// first of its files that exists. Null when it ships none. Never a path outside the mod's folder.
    /// <para/>
    /// With the selection known, a file only an unselected option ships is taken only where the game ships nothing at
    /// that path (<paramref name="gameHasFile"/>): the game's is what the worn item draws there now.
    /// </summary>
    internal static string? SourceFile(SourceMod mod, string gamePath, Func<string, bool>? gameHasFile = null)
    {
        var sources = SourcesFor(mod.Manifest, gamePath);
        if (sources.Count == 0) return null;
        if (ContentPieceResolver.SelectedMaterialFile(mod.Root, sources, mod.Selection) is { } picked) return picked;
        if (mod.Selection != null && gameHasFile != null && gameHasFile(gamePath)) return null;
        foreach (var s in sources)
        {
            if (s.File.Length == 0) continue;
            var disk = Path.Combine(mod.Root, s.File.Replace('/', Path.DirectorySeparatorChar));
            if (ContentPieceResolver.IsUnder(mod.Root, disk) && File.Exists(disk)) return disk;
        }
        return null;
    }

    /// <summary>
    /// The material behind the first of <paramref name="candidates"/> anything supplies: the source mod's (its selection
    /// first) at any candidate, else the game's own file. Null when neither has one.
    /// </summary>
    internal static Resolved? ResolveMaterial(IReadOnlyList<string> candidates, SourceMod? mod, Func<string, byte[]?> gameFile)
    {
        if (mod != null)
            foreach (var gp in candidates)
                if (SourceFile(mod, gp, g => gameFile(g) is { Length: > 0 }) is { } disk)
                    return new Resolved(File.ReadAllBytes(disk), From.Mod, gp);
        foreach (var gp in candidates)
            if (gameFile(gp) is { Length: > 0 } bytes) return new Resolved(bytes, From.Game, gp);
        return null;
    }

    // ── textures ────────────────────────────────────────────────────────────

    /// <summary>A texture path as the material names it, with the leading <c>--</c> marker taken off (as
    /// <see cref="TextureLoader.ParseMtrlBytes"/> and <see cref="TextureLoader.RetargetTexturePaths"/> read it).</summary>
    internal static string Normalize(string path)
        => path.StartsWith("--", StringComparison.Ordinal) ? path[2..] : path;

    /// <summary>Every texture path a material names, normalised, distinct, empty ones dropped.</summary>
    internal static List<string> TexturesOf(byte[] mtrl)
        => [.. GearMaterialWriter.TextureNames(mtrl).Select(Normalize).Where(t => t.Length > 0)
                                 .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// A game path only this accessory uses for its copy of <paramref name="original"/>:
    /// <c>&lt;dir&gt;/&lt;stem&gt;_pacc&lt;token&gt;.tex</c>, the token a digest of the accessory's folder and the
    /// original path, with a counter when the game ships that path or this accessory already took it.
    /// </summary>
    internal static string OwnedTexturePath(string original, string folderName, ISet<string> taken, Func<string, bool> gameHasFile)
    {
        var norm = original.Replace('\\', '/');
        int slash = norm.LastIndexOf('/');
        string dir = slash >= 0 ? norm[..slash] : "";
        string leaf = slash >= 0 ? norm[(slash + 1)..] : norm;
        string stem = Path.GetFileNameWithoutExtension(leaf), ext = Path.GetExtension(leaf);
        if (ext.Length == 0) ext = ".tex";
        string token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folderName + "\n" + norm.ToLowerInvariant())))[..8].ToLowerInvariant();

        for (int n = 1; ; n++)
        {
            string name = $"{stem}{OwnedMarker}{token}{(n > 1 ? n.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")}{ext}";
            string path = (dir.Length > 0 ? dir + "/" : "") + name;
            if (!taken.Contains(path) && !gameHasFile(path)) { taken.Add(path); return path; }
        }
    }

    /// <summary>
    /// <paramref name="mtrl"/> with each texture path that is a key of <paramref name="retarget"/> pointed at its owned
    /// copy. The material unchanged when none of its paths is a key; null when one is and the rewrite failed.
    /// </summary>
    internal static byte[]? Retarget(byte[] mtrl, IReadOnlyDictionary<string, string> retarget)
    {
        var mine = TexturesOf(mtrl).Where(retarget.ContainsKey).ToDictionary(t => t, t => retarget[t], StringComparer.Ordinal);
        if (mine.Count == 0) return mtrl;
        return TextureLoader.RetargetTexturePaths(mtrl, mine);
    }

    // ── extra skeletons ─────────────────────────────────────────────────────

    /// <summary>
    /// The source mod's extra-skeleton entries for set <paramref name="setId"/>: its default data and the options the
    /// player has selected, each once, as unconditional entries. Entries of 0 are dropped (they would clear one).
    /// </summary>
    internal static List<ContentSkeleton> Skeletons(SourceMod? mod, int setId)
    {
        var list = new List<ContentSkeleton>();
        if (mod == null) return list;
        void Add(IEnumerable<PenumbraPackage.PackEst> est)
        {
            foreach (var e in est)
            {
                if (e.Entry == 0 || e.SetId != setId) continue;
                if (list.Any(s => string.Equals(s.Slot, e.Slot, StringComparison.OrdinalIgnoreCase) && s.Entry == e.Entry)) continue;
                list.Add(new ContentSkeleton { Slot = e.Slot, Entry = e.Entry });
            }
        }
        Add(mod.Manifest.DefaultEst);
        foreach (var g in mod.Manifest.Groups)
            foreach (var o in g.Options)
                if (mod.Selection != null && mod.Selection.TryGetValue(g.Name, out var on)
                    && on.Any(x => string.Equals(x, o.Name, StringComparison.OrdinalIgnoreCase)))
                    Add(o.Est);
        return list;
    }

    // ── sidecar ─────────────────────────────────────────────────────────────

    /// <summary>One kept material as the accessory stores it.</summary>
    /// <param name="Name">The name the model draws it with (<c>/mt_…</c> or a full path).</param>
    /// <param name="File">The copied <c>.mtrl</c>, relative to the accessory's root.</param>
    /// <param name="GamePath">The game path it was resolved from.</param>
    internal sealed record MaterialCopy(string Name, string File, string GamePath, From From);

    /// <summary>
    /// The Proteus sidecar: one ungated piece — the model under every race code it is published for, its materials as
    /// default-data sources, and its owned textures pinned — plus the extra skeletons.
    /// </summary>
    /// <param name="modelRel">The model, relative to the accessory's root.</param>
    /// <param name="ownedTextures">Owned texture game path → its file, relative to the accessory's root.</param>
    internal static ProteusMetadata BuildSidecar(string modName, string modelRel, IReadOnlyList<string> raceCodes,
                                                 string? slotLabel, IReadOnlyList<MaterialCopy> materials,
                                                 IReadOnlyDictionary<string, string> ownedTextures,
                                                 IReadOnlyList<ContentSkeleton> skeletons)
    {
        var piece = new ContentPiece { Surface = ShellSurfaceKind.Body, Slot = slotLabel };
        if (raceCodes.Count == 0) piece.Model = modelRel;
        else piece.Models = raceCodes.ToDictionary(c => c, _ => modelRel, StringComparer.OrdinalIgnoreCase);

        foreach (var m in materials)
        {
            piece.Materials[m.Name] = m.File;
            (piece.MaterialOptions ??= new(StringComparer.OrdinalIgnoreCase))[m.Name] = [new ContentMaterialSource { File = m.File }];
            (piece.MaterialGamePaths ??= new(StringComparer.OrdinalIgnoreCase))[m.Name] = [m.GamePath];
        }
        foreach (var (gp, file) in ownedTextures)
            (piece.TextureOptions ??= new(StringComparer.OrdinalIgnoreCase))[gp] = [new ContentMaterialSource { File = file }];

        return new ProteusMetadata
        {
            FormatVersion = 1,
            Name = modName,
            Author = "Proteus",
            Content = [piece],
            ContentSkeletons = skeletons.Count > 0 ? [.. skeletons] : null,
        };
    }
}
