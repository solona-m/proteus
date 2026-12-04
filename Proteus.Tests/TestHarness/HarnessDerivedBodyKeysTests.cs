using System.Text.Json;
using Proteus.TestHarness;
using Xunit;

namespace Proteus.Tests.TestHarness;

/// <summary>The harness's body keys for a refit: the size set's bodies without a table, by <c>mod:women:&lt;folder&gt;</c>.</summary>
public class HarnessDerivedBodyKeysTests
{
    [Fact]
    [Trait("Plan", "AC-size-set-installed-bodies-7")]
    [Trait("Plan", "EDGE-size-set-installed-bodies-24")]
    [Trait("Plan", "EDGE-size-set-installed-bodies-28")]
    public void Harness_takes_derived_keys_and_refuses_bad_ones()
    {
        // [AC-size-set-installed-bodies-7] [EDGE-size-set-installed-bodies-24] [EDGE-size-set-installed-bodies-28]
        using var ok = JsonDocument.Parse("""["Rue", "mod:women:LavaBod+", "mod:men:Kräuter"]""");
        var (keys, error) = HarnessRouter.ParseBodies(ok.RootElement);
        Assert.Null(error);
        Assert.Equal(["rue", "mod:women:lavabod+", "mod:men:kräuter"], keys);
        foreach (string bad in new[] { """["mod:women:lavabod+@women"]""", """["mod:men:x@women"]""", """["mod:women:a/b"]""", """["mod:women:"]""", """["mod:women:a,b"]""" })
        {
            using var doc = JsonDocument.Parse(bad);
            Assert.NotNull(HarnessRouter.ParseBodies(doc.RootElement).Error);
        }
    }
}
