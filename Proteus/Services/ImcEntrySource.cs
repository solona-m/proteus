using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Proteus.Services;

/// <summary>One item's IMC entry: material variant, decal, attribute bits, sound, VFX and material animation.</summary>
/// <remarks>
/// Every field but <see cref="AttributeMask"/> is carried only to be written back UNCHANGED: a Penumbra IMC group
/// replaces the whole entry.
/// </remarks>
internal readonly record struct ImcEntry(
    byte MaterialId, byte DecalId, ushort AttributeMask, byte SoundId, byte VfxId, byte MaterialAnimationId);

/// <summary>
/// Finds the IMC entry an item is currently using, so a switch can be added without changing anything else. The
/// mod's own IMC group comes first; the vanilla entry only when there is none.
/// </summary>
internal static class ImcEntrySource
{
    /// <summary>The entry the mod declares for this item, from the group Penumbra would apply (<see cref="AppliedGroupFor"/>), or null.</summary>
    public static ImcEntry? FromMod(string modRoot, int setId, string equipSlot)
        => AppliedGroupFor(modRoot, setId, equipSlot, null) is { } g ? EntryOf(g.Group) : null;

    /// <summary>One group's <c>DefaultEntry</c>, or null when it declares none.</summary>
    public static ImcEntry? EntryOf(JsonElement group)
    {
        if (!group.TryGetProperty("DefaultEntry", out var e) || e.ValueKind != JsonValueKind.Object)
            return null;

        return new ImcEntry(
            (byte)(Int(e, "MaterialId") ?? 1),
            (byte)(Int(e, "DecalId") ?? 0),
            (ushort)((Int(e, "AttributeMask") ?? 0) & 0x3FF),
            (byte)(Int(e, "SoundId") ?? 0),
            (byte)(Int(e, "VfxId") ?? 0),
            (byte)(Int(e, "MaterialAnimationId") ?? 0));
    }

