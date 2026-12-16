using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Proteus.Localization;
using Proteus.Services;
using Proteus.Services.Matcap;

namespace Proteus.Gui;

/// <summary>
/// What the Colors window knows about one overlay when it draws the row matcap picker (plan overlay-row-matcap). Passed
/// only at the two overlay call sites; content packs and the Masks tab pass none, so they show no picker (D12).
/// </summary>
/// <param name="SidecarRoot">The mod's folder that holds <c>Proteus/metadata.json</c>; a picked image is copied under it.</param>
/// <param name="Binding">The edit goes to a design binding's rows: the name is stored, nothing copied (EDGE-12).</param>
/// <param name="SkinRendered">The overlay renders on the skin: only None can be picked, and the note says why.</param>
/// <param name="CanShell">Whether any shell surface could carry this overlay at all.</param>
/// <param name="GlobalFolder">The user's library, <c>&lt;mods&gt;\Proteus\Matcaps</c>.</param>
/// <param name="Pack">Proteus's own matcaps, as far as downloaded.</param>
/// <param name="Outcomes">The last composite's outcomes (<see cref="CompositorService.LastShellMatcaps"/>).</param>
internal sealed record ShellMatcapContext(
    string ModDirectory, string? Group, string? Option,
    string? SidecarRoot, bool Binding, bool SkinRendered, bool CanShell,
    string? GlobalFolder, IReadOnlyList<MatcapImage>? Pack,
    IReadOnlyList<ShellMatcapOutcome> Outcomes);

/// <summary>The decisions behind the picker, free of ImGui (D7–D13).</summary>
internal static class ShellMatcapPickerModel
{
    /// <summary>One line under the picker: a status code (<see cref="ShellMatcapStatus"/>, or an editor-only one) and its numbers.</summary>
    internal sealed record Note(string Code, int Percent = 0, string? Arg = null);

    /// <summary>The note shown while a picked image has no outcome yet (no composite since).</summary>
    internal const string Pending = "pending";
    /// <summary>The note after a pick moved the matcap off another sub-row (D11).</summary>
    internal const string Moved = "moved";
    /// <summary>The note after a copy into the mod failed (EDGE-24).</summary>
    internal const string CopyFailed = "copy-failed";

    /// <summary>The picker shows only for an overlay (a context), and never on an animated-glow shell (EDGE-9).</summary>
    public static bool Visible(ShellMatcapContext? ctx, RenderMode mode) => ctx != null && mode != RenderMode.Glow;

    /// <summary>
    /// Only None may be picked while the overlay renders on the skin (D10) — unless the last composite built it as a shell
    /// after all (a promotion the editor doesn't model), which an outcome that isn't itself a "no shell here" says.
    /// </summary>
    public static bool OnlyNone(ShellMatcapContext ctx)
        => ctx.SkinRendered && !OutcomesOf(ctx).Any(o => o.Status is not (ShellMatcapStatus.NeedsCloth
               or ShellMatcapStatus.NotCloth or ShellMatcapStatus.PrintRow or ShellMatcapStatus.PrintOnly
               or ShellMatcapStatus.NoShellSurface));

    private static List<ShellMatcapOutcome> OutcomesOf(ShellMatcapContext ctx)
        => ctx.Outcomes.Where(x =>
               string.Equals(x.ModDirectory, ctx.ModDirectory, StringComparison.OrdinalIgnoreCase)
               && string.Equals(x.Group ?? "", ctx.Group ?? "", StringComparison.Ordinal)
               && string.Equals(x.Option ?? "", ctx.Option ?? "", StringComparison.Ordinal)).ToList();

    /// <summary>
    /// The images offered: the mod's own, then the user's library, then Proteus's pack, by name with the first winning;
    /// only the types a shell can bake (D7, EDGE-36).
    /// </summary>
    public static List<MatcapImage> Entries(ShellMatcapContext ctx)
    {
        var modFolder = ctx.SidecarRoot == null ? null : Path.Combine(ctx.SidecarRoot, SidecarDiscoveryService.MatcapsSubdir);
        var list = MatcapImages.List(ctx.GlobalFolder, modFolder)
            .Concat(ctx.Pack ?? [])
            .Where(i => ShellMatcap.Extensions.Contains(Path.GetExtension(i.Name), StringComparer.OrdinalIgnoreCase)
                     && ShellMatcap.ValidName(i.Name))
            .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
        return list;
    }

    /// <summary>Whether picking <paramref name="image"/> copies it into the mod (D8): not one already there, not under a binding.</summary>
    public static bool NeedsCopy(ShellMatcapContext ctx, MatcapImage? image)
        => image != null && !image.FromMod && !ctx.Binding && ctx.SidecarRoot != null;

