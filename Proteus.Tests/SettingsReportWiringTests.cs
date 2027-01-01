using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>What only the plugin's own source can show of Copy Logs' settings and screenshot: the order, the thread, the
/// harness define, and that no log line names a design or a preset.</summary>
public class SettingsReportWiringTests
{
    private static void InOrder(string text, params string[] parts)
    {
        int at = -1;
        foreach (var part in parts)
        {
            int next = text.IndexOf(part, at + 1, StringComparison.Ordinal);
            Assert.True(next > at, $"\"{part}\" is missing or out of order");
            at = next;
        }
    }

    // [EDGE-copy-logs-settings-16]
    [Fact]
    public void Config_is_serialised_on_the_framework_inside_the_gate()
    {
        const string file = "Proteus/Services/SettingsReport.cs";
        Assert.Contains("lock (config.Gate) json = ConfigJsonText(config);", SourceText.Method(file, "private string ReadConfig()"));
        var read = SourceText.Method(file, "public async Task<string> ReadAsync()");
        InOrder(read, "framework.RunOnTick(", "delayTicks: System.Threading.Interlocked.Increment(ref turn)", "OnFramework(\"proteus\", ReadConfig)");
        Assert.Equal(2, Regex.Count(SourceText.Read(file), @"ConfigJsonText\(Configuration config\)|ConfigJsonText\(config\)"));
    }

    // [AC-copy-logs-settings-8] [AC-copy-logs-settings-12]
    [Fact]
    public void The_export_reads_settings_before_the_refresh_with_the_five_second_limit()
    {
        InOrder(SourceText.Method("Proteus/Services/LogExportService.cs", "private async Task<string> RunExportAsync()"),
                "await screenshotNow()", "DalamudLogLength()", "await settingsNow()", "capture.BeginCapture()", "FullRefreshAsync",
                "AtomicWrite(path, ZipBytes(");
        Assert.Equal(TimeSpan.FromSeconds(5), SettingsReport.Limit);
        Assert.Contains("], Limit)", SourceText.Method("Proteus/Services/SettingsReport.cs", "public async Task<string> ReadAsync()"));
        var plugin = SourceText.Read("Proteus/Plugin.cs");
        InOrder(plugin, "logExport = new LogExportService(", "new SettingsReport(", ".ReadAsync,", "screenshot.TakeAsync);");
        // Put back before anything that could throw or take long.
        InOrder(SourceText.Method("Proteus/Plugin.cs", "private void DisposeServices()"), "screenshot.Dispose()", "characterFreeze.Dispose()", "TickImport");
    }

    [Fact]
    public void The_dev_command_file_is_read_while_the_HUD_is_hidden_too()
    {
        var src = SourceText.Read("Proteus/Plugin.cs");
        Assert.Contains("Framework.Update += PollDevCommand;", src);
        Assert.Contains("Framework.Update -= PollDevCommand;", src);
    }

    // [AC-copy-logs-settings-10]
    [Fact]
    public void The_copylogs_word_is_inside_the_harness_define_and_runs_the_buttons_export()
    {
        var src = SourceText.Read("Proteus/Plugin.cs");
        int at = src.IndexOf("if (a == \"copylogs\")", StringComparison.Ordinal);
        Assert.True(at > 0);
        Assert.Equal(at, src.LastIndexOf("\"copylogs\"", StringComparison.Ordinal) - "if (a == ".Length);
        int open = src.LastIndexOf("#if PROTEUS_TEST_HARNESS", at, StringComparison.Ordinal);
        Assert.True(open > src.LastIndexOf("#endif", at, StringComparison.Ordinal), "copylogs is outside the harness define");
        Assert.Contains("logExport.ExportAsync()", src[at..src.IndexOf("#endif", at, StringComparison.Ordinal)]);
        Assert.Contains("Task.Run(logExport.ExportAsync)", SourceText.Read("Proteus/Gui/SettingsTab.cs"));
    }

    // ---- No log line names a design or a preset: people name them after characters the scrubber does not know ----

    private static readonly Regex LogCall = new(@"\b(?:[Ll]og\.\w+|ReportStep1Once|FinishBootRestore)\(", RegexOptions.Compiled);

