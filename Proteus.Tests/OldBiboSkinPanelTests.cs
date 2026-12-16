using System;
using System.IO;
using System.Linq;
using Proteus.Gui;
using Proteus.Localization;
using Proteus.Services;
using Proteus.Services.OldBiboSkin;
using Xunit;

namespace Proteus.Tests;

/// <summary>The old Bibo skin section's status line, tooltip and result (<see cref="OldBiboSkinPanel"/>).</summary>
public class OldBiboSkinPanelTests
{
    private static VariantRepointWatcher.OldBiboView View(bool on = true, string waiting = "none", bool redraw = false,
                                                          VariantRepointWatcher.RunInfo? last = null)
        => new(Enabled: on, Waiting: waiting, AwaitingRedraw: redraw,
               Renamed: [new("Old Top", "chara/equipment/e6109/model/c0201e6109_top.mdl", [], [], null)],
               Left: [new("A", "a.mdl", "not-bibo-layout", null), new("B", "b.mdl", "not-bibo-layout", null),
                      new("C", "c.mdl", "other-collections", null)],
               LastRun: last);

    [Fact] // [AC-old-bibo-skin-7]
    public void Status_off_waiting_counts_and_next_redraw()
    {
        Assert.Null(OldBiboSkinPanel.StatusText(View(on: false)));
        Assert.Equal(Strings.Settings.OldBiboSkinWaiting, OldBiboSkinPanel.StatusText(View(waiting: "penumbra")));
        var counts = string.Format(Strings.Settings.OldBiboSkinStatusFmt, 1, 3);
        Assert.Equal(counts, OldBiboSkinPanel.StatusText(View()));
        Assert.Equal(counts + "\n" + Strings.Settings.OldBiboSkinNextRedraw, OldBiboSkinPanel.StatusText(View(redraw: true)));
    }

    [Fact] // [AC-old-bibo-skin-7]
    public void Tooltip_lists_renamed_files_and_each_reason_localized()
    {
        var tip = OldBiboSkinPanel.StatusTooltip(View())!;
        Assert.Contains("Old Top: chara/equipment/e6109/model/c0201e6109_top.mdl", tip);
        Assert.Contains("2 × " + Strings.Settings.OldBiboSkinReasonNotBiboLayout, tip);
        Assert.Contains("1 × " + Strings.Settings.OldBiboSkinReasonOtherCollections, tip);
        Assert.Null(OldBiboSkinPanel.StatusTooltip(new VariantRepointWatcher.OldBiboView(Enabled: true)));

        var texts = Enum.GetValues<OldBiboSkinPlan.Left>().Select(OldBiboSkinPlan.ReasonName)
                        .Select(OldBiboSkinPanel.ReasonText).ToList();
        Assert.Equal(texts.Count, texts.Distinct().Count());
    }

    [Fact] // [AC-old-bibo-skin-7]
    public void Result_only_after_undo_worn()
    {
        var at = DateTime.UtcNow;
        Assert.Null(OldBiboSkinPanel.ResultText(View()));
        Assert.Null(OldBiboSkinPanel.ResultText(View(last: new("fix-worn-now", 1, 1, 0, 0, 0, true, true, at))));
        Assert.Equal(Strings.Settings.OldBiboSkinNothingRecorded,
                     OldBiboSkinPanel.ResultText(View(last: new("undo-worn", 0, 0, 0, 0, 0, false, false, at, NothingRecorded: true))));
        Assert.Equal(string.Format(Strings.Settings.OldBiboSkinResultFmt, 2, 1, 1) + "\nwhy",
                     OldBiboSkinPanel.ResultText(View(last: new("undo-worn", 1, 2, 2, 1, 1, true, true, at, "why"))));
    }

    [Fact] // [AC-old-bibo-skin-7]
    public void Buttons_wait_while_busy_and_the_switch_saves()
    {
        var panel = File.ReadAllText(OldBiboSkinStageTests.SourcePath("Proteus/Gui/OldBiboSkinPanel.cs"));
        Assert.Contains("watcher.FixOldBiboSkinWornNow()", panel);
        Assert.Contains("watcher.UndoOldBiboSkinWorn()", panel);
        Assert.Contains("blocked: view.Busy", panel);
        Assert.Contains("config.AutoOldBiboSkin = on;", panel);
        Assert.Contains("config.Save();", panel);
        var settings = File.ReadAllText(OldBiboSkinStageTests.SourcePath("Proteus/Gui/SettingsTab.cs"));
        Assert.True(settings.IndexOf("SecOldBiboSkin", StringComparison.Ordinal)
                    > settings.IndexOf("SecGearVariants", StringComparison.Ordinal), "under Gear variants");
    }

    [Fact] // [AC-old-bibo-skin-7]
    public void ConfigurationDefaults_AutoOldBiboSkin_is_true()
    {
        Assert.True(new Configuration().AutoOldBiboSkin);
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(new Configuration { AutoOldBiboSkin = false });
        Assert.False(Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>(json)!.AutoOldBiboSkin);
        Assert.True(Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>("{}")!.AutoOldBiboSkin);
    }
}
