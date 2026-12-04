using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Proteus.Services.VariantRepointPlan;

namespace Proteus.Services;

/// <summary>
/// The "Gear variants" plan for one mod folder with no game running: Refit's <c>--variant-repoint</c> on a .pmp's
/// manifests. It reuses <see cref="VariantRepointPlan"/>'s policy as it stands (<see cref="VariantRepointPlan.Candidates"/>,
/// <see cref="VariantRepointPlan.TargetFolders"/>, <see cref="VariantRepointPlan.WriteFor"/>), with stand-ins for what only
/// the game knows:
/// <list type="bullet">
/// <item>"worn" is every item whose model the mod redirects, each covering every variant the game's IMC lists;</item>
/// <item>the collection's IMC is the game's own entries (no other mod is in play);</item>
/// <item>a material path resolves into the mod when any of its containers redirects it, else to the game's file.</item>
/// </list>
/// Reconcile and declines are the caller's, before this runs. Writes nothing.
/// </summary>
internal static class VariantRepointOffline
{
    /// <summary>The offline-only reason for an item whose sources sit in a container a write by name can't single out.</summary>
    public const string DuplicateOptions = "duplicate-options";

    private static readonly Regex ModelRe = new(
        @"^chara/(?:equipment|accessory)/(?<tag>[ea]\d{4})/model/c\d{4}\k<tag>_(?<suffix>[a-z]{3})\.mdl$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// One synthetic worn piece per item whose model the mod redirects: the ordinal-first such model game path, drawn from
    /// a file inside the mod (a fixed name: only the folder matters, and nothing the pack names is used as a path).
    /// </summary>
    public static List<WornItem> ItemsOf(string modRoot, IEnumerable<string> gamePaths)
    {
        var first = new SortedDictionary<string, (Item Item, string Path)>(StringComparer.Ordinal);
        foreach (var raw in gamePaths.Select(p => p.Replace('\\', '/')).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (ModelRe.Match(raw) is not { Success: true } m || !int.TryParse(m.Groups["tag"].Value[1..], out int set)) continue;
            if (ItemFor(m.Groups["suffix"].Value, set) is not { } item || item.Kind != char.ToLowerInvariant(m.Groups["tag"].Value[0]))
                continue;
            if (!first.ContainsKey(item.Key)) first[item.Key] = (item, raw.ToLowerInvariant());
        }
        var model = Path.Combine(modRoot, "model.mdl");
        return first.Values.Select(x => new WornItem(x.Item, 0, x.Path, model)).ToList();
    }

    /// <summary>What each requested material path resolves to: into the mod when it redirects it anywhere, else the game's.</summary>
    public static Dictionary<string, string?> Resolve(string modRoot, IReadOnlyList<PenumbraModMeta.ContainerRedirect> redirects,
                                                      IEnumerable<string> requests)
        => requests.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(r => r,
               r => (string?)(redirects.Any(x => PenumbraModMeta.SameFile(x.GamePath, r)) ? Path.Combine(modRoot, "material.mtrl") : r),
               StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The copies to write, and every item left with its reason (<see cref="VariantRepointPlan.ReasonName"/>'s words, or
    /// <see cref="DuplicateOptions"/>). An item that needs nothing is in neither list.
    /// </summary>
    public static (List<ItemWrite> Writes, List<(string Item, string Reason)> Left) Plan(string modRoot, Inputs inp)
    {
        var redirects = inp.RedirectsOf(modRoot);
        var models = PenumbraModMeta.IsLegacyFolder(modRoot) ? LegacyGamePaths(modRoot) : redirects.Select(r => r.GamePath);
        var (candidates, leftWorn) = Candidates(ItemsOf(modRoot, models), inp);
        var left = leftWorn.Select(l => (l.Item, ReasonName(l.Reason))).ToList();
        var effective = new Dictionary<PenumbraMetaImc.Key, ImcEntry>();   // the game's own entries only
        var resolved = Resolve(modRoot, redirects, ResolveRequests(candidates, effective));
        var ambiguous = PenumbraModMeta.AmbiguousContainers(modRoot);
        var writes = new List<ItemWrite>();
        foreach (var c in candidates)
        {
            if (WriteFor(c, TargetFolders(c, effective, resolved, inp)) is not { } write) continue;
            if (c.Declined) left.Add((c.Item.Label, ReasonName(RepointReason.Declined)));
            else if (c.Sources.Any(s => ambiguous.Any(a => a.SameAs(s.Container)))) left.Add((c.Item.Label, DuplicateOptions));
            else writes.Add(write);
        }
        return (writes, left);
    }

    /// <summary>
    /// The game paths a v3 folder's <c>default_mod.json</c> and <c>group_*.json</c> redirect, so its items are found (and
    /// left <c>legacy-mod</c>, as in game). Unreadable files add nothing.
    /// </summary>
    private static List<string> LegacyGamePaths(string modRoot)
    {
        var found = new List<string>();
        void Add(JsonElement owner)
        {
            if (owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty("Files", out var f) && f.ValueKind == JsonValueKind.Object)
                found.AddRange(f.EnumerateObject().Select(p => p.Name));
        }
        var files = new List<string> { Path.Combine(modRoot, "default_mod.json") };
        try { files.AddRange(Directory.EnumerateFiles(modRoot, "group_*.json")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        foreach (var file in files)
        {
            try
            {
                if (!File.Exists(file)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                Add(doc.RootElement);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("Options", out var opts)
                    && opts.ValueKind == JsonValueKind.Array)
                    foreach (var o in opts.EnumerateArray()) Add(o);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return found;
    }
}
