extern alias RefitCli;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The size set's list of installed bodies, wired from the panel, the command and the harness through to the run. ImGui
/// cannot be drawn headlessly, so the panel is read from source; the command and the harness's parser are run.
/// </summary>
[Collection(DerivedBodiesTests.Counter)]
public sealed class SizeSetInstalledBodiesWiringTests : IDisposable
{
    private const string Panel = "Proteus/Gui/SizeSetPanel.cs";
    private const string Adapter = "Proteus/TestHarness/GameHarnessAdapter.cs";

    private readonly string work = Path.Combine(Path.GetTempPath(), "proteus-installed-bodies-" + Guid.NewGuid().ToString("N"));
    private readonly string modsRoot, game, plugin;

    public SizeSetInstalledBodiesWiringTests()
    {
        modsRoot = Path.Combine(work, "penumbra");
        game = Path.Combine(work, "sqpack");
        plugin = Path.Combine(work, "plugin");
        Directory.CreateDirectory(modsRoot);
        Directory.CreateDirectory(Path.Combine(game, "ffxiv"));
        Directory.CreateDirectory(Path.Combine(plugin, "uvmaps"));
        foreach (string name in UvMapFiles.WomenMaps.Concat(UvMapFiles.MenMaps))
            File.WriteAllBytes(Path.Combine(plugin, "uvmaps", name), [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0]);
    }

    public void Dispose()
    {
        try { Directory.Delete(work, recursive: true); } catch (IOException) { }
    }

    /// <summary>The source with // comments taken out, so a mention in a comment never counts as code.</summary>
    private static string Code(string text)
        => string.Join('\n', text.Split('\n').Select(l =>
        {
            int at = l.IndexOf("//", StringComparison.Ordinal);
            return at < 0 ? l : l[..at];
        }));

