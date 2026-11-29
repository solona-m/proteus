using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Proteus.Localization;
using Proteus.Services;

namespace Proteus.Gui;

/// <summary>
/// The size set's YAS box in the Studio's Body size refit (see <see cref="StudioYas"/>): each "Refit onto" pick's YAS
/// version looked up on a worker, the refit made onto it while the box is ticked, and a note — with the box itself —
/// under the row whenever it matters.
/// </summary>
internal sealed partial class BodyRetargetPanel
{
    /// <summary>Each looked-up pick's result, by the body it is of and its file.</summary>
    private readonly Dictionary<(string Dir, string Rel), YasVersion.Result> yasFound = new();
    private readonly Dictionary<(string Dir, string Rel), (BodyOption Pick, Task<YasVersion.Result> Task)> yasTasks = new();

    /// <summary>Whether the garment is weighted to YAS, and the garment bytes that was read of (by reference).</summary>
    private bool? garmentYas;
    private byte[]? garmentYasOf;
    private Task<bool>? garmentYasTask;

    /// <summary>The garment is worn in the chest slot: the notes about the cloth on the bust are said only of it.</summary>
    private bool garmentIsChest = true;

    private bool? lastYasBox;
    private IReadOnlyDictionary<string, string> lastYasTargets = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly StudioYas.WornCache wornCache = new();

    /// <summary>The box in force for this garment: never for a men's.</summary>
    private bool YasBox => config.SizeSetYas && StudioYas.Applies(race);

    private static (string Dir, string Rel) YasKey(string? dir, BodyOption option) => (dir ?? "", option.Rel.ToLowerInvariant());

    /// <summary>A slot's pick's lookup, as far as it has got; null while still running (or for a men's garment, never
    /// looked up — see <see cref="YasBox"/>).</summary>
    private YasVersion.Result? YasLookup(string slot, BodyOption pick)
        => !StudioYas.Applies(race) ? new YasVersion.Result(YasVersion.Kind.None, pick)
         : yasFound.GetValueOrDefault(YasKey(PartTarget(slot).Dir, pick));

    /// <summary>The size a slot's pick is refitted onto now.</summary>
    private BodyOption EffectiveTarget(string slot, BodyOption pick) => StudioYas.Effective(pick, YasLookup(slot, pick), YasBox);

    /// <summary>Looks up the YAS version of every pick of <paramref name="slot"/> not looked up yet.</summary>
    private void StartYasLookup(string slot)
    {
        if (!StudioYas.Applies(race) || PartTarget(slot) is not { Catalog: { } catalog } target) return;
        var options = catalog.For(slot, race);
        foreach (var pick in Targets(slot))
        {
            var key = YasKey(target.Dir, pick);
            if (yasFound.ContainsKey(key) || yasTasks.ContainsKey(key)) continue;
            yasTasks[key] = (pick, Task.Run(() => YasVersion.Find(options, pick, slot, o => WeightedBonesAt(catalog.PathOf(o)))));
        }
    }

