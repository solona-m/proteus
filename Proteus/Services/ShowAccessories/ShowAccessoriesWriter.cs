using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Proteus.Localization;
using static Proteus.Services.ShowAccessories.ShowAccessoriesPlan;

namespace Proteus.Services.ShowAccessories;

/// <summary>
/// Writes "Show necklaces and bracelets" into a worn mod: its chest piece's EQP Body entries, recorded in
/// <c>Proteus/showaccessories.json</c> with what each held before, so Undo puts back exactly what is still as written.
/// SENSITIVE: it edits users' mods. Every write, reconcile and undo holds <see cref="ModManifestLock.Gate"/>; the record is
/// written first (<see cref="ItemEntry.Pending"/>), then the manifest in one all-or-nothing edit.
/// </summary>
internal static class ShowAccessoriesWriter
{
    internal const string RecordFile = "showaccessories.json";
    private const int RecordVersion = 1;

    internal sealed class Record
    {
        public int Version { get; set; } = RecordVersion;
        /// <summary>The mod's <see cref="VariantRepointPlan.Fingerprint"/> when the record was last settled against it.</summary>
        public string Fingerprint { get; set; } = "";
        public List<ItemEntry> Items { get; set; } = [];
        /// <summary>Pieces the user undid (<see cref="KeyOf"/>): left alone until "Show for what I'm wearing now".</summary>
        public List<string> Declined { get; set; } = [];

        public ItemEntry? Find(int setId) => Items.FirstOrDefault(i => i.SetId == setId);
        public bool IsDeclined(int setId) => Declined.Contains(KeyOf(setId), StringComparer.OrdinalIgnoreCase);
    }

    internal sealed class ItemEntry
    {
        public int SetId { get; set; }
        /// <summary>The record is ahead of the manifest: the next reconcile settles which of the two writes landed.</summary>
        public bool Pending { get; set; }
        /// <summary>Someone changed an entry of ours: theirs stands, whatever files the mod gains afterwards, until "Show for
        /// what I'm wearing now".</summary>
        public bool ChangedSince { get; set; }
        /// <summary>Entries of ours whose option or container is gone: an undo counts them as not put back.</summary>
        public int Dropped { get; set; }
        public List<EqpRecord> Entries { get; set; } = [];
    }

    internal sealed class EqpRecord
    {
        public string Group { get; set; } = "";
        public string? Option { get; set; }
        public int? Index { get; set; }
        /// <summary>What the entry held; null when Proteus added it.</summary>
        public ulong? Before { get; set; }
        public ulong After { get; set; }
        /// <summary>A body refit copied it from ours: when the size goes, nothing of the mod's own is lost.</summary>
        public bool Adopted { get; set; }

        [JsonIgnore] public PenumbraModMeta.ContainerRef Ref => new(Group, Option, Index);

        public static EqpRecord From(PenumbraModMeta.ContainerRef at, ulong? before, ulong after)
            => new() { Group = at.Group, Option = at.Option, Index = at.Index, Before = before, After = after };
    }

    internal static string KeyOf(int setId) => $"e{setId:D4} {BodySlot}";

    private static string RecordPath(string modRoot) => Path.Combine(modRoot, SidecarDiscoveryService.SidecarSubdir, RecordFile);

