using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Bind to All's call sites, pinned by reading the source: the services and the ImGui tab can't be built in a test. The
/// decisions are unit-tested in <see cref="BindToAllTests"/>, <see cref="BindToAllGearTests"/> and
/// <see cref="PendingJsonFileTests"/>. Textual and deliberately so: change these with the code.
/// </summary>
public class BindToAllWiringTests
{
    private static string Source(string relative, [CallerFilePath] string here = "")
        => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus", relative)).Replace("\r\n", "\n");

    private static string Designs() => Source("Services/DesignBindingService.cs");
    private static string Gear() => Source("Services/GearBindingService.cs");

    /// <summary>The body of the first block whose header contains <paramref name="signature"/>, braces matched.</summary>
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

    private static string DesignSet() => Method(Designs(), "internal BindAllPart SetModInAll(");
    private static string GearSet() => Method(Gear(), "internal BindAllPart SetModInAll(");

    private static void InOrder(string text, params string[] parts)
    {
        int at = -1;
        foreach (var p in parts)
        {
            int next = text.IndexOf(p, at + 1, StringComparison.Ordinal);
            Assert.True(next > at, $"'{p}' missing or out of order");
            at = next;
        }
    }

    [Fact]
    [Trait("Plan", "AC-bind-to-all-4")]
    [Trait("Edge", "EDGE-bind-to-all-6")]
    public void Neither_side_recomposites_unpins_or_writes_penumbra()
    {
        foreach (var body in new[] { DesignSet(), GearSet(), Method(Source("Services/GearBindingEngine.cs"), "internal BindAllPut RebindMod(") })
            foreach (var banned in new[] { "Recomposite", "PresetsSuperseded", "penumbra.Set", "UnpinPreset", "Redraw", "ReleaseOrphans", "Take(" })
                Assert.DoesNotContain(banned, body);
    }

