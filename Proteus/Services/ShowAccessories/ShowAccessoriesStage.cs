using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin.Services;
using static Proteus.Services.ShowAccessories.ShowAccessoriesPlan;

namespace Proteus.Services.ShowAccessories;

/// <summary>
/// "Show necklaces and bracelets" as a stage of the Gear variants walk: judges the worn chest piece and has the writer
/// correct its mod. Worker side; what it needs of the game comes in <see cref="Inputs"/> and <see cref="IIo"/>. It reloads
/// and redraws nothing: it says what should appear (<see cref="Outcome.Wants"/>), and the walk does it.
/// </summary>
internal sealed class ShowAccessoriesStage(ShowAccessoriesStage.IIo io, IPluginLog? log, Func<long>? nowMs = null)
{
    internal interface IIo
    {
        /// <summary>The game's own <see cref="EqpVisibility.VanillaEqpPath"/>, or null when it cannot be read.</summary>
        byte[]? GameTable();
        /// <summary>Per accessory slot, whether a real piece is held (<see cref="CarrierDecisions.HeldReal"/>).</summary>
        IReadOnlyDictionary<string, bool?> Held();
    }

    /// <summary>The worn chest piece.</summary>
    internal sealed record Top(int SetId, string Label, string? ModelGamePath, string? ModelResolved);

    /// <param name="Loaded">The accessory slots with a model on the character, Proteus's own carrier included.</param>
    /// <param name="MetaBlob">Penumbra's metadata of the player's collection, fetched at most once a walk.</param>
    internal sealed record Inputs(string ModsRoot, string? ManagedRoot, Func<string, bool> IsProteusPack, Top? Top,
                                  int HeadSet, int GloveSet, IReadOnlySet<string> Loaded, Func<string?> MetaBlob);

    internal sealed record ShownRow(string ModDir, string Item, bool Necklace, bool Bracelets);
    internal sealed record LeftRow(string ModDir, string Item, string Slot, string Reason);

