using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using CheapLoc;
using Proteus.Localization;

namespace Proteus.Services;

/// <summary>
/// What Proteus wrote into a mod when it added switches, so the edit can be undone. Kept as
/// <c>Proteus/parts.json</c> INSIDE the mod so it travels with the backups it names.
/// </summary>
internal sealed class MeshToggleRecord
{
    /// <summary>
    /// One entry per ITEM, not per mod: an IMC group edits one set and slot, so each item has its own group
    /// and letter budget.
    /// </summary>
    [JsonPropertyName("Items")] public List<MeshToggleItem> Items { get; set; } = [];

    // ── the shape this file had before it was per-item ──
    // Read so a mod edited by an older build can still be undone; never written (MigrateLegacy folds them in).
    [JsonPropertyName("GroupName")] public string? GroupName { get; set; }
    [JsonPropertyName("Files")] public List<string>? Files { get; set; }
    [JsonPropertyName("Toggles")] public Dictionary<string, string>? Toggles { get; set; }

    public void MigrateLegacy()
    {
        if (Items.Count > 0 || GroupName is not { Length: > 0 }) return;
        Items.Add(new MeshToggleItem
        {
            GroupName = GroupName,
            Files = Files ?? [],
            Toggles = Toggles ?? new Dictionary<string, string>(StringComparer.Ordinal),
        });
        GroupName = null;
        Files = null;
        Toggles = null;
    }