    /// <summary>
    /// Whether this group edits this item: set AND slot. <c>Variant</c> is not compared, since Proteus's groups are
    /// <c>AllVariants</c>.
    /// </summary>
    internal static bool Matches(JsonElement group, int setId, string equipSlot)
    {
        if (!group.TryGetProperty("Identifier", out var id) || id.ValueKind != JsonValueKind.Object)
            return false;
        if (Int(id, "PrimaryId") != setId) return false;
        // A slot that is not a string (a third-party manifest) is read as unknown, as a missing one is: never thrown.
        return !id.TryGetProperty("EquipSlot", out var es) || es.ValueKind != JsonValueKind.String
            || es.GetString() is not { } slot
            || string.Equals(slot, equipSlot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The mod's own IMC group for this item that Penumbra would actually apply, or null. Only one per identifier
    /// survives: highest priority, a later array position breaking a tie (Penumbra's reversed, stable ordering).
    /// </summary>
    /// <param name="exceptGroup">A group to ignore by name: the caller's own.</param>
    public static PenumbraModMeta.GroupRef? AppliedGroupFor(
        string modRoot, int setId, string equipSlot, string? exceptGroup)
    {
        PenumbraModMeta.GroupRef? best = null;
        int bestPriority = 0;
        foreach (var g in ImcGroups(modRoot))
        {
            if (exceptGroup is { Length: > 0 }
                && string.Equals(g.Name, exceptGroup, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!Matches(g.Group, setId, equipSlot)) continue;

            int priority = Int(g.Group, "Priority") ?? 0;
            if (best is { } b && (priority < bestPriority || (priority == bestPriority && g.Index < b.Index)))
                continue;
            best = g;
            bestPriority = priority;
        }
        return best;
    }

    /// <summary>
    /// The attribute mask this mod gives an item under a choice of its options: the applied group's default entry with
    /// each ticked option XORed in, which is how Penumbra builds it (<c>ImcModGroup.GetCurrentMask</c>) — so an option
    /// can switch a part OFF as well as on. Neolithe's "SHINS: Thicker" is <c>3</c> over a default of <c>1</c>: the
    /// thin shins' bit goes and the thick ones' comes.
    /// <para/>
    /// Null when the mod has no group for the item, or the ticked options switch the group off: the game's own entry
    /// stands then, which this does not read.
    /// </summary>
    /// <param name="selected">The ticked options, group name to option names, as Penumbra reports a mod's settings.
    /// Null, or a group missing from it, reads the group's own <c>DefaultSettings</c>.</param>
    public static ushort? MaskFor(string modRoot, int setId, string equipSlot,
                                  IReadOnlyDictionary<string, List<string>>? selected)
    {
        if (AppliedGroupFor(modRoot, setId, equipSlot, null) is not { } g || EntryOf(g.Group) is not { } entry)
            return null;
        if (!g.Group.TryGetProperty("Options", out var opts) || opts.ValueKind != JsonValueKind.Array)
            return entry.AttributeMask;

        List<string>? ticked = null;
        if (selected != null)
            foreach (var (name, names) in selected)
                if (string.Equals(name, g.Name, StringComparison.OrdinalIgnoreCase)) { ticked = names; break; }
        ulong defaults = g.Group.TryGetProperty("DefaultSettings", out var ds) && ds.ValueKind == JsonValueKind.Number
                         && ds.TryGetUInt64(out var bits) ? bits : 0;

        ushort mask = entry.AttributeMask;
        int i = 0;
        foreach (var o in opts.EnumerateArray())
        {
            int at = i++;
            string optionName = o.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "";
            bool on = ticked != null ? ticked.Contains(optionName, StringComparer.OrdinalIgnoreCase)
                                     : at < 64 && (defaults & (1ul << at)) != 0;
            if (!on) continue;
            if (o.TryGetProperty("IsDisableSubMod", out var off) && off.ValueKind == JsonValueKind.True) return null;
            mask ^= (ushort)((Int(o, "AttributeMask") ?? 0) & 0x3FF);
        }
        return mask;
    }

    /// <summary>The <c>Imc</c> group of this name, or null.</summary>
    public static PenumbraModMeta.GroupRef? GroupNamed(string modRoot, string name)
    {
        foreach (var g in ImcGroups(modRoot))
            if (string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase))
                return g;
        return null;
    }

    /// <summary>Every attribute bit any of this group's options sets, so a new switch can prefer an unused one.</summary>
    public static ushort BitsUsedByOptions(JsonElement group)
    {
        ushort bits = 0;
        if (group.TryGetProperty("Options", out var opts) && opts.ValueKind == JsonValueKind.Array)
            foreach (var o in opts.EnumerateArray())
                bits |= (ushort)((Int(o, "AttributeMask") ?? 0) & 0x3FF);
        return bits;
    }

    /// <summary>The item one named <c>Imc</c> group edits, or null (<c>MeshToggleService.BackfillIdentity</c>).</summary>
    public static (int SetId, string Slot)? IdentityOfGroup(string modRoot, string groupName)
    {
        if (GroupNamed(modRoot, groupName) is not { } g) return null;
        if (!g.Group.TryGetProperty("Identifier", out var id) || id.ValueKind != JsonValueKind.Object)
            return null;
        if (Int(id, "PrimaryId") is not { } setId) return null;
        var slot = id.TryGetProperty("EquipSlot", out var es) ? es.GetString() : null;
        return slot is { Length: > 0 } ? (setId, slot) : null;
    }

    /// <summary>
    /// The highest <c>Priority</c> among the mod's OTHER <c>Imc</c> groups for this item, or -1. A competing group must
    /// outrank them, since Penumbra discards all but one.
    /// </summary>
    public static int MaxPriorityFor(string modRoot, int setId, string slot, string exceptGroup)
    {
        int max = -1;
        foreach (var g in ImcGroups(modRoot))
        {
            if (string.Equals(g.Name, exceptGroup, StringComparison.OrdinalIgnoreCase)) continue;
            if (!Matches(g.Group, setId, slot)) continue;
            max = Math.Max(max, Int(g.Group, "Priority") ?? 0);
        }
        return max;
    }

    /// <summary>
    /// Every named <c>Imc</c> group in the mod (v4 only), each with its position in the WHOLE <c>Groups</c> array,
    /// which rewrites and priority ties rely on.
    /// </summary>
    internal static List<PenumbraModMeta.GroupRef> ImcGroups(string modRoot)
    {
        var groups = new List<PenumbraModMeta.GroupRef>();
        try
        {
            var meta = Path.Combine(modRoot, PenumbraModMeta.MetaFile);
            if (!File.Exists(meta)) return groups;

            using var doc = JsonDocument.Parse(File.ReadAllText(meta));
            if (!doc.RootElement.TryGetProperty("Groups", out var gs) || gs.ValueKind != JsonValueKind.Array)
                return groups;

            int index = 0;
            foreach (var g in gs.EnumerateArray())
            {
                int at = index++;
                if (!IsImc(g)) continue;
                if (!g.TryGetProperty("Name", out var n) || n.GetString() is not { Length: > 0 } name)
                    continue;
                // Clone: the JsonDocument is disposed when this method returns.
                groups.Add(new PenumbraModMeta.GroupRef(name, at, g.Clone()));
            }
        }
        catch { /* unreadable — the caller falls through to the game's own entry */ }
        return groups;

        static bool IsImc(JsonElement g)
            => g.ValueKind == JsonValueKind.Object
            && g.TryGetProperty("Type", out var t)
            && string.Equals(t.GetString(), "Imc", StringComparison.OrdinalIgnoreCase);
    }

    private static int? Int(JsonElement o, string key)
        => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)
            ? n : null;

    // ── which attribute bits the mod can actually switch ────────────────────

    /// <summary>
    /// One non-<c>Imc</c> option group (Single, Multi or Combining): its <c>Imc</c> manipulations per ALTERNATIVE — one
    /// way the group can be set: a Single option, a Multi option, a Combining container.
    /// </summary>
    /// <param name="Kind">The group's <c>Type</c> as written.</param>
    internal sealed record ChoiceGroup(string Kind, IReadOnlyList<IReadOnlyList<PenumbraPackage.PackImc>> Alternatives);

    /// <summary>
    /// What a v4 manifest says about IMC entries, read in one parse: the <c>Imc</c> groups (positions in the WHOLE
    /// <c>Groups</c> array), <c>DefaultData</c>'s <c>Imc</c> manipulations, the other groups' manipulations per
    /// alternative, and every group's name whatever its type (a record's group name may be taken by another group).
    /// </summary>
    internal sealed record ManifestImc(
        IReadOnlyList<PenumbraModMeta.GroupRef> ImcGroups,
        IReadOnlyList<PenumbraPackage.PackImc> DefaultManipulations,
        IReadOnlyList<ChoiceGroup> ChoiceGroups,
        IReadOnlyList<string> AllGroupNames);

    /// <summary>
    /// The manifest's IMC picture, or null when it is missing, held open, unreadable or not a JSON object — never an
    /// empty picture for a manifest that could not be read, since an empty one would make every switch look deleted. A
    /// parsed manifest without <c>Groups</c> has no groups (Penumbra leaves the key out then); a group without
    /// <c>Options</c> has no options.
    /// </summary>
    /// <param name="waitIfHeld">Retry a held manifest for a moment; false on the draw thread.</param>
    internal static ManifestImc? TryReadManifestImc(string modRoot, bool waitIfHeld = true)
    {
        if (PenumbraModMeta.TryReadManifestText(modRoot, waitIfHeld) is not { } text) return null;
        System.Text.Json.Nodes.JsonObject root;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(text) is not System.Text.Json.Nodes.JsonObject o) return null;
            root = o;
        }
        catch { return null; }