    [Fact]
    [Trait("Plan", "AC-bind-to-all-8")]
    [Trait("Edge", "EDGE-bind-to-all-7, EDGE-bind-to-all-8, EDGE-bind-to-all-14")]
    public void The_designs_live_copy_follows_outside_the_gate_and_only_while_on()
    {
        var body = DesignSet();
        var locked = Method(body, "lock (gate)");
        Assert.Contains("live = (activeDesignId ?? suspendedDesignId) is { } id && store.Bindings.ContainsKey(id);", locked);
        Assert.DoesNotContain("PutLive", locked);
        Assert.DoesNotContain("FeatureOn", locked);   // the store is written whatever the toggle says
        Assert.Contains("if (FeatureOn && live) BindToAll.PutLive(overrides, record);", body);
        InOrder(GearSet(), "engine.RebindMod(record, live: FeatureOn)", "file.SaveNow(store)");
        Assert.Single(Regex.Matches(GearSet(), "FeatureOn"));
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-20")]
    [Trait("Edge", "EDGE-bind-to-all-28")]
    public void Nothing_to_change_saves_and_copies_nothing()
    {
        InOrder(DesignSet(), "if (put.Count == 0) return new BindAllPart(0, true);", "if (put.Changed || file.Missed)", "var saved = Save();",
            "file.Flush(PendingJsonFile.FrameworkRetries)");
        InOrder(GearSet(), "if (put.Count == 0) return new BindAllPart(0, true);", "put.Changed ? file.SaveNow(store) : file.CatchUp(store)");
        Assert.Contains("lock (gate) return BindToAll.DesignsDiffer(store, record, modName);", Designs());
        Assert.Contains("internal bool BindAllChanges(ProteusModBinding record) => store.ModDiffers(record);", Gear());
        Assert.Contains("internal bool KeepBindAllCopy() => file.KeepCopy(storePath + BindToAll.CopySuffix);", Designs());
        Assert.Contains("internal bool KeepBindAllCopy() => file.KeepBindAllCopy();", Gear());
        InOrder(Method(Designs(), "private void Load()"), "catch (Exception ex)", "store = new();", "file.Unread = true;");
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-1")]
    [Trait("Edge", "EDGE-bind-to-all-3, EDGE-bind-to-all-25")]
    public void The_capture_is_strict_and_one_read()
    {
        var body = Method(Designs(), "public ProteusModBinding? TryCaptureMod(");
        Assert.Contains("if (BindToAll.LiveState(penumbra.ReadModSettings(collId, entry.ModDirectory)) is not { } live) return null;", body);
        Assert.Single(Regex.Matches(body, @"penumbra\.ReadModSettings\("));
        Assert.DoesNotContain("GetModSettings(", body);
        Assert.DoesNotContain("entry.Enabled", body);
        Assert.DoesNotContain("entry.Priority", body);
        // A mod Proteus holds: the hold's own priority, and only while Penumbra still reports the hold.
        InOrder(body, "heldTemporary.ContainsKey(modDir) && HeldNowCore(", "? held.Priority", ": live.Priority;");
        Assert.Contains("CaptureMod(entry, live.Enabled, priority, live.Options", body);
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-26")]
    public void Framework_thread_saves_wait_briefly()
    {
        var file = Source("Services/PendingJsonFile.cs");
        Assert.Contains("internal const int FrameworkRetries = 2;", file);
        Assert.Contains("public bool Now(string? json) => Owe(json) && Flush(FrameworkRetries);", file);
        Assert.Contains("Task.Run(() => Flush());", Method(file, "public void Later("));
        Assert.Contains("private bool Save() => file.Now(Serialized());", Designs());
        Assert.Contains("public bool SaveNow(GearBindingStore store) => file.Now(Serialized(store));", Source("Services/GearBindingStore.cs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-16")]
    public void A_serialization_failure_is_caught_and_reaches_the_file_as_null()
    {
        foreach (var (source, signature) in new[]
                 {
                     (Designs(), "private string? Serialized()"),
                     (Source("Services/GearBindingStore.cs"), "private string? Serialized(GearBindingStore store)"),
                 })
            InOrder(Method(source, signature), "try { return ", "catch (Exception ex)", "return null;");
        Assert.Contains("file.Later(Serialized());", Designs());
        Assert.Contains("file.Later(Serialized(store));", Source("Services/GearBindingStore.cs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-bind-to-all-29")]
    public void Unload_flushes_an_owed_design_save()
        => Assert.Contains("file.Flush();", Method(Designs(), "public void Dispose()"));

    [Fact]
    [Trait("Plan", "AC-bind-to-all-5")]
    [Trait("Also", "AC-bind-to-all-6")]
    public void The_row_button_is_armed_and_runs_after_the_table_on_the_framework_thread()
    {
        var tab = Source("Gui/ModsTab.cs");
        var draw = Method(tab, "internal void DrawModsTab()");
        InOrder(draw, "BindToAll.Block(collId.HasValue,",
            "designBindings.BootRestoreArmed || (gearCount > 0 && gearBindings.Restoring), designCount, gearCount)",
            "ProteusStyle.ArmedButton(ms.BindAllBtn, string.Format(ms.BindAllTipFmt, designCount, gearCount),",
            "block != BindAllBlock.None,", "BindAllBlock.NoCollection => Strings.Presets.NoCollection,",
            "BindAllBlock.Restoring    => ms.BindAllRestoringTip,", "_                         => ms.BindAllNothingTip,",
            "toBindAll = entry;", "ImGui.EndTable();", "if (toBindAll != null) BindModToAll(toBindAll);");
        Assert.Contains("ImGui.BeginTable(\"##mods4\", 6,", draw);
        Assert.Equal(6, Regex.Matches(draw, @"ImGui\.TableSetupColumn\(").Count);
        Assert.Contains("Plugin.Framework.RunOnFrameworkThread(", Method(tab, "private void BindModToAll("));
    }

    [Fact]
    [Trait("Plan", "AC-bind-to-all-10")]
    [Trait("Also", "AC-bind-to-all-1, AC-bind-to-all-2")]
    public void The_click_captures_copies_both_files_and_writes_both_stores()
        => InOrder(Method(Source("Gui/ModsTab.cs"), "private void BindModToAll("), "BindToAll.Run(",
            "() => designBindings.TryCaptureMod(dir),",
            "r => designBindings.BindAllChanges(r, name) || gearBindings.BindAllChanges(r),",
            "() => designBindings.KeepBindAllCopy() && gearBindings.KeepBindAllCopy(),",
            "r => designBindings.SetModInAll(r, name),",
            "gearBindings.SetModInAll,");

    [Fact]
    [Trait("Plan", "AC-bind-to-all-7")]
    [Trait("Edge", "EDGE-bind-to-all-24")]
    public void Every_click_ends_with_a_notice()
    {
        var run = Method(Source("Gui/ModsTab.cs"), "private void BindModToAll(");
        InOrder(run, "try", "BindToAll.Run(", "catch (Exception ex)", "new BindAllResult(BindAllOutcome.SaveFailed, 0, 0)",
            "_bindAllNotice = new BindAllNotice(text, result.Outcome != BindAllOutcome.Saved");
        // On the search box's own line: it can't move a row, and a long or filtered list can't hide it.
        InOrder(Method(Source("Gui/ModsTab.cs"), "internal void DrawModsTab()"), "ImGui.InputTextWithHint(\"##modFilter\"",
            "_bindAllNotice is { } bound", "ImGui.SameLine();", "ImGui.TextUnformatted(shown);", "ImGui.SetTooltip(bound.Text);",
            "if (visible.Count == 0)", "ImGui.BeginTable(\"##mods4\"");
        Assert.Contains("internal bool Restoring => glamourer.IsAvailable && tick.Baselining;", Gear());
    }
}
