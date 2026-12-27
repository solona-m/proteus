using System;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Proteus.Tests;

public sealed partial class LocalizationTests
{
    /// <summary>
    /// The README's bullet on a part's own body says a dress can keep its chest on the body it was made for, as long as its
    /// skin stays in its chest, and that the Studio says when a garment can't — not the old "only when the garment's own
    /// part moves too". The chest is named by each language's own word for it, twice: in the condition and in what is kept.
    /// </summary>
    [Theory]
    [MemberData(nameof(AllLocales))]
    [Trait("Plan", "AC-keep-own-body-1")]
    public void Readme_part_body_bullet_says_a_dress_keeps_its_chest(string lang)
    {
        var strings = Load(lang);
        string toBody = "**" + strings["Parts.Retarget.ToBody"].Message + "**";
        string line = Assert.Single(ReadmeText(lang).Split('\n'), l => l.Contains(toBody, StringComparison.Ordinal));
        string chest = strings["Parts.Retarget.Chest"].Message;
        int chests = Regex.Matches(line, Regex.Escape(chest), RegexOptions.IgnoreCase).Count;
        Assert.True(chests >= 2, $"[{lang}] names \"{chest}\" {chests} time(s): {line}");
        if (lang != Source) return;
        Assert.Contains("whose skin stays in its chest", line);
        Assert.Contains("the Studio says when a garment can't", line);
        Assert.DoesNotContain("as long as the garment's own part moves off the body it was made for too", line);
    }
}