    private static readonly JsonSerializerOptions RecordJson = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// The record: true with null when there is none, false when it is there but cannot be read or a newer version wrote it.
    /// A write never takes an unreadable record for a missing one.
    /// </summary>
    internal static bool TryReadRecord(string modRoot, out Record? record)
    {
        record = null;
        try
        {
            var at = RecordPath(modRoot);
            if (!File.Exists(at)) return true;
            var read = JsonSerializer.Deserialize<Record>(File.ReadAllText(at));
            if (read is not { Version: <= RecordVersion, Items: not null, Declined: not null }
                || read.Items.Any(i => i?.Entries == null || i.Entries.Any(e => e?.Group == null)))
                return false;
            record = read;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    private static void WriteRecord(string modRoot, Record r)
    {
        r.Version = RecordVersion;
        r.Items.RemoveAll(i => i.Entries.Count == 0);
        if (r.Items.Count == 0 && r.Declined.Count == 0) { DeleteRecord(modRoot); return; }
        var at = RecordPath(modRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(at)!);
        PenumbraModMeta.AtomicWrite(at, JsonSerializer.Serialize(r, RecordJson));
    }

    private static void DeleteRecord(string modRoot)
    {
        var at = RecordPath(modRoot);
        if (File.Exists(at)) File.Delete(at);
        // A folder made for this record alone goes with it.
        var dir = Path.GetDirectoryName(at)!;
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* harmless */ }
    }

    private static bool IsBody(PenumbraModMeta.ContainerEqp e, int setId)
        => e.SetId == setId && string.Equals(e.Slot, BodySlot, StringComparison.OrdinalIgnoreCase);

    private static string Unreadable(string what)
        => string.Format(ProteusLoc.Localize("Service.ModMeta.Unreadable.Fmt",
            "The manifest of {0} could not be read, so it was not changed."), what);

    // ── reconcile ───────────────────────────────────────────────────────────

    /// <summary>How the recorded pieces stand against the mod as it is now.</summary>
    /// <param name="Readable">False when the record or the manifest could not be read: nothing was changed.</param>
    /// <param name="ChangedSince">Recorded sets with an entry someone changed since.</param>
    /// <param name="Dropped">Per set, recorded entries this pass found without their option or container.</param>
    internal sealed record Reconciled(bool Readable, IReadOnlySet<int> ChangedSince, IReadOnlyDictionary<int, int> Dropped);

    /// <summary>
    /// Settle the record against the manifest; never edits the manifest. An entry still as written stays, one whose container
    /// is gone is dropped, one changed since marks its piece. A piece with no entry left as written is forgotten when the
    /// mod's content changed with it (an author's update: judged afresh), but not once it was seen changed on its own: that
    /// was someone's choice, and the files Proteus itself adds later don't undo it. A size Proteus refitted from a corrected option carries
    /// the corrected entry, and is adopted so Undo covers it. Written only when something changed.
    /// </summary>
    /// <param name="vanillaBody">The game's Body entry for a set, or null when its table cannot be read.</param>
    internal static Reconciled Reconcile(string modRoot, Func<int, ulong?> vanillaBody)
    {
        var changed = new HashSet<int>();
        var dropped = new Dictionary<int, int>();
        lock (ModManifestLock.Gate)
        {
            if (!TryReadRecord(modRoot, out var r)) return new Reconciled(false, changed, dropped);
            if (r == null || r.Items.Count == 0) return new Reconciled(true, changed, dropped);
            if (!File.Exists(Path.Combine(modRoot, PenumbraModMeta.MetaFile)) || PenumbraModMeta.IsLegacyFolder(modRoot)
                || PenumbraModMeta.TryReadContainerEqp(modRoot) is not { } mod)
                return new Reconciled(false, changed, dropped);

            var was = JsonSerializer.Serialize(r, RecordJson);
            var print = VariantRepointPlan.Fingerprint(modRoot);
            foreach (var item in r.Items.ToList())
            {
                int intact = 0, other = 0;
                foreach (var e in item.Entries.ToList())
                {
                    if (!mod.Containers.Any(c => c.SameAs(e.Ref)))
                    {
                        item.Entries.Remove(e);
                        if (e.Adopted) continue;
                        item.Dropped++;
                        dropped[item.SetId] = dropped.GetValueOrDefault(item.SetId) + 1;
                        continue;
                    }
                    ulong? now = EntryAt(mod, e.Ref, item.SetId);
                    if (now == e.After) intact++;
                    // The manifest write never landed: it was not ours to record.
                    else if (item.Pending && now == e.Before) item.Entries.Remove(e);
                    // Nor a second write over our first: what the first one left still stands. Not on a piece someone had
                    // changed: only an undo is pending there, and a value it did not write is theirs.
                    else if (item.Pending && !item.ChangedSince && now is { } n && ((n ^ e.After) & ~Both) == 0) { e.After = n; intact++; }
                    else other++;
                }
                item.Pending = false;
                if (item.Entries.Count == 0) { r.Items.Remove(item); continue; }
                if (intact == 0 && !item.ChangedSince && print.Length > 0 && print != r.Fingerprint) { r.Items.Remove(item); continue; }
                item.ChangedSince = other > 0;
                if (other > 0) changed.Add(item.SetId);
                Adopt(modRoot, item, mod, vanillaBody);
            }
            if (print.Length > 0) r.Fingerprint = print;
            if (JsonSerializer.Serialize(r, RecordJson) != was) WriteRecord(modRoot, r);
            return new Reconciled(true, changed, dropped);
        }
    }

    private static ulong? EntryAt(PenumbraModMeta.EqpSnapshot mod, PenumbraModMeta.ContainerRef at, int setId)
        => mod.Entries.Where(x => x.Container.SameAs(at) && IsBody(x, setId)).Select(x => (ulong?)x.Entry).FirstOrDefault();

    /// <summary>
    /// Record the entries a body refit copied from ours: an option Proteus's refits made, not recorded yet, holding a value
    /// we wrote for the same piece. A copy the user made by hand is theirs.
    /// </summary>
    private static void Adopt(string modRoot, ItemEntry item, PenumbraModMeta.EqpSnapshot mod, Func<int, ulong?> vanillaBody)
    {
        var candidates = mod.Entries.Where(x => IsBody(x, item.SetId) && !x.Container.IsDefault
                                                && !item.Entries.Any(e => e.Ref.SameAs(x.Container))).ToList();
        if (candidates.Count == 0 || BodyRetargetWriter.ReadRecord(modRoot) is not { } refits) return;
        foreach (var x in candidates)
        {
            if (!refits.Options.Any(o => x.Container.SameAs(new PenumbraModMeta.ContainerRef(refits.GroupOf(o), o.Name)))) continue;
            if (item.Entries.FirstOrDefault(e => e.After == x.Entry) is not { } source) continue;
            if ((source.Before ?? vanillaBody(item.SetId)) is not { } before) continue;
            var adopted = EqpRecord.From(x.Container, x.Entry & ~(x.Entry & ~before & Both), x.Entry);
            adopted.Adopted = true;
            item.Entries.Add(adopted);
        }
    }

    // ── apply ───────────────────────────────────────────────────────────────

    internal enum Applied { Written, Stopped, Changed, RecordUnreadable, Failed }

    /// <summary>
    /// Write one piece's edits: the record first, then the manifest, then the record settled. A manifest that no longer
    /// holds what the edits were planned on is left as it is (<see cref="Applied.Changed"/>), and so is the record.
    /// </summary>
    internal static Applied Apply(string modRoot, int setId, IReadOnlyList<PenumbraModMeta.EqpEdit> edits, Func<bool> mayWrite,
                                  out string message)
    {
        message = "";
        lock (ModManifestLock.Gate)
        {
            if (!mayWrite()) return Applied.Stopped;
            if (edits.Count == 0) return Applied.Changed;
            string? snapshot;
            Record? r;
            try { snapshot = File.Exists(RecordPath(modRoot)) ? File.ReadAllText(RecordPath(modRoot)) : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { message = ex.Message; return Applied.RecordUnreadable; }
            if (!TryReadRecord(modRoot, out r)) return Applied.RecordUnreadable;
            r ??= new Record();

            if (r.Find(setId) is not { } item) r.Items.Add(item = new ItemEntry { SetId = setId });
            foreach (var e in edits)
            {
                // An entry of ours corrected again still goes back to what the author had.
                if (item.Entries.FirstOrDefault(x => x.Ref.SameAs(e.Container)) is { } have) have.After = e.After!.Value;
                else item.Entries.Add(EqpRecord.From(e.Container, e.Before, e.After!.Value));
            }
            item.Pending = true;
            try
            {
                WriteRecord(modRoot, r);
                if (!PenumbraModMeta.EditEqp(modRoot, edits))
                {
                    Restore(modRoot, snapshot);
                    return Applied.Changed;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                           or JsonException or PenumbraModMeta.LegacyFolderException)
            {
                message = ex.Message;
                Restore(modRoot, snapshot);
                return Applied.Failed;
            }
            item.Pending = false;
            r.Fingerprint = VariantRepointPlan.Fingerprint(modRoot);
            try { WriteRecord(modRoot, r); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* stays pending: the next reconcile settles it */ }
            return Applied.Written;
        }
    }

    private static void Restore(string modRoot, string? snapshot)
    {
        try
        {
            if (snapshot == null) DeleteRecord(modRoot);
            else PenumbraModMeta.AtomicWrite(RecordPath(modRoot), snapshot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the next reconcile settles it */ }
    }

    // ── undo ────────────────────────────────────────────────────────────────

    internal enum Undone { Restored, NothingRecorded, Failed }

    /// <summary>
    /// Put back, in one write, every entry of a piece that is still as Proteus left it, then forget the piece and (by
    /// default) decline it. <paramref name="kept"/> counts the entries changed since or whose option is gone. An unreadable
    /// record or manifest changes nothing. The record written before the manifest already holds the decline, so a crash, or a
    /// record that cannot be written afterwards, never brings the edit back.
    /// </summary>
    /// <param name="landed">For tests: called once the manifest is written and the record is not yet settled.</param>
    internal static Undone UndoItem(string modRoot, int setId, bool decline, Func<int, ulong?> vanillaBody,
                                    out int removed, out int kept, out string message, Action? landed = null)
    {
        removed = kept = 0;
        message = "";
        lock (ModManifestLock.Gate)
        {
            if (!TryReadRecord(modRoot, out var r))
            {
                message = Unreadable(Path.Combine(Path.GetFileName(modRoot), SidecarDiscoveryService.SidecarSubdir, RecordFile));
                return Undone.Failed;
            }
            if (r?.Find(setId) == null) return Undone.NothingRecorded;
            string? snapshot = null;
            bool writing = false;
            try
            {
                var rc = Reconcile(modRoot, vanillaBody);
                if (!rc.Readable || PenumbraModMeta.TryReadContainerEqp(modRoot) is not { } mod)
                {
                    message = Unreadable(Path.GetFileName(modRoot));
                    return Undone.Failed;
                }
                if (!TryReadRecord(modRoot, out r)) { message = Unreadable(Path.GetFileName(modRoot)); return Undone.Failed; }
                r ??= new Record();
                if (decline && !r.IsDeclined(setId)) r.Declined.Add(KeyOf(setId));
                if (r.Find(setId) is not { } item)
                {
                    kept = rc.Dropped.GetValueOrDefault(setId);
                    WriteRecord(modRoot, r);
                    return Undone.Restored;
                }
                var ours = item.Entries.Where(e => EntryAt(mod, e.Ref, setId) == e.After).ToList();
                int notOurs = item.Dropped + item.Entries.Count - ours.Count;
                if (ours.Count > 0)
                {
                    // Pending first: a crash between the two writes is settled by the next reconcile either way.
                    snapshot = File.ReadAllText(RecordPath(modRoot));
                    writing = true;
                    item.Pending = true;
                    WriteRecord(modRoot, r);
                    if (!PenumbraModMeta.EditEqp(modRoot,
                            ours.Select(e => new PenumbraModMeta.EqpEdit(e.Ref, setId, BodySlot, e.After, e.Before)).ToList()))
                    {
                        Restore(modRoot, snapshot);
                        message = Unreadable(Path.GetFileName(modRoot));
                        return Undone.Failed;
                    }
                    writing = false;
                    landed?.Invoke();
                }
                r.Items.Remove(item);
                try { WriteRecord(modRoot, r); }
                // The manifest is back, and the mod must be reloaded: the record stays pending, and the next reconcile settles it.
                catch (Exception ex) when (ours.Count > 0 && ex is (IOException or UnauthorizedAccessException)) { }
                (removed, kept) = (ours.Count, notOurs);
                return Undone.Restored;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                           or JsonException or PenumbraModMeta.LegacyFolderException)
            {
                message = ex.Message;
                if (writing) Restore(modRoot, snapshot);
                return Undone.Failed;
            }
        }
    }

    /// <summary>
    /// "Show for what I'm wearing now": the user asks again, so the piece is no longer declined, and entries changed since are
    /// no longer ours — what they hold now is judged as the mod's own.
    /// </summary>
    internal static void AskAgain(string modRoot, int setId)
    {
        lock (ModManifestLock.Gate)
        {
            if (!TryReadRecord(modRoot, out var r) || r == null) return;
            bool changed = r.Declined.RemoveAll(k => string.Equals(k, KeyOf(setId), StringComparison.OrdinalIgnoreCase)) > 0;
            if (r.Find(setId) is { Pending: false } item && PenumbraModMeta.TryReadContainerEqp(modRoot) is { } mod)
            {
                changed |= item.Entries.RemoveAll(e => EntryAt(mod, e.Ref, setId) != e.After) > 0 || item.ChangedSince;
                item.ChangedSince = false;
            }
            if (!changed) return;
            try { WriteRecord(modRoot, r); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* stays as it was */ }
        }
    }

    /// <summary>The worn mod's Body entries for one set, those of ours still as written marked with what they held before.</summary>
    internal static List<Own> OwnEntries(PenumbraModMeta.EqpSnapshot mod, Record? record, int setId)
        => mod.Entries.Where(e => IsBody(e, setId)).Select(e =>
            record?.Find(setId)?.Entries.FirstOrDefault(x => x.Ref.SameAs(e.Container) && x.After == e.Entry) is { } ours
                ? new Own(e.Container, e.Entry, true, ours.Before)
                : new Own(e.Container, e.Entry)).ToList();

    /// <summary>Whether a default-data manipulation is one Proteus added for this feature, and nothing the mod came with.</summary>
    internal static bool AddedByUs(string modRoot, JsonElement manipulation)
        => PenumbraModMeta.ParseEqp(manipulation) is { } e && string.Equals(e.Slot, BodySlot, StringComparison.OrdinalIgnoreCase)
           && TryReadRecord(modRoot, out var r)
           && r?.Find(e.SetId)?.Entries.Any(x => x.Ref.IsDefault && x.Before == null && x.After == e.Entry) == true;
}