    /// <summary>
    /// Put <paramref name="name"/> (null = None) on the sub-row and keep it the only one (D11). Returns the sub-row it moved
    /// off, if any. A cell left with nothing in it is removed, as the editor does for every other control.
    /// </summary>
    public static (int Row, bool IsA)? Apply(List<ColorTableRowPreset> rows, int row, bool isA, string? name)
    {
        if (name != null && !ShellMatcap.ValidName(name)) return null;
        var preset = ColorTableEditor.EnsurePreset(rows, row);
        var sub = isA ? preset.SubRowA ??= new ColorTableSubRowPreset() : preset.SubRowB ??= new ColorTableSubRowPreset();
        sub.Matcap = name;
        if (name == null && ContentGlowRow.IsBlank(sub) && sub.Blend == RowBlend.Paint && sub.PrintOnto == null)
        {
            if (isA) preset.SubRowA = null; else preset.SubRowB = null;
            if (preset.SubRowA == null && preset.SubRowB == null) rows.Remove(preset);
        }
        return name == null ? null : ShellMatcap.KeepOne(rows, row, isA);
    }

    /// <summary>
    /// After a paste onto <paramref name="row"/>: the picker's own rule holds there too. Where no matcap can go (an editor
    /// with no picker — a content pack's or the Masks rows — or a row outside 1–16) the pasted cells lose theirs, and a
    /// cell left blank is dropped. Otherwise one matcap per overlay: a row paste carrying one on both sub-rows keeps A's,
    /// and any other sub-row's is cleared. Returns the sub-row a matcap was taken from, or null.
    /// </summary>
    public static (int Row, bool IsA)? AfterPaste(List<ColorTableRowPreset> rows, int row, bool pastedA, bool pastedB,
                                                  bool matcapAllowed)
    {
        var p = rows.FirstOrDefault(r => r.Row == row);
        if (p == null) return null;
        bool allowed = matcapAllowed && row is >= 1 and <= 16;
        bool keptA = false;
        foreach (bool isA in new[] { true, false })
        {
            if (isA ? !pastedA : !pastedB) continue;
            var cell = isA ? p.SubRowA : p.SubRowB;
            if (cell?.Matcap == null) continue;
            if (allowed && (isA || !keptA)) { keptA |= isA; continue; }
            cell.Matcap = null;
            if (ContentGlowRow.IsBlank(cell) && cell.Blend == RowBlend.Paint && cell.PrintOnto == null)
            {
                if (isA) p.SubRowA = null; else p.SubRowB = null;
            }
        }
        if (p.SubRowA == null && p.SubRowB == null) { rows.Remove(p); return null; }
        if (!allowed) return null;
        if (p.SubRowA?.Matcap != null && pastedA) return ShellMatcap.KeepOne(rows, row, true);
        if (p.SubRowB?.Matcap != null && pastedB) return ShellMatcap.KeepOne(rows, row, false);
        return null;
    }

    /// <summary>
    /// The note for the sub-row holding <paramref name="current"/>: why it can't draw here (D10), else the last composite's
    /// outcome for it (D13), else pending. Null when the sub-row holds no matcap.
    /// </summary>
    public static Note? NoteFor(ShellMatcapContext ctx, IReadOnlyList<ColorTableRowPreset> rows, int row, bool isA, string? current)
    {
        if (current == null) return null;
        string sub = isA ? "A" : "B";
        var o = OutcomesOf(ctx).LastOrDefault(x => x.Row == row && x.Sub == sub
                                               && string.Equals(x.Image, current, StringComparison.OrdinalIgnoreCase));
        if (ctx.SkinRendered && o == null)
        {
            if (!ctx.CanShell) return new Note(ShellMatcapStatus.NoShellSurface);
            if (RenderModeInference.IsPrint(rows)) return new Note(ShellMatcapStatus.PrintOnly);
            return new Note(ShellMatcapStatus.NeedsCloth);
        }
        if (o == null) return new Note(Pending);
        if (o.Status == ShellMatcapStatus.Drawn)
            return new Note(ShellMatcapStatus.Drawn, o.RowTexels <= 0 ? 0 : (int)Math.Round(100.0 * o.CutTexels / o.RowTexels));
        return new Note(o.Status);
    }

    /// <summary>The key a copy completes against: the sub-row it was picked on (D8).</summary>
    internal readonly record struct Slot(string Mod, string Group, string Option, int Row, bool IsA)
    {
        public static Slot Of(ShellMatcapContext ctx, int row, bool isA) => new(ctx.ModDirectory, ctx.Group ?? "", ctx.Option ?? "", row, isA);
    }
}

