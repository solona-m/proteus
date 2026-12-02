using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Proteus.Refit;

/// <summary>One row of the game's Stain sheet: id, shade and sub-order (the picker's order), colour, a name per language.</summary>
internal sealed record StainRow(uint Id, byte Shade, byte SubOrder, uint Color, IReadOnlyDictionary<string, string?> Names);

/// <summary>A row the list can't hold: its id, language and what is wrong, never the name's text.</summary>
internal sealed class StainProblem(uint id, string lang, string kind) : Exception($"stain {id} ({lang}): {kind}")
{
    public uint Id { get; } = id;
    public string Lang { get; } = lang;
    public string Kind { get; } = kind;
}

/// <summary>
/// solona.art's <c>data/stains.json</c> (solona-art ADR 0004) from the Stain sheet's rows: the game's dyes in shade order
/// as <c>[{"id", "name": {"en", "ja", "de", "fr"}, "rgb": "#rrggbb"}]</c>, the same bytes for the same rows.
/// <list type="bullet">
/// <item>Rows kept: id above 0, a colour, an English name (Glamourer's rule for a real dye); ordered by Shade, SubOrder,
/// id.</item>
/// <item>Names: the soft hyphen (the game's hyphenation hint) removed; refused if a name holds a control, format (bidi
/// controls and zero-width characters among them), line or paragraph separator or lone surrogate, shows nothing, or is
/// missing in a language. That is at least as strict as solona-art's <c>stain_problems</c>, which only adds private
/// words.</item>
/// <item>JSON: two-space indent, <c>\n</c> newlines and a trailing one, UTF-8 without a BOM; only <c>"</c>, <c>\</c> and
/// control characters escaped, so every language's letters (and <c>' &amp; + &lt; &gt;</c>) stay readable in a diff.
/// The site escapes names itself before they reach a page.</item>
/// </list>
/// </summary>
internal static class StainList
{
    public static readonly string[] Languages = ["en", "ja", "de", "fr"];

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed record Entry(uint id, Dictionary<string, string> name, string rgb);

    /// <summary>The file's bytes. Throws <see cref="StainProblem"/> for the first row it can't hold.</summary>
    public static byte[] Build(IEnumerable<StainRow> rows)
    {
        var entries = new List<Entry>();
        foreach (var row in rows.Where(r => r.Id > 0 && (r.Color & 0xFFFFFF) != 0
                                            && !string.IsNullOrEmpty(r.Names.GetValueOrDefault("en")))
                                .OrderBy(r => r.Shade).ThenBy(r => r.SubOrder).ThenBy(r => r.Id))
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var lang in Languages)
            {
                if (row.Names.GetValueOrDefault(lang) is not { } raw) throw new StainProblem(row.Id, lang, "no name");
                // The soft hyphen is a hyphenation hint and the game pads a few names with a trailing space: neither is
                // part of the name.
                string name = raw.Replace("\u00AD", "", StringComparison.Ordinal).Trim();
                if (NameProblem(name) is { } kind) throw new StainProblem(row.Id, lang, kind);
                names[lang] = name;
            }
            entries.Add(new Entry(row.Id, names, $"#{row.Color & 0xFFFFFF:x6}"));
        }
        if (entries.Count == 0) throw new StainProblem(0, "en", "no dyes");
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entries, Json) + "\n");
    }

    /// <summary>Why <paramref name="name"/> isn't plain text, or null when it is.</summary>
    internal static string? NameProblem(string name)
    {
        bool visible = false;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (char.IsHighSurrogate(c) && i + 1 < name.Length && char.IsLowSurrogate(name[i + 1]))
            {
                visible = true;
                i++;
                continue;
            }
            if (char.IsSurrogate(c)) return "lone surrogate";
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                    or UnicodeCategory.ParagraphSeparator)
                return "control or format character";
            if (!char.IsWhiteSpace(c)) visible = true;
        }
        return visible ? null : "nothing visible";
    }
}
