using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using static Proteus.Services.ShellHostAllocation;

namespace Proteus.Tests;

/// <summary>
/// Race-specific (native) pieces on worn accessories that load at the wearer's own race, and the earring as their
/// preferred host. Hosts are built through <see cref="ShellHostAllocation.HostFor"/>, the mapper ShellSetBuild uses, from
/// the paths in the reported player's log (Miqo'te F: cut c0201, rings loading as c0801).
/// </summary>
public sealed class ShellHostNativeHostsTests
{
    private const string RirPath = "chara/accessory/a0032/model/c0801a0032_rir.mdl";
    private const string RilPath = "chara/accessory/a0134/model/c0801a0134_ril.mdl";
    private const string NekPath = "chara/accessory/a0081/model/c0201a0081_nek.mdl";

    private static readonly Host Glasses =
        HostFor(0, false, "met", "equipment", 'e', "chara/equipment/e5521/model/c0801e5521_met.mdl", false);
    private static Host Carrier(string slot) => HostFor(0, false, slot, "accessory", 'a', null, false);
    private static readonly Host Nek = HostFor(2, true, "nek", "accessory", 'a', NekPath, false);
    private static readonly Host Rir = HostFor(5, true, "rir", "accessory", 'a', RirPath, true);
    private static readonly Host Ril = HostFor(3, true, "ril", "accessory", 'a', RilPath, true);
    private static readonly Host WornCutRing = HostFor(2, true, "rir", "accessory", 'a',
        "chara/accessory/a0031/model/c0201a0031_rir.mdl", false);
    private static readonly Host WornOwnRaceEar = HostFor(2, true, "ear", "accessory", 'a',
        "chara/accessory/a0003/model/c0801a0003_ear.mdl", true);

    private static readonly Surface Body = SurfaceFor(new ShellSurfaceKey(ShellSurfaceKind.Body, ""));
    private static readonly Surface Face = SurfaceFor(new ShellSurfaceKey(ShellSurfaceKind.Face, "0801"));
    private static readonly Surface Hair = SurfaceFor(new ShellSurfaceKey(ShellSurfaceKind.Hair, "0801"));
    private static readonly Surface Native0801 = SurfaceFor(new ShellSurfaceKey(ShellSurfaceKind.Native, "0801"));
    private static readonly Surface Native1401 = SurfaceFor(new ShellSurfaceKey(ShellSurfaceKind.Native, "1401"));

    private static int[] Layers(params (int Surface, int Count)[] runs)
        => runs.SelectMany(r => Enumerable.Repeat(r.Surface, r.Count)).ToArray();

    private static Unit[] Units(int surface, int count, bool effectOnly = false, bool carriesEffect = false)
        => Enumerable.Repeat(new Unit(surface, effectOnly, carriesEffect), count).ToArray();

    private static int[] UnitsOn(State s, int host) => s.ContentWork.Where(w => w.HostIdx == host).Select(w => w.Unit).ToArray();
    private static int[] LayersOn(State s, int host) => s.Work.Where(w => w.HostIdx == host).Select(w => w.LayerIdx).ToArray();

