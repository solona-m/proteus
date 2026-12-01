using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The head item's EQP "show earrings" bits: a hat that hides earrings for the wearer's race group means no earring
/// host, since a hidden earring still loads and reads as drawn. Bit values are Penumbra.GameData's EqpEntry.
/// </summary>
public sealed class EqpEarringTests
{
    private const ulong HyurRoe = 0x40ul << 40, LalaElezen = 0x80ul << 40, MiqoHrothViera = 0x100ul << 40, Aura = 0x200ul << 40;
    private const ulong AllShown = HyurRoe | LalaElezen | MiqoHrothViera | Aura;

    [Theory]
    [Trait("Plan", "AC-earring-native-hosts-8")]
    [InlineData("0101", HyurRoe)] [InlineData("0201", HyurRoe)] [InlineData("0301", HyurRoe)] [InlineData("0401", HyurRoe)]
    [InlineData("0901", HyurRoe)] [InlineData("1001", HyurRoe)]
    [InlineData("0501", LalaElezen)] [InlineData("0601", LalaElezen)] [InlineData("1101", LalaElezen)] [InlineData("1201", LalaElezen)]
    [InlineData("0701", MiqoHrothViera)] [InlineData("0801", MiqoHrothViera)] [InlineData("1501", MiqoHrothViera)]
    [InlineData("1601", MiqoHrothViera)] [InlineData("1701", MiqoHrothViera)] [InlineData("1801", MiqoHrothViera)]
    [InlineData("1301", Aura)] [InlineData("1401", Aura)]
    [InlineData("c0801", MiqoHrothViera)] [InlineData("c1401", Aura)]   // Glamourer's face code carries a "c"
    public void EarringBitPerRaceGroup(string code, ulong bit) => Assert.Equal(bit, EqpVisibility.EarringBit(code));

    [Fact]
    [Trait("Plan", "AC-earring-native-hosts-8")]
    public void EarringsHiddenWhenTheGroupBitIsClear()
    {
        Assert.True(EqpVisibility.EarringsHidden(6020, "0801", (_, _) => AllShown & ~MiqoHrothViera));
        Assert.False(EqpVisibility.EarringsHidden(6020, "0801", (_, _) => AllShown));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-18")]
    public void OtherGroupsBitDoesNotHide()
        => Assert.False(EqpVisibility.EarringsHidden(6020, "0801", (_, _) => AllShown & ~HyurRoe));

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-19")]
    public void EmptyHeadShowsEarrings()
        => Assert.False(EqpVisibility.EarringsHidden(0, "0801", (_, _) => throw new InvalidOperationException("never read")));

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-20")]
    public void UnreadableEntryShowsEarrings()
    {
        Assert.False(EqpVisibility.EarringsHidden(6020, "0801", (_, _) => ulong.MaxValue));
        Assert.Null(EqpVisibility.Entry(6020, EqpVisibility.SlotHead, null, null));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-23")]
    public void UnknownWearerShowsEarrings()
    {
        foreach (var code in new string?[] { null, "abcd", "9901" })
            Assert.False(EqpVisibility.EarringsHidden(6020, code, (_, _) => 0));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-25")]
    public void EarringWearerCodeNeverFallsBackToTheBodyCode()
    {
        // A Miqo'te F with only the body code (0201) known: the race is unknown, so earrings count as shown, never
        // judged by the HyurRoe bit a 0201 would pick.
        Assert.Null(EqpVisibility.EarringWearerCode(null, null));
        Assert.False(EqpVisibility.EarringsHidden(6020, EqpVisibility.EarringWearerCode(null, null),
            (_, _) => AllShown & ~HyurRoe));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-26")]
    public void EarringWearerCodeUsesFaceCodeWhenDrawnUnknown()
    {
        Assert.Equal("c0801", EqpVisibility.EarringWearerCode(null, "c0801"));
        Assert.Equal("1401", EqpVisibility.EarringWearerCode("1401", "c0801"));
        Assert.True(EqpVisibility.EarringsHidden(6020, EqpVisibility.EarringWearerCode(null, "c0801"),
            (_, _) => AllShown & ~MiqoHrothViera));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-24")]
    public void HeadOverrideWinsOverVanilla()
    {
        var vanilla = VanillaWith(6020, AllShown | 0xFFFF);
        var hide = new Dictionary<(int, byte), ulong> { [(6020, EqpVisibility.SlotHead)] = AllShown & ~Aura };
        Assert.Equal(AllShown & ~Aura, EqpVisibility.Entry(6020, EqpVisibility.SlotHead, hide, vanilla));
        Assert.Equal(AllShown, EqpVisibility.Entry(6020, EqpVisibility.SlotHead, null, vanilla));   // masked to head bits

        var vanillaHides = VanillaWith(6020, 0);
        var show = new Dictionary<(int, byte), ulong> { [(6020, EqpVisibility.SlotHead)] = AllShown };
        Assert.Equal(AllShown, EqpVisibility.Entry(6020, EqpVisibility.SlotHead, show, vanillaHides));

        // The body and legs masks are unchanged.
        Assert.Equal(0xFFFFul, EqpVisibility.Entry(6020, EqpVisibility.SlotBody, null, vanilla));
    }

    [Fact]
    [Trait("Plan", "EDGE-earring-native-hosts-20")]
    public void ParsePenumbraEqpKeepsHeadRecords()
    {
        var ms = new MemoryStream();
        ms.WriteByte(2);
        ms.Write("META0002"u8);
        var w = new BinaryWriter(ms);
        w.Write(((uint)'E' << 24) | ((uint)'Q' << 16) | ((uint)'P' << 8));
        w.Write(1);
        w.Write((ushort)6020); w.Write((byte)3); w.Write((byte)0);
        w.Write(AllShown & ~Aura);
        var parsed = EqpVisibility.ParseDecompressed(ms.ToArray());
        Assert.NotNull(parsed);
        Assert.Equal(AllShown & ~Aura, parsed![(6020, EqpVisibility.SlotHead)]);
    }

    /// <summary>A vanilla table whose block holding <paramref name="set"/> is present, with that set's entry.</summary>
    private static byte[] VanillaWith(int set, ulong entry)
    {
        int block = set / 160;
        var file = new byte[(160 + 0) * 8];
        BitConverter.GetBytes(1ul << block).CopyTo(file, 0);
        BitConverter.GetBytes(entry).CopyTo(file, (set % 160) * 8);
        return file;
    }
}
