using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Xunit;
using static Proteus.Tests.GlassesCarrierWiringTests;

namespace Proteus.Tests;

/// <summary>
/// The earring host and wearer-race append hosts, wired where the code needs the game (the host chooser, the shell
/// phase's EQP read, the compositor's walk caches), pinned by reading the source as <see cref="GlassesCarrierWiringTests"/>
/// does. Textual and deliberately so: change these with the code.
/// </summary>
public class EarringHostWiringTests
{
    private static string ProteusDir([CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus");

    private static string Source(string relative) => File.ReadAllText(Path.Combine(ProteusDir(), relative));

    private static string Chooser => Source("Services/SecondSkinService.HostChooser.cs");
    private static string Phase => Source("Services/CompositorService.ShellPhase.cs");

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-2")]
    public void WarnForeignAppendHostOnlyForTheFallback()
    {
        var src = Chooser;
        var calls = src.Split("WarnForeignAppendHost(").Length - 1;
        Assert.Equal(2, calls);   // the definition and the one call
        Assert.Contains("if (p.Fallback) WarnForeignAppendHost(", src);
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-1")]
    public void HostChooserClassifiesWithWearerCode()
    {
        var body = Method(Chooser, "private void AddAccessoryHosts()");
        Assert.Contains("ShellHostPolicy.Classify(loadCode, cutCode, wearerCode)", body);
        Assert.Contains("(\"ear\", \"Ears\")", body);
        Assert.Contains("if (p.NativeOnly) host = host with { NativeOnly = true };", Chooser);
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-8")]
    public void ReadHiddenPartsAddsEarFromTheDrawnHeadSlot()
    {
        var hat = Method(Phase, "private bool EarringsHiddenByHat(");
        Assert.Contains("s.Suffix == \"met\" && !s.Glasses", hat);
        Assert.Contains("EqpVisibility.EarringsHidden(", hat);
        Assert.Contains("if (EarringsHiddenByHat(overrides, vanilla)) hidden.Add(\"ear\");",
            Method(Phase, "private HashSet<string>? ReadHiddenParts("));
        Assert.Contains("earringsShown: hiddenParts?.Contains(\"ear\") != true",
            Source("Services/SecondSkinService.ShellSetBuild.cs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-21")]
    public void CarrierClaimedByUsesClaimProbeCodesPerSlot()
    {
        var src = Chooser;
        Assert.Contains("ShellHostPolicy.ClaimProbeCodes(slot, cutCode, equipCode, wearerCode)", src);
        Assert.DoesNotContain("carrierCodes", src);
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-25")]
    public void ReadHiddenPartsUsesDrawnOrFaceCodeNeverCharCode()
    {
        var hat = Method(Phase, "private bool EarringsHiddenByHat(");
        Assert.Contains("EqpVisibility.EarringWearerCode(run.compositor._drawnRaceCode, run.compositor._glamourerFaceCode)", hat);
        Assert.DoesNotContain("charCode", hat);
        Assert.DoesNotContain("CharCode", hat);
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-8")]
    public void EarDecisionComesAfterTheBodySlotLogLine()
    {
        var body = Method(Phase, "private HashSet<string>? ReadHiddenParts(");
        Before(body, "\"[Proteus] second skin: EQP hides [{0}]", "EarringsHiddenByHat(");
        Assert.Contains("EQP hides earrings", Method(Phase, "private bool EarringsHiddenByHat("));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-28")]
    public void FailedEqpReadLogsEarringsShownOncePerChange()
    {
        var src = Phase;
        Assert.Contains("SecondSkinService.LogLineChanged(ref run.compositor.lastEarringEqpLog", Method(src, "private void EarringsShownBecause("));
        Assert.Contains("earrings count as", Method(src, "private void EarringsShownBecause("));
        var read = Method(src, "private HashSet<string>? ReadHiddenParts(");
        // Every early "return null" (no blob, unreadable overrides, the catch) says why earrings count as shown.
        Assert.Equal(read.Split("return null;").Length - 1, read.Split("EarringsShownBecause(").Length - 1);
        Assert.Contains("if (!liveRead) EarringsShownBecause(", src);
        Assert.Contains("EarringsShownBecause(\"the vanilla EQP table is unreadable\")", Method(src, "private bool EarringsHiddenByHat("));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-5")]
    public void EarCarrierGoesThroughCarrierClaimedBy()
    {
        var body = Method(Chooser, "private void AddCarrierHosts()");
        Before(body, "foreach (var (slot, eqdpSlot, _) in InvisibleRing.CarrierSlots)", "CarrierClaimedBy(slot, id.ModelSet)");
        Before(body, "CarrierClaimedBy(slot, id.ModelSet)", "new ShellHostPolicy.Candidate(slot, ShellHostPolicy.Kind.Carrier)");
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-6")]
    public void SweepIteratesCarrierSlots()
    {
        var carriers = Source("Services/CompositorService.Carriers.cs");
        Assert.Contains("InvisibleRing.CarrierSlots", carriers);
        Assert.Equal(Proteus.Services.CarrierDecisions.SweepAction.Unclaimed,
            Proteus.Services.CarrierDecisions.Sweep(inUse: false, walkShowsOurs: true, recorded: false,
                glamourerSlot: null, ourItemId: 9293, walkAfterReadShowsOurs: null, msSinceOurRemoval: null));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-7")]
    public void UnresolvedEarCarrierIsNotOffered()
        => Assert.Contains("if (carrierFor(slot) is not { } id) continue;", Method(Chooser, "private void AddCarrierHosts()"));

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-8")]
    public void FullHostIsNotACandidate()
        => Assert.Contains("if (c.Mats >= SecondSkinWriter.MaxMaterials)", Method(Chooser, "private HostAccessory? ConsiderPath("));

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-7")]
    public void HeadGearCachedAndSignedEverywhereMetIs()
    {
        var dir = Path.Combine(ProteusDir(), "Services");
        foreach (var file in Directory.GetFiles(dir, "CompositorService.*.cs"))
        {
            var src = File.ReadAllText(file);
            int met = src.Split("_equippedMetModels = ").Length - 1;
            int head = src.Split("_equippedHeadModels = ").Length - 1;
            Assert.True(met == head, $"{Path.GetFileName(file)}: {met} met assignment(s), {head} head");
        }
        Assert.Contains("_bareBodyModels, _humanPartModels, _equippedHeadModels)", Source("Services/CompositorService.Timeline.cs"));
        Assert.Contains("EquipSignature(equipped, accessories, metModels, bare, humanParts, headGear)", Source("Services/CompositorService.Events.cs"));
        Assert.Contains("HeadGearModelsFromModels(s.Models!", Source("Services/CompositorService.Trigger.cs"));
    }
}
