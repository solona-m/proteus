using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Copy Logs writes a file meant to be posted: the whole of it — header, Proteus lines and the dalamud.log slice — is
/// scrubbed of the Windows user name, the character's name and every collection's, and reading the names never hangs it.
/// </summary>
public class LogExportServiceTests
{
    // [AC-mod-path-containment-7][EDGE-mod-path-containment-27]
    [Fact]
    public void ComposeExportBuildsTheFileAndScrubsEverySection()
    {
        var header = "Proteus log\r\nRefresh:   done\r\n".Replace("\r\n", Environment.NewLine);
        var text = ComposeExportOf(header, ["[Proteus] drew Jane Doe", "[Proteus] collection Rue Mod"],
                                   @"Penumbra: Jane Doe in Rue Mod from C:\Users\jane\AppData");

        Assert.DoesNotContain("Jane Doe", text);
        Assert.DoesNotContain("Rue Mod", text);
        Assert.DoesNotContain(@"\jane\", text);
        Assert.Contains("[Proteus] drew <CHARACTER>", text);
        Assert.Contains(@"Penumbra: <CHARACTER> in <COLLECTION> from C:\Users\<USER>\AppData", text);
        var nl = Environment.NewLine;
        Assert.StartsWith(header + nl + "==== Proteus in dalamud.log, the 10 minutes before (0 lines) ====" + nl + nl
                          + "==== Proteus, all levels (2 lines) ====" + nl, text);
        Assert.True(text.IndexOf("==== Proteus, all levels", StringComparison.Ordinal)
                    < text.IndexOf("==== dalamud.log, same window ====", StringComparison.Ordinal));
    }

    private static string ComposeExportOf(string header, IReadOnlyList<string> lines, string slice,
                                          (IReadOnlyList<string> Lines, string? Note)? prior = null)
        => LogExportService.ComposeExport(header, prior ?? ([], null), lines, slice, null, ["Rue Mod"], ["Jane Doe"]);

    // ---- copy-logs-prior: the Proteus lines dalamud.log holds from the 10 minutes before the press ----

    private static readonly DateTimeOffset Started = new(2026, 12, 10, 12, 0, 0, TimeSpan.FromHours(-5));
    private static readonly DateTimeOffset Since = Started - LogExportService.PriorWindow;

    /// A dalamud.log line timestamped <paramref name="minutesBefore"/> before <see cref="Started"/>.
    private static string L(double minutesBefore, string level, string rest, TimeSpan? offset = null)
    {
        var at = (Started - TimeSpan.FromMinutes(minutesBefore)).ToOffset(offset ?? Started.Offset);
        return $"{at.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture)} [{level}] {rest}";
    }

    private static string TempLog(IEnumerable<string> lines, string newline = "\n", bool bom = false)
    {
        var path = Path.Combine(Path.GetTempPath(), "proteus-dalamudlog-" + Guid.NewGuid().ToString("N") + ".log");
        var text = string.Join(newline, lines) + newline;
        File.WriteAllBytes(path, [.. (bom ? Encoding.UTF8.GetPreamble() : []), .. Encoding.UTF8.GetBytes(text)]);
        return path;
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); } catch (IOException) { }
    }

    /// A mixed log: old Proteus, other plugins with continuation text, Proteus with a stack trace, Dalamud's own.
    private static readonly string[] Mixed =
    [
        L(30, "INF", "[Proteus] long ago"),
        L(12, "DBG", "[Proteus] still too old"),
        "   at Old.Trace()",
        L(9, "INF", "[MareSempiterne] User online, Message = Some Player is now online"),
        L(8, "VRB", "[Messenger] Message parts: "),
        "- private chat text",
        L(7, "INF", "[Proteus] [Proteus] character redrawn"),
        L(6, "ERR", "[Proteus] composite failed"),
        "System.InvalidOperationException: boom",
        "   at Proteus.Services.CompositorService.Run()",
        L(5, "DBG", "[ServiceManager] Service<X>: Provided"),
        L(4, "ERR", "[OtherPlugin] threw"),
        "   at Other.Trace()",
        L(1, "DBG", "[Proteus] character freeze: released"),
    ];

    private static readonly string[] MixedKept =
    [
        L(7, "INF", "[Proteus] [Proteus] character redrawn"),
        L(6, "ERR", "[Proteus] composite failed"),
        "System.InvalidOperationException: boom",
        "   at Proteus.Services.CompositorService.Run()",
        L(1, "DBG", "[Proteus] character freeze: released"),
    ];

    private static long LengthOf(string path) => new FileInfo(path).Length;

    // [AC-copy-logs-prior-1]
    [Fact]
    public void ComposeExportPutsPriorSectionBeforeTheTrace()
    {
        var nl = Environment.NewLine;
        var header = "Proteus log" + nl;
        string a = L(3, "INF", "[Proteus] one"), b = L(2, "INF", "[Proteus] two");
        var text = ComposeExportOf(header, ["[Proteus] traced"], "slice", ([a, b], null));

        Assert.StartsWith(header + nl + "==== Proteus in dalamud.log, the 10 minutes before (2 lines) ====" + nl
                          + a + nl + b + nl + nl + "==== Proteus, all levels (1 lines) ====" + nl, text);
        int prior = text.IndexOf("==== Proteus in dalamud.log", StringComparison.Ordinal);
        int all = text.IndexOf("==== Proteus, all levels", StringComparison.Ordinal);
        int slice = text.IndexOf("==== dalamud.log, same window ====", StringComparison.Ordinal);
        Assert.True(prior < all && all < slice);

        // A note is not counted as a line.
        var noted = ComposeExportOf(header, [], "", ([a, b], "(… 4 earlier Proteus lines dropped)"));
        Assert.Contains("the 10 minutes before (2 lines) ====" + nl + "(… 4 earlier Proteus lines dropped)" + nl + a, noted);
    }

    // [AC-copy-logs-prior-2]
    [Fact]
    public void ReadProteusBeforeKeepsProteusEntriesVerbatimInOrder()
    {
        var path = TempLog(Mixed);
        try
        {
            var (lines, note) = LogExportService.ReadProteusBefore(path, LengthOf(path), Started);
            Assert.Null(note);
            Assert.Equal(MixedKept, lines);
        }
        finally { Delete(path); }
    }

    // [AC-copy-logs-prior-3][EDGE-copy-logs-prior-1]
    [Fact]
    public void ProteusLinesSinceDropsOtherPluginsAndTheirContinuations()
    {
        var kept = LogExportService.ProteusLinesSince(Mixed, Since);
        var all = string.Join("\n", kept);
        Assert.DoesNotContain("MareSempiterne", all);
        Assert.DoesNotContain("Some Player", all);
        Assert.DoesNotContain("Messenger", all);
        Assert.DoesNotContain("private chat text", all);
        Assert.DoesNotContain("ServiceManager", all);
        Assert.DoesNotContain("Other", all);
        Assert.Equal(MixedKept, kept);
    }

    // [EDGE-copy-logs-prior-2]
    [Fact]
    public void ProteusLinesSinceKeepsWholeMultiLineEntryOnlyForProteus()
    {
        var kept = LogExportService.ProteusLinesSince(
        [
            L(3, "ERR", "[Proteus] failed"), "Exception: a", "   at P.A()", "",
            L(2, "ERR", "[Other] failed"), "Exception: b", "   at O.B()",
        ], Since);
        Assert.Equal([L(3, "ERR", "[Proteus] failed"), "Exception: a", "   at P.A()", ""], kept);
    }

    // [AC-copy-logs-prior-3][EDGE-copy-logs-prior-3]
    [Fact]
    public void ProteusLinesSinceWindowBoundaryIsInclusive()
    {
        var justBefore = L(10 + 1.0 / 60_000, "INF", "[Proteus] 1 ms too early");
        var atSince = L(10, "INF", "[Proteus] exactly at the start");
        var kept = LogExportService.ProteusLinesSince([justBefore, "   continuation of too early", atSince], Since);
        Assert.Equal([atSince], kept);
    }

    // [EDGE-copy-logs-prior-4]
    [Theory]
    [InlineData(1)]     // clamped to Overlap + 1
    [InlineData(33)]
    [InlineData(40)]
    [InlineData(47)]
    [InlineData(64)]
    public void WindowStartFindsBoundaryAcrossChunks(int chunk)
    {
        var lines = new List<string>();
        for (int i = 0; i < 300; i++)
        {
            lines.Add(L(20 - i * 0.06, i % 3 == 0 ? "INF" : "DBG", (i % 2 == 0 ? "[Proteus] " : "[Other] ") + new string('x', i % 37)));
            if (i % 7 == 0) lines.Add("   at Trace" + i);
        }
        var bytes = Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n");
        using var ms = new MemoryStream(bytes);

        var start = LogExportService.WindowStart(ms, bytes.Length, Since, Started, chunk);

        Assert.NotNull(start);
        long s = start!.Value;
        Assert.True(s == 0 || bytes[s - 1] == (byte)'\n', "not a line start");
        var before = Encoding.UTF8.GetString(bytes, 0, (int)s);
        var after = Encoding.UTF8.GetString(bytes, (int)s, bytes.Length - (int)s);
        Assert.Empty(LogExportService.ProteusLinesSince(before.Split('\n'), Since));
        Assert.Equal(LogExportService.ProteusLinesSince(lines, Since),
                     LogExportService.ProteusLinesSince(after.TrimEnd('\n').Split('\n'), Since));
        Assert.True(LogExportService.ProteusLinesSince(lines, Since).Count > 50);

        var path = TempLog(lines);
        try
        {
            Assert.Equal(LogExportService.ReadProteusBefore(path, LengthOf(path), Started).Lines,
                         LogExportService.ReadProteusBefore(path, LengthOf(path), Started, chunk: chunk).Lines);
        }
        finally { Delete(path); }
    }

    // [EDGE-copy-logs-prior-5]
    [Fact]
    public void ReadProteusBeforeLogYoungerThanWindowStartsAtZero()
    {
        var path = TempLog(["   ownerless continuation", L(5, "INF", "[Proteus] a"), L(4, "INF", "[Proteus] b")]);
        try
        {
            var (lines, note) = LogExportService.ReadProteusBefore(path, LengthOf(path), Started);
            Assert.Null(note);
            Assert.Equal([L(5, "INF", "[Proteus] a"), L(4, "INF", "[Proteus] b")], lines);
        }
        finally { Delete(path); }
    }

    // [AC-copy-logs-prior-5][EDGE-copy-logs-prior-6]
    [Fact]
    public void ReadProteusBeforeMissingLogGivesNote()
    {
        var prior = LogExportService.ReadProteusBefore(@"Z:\nowhere\dalamud.log", null, Started);
        Assert.Empty(prior.Lines);
        Assert.StartsWith("(not found at", prior.Note);

        var text = ComposeExportOf("h" + Environment.NewLine, [], "", (prior.Lines, prior.Note));
        Assert.Contains("the 10 minutes before (0 lines) ====" + Environment.NewLine + "(not found at", text);
    }

    // [AC-copy-logs-prior-5][EDGE-copy-logs-prior-7]
    [Fact]
    public void ReadProteusBeforeUnreadableLogGivesNoteAndNeverThrows()
    {
        var missing = Path.Combine(Path.GetTempPath(), "proteus-no-such-" + Guid.NewGuid().ToString("N"), "dalamud.log");
        var (lines, note) = LogExportService.ReadProteusBefore(missing, 1234, Started);
        Assert.Empty(lines);
        Assert.StartsWith("(could not read", note);
    }

    // [AC-copy-logs-prior-5][EDGE-copy-logs-prior-8]
    [Fact]
    public void ComposeExportWithNoPriorLinesShowsZero()
    {
        var path = TempLog([L(3, "INF", "[Other] only others"), L(2, "DBG", "[Dalamud] too")]);
        try
        {
            var prior = LogExportService.ReadProteusBefore(path, LengthOf(path), Started);
            Assert.Empty(prior.Lines);
            Assert.Null(prior.Note);
            var nl = Environment.NewLine;
            var text = ComposeExportOf("h" + nl, ["[Proteus] traced"], "slice", (prior.Lines, prior.Note));
            Assert.Contains("the 10 minutes before (0 lines) ====" + nl + nl + "==== Proteus, all levels (1 lines) ====" + nl
                            + "[Proteus] traced", text);
            Assert.Contains("==== dalamud.log, same window ====" + nl + "slice", text);
        }
        finally { Delete(path); }
    }

    // [AC-copy-logs-prior-6][EDGE-copy-logs-prior-9]
    [Fact]
    public void ReadProteusBeforeStopsAtEndOffset()
    {
        var cut = L(2, "INF", "[Proteus] this line is cut by a flush");
        var after = L(1, "INF", "[Proteus] written after the press");
        var path = TempLog([L(3, "INF", "[Proteus] whole"), cut, after]);
        try
        {
            var all = File.ReadAllText(path);
            // Past the tag: a line cut inside its timestamp or tag is not yet recognisable, and shows up whole-ish in the slice.
            long end = Encoding.UTF8.GetByteCount(all[..(all.IndexOf(cut, StringComparison.Ordinal) + 55)]);

            var (lines, note) = LogExportService.ReadProteusBefore(path, end, Started);

            Assert.Null(note);
            Assert.Equal([L(3, "INF", "[Proteus] whole"), cut[..55]], lines);
            var slice = Encoding.UTF8.GetString(File.ReadAllBytes(path)[(int)end..]);
            var sliceLines = slice.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.DoesNotContain(after, lines);
            Assert.Empty(lines.Intersect(sliceLines));
            Assert.Equal(cut, lines[^1] + sliceLines[0]);
        }
        finally { Delete(path); }
    }

    // [EDGE-copy-logs-prior-10] [AC-copy-logs-prior-6] A log shorter than the length read before rolled over in between: the
    // slice takes all of the new file, so this section lists none of it rather than every line twice.
    [Fact]
    public void ReadProteusBeforeRolledOverLogGivesNote()
    {
        var path = TempLog(Mixed);
        try
        {
            var (lines, note) = LogExportService.ReadProteusBefore(path, LengthOf(path) + 1000, Started);
            Assert.Empty(lines);
            Assert.Equal("(dalamud.log rolled over)", note);
        }
        finally { Delete(path); }
    }

    // [EDGE-copy-logs-prior-11]
    [Fact]
    public void ProteusLinesSinceIgnoresTagLookalikes()
    {
        string doubled = L(3, "INF", "[Proteus] [Proteus] x"), bare = L(2, "INF", "[Proteus]");
        var kept = LogExportService.ProteusLinesSince(
        [
            L(5, "INF", "[ProteusSync] not us"),
            L(4, "INF", "[Other] mentions [Proteus] later"),
            doubled,
            bare,
        ], Since);
        Assert.Equal([doubled, bare], kept);
    }

    // [EDGE-copy-logs-prior-12]
    [Fact]
    public void ProteusLinesSinceComparesInstantsAcrossOffsets()
    {
        // 9 minutes before at -04:00 is still 9 minutes before; 11 minutes before at UTC is still too early.
        string inside = L(9, "INF", "[Proteus] in", TimeSpan.FromHours(-4)), outside = L(11, "INF", "[Proteus] out", TimeSpan.Zero);
        Assert.Equal([inside], LogExportService.ProteusLinesSince([outside, inside], Since.ToUniversalTime()));
    }

    // [AC-copy-logs-prior-4][EDGE-copy-logs-prior-13]
    [Fact]
    public void ComposeExportScrubsPriorSection()
    {
        var text = LogExportService.ComposeExport("h" + Environment.NewLine,
            ([L(3, "INF", "[Proteus] drew Jane Doe in Rue Mod"), L(2, "INF", @"[Proteus] read C:\Users\jane\AppData\x")], null),
            [], "", @"C:\Users\jane", ["Rue Mod"], ["Jane Doe"]);
        Assert.DoesNotContain("Jane Doe", text);
        Assert.DoesNotContain("Rue Mod", text);
        Assert.DoesNotContain(@"\jane\", text);
        Assert.Contains("[Proteus] drew <CHARACTER> in <COLLECTION>", text);
        Assert.Contains(@"C:\Users\<USER>\AppData\x", text);
    }

    // [EDGE-copy-logs-prior-14]
    [Fact]
    public void ProteusLinesSinceTreatsUnparsableTimestampAsContinuation()
    {
        const string bad = "2026-13-45 99:99:99.999 -05:00 [INF] [Proteus] x";
        string kept = L(3, "INF", "[Proteus] kept"), dropped = L(2, "INF", "[Other] dropped");
        Assert.Equal([kept, bad], LogExportService.ProteusLinesSince([kept, bad, dropped, bad], Since));
    }

    // [EDGE-copy-logs-prior-15]
    [Fact]
    public void ReadProteusBeforeCapsAtNewestLines()
    {
        var five = Enumerable.Range(1, 5).Select(i => L(6 - i, "INF", "[Proteus] line " + i)).ToArray();
        var path = TempLog(five);
        try
        {
            var prior = LogExportService.ReadProteusBefore(path, LengthOf(path), Started, maxLines: 3);
            Assert.Equal(five[2..], prior.Lines);
            Assert.Equal("(… 2 earlier Proteus lines dropped)", prior.Note);
            Assert.Contains("the 10 minutes before (3 lines) ====", ComposeExportOf("h", [], "", (prior.Lines, prior.Note)));
        }
        finally { Delete(path); }
    }

    // [AC-copy-logs-prior-5][EDGE-copy-logs-prior-16]
    [Theory]
    [InlineData(3 * 24 * 60.0)]     // three days before the press
    [InlineData(-2 * 24 * 60.0)]    // two days after it (a calendar that writes another year, a clock gone wrong)
    public void ReadProteusBeforeRefusesImplausibleTimestamps(double minutesBefore)
    {
        var path = TempLog([L(minutesBefore + 1, "INF", "[Proteus] a"), L(minutesBefore, "INF", "[Proteus] b")]);
        try
        {
            var (lines, note) = LogExportService.ReadProteusBefore(path, LengthOf(path), Started);
            Assert.Empty(lines);
            Assert.Equal("(dalamud.log timestamps not readable)", note);
        }
        finally { Delete(path); }
    }

    // [AC-copy-logs-prior-5][EDGE-copy-logs-prior-16]
    [Fact]
    public void ReadProteusBeforeNoParseableTimestampOrEmptyFile()
    {
        var path = TempLog(["2569-12-10 nonsense [Proteus] x", "no timestamps here"]);
        var empty = TempLog([], "");
        try
        {
            var (lines, note) = LogExportService.ReadProteusBefore(path, LengthOf(path), Started);
            Assert.Empty(lines);
            Assert.Equal("(dalamud.log timestamps not readable)", note);

            Assert.Equal(0, LengthOf(empty));
            var none = LogExportService.ReadProteusBefore(empty, 0, Started);
            Assert.Empty(none.Lines);
            Assert.Null(none.Note);
        }
        finally
        {
            Delete(path);
            Delete(empty);
        }
    }

    // [EDGE-copy-logs-prior-17]
    [Fact]
    public void ReadProteusBeforeHandlesCrLfLfAndBom()
    {
        // Only in-window lines (in time order), so the read starts at offset 0, where a BOM sits.
        string[] log = [L(9.5, "INF", "[Proteus] first, right after any BOM"), .. Mixed[3..]];
        string[] expected = [L(9.5, "INF", "[Proteus] first, right after any BOM"), .. MixedKept];
        foreach (var (newline, bom) in new[] { ("\n", false), ("\r\n", false), ("\r\n", true), ("\n", true) })
        {
            var path = TempLog(log, newline, bom);
            try
            {
                foreach (var chunk in new[] { 33, 64 * 1024 })
                {
                    var (lines, note) = LogExportService.ReadProteusBefore(path, LengthOf(path), Started, chunk: chunk);
                    Assert.Null(note);
                    Assert.Equal(expected, lines);
                    Assert.DoesNotContain(lines, l => l.EndsWith('\r'));
                }
            }
            finally { Delete(path); }
        }
    }

    // [EDGE-copy-logs-prior-17] A BOM before the only entry: the backward scan must read its timestamp past the BOM, or it
    // finds no timestamp at all and calls the log unreadable.
    [Fact]
    public void ReadProteusBeforeBomBeforeTheOnlyEntry()
    {
        foreach (var newline in new[] { "\n", "\r\n" })
        {
            var path = TempLog([L(3, "ERR", "[Proteus] only"), "   at X()"], newline, bom: true);
            try
            {
                foreach (var chunk in new[] { 33, 64 * 1024 })
                {
                    var (lines, note) = LogExportService.ReadProteusBefore(path, LengthOf(path), Started, chunk: chunk);
                    Assert.Null(note);
                    Assert.Equal([L(3, "ERR", "[Proteus] only"), "   at X()"], lines);
                }
            }
            finally { Delete(path); }
        }
    }

    // [AC-copy-logs-prior-2][AC-copy-logs-prior-3] The real dalamud.log, read where it exists. It holds other people's
    // names and private chat, so the failure messages give counts and indexes only, never a line.
    [LocalDataFact(LocalData.DalamudLog)]
    public void ReadProteusBeforeOnTheLiveDalamudLog()
    {
        var path = LocalData.Path(LocalData.DalamudLog);
        byte[] bytes;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            bytes = new byte[fs.Length];   // snapshot: lines written while the test runs are not compared
            fs.ReadExactly(bytes);
        }
        long end = bytes.Length;
        var all = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF').Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (all.Count > 0 && all[^1].Length == 0) all.RemoveAt(all.Count - 1);

        // The independent count: a timestamp is its first 30 characters; the tag sits right after the 5-character level.
        DateTimeOffset? Stamp(string l) => l.Length >= 30 && DateTimeOffset.TryParseExact(l[..30], "yyyy-MM-dd HH:mm:ss.fff zzz",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) && l.Length >= 37 && l[30] == ' ' && l[31] == '['
            && l[35] == ']' && l[36] == ' ' ? at : null;
        bool Tagged(string l) => l.Length >= 46 && l.AsSpan(37).StartsWith("[Proteus]") && (l.Length == 46 || l[46] == ' ');
        // Proves the tag sits where both counts look for it: a moved tag would make both 0 and pass on nothing.
        Assert.True(all.Any(l => Stamp(l) != null && Tagged(l)), "no [Proteus] entry anywhere in dalamud.log");
        var newest = all.Select(Stamp).LastOrDefault(s => s != null);
        Assert.True(newest != null, "no timestamp in dalamud.log");
        var started = newest!.Value + TimeSpan.FromMilliseconds(1);
        var since = started - LogExportService.PriorWindow;
        int expected = 0;
        bool keeping = false;
        foreach (var l in all)
        {
            if (Stamp(l) is { } at) keeping = at >= since && Tagged(l);
            if (keeping) expected++;
        }

        var (lines, note) = LogExportService.ReadProteusBefore(path, end, started);

        Assert.True(note == null, "a note came back");
        Assert.True(lines.Count == Math.Min(expected, LogExportService.PriorMaxLines),
                    $"{lines.Count} lines read, {expected} counted independently");
        if (lines.Count == 0) return;
        Assert.True(Stamp(lines[0]) != null, "the first line has no timestamp");
        for (int i = 0; i < lines.Count; i++)
            if (Stamp(lines[i]) is { } at)
                Assert.True(Tagged(lines[i]) && at >= since, $"line {i} is not a Proteus entry in the window");
    }

    // [AC-mod-path-containment-7][EDGE-mod-path-containment-28]
    [Fact]
    public async Task GatherNamesMergesStartAndEndAndToleratesFailure()
    {
        var start = await LogExportService.GatherNamesAsync(
            () => Task.FromResult<(IReadOnlyCollection<string>, string?)>((["Main", "Rue"], "Jane Doe")), null, TimeSpan.FromSeconds(5));
        var end = await LogExportService.GatherNamesAsync(
            () => Task.FromResult<(IReadOnlyCollection<string>, string?)>((["Alt"], "John Roe")), start, TimeSpan.FromSeconds(5));

        Assert.Equal(new HashSet<string> { "Main", "Rue", "Alt" }, end.Collections);
        // A switch mid-capture: both characters are scrubbed, not only the one drawn at the end.
        Assert.Equal(new HashSet<string> { "Jane Doe", "John Roe" }, end.Characters);
        var both = LogExportService.ComposeExport("", ([], null), ["Jane Doe left", "John Roe came"], "", null, end.Collections, end.Characters);
        Assert.DoesNotContain("Jane Doe", both);
        Assert.DoesNotContain("John Roe", both);

        var failed = await LogExportService.GatherNamesAsync(() => throw new InvalidOperationException("no framework"), start, TimeSpan.FromSeconds(5));
        Assert.Equal(start.Collections, failed.Collections);
        Assert.Equal(["Jane Doe"], failed.Characters);

        var faulted = await LogExportService.GatherNamesAsync(
            () => Task.FromException<(IReadOnlyCollection<string>, string?)>(new InvalidOperationException()), start, TimeSpan.FromSeconds(5));
        Assert.Equal(["Jane Doe"], faulted.Characters);

        var empty = await LogExportService.GatherNamesAsync(
            () => Task.FromResult<(IReadOnlyCollection<string>, string?)>(([], null)), null, TimeSpan.FromSeconds(5));
        Assert.Empty(empty.Collections);
        Assert.Empty(empty.Characters);
    }

    // [AC-mod-path-containment-7][EDGE-mod-path-containment-28] A framework thread that never answers costs the timeout,
    // never the export.
    [Fact]
    public async Task GatherNamesTimesOutAndKeepsEarlierNames()
    {
        var never = new TaskCompletionSource<(IReadOnlyCollection<string>, string?)>();
        var earlier = (new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Main" },
                       new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Jane Doe" });
        var clock = Stopwatch.StartNew();

        var names = await LogExportService.GatherNamesAsync(() => never.Task, earlier, TimeSpan.FromMilliseconds(50));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"took {clock.Elapsed}");
        Assert.Equal(["Main"], names.Collections);
        Assert.Equal(["Jane Doe"], names.Characters);
    }

    // [AC-mod-path-containment-7][EDGE-mod-path-containment-28] A read given up on that faults later is observed, never an
    // unobserved task exception.
    [Fact]
    public void AbandonedNamesTaskFaultIsObserved()
    {
        var tag = "late names " + Guid.NewGuid().ToString("N");
        int unobserved = 0;
        void OnUnobserved(object? _, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.InnerException is TimeoutException t && t.Message == tag) Interlocked.Increment(ref unobserved);
        }
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            AbandonThenFault(tag);
            for (int i = 0; i < 5; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.Equal(0, Volatile.Read(ref unobserved));
        }
        finally { TaskScheduler.UnobservedTaskException -= OnUnobserved; }
    }

    /// Everything that could root the abandoned task lives and dies in here, so the finalizer gets to judge it.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void AbandonThenFault(string tag)
    {
        var late = new TaskCompletionSource<(IReadOnlyCollection<string>, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        LogExportService.GatherNamesAsync(() => late.Task, null, TimeSpan.FromMilliseconds(10)).GetAwaiter().GetResult();
        late.SetException(new TimeoutException(tag));
        Thread.Sleep(50);   // any continuation runs
    }
}
