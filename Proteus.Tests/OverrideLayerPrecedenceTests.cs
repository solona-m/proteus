using System.Collections.Generic;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

public class OverrideLayerPrecedenceTests
{
    private static Dictionary<string, OverlayColorOverride> Layer(params (string Mod, int Row)[] mods)
    {
        var d = new Dictionary<string, OverlayColorOverride>(System.StringComparer.OrdinalIgnoreCase);
        foreach (var (mod, row) in mods) d[mod] = new OverlayColorOverride { Top = [new ColorTableRowPreset { Row = row }] };
        return d;
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-4")]
    public void Gear_layer_beats_design_and_loses_to_preset()
    {
        var preset = Layer(("P", 1));
        var gear   = Layer(("P", 2), ("G", 2));
        var design = Layer(("P", 3), ("G", 3), ("D", 3));

        Assert.Equal(1, CompositorService.EffectiveOf(preset, gear, design, "P")!.Top![0].Row);
        Assert.Equal(2, CompositorService.EffectiveOf(preset, gear, design, "G")!.Top![0].Row);
        Assert.Equal(3, CompositorService.EffectiveOf(preset, gear, design, "D")!.Top![0].Row);
        Assert.Null(CompositorService.EffectiveOf(preset, gear, design, "none"));
        Assert.Equal(3, CompositorService.EffectiveOf(null, null, design, "g")!.Top![0].Row);

        var merged = CompositorService.MergeLayers(preset, gear, design)!;
        Assert.Equal(1, merged["P"].Top![0].Row);
        Assert.Equal(2, merged["G"].Top![0].Row);
        Assert.Equal(3, merged["D"].Top![0].Row);
        Assert.Equal(3, merged.Count);

        // Empty layers allocate nothing: the one non-empty layer comes back as it is.
        Assert.Same(design, CompositorService.MergeLayers(null, new Dictionary<string, OverlayColorOverride>(), design));
        Assert.Same(gear, CompositorService.MergeLayers<OverlayColorOverride>(null, gear, null));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-31")]
    public void Router_routes_preset_then_gear_then_design()
    {
        Assert.Equal(EditTarget.Preset, OverlayEditRouter.Route(presetGoverns: true, gearGoverns: true));
        Assert.Equal(EditTarget.Preset, OverlayEditRouter.Route(presetGoverns: true, gearGoverns: false));
        Assert.Equal(EditTarget.GearBinding, OverlayEditRouter.Route(presetGoverns: false, gearGoverns: true));
        Assert.Equal(EditTarget.DesignOrMetadata, OverlayEditRouter.Route(presetGoverns: false, gearGoverns: false));
    }
}
