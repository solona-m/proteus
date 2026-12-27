using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using Proteus.Interop;
using Proteus.Localization;
using Proteus.Services;

namespace Proteus.Gui;

/// <summary>The Bindings tab's gear section: the toggle, the table of bound pieces and the "Bind a worn piece" popup.</summary>
internal sealed class GearBindingsSection
{
    private readonly Configuration config;
    private readonly GearBindingService gear;
    private readonly PenumbraBridge penumbra;

    public GearBindingsSection(Configuration config, GearBindingService gear, PenumbraBridge penumbra)
    {
        this.config = config;
        this.gear = gear;
        this.penumbra = penumbra;
    }

    private string _filter = "";
    private float _tableWidth;
    // Read-only "worn" marker while actor-host owns the local player: the old tick is off and has cleared its worn
    // baseline, so read Glamourer's actual state instead. Throttled, and only while the Bindings tab is drawn.
    private const long WornRefreshMs = 500;
    private Dictionary<string, ulong>? _liveWorn;
    private long _liveWornAt;
    private bool _liveWornAsked;

    // Penumbra's mod list for the rows' names and "missing" marks, asked at most every few seconds (never each frame:
    // a failing IPC logs on every call).
    private const long InstalledRefreshMs = 5000;
    private IReadOnlyDictionary<string, string>? _installed;
    private long _installedAt;
    private bool _installedAsked;

    private IReadOnlyDictionary<string, string>? InstalledMods()
    {
        long now = Environment.TickCount64;
        if (!_installedAsked || now - _installedAt >= InstalledRefreshMs)
        {
            _installed = penumbra.GetAllMods();
            _installedAt = now;
            _installedAsked = true;
        }
        return _installed;
    }

    // The popup's state, read once when it opens (D9).
    private bool _openPopup;
    private PopupModel? _popup;
    private int _pieceIndex;
    private HashSet<string> _ticked = new(StringComparer.OrdinalIgnoreCase);
    private bool _switchOffOthers;
    private bool _confirmReplace;
    private string? _captureFailed;

    private const int ModsTooltipRows = 30;

    private Dictionary<string, ulong>? LiveWorn()
    {
        long now = Environment.TickCount64;
        if (_liveWornAsked && now - _liveWornAt < WornRefreshMs) return _liveWorn;
        _liveWornAsked = true;
        _liveWornAt = now;
        // Keep the last successful snapshot if Glamourer is momentarily unreadable; the first read may still be null.
        if (gear.ReadWornNow() is { } worn) _liveWorn = worn;
        return _liveWorn;
    }

