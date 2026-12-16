using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using Proteus.Localization;
using Proteus.Services;

namespace Proteus.Gui;

/// <summary>
/// The Old Bibo skin section: the switch, what is worn renamed or left, and the two buttons. A view only: the old Bibo
/// skin stage of <see cref="VariantRepointWatcher"/> does the work, with this window shut or open.
/// </summary>
internal sealed class OldBiboSkinPanel(VariantRepointWatcher watcher, Configuration config)
{
    public void Draw()
    {
        var s = Strings.Settings;
        var on = config.AutoOldBiboSkin;
        if (ImGui.Checkbox(s.OldBiboSkinAuto, ref on))
        {
            // The watcher sees the change on its next frame: on looks at what is worn, off only stops.
            lock (config.Gate) config.AutoOldBiboSkin = on;
            config.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.OldBiboSkinAutoTip);
        ImGui.SameLine();
        ImGuiComponents.HelpMarker(s.OldBiboSkinAutoTip);

        var view = watcher.OldBiboSkinCurrent;
        if (StatusText(view) is { } status)
        {
            ImGui.TextDisabled(status);
            if (StatusTooltip(view) is { } tip && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        }

        using (ImRaii.Disabled(view.Busy))
        {
            if (ImGui.Button(s.OldBiboSkinFixNow)) watcher.FixOldBiboSkinWornNow();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(view.Busy ? s.GearVariantsBusy : s.OldBiboSkinFixNowTip);
        }
        ImGui.SameLine();
        if (ProteusStyle.ArmedButton(s.OldBiboSkinUndoWorn, s.OldBiboSkinUndoWornTip, blocked: view.Busy,
                                     blockedTip: s.GearVariantsBusy))
            watcher.UndoOldBiboSkinWorn();
        if (ResultText(view) is { } result) ImGui.TextWrapped(result);
    }

    /// <summary>The status line under the switch, or null when there is nothing to say (off).</summary>
    internal static string? StatusText(VariantRepointWatcher.OldBiboView view)
    {
        var s = Strings.Settings;
        if (!view.Enabled) return null;
        if (view.Waiting != "none") return s.OldBiboSkinWaiting;
        var counts = string.Format(s.OldBiboSkinStatusFmt, view.RenamedList.Count, view.LeftList.Count);
        return view.AwaitingRedraw ? counts + "\n" + s.OldBiboSkinNextRedraw : counts;
    }

    /// <summary>The renamed files by mod, then the reasons pieces were left with a count; null when neither.</summary>
    internal static string? StatusTooltip(VariantRepointWatcher.OldBiboView view)
    {
        var parts = new List<string>();
        if (view.RenamedList.Count > 0)
            parts.Add(string.Format(Strings.Settings.OldBiboSkinRenamedTipFmt,
                string.Join("\n", view.RenamedList.Select(r => $"{r.ModDir}: {r.File}"))));
        if (view.LeftList.Count > 0)
        {
            var lines = view.LeftList.GroupBy(l => l.Reason)
                                     .OrderByDescending(g => g.Count())
                                     .ThenBy(g => g.Key, System.StringComparer.Ordinal)
                                     .Select(g => $"{g.Count()} × {ReasonText(g.Key)}");
            parts.Add(string.Format(Strings.Settings.OldBiboSkinLeftTipFmt, string.Join("\n", lines)));
        }
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>What the last "Undo for what I'm wearing" did; null after any other run.</summary>
    internal static string? ResultText(VariantRepointWatcher.OldBiboView view)
    {
        if (view.LastRun is not { Kind: "undo-worn" } r) return null;
        if (r.NothingRecorded) return Strings.Settings.OldBiboSkinNothingRecorded;
        var line = string.Format(Strings.Settings.OldBiboSkinResultFmt, r.Removed, r.Kept, r.Refused);
        return r.Message.Length > 0 ? line + "\n" + r.Message : line;
    }

    internal static string ReasonText(string reason)
    {
        var s = Strings.Settings;
        return reason switch
        {
            "not-womens" => s.OldBiboSkinReasonNotWomens,
            "shared-path" => s.OldBiboSkinReasonSharedPath,
            "bibo-not-served" => s.OldBiboSkinReasonBiboNotServed,
            "other-collections" => s.OldBiboSkinReasonOtherCollections,
            "settings-unreadable" => s.OldBiboSkinReasonSettingsUnreadable,
            "mixed-names" => s.OldBiboSkinReasonMixedNames,
            "mod-ships-skin" => s.OldBiboSkinReasonModShipsSkin,
            "declined" => s.OldBiboSkinReasonDeclined,
            "later-edit" => s.OldBiboSkinReasonLaterEdit,
            "no-bibo-body" => s.OldBiboSkinReasonNoBiboBody,
            "off-body" => s.OldBiboSkinReasonOffBody,
            "too-little-skin" => s.OldBiboSkinReasonTooLittleSkin,
            "not-bibo-layout" => s.OldBiboSkinReasonNotBiboLayout,
            "maps-missing" => s.OldBiboSkinReasonMapsMissing,
            "unreadable" => s.OldBiboSkinReasonUnreadable,
            "changed" => s.OldBiboSkinReasonChanged,
            "record-unreadable" => s.OldBiboSkinReasonRecordUnreadable,
            _ => s.OldBiboSkinReasonWriteFailed,
        };
    }
}