/// <summary>
/// Copies picked into a mod, run on a worker and applied on the framework thread (D8): the last pick on a sub-row wins,
/// a completion from an earlier pick is dropped (EDGE-35).
/// </summary>
internal sealed class ShellMatcapCopies
{
    internal sealed record Done(ShellMatcapPickerModel.Slot Slot, long Sequence, string Requested, ShellMatcapFiles.Copied Result);

    private readonly ConcurrentDictionary<ShellMatcapPickerModel.Slot, long> latest = new();
    private readonly ConcurrentQueue<Done> done = new();
    private long sequence;

    /// <summary>A pick on <paramref name="slot"/>: any copy still running for it is now stale.</summary>
    public long Begin(ShellMatcapPickerModel.Slot slot)
    {
        long seq = System.Threading.Interlocked.Increment(ref sequence);
        latest[slot] = seq;
        return seq;
    }

    /// <summary>A copy finished (any thread).</summary>
    public void Complete(Done d) => done.Enqueue(d);

    /// <summary>Start a copy of <paramref name="source"/> into <paramref name="sidecarRoot"/> on a worker.</summary>
    public void Start(ShellMatcapPickerModel.Slot slot, string requested, string sidecarRoot, string source,
                      Func<string, string, ShellMatcapFiles.Copied>? copy = null)
    {
        long seq = Begin(slot);
        copy ??= ShellMatcapFiles.CopyIntoMod;
        Task.Run(() =>
        {
            ShellMatcapFiles.Copied r;
            try { r = copy(sidecarRoot, source); }
            catch (Exception ex) { r = new ShellMatcapFiles.Copied(null, ex.Message); }
            Complete(new Done(slot, seq, requested, r));
        });
    }

    /// <summary>Finished copies taken off the queue but not yet claimed by their own overlay's editor (framework thread).</summary>
    private readonly List<Done> held = new();

    /// <summary>
    /// The finished copies that are still the latest pick on their sub-row, in order; stale ones are dropped. Only those
    /// <paramref name="mine"/> accepts are handed out: the others stay held for their own overlay's editor, which may
    /// draw later in the frame or not until it is opened again (a clash rename must never be lost). Called on the
    /// framework thread.
    /// </summary>
    public List<Done> Drain(Func<ShellMatcapPickerModel.Slot, bool>? mine = null)
    {
        while (done.TryDequeue(out var d)) held.Add(d);
        var result = new List<Done>();
        held.RemoveAll(d =>
        {
            if (!latest.TryGetValue(d.Slot, out var seq) || seq != d.Sequence) return true;   // stale: dropped
            if (mine != null && !mine(d.Slot)) return false;                                    // another overlay's
            result.Add(d);
            return true;
        });
        return result;
    }
}

public static partial class ColorTableEditor
{
    private static readonly ShellMatcapCopies matcapCopies = new();
    /// <summary>Per sub-row: the last note a pick left (moved, copy failed), shown until the next pick there.</summary>
    private static readonly Dictionary<ShellMatcapPickerModel.Slot, ShellMatcapPickerModel.Note> matcapPickNotes = new();

    /// <summary>Run <see cref="ShellMatcapPickerModel.AfterPaste"/> and leave the picker's moved note where it landed.</summary>
    private static void AfterPaste(ShellMatcapContext? ctx, List<ColorTableRowPreset> rows, int row, bool pastedA, bool pastedB)
    {
        if (ShellMatcapPickerModel.AfterPaste(rows, row, pastedA, pastedB, ctx != null) is not { } m || ctx == null) return;
        var at = rows.FirstOrDefault(r => r.Row == row);
        bool isA = pastedA && at?.SubRowA?.Matcap != null;
        matcapPickNotes[ShellMatcapPickerModel.Slot.Of(ctx, row, isA)]
            = new ShellMatcapPickerModel.Note(ShellMatcapPickerModel.Moved, Arg: $"{m.Row}{(m.IsA ? "A" : "B")}");
    }

