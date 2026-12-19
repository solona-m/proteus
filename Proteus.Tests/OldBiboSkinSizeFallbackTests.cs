using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services.OldBiboSkin;
using Xunit;
using static Proteus.Tests.OldBiboSkinKit;

namespace Proteus.Tests;

/// <summary>
/// The size fallback (plan old-bibo-skin, R6): a worn size that does not fit sends the vote to every size the body mod
/// redirects its smallclothes to, whatever it names them, and that vote is memoised only while those sizes are unchanged.
/// </summary>
[Collection(OldBiboSkinKit.WritesCollection)]
public class OldBiboSkinSizeFallbackTests
{
    [Fact] // [EDGE-old-bibo-skin-30]
    public void Body_size_files_are_the_mods_own_smallclothes_redirects()
    {
        using var m = new Mods();
        var files = new[] { "Sizes/A.mdl", "GEN A Medium.mdl", "x.mdl", "y.mdl", "Proteus/own.mdl" }
            .ToDictionary(f => f, _ => new byte[] { 1 });
        var root = m.Add("Body", files, new Dictionary<string, string>
        {
            ["chara/equipment/e0000/model/c0201e0000_top.mdl"] = "Sizes/A.mdl",
            ["chara/equipment/e0000/model/c0201e0000_dwn.mdl"] = "GEN A Medium.mdl",
            ["chara/equipment/e0000/model/c0401e0000_top.mdl"] = "x.mdl",            // another race
            ["chara/equipment/e6109/model/c0201e6109_top.mdl"] = "y.mdl",            // not smallclothes
            ["chara/equipment/e0000/model/c0201e0000_sho.mdl"] = "Proteus/own.mdl",  // Proteus's own output
            ["chara/equipment/e0000/model/c0201e0000_glv.mdl"] = "../Elsewhere/hands.mdl", // leaves the mod
        });
        var got = OldBiboSkinFileIo.BodySizeFiles(root, "0201").Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                                   .Order(StringComparer.OrdinalIgnoreCase).ToList();
        Assert.Equal(["GEN A Medium.mdl", "Sizes/A.mdl"], got);
    }

    /// <summary>A garment whose skin sits a metre aside from the worn body, where a second size of the body mod sits.</summary>
    private static (Mods Mods, string Garment, string Large) AsideScene()
    {
        var m = new Mods();
        var garment = SyntheticModel.BuildSurface([], Plane(SkinB, BiboUv, 20, z: 0.001f, x0: 1f),
                                                  Plane(Cloth, (x, y) => new System.Numerics.Vector2(x, y), 4, 0.1f, 0.02f));
        m.Add("Old Top", new Dictionary<string, byte[]> { [ModelRel] = garment },
              new Dictionary<string, string> { [ModelPath] = ModelRel });
        m.Add("Bibo", new Dictionary<string, byte[]>
              {
                  ["b.mtrl"] = [1, 2, 3], ["bibo.mtrl"] = [4, 5, 6], ["body_top.mdl"] = Body(),
                  ["large.mdl"] = SyntheticModel.BuildSurface([], Plane(SkinBibo, BiboUv, x0: 1f)),
              },
              new Dictionary<string, string> { [BPath] = "b.mtrl", [BiboPath] = "bibo.mtrl", [BodyTopPath] = "body_top.mdl" },
              "[{\"Name\":\"Size\",\"Type\":\"Single\",\"Options\":[{\"Name\":\"Large\",\"Files\":{\"" + BodyTopPath
            + "\":\"large.mdl\"}}]}]");
        return (m, m.File("Old Top", ModelRel), m.File("Bibo", "large.mdl"));
    }

    [Fact] // [EDGE-old-bibo-skin-30]
    public void Misfit_worn_size_is_judged_on_the_other_sizes_and_memoised_on_their_stamps()
    {
        var (m, garment, large) = AsideScene();
        using (m)
        {
            var io = new FakeIo();
            var hop = HopFor(m);
            var stage = Stage(io, hop);
            int calls = 0;
            Func<bool> judgeOnly = () => ++calls % 2 == 1;   // through the gates, stopped before the write

            Assert.Empty(stage.Run(InputsFor(m, garment), judgeOnly, false).Left);   // voted Bibo on the large size
            int reads = io.ModelReads;
            calls = 0;
            stage.Run(InputsFor(m, garment), judgeOnly, false);
            Assert.Equal(reads, io.ModelReads);                                         // memoised: nothing read

            File.SetLastWriteTimeUtc(large, DateTime.UtcNow.AddMinutes(5));            // the body mod's size updated
            calls = 0;
            stage.Run(InputsFor(m, garment), judgeOnly, false);
            Assert.True(io.ModelReads > reads, "the vote is cast again");

            var written = stage.Run(InputsFor(m, garment), () => true, false);
            Assert.Single(written.Changed);
            Assert.Equal("every size", written.Renamed.Single().Vote!.Value.Size);
        }
    }

    [Fact] // [EDGE-old-bibo-skin-29]
    public void Without_other_sizes_the_misfit_stays_off_body()
    {
        var (m, garment, large) = AsideScene();
        using (m)
        {
            File.Delete(large);
            var outcome = Stage(new FakeIo(), HopFor(m)).Run(InputsFor(m, garment), () => true, false);
            Assert.Equal("off-body", Assert.Single(outcome.Left).Reason);
            Assert.Empty(outcome.Changed);
        }
    }
}