    // ── the panel ──

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-1")]
    [Trait("Plan", "AC-size-set-installed-bodies-6")]
    [Trait("Plan", "EDGE-size-set-installed-bodies-29")]
    public void Panel_lists_installed_bodies_only_and_says_why_none()
    {
        // [AC-size-set-installed-bodies-1] [AC-size-set-installed-bodies-6] [EDGE-size-set-installed-bodies-29] The scan gives the installed list; the draw
        // has no disabled "not installed" rows; no body at all and none fitting are said apart, in that order.
        string scan = Code(SourceText.Method(Panel, "private void Scan("));
        Assert.Contains("SupportedBodies.InstalledList(bodies)", scan);
        string draw = Code(SourceText.Method(Panel, "public void Draw("));
        int none = draw.IndexOf("ImGui.TextDisabled(s.NoBodies)", StringComparison.Ordinal);
        int fits = draw.IndexOf("ImGui.TextDisabled(s.NoBodyFits)", StringComparison.Ordinal);
        int finding = draw.IndexOf("if (listed == null || pieces == null) ImGui.TextDisabled(Strings.AutoRefit.FindingBodies);",
                                   StringComparison.Ordinal);
        Assert.True(finding > 0 && none > finding && fits > none, $"finding {finding}, NoBodies {none}, NoBodyFits {fits}");
        int disabled = draw.IndexOf("using (ImRaii.Disabled(keys.Count == 0))", StringComparison.Ordinal);
        int run = draw.IndexOf("ImGui.Button(s.Run", StringComparison.Ordinal);
        Assert.True(disabled > 0 && run > disabled, $"disabled {disabled}, run {run}");
        Assert.DoesNotContain("NotInstalledTip", draw);
        Assert.DoesNotContain("NotInstalledTip", SourceText.Read("Proteus/Localization/Strings.cs"));
        Assert.DoesNotContain("config.SizeSetBodies.Remove(", draw[..draw.IndexOf("ImGui.Checkbox(label", StringComparison.Ordinal)]);
    }

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-5")]
    public void Panel_row_of_a_body_without_a_table_says_where_its_sizes_come_from()
    {
        // [AC-size-set-installed-bodies-5]
        string draw = Code(SourceText.Method(Panel, "public void Draw("));
        Assert.Contains("ImGui.SetTooltip(string.Format(s.FromOptionsTipFmt, label, string.Join(\"\\n\", from)))", draw);
        Assert.Contains("\"SizeSet.FromOptions.Tip.Fmt\"", SourceText.Read("Proteus/Localization/Strings.cs"));
    }

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-6")]
    [Trait("Plan", "EDGE-size-set-installed-bodies-21")]
    public void Panel_runs_only_ticked_bodies_that_are_offered()
    {
        // [AC-size-set-installed-bodies-6] [EDGE-size-set-installed-bodies-21]
        string draw = Code(SourceText.Method(Panel, "public void Draw("));
        Assert.Contains("var keys = KeysToRun(Offered(), config.SizeSetBodies);", draw);
        Assert.Contains("Start(", draw[draw.IndexOf("var keys = KeysToRun(", StringComparison.Ordinal)..]);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-19")]
    public void Panel_works_out_what_is_offered_once_per_answer_and_never_for_the_open_mod()
    {
        // [EDGE-size-set-installed-bodies-19] Off the frame: worked out when the scan
        // or the pieces come back, the open mod's folder left out.
        string reoffer = Code(SourceText.Method(Panel, "private void Reoffer("));
        Assert.Contains("excludeDir: piecesFor", reoffer);
        string draw = Code(SourceText.Method(Panel, "public void Draw("));
        Assert.DoesNotContain("SizeSetRefit.Offered(", draw);
    }

    // ── the command ──

    private (int Exit, string Out, string Err) Cli(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int exit = RefitCli::Proteus.Refit.Program.Dispatch(args, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private string ShoeMod()
    {
        string root = Path.Combine(work, "shoe");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile), """
            { "FileVersion": 4, "Name": "Shoe", "Groups": [],
              "DefaultData": { "Files": { "chara/equipment/e6219/model/c0201e6219_sho.mdl": "sho.mdl" }, "FileSwaps": {}, "Manipulations": [] } }
            """);
        return root;
    }

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-7")]
    [Trait("Plan", "EDGE-size-set-installed-bodies-25")]
    public void Command_takes_a_derived_key_and_says_a_missing_one_is_not_installed()
    {
        // [AC-size-set-installed-bodies-7] [EDGE-size-set-installed-bodies-25] A body without a table asked by key, not
        // installed: the run goes on and reports it missing, never "no body of its race".
        var (exit, stdout, stderr) = Cli("--size-set", ShoeMod(), "--bodies", "MOD:Women:Gone Body", "--mods-root", modsRoot,
                                         "--game", game, "--uvmaps", plugin);
        Assert.True(exit == 0, stderr);
        var report = JsonNode.Parse(stdout)!;
        Assert.Equal(["mod:women:gone body"], report["bodies"]!.AsArray().Select(b => (string)b!));
        Assert.Contains("mod:women:gone body", report["missingBodies"]!.AsArray().Select(b => (string)b!));
    }

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-7")]
    [Trait("Plan", "AC-size-set-installed-bodies-2")]
    [Trait("Plan", "EDGE-size-set-installed-bodies-24")]
    public void Command_keys_all_and_men_are_unchanged()
    {
        // [AC-size-set-installed-bodies-7] [AC-size-set-installed-bodies-2] [EDGE-size-set-installed-bodies-24] "all" is still the known women's bodies alone;
        // a derived key is accepted beside them, after them; "@women" on one is unknown.
        Assert.Equal(SizeSetBatch.WomensKeys, SizeSetBatch.ParseKeys("all", out _));
        Assert.Equal(["rue", "mod:women:lavabod+", "mod:men:kräuter"],
                     SizeSetBatch.ParseKeys("mod:men:Kräuter, mod:women:LavaBod+, rue", out _));
        Assert.Null(SizeSetBatch.ParseKeys("mod:women:lavabod+@women", out var error));
        Assert.Contains("mod:women:lavabod+@women", error);
        Assert.Null(SizeSetBatch.ParseKeys("mod:men:x@women", out _));
        Assert.Null(SizeSetBatch.ParseKeys("mod:women:..", out error));
        Assert.Contains("mod:women:<folder>", error);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-26")]
    public void Command_asked_a_known_body_by_its_folder_points_at_its_key()
    {
        // [EDGE-size-set-installed-bodies-26] A derived key naming a folder that is a known body: missing, with a warning
        // naming the key to ask for instead — but only when that key finds the body, never for a mere namesake.
        string rue = Path.Combine(modsRoot, "Rue");
        Directory.CreateDirectory(rue);
        void Meta(string file) => File.WriteAllText(Path.Combine(rue, PenumbraModMeta.MetaFile), $$"""
            { "FileVersion": 4, "Name": "Rue", "DefaultData": { "Files": {}, "FileSwaps": {}, "Manipulations": [] },
              "Groups": [ { "Version": 0, "Name": "Chest", "Type": "Single", "Priority": 0, "DefaultSettings": 0,
                "Options": [ { "Name": "Small", "Files": { "chara/equipment/e0000/model/c0201e0000_top.mdl": "{{file}}" } } ] } ] }
            """);
        (int, string, string) Run() => Cli("--size-set", ShoeMod(), "--bodies", "mod:women:rue", "--mods-root", modsRoot,
                                           "--game", game, "--uvmaps", plugin);

        Meta("files/chest - smallclothes/small/chara/equipment/e0000/model/c0201e0000_top.mdl");   // Rue's own file
        var (exit, stdout, stderr) = Run();
        Assert.True(exit == 0, stderr);
        Assert.Contains("mod:women:rue", JsonNode.Parse(stdout)!["missingBodies"]!.AsArray().Select(b => (string)b!));
        Assert.Contains("ask for rue", stderr + stdout);

        Meta("a.mdl");                                                                                // only the name
        (exit, stdout, stderr) = Run();
        Assert.True(exit == 0, stderr);
        Assert.Contains("mod:women:rue", JsonNode.Parse(stdout)!["missingBodies"]!.AsArray().Select(b => (string)b!));
        Assert.DoesNotContain("ask for rue", stderr + stdout);
    }

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-7")]
    public void Command_help_names_the_derived_key_form()
    {
        // [AC-size-set-installed-bodies-7]
        Assert.Contains("mod:women:<folder>", SourceText.Read("Proteus.Refit/Program.cs"));
    }

    // ── the harness ──

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-7")]
    [Trait("Plan", "EDGE-size-set-installed-bodies-35")]
    public void Harness_reads_the_body_index_only_for_derived_keys()
    {
        // [AC-size-set-installed-bodies-7] [EDGE-size-set-installed-bodies-35] Offered: the index only when a derived key
        // is asked; installed: known keys plus the derived ones asked.
        string offered = Code(SourceText.Method(Adapter, "public IReadOnlyList<(string Key, string Body)> OfferedKeys("));
        Assert.Contains("asked.Any(DerivedBodies.IsKey)", offered);
        Assert.Contains("SizeSetBatch.AskedListed(asked, bodies)", offered);
        // The mod being refit is never offered for itself (not-offered), as in the panel.
        Assert.Contains(@"excludeDir: System.IO.Path.GetFileName(modRoot.TrimEnd('\\', '/'))", offered);
        string installed = Code(SourceText.Method(Adapter, "public IReadOnlySet<string> InstalledKeys("));
        Assert.Contains("asked.Where(DerivedBodies.IsKey)", installed);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-28")]
    public void Folder_with_a_comma_cannot_be_named()
    {
        // [EDGE-size-set-installed-bodies-28] The CLI splits on the comma and refuses the part that is no key.
        Assert.Null(SizeSetBatch.ParseKeys("mod:women:a,b", out var error));
        Assert.StartsWith("--bodies: no body called b;", error);
    }

    [Fact]
    [Trait("Plan", "EDGE-size-set-installed-bodies-35")]
    public void Cli_and_harness_never_list_every_installed_body()
    {
        // [EDGE-size-set-installed-bodies-35] Only the panel works out every body; the CLI and the harness only the keys
        // asked.
        foreach (string file in new[] { "Proteus/Services/SizeSet/SizeSetBatch.cs", "Proteus.Refit/SizeSetCommand.cs",
                                        "Proteus.Refit/Program.cs", "Proteus/TestHarness/GameHarnessAdapter.cs",
                                        "Proteus/TestHarness/RefitJob.cs", "Proteus/TestHarness/HarnessRouter.cs" })
        {
            Assert.DoesNotContain("InstalledList(", Code(SourceText.Read(file)));
            Assert.DoesNotContain("DerivedBodies.All(", Code(SourceText.Read(file)));
        }
    }

    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-2")]
    public void Every_key_lookup_in_the_run_passes_the_installed_bodies()
    {
        // [AC-size-set-installed-bodies-2] A table looked up without the installed bodies loses a derived key silently, so
        // the run's lookups all pass them — save where only known keys can reach: the game's bodies (derived keys are
        // answered first) and the men's targets (known men's keys only).
        foreach (string file in new[] { "Proteus/Services/SizeSet/SizeSetRefit.cs", "Proteus/Services/SizeSet/SizeSetRefit.Ends.cs",
                                        "Proteus/Services/SizeSet/SizeSetRefit.CrossSex.cs", "Proteus/Services/SizeSet/SizeSetBatch.cs" })
        {
            string code = Code(SourceText.Read(file));
            foreach (var (call, method) in Calls(code, "SupportedBodies.Of("))
                Assert.True(call == 4 || method is "GameBodies" or "AcrossTarget", $"{file}: {method} looks a table up with {call} arguments");
            foreach (var (call, method) in Calls(code, "ForRace("))
                Assert.True(call == 4, $"{file}: {method} calls ForRace with {call} arguments");
            foreach (var (call, method) in Calls(code, "ChestBeneathTo("))
                Assert.True(call == 7, $"{file}: {method} calls ChestBeneathTo with {call} arguments");
        }
        // Every list of what is offered is worked out with the installed bodies, and the CLI's keys with its bodies.
        foreach (string file in new[] { "Proteus/Gui/SizeSetPanel.cs", "Proteus/Services/SizeSet/SizeSetBatch.cs",
                                        "Proteus/TestHarness/GameHarnessAdapter.cs" })
        {
            string code = Code(SourceText.Read(file));
            for (int at = code.IndexOf("SizeSetRefit.Offered(", StringComparison.Ordinal); at >= 0;
                 at = code.IndexOf("SizeSetRefit.Offered(", at + 1, StringComparison.Ordinal))
                Assert.Contains("installed:", code[at..code.IndexOf(';', at)]);
        }
        Assert.Contains("RunKeys(pieces, inputs.Keys, inputs.Men, root, bodies)", Code(SourceText.Read("Proteus/Services/SizeSet/SizeSetBatch.cs")));
    }

    /// <summary>Each call of <paramref name="name"/>: its argument count and the method it is in.</summary>
    private static IEnumerable<(int Args, string Method)> Calls(string code, string name)
    {
        for (int at = code.IndexOf(name, StringComparison.Ordinal); at >= 0; at = code.IndexOf(name, at + 1, StringComparison.Ordinal))
        {
            if (at > 0 && (char.IsLetterOrDigit(code[at - 1]) || code[at - 1] == '.') && !name.StartsWith("SupportedBodies", StringComparison.Ordinal))
                continue;
            int line = code.LastIndexOf('\n', at) + 1;
            string before = code[line..at];
            if (System.Text.RegularExpressions.Regex.IsMatch(before, @"(static|bool)\s+$")) continue;   // the declaration itself
            int depth = 0, args = 1, i = at + name.Length;
            for (; i < code.Length; i++)
            {
                char c = code[i];
                if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}') { if (depth == 0) break; depth--; }
                else if (c == ',' && depth == 0) args++;
            }
            // The method: the first name before a "(" on the last declaration line above the call.
            string method = "?";
            foreach (string l in code[..line].Split('\n').Reverse())
                if (l.Contains(" static ", StringComparison.Ordinal)
                    && System.Text.RegularExpressions.Regex.Match(l, @"([A-Z]\w*)\(") is { Success: true } m)
                {
                    method = m.Groups[1].Value;
                    break;
                }
            yield return (args, method);
        }
    }
}
