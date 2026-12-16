using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The adversarial-QA guide covers what QA needs to drive the in-game harness safely, AGENTS.md points to it, and the
/// ADR exists. Always compiled; when the harness is compiled in, the guide's routes are checked against the router's.
/// </summary>
public class HarnessDocsTests
{
    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "proteus.slnx"))) dir = dir.Parent;
            Assert.True(dir != null, "run from the checkout: proteus.slnx not found");
            return dir!.FullName;
        }
    }

    /// <summary>The carrier-off option, its refusal and the rule that a redraw makes the repro invalid; the ADR's exception.</summary>
    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-7")]
    public void AdversarialQaDoc_CoversCarrierOff()
    {
        string doc = File.ReadAllText(Path.Combine(RepoRoot, "docs", "agent-rules", "adversarial-qa.md"));
        foreach (var required in new[] { "\"carrierOff\":true", "no-carrier", "redraws.count", "the repro is invalid" })
            Assert.True(doc.Contains(required, StringComparison.Ordinal), $"adversarial-qa.md must mention '{required}'");
        string adr = File.ReadAllText(Path.Combine(RepoRoot, "docs", "adr", "0002-qa-harness-compile-out-and-threat-model.md"));
        Assert.Contains("`carrierOff`", adr);
        Assert.Contains("records nothing", adr);
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-10")]
    public void AdversarialQaDoc_CoversStudioAccessory()
    {
        string doc = File.ReadAllText(Path.Combine(RepoRoot, "docs", "agent-rules", "adversarial-qa.md"));
        string row = doc.Split('\n').Single(l => l.StartsWith("| `POST /actions/studio-accessory`", StringComparison.Ordinal));
        foreach (var required in new[] { "kept, never put back", "left switched off", "mod-settings", "files", "studio-busy", "never flushed", "materials", "textureCounts" })
            Assert.Contains(required, row);
        string adr = File.ReadAllText(Path.Combine(RepoRoot, "docs", "adr", "0002-qa-harness-compile-out-and-threat-model.md"));
        Assert.Contains("save ticked parts as an accessory", adr);
        Assert.Contains("left switched off", adr);
        string agents = File.ReadAllText(Path.Combine(RepoRoot, "AGENTS.md"));
        Assert.Contains("Services/PartsAccessory/", agents);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-17")]
    [Trait("Plan", "EDGE-ghost-part-switches-66")]
    public void AdversarialQaDoc_CoversStudioPartSwitchRoutes()
    {
        string doc = File.ReadAllText(Path.Combine(RepoRoot, "docs", "agent-rules", "adversarial-qa.md"));
        foreach (var route in new[] { "studio-reconcile", "studio-switch" })
        {
            string row = doc.Split('\n').Single(l => l.StartsWith($"| `POST /actions/{route}`", StringComparison.Ordinal));
            foreach (var required in new[] { "restore", "\"job\"", "not by put-back" })
                Assert.Contains(required, row);
        }
        foreach (var required in new[] { "reloadFirst", "studio-has-drags", "heldBy", "authorSwitched", "liveBy", "clear-beside-unknown" })
            Assert.True(doc.Contains(required, StringComparison.Ordinal), $"adversarial-qa.md must mention '{required}'");
        string adr = File.ReadAllText(Path.Combine(RepoRoot, "docs", "adr", "0002-qa-harness-compile-out-and-threat-model.md"));
        Assert.Contains("part switch", adr);
        Assert.Contains("not by put-back", adr);
        string agents = File.ReadAllText(Path.Combine(RepoRoot, "AGENTS.md"));
        Assert.Contains("another item", agents);
    }

    [Fact]
    [Trait("Plan", "EDGE-binding-reapply-37")]
    public void AdversarialQaDoc_CoversRequiredTopics()
    {
        // [AC-qa-harness-10] [EDGE-qa-harness-3]
        string doc = File.ReadAllText(Path.Combine(RepoRoot, "docs", "agent-rules", "adversarial-qa.md"));
        foreach (var required in new[]
                 {
                     "test-harness.json", "127.0.0.1", "Authorization: Bearer", "/proteus harness on",
                     "/health", "/state", "/log", "/screenshot", "/actions/refit", "/actions/restore", "/jobs/",
                     "\"job\"", "\"backup\"", "oldest", "olderSessionBackups", "skippedNewer", "backup-incomplete",
                     "changedSinceJob", "restore-failed", "pre-restore snapshot", "test-harness/backups",
                     "delete them by hand", "autoRefit.busy", "phase", "idle", "scratchpad", "Blocker",
                     "compiled OUT", "CI=true", "HarnessBuildFlagTests", "must restore every mod you refitted",
                     "Never edit a mod's files yourself", "Screenshots show the game HUD",
                     // [AC-harness-equip-10] [EDGE-harness-equip-41] [EDGE-harness-equip-42] [EDGE-harness-equip-45]
                     "/actions/equip", "/actions/mod-settings", "/actions/put-back", "harnessChanges", "held-elsewhere",
                     "harness-stopping", "put back every equip and hold", "One in-game QA at a time", "/state.session",
                     "/state.models",
                     // [AC-move-all-parts-16] [EDGE-move-all-parts-37]
                     "studio-has-edits", "studio-changed", "Undo saved changes", "blocked:", "hash-changed",
                     "studio:[{mod,files,panel,code,kept}]", "put-back-first", "{applied, locks:[{label,result}], chosen, state}",
                     "`harnessOpened`", "`wrong-tool` (locks outside Move, Rotate or Scale)",
                     // [AC-hair-port-qa-10] [EDGE-hair-port-qa-23]
                     "/hair-port", "/actions/hair-port", "hairPort", "hair-port-busy", "hair-not-in-mod", "hair-ported",
                     "check.owed", "check.running", "\"auto\"", "off in the player's collection", "UNVERIFIED",
                     "never blocks a restore",
                     // design bindings
                     "/bindings", "/actions/glamourer-apply", "/actions/binding-edit", "\"permanent\"", "presets-pinned",
                     "put-back-first", "model-change", "auto-writers-on", "allowAutoWriters", "record-failed",
                     "skipped-inconsistent", "echoWindowOpen", "binding.json", "Design bindings",
                     // [EDGE-binding-reapply-37] what an IPC apply leaves out, and what no route drives
                     "IpcManual", "are not put back by the harness", "automation, zone changes and relogin", "binding-2.json",
                     "back to inheriting", "collection-changed",
                 })
            Assert.True(doc.Contains(required, StringComparison.Ordinal), $"adversarial-qa.md must mention '{required}'");
        Assert.Contains("Never put names", doc);

        string agents = File.ReadAllText(Path.Combine(RepoRoot, "AGENTS.md"));
        Assert.Contains("docs/agent-rules/adversarial-qa.md", agents);
        Assert.Contains("FullyQualifiedName~HarnessBuildFlagTests", agents);
        Assert.Contains("Proteus/TestHarness/", agents);
        Assert.True(File.Exists(Path.Combine(RepoRoot, "docs", "adr", "0002-qa-harness-compile-out-and-threat-model.md")));

        // [AC-harness-option-hold-8] [EDGE-harness-option-hold-24] [EDGE-harness-option-hold-26] [EDGE-harness-option-hold-27]
        // the hold's options and the recipe for checking sizes (drawn file read after the redraw, auto redraw on first).
        foreach (var required in new[]
                 {
                     "\"options\":{\"<group>\":[\"<option>\"]}", "Checking other sizes", "option-not-found", "mod-unreadable",
                     "auto-refit {\"enabled\":false}", "auto-redraw {\"enabled\":true}", "\\u2014", "STOP and report", "undoWorn",
                     "`loaded`", "redraws.count", "timed-out", "holds[].options",
                 })
            Assert.True(doc.Contains(required, StringComparison.Ordinal), $"adversarial-qa.md must mention '{required}'");
        string adr = File.ReadAllText(Path.Combine(RepoRoot, "docs", "adr", "0002-qa-harness-compile-out-and-threat-model.md"));
        Assert.Contains("`mod-settings` takes `options`", adr);

        // [AC-knee-standoff-8] [AC-knee-standoff-9] [AC-knee-standoff-10] the pose routes and their guide section.
        foreach (var required in new[]
                 {
                     "/actions/emote", "/actions/camera", "/actions/posedump", "emote-busy", "emote-settling", "stand-requested",
                     "camera-unavailable", "posedump-settling", "a pose change is still settling", "delete them by hand",
                     "never quote a posedump path", "Poses and the camera",
                 })
            Assert.True(doc.Contains(required, StringComparison.Ordinal), $"adversarial-qa.md must mention '{required}'");
        Assert.Contains("first\n  harness route whose effect leaves the client", adr.Replace("\r\n", "\n"));
        Assert.Contains("the character's emote and camera", agents);

#if PROTEUS_TEST_HARNESS
        // Every route the router serves has its row in the guide's table: "`GET /log?…`", "`POST /actions/refit`".
        foreach (var (method, path) in Proteus.TestHarness.HarnessRouter.Routes)
            Assert.True(doc.Contains($"`{method} {path}", StringComparison.Ordinal), $"adversarial-qa.md does not document {method} {path}");
#endif
    }
}
