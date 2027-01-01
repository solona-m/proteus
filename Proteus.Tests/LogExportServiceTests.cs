using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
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
        Assert.StartsWith(header + nl + "==== Proteus in dalamud.log, the 60 minutes before (0 lines) ====" + nl + nl
                          + "==== Proteus, all levels (2 lines) ====" + nl, text);
        Assert.True(text.IndexOf("==== Proteus, all levels", StringComparison.Ordinal)
                    < text.IndexOf("==== dalamud.log, same window ====", StringComparison.Ordinal));
    }

    private static string ComposeExportOf(string header, IReadOnlyList<string> lines, string slice,
                                          (IReadOnlyList<string> Lines, string? Note)? prior = null)
        => LogExportService.ComposeExport(header, prior ?? ([], null), lines, slice, null, ["Rue Mod"], ["Jane Doe"]);

    // Other plugins log other players' names and messages, which the scrubber can't know: only the wanted sources are kept.
    [Fact]
    public void The_same_window_slice_keeps_only_entries_that_name_no_other_player()
    {
        var text = LogExportService.SliceForPosting(string.Join("\n",
            "the rest of a line cut in half: Ann Other",
            L(3, "VRB", "[Messenger] Have read line: Ann Other@World: hello"),
            "a second line from Ann Other",
            L(3, "WRN", "[Penumbra] Failed to load chara/x.mdl"),
            "   at Penumbra.Somewhere()",
            L(2, "VRB", "[Penumbra] Assigned temporary collection 1a2b to Ann Other (World)."),
            L(2, "INF", "[Penumbra] Post-Processed a file with Mare_Ann Other"),
            L(2, "WRN", "[Penumbra] Removing temporary mod with tag PS_Ann Other_Files"),
            L(2, "ERR", "[Penumbra] Could not use temporary collection Mare_Ann Other"),
            L(2, "DBG", "[Glamourer] [MetaService] Hide Hat triggered for Ann Other."),
            L(2, "INF", "Ann Other, from a line with no source"),
            L(1, "WRN", "[HITCH] Long UiBuilder(Proteus) detected"),
            L(1, "INF", "[PenumbraLike] Ann Other"),
            L(1, "INF", "[Proteus] [Proteus] Recomposite DONE")));
        Assert.DoesNotContain("Ann Other", text);
        foreach (var kept in new[] { "Failed to load chara/x.mdl", "   at Penumbra.Somewhere()", "[HITCH] Long", "Recomposite DONE" })
            Assert.Contains(kept, text);
        Assert.Contains("(10 lines left out", text);
        Assert.Equal("", LogExportService.SliceForPosting(""));
    }

    // ---- copy-logs-prior: the Proteus lines dalamud.log holds from the hour before the press ----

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
        L(90, "INF", "[Proteus] long ago"),
        L(72, "DBG", "[Proteus] still too old"),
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

    // ---- copy-logs-settings: the hour, the old log, and the zip ----

    // [AC-copy-logs-settings-1]
    [Fact]
    public void Prior_window_is_one_hour()
    {
        string inside = L(59, "INF", "[Proteus] in"), outside = L(61, "INF", "[Proteus] out");
        var path = TempLog([outside, inside]);
        try
        {
            var prior = LogExportService.ReadProteusBefore(path, LengthOf(path), Started);
            Assert.Equal([inside], prior.Lines);
            Assert.Contains("the 60 minutes before (1 lines)", ComposeExportOf("h", [], "", (prior.Lines, prior.Note)));
        }
        finally { Delete(path); }
    }

    private static (List<string> Lines, string? Note) WithOld(IEnumerable<string> now, IEnumerable<string>? old, int maxLines = 1000)
    {
        string path = TempLog(now), oldPath = old == null ? path + ".none" : TempLog(old);
        try { return LogExportService.ReadProteusBefore(path, LengthOf(path), Started, maxLines, oldPath: oldPath); }
        finally { Delete(path); Delete(oldPath); }
    }

    // [EDGE-copy-logs-settings-20] [AC-copy-logs-settings-1]
    [Fact]
    public void Lines_from_before_a_restart_are_read_from_the_old_log()
    {
        string tooOld = L(80, "INF", "[Proteus] too old"), a = L(50, "INF", "[Proteus] a"), b = L(40, "INF", "[Proteus] b"),
               c = L(30, "INF", "[Proteus] c"), d = L(20, "INF", "[Proteus] d");
        // The old log is trimmed by size, so it begins in the middle of a line.
        Assert.Equal(([a, b, c, d], "(2 of these are from dalamud.old.log, before the game restarted at 11:30)"),
                     Flat(WithOld([c, d], ["g] cut first line", tooOld, a, b])), PriorEqual);
        Assert.Equal(([a, b, c, d], "(2 of these are from dalamud.old.log, before the game restarted at 11:30; it goes back only to 11:10)"),
                     Flat(WithOld([c, d], ["g] cut first line", a, b])), PriorEqual);
        // One cap over both files, and one count of what it dropped.
        Assert.Equal(([b, c, d], "(1 of these are from dalamud.old.log, before the game restarted at 11:30) (… 1 earlier Proteus lines dropped)"),
                     Flat(WithOld([c, d], [tooOld, a, b], maxLines: 3)), PriorEqual);
        Assert.Equal(([d], "(0 of these are from dalamud.old.log, before the game restarted at 11:30) (… 2 earlier Proteus lines dropped)"),
                     Flat(WithOld([c, d], [tooOld, b], maxLines: 1)), PriorEqual);
        // The log itself reaches back past the window: the old one is not asked.
        Assert.Equal(([c, d], null), Flat(WithOld([tooOld, c, d], [a, b])), PriorEqual);
    }

    private static (string[] Lines, string? Note) Flat((List<string> Lines, string? Note) p) => ([.. p.Lines], p.Note);

    private static bool PriorEqual((string[] Lines, string? Note) x, (string[] Lines, string? Note) y)
        => x.Lines.SequenceEqual(y.Lines) && x.Note == y.Note;

    // [EDGE-copy-logs-settings-21]
    [Fact]
    public void No_usable_old_log_is_one_note()
    {
        string c = L(30, "INF", "[Proteus] c");
        const string note = "(dalamud.log begins at 11:30; nothing earlier was found)";
        foreach (var old in new IEnumerable<string>?[]
                 {
                     null, [L(3 * 24 * 60, "INF", "[Proteus] stale")], ["no times here"], [L(40, "INF", "[Other] not ours")], [L(90, "INF", "[Proteus] before the hour")],
                 })
            Assert.Equal(([c], note), Flat(WithOld([c], old)), PriorEqual);

        string path = TempLog([c]), locked = TempLog([L(40, "INF", "[Proteus] locked away")]);
        try
        {
            using var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Equal(([c], note), Flat(LogExportService.ReadProteusBefore(path, LengthOf(path), Started, oldPath: locked)), PriorEqual);
        }
        finally { Delete(path); Delete(locked); }
    }

    private static LogExportService Bare()
        => new(null!, null!, null!, null!, Path.GetTempPath(), () => throw new InvalidOperationException(), null!, null!);

    // [EDGE-copy-logs-settings-18]
    [Fact]
    public async Task A_second_export_joins_the_running_one()
    {
        var service = Bare();
        int runs = 0;
        var open = new TaskCompletionSource<string>();
        Task<string> Run() { Interlocked.Increment(ref runs); return open.Task; }

        var first = service.JoinOrStart(Run);
        var joined = new Task<string>[8];
        Parallel.For(0, joined.Length, i => joined[i] = service.JoinOrStart(Run));
        Assert.All(joined, t => Assert.Same(first, t));
        Assert.Same(first, service.JoinOrStart(Run));
        open.SetResult("a.zip");
        Assert.Equal("a.zip", await first);
        Assert.Equal(1, runs);

        var failing = service.JoinOrStart(() => throw new IOException("full"));
        await Assert.ThrowsAsync<IOException>(() => failing);
        Assert.Equal("b.zip", await service.JoinOrStart(() => Task.FromResult("b.zip")));
    }

    // [EDGE-copy-logs-settings-27] [AC-copy-logs-settings-8] [AC-copy-logs-settings-6]
    [Fact]
    public void The_header_says_what_is_beside_the_log_and_what_is_missing()
    {
        var whole = LogExportService.ContentsHeader(true, null, namesRead: true);
        Assert.Contains("Settings:   settings.txt, as they were when the button was pressed", whole);
        Assert.Contains("Screenshot: screenshot.png, taken when the button was pressed", whole);
        Assert.DoesNotContain("Names:", whole);
        var less = LogExportService.ContentsHeader(false, "the game was minimised", namesRead: false);
        Assert.Contains("Screenshot: none (the game was minimised)", less);
        Assert.Contains("Names:      could not be read", less);
    }

    // [AC-copy-logs-settings-6] [AC-copy-logs-settings-7]
    [Fact]
    public void Both_texts_are_scrubbed_with_the_same_names()
    {
        var nl = Environment.NewLine;
        const string leak = @"Jane Doe in Rue Mod at C:\Users\jane\x";
        string[] collections = ["Rue Mod"], characters = ["Jane Doe"];
        var log = LogExportService.ComposeExport("h" + nl, ([], null), [leak], "", @"C:\Users\jane", collections, characters);
        var settings = LogExportService.ComposeSettings("Build: 1" + nl, leak, @"C:\Users\jane", collections, characters);
        foreach (var text in new[] { log, settings })
        {
            Assert.DoesNotContain("Jane Doe", text);
            Assert.DoesNotContain("Rue Mod", text);
            Assert.DoesNotContain(@"\jane\", text);
        }
        Assert.StartsWith("Proteus settings" + nl + "Build: 1" + nl + nl, settings);
    }

    // [AC-copy-logs-settings-11]
    [Fact]
    public void The_zip_holds_the_log_the_settings_and_the_picture()
    {
        byte[] png = [1, 2, 3];
        using (var zip = new ZipArchive(new MemoryStream(LogExportService.ZipBytes("the log ✓", "the settings", png))))
        {
            Assert.Equal(["proteus-log.txt", "settings.txt", "screenshot.png"], zip.Entries.Select(e => e.FullName));
            Assert.Equal("", zip.Comment);
            Assert.Equal("the log ✓", Text(zip.Entries[0]));
            Assert.Equal("the settings", Text(zip.Entries[1]));
            using var ms = new MemoryStream();
            using (var s = zip.Entries[2].Open()) s.CopyTo(ms);
            Assert.Equal(png, ms.ToArray());
        }
        using var two = new ZipArchive(new MemoryStream(LogExportService.ZipBytes("a", "b", null)));
        Assert.Equal(["proteus-log.txt", "settings.txt"], two.Entries.Select(e => e.FullName));

        static string Text(ZipArchiveEntry e)
        {
            using var r = new StreamReader(e.Open(), Encoding.UTF8);
            return r.ReadToEnd();
        }
    }

    // [EDGE-copy-logs-settings-35]
    [Fact]
    public void A_failed_write_leaves_nothing_behind()
    {
        var dir = Directory.CreateTempSubdirectory("proteus-zip-").FullName;
        try
        {
            var target = Path.Combine(dir, "Proteus-log-x.zip");
            Directory.CreateDirectory(target);   // the write cannot replace a folder
            Assert.ThrowsAny<Exception>(() => PenumbraModMeta.AtomicWrite(target, LogExportService.ZipBytes("a", "b", null), maxRetries: 0));
            Assert.Equal([target], Directory.GetFileSystemEntries(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    // [AC-copy-logs-prior-1]
    [Fact]
    public void ComposeExportPutsPriorSectionBeforeTheTrace()
    {
        var nl = Environment.NewLine;
        var header = "Proteus log" + nl;
        string a = L(3, "INF", "[Proteus] one"), b = L(2, "INF", "[Proteus] two");
        var text = ComposeExportOf(header, ["[Proteus] traced"], "slice", ([a, b], null));

        Assert.StartsWith(header + nl + "==== Proteus in dalamud.log, the 60 minutes before (2 lines) ====" + nl
                          + a + nl + b + nl + nl + "==== Proteus, all levels (1 lines) ====" + nl, text);
        int prior = text.IndexOf("==== Proteus in dalamud.log", StringComparison.Ordinal);
        int all = text.IndexOf("==== Proteus, all levels", StringComparison.Ordinal);
        int slice = text.IndexOf("==== dalamud.log, same window ====", StringComparison.Ordinal);
        Assert.True(prior < all && all < slice);

        // A note is not counted as a line.
        var noted = ComposeExportOf(header, [], "", ([a, b], "(… 4 earlier Proteus lines dropped)"));
        Assert.Contains("the 60 minutes before (2 lines) ====" + nl + "(… 4 earlier Proteus lines dropped)" + nl + a, noted);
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
        var justBefore = L(60 + 1.0 / 60_000, "INF", "[Proteus] 1 ms too early");
        var atSince = L(60, "INF", "[Proteus] exactly at the start");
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
            lines.Add(L(120 - i * 0.36, i % 3 == 0 ? "INF" : "DBG", (i % 2 == 0 ? "[Proteus] " : "[Other] ") + new string('x', i % 37)));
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
        Assert.Contains("the 60 minutes before (0 lines) ====" + Environment.NewLine + "(not found at", text);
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
            Assert.Contains("the 60 minutes before (0 lines) ====" + nl + nl + "==== Proteus, all levels (1 lines) ====" + nl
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
            // Past the tag: a line cut inside its timestamp or tag is not yet recognisable, and is left out of both.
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
        // 9 minutes before at -04:00 is still 9 minutes before; 61 minutes before at UTC is still too early.
        string inside = L(9, "INF", "[Proteus] in", TimeSpan.FromHours(-4)), outside = L(61, "INF", "[Proteus] out", TimeSpan.Zero);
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
            Assert.Contains("the 60 minutes before (3 lines) ====", ComposeExportOf("h", [], "", (prior.Lines, prior.Note)));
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
