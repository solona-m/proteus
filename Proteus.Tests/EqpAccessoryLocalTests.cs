using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// #160 against the real game table: the hats the issue names hide the necklace, and the hand/body bits that would hide
/// bracelets and rings are reported (with set ids) for the in-game check that gates them (ND-1).
/// </summary>
public class EqpAccessoryLocalTests(ITestOutputHelper output)
{
    private static readonly Lazy<Lumina.GameData> GameData = new(() => new Lumina.GameData(LocalData.Path(LocalData.GameData)));

    private const ulong BodyShowHead = 0x0400, BodyShowNecklace = 0x0800, BodyShowBracelet = 0x1000;
    private const ulong HandShowBracelet = 0x10ul << 24, HandShowRingL = 0x20ul << 24, HandShowRingR = 0x40ul << 24;

    [LocalDataFact(LocalData.GameData)]
    [Trait("Plan", "AC-carrier-real-slot-1")]
    [Trait("Plan", "AC-carrier-real-slot-2")]
    [Trait("Plan", "EDGE-carrier-real-slot-8")]
    public void RealTableHatsHideTheNecklaceAndHandBitsAreReported()
    {
        var vanilla = GameData.Value.GetFile(EqpVisibility.VanillaEqpPath)!.Data;
        ulong Entry(int set, byte slot) => EqpVisibility.Entry(set, slot, null, vanilla) ?? ulong.MaxValue;

        Assert.Contains("nek", EqpVisibility.HiddenAccessories(626, 0, 0, Entry));
        Assert.Contains("nek", EqpVisibility.HiddenAccessories(3, 0, 0, Entry));
        Assert.True(EqpVisibility.EarringsHidden(3, "0101", Entry));
        Assert.Empty(EqpVisibility.HiddenAccessories(9999, 0, 0, Entry));   // a collapsed block reads as the default entry

        void Report(string what, byte slot, ulong bit, bool clear)
        {
            var sets = Enumerable.Range(1, 9999).Where(s => ((Entry(s, slot) & bit) == 0) == clear).ToList();
            output.WriteLine($"{what}: {sets.Count} set(s); first {string.Join(", ", sets.Take(5).Select(s => $"e{s:D4}"))}");
        }
        Report("body sets clearing BodyShowNecklace", EqpVisibility.SlotBody, BodyShowNecklace, true);
        Report("body sets clearing BodyShowBracelet", EqpVisibility.SlotBody, BodyShowBracelet, true);
        Report("body sets clearing BodyShowHead", EqpVisibility.SlotBody, BodyShowHead, true);
        Report("glove sets clearing HandShowBracelet", EqpVisibility.SlotHands, HandShowBracelet, true);
        Report("glove sets clearing HandShowRingR", EqpVisibility.SlotHands, HandShowRingR, true);
        Report("glove sets clearing HandShowRingL", EqpVisibility.SlotHands, HandShowRingL, true);
        Report("glove sets keeping HandShowRingR (S6 converse)", EqpVisibility.SlotHands, HandShowRingR, false);

        var set0 = EqpVisibility.VanillaEntry(vanilla, 0) ?? 0;
        output.WriteLine($"set 0 (read as set 1) gated bits: necklace {(set0 & BodyShowNecklace) != 0}, bracelet "
                       + $"{(set0 & BodyShowBracelet) != 0}, ringR {(set0 & HandShowRingR) != 0}, ringL {(set0 & HandShowRingL) != 0}");
    }
}
