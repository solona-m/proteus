using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Localization;

namespace Proteus.Services;

/// <summary>One mod line in a row's hover list.</summary>
public sealed record GearModLine(string ModDirectory, string Label, bool Missing, bool Enabled, int Priority, string Options);

/// <summary>One gear binding as the Bindings tab draws it.</summary>
public sealed record GearRow(
    GearKey Key, string Label, string SearchText, bool Worn, bool ColoursOnly, int ModCount, bool SwitchOffOthers,
    DateTime CapturedUtc, RowGate Gate, IReadOnlyList<GearModLine> Mods);

/// <summary>A piece the popup offers.</summary>
public sealed record PopupPiece(GearKey Key, string Label, int? ModelSet, string? ItemName, bool AlreadyBound);

/// <summary>A mod the popup offers.</summary>
public sealed record PopupMod(string ModDirectory, string Name, bool Enabled, int Priority, IReadOnlyList<string> MaterialPaths);

/// <summary>What the popup shows: a note instead of the form when there is nothing to bind.</summary>
public sealed record PopupModel(string? Note, IReadOnlyList<PopupPiece> Pieces, IReadOnlyList<PopupMod> Mods);

/// <summary>A mod the colour notice and Mods tab speak of.</summary>
public enum ColourNoticeKind { None, Preset, GearBinding, DesignBinding }

/// <summary>The gear section's rows, popup and notices, free of ImGui (D26, D27, D30).</summary>
public static class GearBindingsView
{
    /// <summary>Glamourer's slot name in the game's own words (D26); an unknown slot shows raw.</summary>
    public static string SlotLabel(string glamourerSlot, CommonStrings c) => glamourerSlot switch
    {
        "Head"    => c.SlotHead,
        "Body"    => c.SlotBody,
        "Hands"   => c.SlotHands,
        "Legs"    => c.SlotLegs,
        "Feet"    => c.SlotFeet,
        "Ears"    => c.SlotEarrings,
        "Neck"    => c.SlotNecklace,
        "Wrists"  => c.SlotBracelets,
        "RFinger" => c.SlotRightRing,
        "LFinger" => c.SlotLeftRing,
        _         => glamourerSlot,
    };

    /// <summary>The game's name when the lookup is ready, else the name saved at capture, else "Item #id" (D17).</summary>
    public static string ItemName(GearKey key, string? stored, ItemNameIndex? names, GearBindingsStrings s)
    {
        if (names != null && names.TryGet(key.ItemId, out var name, out _)) return name;
        if (!string.IsNullOrWhiteSpace(stored)) return stored;
        return string.Format(s.ItemFmt, key.ItemId);
    }

    public static string PieceLabel(GearKey key, string? stored, ItemNameIndex? names, CommonStrings c, GearBindingsStrings s)
        => string.Format(s.PieceFmt, SlotLabel(key.Slot, c), ItemName(key, stored, names, s));

    /// <summary>Whether a live worn map (e.g. Glamourer's actual state) holds exactly this slot and item.</summary>
    public static bool IsWornIn(IReadOnlyDictionary<string, ulong>? worn, GearKey key)
        => worn != null && worn.TryGetValue(key.Slot, out var id) && id != 0 && id == key.ItemId;

