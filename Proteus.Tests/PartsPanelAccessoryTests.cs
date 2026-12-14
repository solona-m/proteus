using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Gui;
using Proteus.Localization;
using Proteus.Services.PartsAccessory;
using Xunit;
using Block = Proteus.Gui.PartsPanel.AccessoryBlock;

namespace Proteus.Tests;

/// <summary>The accessory button's decisions in <see cref="PartsPanel"/>: when it is off and why, and what it says after.</summary>
public class PartsPanelAccessoryTests
{
    public static TheoryData<int, int, bool, bool, bool, bool, bool, int> Gates => new()
    {
        // ticked, nonSkin, imported, gear, editUnsaved, saving, copyRegistering → block
        { 2, 2, false, true, false, false, false, (int)Block.None },
        { 2, 2, false, true, false, true, false, (int)Block.Busy },          // this panel's save running
        { 2, 2, false, true, false, false, true, (int)Block.Busy },          // the open mod is the copy still registering
        { 2, 2, false, true, true, false, false, (int)Block.EditPending },   // an unsaved edit: never flushed
        { 2, 2, true, true, false, false, false, (int)Block.ImportedPiece },
        { 2, 2, false, false, false, false, false, (int)Block.NotGear },
        { 0, 0, false, true, false, false, false, (int)Block.NeedParts },
        { 2, 0, false, true, false, false, false, (int)Block.OnlySkin },
        { 0, 0, true, false, true, true, false, (int)Block.Busy },           // the first reason that applies wins
        { 0, 0, true, false, true, false, false, (int)Block.EditPending },
    };

    [Theory]
    [MemberData(nameof(Gates))]
    [Trait("Plan", "AC-parts-accessory-6")]
    [Trait("Plan", "EDGE-parts-accessory-4")]
    [Trait("Plan", "EDGE-parts-accessory-13")]
    [Trait("Plan", "EDGE-parts-accessory-19")]
    public void Gate_reasons(int ticked, int nonSkin, bool imported, bool gear, bool editUnsaved, bool saving, bool copying, int expected)
        => Assert.Equal((Block)expected, PartsPanel.GateFor(ticked, nonSkin, imported, gear, editUnsaved, saving, copying));