    /// <summary>What a run did, and what the walk is to do about it.</summary>
    /// <param name="Changed">Mod roots written, with the number of entries.</param>
    /// <param name="AwaitingLoad">Slots whose piece shows at the next load.</param>
    /// <param name="Taken">Whether Penumbra serves the edit yet, asked of its metadata; null when nothing was written.</param>
    /// <param name="HidesDrawn">An undo hides a slot something is drawn in, maybe an overlay's host.</param>
    internal sealed record Outcome(
        Dictionary<string, int> Changed, IReadOnlyList<ShownRow> Shown, IReadOnlyList<LeftRow> Left,
        IReadOnlyList<(string Slot, string By)> StillHidden, IReadOnlyList<string> AwaitingLoad, Reveal Wants = Reveal.None,
        Func<string?, bool>? Taken = null, bool HidesDrawn = false, int Restored = 0, int Kept = 0, int Refused = 0,
        bool NothingRecorded = false, string Message = "")
    {
        internal static Outcome Nothing(string message = "", bool nothingRecorded = false)
            => new(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase), [], [], [], [], Message: message,
                   NothingRecorded: nothingRecorded);
    }

    /// <summary>Slots shown by an edit whose piece had not loaded when last looked at.</summary>
    private HashSet<string> waiting = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>After this long what Penumbra serves is its answer to an edit, not the value before it: well over the walk's
    /// own wait (<see cref="WalkReveal.TakenTimeoutMs"/>), which starts only once the mod is reloaded.</summary>
    internal const int SettledMs = 5000;

    /// <summary>When each piece was last written this session.</summary>
    private readonly Dictionary<string, long> wroteAt = new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<long> clock = nowMs ?? (() => Environment.TickCount64);

    private bool Settled(string root, int setId)
        => !wroteAt.TryGetValue(root + "|" + setId, out var at) || clock() - at >= SettledMs;

    private ulong? GameBody(int setId)
        => io.GameTable() is { } table && EqpVisibility.VanillaEntry(table, setId) is { } v ? v & EqpVisibility.BodyMask : null;

    private static ulong? OverrideOf(Dictionary<(int Set, byte Slot), ulong>? overrides, int setId)
        => overrides != null && overrides.TryGetValue((setId, EqpVisibility.SlotBody), out var v) ? v & EqpVisibility.BodyMask : null;

    /// <summary>The mod the piece's model is drawn from, when that is a mod this feature may look at; else why not.</summary>
    private static (string? Root, ShaderUpgradePlan.Source Source) ModOf(Inputs inp, Top top)
    {
        var source = ShaderUpgradePlan.Classify(top.ModelGamePath!, top.ModelResolved, inp.ModsRoot, inp.ManagedRoot, inp.IsProteusPack);
        if (source is not (ShaderUpgradePlan.Source.Mod or ShaderUpgradePlan.Source.ProteusPack)
            || !HatCompatService.InMods(ShaderUpgradePlan.StripPenumbraPrefix(top.ModelResolved!), inp.ModsRoot, out var root, out _))
            return (null, source);
        // Anything under Proteus's own output mod, a live brush preview included, is never a mod to edit.
        return !string.IsNullOrEmpty(inp.ManagedRoot)
               && string.Equals(ShaderUpgradePlan.NormalPath(root), ShaderUpgradePlan.NormalPath(inp.ManagedRoot), StringComparison.OrdinalIgnoreCase)
            ? (null, ShaderUpgradePlan.Source.Own) : (root, source);
    }

    /// <summary>The accessory slots the worn gear hides, were the chest piece's entry <paramref name="body"/>.</summary>
    private HashSet<string> HiddenWith(Inputs inp, int topSet, ulong body, Dictionary<(int Set, byte Slot), ulong>? overrides)
        => EqpVisibility.HiddenAccessories(inp.HeadSet, topSet, inp.GloveSet, (set, slot) =>
            slot == EqpVisibility.SlotBody && set == topSet ? body
                : EqpVisibility.Entry(set, slot, overrides, io.GameTable()) ?? ulong.MaxValue);

    /// <summary>
    /// Judge the worn chest piece and correct its mod. <paramref name="mayWrite"/> is asked before the write (the switch, the
    /// plugin's disposal). <paramref name="showNow"/> is the user's button: it lifts a decline, takes the entries as they are
    /// now, and brings on what an earlier edit showed too.
    /// </summary>
    internal Outcome Run(Inputs inp, Func<bool> mayWrite, bool showNow, bool autoRedraw)
    {
        if (inp.Top is not { SetId: > 0, ModelGamePath: not null } top) { waiting.Clear(); return Outcome.Nothing(); }
        var (root, source) = ModOf(inp, top);
        if (source is ShaderUpgradePlan.Source.Own or ShaderUpgradePlan.Source.Outside) { waiting.Clear(); return Outcome.Nothing(); }
        var modDir = root == null ? "" : Path.GetFileName(root);

        var left = new List<LeftRow>();
        void Leave(ulong shown, Reason why)
        {
            foreach (var (slot, bit) in Slots)
                if ((shown & bit) == 0) left.Add(new LeftRow(modDir, top.Label, slot, ReasonName(why)));
        }
        Outcome Unread(Reason why)
        {
            Leave(0, why);
            return Outcome.Nothing() with { Left = left, AwaitingLoad = [.. waiting] };
        }

        var overrides = EqpVisibility.ParsePenumbraEqp(inp.MetaBlob());
        if (overrides == null) return Unread(Reason.MetaUnreadable);
        if (GameBody(top.SetId) is not { } game) return Unread(Reason.GameTableUnreadable);
        var effective = OverrideOf(overrides, top.SetId);
        ulong body = effective ?? game;

        var changed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        ulong written = 0;
        string message = "";
        if (source == ShaderUpgradePlan.Source.Game) Leave(body, Reason.GameItem);
        else if (source == ShaderUpgradePlan.Source.ProteusPack) Leave(body, Reason.ProteusPack);
        else if (PenumbraModMeta.IsLegacyFolder(root!)) Leave(body, Reason.LegacyMod);
        else if (!mayWrite()) { /* switched off since the walk began: read only */ }
        else
        {
            if (showNow) ShowAccessoriesWriter.AskAgain(root!, top.SetId);
            var rc = ShowAccessoriesWriter.Reconcile(root!, GameBody);
            if (!ShowAccessoriesWriter.TryReadRecord(root!, out var record)) Leave(body, Reason.RecordUnreadable);
            else if (!rc.Readable || PenumbraModMeta.TryReadContainerEqp(root!) is not { } mod) Leave(body, Reason.MetaUnreadable);
            else if (record?.IsDeclined(top.SetId) == true) Leave(body, Reason.Declined);
            else if (rc.ChangedSince.Contains(top.SetId)) Leave(body, Reason.ChangedSince);
            else
            {
                var verdict = Judge(top.SetId, game, effective, ShowAccessoriesWriter.OwnEntries(mod, record, top.SetId),
                                    PenumbraModMeta.AmbiguousContainers(root!), Settled(root!, top.SetId));
                foreach (var (slot, why) in verdict.Left) left.Add(new LeftRow(modDir, top.Label, slot, ReasonName(why)));
                body |= verdict.Written;
                if (verdict.Edits.Count > 0)
                    switch (ShowAccessoriesWriter.Apply(root!, top.SetId, verdict.Edits, mayWrite, out message))
                    {
                        case ShowAccessoriesWriter.Applied.Written:
                            written = verdict.Bits;
                            wroteAt[root! + "|" + top.SetId] = clock();
                            changed[root!] = verdict.Edits.Count;
                            body |= written;
                            log?.Information("[Proteus] show accessories: {0} in {1} now shows {2} ({3} entr(y/ies))", top.Label, modDir,
                                string.Join(" and ", Slots.Where(s => (written & s.Bit) != 0).Select(s => s.Slot == "nek" ? "necklaces" : "bracelets")),
                                verdict.Edits.Count);
                            break;
                        case ShowAccessoriesWriter.Applied.Stopped:
                            break;
                        case ShowAccessoriesWriter.Applied.RecordUnreadable:
                            Leave(~verdict.Bits, Reason.RecordUnreadable);
                            break;
                        default:
                            Leave(~verdict.Bits, Reason.WriteFailed);
                            log?.Warning("[Proteus] show accessories: {0} in {1} was not changed — {2}", top.Label, modDir,
                                         message.Length > 0 ? message : "its entries changed while it was being judged");
                            break;
                    }
            }
        }

        var hidden = HiddenWith(inp, top.SetId, body, overrides);
        // The holders are a framework hop: read only when something was shown now, is asked for, or still waits.
        ulong looked = written | (showNow ? body & Both : 0);
        foreach (var (slot, bit) in Slots)
            if (waiting.Contains(slot)) looked |= bit & body;
        var reveal = Reveal.None;
        if (looked == 0) waiting.Clear();
        else
        {
            var held = io.Held();
            var worn = Slots.ToDictionary(s => s.Slot, s => new Accessory(held.GetValueOrDefault(s.Slot), inp.Loaded.Contains(s.Slot)));
            waiting = Waiting(looked, worn, hidden);
            // An automatic reveal only ever follows a write of this walk, so it cannot repeat itself.
            if (written != 0 || showNow) reveal = RevealBy(showNow, autoRedraw, Reveals(waiting, worn));
        }

        Func<string?, bool>? taken = written == 0 ? null
            : blob => OverrideOf(EqpVisibility.ParsePenumbraEqp(blob), top.SetId) is { } now && (now & written) == written;
        return new Outcome(changed, ShownRows(root, modDir, top, game, body), left, StillHidden(body, hidden), [.. waiting], reveal, taken,
                           Message: message);
    }

    /// <summary>The worn piece as recorded: which accessories Proteus made it show, as far as it does (<paramref name="body"/>).</summary>
    private static List<ShownRow> ShownRows(string? root, string modDir, Top top, ulong game, ulong body)
    {
        if (root == null || !ShowAccessoriesWriter.TryReadRecord(root, out var r) || r?.Find(top.SetId) is not { } item) return [];
        ulong bits = Gained(item, game) & body;
        return bits == 0 ? [] : [new ShownRow(modDir, top.Label, (bits & Necklace) != 0, (bits & Bracelets) != 0)];
    }

    private static ulong Gained(ShowAccessoriesWriter.ItemEntry item, ulong? game)
        => item.Entries.Aggregate(0ul, (bits, e) => bits | (e.After & ~(e.Before ?? game ?? 0) & Both));

    /// <summary>"Undo for what I'm wearing": put the worn piece's entries back and (by default) decline it.</summary>
    internal Outcome Undo(Inputs inp, bool decline, Func<bool> mayGoOn)
    {
        waiting.Clear();
        if (inp.Top is not { SetId: > 0, ModelGamePath: not null } top || ModOf(inp, top).Root is not { } root || !mayGoOn())
            return Outcome.Nothing(nothingRecorded: true);

        var overrides = EqpVisibility.ParsePenumbraEqp(inp.MetaBlob());
        ulong? game = GameBody(top.SetId);
        ulong? now = OverrideOf(overrides, top.SetId) ?? game;
        ulong gained = 0;
        // What the undo will hide: only where the entry in effect is one of ours.
        if (ShowAccessoriesWriter.TryReadRecord(root, out var record) && record?.Find(top.SetId) is { } item
            && item.Entries.Any(e => (e.After & EqpVisibility.BodyMask) == now))
            gained = Gained(item, game);

        var undone = ShowAccessoriesWriter.UndoItem(root, top.SetId, decline, GameBody, out int removed, out int kept, out var message);
        if (undone == ShowAccessoriesWriter.Undone.NothingRecorded) return Outcome.Nothing(nothingRecorded: true);
        if (undone == ShowAccessoriesWriter.Undone.Failed)
        {
            log?.Warning("[Proteus] show accessories: undo of {0} in {1} failed — {2}", top.Label, Path.GetFileName(root), message);
            return Outcome.Nothing(message) with { Refused = 1 };
        }
        log?.Information("[Proteus] show accessories: undo of {0} in {1} — {2} put back, {3} kept as changed since", top.Label,
                         Path.GetFileName(root), removed, kept);
        var outcome = Outcome.Nothing() with { Restored = removed, Kept = kept };
        if (removed == 0) return outcome;
        outcome.Changed[root] = removed;

        ulong body = (now ?? ulong.MaxValue) & ~gained;
        var hidden = HiddenWith(inp, top.SetId, body, overrides);
        bool hidesDrawn = Slots.Any(s => (gained & s.Bit) != 0 && hidden.Contains(s.Slot) && inp.Loaded.Contains(s.Slot));
        return outcome with
        {
            HidesDrawn = hidesDrawn,
            // The host chooser trusts a drawn piece over the gear: it has to unload first.
            Wants = hidesDrawn ? Reveal.Redraw : Reveal.None,
            StillHidden = StillHidden(body, hidden),
            Taken = blob => EqpVisibility.ParsePenumbraEqp(blob) is { } o && ((OverrideOf(o, top.SetId) ?? game ?? 0) & gained) == 0,
        };
    }
}
