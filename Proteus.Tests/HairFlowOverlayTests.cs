using System.Linq;
using System.Numerics;
using Proteus.Gui;
using Xunit;

namespace Proteus.Tests;

public class HairFlowOverlayTests
{
    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-6")]
    public void Colour_matches_the_stored_bytes()
    {
        Assert.Equal(((byte)255, (byte)128, (byte)128), HairFlowOverlay.Colour(Vector3.UnitX));
        Assert.Equal(((byte)128, (byte)0, (byte)128), HairFlowOverlay.Colour(-Vector3.UnitY));
        // The one place that encodes and the one that shows agree, over every direction.
        foreach (var d in from x in Enumerable.Range(-5, 11) from y in Enumerable.Range(-5, 11) from z in Enumerable.Range(-5, 11)
                          where x != 0 || y != 0 || z != 0 select Vector3.Normalize(new(x, y, z)))
        {
            var (r, g, b) = HairFlowOverlay.Colour(d);
            var shown = new Vector3(r, g, b) / 127.5f - Vector3.One;
            Assert.True(Vector3.Distance(shown, SyntheticHair.AsStored(d)) < 1e-4f || Vector3.Distance(Vector3.Normalize(shown), SyntheticHair.AsStored(d)) < 1e-4f,
                        $"{d}: {shown} against {SyntheticHair.AsStored(d)}");
        }
    }

    [Fact]
    [Trait("Plan", "AC-hair-flow-brush-6")]
    public void Lines_run_root_to_tip()
    {
        // Stored tip to root, so a lock hanging down stores up, and its root end is the upper one.
        var (root, tip) = HairFlowOverlay.Ends(new(0f, 1f, 0f), Vector3.UnitY, 0.2f);
        Assert.Equal(1.1f, root.Y, 5);
        Assert.Equal(0.9f, tip.Y, 5);

        var line = HairFlowOverlay.OnScreen(new(50f, 50f), new(50f, 20f), new(50f, 80f))!.Value;
        Assert.True(line.Root.Y < line.Tip.Y);
        Assert.Equal(HairFlowOverlay.LineLength, Vector2.Distance(line.Root, line.Tip), 3);
        Assert.Null(HairFlowOverlay.OnScreen(new(50f, 50f), new(50f, 50f), new(50f, 50f)));
    }

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-23")]
    public void Line_count_is_capped_and_nearest_wins()
    {
        var picker = new HairFlowOverlay.Picker();
        for (int i = 0; i < HairFlowOverlay.MaxLines * 3; i++)
            picker.Offer(new Vector2(i % 200, i / 200) * HairFlowOverlay.Cell, 5f, i);
        Assert.Equal(HairFlowOverlay.MaxLines, picker.Picked.Count());

        picker.Offer(new(1f, 1f), 9f, -1);   // behind what is there
        Assert.DoesNotContain(-1, picker.Picked);
        picker.Offer(new(1f, 1f), 2f, -2);   // in front of it, even at the cap
        Assert.Contains(-2, picker.Picked);
        Assert.DoesNotContain(0, picker.Picked);
        Assert.Equal(HairFlowOverlay.MaxLines, picker.Picked.Count());

        picker.Clear();
        picker.Offer(new(float.NaN, 1f), 1f, 7);
        Assert.Empty(picker.Picked);
    }
}
