using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Proteus.Services;

/// <summary>
/// The cleanup of switches the user deleted in Penumbra. A switch is an attribute tag on the model plus an option
/// that sets its IMC bit; delete the option (or its whole group) in Penumbra and the tag and the <c>parts.json</c>
/// entry stay behind: the piece keeps its "author switch" flag, a group that survives keeps the bit cleared so the
/// piece never draws, and the next write leaves that letter taken and writes the deleted option back. This finds
/// those switches by what the manifest still DRIVES (<see cref="ImcEntrySource.BitsDrivenFor"/>), never by option
/// name, and undoes what is left of them in place.
/// <para/>
/// What it never does: restore or delete a backup, an edit stamp or <c>parts.json</c> (Undo stays available and
/// <see cref="ModelBackupOrder"/> consistent); write a file another feature edited later (that file waits in
/// <see cref="MeshToggleItem.Unhealed"/> until the feature is undone); clear a name the file's pre-switch backup
/// already declared (the author's own); remove an option or move a group.
/// </summary>
internal sealed partial class MeshToggleService
{
    /// <summary>A file the cleanup could not clear because <paramref name="Feature"/> edited it later.</summary>
    /// <param name="Shown">Whether the piece still draws meanwhile: true only when Proteus's own group survives,
    /// since its default bit is set back.</param>
    internal readonly record struct Blocked(string Rel, string Feature, bool Shown);

    /// <summary>What a cleanup would do, worked out without reading any model.</summary>
    /// <param name="IsEmpty">Nothing to do: no switch newly deleted, no file to clear, no group to change.</param>
    /// <param name="CandidateFiles">Files the cleanup would read and may write; never a blocked one.</param>
    internal sealed record ReconcilePlan(bool IsEmpty, IReadOnlySet<string> CandidateFiles, IReadOnlyList<Blocked> Blocked)
    {
        public static readonly ReconcilePlan Empty =
            new(true, new HashSet<string>(StringComparer.OrdinalIgnoreCase), []);
    }

    /// <summary>What a cleanup did.</summary>
    /// <param name="Dropped">Switch names taken out of the record.</param>
    /// <param name="Files">Model files rewritten, mod-relative.</param>
    /// <param name="ManifestChanged">A group's default entry was rewritten.</param>
    /// <param name="Retry">Files that could not be read or written now (in use): kept in
    /// <see cref="MeshToggleItem.Unhealed"/> and tried again by the next pass.</param>
    internal sealed record ReconcileOutcome(
        bool Changed, IReadOnlyList<string> Dropped, IReadOnlyList<string> Files, IReadOnlyList<Blocked> Blocked,
        bool ManifestChanged, IReadOnlyList<string> Retry)
    {
        public static readonly ReconcileOutcome None = new(false, [], [], [], false, []);

        /// <summary>Whether there is anything to tell the user: a change, or a file still to clean.</summary>
        public bool Worth => Changed || Retry.Count > 0;
    }

    /// <summary>One item's share of the cleanup.</summary>
    private sealed class ItemWork(MeshToggleItem item, char slotLetter)
    {
        public MeshToggleItem Item { get; } = item;
        public char SlotLetter { get; } = slotLetter;
        public List<(string Name, string Letter)> Dead { get; } = [];
        /// <summary>Dead letters and retired ones nothing drives: the names a file may lose.</summary>
        public List<string> HealLetters { get; } = [];
        public List<string> Candidates { get; } = [];
        public List<Blocked> Blocked { get; } = [];
        /// <summary>A group default mask to write, by group name.</summary>
        public List<(string Group, ushort Mask)> Masks { get; } = [];
        public bool MergedGroupGone { get; set; }
        /// <summary>The record's group name is taken by a group that is not this item's (another item's, or not
        /// <c>Imc</c>): the item must move to a name of its own before anything writes by that name.</summary>
        public bool ForeignName { get; set; }
    }

    /// <summary>
    /// Whether the record has anything a cleanup could act on: a live switch to check, a retired letter or a file
    /// still to heal. Reads only <c>parts.json</c>, so a mod without one costs a file probe.
    /// </summary>
    public static bool HasWork(string modRoot)
        => ReadRecord(modRoot) is { } record && HasWork(record);

