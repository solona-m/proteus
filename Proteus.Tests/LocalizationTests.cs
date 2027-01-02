using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Guards the localization data, which fails SILENTLY everywhere else: CheapLoc swallows a missing or
/// malformed locale file and falls back to English, so a translation that never loads looks exactly like
/// one that was never written. Nothing at runtime will tell you. These tests are the only thing that will.
/// </summary>
public sealed partial class LocalizationTests
{
    private const string Source = "en";

    private static readonly string[] Locales = ["en", "ja", "de", "fr", "zh", "ko", "es", "ru"];

    public static TheoryData<string> Translations
    {
        get
        {
            var d = new TheoryData<string>();
            foreach (var l in Locales.Where(l => l != Source)) d.Add(l);
            return d;
        }
    }

    /// <summary>Every locale including the English source — the format check applies to en.json too.</summary>
    public static TheoryData<string> AllLocales
    {
        get
        {
            var d = new TheoryData<string>();
            foreach (var l in Locales) d.Add(l);
            return d;
        }
    }

    private sealed class LocEntry
    {
        public string Message { get; set; } = "";
        public string Description { get; set; } = "";
    }

    private static System.Reflection.Assembly ProteusAssembly => typeof(Proteus.Plugin).Assembly;

    private static Dictionary<string, LocEntry> Load(string lang)
    {
        var name = $"Proteus.Localization.{lang}.json";
        using var s = ProteusAssembly.GetManifestResourceStream(name);
        Assert.True(s != null,
            $"{name} is not an embedded resource. Check the <EmbeddedResource Include=\"Localization\\*.json\" /> " +
            "item in Proteus.csproj — Dalamud.Localization resolves this exact manifest name, and a miss " +
            "degrades to English without any error at runtime.");

        var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        return JsonSerializer.Deserialize<Dictionary<string, LocEntry>>(s!, opts)!;
    }

    /// <summary>{0}, {0,-8}, {0:0.##} — but not the {{0}} escape.</summary>
    private static readonly Regex PlaceholderRx = new(@"(?<!\{)\{(\d+)(?:,-?\d+)?(?::[^}]*)?\}", RegexOptions.Compiled);

    private static HashSet<int> Placeholders(string s)
    {
        var set = new HashSet<int>();
        foreach (Match m in PlaceholderRx.Matches(s))
            set.Add(int.Parse(m.Groups[1].Value));
        return set;
    }

    [Fact]
    public void EveryLocaleIsEmbeddedAndParses()
    {
        foreach (var lang in Locales)
            Assert.NotEmpty(Load(lang));
    }

    /// <summary>
    /// CheapLoc returns <c>"#" + key</c> — not the English fallback — when the calling assembly has never
    /// been set up. That is the difference between an unconfigured plugin showing English and showing
    /// "#Settings.General.Enabled.Label" all over its window, and it is silent either way.
    /// <see cref="LocalizationFallbackInit"/> performs the setup here; <c>LocSetup</c>'s constructor does
    /// it in the plugin, before any service or window exists.
    /// </summary>
    [Fact]
    public void UnsetLanguageFallsBackToEnglishNotToTheKey()
    {
        var probe = CheapLoc.Loc.Localize("Tab.Settings", "Settings", ProteusAssembly);
        Assert.Equal("Settings", probe);
        Assert.DoesNotContain("#", probe);
    }

    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-dt-shader-upgrade-9")]
    public void KeysMatchEnglish(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);

        var missing  = en.Keys.Except(tr.Keys).Order().ToList();
        var orphaned = tr.Keys.Except(en.Keys).Order().ToList();