    /// <summary>The bones a model file weights; null when it cannot be read.</summary>
    private static IReadOnlyCollection<string>? WeightedBonesAt(string path)
    {
        try
        {
            return ModelSkinReader.Read(File.ReadAllBytes(path), null, null) is { } skin ? BodyRetarget.WeightedBones(skin) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or InvalidDataException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// Each frame, while the rows are shown: what the lookups found, the garment's rig, the worn sizes; and every slot
    /// whose size as refitted changed since the last frame — a lookup landed, the box toggled here or in the size set,
    /// a rescan — checked again, which also drops a preview made under the other answer (its key changes).
    /// </summary>
    private void TrackYas(in RetargetContext ctx)
    {
        foreach (var (key, (pick, task)) in yasTasks.Where(t => t.Value.Task.IsCompleted).ToList())
        {
            yasTasks.Remove(key);
            if (task.IsCompletedSuccessfully)
            {
                var r = task.Result;
                yasFound[key] = r;
                if (r.Kind == YasVersion.Kind.Found)
                    log.Information("[Proteus] retarget: {0}'s YAS version is {1}", r.Picked.Label, r.Yas!.Label);
                else if (r.Kind == YasVersion.Kind.Unreadable)
                    log.Information("[Proteus] retarget: {0}'s YAS version could not be looked up: a model could not be read", r.Picked.Label);
            }
            else
            {
                log.Warning(task.Exception, "[Proteus] retarget: looking up a YAS version failed");
                // Never pending for good: an answer of "not readable" lets the refit go on as picked.
                yasFound[key] = new YasVersion.Result(YasVersion.Kind.Unreadable, pick);
            }
        }

        garmentIsChest = WornSlot(ctx) == "_top";
        if (!ReferenceEquals(garmentYasOf, ctx.GarmentBytes))
        {
            garmentYasOf = ctx.GarmentBytes;
            garmentYas = null;
            byte[] bytes = ctx.GarmentBytes;
            string slot = WornSlot(ctx);
            garmentYasTask = Task.Run(() => ModelSkinReader.Read(bytes, null, null) is { } skin
                                            && YasVersion.Rig(slot, BodyRetarget.WeightedBones(skin)));
        }
        if (garmentYasTask is { IsCompleted: true } gt)
        {
            garmentYasTask = null;
            garmentYas = gt.IsCompletedSuccessfully ? gt.Result : null;
        }

        // Every pick with no answer and none on its way — a rescan dropped it, or the rows were refilled — looked up again.
        if (StudioYas.Applies(race))
            foreach (string slot in StudioYas.ToLookUp(to, (s, pick) => yasFound.ContainsKey(YasKey(PartTarget(s).Dir, pick))
                                                                       || yasTasks.ContainsKey(YasKey(PartTarget(s).Dir, pick)))
                                             .Select(x => x.Slot).Distinct().ToList())
                StartYasLookup(slot);

        var slotsWithTargets = to.Where(p => p.Value.Count > 0).Select(p => p.Key).ToList();
        wornCache.Ensure(slotsWithTargets, s => PartTarget(s).Dir,
                         (dir, s) => PartTarget(s).Catalog is { } snapshot ? WornOption(snapshot, s, dir)?.Rel : null);

        var now = StudioYas.Signature(ActiveTo(ctx));
        bool box = YasBox;
        var changed = lastYasBox == null ? [] : StudioYas.ChangedSlots(lastYasTargets, now);
        lastYasBox = box;
        lastYasTargets = now;
        foreach (string slot in changed) StartValidate(slot);
    }

    /// <summary>Forget the YAS state of the garment and body: on Clear, a body change, a rescan.</summary>
    private void ClearYas(bool all)
    {
        StudioYas.OnRescan(yasFound, wornCache);
        yasTasks.Clear();
        if (!all) return;
        garmentYas = null;
        garmentYasOf = null;
        garmentYasTask = null;
        lastYasBox = null;
        lastYasTargets = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>Under a "Refit onto" row: what the YAS box did or could do, and the box itself when it matters.</summary>
    private void DrawYasNote(string slot)
    {
        if (!StudioYas.Applies(race)) return;
        var ps = Strings.Parts;
        bool box = YasBox;
        var dir = PartTarget(slot).Dir;
        var shown = new List<StudioYas.Note>();
        foreach (var pick in Targets(slot))
        {
            var result = YasLookup(slot, pick);
            var notes = StudioYas.NotesFor(result, box, garmentYas, dir == null ? null : wornCache.Get(dir, slot), garmentIsChest);
            shown.AddRange(notes);
            foreach (var note in notes)
            {
                string? text = note switch
                {
                    StudioYas.Note.Looking => ps.RetargetYasLooking,
                    StudioYas.Note.Swapped => string.Format(ps.RetargetYasSwappedFmt, result!.Yas!.Label, pick.Label),
                    StudioYas.Note.SwappedFromWorn => string.Format(ps.RetargetYasWornDiffersFmt,
                        WornLabel(slot, dir) ?? pick.Label, result!.Yas!.Label),
                    StudioYas.Note.YasGarmentPlainHasYas => string.Format(ps.RetargetYasAvailableFmt, pick.Label, result!.Yas!.Label),
                    StudioYas.Note.YasGarmentPlainNoYas => string.Format(ps.RetargetYasNoneFmt, pick.Label),
                    StudioYas.Note.PlainGarmentOnYas => string.Format(ps.RetargetYasPlainOnYasFmt, EffectiveTarget(slot, pick).Label),
                    StudioYas.Note.Ambiguous => string.Format(ps.RetargetYasAmbiguousFmt, pick.Label,
                        string.Join(", ", result!.Tied!.Select(t => t.Label))),
                    _ => null,
                };
                if (text == null) continue;
                if (StudioYas.IsWarning(note))
                    using (ImRaii.PushColor(ImGuiCol.Text, ProteusStyle.Warn))
                        ImGui.TextWrapped(text);
                else
                    using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled)))
                        ImGui.TextWrapped(text);
            }
        }

        if (!StudioYas.ShowsBox(shown)) return;
        bool on = config.SizeSetYas;
        // One box per row that shows it, each its own ImGui ID; all of them the one setting.
        if (ImGui.Checkbox(ps.RetargetYasBox + slot, ref on))
        {
            config.SizeSetYas = on;
            config.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Strings.SizeSet.YasTip);
    }

    /// <summary>The label of the size worn in a slot's body, when known.</summary>
    private string? WornLabel(string slot, string? dir)
        => dir != null && wornCache.Get(dir, slot) is { } rel
            ? PartTarget(slot).Catalog?.For(slot, race).FirstOrDefault(o => string.Equals(o.Rel, rel, StringComparison.OrdinalIgnoreCase))?.Label
            : null;
}
