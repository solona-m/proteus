using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;
using static Proteus.Tests.GlassesCarrierWiringTests;

namespace Proteus.Tests;

/// <summary>Where #160/#145/#163's decisions are wired in (the compositor can't be built in a test). Textual.</summary>
public class CarrierRealSlotWiringTests
{
    private static string ProteusDir([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus");
    private static string Source(string relative) => File.ReadAllText(Path.Combine(ProteusDir(), relative));
    private static string Carriers => Source("Services/CompositorService.Carriers.cs");
    private static string Chooser => Source("Services/SecondSkinService.HostChooser.cs");

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-1")]
    [Trait("Plan", "AC-carrier-real-slot-3")]
    public void ChooserUsesCarrierOfferBeforeTheClaimProbe()
        => Before(Method(Chooser, "private void AddCarrierHosts()"), "ShellHostPolicy.CarrierOffer(", "CarrierClaimedBy(slot, id.ModelSet)");

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-2")]
    public void ReadHiddenPartsAddsAccessoriesAfterTheEarDecision()
    {
        var phase = Source("Services/CompositorService.ShellPhase.cs");
        Before(Method(phase, "private HashSet<string>? ReadHiddenParts("), "EarringsHiddenByHat(overrides, vanilla)", "AccessoriesHiddenByGear(");
        Assert.Contains("hiddenAccessories:", Source("Services/SecondSkinService.ShellSetBuild.cs"));
        Assert.Contains("facewearHost: hosts.Count > 0, hiddenSlots)", Method(Chooser, "private List<HostAccessory> AddFallbackHosts("));
    }

    [Fact]
    [Trait("Plan", "AC-issue-sweep-e-9")]
    public void AccessoryGateUsesTheLiveGlovesAndTheDrawnPieces()
    {
        var phase = Source("Services/CompositorService.ShellPhase.cs");
        var gate = Method(phase, "private HashSet<string> AccessoriesHiddenByGear(");
        Before(gate, "EqpVisibility.GloveSet(slotVariants, equippedModels.GetValueOrDefault(\"glv\"))", "EqpVisibility.HiddenAccessories(");
        Assert.Contains("EqpVisibility.DrawnAccessories(equippedAccessories, slotVariants)", gate);
        Assert.DoesNotContain("SetOf(\"glv\")", phase);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-3")]
    public void OutcomeIsReadOnceAtTheGateAndFingerprinted()
    {
        var gate = Method(Source("Services/CompositorService.CompositeRun.cs"), "private bool GateUnchanged()");
        Before(gate, "ReadAccessoryHolders()", "BuildCompositeFingerprint(");
        var timeline = Source("Services/CompositorService.Timeline.cs");
        Assert.Matches(new Regex(@"if \(!skinOnly && accessoryHeldRead\)\s*sb\.Append\(""accunseen:""\)"), timeline);
        Assert.Contains("accessoryHeld: run.accessoryHeld", Source("Services/CompositorService.ShellPhase.cs"));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-3")]
    public void GuardReadsInsideTheWriteLambda()
    {
        Assert.Contains("CarrierWrites.GuardedEquip(", Method(Carriers, "private CarrierWrites.EquipOutcome EquipCarrierOnFramework("));
        Assert.DoesNotContain("RunOnFrameworkThread", Method(Carriers, "private string? SlotHeldKey("));
        Assert.DoesNotContain("GlamourerSlotItem(", Method(Carriers, "private void ReconcileOneCarrier("));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-3")]
    [Trait("Plan", "EDGE-carrier-real-slot-11")]
    [Trait("Plan", "EDGE-carrier-real-slot-22")]
    public void GuardRecomposeIsAmbientAndExempt()
    {
        var reconcile = Method(Carriers, "private void ReconcileOneCarrier(");
        Before(reconcile, "_heldRecompose.TryClaim(", "TriggerRecomposite(\"carrier-slot-held\", force: false, autoRedrawExempt: true)");
        Before(reconcile, "_carrierAsks.TryBeginAsk(", "_carrierCooldowns.Charge(ringSlot, now)");
        Before(reconcile, "_carrierCooldowns.Charge(ringSlot, now)", "EquipCarrierOnFramework(");
        var held = Method(reconcile, "if (outcome.Result == CarrierWrites.EquipResult.SlotHeld)");
        Assert.Contains("_carrierAsks.Undo(ringSlot);", held);
        Assert.DoesNotContain("_carrierCooldowns.Clear", reconcile);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-4")]
    [Trait("Plan", "AC-carrier-real-slot-5")]
    public void UnclaimedLineGatedOnGlamourer()
    {
        var sweep = Method(Carriers, "private void SweepCarriers(");
        Before(sweep, "CarrierDecisions.UnclaimedConfirmed(", "_unclaimedRingSlots.TryAdd(");
        Assert.Contains("walkSettledSinceRemoval", sweep);
        // At most one Glamourer read per walk tick per slot (EDGE-15): the per-walk guard comes before the read.
        Assert.Matches(@"readAt == walkTick\) break;\s*_unclaimedReadForWalk\[slot\] = walkTick;\s*var there = Glamourer\(eqdpSlot\);", sweep);
        // Settled means the walk ran past the removal plus the settle time, not before it.
        Assert.Contains("walkTick > at + CarrierDecisions.SettleMs", sweep);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-9")]
    public void RecordedSlotsAlwaysGetTheGlamourerSnapshot()
    {
        var sweep = Method(Carriers, "private void SweepCarriers(");
        Assert.Contains("if (recorded)\n", sweep.Replace("\r", ""));
        var decide = Method(Source("Services/CarrierDecisions.cs"), "public static SweepAction Sweep(");
        Before(decide, "return SweepAction.ForgetRecord;", "if (walkShowsOurs) return SweepAction.Remove;");
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-6")]
    [Trait("Plan", "EDGE-carrier-real-slot-28")]
    public void HolderReadsGoThroughReadHoldersSafely()
    {
        Assert.Contains("CarrierDecisions.ReadHoldersSafely(", Method(Carriers, "internal CarrierDecisions.AccessoryHolders? ReadAccessoryHolders()"));
        Assert.Contains("CarrierDecisions.ReadHoldersSafely(", Method(Carriers, "private string? SlotHeldKey("));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-6")]
    public void NoLockAndNoJsonLogging()
    {
        foreach (var sig in new[] { "internal CarrierDecisions.AccessoryHolders? ReadAccessoryHolders()",
                                    "private IReadOnlyDictionary<string, ulong?>? GlamourerAccessoryItems()",
                                    "private CarrierWrites.EquipOutcome EquipCarrierOnFramework(",
                                    "private IReadOnlyDictionary<string, ulong?>? GlamourerAccessoriesNow()",
                                    "private string? SlotHeldKey(" })
        {
            var body = Method(Carriers, sig);
            Assert.DoesNotContain("lock (", body);
            // No log call ever formats the Glamourer state object (character data), only ids.
            var code = Regex.Replace(body, "\"(?:[^\"\\\\]|\\\\.)*\"", "\"\"");   // the message texts may say "state"
            Assert.DoesNotMatch(new Regex(@"log\.\w+\([^;]*\b(state|GetObjectState\()"), code);
        }
    }

    [Fact]
    [Trait("Plan", "AC-carrier-real-slot-6")]
    public void OneSnapshotPerSweep()
    {
        var sweep = Method(Carriers, "private void SweepCarriers(");
        Assert.DoesNotContain("GlamourerSlotItem(", sweep);
        Assert.Equal(1, Regex.Matches(sweep, @"GlamourerAccessoryItems\(\)").Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-29")]
    public void GetStateWarnsOncePerFailureRun()
    {
        var get = Method(Source("Interop/GlamourerBridge.cs"), "public JObject? GetObjectState(");
        Assert.Contains("Interlocked.Exchange(ref getStateFailing, 1) == 0", get);
        Assert.Contains("log.Debug(", get);
        Assert.Contains("GetState recovered", get);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-17")]
    public void FailedRemovalKeepsTheRecord()
        => Assert.Matches(new Regex(@"if \(SetAccessoryOnFramework\(0, slot\)\)\s*\{[^}]*MarkCarrierRemoved\(slot\)", RegexOptions.Singleline),
                          Method(Carriers, "private void SweepCarriers("));

    [Fact]
    [Trait("Plan", "EDGE-carrier-real-slot-26")]
    public void IsEmperorItemTreatsMissingRowAsReal()
    {
        var m = Method(Source("Services/InvisibleRing.cs"), "public static bool IsEmperorItem(");
        Assert.Matches(@"sheet\.TryGetRow\(\(uint\)itemId, out var row\)\s*&&", m);   // no row: false, i.e. real
    }
}
