using System;
using System.Linq;
using Xunit;

namespace Proteus.Tests;

/// <summary>KAN-6: every README's <b>Made on</b> bullet says a piece without enough skin is placed by its names, and that
/// <b>Check in game</b> says so — in its own language's labels.</summary>
public sealed partial class LocalizationTests
{
    /// <summary>"Always used", as each language's README and tooltip say it.</summary>
    public static TheoryData<string, string> Always => new()
    {
        { "en", "always used" }, { "de", "wird immer verwendet" }, { "es", "se usa siempre" }, { "fr", "est toujours utilisé" },
        { "ja", "必ず使います" }, { "ko", "항상 사용합니다" }, { "ru", "используется всегда" }, { "zh", "始终使用" },
    };

    [Theory]
    [MemberData(nameof(Always))]
    [Trait("Plan", "AC-made-on-always-8")]
    public void Made_on_is_said_to_be_always_used(string lang, string always) // [AC-made-on-always-8]
    {
        var t = Load(lang);
        Assert.Contains(always, t["SizeSet.MadeOn.Tip"].Message, StringComparison.Ordinal);
        string bullet = ReadmeText(lang).Split('\n').Single(l => l.StartsWith("- " + Bold(t, "SizeSet.MadeOn"), StringComparison.Ordinal));
        Assert.Contains(always, bullet, StringComparison.Ordinal);
        Assert.Contains(Bold(t, "SizeSet.MadeOnSize"), bullet, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-kan-6-skinless-made-on-9")]
    public void Readme_made_on_bullet_names_check_in_game(string lang) // [AC-kan-6-skinless-made-on-9]
    {
        var t = Load(lang);
        string bullet = "- " + Bold(t, "SizeSet.MadeOn");
        string[] lines = ReadmeText(lang).Split('\n').Where(l => l.StartsWith(bullet, StringComparison.Ordinal)).ToArray();
        Assert.True(lines.Length == 1, $"[{lang}] README has {lines.Length} lines starting \"{bullet}\"; expected one");
        string checkInGame = "**" + t["SizeSet.CheckInGame"].Message.TrimEnd(' ', ':', '：') + "**";
        Assert.True(lines[0].Contains(checkInGame, StringComparison.Ordinal),
                    $"[{lang}] the Made on bullet does not name {checkInGame}");
    }
}
