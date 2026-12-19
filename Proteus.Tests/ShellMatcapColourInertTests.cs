using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Proteus.Services;
using Proteus.Services.Matcap;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// A row matcap is not a colour (plan overlay-row-matcap D18): the composite splits it off the rows after a binding
/// resolved them, so every colour consumer reads exactly what it read before, and only the shell build sees the pick.
/// </summary>
public class ShellMatcapColourInertTests
{
    private static ColorTableRowPreset Row(int row, ColorTableSubRowPreset? a = null, ColorTableSubRowPreset? b = null)
        => new() { Row = row, SubRowA = a, SubRowB = b };

    private static OverlayDescriptor Cloth() => new() { Layer = OverlayLayer.Gear, Shader = OverlayDescriptor.DefaultGearShader };

    private static OverlayEntry Entry() => new("Mod", "Mod", 3, true, new ProteusMetadata(), "C:\\mods\\Mod\\Proteus");

    private static string Fingerprint(ResolvedOverlay o)
    {
        var sb = new StringBuilder();
        CompositorService.FingerprintPair(sb, Entry(), o);
        return sb.ToString();
    }

    [Fact]
    public void BindingOverrideRows_SplitAfterResolution() // [AC-overlay-row-matcap-9]
    {
        // The rows a binding resolved carry the matcap; the split takes it off them and onto the pick.
        var rows = new List<ColorTableRowPreset>
        {
            Row(2, a: new() { Diffuse = "#FF0000" }),
            Row(5, b: new() { Matcap = "gold.png" }),
        };
        var split = CompositorService.SplitRowMatcap(new ResolvedOverlay(Cloth(), rows, "G", "O"));
        Assert.Equal(new ShellMatcapPick(5, false, "gold.png"), split.MatcapPick);
        Assert.Equal([2], split.ColorTableRows!.Select(r => r.Row));
        // The binding's own rows are not touched.
        Assert.Equal("gold.png", rows[1].SubRowB!.Matcap);

        // And the split runs after the binding's rows replaced the metadata's, in the composite.
        var src = File.ReadAllText(Path.Combine(Root(), "Proteus", "Services", "CompositorService.CompositeRun.cs"));
        int resolve = src.IndexOf("ovr.Resolve(o.OptionGroup, o.Option)", StringComparison.Ordinal);
        int splitAt = src.IndexOf("overlays.Select(SplitRowMatcap)", StringComparison.Ordinal);
        Assert.True(resolve > 0 && splitAt > resolve);
    }