        var imc = new List<PenumbraModMeta.GroupRef>();
        var choices = new List<ChoiceGroup>();
        var names = new List<string>();
        var defaults = root["DefaultData"] is System.Text.Json.Nodes.JsonObject dd
            ? PenumbraPackage.ReadImc(dd) : [];

        if (root["Groups"] is System.Text.Json.Nodes.JsonArray groups)
        {
            int index = 0;
            foreach (var node in groups)
            {
                int at = index++;
                if (node is not System.Text.Json.Nodes.JsonObject g) continue;
                var name = g["Name"] is System.Text.Json.Nodes.JsonValue nv && nv.TryGetValue(out string? s) ? s : null;
                var type = g["Type"] is System.Text.Json.Nodes.JsonValue tv && tv.TryGetValue(out string? ts) ? ts : "";
                if (name is { Length: > 0 }) names.Add(name);

                if (string.Equals(type, "Imc", StringComparison.OrdinalIgnoreCase))
                {
                    if (name is { Length: > 0 })
                        imc.Add(new PenumbraModMeta.GroupRef(name, at, JsonSerializer.SerializeToElement(g)));
                    continue;
                }

                // Combining groups carry their manipulations on containers, the others on options.
                var list = g[string.Equals(type, "Combining", StringComparison.OrdinalIgnoreCase) ? "Containers" : "Options"];
                var alternatives = new List<IReadOnlyList<PenumbraPackage.PackImc>>();
                if (list is System.Text.Json.Nodes.JsonArray items)
                    foreach (var item in items)
                        alternatives.Add(item is System.Text.Json.Nodes.JsonObject io ? PenumbraPackage.ReadImc(io) : []);
                choices.Add(new ChoiceGroup(type, alternatives));
            }
        }
        return new ManifestImc(imc, defaults, choices, names);
    }

    /// <summary>Why the mod can switch a bit for one item, by rule (see <see cref="DrivenDetailFor"/>).</summary>
    /// <param name="Imc">Set by an option of an <c>Imc</c> group that edits the item.</param>
    /// <param name="Varies">Set in one known mask of a choice group and clear in another.</param>
    /// <param name="ClearBesideUnknown">Clear in a known mask of a choice group that also offers an alternative whose
    /// value is the game's own (unknown) entry.</param>
    internal readonly record struct DrivenDetail(ushort Imc, ushort Varies, ushort ClearBesideUnknown)
    {
        public ushort All => (ushort)((Imc | Varies | ClearBesideUnknown) & 0x3FF);
    }

    /// <summary>
    /// Which attribute bits (a..j) the mod can switch for one item, and by which rule:
    /// <list type="bullet">
    /// <item><b>Imc</b>: the <c>AttributeMask</c> of every option of every <c>Imc</c> group that edits the item
    /// (<see cref="Matches"/>) — a same-named group for another item never counts.</item>
    /// <item>For each Single/Multi/Combining group, its KNOWN masks for the item: each alternative's own manipulations
    /// (several variants ORed into one), plus the ORed <c>DefaultData</c> mask — only next to an alternative's
    /// manipulation. An alternative with no manipulation for the item adds no mask: its value is the game's entry,
    /// which is unknown here; so is a Multi group's "none ticked" when <c>DefaultData</c> has no mask for the item
    /// (Combining containers already list every combination). A bit is <b>Varies</b> when it is set in one known mask
    /// and clear in another, and <b>ClearBesideUnknown</b> when it is clear in a known mask and the group has an
    /// unknown alternative.</item>
    /// </list>
    /// A group whose known masks all agree (a uniform 1023, or one copied mask) drives nothing it holds the same;
    /// <c>DefaultData</c> alone never drives a bit. Option names are never used.
    /// </summary>
    internal static DrivenDetail DrivenDetailFor(ManifestImc manifest, int setId, string equipSlot)
    {
        ushort imc = 0;
        foreach (var g in manifest.ImcGroups)
            if (Matches(g.Group, setId, equipSlot)) imc |= BitsUsedByOptions(g.Group);

        ushort? d = Combined(manifest.DefaultManipulations, setId, equipSlot);
        ushort varies = 0, besideUnknown = 0;
        foreach (var choice in manifest.ChoiceGroups)
        {
            var known = new List<ushort>(choice.Alternatives.Count + 1);
            bool unknown = false;
            foreach (var alt in choice.Alternatives)
            {
                if (Combined(alt, setId, equipSlot) is { } m) known.Add(m);
                else unknown = true;
            }
            if (known.Count == 0) continue;   // the group never touches the item
            if (string.Equals(choice.Kind, "Multi", StringComparison.OrdinalIgnoreCase) && d is null) unknown = true;
            if (d is { } dm) known.Add(dm);

            ushort any = 0, all = 0x3FF;
            foreach (var m in known) { any |= m; all &= m; }
            varies |= (ushort)(any & ~all);
            if (unknown) besideUnknown |= (ushort)(~all & 0x3FF);
        }
        return new DrivenDetail((ushort)(imc & 0x3FF), (ushort)(varies & 0x3FF), (ushort)(besideUnknown & 0x3FF));
    }

    /// <summary>Every attribute bit the mod can switch for one item: the OR of <see cref="DrivenDetailFor"/>.</summary>
    internal static ushort BitsDrivenFor(ManifestImc manifest, int setId, string equipSlot)
        => DrivenDetailFor(manifest, setId, equipSlot).All;

    /// <summary>The OR of one owner's <c>Imc</c> manipulation masks for the item (any variant), or null when it has
    /// none for it.</summary>
    private static ushort? Combined(IEnumerable<PenumbraPackage.PackImc> manips, int setId, string equipSlot)
    {
        ushort? mask = null;
        foreach (var m in manips)
        {
            if (m.PrimaryId != setId
                || !(string.Equals(m.ObjectType, "Equipment", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(m.ObjectType, "Accessory", StringComparison.OrdinalIgnoreCase))
                || !string.Equals(m.EquipSlot, equipSlot, StringComparison.OrdinalIgnoreCase)) continue;
            mask = (ushort)((mask ?? 0) | (m.AttributeMask & 0x3FF));
        }
        return mask;
    }

    // ── the game's own file ─────────────────────────────────────────────────

    /// <summary>
    /// The header type (second <c>u16</c>, not a mask) of a five-slot gear <c>.imc</c>; weapons and monsters use 1.
    /// </summary>
    private const ushort SetType = 31;

    private const int SetSlots = 5;

    /// <summary>Bytes per entry: material id, decal id, attribute+sound, vfx id, material animation id.</summary>
    private const int EntrySize = 6;

    /// <summary>
    /// The vanilla entry for <paramref name="modelGamePath"/>'s item. Layout: <c>u16 variantCount</c>, <c>u16 type</c>,
    /// the default set, then one set per variant (variant <c>n</c> is set <c>n</c>), each one entry per slot.
    /// </summary>
    /// <param name="readGameFile">Reads a game path out of the game's own data, or null if it is not there.</param>
    /// <param name="variant">The item variant, 1-based as the game numbers them.</param>
    public static ImcEntry? FromGame(Func<string, byte[]?> readGameFile, string modelGamePath, int variant)
    {
        if (ImcPathFor(modelGamePath) is not { } path) return null;
        if (ContentSlot.Parse(modelGamePath) is not { } parsed) return null;
        return FromImc(readGameFile, path, parsed.Label, variant);
    }

    /// <summary>
    /// <see cref="FromGame(Func{string, byte[]?}, string, int)"/> for an item named by set and slot rather than by a
    /// model path: <paramref name="setTag"/> is "e0666" or "a0053", <paramref name="slotLabel"/> a
    /// <see cref="ContentSlot"/> label.
    /// </summary>
    public static ImcEntry? FromGame(Func<string, byte[]?> readGameFile, string setTag, string slotLabel, int variant)
    {
        var kind = setTag.Length > 1 ? char.ToLowerInvariant(setTag[0]) : '\0';
        var folder = kind == 'e' ? "equipment" : kind == 'a' ? "accessory" : null;
        if (folder == null) return null;
        var tag = setTag.ToLowerInvariant();
        return FromImc(readGameFile, $"chara/{folder}/{tag}/{tag}.imc", slotLabel, variant);
    }

    /// <summary>The game path of an equipment ("e0666") or accessory ("a0053") set's <c>.imc</c>, or null.</summary>
    public static string? ImcPathForSet(string setTag)
    {
        var kind = setTag.Length > 1 ? char.ToLowerInvariant(setTag[0]) : '\0';
        var folder = kind == 'e' ? "equipment" : kind == 'a' ? "accessory" : null;
        if (folder == null) return null;
        var tag = setTag.ToLowerInvariant();
        return $"chara/{folder}/{tag}/{tag}.imc";
    }

    /// <summary>
    /// How many variants a five-slot gear set declares (the header's first <c>u16</c>), or null when its <c>.imc</c> is
    /// missing, short, or not the five-slot layout (weapons and monsters).
    /// </summary>
    public static int? VariantCount(Func<string, byte[]?> readGameFile, string setTag)
    {
        if (ImcPathForSet(setTag) is not { } path) return null;
        var bytes = readGameFile(path);
        if (bytes == null || bytes.Length < 4 || BitConverter.ToUInt16(bytes, 2) != SetType) return null;
        return BitConverter.ToUInt16(bytes, 0);
    }

    /// <summary>
    /// One slot's entry for every variant of a five-slot gear set: index 0 is the default set (what the game uses for a
    /// variant it does not declare), index <c>v</c> variant <c>v</c>. Null when the file is missing, short, truncated or
    /// not the five-slot layout.
    /// </summary>
    public static ImcEntry[]? GameEntries(Func<string, byte[]?> readGameFile, string setTag, string slotLabel)
    {
        if (ImcPathForSet(setTag) is not { } path) return null;
        var bytes = readGameFile(path);
        if (bytes == null || bytes.Length < 4 || BitConverter.ToUInt16(bytes, 2) != SetType) return null;
        int count = BitConverter.ToUInt16(bytes, 0);
        int part = SlotIndexOf(slotLabel);
        if (part < 0) return null;
        var entries = new ImcEntry[count + 1];
        for (int set = 0; set <= count; set++)
        {
            int at = 4 + (set * SetSlots + part) * EntrySize;
            if (at + EntrySize > bytes.Length) return null;
            entries[set] = EntryAt(bytes, at);
        }
        return entries;
    }

    private static ImcEntry EntryAt(byte[] bytes, int at)
    {
        ushort attrSound = BitConverter.ToUInt16(bytes, at + 2);
        return new ImcEntry(bytes[at], bytes[at + 1], (ushort)(attrSound & 0x3FF), (byte)(attrSound >> 10),
                            bytes[at + 4], bytes[at + 5]);
    }

    private static ImcEntry? FromImc(Func<string, byte[]?> readGameFile, string path, string slotLabel, int variant)
    {
        var bytes = readGameFile(path);
        if (bytes == null || bytes.Length < 4) return null;

        ushort variantCount = BitConverter.ToUInt16(bytes, 0);
        // Only the five-slot layout.
        if (BitConverter.ToUInt16(bytes, 2) != SetType) return null;

        int part = SlotIndexOf(slotLabel);
        if (part < 0) return null;

        // Anything outside the declared variants falls back to the default set, which sits at index 0.
        int set = variant >= 1 && variant <= variantCount ? variant : 0;
        int at = 4 + (set * SetSlots + part) * EntrySize;
        if (at + EntrySize > bytes.Length) return null;

        ushort attrSound = BitConverter.ToUInt16(bytes, at + 2);
        return new ImcEntry(
            bytes[at], bytes[at + 1], (ushort)(attrSound & 0x3FF), (byte)(attrSound >> 10),
            bytes[at + 4], bytes[at + 5]);
    }

    /// <summary>
    /// Where this slot's entry sits within a set: met, top, glv, dwn, sho or ear, nek, wrs, rir, ril (as
    /// xivModdingFramework's <c>SlotOffsetDictionary</c>).
    /// </summary>
    private static int SlotIndexOf(string label) => label switch
    {
        "Head" or "Earrings" => 0,
        "Body" or "Necklace" => 1,
        "Hands" or "Bracelets" => 2,
        "Legs" or "Right ring" => 3,
        "Feet" or "Left ring" => 4,
        _ => -1,
    };

    /// <summary>The <c>.imc</c> beside an equipment or accessory model, or null for any other layout rather than a guess.</summary>
    public static string? ImcPathFor(string modelGamePath)
    {
        var p = modelGamePath.Replace('\\', '/');
        foreach (var kind in new[] { "equipment", "accessory" })
        {
            var prefix = $"chara/{kind}/";
            if (!p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = p[prefix.Length..];
            int slash = rest.IndexOf('/');
            if (slash <= 0) return null;
            var set = rest[..slash];                     // "e0328" / "a0053"
            return $"{prefix}{set}/{set}.imc";
        }
        return null;
    }

    /// <summary>
    /// The item variant the mod is dressing, read off its material paths (<c>.../material/v0003/...</c>); defaults
    /// to 1.
    /// </summary>
    public static int VariantOf(IEnumerable<PenumbraModMeta.Redirect> redirects, string setTag)
        => MaterialVariantOf(redirects, setTag) ?? 1;

    /// <summary>
    /// <see cref="VariantOf"/>, but null when no material path names one — a mod shipping only the model, which
    /// dresses whatever variant is worn.
    /// </summary>
    public static int? MaterialVariantOf(IEnumerable<PenumbraModMeta.Redirect> redirects, string setTag)
    {
        foreach (var r in redirects)
        {
            var p = r.GamePath.Replace('\\', '/');
            if (!p.Contains($"/{setTag}/", StringComparison.OrdinalIgnoreCase)) continue;
            int at = p.IndexOf("/material/v", StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            var digits = p[(at + "/material/v".Length)..];
            int end = digits.IndexOf('/');
            if (end > 0 && int.TryParse(digits[..end], out var v) && v > 0) return v;
        }
        return null;
    }
}
