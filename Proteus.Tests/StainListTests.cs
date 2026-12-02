extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using RefitProgram = RefitCli::Proteus.Refit.Program;
using StainList = RefitCli::Proteus.Refit.StainList;
using StainProblem = RefitCli::Proteus.Refit.StainProblem;
using StainRow = RefitCli::Proteus.Refit.StainRow;
using StainsCommand = RefitCli::Proteus.Refit.StainsCommand;

namespace Proteus.Tests;

/// <summary><c>--stains</c> (KAN-41): the game's dyes as solona.art's data/stains.json, validated as the site's build does.</summary>
public sealed class StainListTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("proteus-stains-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* temp */ }
    }

    private static StainRow Row(uint id, byte shade, byte sub, uint color, string en = "Red", string? ja = "赤",
                                string? de = "Rot", string? fr = "Rouge")
        => new(id, shade, sub, color, new Dictionary<string, string?> { ["en"] = en, ["ja"] = ja, ["de"] = de, ["fr"] = fr });

    private static JsonElement Parse(byte[] bytes) => JsonDocument.Parse(bytes).RootElement;

    // [AC-kan-41-glb-dye-masks-7] [EDGE-kan-41-glb-dye-masks-21]
    [Fact]
    public void StainList_FiltersAndShadeOrder()
    {
        var rows = new[]
        {
            Row(0, 1, 1, 0xFF0000),            // row 0: skipped
            Row(9, 2, 1, 0x000000),            // no colour: skipped
            Row(8, 2, 2, 0x00FF00, en: ""),    // no English name: skipped
            Row(5, 3, 1, 0x0000FF),
            Row(4, 2, 7, 0x111111),
            Row(3, 2, 7, 0x222222),            // same shade and sub-order as 4: id decides
            Row(7, 1, 9, 0x333333),
        };
        var ids = Parse(StainList.Build(rows)).EnumerateArray().Select(e => e.GetProperty("id").GetUInt32()).ToArray();
        Assert.Equal(new uint[] { 7, 3, 4, 5 }, ids);
    }

    // [AC-kan-41-glb-dye-masks-7] [EDGE-kan-41-glb-dye-masks-22]
    [Fact]
    public void StainList_RgbLowerHex()
    {
        var json = Parse(StainList.Build([Row(1, 1, 1, 0xFF781A1A), Row(2, 1, 2, 0x000001)]));
        Assert.Equal("#781a1a", json[0].GetProperty("rgb").GetString());
        Assert.Equal("#000001", json[1].GetProperty("rgb").GetString());
    }

    // [AC-kan-41-glb-dye-masks-7] [EDGE-kan-41-glb-dye-masks-23]
    [Theory]
    [InlineData("A\u0007b")]
    [InlineData("A\u0085b")]
    [InlineData("A\u202Eb")]
    [InlineData("A\u2066b")]
    [InlineData("A\u061Cb")]
    [InlineData("A\u200Bb")]
    [InlineData("A\u2028b")]
    [InlineData("   ")]   // a lone surrogate can't ride in attribute data (xUnit turns it into U+FFFD): StainList_LoneSurrogate
    public void StainList_NameRules(string bad)
    {
        var p = Assert.Throws<StainProblem>(() => StainList.Build([Row(42, 1, 1, 0x123456, de: bad)]));
        Assert.Equal(42u, p.Id);
        Assert.Equal("de", p.Lang);
        if (bad.Trim().Length > 0) Assert.DoesNotContain(bad, p.Message);
        Assert.NotNull(StainList.NameProblem(bad));

        var missing = Assert.Throws<StainProblem>(() => StainList.Build([Row(43, 1, 1, 0x123456, ja: null)]));
        Assert.Equal((43u, "ja"), (missing.Id, missing.Lang));

        // The soft hyphen is a hyphenation hint, removed rather than refused; the game's padding spaces are trimmed.
        var json = Parse(StainList.Build([Row(44, 1, 1, 0x123456, en: "Neon Green ", de: "Kirsch\u00ADrot")]));
        Assert.Equal("Kirschrot", json[0].GetProperty("name").GetProperty("de").GetString());
        Assert.Equal("Neon Green", json[0].GetProperty("name").GetProperty("en").GetString());
    }

    // [AC-kan-41-glb-dye-masks-7] [EDGE-kan-41-glb-dye-masks-21]
    [Fact]
    public void StainList_NoKeptRows_Refused()
    {
        // build.py refuses an empty list, so no rows kept is a problem, not an empty stains.json.
        var p = Assert.Throws<StainProblem>(() => StainList.Build([Row(0, 1, 1, 0x123456), Row(3, 1, 1, 0), Row(4, 1, 1, 1, en: "")]));
        Assert.Equal((0u, "en"), (p.Id, p.Lang));
        Assert.Throws<StainProblem>(() => StainList.Build([]));

        string output = Path.Combine(dir, "stains.json");
        File.WriteAllText(output, "keep");
        var err = new StringWriter();
        int code = StainsCommand.Run(new Dictionary<string, string> { ["stains"] = "", ["game"] = dir, ["out"] = output },
                                     (opts, key) => opts[key], new StringWriter(), err, _ => []);
        Assert.Equal(1, code);
        Assert.Equal("keep", File.ReadAllText(output));
        Assert.Contains("no dyes", err.ToString());
    }

    // [AC-kan-41-glb-dye-masks-7] [EDGE-kan-41-glb-dye-masks-23]
    [Fact]
    public void StainList_LoneSurrogate()
    {
        foreach (var bad in new[] { "A" + (char)0xD800 + "b", "A" + (char)0xDC00, (char)0xDBFF + "z" })
        {
            var p = Assert.Throws<StainProblem>(() => StainList.Build([Row(42, 1, 1, 0x123456, fr: bad)]));
            Assert.Equal((42u, "fr"), (p.Id, p.Lang));
        }
        // A surrogate pair is one ordinary character.
        var json = Parse(StainList.Build([Row(44, 1, 1, 0x123456, fr: "Rose \U0001F339")]));
        Assert.Equal("Rose \U0001F339", json[0].GetProperty("name").GetProperty("fr").GetString());
    }

    // [AC-kan-41-glb-dye-masks-7] [EDGE-kan-41-glb-dye-masks-25]
    [Fact]
    public void StainList_JsonForm()
    {
        var rows = new[] { Row(1, 1, 1, 0x781A1A, en: "Dalamud Red", ja: "ダラガブレッド", de: "Dalamud-Rot", fr: "Rouge d'Alla & +<b>"),
                           Row(2, 1, 2, 0xFFFFFF, en: "Snow \"White\"", ja: "スノウホワイト", de: "Schneeweiß", fr: "Blanc neige") };
        var bytes = StainList.Build(rows);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "BOM");
        var text = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain('\r', text);
        Assert.EndsWith("]\n", text);
        Assert.Contains("ダラガブレッド", text);
        Assert.Contains("Rouge d'Alla & +<b>", text);
        Assert.Contains("Schneeweiß", text);
        Assert.Contains("\\\"White\\\"", text);
        Assert.Contains("\n  {\n    \"id\": 1,\n", text);
        foreach (var e in Parse(bytes).EnumerateArray())
        {
            Assert.Equal(new[] { "id", "name", "rgb" }, e.EnumerateObject().Select(p => p.Name));
            Assert.Equal(new[] { "en", "ja", "de", "fr" }, e.GetProperty("name").EnumerateObject().Select(p => p.Name));
        }
        Assert.Empty(StainProblems(Parse(bytes)));
        Assert.Equal(bytes, StainList.Build(rows));
    }

    // [AC-kan-41-glb-dye-masks-7] [EDGE-kan-41-glb-dye-masks-23] [EDGE-kan-41-glb-dye-masks-24]
    [Fact]
    public void Stains_Command_ExitCodes()
    {
        string output = Path.Combine(dir, "stains.json");
        (int Code, string Out, string Err) Dispatch(params string[] args)
        {
            var o = new StringWriter(); var e = new StringWriter();
            return (RefitProgram.Dispatch(args, o, e), o.ToString(), e.ToString());
        }
        Assert.Equal(2, Dispatch("--stains", "--out", output).Code);
        Assert.Equal(2, Dispatch("--stains", "--game", dir).Code);
        Assert.Equal(2, Dispatch("--stains", "--game", dir, "--out", output, "--bogus", "x").Code);
        Assert.Equal(1, Dispatch("--stains", "--game", Path.Combine(dir, "no-such-game"), "--out", output).Code);
        Assert.False(File.Exists(output));

        File.WriteAllText(output, "keep");
        int Run(IReadOnlyList<StainRow> rows, StringWriter o, StringWriter e)
            => StainsCommand.Run(new Dictionary<string, string> { ["stains"] = "", ["game"] = dir, ["out"] = output },
                                 (opts, key) => opts[key], o, e, _ => rows);
        var err = new StringWriter();
        Assert.Equal(1, Run([Row(5, 1, 1, 0x123456, fr: "Ro\u202Eu")], new StringWriter(), err));
        Assert.Equal("keep", File.ReadAllText(output));
        Assert.Contains("stain 5 (fr)", err.ToString());
        Assert.DoesNotContain("Ro\u202Eu", err.ToString());

        // --out that can't be written (a folder) blames --out, not the game.
        var toDir = new StringWriter();
        Assert.Equal(1, StainsCommand.Run(new Dictionary<string, string> { ["stains"] = "", ["game"] = dir, ["out"] = dir },
                                          (opts, key) => opts[key], new StringWriter(), toDir, _ => [Row(5, 1, 1, 0x123456)]));
        Assert.Contains("--out could not be written", toDir.ToString());
        Assert.DoesNotContain("game", toDir.ToString());
        Assert.True(Directory.Exists(dir));

        var ok = new StringWriter();
        Assert.Equal(0, Run([Row(5, 1, 1, 0x123456), Row(6, 1, 2, 0x654321)], ok, new StringWriter()));
        Assert.Equal("stains: 2 written" + Environment.NewLine, ok.ToString());
        Assert.Equal(2, Parse(File.ReadAllBytes(output)).GetArrayLength());
    }

    private static readonly Regex Controls = new("[\x00-\x1f\x7f-\x9f]");
    private static readonly Regex Bidi = new("[\u061C\u200E\u200F\u202A-\u202E\u2066-\u2069]");
    private static readonly Regex Rgb = new("^#[0-9a-f]{6}$");

    /// <summary>solona-art's scripts/build.py <c>stain_problems</c> (without private words), in C#.</summary>
    internal static List<string> StainProblems(JsonElement stains)
    {
        var out_ = new List<string>();
        if (stains.ValueKind != JsonValueKind.Array || stains.GetArrayLength() == 0) return ["must be a non-empty list of dyes"];
        var ids = new HashSet<long>();
        int n = 0;
        foreach (var s in stains.EnumerateArray())
        {
            string where = $"entry {++n}";
            if (s.ValueKind != JsonValueKind.Object || !s.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(new[] { "id", "name", "rgb" }))
            {
                out_.Add($"{where} must have exactly id, name and rgb");
                continue;
            }
            var id = s.GetProperty("id");
            if (id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out long i) || i < 0) out_.Add($"{where}: id");
            else if (!ids.Add(i)) out_.Add($"{where}: id {i} is used twice");
            var rgb = s.GetProperty("rgb");
            if (rgb.ValueKind != JsonValueKind.String || !Rgb.IsMatch(rgb.GetString()!)) out_.Add($"{where}: rgb");
            var names = s.GetProperty("name");
            if (names.ValueKind != JsonValueKind.Object
                || !names.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(new[] { "de", "en", "fr", "ja" }))
            {
                out_.Add($"{where}: name keys");
                continue;
            }
            foreach (var p in names.EnumerateObject())
            {
                string? v = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
                bool visible = v != null && v.Any(c => !char.IsWhiteSpace(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format);
                bool lone = v != null && Enumerable.Range(0, v.Length).Any(k => char.IsSurrogate(v[k])
                            && !(char.IsHighSurrogate(v[k]) && k + 1 < v.Length && char.IsLowSurrogate(v[k + 1]))
                            && !(char.IsLowSurrogate(v[k]) && k > 0 && char.IsHighSurrogate(v[k - 1])));
                if (v == null || !visible || Controls.IsMatch(v) || Bidi.IsMatch(v) || lone) out_.Add($"{where}: name {p.Name} must be plain text");
            }
        }
        return out_;
    }
}