    private static bool HasWork(MeshToggleRecord record)
        => record.Items.Any(i => i.Toggles.Count > 0 || i.Retired is { Count: > 0 } || i.Unhealed is { Count: > 0 });

    /// <summary>
    /// What <see cref="Reconcile"/> would do, without reading or writing a model: backup times and edit stamps only.
    /// <see cref="ReconcilePlan.Empty"/> when there is nothing to do or the manifest can't be read.
    /// </summary>
    /// <param name="waitIfHeld">Retry a held manifest for a moment; false on the draw thread.</param>
    public static ReconcilePlan PlanReconcile(string modRoot, bool waitIfHeld = true)
    {
        if (ReadRecord(modRoot) is not { } record || !HasWork(record)) return ReconcilePlan.Empty;
        if (Compute(modRoot, record, waitIfHeld) is not { } work) return ReconcilePlan.Empty;
        return PlanOf(work);
    }

    private static ReconcilePlan PlanOf(List<ItemWork> work)
    {
        var candidates = new HashSet<string>(work.SelectMany(w => w.Candidates), StringComparer.OrdinalIgnoreCase);
        var blocked = work.SelectMany(w => w.Blocked).ToList();
        bool empty = candidates.Count == 0
                     && work.All(w => w.Dead.Count == 0 && w.Masks.Count == 0 && !w.ForeignName);
        return empty ? ReconcilePlan.Empty with { Blocked = blocked } : new ReconcilePlan(false, candidates, blocked);
    }

