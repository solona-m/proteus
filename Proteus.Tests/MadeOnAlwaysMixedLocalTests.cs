using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using Confidence = Proteus.Services.BodySizeMatch.Confidence;
using Data = Proteus.Tests.SizeSetBatchData;
using Use = Proteus.Services.SizeSetRefit.SourceUse;

namespace Proteus.Tests;

/// <summary>A mod carrying sizes for several bodies, with one of them chosen under "Made on" (plan made-on-always): its own
/// YAB size is no Bibo+ one, though no reading of it is Exact.</summary>
public class MadeOnAlwaysMixedLocalTests(ITestOutputHelper output)
{
    [LocalDataFact(Data.EquinoxPack, Data.Yab, Data.Rue, Data.Bibo)]
    [Trait("Plan", "AC-made-on-always-4")]
    [Trait("Speed", "Slow")]
    public void Equinoxs_own_Yab_and_Rue_sizes_stay_theirs_and_its_Bibo_ones_take_the_pick() // [AC-made-on-always-4]
    {
        var bodies = SizeSetBatch.ScanBodies(LocalData.Path(LocalData.Mods), [Data.Folder(Data.Yab), Data.Folder(Data.Rue), Data.Folder(Data.Bibo)]);
        string bibo = Data.Folder(Data.Bibo);
        var request = new SizeSetRefit.Request("nowhere", ["rue"], false, false, bodies, MadeOn: bibo);
        foreach (var (size, body) in new[] { ("yab small", Data.Yab), ("yab large", Data.Yab), ("rue medium", Data.Rue), ("medium", null) })
        {
            byte[] bytes = LocalData.PackEntryEndingWith(Data.EquinoxPack, $"top size/{size}/chara/equipment/e0317/model/c0201e0317_top.mdl");
            var garment = ModelPartReader.Read(bytes)!;
            var bones = new HashSet<string>(SecondSkinWriter.Parse(bytes).BoneNames, StringComparer.Ordinal);
            var auto = RefitCore.DetectSource(garment, bones, "_top", "0201", bodies.Select(b => (b.Dir, b.Catalog)).ToList(), bibo,
                                              request.KnownBody);
            var use = SizeSetRefit.UseOf(auto, bibo, () => SizeSetRefit.SkinReading(
                request, bodies.Single(b => b.Dir == bibo), size, "_top", "0201", bibo, auto, [], () => (garment, bones), size, output.WriteLine)!);
            output.WriteLine($"{size}: {auto?.Dir} {auto?.Confidence} -> {use}");
            if (body == null)
            {
                Assert.Equal(Use.Pick, use);
                continue;
            }
            Assert.Equal((Data.Folder(body), Use.Automatic), (auto!.Dir, use));
            Assert.NotEqual(Confidence.Exact, auto.Confidence);
        }
    }
}
