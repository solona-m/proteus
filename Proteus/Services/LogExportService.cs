using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Proteus.Interop;

namespace Proteus.Services;

/// <summary>
/// Copy Logs: runs a full refresh, records everything logged while it runs, and writes that to a file on the
/// desktop. The file carries the Proteus lines dalamud.log holds from the 10 minutes before the press (what led up to
/// the problem), the Proteus lines at every level from the refresh, plus the slice of dalamud.log from the same window,
/// which is where Penumbra's "Failed to load" lines land.
/// </summary>
public sealed class LogExportService
{
    private static readonly TimeSpan RefreshTimeout = TimeSpan.FromSeconds(120);
    // Covers SchedulePostRedrawShellCheck (about 2.4 s of polling), the DONE and timeline lines after ResultChanged,
    // and Dalamud's buffered file writer.
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);
    // How much longer it waits while a write retry, a drawn re-check or a composite is still to finish (#91), so the
    // export catches the retry and drawn-check lines that follow its refresh.
    private static readonly TimeSpan SettleCap = TimeSpan.FromSeconds(20);

    /// <summary>How long one read of the names may take: Copy Logs is pressed when things are stuck, and must never hang
    /// on a framework thread that does not answer.</summary>
    internal static readonly TimeSpan NamesTimeout = TimeSpan.FromSeconds(3);

    private readonly CapturingPluginLog capture;
    private readonly CompositorService compositor;
    private readonly PenumbraBridge penumbra;
    private readonly Configuration config;
    private readonly string dalamudLogPath;
    private readonly Func<Task<(IReadOnlyCollection<string> Collections, string? Character)>> namesNow;

    /// <param name="namesNow">The Penumbra collection names and the logged-in character's name, read on the framework
    /// thread: what the exported file must not contain.</param>
    public LogExportService(CapturingPluginLog capture, CompositorService compositor, PenumbraBridge penumbra,
        Configuration config, string configDirectory,
        Func<Task<(IReadOnlyCollection<string> Collections, string? Character)>> namesNow)
    {
        this.capture = capture;
        this.compositor = compositor;
        this.penumbra = penumbra;
        this.config = config;
        this.namesNow = namesNow;
        // ConfigDirectory is XIVLauncher\pluginConfigs\Proteus; dalamud.log sits in XIVLauncher.
        dalamudLogPath = Path.GetFullPath(Path.Combine(configDirectory, "..", "..", "dalamud.log"));
    }

    /// <summary>
    /// Waits <paramref name="settle"/>, then keeps waiting in short steps while <paramref name="pending"/> holds, for at
    /// most <paramref name="cap"/> more. Returns how long it waited beyond the base.
    /// </summary>
    internal static async Task<TimeSpan> SettleAsync(Func<bool> pending, TimeSpan settle, TimeSpan cap,
                                                    Func<TimeSpan, Task> delay)
    {
        await delay(settle).ConfigureAwait(false);
        var step = TimeSpan.FromMilliseconds(500);
        var extra = TimeSpan.Zero;
        while (extra < cap && pending())
        {
            await delay(step).ConfigureAwait(false);
            extra += step;
        }
        return extra;
    }

    /// <summary>Returns the written file's path. Throws only on a failed write.</summary>
    public async Task<string> ExportAsync()
    {
        var started = DateTime.Now;
        var dalamudStart = DalamudLogLength();
        // Read before the capture starts, ending where the "same window" slice begins, so no line is in both.
        var prior = ReadProteusBefore(dalamudLogPath, dalamudStart, new DateTimeOffset(started));
        // Read at the start and again at the end, so a character or collection switched to mid-capture is scrubbed too.
        var names = await GatherNamesAsync(namesNow, null, NamesTimeout).ConfigureAwait(false);

        capture.BeginCapture();
        string outcome;
        try
        {
            capture.Information("[Proteus] Copy Logs: full refresh starting");
            var (result, notRun) = await compositor.FullRefreshAsync(RefreshTimeout).ConfigureAwait(false);
            outcome = notRun != null ? $"not run ({notRun})"
                : result == null ? $"timed out after {RefreshTimeout.TotalSeconds:F0} s"
                : result.Success ? $"done ({result.OverlayModsUsed} mods, {result.TexturesPatched} textures)"
                : $"FAILED: {result.ErrorMessage}";
            if (notRun == null)
                await SettleAsync(() => compositor.DiagnosticsPending, Settle, SettleCap,
                    t => Task.Delay(t)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            outcome = $"refresh threw: {ex.Message}";
        }
        var lines = capture.EndCapture();
        names = await GatherNamesAsync(namesNow, names, NamesTimeout).ConfigureAwait(false);

        var header = new StringBuilder();
        header.AppendLine("Proteus log");
        header.AppendLine($"Build:     #{Plugin.BuildNumber} ({Plugin.BuildStamp}), v{typeof(Plugin).Assembly.GetName().Version}");
        header.AppendLine($"Captured:  {started:yyyy-MM-dd HH:mm:ss} to {DateTime.Now:HH:mm:ss}");
        header.AppendLine($"Enabled:   {config.PluginEnabled}   Auto redraw: {config.AutoRedraw}"
                    + (compositor.AutoRedrawOn != config.AutoRedraw ? $" (effective {compositor.AutoRedrawOn}, test harness override)" : "")
                    + $"   Penumbra: {(penumbra.IsAvailable ? "available" : "unavailable")}");
        header.AppendLine($"Refresh:   {outcome}");

        var dir = DesktopFolder.Path() ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var path = Path.Combine(dir, $"Proteus-log-{started:yyyyMMdd-HHmmss}.txt");
        var text = ComposeExport(header.ToString(), prior, lines, DalamudLogSince(dalamudStart),
                                 Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), names.Collections, names.Characters);
        await File.WriteAllTextAsync(path, text).ConfigureAwait(false);
        return path;
    }

    /// <summary>
    /// The whole exported file: <paramref name="header"/>, the Proteus lines dalamud.log holds from the
    /// <see cref="PriorWindow"/> before the press, the captured Proteus lines and the dalamud.log slice, in that order under
    /// their headings — scrubbed as a whole, the slice included. The file is meant to be posted, so neither the Windows user
    /// name nor the character's or any collection's name leaves the machine in it
    /// (<see cref="LogAnonymizer.Scrub(string, string?, IEnumerable{string}?, IEnumerable{string}?)"/>).
    /// </summary>
    /// <param name="prior">What <see cref="ReadProteusBefore"/> returned: the lines, and a one-line note when it has one.</param>
    /// <param name="characters">Every character the capture saw — the start's and the end's after a switch mid-capture.</param>
    internal static string ComposeExport(string header, (IReadOnlyList<string> Lines, string? Note) prior,
                                         IReadOnlyList<string> lines, string dalamudSlice,
                                         string? profileDir, IEnumerable<string> collections, IEnumerable<string> characters)
    {
        var sb = new StringBuilder();
        sb.Append(header);
        sb.AppendLine();
        sb.AppendLine($"==== Proteus in dalamud.log, the {PriorWindow.TotalMinutes:F0} minutes before ({prior.Lines.Count} lines) ====");
        if (prior.Note != null) sb.AppendLine(prior.Note);
        foreach (var line in prior.Lines)
            sb.AppendLine(line);
        sb.AppendLine();
        sb.AppendLine($"==== Proteus, all levels ({lines.Count} lines) ====");
        foreach (var line in lines)
            sb.AppendLine(line);
        sb.AppendLine();
        sb.AppendLine("==== dalamud.log, same window ====");
        sb.AppendLine(dalamudSlice);
        return LogAnonymizer.Scrub(sb.ToString(), profileDir, collections, characters);
    }

    /// <summary>
    /// The names to scrub, merged with <paramref name="earlier"/>: every collection and every character either read saw,
    /// so a character switched away from mid-capture is scrubbed too. Never throws and never waits past
    /// <paramref name="timeout"/>: a read that fails or takes too long keeps the earlier names. A read given up on is still
    /// observed, so its late fault is never an unobserved one.
    /// </summary>
    internal static async Task<(HashSet<string> Collections, HashSet<string> Characters)> GatherNamesAsync(
        Func<Task<(IReadOnlyCollection<string> Collections, string? Character)>> namesNow,
        (HashSet<string> Collections, HashSet<string> Characters)? earlier, TimeSpan timeout)
    {
        var collections = new HashSet<string>(earlier?.Collections ?? [], StringComparer.OrdinalIgnoreCase);
        var characters = new HashSet<string>(earlier?.Characters ?? [], StringComparer.OrdinalIgnoreCase);
        try
        {
            var call = namesNow();
            if (await Task.WhenAny(call, Task.Delay(timeout)).ConfigureAwait(false) != call)
            {
                _ = call.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                return (collections, characters);
            }
            var (now, who) = await call.ConfigureAwait(false);
            foreach (var c in now ?? []) if (!string.IsNullOrWhiteSpace(c)) collections.Add(c);
            if (!string.IsNullOrWhiteSpace(who)) characters.Add(who);
        }
        catch (Exception)
        {
            // Unknown names: keep what the start read saw. The export itself never fails on this.
        }
        return (collections, characters);
    }

    /// <summary>How far before the press Copy Logs reaches back into dalamud.log for Proteus's own lines.</summary>
    internal static readonly TimeSpan PriorWindow = TimeSpan.FromMinutes(10);

    /// <summary>The most lines that section keeps (the newest), as <see cref="CapturingPluginLog"/> caps the capture.</summary>
    internal const int PriorMaxLines = 50_000;

    private const int ScanChunk = 64 * 1024;
    // At least a timestamp prefix ("2026-12-10 10:11:29.594 -05:00", 30 bytes) plus one, so one straddling a chunk's end
    // still parses.
    private const int Overlap = 32;
    private const int TimestampLength = 30;
    private const string TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff zzz";
    // The newest timestamp must lie this close to the press, or the log's format (a culture's calendar, a changed sink) or
    // the clock is not what the reader expects: it then reads nothing rather than the whole file or none of it.
    private static readonly TimeSpan Plausible = TimeSpan.FromDays(1);

    // A dalamud.log entry's first line: its timestamp, its level, and — when Proteus logged it — Dalamud's "[Proteus]" tag
    // right after the level. Lines without a timestamp continue the entry above them (a stack trace, a multi-line message).
    private static readonly Regex EntryLine = new(
        @"^(?<ts>[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{3} [+-][0-9]{2}:[0-9]{2}) \[[A-Z]{3}\] (?<proteus>\[Proteus\](?: |$))?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// The lines of <paramref name="lines"/> (dalamud.log's, in file order) that belong to a Proteus entry timestamped at or
    /// after <paramref name="since"/>: the entry's first line and its continuation lines. Every other plugin's and Dalamud's
    /// own entries are left out, their continuation lines too, and so are continuation lines with no entry above them.
    /// </summary>
    internal static List<string> ProteusLinesSince(IEnumerable<string> lines, DateTimeOffset since)
    {
        var kept = new List<string>();
        bool keeping = false;
        foreach (var line in lines)
            if (KeepLine(line, since, ref keeping)) kept.Add(line);
        return kept;
    }

    private static bool KeepLine(string line, DateTimeOffset since, ref bool keeping)
    {
        var m = EntryLine.Match(line);
        if (m.Success && TryParseTimestamp(m.Groups["ts"].Value, out var at))
            keeping = at >= since && m.Groups["proteus"].Success;
        return keeping;
    }

    private static bool TryParseTimestamp(string s, out DateTimeOffset at)
        => DateTimeOffset.TryParseExact(s, TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out at);

    /// <summary>
    /// Where to start reading <paramref name="s"/> so that every entry timestamped at or after <paramref name="since"/>
    /// before byte <paramref name="end"/> is read: the newest line start whose timestamp is earlier than
    /// <paramref name="since"/>, or 0. Scans backwards in chunks of <paramref name="chunk"/> bytes (each step moves back at
    /// least one byte and looks at every line start once), so an idle log costs a few KB. Null when the timestamps cannot
    /// be trusted: the newest is more than <see cref="Plausible"/> away from <paramref name="started"/>, or there is
    /// content and none parses.
    /// </summary>
    internal static long? WindowStart(Stream s, long end, DateTimeOffset since, DateTimeOffset started, int chunk = ScanChunk)
    {
        if (end <= 0) return 0;
        chunk = Math.Max(chunk, Overlap + 1);
        var buf = new byte[chunk + Overlap + 1];
        bool sawAny = false;
        long pos = end;
        while (pos > 0)
        {
            long readStart = Math.Max(0, pos - chunk);
            long from = Math.Max(0, readStart - 1);        // one byte before, to tell whether readStart begins a line
            long to = Math.Min(end, pos + Overlap);
            int length = (int)(to - from);
            s.Seek(from, SeekOrigin.Begin);
            s.ReadExactly(buf, 0, length);
            for (long p = pos - 1; p >= readStart; p--)
            {
                if (p > 0 && buf[p - 1 - from] != (byte)'\n') continue;
                int at = (int)(p - from);
                if (p == 0 && length - at >= 3 && buf[at] == 0xEF && buf[at + 1] == 0xBB && buf[at + 2] == 0xBF) at += 3;
                if (length - at < TimestampLength) continue;
                if (!TryParseTimestamp(Encoding.ASCII.GetString(buf, at, TimestampLength), out var stamp)) continue;
                if (!sawAny)
                {
                    sawAny = true;
                    if ((stamp - started).Duration() > Plausible) return null;
                }
                if (stamp < since) return p;
            }
            pos = readStart;
        }
        return sawAny ? 0 : null;
    }

    /// <summary>
    /// The Proteus lines dalamud.log holds from the <see cref="PriorWindow"/> before <paramref name="started"/>, up to byte
    /// <paramref name="end"/> (where the export's "same window" slice begins), verbatim and in file order — the newest
    /// <paramref name="maxLines"/> of them — and a one-line note when there is something to say: the log is missing or
    /// unreadable, it rolled over since <paramref name="end"/> was read, its timestamps are not trusted, or earlier lines
    /// were dropped. Streams the window, holding only the kept
    /// lines. Never throws.
    /// </summary>
    internal static (List<string> Lines, string? Note) ReadProteusBefore(string path, long? end, DateTimeOffset started,
                                                                        int maxLines = PriorMaxLines, int chunk = ScanChunk)
    {
        if (end is not { } stop) return ([], $"(not found at {path})");
        try
        {
            // ReadWrite share: Dalamud's writer holds the file open.
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // Shorter than before means it rolled over since the length was read: the "same window" slice then takes all of
            // the new file, so reading any of it here would list its lines twice.
            if (fs.Length < stop) return ([], "(dalamud.log rolled over)");
            var since = started - PriorWindow;
            if (WindowStart(fs, stop, since, started, chunk) is not { } start)
                return ([], "(dalamud.log timestamps not readable)");
            fs.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(new BoundedStream(fs, stop - start), new UTF8Encoding(false),
                                                detectEncodingFromByteOrderMarks: true);
            var kept = new Queue<string>();
            int dropped = 0;
            bool keeping = false;
            while (reader.ReadLine() is { } line)
            {
                if (!KeepLine(line, since, ref keeping)) continue;
                kept.Enqueue(line);
                if (kept.Count > maxLines)
                {
                    kept.Dequeue();
                    dropped++;
                }
            }
            return ([.. kept], dropped > 0 ? $"(… {dropped} earlier Proteus lines dropped)" : null);
        }
        catch (Exception ex)
        {
            return ([], $"(could not read {path}: {ex.Message})");
        }
    }

    /// <summary>A read-only view of the next <c>length</c> bytes of a stream: reads stop there.</summary>
    private sealed class BoundedStream(Stream inner, long length) : Stream
    {
        private long remaining = length;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (remaining <= 0) return 0;
            int n = inner.Read(buffer, offset, (int)Math.Min(count, remaining));
            remaining -= n;
            return n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private long? DalamudLogLength()
    {
        try { return File.Exists(dalamudLogPath) ? new FileInfo(dalamudLogPath).Length : null; }
        catch { return null; }
    }

    private string DalamudLogSince(long? start)
    {
        if (start is not { } from) return $"(not found at {dalamudLogPath})";
        try
        {
            // ReadWrite share: Dalamud's writer holds the file open.
            using var fs = new FileStream(dalamudLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // Shorter than before means the log rolled over mid-capture; take all of the new one.
            fs.Seek(fs.Length < from ? 0 : from, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (Exception ex)
        {
            return $"(could not read {dalamudLogPath}: {ex.Message})";
        }
    }
}