    /// <summary>
    /// Clear what is left of switches deleted in Penumbra: their tags from the model files Proteus wrote them into (in
    /// place, <see cref="ModelAttributeWriter.ClearAttribute"/>), their bits back into Proteus's own surviving group's
    /// default entry so the piece draws, the author's original default bits into a merged group, and their names out of
    /// the record (letters kept in <see cref="MeshToggleItem.Retired"/>). Live switches are left exactly as they are. A
    /// no-op returning <see cref="ReconcileOutcome.None"/> when there is no record, nothing to do, the folder is legacy,
    /// or the manifest is missing, held or unreadable. Never throws.
    /// </summary>
    /// <param name="waitIfHeld">Retry a held manifest for a moment; false on the draw thread.</param>
    public static ReconcileOutcome Reconcile(string modRoot, bool waitIfHeld = true)
    {
        if (ReadRecord(modRoot) is not { } record || !HasWork(record)) return ReconcileOutcome.None;
        if (Compute(modRoot, record, waitIfHeld) is not { } work || PlanOf(work).IsEmpty) return ReconcileOutcome.None;

        var files = new List<string>();
        var dropped = new List<string>();
        var blocked = new List<Blocked>();
        var retry = new List<string>();
        bool manifestChanged = false, recordChanged = false;

        foreach (var w in work)
        {
            var item = w.Item;
            foreach (var b in w.Blocked)
            {
                blocked.Add(b);
                recordChanged |= AddUnhealed(item, b.Rel);
            }

            foreach (var rel in w.Candidates)
            {
                switch (ClearFile(modRoot, rel, w.SlotLetter, w.HealLetters, waitIfHeld))
                {
                    case ClearResult.Written:
                        files.Add(rel);
                        recordChanged |= RemoveUnhealed(item, rel);
                        break;
                    case ClearResult.Clean:
                        recordChanged |= RemoveUnhealed(item, rel);
                        break;
                    case ClearResult.Unreadable:
                        recordChanged |= AddUnhealed(item, rel);
                        retry.Add(rel);
                        break;
                    case ClearResult.Malformed:
                        // Refresh would not help: kept for a later pass (a reinstall may fix it), never said "in use".
                        recordChanged |= AddUnhealed(item, rel);
                        break;
                    case ClearResult.Gone:
                    case ClearResult.NoBackup:
                        // Without the pre-switch copy there is no telling Proteus's name from the author's: left alone.
                        recordChanged |= RemoveUnhealed(item, rel);
                        break;
                }
            }

            bool maskFailed = false;
            foreach (var (group, mask) in w.Masks)
            {
                try { manifestChanged |= PenumbraModMeta.SetImcDefaultMask(modRoot, group, item.SetId, item.Slot, mask); }
                catch (Exception ex)
                {
                    maskFailed = true;
                    Plugin.Log?.Warning("[Proteus] part switches: default entry of {0} not updated ({1})", group, ex.Message);
                }
            }

            // The author's group gets their bits back only while a switch is dead (a retired letter is not restored
            // again, so a later edit of theirs is never overwritten): a failed write keeps the dead switches recorded,
            // and the next pass tries again.
            if (maskFailed && item.AdoptedGroup is true) continue;

            foreach (var (name, letter) in w.Dead)
            {
                item.Toggles.Remove(name);
                item.Retired ??= [];
                if (!item.Retired.Contains(letter, StringComparer.Ordinal)) item.Retired.Add(letter);
                dropped.Add(name);
                recordChanged = true;
            }

            // The author's group this item was merged into is gone and nothing of ours is left: the next write must
            // make a group of Proteus's own, under a name nothing else in the mod uses.
            // So is an item whose name another item's group (or a non-Imc group) now holds, live switches or not: a
            // write by that name would replace that group (WriteImcGroup replaces by name).
            if (w.ForeignName || (w.MergedGroupGone && item.Toggles.Count == 0))
            {
                item.AdoptedGroup = null;
                item.AdoptedEntryMask = null;
                item.GroupName = UniqueGroupName(GroupNameFor(SlotLabelOf(item.Slot) ?? item.Slot), record, item, modRoot);
                recordChanged = true;
            }

            // Files no longer the item's need no healing.
            if (item.Unhealed is { } unhealed
                && unhealed.RemoveAll(u => !item.Files.Any(f => SameRel(f, u))) > 0) recordChanged = true;
            if (item.Unhealed is { Count: 0 }) item.Unhealed = null;
        }

        try
        {
            if (recordChanged) WriteRecord(modRoot, record);
            if (recordChanged || files.Count > 0 || manifestChanged) SyncContentAttributes(modRoot);
        }
        catch (Exception ex)
        {
            // The models are cleared; the next pass finds the same switches dead and finishes the record.
            Plugin.Log?.Warning("[Proteus] part switches: record after cleanup not written ({0})", ex.Message);
        }

        bool changed = recordChanged || files.Count > 0 || manifestChanged;
        if (changed)
            Plugin.Log?.Information("[Proteus] part switches deleted in Penumbra cleared: {0} switch(es), {1} file(s){2}{3}",
                dropped.Count, files.Count, blocked.Count > 0 ? $", {blocked.Count} held by a later edit" : "",
                retry.Count > 0 ? $", {retry.Count} in use (retried later)" : "");
        return changed || retry.Count > 0
            ? new ReconcileOutcome(changed, dropped, files, blocked, manifestChanged, retry)
            : ReconcileOutcome.None;
    }