        // Missing keys merely fall back to English, but silently — which is how a half-finished translation
        // ships. Orphans are worse: they are translations of a key that was renamed or deleted, so they
        // will never be shown again and hide the fact that something now has no translation at all.
        Assert.True(missing.Count == 0, $"[{lang}] missing {missing.Count} key(s):\n  " + string.Join("\n  ", missing));
        Assert.True(orphaned.Count == 0, $"[{lang}] has {orphaned.Count} key(s) not in {Source}.json:\n  " + string.Join("\n  ", orphaned));
    }

    /// <summary>
    /// The strings shoes and gloves keeping their own hands and feet added are translated, not copied: a copied English
    /// value passes every other check here, so a key can ship untranslated without a test noticing.
    /// </summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-keep-hand-foot-skin-9")]
    public void KeepEnds_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        string[] keys = ["AutoRefit.EndsKept", "Chat.AutoRefit.KeepsFeet.Fmt", "Chat.AutoRefit.KeepsHands.Fmt",
                         "Chat.AutoRefit.SkinOnly.Fmt"];
        foreach (string key in keys)
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
    }

    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-shared-model-womens-sizes-1")]
    [Trait("Plan", "AC-shared-model-womens-sizes-4")]
    public void Shared_ends_strings_are_translated_not_copied(string lang) // [AC-shared-model-womens-sizes-1] [AC-shared-model-womens-sizes-4]
    {
        var en = Load(Source);
        var tr = Load(lang);
        string[] keys = ["SizeSet.ForWomen.Fmt", "SizeSet.ForWomen.Tip.Fmt", "SizeSet.ForWomen.NoGameData", "SizeSet.GroupTaken.Fmt",
                         "SizeSet.NoSkinChoose.Fmt", "SizeSet.MadeOnSize", "SizeSet.MadeOnSize.Names", "SizeSet.MadeOnSize.Tip",
                         "SizeSet.EndsLeftOut.Fmt", "SizeSet.MadeOn.Tip", "SizeSet.MadeOnNoSizeName.Fmt", "SizeSet.MadeOnGiven.Fmt",
                         "SizeSet.OriginalIsIt.Fmt", "SizeSet.OriginalIsIt.Stale.Fmt"];
        foreach (string key in keys)
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
        // Where a text names a control, it uses the control's own words.
        foreach (string key in new[] { "SizeSet.ForWomen.Tip.Fmt", "SizeSet.NoSkinChoose.Fmt", "SizeSet.MadeOnNoSizeName.Fmt",
                                     "SizeSet.OriginalIsIt.Stale.Fmt" })
            Assert.Contains(tr["SizeSet.MadeOn"].Message, tr[key].Message);
        Assert.Contains(tr["SizeSet.Ends"].Message, tr["SizeSet.EndsLeftOut.Fmt"].Message);
    }


    /// <summary>Gear bindings' format-only keys: the same in every language, so they may be copied.</summary>
    private static readonly string[] GearBindingFormatOnly = ["Bindings.Gear.Piece.Fmt"];

    /// <summary>
    /// [AC-gear-bindings-6] Every gear-binding string (the off tooltip included) is translated, not copied, and keeps
    /// English's placeholders; only a format-only key is exempt.
    /// </summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-gear-bindings-6")]
    public void GearBinding_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        var keys = en.Keys.Where(k => k.StartsWith("Bindings.Gear.", StringComparison.Ordinal))
            .Concat(["Bindings.Design.Header", "Mods.Colors.GearBindingDriven.Tip", "Colors.EditingGearBinding.Fmt"])
            .ToList();
        Assert.Contains("Bindings.Gear.Off.Tip", keys);
        Assert.True(keys.Count > 30, $"only {keys.Count} gear-binding keys");
        foreach (string key in keys)
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(en[key].Message, @"\{\d\}"))
                Assert.Contains(m.Value, tr[key].Message);
            if (GearBindingFormatOnly.Contains(key)) continue;
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
    }

    /// <summary>[AC-bind-to-all-9] Bind to All's strings are translated, and keep English's placeholders and line breaks.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-bind-to-all-9")]
    public void BindAll_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        var keys = en.Keys.Where(k => k.StartsWith("Mods.BindAll.", StringComparison.Ordinal)).ToList();
        Assert.Equal(8, keys.Count);
        foreach (string key in keys)
        {
            Assert.NotEqual(en[key].Message, tr[key].Message);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(en[key].Message, @"\{\d\}"))
                Assert.Contains(m.Value, tr[key].Message);
            Assert.Equal(en[key].Message.Count(c => c == '\n'), tr[key].Message.Count(c => c == '\n'));
        }
    }

    /// <summary>[AC-bind-to-all-9] Each README names the button as its own language shows it, in the Mods table and under
    /// Bindings, and says where the files from before are.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-bind-to-all-9")]
    public void Readme_names_bind_to_all(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "README.md"))) dir = dir.Parent;
        var text = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        var label = $"**{Load(lang)["Mods.BindAll.Btn"].Message}**";
        Assert.Equal(2, text.Split(label).Length - 1);
        Assert.Contains("design_bindings.json.before-bind-to-all.bak", text);
        Assert.Contains("gear_bindings.json.before-bind-to-all.bak", text);
    }

    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-studio-wear-option-4")]
    public void StudioWear_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[] { "Settings.General.StudioWear.Label", "Settings.General.StudioWear.Tip" })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
    }

    /// <summary>Each README names the setting by its label on screen: beside what a pick does, and in the Settings table.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-studio-wear-option-4")]
    public void Readme_names_the_studio_wear_setting(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "README.md"))) dir = dir.Parent;
        var text = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        string label = Load(lang)["Settings.General.StudioWear.Label"].Message;
        Assert.Equal(2, text.Split(label).Length - 1);
        Assert.Contains($"\n| {label} |", text);
        Assert.Contains($"**{label}**", text);
    }

    /// <summary>[AC-miqote-ears-9] The "with ears" line's texts are translated with their placeholders, and each README
    /// names the line.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-miqote-ears-9")]
    [Trait("Plan", "AC-hair-ears-toggle-8")]
    public void Ears_strings_are_translated_and_every_readme_names_the_line(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        string[] keys = ["HairPort.Studio.WithEars.Fmt", "HairPort.Studio.PortedWithEars", "HairPort.Studio.PortedWithoutEars",
                         "HairPort.Studio.NoEars", "HairPort.Refused.NoEars.Fmt", "HairPort.Refused.EarsUnreadable.Fmt",
                         "HairPort.Refused.EarsAppend.Fmt", "HairPort.Studio.EarsSwitch.Fmt", "HairPort.Studio.EarsSwitchOff",
                         "HairPort.Studio.EarsSwitchFailed.Fmt", "HairPort.EarsSwitch.LeftAlone.Fmt"];
        foreach (string key in keys)
        {
            if (lang != Source) Assert.NotEqual(en[key].Message, tr[key].Message);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(en[key].Message, @"\{\d(:D4)?\}"))
                Assert.Contains(m.Value, tr[key].Message);
        }
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "README.md"))) dir = dir.Parent;
        var text = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        Assert.Contains(tr[keys[0]].Message.Replace("{0}", "") + "**", text);
        Assert.Contains($"**{Proteus.Services.HairEarsSwitch.GroupName}**", text);
    }

    /// <summary>How each language says "switched off" in the gear-binding strings, and in its README's sentence.</summary>
    private static (string Strings, string Readme) SwitchedOff(string lang) => lang switch
    {
        "en" => ("switch", "taking it off switches them off"),
        "de" => ("ausgeschaltet", "beim Ausziehen ausgeschaltet"),
        "es" => ("apaga", "quitártela los apaga"),
        "fr" => ("désacti", "l'enlever les désactive"),
        "ja" => ("オフ", "外すとオフになります"),
        "ko" => ("꺼", "벗으면 꺼집니다"),
        "ru" => ("выключ", "а когда снимаете — выключаются"),
        "zh" => ("关闭", "脱下时会关闭它们"),
        _ => throw new ArgumentOutOfRangeException(nameof(lang), lang, "say how this language puts it"),
    };

    /// <summary>[AC-gear-auto-off-9] The three texts say taking the piece off switches its mods off, in every language.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-gear-auto-off-9")]
    public void GearBinding_removal_texts_say_switched_off(string lang)
    {
        var en = Load(Source);
        var t = Load(lang);
        foreach (var key in new[] { "Bindings.Gear.Enable.Tip", "Bindings.Gear.Pill.ColoursOnly.Tip", "Bindings.Gear.Popup.Mods" })
        {
            Assert.Contains(SwitchedOff(lang).Strings, t[key].Message);
            if (lang != Source) Assert.NotEqual(en[key].Message, t[key].Message);
        }
    }

    /// <summary>[EDGE-gear-bindings-50] The exemption holds only keys whose English is placeholders and punctuation.</summary>
    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-50")]
    public void GearBinding_exemptions_are_format_only()
    {
        var en = Load(Source);
        foreach (string key in GearBindingFormatOnly)
            Assert.DoesNotMatch(@"\p{L}", System.Text.RegularExpressions.Regex.Replace(en[key].Message, @"\{\d\}", ""));
    }

    /// <summary>[AC-yas-version-bust-8] The Studio's YAS version notes and the size set's updated YAS tooltip are
    /// translated, not copied; the notes quote the YAS box by its own label in that language.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-yas-version-bust-8")]
    public void Yas_version_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[]
                 {
                     "Parts.Retarget.Yas.Swapped.Fmt", "Parts.Retarget.Yas.WornDiffers.Fmt", "Parts.Retarget.Yas.Available.Fmt",
                     "Parts.Retarget.Yas.None.Fmt", "Parts.Retarget.Yas.PlainOnYas.Fmt", "Parts.Retarget.Yas.Ambiguous.Fmt",
                     "Parts.Retarget.Yas.Looking", "SizeSet.Yas.Tip",
                 })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
        foreach (string key in new[] { "Parts.Retarget.Yas.Swapped.Fmt", "Parts.Retarget.Yas.WornDiffers.Fmt" })
            Assert.Contains(tr["SizeSet.Yas"].Message, tr[key].Message);
    }

    /// <summary>[AC-yas-version-bust-8] Each README's YAS line says the Studio's Body size refit follows the box.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-yas-version-bust-8")]
    public void Readme_says_the_studio_uses_a_body_s_yas_version(string lang)
    {
        string label = "**" + Load(lang)["SizeSet.Yas"].Message + "**";
        string bullet = ReadmeText(lang).Split('\n').Single(l => l.StartsWith("- " + label, StringComparison.Ordinal));
        Assert.Contains("LavaBod+", bullet);
        Assert.Contains("Yiggle", bullet);
    }

    /// <summary>What the automatic refit says about a garment on an accessory slot, and the Body refit section's intro
    /// that now names them, are translated, not copied.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-jacket-refit-11")]
    public void Accessory_refit_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[]
                 {
                     "AutoRefit.Intro", "Chat.AutoRefit.Accessory.Jewellery.Fmt", "Chat.AutoRefit.Accessory.AuthorSizes.Fmt",
                     "Chat.AutoRefit.Accessory.Beneath.Fmt", "Chat.AutoRefit.Accessory.Shared.Fmt",
                 })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
    }

    /// <summary>The row picker's "Show all rows" tick and its tooltip are translated, not copied, and the tooltip keeps
    /// English's line break.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-row-hover-highlight-8")]
    public void ShowAllRows_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[] { "Colors.ShowAllRows.Check", "Colors.ShowAllRows.Tip" })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            Assert.Equal(en[key].Message.Count(c => c == '\n'), tr[key].Message.Count(c => c == '\n'));
        }
    }

    // What the Copy Logs texts must say, in each language's own words: the hour, the settings tab, the screenshot, your own
    // character and other players.
    private static readonly Dictionary<string, string[]> CopyLogsWords = new()
    {
        ["en"] = ["in the hour before", "zip", "bindings", "enabled mods", "screenshot", "your own character", "other players"],
        ["de"] = ["in der Stunde davor", "Zip", "Bindungen", "aktivierten Mods", "Screenshot", "deinen eigenen Charakter", "andere Spieler"],
        ["es"] = ["en la hora anterior", "zip", "vinculaciones", "mods activados", "captura de pantalla", "tu propio personaje", "otros jugadores"],
        ["fr"] = ["dans l'heure précédente", "zip", "liaisons", "mods activés", "capture d'écran", "votre propre personnage", "d'autres joueurs"],
        ["ja"] = ["前の1時間", "zip", "バインド", "有効なMod", "スクリーンショット", "自分のキャラクター", "他のプレイヤー"],
        ["ko"] = ["1시간", "zip", "바인딩", "활성화된 모드", "스크린샷", "내 캐릭터", "다른 플레이어"],
        ["ru"] = ["за час до него", "zip", "привязки", "включённые моды", "скриншот", "ваш персонаж", "другие игроки"],
        ["zh"] = ["1 小时", "zip", "绑定", "已启用的模组", "截图", "你自己的角色", "其他玩家"],
    };

    private static void SaysWhatCopyLogsSaves(string lang, string text)
    {
        foreach (var word in CopyLogsWords[lang]) Assert.Contains(word, text);
        Assert.Contains(Load(lang)["Tab.Settings"].Message, text, StringComparison.CurrentCultureIgnoreCase);
        Assert.DoesNotContain("10", text);
    }

    /// <summary>The Copy Logs tooltip says what the zip holds and to look at the picture before posting it, translated, not
    /// copied, keeping English's line breaks.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-copy-logs-settings-9")]
    public void CopyLogsTip_says_the_hour_and_the_settings(string lang)
    {
        // [AC-copy-logs-settings-9]
        const string key = "Settings.Diag.CopyLogs.Tip";
        var en = Load(Source);
        var tr = Load(lang);
        Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
        if (lang != Source) Assert.NotEqual(en[key].Message, tr[key].Message);
        Assert.Equal(2, tr[key].Message.Count(c => c == '\n'));
        SaysWhatCopyLogsSaves(lang, tr[key].Message);
    }

    /// <summary>Each README's Copy Logs bullet says the same; English's also names what is removed from the texts and that the
    /// picture is not scrubbed.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-copy-logs-settings-9")]
    public void Readme_Copy_Logs_bullet_says_the_hour_and_the_settings(string lang)
    {
        // [AC-copy-logs-settings-9]
        var label = new Dictionary<string, string>
        {
            ["en"] = "Copy Logs", ["de"] = "Protokolle kopieren", ["es"] = "Copiar registros", ["fr"] = "Copier les journaux",
            ["ja"] = "ログをコピー", ["ko"] = "로그 복사", ["ru"] = "Скопировать журналы", ["zh"] = "复制日志",
        }[lang];
        var bullets = ReadmeText(lang).Split('\n').Where(l => l.StartsWith($"- **{label}**", StringComparison.Ordinal)).ToList();
        Assert.Single(bullets);
        SaysWhatCopyLogsSaves(lang, bullets[0]);
        if (lang != Source) return;
        Assert.Contains("your character's name", bullets[0]);
        Assert.Contains("collection names", bullets[0]);
        Assert.Contains("not scrubbed", bullets[0]);
    }

    /// <summary>The fourth release notes are translated, not copied, and quote each language's own labels for the
    /// controls they name.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    public void WhatsNew_fourth_notes_are_translated_and_quote_the_UI_labels(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[]
                 {
                     "WhatsNew.ColorRows.Head", "WhatsNew.ColorRows.Body", "WhatsNew.HairOtherSex.Head",
                     "WhatsNew.HairOtherSex.Body", "WhatsNew.GearVariants.Head", "WhatsNew.GearVariants.Body",
                     "WhatsNew.ShaderUpgrade.Head", "WhatsNew.ShaderUpgrade.Body",
                 })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }

        Assert.Contains(tr["Colors.ShowAllRows.Check"].Message, tr["WhatsNew.ColorRows.Body"].Message);
        Assert.Contains(tr["HairPort.Studio.Header"].Message, tr["WhatsNew.HairOtherSex.Body"].Message);
        Assert.Contains(tr["HairPort.Studio.OtherSex"].Message, tr["WhatsNew.HairOtherSex.Body"].Message);
        Assert.Contains(tr["Settings.GearVariants.Auto.Label"].Message, tr["WhatsNew.GearVariants.Body"].Message);
        Assert.Contains(tr["Settings.GearVariants.UndoWorn"].Message, tr["WhatsNew.GearVariants.Body"].Message);
        Assert.Contains(tr["Tab.Settings"].Message, tr["WhatsNew.GearVariants.Body"].Message);
        Assert.Contains(tr["Settings.Section.GearVariants"].Message, tr["WhatsNew.GearVariants.Body"].Message);
        Assert.Contains(tr["Tab.Settings"].Message, tr["WhatsNew.ShaderUpgrade.Body"].Message);
        // The Colors window, by the name its title bar shows ("Colors — {mod}").
        string colors = tr["Colors.Window.Title.Fmt"].Message.Split(" — ")[0];
        Assert.Contains(colors, tr["WhatsNew.ColorRows.Body"].Message);
        Assert.Contains(tr["Settings.GearShaders.AutoUpgrade.Label"].Message, tr["WhatsNew.ShaderUpgrade.Body"].Message);
        Assert.Contains(tr["Settings.GearShaders.UndoWorn"].Message, tr["WhatsNew.ShaderUpgrade.Body"].Message);
    }

    private static readonly string[] FifthNotesKeys =
        ["WhatsNew.Matcaps.Head", "WhatsNew.Matcaps.Body", "WhatsNew.MoveAll.Head", "WhatsNew.MoveAll.Body"];

    /// <summary>
    /// The quote marks each language's release notes put around a control's label. Short labels ("All", "Tout",
    /// "全部", "Все") turn up inside other words, so the fifth notes are checked for the label in its quotes. French
    /// uses plain spaces inside « », as the fourth notes do.
    /// </summary>
    private static readonly Dictionary<string, (string Open, string Close)> NotesQuotes = new()
    {
        ["en"] = ("\"", "\""), ["ko"] = ("\"", "\""), ["de"] = ("„", "“"), ["es"] = ("«", "»"),
        ["ru"] = ("«", "»"), ["fr"] = ("« ", " »"), ["ja"] = ("「", "」"), ["zh"] = ("「", "」"),
    };

    private static void AssertFifthNotesQuoteTheirLabels(string lang)
    {
        var t = Load(lang);
        var (open, close) = NotesQuotes[lang];
        string Q(string key) => open + t[key].Message + close;

        string matcaps = t["WhatsNew.Matcaps.Body"].Message;
        foreach (string key in new[]
                 {
                     "Parts.Tool.Matcap", "Parts.Matcap.Apply", "Parts.Matcap.SourceProteus", "Settings.MatcapLibrary",
                     "Parts.Matcap.Undo",
                 })
            Assert.True(matcaps.Contains(Q(key), StringComparison.Ordinal), $"[{lang}] Matcaps notes don't quote {Q(key)}");
        Assert.Contains(t["Tab.Parts"].Message, matcaps);
        Assert.Contains(t["Tab.Settings"].Message, matcaps);
        Assert.Contains("23Minks", matcaps);
        Assert.Contains("sivka", matcaps);

        string all = t["WhatsNew.MoveAll.Body"].Message;
        foreach (string key in new[]
                 {
                     "Parts.Tool.Move", "Parts.Tool.Rotate", "Parts.Tool.Scale", "Parts.Move.SelectAll", "Parts.SkinMoves",
                 })
            Assert.True(all.Contains(Q(key), StringComparison.Ordinal), $"[{lang}] All-mode notes don't quote {Q(key)}");
        Assert.Contains(t["Tab.Parts"].Message, all);
    }

    /// <summary>The fifth release notes (matcaps, and Move/Rotate/Scale "All") are translated, not copied, keep their
    /// line breaks, and quote each language's own labels for the controls they name.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-whats-new-5-4")]
    [Trait("Plan", "AC-whats-new-5-5")]
    [Trait("Plan", "AC-whats-new-5-6")]
    [Trait("Plan", "EDGE-whats-new-5-4")]
    [Trait("Plan", "EDGE-whats-new-5-5")]
    [Trait("Plan", "EDGE-whats-new-5-7")]
    [Trait("Plan", "EDGE-whats-new-5-8")]
    public void WhatsNew_fifth_notes_are_translated_and_quote_the_UI_labels(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in FifthNotesKeys)
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            Assert.Equal(en[key].Message.Count(c => c == '\n'), tr[key].Message.Count(c => c == '\n'));
        }

        AssertFifthNotesQuoteTheirLabels(lang);
    }

    /// <summary>The English source of the fifth notes quotes the English labels too, and the All heading stays true to
    /// "ticked": unticked parts stay where they are.</summary>
    [Fact]
    [Trait("Plan", "AC-whats-new-5-4")]
    [Trait("Plan", "AC-whats-new-5-5")]
    [Trait("Plan", "EDGE-whats-new-5-4")]
    [Trait("Plan", "EDGE-whats-new-5-8")]
    public void WhatsNew_fifth_notes_quote_the_English_labels()
    {
        AssertFifthNotesQuoteTheirLabels(Source);
        Assert.Contains("ticked", Load(Source)["WhatsNew.MoveAll.Head"].Message);
        Assert.Contains("Untick", Load(Source)["WhatsNew.MoveAll.Body"].Message);
    }

    /// <summary>Hair across the sexes was announced in the fourth notes; no later generation repeats it.</summary>
    [Fact]
    [Trait("Plan", "AC-whats-new-5-7")]
    [Trait("Plan", "EDGE-whats-new-5-9")]
    public void WhatsNew_hair_across_the_sexes_keys_stay_generation_four()
    {
        var keys = Load(Source).Keys
            .Where(k => k.StartsWith("WhatsNew.", StringComparison.Ordinal) && k.Contains("HairOtherSex", StringComparison.Ordinal))
            .OrderBy(k => k, StringComparer.Ordinal);
        Assert.Equal(["WhatsNew.HairOtherSex.Body", "WhatsNew.HairOtherSex.Head"], keys);
    }

    private static string ReadmeText(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        return System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md"))).Replace("\r\n", "\n");
    }

    /// <summary>The README's Gear shaders and Gear variants sections, each from its heading to the next heading. Both
    /// headings occur once, right after Body refit and in that order, before the next <c>###</c> section.</summary>
    private static (string Shaders, string Variants) ReadmeGearSections(string lang)
    {
        var t = Load(lang);
        string[] lines = ReadmeText(lang).Split('\n');
        int Once(string heading)
        {
            int[] at = Enumerable.Range(0, lines.Length).Where(i => lines[i].TrimEnd() == heading).ToArray();
            Assert.True(at.Length == 1, $"[{lang}] README has {at.Length} \"{heading}\" lines; expected exactly one");
            return at[0];
        }

        int refit = Once("##### " + t["Settings.Section.AutoRefit"].Message);
        int shaders = Once("##### " + t["Settings.Section.GearShaders"].Message);
        int variants = Once("##### " + t["Settings.Section.GearVariants"].Message);
        int next = Enumerable.Range(variants + 1, lines.Length - variants - 1)
            .First(i => lines[i].StartsWith('#'));
        int nextSection = Enumerable.Range(refit + 1, lines.Length - refit - 1)
            .First(i => lines[i].StartsWith("### ", StringComparison.Ordinal));

        Assert.True(refit < shaders && shaders < variants && variants < nextSection,
            $"[{lang}] README must have Body refit, Gear shaders, Gear variants in that order, inside Settings");
        Assert.True(Enumerable.Range(refit + 1, shaders - refit - 1).All(i => !lines[i].StartsWith('#')),
            $"[{lang}] Gear shaders must come right after Body refit");
        return (string.Join('\n', lines[shaders..variants]), string.Join('\n', lines[variants..next]));
    }

    /// <summary>Every README describes Gear shaders and Gear variants under Settings, quoting that language's labels —
    /// each section its own Undo button, which differs in Chinese — and keeping the tokens a reader types or matches
    /// verbatim. Neither section says IMC: Gear variants copies material paths, never IMC entries.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-whats-new-5-8")]
    [Trait("Plan", "AC-whats-new-5-9")]
    [Trait("Plan", "EDGE-whats-new-5-10")]
    [Trait("Plan", "EDGE-whats-new-5-11")]
    [Trait("Plan", "EDGE-whats-new-5-12")]
    [Trait("Plan", "EDGE-whats-new-5-13")]
    [Trait("Plan", "EDGE-whats-new-5-16")]
    public void Readme_has_Gear_shaders_and_Gear_variants_sections(string lang)
    {
        var t = Load(lang);
        var (shaders, variants) = ReadmeGearSections(lang);

        foreach (string key in new[]
                 {
                     "Settings.GearShaders.AutoUpgrade.Label", "Settings.GearShaders.UpgradeNow", "Settings.GearShaders.UndoWorn",
                 })
            Assert.True(shaders.Contains("**" + t[key].Message + "**", StringComparison.Ordinal),
                $"[{lang}] README Gear shaders section doesn't name **{t[key].Message}**");
        foreach (string token in new[] { "`characterlegacy.shpk`", "`character.shpk`", "`Proteus/shaderupgrade-backup/`" })
            Assert.True(shaders.Contains(token, StringComparison.Ordinal), $"[{lang}] README Gear shaders section lost {token}");

        foreach (string key in new[]
                 {
                     "Settings.GearVariants.Auto.Label", "Settings.GearVariants.RepointNow", "Settings.GearVariants.UndoWorn",
                 })
            Assert.True(variants.Contains("**" + t[key].Message + "**", StringComparison.Ordinal),
                $"[{lang}] README Gear variants section doesn't name **{t[key].Message}**");
        foreach (string token in new[] { "TexTools", "Apply to All Variants" })
            Assert.True(variants.Contains(token, StringComparison.Ordinal), $"[{lang}] README Gear variants section lost {token}");

        Assert.DoesNotContain("IMC", shaders);
        Assert.DoesNotContain("IMC", variants);
    }

    /// <summary>English sentences from the README's Gear shaders and Gear variants sections. The translated sections must
    /// contain none of them, so English prose with only the labels translated can't pass.</summary>
    private static readonly (bool Shaders, string Phrase)[] ReadmeGearEnglishPhrases =
    [
        (true, "still uses the game's old shader"), (true, "backing each file up first"),
        (true, "keeps working with Proteus turned off"), (true, "travels with the mod"), (true, "off by default"),
        (false, "replace an item's model"), (false, "the other variant folders"), (false, "stay their own"),
        (false, "keeps working with Proteus turned off"), (false, "travels with the mod"), (false, "on by default"),
        (false, "changed since is kept"),
    ];

    /// <summary>The translated README sections for Gear shaders and Gear variants are written in that language, not
    /// English with the labels swapped. The phrases are checked against the English sections too, so rewording those
    /// can't leave the guard checking nothing.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "EDGE-whats-new-5-15")]
    [Trait("Plan", "AC-whats-new-5-8")]
    [Trait("Plan", "AC-whats-new-5-9")]
    public void Readme_gear_sections_are_translated_not_English(string lang)
    {
        var (shaders, variants) = ReadmeGearSections(lang);
        foreach (var (inShaders, phrase) in ReadmeGearEnglishPhrases)
        {
            string section = inShaders ? shaders : variants;
            string name = inShaders ? "Gear shaders" : "Gear variants";
            if (lang == Source)
                Assert.True(section.Contains(phrase, StringComparison.Ordinal),
                    $"[en] README {name} section no longer says \"{phrase}\"; update {nameof(ReadmeGearEnglishPhrases)}");
            else
                Assert.False(section.Contains(phrase, StringComparison.Ordinal),
                    $"[{lang}] README {name} section still has the English \"{phrase}\"; translate it");
        }
    }

    /// <summary>Every README's colour-row section names the "Show all rows" tick by its label in that language, and says
    /// that pointing at a row button (#01–#16) lights it.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-row-hover-highlight-8")]
    [Trait("Plan", "AC-row-hover-highlight-1")]
    public void Readme_rows_section_names_Show_all_rows_and_hover(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));

        Assert.Contains("**" + Load(lang)["Colors.ShowAllRows.Check"].Message + "**", readme);
        Assert.Contains(readme.Split('\n'), l => l.Contains("#01"));
    }

    /// <summary>Each README's Matcaps section names the Proteus matcaps source by its label in that language.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-matcap-pack-10")]
    public void Readme_names_the_Proteus_matcaps_source(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        Assert.Contains("**" + Load(lang)["Parts.Matcap.SourceProteus"].Message + "**", readme);
    }

    /// <summary>Each README has the Matcaps tool row and section: the Apply button as translated, the image folder, the
    /// material room, the library example with its link, and the horns.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-matcaps-9")]
    public void Readme_has_Matcaps_row_section_material_room_and_horns(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        var t = Load(lang);
        Assert.Contains("**" + t["Parts.Matcap.Apply"].Message + "**", readme);
        Assert.Contains("**" + t["Parts.Matcap.Undo"].Message + "**", readme);
        Assert.Contains("`Penumbra/Proteus/Matcaps`", readme);
        Assert.Contains("https://westlaketeamods.carrd.co/", readme);
        Assert.Contains("10", readme[readme.IndexOf("`Penumbra/Proteus/Matcaps`", StringComparison.Ordinal)..]);
        // The tools table has a Matcaps row linking to the section.
        Assert.Contains(readme.Split('\n'), l => l.StartsWith("| ", StringComparison.Ordinal) && l.Contains("](#"));
    }

    /// <summary>The README's gear-refits-itself bullet names accessories that cover the body, in each language — and the
    /// Settings intro says it too.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-jacket-refit-11")]
    public void Readme_and_intro_say_accessories_are_refitted(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));

        string bullet = readme.Split('\n').Single(l => l.Contains("**" + ReadmeRefitItself[lang] + "**"));
        Assert.Contains(Necklace[lang], bullet);
        Assert.Contains(Necklace[lang], Load(lang)["AutoRefit.Intro"].Message);
    }

    /// <summary>The gear-refits-itself bullet's bold label in each README.</summary>
    private static readonly Dictionary<string, string> ReadmeRefitItself = new()
    {
        ["en"] = "Have gear refit itself as you put it on.", ["de"] = "Lass Ausrüstung sich beim Anlegen selbst anpassen.",
        ["es"] = "Haz que el equipo se ajuste solo al ponértelo.",
        ["fr"] = "Laissez l'équipement s'ajuster tout seul quand vous le portez.",
        ["ja"] = "装備を身に着けると、自動で体に合わせ直されます。", ["ko"] = "장비를 입는 순간 저절로 내 몸에 맞춰지게 하세요.",
        ["ru"] = "Пусть снаряжение подгоняется само, когда вы его надеваете.", ["zh"] = "让装备在穿上时自动改配。",
    };

    /// <summary>"Necklace", as each language's README bullet and intro name the slot a jacket is put on.</summary>
    private static readonly Dictionary<string, string> Necklace = new()
    {
        ["en"] = "necklace", ["de"] = "Halskette", ["es"] = "collar", ["fr"] = "collier", ["ja"] = "首飾り",
        ["ko"] = "목걸이", ["ru"] = "ожерелье", ["zh"] = "项链",
    };

    /// <summary>The navel tick is translated, not copied, and its tooltip keeps English's line breaks.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-navel-bridge-1")]
    public void NavelBridge_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[] { "Colors.NavelBridge.Label", "Colors.NavelBridge.Tip" })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            Assert.Equal(en[key].Message.Count(c => c == '\n'), tr[key].Message.Count(c => c == '\n'));
        }
    }

    /// <summary>
    /// The gear shader upgrade's words are translated, not copied, keep English's line breaks, and keep the shader file
    /// names verbatim.
    /// </summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-dt-shader-upgrade-9")]
    public void ShaderUpgrade_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (var key in en.Keys.Where(k => k.StartsWith("Settings.GearShaders.", StringComparison.Ordinal)
                                            || k == "Settings.Section.GearShaders"))
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            Assert.Equal(en[key].Message.Count(c => c == '\n'), tr[key].Message.Count(c => c == '\n'));
        }
        Assert.Contains("characterlegacy.shpk", tr["Settings.GearShaders.AutoUpgrade.Tip"].Message);
        Assert.Contains("character.shpk", tr["Settings.GearShaders.AutoUpgrade.Tip"].Message);
        foreach (var key in new[] { "Chat.ShaderUpgrade.Fmt", "MeshVolume.Feature.ShaderUpgrade" })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
        Assert.Contains("/proteus", tr["Chat.ShaderUpgrade.Fmt"].Message);
    }

    /// <summary>
    /// "Gear variants" words are translated, not copied, keep English's line breaks, and keep TexTools' own button name
    /// and /proteus verbatim.
    /// </summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-imc-all-variants-8")]
    public void GearVariants_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (var key in en.Keys.Where(k => k.StartsWith("Settings.GearVariants.", StringComparison.Ordinal)
                                            || k is "Settings.Section.GearVariants" or "Chat.VariantRepoint.Fmt"))
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            Assert.Equal(en[key].Message.Count(c => c == '\n'), tr[key].Message.Count(c => c == '\n'));
        }
        Assert.Contains("Apply to All Variants", tr["Settings.GearVariants.Auto.Tip"].Message);
        Assert.Contains("TexTools", tr["Settings.GearVariants.Auto.Tip"].Message);
        Assert.Contains("/proteus", tr["Chat.VariantRepoint.Fmt"].Message);
        Assert.Contains(tr["Settings.Section.GearVariants"].Message, tr["Chat.VariantRepoint.Fmt"].Message);
    }

    /// <summary>
    /// The Matcaps tool's words are translated, not copied, and keep English's line breaks and placeholders. The tool's
    /// own name stays "Matcaps" where a language borrows the word, so it alone may match English.
    /// </summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-matcaps-9")]
    public void Matcap_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        var keys = en.Keys.Where(k => k.StartsWith("Parts.Matcap.", StringComparison.Ordinal)
                                   || k.StartsWith("Matcap.Refused.", StringComparison.Ordinal)
                                   || k is "Parts.Tool.Matcap.Tip" or "Parts.Vanilla.FaceHorns.Fmt" or "Parts.Vanilla.Ears.Fmt"
                                         or "Settings.MatcapLibrary" or "Settings.MatcapLibrary.Tip.Fmt").ToList();
        Assert.True(keys.Count >= 80, $"only {keys.Count} matcap keys");
        foreach (var key in keys)
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            Assert.Equal(en[key].Message.Count(c => c == '\n'), tr[key].Message.Count(c => c == '\n'));
            Assert.Equal(Placeholders(en[key].Message), Placeholders(tr[key].Message));
        }
    }

    /// <summary>Each language's old "Use the chosen matcap" label, and a phrase of its new README sentence about the preview.</summary>
    private static readonly Dictionary<string, (string OldLabel, string PreviewPhrase)> MatcapReadme = new()
    {
        ["en"] = ("Use the chosen matcap", "Click a matcap to see it on your character first"),
        ["de"] = ("Gewählte Matcap verwenden", "Klicke auf eine Matcap, um sie vorher an deinem Charakter zu sehen"),
        ["es"] = ("Usar el matcap elegido", "Haz clic en un matcap para verlo antes en tu personaje"),
        ["fr"] = ("Utiliser le matcap choisi", "Cliquez sur un matcap pour le voir d'abord sur votre personnage"),
        ["ja"] = ("選んだマットキャップを使う", "マットキャップをクリックすると、先にキャラクターで確認できます"),
        ["ko"] = ("선택한 매트캡 사용", "매트캡을 클릭하면 먼저 캐릭터에서 볼 수 있습니다"),
        ["ru"] = ("Использовать выбранный мэткап", "Щёлкните мэткап, чтобы сначала увидеть его на персонаже"),
        ["zh"] = ("使用所选 matcap", "点击某个 matcap 可先在角色身上预览"),
    };

    /// <summary>Every README says Apply changes an existing matcap and a click previews it, and never names the old button.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-matcap-preview-10")]
    public void Readme_matcaps_say_apply_changes_and_click_previews(string lang)
    {
        var text = ReadmeText(lang);
        var (old, preview) = MatcapReadme[lang];
        Assert.DoesNotContain(old, text);
        Assert.Contains(preview, text);
        var apply = Load(lang)["Parts.Matcap.Apply"].Message;
        Assert.True(text.Split($"**{apply}**").Length - 1 >= 2, $"[{lang}] README names **{apply}** for the change and the preview");
        // The sources in the pane's order: Proteus's own matcaps first.
        int proteus = text.IndexOf($"- **{Load(lang)["Parts.Matcap.SourceProteus"].Message}**", StringComparison.Ordinal);
        int images = text.IndexOf($"- **{Load(lang)["Parts.Matcap.SourceImages"].Message}**", StringComparison.Ordinal);
        Assert.True(proteus >= 0 && images > proteus, $"[{lang}] README lists Proteus matcaps before your images");
    }

    /// <summary>The "Use the chosen matcap" button is gone (Apply changes a matcap): its keys are in no locale.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-matcap-preview-1")]
    public void Removed_change_keys_are_gone(string lang)
    {
        var keys = Load(lang).Keys;
        Assert.DoesNotContain("Parts.Matcap.Change", keys);
        Assert.DoesNotContain("Parts.Matcap.AlreadyTip", keys);
        foreach (var k in new[] { "Parts.Matcap.Changes.Fmt", "Parts.Matcap.ChangesUnticked.Fmt", "Parts.Matcap.ChangesFiles.Fmt", "Parts.Matcap.ChangePartial.Fmt" })
            Assert.Contains(k, keys);
    }

    /// <summary>The keys the temporary-copy design used are gone from every locale and from the code.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-dt-shader-upgrade-9")]
    public void Obsolete_shader_upgrade_keys_are_gone(string lang)
    {
        var loc = Load(lang);
        foreach (var key in new[] { "Settings.GearShaders.Reason.Outranked", "Settings.GearShaders.Reason.Unresolved" })
            Assert.False(loc.ContainsKey(key), $"[{lang}] still has {key}");
        var strings = System.IO.File.ReadAllText(ShaderUpgradePlanTests.SourceFile("Proteus/Localization/Strings.cs"));
        Assert.DoesNotContain("Reason.Outranked", strings);
        Assert.DoesNotContain("Reason.Unresolved", strings);
    }

    /// <summary>The English tip says the mods' files are rewritten (backed up), that off does not undo, and names both buttons.</summary>
    [Fact]
    [Trait("Plan", "AC-dt-shader-upgrade-14")]
    public void ShaderUpgrade_tip_warns_about_rewrites_and_declines()
    {
        var en = Load(Source);
        var tip = en["Settings.GearShaders.AutoUpgrade.Tip"].Message;
        Assert.Contains("rewrites the worn mod", tip);
        Assert.Contains("backing each file up", tip);
        Assert.Contains("does not undo", tip);
        Assert.Contains(en["Settings.GearShaders.UndoWorn"].Message, tip);
        Assert.Contains(en["Settings.GearShaders.UpgradeNow"].Message, tip);
    }

    /// <summary>
    /// The toe cap tick's words are translated, not copied, keep English's line breaks, and keep the Penumbra names
    /// the user has to find ("Toe Cap", "Masks") verbatim.
    /// </summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-toecap-geometry-7")]
    public void ToeCap_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[] { "Colors.ToeCap.Label", "Colors.ToeCap.Tip", "Colors.ToeCap.Held.Tip",
                                       "Colors.ToeCap.Inherited.Note", "Colors.ToeCap.Failed.Fmt",
                                       "Colors.ToeCap.ModOff", "Colors.ToeCap.NoShell",
                                       "Colors.ToeCap.Flag.Tip", "Colors.ToeCap.Locked.Tip", "Colors.ToeCap.SaveFailed",
                                       "Colors.ToeCap.FlagOwn.Tip" })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            Assert.Equal(en[key].Message.Count(c => c == '\n'), tr[key].Message.Count(c => c == '\n'));
        }
        foreach (string key in new[] { "Colors.ToeCap.Tip", "Colors.ToeCap.Held.Tip", "Colors.ToeCap.Locked.Tip",
                                       "Colors.ToeCap.FlagOwn.Tip" })
        {
            Assert.Contains("Toe Cap", tr[key].Message);
            Assert.Contains("Masks", tr[key].Message);
        }
        Assert.Contains("Penumbra", tr["Colors.ToeCap.FlagOwn.Tip"].Message);
        foreach (string body in new[] { "Bibo+", "Neolithe", "Rue", "YAB" })
        {
            Assert.Contains(body, tr["Colors.ToeCap.Flag.Tip"].Message);
            Assert.Contains(body, tr["Colors.ToeCap.FlagOwn.Tip"].Message);
        }
        Assert.Contains("/xllog", tr["Colors.ToeCap.SaveFailed"].Message);
    }

    /// <summary>The single-choice tooltip (#61) never says the mod has no toe cap of its own: it has one.</summary>
    [Fact]
    [Trait("Plan", "AC-issue-sweep-a-10")]
    [Trait("Plan", "EDGE-issue-sweep-a-25")]
    public void ToeCap_single_choice_tip_names_the_mods_own_cap()
    {
        var en = Load(Source);
        Assert.DoesNotContain("no toe cap of its own", en["Colors.ToeCap.FlagOwn.Tip"].Message);
        Assert.Contains("only one choice", en["Colors.ToeCap.FlagOwn.Tip"].Message);
        Assert.Contains("no toe cap of its own", en["Colors.ToeCap.Flag.Tip"].Message);   // still true where it's said
    }

    /// <summary>Every README's "Cap the toes" bullet says a Toe Cap in a single-choice group is chosen in Penumbra (#61).</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-issue-sweep-a-10")]
    [Trait("Plan", "EDGE-issue-sweep-a-25")]
    public void Readme_toe_cap_bullet_names_the_single_choice_group(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        string bullet = readme.Split('\n').Single(l => l.Contains("**" + ReadmeCapTheToes[lang] + "**") && l.Contains("*Toe Cap*"));
        Assert.Contains(ReadmeSingleChoice[lang], bullet);
    }

    /// <summary>The "Cap the toes" bullet's bold label in each README.</summary>
    private static readonly Dictionary<string, string> ReadmeCapTheToes = new()
    {
        ["en"] = "Cap the toes", ["de"] = "Zehen abdecken", ["es"] = "Cubrir los dedos de los pies",
        ["fr"] = "Couvrir les orteils", ["ja"] = "つま先をまとめる", ["ko"] = "발가락 감싸기",
        ["ru"] = "Закрыть пальцы ног", ["zh"] = "包覆脚趾",
    };

    /// <summary>"A group with one choice", as each README's toe-cap bullet says it.</summary>
    private static readonly Dictionary<string, string> ReadmeSingleChoice = new()
    {
        ["en"] = "single-choice group", ["de"] = "nur einer Wahl", ["es"] = "una sola elección", ["fr"] = "choix unique",
        ["ja"] = "ひとつしか選べない", ["ko"] = "하나만 고를 수 있는", ["ru"] = "единственным выбором", ["zh"] = "只能单选",
    };

    /// <summary>
    /// The words for a target option that draws underwear where the source has skin — the refusal, and the two Body size
    /// notes — are translated, not copied.
    /// </summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-skinless-target-4")]
    [Trait("Plan", "EDGE-skinless-target-34")]
    public void NoSkinThere_is_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[] { "Parts.Retarget.Refuse.NoSkinThere.Fmt", "Parts.Retarget.Smallclothes.AfterSave",
                                       "Parts.Retarget.Smallclothes.Fallback", "Parts.Retarget.Save.NoMaterialSet.Fmt",
                                       "Parts.Retarget.Save.NoMaterialName.Fmt" })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
    }

    /// <summary>
    /// The Keep shape release's words: the warning, and the tooltip's last line — under a key of its own, so a
    /// translation of the tooltip as it was before cannot stand in for it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-keep-shape-release-5")]
    [Trait("Plan", "AC-keep-shape-release-6")]
    public void KeepShapeRelease_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[] { "Parts.Retarget.ShapeReleased.Fmt", "Parts.Retarget.KeepShape.SinkTip" })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
    }

    /// <summary>The README's Keep shape bullet says it too, in each language's own words — the same sentence as the
    /// tooltip's last line.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-keep-shape-release-6")]
    public void KeepShape_tip_and_readme_say_buried_pieces_bend(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));

        string sentence = Load(lang)["Parts.Retarget.KeepShape.SinkTip"].Message;
        string bullet = readme.Split('\n').Single(l => l.Contains("**" + ReadmeKeepShape[lang] + "**"));
        Assert.Contains(sentence, bullet);
    }

    /// <summary>The size set's strings that say each size is cut from the author's nearest one are translated, not
    /// copied.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-bulk-nearest-source-7")]
    public void SizeSet_source_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[]
                 {
                     "SizeSet.Intro", "SizeSet.Remake.Tip", "SizeSet.EndNoLeadSource.Fmt", "SizeSet.EndNoLeadSourceRemake.Fmt",
                 })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
    }

    /// <summary>
    /// No README still says the size set cuts from the author's first size, or that refitting from smaller to larger
    /// works best — the size nearest the one wanted does.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-bulk-nearest-source-7")]
    public void Readme_says_sizes_are_cut_from_the_nearest(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        foreach (string old in ReadmeFirstSize[lang]) Assert.DoesNotContain(old, readme);
        // The by-hand tip, the size set's rule, and the "ran it before" sentence are there.
        foreach (string now in ReadmeNearestSize[lang]) Assert.Contains(now, readme);
        // The "ran it before" sentence names the remake checkbox's own label.
        Assert.Contains(Load(lang)["SizeSet.Remake"].Message, readme);
    }

    /// <summary>What each README says now: the by-hand tip, the size set's rule, and the sentence for earlier runs.</summary>
    private static readonly Dictionary<string, string[]> ReadmeNearestSize = new()
    {
        ["en"] = ["nearest the one you want", "the author's size nearest it", "If you ran it with an earlier version of Proteus"],
        ["de"] = ["die der gewünschten am nächsten ist", "aus der ihr nächsten Größe des Autors",
                  "Hast du es mit einer früheren Proteus-Version ausgeführt"],
        ["es"] = ["más cercana a la que quieres", "desde la talla del autor más cercana a ella",
                  "Si lo usaste con una versión anterior de Proteus"],
        ["fr"] = ["la plus proche de celle voulue", "depuis la taille de l'auteur la plus proche (",
                  "Si vous l'avez lancé avec une version antérieure de Proteus"],
        ["ja"] = ["目的のサイズに最も近いものから", "作者のサイズのうち最も近いものから合わせ直され", "以前のバージョンのProteusで実行した場合は"],
        ["ko"] = ["원하는 사이즈에 가장 가까운 제작자의 사이즈에서", "제작자의 사이즈 중 가장 가까운 것에서 리핏되고", "이전 버전의 Proteus로 실행했다면"],
        ["ru"] = ["Перешивайте с ближайшего к нужному размера автора", "с ближайшего к нему авторского размера",
                  "Если вы запускали это в более ранней версии Proteus"],
        ["zh"] = ["请从最接近目标尺寸的作者尺寸改配", "从作者最接近它的尺寸改配", "如果你曾用较早版本的 Proteus 运行过"],
    };

    /// <summary>What each README said before: the size set's old rule, and the old by-hand tip.</summary>
    private static readonly Dictionary<string, string[]> ReadmeFirstSize = new()
    {
        ["en"] = ["author's first size into every size", "smaller size to a larger one"],
        ["de"] = ["aus der ersten Größe des Autors in jede Größe", "Von einer kleineren auf eine größere Größe"],
        ["es"] = ["desde la primera talla del autor a cada talla", "de una talla menor a una mayor"],
        ["fr"] = ["depuis la première taille de l'auteur vers chaque taille", "d'une petite taille vers une plus grande"],
        ["ja"] = ["作者の最初のサイズからそれらのボディ", "小さいサイズから大きいサイズへ"],
        ["ko"] = ["제작자의 첫 번째 사이즈에서 그 바디들의", "작은 크기에서 큰 크기로"],
        ["ru"] = ["с первого авторского размера на каждый", "с меньшего размера на больший"],
        ["zh"] = ["从作者的第一个尺寸改配到这些身体", "从较小的尺寸改配到较大的尺寸"],
    };

    /// <summary>The part drawer's tooltip line is the one new string, and every language has its own words for it.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-part-drawer-9")]
    public void PartDrawer_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        const string key = "Parts.Drawer.Toggle.Tip";
        Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
        Assert.NotEqual(en[key].Message, tr[key].Message);
    }

    /// <summary>The part list is no longer a dropdown, and no README still says it is.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-part-drawer-9")]
    public void Readme_says_part_list_not_dropdown(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));

        foreach (string phrase in ReadmePartDropdown[lang])
            Assert.DoesNotContain(phrase, readme);
    }

    /// <summary>How each README used to describe the part list as a dropdown: the Studio layout line, then the lock bullet.</summary>
    private static readonly Dictionary<string, string[]> ReadmePartDropdown = new()
    {
        ["en"] = ["parts in a dropdown", "part dropdown"],
        ["ja"] = ["パーツのドロップダウン"],
        ["de"] = ["Auswahlliste ganz oben in den Einstellungen", "Teile-Auswahlliste"],
        ["es"] = ["lista desplegable en la parte superior de los ajustes", "lista desplegable de piezas"],
        ["fr"] = ["liste déroulante en haut des réglages", "liste déroulante des pièces"],
        ["ko"] = ["설정 맨 위의 드롭다운", "부위 드롭다운"],
        ["ru"] = ["выпадающем списке вверху настроек", "выпадающем списке частей"],
        ["zh"] = ["设置顶部的下拉列表", "部件下拉列表"],
    };

    private static readonly string[] PiercingsKeys =
    [
        "AutoRefit.Piercings.Label", "AutoRefit.Piercings.Tip", "Parts.Retarget.Piercings",
        "Parts.Retarget.Piercings.Tip", "SizeSet.Piercings", "SizeSet.Piercings.Tip",
    ];

    /// <summary>The refit's three piercings options are in every language in its own words, line for line.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-refit-piercings-option-9")]
    public void RefitPiercings_strings_are_translated_not_copied(string lang)
    {
        // [AC-refit-piercings-option-9]
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in PiercingsKeys)
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            Assert.Equal(en[key].Message.Count(c => c == '\n'), tr[key].Message.Count(c => c == '\n'));
        }
    }

    /// <summary>Every README names the three piercings options as its own language's checkboxes do.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-refit-piercings-option-9")]
    public void Readme_mentions_the_piercings_options(string lang)
    {
        // [AC-refit-piercings-option-9]
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));

        var strings = Load(lang);
        foreach (string key in new[] { "AutoRefit.Piercings.Label", "Parts.Retarget.Piercings", "SizeSet.Piercings" })
            Assert.Contains("**" + strings[key].Message + "**", readme);
    }

    private static readonly string[] PubesKeys =
    [
        "AutoRefit.Pubes.Label", "AutoRefit.Pubes.Tip", "Parts.Retarget.Pubes",
        "Parts.Retarget.Pubes.Tip", "SizeSet.Pubes", "SizeSet.Pubes.Tip",
    ];

    /// <summary>The refit's three pubes options are in every language in its own words, line for line.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-refit-keep-pubes-8")]
    public void RefitPubes_strings_are_translated_not_copied(string lang)
    {
        // [AC-refit-keep-pubes-8]
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in PubesKeys)
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            Assert.Equal(en[key].Message.Count(c => c == '\n'), tr[key].Message.Count(c => c == '\n'));
        }
    }

    /// <summary>Every README names the three pubes options as its own language's checkboxes do.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-refit-keep-pubes-8")]
    public void Readme_mentions_the_pubes_options(string lang)
    {
        // [AC-refit-keep-pubes-8]
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));

        var strings = Load(lang);
        foreach (string key in new[] { "AutoRefit.Pubes.Label", "Parts.Retarget.Pubes", "SizeSet.Pubes" })
            Assert.Contains("**" + strings[key].Message + "**", readme);
    }

    /// <summary>The size set's "Keep hidden skin" box and tooltip are in every language in its own words, line for line.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-size-set-keep-skin-8")]
    public void SizeSetKeepHiddenSkin_strings_are_translated_not_copied(string lang)
    {
        // [AC-size-set-keep-skin-8]
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[] { "SizeSet.KeepHiddenSkin", "SizeSet.KeepHiddenSkin.Tip" })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            Assert.Equal(en[key].Message.Count(c => c == '\n'), tr[key].Message.Count(c => c == '\n'));
        }
    }

    /// <summary>The tooltip says what the box brings back, warns of skin through tight cloth, and that shoes and gloves
    /// are always cut.</summary>
    [Fact]
    [Trait("Plan", "AC-size-set-keep-skin-5")]
    [Trait("Plan", "AC-size-set-keep-skin-8")]
    public void SizeSetKeepHiddenSkin_tip_says_what_it_restores_and_warns()
    {
        // [AC-size-set-keep-skin-5] [AC-size-set-keep-skin-8]
        string tip = Load(Source)["SizeSet.KeepHiddenSkin.Tip"].Message;
        Assert.Contains("skin missing under or around the cloth", tip);
        Assert.Contains("may show through tight cloth", tip);
        Assert.Contains("Shoes and gloves are always cut", tip);
        Assert.Contains("Sizes already made change only when made again", tip);
    }

    /// <summary>Every README names the box as its own language's checkbox does; the English one warns of tight cloth.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-size-set-keep-skin-8")]
    public void Readme_mentions_keep_hidden_skin(string lang)
    {
        // [AC-size-set-keep-skin-8]
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        string label = "**" + Load(lang)["SizeSet.KeepHiddenSkin"].Message + "**";
        Assert.Contains(label, readme);
        if (lang == Source)
        {
            string line = readme.Split('\n').Single(l => l.Contains(label, StringComparison.Ordinal));
            Assert.Contains("tight cloth", line);
        }
    }

    /// <summary>The Scale tool's three strings were re-keyed when it gained axis handles; every language has its own words.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-axis-scale-6")]
    [Trait("Plan", "EDGE-axis-scale-15")]
    public void ScaleAxes_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[] { "Parts.Tool.ScaleAxes.Tip", "Parts.ScaleAxes.Help", "Parts.ScaleAxes.LiveHint" })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
    }

    /// <summary>Every README's Scale row describes the axis handles, and none still describes only the even drag.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-axis-scale-6")]
    public void Readme_scale_row_describes_axis_handles(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));

        var (old, now) = ReadmeScaleRow[lang];
        Assert.DoesNotContain(old, readme);
        Assert.Contains(now, readme);
    }

    /// <summary>Each README's Scale row: how it opened before the axis handles, and the handle phrase it carries now.</summary>
    private static readonly Dictionary<string, (string Old, string New)> ReadmeScaleRow = new()
    {
        ["en"] = ("Grows or shrinks a part about its centre: press", "drag a coloured handle to stretch it along that axis"),
        ["ja"] = ("パーツを中心のまわりに拡大・縮小します。押したまま", "色付きのハンドルをドラッグするとその軸方向に伸縮し"),
        ["de"] = ("Vergrößert oder verkleinert ein Teil um seine Mitte: Drücke", "Ziehe an einem farbigen Griff, um es entlang dieser Achse zu strecken"),
        ["es"] = ("Agranda o encoge una pieza alrededor de su centro: presiona", "arrastra un tirador de color para estirarla a lo largo de ese eje"),
        ["fr"] = ("Agrandit ou rétrécit une pièce autour de son centre : appuyez", "faites glisser une poignée colorée pour l'étirer le long de cet axe"),
        ["ko"] = ("부위를 중심을 기준으로 키우거나 줄입니다. 누른", "색깔 핸들을 끌면 그 축 방향으로 늘이거나 줄이고"),
        ["ru"] = ("Увеличивает или уменьшает деталь относительно её центра: нажмите", "тяните цветную ручку, чтобы растянуть её вдоль этой оси"),
        ["zh"] = ("让部件绕其中心放大或缩小：按住", "拖动彩色手柄沿该轴拉伸"),
    };

    /// <summary>The Keep shape bullet's bold label in each README.</summary>
    private static readonly Dictionary<string, string> ReadmeKeepShape = new()
    {
        ["en"] = "Keep shape", ["ja"] = "形を保つ", ["de"] = "Form behalten", ["fr"] = "Garder la forme",
        ["zh"] = "保持形状", ["ko"] = "형태 유지", ["es"] = "Mantener forma", ["ru"] = "Сохранить форму",
    };

    [Theory]
    [MemberData(nameof(Translations))]
    public void PlaceholderIndicesMatchEnglish(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        var problems = new List<string>();

        foreach (var (key, source) in en)
        {
            if (!tr.TryGetValue(key, out var t)) continue;   // KeysMatchEnglish reports this

            var expected = Placeholders(source.Message);
            var actual   = Placeholders(t.Message);

            // A SET, not a sequence. Reordering {0} past {1} is exactly what a translator must be free to
            // do — German pushes the verb to the end and Japanese is subject-object-verb — so only the
            // presence of each index matters. Dropping one leaves a hole in the sentence; inventing one
            // throws FormatException inside the ImGui draw loop, on a user's machine, at the moment the
            // string is first shown.
            if (!expected.SetEquals(actual))
                problems.Add($"  {key}: en has {{{string.Join(",", expected.Order())}}}, {lang} has {{{string.Join(",", actual.Order())}}}");
        }

        Assert.True(problems.Count == 0, $"[{lang}] placeholder mismatch:\n" + string.Join("\n", problems));
    }

    /// <summary>
    /// The FORMAT SPECIFIER on each placeholder has to survive translation, even though the order does not.
    /// <para/>
    /// <see cref="PlaceholderIndicesMatchEnglish"/> cannot see this: it reduces every placeholder to its
    /// index, so <c>{1}</c> and <c>{1:P0}</c> compare equal and a dropped specifier passes. It is not a
    /// cosmetic difference — <c>:P0</c> turns 0.95 into "95 %", and without it the sentence reads "glows
    /// across 0.95 of the body". Caught in the wild exactly that way, in seven languages at once.
    /// <para/>
    /// A specifier is the machine-readable half of a placeholder and is never a translator's to change,
    /// unlike the order, which is theirs entirely.
    /// </summary>
    [Theory]
    [MemberData(nameof(Translations))]
    public void PlaceholderFormatSpecifiersMatchEnglish(string lang)
    {
        static Dictionary<int, string> Specifiers(string s)
        {
            var map = new Dictionary<int, string>();
            foreach (Match m in PlaceholderRx.Matches(s))
                map[int.Parse(m.Groups[1].Value)] = m.Value;
            return map;
        }

        var en = Load(Source);
        var tr = Load(lang);
        var problems = new List<string>();

        foreach (var (key, source) in en)
        {
            if (!tr.TryGetValue(key, out var t)) continue;   // KeysMatchEnglish reports this

            // Index → the whole placeholder token, so ":P0" and ",-8" are both compared and neither is
            // silently dropped. Keyed by index rather than positional, because reordering is allowed.
            var expected = Specifiers(source.Message);
            var actual   = Specifiers(t.Message);

            foreach (var (index, token) in expected)
                if (actual.TryGetValue(index, out var got) && got != token)
                    problems.Add($"  {key}: en has \"{token}\", {lang} has \"{got}\"");
        }

        Assert.True(problems.Count == 0,
            $"[{lang}] placeholder format mismatch:\n" + string.Join("\n", problems));
    }

    /// <summary>
    /// Actually runs <c>string.Format</c> over every <c>.Fmt</c> value, which is the only check that
    /// catches a MALFORMED brace.
    /// <para/>
    /// <see cref="PlaceholderIndicesMatchEnglish"/> compares the placeholders it can parse, so a stray
    /// <c>{</c>, an unclosed <c>{0</c> or a named <c>{name}</c> yields nothing to compare, matches English
    /// vacuously, and sails through — then throws <c>FormatException</c> the first time the string is
    /// drawn, inside the ImGui draw loop, on a translator's users' machines rather than on theirs.
    /// Formatting it here for real is the whole guarantee the translator workflow rests on.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    public void EveryFormatStringSurvivesStringFormat(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        var problems = new List<string>();

        foreach (var (key, entry) in tr)
        {
            if (!key.EndsWith(".Fmt", StringComparison.Ordinal)) continue;
            if (!en.TryGetValue(key, out var source)) continue;   // KeysMatchEnglish reports this

            // The English template decides how many arguments the call site passes.
            var indices = Placeholders(source.Message);
            var args = Enumerable.Range(0, indices.Count == 0 ? 1 : indices.Max() + 1)
                                 .Select(i => (object)$"<{i}>")
                                 .ToArray();

            var ex = Record.Exception(() => string.Format(entry.Message, args));
            if (ex != null)
                problems.Add($"  {key}: {ex.GetType().Name} — {ex.Message}\n    value: {entry.Message}");
        }

        Assert.True(problems.Count == 0,
            $"[{lang}] value(s) that string.Format cannot render — most likely an unbalanced or " +
            $"non-numeric brace:\n" + string.Join("\n", problems));
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void NoEmptyMessages(string lang)
    {
        var blank = Load(lang).Where(kv => string.IsNullOrWhiteSpace(kv.Value.Message)).Select(kv => kv.Key).Order().ToList();
        Assert.True(blank.Count == 0, $"[{lang}] blank message for:\n  " + string.Join("\n  ", blank));
    }

    /// <summary>
    /// The one that keeps <c>en.json</c> honest, and the reason there is no export command in the plugin:
    /// CheapLoc's own <c>ExportLocalizable</c> reads <c>Assembly.Location</c> and hands it to Mono.Cecil,
    /// and Dalamud loads plugins from a stream, so at runtime that path is empty and the call throws. Here
    /// the assembly is a real file, so the same IL walk works — and it runs in CI on every push instead of
    /// whenever someone remembers to invoke a tool.
    /// <para/>
    /// It also enforces the literal-argument rule that makes translation possible at all.
    /// </summary>
    [Fact]
    public void CodeKeysMatchEnglishJson()
    {
        using var asm = AssemblyDefinition.ReadAssembly(ProteusAssembly.Location);

        var found = new Dictionary<string, string>();
        var nonLiteral = new List<string>();

        foreach (var type in asm.MainModule.GetTypes())
        foreach (var method in type.Methods.Where(m => m.HasBody))
        foreach (var ins in method.Body.Instructions)
        {
            if (ins.OpCode != OpCodes.Call || ins.Operand is not MethodReference mr) continue;
            if (mr.DeclaringType.FullName != "Proteus.ProteusLoc" || mr.Name != "Localize") continue;

            var fallback = ins.Previous;
            var key      = fallback?.Previous;

            if (key?.OpCode != OpCodes.Ldstr || fallback?.OpCode != OpCodes.Ldstr)
            {
                nonLiteral.Add($"  {type.FullName}.{method.Name}");
                continue;
            }

            found[(string)key.Operand] = (string)fallback.Operand;
        }

        // CheapLoc reads the two instructions immediately before the call, so anything that is not a pair
        // of ldstr is invisible to the exporter and can never be translated — an interpolated $"..." most
        // of all. "a" + "b" is folded by the compiler into one ldstr and is fine.
        Assert.True(nonLiteral.Count == 0,
            "ProteusLoc.Localize called with a non-literal key or fallback. Use string.Format on a literal " +
            "template instead of an interpolated string:\n" + string.Join("\n", nonLiteral.Distinct()));

        var en = Load(Source);

        var undocumented = found.Keys.Except(en.Keys).Order().ToList();
        var stale        = en.Keys.Except(found.Keys).Order().ToList();

        // Printed as ready-to-paste JSON: this test is also how en.json gets written, so a failure should
        // hand over the fix rather than merely describe it.
        if (undocumented.Count > 0)
        {
            var block = string.Join(",\n", undocumented.Select(k =>
                $"  {JsonSerializer.Serialize(k)}: {{\n" +
                $"    \"message\": {JsonSerializer.Serialize(found[k])},\n" +
                $"    \"description\": \"\"\n  }}"));
            Assert.Fail($"{undocumented.Count} key(s) exist in code but not in Localization/en.json.\n" +
                        $"Paste into en.json:\n{block}");
        }

        Assert.True(stale.Count == 0,
            $"{stale.Count} key(s) in en.json are no longer used by any ProteusLoc.Localize call. Remove them " +
            $"from all 8 locale files:\n  " + string.Join("\n  ", stale));

        foreach (var (key, fallbackText) in found)
            Assert.True(en[key].Message == fallbackText,
                $"en.json disagrees with the fallback compiled into the code for \"{key}\".\n" +
                $"  code: {fallbackText}\n  json: {en[key].Message}");
    }

    /// <summary>
    /// CheapLoc's two-argument <c>Loc.Localize</c> finds the plugin's table by <c>Assembly.GetCallingAssembly()</c>:
    /// once the JIT inlined a lambda that called it into <c>System.Linq</c>, the calling assembly was Linq's and players
    /// read <c>"#HairPort.Refused.NotInMod"</c> while every test passed. Every lookup goes through
    /// <see cref="Proteus.ProteusLoc"/>, which passes the plugin's assembly; nothing else may call CheapLoc's.
    /// </summary>
    [Fact]
    public void OnlyProteusLocCallsCheapLoc()
    {
        using var asm = AssemblyDefinition.ReadAssembly(ProteusAssembly.Location);
        var direct = new List<string>();
        int wrapped = 0;
        foreach (var type in asm.MainModule.GetTypes())
        foreach (var method in type.Methods.Where(m => m.HasBody))
        foreach (var ins in method.Body.Instructions)
        {
            if (ins.OpCode != OpCodes.Call || ins.Operand is not MethodReference mr || mr.Name != "Localize") continue;
            if (mr.DeclaringType.FullName == "Proteus.ProteusLoc") wrapped++;
            else if (mr.DeclaringType.FullName == "CheapLoc.Loc" && type.FullName != "Proteus.ProteusLoc")
                direct.Add($"  {type.FullName}.{method.Name}");
        }
        Assert.True(direct.Count == 0,
            "CheapLoc.Loc.Localize called directly; call ProteusLoc.Localize instead:\n" + string.Join("\n", direct.Distinct()));
        Assert.True(wrapped > 1000, $"only {wrapped} calls to ProteusLoc.Localize were found: the scan no longer sees them");
    }

    /// <summary>
    /// The <c>.Fmt</c> suffix is load-bearing, not decorative: it is how a translator knows a string
    /// carries arguments that must survive into their language.
    /// </summary>
    [Fact]
    public void FormatKeysAreNamedFmt()
    {
        var problems = new List<string>();
        foreach (var (key, entry) in Load(Source))
        {
            var hasArgs = Placeholders(entry.Message).Count > 0;
            var saysFmt = key.EndsWith(".Fmt", StringComparison.Ordinal);

            if (hasArgs && !saysFmt) problems.Add($"  {key} takes arguments but is not named *.Fmt");
            if (!hasArgs && saysFmt) problems.Add($"  {key} is named *.Fmt but takes no arguments");
        }

        Assert.True(problems.Count == 0, "Key naming:\n" + string.Join("\n", problems));
    }

    /// <summary>What hair porting says, translated rather than copied — and every key the code asks for is there.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-hair-race-port-9")]
    public void HairPort_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        var keys = en.Keys.Where(k => k.StartsWith("HairPort.", StringComparison.Ordinal)).Append("Chat.HairPort")
                     .Append("Chat.HairPortScan.Fmt").Append("Settings.Section.HairPort").ToList();
        Assert.True(keys.Count > 40, $"only {keys.Count} hair port keys in {Source}.json");
        foreach (string key in keys)
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
    }

    /// <summary>What a body per part in Settings > Body refit added is translated, not copied; the strings it replaced
    /// are gone.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-auto-refit-part-bodies-10")]
    public void PartBodies_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[]
                 {
                     "AutoRefit.Part", "AutoRefit.Size", "AutoRefit.PartsHint", "AutoRefit.Matched.Fmt",
                     "AutoRefit.MatchedWorn.Fmt", "AutoRefit.Match", "AutoRefit.SizesPending", "AutoRefit.Prefilled.Fmt",
                     "Chat.AutoRefit.MixedKept.Fmt", "Chat.AutoRefit.PartBodyMissing.Fmt",
                 })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
        foreach (string gone in new[] { "AutoRefit.ChestSize", "AutoRefit.LegsSize", "AutoRefit.HandsFeet.Fmt" })
            Assert.False(tr.ContainsKey(gone), $"[{lang}] still has {gone}");
    }

    /// <summary>
    /// What "Refit for" says is translated, not copied — every one of its keys, the refusals the bake for a picked race
    /// gives among them — and the README names it in that language's own words.
    /// </summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-refit-other-race-1")]
    [Trait("Plan", "AC-refit-other-race-9")]
    [Trait("Plan", "AC-refit-race-down-9")]
    [Trait("Plan", "AC-vanilla-cross-sex-legs-7")]
    public void RefitOtherRace_strings_are_translated_not_copied(string lang) // [AC-vanilla-cross-sex-legs-7]
    {
        var en = Load(Source);
        var tr = Load(lang);
        var keys = en.Keys.Where(k => k.StartsWith("Parts.Retarget.Race.", StringComparison.Ordinal)).ToList();
        // 23, cross-sex-refit's five (OtherSex, CrossSexNote, CrossSexWears, CrossSexQuality, CrossSexHint),
        // cross-sex-tops-yas's four (CrossSexFolded, BonesMoved, NeedsSkeleton, RenameFailed) and
        // vanilla-cross-sex-legs's two (ReplacesGame, CharacterKeepsGame); own-model-overwrite re-keyed OwnModel as
        // OwnModelReplaced, one for one; hands-feet-port's two (CrossSexNude, WomensModel)
        Assert.Equal(36, keys.Count);
        foreach (string key in keys)
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
    }

    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-refit-other-race-1")]
    public void Readme_names_refit_for(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        string label = Load(lang)["Parts.Retarget.Race.Label"].Message;
        string bullet = readme.Split('\n').Single(l => l.StartsWith("- **" + label + "**", StringComparison.Ordinal));
        Assert.Contains("M Highlander", bullet);
    }

    /// <summary>
    /// The line under a pick the mod has its own model of, and the two that say what outranks a save into the author's
    /// group, are translated, not copied, with their placeholders; the old "refit that one instead" line is gone.
    /// </summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-own-model-overwrite-6")]
    public void OwnModelReplaced_and_Clash_strings_are_translated_not_copied(string lang) // [AC-own-model-overwrite-6]
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (var (key, holes) in new[]
                 {
                     ("Parts.Retarget.Race.OwnModelReplaced.Fmt", new[] { "{0}" }),
                     ("Parts.Retarget.Clash.Outranked.Fmt", new[] { "{0}", "{1}" }),
                     ("Parts.Retarget.Clash.OptionOutranked.Fmt", new[] { "{0}", "{1}" }),
                 })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            foreach (string hole in holes) Assert.Contains(hole, tr[key].Message);
        }
        Assert.False(tr.ContainsKey("Parts.Retarget.Race.OwnModel.Fmt"), $"[{lang}] still has Parts.Retarget.Race.OwnModel.Fmt");
        Assert.False(en.ContainsKey("Parts.Retarget.Race.OwnModel.Fmt"));
    }

    /// <summary>
    /// Every README's Refit for bullet no longer says Proteus points at the mod's own model instead: it says the saved
    /// refit takes that model's place, and that the automatic refit keeps the author's model.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-own-model-overwrite-7")]
    public void Readme_says_a_refit_can_take_the_place_of_the_mod_s_own_model(string lang) // [AC-own-model-overwrite-7]
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        string label = Load(lang)["Parts.Retarget.Race.Label"].Message;
        string bullet = readme.Split('\n').Single(l => l.StartsWith("- **" + label + "**", StringComparison.Ordinal)
                                                      && l.Contains("M Highlander", StringComparison.Ordinal));
        var (old, now) = ReadmeOwnModel[lang];
        Assert.DoesNotContain(old, bullet);
        foreach (string sentence in now) Assert.Contains(sentence, bullet);
    }

    /// <summary>What each README's Refit for bullet said of the mod's own model, and the two sentences it says now.</summary>
    private static readonly Dictionary<string, (string Old, string[] Now)> ReadmeOwnModel = new()
    {
        ["en"] = ("Proteus points you to it instead.",
                  ["the saved refit takes that model's place while it is on.", "The automatic refit on equip still keeps the author's model"]),
        ["de"] = ("verweist Proteus stattdessen darauf.",
                  ["tritt die gespeicherte Anpassung an seine Stelle", "Die automatische Anpassung beim Anlegen behält das Modell des Autors"]),
        ["es"] = ("Proteus te lleva a él.",
                  ["el ajuste guardado ocupa su lugar", "El reajuste automático al equipar sigue conservando el modelo del autor"]),
        ["fr"] = ("Proteus vous y renvoie.",
                  ["l'ajustement enregistré prend sa place", "Le réajustement automatique à l'équipement garde toujours le modèle de l'auteur"]),
        ["ja"] = ("そちらを案内します。",
                  ["保存した合わせ直しがオンの間そのモデルの代わりになります", "装備時の自動リフィットは、その種族の作者のモデルをそのまま使います"]),
        ["ko"] = ("그 모델로 안내합니다.",
                  ["저장한 리핏이 켜져 있는 동안 그 모델을 대신합니다", "장착 시 자동 리핏은 그 종족의 작가 모델을 그대로 둡니다"]),
        ["ru"] = ("Proteus укажет на неё.",
                  ["сохранённая подгонка заменит её", "Автоматическая подгонка при надевании по-прежнему оставляет модель автора"]),
        ["zh"] = ("Proteus 会改为引导你去改配那个模型。",
                  ["保存的改配结果在开启时会取代那个模型", "穿戴时的自动改配仍会保留作者为该种族做的模型"]),
    };

    /// <summary>
    /// The README's Refit for bullet says it goes the other way too — a Highlander-only model made a Midlander's — in
    /// the race names the plugin itself shows; and the note saying a lower race's model is made is translated.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-refit-race-down-9")]
    public void Readme_says_refit_for_goes_down_too(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        var loc = Load(lang);
        string bullet = readme.Split('\n').Single(l => l.StartsWith("- **" + loc["Parts.Retarget.Race.Label"].Message + "**",
                                                                    StringComparison.Ordinal));
        string mid = loc["Common.Race.Midlander"].Message, high = loc["Common.Race.Highlander"].Message;
        Assert.Contains(mid, bullet);
        Assert.Contains(high, bullet);
        Assert.True(bullet.IndexOf(high, StringComparison.Ordinal) < bullet.LastIndexOf(mid, StringComparison.Ordinal),
                    $"[{lang}] the bullet does not name {high} before {mid}");

        if (lang != Source)
            Assert.NotEqual(Load(Source)["Parts.Retarget.Lowered.Fmt"].Message, loc["Parts.Retarget.Lowered.Fmt"].Message);
    }

    /// <summary>The README's Body refit section says a body and a size are picked per part, in the words Settings uses.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-auto-refit-part-bodies-10")]
    public void Readme_names_body_and_size_per_part(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        var strings = Load(lang);
        string step = readme.Split('\n').Single(l => l.StartsWith("3. ", StringComparison.Ordinal)
                                                     && l.Contains("**" + strings["AutoRefit.Size"].Message + "**",
                                                                   StringComparison.Ordinal));
        Assert.Contains("**" + strings["AutoRefit.Body"].Message + "**", step);
        Assert.Contains("Rue", step);
    }

    /// <summary>"None" for a part in Settings > Body refit: each language's own words.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-refit-part-none-10")]
    public void RefitPartNone_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[] { "AutoRefit.None", "AutoRefit.NoneEnds", "AutoRefit.PartsHint", "Chat.AutoRefit.HeldByNone.Fmt" })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
    }

    /// <summary>The texts that send the player to None name it as the list does.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-refit-part-none-10")]
    public void Readme_step_names_none(string lang)
    {
        var strings = Load(lang);
        string none = strings["AutoRefit.None"].Message;
        string readme = SourceText.Read(lang == Source ? "README.md" : $"docs/README.{lang}.md");
        string step = readme.Split('\n').Single(l => l.StartsWith("3. ", StringComparison.Ordinal)
                                                     && l.Contains("**" + strings["AutoRefit.Size"].Message + "**", StringComparison.Ordinal));
        Assert.Contains("**" + none + "**", step);
        foreach (string key in new[] { "AutoRefit.NoneEnds", "AutoRefit.PartsHint", "Chat.AutoRefit.HeldByNone.Fmt" })
            Assert.Contains(none, strings[key].Message);
    }

    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-refit-part-none-10")]
    [Trait("Plan", "EDGE-refit-part-none-28")]
    public void HeldByNone_quotes_the_refit_now_label(string lang)
    {
        var strings = Load(lang);
        Assert.Contains(strings["AutoRefit.RunNow"].Message, strings["Chat.AutoRefit.HeldByNone.Fmt"].Message);
    }

    private static readonly string[] PerPartBodyKeys =
    [
        "Parts.Retarget.PartBody.Same.Fmt", "Parts.Retarget.PartBody.Tip", "Parts.Retarget.PartBody.NotYet.Fmt",
        "Parts.Retarget.PartBody.NeedsSkin.Fmt",
        "Parts.Retarget.PartBody.RueApart.Fmt", "Parts.Retarget.PartBody.SetAside.Fmt", "AutoRefit.RueSplit.Fmt",
        "AutoRefit.RueSplit.Shoes", "AutoRefit.RueSplit.Gloves",
    ];

    /// <summary>A part's own body in the Studio and the Rue split in Settings: each language's own words.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-per-part-target-body-7")]
    [Trait("Plan", "AC-keep-own-body-1")]
    [Trait("Plan", "EDGE-keep-own-body-12")]
    public void PerPartBody_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in PerPartBodyKeys)
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
        // The kept-on-own notes keep every placeholder; the old "can't be done yet" note is gone everywhere.
        foreach (var (key, count) in new[] { ("Parts.Retarget.PartBody.NotYet.Fmt", 3), ("Parts.Retarget.PartBody.NeedsSkin.Fmt", 4) })
            for (int i = 0; i < count; i++)
                Assert.True(tr[key].Message.Contains("{" + i + "}", StringComparison.Ordinal), $"[{lang}] {key} lost {{{i}}}");
        Assert.False(tr.ContainsKey("Parts.Retarget.PartBody.KeptOnOwn.Fmt"), $"[{lang}] still has KeptOnOwn.Fmt");
        Assert.False(en.ContainsKey("Parts.Retarget.PartBody.KeptOnOwn.Fmt"), "[en] still has KeptOnOwn.Fmt");
    }

    /// <summary>The Rue split names the button that puts one body on every part, by that language's own label for it.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-per-part-target-body-6")]
    public void RueSplit_names_the_forget_button(string lang)
    {
        var strings = Load(lang);
        string text = string.Format(strings["AutoRefit.RueSplit.Fmt"].Message, "a", "b", strings["AutoRefit.Clear"].Message);
        Assert.Contains(strings["AutoRefit.Clear"].Message, text);
        Assert.Contains("Rue", text);
        Assert.Equal(Proteus.Localization.Strings.AutoRefit.ClearLabel + "###autoRefitClear", Proteus.Localization.Strings.AutoRefit.Clear);
    }

    /// <summary>Every README's multi-part bullet says a part can go onto a body of its own, and Settings' step names
    /// the button that puts one body on every part — in the words the panels use.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-per-part-target-body-7")]
    public void Readme_says_a_part_can_go_onto_its_own_body(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        var strings = Load(lang);
        var lines = readme.Split('\n');
        string bullet = lines.Single(l => l.Contains("**" + strings["Parts.Retarget.LeaveOut"].Message + "**", StringComparison.Ordinal));
        Assert.Contains("**" + strings["Parts.Retarget.ToBody"].Message + "**", bullet);
        string step = lines.Single(l => l.StartsWith("3. ", StringComparison.Ordinal)
                                        && l.Contains("**" + strings["AutoRefit.Size"].Message + "**", StringComparison.Ordinal));
        Assert.Contains("**" + strings["AutoRefit.Clear"].Message + "**", step);
    }

    private static readonly string[] MoveMirrorKeys =
    [
        "Parts.Mirror.Tip", "Parts.Move.Mirror.Paired.Fmt", "Parts.Move.Mirror.Held.Fmt",
        "Parts.Move.Mirror.None", "Parts.Move.Mirror.Centred",
    ];

    /// <summary>The mirror's tooltip was re-keyed when it came to Move, Rotate and Scale: the old key is gone from every
    /// language, and the new strings are each language's own words.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-mirror-move-tools-9")]
    [Trait("Plan", "AC-mirror-move-tools-2")]
    public void MoveMirror_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in MoveMirrorKeys)
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
        Assert.False(tr.ContainsKey("Parts.Brush.Mirror.Tip"), $"[{lang}] still has the old mirror tooltip");
        Assert.False(en.ContainsKey("Parts.Brush.Mirror.Tip"), "en still has the old mirror tooltip");
    }

    /// <summary>The mirror's tooltip names the three move tools as that language's tool buttons call them.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-mirror-move-tools-2")]
    public void Mirror_tip_names_the_move_tools(string lang)
    {
        var strings = Load(lang);
        string tip = strings["Parts.Mirror.Tip"].Message;
        foreach (string tool in new[] { "Parts.Tool.Move", "Parts.Tool.Rotate", "Parts.Tool.Scale" })
            Assert.Contains(strings[tool].Message, tip);
    }

    /// <summary>Every README's Move, Rotate and Scale section has a Mirror bullet that says one undo takes back both
    /// sides, in the words the buttons use.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-mirror-move-tools-9")]
    public void Readme_says_move_tools_mirror(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        var strings = Load(lang);
        string label = "- **" + strings["Parts.Brush.Mirror"].Message + "**";
        string undo = "**" + strings["Parts.Move.Undo"].Message + "**";
        var bullets = readme.Split('\n').Where(l => l.StartsWith(label, StringComparison.Ordinal)).ToList();
        Assert.Equal(2, bullets.Count);                       // the brushes', and the move tools'
        Assert.Contains(bullets, b => b.Contains(undo, StringComparison.Ordinal));
    }

    private static readonly string[] MoveAllKeys =
    [
        "Parts.Move.SelectAll", "Parts.Move.SelectAll.Tip", "Parts.Move.All.Fmt", "Parts.Move.All.Skin.Fmt",
        "Parts.Move.AllNone", "Parts.Move.AllNothingFree", "Parts.Move.AllListTip", "Parts.Move.AllOff.Tip",
        "Parts.Move.All.Help", "Parts.Move.All.LiveHint", "Parts.Rotate.All.Help", "Parts.Rotate.All.LiveHint",
        "Parts.ScaleAxes.All.Help", "Parts.ScaleAxes.All.LiveHint",
    ];

    /// <summary>The "All" mode of Move, Rotate and Scale speaks every language, in its own words, with English's line
    /// breaks and both counts.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-move-all-parts-1")]
    public void MoveAll_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in MoveAllKeys)
        {
            Assert.True(en.ContainsKey(key), $"[en] has no {key}");
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            Assert.Equal(en[key].Message.Count(c => c == '\n'), tr[key].Message.Count(c => c == '\n'));
        }
        foreach (string key in new[] { "Parts.Move.All.Fmt", "Parts.Move.All.Skin.Fmt" })
        {
            Assert.Contains("{0}", tr[key].Message);
            Assert.Contains("{1}", tr[key].Message);
        }
    }

    /// <summary>Every README names "All" on the "Whole parts or Polygons" line of Moving, turning and scaling, and in
    /// the tool table's Move row — each in its language's label.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-move-all-parts-10")]
    public void Readme_moving_section_names_All(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        var strings = Load(lang);
        string polygons = "**" + strings["Parts.Move.SelectPolygons"].Message + "**";
        string all = "**" + strings["Parts.Move.SelectAll"].Message + "**";
        var lines = readme.Split('\n');
        Assert.Single(lines, l => l.StartsWith("- ", StringComparison.Ordinal)
                                  && l.Contains(polygons, StringComparison.Ordinal) && l.Contains(all, StringComparison.Ordinal));
        string row = lines.Single(l => l.StartsWith(ReadmeMoveRow[lang], StringComparison.Ordinal));
        Assert.Contains(all, row);
    }

    /// <summary>The start of each README's tool-table Move row, as that README names the tool.</summary>
    private static readonly Dictionary<string, string> ReadmeMoveRow = new()
    {
        ["en"] = "| Move |", ["de"] = "| Verschieben |", ["es"] = "| Mover |", ["fr"] = "| Déplacer |",
        ["ja"] = "| 移動 |", ["ko"] = "| 옮기기 |", ["ru"] = "| Переместить |", ["zh"] = "| 移动 |",
    };

    /// <summary>The "Overlay on men" switch and the waiting message are in every language, in its own words.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-womens-overlays-men-4")]
    [Trait("Plan", "AC-womens-overlays-men-5")]
    public void MenOverlay_strings_are_translated_not_copied(string lang) // [AC-womens-overlays-men-4] [AC-womens-overlays-men-5]
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[] { "Colors.Bodies.Men.Label", "Colors.Bodies.Men.Tip", "Mods.Inert.AwaitingMenMaps" })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            Assert.Equal(en[key].Message.Count(c => c == '\n'), tr[key].Message.Count(c => c == '\n'));
        }
        Assert.Contains("TBSE", tr["Colors.Bodies.Men.Tip"].Message);
    }

    /// <summary>
    /// Every README has a Gear bindings section under its own heading, naming the toggle (as a table row), the bind
    /// button and the switch-off tick as that language's UI does, and saying a bound design wins.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-gear-bindings-6")]
    [Trait("Plan", "AC-gear-bindings-9")]
    [Trait("Plan", "AC-gear-auto-off-9")]
    public void Readme_describes_gear_bindings(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md"))).Replace("\r\n", "\n");
        var t = Load(lang);
        string heading = "#### " + t["Bindings.Gear.Header"].Message + "\n";
        int at = readme.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(at >= 0, $"[{lang}] README has no \"{heading.Trim()}\" section");
        int end = readme.IndexOf("\n#### ", at + heading.Length, StringComparison.Ordinal);
        string section = readme[at..(end < 0 ? readme.Length : end)];
        Assert.Contains(section.Split('\n'), l => l.StartsWith("| " + t["Bindings.Gear.Enable.Label"].Message + " |", StringComparison.Ordinal));
        foreach (var key in new[] { "Bindings.Gear.Bind.Btn", "Bindings.Gear.Popup.SwitchOffOthers" })
            Assert.True(section.Contains("**" + t[key].Message + "**", StringComparison.Ordinal), $"[{lang}] Gear bindings section doesn't name **{t[key].Message}**");
        Assert.True(section.Contains(t["Bindings.Gear.DesignWins"].Message.TrimEnd('.', '。'), StringComparison.Ordinal),
                    $"[{lang}] Gear bindings section doesn't say a bound design wins");
        Assert.Contains(SwitchedOff(lang).Readme, section);   // [AC-gear-auto-off-9]
    }

    /// <summary>Every README's Advanced table has an "Overlay on men" row, named as the checkbox is in its language.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-womens-overlays-men-5")]
    public void Readme_has_overlay_on_men_row(string lang) // [AC-womens-overlays-men-5]
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        string label = Load(lang)["Colors.Bodies.Men.Label"].Message;
        Assert.Contains(readme.Split('\n'), l => l.StartsWith("| " + label + " |", StringComparison.Ordinal) && l.Contains("TBSE"));
    }

    /// <summary>The cross-sex refit's strings are in every language, in its own words, with the same placeholders.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-cross-sex-refit-9")]
    [Trait("Plan", "AC-cross-sex-tops-yas-10")]
    [Trait("Plan", "AC-vanilla-cross-sex-legs-7")]
    public void Cross_sex_strings_exist_and_are_translated_in_every_locale(string lang) // [AC-cross-sex-refit-9] [AC-cross-sex-tops-yas-10] [AC-vanilla-cross-sex-legs-7]
    {
        var en = Load(Source);
        var tr = Load(lang);
        // Nothing is refused for folds any more (cross-sex-tops-yas): the strings that said so are gone.
        Assert.False(tr.ContainsKey("Parts.Retarget.Refuse.CrossSexQuality.Fmt"));
        Assert.False(tr.ContainsKey("HairPort.Refused.Folded.Fmt"));
        foreach (string key in new[]
                 {
                     "Parts.Retarget.Race.OtherSex.Fmt", "Parts.Retarget.Race.CrossSexNote.Fmt",
                     "Parts.Retarget.Race.CrossSexWears.Fmt", "Parts.Retarget.Race.CrossSexQuality.Fmt",
                     "Parts.Retarget.Race.CrossSexHint.Fmt", "Parts.Retarget.Refuse.CrossSexMadeFor.Fmt",
                     "Parts.Retarget.Refuse.CrossSexCoverage.Fmt", "Parts.Retarget.Refuse.CrossSexLayout.Fmt",
                     "Parts.Retarget.Refuse.MenMapsMissing", "Parts.Retarget.Race.Tip", "Parts.Retarget.NoBodiesForSex.Fmt",
                     "Parts.Retarget.Race.CrossSexFolded.Fmt", "Parts.Retarget.Race.BonesMoved.Fmt",
                     "Parts.Retarget.Race.NeedsSkeleton.Fmt", "Parts.Retarget.Race.RenameFailed.Fmt",
                     "HairPort.Folded.Fmt", "HairPort.Scan.State.FittedWarn.Fmt",
                     "Parts.Retarget.Race.ReplacesGame.Fmt", "Parts.Retarget.Race.CharacterKeepsGame.Fmt",
                 })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            for (int i = 0; i < 4; i++)
                Assert.Equal(en[key].Message.Contains("{" + i + "}"), tr[key].Message.Contains("{" + i + "}"));
        }
        // The hint and refusal name the dropdowns as this language labels them.
        Assert.Contains(tr["Parts.Retarget.Race.Label"].Message, tr["Parts.Retarget.Race.CrossSexHint.Fmt"].Message);
        Assert.Contains(tr["Parts.Retarget.FromBody"].Message, tr["Parts.Retarget.Refuse.CrossSexMadeFor.Fmt"].Message);
    }

    private static readonly string[] CrossSexHairKeys =
    [
        "HairPort.Studio.OtherSex", "HairPort.Studio.OtherSex.Note.Fmt", "HairPort.Studio.OtherSexAuthored",
        "HairPort.Studio.OtherSexSkeleton", "HairPort.Refused.NotTarget", "HairPort.Refused.OtherSexAuto",
        "HairPort.Refused.OtherSexAuthored.Fmt", "HairPort.Refused.OtherSexAuthoredAuto.Fmt",
        "HairPort.Refused.OtherSexSkeleton.Fmt", "HairPort.Auto.Tip3",
    ];

    /// <summary>Porting a hairstyle to the other sex is said in every language; the old "only one sex" text is gone.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-cross-sex-hair-port-8")]
    public void Cross_sex_hair_port_strings_are_translated_in_every_locale(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (var key in CrossSexHairKeys)
        {
            Assert.True(tr.ContainsKey(key), $"{lang} lacks {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            Assert.Equal(Placeholders(en[key].Message), Placeholders(tr[key].Message));
        }
        foreach (var gone in new[] { "HairPort.Refused.Gender", "HairPort.Auto.Tip2" })
        {
            Assert.False(en.ContainsKey(gone), $"en still has {gone}");
            Assert.False(tr.ContainsKey(gone), $"{lang} still has {gone}");
        }
    }

    [Fact]
    [Trait("Plan", "AC-cross-sex-hair-port-8")]
    public void Auto_tip_says_studio_ports_across_the_sexes_are_kept()
    {
        var tip = Load(Source)["HairPort.Auto.Tip3"].Message;
        Assert.Contains("Studio", tip);
        Assert.Contains("kept up to date", tip);
        Assert.Contains("Only for your own race, from races of the same sex.", tip);
    }

    /// <summary>Every README's "Port to all races" bullet says the other sex can be ticked too, under its own label.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-cross-sex-hair-port-8")]
    public void Readme_says_port_to_all_races_can_cross_the_sexes(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        var strings = Load(lang);
        string header = "**" + strings["HairPort.Studio.Header"].Message + "**";
        string otherSex = "**" + strings["HairPort.Studio.OtherSex"].Message + "**";
        Assert.Contains(readme.Split('\n'), l => l.StartsWith("- ", StringComparison.Ordinal) && l.Contains(header) && l.Contains(otherSex));
        if (lang == Source)
        {
            Assert.Contains("the other sex", readme);
            Assert.Contains("never makes one by itself", readme);
        }
    }

    /// <summary>Every README describes the refit for the other sex under its own "Refit for", and none still says it never happens.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-cross-sex-refit-9")]
    [Trait("Plan", "AC-cross-sex-tops-yas-10")]
    public void Readme_describes_cross_sex_refit(string lang) // [AC-cross-sex-refit-9] [AC-cross-sex-tops-yas-10]
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        var strings = Load(lang);
        string label = "**" + strings["Parts.Retarget.Race.Label"].Message + "**";
        var lines = readme.Split('\n');
        Assert.Contains(lines, l => l.StartsWith("- ", StringComparison.Ordinal) && l.Contains(label) && l.Contains("bibo↔TBSE"));
        // A garment rigged to YAS is refitted for men, its missing bones moved (cross-sex-tops-yas), under its own bullet.
        Assert.Contains(lines, l => l.StartsWith("- **", StringComparison.Ordinal) && l.Contains(label) && l.Contains("YAS")
                                    && l.Contains("IVCS") && !l.Contains("bibo↔TBSE"));
        Assert.DoesNotContain("never refitted onto each other", readme);
        if (lang == Source)
        {
            Assert.DoesNotContain("aren't offered for men", readme);
            Assert.DoesNotContain("refused for men", readme);
            Assert.DoesNotContain("too many folded faces", readme);
            Assert.Contains("never refused for folded faces", readme);
            Assert.Contains("partly inside out is still fitted", readme);
        }
    }

    /// <summary>The game's own model replaced, and the character who keeps it: one race, the option named as written.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-vanilla-cross-sex-legs-5")]
    public void ReplacesGame_and_CharacterKeepsGame_format_with_a_race(string lang) // [AC-vanilla-cross-sex-legs-5]
    {
        var strings = Load(lang);
        foreach (string key in new[] { "Parts.Retarget.Race.ReplacesGame.Fmt", "Parts.Retarget.Race.CharacterKeepsGame.Fmt" })
        {
            string message = strings[key].Message;
            Assert.Contains("{0}", message);
            Assert.DoesNotContain("{1}", message);
            Assert.Contains("Midlander M", string.Format(message, "Midlander M"));
        }
        Assert.Contains("Original", strings["Parts.Retarget.Race.ReplacesGame.Fmt"].Message);
        if (lang == Source)
        {
            Assert.Equal("The game has its own {0} model of this item. Once saved, this refit replaces it for everyone you see "
                         + "wearing the game's {0} model while the new mod is on. Choose “Original” in that mod, or turn it off, "
                         + "to bring the game's back.", strings["Parts.Retarget.Race.ReplacesGame.Fmt"].Message);
            Assert.Equal("Your character is {0}, and the game has a {0} model of this item of its own: this refit won't show "
                         + "on your character.", strings["Parts.Retarget.Race.CharacterKeepsGame.Fmt"].Message);
        }
    }

    /// <summary>Every README's cross-sex bullet says the game's own women's legs are refitted for men from its body.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-vanilla-cross-sex-legs-7")]
    public void Readme_says_game_womens_legs_refit_for_men(string lang) // [AC-vanilla-cross-sex-legs-7]
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        var strings = Load(lang);
        string label = "**" + strings["Parts.Retarget.Race.Label"].Message + "**";
        string vanilla = "**" + strings["Parts.Retarget.FromVanilla"].Message + "**";
        string bullet = readme.Split('\n').Single(l => l.StartsWith("- ", StringComparison.Ordinal) && l.Contains(label)
                                                       && l.Contains("bibo↔TBSE"));
        Assert.Contains(vanilla, bullet);
        if (lang == Source) Assert.Contains("women's legs only", bullet);
    }

    /// <summary>The size set's men's versions speak every language, in its own words, with the same placeholders.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-sizeset-cross-sex-9")]
    public void Size_set_men_strings_exist_and_are_translated_in_every_locale(string lang) // [AC-sizeset-cross-sex-9]
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[]
                 {
                     "SizeSet.ForMen.Fmt", "SizeSet.ForMen.Tip.Fmt", "SizeSet.MensGroup", "SizeSet.CheckInGame",
                     "SizeSet.MenMapsMissing", "SizeSet.NoSourceForMen.Fmt", "SizeSet.MensGroupTaken.Fmt",
                     "SizeSet.EndFromGameBody.Fmt", "SizeSet.EndClothGap.Fmt", "SizeSet.OneVariant.Fmt", "SizeSet.NotMade", "SizeSet.RigUnreadable", "SizeSet.Intro",
                 })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            for (int i = 0; i < 4; i++)
                Assert.Equal(en[key].Message.Contains("{" + i + "}"), tr[key].Message.Contains("{" + i + "}"));
        }
        // Placeholders alone, which may read alike in two languages.
        Assert.True(tr.ContainsKey("SizeSet.Warning.Fmt"));
        foreach (string p in new[] { "{0}", "{1}", "{2}" }) Assert.Contains(p, tr["SizeSet.Warning.Fmt"].Message);
        Assert.Contains("TBSE-X", tr["SizeSet.Intro"].Message);
    }

    /// <summary>Every README describes the size set's men's versions, by the labels its language shows, and none still
    /// says a women's mod lists no men's bodies or that the size set never crosses the sexes.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-sizeset-cross-sex-9")]
    public void Readme_describes_mens_versions_in_the_size_set(string lang) // [AC-sizeset-cross-sex-9]
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        var strings = Load(lang);
        string forMen = "**" + string.Format(strings["SizeSet.ForMen.Fmt"].Message, "TBSE") + "**";
        string group = "**" + strings["SizeSet.MensGroup"].Message + "**";
        string check = "**" + strings["SizeSet.CheckInGame"].Message.TrimEnd(':', '：', ' ') + "**";
        Assert.Contains(readme.Split('\n'), l => l.StartsWith("- ", StringComparison.Ordinal) && l.Contains(forMen)
                                                 && l.Contains(group) && l.Contains(check) && l.Contains("bibo↔TBSE"));
        if (lang == Source)
        {
            Assert.DoesNotContain("a women's mod doesn't list men's bodies", readme);
            Assert.DoesNotContain("the size set never cross the sexes", readme);
        }
    }

    /// <summary>The game's own gear is copied by its first change, not by opening it: every language says so in its
    /// own words, and nothing is left of the strings for copying on open.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-vanilla-copy-on-edit-10")]
    public void VanillaCopy_strings_are_translated_not_copied(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (var key in new[]
                 {
                     "Parts.Vanilla.Worn.Tip", "Parts.Vanilla.CopyNote.Fmt", "Parts.Vanilla.Copied.Fmt",
                     "Parts.Vanilla.EditedCopyThere.Fmt", "Parts.Vanilla.ModSwitchedOff.Fmt",
                     "Parts.Vanilla.CopyRefused.Fmt", "Parts.Vanilla.NotRefittable", "Parts.Vanilla.CopyRegistering",
                 })
        {
            Assert.True(tr.ContainsKey(key), $"{lang} lacks {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
        }
        foreach (var gone in new[] { "Parts.Vanilla.Editing.Fmt", "Parts.Vanilla.EditTool.Tip" })
        {
            Assert.False(en.ContainsKey(gone), $"en still has {gone}");
            Assert.False(tr.ContainsKey(gone), $"{lang} still has {gone}");
        }
        Assert.DoesNotContain("Opening it copies it", en["Parts.Vanilla.Worn.Tip"].Message);
    }

    /// <summary>Each README's vanilla-gear paragraph says it opens as it is and is copied by the first change, into a mod
    /// named "… — Proteus edit"; none still says opening it copies it.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-vanilla-copy-on-edit-10")]
    public void Readme_says_vanilla_gear_is_copied_by_its_first_change(string lang)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        string paragraph = readme.Split('\n').Single(l => l.Contains(ReadmeVanillaOpensAsIs[lang].Now));
        Assert.Contains("— Proteus edit*", paragraph);
        Assert.DoesNotContain(ReadmeVanillaOpensAsIs[lang].Old, readme);
    }

    /// <summary>Women's shoes and gloves made men's (hands-feet-port): every new and changed string is translated, not
    /// copied, with its placeholders, and no language still says shoes and gloves aren't crossed.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-hands-feet-port-7")]
    public void Hands_feet_port_strings_are_translated_not_copied(string lang) // [AC-hands-feet-port-7]
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[]
                 {
                     "SizeSet.EndsLeftOut.Fmt", "SizeSet.AuthorsMens.Fmt", "SizeSet.AuthorsMensUnticked.Fmt",
                     "Parts.Retarget.CrossSexEnd.NoSizes", "Parts.Retarget.KeepEnds.CrossSex.Tip",
                     "Parts.Retarget.EndsUnreadable.CrossSex", "Parts.Retarget.KeepShape.CrossSexTip",
                     "Parts.Retarget.CrossSexEnd.PickMadeFor.Fmt", "Parts.Retarget.Race.CrossSexNude.Fmt",
                     "Parts.Retarget.Race.WomensModel.Fmt", "Parts.Retarget.CrossSexEnd.NoLimb", "SizeSet.EndFromOutfitLegs.Fmt",
                     "SizeSet.Intro", "SizeSet.ForMen.Tip.Fmt", "SizeSet.Ends.Tip", "Parts.Retarget.Race.Tip",
                 })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            for (int i = 0; i < 4; i++)
                Assert.Equal(en[key].Message.Contains("{" + i + "}"), tr[key].Message.Contains("{" + i + "}"));
        }
        Assert.DoesNotContain("aren't refitted across the sexes", en["SizeSet.ForMen.Tip.Fmt"].Message);
        Assert.Contains("shoes and gloves get men's versions", en["SizeSet.ForMen.Tip.Fmt"].Message);
        // Each language's old sentence is gone: it named shoes and gloves as not crossed.
        Assert.DoesNotContain(HandsFeetOldSentence[lang], tr["SizeSet.ForMen.Tip.Fmt"].Message);
    }

    /// <summary>#43's two Check in game lines: in every language, translated, not copied, with both placeholders.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-42-43-tbsex-legs-cross-2")]
    [Trait("Plan", "AC-42-43-tbsex-legs-cross-3")]
    public void Tbsex_legs_cross_strings_are_translated_not_copied(string lang) // [AC-42-43-tbsex-legs-cross-2] [AC-42-43-tbsex-legs-cross-3]
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (string key in new[] { "SizeSet.AuthorsMensCrossed.Fmt", "SizeSet.AuthorsMensStillReplaced.Fmt" })
        {
            Assert.True(tr.ContainsKey(key), $"[{lang}] has no {key}");
            Assert.NotEqual(en[key].Message, tr[key].Message);
            for (int i = 0; i < 3; i++)
                Assert.Equal(en[key].Message.Contains("{" + i + "}"), tr[key].Message.Contains("{" + i + "}"));
        }
    }

    /// <summary>
    /// Every README says when the size set makes a women's piece men's over the author's own men's model — only when no
    /// file of it reads as a model, never with a Made on body chosen — in both the "Refit for" bullet and the size set's
    /// men's bullet.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-42-43-tbsex-legs-cross-7")]
    public void Readme_says_tbsex_legs_cross(string lang) // [AC-42-43-tbsex-legs-cross-7]
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        var lines = readme.Split('\n');
        string madeOn = "**" + Load(lang)["SizeSet.MadeOn"].Message.Split("###")[0] + "**";
        string mensGroup = "**" + Load(lang)["SizeSet.MensGroup"].Message + "**";
        var (refitFor, mens) = ReadmeAuthorsMensTokens[lang];
        string refitBullet = lines.Single(l => l.StartsWith("- ", StringComparison.Ordinal) && l.Contains(refitFor));
        Assert.Contains(madeOn, refitBullet);
        Assert.Contains(mensGroup, refitBullet);
        Assert.True(refitBullet.IndexOf(madeOn, refitBullet.IndexOf(refitFor, StringComparison.Ordinal), StringComparison.Ordinal) > 0,
                    $"[{lang}] the new Refit for sentence doesn't name Made on");
        string mensBullet = lines.Single(l => l.StartsWith("- ", StringComparison.Ordinal) && l.Contains(mens));
        // After the new sentence: the bullet named Made on before it.
        Assert.True(mensBullet.IndexOf(madeOn, mensBullet.IndexOf(mens, StringComparison.Ordinal), StringComparison.Ordinal) > 0,
                    $"[{lang}] the new men's sentence doesn't name Made on");
        if (lang == Source)
        {
            Assert.Contains("can't be read as a model at all (missing, zero bytes or damaged)", refitBullet);
            Assert.Contains("A men's model the size set can read is always kept", refitBullet);
        }
    }

    /// <summary>Per language: a phrase of the new "Refit for" sentence, and one of the new men's-bullet sentence.</summary>
    private static readonly Dictionary<string, (string RefitFor, string Mens)> ReadmeAuthorsMensTokens = new()
    {
        ["en"] = ("The size set keeps it too", "The one exception to keeping the author's men's model"),
        ["de"] = ("Auch die Größenreihe behält es", "Die einzige Ausnahme davon"),
        ["es"] = ("El conjunto de tallas también lo conserva", "La única excepción a conservar"),
        ["fr"] = ("La série de tailles le garde aussi", "La seule exception au maintien"),
        ["ja"] = ("サイズセットもそれを残します", "作者の男性用モデルを残すことの唯一の例外"),
        ["ko"] = ("사이즈 세트도 그것을 남깁니다", "작가의 남성용 모델을 남기는 것의 유일한 예외"),
        ["ru"] = ("Набор размеров тоже её сохраняет", "Единственное исключение из сохранения"),
        ["zh"] = ("尺码组同样保留它", "保留作者男性模型的唯一例外"),
    };

    private static readonly Dictionary<string, string> HandsFeetOldSentence = new()
    {
        ["de"] = "werden nicht über die Geschlechter angepasst", ["es"] = "no se reajustan entre sexos",
        ["fr"] = "ne sont pas réajustés entre les sexes", ["ja"] = "性別をまたいで調整されず",
        ["ko"] = "성별을 넘어 맞추지 않으며", ["ru"] = "между полами не подгоняются", ["zh"] = "不跨性别调整",
    };

    /// <summary>Every README's "Refit for" other-sex bullet says women's shoes and gloves can be made men's, and still that
    /// the game's own gear crosses for women's legs only.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-hands-feet-port-7")]
    public void Readme_says_womens_shoes_and_gloves_cross(string lang) // [AC-hands-feet-port-7]
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(
            dir!.FullName, lang == Source ? "README.md" : System.IO.Path.Combine("docs", $"README.{lang}.md")));
        string label = "**" + Load(lang)["Parts.Retarget.Race.Label"].Message + "**";
        string bullet = readme.Split('\n').Single(l => l.StartsWith("- ", StringComparison.Ordinal) && l.Contains(label)
                                                       && l.Contains("bibo↔TBSE"));
        Assert.Contains(ReadmeShoeToken[lang], bullet);
        if (lang == Source) Assert.Contains("women's legs only", bullet);
        // The size set's bullet says what leaving shoes and gloves out does.
        string ends = "**" + Load(lang)["SizeSet.Ends"].Message + "**";
        Assert.Contains(readme.Split('\n'), l => l.Contains(ends) && l.Contains(ReadmeLeftOffToken[lang]));
    }

    private static readonly Dictionary<string, string> ReadmeShoeToken = new()
    {
        ["en"] = "Women's shoes and gloves made for Midlanders can be refitted for Midlander men",
        ["de"] = "Auch Schuhe und Handschuhe für Midlander-Frauen", ["es"] = "Los zapatos y guantes de mujer Midlander",
        ["fr"] = "Les chaussures et gants pour femmes Midlander", ["ja"] = "ミッドランダー女性用の靴と手袋も",
        ["ko"] = "미드랜더 여성용 신발과 장갑도", ["ru"] = "Женские обувь и перчатки Midlander",
        ["zh"] = "中原之民女性的鞋子和手套",
    };

    private static readonly Dictionary<string, string> ReadmeLeftOffToken = new()
    {
        ["en"] = "Left off, they get no sizes and no men's versions", ["de"] = "Ausgeschaltet bekommen sie weder Größen",
        ["es"] = "Desactivada, no reciben tallas", ["fr"] = "Décochée, ils ne reçoivent ni tailles",
        ["ja"] = "オフにすると、サイズも男性版も作られず", ["ko"] = "끄면 사이즈도 남성 버전도",
        ["ru"] = "Если снять галочку, они не получают", ["zh"] = "关闭时，它们既没有尺码也没有男性版本",
    };

    /// <summary>What each README's vanilla-gear paragraph says now, and the phrase it used for copying on open.</summary>
    private static readonly Dictionary<string, (string Now, string Old)> ReadmeVanillaOpensAsIs = new()
    {
        ["en"] = ("nothing is saved until you change it", "so opening it copies it into a new mod"),
        ["de"] = ("nichts wird gespeichert, bis du etwas änderst", "also wird sie beim Öffnen in einen neuen Mod kopiert"),
        ["es"] = ("no se guarda nada hasta que lo cambias", "así que al abrirlo se copia en un mod nuevo"),
        ["fr"] = ("rien n'est enregistré tant que vous ne le modifiez pas", "donc l'ouvrir le copie dans un nouveau mod"),
        ["ja"] = ("変更するまで何も保存されません", "開くと新しいMODにコピーされます"),
        ["ko"] = ("바꾸기 전까지는 아무것도 저장되지 않습니다", "열면 새 모드로 복사됩니다"),
        ["ru"] = ("ничего не сохраняется, пока вы его не измените", "поэтому при открытии оно копируется в новый мод"),
        ["zh"] = ("在你改动之前不会保存任何内容", "因此打开它会把它复制进一个新模组"),
    };

    [Theory]
    [MemberData(nameof(Translations))]
    [Trait("Plan", "AC-size-set-installed-bodies-10")]
    public void FromOptions_and_NoBodyFits_are_translated_not_copied(string lang)
    {
        // [AC-size-set-installed-bodies-10]
        var en = Load(Source);
        var loc = Load(lang);
        foreach (string key in new[] { "SizeSet.FromOptions.Tip.Fmt", "SizeSet.NoBodyFits" })
        {
            Assert.True(loc.ContainsKey(key), $"{lang}: {key} missing");
            Assert.NotEqual(en[key].Message, loc[key].Message);
            Assert.Equal(Placeholders(en[key].Message), Placeholders(loc[key].Message));
        }
    }

    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-size-set-installed-bodies-10")]
    public void NotInstalledTip_key_is_gone(string lang)
    {
        // [AC-size-set-installed-bodies-10]
        Assert.False(Load(lang).ContainsKey("SizeSet.NotInstalledTip.Fmt"), lang);
    }

    [Theory]
    [InlineData("README.md", "installed in Penumbra", "XS to XL", "Renaming that folder")]
    [InlineData("docs/README.de.md", "installierten Körper-Mods", "XS bis XL", "umbenannt")]
    [InlineData("docs/README.es.md", "instalados en Penumbra", "de XS a XL", "cambias el nombre")]
    [InlineData("docs/README.fr.md", "installés dans Penumbra", "de XS à XL", "Renommer ce dossier")]
    [InlineData("docs/README.ja.md", "インストールされているボディMOD", "XS〜XL", "フォルダー名を変える")]
    [InlineData("docs/README.ko.md", "설치된 바디 모드", "XS~XL", "폴더 이름을 바꾸면")]
    [InlineData("docs/README.ru.md", "установленные в Penumbra", "от XS до XL", "переименовать эту папку")]
    [InlineData("docs/README.zh.md", "已安装的身体模组", "XS 到 XL", "重命名该文件夹")]
    [Trait("Plan", "AC-size-set-installed-bodies-10")]
    public void Readme_says_the_size_set_lists_installed_bodies(string readme, string installed, string sizes, string rename)
    {
        // [AC-size-set-installed-bodies-10] The installed list, how a body without a table gets its sizes, and that
        // renaming its folder makes a new body.
        string text = SourceText.Read(readme);
        Assert.Contains(installed, text);
        Assert.Contains(sizes, text);
        Assert.Contains(rename, text);
    }

    /// <summary>The invisible-glasses tooltip names the carrier (the client's own name, {0}) and says it is taken over.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-glasses-adopt-carrier-5")]
    public void InvisibleGlasses_tip_names_the_carrier_in_every_language(string lang) // [AC-glasses-adopt-carrier-5]
    {
        var entries = Load(lang);
        Assert.False(entries.ContainsKey("Settings.Hosting.InvisibleGlasses.Tip"), $"[{lang}] the old key is gone");
        Assert.True(entries.TryGetValue("Settings.Hosting.InvisibleGlasses.Tip.Fmt", out var tip), $"[{lang}] no .Tip.Fmt");
        Assert.Single(Regex.Matches(tip!.Message, @"\{0\}"));
        if (lang == Source) Assert.Contains("turn this", tip.Message);
        else Assert.NotEqual(Load(Source)["Settings.Hosting.InvisibleGlasses.Tip.Fmt"].Message, tip.Message);
    }

    /// <summary>The tooltip is formatted on every hovered frame: a stray brace in any translation would throw there.</summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-glasses-adopt-carrier-5")]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-24")]
    public void InvisibleGlasses_tip_formats_in_every_language(string lang) // [AC-glasses-adopt-carrier-5] [EDGE-glasses-adopt-carrier-24]
    {
        var msg = Load(lang)["Settings.Hosting.InvisibleGlasses.Tip.Fmt"].Message;
        Assert.Contains("xX-carrier-Xx", string.Format(msg, "xX-carrier-Xx"));
    }

    /// <summary>The tooltip is formatted with the carrier's name, and the English README keeps its promise true.</summary>
    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-5")]
    public void InvisibleGlasses_tip_is_formatted_and_the_readme_names_the_exception() // [AC-glasses-adopt-carrier-5]
    {
        var settings = System.IO.File.ReadAllText(System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(ReadmePath())!, "Proteus", "Gui", "SettingsTab.cs"));
        Assert.Contains("string.Format(s.InvisibleGlassesTipFmt,", settings);
        Assert.Contains("InvisibleGlasses.CarrierName(Plugin.DataManager, Plugin.Log)", settings);

        var lines = ReadmeText(Source).Split('\n');
        Assert.Contains("Gold Eyepatch (Right)", lines.Single(l => l.StartsWith("- **Wear mods without giving up a gear slot.**", StringComparison.Ordinal)));
        Assert.Contains("Gold Eyepatch (Right)", lines.Single(l => l.StartsWith("| Host on invisible glasses |", StringComparison.Ordinal)));
    }

    private static string ReadmePath()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
        Assert.True(dir != null, $"Could not find proteus.slnx above {AppContext.BaseDirectory}.");
        return System.IO.Path.Combine(dir!.FullName, "README.md");
    }
}
