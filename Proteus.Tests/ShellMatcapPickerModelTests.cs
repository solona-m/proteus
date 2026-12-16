using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Proteus.Gui;
using Proteus.Services;
using Proteus.Services.Matcap;
using Xunit;

namespace Proteus.Tests;

/// <summary>The row matcap picker's decisions, free of ImGui (plan overlay-row-matcap D7–D13).</summary>
public class ShellMatcapPickerModelTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "proteus-mcap-picker-" + Guid.NewGuid().ToString("N"));
    private string Sidecar => Path.Combine(dir, "Mod", "Proteus");
    private string Library => Path.Combine(dir, "Proteus", "Matcaps");

    public ShellMatcapPickerModelTests()
    {
        Directory.CreateDirectory(Path.Combine(Sidecar, "Matcaps"));
        Directory.CreateDirectory(Library);
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch { /* best effort */ }
    }

    private ShellMatcapContext Ctx(bool skin = false, bool binding = false, bool canShell = true,
                                   IReadOnlyList<ShellMatcapOutcome>? outcomes = null, IReadOnlyList<MatcapImage>? pack = null)
        => new("Mod", "G", "O", Sidecar, binding, skin, canShell, Library, pack, outcomes ?? []);

    private static ColorTableRowPreset Row(int row, ColorTableSubRowPreset? a = null, ColorTableSubRowPreset? b = null)
        => new() { Row = row, SubRowA = a, SubRowB = b };

    private static ShellMatcapOutcome Outcome(string status, int row = 3, string sub = "A", string image = "gold.png",
                                              int rowTexels = 200, int cut = 0)
        => new("Mod", "G", "O", row, sub, image, status, rowTexels, cut, 0);

    [Fact]
    public void Enabled_ForClothOverlayRows_ListsNoneModLibraryPack() // [AC-overlay-row-matcap-1]
    {
        File.WriteAllBytes(Path.Combine(Sidecar, "Matcaps", "own.png"), [1]);
        File.WriteAllBytes(Path.Combine(Library, "lib.dds"), [1]);
        var pack = new List<MatcapImage> { new("pack.tex", Path.Combine(dir, "pack.tex"), false, FromPack: true) };
        var ctx = Ctx(pack: pack);
        Assert.True(ShellMatcapPickerModel.Visible(ctx, RenderMode.Cloth));
        Assert.False(ShellMatcapPickerModel.OnlyNone(ctx));
        var entries = ShellMatcapPickerModel.Entries(ctx);
        Assert.Equal(["own.png", "lib.dds", "pack.tex"], entries.Select(e => e.Name));
        Assert.True(entries[0].FromMod);
        Assert.True(entries[2].FromPack);
    }

    [Fact]
    public void Lists_OnlyPngDdsTex() // [EDGE-overlay-row-matcap-36]
    {
        foreach (var n in new[] { "a.png", "b.jpg", "c.bmp", "d.tga", "e.dds", "f.tex", "g.jpeg" })
            File.WriteAllBytes(Path.Combine(Library, n), [1]);
        Assert.Equal(["a.png", "e.dds", "f.tex"], ShellMatcapPickerModel.Entries(Ctx()).Select(e => e.Name));
    }

    [Fact]
    public void Hidden_InGlow() // [EDGE-overlay-row-matcap-9]
    {
        Assert.False(ShellMatcapPickerModel.Visible(Ctx(), RenderMode.Glow));
        Assert.True(ShellMatcapPickerModel.Visible(Ctx(), RenderMode.Skin));
    }

    [Fact]
    public void NoContext_AtContentAndMasks() // [EDGE-overlay-row-matcap-11]
    {
        Assert.False(ShellMatcapPickerModel.Visible(null, RenderMode.Cloth));
        // The two overlay call sites pass one; content (~1211) and Masks (~2103) don't.
        var src = File.ReadAllText(Path.Combine(Root(), "Proteus", "Gui", "StatusWindow.cs"));
        Assert.Equal(2, CountOf(src, "matcap: MatcapContext("));
        Assert.Equal(4, CountOf(src, "ColorTableEditor.DrawRows("));
    }

    private static int CountOf(string s, string what)
    {
        int n = 0, at = 0;
        while ((at = s.IndexOf(what, at, StringComparison.Ordinal)) >= 0) { n++; at += what.Length; }
        return n;
    }

    private static string Root()
    {
        var d = AppContext.BaseDirectory;
        while (d != null && !File.Exists(Path.Combine(d, "Proteus", "Proteus.csproj"))) d = Path.GetDirectoryName(d);
        return d!;
    }

    [Fact]
    public void SkinRendered_DisabledExceptNone_NoteNeedsCloth() // [AC-overlay-row-matcap-8]
    {
        var ctx = Ctx(skin: true);
        Assert.True(ShellMatcapPickerModel.OnlyNone(ctx));
        var rows = new List<ColorTableRowPreset> { Row(3, a: new() { Diffuse = "#FF0000", Matcap = "gold.png" }) };
        Assert.Equal(ShellMatcapStatus.NeedsCloth, ShellMatcapPickerModel.NoteFor(ctx, rows, 3, true, "gold.png")!.Code);
        // Nothing to say about a sub-row with no matcap.
        Assert.Null(ShellMatcapPickerModel.NoteFor(ctx, rows, 3, false, null));
    }

    [Fact]
    public void AutoAndPinnedSkin_NeedsCloth() // [EDGE-overlay-row-matcap-10]
    {
        // Whether the skin layer is chosen automatically or pinned, the overlay renders on the skin: needs-cloth.
        var rows = new List<ColorTableRowPreset> { Row(3, a: new() { Matcap = "gold.png" }) };
        Assert.False(RenderModeInference.ShouldPromoteToGear(OverlayLayer.Skin, pinned: false, rows, aboveGear: false));
        Assert.False(RenderModeInference.ShouldPromoteToGear(OverlayLayer.Skin, pinned: true, rows, aboveGear: false));
        Assert.Equal(ShellMatcapStatus.NeedsCloth, ShellMatcapPickerModel.NoteFor(Ctx(skin: true), rows, 3, true, "gold.png")!.Code);
        // Once a composite built it as a shell anyway (a promotion), the outcome speaks and the picker is open.
        var built = Ctx(skin: true, outcomes: [Outcome(ShellMatcapStatus.Drawn, cut: 50)]);
        Assert.False(ShellMatcapPickerModel.OnlyNone(built));
        Assert.Equal(ShellMatcapStatus.Drawn, ShellMatcapPickerModel.NoteFor(built, rows, 3, true, "gold.png")!.Code);
        // An outcome that itself says "no shell here" doesn't open it.
        Assert.True(ShellMatcapPickerModel.OnlyNone(Ctx(skin: true, outcomes: [Outcome(ShellMatcapStatus.NeedsCloth)])));
        Assert.True(ShellMatcapPickerModel.OnlyNone(Ctx(skin: true, outcomes: [Outcome(ShellMatcapStatus.NotCloth)])));
    }

    [Fact]
    public void NeverShell_PrintOnly_NoShellSurface_Notes() // [EDGE-overlay-row-matcap-34]
    {
        var print = new List<ColorTableRowPreset>
        {
            Row(2, a: new() { Blend = RowBlend.Multiply, Diffuse = "#101010" }),
            Row(3, a: new() { Matcap = "gold.png" }),
        };
        Assert.Equal(ShellMatcapStatus.PrintOnly, ShellMatcapPickerModel.NoteFor(Ctx(skin: true), print, 3, true, "gold.png")!.Code);
        Assert.Equal(ShellMatcapStatus.NoShellSurface,
            ShellMatcapPickerModel.NoteFor(Ctx(skin: true, canShell: false), print, 3, true, "gold.png")!.Code);
    }

    [Fact]
    public void Note_Drawn_ShowsPercentOfRow() // [AC-overlay-row-matcap-4]
    {
        var ctx = Ctx(outcomes: [Outcome(ShellMatcapStatus.Drawn, rowTexels: 400, cut: 300)]);
        var note = ShellMatcapPickerModel.NoteFor(ctx, [], 3, true, "gold.png")!;
        Assert.Equal(ShellMatcapStatus.Drawn, note.Code);
        Assert.Equal(75, note.Percent);
        // Another image on the same sub-row has no outcome yet.
        Assert.Equal(ShellMatcapPickerModel.Pending, ShellMatcapPickerModel.NoteFor(ctx, [], 3, true, "silver.png")!.Code);
        // Another option's outcome is not this one's.
        var other = new ShellMatcapContext("Mod", "G", "Other", Sidecar, false, false, true, Library, null, ctx.Outcomes);
        Assert.Equal(ShellMatcapPickerModel.Pending, ShellMatcapPickerModel.NoteFor(other, [], 3, true, "gold.png")!.Code);
    }

    [Fact]
    public void Note_ShowsReasonForEachStatus() // [AC-overlay-row-matcap-7]
    {
        foreach (var status in ShellMatcapStatus.All.Where(s => s != ShellMatcapStatus.Drawn))
        {
            var note = ShellMatcapPickerModel.NoteFor(Ctx(outcomes: [Outcome(status)]), [], 3, true, "gold.png")!;
            Assert.Equal(status, note.Code);
            // Every code has its own text (a missing one would fall back to "failed").
            var text = ColorTableEditor.NoteText(note);
            Assert.False(string.IsNullOrWhiteSpace(text));
            if (status != ShellMatcapStatus.Failed)
                Assert.NotEqual(ColorTableEditor.NoteText(new(ShellMatcapStatus.Failed)), text);
        }
        Assert.False(string.IsNullOrWhiteSpace(ColorTableEditor.NoteText(new(ShellMatcapPickerModel.Pending))));
    }

    [Fact]
    public void Pick_OnSecondRow_ReportsMovedNote() // [AC-overlay-row-matcap-2]
    {
        var rows = new List<ColorTableRowPreset> { Row(2, a: new() { Matcap = "gold.png" }) };
        var moved = ShellMatcapPickerModel.Apply(rows, 6, false, "silver.png");
        Assert.Equal((2, true), moved);
        Assert.Equal(new ShellMatcapPick(6, false, "silver.png"), ShellMatcap.Pick(rows));
        // The cell that held only the moved matcap is gone.
        Assert.DoesNotContain(rows, r => r.Row == 2);
        Assert.Contains("2A", ColorTableEditor.NoteText(new(ShellMatcapPickerModel.Moved, Arg: "2A")));
    }

    [Fact]
    public void Pick_None_ClearsAndDropsBlankCell() // [AC-overlay-row-matcap-3]
    {
        var rows = new List<ColorTableRowPreset> { Row(2, a: new() { Matcap = "gold.png" }, b: new() { Diffuse = "#FFFFFF" }) };
        Assert.Null(ShellMatcapPickerModel.Apply(rows, 2, true, null));
        Assert.Null(ShellMatcap.Pick(rows));
        Assert.Null(rows.Single().SubRowA);
        Assert.NotNull(rows.Single().SubRowB);
    }

    [Fact]
    public void Pick_FromModImage_NeedsNoCopy() // [AC-overlay-row-matcap-5]
    {
        var own = new MatcapImage("own.png", Path.Combine(Sidecar, "Matcaps", "own.png"), FromMod: true);
        var lib = new MatcapImage("lib.png", Path.Combine(Library, "lib.png"), FromMod: false);
        var pack = new MatcapImage("pack.png", Path.Combine(dir, "pack.png"), false, FromPack: true);
        Assert.False(ShellMatcapPickerModel.NeedsCopy(Ctx(), own));
        Assert.True(ShellMatcapPickerModel.NeedsCopy(Ctx(), lib));
        Assert.True(ShellMatcapPickerModel.NeedsCopy(Ctx(), pack));
        Assert.False(ShellMatcapPickerModel.NeedsCopy(Ctx(), null));
    }

    [Fact]
    public void Binding_StoresNameWithoutCopy() // [EDGE-overlay-row-matcap-12]
    {
        var lib = new MatcapImage("lib.png", Path.Combine(Library, "lib.png"), FromMod: false);
        Assert.False(ShellMatcapPickerModel.NeedsCopy(Ctx(binding: true), lib));
        var rows = new List<ColorTableRowPreset>();
        ShellMatcapPickerModel.Apply(rows, 3, true, lib.Name);
        Assert.Equal("lib.png", rows.Single().SubRowA!.Matcap);
    }

    [Fact]
    public void Paste_KeepsOne_MovesFromTheOtherRow() // [AC-overlay-row-matcap-2]
    {
        var rows = new List<ColorTableRowPreset>
        {
            new() { Row = 2, SubRowA = new() { Matcap = "old.png" } },
            new() { Row = 5, SubRowB = new() { Diffuse = "#FF0000", Matcap = "new.png" } },   // as pasted onto 5B
        };
        var moved = ShellMatcapPickerModel.AfterPaste(rows, 5, false, true, matcapAllowed: true);
        Assert.Equal((2, true), moved);
        Assert.Equal(new ShellMatcapPick(5, false, "new.png"), ShellMatcap.Pick(rows));
        Assert.DoesNotContain(rows, r => r.Row == 2);   // the old cell held only the matcap: dropped
    }

    [Fact]
    public void Paste_RowWithTwoMatcaps_KeepsA() // [AC-overlay-row-matcap-2]
    {
        var rows = new List<ColorTableRowPreset>
        {
            new() { Row = 4, SubRowA = new() { Matcap = "a.png" }, SubRowB = new() { Diffuse = "#00FF00", Matcap = "b.png" } },
        };
        ShellMatcapPickerModel.AfterPaste(rows, 4, true, true, matcapAllowed: true);
        var r = rows.Single();
        Assert.Equal("a.png", r.SubRowA!.Matcap);
        Assert.Null(r.SubRowB!.Matcap);
        Assert.Equal("#00FF00", r.SubRowB.Diffuse);
    }

    [Fact]
    public void Paste_IntoAnEditorWithNoPicker_StripsTheMatcap() // [EDGE-overlay-row-matcap-7]
    {
        var rows = new List<ColorTableRowPreset>
        {
            new() { Row = 3, SubRowA = new() { Diffuse = "#123456", Matcap = "x.png" }, SubRowB = new() { Matcap = "y.png" } },
        };
        Assert.Null(ShellMatcapPickerModel.AfterPaste(rows, 3, true, true, matcapAllowed: false));
        var r = rows.Single();
        Assert.Null(r.SubRowA!.Matcap);
        Assert.Equal("#123456", r.SubRowA.Diffuse);
        Assert.Null(r.SubRowB);   // held only the matcap: dropped as blank
    }

    [Fact]
    public void Apply_RefusesAnInvalidName() // [EDGE-overlay-row-matcap-7]
    {
        var rows = new List<ColorTableRowPreset>();
        Assert.Null(ShellMatcapPickerModel.Apply(rows, 3, true, "..\\..\\x.png"));
        Assert.Empty(rows);
    }

    [Fact]
    public void CopyFailed_StoresNameAndWarns() // [EDGE-overlay-row-matcap-24]
    {
        var copies = new ShellMatcapCopies();
        var slot = new ShellMatcapPickerModel.Slot("Mod", "G", "O", 3, true);
        copies.Start(slot, "lib.png", Sidecar, Path.Combine(Library, "lib.png"),
                     (_, _) => new ShellMatcapFiles.Copied(null, "access denied"));
        var done = Drain(copies, 1);
        Assert.Equal("access denied", done.Single().Result.Error);
        Assert.Contains("lib.png", ColorTableEditor.NoteText(new(ShellMatcapPickerModel.CopyFailed, Arg: "lib.png")));
    }

    [Fact]
    public void CopyCompletion_StaleSequenceDropped_LastPickWins() // [EDGE-overlay-row-matcap-35]
    {
        var copies = new ShellMatcapCopies();
        var slot = new ShellMatcapPickerModel.Slot("Mod", "G", "O", 3, true);
        var first = copies.Begin(slot);
        var second = copies.Begin(slot);
        copies.Complete(new(slot, first, "a.png", new("a.png", null)));
        copies.Complete(new(slot, second, "b.png", new("b (2).png", null)));
        var done = copies.Drain();
        Assert.Equal("b.png", done.Single().Requested);

        // A pick of None (no copy) after a copy started makes that copy stale too.
        var third = copies.Begin(slot);
        copies.Begin(slot);
        copies.Complete(new(slot, third, "c.png", new("c.png", null)));
        Assert.Empty(copies.Drain());
    }

    [Fact]
    public void CopyCompletion_AnotherOverlaysEditor_LeavesItHeld_ForItsOwn() // [EDGE-overlay-row-matcap-35]
    {
        var copies = new ShellMatcapCopies();
        var x = new ShellMatcapPickerModel.Slot("ModX", "", "", 3, true);
        var y = new ShellMatcapPickerModel.Slot("ModY", "", "", 3, true);
        copies.Complete(new(x, copies.Begin(x), "gold.png", new("gold (2).png", null)));
        copies.Complete(new(y, copies.Begin(y), "red.png", new("red.png", null)));

        // Overlay Y's editor draws first in the frame: it takes only its own.
        var forY = copies.Drain(s => s.Mod == "ModY");
        Assert.Equal("red.png", forY.Single().Requested);
        // X's clash rename is still there for X's editor, later in the frame or a later frame.
        Assert.Empty(copies.Drain(s => s.Mod == "ModY"));
        var forX = copies.Drain(s => s.Mod == "ModX");
        Assert.Equal("gold (2).png", forX.Single().Result.StoredName);
        Assert.Empty(copies.Drain());
    }

    private static List<ShellMatcapCopies.Done> Drain(ShellMatcapCopies copies, int count)
    {
        var all = new List<ShellMatcapCopies.Done>();
        var until = DateTime.UtcNow.AddSeconds(10);
        while (all.Count < count && DateTime.UtcNow < until)
        {
            all.AddRange(copies.Drain());
            if (all.Count < count) Thread.Sleep(10);
        }
        return all;
    }
}
