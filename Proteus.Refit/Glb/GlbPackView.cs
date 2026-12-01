using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using Proteus.Services;

namespace Proteus.Refit.Glb;

/// <summary>One garment model the export shows: its game path and the item its IMC entry belongs to.</summary>
internal sealed record GlbModel(string GamePath, string Kind, string SetTag, string Slot, string RaceCode);

/// <summary>
/// A <c>.pmp</c> opened once, read only through its own archive: the entry list checked, the manifests read under a cap
/// and parsed by <see cref="PenumbraPackage"/>'s own reader, the default options resolved, and every other entry read
/// lazily under a cap. Nothing outside the archive is ever opened: a directory is refused before it is looked into, and a
/// manifest value that would lead outside the pack counts as not shipped.
/// </summary>
internal sealed class GlbPackView : IDisposable
{
    private static readonly Regex GarmentModel = new(
        @"^chara/(?<type>equipment|accessory)/(?<k>[ea])(?<set>\d{4})/model/c(?<race>\d{4})\k<k>\k<set>_(?<slot>[a-z]{3})\.mdl$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex GearMaterial = new(
        @"^mt_c\d{4}(?<k>[ea])(?<set>\d{4})_[^/\\]+\.mtrl$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex VariantFolder = new(
        @"^chara/(?:equipment|accessory)/(?<tag>[ea]\d{4})/material/v(?<v>\d{4})/(?<leaf>[^/]+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly ZipArchive zip;
    private readonly Dictionary<string, ZipArchiveEntry> entries;
    private readonly Dictionary<string, byte[]?> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly GlbLimits limits;
    private long inflated;

    public PenumbraPackage.Contents Contents { get; }
    public GlbDefaultFiles Defaults { get; }
    public IReadOnlyList<GlbModel> Models { get; private set; }

    private GlbPackView(ZipArchive zip, Dictionary<string, ZipArchiveEntry> entries, PenumbraPackage.Contents contents,
                        GlbDefaultFiles defaults, GlbLimits limits)
    {
        this.zip = zip;
        this.entries = entries;
        this.limits = limits;
        Contents = contents;
        Defaults = defaults;
        Models = [];
    }

    public void Dispose() => zip.Dispose();

    /// <summary>
    /// Open <paramref name="packPath"/> and choose what it shows. Throws <see cref="GlbRefusal"/> (<c>not-a-pack</c>,
    /// <c>no-garment</c>, <c>race-not-covered</c>) when it can't be shown.
    /// </summary>
    /// <param name="race">The <c>--race</c> code ("c0101"), or null for c0201 / the lowest race shipped.</param>
    public static GlbPackView Open(string packPath, string? race, GlbLimits limits)
    {
        // A directory is an installed mod: PenumbraPackage would read it in place, junctions and all.
        if (Directory.Exists(packPath) || !File.Exists(packPath)) throw new GlbRefusal(GlbRefusal.NotAPack);

        ZipArchive zip;
        try { zip = ZipFile.OpenRead(packPath); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                      or NotSupportedException or ArgumentException)
        { throw new GlbRefusal(GlbRefusal.NotAPack); }

        try
        {
            Dictionary<string, ZipArchiveEntry> entries;
            // The central directory is read lazily: a malformed one throws here, not at OpenRead.
            try { entries = CheckEntries(zip, limits); }
            catch (InvalidDataException) { throw new GlbRefusal(GlbRefusal.NotAPack); }
            var contents = ReadContents(entries, limits);
            var defaults = GlbDefaultFiles.Resolve(contents);
            var view = new GlbPackView(zip, entries, contents, defaults, limits);
            view.Models = view.ChooseModels(race);
            return view;
        }
        catch
        {
            zip.Dispose();
            throw;
        }
    }

    /// <summary>Every entry by normalised name. Too many entries, or any name that could lead outside → not a pack.</summary>
    private static Dictionary<string, ZipArchiveEntry> CheckEntries(ZipArchive zip, GlbLimits limits)
    {
        if (zip.Entries.Count > limits.MaxEntries) throw new GlbRefusal(GlbRefusal.NotAPack);
        var result = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            var raw = e.FullName.Replace('\\', '/');
            if (raw.EndsWith('/')) continue;   // directory markers
            if (!ModPath.IsSafeRel(raw)) throw new GlbRefusal(GlbRefusal.NotAPack);
            var name = PenumbraPackage.Normalize(raw);
            // A repeated name: refused for a manifest; otherwise the last copy wins, as an extraction in order keeps it.
            if (result.ContainsKey(name) && IsManifest(name)) throw new GlbRefusal(GlbRefusal.NotAPack);
            result[name] = e;
        }
        return result;
    }

    private static bool IsManifest(string name)
        => !name.Contains('/')
        && (name.Equals("meta.json", StringComparison.OrdinalIgnoreCase)
            || name.Equals("default_mod.json", StringComparison.OrdinalIgnoreCase)
            || (name.StartsWith("group_", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)));

