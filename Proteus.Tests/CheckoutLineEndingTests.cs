using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// C# source checks out exactly as git stores it, on every machine: GitHub's Windows runner clones with
/// <c>core.autocrlf=true</c>, and the tests that read source text would otherwise see CRLF there and LF here. Pinned
/// both as the rule (<c>.gitattributes</c>, through <c>git check-attr</c>) and as its effect (<c>git ls-files --eol</c>).
/// </summary>
public class CheckoutLineEndingTests
{
    /// <summary>The .cs files git stores with CRLF or mixed line endings, or as binary (literal NULs), when the rule
    /// came in. Never renormalized: that would rewrite product files. Shrinking this list as files are fixed is fine;
    /// growing it needs a reason.</summary>
    private static readonly HashSet<string> Unconverted = new(StringComparer.Ordinal)
    {
        "Proteus.Tests/DesignBindingTests.cs",
        "Proteus.Tests/ModSettingMovedABaseTests.cs",
        "Proteus.Tests/SizeSetSkinMisfitTests.cs",
        "Proteus.Tests/VariantRepointPanelTests.cs",
        "Proteus/Configuration.cs",
        "Proteus/Services/DesignBindingService.cs",
        "Proteus/Services/SidecarDiscoveryService.cs",
        "Proteus/Services/LuminisImportService.cs",
        "Proteus/Services/CompositorService.OverlayBlendPass.cs",
        "Proteus/Services/ContentPieceResolver.cs",
        "Proteus/Services/PresetService.cs",
    };

    private static string Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = ContributorGateConfigTests.RepoRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // core.quotePath=false makes git write paths as UTF-8.
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var error = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)} exited {p.ExitCode}: {error.Result}");
        return output;
    }

    /// <summary>One <c>ls-files -z --eol</c> record: its index and working-tree line-ending fields and its path.</summary>
    internal readonly record struct EolRow(string Index, string Worktree, string Path)
    {
        /// <summary>Stored in a form git never normalizes and a source scan would read differently.</summary>
        public bool Flagged => Index is "crlf" or "mixed" or "-text";
    }

    /// <summary>Parses <c>git ls-files -z --eol</c>: NUL-separated records of <c>i/&lt;x&gt; w/&lt;y&gt; attr/&lt;…&gt;</c>, a
    /// tab, then the literal path.</summary>
    internal static List<EolRow> ParseEol(string output)
    {
        var rows = new List<EolRow>();
        foreach (var record in output.Split('\0'))
        {
            if (record.Length == 0) continue;
            int tab = record.IndexOf('\t');
            Assert.True(tab >= 0, $"no tab in ls-files record: {record}");
            var fields = record[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string Field(string prefix) => fields.FirstOrDefault(f => f.StartsWith(prefix, StringComparison.Ordinal)) is { } f
                ? f[prefix.Length..] : "";
            rows.Add(new EolRow(Field("i/"), Field("w/"), record[(tab + 1)..]));
        }
        return rows;
    }

    // [AC-ci-runner-fixes-1] [EDGE-ci-runner-fixes-1] [EDGE-ci-runner-fixes-2] [EDGE-ci-runner-fixes-4]
    [Fact]
    public void Cs_files_are_not_converted()
    {
        Assert.Contains(SupplyChainTests.NonCommentLines(
                            System.IO.File.ReadAllLines(System.IO.Path.Combine(ContributorGateConfigTests.RepoRoot, ".gitattributes"))),
                        l => l.Trim() == "*.cs -text");

        string[] cs = ["Proteus/Plugin.cs", "Proteus/Configuration.cs", "Proteus/Services/PresetService.cs", "Proteus.Tests/LocalData.cs"];
        var attrs = Git(["check-attr", "text", "eol", "filter", "--", .. cs, ".claude/hooks/pr-gate.sh", "Proteus/uvmaps/a.tif"])
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        foreach (var path in cs)
            Assert.Contains($"{path}: text: unset", attrs);
        Assert.Contains(".claude/hooks/pr-gate.sh: text: set", attrs);
        Assert.Contains(".claude/hooks/pr-gate.sh: eol: lf", attrs);
        Assert.Contains("Proteus/uvmaps/a.tif: filter: lfs", attrs);   // the rules beside it keep working
    }

    // [AC-ci-runner-fixes-1] [EDGE-ci-runner-fixes-1] [EDGE-ci-runner-fixes-2] [EDGE-ci-runner-fixes-10] [EDGE-ci-runner-fixes-11]
    [Fact]
    public void Cs_files_check_out_as_stored()
    {
        var rows = ParseEol(Git("-c", "core.quotePath=false", "ls-files", "-z", "--eol", "--", "*.cs"));
        Assert.True(rows.Count > 1000, $"only {rows.Count} .cs files listed");

        // An empty w/ is a tracked file missing from the working tree (a delete not yet committed): nothing to compare.
        var converted = rows.Where(r => r.Worktree.Length > 0 && r.Worktree != r.Index)
                            .Select(r => $"{r.Path} (i/{r.Index} w/{r.Worktree})").ToList();
        // A clone made with core.autocrlf=true before *.cs -text came in still holds CRLF copies until checked out again.
        Assert.True(converted.Count == 0,
                    "checked out differently from how git stores them (a clone from before *.cs -text: re-clone, or " +
                    "commit or stash your work first — reset --hard discards it — then `git rm --cached -r -q .` and " +
                    "`git reset --hard`): " + string.Join("; ", converted));

        var unexpected = rows.Where(r => r.Flagged && !Unconverted.Contains(r.Path))
                             .Select(r => $"a new .cs is stored with CRLF/mixed line endings or as binary (i/{r.Index}) — {r.Path}")
                             .ToList();
        Assert.True(unexpected.Count == 0, string.Join("\n", unexpected));
    }

    // [EDGE-ci-runner-fixes-11] [EDGE-ci-runner-fixes-12]
    [Fact]
    public void Eol_records_parse_and_only_crlf_mixed_and_binary_are_flagged()
    {
        var rows = ParseEol(
            "i/lf    w/lf    attr/-text            \ta/lf.cs\0" +
            "i/crlf  w/crlf  attr/-text            \ta/crlf.cs\0" +
            "i/mixed w/mixed attr/-text            \ta/mixed.cs\0" +
            "i/-text w/-text attr/-text            \ta/nul.cs\0" +
            "i/none  w/none  attr/-text            \ta/empty.cs\0" +
            "i/lf    w/      attr/-text            \ta/deleted.cs\0" +
            "i/      w/lf    attr/                 \ta/odd name é.cs\0");
        Assert.Equal(["a/lf.cs", "a/crlf.cs", "a/mixed.cs", "a/nul.cs", "a/empty.cs", "a/deleted.cs", "a/odd name é.cs"],
                     rows.Select(r => r.Path));
        Assert.Equal(["a/crlf.cs", "a/mixed.cs", "a/nul.cs"], rows.Where(r => r.Flagged).Select(r => r.Path));
        Assert.Equal("", rows.Single(r => r.Path == "a/deleted.cs").Worktree);
        Assert.Equal("", rows.Single(r => r.Path == "a/odd name é.cs").Index);
        Assert.Equal("none", rows.Single(r => r.Path == "a/empty.cs").Index);
    }
}
