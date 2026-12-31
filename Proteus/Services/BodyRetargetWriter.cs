using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CheapLoc;

namespace Proteus.Services;

/// <summary>
/// Puts a finished retarget into the outfit's own mod: as a new option of a group Proteus owns, or as one more option
/// of a single-choice group the author wrote (their size group, where a new size naturally belongs).
/// <para/>
/// The author's own files are never touched, which is what makes this safe to do to somebody else's mod and is the one
/// real advantage it has over the brush: there is no backup to keep, no ordering to negotiate with the other features
/// that back the same file up, and undo is a deletion rather than a restore.
/// </summary>
internal static class BodyRetargetWriter
{
    /// <summary>The folder inside the mod that holds every retargeted model, one subfolder per option.</summary>
    public const string Subfolder = "Body Retarget";

    /// <summary>
    /// Whether a file an option publishes is one THIS writer put there.
    /// <para/>
    /// Undo deletes the files of the option it removes, which was safe while a refit option named nothing but the
    /// models Proteus wrote. It no longer is: a refit also carries the material, the textures and the other races'
    /// models of the option it was cut from — the AUTHOR's files, still named by the author's own option — and
    /// deleting those would break their mod for every size, permanently, to undo one refit. Everything this writer
    /// creates goes under <see cref="Subfolder"/>, and nothing outside it may ever be removed.
    /// </summary>
    /// A file an option names is the author's to write, so a name that merely STARTS with the folder
    /// (<c>Body Retarget/../../x</c>) is not ours either (<see cref="ModPath"/>).
    private static bool Ours(string rel)
        => ModPath.IsSafeRel(rel.Replace('\\', '/').TrimStart('/'))
           && rel.Replace('\\', '/').TrimStart('/')
                 .StartsWith(Subfolder + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="rel"/> is a file this writer made (under <see cref="Subfolder"/>), never the
    /// author's.</summary>
    internal static bool IsOwnFile(string rel) => Ours(rel);

    /// <summary>
    /// Which option of <paramref name="group"/> publishes <paramref name="modelRel"/> — the option a refit of that
    /// model was cut from, whose other files it therefore has to carry. Null when the model comes from anywhere else:
    /// the mod's default files, another group, or the game itself, none of which a save here switches off.
    /// <para/>
    /// Both paths are normalised before they are compared, and that is the whole difficulty: Penumbra writes an
    /// author's manifest with backslashes (<c>chest size\small\chara\…</c>) while this writer and the panel use
    /// forward slashes, so a literal comparison matches only the options Proteus wrote itself — never an author's,
    /// which is the only kind that matters here.
    /// </summary>
    internal static string? OptionOfFile(IEnumerable<PenumbraModMeta.Redirect> redirects, string modelRel,
                                         string group)
        => SourceOfFile(redirects, modelRel, group) is { } source ? source[(source.IndexOf(" / ", StringComparison.Ordinal) + 3)..]
                                                                  : null;

    /// <summary>
    /// The same option as <see cref="OptionOfFile"/>, as the mod spells the whole of it ("Group / Option") — what a
    /// refit for a picked race reads that option's extra skeleton by, and has to match the save's choice exactly.
    /// </summary>
    internal static string? SourceOfFile(IEnumerable<PenumbraModMeta.Redirect> redirects, string modelRel, string group)
    {
        string want = MeshVolumeService.Rel(modelRel);
        foreach (var redirect in redirects)
        {
            if (!string.Equals(MeshVolumeService.Rel(redirect.File), want, StringComparison.OrdinalIgnoreCase))
                continue;
            int split = redirect.Source.IndexOf(" / ", StringComparison.Ordinal);
            if (split < 0) continue;                                    // the default files: no option to replace
            if (!string.Equals(redirect.Source[..split], group, StringComparison.OrdinalIgnoreCase)) continue;
            return redirect.Source;
        }
        return null;
    }

    /// <summary>The record, beside the mod's other Proteus state.</summary>
    public const string RecordFile = "bodyretarget.json";

    /// <summary>
    /// The option that means "leave this model as its author shipped it".
    /// <para/>
    /// It carries NO files, deliberately. With it selected the group contributes nothing, so whatever the mod already
    /// does for that game path — its default data, or another group's option — applies unchanged. Copying the author's
    /// file into an option of ours would look equivalent and is not: it would freeze a copy that stops tracking the
    /// original, and undo would have something to put back rather than nothing.
    /// </summary>
    public const string OriginalOption = "Original";

    internal sealed class Record
    {
        /// <summary>The group Proteus made most recently. Kept for records written before each entry named its own.</summary>
        public string Group { get; set; } = "";
        public List<Entry> Options { get; set; } = [];

        /// <summary>The groups Proteus made itself — as opposed to the author's, which it only added options to.</summary>
        public IEnumerable<string> OwnGroups
            => Options.Where(e => !e.InAuthorGroup).Select(GroupOf)
                      .Append(Group).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

        /// <summary>The group an entry went into; an entry from before entries named one was in <see cref="Group"/>.</summary>
        public string GroupOf(Entry e) => e.Group.Length > 0 ? e.Group : Group;

        /// <summary>The own groups still holding an entry, other than <paramref name="group"/>.</summary>
        public IEnumerable<string> OwnGroupsExcept(string group)
            => Options.Where(e => !e.InAuthorGroup).Select(GroupOf)
                      .Where(g => g.Length > 0 && !string.Equals(g, group, StringComparison.OrdinalIgnoreCase))
                      .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    internal sealed class Entry
    {
        /// <summary>The group this option was saved into.</summary>
        public string Group { get; set; } = "";

        /// <summary>Saved into a group of the author's, which undo must leave standing, rather than one Proteus made.</summary>
        public bool InAuthorGroup { get; set; }

        public string Name { get; set; } = "";
        public string GamePath { get; set; } = "";
        public string File { get; set; } = "";
        public string BodyMod { get; set; } = "";
        public string From { get; set; } = "";
        public string To { get; set; } = "";

        /// <summary>
        /// Made by the automatic refit as gear went on, rather than by hand in the Body size tool — what undoing the
        /// automatic refit removes. False for every entry written before it was kept.
        /// </summary>
        public bool Auto { get; set; }

        /// <summary>
        /// Refitted from the game's own file rather than a mod's — what tells the mod a game item's refit is made in
        /// from one the Body size tool made to hold a modder's garment, both Proteus's and both nothing but refits. See
        /// <see cref="AutoRefitDecisions.IsGameGear"/>. False for every entry written before it was kept.
        /// </summary>
        public bool FromGame { get; set; }

        /// <summary>
        /// The body mod folder, and the file in it, of the size the refit was read as made on — what tells a refit made
        /// from another reading from this one, where <see cref="From"/> only names it for people. Null for every entry
        /// written before it was kept.
        /// </summary>
        public string? SourceDir { get; set; }

        /// <inheritdoc cref="SourceDir"/>
        public string? SourceRel { get; set; }

        /// <summary>
        /// The target body's file each part was refitted onto, by slot ("_top" → its chest's file). Null for every entry
        /// written before it was kept.
        /// </summary>
        public Dictionary<string, string>? Targets { get; set; }

        /// <summary>
        /// The body mod each of <see cref="Targets"/> went onto, by the same key, when they were not all one — a dress's
        /// chest on one body mod and its legs on another (see <see cref="AutoRefitPreference.BodyOf"/>). Null when they
        /// were all <see cref="BodyMod"/>, which is every refit of one body and every entry written before; left out of
        /// the file then, so such a record reads exactly as it always did.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? TargetBodies { get; set; }

        /// <summary>The body mod the part recorded under <paramref name="key"/> went onto.</summary>
        public string BodyOf(string key)
            => TargetBodies != null && TargetBodies.TryGetValue(key, out string? dir) ? dir : BodyMod;

        /// <summary>
        /// The other piece of its outfit the refit was kept outside (see <see cref="BodyRetarget.KeepOutfitOrder"/>), by
        /// the slot it is worn in: its file in the mod and the start of its content's hash, "rel|sha8" — so a jacket laid
        /// over one refit of its bra is told from one laid over another, even one remade in place. Null for a refit with
        /// none, and for every entry written before it was kept.
        /// </summary>
        public Dictionary<string, string>? Layers { get; set; }

        /// <summary>
        /// The seam the refit held where the author put it, shared with the other piece of a mod split at the waist (see
        /// <see cref="RefitCore.SeamKey"/>): "chest body|legs body|seam top", with "|dropped" when the hold was let go.
        /// Null when none applied, and for every entry written before; left out of the file then.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Seam { get; set; }

        /// <summary>
        /// The author's file the refit was cut from, inside the mod (safe relative, forward slashes) — what a forced refit
        /// of a worn own refit is remade from (#122). Null when unknown, and for every entry written before; left out of
        /// the file then.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? GarmentRel { get; set; }
    }

    /// <summary>Where a refit came from and went, as an entry records it (see <see cref="Entry.SourceDir"/>).</summary>
    /// <param name="Targets">The target body's file per slot refitted.</param>
    /// <param name="TargetBodies">The body each of those went onto, when not all one (see
    /// <see cref="Entry.TargetBodies"/>); null for one.</param>
    /// <param name="Seam">The seam held (see <see cref="Entry.Seam"/>); null for none.</param>
    /// <param name="GarmentRel">The author's file the refit was cut from (see <see cref="Entry.GarmentRel"/>); null when
    /// unknown.</param>
    internal sealed record Provenance(string SourceDir, string SourceRel, IReadOnlyDictionary<string, string> Targets,
                                      IReadOnlyDictionary<string, string>? TargetBodies = null, string? Seam = null,
                                      string? GarmentRel = null);

    /// <param name="Group">The group written.</param>
    /// <param name="Option">The option added.</param>
    /// <param name="Message">What to tell the user.</param>
    /// <param name="Notes">
    /// What the multi-choice rule decided about the refit's metadata, and why — an entry left to another option of
    /// the group, or kept though another option sets it differently; the same lines it writes to the log, for reading
    /// a report. Never shown to the user and never localized; the tests are its only reader today. Null for none.
    /// </param>
    /// <param name="Warning">Saved, but something about it needs the user: localized, to be shown. Null for none.</param>
    internal readonly record struct Outcome(bool Ok, string Group, string Option, string Message,
                                            IReadOnlyList<string>? Notes = null, string? Warning = null);

    /// <summary>
    /// Another group of this mod already replaces <paramref name="gamePath"/>, so the retarget group has to outrank it
    /// and the user should be told before they save rather than after.
    /// </summary>
    public static List<string> ClashingGroups(string modRoot, string gamePath, string ownGroup)
        => ClashingGroups(PenumbraModMeta.ReadAllRedirects(modRoot), gamePath, ownGroup);

    /// <inheritdoc cref="ClashingGroups(string, string, string)"/>
    /// <remarks>Over redirects already read, so a caller drawing every frame never re-parses the manifest.</remarks>
    public static List<string> ClashingGroups(IEnumerable<PenumbraModMeta.Redirect> redirects, string gamePath,
                                              string ownGroup)
    {
        var clashes = new List<string>();
        foreach (var r in redirects)
        {
            if (!string.Equals(r.GamePath, gamePath, StringComparison.OrdinalIgnoreCase)) continue;

            int split = r.Source.IndexOf(" / ", StringComparison.Ordinal);
            string group = split < 0 ? r.Source : r.Source[..split];
            if (group.Length == 0) continue;                                  // the mod's default data, not a group
            if (string.Equals(group, ownGroup, StringComparison.OrdinalIgnoreCase)) continue;
            if (!clashes.Contains(group, StringComparer.OrdinalIgnoreCase)) clashes.Add(group);
        }
        return clashes;
    }

    /// <summary>A group's or option's <c>Priority</c> as Penumbra reads it: a whole number, else 0.</summary>
    internal static int GroupPriority(JsonElement e)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("Priority", out var p) && p.ValueKind == JsonValueKind.Number
           && p.TryGetInt32(out int v) ? v : 0;

    /// <summary>
    /// Whether the group at <paramref name="index"/> in the mod's raw <c>Groups</c> array is applied before the one at
    /// <paramref name="otherIndex"/>, and so wins a path both claim: Penumbra walks the groups by priority, highest first,
    /// a tie going to the LATER one in the array (<c>Mod.GetData</c>; see <see cref="Outranking"/>).
    /// </summary>
    internal static bool AppliedBefore(int priority, int index, int otherPriority, int otherIndex)
        => priority > otherPriority || (priority == otherPriority && index > otherIndex);

    /// <summary>What may keep a refit saved into an author's group from showing: another group (<see cref="Option"/>
    /// null), or another option of the destination itself.</summary>
    internal readonly record struct Rival(string Group, string? Option);

    /// <summary>
    /// What in the mod comes before a refit saved into the author's group <paramref name="destination"/> for
    /// <paramref name="gamePath"/>, by Penumbra's own order — each of which, while it is on, is what the game draws there
    /// instead. Read only.
    /// <para/>
    /// Penumbra gives a path to the first container that claims it (<c>SubMod.AddContainerTo</c>: files, then file
    /// swaps, each with <c>TryAdd</c>), walking the groups by priority, highest first, a tie going to the LATER one in the
    /// array (<c>Mod.GetData</c>), and the default files last. Inside a multi-choice group, the ticked options by priority,
    /// a tie going to the EARLIER one (<c>MultiModGroup.AddData</c>) — and the refit's option, appended with none, is 0
    /// and last. A combining group gives one container of several (<c>CombiningModGroup.AddData</c>), so any of them
    /// counts. Conditions and metadata entries are not looked at.
    /// <para/>
    /// A group of ours keeps its priority while it still wins every path it publishes, and is raised above every other
    /// group only when one would win instead (<see cref="OwnGroupPriority"/>); it is not asked about here:
    /// <see cref="ClashingGroups(IEnumerable{PenumbraModMeta.Redirect}, string, string)"/> says what it outranks.
    /// </summary>
    /// <param name="groups">The mod's raw <c>Groups</c> array (<see cref="PenumbraModMeta.TryReadRawGroups"/>); null:
    /// unknown, and nothing is claimed.</param>
    /// <param name="cutFrom">The destination's option the refit is cut from, which the save unticks; null for none.</param>
    /// <param name="saving">The options the save writes: a size saved before is the refit itself, never its rival.</param>
    internal static List<Rival> Outranking(IReadOnlyList<JsonElement>? groups, string gamePath, string destination,
                                           string? cutFrom, IReadOnlyCollection<string>? saving = null)
    {
        var rivals = new List<Rival>();
        if (groups == null) return rivals;
        int at = -1;
        for (int i = 0; i < groups.Count && at < 0; i++)
            if (string.Equals(NameOf(groups[i]), destination, StringComparison.OrdinalIgnoreCase)) at = i;
        if (at < 0) return rivals;
        int priority = GroupPriority(groups[at]);

        for (int i = 0; i < groups.Count; i++)
        {
            if (i == at) continue;
            var g = groups[i];
            if (string.Equals(TypeOf(g), "Imc", StringComparison.OrdinalIgnoreCase)) continue;
            if (AppliedBefore(GroupPriority(g), i, priority, at) && Containers(g).Any(c => Claims(c, gamePath)))
                rivals.Add(new Rival(NameOf(g) ?? "", null));
        }

        // One choice of a single-choice group is on at a time, and the refit's is the one the save ticks. In a list the
        // refit's option is 0, and appended last — or, saved before, replaced where it stands, and a sibling after it at
        // 0 comes after it.
        if (string.Equals(TypeOf(groups[at]), "Multi", StringComparison.OrdinalIgnoreCase)
            && groups[at].TryGetProperty("Options", out var options) && options.ValueKind == JsonValueKind.Array)
        {
            var list = options.EnumerateArray().ToList();
            bool Saving(string? name) => name != null && saving?.Contains(name, StringComparer.OrdinalIgnoreCase) == true;
            int refitAt = list.FindIndex(o => Saving(NameOf(o)));
            if (refitAt < 0) refitAt = list.Count;
            for (int i = 0; i < list.Count; i++)
            {
                string? name = NameOf(list[i]);
                if (name == null || Saving(name) || string.Equals(name, cutFrom, StringComparison.OrdinalIgnoreCase)) continue;
                int p = GroupPriority(list[i]);
                if ((p > 0 || (p == 0 && i < refitAt)) && Claims(list[i], gamePath)) rivals.Add(new Rival(destination, name));
            }
        }
        return rivals;
    }

    private static string? NameOf(JsonElement e)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String
            ? n.GetString() : null;

    private static string? TypeOf(JsonElement e)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("Type", out var t) && t.ValueKind == JsonValueKind.String
            ? t.GetString() : null;

    /// <summary>A group's containers: its options, and a combining group's containers.</summary>
    private static IEnumerable<JsonElement> Containers(JsonElement g)
    {
        if (g.ValueKind != JsonValueKind.Object) yield break;
        foreach (string list in new[] { "Options", "Containers" })
            if (g.TryGetProperty(list, out var items) && items.ValueKind == JsonValueKind.Array)
                foreach (var c in items.EnumerateArray())
                    yield return c;
    }

    /// <summary>Whether a container redirects or swaps <paramref name="path"/> (slashes and case ignored).</summary>
    private static bool Claims(JsonElement container, string path)
    {
        path = path.Replace('\\', '/');
        foreach (string map in new[] { "Files", "FileSwaps" })
            if (container.ValueKind == JsonValueKind.Object && container.TryGetProperty(map, out var m)
                && m.ValueKind == JsonValueKind.Object
                && m.EnumerateObject().Any(f => string.Equals(f.Name.Replace('\\', '/'), path, StringComparison.OrdinalIgnoreCase)))
                return true;
        return false;
    }

    /// <summary>
    /// The priority to write one of OUR groups at (#142), from the same raw <c>Groups</c> snapshot the write reads: its
    /// own priority (a whole number of at least 1) is kept while it still wins every game path it publishes — the final
    /// options' files, and the swaps our options already carry — against every other non-Imc group claiming one, by
    /// Penumbra's order (<see cref="AppliedBefore"/>). Otherwise, or for a new group, one above every other group (at
    /// least 1). Recomputing from the maximum of ALL groups counted this group too and raised it on every save.
    /// </summary>
    internal static int OwnGroupPriority(IReadOnlyList<JsonElement> raw, string groupName,
                                         IReadOnlyList<PenumbraModMeta.FileOption> final)
    {
        int at = -1, othersMax = -1;
        for (int i = 0; i < raw.Count; i++)
        {
            if (at < 0 && string.Equals(NameOf(raw[i]), groupName, StringComparison.OrdinalIgnoreCase)) { at = i; continue; }
            othersMax = Math.Max(othersMax, GroupPriority(raw[i]));
        }
        int raise = Math.Max(othersMax + 1, 1);
        if (at < 0) return raise;
        if (!(raw[at].TryGetProperty("Priority", out var pp) && pp.ValueKind == JsonValueKind.Number
              && pp.TryGetInt32(out int p) && p >= 1))
            return raise;

        var published = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = final.Select(o => o.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var o in final)
            foreach (var key in o.Files.Keys) published.Add(key.Replace('\\', '/'));
        foreach (var old in Containers(raw[at]))
            if (NameOf(old) is { } n && names.Contains(n)
                && old.TryGetProperty("FileSwaps", out var swaps) && swaps.ValueKind == JsonValueKind.Object)
                foreach (var s in swaps.EnumerateObject()) published.Add(s.Name.Replace('\\', '/'));

        for (int j = 0; j < raw.Count; j++)
        {
            if (j == at || string.Equals(TypeOf(raw[j]), "Imc", StringComparison.OrdinalIgnoreCase)) continue;
            if (AppliedBefore(p, at, GroupPriority(raw[j]), j)) continue;
            if (Containers(raw[j]).Any(c => published.Any(path => Claims(c, path)))) return raise;
        }
        return p;
    }

    /// <summary>One refitted size to save: the option it becomes, its model, and the size it was refitted onto.</summary>
    /// <param name="Layers">The other piece of its outfit it was kept outside (see <see cref="Entry.Layers"/>); null
    /// for none.</param>
    /// <param name="Materials">Material files the model draws that the option must publish beside it — the new body's
    /// smallclothes (see <see cref="BodyRetarget.ReadySmallclothes"/>); null for none.</param>
    internal readonly record struct Refit(string Option, byte[] Model, string To,
                                          IReadOnlyDictionary<string, string>? Layers = null,
                                          IReadOnlyList<BodyRetarget.PublishedMaterial>? Materials = null);

    /// <summary>
    /// Write <paramref name="model"/> into the mod as <paramref name="optionName"/> of <paramref name="groupName"/>,
    /// adding the group if it is not there and replacing the option if it is.
    /// </summary>
    public static Outcome Save(string modRoot, string groupName, string optionName, string gamePath, byte[] model,
                               string bodyMod, string from, string to)
        => Save(modRoot, groupName, gamePath, bodyMod, from, [new Refit(optionName, model, to)]);

    /// <summary>
    /// Whether the mod gives <paramref name="gamePath"/> a model of the author's own — some redirect of it that points
    /// at a file other than one a refit saved (per <paramref name="record"/>). A size this tool saved there earlier is
    /// not the author's, and must not count as one.
    /// </summary>
    public static bool AuthorProvides(IEnumerable<PenumbraModMeta.Redirect> redirects, Record? record, string gamePath)
    {
        static string Norm(string file) => file.Replace('\\', '/').Trim('/');
        var ours = (record?.Options ?? []).Select(e => Norm(e.File)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return redirects.Any(r => string.Equals(r.GamePath, gamePath, StringComparison.OrdinalIgnoreCase)
                                  && !ours.Contains(Norm(r.File)));
    }

    /// <summary>
    /// What a manipulation is ABOUT: its type and every field of it but the value it sets, names sorted. Two entries
    /// with the same key edit the same thing, so an option carries one of them.
    /// <para/>
    /// Not the entry's text: Penumbra rewrites a manifest in its own shape — fields reordered, an Eqdp's
    /// <c>ShiftedEntry</c> dropped — so an entry this tool wrote reads back as different text from the one it would
    /// write now, and a text comparison kept both.
    /// </summary>
    internal static string ManipulationKey(object manipulation)
    {
        var e = manipulation is JsonElement j ? j : JsonSerializer.SerializeToElement(manipulation);
        if (e.ValueKind != JsonValueKind.Object) return e.GetRawText();

        string type = e.TryGetProperty("Type", out var t) ? t.ToString() : "";
        if (!e.TryGetProperty("Manipulation", out var body) || body.ValueKind != JsonValueKind.Object)
            return type + "|" + e.GetRawText();

        var fields = body.EnumerateObject()
                         .Where(p => p.Name is not ("Entry" or "ShiftedEntry"))
                         .OrderBy(p => p.Name, StringComparer.Ordinal)
                         .Select(p => p.Name + "=" + p.Value.ToString());
        return type + "|" + string.Join("|", fields);
    }

    /// <summary>
    /// What a manipulation SETS: its <c>Entry</c>, the one field <see cref="ManipulationKey"/> leaves out — null when
    /// it has none. <c>ShiftedEntry</c> is derived from it and dropped when Penumbra rewrites a manifest, so it is not
    /// consulted.
    /// </summary>
    internal static System.Text.Json.Nodes.JsonNode? ManipulationValue(object manipulation)
    {
        var e = manipulation is JsonElement j ? j : JsonSerializer.SerializeToElement(manipulation);
        return e.ValueKind == JsonValueKind.Object
               && e.TryGetProperty("Manipulation", out var body) && body.ValueKind == JsonValueKind.Object
               && body.TryGetProperty("Entry", out var entry)
            ? System.Text.Json.Nodes.JsonNode.Parse(entry.GetRawText())
            : null;
    }

    /// <summary>
    /// Whether two entries of the same <see cref="ManipulationKey"/> set the same value. Compared as JSON structure, so
    /// an Imc's fields in another order are the same value; one that leaves a zero field out is not (a known limit:
    /// it reads as a difference). Only ever asked of entries read from a manifest.
    /// </summary>
    internal static bool SameValue(object a, object b)
        => System.Text.Json.Nodes.JsonNode.DeepEquals(ManipulationValue(a), ManipulationValue(b));

    /// <summary>
    /// Whether <paramref name="groupName"/> is a group of the author's that a save would add options to, rather than
    /// one Proteus made (or would make) itself: it exists, and no save of ours created it.
    /// </summary>
    public static bool IsAuthorGroup(string modRoot, string groupName)
    {
        bool exists = (PenumbraModMeta.TryReadGroups(modRoot) ?? [])
            .Any(g => string.Equals(g.Name, groupName, StringComparison.OrdinalIgnoreCase));
        bool ours = ReadRecord(modRoot)?.OwnGroups.Contains(groupName, StringComparer.OrdinalIgnoreCase) ?? false;
        return exists && !ours;
    }

    /// <inheritdoc cref="IsAuthorGroup(string, string)"/>
    /// <remarks>Over a raw <c>Groups</c> snapshot already read for a write.</remarks>
    internal static bool IsAuthorGroup(IReadOnlyList<JsonElement> raw, string modRoot, string groupName)
    {
        bool exists = raw.Any(g => string.Equals(NameOf(g), groupName, StringComparison.OrdinalIgnoreCase));
        bool ours = ReadRecord(modRoot)?.OwnGroups.Contains(groupName, StringComparer.OrdinalIgnoreCase) ?? false;
        return exists && !ours;
    }

    private static List<PenumbraModMeta.FileOption>? FileOptionsIn(IReadOnlyList<JsonElement> raw, string groupName)
        => raw.FirstOrDefault(g => string.Equals(NameOf(g), groupName, StringComparison.OrdinalIgnoreCase)) is
           { ValueKind: JsonValueKind.Object } group ? PenumbraModMeta.FileOptionsOf(group) : null;

    /// <summary>
    /// Write every refit into the mod as options of <paramref name="groupName"/> in one manifest write, adding the
    /// group if it is not there and replacing any option of the same name.
    /// <para/>
    /// One write rather than one per size: Penumbra reloads the mod each time its manifest changes, and a half-saved
    /// batch — three sizes of five, then a failure — is harder to reason about than all or nothing. The size set saves
    /// one size at a time all the same: each is cut from another of the author's sizes, whose files it carries, and its
    /// caller tells Penumbra once, at the end.
    /// </summary>
    /// <param name="fromOption">
    /// The option of <paramref name="groupName"/> the refitted model was read from, or null when it came from
    /// somewhere else — the default files, another group, or the game itself. Its other files and its metadata are
    /// copied into the refit, because switching the refit on switches it off. In a multi-choice group, an entry
    /// another option of the group sets differently is left to that option, and said so in <see cref="Outcome.Notes"/>.
    /// </param>
    /// <param name="manipulations">
    /// Metadata every refit's option carries besides its file, or null for none. A garment the game only ships for
    /// Midlander men, baked into a model of the wearer's own race (<see cref="RacialModelBake"/>), needs the EQDP entry
    /// that makes the game load that model at all — without it the file is written and never read.
    /// </param>
    /// <param name="auto">Saved by the automatic refit (see <see cref="Entry.Auto"/>).</param>
    /// <param name="fromGame">Refitted from the game's own file (see <see cref="Entry.FromGame"/>).</param>
    /// <param name="provenance">Where the refit came from and went (see <see cref="Entry.SourceDir"/>); null records none.</param>
    /// <param name="sourceFilesWin">
    /// A size made again from another of the author's options: what <paramref name="fromOption"/> gives replaces what
    /// the option carried at the same game path — the old source option's material, textures, other races' models —
    /// rather than only filling gaps. Never a refit of ours (another slot's, saved into this option) and never this
    /// refit's own path. A path only the OLD source option gave stays carried: which option that was is not recorded.
    /// Files only: the option's metadata keeps what an earlier save of it wrote above the source's, as always.
    /// </param>
    /// <param name="onFirstWrite">Called once, right after the first file (a material or a model) is written: from then on
    /// the mod differs on disk, even when the save fails afterwards.</param>
    /// <param name="garmentRel">The author's file the refit was cut from, for a save that records no other provenance — a
    /// size made by hand or by the size set (see <see cref="Entry.GarmentRel"/>). Alone, because the rest being absent is
    /// what tells those entries from the automatic refit's (see <see cref="OutfitPartners"/>).</param>
    /// <param name="retireBrushTo">
    /// Where the brush's backups go, outside the mod, when this save replaces files the brush edited: its record of them is
    /// retired with them (<see cref="MeshVolumeService.Retire"/>), so the brush's Undo can never put the old model back
    /// over the new one (#182). A save that would replace a brushed file another feature backed up too is refused before
    /// anything is written: that feature's Undo would do the same. Null leaves the brush alone, as it always was.
    /// </param>
    public static Outcome Save(string modRoot, string groupName, string gamePath, string bodyMod, string from,
                               IReadOnlyList<Refit> refits, string? fromOption = null,
                               IReadOnlyList<object>? manipulations = null, bool auto = false, bool fromGame = false,
                               Provenance? provenance = null, bool sourceFilesWin = false, Action? onFirstWrite = null,
                               string? retireBrushTo = null, string? garmentRel = null)
    {
        string names = string.Join(", ", refits.Select(r => r.Option));
        // The files this save replaced or deleted, so a batch that fails halfway retires only those.
        var replaced = new List<string>();
        void Wrote(string rel)
        {
            replaced.Add(rel);
            var first = onFirstWrite;
            onFirstWrite = null;
            first?.Invoke();
        }
        // The brush's entries for what was replaced, once the save is over, however it went.
        Outcome Retired(Outcome outcome)
        {
            if (retireBrushTo == null) return outcome;
            var brushed = replaced.Where(rel => MeshVolumeService.MayBePatched(modRoot, rel)).ToList();
            if (brushed.Count == 0) return outcome;
            var retired = MeshVolumeService.Retire(modRoot, brushed, retireBrushTo);
            if (retired.Done)
            {
                Plugin.Log?.Information("[Proteus] refit: {0} replaced; the brush's backups of them moved to {1}",
                                        string.Join(", ", brushed), retireBrushTo);
                return outcome;
            }
            Plugin.Log?.Warning("[Proteus] refit: the brush's record of {0} could not be retired ({1})",
                                string.Join(", ", brushed), retired.Code);
            string warning = string.Format(ProteusLoc.Localize("Parts.Retarget.Save.BrushNotRetired.Fmt",
                "\"{0}\" was made again, but the brush's backup of the old model could not be moved away. " +
                "Undoing the brush changes in this mod would bring the old model back."), names);
            return outcome.Ok ? outcome with { Warning = warning } : outcome with { Message = $"{outcome.Message} {warning}" };
        }
        lock (ModManifestLock.Gate)
        {
            try
            {
                if (refits.Count == 0)
                    return new Outcome(false, groupName, "", ProteusLoc.Localize("Parts.Retarget.Save.Nothing", "Nothing to save."));

                // The mod renamed or deleted in Penumbra since the refit began: writing would recreate its old folder,
                // which Penumbra no longer knows.
                if (!Directory.Exists(modRoot))
                    return new Outcome(false, groupName, names, string.Format(
                        ProteusLoc.Localize("Parts.Retarget.Save.ModGone.Fmt",
                            "\"{0}\" is no longer in Penumbra's mods: it was renamed or deleted there. Nothing was saved."),
                        Path.GetFileName(modRoot)));

                // One robust read of the groups (shared, retried; a held or unreadable manifest refuses the save): a
                // transient lock must never read as "no such group" and rewrite the group from nothing (#142).
                var raw = PenumbraModMeta.ReadRawGroupsForWrite(modRoot);
                bool author = IsAuthorGroup(raw, modRoot, groupName);
                var options = FileOptionsIn(raw, groupName) ?? [];

                // An author's option is never overwritten: only one this tool put there earlier may be replaced.
                if (author)
                {
                    var ours = ReadRecord(modRoot)?.Options
                                   .Where(e => e.InAuthorGroup && string.Equals(e.Group, groupName,
                                                                               StringComparison.OrdinalIgnoreCase))
                                   .Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)
                               ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var taken = refits.FirstOrDefault(r => !ours.Contains(r.Option)
                                                           && options.Any(o => string.Equals(o.Name, r.Option,
                                                                                             StringComparison.OrdinalIgnoreCase)));
                    if (taken.Option != null)
                        return new Outcome(false, groupName, names, string.Format(
                                           ProteusLoc.Localize("Parts.Retarget.Save.OptionTaken.Fmt",
                                               "\"{0}\" already has an option called \"{1}\" of its own. " +
                                               "Save the refit to another group."),
                                           groupName, taken.Option));
                }
                // Nor does the automatic refit ever save over a size made by hand: marked automatic, it would be the
                // automatic undo's to delete. Its callers pick a free name first (RefitCore.AutomaticName); this is what
                // holds should one not. Per piece: a hand-made size of another piece in the option is left as it is.
                if (auto && ReadRecord(modRoot) is { } made
                    && refits.FirstOrDefault(r => RefitCore.HeldByHand(made, groupName, r.Option, gamePath)) is { Option: not null } held)
                    return new Outcome(false, groupName, names, string.Format(
                                       ProteusLoc.Localize("Parts.Retarget.Save.OptionTaken.Fmt",
                                           "\"{0}\" already has an option called \"{1}\" of its own. " +
                                           "Save the refit to another group."),
                                       groupName, held.Option));
                // Paths every OTHER option already points at. A refit's file is named after its option, and an option
                // can be renamed in Penumbra afterwards while its file keeps the old name: the next refit whose option
                // has that name then wrote over the file the renamed option still points at, and both showed the model
                // saved last. An option of a name we are saving is not "other" — saving the same size twice replaces
                // it, file and all.
                var claimed = Claimed(raw, groupName, refits);

                // The option this was refitted from, when it is one of THIS group — the only case in which saving here
                // switches it off. Shared by FilesFor and ManipulationsFor so the two cannot drift apart again.
                var cutFrom = fromOption is { Length: > 0 }
                    ? options.FirstOrDefault(o => string.Equals(o.Name, fromOption, StringComparison.OrdinalIgnoreCase))
                    : default;

                // In a multi-choice group, an entry of the source that another option of the group sets DIFFERENTLY — a
                // "Hide bracelet" option beside the sizes, or a sibling variant never worn with it — is left to that
                // option rather than carried into a refit that would fight it: the refit goes in with no priority of its
                // own. The same entry with the same value is no conflict; sibling sizes repeat it. Not counting the
                // source itself, the options this save replaces, or the options this tool recorded here: an earlier
                // refit of ours carried the very same entry, and is not the author's to be in charge of.
                var leftTo = new Dictionary<string, string>(StringComparer.Ordinal);   // key -> the option it is left to
                if (cutFrom.Manipulations is { Count: > 0 } && PenumbraModMeta.IsMulti(modRoot, groupName))
                {
                    var record = ReadRecord(modRoot);
                    var ourNames = (record?.Options ?? [])
                        .Where(e => string.Equals(record!.GroupOf(e), groupName, StringComparison.OrdinalIgnoreCase))
                        .Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var other in options)
                    {
                        if (string.Equals(other.Name, cutFrom.Name, StringComparison.OrdinalIgnoreCase)
                            || refits.Any(r => string.Equals(r.Option, other.Name, StringComparison.OrdinalIgnoreCase))
                            || ourNames.Contains(other.Name))
                            continue;
                        foreach (var theirs in other.Manipulations ?? [])
                        {
                            string key = ManipulationKey(theirs);
                            if (cutFrom.Manipulations.FirstOrDefault(m => ManipulationKey(m) == key) is { } mine
                                && !SameValue(mine, theirs))
                                leftTo.TryAdd(key, other.Name);
                        }
                    }
                }
                var notes = new List<string>();

                var written = new List<(Refit Refit, string Rel)>();
                // Per refit, the material files it publishes beside its model: game path -> file in the mod.
                var materialFiles = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                var redirects = refits.Any(r => r.Materials is { Count: > 0 }) ? PenumbraModMeta.ReadAllRedirects(modRoot) : [];
                // Material copies an earlier save of an option published for its model, which this save replaces: their
                // files go once the manifest no longer names them, as undo's do.
                var stale = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                void DropStale()
                {
                    if (stale.Count == 0) return;
                    var published = Published(modRoot);
                    foreach (string rel in stale)
                        if (Deletable(rel, published))
                        {
                            DeleteQuietly(modRoot, rel);
                            replaced.Add(rel);
                        }
                }
                // Every place this save writes, checked before the first write: the option's folder (its manifest is the
                // author's to write) and the game path must name a place inside Body Retarget/ (ModPath). The throw is
                // caught below as a failed save, with nothing written.
                if (!ModPath.IsSafeRel(gamePath)) throw new UnsafeModPathException(gamePath);
                foreach (var r in refits)
                {
                    string f = FolderOf(options, r.Option) ?? Sanitise(r.Option);
                    if (!ModPath.IsSafeRel(f) || f.IndexOfAny(['/', '\\']) >= 0) throw new UnsafeModPathException(f);
                }
                // A brushed file about to be replaced must be one the brush can let go of, or nothing is written.
                if (retireBrushTo != null)
                {
                    var planned = new HashSet<string>(claimed, StringComparer.OrdinalIgnoreCase);
                    foreach (var r in refits)
                    {
                        string model = Free(planned, FolderOf(options, r.Option) ?? Sanitise(r.Option), TailOf(gamePath));
                        planned.Add(model.Replace('\\', '/'));
                        // With the materials an earlier save published for it, which this one replaces or drops.
                        var had = options.FirstOrDefault(o => string.Equals(o.Name, r.Option, StringComparison.OrdinalIgnoreCase));
                        var brushed = (had.Files ?? new Dictionary<string, string>())
                            .Where(f => IsPublishedMaterial(gamePath, f.Key, f.Value)).Select(f => f.Value).Prepend(model)
                            .Where(rel => MeshVolumeService.MayBePatched(modRoot, rel)).ToList();
                        if (brushed.Count == 0) continue;
                        var can = MeshVolumeService.Retire(modRoot, brushed, retireBrushTo, check: true);
                        if (can.Done) continue;
                        if (can.Code == MeshVolumeService.RecordUnreadable)
                            return new Outcome(false, groupName, names, string.Format(ProteusLoc.Localize(
                                "Parts.Retarget.Save.BrushRecordUnreadable.Fmt",
                                "\"{0}\" was not made again: the brush's record in this mod (Proteus/{1}) could not be read. " +
                                "Close any program using the mod's files, then try again."), r.Option, MeshVolumeService.RecordFile));
                        const string blocked = "blocked:";
                        return new Outcome(false, groupName, names, can.Code.StartsWith(blocked, StringComparison.Ordinal)
                            ? string.Format(ProteusLoc.Localize("Parts.Retarget.Save.BrushBlocked.Fmt",
                                  "\"{0}\" was changed by the brush and by {1}. Undo {1} first, then make it again."),
                                  r.Option, ModelBackupOrder.NameOf(can.Code[blocked.Length..]))
                            : string.Format(ProteusLoc.Localize("Parts.Retarget.Save.Failed.Fmt", "Could not save: {0}"), can.Code));
                    }
                }
                foreach (var refit0 in refits)
                {
                    var refit = refit0;
                    // The folder this option already uses, so a second slot saved into it lands beside the first.
                    string folder = FolderOf(options, refit.Option) ?? Sanitise(refit.Option);
                    if (refit.Materials is { Count: > 0 })
                        (refit, materialFiles[refit.Option]) = WriteMaterials(modRoot, groupName, gamePath, refit,
                                                                              folder, redirects, claimed, bodyMod, Wrote);
                    string rel = Free(claimed, folder, TailOf(gamePath));
                    claimed.Add(rel.Replace('\\', '/'));   // and two refits in one batch cannot collide either
                    string full = ModPath.Resolve(modRoot, rel.Replace('\\', '/'), within: Subfolder);
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    PenumbraModMeta.AtomicWrite(full, refit.Model);
                    Wrote(rel);
                    written.Add((refit, rel));
                }

                // What one refit's option publishes. Shared by both branches below, which write the same option into
                // two different places — the author's group through AddFileOptions, one of ours by rewriting the
                // whole group — and which drifted apart when only one of them carried anything over.
                Dictionary<string, string> FilesFor(Refit refit, string rel)
                {
                    var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        [gamePath] = rel.Replace('\\', '/'),
                    };

                    // Any other game path an earlier save of this same option wrote, so retargeting a mod's _top and
                    // then its _dwn leaves one option that covers both. Both writers replace an option outright.
                    var existing = options.FirstOrDefault(o => string.Equals(o.Name, refit.Option,
                                                                             StringComparison.OrdinalIgnoreCase));
                    // The materials this save publishes beside its model; one an earlier save of the option published
                    // is not carried — this save says afresh which the model draws, and under what names.
                    if (materialFiles.TryGetValue(refit.Option, out var own))
                        foreach (var (path, at) in own) files[path] = at;
                    if (existing.Files != null)
                        foreach (var (path, at) in existing.Files)
                        {
                            if (files.ContainsKey(path)) continue;
                            // Outside the mod: never carried, never ours to delete (ModPath).
                            if (!ModPath.IsSafeRel(at.Replace('\\', '/'))) continue;
                            if (IsPublishedMaterial(gamePath, path, at)) stale.Add(at);
                            else files[path] = at;
                        }

                    // And everything ELSE the option this was refitted from carried — its material, its textures, the
                    // other races' models. Most mods keep those in the default files or a required option and give a
                    // size option nothing but a model, in which case there is nothing here to copy. Some give every
                    // size its own, and there this matters: the group is single-select, so switching the refit ON
                    // switches the option it came from OFF, and without this the garment keeps its new shape and
                    // loses everything drawn on it.
                    //
                    // Only from an option of THIS group, which is exactly when that switching-off happens — see the
                    // fromOption parameter.
                    if (cutFrom.Files != null)
                        foreach (var (path, at) in cutFrom.Files)
                            if (ModPath.IsSafeRel(at.Replace('\\', '/'))   // one outside the mod is never carried
                                && (!files.TryGetValue(path, out var had)
                                    || (sourceFilesWin && !string.Equals(path, gamePath, StringComparison.OrdinalIgnoreCase)
                                        && !Ours(had))))
                                files[path] = at;

                    return files;
                }

                // The metadata the option carries, once each by what an entry is ABOUT, not by its text (see
                // ManipulationKey), the later source winning where two disagree:
                //   1. the option it was cut from — its EQP (a top's "show bracelet"), IMC, EQDP… stop applying the
                //      moment the refit switches it off, exactly as its files would (see FilesFor), less what another
                //      option of a multi-choice group sets differently (see leftTo);
                //   2. whatever an earlier save of this same option wrote — above the source, because the _dwn saved
                //      into an option after its _top passes no metadata of its own, and the source's entry for the
                //      same thing must not overwrite the racial-bake EQDP the _top save put there. Not filtered by
                //      leftTo: what an earlier save carried stays until the refit is undone and made again, as its
                //      files do;
                //   3. this save's own.
                List<object>? ManipulationsFor(Refit refit)
                {
                    var existing = options.FirstOrDefault(o => string.Equals(o.Name, refit.Option,
                                                                             StringComparison.OrdinalIgnoreCase));
                    var all = new List<object>();
                    var at = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var m in (cutFrom.Manipulations ?? []).Where(m => !leftTo.ContainsKey(ManipulationKey(m)))
                                                                   .Concat(existing.Manipulations ?? [])
                                                                   .Concat(manipulations ?? []))
                    {
                        string key = ManipulationKey(m);
                        if (at.TryGetValue(key, out int i)) all[i] = m;
                        else
                        {
                            at[key] = all.Count;
                            all.Add(m);
                        }
                    }

                    // Said only of what the option really ends up without: an entry left out of this save's carry can
                    // still be on it from an earlier save, or from this save's own.
                    foreach (var (key, other) in leftTo)
                        notes.Add(at.ContainsKey(key)
                            ? $"refit \"{refit.Option}\" in \"{groupName}\": kept {key}, which it sets itself; " +
                              $"\"{other}\" sets it differently from \"{cutFrom.Name}\""
                            : $"refit \"{refit.Option}\" in \"{groupName}\": left {key} to \"{other}\", which sets it " +
                              $"differently from \"{cutFrom.Name}\"");
                    return all.Count > 0 ? all : null;
                }

                // Logged as soon as the manifest is written — not before, when a save that then failed would be
                // described, nor only on full success, when a record write failing after it would leave an entry
                // Penumbra is already missing unexplained.
                void LogNotes()
                {
                    foreach (string note in notes) Plugin.Log?.Information("[Proteus] {0}", note);
                }
                IReadOnlyList<string>? Noted() => notes.Count > 0 ? notes : null;

                PenumbraModMeta.FileOption OptionFor(Refit refit, string rel)
                    => new(refit.Option, FilesFor(refit, rel), ManipulationsFor(refit));

                if (author)
                {
                    PenumbraModMeta.AddFileOptions(modRoot, groupName, written.Select(w => OptionFor(w.Refit, w.Rel))
                                                                              .ToList());
                    LogNotes();
                    DropStale();
                    foreach (var (refit, rel) in written)
                    {
                        WriteRecord(modRoot, groupName, true, refit.Option, gamePath, rel, bodyMod, from, refit.To, auto,
                                    provenance,
                                    fromGame, refit.Layers, garmentRel);
                        if (auto) RecordCarried(modRoot, groupName, refit.Option, fromOption, FilesFor(refit, rel));
                    }
                    return Retired(new Outcome(true, groupName, names, refits.Count == 1
                        ? string.Format(ProteusLoc.Localize("Parts.Retarget.Save.AddedOneToAuthor.Fmt",
                              "Saved as \"{0}\" in the \"{1}\" group. Choose it there in Penumbra to wear it."),
                              refits[0].Option, groupName)
                        : string.Format(ProteusLoc.Localize("Parts.Retarget.Save.AddedManyToAuthor.Fmt",
                              "Saved {0} sizes in the \"{1}\" group. Choose it there in Penumbra to wear it."),
                              refits.Count, groupName), Noted()));
                }

                // Rebuilt from what is there, so saving more sizes grows the group instead of replacing it, and
                // saving the same size twice replaces just that option — where it stands. Penumbra keeps a group's
                // choice by option POSITION: an option saved again moved to the end, and a player wearing "TBSE" of
                // "Original, TBSE, TBSE-X" was switched to TBSE-X when the legs were saved into TBSE after the top.
                var final = new List<PenumbraModMeta.FileOption>
                {
                    new(OriginalOption, new Dictionary<string, string>()),
                };
                foreach (var o in options)
                {
                    if (string.Equals(o.Name, OriginalOption, StringComparison.OrdinalIgnoreCase)) continue;
                    int again = written.FindIndex(w => string.Equals(w.Refit.Option, o.Name, StringComparison.OrdinalIgnoreCase));
                    final.Add(again >= 0 ? OptionFor(written[again].Refit, written[again].Rel) : o);
                }
                foreach (var (refit, rel) in written)
                    if (!options.Any(o => string.Equals(o.Name, refit.Option, StringComparison.OrdinalIgnoreCase)))
                        final.Add(OptionFor(refit, rel));
                // Selected by default: the size saved last, as before.
                int chosen = final.FindIndex(o => string.Equals(o.Name, written[^1].Refit.Option, StringComparison.OrdinalIgnoreCase));

                // Priority and place come from the snapshot this write reads: kept while the group still wins every path
                // it publishes, raised above every other group only when one would win instead. Recomputing from the max
                // of all groups counted this group too and raised it on every save (#142). The POSITION is where the
                // group already is, else appended (see the writer).
                PenumbraModMeta.WriteFileOptionGroup(modRoot, groupName, g => OwnGroupPriority(g, groupName, final),
                                                     final, chosen);
                LogNotes();
                DropStale();

                foreach (var (refit, rel) in written)
                {
                    WriteRecord(modRoot, groupName, false, refit.Option, gamePath, rel, bodyMod, from, refit.To, auto,
                                provenance,
                                fromGame, refit.Layers, garmentRel);
                    if (auto) RecordCarried(modRoot, groupName, refit.Option, fromOption, FilesFor(refit, rel));
                }

                return Retired(new Outcome(true, groupName, names, refits.Count == 1
                    ? string.Format(ProteusLoc.Localize("Parts.Retarget.Save.AddedOne.Fmt",
                          "Saved as \"{0}\" in the \"{1}\" group. Penumbra only picks a default for a mod it is " +
                          "adding for the first time, so choose the option there to see it."),
                          refits[0].Option, groupName)
                    : string.Format(ProteusLoc.Localize("Parts.Retarget.Save.AddedMany.Fmt",
                          "Saved {0} sizes in the \"{1}\" group. Penumbra only picks a default for a mod it is " +
                          "adding for the first time, so choose the option there to see it."),
                          refits.Count, groupName), Noted()));
            }
            catch (PenumbraModMeta.LegacyFolderException)
            {
                return new Outcome(false, groupName, names, ProteusLoc.Localize("Parts.Retarget.Save.Legacy",
                                   "This mod is still in Penumbra's old folder format, which Proteus will not edit. " +
                                   "Enable it in Penumbra once so Penumbra upgrades it, then come back."));
            }
            catch (Exception e)
            {
                return Retired(new Outcome(false, groupName, names, string.Format(
                    ProteusLoc.Localize("Parts.Retarget.Save.Failed.Fmt", "Could not save: {0}"), e.Message)));
            }
        }
    }

    /// <summary>
    /// Every file path the mod's options point at, less the options this save is replacing — the paths a save may not
    /// land on. Read from the manifest rather than from our own record, because the record holds the name an option had
    /// when we wrote it and the player may have renamed it since; the manifest is what the game actually reads.
    /// </summary>
    private static HashSet<string> Claimed(IReadOnlyList<JsonElement> raw, string groupName, IReadOnlyList<Refit> refits)
    {
        var mine = refits.Select(r => r.Option).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // The groups once (the save's own snapshot), then each one's options off the element already read.
        foreach (var group in raw)
            foreach (var option in (NameOf(group) is { } name ? PenumbraModMeta.FileOptionsOf(group) : null) ?? [])
            {
                bool replacing = string.Equals(NameOf(group), groupName, StringComparison.OrdinalIgnoreCase)
                              && mine.Contains(option.Name);
                if (replacing) continue;
                foreach (string at in option.Files.Values) claimed.Add(at.Replace('\\', '/'));
            }
        return claimed;
    }

    /// <summary>
    /// The folder under <see cref="Subfolder"/> that an option's files already sit in, or null when it has none there.
    /// An option keeps one folder for the life of it: saving a second slot into an option whose folder was numbered
    /// (see <see cref="Free"/>) must put the new file in that same folder, not start another.
    /// </summary>
    /// A "folder" that is not a plain name — a climb (<c>..</c>), a drive (<c>C:</c>) — is passed over: the manifest is the
    /// author's to write, and the refit must land under <see cref="Subfolder"/> (<see cref="ModPath"/>).
    internal static string? FolderOf(IReadOnlyList<PenumbraModMeta.FileOption> options, string option)
    {
        var existing = options.FirstOrDefault(o => string.Equals(o.Name, option, StringComparison.OrdinalIgnoreCase));
        foreach (string at in existing.Files?.Values ?? Enumerable.Empty<string>())
        {
            var parts = at.Replace('\\', '/').Split('/');
            if (parts.Length > 2 && string.Equals(parts[0], Subfolder, StringComparison.OrdinalIgnoreCase)
                && ModPath.IsSafeRel(parts[1]))
                return parts[1];
        }
        return null;
    }

    /// <summary>
    /// Where one refit's file goes: the option's own folder under <see cref="Subfolder"/>, with a number on the end if
    /// another option already holds that path. The OPTION's folder, not any deeper one — an option's files belong
    /// together, and the rest of the path is the game path, which the file has to keep.
    /// </summary>
    private static string Free(HashSet<string> claimed, string option, string tail)
    {
        string rel = Path.Combine(Subfolder, option, tail);
        if (!claimed.Contains(rel.Replace('\\', '/'))) return rel;

        for (int n = 2; n < 1000; n++)
        {
            string candidate = Path.Combine(Subfolder, $"{option} {n}", tail);
            if (!claimed.Contains(candidate.Replace('\\', '/'))) return candidate;
        }
        return rel;
    }

    /// <summary>
    /// Every file the mod still publishes anywhere, normalised (see <see cref="Norm"/>) — read after an option is taken
    /// out, so undo never deletes a refit another option still points at. One option sizing the chest and the legs
    /// together can carry the chest refit of an option saved before it, and undoing that one must leave the file.
    /// </summary>
    /// <returns>Null when the manifest cannot be read just then — another program mid-write — which keeps every file:
    /// "could not tell" must never mean "nothing points at it". A file kept is inert; one deleted under an option still
    /// naming it breaks the mod.</returns>
    private static HashSet<string>? Published(string modRoot)
        => PenumbraModMeta.TryReadGroups(modRoot) == null
            ? null
            : PenumbraModMeta.ReadAllRedirects(modRoot).Select(r => Norm(r.File)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether undo may delete <paramref name="rel"/>: one of ours that nothing in <paramref name="published"/>
    /// still points at, and never when the manifest could not be read (see <see cref="Published"/>).</summary>
    internal static bool Deletable(string rel, IReadOnlySet<string>? published)
        => published != null && Ours(rel) && !published.Contains(Norm(rel));

    private static string Norm(string rel) => rel.Replace('\\', '/').Trim('/');

    private static string Removed(string optionName)
        => string.Format(ProteusLoc.Localize("Parts.Retarget.Undo.Removed.Fmt", "Removed \"{0}\"."), optionName);

    /// <summary>
    /// Remove one retargeted option. From a group Proteus made, the whole group goes once only
    /// <see cref="OriginalOption"/> is left; from an author's group, only the option goes and the group stays.
    /// </summary>
    public static Outcome Undo(string modRoot, string groupName, string optionName)
    {
        lock (ModManifestLock.Gate)
        {
            try
            {
                bool author = ReadRecord(modRoot)?.Options.Any(e => e.InAuthorGroup
                                  && string.Equals(e.Group, groupName, StringComparison.OrdinalIgnoreCase)
                                  && string.Equals(e.Name, optionName, StringComparison.OrdinalIgnoreCase)) ?? false;
                if (author)
                {
                    var removed = PenumbraModMeta.RemoveOption(modRoot, groupName, optionName);
                    ForgetOption(modRoot, groupName, optionName);
                    if (removed != null)
                    {
                        var stillPublished = Published(modRoot);
                        foreach (var rel in removed.Values.Where(rel => Deletable(rel, stillPublished)))
                            DeleteQuietly(modRoot, rel);
                    }
                    PruneEmptyFolders(Path.Combine(modRoot, Subfolder));
                    return new Outcome(true, groupName, optionName, Removed(optionName));
                }

                // The robust read: a held manifest refuses the undo ("Could not undo: … in use") instead of reading as
                // "no retarget group" (#142).
                var options = FileOptionsIn(PenumbraModMeta.ReadRawGroupsForWrite(modRoot), groupName);
                if (options == null)
                    return new Outcome(false, groupName, optionName, ProteusLoc.Localize("Parts.Retarget.Undo.NoGroup",
                                       "There is no retarget group in this mod."));

                var going = options.FirstOrDefault(o => string.Equals(o.Name, optionName,
                                                                      StringComparison.OrdinalIgnoreCase));
                var kept = options.Where(o => !string.Equals(o.Name, optionName, StringComparison.OrdinalIgnoreCase)
                                           && !string.Equals(o.Name, OriginalOption, StringComparison.OrdinalIgnoreCase))
                                  .ToList();

                if (kept.Count == 0)
                {
                    PenumbraModMeta.DeleteGroup(modRoot, groupName);
                    ForgetGroup(modRoot, groupName);
                }
                else
                {
                    var final = new List<PenumbraModMeta.FileOption>
                    {
                        new(OriginalOption, new Dictionary<string, string>()),
                    };
                    final.AddRange(kept);
                    PenumbraModMeta.WriteFileOptionGroup(modRoot, groupName, g => OwnGroupPriority(g, groupName, final),
                                                         final, 0);
                    ForgetOption(modRoot, groupName, optionName);
                }

                // The files last, so a crash between the two leaves an unreferenced folder rather than a group
                // pointing at a file that is gone — Penumbra treats the second as a broken mod.
                if (going.Files != null)
                {
                    var stillPublished = Published(modRoot);
                    foreach (var rel in going.Files.Values.Where(rel => Deletable(rel, stillPublished)))
                        DeleteQuietly(modRoot, rel);
                }

                PruneEmptyFolders(Path.Combine(modRoot, Subfolder));

                return new Outcome(true, groupName, optionName, Removed(optionName));
            }
            catch (PenumbraModMeta.LegacyFolderException)
            {
                return new Outcome(false, groupName, optionName, ProteusLoc.Localize("Parts.Retarget.Undo.Legacy",
                                   "This mod is in Penumbra's old folder format. Enable it in Penumbra once, then " +
                                   "come back."));
            }
            catch (Exception e)
            {
                return new Outcome(false, groupName, optionName, string.Format(
                    ProteusLoc.Localize("Parts.Retarget.Undo.Failed.Fmt", "Could not undo: {0}"), e.Message));
            }
        }
    }

    /// <summary>
    /// The mod's retarget record, without entries whose option is no longer in the mod — see <see cref="Pruned"/>.
    /// </summary>
    public static Record? ReadRecord(string modRoot)
    {
        try
        {
            string path = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile);
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<Record>(File.ReadAllText(path)) is { } record ? Pruned(modRoot, record) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Drop the entries whose group, or whose option in that group, is gone from the mod — deleted in Penumbra, or by
    /// hand. Left in, the newest ghost is what Undo reaches for: it answers "There is no retarget group in this mod",
    /// removes nothing, and every press after it does the same. The next write saves the pruned record, so a record
    /// heals itself.
    /// <para/>
    /// Nothing is pruned when the manifest cannot be read: "could not tell" must never mean "gone".
    /// </summary>
    private static Record Pruned(string modRoot, Record record)
    {
        // Entries from before each named its own group were in the record's top-level one.
        foreach (var e in record.Options.Where(e => e.Group.Length == 0)) e.Group = record.Group;

        if (PenumbraModMeta.TryReadGroups(modRoot) is not { } groups) return record;
        var options = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, group) in groups)
            options.TryAdd(name, new HashSet<string>(PenumbraModMeta.ReadOptionNames(group), StringComparer.OrdinalIgnoreCase));

        record.Options.RemoveAll(e => !options.TryGetValue(e.Group, out var names) || !names.Contains(e.Name));
        if (!options.ContainsKey(record.Group))
            record.Group = record.OwnGroupsExcept(record.Group).LastOrDefault() ?? "";
        return record;
    }

    private static void WriteRecord(string modRoot, string group, bool inAuthorGroup, string option, string gamePath,
                                    string rel, string bodyMod, string from, string to, bool auto,
                                    Provenance? provenance, bool fromGame,
                                    IReadOnlyDictionary<string, string>? layers = null, string? garmentRel = null)
    {
        var record = ReadRecord(modRoot) ?? new Record();
        // Entries from before each named its own group take the old top-level one now, before it moves on.
        foreach (var old in record.Options.Where(e => e.Group.Length == 0)) old.Group = record.Group;
        if (!inAuthorGroup) record.Group = group;
        record.Options.RemoveAll(e => string.Equals(e.Group, group, StringComparison.OrdinalIgnoreCase)
                                   && string.Equals(e.Name, option, StringComparison.OrdinalIgnoreCase)
                                   && string.Equals(e.GamePath, gamePath, StringComparison.OrdinalIgnoreCase));
        record.Options.Add(new Entry
        {
            Group = group, InAuthorGroup = inAuthorGroup,
            Name = option, GamePath = gamePath, File = rel.Replace('\\', '/'),
            BodyMod = bodyMod, From = from, To = to, Auto = auto, FromGame = fromGame,
            SourceDir = provenance?.SourceDir, SourceRel = provenance?.SourceRel,
            Targets = provenance == null ? null : new Dictionary<string, string>(provenance.Targets, StringComparer.Ordinal),
            TargetBodies = provenance?.TargetBodies == null
                ? null
                : new Dictionary<string, string>(provenance.TargetBodies, StringComparer.Ordinal),
            Layers = layers == null ? null : new Dictionary<string, string>(layers, StringComparer.Ordinal),
            Seam = provenance?.Seam,
            GarmentRel = SafeGarmentRel(provenance?.GarmentRel ?? garmentRel),
        });
        SaveRecord(modRoot, record);
    }

    /// <summary>
    /// The author's file a refit was cut from, as the record keeps it (#122): forward slashes, and only when it is a safe
    /// relative path inside the mod (a rooted one is refused, not trimmed) — the record travels with exports, so an absolute path (an account
    /// name) or one climbing out is never written. Null otherwise, said in the log.
    /// </summary>
    internal static string? SafeGarmentRel(string? rel)
    {
        if (rel is not { Length: > 0 }) return null;
        string norm = rel.Replace('\\', '/');
        if (norm.StartsWith('/') || (norm.Length > 1 && norm[1] == ':')) norm = "";   // rooted or a drive: never relative
        if (norm.Length > 0 && ModPath.IsSafeRel(norm)) return norm;
        Plugin.Log?.Warning("[Proteus] retarget: the garment's file was not recorded: not a path inside the mod");
        return null;
    }

    /// <summary>
    /// Record for <paramref name="option"/> the refits it carries from the option it was cut from: an option sizing the
    /// chest and the legs together, cut from an older refit of the chest alone, publishes that chest refit as its own —
    /// and recorded only with its legs, undoing the chest would leave it standing. Each carried entry is copied as it was,
    /// under the new option's name, wherever the new option publishes that very file.
    /// <para/>
    /// Only for an automatic save, and only the automatic refit's own entries: a size made by hand carried into ours would
    /// read as holding the option by hand, and one of ours carried into a size made by hand would let the automatic undo
    /// take that size away.
    /// </summary>
    private static void RecordCarried(string modRoot, string group, string option, string? fromOption,
                                      IReadOnlyDictionary<string, string> files)
    {
        if (fromOption is not { Length: > 0 } || string.Equals(fromOption, option, StringComparison.OrdinalIgnoreCase))
            return;
        if (ReadRecord(modRoot) is not { } record) return;
        var carried = record.Options
            .Where(e => e.Auto
                        && string.Equals(record.GroupOf(e), group, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(e.Name, fromOption, StringComparison.OrdinalIgnoreCase)
                        && files.TryGetValue(e.GamePath, out string? at) && Norm(at) == Norm(e.File))
            .ToList();
        if (carried.Count == 0) return;

        foreach (var e in carried)
        {
            record.Options.RemoveAll(o => string.Equals(record.GroupOf(o), group, StringComparison.OrdinalIgnoreCase)
                                          && string.Equals(o.Name, option, StringComparison.OrdinalIgnoreCase)
                                          && string.Equals(o.GamePath, e.GamePath, StringComparison.OrdinalIgnoreCase));
            record.Options.Add(new Entry
            {
                Group = group, InAuthorGroup = e.InAuthorGroup, Name = option, GamePath = e.GamePath, File = e.File,
                BodyMod = e.BodyMod, From = e.From, To = e.To, Auto = e.Auto, FromGame = e.FromGame,
                SourceDir = e.SourceDir, SourceRel = e.SourceRel,
                Targets = e.Targets == null ? null : new Dictionary<string, string>(e.Targets, StringComparer.Ordinal),
                TargetBodies = e.TargetBodies == null
                    ? null
                    : new Dictionary<string, string>(e.TargetBodies, StringComparer.Ordinal),
                Layers = e.Layers == null ? null : new Dictionary<string, string>(e.Layers, StringComparer.Ordinal),
                Seam = e.Seam,
                GarmentRel = e.GarmentRel,
            });
        }
        SaveRecord(modRoot, record);
    }

    private static void ForgetOption(string modRoot, string group, string option)
        => Forget(modRoot, group, e => string.Equals(e.Name, option, StringComparison.OrdinalIgnoreCase));

    private static void ForgetGroup(string modRoot, string group) => Forget(modRoot, group, _ => true);

    /// <summary>Drop the entries of <paramref name="group"/> that match, and the record once none are left.</summary>
    private static void Forget(string modRoot, string group, Func<Entry, bool> match)
    {
        var record = ReadRecord(modRoot);
        if (record == null) return;
        record.Options.RemoveAll(e => string.Equals(record.GroupOf(e), group, StringComparison.OrdinalIgnoreCase)
                                   && match(e));
        if (record.Options.Count == 0)
        {
            DeleteRecord(modRoot);
            return;
        }
        if (string.Equals(record.Group, group, StringComparison.OrdinalIgnoreCase))
            record.Group = record.OwnGroupsExcept(group).LastOrDefault() ?? "";
        SaveRecord(modRoot, record);
    }

    private static void SaveRecord(string modRoot, Record record)
    {
        string dir = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir);
        Directory.CreateDirectory(dir);
        PenumbraModMeta.AtomicWrite(Path.Combine(dir, RecordFile),
                                    JsonSerializer.Serialize(record, RecordJson));
    }

    private static void DeleteRecord(string modRoot)
        => DeleteFileQuietly(Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile));

    private static readonly JsonSerializerOptions RecordJson = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>
    /// The game path's own tail, so the file sits where it would in a mod laid out by game path and reads correctly in
    /// Penumbra's file list.
    /// </summary>
    internal static string TailOf(string gamePath)
        => gamePath.Replace('/', Path.DirectorySeparatorChar);

    /// <summary>A model's game path's set folder: <c>chara/equipment/e6144/</c> of <c>.../e6144/model/c0201e6144_dwn.mdl</c>.</summary>
    private static readonly Regex SetFolder = new(@"^(chara/(?:equipment|accessory)/[ea]\d{4}/)model/",
                                                  RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>A material the refit published beside a model (see <see cref="WriteMaterials"/>): one of ours, in a
    /// variant folder of the model's own set.</summary>
    private static readonly Regex VariantMaterial = new(@"^(chara/(?:equipment|accessory)/[ea]\d{4}/)material/v(\d{4})/([^/]+\.mtrl)$",
                                                        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    /// Whether an option's earlier redirect of <paramref name="path"/> is a material a refit of THIS model published —
    /// ours, in its set's material folders, named for its slot — and so is replaced by what this save publishes rather
    /// than carried. Another slot's saved into the same option is kept.
    /// </summary>
    private static bool IsPublishedMaterial(string modelGamePath, string path, string at)
    {
        if (!Ours(at)) return false;
        var set = SetFolder.Match(modelGamePath.Replace('\\', '/'));
        var mat = VariantMaterial.Match(path.Replace('\\', '/'));
        if (!set.Success || !mat.Success
            || !string.Equals(set.Groups[1].Value, mat.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) return false;
        // c0201e6144_dwn -> e6144_dwn: any race's, since a racial bake draws a material of another race than the model's.
        string model = Path.GetFileNameWithoutExtension(modelGamePath);
        string setSlot = model.Length > 5 ? model[5..] : model;
        return Regex.IsMatch(mat.Groups[3].Value, @"^mt_c\d{4}" + Regex.Escape(setSlot) + "_",
                             RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// Writes the materials a refit's model draws that it must publish (see <see cref="Refit.Materials"/>) into the
    /// option's own folder, and says where each goes in game: every variant folder of the model's set the mod publishes
    /// materials in — the variants the garment is drawn in — or v0001 when it publishes none. Named for the model it is
    /// saved beside, with the first letter from z down that nothing else there publishes, and the model renamed to
    /// match. A save that cannot publish it — no equipment set, every letter taken — fails rather than write a model
    /// that draws a material nothing publishes, which the game does not draw at all.
    /// </summary>
    /// <returns>The refit, its model renamed where a name was taken, and the game path of each file to its place.</returns>
    private static (Refit Refit, Dictionary<string, string> Files) WriteMaterials(
        string modRoot, string groupName, string gamePath, Refit refit, string folder,
        IReadOnlyList<PenumbraModMeta.Redirect> redirects, HashSet<string> claimed, string bodyMod, Action<string> wrote)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var set = SetFolder.Match(gamePath.Replace('\\', '/'));
        // A model that draws a material nothing publishes is not drawn at all in game: never save one.
        if (!set.Success)
            throw new InvalidDataException(string.Format(ProteusLoc.Localize("Parts.Retarget.Save.NoMaterialSet.Fmt",
                "{0} draws the new body's underwear, whose material can only be saved beside an equipment or accessory " +
                "model."), gamePath));
        string materials = set.Groups[1].Value + "material/";

        string replacing = $"{groupName} / {refit.Option}";
        var variants = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in redirects)
        {
            var m = VariantMaterial.Match(r.GamePath.Replace('\\', '/'));
            if (!m.Success || !string.Equals(m.Groups[1].Value, set.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                continue;
            variants.Add("v" + m.Groups[2].Value);
            // Every name but this option's own copies for THIS model, which this save replaces: another slot's saved
            // into the same option is still drawn by that slot's model.
            if (!string.Equals(r.Source, replacing, StringComparison.OrdinalIgnoreCase)
                || !IsPublishedMaterial(gamePath, r.GamePath, r.File))
                taken.Add(m.Groups[3].Value);
        }
        if (variants.Count == 0)
        {
            variants.Add("v0001");
            Plugin.Log?.Information("[Proteus] refit: {0} publishes no material of its own set; the new body's " +
                                    "smallclothes material goes in v0001 alone", gamePath);
        }

        byte[] model = refit.Model;
        // The model's materials. Each copy's own placeholder is set aside only while that copy is named: the placeholders
        // of copies still to come are names the model draws, and renaming onto one would make two materials one.
        var names = new HashSet<string>(SecondSkinWriter.Parse(model).MatNames.Select(n => n.TrimStart('/')),
                                        StringComparer.OrdinalIgnoreCase);
        // Named for the model it is saved beside — its race, set and slot — so a later save of the same model, and only
        // of that model, recognises it as its own (see IsPublishedMaterial).
        string stem = "mt_" + Path.GetFileNameWithoutExtension(gamePath) + "_";
        var published = new List<BodyRetarget.PublishedMaterial>();
        foreach (var material in refit.Materials ?? [])
        {
            names.Remove(material.Name);
            string? name = null;
            for (char c = 'z'; c >= 'a' && name == null; c--)
                if (!taken.Contains(stem + c + ".mtrl") && !names.Contains(stem + c + ".mtrl")) name = stem + c + ".mtrl";
            if (name == null)
                throw new InvalidDataException(string.Format(ProteusLoc.Localize("Parts.Retarget.Save.NoMaterialName.Fmt",
                    "Every material name {0} could use is taken, so the new body's underwear it draws has no name of its " +
                    "own to be saved under."), gamePath));
            if (!string.Equals(name, material.Name, StringComparison.OrdinalIgnoreCase))
                model = ModelAttributeWriter.RenameMaterial(model, "/" + material.Name, "/" + name);
            names.Add(name);
            taken.Add(name);

            string rel = Free(claimed, folder, TailOf(materials + variants.Min + "/" + name));
            claimed.Add(rel.Replace('\\', '/'));
            // Never outside Body Retarget/ — unreachable after the save's own check of the folder and the game path.
            string full = ModPath.Resolve(modRoot, rel.Replace('\\', '/'), within: Subfolder);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            PenumbraModMeta.AtomicWrite(full, material.Bytes);
            wrote(rel);
            foreach (string v in variants) files[materials + v + "/" + name] = rel.Replace('\\', '/');
            published.Add(material with { Name = name });
            Plugin.Log?.Information("[Proteus] refit: smallclothes material {0} from {1} ({2}) sha256 {3} published at " +
                                    "{4} folders", name, bodyMod, material.From,
                                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(material.Bytes))[..8],
                                    variants.Count);
        }
        return (refit with { Model = model, Materials = published }, files);
    }

    /// <summary>
    /// An option name as a folder name. Never empty, so two options cannot collide on "".
    /// <para/>
    /// Plain ASCII only. The option names this tool writes carry "—" and "·", and a file path with them in did load in
    /// game but was never recognised by the Studio's live tools, which match the game's own name for the drawn file
    /// against the path on disk: the game hands that name back in another encoding. Dashes and dots become "-", anything
    /// else outside ASCII "_". The option's NAME keeps its characters; only the folder is plain.
    /// </summary>
    internal static string Sanitise(string name)
    {
        var chars = name.Trim().ToCharArray();
        var invalid = Path.GetInvalidFileNameChars();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] is '—' or '–' or '·' or '•') chars[i] = '-';
            else if (chars[i] > '~' || Array.IndexOf(invalid, chars[i]) >= 0) chars[i] = '_';
        }

        string cleaned = new string(chars).Trim(' ', '.');
        return cleaned.Length > 0 ? cleaned : "option";
    }

    /// <summary>Deletes one of an option's files — only under <see cref="Subfolder"/> of the mod (<see cref="ModPath"/>):
    /// the name comes from the manifest, which is the author's to write.</summary>
    private static void DeleteQuietly(string modRoot, string rel)
    {
        if (ModPath.TryResolve(modRoot, rel.Replace('\\', '/').TrimStart('/'), out var full, within: Subfolder))
            DeleteFileQuietly(full);
    }

    private static void DeleteFileQuietly(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // A file the game or Penumbra still holds open: the group no longer points at it, so it is inert.
        }
    }

    private static void PruneEmptyFolders(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (string dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                                            .OrderByDescending(d => d.Length))
                if (!Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir);

            if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }
        catch
        {
            // Leftover empty folders are harmless.
        }
    }
}