    /// <summary>
    /// Every binding as a row, in slot order then by name; filtered by item, slot label or mod. While off nothing reads as
    /// worn and Apply/Update are gated off (D30). While actor-host owns the local player the old path is suppressed, but
    /// the user's gear-binding switch is still on: the caller supplies the live worn predicate (the old tick's baseline
    /// is cleared when it is off), while Apply/Update stay gated off.
    /// </summary>
    public static List<GearRow> Rows(
        IReadOnlyList<GearBinding> bindings, bool featureOn, Func<GearKey, bool> isWorn, Func<GearKey, bool> coloursOnly,
        IReadOnlyDictionary<string, string>? installed, ItemNameIndex? names, string filter,
        CommonStrings c, GearBindingsStrings s, bool actorHostOwned = false)
    {
        var rows = new List<GearRow>();
        foreach (var b in bindings)
        {
            var key = b.Key;
            var label = PieceLabel(key, b.ItemName, names, c, s);
            bool equipped = isWorn(key);
            bool worn = equipped && (featureOn || actorHostOwned);
            var mods = b.Mods.Select(m =>
            {
                bool missing = installed != null && !installed.ContainsKey(m.ModDirectory);
                var name = installed?.GetValueOrDefault(m.ModDirectory) ?? m.ModDirectory;
                var opts = string.Join("; ", m.Options.Select(kv => $"{kv.Key}: {string.Join(", ", kv.Value)}"));
                return new GearModLine(m.ModDirectory, name, missing, m.Enabled, m.Priority, opts);
            }).ToList();

            var search = string.Join("\n", new[] { label, b.ItemName ?? "", key.Slot }
                .Concat(mods.Select(m => m.Label)).Concat(mods.Select(m => m.ModDirectory)));
            if (filter.Length > 0 && !search.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;

            rows.Add(new GearRow(key, label, search, worn, worn && coloursOnly(key), b.Mods.Count, b.SwitchOffOthers,
                b.CapturedUtc, GearBindingPlanner.Gate(featureOn, equipped), mods));
        }
        return rows.OrderBy(r => GearBindingPlanner.SlotRank(r.Key.Slot))
                   .ThenBy(r => r.Label, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The hover list's lines: state and options per mod, "missing", then "+ others off".</summary>
    public static List<string> ModTooltipLines(GearRow row, GearBindingsStrings s, BindingsStrings bs)
    {
        var lines = new List<string>();
        foreach (var m in row.Mods)
        {
            var state = m.Missing ? bs.ModListMissing
                      : m.Enabled ? string.Format(bs.ModListPriorityFmt, m.Priority)
                      :             bs.ModListOff;
            lines.Add(m.Options.Length > 0 && !m.Missing ? $"{m.Label}  ({state})  {m.Options}" : $"{m.Label}  ({state})");
        }
        if (row.SwitchOffOthers) lines.Add(s.OthersOff);
        return lines;
    }

    /// <summary>The tooltip on the "worn" pill: only a colours-only application has one (D7).</summary>
    public static string? WornTip(GearRow row, GearBindingsStrings s) => row.ColoursOnly ? s.ColoursOnlyTip : null;

    /// <summary>Apply's tooltip under the gate.</summary>
    public static string ApplyTip(RowGate gate, GearBindingsStrings s) => gate switch
    {
        RowGate.Off     => s.OffTip,
        RowGate.NotWorn => s.ApplyNotWornTip,
        _               => s.ApplyTip,
    };

    /// <summary>Update's tooltip under the gate.</summary>
    public static string UpdateTip(RowGate gate, GearBindingsStrings s) => gate switch
    {
        RowGate.Off     => s.OffTip,
        RowGate.NotWorn => s.UpdateNotWornTip,
        _               => s.UpdateTip,
    };

    /// <summary>
    /// The popup's model, read once when it opens. Only filled, non-carrier slots are offered (D15); a slot holding
    /// Glamourer's "Nothing" is empty.
    /// </summary>
    public static PopupModel Popup(
        IReadOnlyDictionary<string, ulong>? worn, IReadOnlyCollection<string> carrierSlots, IReadOnlyCollection<ulong> carrierIds,
        IReadOnlyList<PopupMod> mods, Func<GearKey, GearBinding?> existing, ItemNameIndex? names,
        CommonStrings c, GearBindingsStrings s)
    {
        if (worn == null) return new PopupModel(s.PopupNoGlamourer, [], []);

        var pieces = new List<PopupPiece>();
        foreach (var slot in GearBindingPlanner.SlotOrder)
        {
            if (!worn.TryGetValue(slot, out var id) || id == 0 || GlamourerItemIds.IsEmpty(id)) continue;
            if (carrierSlots.Contains(slot) || carrierIds.Contains(id)) continue;
            var key = new GearKey(slot, id);
            var had = existing(key);
            int? set = names != null && names.TryGet(id, out _, out var s0) ? s0 : had?.ModelSet;
            string? itemName = names != null && names.TryGet(id, out var n, out _) ? n : had?.ItemName;
            pieces.Add(new PopupPiece(key, PieceLabel(key, itemName, names, c, s), set, itemName, had != null));
        }

        if (pieces.Count == 0) return new PopupModel(s.PopupNothingWorn, [], mods);
        if (mods.Count == 0) return new PopupModel(s.PopupNoMods, pieces, []);
        return new PopupModel(null, pieces, mods);
    }

    /// <summary>The popup's mod list for a piece: on mods first, then those drawing on the piece, then by name (D9).</summary>
    public static List<(PopupMod Mod, bool On, bool DrawsOnPiece)> PopupMods(PopupModel model, PopupPiece piece)
        => model.Mods
            .Select(m => (Mod: m, On: m.Enabled,
                          DrawsOnPiece: GearBindingPlanner.DrawsOnPiece(m.MaterialPaths, piece.Key.Slot, piece.ModelSet)))
            .OrderByDescending(x => x.On).ThenByDescending(x => x.DrawsOnPiece)
            .ThenBy(x => x.Mod.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// The mods the popup starts with ticked: what the piece's binding brings, or nothing for a new one. The ticked mods go
    /// off with the piece, so everyday mods that happen to be on are never ticked for the player.
    /// </summary>
    public static HashSet<string> StartTicks(GearBinding? existing)
        => new(existing?.Mods.Select(m => m.ModDirectory) ?? [], StringComparer.OrdinalIgnoreCase);

    /// <summary>Bind needs a ticked mod, or the switch-off (a binding that only switches others off).</summary>
    public static bool CanBind(int ticked, bool switchOffOthers) => ticked > 0 || switchOffOthers;

    /// <summary>The question asked before replacing a piece's binding, or null when it has none.</summary>
    public static string? ReplaceQuestion(PopupPiece piece, GearBindingsStrings s)
        => piece.AlreadyBound ? string.Format(s.PopupReplaceFmt, piece.Label) : null;

    /// <summary>Which layer the colour editor and the Mods tab speak of: preset, then gear binding, then design (D11).</summary>
    public static ColourNoticeKind ColourNotice(bool presetDriven, bool gearDriven, bool designDriven)
        => presetDriven ? ColourNoticeKind.Preset
         : gearDriven   ? ColourNoticeKind.GearBinding
         : designDriven ? ColourNoticeKind.DesignBinding
         :                ColourNoticeKind.None;

    /// <summary>
    /// The Mods tab's Colours button tint and tooltip: <see cref="ColourNotice"/>, except that a pinned preset (shown in
    /// its own cell) leaves the design binding's tooltip as it was before gear bindings; the gear tooltip only shows when
    /// no preset is over the gear layer.
    /// </summary>
    public static ColourNoticeKind ModsTabColourTip(bool presetDriven, bool gearDriven, bool designDriven)
        => ColourNotice(presetDriven, gearDriven, designDriven) is ColourNoticeKind.Preset && designDriven
            ? ColourNoticeKind.DesignBinding
            : ColourNotice(presetDriven, gearDriven, designDriven);

    /// <summary>Every material path an overlay mod names, for the "draws on this piece" tag.</summary>
    public static List<string> MaterialPaths(ProteusMetadata m)
    {
        var paths = new List<string>();
        if (m.Overlays != null) foreach (var o in m.Overlays) paths.AddRange(o.MaterialGamePaths);
        if (m.OptionGroups != null)
            foreach (var g in m.OptionGroups) foreach (var o in g.Options) foreach (var d in o.Overlays)
                paths.AddRange(d.MaterialGamePaths);
        if (m.ContentMaterials != null) paths.AddRange(m.ContentMaterials.Keys);
        return paths;
    }
}
