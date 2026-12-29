using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// #122's wiring in the watcher, which cannot be built in a test: which call sits where. Every decision those calls make
/// is tested on its own (<see cref="AutoRefitRemakeDecisionsTests"/>, <see cref="OwnRefitSourceTests"/>). Textual on
/// purpose: change these with the code.
/// </summary>
public class ForcedOwnRefitWiringTests
{
    private static string Dir([CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus");

    private static string Read(string rel) => File.ReadAllText(Path.Combine(Dir(), rel.Replace('/', Path.DirectorySeparatorChar))).Replace("\r", "");
    private static string Watcher => Read("Services/AutoRefit/AutoRefitWatcher.cs");
    private static string KeepEnds => Read("Services/AutoRefit/AutoRefitWatcher.KeepEnds.cs");
    private static string Accessories => Read("Services/AutoRefit/AutoRefitWatcher.Accessories.cs");
    private static string Harness => Read("Services/AutoRefit/AutoRefitWatcher.Harness.cs");

    private static string Method(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        int open = source.IndexOf('{', at), depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[open..(i + 1)];
        }
        Assert.Fail($"unbalanced {signature}");
        return "";
    }

    private static void Before(string text, string first, string second)
    {
        int a = text.IndexOf(first, StringComparison.Ordinal), b = text.IndexOf(second, StringComparison.Ordinal);
        Assert.True(a >= 0, $"no {first}");
        Assert.True(b >= 0, $"no {second}");
        Assert.True(a < b, $"{first} must come before {second}");
    }

    private static string WalkSlot => Method(Watcher, "private string WalkSlot(");

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-1")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-27")]
    public void WalkSlot_Forced_RemapsOwnRefitToTheAuthorsFile_Timed_OnlyWhenForced()
    {
        var w = WalkSlot;
        Assert.Contains("skip == AutoRefitDecisions.Skip.OwnRefit && all && worn.ModDir != null && root != null", w);
        Before(w, "OwnRefitSource.Resolve(", "worn = worn with { Rel = src.Rel };");
        // ShouldRefit asked again once the walk points at the author's file.
        Before(w, "worn = worn with { Rel = src.Rel };", "\n            skip = AutoRefitDecisions.ShouldRefit(");
        Assert.Equal(2, Regex.Matches(w, @"AutoRefitDecisions\.ShouldRefit\(").Count);
        Assert.Contains("Stopwatch.StartNew()", w);
        Assert.Contains("traced in {", w);
        Assert.Single(Regex.Matches(w, @"Enqueue\(new Request\("));
        Assert.Contains("Walked: walked", w);
        Assert.Contains("Remake: remake", w);
    }

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-7")]
    [Trait("Plan", "AC-gh122-forced-own-refit-9")]
    public void WalkSlot_Forced_Unresolved_ReturnsSkippedOwnRefitWithCode()
    {
        var w = WalkSlot;
        Assert.Contains("return \"skipped:OwnRefit:\" + OwnRefitSource.Code(why);", w);
        Assert.Contains("undo {2} first", w);
    }

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-8")]
    public void WalkSlot_Unforced_StillSkipsOwnRefit()
        => Assert.Contains("return \"skipped:\" + skip;", WalkSlot);

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-2")]
    public void RunNowFor_StillRoutesThroughWalkSlotForced()
        => Assert.Contains("WalkSlot(slot, now, resolvedOf, pref, collection.Id, all: true, tick)", Method(Harness, "internal IReadOnlyList<(string Slot, string GamePath, string Outcome)>? RunNowFor("));

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-19")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-20")]
    public void Remap_PrecedesTheDeclinedCheck_JustRefittedFirst()
    {
        var w = WalkSlot;
        Before(w, "\"just-refitted\"", "OwnRefitSource.Resolve(");
        Before(w, "OwnRefitSource.Resolve(", "pref.Declined.Contains(worn.Key)");
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-28")]
    public void RunJob_AppliesRemakeAfterReread_BeforeTheSwitch()
    {
        var run = Method(Watcher, "private async Task RunJob(");
        Before(run, "AutoRefitDecisions.Reresolved(r.Worn, now.Worn, r.Remake?.OwnRel)", "switch (reread)");
        Before(run, "Remake = AutoRefitDecisions.RemakeAfterReread(", "switch (reread)");
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-36")]
    public void Gather_SwitchesBackSettingsUnderARemake()
    {
        var g = Method(Watcher, "private Gathered? Gather(");
        Assert.Contains("AutoRefitDecisions.AsSwitchedBack(settings, remakeDir, remake)", g);
        Assert.Contains("AutoRefitDecisions.AsSwitchedBack(permanent, remakeDir, remake)", g);
    }

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-4")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-18")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-37")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-38")]
    public void EverySwitchBackExit_CallsSwitchBackToSource()
    {
        Before(Watcher, "if (parts.AlreadyFits)", "SwitchBackToSource(r, item, lead.Name, \"it already fits\", ct)");
        Assert.Contains("ct, (sizeGroup, authored, wornSize));", Method(Watcher, "private async Task<bool> SwitchToAuthorSize("));
        Assert.Equal(2, Regex.Matches(KeepEnds, "SwitchBackToSource\\(").Count);   // AlreadyFits, skin needs nothing
        Assert.Equal(5, Regex.Matches(Accessories, "SwitchBackToSource\\(").Count); // jewellery ×2, both author gates, SameFile
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-21")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-39")]
    public void SwitchBackToSource_UsesSwitchBacksAndApplyOnly()
    {
        var sb = Method(Watcher, "private async Task<bool> SwitchBackToSource(");
        Assert.Contains("AutoRefitDecisions.SwitchBacks(remake, authorSize)", sb);
        // Only while the old refit is still ticked (no reread on the accessory path, review ND-1).
        Before(sb, "on.Contains(remake.OwnOption", "foreach (var sb in AutoRefitDecisions.SwitchBacks(");
        Assert.Contains("if (body.Length > 0) Finished(item, body);", sb);
        Assert.Contains("switchBackTo: sb.Options", sb);
        Assert.Contains("Fail(r,", sb);
        Assert.DoesNotContain("Undo", sb);
        Assert.DoesNotContain("Delete", sb);
        Assert.DoesNotContain("Undo(", WalkSlot);
    }

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-35")]
    public void ApplyCallers_PassAlsoOffUnderARemake()
    {
        Assert.Contains("alsoOff: alsoOff", Method(Watcher, "private async Task<bool> LetBeOrPutBack("));
        Assert.Contains("alsoOff: r.Remake is { } remade", Method(Watcher, "private async Task<(string Root, string Option, string? Warning)?> SaveAndWear("));
        Assert.Contains("RefitCore.SelectionFor(multi, option, from, cutFrom, alsoOff)", Method(Watcher, "private async Task<string?> Apply("));
    }

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-6")]
    public void EveryAutoProvenance_CarriesGarmentRel_AndPutBackComparesTheGarment()
    {
        foreach (var src in new[] { Watcher, KeepEnds, Accessories })
            Assert.Contains("GarmentRel: r.ModRoot != null ? r.Worn.Rel : null", src);
        Assert.Contains("SameGarment(RecordedEntry(root, group, option, savePath), r.Worn.Rel, r.Forced)",
                        Method(Watcher, "private async Task<bool> LetBeOrPutBack("));
    }

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-5")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-24")]
    public void Apply_RecordsBeforeOnlyAtTheFirstSwitch()
        => Assert.Contains("if (!pref.SwitchedOn.Contains(key) && !pref.Before.ContainsKey(key))", Method(Watcher, "private async Task<string?> Apply("));

    [Fact]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-40")]
    public void UndoWorn_OnlyModDir_FiltersPiecesAndCancelSlots_AndRefusesProteusMade()
    {
        var undo = Method(Watcher, "internal void UndoWorn(string? onlyModDir, string? onlySlot = null)");
        Before(undo, "onlyModDir, onlySlot);", "CancelSlots(AutoRefitUndo.SlotsToUndo(");
        // The mod's other slots are cancelled with the one undone.
        Assert.Contains("CancelSlots(AutoRefitUndo.SlotsToUndo(allWorn.Select(kv => (kv.Key, kv.Value.ModDir)), onlyModDir, null));", undo);
        Assert.Contains("RefitModService.IsMadeByProteus(modRoot)", Method(Harness, "internal bool RunUndoFor("));
    }

    [Fact]
    [Trait("Plan", "AC-gh122-forced-own-refit-7")]
    [Trait("Plan", "AC-gh122-forced-own-refit-9")]
    [Trait("Plan", "EDGE-gh122-forced-own-refit-43")]
    public void QaDocs_ListEveryOwnRefitCode_AndTheUndoRoute_AdrAndAgents()
    {
        string qa = File.ReadAllText(Path.Combine(Dir(), "..", "docs", "agent-rules", "adversarial-qa.md"));
        foreach (var code in new[] { "made-by-hand", "proteus-mod", "unrecorded", "unreadable", "edited", "no-before", "no-source-option",
                                     "no-author-file", "ambiguous", "unsafe-path" })
            Assert.Contains($"`{code}`", qa);
        Assert.Contains("undo the later edits first", qa);
        Assert.Contains("refitWornUndo", qa);
        Assert.Contains("proteus-made-mod", qa);
        Assert.Contains("Amendment (2026-12-01, worn-refit undo)",
                        File.ReadAllText(Path.Combine(Dir(), "..", "docs", "adr", "0002-qa-harness-compile-out-and-threat-model.md")));
        Assert.Contains("runs auto refit's Undo for one worn mod", File.ReadAllText(Path.Combine(Dir(), "..", "AGENTS.md")));
    }
}
