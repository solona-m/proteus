using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Proteus.Gui;
using Proteus.Localization;
using Proteus.Services;
using Proteus.Services.ShowAccessories;
using Xunit;
using static Proteus.Services.ShowAccessories.ShowAccessoriesPlan;

namespace Proteus.Tests;

/// <summary>The Necklaces and bracelets section, its setting, its texts and its documents.</summary>
public class ShowAccessoriesPanelTests
{
    private static readonly VariantRepointWatcher.ShowView View = new(
        Enabled: true, Shown: [new("Dress", "e0330 Body", true, false)], Left: [new("Dress", "e0330 Body", "wrs", "author-hides")]);

    [Fact] // [AC-show-accessories-8]
    public void Panel_status_waiting_still_hidden_and_every_reason_has_text()
    {
        var s = Strings.Settings;
        Assert.Null(ShowAccessoriesPanel.StatusText(new VariantRepointWatcher.ShowView()));
        Assert.Equal(s.GearVariantsWaiting, ShowAccessoriesPanel.StatusText(View with { Waiting = "penumbra" }));
        var counts = string.Format(s.ShowAccessoriesStatusFmt, 1, 1);
        Assert.Equal(counts, ShowAccessoriesPanel.StatusText(View));
        var text = ShowAccessoriesPanel.StatusText(View with { AwaitingLoad = ["nek"], StillHidden = [("wrs", "gloves"), ("nek", "hat")] })!;
        Assert.Equal([counts, string.Format(s.ShowAccessoriesNextLoadFmt, s.ShowAccessoriesNecklace), s.ShowAccessoriesHiddenByGloves,
                      s.ShowAccessoriesHiddenByHat], text.Split('\n'));

        var tip = ShowAccessoriesPanel.StatusTooltip(View)!;
        Assert.Contains("Dress: " + s.ShowAccessoriesNecklace, tip);
        Assert.Contains(s.ShowAccessoriesBracelets + ": " + s.ShowAccessoriesReasonAuthorHides, tip);
        Assert.Null(ShowAccessoriesPanel.StatusTooltip(new VariantRepointWatcher.ShowView(Enabled: true)));

        var texts = Enum.GetValues<Reason>().Select(r => ShowAccessoriesPanel.ReasonText(ReasonName(r))).ToList();
        Assert.Equal(texts.Count, texts.Distinct().Count());
    }

    [Fact] // [AC-show-accessories-6] [EDGE-show-accessories-23]
    public void Nothing_recorded_is_said()
    {
        var s = Strings.Settings;
        string? Result(VariantRepointWatcher.ShowRunInfo? run) => ShowAccessoriesPanel.ResultText(View with { LastRun = run });
        Assert.Null(Result(null));
        Assert.Null(Result(new("repoint", 1, 1)));
        Assert.Equal(s.ShowAccessoriesNothingRecorded, Result(new("undo-worn", NothingRecorded: true)));
        var done = string.Format(s.ShowAccessoriesResultFmt, 2, 1, 0);
        Assert.Equal(done, Result(new("undo-worn", 1, 0, 2, 1)));
        Assert.Equal(done + "\n" + s.ShowAccessoriesRehosting, Result(new("undo-worn", 1, 0, 2, 1, Rehost: "running")));
        Assert.Equal(done + "\n" + s.ShowAccessoriesRehostTimedOut, Result(new("undo-worn", 1, 0, 2, 1, Rehost: "timed-out")));
    }

    [Fact] // [AC-show-accessories-5]
    public void Default_is_on_missing_reads_on_off_round_trips()
    {
        Assert.True(new Configuration().AutoShowAccessories);
        Assert.True(Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>("{}")!.AutoShowAccessories);
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(new Configuration { AutoShowAccessories = false });
        Assert.False(Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>(json)!.AutoShowAccessories);
    }

    private static string Doc(string rel) => File.ReadAllText(OldBiboSkinStageTests.SourcePath(rel)).Replace("\r\n", "\n");