    // ── the reported case ────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-1")]
    public void ReportedMiqoteCase_NativeLeftoversPlacedOnOwnRaceRings()
    {
        // glasses (held by a face layer), the c0201 necklace, the bracelet carrier, and the two c0801 rings.
        Host[] hosts = [Glasses, Nek, Carrier("wrs"), Rir, Ril];
        Surface[] surfaces = [Body, Face, Native0801];
        var s = Run(hosts, surfaces, Layers((1, 1)), Units(2, 12), 36);

        Assert.Empty(s.ContentUnhosted);
        Assert.Equal(10, UnitsOn(s, 2).Length);          // the bracelet carrier first
        Assert.Equal([10, 11], UnitsOn(s, 3));             // the leftovers on the c0801 ring
        Assert.Empty(UnitsOn(s, 1));                       // never the c0201 necklace

        // Today's chooser: the rings held back (not offered at all).
        var today = Run([Glasses, Nek, Carrier("wrs")], surfaces, Layers((1, 1)), Units(2, 12), 36);
        Assert.Equal(2, today.ContentUnhosted.Count);
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-1")]
    public void OwnRaceRingTakesOnlyItsOwnRacesNativeSurface()
    {
        Assert.True(MayCarry(Rir, Native0801));
        Assert.False(MayCarry(Rir, Native1401));
        Assert.False(MayCarry(Nek, Native0801));
        Assert.True(MayCarry(Carrier("wrs"), Native1401));
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-1")]
    public void HostForMapsChooserHosts()
    {
        Assert.Equal(new Host(5, Carrier: false, FacewearCarrier: false, EffectCarrier: false, NativeOnly: true,
            LoadCode: "0801", Earring: false), Rir);
        Assert.Equal(new Host(10, Carrier: true, FacewearCarrier: false, EffectCarrier: true, NativeOnly: false,
            LoadCode: null, Earring: true), Carrier("ear"));
        Assert.True(Glasses.FacewearCarrier);
        Assert.Null(Glasses.LoadCode);
        var wornCutEar = HostFor(1, true, "ear", "accessory", 'a', "chara/accessory/a0003/model/c0201a0003_ear.mdl", false);
        Assert.Equal("0201", wornCutEar.LoadCode);
        Assert.True(wornCutEar.Earring);
        Assert.False(wornCutEar.NativeOnly);

        Assert.Equal("0801", Native0801.NativeCode);
        Assert.True(Native0801.CarrierOnly);
        Assert.Null(Body.NativeCode);
        Assert.Null(Face.NativeCode);
        Assert.True(Face.Face);
    }

    // ── native-only hosts carry nothing else ─────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-2")]
    public void NativeOnlyHostNeverTakesBodyLayersOrBodyContent()
    {
        Host[] hosts = [Nek, Carrier("wrs"), Rir];
        var s = Run(hosts, [Body], Layers((0, 30)), Units(0, 3), 36);

        Assert.Empty(LayersOn(s, 2));
        Assert.Empty(UnitsOn(s, 2));
        Assert.Equal(18, s.Work.Count);                    // 8 + 10: the rest drop
        Assert.Contains(29, s.Work.Select(w => w.LayerIdx)); // the mask (top layer) is placed
        Assert.Equal(Enumerable.Range(0, 12), s.Dropped);   // the bottom layers drop
        Assert.Equal(3, s.ContentUnhosted.Count);
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-2")]
    public void NativeOnlyHostNeverTakesFaceOrHair()
    {
        var s = Run([Rir], [Body, Face, Hair], [], [new Unit(1, false, false), new Unit(2, false, false)], 36);
        Assert.Equal(2, s.ContentUnhosted.Count);
        Assert.False(MayCarry(Rir, Face));
        Assert.False(MayCarry(Rir, Hair));
    }

    // ── the earring first for native pieces ──────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-4")]
    public void NativePiecesTakeTheEarringCarrierFirst()
    {
        Host[] hosts = [Glasses, Carrier("rir"), Carrier("ril"), Carrier("wrs"), Carrier("nek"), Carrier("ear")];
        var s = Run(hosts, [Body, Native0801], [], Units(1, 3), 36);
        Assert.Equal([0, 1, 2], UnitsOn(s, 5));
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-4")]
    public void NativePiecesSpillFromEarringInListOrder()
    {
        Host[] hosts = [Glasses, Carrier("rir"), Carrier("ear")];
        var s = Run(hosts, [Body, Native0801], [], Units(1, 14), 36);
        Assert.Equal(10, UnitsOn(s, 2).Length);
        Assert.Equal(4, UnitsOn(s, 0).Length);              // then the glasses
        Assert.Empty(UnitsOn(s, 1));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-16")]
    public void WornWearerRaceEarringIsPreferredForNative()
    {
        Host[] hosts = [Glasses, Carrier("wrs"), WornOwnRaceEar];
        var s = Run(hosts, [Body, Native0801], [], Units(1, 3), 36);
        Assert.Equal([0, 1, 2], UnitsOn(s, 2));
    }

    // ── the body reaches the earring last ────────────────────────────────────────

    private static readonly Host WornRing8 = new(8, Carrier: false, FacewearCarrier: false, EffectCarrier: false);
    private static readonly Host RingCarrier = new(10, Carrier: true, FacewearCarrier: false, EffectCarrier: true);
    private static readonly Host LegacyGlasses = new(10, Carrier: true, FacewearCarrier: true, EffectCarrier: false);

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-5")]
    public void BodyReachesTheEarringOnlyAfterEveryOtherHost()
    {
        // F1 of ShellHostAllocationTests plus an earring carrier at the end.
        Host[] hosts = [LegacyGlasses, WornRing8, WornRing8, RingCarrier, RingCarrier, Carrier("ear")];
        var s = Run(hosts, [Body], Layers((0, 25)), [], 36);
        Assert.Equal(Enumerable.Range(15, 10), LayersOn(s, 0));
        Assert.Equal(Enumerable.Range(7, 8), LayersOn(s, 1));
        Assert.Equal(Enumerable.Range(0, 7), LayersOn(s, 2));
        Assert.Empty(LayersOn(s, 5));

        // Every other host full (46 slots): only then does the earring take the bottom layers.
        var full = Run(hosts, [Body], Layers((0, 50)), [], 60);
        Assert.Equal([0, 1, 2, 3], LayersOn(full, 5));
        Assert.Empty(full.Dropped);
    }

    // ── the facewear reservation ─────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-6")]
    public void FaceReservationUnchangedWithEarringPresent()
    {
        Host[] hosts = [LegacyGlasses, RingCarrier, RingCarrier, RingCarrier, RingCarrier, Carrier("ear")];
        var s = Run(hosts, [Body, Face], Layers((0, 12), (1, 2)), [], 36);
        Assert.Equal([12, 13], LayersOn(s, 0));
        Assert.Equal(new FacewearHold(0, 1, 2), s.Reservation);
        Assert.Empty(LayersOn(s, 5));
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-6")]
    public void NoReservationWhenOnlyNativeOnlyHostsRemain()
    {
        Host[] hosts = [Glasses, Rir];
        Assert.Null(FacewearReservation(hosts, [Body, Face], Layers((0, 3), (1, 2)), []));
        var s = Run(hosts, [Body, Face], Layers((0, 3), (1, 2)), [], 36);
        Assert.Equal([0, 1, 2], LayersOn(s, 0));            // the body keeps the glasses
        Assert.Empty(LayersOn(s, 1));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-15")]
    public void ReservationMadeWhenEarringCarrierCanTakeTheBody()
    {
        Host[] hosts = [Glasses, Carrier("ear"), Rir];
        var s = Run(hosts, [Body, Face, Native0801], Layers((0, 5), (1, 2)), Units(2, 2), 36);
        Assert.NotNull(s.Reservation);
        Assert.Equal([5, 6], LayersOn(s, 0));               // face on the glasses
        Assert.Equal([0, 1, 2, 3, 4], LayersOn(s, 1));      // body on the earring carrier
        Assert.Equal([0, 1], UnitsOn(s, 2));                // native on the c0801 ring
    }

    // ── effects, claims, overflow ────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-9")]
    public void NativePieceWithEffectTriesEffectCarriersEarringFirst()
    {
        Host[] hosts = [Glasses, Carrier("rir"), Carrier("ear")];
        var s = Run(hosts, [Body, Native0801], [], Units(1, 1, carriesEffect: true), 36);
        Assert.Equal([0], UnitsOn(s, 2));
        Assert.False(WornOwnRaceEar.EffectCarrier);         // a worn earring never carries an effect
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-10")]
    public void EffectOnlyPlaceholderMayUseTheEarringCarrier()
    {
        var s = Run([Glasses, Carrier("ear")], [Body, Native0801], [], Units(1, 1, effectOnly: true), 36);
        Assert.Equal([0], UnitsOn(s, 1));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-11")]
    public void NativeSkipsAnEarringClaimedByTheBody()
    {
        Host[] hosts = [LegacyGlasses, RingCarrier, Carrier("ear"), Rir];
        var s = Run(hosts, [Body, Native0801], Layers((0, 25)), Units(1, 2), 36);
        Assert.Equal(0, s.HostClaim[2]);                    // the body overflowed onto the earring
        Assert.Equal([0, 1], UnitsOn(s, 3));                // native goes on to the c0801 ring
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-12")]
    public void NativeDemandBeyondAllHostsIsReported()
    {
        var s = Run([Carrier("ear"), Rir], [Body, Native0801], [], Units(1, 18), 36);
        Assert.Equal(15, s.ContentWork.Count);
        Assert.Equal(3, s.ContentUnhosted.Count);
    }

    // ── a hat that hides earrings ────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-8")]
    [Trait("Plan", "EDGE-earring-native-hosts-17")]
    public void HatHidesEarrings_NativeStaysOnGlassesAndRingCarriers()
    {
        var candidates = new List<ShellHostPolicy.Candidate>
        {
            new("rir", ShellHostPolicy.Kind.Carrier),
            new("ear", ShellHostPolicy.Kind.Carrier),
        };
        var order = ShellHostPolicy.Order(candidates, facewearHost: true, earringsShown: false);
        var hosts = new List<Host> { Glasses };
        hosts.AddRange(order.Select(p => Carrier(candidates[p.Candidate].Slot)));

        var s = Run(hosts, [Body, Native0801], [], Units(1, 12), 36);
        Assert.DoesNotContain(hosts, h => h.Earring);
        Assert.Equal(10, UnitsOn(s, 0).Length);             // the glasses
        Assert.Equal(2, UnitsOn(s, 1).Length);              // then the ring carrier
    }

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-9")]
    public void UnplacedSummaryNamesSurfaceKinds()
    {
        var native = new ShellSurfaceKey(ShellSurfaceKind.Native, "0801");
        var body = new ShellSurfaceKey(ShellSurfaceKind.Body, "");
        Assert.Equal("Body ×1, Native:0801 ×2", SecondSkinService.UnplacedSummary([native, native, body]));
        Assert.Equal("", SecondSkinService.UnplacedSummary([]));
    }

    // ── the cut code ignores earrings ────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-7")]
    public void ModelVotePathsIgnoreEarrings()
    {
        var parts = new Dictionary<string, string> { ["top"] = "chara/equipment/e6020/model/c0201e6020_top.mdl" };
        var acc = new Dictionary<string, string>
        {
            ["rir"] = RirPath, ["nek"] = NekPath,
            ["wrs"] = "chara/accessory/a0053/model/c0201a0053_wrs.mdl",   // ours: never counted
        };
        var withEar = new Dictionary<string, string>(acc) { ["ear"] = "chara/accessory/a0003/model/c0801a0003_ear.mdl" };

        var without = SecondSkinService.ModelVotePaths(parts, acc, null).ToList();
        Assert.Equal(without, SecondSkinService.ModelVotePaths(parts, withEar, null).ToList());
        Assert.DoesNotContain(without, p => p.Contains("a0053"));
        Assert.Equal(3, without.Count);
    }
}
