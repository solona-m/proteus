using System.IO;
using Proteus.Services.OldBiboSkin;
using Xunit;
using static Proteus.Tests.OldBiboSkinKit;

namespace Proteus.Tests;

public partial class OldBiboSkinWriterTests
{
    [Fact] // [EDGE-old-bibo-skin-10]
    public void Containment()
    {
        using var kit = new HostilePathKit();
        kit.SetVictimContent([1, 2, 3]);
        var hostile = new[] { kit.AbsoluteVictim, kit.ClimbToVictim(), "../../../victim.bin", "../../../../victim.bin" };

        // A crafted record naming paths outside the mod: dropped on read.
        var proteus = Path.Combine(kit.ModRoot, "Proteus");
        Directory.CreateDirectory(proteus);
        var files = string.Join(",", System.Linq.Enumerable.Select(hostile, h =>
            "{\"Rel\":" + System.Text.Json.JsonSerializer.Serialize(h)
          + ",\"Names\":[{\"From\":\"/mt_c0201b0001_b.mtrl\",\"To\":\"/mt_c0201b0001_bibo.mtrl\"}],\"Original\":\"x\",\"Written\":\"y\"}"));
        var declined = System.Text.Json.JsonSerializer.Serialize(hostile);
        File.WriteAllText(Path.Combine(proteus, OldBiboSkinWriter.RecordFile),
                          "{\"Version\":1,\"Files\":[" + files + "],\"Declined\":" + declined + "}");
        var record = OldBiboSkinWriter.ReadRecord(kit.ModRoot);
        Assert.NotNull(record);
        Assert.Empty(record!.Files);
        Assert.Empty(record.Declined);

        foreach (var rel in hostile)
        {
            Assert.Equal(OldBiboSkinWriter.Applied.WriteFailed,
                         OldBiboSkinWriter.Apply(kit.ModRoot, rel, [(SkinB, SkinBibo)], new string('0', 64), () => true, out _));
            Assert.Equal(OldBiboSkinWriter.Undone.Nothing, OldBiboSkinWriter.RevertOrForget(kit.ModRoot, rel, true, out _));
            Assert.Equal(OldBiboSkinWriter.Standing.NotRecorded, OldBiboSkinWriter.Reconcile(kit.ModRoot, rel, "x"));
        }
        OldBiboSkinWriter.ClearDeclines(kit.ModRoot, hostile);
        kit.AssertVictimUntouched();
    }
}
