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

    private const string Bibo = LocalData.Mods + ":Bibo+";
    private const string Neolithe = LocalData.NeolitheMod;
    private const string Tbse = LocalData.Mods + ":The Body SE";
    private const string TbseX = LocalData.Mods + ":The Body SE-X IVCS2 V1_1_0";

    private static IReadOnlyCollection<string>? WeightedAt(BodySizeCatalog catalog, BodyOption o)
        => ModelSkinReader.Read(File.ReadAllBytes(catalog.PathOf(o)), null, null) is { } skin ? BodyRetarget.WeightedBones(skin) : null;

    private static string Norm(string rel) => rel.Replace('\\', '/').ToLowerInvariant();

    [LocalDataFact(LocalData.LavaBodMod)]
    [Trait("Plan", "AC-yas-version-bust-1")]
    [Trait("Plan", "AC-yas-version-bust-6")]
    public void LavaBod_plain_chests_and_legs_find_their_yiggle_version()
    {
        // [AC-yas-version-bust-1] [AC-yas-version-bust-6] Real weighted bones.
        var lava = BodySizeCatalog.Read(LocalData.Path(LocalData.LavaBodMod));
        foreach (string slot in new[] { "_top", "_dwn" })
        {
            var options = lava.For(slot, "0201");
            foreach (var o in options)
            {
                var r = YasVersion.Find(options, o, slot, x => WeightedAt(lava, x));
                output.WriteLine($"{slot} {o.Label}: {r.Kind} {r.Yas?.Label}");
                if (o.Name.StartsWith("Yiggle", StringComparison.OrdinalIgnoreCase))
                    Assert.Equal(YasVersion.Kind.PickedIsYas, r.Kind);
                else if (options.Any(y => y.Name.Equals("Yiggle - " + o.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    Assert.Equal(YasVersion.Kind.Found, r.Kind);
                    Assert.Equal("Yiggle - " + o.Name, r.Yas!.Name, ignoreCase: true);
                }
            }
        }
        var sugar = lava.For("_top", "0201").Single(o => o.Name == "Sugar");
        Assert.Equal("Yiggle - Sugar", YasVersion.Find(lava.For("_top", "0201"), sugar, "_top", x => WeightedAt(lava, x)).Yas!.Name);
    }

    [LocalDataFact(LocalData.RueMod)]
    [Trait("Plan", "AC-yas-version-bust-1")]
    public void Rue_small_finds_yiggle_small_and_agrees_with_the_size_set()
    {
        // [AC-yas-version-bust-1] (A5) The Studio's lookup and the size set's YAS table name the same files for Rue+.
        var rue = BodySizeCatalog.Read(LocalData.Path(LocalData.RueMod));
        var options = rue.For("_top", "0201");
        var plain = SupportedBodies.Of("rue", "_top", false)!;
        var yas = SupportedBodies.Of("rue", "_top", true)!;
        for (int i = 0; i < plain.Sizes.Count; i++)
        {
            var pick = options.FirstOrDefault(o => Norm(o.Rel) == Norm(plain.Sizes[i].Rel));
            if (pick == null) continue;
            var r = YasVersion.Find(options, pick, "_top", x => WeightedAt(rue, x));
            output.WriteLine($"{pick.Label}: {r.Kind} {r.Yas?.Label}");
            Assert.Equal(YasVersion.Kind.Found, r.Kind);
            Assert.Equal(Norm(yas.Sizes[i].Rel), Norm(r.Yas!.Rel));
        }
        Assert.Contains(options, o => o.Name == "Small");
    }

    [LocalDataFact(LocalData.RueMod, Bibo, LocalData.LavaBodMod)]
    [Trait("Plan", "EDGE-yas-version-bust-10")]
    public void Plain_legs_never_read_as_yas()
    {
        // [EDGE-yas-version-bust-10] The legs rule (a weighted ya_ bone): plain NSFW legs weight IVCS genital and buttock
        // bones, and must not be taken for a YAS version.
        foreach (string mod in new[] { LocalData.RueMod, Bibo, LocalData.LavaBodMod })
        {
            var catalog = BodySizeCatalog.Read(LocalData.Path(mod));
            foreach (var o in catalog.For("_dwn", "0201"))
            {
                if (WeightedAt(catalog, o) is not { } bones) continue;
                bool yas = YasVersion.Rig("_dwn", bones);
                bool named = o.Name.Contains("Yiggle", StringComparison.OrdinalIgnoreCase)
                             || o.Name.Contains("YAS", StringComparison.Ordinal);
                output.WriteLine($"{o.Label}: {(yas ? "YAS" : "plain")}");
                if (!named) Assert.False(yas, $"{o.Label} reads as YAS");
            }
        }
    }

    [LocalDataFact(Neolithe)]
    [Trait("Plan", "AC-yas-version-bust-3")]
    public void Neolithe_sizes_have_no_yas_version()
    {
        // [AC-yas-version-bust-3]
        var neo = BodySizeCatalog.Read(LocalData.Path(Neolithe));
        var options = neo.For("_top", "0201");
        foreach (var o in options.Take(12))
            Assert.NotEqual(YasVersion.Kind.Found, YasVersion.Find(options, o, "_top", x => WeightedAt(neo, x)).Kind);
    }

    /// <summary>A body refitted onto another as if it were a garment, its bust moves.</summary>
    private static IReadOnlyDictionary<string, string> MovesOf(string sourcePath, string targetPath, bool male)
    {
        var uv = new UVRemapService(NSubstitute.Substitute.For<Dalamud.Plugin.Services.IPluginLog>(), LocalData.Path(LocalData.UvMaps));
        Assert.Null(BodyRetarget.BuildPair("_top", sourcePath, targetPath, "_top", male, null, null, uv, out var pair));
        var plan = BodyRetarget.PlanWeights(File.ReadAllBytes(sourcePath), [pair], acrossBodies: true);
        return plan?.BustMoves ?? new Dictionary<string, string>();
    }

    private static string SizePath(string mod, string key, bool yas, int size = 0)
        => Path.Combine(LocalData.Path(mod), SupportedBodies.Of(key, "_top", yas)!.Sizes[size].Rel.Replace('/', Path.DirectorySeparatorChar));

    [LocalDataFact(LocalData.RueMod, LocalData.TreMod, LocalData.LavaBodMod, Bibo, Neolithe, Tbse, TbseX, LocalData.UvMaps)]
    [Trait("Plan", "AC-yas-version-bust-5")]
    [Trait("Plan", "EDGE-yas-version-bust-31")]
    public void Real_pairs_move_only_the_four_bust_bones()
    {
        // [AC-yas-version-bust-5] [EDGE-yas-version-bust-31]
        var pairs = new (string Name, string Source, string Target, bool Male, string Expect)[]
        {
            ("TBSE-X → TBSE", SizePath(TbseX, "tbse-x", false), SizePath(Tbse, "tbse", false), true, "any"),
            ("Bibo → Neolithe", SizePath(Bibo, "bibo", false), SizePath(Neolithe, "neolithe", false), false, "any"),
            ("Rue plain → Yiggle", SizePath(LocalData.RueMod, "rue", false), SizePath(LocalData.RueMod, "rue", true), false, "reverse"),
            ("YAS Tre → Rue Yiggle", MirageRefit.Body(LocalData.TreMod, MirageRefit.TreSmall), SizePath(LocalData.RueMod, "rue", true), false, "none"),
            ("YAS Tre → LavaBod Yiggle - Sugar", MirageRefit.Body(LocalData.TreMod, MirageRefit.TreSmall),
             MirageRefit.Body(LocalData.LavaBodMod, MirageRefit.LavaYiggleSugar), false, "none"),
        };
        foreach (var (name, source, target, male, expect) in pairs)
        {
            var moves = MovesOf(source, target, male);
            output.WriteLine($"{name}: {(moves.Count == 0 ? "no moves" : string.Join(", ", moves.Select(m => $"{m.Key} → {m.Value}")))}");
            Assert.All(moves, m => Assert.Equal(BodyRetarget.BustTwins[m.Key], m.Value));
            if (expect == "none") Assert.Empty(moves);
            if (expect == "reverse") Assert.Contains(moves, m => m.Key.StartsWith("j_mune", StringComparison.Ordinal));
        }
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