    internal void Draw()
    {
        var s = Strings.GearBindings;
        var c = Strings.Common;

        bool on = config.GearBindingEnabled;
        if (ImGui.Checkbox(s.Enable, ref on))
        {
            // The settle sees the edge on its next tick: off forgets with no write, on takes what is worn as at load (D8).
            config.GearBindingEnabled = on;
            config.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.EnableTip);
        ImGui.Indent();
        ImGui.TextDisabled(s.DesignWins);
        ImGui.Unindent();

        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Link, s.BindBtn))
            OpenPopup();
        ImGui.SameLine();
        ImGui.SetNextItemWidth(ProteusStyle.S(240f));
        ImGui.InputTextWithHint("##gearBindingFilter", Strings.Export.FilterHint, ref _filter, 64);

        DrawPopup(s, c);

        var bindings = gear.Bindings;
        if (bindings.Count == 0)
        {
            ImGui.TextDisabled(s.None);
            return;
        }

        bool featureOn = gear.FeatureOn;
        bool actorHostOwned = gear.ActorHostOwned;
        var liveWorn = actorHostOwned ? LiveWorn() : null;
        Func<GearKey, bool> isWorn = actorHostOwned
            ? key => GearBindingsView.IsWornIn(liveWorn, key)
            : gear.IsWorn;
        var rows = GearBindingsView.Rows(bindings, featureOn, isWorn, gear.IsOverridesOnly,
            InstalledMods(), gear.Names, _filter, c, s, actorHostOwned);
        if (rows.Count == 0)
        {
            ProteusStyle.DisabledWrapped(string.Format(Strings.Export.NoMatchFmt, _filter));
            StatusWindow.HoldWindowWidth(_tableWidth);
            return;
        }

        if (!ImGui.BeginTable("##gearBindings", 4,
                ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg))
            return;
        ImGui.TableSetupColumn(s.ColPiece + "###gearPiece", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn(s.ColMods + "###gearMods", ImGuiTableColumnFlags.WidthFixed, ProteusStyle.S(90f));
        ImGui.TableSetupColumn(Strings.Bindings.ColCaptured + "###gearCaptured", ImGuiTableColumnFlags.WidthFixed, ProteusStyle.S(90f));
        ImGui.TableSetupColumn("##gearAct", ImGuiTableColumnFlags.WidthFixed, ProteusStyle.S(300f));
        ImGui.TableHeadersRow();

        GearKey? toApply = null, toUpdate = null, toUnbind = null;
        var bs = Strings.Bindings;
        foreach (var row in rows)
        {
            ImGui.TableNextRow();
            if (row.Worn)
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32(ProteusStyle.Binding with { W = 0.20f }));

            ImGui.TableNextColumn();
            if (row.Worn)
            {
                ProteusStyle.Pill(s.PillWorn, ProteusStyle.Binding);
                if (GearBindingsView.WornTip(row, s) is { } tip && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
                ImGui.SameLine();
                ImGui.TextColored(ProteusStyle.Binding, row.Label);
            }
            else
                ImGui.TextUnformatted(row.Label);

            ImGui.TableNextColumn();
            ImGui.TextDisabled(string.Format(bs.ModCountFmt, row.ModCount) + (row.SwitchOffOthers ? " +" : ""));
            if (ImGui.IsItemHovered())
            {
                using var t = ImRaii.Tooltip();
                var lines = GearBindingsView.ModTooltipLines(row, s, bs);
                foreach (var line in lines.Take(ModsTooltipRows)) ImGui.TextUnformatted(line);
                if (lines.Count > ModsTooltipRows) ImGui.TextDisabled(string.Format(bs.ModListMoreFmt, lines.Count - ModsTooltipRows));
            }

            ImGui.TableNextColumn();
            var ago = DateTime.UtcNow - row.CapturedUtc;
            ImGui.TextDisabled(
                ago.TotalSeconds  < 60 ? string.Format(bs.SecondsAgoFmt, ago.TotalSeconds.ToString("F0"))
                : ago.TotalMinutes < 60 ? string.Format(bs.MinutesAgoFmt, ago.TotalMinutes.ToString("F0"))
                :                         string.Format(bs.HoursAgoFmt, ago.TotalHours.ToString("F0")));

            ImGui.TableNextColumn();
            using (ImRaii.PushId($"{row.Key.Slot}:{row.Key.ItemId}"))
            {
                bool allowed = row.Gate == RowGate.Allowed;
                using (ImRaii.Disabled(!allowed))
                {
                    if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.PlayCircle, bs.Apply)) toApply = row.Key;
                }
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(GearBindingsView.ApplyTip(row.Gate, s));
                ImGui.SameLine();
                using (ImRaii.Disabled(!allowed))
                {
                    if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Save, bs.Update)) toUpdate = row.Key;
                }
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(GearBindingsView.UpdateTip(row.Gate, s));
                ImGui.SameLine();
                if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Unlink, bs.Unbind)) toUnbind = row.Key;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(s.UnbindTip);
            }
        }
        ImGui.EndTable();
        _tableWidth = ImGui.GetItemRectSize().X;

        // After EndTable: each changes the state the rows were drawn from.
        if (toApply is { } a) gear.ApplyNow(a);
        if (toUpdate is { } u) gear.Update(u);
        if (toUnbind is { } x) gear.Unbind(x);
    }

    private void OpenPopup()
    {
        _popup = GearBindingsView.Popup(gear.ReadWornNow(), gear.CarrierSlots, gear.CarrierItemIds, gear.PopupModsNow(),
            gear.Find, gear.Names, Strings.Common, Strings.GearBindings);
        _pieceIndex = 0;
        _switchOffOthers = false;
        _confirmReplace = false;
        _captureFailed = null;
        PreTick();
        _openPopup = true;
    }

    private void PreTick()
    {
        _ticked = GearBindingsView.StartTicks(null);
        if (_popup is not { Note: null } m || m.Pieces.Count == 0) return;
        var had = gear.Find(m.Pieces[Math.Clamp(_pieceIndex, 0, m.Pieces.Count - 1)].Key);
        _ticked = GearBindingsView.StartTicks(had);
        if (had != null) _switchOffOthers = had.SwitchOffOthers;
    }

    private void DrawPopup(GearBindingsStrings s, CommonStrings c)
    {
        if (_openPopup)
        {
            ImGui.OpenPopup(s.PopupTitle);
            _openPopup = false;
        }

        ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        bool open = true;
        if (!ImGui.BeginPopupModal(s.PopupTitle, ref open, ImGuiWindowFlags.AlwaysAutoResize)) return;
        using var end = new EndPopupOnDispose();

        if (_popup is not { } m)
        {
            ImGui.CloseCurrentPopup();
            return;
        }

        if (m.Note != null)
        {
            ImGui.TextDisabled(m.Note);
            ImGui.Spacing();
            if (ImGui.Button(Strings.HairPort.Cancel)) ImGui.CloseCurrentPopup();
            return;
        }

        _pieceIndex = Math.Clamp(_pieceIndex, 0, m.Pieces.Count - 1);
        var piece = m.Pieces[_pieceIndex];
        ImGui.SetNextItemWidth(ProteusStyle.S(320f));
        if (ImGui.BeginCombo(s.PopupPiece + "###gearPopupPiece", piece.Label))
        {
            for (int i = 0; i < m.Pieces.Count; i++)
                if (ImGui.Selectable(m.Pieces[i].Label + $"###gearPiece{i}", i == _pieceIndex) && i != _pieceIndex)
                {
                    _pieceIndex = i;
                    _confirmReplace = false;
                    _captureFailed = null;
                    PreTick();
                }
            ImGui.EndCombo();
        }
        piece = m.Pieces[_pieceIndex];

        ImGui.Spacing();
        ImGui.TextUnformatted(s.PopupMods);
        using (var child = ImRaii.Child("##gearPopupMods", ProteusStyle.S(460f, 260f), true))
        {
            if (child)
                foreach (var (mod, _, draws) in GearBindingsView.PopupMods(m, piece))
                {
                    bool ticked = _ticked.Contains(mod.ModDirectory);
                    if (ImGui.Checkbox($"{mod.Name}###gearMod:{mod.ModDirectory}", ref ticked))
                    {
                        if (ticked) _ticked.Add(mod.ModDirectory); else _ticked.Remove(mod.ModDirectory);
                    }
                    ImGui.SameLine();
                    ImGui.TextDisabled(mod.Enabled ? s.PopupOn : s.PopupOff);
                    if (draws)
                    {
                        ImGui.SameLine();
                        ImGui.TextColored(ProteusStyle.Binding, s.PopupDrawsOnPiece);
                    }
                }
        }

        ImGui.Checkbox(s.PopupSwitchOffOthers + "###gearSwitchOff", ref _switchOffOthers);

        ImGui.Spacing();
        if (_confirmReplace && GearBindingsView.ReplaceQuestion(piece, s) is { } question)
            ImGui.TextColored(ProteusStyle.Warn, question);
        if (_captureFailed != null)
            ImGui.TextColored(ProteusStyle.Warn, string.Format(s.PopupCaptureFailedFmt, _captureFailed));

        using (ImRaii.Disabled(!GearBindingsView.CanBind(_ticked.Count, _switchOffOthers)))
        {
            if (ImGui.Button(s.PopupBind + "###gearPopupBind"))
            {
                if (piece.AlreadyBound && !_confirmReplace) _confirmReplace = true;
                else if (Bind(piece))
                    ImGui.CloseCurrentPopup();
            }
        }
        ImGui.SameLine();
        if (ImGui.Button(Strings.HairPort.Cancel)) ImGui.CloseCurrentPopup();
    }

    /// <summary>False, with a note under the button, when a ticked mod couldn't be captured: nothing is bound then.</summary>
    private bool Bind(PopupPiece piece)
    {
        if (GearBindingActions.CaptureAll(_ticked, gear.CaptureMod, out var failed) is not { } mods)
        {
            _captureFailed = string.Join(", ", failed);
            return false;
        }
        _captureFailed = null;
        gear.Bind(GearBindingActions.NewBinding(piece.Key, piece.ItemName, piece.ModelSet, _switchOffOthers, mods, DateTime.UtcNow));
        return true;
    }

    // EndPopup is only legal after BeginPopupModal returned true; every exit above passes through here.
    private readonly struct EndPopupOnDispose : IDisposable
    {
        public void Dispose() => ImGui.EndPopup();
    }
}
