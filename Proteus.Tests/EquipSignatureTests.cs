using System.Collections.Generic;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The equip signature decides whether a redraw recomposites: earrings and the hat now count (the hat's EQP decides
/// whether the earring may host), while Proteus's own injected carriers never do.
/// </summary>
public sealed class EquipSignatureTests
{
    private static bool OursA0053(string p) => p.Contains("a0053");

    private static readonly Dictionary<string, string> Parts = new() { ["top"] = "chara/equipment/e6020/model/c0201e6020_top.mdl" };

    private static string Sig(Dictionary<string, string> acc, List<string>? hats)
        => CompositorService.EquipSignatureOf(Parts, acc, null, null, null, hats, OursA0053);

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-7")]
    public void EarringAndHatChangesChangeTheSignature()
    {
        var acc = new Dictionary<string, string> { ["ear"] = "chara/accessory/a0003/model/c0801a0003_ear.mdl" };
        var swapped = new Dictionary<string, string> { ["ear"] = "chara/accessory/a0004/model/c0801a0004_ear.mdl" };
        var hat = new List<string> { "chara/equipment/e6101/model/c0801e6101_met.mdl" };
        var otherHat = new List<string> { "chara/equipment/e6102/model/c0801e6102_met.mdl" };

        Assert.NotEqual(Sig(acc, null), Sig(swapped, null));
        Assert.NotEqual(Sig(acc, null), Sig(new(), null));
        Assert.NotEqual(Sig(acc, null), Sig(acc, hat));
        Assert.NotEqual(Sig(acc, hat), Sig(acc, otherHat));
        Assert.Equal(Sig(acc, null), Sig(acc, new List<string>()));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-13")]
    public void OurInjectedEarringIsIgnored()
    {
        var acc = new Dictionary<string, string> { ["rir"] = "chara/accessory/a0032/model/c0801a0032_rir.mdl" };
        var withOurs = new Dictionary<string, string>(acc) { ["ear"] = "chara/accessory/a0053/model/c0801a0053_ear.mdl" };
        Assert.Equal(Sig(acc, null), Sig(withOurs, null));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-22")]
    public void HatSwapWhileOurEarringIsOnIsAChange()
    {
        var withOurs = new Dictionary<string, string> { ["ear"] = "chara/accessory/a0053/model/c0801a0053_ear.mdl" };
        var hat = new List<string> { "chara/equipment/e6101/model/c0801e6101_met.mdl" };
        Assert.Equal(Sig(new(), hat), Sig(withOurs, hat));
        Assert.NotEqual(Sig(withOurs, null), Sig(withOurs, hat));
    }
}
