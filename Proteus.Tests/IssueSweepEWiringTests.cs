using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace Proteus.Tests;

/// <summary>Where issue sweep E's fixes are wired in, in classes a test can't build (the Studio's panels, the compositor). Textual.</summary>
public class IssueSweepEWiringTests
{
    private static string ProteusDir([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus");
    private static string Source(string relative) => File.ReadAllText(Path.Combine(ProteusDir(), relative)).Replace("\r\n", "\n");

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-2")]
    public void Panel_SaysTheManifestIsInUse_AndReadsAgain()
    {
        string panel = Source("Gui/SizeSetPanel.cs");
        string read = SourceText.Method(panel, "private void ReadPieces(");
        Assert.Contains("done.Exception?.InnerException as PenumbraModMeta.ManifestInUseException", read);
        Assert.Contains("piecesHeld != null && Environment.TickCount64 - piecesHeldAt > ScanRetryMs", read);
        Assert.Contains("if (piecesHeld != null) ImGui.TextWrapped(piecesHeld);", SourceText.Method(panel, "public void Draw("));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-20")]
    public void Panel_ShowsWhyTheModWasNotReloaded_OnEveryEnd()
    {
        string panel = Source("Gui/SizeSetPanel.cs");
        Assert.Contains("why => notReloaded = why", SourceText.Method(panel, "private void Start("));
        // Set before the cancelled and failed branches return.
        string consume = SourceText.Method(panel, "private void Consume(");
        int set = consume.IndexOf("warnings = notReloaded is { } why ? [why] : [];", System.StringComparison.Ordinal);
        Assert.True(set >= 0 && set < consume.IndexOf("task.IsCanceled", System.StringComparison.Ordinal));
    }

    private static int At(string code, string text)
    {
        int at = code.IndexOf(text, System.StringComparison.Ordinal);
        Assert.True(at >= 0, $"not found: {text}");
        return at;
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-3")]
    public void RetireFolder_Panel_Harness_Batch()
    {
        // [AC-issue-sweep-e-3] Every way a size set is started says where a remade size's brush backup goes.
        const string folder = "SizeSetLaunch.RetiredBrushFolder(Plugin.PluginInterface.ConfigDirectory.FullName, modRoot)";
        Assert.Contains(folder, SourceText.Method(Source("Gui/SizeSetPanel.cs"), "private void Start("));
        Assert.Contains(folder, Source("TestHarness/GameHarnessAdapter.cs"));
        Assert.Contains("RetireBrushTo: inputs.ModRoot", Source("Services/SizeSet/SizeSetBatch.cs"));
        Assert.Contains("retireBrushTo: retireBrushTo", Source("Services/SizeSet/SizeSetRefit.cs"));
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-14")]
    [Trait("Plan", "EDGE-issue-sweep-e-22")]
    public void SaveBrush_ChecksStampBeforeApply()
    {
        // [AC-issue-sweep-e-14] [EDGE-issue-sweep-e-22]
        string save = SourceText.Method(Source("Gui/PartsPanel.cs"), "private void SaveBrush(");
        Assert.True(At(save, "if (OpenFileReplaced(root, rel))") < At(save, "MeshVolumeService.Apply("));
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-14")]
    [Trait("Plan", "EDGE-issue-sweep-e-23")]
    public void RefreshModels_DropsStaleSizeBases()
    {
        // [AC-issue-sweep-e-14] [EDGE-issue-sweep-e-23]
        string panel = Source("Gui/PartsPanel.cs");
        string refresh = SourceText.Method(panel, "private void RefreshModels(");
        Assert.Contains("OpenFileReplaced(root, models[modelIndex].File)", refresh);
        Assert.Contains("DropStaleSizeBases(root);", refresh);
        // Reopened from the draw loop, never mid-stroke; and a reopen asked for by the old model's flush is not the new one's.
        Assert.Contains("if (reopenModelPending && !Editing)", SourceText.Method(panel, "private void DrawCore("));
        foreach (var method in new[] { "private void ResetForNewModel(", "private void SelectMod(" })
        {
            string body = SourceText.Method(panel, method);
            Assert.True(At(body, "FlushPending();") < At(body, "reopenModelPending = false;"));
        }
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-6")]
    [Trait("Plan", "EDGE-issue-sweep-e-27")]
    public void SettingEchoes_SeededByTheComposite_RecheckedAfterTheWindow()
    {
        // [AC-issue-sweep-e-6] [EDGE-issue-sweep-e-27] Seeded after the cancel check, before the gate can skip the composite.
        string discover = SourceText.Method(Source("Services/CompositorService.CompositeRun.cs"), "private bool Discover(");
        int seed = At(discover, "_settingEchoes.Seed(settingsRead);");
        Assert.True(At(discover, "if (ct.IsCancellationRequested) return false;") < seed);
        Assert.True(seed < At(discover, "compositor.LastDiscovered = allEntries;"));

        string changed = SourceText.Method(Source("Services/CompositorService.Events.cs"), "private void OnModSettingChanged(");
        int window = At(changed, "msSince < SettingEchoWindowMs");
        int recheck = At(changed, "_settingRechecks.Schedule(collId, modDir, own);");
        Assert.True(window < recheck && recheck < changed.IndexOf("return;", window, System.StringComparison.Ordinal));
        Assert.DoesNotContain("_settingEchoes", changed);
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-14")]
    public void BeforeRun_FlushesAndBlocks()
    {
        // [AC-issue-sweep-e-14] The waiting edit is saved before a size set reads the models; failing that, no run.
        Assert.Contains("sizeSet.Draw(root, dir, () => applySizesTask == null && FlushPending(),", Source("Gui/PartsPanel.cs"));
        Assert.Contains("&& beforeRun()) Start(", SourceText.Method(Source("Gui/SizeSetPanel.cs"), "public void Draw("));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-23")]
    public void ApplyToOtherSizes_DropsStaleBases_StopsWhenReplaced()
    {
        // [EDGE-issue-sweep-e-23]
        string apply = SourceText.Method(Source("Gui/PartsPanel.cs"), "private void ApplyToOtherSizes(");
        Assert.Contains("sizeSet.RunningOn(modDir)", apply);
        int flush = At(apply, "FlushPending();"), drop = At(apply, "DropStaleSizeBases(root);");
        Assert.True(flush < At(apply, "if (reopenModelPending) return;"));
        Assert.True(At(apply, "OpenFileReplaced(root,") < drop && drop < At(apply, "var bases = sizeBases;"));
    }
}