    private static Dictionary<string, string> Strs(string lang)
        => JsonDocument.Parse(Doc($"Proteus/Localization/{lang}.json")).RootElement.EnumerateObject()
            .Where(p => p.Name.Contains("ShowAccessories", StringComparison.Ordinal))
            .ToDictionary(p => p.Name, p => p.Value.GetProperty("message").GetString()!);

    [Theory] // [AC-show-accessories-8]
    [InlineData("de")] [InlineData("es")] [InlineData("fr")] [InlineData("ja")] [InlineData("ko")] [InlineData("ru")] [InlineData("zh")]
    public void ShowAccessories_strings_are_translated_not_copied(string lang)
    {
        var (en, other) = (Strs("en"), Strs(lang));
        Assert.Equal(33, en.Count);
        Assert.Equal(en.Keys.Order(), other.Keys.Order());
        // "bracelets" is the French word too.
        Assert.Equal(lang == "fr" ? ["Settings.ShowAccessories.Bracelets"] : Array.Empty<string>(), en.Keys.Where(k => other[k] == en[k]));
    }

    [Theory] // [AC-show-accessories-8]
    [InlineData("en", "README.md")] [InlineData("de", "docs/README.de.md")] [InlineData("es", "docs/README.es.md")]
    [InlineData("fr", "docs/README.fr.md")] [InlineData("ja", "docs/README.ja.md")] [InlineData("ko", "docs/README.ko.md")]
    [InlineData("ru", "docs/README.ru.md")] [InlineData("zh", "docs/README.zh.md")]
    public void Readme_names_the_show_accessories_setting(string lang, string readme)
    {
        var (s, doc) = (Strs(lang), Doc(readme));
        Assert.Contains("##### " + s["Settings.Section.ShowAccessories"] + "\n", doc);
        foreach (var key in new[] { "Auto.Label", "ShowNow", "UndoWorn" })
            Assert.Contains("**" + s["Settings.ShowAccessories." + key] + "**", doc);
    }

    [Fact] // [AC-show-accessories-9]
    public void Docs_cover_the_route_the_writer_and_exports()
    {
        Assert.Contains("ShowAccessories/ShowAccessoriesWriter.cs", Doc("AGENTS.md"));
        var qa = Doc("docs/agent-rules/adversarial-qa.md");
        Assert.Contains("| `POST /actions/show-accessories` |", qa);
        foreach (var reason in Enum.GetValues<Reason>()) Assert.Contains(ReasonName(reason), qa);
        Assert.Contains("POST /actions/show-accessories", Doc("docs/adr/0002-qa-harness-compile-out-and-threat-model.md"));
        var creators = Doc("For Creators.md");
        var section = creators[creators.IndexOf("### Necklaces and bracelets", StringComparison.Ordinal)..];
        section = section[..section.IndexOf("### Distributing", StringComparison.Ordinal)].Replace("\n", " ");
        foreach (var needed in new[] { "Proteus/showaccessories.json", "on by default", "travel with a Penumbra export", "Undo for what I'm wearing" })
            Assert.Contains(needed, section);
    }
}

/// <summary>The real game table hides both accessories with e0330, and the plan shows them.</summary>
public class ShowAccessoriesLocalTests
{
    [LocalDataFact(LocalData.GameData)] // [AC-show-accessories-1]
    public void Real_table_e0330_hides_both()
    {
        var table = new Lumina.GameData(LocalData.Path(LocalData.GameData)).GetFile(EqpVisibility.VanillaEqpPath)!.Data;
        ulong body = EqpVisibility.VanillaEntry(table, 330)!.Value & EqpVisibility.BodyMask;
        Assert.Equal(0x270Bul, body);
        var edit = Assert.Single(Judge(330, body, null, [], new HashSet<PenumbraModMeta.ContainerRef>()).Edits);
        Assert.Equal(0x3F0Bul, edit.After);
    }
}