    /// <summary>The entry for one item, or null. Matched on set AND slot, as an IMC identity is.</summary>
    public MeshToggleItem? Find(int setId, string slot)
        => Items.FirstOrDefault(i => i.SetId == setId
            && string.Equals(i.Slot, slot, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The switches Proteus added to one item, and the files it changed to do it.</summary>
internal sealed class MeshToggleItem
{
    /// <summary>The Penumbra group these live in. Unique per item within the mod.</summary>
    [JsonPropertyName("GroupName")] public string GroupName { get; set; } = string.Empty;

    /// <summary>Equipment set id, e.g. 488 for <c>e0488</c>. -1 for a legacy record that predates this.</summary>
    [JsonPropertyName("SetId")] public int SetId { get; set; } = -1;

    /// <summary>Penumbra's <c>EquipSlot</c> spelling — "Legs", "Body", "RFinger".</summary>
    [JsonPropertyName("Slot")] public string Slot { get; set; } = string.Empty;

    /// <summary>Model files that were edited, relative to the mod root.</summary>
    [JsonPropertyName("Files")] public List<string> Files { get; set; } = [];

    /// <summary>Switch name → the IMC attribute letter it owns.</summary>
    [JsonPropertyName("Toggles")] public Dictionary<string, string> Toggles { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// True when <see cref="GroupName"/> names a group the MOD'S AUTHOR wrote and Proteus merged into; Revert
    /// then removes only our options. Absent means Proteus created the group.
    /// </summary>
    [JsonPropertyName("AdoptedGroup")] public bool? AdoptedGroup { get; set; }

    /// <summary>
    /// The adopted group's <c>DefaultEntry</c> attribute mask as Proteus FIRST found it, so a revert can restore
    /// the bits it cleared. Written once only: a later write would record our bits already cleared.
    /// </summary>
    [JsonPropertyName("AdoptedEntryMask")] public int? AdoptedEntryMask { get; set; }

    /// <summary>
    /// Letters of switches deleted in Penumbra (see <see cref="MeshToggleService.Reconcile"/>). Never handed out again:
    /// an older backup another feature restores may still carry the tag. Absent means none.
    /// </summary>
    [JsonPropertyName("Retired")] public List<string>? Retired { get; set; }

    /// <summary>
    /// Mod-relative model files a cleanup could not clear yet — another feature's later edit held them, or they could
    /// not be read — healed on a later pass. Absent means none.
    /// </summary>
    [JsonPropertyName("Unhealed")] public List<string>? Unhealed { get; set; }
}

/// <summary>
/// Writes the switches: edits the model, adds the IMC group over it, and remembers enough to undo both. Every
/// model is patched in memory first and only written once all have succeeded, so a mod is never half-tagged.
/// </summary>
internal sealed partial class MeshToggleService
{
    public const string RecordFile = "parts.json";
    public const string BackupSubdir = "parts-backup";

    /// <summary>
    /// The stem of the per-item Penumbra group name ("Toggles (Legs)"), for new items only; an existing
    /// <see cref="MeshToggleItem"/> keeps the name its group was written under.
    /// </summary>
    public const string DefaultGroupName = "Toggles";

    /// <summary>The group name for one item. See <see cref="DefaultGroupName"/>.</summary>
    public static string GroupNameFor(string slotLabel) => $"{DefaultGroupName} ({slotLabel})";

    /// <summary>One switch the user asked for: a name, and the parts it covers.</summary>
    public sealed record Plan(string Name, IReadOnlyList<ModelPart> Parts);

    /// <param name="GroupName">The Penumbra group the switches actually landed in (the record's own name).
    /// Empty when nothing was written.</param>
    /// <param name="Files">The model files written or restored, mod-relative; null when none were.</param>
    /// <param name="Reconciled">What the cleanup of switches deleted in Penumbra, run first, changed; null when it
    /// changed nothing. Its files are in <paramref name="Files"/> too, whether or not this write went ahead.</param>
    public sealed record Outcome(
        bool Ok, string Message, int FilesPatched, IReadOnlyList<string> Skipped, string GroupName = "",
        IReadOnlyList<string>? Files = null, ReconcileOutcome? Reconciled = null);

    /// <summary>
    /// The switches already written to <paramref name="gamePath"/>'s item, found the way <see cref="Write"/> finds
    /// them, so a name it would refuse as a repeat can be refused before it is staged. Empty when there are none.
    /// </summary>
    public static IReadOnlyCollection<string> WrittenNames(MeshToggleRecord? record, string gamePath)
    {
        if (record == null
            || ContentSlot.Parse(gamePath) is not { } slot
            || ContentSlot.SetIdOf(slot.SetTag) is not { } setId
            || PenumbraEquipSlot(slot.Label) is not { } equipSlot)
            return [];
        return record.Find(setId, equipSlot)?.Toggles.Keys ?? (IReadOnlyCollection<string>)[];
    }

    /// <summary>
    /// Add <paramref name="toggles"/> to <paramref name="model"/>'s item.
    /// </summary>
    /// <param name="siblings">Every redirect the mod publishes. Files serving the SAME game path are patched
    /// too when their claimed geometry matches.</param>
    /// <param name="readGameFile">Reads a path from the game's own data, for the vanilla IMC entry.</param>
    /// <param name="wornVariant">
    /// The variant the character has on, for a mod whose files name none — one shipping only the model, such as the
    /// game's own gear copied out to be edited. Without it that would be variant 1, and a switch on a dyed or alternate
    /// variant would land on an IMC row nobody is wearing.
    /// </param>
    public static Outcome Write(
        string modRoot,
        PenumbraModMeta.Redirect model,
        ModelParts parts,
        IReadOnlyList<Plan> toggles,
        IReadOnlyList<PenumbraModMeta.Redirect> siblings,
        Func<string, byte[]?> readGameFile,
        int? wornVariant = null)
    {
        if (toggles.Count == 0)
            return new Outcome(false, ProteusLoc.Localize("Parts.Write.Nothing", "No switches to write."), 0, []);

        // Checked here too: PenumbraModMeta throws on a pre-v4 folder, which mid-Apply would land after models
        // were written.
        if (PenumbraModMeta.IsLegacyFolder(modRoot))
            return new Outcome(false, Strings.Parts.LegacyMod, 0, []);

        // Switches deleted in Penumbra are cleared first, so this write neither stacks a second letter on their parts
        // nor writes them back into the group. Every outcome below carries what that cleanup changed, so the caller
        // reloads the mod even when this write then refuses.
        var tidy = Reconcile(modRoot);
        Outcome Done(Outcome o) => !tidy.Worth ? o : o with
        {
            Reconciled = tidy,
            Files = [.. (o.Files ?? []).Concat(tidy.Files).Distinct(StringComparer.OrdinalIgnoreCase)],
        };

        if (ContentSlot.Parse(model.GamePath) is not { } slot
            || ContentSlot.SetIdOf(slot.SetTag) is not { } setId)
            return Done(new Outcome(false, string.Format(ProteusLoc.Localize("Parts.Write.NotAnItem.Fmt",
                "{0} is not a character model path, so there is no item to attach a switch to."),
                model.GamePath), 0, []));

        var equipSlot = PenumbraEquipSlot(slot.Label);
        if (equipSlot == null
            || AttributeSlotLetter(slot.Label) is not { } slotLetter
            || ImcEntrySource.ImcPathFor(model.GamePath) == null)
            return Done(new Outcome(false, string.Format(ProteusLoc.Localize("Parts.Write.NotGear.Fmt",
                "Switches can only be added to equipment and accessories, and this is {0}."),
                slot.Label), 0, []));

        // Which files to patch: this one, plus anything else serving the same game path whose parts line up.
        var targets = siblings
            .Where(r => string.Equals(r.GamePath, model.GamePath, StringComparison.OrdinalIgnoreCase))
            .Select(r => r.File)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (!targets.Contains(model.File, StringComparer.OrdinalIgnoreCase)) targets.Add(model.File);

        // The cleanup just changed a model this write would edit: the caller's parts were read before it, and plans
        // address submeshes whose masks no longer match. Refused, so the caller re-reads the model first.
        if (tidy.Files.Any(f => targets.Any(t => SameRel(f, t))))
            return Done(new Outcome(false, ProteusLoc.Localize("Parts.Write.Reconciled",
                "Switches deleted in Penumbra were just cleared from this model, so nothing new was written. Check "
              + "the parts and press Write again."), 0, []));

        var record = ReadRecord(modRoot) ?? new MeshToggleRecord();
        var item = record.Find(setId, equipSlot);
        var manifest = ImcEntrySource.TryReadManifestImc(modRoot);
        // There but not readable (held, garbled): nothing below could be checked against it, and the models would be
        // written before the group write refused.
        if (manifest == null && File.Exists(Path.Combine(modRoot, PenumbraModMeta.MetaFile)))
            return Done(new Outcome(false, string.Format(ProteusLoc.Localize("Service.ModMeta.Unreadable.Fmt",
                "The manifest of {0} could not be read, so it was not changed."), modRoot), 0, []));

        // An item whose recorded name another group now holds (one that is not an Imc group editing this item) takes a
        // fresh name, as the cleanup does: the group is written by name and would replace that one. The cleanup only
        // runs on an item with something recorded, so Write checks it too.
        if (item != null && manifest != null && item.GroupName.Length > 0
            && manifest.AllGroupNames.Any(n => string.Equals(n, item.GroupName, StringComparison.OrdinalIgnoreCase))
            && !manifest.ImcGroups.Any(g => string.Equals(g.Name, item.GroupName, StringComparison.OrdinalIgnoreCase)
                                            && ImcEntrySource.Matches(g.Group, setId, equipSlot)))
        {
            item.AdoptedGroup = null;
            item.AdoptedEntryMask = null;
            item.GroupName = UniqueGroupName(GroupNameFor(slot.Label), record, item, modRoot);
        }

        int variant = ImcEntrySource.MaterialVariantOf(siblings, slot.SetTag) ?? wornVariant ?? 1;

        // Merge into a group the author already has for this item rather than writing a competing one; see
        // WriteGroup.
        var adopt = AdoptionTarget(modRoot, item, setId, equipSlot, variant);

        // Groups are written, and an old one of ours deleted, by name: with two of that name the other one would go too
        // (#232).
        if (manifest != null
            && new[] { item?.GroupName, adopt?.Name }.OfType<string>().Where(n => n.Length > 0).FirstOrDefault(n =>
                   manifest.AllGroupNames.Count(g => string.Equals(g, n, StringComparison.OrdinalIgnoreCase)) > 1) is { } twice)
            return Done(new Outcome(false, string.Format(ProteusLoc.Localize("Parts.Write.DuplicateGroup.Fmt",
                "This mod has more than one option group called \"{0}\", so Proteus cannot tell which one to write to. "
              + "Rename one of them in Penumbra, then try again."), twice), 0, []));

        // A repeated name would overwrite the letter the first switch is remembered by, orphaning its attribute.
        if (toggles.Select(t => t.Name).Concat(item?.Toggles.Keys ?? Enumerable.Empty<string>())
                .GroupBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } dup)
            return Done(new Outcome(false, string.Format(ProteusLoc.Localize("Parts.Write.DuplicateName.Fmt",
                "This item already has a switch called \"{0}\". Give the new one a different name."),
                dup.Key), 0, []));

        // Merging drops every option whose name Proteus owns, so a switch named after an author option would
        // delete it.
        if (adopt is { } target)
        {
            var authorNames = AuthorOptionNames(target.Group, item);
            if (toggles.Select(t => t.Name).FirstOrDefault(authorNames.Contains) is { } taken)
                return Done(new Outcome(false, string.Format(ProteusLoc.Localize("Parts.Write.AuthorOptionName.Fmt",
                    "This mod's own \"{0}\" group already has an option called \"{1}\". Give the new switch a "
                  + "different name."), target.Name, taken), 0, []));

            // The switches the item already has move in with the new ones. One named like an option already there is
            // refused too (#226), without saying whose that option is: in a group renamed in Penumbra it may be ours.
            if (item?.Toggles.Keys.FirstOrDefault(authorNames.Contains) is { } kept)
                return Done(new Outcome(false, string.Format(ProteusLoc.Localize("Parts.Write.KeptNameTaken.Fmt",
                    "The \"{0}\" group already has an option called \"{1}\", and Proteus cannot tell it from its own "
                  + "switch of that name. Rename that option in Penumbra, then try again."), target.Name, kept), 0, []));
        }

        // Two switches cannot both claim one submesh when one takes it whole.
        if (OverlappingClaim(toggles) is { } clash)
            return Done(new Outcome(false, string.Format(ProteusLoc.Localize("Parts.Write.Overlap.Fmt",
                "\"{0}\" and \"{1}\" both claim part {2}. One of them takes the whole part, so they cannot "
              + "be separate switches."), clash.A, clash.B, clash.Part), 0, []));

        // Letters, not table positions: an IMC bit is named by the attribute's trailing letter (see
        // ContentPieceResolver.PartAttributeBit). The record's letters are excluded as well as the model's table,
        // because a skipped sibling file's table may not carry letters the item already uses. A retired letter (a switch
        // deleted in Penumbra) is never handed out again either: an older backup may still carry its tag.
        var claimed = item?.Toggles.Values.Concat(item.Retired ?? [])
                          .Where(v => v.Length > 0).Select(v => v[0]).ToHashSet() ?? [];
        var free = ModelPartReader.FreeLetters(parts.AttributeNames).Where(c => !claimed.Contains(c)).ToList();

        // Letters the author's own options already set are taken late (their masks would force our geometry on), and a
        // letter one of the mod's own choice groups switches for this item is taken LAST: the cleanup counts it driven,
        // so a switch put there could not be found deleted later, and a new one would stack on top of it. Stable sorts:
        // they reorder the budget, never shrink it.
        ushort used = adopt is { } pref ? ImcEntrySource.BitsUsedByOptions(pref.Group) : (ushort)0;
        ushort choice = 0;
        if (manifest != null)
        {
            var d = ImcEntrySource.DrivenDetailFor(manifest, setId, equipSlot);
            choice = (ushort)(d.Varies | d.ClearBesideUnknown);
        }
        free = free.OrderBy(c => ((choice >> (c - 'a')) & 1) * 2 + ((used >> (c - 'a')) & 1)).ToList();

        if (free.Count < toggles.Count)
            return Done(new Outcome(false, string.Format(ProteusLoc.Localize("Parts.Write.NoRoom.Fmt",
                "This model has {0} switch slot(s) left and {1} were asked for."),
                free.Count, toggles.Count), 0, []));

        var assigned = toggles.Select((t, i) => (Toggle: t, Letter: free[i])).ToList();

        // The item's entry as it stands: the mod's own IMC group wins over the game's file, and the adopted
        // group's entry is read directly since it is written back into that group.
        var entry = (adopt is { } src ? ImcEntrySource.EntryOf(src.Group) : null)
                 ?? ImcEntrySource.FromMod(modRoot, setId, equipSlot)
                 ?? ImcEntrySource.FromGame(readGameFile, model.GamePath, variant);
        if (entry is not { } baseEntry)
            return Done(new Outcome(false, ProteusLoc.Localize("Parts.Write.NoImc",
                "Could not read this item's IMC entry, and guessing it would change which material the item "
              + "loads. Nothing has been written."), 0, []));

        var patched = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var skipped = new List<string>();
        // Where each patched file and its backup go, resolved here — before anything is written — so the write loop never
        // builds a path of its own. A redirect is the author's to write: one outside the mod is skipped (ModPath).
        var at = new Dictionary<string, (string File, string Backup)>(StringComparer.OrdinalIgnoreCase);
        // Each file's bytes as read, so its edit stamp is written only when the write changes them (ModelBackupOrder).
        var before = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        foreach (var rel in targets)
        {
            if (!ModPath.TryResolve(modRoot, rel, out var file) || !ModPath.TryBackup(modRoot, BackupSubdir, rel, out var backup))
            {
                skipped.Add(rel);
                continue;
            }
            byte[] bytes;
            try { bytes = File.ReadAllBytes(file); }
            catch { skipped.Add(rel); continue; }
            at[rel] = (file, backup);
            before[rel] = bytes;

            // Only a file that agrees about the CLAIMED geometry can take the same edit: plans address by number.
            var theirs = rel.Equals(model.File, StringComparison.OrdinalIgnoreCase)
                ? parts : ModelPartReader.Read(bytes);
            if (theirs == null || !ClaimsLineUp(theirs, toggles)) { skipped.Add(rel); continue; }

            try { patched[rel] = Apply(bytes, assigned, slotLetter); }
            catch (ModelAttributeWriter.ModelEditException ex)
            {
                // Nothing of this write is on disk yet; only the cleanup before it may have changed the mod.
                return Done(new Outcome(false, string.Format(ProteusLoc.Localize("Parts.Write.EditFailed.Fmt",
                    "{0} could not be edited: {1}. Nothing has been written."), rel, ex.Message), 0, []));
            }
        }

        if (patched.Count == 0)
            return Done(new Outcome(false, ProteusLoc.Localize("Parts.Write.NoFiles",
                "None of this item's model files could be edited."), 0, skipped));

        // ── from here on the mod is being changed ───────────────────────────
        try
        {
            if (item == null)
            {
                // A name no other item and no group in the mod uses: the group is written by name (WriteImcGroup
                // replaces a same-named group), so a second item in the same slot, or the author's own "Toggles (…)"
                // group, would otherwise be overwritten.
                item = new MeshToggleItem { SetId = setId, Slot = equipSlot };
                item.GroupName = UniqueGroupName(GroupNameFor(slot.Label), record, item, modRoot);
                record.Items.Add(item);
            }

            foreach (var (rel, bytes) in patched)
            {
                Backup(at[rel].File, at[rel].Backup);
                PenumbraModMeta.AtomicWrite(at[rel].File, bytes);
                ModelBackupOrder.NoteEdit(modRoot, BackupSubdir, rel, before[rel], bytes);
                if (!item.Files.Contains(rel, StringComparer.OrdinalIgnoreCase)) item.Files.Add(rel);
            }

            foreach (var (toggle, letter) in assigned) item.Toggles[toggle.Name] = letter.ToString();

            WriteGroup(modRoot, item, baseEntry, variant, adopt);
            WriteRecord(modRoot, record);
            SyncContentAttributes(modRoot);
        }
        catch (Exception ex)
        {
            return Done(new Outcome(false, string.Format(
                ProteusLoc.Localize("Parts.Write.Failed.Fmt", "Writing failed: {0}"), ex.Message), 0, skipped));
        }

        return Done(new Outcome(true, "", patched.Count, skipped, item.GroupName, [.. patched.Keys]));
    }

    /// <summary>
    /// The mod's own IMC group these switches should be merged into, or null to write Proteus's own. An
    /// already-adopted group is looked up BY NAME: by identity the exclude-my-own-group rule would hide it.
    /// </summary>
    /// <param name="variant">The variant this item is worn at, for the pinned-variant case below.</param>
    private static PenumbraModMeta.GroupRef? AdoptionTarget(
        string modRoot, MeshToggleItem? item, int setId, string equipSlot, int variant)
    {
        var found = item?.AdoptedGroup is true
            ? ImcEntrySource.GroupNamed(modRoot, item.GroupName)
            : ImcEntrySource.AppliedGroupFor(modRoot, setId, equipSlot, item?.GroupName);

        if (found is not { } g) return null;

        // A group pinned to a variant the item is not worn at is not adopted: our bits there would never be
        // set, hiding the parts. Writing our own group is the lesser harm.
        bool allVariants = !g.Group.TryGetProperty("AllVariants", out var av)
                        || av.ValueKind != JsonValueKind.False;
        if (!allVariants
            && g.Group.TryGetProperty("Identifier", out var id) && id.ValueKind == JsonValueKind.Object
            && id.TryGetProperty("Variant", out var v) && v.TryGetInt32(out var pinned)
            && pinned != variant)
            return null;

        return g;
    }

    /// <summary>
    /// The option names in an adopted group that belong to its AUTHOR: everything Proteus does not own. A new
    /// switch must not reuse one. In a group not merged into yet, nothing is known to be Proteus's (#226).
    /// </summary>
    private static HashSet<string> AuthorOptionNames(JsonElement group, MeshToggleItem? item)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (group.TryGetProperty("Options", out var opts) && opts.ValueKind == JsonValueKind.Array)
            foreach (var o in opts.EnumerateArray())
                if (o.TryGetProperty("Name", out var n) && n.GetString() is { Length: > 0 } name)
                    names.Add(name);
        if (item?.AdoptedGroup is true) names.ExceptWith(item.Toggles.Keys);
        return names;
    }

    /// <summary>
    /// Two switches claiming one submesh, where at least one takes it whole, or null when all are disjoint.
    /// <see cref="Apply"/> would otherwise silently drop the finer claim.
    /// </summary>
    private static (string A, string B, string Part)? OverlappingClaim(IReadOnlyList<Plan> toggles)
    {
        for (int i = 0; i < toggles.Count; i++)
        for (int j = i + 1; j < toggles.Count; j++)
        foreach (var a in toggles[i].Parts)
        foreach (var b in toggles[j].Parts)
        {
            if (a.Mesh != b.Mesh || a.Submesh != b.Submesh) continue;
            // Two different islands of one submesh are fine — the split serves both in one pass.
            if (a.Island >= 0 && b.Island >= 0 && a.Island != b.Island) continue;
            return (toggles[i].Name, toggles[j].Name, a.Island < 0 ? a.Label : b.Label);
        }
        return null;
    }

    /// <summary>
    /// Apply every switch to one model: split what has to be split, then tag it. Splits run in ascending order
    /// with a running offset per mesh (a split renumbers only later submeshes); whole-submesh claims are
    /// resolved LAST, renumbered against the splits that happened.
    /// </summary>
    private static byte[] Apply(byte[] bytes, List<(Plan Toggle, char Letter)> assigned, char slot)
    {
        // (mesh, submesh) → ordinal → which switch claims it. -1 is "nothing claims this triangle".
        var claims = new Dictionary<(int Mesh, int Submesh), Dictionary<int, int>>();
        var whole = new Dictionary<(int Mesh, int Submesh), int>();

        for (int i = 0; i < assigned.Count; i++)
            foreach (var part in assigned[i].Toggle.Parts)
            {
                var key = (part.Mesh, part.Submesh);
                if (part.Island < 0) { whole[key] = i; continue; }
                if (!claims.TryGetValue(key, out var byOrdinal)) claims[key] = byOrdinal = [];
                foreach (var ordinal in part.Ordinals) byOrdinal[ordinal] = i;
            }

        // A switch that takes a whole submesh makes any island claim on it redundant.
        foreach (var key in whole.Keys) claims.Remove(key);

        // Which submeshes each switch will end up tagging.
        var byToggle = new Dictionary<int, List<(int Mesh, int Submesh)>>();

        // Records added per mesh, by the ORIGINAL submesh index, to renumber whole-submesh claims.
        var inserted = new Dictionary<int, List<(int At, int Added)>>();

        var edited = bytes;
        foreach (var mesh in claims.Keys.Select(k => k.Mesh).Distinct().OrderBy(m => m))
        {
            int shift = 0;
            foreach (var key in claims.Keys.Where(k => k.Mesh == mesh).OrderBy(k => k.Submesh))
            {
                var byOrdinal = claims[key];
                var (next, groups) = ModelAttributeWriter.SplitSubmesh(
                    edited, mesh, key.Submesh + shift, t => byOrdinal.TryGetValue(t, out var g) ? g : -1);
                edited = next;

                foreach (var (group, subs) in groups)
                    if (group >= 0)
                        Claim(byToggle, group).AddRange(subs.Select(s => (mesh, s)));

                // Every record beyond the first is new; later submeshes moved along by that many.
                int added = groups.Values.Sum(v => v.Count) - 1;
                if (!inserted.TryGetValue(mesh, out var list)) inserted[mesh] = list = [];
                list.Add((key.Submesh, added));
                shift += added;
            }
        }

        foreach (var ((mesh, submesh), toggle) in whole)
        {
            int at = submesh;
            if (inserted.TryGetValue(mesh, out var list))
                at += list.Where(s => s.At < submesh).Sum(s => s.Added);
            Claim(byToggle, toggle).Add((mesh, at));
        }

        foreach (var (toggle, letter) in assigned.Select((a, i) => (i, a.Letter)))
        {
            if (!byToggle.TryGetValue(toggle, out var list) || list.Count == 0) continue;
            edited = ModelAttributeWriter.AddAttribute(edited, $"atr_{slot}v_{letter}", list);
        }
        return edited;
    }

    private static List<(int Mesh, int Submesh)> Claim(
        Dictionary<int, List<(int Mesh, int Submesh)>> byToggle, int toggle)
    {
        if (!byToggle.TryGetValue(toggle, out var list)) byToggle[toggle] = list = [];
        return list;
    }

    /// <summary>
    /// Whether <paramref name="sibling"/> can take the same edit: every CLAIMED part is the same geometry there,
    /// with the same ordinals (not just counts), material and attribute mask. Vertex positions are not
    /// compared; sizes of a garment should differ there. Island claims match by island number.
    /// </summary>
    private static bool ClaimsLineUp(ModelParts sibling, IReadOnlyList<Plan> toggles)
    {
        foreach (var claim in toggles.SelectMany(t => t.Parts))
            if (!sibling.Parts.Any(p => PartClaims.LineUp(claim, p))) return false;
        return true;
    }

    /// <summary>
    /// Put the item's switches into a Penumbra IMC group — the author's own where there is one, otherwise a
    /// group of Proteus's own making.
    /// </summary>
    /// <param name="adopt">The author's group to merge into, or null. See <see cref="AdoptionTarget"/>.</param>
    private static void WriteGroup(
        string modRoot, MeshToggleItem item, ImcEntry baseEntry, int variant,
        PenumbraModMeta.GroupRef? adopt)
    {
        ushort ours = 0;
        var options = new List<(string Name, ushort Mask)>();
        foreach (var (name, letter) in item.Toggles.OrderBy(t => t.Value, StringComparer.Ordinal))
        {
            ushort bit = (ushort)(1 << (letter[0] - 'a'));
            ours |= bit;
            options.Add((name, bit));
        }

        // Our bits are CLEARED in the default entry and set by the options; see PenumbraModMeta.WriteImcGroup.
        var entry = baseEntry with { AttributeMask = (ushort)(baseEntry.AttributeMask & ~ours & 0x3FF) };

        // ── the author already has a group for this item: merge into it ──────
        //
        // Penumbra keeps only the FIRST IMC group reached per identifier and discards the rest, so outranking
        // the author would kill their options. Our switches go into their group instead.
        if (adopt is { } target)
        {
            item.AdoptedEntryMask ??= baseEntry.AttributeMask;
            var previous = item.AdoptedGroup is true ? null : item.GroupName;

            // Ours to replace only in a group they were merged into before: on a first merge every option there stays.
            IEnumerable<string> owned = item.AdoptedGroup is true ? item.Toggles.Keys : [];
            PenumbraModMeta.MergeImcGroup(
                modRoot, target, options, owned.ToHashSet(StringComparer.OrdinalIgnoreCase),
                entry.AttributeMask, baseEntry);

            item.GroupName = target.Name;
            item.AdoptedGroup = true;

            // A group Proteus wrote earlier for this item would keep killing the author's group: remove it.
            if (previous is { Length: > 0 }
                && !string.Equals(previous, target.Name, StringComparison.OrdinalIgnoreCase)
                && ImcEntrySource.GroupNamed(modRoot, previous) != null)
                PenumbraModMeta.DeleteGroup(modRoot, previous);
            return;
        }

        // ── nothing to merge into: our own group ─────────────────────────────

        // Every option ticked, so adding switches to a mod changes nothing until one is unticked.
        ulong allOn = options.Count >= 64 ? ulong.MaxValue : (1UL << options.Count) - 1;

        var identifier = new PenumbraModMeta.ImcIdentifier(
            item.Slot is "Ears" or "Neck" or "Wrists" or "RFinger" or "LFinger" ? "Accessory" : "Equipment",
            item.SetId, variant, item.Slot);

        // Still above any IMC group the mod has for this item (e.g. one pinned to another variant), since
        // Penumbra keeps only the first reached; reversal already wins ties for a later group.
        int priority = ImcEntrySource.MaxPriorityFor(modRoot, item.SetId, item.Slot, item.GroupName) + 1;

        // Last in the group array, which through that same Reverse is where a manipulation wants to be.
        PenumbraModMeta.WriteImcGroup(
            modRoot, PenumbraModMeta.GroupCount(modRoot), item.GroupName, identifier, entry, options, allOn,
            priority);
    }

    // ── revert ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Put every edited model back and drop the groups. Backups are deleted LAST so a failure stays retryable.
    /// A created group is deleted whole; from an adopted one only our options are removed and
    /// <see cref="MeshToggleItem.AdoptedEntryMask"/> is restored. A missing adopted group is not an error.
    /// </summary>
    public static Outcome Revert(string modRoot)
    {
        var record = ReadRecord(modRoot);
        if (record == null || record.Items.Count == 0)
            return new Outcome(false, ProteusLoc.Localize("Parts.Revert.Nothing",
                "This mod has no Proteus switches to remove."), 0, []);

        // Refused while a feature that edited the same model LATER holds its own backup; see ModelBackupOrder.
        // A file edited in turns with another feature is reported first, over every file: that undo can never succeed.
        if (ModelBackupOrder.FirstBlocker(modRoot, BackupSubdir,
                record.Items.SelectMany(i => i.Files).Distinct(StringComparer.OrdinalIgnoreCase)) is { } later)
            return new Outcome(false, ModelBackupOrder.BlockedMessage(later), 0, []);

        var skipped = new List<string>();
        var restoredFrom = new List<string>();
        var restored = new List<string>();
        var rels = record.Items.SelectMany(i => i.Files).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Every target and backup classified before the first write: one outside the mod is skipped, never touched.
        var at = new Dictionary<string, (string File, string Backup)>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in rels)
            if (ModPath.TryResolve(modRoot, rel, out var file) && ModPath.TryBackup(modRoot, BackupSubdir, rel, out var bak))
                at[rel] = (file, bak);
        foreach (var rel in rels)
        {
            if (!at.TryGetValue(rel, out var where)) { skipped.Add(rel); continue; }
            var backup = where.Backup;
            if (!File.Exists(backup)) { skipped.Add(rel); continue; }
            try
            {
                PenumbraModMeta.AtomicWrite(where.File, File.ReadAllBytes(backup));
                restoredFrom.Add(backup);
                restored.Add(rel);
            }
            catch { skipped.Add(rel); }
        }

        try
        {
            // Read once, and a manifest that is there but can't be read (held, garbled) fails the Undo: it must never read
            // as "the group is someone else's", or the record would go and Proteus's group stay in the mod for good.
            var manifest = ImcEntrySource.TryReadManifestImc(modRoot);
            if (manifest == null && File.Exists(Path.Combine(modRoot, PenumbraModMeta.MetaFile)))
                throw new IOException("meta.json could not be read");

            foreach (var i in record.Items)
            {
                // An item whose identity is known only ever touches a group of that name that edits it: a same-named
                // group for another item (or one that is not Imc at all) is someone else's and is left alone. An item
                // from an old record, whose identity is unknown, keeps the by-name behaviour.
                // DeleteGroup removes every group of the name, so a second group of that name (any type, any case) means
                // the group step is skipped rather than risk deleting someone else's.
                if (i.SetId >= 0 && i.Slot.Length > 0
                    && !(manifest != null
                         // GroupRef is a struct: the lookup is lifted to nullable, so "no such group" is null, never
                         // a default element.
                         && manifest.ImcGroups.Where(g => string.Equals(g.Name, i.GroupName, StringComparison.OrdinalIgnoreCase))
                                .Select(g => (PenumbraModMeta.GroupRef?)g).FirstOrDefault() is { } named
                         && ImcEntrySource.Matches(named.Group, i.SetId, i.Slot)
                         && manifest.AllGroupNames.Count(n => string.Equals(n, i.GroupName, StringComparison.OrdinalIgnoreCase)) == 1))
                    continue;
                if (i.AdoptedGroup is true && ImcEntrySource.GroupNamed(modRoot, i.GroupName) is { } theirs)
                {
                    // Merging with nothing to add is the removal. False means the group is left empty: delete it.
                    if (!PenumbraModMeta.MergeImcGroup(
                            modRoot, theirs, [], i.Toggles.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),
                            i.AdoptedEntryMask is { } m ? (ushort)(m & 0x3FF) : null, default))
                        PenumbraModMeta.DeleteGroup(modRoot, i.GroupName);
                    continue;
                }
                PenumbraModMeta.DeleteGroup(modRoot, i.GroupName);
            }
            SyncContentAttributes(modRoot);
        }
        catch (Exception ex)
        {
            // The models are back but the groups remain; every backup is still in place to retry from.
            return new Outcome(false, string.Format(
                ProteusLoc.Localize("Parts.Revert.Failed.Fmt",
                    "The models were restored, but the option group could not be removed: {0}"),
                ex.Message), restoredFrom.Count, skipped, Files: restored);
        }

        try { File.Delete(Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile)); } catch { }
        foreach (var backup in restoredFrom)
            try { File.Delete(backup); } catch { /* harmless leftover */ }
        ModelBackupOrder.ForgetUndone(modRoot, BackupSubdir);