    /// <summary>
    /// Every item's share of the cleanup, worked out from the record, the manifest and backup times only. Null when
    /// the folder is legacy or the manifest can't be read: an unreadable manifest must never read as "no groups".
    /// </summary>
    private static List<ItemWork>? Compute(string modRoot, MeshToggleRecord record, bool waitIfHeld)
    {
        if (PenumbraModMeta.IsLegacyFolder(modRoot, waitIfHeld)) return null;
        if (ImcEntrySource.TryReadManifestImc(modRoot, waitIfHeld) is not { } manifest) return null;

        var work = new List<ItemWork>();
        foreach (var item in record.Items)
        {
            // An item whose identity is unknown can't be matched to a group: left alone.
            if (item.SetId < 0 || item.Slot.Length == 0 || SlotLetterOf(item.Slot) is not { } slotLetter) continue;

            ushort driven = ImcEntrySource.BitsDrivenFor(manifest, item.SetId, item.Slot);
            var w = new ItemWork(item, slotLetter);
            ushort deadBits = 0, healBits = 0;

            foreach (var (name, letter) in item.Toggles)
            {
                if (Bit(letter) is not { } bit || (driven & bit) != 0) continue;
                w.Dead.Add((name, letter));
                deadBits |= bit;
            }
            foreach (var letter in item.Retired ?? [])
                if (Bit(letter) is { } bit && (driven & bit) == 0) healBits |= bit;
            healBits |= deadBits;
            for (int i = 0; i < 10; i++)
                if ((healBits & (1 << i)) != 0) w.HealLetters.Add(((char)('a' + i)).ToString());

            // Files to clear: all of the item's when a switch just died; otherwise only the ones a later edit held.
            var raw = new List<string>();
            if (deadBits != 0) raw.AddRange(item.Files);
            if (healBits != 0) raw.AddRange(item.Unhealed ?? []);

            // The item's own group: the recorded name AND this item's set and slot. A same-named group for another item
            // (or a non-Imc group of that name) is never read, written or counted as ours.
            var named = manifest.ImcGroups
                .Where(g => string.Equals(g.Name, item.GroupName, StringComparison.OrdinalIgnoreCase)).ToList();
            var mine = named.Where(g => ImcEntrySource.Matches(g.Group, item.SetId, item.Slot)).ToList();
            PenumbraModMeta.GroupRef? found = mine.Count == 1 ? mine[0] : null;
            bool groupThere = found != null;
            w.ForeignName = !groupThere
                && manifest.AllGroupNames.Any(n => string.Equals(n, item.GroupName, StringComparison.OrdinalIgnoreCase));
            bool merged = item.AdoptedGroup is true;
            bool shown = groupThere && !merged;

            foreach (var rel in raw.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!ModPath.TryResolve(modRoot, rel, out _)) continue;
                if (ModelBackupOrder.LaterEdit(modRoot, BackupSubdir, rel) is { } later)
                    w.Blocked.Add(new Blocked(rel, later.Name, shown));
                else if (healBits != 0)
                    w.Candidates.Add(rel);
            }

            if (found is { } group && ImcEntrySource.EntryOf(group.Group) is { } entry)
            {
                ushort current = entry.AttributeMask;
                if (!merged)
                {
                    // Our own group: the dead bits set back, so the piece draws whether or not its tag could be cleared.
                    ushort want = (ushort)(current | healBits);
                    if (want != current) w.Masks.Add((group.Name, want));
                }
                else if (deadBits != 0 && item.AdoptedEntryMask is { } original)
                {
                    // The author's group: their original bits back where ours were, nothing else touched.
                    ushort want = (ushort)((current & ~deadBits) | (original & deadBits & 0x3FF));
                    if (want != current) w.Masks.Add((group.Name, want));
                }
            }
            w.MergedGroupGone = merged && !groupThere;

            work.Add(w);
        }
        return work;
    }

    /// <summary>What clearing one file did. <see cref="Unreadable"/>: in use now (read or write failed), retried by the
    /// next pass. <see cref="Malformed"/>: not readable as a model; kept unhealed but never offered for a retry.</summary>
    private enum ClearResult { Clean, Written, Unreadable, Malformed, NoBackup, Gone }

    /// <summary>
    /// Clear <paramref name="letters"/>' names from one file, except names its pre-switch backup already declared.
    /// </summary>
    /// <param name="waitIfHeld">Retry a file in use for a moment; false on the draw thread, where one attempt is made
    /// and a file in use is left for the next pass.</param>
    private static ClearResult ClearFile(string modRoot, string rel, char slotLetter, IReadOnlyList<string> letters,
                                         bool waitIfHeld)
    {
        if (!ModPath.TryResolve(modRoot, rel, out var file)
            || !ModPath.TryBackup(modRoot, BackupSubdir, rel, out var backup)
            || !File.Exists(backup))
        {
            Plugin.Log?.Information("[Proteus] part switches: {0} has no backup to tell its own names from ours; not cleared", rel);
            return ClearResult.NoBackup;
        }

        string[] original;
        try { original = SecondSkinWriter.Parse(File.ReadAllBytes(backup)).AttrNames; }
        catch (Exception ex)
        {
            Plugin.Log?.Information("[Proteus] part switches: backup of {0} unreadable ({1}); not cleared", rel, ex.Message);
            return ClearResult.NoBackup;
        }

        // Removed from the mod (Penumbra's "remove unused files", a reinstall): nothing left to heal.
        if (!File.Exists(file)) return ClearResult.Gone;

        byte[] bytes;
        try { bytes = File.ReadAllBytes(file); }
        catch (FileNotFoundException) { return ClearResult.Gone; }
        catch (DirectoryNotFoundException) { return ClearResult.Gone; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ClearResult.Unreadable; }

        byte[] edited = bytes;
        try
        {
            foreach (var letter in letters)
            {
                var name = $"atr_{slotLetter}v_{letter}";
                if (original.Contains(name, StringComparer.Ordinal)) continue;   // the author's, not ours
                edited = ModelAttributeWriter.ClearAttribute(edited, name);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log?.Warning("[Proteus] part switches: {0} could not be read as a model ({1})", rel, ex.Message);
            return ClearResult.Malformed;
        }

        if (edited.AsSpan().SequenceEqual(bytes)) return ClearResult.Clean;
        try
        {
            PenumbraModMeta.AtomicWrite(file, edited, maxRetries: waitIfHeld ? 5 : 0);
        }
        catch (Exception ex)
        {
            Plugin.Log?.Warning("[Proteus] part switches: {0} not written ({1})", rel, ex.Message);
            return ClearResult.Unreadable;
        }
        ModelBackupOrder.NoteEdit(modRoot, BackupSubdir, rel, bytes, edited);
        return ClearResult.Written;
    }

    private static bool AddUnhealed(MeshToggleItem item, string rel)
    {
        item.Unhealed ??= [];
        if (item.Unhealed.Any(u => SameRel(u, rel))) return false;
        item.Unhealed.Add(rel);
        return true;
    }

    private static bool RemoveUnhealed(MeshToggleItem item, string rel)
        => item.Unhealed is { } u && u.RemoveAll(x => SameRel(x, rel)) > 0;

    /// <summary>One IMC attribute letter's bit, or null for anything but a..j.</summary>
    private static ushort? Bit(string letter)
        => letter.Length == 1 && letter[0] is >= 'a' and <= 'j' ? (ushort)(1 << (letter[0] - 'a')) : null;

    /// <summary>Two mod-relative paths naming the same file, whatever their slashes or case.</summary>
    internal static bool SameRel(string a, string b)
        => string.Equals(a.Replace('\\', '/'), b.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>The attribute slot letter for Penumbra's <c>EquipSlot</c> spelling, or null.</summary>
    internal static char? SlotLetterOf(string equipSlot)
        => SlotLabelOf(equipSlot) is { } label ? AttributeSlotLetter(label) : null;

    /// <summary><see cref="ContentSlot"/>'s label for Penumbra's <c>EquipSlot</c> spelling; the inverse of
    /// <see cref="PenumbraEquipSlot"/>.</summary>
    internal static string? SlotLabelOf(string equipSlot) => equipSlot switch
    {
        "Head" => "Head",
        "Body" => "Body",
        "Hands" => "Hands",
        "Legs" => "Legs",
        "Feet" => "Feet",
        "Ears" => "Earrings",
        "Neck" => "Necklace",
        "Wrists" => "Bracelets",
        "RFinger" => "Right ring",
        "LFinger" => "Left ring",
        _ => null,
    };

    /// <summary>
    /// <paramref name="stem"/>, or with " 2", " 3", … appended, so no other record item's group and no group in the
    /// manifest has the name (case-insensitively). A group is written by name, so a shared one would overwrite another
    /// item's live switches.
    /// </summary>
    private static string UniqueGroupName(string stem, MeshToggleRecord record, MeshToggleItem self, string modRoot)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var other in record.Items)
            if (!ReferenceEquals(other, self) && other.GroupName.Length > 0) taken.Add(other.GroupName);
        foreach (var g in PenumbraModMeta.TryReadGroups(modRoot) ?? []) taken.Add(g.Name);

        var name = stem;
        for (int n = 2; taken.Contains(name); n++) name = $"{stem} {n}";
        return name;
    }
}
