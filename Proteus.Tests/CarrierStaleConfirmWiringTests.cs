using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The stale-confirmation fix's wiring, pinned by reading the source (CompositorService cannot be built in a test; the
/// pattern of <see cref="StutterFixesWiringTests"/>). Textual and deliberately so: change these with the code.
/// </summary>
public class CarrierStaleConfirmWiringTests
{
    private static string ProteusDir([CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus");

    // [AC-ci-runner-fixes-2] Line endings normalised: the searches below spell "\n", and a CRLF checkout must read the same.
    private static string Source(string relative)
        => File.ReadAllText(Path.Combine(ProteusDir(), relative)).ReplaceLineEndings("\n");

    private static string Method(string source, string signature)
    {
        int at = source.IndexOf(signature, System.StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        int open = source.IndexOf('{', at), depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[open..(i + 1)];
        }
        Assert.Fail($"unbalanced {signature}");
        return "";
    }

    private static void Before(string body, string first, string then)
    {
        int a = body.IndexOf(first, System.StringComparison.Ordinal), b = body.IndexOf(then, System.StringComparison.Ordinal);
        Assert.True(a >= 0, $"no {first}");
        Assert.True(b >= 0, $"no {then}");
        Assert.True(a < b, $"{first} must come before {then}");
    }

    /// <summary>The text of the first <c>RunOnFrameworkThread(</c> lambda in <paramref name="body"/> that contains
    /// <paramref name="read"/>: from the call to the matching close paren.</summary>
    private static string FrameworkCallWith(string body, string read)
    {
        int from = 0;
        while (true)
        {
            int at = body.IndexOf("RunOnFrameworkThread(", from, System.StringComparison.Ordinal);
            Assert.True(at >= 0, $"no RunOnFrameworkThread call containing {read}");
            int open = at + "RunOnFrameworkThread".Length, depth = 0;
            for (int i = open; i < body.Length; i++)
            {
                if (body[i] == '(') depth++;
                else if (body[i] == ')' && --depth == 0)
                {
                    var call = body[at..(i + 1)];
                    if (call.Contains(read, System.StringComparison.Ordinal)) return call;
                    break;
                }
            }
            from = at + 1;
        }
    }

    private static string Carriers => Source("Services/CompositorService.Carriers.cs");
    private static string PostRedraw => Source("Services/CompositorService.PostRedraw.cs");
    private static string Trigger => Source("Services/CompositorService.Trigger.cs");
    private static string Events => Source("Services/CompositorService.Events.cs");
    private static string Reconcile => Method(Carriers, "private void ReconcileOneCarrier(");

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-1")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-13")]
    public void ReconcileReadsTheWalkTickFirstAndUsesTheWeighedView()
    {
        Before(Reconcile, "Interlocked.Read(ref _accessoryWalkTick)", "IsOurRingWorn(ringSlot");
        Assert.Contains("WeighCarrierEvidence(ringSlot, lastAsk, walkTick, walkShowsOurs)", Reconcile);
        Assert.Contains("CarrierDecisions.Equip(ev.WalkShowsOurs, walkFresh, ev.ProbeConfirmed,", Reconcile);
        // "Occupied by another" reads the raw walk: our own piece is never another's.
        Assert.Contains("bool occupied = RingModel(ringSlot) != null && !walkShowsOurs;", Reconcile);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-2")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-17")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-26")]
    public void EvidenceRewalkHappensOnceBeforeEquip()
    {
        Before(Reconcile, "if (ev.RewalkFirst && pass == 0)", "CarrierDecisions.Equip(");
        var block = Reconcile[Reconcile.IndexOf("if (ev.RewalkFirst && pass == 0)", System.StringComparison.Ordinal)..
                              Reconcile.IndexOf("CarrierDecisions.Equip(", System.StringComparison.Ordinal)];
        Assert.Contains("if (RefreshEquippedModels()) continue;", block);
        Assert.Contains("re-walking before asking", block);
        Assert.Contains("if (pass == 0 && !rewalked && RefreshEquippedModels()) continue;", Reconcile);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-13")]
    public void WalkTicksAreTakenAtReadTime()
    {
        // Expression-bodied: from its signature on.
        var sample = FrameworkCallWith(Trigger[Trigger.IndexOf("private DrawSample SampleDrawState(", System.StringComparison.Ordinal)..],
                                       "GetActivePlayerResourcePaths");
        Before(sample, "Environment.TickCount64", "GetActivePlayerResourcePaths");

        var refresh = Method(Trigger, "private bool RefreshEquippedModels(");
        Before(FrameworkCallWith(refresh, "GetActivePlayerModelPaths"), "Environment.TickCount64", "GetActivePlayerModelPaths");
        Assert.Contains("ApplyEquippedModels(walk.Paths, walk.Owner, walk.ReadAt)", refresh);
        Assert.Contains("ApplyEquippedModels(state.Models, state.Owner, state.ReadAtTick)", Trigger);
        Assert.Contains("NoteAccessoryWalk(readAtTick);", Method(Trigger, "private bool ApplyEquippedModels("));

        var redrawn = Method(Events, "private void OnLocalPlayerRedrawn(");
        Before(redrawn, "long walkReadAt = Environment.TickCount64;", "GetActivePlayerResourcePaths");
        Assert.Contains("NoteAccessoryWalk(walkReadAt);", redrawn);

        int at = Carriers.IndexOf("private void NoteAccessoryWalk(long readAtTick)", System.StringComparison.Ordinal);
        Assert.True(at >= 0);
        var line = Carriers[at..Carriers.IndexOf('\n', at)];
        Assert.DoesNotContain("TickCount64", line);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-2")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-8")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-9")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-23")]
    public void DrawnCheckStampsAtReadTimeBeforeItsAnchor()
    {
        var check = Method(PostRedraw, "private async Task CheckShellDrawnAsync(");
        Before(FrameworkCallWith(check, "GetActivePlayerModelPaths"), "Environment.TickCount64", "GetActivePlayerModelPaths");
        Before(check, "CarrierDecisions.IsValidWalk(models,", "if (!expected.Models.Any(models.Contains))");
        Before(check, "NoteCarrierHostsUndrawn(expected, models, modelsReadAt", "if (!expected.Models.Any(models.Contains))");
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-5")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-13")]
    public void ConfirmationIsStampedWithItsReadTime()
    {
        var check = Method(PostRedraw, "private async Task CheckShellDrawnAsync(");
        Assert.Contains("Interlocked.Exchange(ref _shellConfirmedDrawnAtTick, modelsReadAt)", check);
        Assert.DoesNotContain("Interlocked.Exchange(ref _shellConfirmedDrawnAtTick, Environment.TickCount64)", check);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-3")]
    public void SetsComeFromResolveForPerSlot()
    {
        var sets = Method(Carriers, "private IReadOnlyDictionary<string, int> CarrierSetBySlot(");
        Assert.Contains("InvisibleRing.CarrierSlots", sets);
        Assert.Contains("InvisibleRing.ResolveFor(", sets);
        Assert.Contains("CarrierDecisions.UndrawnCarrierHosts(", Method(Carriers, "private void NoteCarrierHostsUndrawn("));
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-1")]
    [Trait("Plan", "AC-carrier-stale-confirm-2")]
    public void WeighCarrierEvidencePassesAllEvidence()
    {
        var weigh = Method(Carriers, "private CarrierDecisions.CarrierEvidenceView WeighCarrierEvidence(");
        Assert.Contains("CarrierDecisions.Weigh(", weigh);
        Assert.Contains("_carrierUndrawnSeenAt", weigh);
        Assert.Contains("_shellConfirmedDrawnAtTick", weigh);
        Assert.Contains("_lastObservedRedrawTick", weigh);
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-22")]
    public void RawWalkStaysForSweepAndDesignMatching()
    {
        foreach (var sig in new[] { "private void SweepCarriers(", "private bool OurCarrierStillWorn(", "public void RemoveInjectedRing(" })
        {
            int at = Carriers.IndexOf(sig, System.StringComparison.Ordinal);
            Assert.True(at >= 0, $"no {sig}");
            // Expression-bodied or block: up to the next member.
            var rest = Carriers[at..];
            int end = rest.IndexOf("\n    /// <summary>", System.StringComparison.Ordinal);
            var body = end > 0 ? rest[..end] : rest;
            Assert.DoesNotContain("WeighCarrierEvidence", body);
            Assert.DoesNotContain("_carrierUndrawnSeenAt", body);
        }
        Assert.Contains("=> RingModel(slot) is { } p && p.Contains($\"a{modelSet:D4}\", StringComparison.OrdinalIgnoreCase);", Carriers);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-8")]
    public void OverrideLogsEvidenceAndGlamourerSlot()
    {
        Assert.Contains("if (ev.Overridden && d.Action != CarrierDecisions.EquipAction.None", Reconcile);
        Assert.Contains("_carrierOverrideLogged", Reconcile);
        Assert.Contains("saw the host gone", Reconcile);
        // The slot is read inside the guarded write's one framework visit (never a separate read: CarrierRealSlot's rule),
        // and only for an overridden verdict.
        Assert.Contains("EquipCarrierOnFramework(r.ItemId, ringSlot, ev.Overridden ? held => heldBefore = held : null)", Reconcile);
        Assert.Contains("SlotHeldKey(slot, glamourerItemBefore)", Method(Carriers, "private CarrierWrites.EquipOutcome EquipCarrierOnFramework("));
        Before(Method(Carriers, "private string? SlotHeldKey("), "glamourerItem(", "CarrierDecisions.HeldReal(");
        Assert.Contains("CarrierDecisions.NoteGlamourerSlot(heldBefore, r.ItemId)", Reconcile);
        Assert.Contains("carrier was off — asked", Reconcile);
        Assert.Contains("carrier still on in Glamourer but not drawn — asked anyway (bounded by AskCap)", Reconcile);
        Assert.Contains("Glamourer state unreadable — asked", Reconcile);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-6")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-10")]
    public void OccupiedSlotIsLoggedOnce()
    {
        Assert.Contains("which is not Proteus's — not equipping", Reconcile);
        Before(Reconcile, "_carrierOccupiedLogged.TryGetValue(", "which is not Proteus's — not equipping");
        // A piece Glamourer holds that the walk missed is refused inside the guarded write (SlotHeld), never written over.
        Before(Reconcile, "EquipCarrierOnFramework(", "if (outcome.Result == CarrierWrites.EquipResult.SlotHeld)");
    }

    [Fact]
    [Trait("Plan", "EDGE-carrier-stale-confirm-26")]
    public void NoSecondWalkInOneReconcile()
    {
        Assert.Contains("rewalked = true;", Reconcile);
        Assert.Contains("if (pass == 0 && !rewalked && RefreshEquippedModels()) continue;", Reconcile);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-6")]
    public void ConfirmationTrustedOverAWalkIsLogged()
    {
        Assert.Contains("the drawn check confirmed the shell drawn", Reconcile);
        Before(Reconcile, "_carrierConfirmTrustLogged.TryGetValue(", "the drawn check confirmed the shell drawn");
    }

    /// <summary>QA: a carrier taken off inside the ask cooldown waited silently for its retry.</summary>
    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-6")]
    public void CooldownDeferralIsLoggedOncePerAsk()
    {
        Before(Reconcile, "_carrierDeferLogged.TryGetValue(", "inside the ask cooldown, retrying in");
        Before(Reconcile, "inside the ask cooldown, retrying in", "ScheduleCarrierRetry(d.RetryMs, ringSlot);");
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-6")]
    public void RewalkExhaustedAndLostRaceAreLogged()
    {
        Assert.Contains("the walk still predates the last ask; not asking now", Reconcile);
        Assert.Contains("another reconcile took this ask", Reconcile);
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-6")]
    [Trait("Plan", "EDGE-carrier-stale-confirm-14")]
    public void SkippedCarrierRetryIsLogged()
    {
        var retry = Method(Carriers, "private void OnCarrierRetry(");
        Before(retry, "carrier retry for {0} skipped", "return;\n            }");
    }

    [Fact]
    [Trait("Plan", "AC-carrier-stale-confirm-4")]
    public void BoundsUntouched()
    {
        Assert.Equal(2, Proteus.Services.CarrierDecisions.AskCap);
        Assert.Contains("_carrierCooldowns.LeftMs(ringSlot, now, RingInjectCooldownMs)", Reconcile);
        Assert.Contains("TryBeginAsk(ringSlot, epoch, CarrierDecisions.AskCap", Reconcile);
    }
}
