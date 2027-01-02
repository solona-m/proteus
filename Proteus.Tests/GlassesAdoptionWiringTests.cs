using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;
using static Proteus.Tests.GlassesCarrierWiringTests;

namespace Proteus.Tests;

/// <summary>
/// The stray-carrier take-over's wiring, pinned by reading the source (the compositor and Glamourer cannot be built in a
/// test; the pattern of <see cref="GlassesCarrierWiringTests"/>). Textual and deliberately so: change these with the code.
/// </summary>
public class GlassesAdoptionWiringTests
{
    private static string ProteusDir([CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus");

    private static string Source(string relative) => File.ReadAllText(Path.Combine(ProteusDir(), relative));

    private static string Carriers => Source("Services/CompositorService.Carriers.cs");
    private static string CompositeRun => Source("Services/CompositorService.CompositeRun.cs");
    private static string Publish => Source("Services/CompositorService.Publish.cs");
    private static string Writes => Source("Services/CarrierWrites.cs");

    private static string Adopt => Method(Carriers, "private bool AdoptCarrierGlassesIfOurs(");
    // Expression-bodied, so sliced up to the next member rather than brace-matched.
    private static string MayBeDue
        => Carriers[Carriers.IndexOf("private bool AdoptionMayBeDue(", System.StringComparison.Ordinal)..
                    Carriers.IndexOf("private bool AdoptCarrierGlassesIfOurs(", System.StringComparison.Ordinal)];
    private static string Reconcile => Method(Carriers, "private void ReconcileInvisibleGlasses(");

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-1")]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-20")]
    public void CompositeAdoptsBeforeTheGateAndTheGateDoesNotSkipIt() // [AC-glasses-adopt-carrier-1] [EDGE-glasses-adopt-carrier-20]
    {
        Before(Method(CompositeRun, "public void Run()"), "AdoptStrayGlasses();", "if (!GateUnchanged()) return;");
        var gate = Method(CompositeRun, "private bool GateUnchanged()");
        Assert.Contains("SkipUnchanged(force || adoptedThisRun", gate);
        Assert.DoesNotContain("AdoptCarrierGlassesIfOurs", gate);
        Assert.Contains("compositor.AdoptCarrierGlassesIfOurs(g, \"composite\")", CompositeRun);
        Assert.Contains("(!force || skinFingerprintAuthoritative)", CompositeRun);
    }

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-2")]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-8")]
    public void ReconcileAdoptsOutsideRemoveOnlyBeforeJudging() // [AC-glasses-adopt-carrier-2] [EDGE-glasses-adopt-carrier-8]
    {
        var body = Reconcile;
        Before(body, "!removeOnly && AdoptCarrierGlassesIfOurs(g, \"reconcile\")", "JudgeGlassesRecord(g)");
        Before(body, "!removeOnly && AdoptCarrierGlassesIfOurs(g, \"reconcile\")", "DecideGlasses(");
        Assert.Contains("adopted ? g.ItemId", body);
    }

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-3")]
    public void AdoptionMatchesTheResolvedItemIdFromGlamourer() // [AC-glasses-adopt-carrier-3]
    {
        var body = Adopt;
        Assert.Contains("WornGlassesRow()", body);
        Assert.Matches(@"GlassesRecord\.EvaluateAdoption\([^;]*g\.ItemId\)", body);
        Assert.DoesNotContain("ParseMetSet", body);
    }

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-4")]
    public void AdoptionIsGatedOnTheOption() // [AC-glasses-adopt-carrier-4]
    {
        Assert.Contains("GlassesRecord.MayAdopt(config.AutoInvisibleGlasses", MayBeDue);
        Before(Adopt, "AdoptionMayBeDue(g)", "WornGlassesRow()");
    }

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-6")]
    public void BudgetCheckedBeforeReadingTakenOnAdoptResetOnEquip() // [AC-glasses-adopt-carrier-6]
    {
        Assert.Contains("_glassesAdoptBudget.Exhausted(", MayBeDue);
        Before(Adopt, "AdoptionMayBeDue(g)", "WornGlassesRow()");
        Before(Adopt, "_glassesAdoptBudget.TryTake(", "_injectedGlasses = true");
        var equip = Reconcile[Reconcile.IndexOf("case CarrierDecisions.GlassesAction.Equip:", System.StringComparison.Ordinal)..];
        Before(equip, "_injectedGlasses = true;", "_glassesAdoptBudget.Reset();");
    }

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-6")]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-11")]
    public void LatchLogNamesNoRow() // [AC-glasses-adopt-carrier-6] [EDGE-glasses-adopt-carrier-11]
    {
        var body = Adopt;
        int at = body.IndexOf("not taking the carrier over again", System.StringComparison.Ordinal);
        Assert.True(at >= 0);
        var line = body[at..body.IndexOf(';', at)];
        Assert.DoesNotContain("#", line);
        Assert.DoesNotContain("{1}", line);
        Before(body, "SecondSkinService.LogLineChanged(ref _glassesAdoptLatchLog", "not taking the carrier over again");
    }

    [Fact]
    [Trait("Plan", "AC-glasses-adopt-carrier-7")]
    public void AdoptionLogsAtInformation() // [AC-glasses-adopt-carrier-7]
    {
        var body = Adopt;
        Before(body, "log.Information(", "taking it over as our carrier");
        Assert.Contains("Glamourer design or automation", body);
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-5")]
    public void GenerationIsCapturedAcrossTheRead() // [EDGE-glasses-adopt-carrier-5]
    {
        var body = Adopt;
        int first = body.IndexOf("Volatile.Read(ref _glassesRecordGeneration)", System.StringComparison.Ordinal);
        int read = body.IndexOf("WornGlassesRow()", System.StringComparison.Ordinal);
        int second = body.IndexOf("Volatile.Read(ref _glassesRecordGeneration)", read, System.StringComparison.Ordinal);
        int set = body.IndexOf("_injectedGlasses = true", System.StringComparison.Ordinal);
        Assert.True(first >= 0 && first < read && read < second && second < set);
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-5")]
    public void TakeOverIsSerialised() // [EDGE-glasses-adopt-carrier-5]
    {
        var body = Adopt;
        Before(body, "lock (_glassesAdoptLock)", "Volatile.Read(ref _glassesRecordGeneration) != generation");
        Before(body, "lock (_glassesAdoptLock)", "_glassesAdoptBudget.TryTake(");
        Before(body, "lock (_glassesAdoptLock)", "_injectedGlasses = true");
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-17")]
    public void OnlyThePreferredPairIsGated() // [EDGE-glasses-adopt-carrier-17]
    {
        Assert.Contains("InvisibleGlasses.IsPreferred(g)", MayBeDue);
        Before(Adopt, "InvisibleGlasses.IsPreferred(g)", "WornGlassesRow()");
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-1")]
    public void UnreadableIsNotMemoised() // [EDGE-glasses-adopt-carrier-1]
        => Before(Adopt, "case GlassesRecord.Adoption.Unreadable:", "NoteNotOurs(");

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-6")]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-23")]
    public void ForeignChangesAreCountedFromBothEvents() // [EDGE-glasses-adopt-carrier-6] [EDGE-glasses-adopt-carrier-23]
    {
        var svc = Source("Services/CompositorService.cs");
        Assert.Contains("glamourer.LocalPlayerStateChangedAny += OnGlamourerAnyChange", svc);
        Assert.Contains("glamourer.LocalPlayerStateChangedAny -= OnGlamourerAnyChange", svc);
        Assert.Contains("glamourer.LocalPlayerStateFinalized += OnGlamourerFinalized", svc);
        Assert.Contains("glamourer.LocalPlayerStateFinalized -= OnGlamourerFinalized", svc);
        var events = Source("Services/CompositorService.Events.cs");
        Assert.Contains("OnGlamourerAnyChange(Glamourer.Api.Enums.StateChangeType _) => NoteGlamourerStateChange()", events);
        Assert.Contains("OnGlamourerFinalized(Glamourer.Api.Enums.StateFinalizationType _) => NoteGlamourerStateChange()", events);
        Assert.Contains("if (!CarrierWrites.InOwnWrite) Interlocked.Increment(ref _glamourerForeignChanges);",
                        Method(Carriers, "private void NoteGlamourerStateChange()"));
        Assert.Contains("CarrierDecisions.GlassesAdoptKey(", Carriers);
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-22")]
    public void ProteusOwnGlamourerWritesAreMarkedOwn() // [EDGE-glasses-adopt-carrier-22]
    {
        var publish = Publish;
        Assert.Contains("return CarrierWrites.AsOwnWrite(glamourer.ReapplyPlayerState);",
                        Method(publish, "public bool ReloadGearInPlace(string cause, int echoMs)"));
        Assert.Contains("RunOnFrameworkThread(() => CarrierWrites.AsOwnWrite(glamourer.ReapplyPlayerState))", publish);
        Assert.DoesNotContain("RunOnFrameworkThread(glamourer.ReapplyPlayerState)", publish);
        Assert.DoesNotContain("return glamourer.ReapplyPlayerState();", publish);
        // Every reapply in Publish.cs is marked.
        Assert.Equal(Regex.Matches(publish, @"glamourer\.ReapplyPlayerState\b").Count,
                     Regex.Matches(publish, @"AsOwnWrite\(glamourer\.ReapplyPlayerState\)").Count);

        Assert.Contains("!goneAway() && AsOwnWrite(write)", Writes);
        Assert.Contains("AsOwnWrite(write) ? EquipResult.Written : EquipResult.Failed", Writes);

        // Every carrier SetGlasses/SetAccessory in Carriers.cs is inside a Guarded/GuardedEquip argument. Design binding's
        // own SetGlasses(0) (DesignBindingService) is deliberately foreign: it runs once per design apply.
        foreach (Match m in Regex.Matches(Carriers, @"glamourer\.(SetGlasses|SetAccessory)\("))
        {
            int stmt = Carriers.LastIndexOf(';', m.Index);
            var lead = Carriers[(stmt + 1)..m.Index];
            Assert.True(lead.Contains("CarrierWrites.Guarded(") || lead.Contains("CarrierWrites.GuardedEquip("),
                $"unguarded {m.Value} at {m.Index}: {lead.Trim()}");
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-9")]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-21")]
    public void RehostRecompositesShellOnly() // [EDGE-glasses-adopt-carrier-9] [EDGE-glasses-adopt-carrier-21]
    {
        var body = Reconcile;
        Before(body, "DecideGlasses(", "CarrierDecisions.GlassesAfterAdoption(d, adopted,");
        int at = body.IndexOf("case CarrierDecisions.GlassesAction.Rehost:", System.StringComparison.Ordinal);
        Assert.True(at >= 0);
        var rehost = body[at..body.IndexOf("break;", at, System.StringComparison.Ordinal)];
        Assert.Contains("TriggerRecomposite(\"invisible-glasses-adopted\", force: true, skinFingerprintAuthoritative: true,", rehost);
        Assert.Contains("autoRedrawExempt: true", rehost);
        Assert.DoesNotContain("SetGlassesOnFramework", rehost);
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-10")]
    public void EquipSignatureKeysOurSetOnTheRecord() // [EDGE-glasses-adopt-carrier-10]
        => Assert.Contains("_injectedGlasses ? InvisibleGlasses.Resolve", Method(Carriers, "private string EquipSignature("));

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-13")]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-15")]
    public void AdoptionUsesTheExistingRecord() // [EDGE-glasses-adopt-carrier-13] [EDGE-glasses-adopt-carrier-15]
    {
        Assert.Contains("_injectedGlasses = true;", Adopt);
        Assert.Contains("get => config.InjectedGlasses;", Carriers);
        Assert.Matches(@"_injectedGlasses", Method(Carriers, "RemoveInjectedGlasses("));
        Assert.Contains("_injectedGlasses", Carriers[Carriers.IndexOf("InjectedGlassesItemId", System.StringComparison.Ordinal)..]);
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-14")]
    public void AFailedRemovalKeepsTheRecord() // [EDGE-glasses-adopt-carrier-14]
    {
        var body = Reconcile;
        var remove = body[body.IndexOf("case CarrierDecisions.GlassesAction.Remove:", System.StringComparison.Ordinal)..];
        Before(remove, "if (!SetGlassesOnFramework(0)) return;", "_injectedGlasses = false");
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-18")]
    public void IdleEarlyOutPassesTheAdoptableCarrier() // [EDGE-glasses-adopt-carrier-18]
    {
        var idle = Method(Source("Services/CompositorService.Trigger.cs"), "private bool IdleEarlyOut(");
        Assert.Contains("adoptableCarrier: InvisibleGlasses.Resolve(Plugin.DataManager, log) is { } g && AdoptionMayBeDue(g)", idle);
        Assert.DoesNotContain("WornGlassesRow", MayBeDue);
    }

    [Fact]
    [Trait("Plan", "EDGE-glasses-adopt-carrier-19")]
    public void GraceRecheckIsScheduledOnceGuardedAndNotGatedOnTheShell() // [EDGE-glasses-adopt-carrier-19]
    {
        var adopt = Adopt;
        Before(adopt, "GlassesRecord.GraceRecheckDelayMs(", "RecheckGlassesAdoption(");
        Before(adopt, "Interlocked.Exchange(ref _glassesAdoptRecheckFor", "RecheckGlassesAdoption(");
        var recheck = Method(Carriers, "private void RecheckGlassesAdoption(");
        Assert.Contains("_disposed", recheck);
        Assert.Contains("!config.PluginEnabled", recheck);
        Assert.Contains("_compositesInFlight", recheck);
        Assert.Contains("catch (Exception ex)", recheck);
        Assert.Contains("log.Debug(", recheck);
        Assert.Contains("ReconcileInvisibleGlasses(_lastGearWanted", recheck);
        Assert.DoesNotContain("_secondSkinActive", recheck);
    }
}
