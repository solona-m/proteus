using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// The YAS version of a body's size found in installed body mods, and the Midnight Mirage refitted onto LavaBod+ with
/// skin and cloth on the same bust bones.
/// </summary>
[Trait("Speed", "Slow")]
public class YasVersionLocalTests(ITestOutputHelper output)
{
    [LocalDataFact(LocalData.MidnightMiragePack, LocalData.TreMod, LocalData.LavaBodMod, LocalData.UvMaps)]
    [Trait("Plan", "AC-yas-version-bust-5")]
    [Trait("Plan", "AC-yas-version-bust-6")]
    public void Mirage_onto_LavaBod_sugar_skin_and_cloth_ride_j_mune()
    {
        // [AC-yas-version-bust-5] [AC-yas-version-bust-6] Box unticked: plain Sugar, made on YAS Tre Small.
        var (planned, log) = MirageRefit.Run(MirageRefit.Body(LocalData.TreMod, MirageRefit.TreSmall),
                                             MirageRefit.Body(LocalData.LavaBodMod, MirageRefit.LavaSugar));
        var rows = MirageRefit.Bust(planned.Model);
        foreach (var r in rows) output.WriteLine($"{(r.Skin ? "skin" : "cloth")} {r.Vertices}: iv_c_mune {r.Yas:0.00}, j_mune {r.Plain:0.00}");

        Assert.All(rows, r => Assert.Equal(0f, r.Yas));
        Assert.Contains(rows, r => r.Skin && r.Plain > 0f);
        Assert.Contains(rows, r => !r.Skin && r.Plain > 0f);
        Assert.Contains(log, l => l.StartsWith("bust bones the new body doesn't weight: iv_c_mune_l → j_mune_l", StringComparison.Ordinal));

        // Without the bust pass the 8302-point cloth part keeps the author's iv_c_mune: the test sees the defect.
        var (without, _) = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoLostBoneMoves: true), () =>
            MirageRefit.Run(MirageRefit.Body(LocalData.TreMod, MirageRefit.TreSmall),
                            MirageRefit.Body(LocalData.LavaBodMod, MirageRefit.LavaSugar)));
        Assert.Contains(MirageRefit.Bust(without.Model), r => !r.Skin && r.Vertices == 8302 && r.Yas > 0f);
    }

    [LocalDataFact(LocalData.MidnightMiragePack, LocalData.TreMod, LocalData.LavaBodMod, LocalData.UvMaps)]
    [Trait("Plan", "AC-yas-version-bust-6")]
    public void Mirage_onto_LavaBod_yiggle_sugar_skin_and_cloth_ride_iv_c_mune()
    {
        // [AC-yas-version-bust-6] Box ticked: Yiggle - Sugar, which weights no j_mune (Weighted_bones_of_the_bodies).
        var (planned, _) = MirageRefit.Run(MirageRefit.Body(LocalData.TreMod, MirageRefit.TreSmall),
                                           MirageRefit.Body(LocalData.LavaBodMod, MirageRefit.LavaYiggleSugar));
        var rows = MirageRefit.Bust(planned.Model);
        foreach (var r in rows) output.WriteLine($"{(r.Skin ? "skin" : "cloth")} {r.Vertices}: iv_c_mune {r.Yas:0.00}, j_mune {r.Plain:0.00}");

        Assert.All(rows, r => Assert.Equal(0f, r.Plain));
        Assert.Contains(rows, r => r.Skin && r.Yas > 0f);
        Assert.Contains(rows, r => !r.Skin && r.Yas > 0f);
    }
}
