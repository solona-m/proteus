using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// Why the Midnight Mirage's LavaBod size kept a cloth part on <c>iv_c_mune</c> while its skin went onto <c>j_mune</c>,
/// measured inside the weight pass ("weights-kept", see <c>BodyRetarget.KeptBustAsOwn</c> and its siblings). On demand only.
/// </summary>
[Trait("Suite", "Diagnostic")]
[Trait("Speed", "Slow")]
public class MidnightMirageYasDiagnosticTests(ITestOutputHelper output)
{
    [LocalDataFact(LocalData.MidnightMiragePack, LocalData.TreMod, LocalData.LavaBodMod, LocalData.UvMaps)]
    [Trait("Plan", "AC-yas-version-bust-6")]
    public void Why_the_cloth_kept_iv_c_mune()
    {
        // [AC-yas-version-bust-6] (diagnosis) YAS Tre Small made-for, onto plain Sugar, the bust pass off.
        float[]? kept = null;
        (BodyRetarget.Planned Planned, List<string> Log) run;
        try
        {
            BodyRetarget.PushTrace.Value = (k, v) => { if (k == "weights-kept") kept = v; };
            run = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoLostBoneMoves: true), () =>
                MirageRefit.Run(MirageRefit.Body(LocalData.TreMod, MirageRefit.TreSmall),
                                MirageRefit.Body(LocalData.LavaBodMod, MirageRefit.LavaSugar)));
        }
        finally { BodyRetarget.PushTrace.Value = null; }

        Assert.NotNull(kept);
        byte[] bytes = LocalData.PackEntryEndingWith(LocalData.MidnightMiragePack, MirageRefit.Size);
        var parts = ModelPartReader.Read(bytes)!;
        var skin = ModelSkinReader.Read(bytes, null, null)!;
        foreach (var part in parts.Parts.Where(p => p.Island < 0 && !SecondSkinWriter.IsBodySkinMaterial(p.Material)))
        {
            var onBust = part.Triangles.Distinct().Where(v => BodyRetarget.Influences(skin, v)
                                                                          .Any(i => i.Bone.StartsWith("iv_c_mune", StringComparison.Ordinal)))
                             .ToList();
            var histogram = onBust.GroupBy(v => kept![v]).OrderBy(g => g.Key).Select(g => $"code {g.Key}: {g.Count()}");
            output.WriteLine($"cloth part, {part.Triangles.Distinct().Count()} points, {onBust.Count} authored on iv_c_mune: "
                             + string.Join(", ", histogram));
        }
        foreach (var row in MirageRefit.Bust(run.Planned.Model))
            output.WriteLine($"refit {(row.Skin ? "skin" : "cloth")} part, {row.Vertices} points: iv_c_mune {row.Yas:0.0}, j_mune {row.Plain:0.0}");
    }

    /// <summary>
    /// [AC-yas-version-bust-5] (in-game QA) The drawn top of a harness posedump copied under <c>PROTEUS_POSES</c> as
    /// <c>yas-bust/</c>: per part its vertex count and bust weights. Prints no file name, folder or path — a dump lists
    /// the owner's mod files.
    /// </summary>
    [LocalDataFact(LocalData.Poses + ":yas-bust/pose.json")]
    [Trait("Plan", "AC-yas-version-bust-5")]
    public void Dumped_top_bust_weights()
    {
        string dir = System.IO.Path.GetDirectoryName(LocalData.Path(LocalData.Poses + ":yas-bust/pose.json"))!;
        using var json = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "pose.json")));
        string? file = json.RootElement.GetProperty("Models").EnumerateArray()
                           .Select(m => m.GetString()!.Split('\t'))
                           .FirstOrDefault(f => f.Length > 1 && f[1].EndsWith("_top.mdl", StringComparison.OrdinalIgnoreCase))?[0];
        Assert.True(file != null, "the dump holds no drawn top");
        var bytes = System.IO.File.ReadAllBytes(System.IO.Path.Combine(dir, file!));
        foreach (var row in MirageRefit.Bust(bytes))
            output.WriteLine($"drawn {(row.Skin ? "skin" : "cloth")} part, {row.Vertices} points: iv_c_mune {row.Yas:0.00}, j_mune {row.Plain:0.00}");
    }

    [LocalDataFact(LocalData.TreMod, LocalData.LavaBodMod)]
    [Trait("Plan", "AC-yas-version-bust-6")]
    public void Weighted_bones_of_the_bodies()
    {
        // [AC-yas-version-bust-6] (A8) Which bust bones each body actually weights.
        foreach (var (name, mod, rel) in new[] { ("YAS Tre Small", LocalData.TreMod, MirageRefit.TreSmall),
                                                 ("LavaBod+ Sugar", LocalData.LavaBodMod, MirageRefit.LavaSugar),
                                                 ("LavaBod+ Yiggle - Sugar", LocalData.LavaBodMod, MirageRefit.LavaYiggleSugar) })
        {
            var skin = ModelSkinReader.Read(System.IO.File.ReadAllBytes(MirageRefit.Body(mod, rel)), null, null)!;
            var bust = BodyRetarget.WeightedBones(skin).Where(b => b.Contains("mune", StringComparison.Ordinal)).Order(StringComparer.Ordinal);
            output.WriteLine($"{name}: {string.Join(", ", bust)}");
        }
    }
}