    /// <summary>
    /// Apply finished copies to <paramref name="rows"/> when they belong to this overlay: a copy stored under another
    /// name (a clash) renames the cell, if it still holds the picked name. Returns whether the rows changed.
    /// </summary>
    private static bool ApplyMatcapCopies(ShellMatcapContext ctx, List<ColorTableRowPreset> rows)
    {
        bool changed = false;
        foreach (var d in matcapCopies.Drain(s => s == ShellMatcapPickerModel.Slot.Of(ctx, s.Row, s.IsA)))
        {
            if (d.Result.Error != null)
            {
                matcapPickNotes[d.Slot] = new ShellMatcapPickerModel.Note(ShellMatcapPickerModel.CopyFailed, Arg: d.Requested);
                Plugin.Log.Warning("[Proteus] row matcap: could not copy {0} into the mod — {1}", d.Requested, d.Result.Error);
                continue;
            }
            var mine = ShellMatcapPickerModel.Slot.Of(ctx, d.Slot.Row, d.Slot.IsA);
            if (d.Slot != mine || d.Result.StoredName is not { } stored
                || string.Equals(stored, d.Requested, StringComparison.OrdinalIgnoreCase)) continue;
            var p = rows.FirstOrDefault(r => r.Row == d.Slot.Row);
            var sub = d.Slot.IsA ? p?.SubRowA : p?.SubRowB;
            if (sub != null && string.Equals(sub.Matcap, d.Requested, StringComparison.OrdinalIgnoreCase))
            {
                sub.Matcap = stored;
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>The row matcap picker for one sub-row, below the weave, with its one-line note.</summary>
    private static void DrawShellMatcapPicker(string id, ShellMatcapContext ctx, List<ColorTableRowPreset> rows, int row,
                                              bool isA, ref bool changed)
    {
        var cs = Strings.Colors;
        var slot = ShellMatcapPickerModel.Slot.Of(ctx, row, isA);
        var preset = rows.FirstOrDefault(r => r.Row == row);
        string? current = (isA ? preset?.SubRowA : preset?.SubRowB)?.Matcap;

        ProteusStyle.SubHeader(cs.Matcap);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(cs.MatcapTip);

        var label = current == null ? cs.None : Path.GetFileNameWithoutExtension(current);
        ImGui.SetNextItemWidth(180);
        bool picked = false;
        if (ImGui.BeginCombo($"##shellmcap_{id}", label, ImGuiComboFlags.HeightLarge))
        {
            void Pick(MatcapImage? image)
            {
                var moved = ShellMatcapPickerModel.Apply(rows, row, isA, image?.Name);
                matcapPickNotes.Remove(slot);
                if (moved is { } m)
                    matcapPickNotes[slot] = new ShellMatcapPickerModel.Note(ShellMatcapPickerModel.Moved, Arg: $"{m.Row}{(m.IsA ? "A" : "B")}");
                if (ShellMatcapPickerModel.NeedsCopy(ctx, image))
                    matcapCopies.Start(slot, image!.Name, ctx.SidecarRoot!, image.Path);
                else
                    matcapCopies.Begin(slot);   // a copy still running for an earlier pick is now stale
                picked = true;
            }

            if (ImGui.Selectable($"{cs.None}##shellmcapnone_{id}", current == null) && current != null) Pick(null);
            using (ImRaii.Disabled(ShellMatcapPickerModel.OnlyNone(ctx)))
            {
                foreach (var image in ShellMatcapPickerModel.Entries(ctx))
                {
                    bool selected = string.Equals(image.Name, current, StringComparison.OrdinalIgnoreCase);
                    var stem = Path.GetFileNameWithoutExtension(image.Name);
                    var text = image.FromMod ? string.Format(cs.EffectFromModFmt, stem)
                             : image.FromPack ? string.Format(cs.MatcapFromPackFmt, stem)
                             : stem;
                    if (ImGui.Selectable($"{text}##shellmcap_{id}_{image.Name}", selected) && !selected) Pick(image);
                }
            }
            ImGui.EndCombo();
        }
        if (picked) changed = true;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(cs.MatcapTip);

        var note = matcapPickNotes.GetValueOrDefault(slot) ?? ShellMatcapPickerModel.NoteFor(ctx, rows, row, isA, current);
        if (note != null) ProteusStyle.DisabledWrapped(NoteText(note));
    }

    internal static string NoteText(ShellMatcapPickerModel.Note note)
    {
        var cs = Strings.Colors;
        return note.Code switch
        {
            ShellMatcapStatus.Drawn => string.Format(cs.MatcapDrawnFmt, note.Percent),
            ShellMatcapPickerModel.Moved => string.Format(cs.MatcapMovedFmt, note.Arg),
            ShellMatcapPickerModel.CopyFailed => string.Format(cs.MatcapCopyFailedFmt, note.Arg),
            _ => cs.MatcapStatus.GetValueOrDefault(note.Code) ?? cs.MatcapStatus[ShellMatcapStatus.Failed],
        };
    }
}