        return new Outcome(true, "", restoredFrom.Count, skipped, Files: restored);
    }

    // ── imported mods ───────────────────────────────────────────────────────

    /// <summary>
    /// Bring an imported mod's sidecar <c>ContentAttributes</c> back in line with the IMC groups its manifest now
    /// has. An imported piece is appended onto a host accessory, so the game never applies this item's IMC mask to
    /// it; the composite hides parts itself from that list (<see cref="ContentPieceResolver.HiddenAttributes"/>),
    /// which the import wrote once. Rebuilt from the manifest rather than patched, so an adopted group, its changed
    /// default mask and a revert all come out right. A mod with no imported pieces is left alone.
    /// </summary>
    internal static void SyncContentAttributes(string modRoot)
    {
        if (SidecarDiscoveryService.TryReadMetadata(modRoot) is not { } meta
         || (meta.Content is not { Count: > 0 } && meta.ContentGroups is not { Count: > 0 }))
            return;

        var groups = ContentImportService.AttributeGroups(PenumbraPackage.Read(modRoot));

        // Edited in place, so every field this build does not know about survives.
        var path = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, SidecarDiscoveryService.MetadataFile);
        if (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path)) is not System.Text.Json.Nodes.JsonObject root)
            throw new InvalidDataException(string.Format(ProteusLoc.Localize("Parts.Write.NotJsonObject.Fmt",
                "{0} is not a JSON object."), path));

        // Whatever spelling the file uses: it is read case-insensitively.
        foreach (var key in root.Select(p => p.Key)
                     .Where(k => string.Equals(k, "ContentAttributes", StringComparison.OrdinalIgnoreCase)).ToList())
            root.Remove(key);
        if (groups != null)
            root["ContentAttributes"] = JsonSerializer.SerializeToNode(groups, ProteusJson.MetadataWrite);

        PenumbraModMeta.AtomicWrite(path, root.ToJsonString(ProteusJson.MetadataWrite));
    }

    // ── the record ──────────────────────────────────────────────────────────

    public static MeshToggleRecord? ReadRecord(string modRoot)
    {
        try
        {
            var path = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile);
            if (!File.Exists(path)) return null;
            var record = JsonSerializer.Deserialize<MeshToggleRecord>(File.ReadAllText(path));
            if (record == null) return null;

            // A pre-per-item record must still be undoable and RECOGNISED, so a later write updates its group.
            record.MigrateLegacy();
            // The record ships inside the mod, so its author controls it: a file outside the mod is dropped (ModPath).
            int dropped = 0;
            foreach (var item in record.Items)
            {
                dropped += (item.Files ??= []).RemoveAll(f => !ModPath.TryResolve(modRoot, f, out _));
                // Files still owed a cleanup (Reconcile): the same check, and only ever one of the item's own files.
                if (item.Unhealed is { } unhealed)
                {
                    dropped += unhealed.RemoveAll(u => !ModPath.TryResolve(modRoot, u, out _));
                    unhealed.RemoveAll(u => !item.Files.Any(f => SameRel(f, u)));
                    if (unhealed.Count == 0) item.Unhealed = null;
                }
            }
            ModPath.NoteDropped("part switches", modRoot, dropped);
            BackfillIdentity(modRoot, record);
            return record;
        }
        catch { return null; }
    }

    /// <summary>
    /// Give a legacy item back the set and slot it never recorded, read off the group it wrote. Without them
    /// <see cref="MeshToggleRecord.Find"/> cannot match it and a second, dead group for the same identifier is written.
    /// </summary>
    private static void BackfillIdentity(string modRoot, MeshToggleRecord record)
    {
        foreach (var item in record.Items)
        {
            if (item.SetId >= 0 && item.Slot.Length > 0) continue;
            if (item.GroupName.Length == 0) continue;
            if (ImcEntrySource.IdentityOfGroup(modRoot, item.GroupName) is not { } id) continue;
            item.SetId = id.SetId;
            item.Slot = id.Slot;
        }
    }

    private static void WriteRecord(string modRoot, MeshToggleRecord record)
    {
        var dir = Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir);
        Directory.CreateDirectory(dir);
        // Nulls suppressed so the read-only legacy fields are not written back.
        PenumbraModMeta.AtomicWrite(Path.Combine(dir, RecordFile),
            JsonSerializer.Serialize(record, new JsonSerializerOptions
            {
                WriteIndented = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            }));
    }

    /// <summary>
    /// Copy a model aside before its first edit only, so revert always restores the author's file.
    /// </summary>
    /// <param name="file">The model, resolved inside the mod (<see cref="ModPath"/>).</param>
    /// <param name="backup">Its backup, resolved inside <see cref="BackupSubdir"/>.</param>
    private static void Backup(string file, string backup)
    {
        if (File.Exists(backup)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.Copy(file, backup);
    }

    /// <summary>
    /// The letter an attribute name carries for this slot: <c>atr_<b>t</b>v_a</c> on a top, <c>atr_<b>d</b>v_a</c>
    /// on legs. The game matches an IMC bit to an attribute BY NAME, so a wrong letter is never looked at. It is
    /// the first letter of the slot's path suffix (Penumbra's <c>ShapeAttributeManager.AccessoryByte</c>).
    /// </summary>
    internal static char? AttributeSlotLetter(string label) => label switch
    {
        "Head" => 'm',
        "Body" => 't',
        "Hands" => 'g',
        "Legs" => 'd',
        "Feet" => 's',
        "Earrings" => 'e',
        "Necklace" => 'n',
        "Bracelets" => 'w',
        "Right ring" or "Left ring" => 'r',
        _ => null,
    };

    /// <summary>Penumbra's own <c>EquipSlot</c> spelling for one of <see cref="ContentSlot"/>'s labels.</summary>
    internal static string? PenumbraEquipSlot(string label) => label switch
    {
        "Head" => "Head",
        "Body" => "Body",
        "Hands" => "Hands",
        "Legs" => "Legs",
        "Feet" => "Feet",
        "Earrings" => "Ears",
        "Necklace" => "Neck",
        "Bracelets" => "Wrists",
        "Right ring" => "RFinger",
        "Left ring" => "LFinger",
        _ => null,
    };
}
