using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Proteus.Services;

namespace Proteus.Refit;

/// <summary>
/// <c>--stains --game &lt;FFXIV game\sqpack&gt; --out &lt;stains.json&gt;</c>: the game's Stain sheet in en/ja/de/fr, read
/// with Lumina from the owner's install, as solona.art's <c>data/stains.json</c> (<see cref="StainList"/>). A dev tool,
/// run once and its output committed to solona-art. Exit 0: written, <c>stains: N written</c> on stdout. Exit 1: the game
/// can't be opened, a language sheet is missing or a name is refused (stderr gives the id and language only); an existing
/// <c>--out</c> is never touched.
/// </summary>
internal static class StainsCommand
{
    internal static int Run(Dictionary<string, string> opts, Func<Dictionary<string, string>, string, string> required,
                            TextWriter stdout, TextWriter stderr, Func<string, IReadOnlyList<StainRow>>? read = null)
    {
        string game = required(opts, "game");
        string output = required(opts, "out");
        foreach (var key in opts.Keys)
            if (key is not ("stains" or "game" or "out"))
                throw new Program.UsageException($"--{key} is not a --stains option.");
        byte[] bytes;
        try
        {
            bytes = StainList.Build((read ?? ReadSheet)(game));
        }
        catch (StainProblem problem)
        {
            stderr.WriteLine("error: " + problem.Message + "; nothing was written.");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                      or InvalidOperationException)
        {
            stderr.WriteLine("error: the game could not be read (" + ex.GetType().Name + "); nothing was written.");
            return 1;
        }
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(output));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            PenumbraModMeta.AtomicWrite(output, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                      or NotSupportedException)
        {
            stderr.WriteLine("error: --out could not be written (" + ex.GetType().Name + "); nothing was written.");
            return 1;
        }
        using (var doc = JsonDocument.Parse(bytes)) stdout.WriteLine($"stains: {doc.RootElement.GetArrayLength()} written");
        return 0;
    }

    /// <summary>The English sheet's rows, each with its names from the four language sheets.</summary>
    private static IReadOnlyList<StainRow> ReadSheet(string game)
    {
        if (!Directory.Exists(game)) throw new DirectoryNotFoundException("no game folder");
        var data = new Lumina.GameData(game);
        Lumina.Excel.ExcelSheet<Lumina.Excel.Sheets.Stain> Sheet(Lumina.Data.Language language, string lang)
        {
            // Lumina reports a sheet it can't open in its own ways (null, an unsupported-language or missing-sheet
            // exception): every one is "no sheet", so stderr carries the language only, never an exception dump.
            try
            {
                return data.GetExcelSheet<Lumina.Excel.Sheets.Stain>(language) ?? throw new StainProblem(0, lang, "no sheet");
            }
            catch (Exception ex) when (ex is not StainProblem)
            {
                throw new StainProblem(0, lang, "no sheet");
            }
        }
        var en = Sheet(Lumina.Data.Language.English, "en");
        var others = new (string Lang, Lumina.Excel.ExcelSheet<Lumina.Excel.Sheets.Stain> Sheet)[]
        {
            ("ja", Sheet(Lumina.Data.Language.Japanese, "ja")),
            ("de", Sheet(Lumina.Data.Language.German, "de")),
            ("fr", Sheet(Lumina.Data.Language.French, "fr")),
        };
        var rows = new List<StainRow>();
        foreach (var s in en)
        {
            var names = new Dictionary<string, string?>(StringComparer.Ordinal) { ["en"] = s.Name.ExtractText() };
            foreach (var (lang, sheet) in others)
                names[lang] = sheet.GetRowOrDefault(s.RowId) is { } o ? o.Name.ExtractText() : null;
            rows.Add(new StainRow(s.RowId, s.Shade, s.SubOrder, s.Color, names));
        }
        return rows;
    }
}
