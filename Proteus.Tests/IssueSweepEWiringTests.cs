using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace Proteus.Tests;

/// <summary>Where issue sweep E's fixes are wired in, in classes a test can't build (the Studio's panels, the compositor). Textual.</summary>
public class IssueSweepEWiringTests
{
    internal static string PathOf(string relative) => Path.GetFullPath(Path.Combine(ProteusDir(), relative));
    private static string ProteusDir([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus");
    internal static string Source(string relative) => File.ReadAllText(Path.Combine(ProteusDir(), relative)).Replace("\r\n", "\n");

    /// <summary>One member of <paramref name="source"/>: from its signature to the closing brace at its own indent.</summary>
    internal static string Member(string source, string signature)
    {
        int at = source.IndexOf(signature, System.StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        string indent = source[(source.LastIndexOf('\n', at) + 1)..at];
        int end = source.IndexOf("\n" + indent + "}", at, System.StringComparison.Ordinal);
        Assert.True(end > at, $"no end of {signature}");
        return source[at..end];
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-2")]
    public void Panel_SaysTheManifestIsInUse_AndReadsAgain()
    {
        string panel = Source("Gui/SizeSetPanel.cs");
        string read = Member(panel, "private void ReadPieces(");
        Assert.Contains("done.Exception?.InnerException as PenumbraModMeta.ManifestInUseException", read);
        Assert.Contains("piecesHeld != null && Environment.TickCount64 - piecesHeldAt > ScanRetryMs", read);
        Assert.Contains("if (piecesHeld != null) ImGui.TextWrapped(piecesHeld);", Member(panel, "public void Draw("));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-20")]
    public void Panel_ShowsWhyTheModWasNotReloaded_OnEveryEnd()
    {
        string panel = Source("Gui/SizeSetPanel.cs");
        Assert.Contains("why => notReloaded = why", Member(panel, "private void Start("));
        // Set before the cancelled and failed branches return.
        string consume = Member(panel, "private void Consume(");
        int set = consume.IndexOf("warnings = notReloaded is { } why ? [why] : [];", System.StringComparison.Ordinal);
        Assert.True(set >= 0 && set < consume.IndexOf("task.IsCanceled", System.StringComparison.Ordinal));
    }

    internal static int At(string code, string text)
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
        Assert.Contains(folder, Member(Source("Gui/SizeSetPanel.cs"), "private void Start("));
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
        string save = Member(Source("Gui/PartsPanel.cs"), "private void SaveBrush(");
        Assert.True(At(save, "if (OpenFileReplaced(root, rel))") < At(save, "MeshVolumeService.Apply("));
        // The guard compares with the file as last known, which a failed save keeps.
        string panel = Source("Gui/PartsPanel.cs");
        // Known from before its bytes were read, so a file made again meanwhile is seen.
        string select = Member(panel, "private void SelectModel(");
        Assert.True(At(select, "var opened = RecordSave(root, models[index].File);") < At(select, "File.ReadAllBytes("));
        Assert.Contains("lastSave = knownFile = opened;", select);
        // Undone to nothing beside a record that can't be read: not taken for "never saved".
        Assert.Contains("!volume.Dirty && !MeshVolumeService.MayBePatched(root, rel)", save);
        Assert.True(At(Member(panel, "private void RevertBrush("), "sizeSet.RunningOn(modDir)")
                    < At(Member(panel, "private void RevertBrush("), "MeshVolumeService.Revert("));
        Assert.Contains("ShouldReopen(false, TargetIsContent, false, knownFile, RecordSave(root, rel))", panel);
        Assert.Contains("KnownFileAfterSave(LivePreviewPolicy.SaveOutcome.Failed, result.FilesWritten > 0,",
                        Member(panel, "private void AfterBrushWritten("));
        // A refit plan of the old model is not shown for the new one.
        string retarget = Source("Gui/BodyRetargetPanel.cs");
        Assert.Contains("modelOpened++;", Member(retarget, "public void Clear("));
        Assert.Contains("planOf = modelOpened;", Member(retarget, "private void StartPlan("));
        Assert.True(At(retarget, "if (planOf != modelOpened) { }") < At(retarget, "planned = done;"));
        // A matcap is not put on the old model's parts either.
        string matcap = Member(Source("Gui/PartsPanel.Matcaps.cs"), "private void StartMatcapApply(");
        Assert.True(At(matcap, "if (reopenModelPending)") < At(matcap, "var chosen = MatcapApplyParts();"));
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-14")]
    [Trait("Plan", "EDGE-issue-sweep-e-23")]
    public void RefreshModels_DropsStaleSizeBases()
    {
        // [AC-issue-sweep-e-14] [EDGE-issue-sweep-e-23]
        string panel = Source("Gui/PartsPanel.cs");
        string refresh = Member(panel, "private void RefreshModels(");
        Assert.Contains("OpenFileReplaced(root, models[modelIndex].File)", refresh);
        Assert.Contains("DropStaleSizeBases(root);", refresh);
        // Reopened from the draw loop, never mid-stroke; and a reopen asked for by the old model's flush is not the new one's.
        Assert.Contains("if (reopenModelPending && !Editing)", Member(panel, "private void DrawCore("));
        foreach (var method in new[] { "private void ResetForNewModel(", "private void SelectMod(" })
        {
            string body = Member(panel, method);
            Assert.True(At(body, "FlushPending();") < At(body, "reopenModelPending = false;"));
        }
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-11")]
    public void Pick_StampsModFilesOnly()
        // [AC-issue-sweep-e-11]
        => Assert.Contains("gameGear ? null : () => PickStamp.Of(file), Environment.TickCount64", Source("Gui/LiveBrush.cs"));

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-10")]
    public void DrawnCheck_AsksAboutPreviewsBeforeAnyVerdict()
    {
        // [AC-issue-sweep-e-10]
        string check = Member(Source("Services/CompositorService.PostRedraw.cs"), "private async Task CheckShellDrawnAsync(");
        int gate = At(check, "if (HeldByPreview(");
        Assert.True(At(check, "ClearUndrawnKeys(expected);") < gate);   // a confirming read has returned by then
        foreach (string verdict in new[] { "EndAfterOwnRedraw(", "CarrierRecheck(", "DecideUndrawn(", "if (reloadWithheld)" })
            Assert.True(gate < At(check, verdict), verdict);
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-9")]
    public void HiddenAccessories_ReadAgainTogether_WhenTheWalkDisagrees()
    {
        // [AC-issue-sweep-e-9] A cached walk alone never overrules the gloves worn now: both are read again in one tick.
        string phase = Source("Services/CompositorService.ShellPhase.cs");
        string hidden = Member(phase, "private HashSet<string> AccessoriesHiddenByGear(");
        Assert.True(At(hidden, "var fresh = ReadAccessoriesNow();") < At(hidden, "drawn = EqpVisibility.DrawnToTrust("));
        Assert.True(At(hidden, "drawn = EqpVisibility.DrawnToTrust(") < At(hidden, "hidden.ExceptWith(drawn);"));
        string read = Member(phase, "private (IReadOnlyDictionary<string, string> Walked,");
        Assert.Contains("GetActivePlayerModelPaths()", read);
        Assert.Contains("EquippedSlotVariants.Read(", read);
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-16")]
    [Trait("Plan", "EDGE-issue-sweep-e-25")]
    public void PreviewEnd_RechecksCurrentProbe()
    {
        // [EDGE-issue-sweep-e-16] [EDGE-issue-sweep-e-25]
        string post = Source("Services/CompositorService.PostRedraw.cs");
        string ended = Member(post, "internal void NotePreviewEnded(");
        Assert.Contains("lock (_previewEndGate)", ended);
        Assert.Contains("if (redrawAsked) (kept, _keptShellCheck) = (_keptShellCheck, null);", ended);
        string held = Member(post, "private bool HeldByPreview(");
        Assert.Contains("lock (_previewEndGate)", held);
        // Another host's failure is judged beside a preview, but not when a preview ended in the window: that one's host is unknown.
        Assert.True(At(held, "_keptShellCheck = check;") < At(held, "DrawnVerdict.Keep && missingBeside && !ended) return false;"));
        Assert.Contains("if (previewSeen) (missing, hostGone) = (beside, []);", post);
        // The scheduled check stands down when a newer build replaced the shell.
        Assert.Contains("ReferenceEquals(_shellDrawnCheck, expected)", Member(post, "private void ScheduleShellRecheck("));

        string end = Member(Source("Services/LiveBrushPreview.cs"), "public void End(");
        int note = At(end, "if (allDown) compositor.NotePreviewEnded(redraw);");
        Assert.True(At(end, "if (generation != mark) return;") < note);
        Assert.True(At(end, "compositor.RedrawForChangedModel(") < note);
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-6")]
    [Trait("Plan", "EDGE-issue-sweep-e-27")]
    public void SettingEchoes_SeededByTheComposite_RecheckedAfterTheWindow()
    {
        // [AC-issue-sweep-e-6] [EDGE-issue-sweep-e-27] Seeded after the cancel check, before the gate can skip the composite.
        string discover = Member(Source("Services/CompositorService.CompositeRun.cs"), "private bool Discover(");
        int seed = At(discover, "_settingEchoes.Seed(settingsRead);");
        Assert.True(At(discover, "if (ct.IsCancellationRequested) return false;") < seed);
        Assert.True(seed < At(discover, "compositor.LastDiscovered = allEntries;"));

        string changed = Member(Source("Services/CompositorService.Events.cs"), "private void OnModSettingChanged(");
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
        Assert.Contains("sizeSet.Draw(root, dir, () => applySizesTask == null && shineJob == null && FlushPending(),", Source("Gui/PartsPanel.cs"));
        Assert.Contains("&& beforeRun()) Start(", Member(Source("Gui/SizeSetPanel.cs"), "public void Draw("));
    }

    [Fact]
    [Trait("Plan", "EDGE-issue-sweep-e-23")]
    public void ApplyToOtherSizes_DropsStaleBases_StopsWhenReplaced()
    {
        // [EDGE-issue-sweep-e-23]
        string apply = Member(Source("Gui/PartsPanel.cs"), "private void ApplyToOtherSizes(");
        Assert.Contains("sizeSet.RunningOn(modDir)", apply);
        int flush = At(apply, "FlushPending();"), drop = At(apply, "DropStaleSizeBases(root);");
        Assert.True(flush < At(apply, "if (reopenModelPending) return;"));
        Assert.True(At(apply, "OpenFileReplaced(root,") < drop && drop < At(apply, "var bases = sizeBases;"));
        Assert.True(At(apply, "if (sizeBase.Replaced(file))") < At(apply, "MeshVolumeService.Apply("));
        Assert.Contains("if (record == null && MeshVolumeService.HasRecordFile(root)) return;",
                        Member(Source("Gui/PartsPanel.cs"), "private void DropStaleSizeBases("));
    }
}
