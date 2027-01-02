using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using Proteus.Localization;
using Proteus.Services;

namespace Proteus.Gui;

/// <summary>
/// The Necklaces and bracelets section: the switch, what the worn chest piece shows or hides and why, and the two buttons.
/// A view only: the show accessories stage of <see cref="VariantRepointWatcher"/> does the work, with this window shut or open.
/// </summary>
internal sealed class ShowAccessoriesPanel(VariantRepointWatcher watcher, Configuration config)
{
    public void Draw()
    {
        var s = Strings.Settings;
        var on = config.AutoShowAccessories;
        if (ImGui.Checkbox(s.ShowAccessoriesAuto, ref on))
        {
            // The watcher sees the change on its next frame: on looks at what is worn, off only stops.
            lock (config.Gate) config.AutoShowAccessories = on;
            config.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.ShowAccessoriesAutoTip);
        ImGui.SameLine();
        ImGuiComponents.HelpMarker(s.ShowAccessoriesAutoTip);

        var view = watcher.ShowAccessoriesCurrent;
        if (StatusText(view) is { } status)
        {
            using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled))) ImGui.TextWrapped(status);
            if (StatusTooltip(view) is { } tip && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        }

        using (ImRaii.Disabled(view.Busy))
        {
            if (ImGui.Button(s.ShowAccessoriesShowNow)) watcher.ShowAccessoriesWornNow();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(view.Busy ? s.GearVariantsBusy : s.ShowAccessoriesShowNowTip);
        }
        ImGui.SameLine();
        if (ProteusStyle.ArmedButton(s.ShowAccessoriesUndoWorn, s.ShowAccessoriesUndoWornTip, blocked: view.Busy,
                                     blockedTip: s.GearVariantsBusy))
            watcher.UndoShowAccessoriesWorn();
        if (ResultText(view) is { } result) ImGui.TextWrapped(result);
    }

    /// <summary>The lines under the switch; null when there is nothing to say (off, and nothing waits).</summary>
    internal static string? StatusText(VariantRepointWatcher.ShowView view)
    {
        var s = Strings.Settings;
        if (view.Enabled && view.Waiting != "none") return s.GearVariantsWaiting;
        var lines = new List<string>();
        if (view.Enabled)
            lines.Add(string.Format(s.ShowAccessoriesStatusFmt,
                view.ShownList.Sum(r => (r.Necklace ? 1 : 0) + (r.Bracelets ? 1 : 0)), view.LeftList.Count));
        if (view.AwaitingList.Count > 0)
            lines.Add(string.Format(s.ShowAccessoriesNextLoadFmt, string.Join(", ", view.AwaitingList.Select(SlotText))));
        lines.AddRange(view.StillHiddenList.Select(h => h.By == "hat" ? s.ShowAccessoriesHiddenByHat : s.ShowAccessoriesHiddenByGloves));
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    /// <summary>What Proteus shows, by mod, then what was left hidden with why; null when neither.</summary>
    internal static string? StatusTooltip(VariantRepointWatcher.ShowView view)
    {
        var s = Strings.Settings;
        var parts = new List<string>();
        if (view.ShownList.Count > 0)
            parts.Add(string.Format(s.ShowAccessoriesShownTipFmt, string.Join("\n", view.ShownList.Select(r =>
                $"{r.ModDir}: {string.Join(", ", new[] { r.Necklace ? SlotText("nek") : null, r.Bracelets ? SlotText("wrs") : null }.Where(x => x != null))}"))));
        if (view.LeftList.Count > 0)
            parts.Add(string.Format(s.ShowAccessoriesLeftTipFmt,
                                    string.Join("\n", view.LeftList.Select(l => $"{SlotText(l.Slot)}: {ReasonText(l.Reason)}"))));
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>What the last button press did, where there is something to say.</summary>
    internal static string? ResultText(VariantRepointWatcher.ShowView view)
    {
        var s = Strings.Settings;
        if (view.LastRun is not { } r) return null;
        if (r.Kind != "undo-worn") return r.Kind == "show-worn-now" && r.Message.Length > 0 ? r.Message : null;
        if (r.NothingRecorded) return s.ShowAccessoriesNothingRecorded;
        var lines = new List<string> { string.Format(s.ShowAccessoriesResultFmt, r.Removed, r.Kept, r.Refused) };
        if (r.Message.Length > 0) lines.Add(r.Message);
        if (r.Rehost == "running") lines.Add(s.ShowAccessoriesRehosting);
        else if (r.Rehost == "timed-out") lines.Add(s.ShowAccessoriesRehostTimedOut);
        return string.Join("\n", lines);
    }

    internal static string SlotText(string slot)
        => slot == "nek" ? Strings.Settings.ShowAccessoriesNecklace : Strings.Settings.ShowAccessoriesBracelets;

    internal static string ReasonText(string reason)
    {
        var s = Strings.Settings;
        return reason switch
        {
            "author-hides" => s.ShowAccessoriesReasonAuthorHides,
            "author-choice" => s.ShowAccessoriesReasonAuthorChoice,
            "other-mod" => s.ShowAccessoriesReasonOtherMod,
            "game-item" => s.ShowAccessoriesReasonGameItem,
            "meta-unreadable" => s.ShowAccessoriesReasonMetaUnreadable,
            "game-table-unreadable" => s.ShowAccessoriesReasonGameTableUnreadable,
            "legacy-mod" => s.ShowAccessoriesReasonLegacyMod,
            "proteus-pack" => s.ShowAccessoriesReasonProteusPack,
            "unclear-options" => s.ShowAccessoriesReasonUnclearOptions,
            "declined" => s.ShowAccessoriesReasonDeclined,
            "changed-since" => s.ShowAccessoriesReasonChangedSince,
            "record-unreadable" => s.ShowAccessoriesReasonRecordUnreadable,
            _ => s.ShowAccessoriesReasonWriteFailed,
        };
    }
}