    /// <summary>The manifests, each read under <see cref="GlbLimits.MaxManifestBytes"/>, parsed by PenumbraPackage.</summary>
    private static PenumbraPackage.Contents ReadContents(Dictionary<string, ZipArchiveEntry> entries, GlbLimits limits)
    {
        var manifests = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var names = entries.Keys.Where(IsManifest).ToList();
        if (names.Count(n => n.StartsWith("group_", StringComparison.OrdinalIgnoreCase)) > limits.MaxGroupFiles)
            throw new GlbRefusal(GlbRefusal.NotAPack);
        long total = 0;
        foreach (var name in names)
        {
            // Each manifest under its own cap, and all of them under one total: a pack of padded group files can't
            // make the parse start from gigabytes.
            long cap = Math.Min(limits.MaxManifestBytes, limits.MaxManifestTotalBytes - total);
            manifests[name] = ReadCapped(entries[name], name, cap, limits, out long read)
                              ?? throw new GlbRefusal(GlbRefusal.NotAPack);
            total += read;
        }
        if (!manifests.ContainsKey("meta.json")) throw new GlbRefusal(GlbRefusal.NotAPack);
        try
        {
            return PenumbraPackage.ReadManifests("pack.pmp", manifests,
                                                 entries.ToDictionary(e => e.Key, e => e.Value.Length, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or GlbRefusal))
        {
            // Whatever a hostile manifest makes the parser throw (bad JSON, duplicate keys, odd numbers) is "not a pack".
            throw new GlbRefusal(GlbRefusal.NotAPack);
        }
    }

    /// <summary>
    /// An entry's bytes, or null when it declares or inflates past <paramref name="cap"/> or can't be read.
    /// <paramref name="read"/> is how many bytes were inflated, kept or not. The declared size is checked first, but an
    /// entry can inflate past what it declares: the <c>total &gt; cap</c> stop below is what bounds it.
    /// </summary>
    private static byte[]? ReadCapped(ZipArchiveEntry entry, string name, long cap, GlbLimits limits, out long read)
    {
        read = 0;
        if (entry.Length > cap) return null;
        try
        {
            using var src = entry.Open();
            using var mem = new MemoryStream(entry.Length is > 0 and < int.MaxValue ? (int)Math.Min(entry.Length, cap) : 0);
            var buf = new byte[81920];
            long total = 0;
            int n;
            while ((n = src.Read(buf, 0, (int)Math.Min(buf.Length, cap + 1 - total))) > 0)
            {
                total += n;
                read = total;
                if (total > cap)
                {
                    limits.BytesRead?.Invoke(name, total);
                    return null;
                }
                mem.Write(buf, 0, n);
            }
            limits.BytesRead?.Invoke(name, total);
            return mem.ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { return null; }
    }

    /// <summary>
    /// The bytes the default options serve at <paramref name="gamePath"/>, or null when the pack doesn't ship it, a swap
    /// claims it, its manifest value could lead outside the pack, or it is over the entry cap.
    /// </summary>
    /// <param name="keep">Cache the bytes for the rest of the run (materials and textures, read again across models);
    /// false for a model, read once.</param>
    public byte[]? ReadGameFile(string gamePath, bool keep = true)
    {
        var entry = Defaults.EntryOf(gamePath);
        if (entry == null || !ModPath.IsSafeRel(entry)) return null;
        var name = PenumbraPackage.Normalize(entry);
        if (cache.TryGetValue(name, out var hit)) return hit;
        if (!entries.TryGetValue(name, out var e)) return null;
        // The whole run's inflate allowance: a pack of zero-filled entries can't make it inflate without end.
        long left = limits.MaxInflatedBytes - inflated;
        if (left <= 0 || e.Length > left) return Remember(name, null, keep);
        var bytes = ReadCapped(e, name, Math.Min(limits.MaxEntryBytes, left), limits, out long read);
        inflated += read;
        return Remember(name, bytes, keep);
    }

    private byte[]? Remember(string name, byte[]? bytes, bool keep)
    {
        if (keep) cache[name] = bytes;
        return bytes;
    }

    /// <summary>Whether the default options serve a readable-looking entry at <paramref name="gamePath"/>.</summary>
    public bool Ships(string gamePath)
        => Defaults.EntryOf(gamePath) is { } entry && ModPath.IsSafeRel(entry)
        && entries.ContainsKey(PenumbraPackage.Normalize(entry));

    /// <summary>
    /// One model per slot. The race is <paramref name="race"/>, else c0201 when a garment model ships at exactly c0201,
    /// else the lowest race code shipped. Per slot, the lowest set that draws that race wins: at the race itself, else
    /// down the game's race fallback — a fallback step stops at a race path the default options claim without shipping
    /// (a swap), since the game serves the swap there. Set 0000 is the game's smallclothes, which body mods replace:
    /// never a garment, so a body mod is <c>no-garment</c>. Several items in one slot would draw on top of each other.
    /// </summary>
    private List<GlbModel> ChooseModels(string? race)
    {
        var shipped = new List<GlbModel>();
        foreach (var path in Defaults.Files.Keys.Where(Ships).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            if (GarmentModel.Match(path) is { Success: true } m && m.Groups["set"].Value != "0000")
                shipped.Add(new GlbModel(path.ToLowerInvariant(), m.Groups["type"].Value.ToLowerInvariant(),
                                         (m.Groups["k"].Value + m.Groups["set"].Value).ToLowerInvariant(),
                                         m.Groups["slot"].Value.ToLowerInvariant(), m.Groups["race"].Value));
        if (shipped.Count == 0) throw new GlbRefusal(GlbRefusal.NoGarment);

        string code = race != null ? race[1..]
            : shipped.Any(s => s.RaceCode == "0201") ? "0201"
            : shipped.Select(s => s.RaceCode).Order(StringComparer.Ordinal).First();

        GlbModel? Draw(IGrouping<string, GlbModel> item)
        {
            var byRace = item.GroupBy(s => s.RaceCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var any = item.First();
            bool Claimed(string rc) => Defaults.Files.ContainsKey($"chara/{any.Kind}/{any.SetTag}/model/c{rc}{any.SetTag}_{any.Slot}.mdl");
            if (byRace.TryGetValue(code, out var exact)) return exact;
            if (Claimed(code)) return null;
            for (int n = ModelRace.Index(code) is { } i ? ModelRace.Fallback(i) : 0; n > 0; n = ModelRace.Fallback(n))
            {
                string rc = $"{n:D2}01";
                if (byRace.TryGetValue(rc, out var fallback)) return fallback;
                if (Claimed(rc)) return null;
            }
            return null;
        }

        var chosen = new List<GlbModel>();
        foreach (var slot in shipped.GroupBy(s => (s.Kind, s.Slot)).OrderBy(g => g.Key.Kind, StringComparer.Ordinal)
                                    .ThenBy(g => g.Key.Slot, StringComparer.Ordinal))
            foreach (var item in slot.GroupBy(s => s.SetTag).OrderBy(g => g.Key, StringComparer.Ordinal))
                if (Draw(item) is { } model) { chosen.Add(model); break; }
        if (chosen.Count == 0) throw new GlbRefusal(GlbRefusal.RaceNotCovered);
        return chosen.Take(limits.MaxModels).ToList();
    }

    /// <summary>
    /// The game path a model's material name resolves to, or null when it names no gear material. A full
    /// <c>chara/…</c> name is used as it is. A short <c>/mt_c0201e6255_top_a.mtrl</c> goes to its set's
    /// <c>material/vNNNN/</c> folder: the default-option IMC entry's material id for the item's governing variant when the
    /// pack writes one and ships the file there, else the lowest folder the pack ships the file in.
    /// </summary>
    public string? MaterialPath(GlbModel model, string materialName, ContentImcEdits? edits)
    {
        var name = materialName.Replace('\\', '/');
        if (name.StartsWith("chara/", StringComparison.OrdinalIgnoreCase)) return name.ToLowerInvariant();
        var leaf = name.TrimStart('/');
        if (GearMaterial.Match(leaf) is not { Success: true } m) return null;
        string tag = (m.Groups["k"].Value + m.Groups["set"].Value).ToLowerInvariant();
        string folder = $"chara/{(tag[0] == 'a' ? "accessory" : "equipment")}/{tag}/material";
        string At(int v) => $"{folder}/v{v:D4}/{leaf}".ToLowerInvariant();

        if (edits != null && ContentImcEdits.ItemOf(model.GamePath) is { } item && edits.Names(item))
        {
            int governing = edits.GoverningVariant(item);
            var entry = Defaults.Imc.FirstOrDefault(i =>
                i.PrimaryId == item.SetId && i.Variant == governing
                && (item.Kind == 'e' ? "Equipment" : "Accessory").Equals(i.ObjectType, StringComparison.OrdinalIgnoreCase)
                && string.Equals(ContentSlot.LabelForEquipSlot(i.EquipSlot), item.SlotLabel, StringComparison.Ordinal));
            if (entry is { MaterialId: > 0 } && Ships(At(entry.MaterialId))) return At(entry.MaterialId);
        }

        int? lowest = null;
        foreach (var path in Defaults.Files.Keys)
            if (VariantFolder.Match(path) is { Success: true } v
                && v.Groups["tag"].Value.Equals(tag, StringComparison.OrdinalIgnoreCase)
                && v.Groups["leaf"].Value.Equals(leaf, StringComparison.OrdinalIgnoreCase)
                && Ships(path) && int.TryParse(v.Groups["v"].Value, out int n))
                lowest = lowest is { } l ? Math.Min(l, n) : n;
        return lowest is { } low ? At(low) : At(1);
    }
}
