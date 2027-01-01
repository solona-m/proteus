using System;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using Data = Proteus.Tests.SizeSetBatchData;
using SizeStatus = Proteus.Services.SizeSetRefit.SizeStatus;

namespace Proteus.Tests;

/// <summary>"Denim and Lace" with "Made on" = Bibo+ for another men's body than <see cref="DenimRun"/>'s: no body is
/// special to the crossing (plan made-on-always).</summary>
public class MadeOnAlwaysTbseLocalTests(ITestOutputHelper output)
{
    [LocalDataFact(DenimRun.Denim, Data.Tbse, Data.Bibo, LocalData.GameData, LocalData.UvMaps, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-made-on-always-2")]
    [Trait("Speed", "Slow")]
    public void Denim_mens_legs_are_made_for_Tbse() // [AC-made-on-always-2]
    {
        string copy = Data.CopyOf(DenimRun.Denim, withRecord: false);
        try
        {
            PenumbraModMeta.MigrateWorkCopy(copy, LocalData.Path(LocalData.Mods));
            var log = Data.Batch(copy, ["tbse"], men: false, [Data.Bibo, Data.Tbse], ends: false, readGame: Data.Game(),
                                 uvmaps: LocalData.Path(LocalData.TbseUvMaps), madeOn: Data.Folder(Data.Bibo)).Log;
            foreach (var s in log.Sizes) output.WriteLine($"{s.GamePath} {s.Option} {s.Status} {s.Reason}");
            var made = Assert.Single(log.Sizes, s => s.GamePath.Equals(DenimRun.Legs, StringComparison.OrdinalIgnoreCase)
                                                     && s.Status == SizeStatus.Made);
            // Measured: 98.7% matched, 9 folded, as the size was read (no other of its build needed).
            Assert.Equal("TBSE", made.Option);
            Assert.True(made.Measures!.Coverage >= 0.95 && made.Measures.Folded <= 20);
            Assert.DoesNotContain(log.Warnings, w => w.Contains("SFW Undies", StringComparison.Ordinal));
        }
        finally { Data.Delete(copy); }
    }
}