    /// <summary>A call's code from its opening bracket on: string text blanked, interpolated values kept.</summary>
    private static string CallCode(string src, int open)
    {
        var sb = new StringBuilder();
        int depth = 0;
        for (int i = open; i < src.Length; i++)
        {
            char c = src[i];
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '/')
            {
                while (i < src.Length && src[i] != '\n') i++;
                continue;
            }
            if (c == '\'' && i + 2 < src.Length)
            {
                i += src[i + 1] == '\\' ? 3 : 2;
                continue;
            }
            if (c == '"')
            {
                bool interpolated = src[i - 1] == '$' || (src[i - 1] == '@' && src[i - 2] == '$');
                bool verbatim = src[i - 1] == '@' || (src[i - 1] == '$' && src[i - 2] == '@');
                i = Literal(src, i + 1, interpolated, verbatim, sb);
                continue;
            }
            if (c == '(') depth++;
            if (c == ')' && --depth == 0) break;
            sb.Append(c);
        }
        return sb.ToString();
    }

    // Returns the index of the closing quote.
    private static int Literal(string src, int i, bool interpolated, bool verbatim, StringBuilder values)
    {
        for (; i < src.Length; i++)
        {
            if (!verbatim && src[i] == '\\') { i++; continue; }
            if (src[i] == '"')
            {
                if (verbatim && i + 1 < src.Length && src[i + 1] == '"') { i++; continue; }
                return i;
            }
            if (!interpolated || src[i] != '{') continue;
            if (src[i + 1] == '{') { i++; continue; }
            int depth = 0;
            values.Append(' ');
            for (; i < src.Length; i++)
            {
                if (src[i] == '"') { i = Literal(src, i + 1, src[i - 1] == '$', src[i - 1] == '@', values); continue; }
                if (src[i] == '{') depth++;
                else if (src[i] == '}' && --depth == 0) break;
                else values.Append(src[i]);
            }
            values.Append(' ');
        }
        return i;
    }

    private static IEnumerable<string> LogCalls(string src) => LogCall.Matches(src).Select(m => CallCode(src, m.Index + m.Length - 1));

    private static bool NamesALook(string code, bool strict)
        => Regex.IsMatch(code, @"\bDesignName\b|\bDesignNameOf\b|\b[pP]reset\.Name\b") || (strict && Regex.IsMatch(code, @"(?<![\w.])name\b(?!\s*:)"));

    // [AC-copy-logs-settings-7]
    [Fact]
    public void No_log_line_carries_a_design_or_preset_name()
    {
        var plugin = Path.GetDirectoryName(FindUp("Proteus/Plugin.cs"))!;
        var found = new List<string>();
        int calls = 0;
        foreach (var file in Directory.EnumerateFiles(plugin, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(plugin, file);
            if (rel.StartsWith("obj") || rel.StartsWith("bin")) continue;
            bool strict = Path.GetFileName(file).StartsWith("DesignBindingService") || Path.GetFileName(file) == "PresetService.cs";
            foreach (var code in LogCalls(File.ReadAllText(file)))
            {
                calls++;
                if (NamesALook(code, strict)) found.Add($"{rel}: {code.Trim()}");
            }
        }
        Assert.True(calls > 500, $"only {calls} log calls were found: the scan no longer reads them");
        Assert.True(found.Count == 0, "log the id, not the name:\n" + string.Join("\n", found));

        // An exception's message can hold the export path, whose file name is the preset's name.
        var export = Assert.Single(LogCalls(SourceText.Method("Proteus/Gui/PresetBar.cs", "private void BrowseForExport(")));
        Assert.Contains("ex.GetType().Name", export);
        Assert.DoesNotMatch(@"^\(\s*ex\s*,", export);
    }

    [Theory]
    [InlineData("log.Information(\"restored {0}\", b.DesignName ?? id.ToString());", true)]
    [InlineData("log.Information($\"restored {b.DesignName ?? \"?\"}\");", true)]
    [InlineData("ReportStep1Once($\"x {preset.Name}\");", true)]
    [InlineData("log.Information(\"restored {0}\", name);", true)]
    [InlineData("log.Information(\"the DesignName is {0}\", id); var x = b.DesignName;", false)]
    [InlineData("log.Information(\"the name (DesignName) is {{0}}\", id, mod.name);", false)]
    public void The_log_line_scan_tells_names_from_text(string src, bool names)
        => Assert.Equal(names, LogCalls(src).Any(c => NamesALook(c, strict: true)));

    private static string FindUp(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (Path.Combine(dir.FullName, relative.Replace('/', Path.DirectorySeparatorChar)) is var path && File.Exists(path)) return path;
        throw new FileNotFoundException(relative);
    }
}