    [Fact]
    [Trait("Plan", "AC-parts-accessory-6")]
    public void Strings_exist_for_every_reason()
    {
        var texts = Enum.GetValues<Block>().Select(PartsPanel.AccessoryReason).ToList();
        Assert.All(texts, t => Assert.False(string.IsNullOrWhiteSpace(t)));
        Assert.Equal(texts.Count, texts.Distinct().Count());
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-9")]
    public void Button_label_is_the_requested_text()
        => Assert.Equal("Save the selected parts to an accessory mod", Strings.Parts.AccessoryBtn);

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-13")]
    public void AccessoryEditUnsaved_cases()
    {
        // The source must say what the button gates on: a save owed or a drag open — never the solve's Dirty flag,
        // which stays true after a save.
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "Proteus", "Gui", "PartsPanel.Accessory.cs"));
        var gate = src[src.IndexOf("private bool AccessoryEditUnsaved", StringComparison.Ordinal)..];
        gate = gate[..gate.IndexOf(';')];
        Assert.Contains("brushChangedAt >= 0", gate);
        Assert.Contains("Moving: true", gate);
        Assert.Contains("Grabbing: true", gate);
        Assert.Contains("StrokeOpen: true", gate);
        Assert.DoesNotContain("Dirty", gate);
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-4")]
    public void Save_path_never_flushes_or_writes_switches()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "Proteus", "Gui", "PartsPanel.Accessory.cs"));
        Assert.DoesNotContain("FlushPending", src);
        Assert.DoesNotContain("MeshToggleService", src);
        Assert.DoesNotContain("pending.", src);       // the staged switches are never touched
        Assert.DoesNotContain("SaveVanillaBrush", src);
        Assert.DoesNotContain("CopyVanillaForEdit", src);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-35")]
    [Trait("Plan", "EDGE-parts-accessory-19")]
    public void Capture_does_not_read_the_model()
    {
        // The model is read on the worker (the writer's topology check), never on the framework thread at capture.
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "Proteus", "Gui", "PartsPanel.Accessory.cs"));
        var capture = src[src.IndexOf("private (string Code, string Message)? StartAccessorySave", StringComparison.Ordinal)..];
        capture = capture[..capture.IndexOf("accessoryJob = Task.Run", StringComparison.Ordinal)];
        Assert.DoesNotContain("File.ReadAllBytes", capture);
        Assert.DoesNotContain("ModelPartReader.Read", capture);
        Assert.Contains("var modelParts = parts;", capture);
        Assert.Contains(".ToHashSet(", capture);      // ticks copied, not the live set
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-30")]
    [Trait("Plan", "EDGE-parts-accessory-23")]
    public void Finish_clears_ticks_only_for_the_captured_model()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "Proteus", "Gui", "PartsPanel.Accessory.cs"));
        var finish = src[src.IndexOf("private void FinishAccessorySave", StringComparison.Ordinal)..];
        finish = finish[..finish.IndexOf("internal static string AccessoryResultLine", StringComparison.Ordinal)];
        int clear = finish.IndexOf("ticked.Clear()", StringComparison.Ordinal);
        int guard = finish.IndexOf("string.Equals(ViewportKey, key", StringComparison.Ordinal);
        Assert.True(guard >= 0 && clear > guard);
        // Every failure returns before the clear.
        Assert.True(finish.IndexOf("if (!result.Ok)", StringComparison.Ordinal) < clear);
        Assert.True(finish.IndexOf("if (!made.Ok)", StringComparison.Ordinal) < clear);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-18")]
    public void Cancelled_finish_removes_unregistered_output()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "Proteus", "Gui", "PartsPanel.Accessory.cs"));
        var finish = src[src.IndexOf("private void FinishAccessorySave", StringComparison.Ordinal)..];
        int cancelled = finish.IndexOf("if (accessoryCancelled)", StringComparison.Ordinal);
        int register = finish.IndexOf("refitMods.Register", StringComparison.Ordinal);
        Assert.True(cancelled >= 0 && cancelled < register);
        Assert.Contains("PartsAccessoryWriter.RollBack(result)", finish[cancelled..register]);
        var panel = File.ReadAllText(Path.Combine(RepoRoot(), "Proteus", "Gui", "PartsPanel.cs"));
        Assert.Contains("accessoryCancelled = true", panel);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-43")]
    [Trait("Plan", "AC-parts-accessory-10")]
    public void Harness_saves_are_filed_but_never_switched_on()
    {
        var harness = File.ReadAllText(Path.Combine(RepoRoot(), "Proteus", "Gui", "PartsPanel.Harness.Accessory.cs"));
        Assert.Contains("StartAccessorySave(enable: false)", harness);
        Assert.DoesNotContain("StartAccessorySave()", harness);

        var refit = File.ReadAllText(Path.Combine(RepoRoot(), "Proteus", "Services", "RefitModService.cs"));
        var pump = refit[refit.IndexOf("internal string? Pump()", StringComparison.Ordinal)..];
        int skip = pump.IndexOf("if (!p.Enable)", StringComparison.Ordinal);
        int enable = pump.IndexOf("SetModEnabled", StringComparison.Ordinal);
        Assert.True(skip >= 0 && skip < enable);
        var branch = pump[skip..enable];
        Assert.Contains("return", branch);
        Assert.DoesNotContain("TriggerRecomposite", branch);

        var panel = File.ReadAllText(Path.Combine(RepoRoot(), "Proteus", "Gui", "PartsPanel.Accessory.cs"));
        Assert.Contains("}, enable);", panel);   // the flag reaches Register
    }

    [Fact]
    [Trait("Plan", "AC-parts-accessory-1")]
    public void Result_line_survives_the_pump()
    {
        var panel = File.ReadAllText(Path.Combine(RepoRoot(), "Proteus", "Gui", "PartsPanel.cs"));
        Assert.Contains("status = PumpStatus(madeMod)", panel);
        var accessory = File.ReadAllText(Path.Combine(RepoRoot(), "Proteus", "Gui", "PartsPanel.Accessory.cs"));
        Assert.Contains("accessoryLines[result.DirName] = status;", accessory);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-28")]
    public void Callers_wait_only_for_their_own_mod()
    {
        var copy = File.ReadAllText(Path.Combine(RepoRoot(), "Proteus", "Gui", "PartsPanel.VanillaCopy.cs"));
        Assert.Contains("refitMods.IsPendingFor(copyAwaitingEnable)", copy);
        var watcher = File.ReadAllText(Path.Combine(RepoRoot(), "Proteus", "Services", "AutoRefit", "AutoRefitWatcher.cs"));
        Assert.Contains("refitMods.IsPendingFor(dir)", watcher);
        Assert.DoesNotContain("refitMods.IsPending)", watcher + copy);
        Assert.DoesNotContain("refitMods.IsPending ", watcher + copy);
    }

    [Fact]
    [Trait("Plan", "EDGE-parts-accessory-4")]
    public void Result_line_reports_skin_left_out_and_cautions()
    {
        var r = PartsAccessoryWriter.Result.Refuse("", "") with { ModName = "Belt (Robe)", Races = ["0201"] };
        var line = PartsPanel.AccessoryResultLine(r, ["1.3"]);
        Assert.Contains("1.3", line);
        Assert.Contains(ProteusLoc.Localize("Parts.Accessory.NoDye", "Dye is not carried over."), line);
        Assert.Contains("make a switch", line);
    }

#if PROTEUS_TEST_HARNESS
    [Fact]
    [Trait("Plan", "AC-parts-accessory-10")]
    public void Harness_codes_for_every_block()
    {
        Assert.Null(PartsPanel.HarnessCode(Block.None));
        Assert.Equal((409, "studio-busy"), PartsPanel.HarnessCode(Block.EditPending));
        Assert.Equal((409, "studio-busy"), PartsPanel.HarnessCode(Block.Busy));
        Assert.Equal((409, "imported-piece"), PartsPanel.HarnessCode(Block.ImportedPiece));
        Assert.Equal((409, "not-gear"), PartsPanel.HarnessCode(Block.NotGear));
        Assert.Equal((409, "only-skin"), PartsPanel.HarnessCode(Block.OnlySkin));
        Assert.Equal((400, "invalid-field"), PartsPanel.HarnessCode(Block.NeedParts));
    }
#endif

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