    private static string Root()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "Proteus", "Proteus.csproj"))) dir = Path.GetDirectoryName(dir);
        return dir!;
    }

    [Fact]
    public void Fingerprint_NoMatcap_ByteIdentical() // [EDGE-overlay-row-matcap-22]
    {
        var rows = new List<ColorTableRowPreset> { Row(2, a: new() { Diffuse = "#FF0000" }) };
        var o = new ResolvedOverlay(Cloth(), rows, "G", "O");
        var expected = "Mod#3#G/O#" + int.MaxValue + "#" + JsonSerializer.Serialize(o.Descriptor) + "#"
                     + JsonSerializer.Serialize(rows) + ";";
        Assert.Equal(expected, Fingerprint(o));
        Assert.Equal(expected, Fingerprint(CompositorService.SplitRowMatcap(o)));
        Assert.DoesNotContain("Matcap", JsonSerializer.Serialize(rows));
    }

    [Fact]
    public void Fingerprint_ChangesWithPick() // [EDGE-overlay-row-matcap-37]
    {
        ResolvedOverlay With(string? image, int row = 2, bool a = false)
        {
            var sub = new ColorTableSubRowPreset { Matcap = image };
            return CompositorService.SplitRowMatcap(new ResolvedOverlay(Cloth(),
                [Row(2, a: new() { Diffuse = "#FF0000" }), Row(row, a: a ? sub : null, b: a ? null : sub)], null, null));
        }
        var gold = Fingerprint(With("gold.png"));
        Assert.NotEqual(gold, Fingerprint(With("silver.png")));
        Assert.NotEqual(gold, Fingerprint(With("gold.png", row: 4)));
        Assert.NotEqual(gold, Fingerprint(With("gold.png", a: true)));
        Assert.NotEqual(gold, Fingerprint(With(null)));
    }

    [Fact]
    public void IdSnap_RowOpacity_ColourTable_ByteIdenticalWithAndWithoutMatcap() // [EDGE-overlay-row-matcap-37]
    {
        // Every colour consumer reads ColorTableRows: after the split they are the rows the author would have without
        // the matcap, so the id snap, row opacity and the colour table build exactly as before.
        List<ColorTableRowPreset> Plain() =>
        [
            Row(2, a: new() { Diffuse = "#FF0000", Opacity = -50 }, b: new() { Diffuse = "#00FF00" }),
            Row(7, a: new() { Blend = RowBlend.Multiply, Diffuse = "#202020" }),
        ];
        var with = Plain();
        with.Add(Row(9, b: new() { Matcap = "gold.png" }));
        var split = CompositorService.SplitRowMatcap(new ResolvedOverlay(Cloth(), with, null, null));
        Assert.Equal(JsonSerializer.Serialize(Plain()), JsonSerializer.Serialize(split.ColorTableRows));
    }

    [Fact]
    public void MatcapOnARowPastSixteen_NeverColoursARow() // [EDGE-overlay-row-matcap-37]
    {
        // Hand-edited metadata naming a matcap on row 20: nothing is drawn, and the cell is not a colour row either.
        var rows = new List<ColorTableRowPreset> { Row(2, a: new() { Diffuse = "#FF0000" }), Row(20, a: new() { Matcap = "gold.png" }) };
        var split = CompositorService.SplitRowMatcap(new ResolvedOverlay(Cloth(), rows, null, null));
        Assert.Null(split.MatcapPick);
        Assert.Equal([2], split.ColorTableRows!.Select(r => r.Row));
    }

    [Fact]
    public void ColourCellWithMatcap_StaysColourCell() // [EDGE-overlay-row-matcap-37]
    {
        // A cell with a colour and a matcap keeps its colour; only the matcap goes.
        var rows = new List<ColorTableRowPreset> { Row(3, a: new() { Diffuse = "#123456", Matcap = "gold.png" }) };
        var split = CompositorService.SplitRowMatcap(new ResolvedOverlay(Cloth(), rows, null, null));
        var cell = Assert.Single(split.ColorTableRows!).SubRowA!;
        Assert.Equal("#123456", cell.Diffuse);
        Assert.Null(cell.Matcap);
        Assert.True(RenderModeInference.AnyColourCell(rows));
    }

    [Fact]
    public void AllPrintPlusMatcap_StaysPrint_NotPromoted_PrintOnlyNote() // [EDGE-overlay-row-matcap-37]
    {
        var rows = new List<ColorTableRowPreset>
        {
            Row(2, a: new() { Blend = RowBlend.Multiply, Diffuse = "#202020" }),
            Row(5, a: new() { Matcap = "gold.png" }),
        };
        Assert.True(RenderModeInference.IsPrint(rows));
        Assert.False(RenderModeInference.ShouldPromoteToGear(OverlayLayer.Skin, false, rows, aboveGear: false));
        var ctx = new Proteus.Gui.ShellMatcapContext("Mod", null, null, null, false, SkinRendered: true, CanShell: true, null, null, []);
        Assert.Equal(ShellMatcapStatus.PrintOnly, Proteus.Gui.ShellMatcapPickerModel.NoteFor(ctx, rows, 5, true, "gold.png")!.Code);
    }

    [Fact]
    public void PromotedNoRowsPlusMatcap_StaysSkinShpk_NeedsCloth() // [EDGE-overlay-row-matcap-37]
    {
        // A promoted overlay with no colour rows stays on skin.shpk; a matcap alone doesn't move it to character.shpk.
        var rows = new List<ColorTableRowPreset> { Row(5, a: new() { Matcap = "gold.png" }) };
        Assert.Equal(OverlayDescriptor.SkinShader, RenderModeInference.PromotedShader(new OverlayDescriptor(), rows));
        var promoted = new OverlayDescriptor { Layer = OverlayLayer.Gear, Shader = OverlayDescriptor.SkinShader };
        Assert.Equal(ShellMatcapStatus.NeedsCloth, ShellMatcap.Applies(promoted, ShellMatcap.Pick(rows)!));
        var ctx = new Proteus.Gui.ShellMatcapContext("Mod", null, null, null, false, SkinRendered: true, CanShell: true, null, null, []);
        Assert.Equal(ShellMatcapStatus.NeedsCloth, Proteus.Gui.ShellMatcapPickerModel.NoteFor(ctx, rows, 5, true, "gold.png")!.Code);
    }
}
