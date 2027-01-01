using System;
using System.IO;
using System.Linq;
using System.Numerics;
using NSubstitute;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// Real bodies' skin moved onto another body's layout with the real transfer maps, through
/// <see cref="RefitCore.MatchSkinToBody"/>. Reported with a gen3 stocking refitted onto Rue+: smears across the ankle and
/// foot, and the legs lit upside down. A body's own model stands in for the skin a garment kept, since its author copied it
/// from there. "Today" is the same call under <see cref="BodyRetarget.Tuning.NoSkinSeams"/>, and each test first shows the
/// fault there.
/// </summary>
public class ModelSkinSeamWriterLocalTests(ITestOutputHelper output)
{
    private const string Model = "/chara/equipment/e0000/model/c0201e0000";
    private const string AbFeet = LocalData.CryAbBodyMod + "/Feet Smallclothes/Eve" + Model + "_sho.mdl";
    private const string AbLegs = LocalData.CryAbBodyMod + "/Smallclothes Legs/AB - Innie 1" + Model + "_dwn.mdl";
    private const string RueFeet = LocalData.RueMod + "/files/Feet - Smallclothes/Yiggle - Rue Feet" + Model + "_sho.mdl";
    private const string RueLegs = LocalData.RueMod + "/files/legs - smallclothes/yiggle - watermelon crushers - b" + Model + "_dwn.mdl";
    private const string Gen2Feet = LocalData.TightFirmMod + "/main files" + Model + "_sho.mdl";
    private const string Gen2Legs = LocalData.TightFirmMod + "/hip size/large" + Model + "_dwn.mdl";
    private const string Gen2Chest = LocalData.TightFirmMod + "/chest size/large" + Model + "_top.mdl";
    private const string AbChest = LocalData.CryAbBodyMod + "/Smallclothes Body/L - Soft" + Model + "_top.mdl";
    private const string BiboFeet = LocalData.BiboPlusMod + "/Feet/Small Clothes" + Model + "_sho.mdl";
    private const string BiboLegs = LocalData.BiboPlusMod + "/Bottoms - Small Clothes/Type A - Large" + Model + "_dwn.mdl";
    private const string TbseFeet = CrossSexRefitLocalTests.Tbse + "/common/7/c0101e0000_sho.mdl";
    private const string TbseLegs = CrossSexRefitLocalTests.Tbse + "/p2/step 6- smallclothes options/gen a/chara/equipment/e0000/model/c0101e0000_dwn.mdl";

    private sealed record Moved(byte[] Source, byte[] Today, byte[] Now, string Material)
    {
        internal System.Collections.Generic.List<SkinSeamMeasure.Skin> Was => SkinSeamMeasure.Read(Source);
        internal System.Collections.Generic.List<SkinSeamMeasure.Skin> Before => SkinSeamMeasure.Read(Today, m => m == Material);
        internal System.Collections.Generic.List<SkinSeamMeasure.Skin> After => SkinSeamMeasure.Read(Now, m => m == Material);
    }

    private Moved Move(string from, string to, bool? targetMale = null, string maps = LocalData.UvMaps)
    {
        var log = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
        log.When(l => l.Information(Arg.Any<string>(), Arg.Any<object[]>()))
           .Do(c => output.WriteLine(string.Format(c.ArgAt<string>(0), c.ArgAt<object[]>(1))));
        var uv = new UVRemapService(log, LocalData.Path(maps));
        var model = File.ReadAllBytes(LocalData.Path(from));
        byte[] Match() => RefitCore.MatchSkinToBody(model, LocalData.Path(from), LocalData.Path(to), uv, false, log, targetMale);
        var today = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoSkinSeams: true), Match);
        var now = Match();
        var material = SecondSkinWriter.Parse(File.ReadAllBytes(LocalData.Path(to))).MatNames.First(SecondSkinWriter.IsBodySkinMaterial);
        var moved = new Moved(model, today, now, material);
        output.WriteLine($"{from} -> {to}: smeared {SkinSeamMeasure.Smeared(moved.Was)} authored, {SkinSeamMeasure.Smeared(moved.Before)} "
                       + $"today, {SkinSeamMeasure.Smeared(moved.After)} now; wrong way {SkinSeamMeasure.WrongWay(moved.Was)} authored, "
                       + $"{SkinSeamMeasure.WrongWay(moved.Before, OnMap(moved))} today, {SkinSeamMeasure.WrongWay(moved.After, OnMap(moved))} now");
        return moved;
    }

    /// <summary>Whether a triangle is on the map: one the map has no place for keeps the uvs it was authored with.</summary>
    private static Func<SkinSeamMeasure.Skin, int, bool> OnMap(Moved m)
    {
        var was = m.Was.ToDictionary(s => s.Index);
        return (s, t) =>
        {
            var w = was[s.Index];
            for (int k = 0; k < 3; k++)
                if (s.Uv[s.Triangles[t * 3 + k]] == w.Uv[w.Triangles[t * 3 + k]]) return false;
            return true;
        };
    }

    private static float Share((int Over3, int Over10, int All) s) => s.Over3 / (float)s.All;
    private static float Share((int Wrong, int All) s) => s.Wrong / (float)s.All;
    private static (int Over3, int Over10, int All) Native(string body) => SkinSeamMeasure.Smeared(SkinSeamMeasure.Read(File.ReadAllBytes(LocalData.Path(body))));

    [LocalDataFact(LocalData.UvMaps, AbFeet, RueFeet)]
    [Trait("Plan", "AC-gen3-skin-seams-1")]
    public void A_gen3_foot_onto_Rue_is_no_more_stretched_than_Rues_own()
    {
        var m = Move(AbFeet, RueFeet);
        Assert.True(SkinSeamMeasure.Smeared(m.Before).Over3 > 500, "the fault does not show");
        var now = SkinSeamMeasure.Smeared(m.After);
        Assert.True(Share(now) <= Share(Native(RueFeet)), now.ToString());
        Assert.Equal(0, now.Over10);
    }

    [LocalDataFact(LocalData.UvMaps, AbLegs, RueLegs)]
    [Trait("Plan", "AC-gen3-skin-seams-2")]
    public void A_gen3_leg_onto_Rue_has_no_smear_below_mid_thigh()
    {
        static bool Leg(SkinSeamMeasure.Skin s, int t) => s.Y(t) is >= 0.05f and < 0.75f;
        var m = Move(AbLegs, RueLegs);
        Assert.True(SkinSeamMeasure.Smeared(m.Before, Leg).Over3 > 50, "the fault does not show");
        var leg = SkinSeamMeasure.Smeared(m.After, Leg);
        Assert.True(leg.All > 1000 && leg.Over3 == 0, leg.ToString());
        var whole = SkinSeamMeasure.Smeared(m.After);
        Assert.True(Share(whole) <= Share(Native(RueLegs)), whole.ToString());
    }

    [LocalDataFact(LocalData.UvMaps, AbLegs, RueLegs)]
    [Trait("Plan", "AC-gen3-skin-seams-3")]
    public void Converted_legs_are_lit_like_Rues_own()
    {
        var m = Move(AbLegs, RueLegs);
        var onMap = OnMap(m);
        bool Leg(SkinSeamMeasure.Skin s, int t) => s.Y(t) is >= 0.05f and < 0.75f && onMap(s, t);
        Assert.True(Share(SkinSeamMeasure.WrongWay(m.Before, Leg)) > 0.5f, "the fault does not show");
        var leg = SkinSeamMeasure.WrongWay(m.After, Leg);
        Assert.True(leg.All > 1000 && leg.Wrong == 0, leg.ToString());
        Assert.True(Share(SkinSeamMeasure.WrongWay(m.After, onMap)) <= 0.02f);
        // Rue+'s own are stored by the same rule, so the same bytes light the same way.
        Assert.True(Share(SkinSeamMeasure.WrongWay(SkinSeamMeasure.Read(File.ReadAllBytes(LocalData.Path(RueLegs))))) < 0.01f);
    }

    [LocalDataFact(LocalData.UvMaps, Gen2Legs, RueLegs)]
    [Trait("Plan", "AC-gen3-skin-seams-3")]
    [Trait("Plan", "EDGE-gen3-skin-seams-8")]
    public void Gen2_legs_onto_Rue_are_lit_alike_both_sides()
    {
        var m = Move(Gen2Legs, RueLegs);
        int Broken(System.Collections.Generic.List<SkinSeamMeasure.Skin> skins, out int seen)
        {
            int broken = 0;
            seen = 0;
            foreach (var s in skins)
            {
                var w = m.Was.Single(x => x.Index == s.Index);
                var sides = SurfaceMirror.AssignSides(w.Pos.Select(p => p.X).ToArray(), w.Triangles.Select(i => (ushort)i).ToArray(), out _, out _);
                var smeared = SkinSeamMeasure.Stretch(s).Where(x => x.Times > 10f).Select(x => x.Triangle).ToHashSet();
                for (int t = 0; t < s.TriangleCount; t++)
                {
                    if (smeared.Contains(t) || SkinSeamMeasure.Frame(w, t) is not { } a || SkinSeamMeasure.Frame(s, t) is not { } b) continue;
                    for (int k = 0; k < 3; k++)
                    {
                        int p = w.Triangles[t * 3 + k], q = s.Triangles[t * 3 + k];
                        if (sides[p] == 0 && p == q) { Assert.Equal(w.Binormal[p].W, s.Binormal[q].W); continue; }
                        seen++;
                        if (MathF.Sign(w.Binormal[p].W) * a.Winding != MathF.Sign(s.Binormal[q].W) * b.Winding) broken++;
                    }
                }
            }
            return broken;
        }
        int today = Broken(m.Before, out int all);
        Assert.True(today > all / 4, $"the fault does not show: {today} of {all}");
        Assert.Equal(0, Broken(m.After, out all));
        Assert.True(all > 5000);
        Assert.Equal(0, SkinSeamMeasure.Smeared(m.After).Over10);
    }

    [LocalDataFact(LocalData.UvMaps, AbFeet, RueFeet)]
    [Trait("Plan", "EDGE-gen3-skin-seams-13")]
    public void The_foots_frames_hold_together()
    {
        var m = Move(AbFeet, RueFeet);
        var onMap = OnMap(m);
        Assert.True(Share(SkinSeamMeasure.WrongWay(m.Before, onMap)) > 0.4f, "the fault does not show");
        Assert.True(Share(SkinSeamMeasure.WrongWay(m.After, onMap)) <= 0.1f);
        int newly = 0, scattered = 0, all = 0, foot = m.After.Max(s => s.TriangleCount), footScattered = 0, authored = 0;
        foreach (var (w, s) in m.Was.Zip(m.After))
            for (int t = 0; t < s.TriangleCount; t++, all++)
            {
                if (SkinSeamMeasure.Scattered(w, t)) authored++;
                if (!SkinSeamMeasure.Scattered(s, t)) continue;
                scattered++;
                if (s.TriangleCount == foot) footScattered++;
                if (!SkinSeamMeasure.Scattered(w, t)) newly++;
            }
        var rue = SkinSeamMeasure.Read(File.ReadAllBytes(LocalData.Path(RueFeet)));
        float own = rue.Sum(s => Enumerable.Range(0, s.TriangleCount).Count(t => SkinSeamMeasure.Scattered(s, t))) / (float)rue.Sum(s => s.TriangleCount);
        output.WriteLine($"{newly} newly, {scattered} scattered ({authored} as authored) of {all}, {footScattered} of the foot's own {foot}; Rue+'s own {own:P1}");
        Assert.True(newly <= all * 0.01f);
        // Only the foot itself can be held to Rue+'s share: with the small second mesh the model is over it as authored.
        Assert.True(authored > all * own);
        Assert.True(footScattered <= foot * own);
    }

    [LocalDataFact(LocalData.UvMaps, AbFeet, RueFeet)]
    [Trait("Plan", "AC-gen3-skin-seams-4")]
    public void The_foot_keeps_its_shape_and_takes_the_bodys_material()
    {
        var m = Move(AbFeet, RueFeet);
        Assert.Equal("/mt_c0201b0001_bibo.mtrl", m.Material);
        Assert.Equal([m.Material], ModelPartReader.Read(m.Now)!.Parts.Select(p => p.Material).Where(SecondSkinWriter.IsBodySkinMaterial).Distinct());
        Assert.True(SkinSeamMeasure.AssertSameSurface(m.Source, m.Now, SecondSkinWriter.IsBodySkinMaterial, x => x == m.Material) > 0);
        foreach (var (w, s) in m.Was.Zip(m.After)) Assert.Equal(w.Normal, s.Normal[..w.Normal.Length]);
    }

    [LocalDataFact(LocalData.UvMaps, AbFeet, RueFeet)]
    [Trait("Plan", "AC-gen3-skin-seams-5")]
    [Trait("Plan", "EDGE-gen3-skin-seams-15")]
    public void A_second_pass_returns_the_same_array()
    {
        var m = Move(AbFeet, RueFeet);
        var log = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
        Assert.Same(m.Now, RefitCore.MatchSkinToBody(m.Now, LocalData.Path(AbFeet), LocalData.Path(RueFeet),
                                                     new UVRemapService(log, LocalData.Path(LocalData.UvMaps)), false, log));
    }

    /// <summary>The Scion Adventurer's Jacket, a game model with three levels of detail, as the game ships it.</summary>
    [LocalDataFact(LocalData.UvMaps, LocalData.GameData, Gen2Chest, AbChest)]
    [Trait("Plan", "EDGE-gen3-skin-seams-3")]
    [Trait("Speed", "Slow")]
    public void Game_gear_with_three_levels_is_cut_then_split()
    {
        var data = new Lumina.GameData(LocalData.Path(LocalData.GameData));
        var log = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
        var uv = new UVRemapService(log, LocalData.Path(LocalData.UvMaps));
        int split = 0;
        for (int set = 1; set < 400 && split < 3; set++)
        {
            if (data.GetFile($"chara/equipment/e{set:D4}/model/c0201e{set:D4}_top.mdl")?.Data is not { } model
                || ModelLodTrimmer.LodCount(model) < 3) continue;
            var now = RefitCore.MatchSkinToBody(model, LocalData.Path(Gen2Chest), LocalData.Path(AbChest), uv, false, log);
            if (ReferenceEquals(now, model) || ModelLodTrimmer.LodCount(now) != 1) continue;
            split++;
            Assert.True(SkinSeamMeasure.AssertSameSurface(model, now, SecondSkinWriter.IsBodySkinMaterial, SecondSkinWriter.IsBodySkinMaterial) > 0);
            output.WriteLine($"e{set:D4}: {SkinSeamMeasure.Smeared(SkinSeamMeasure.Read(now))}");
        }
        Assert.True(split > 0, "no game top with three levels of detail was split");
    }

    [LocalDataFact(LocalData.UvMaps, AbLegs, Gen2Legs)]
    [Trait("Plan", "EDGE-gen3-skin-seams-11")]
    public void Onto_a_gen2_body_the_bytes_are_as_today()
    {
        var m = Move(AbLegs, Gen2Legs);
        Assert.NotEqual(m.Source, m.Today);
        Assert.Equal(m.Today, m.Now);
    }

    [LocalDataFact(LocalData.TbseUvMaps, BiboFeet, BiboLegs, TbseFeet, TbseLegs)]
    [Trait("Plan", "EDGE-gen3-skin-seams-14")]
    public void Bibo_skin_onto_TBSE()
    {
        var feet = Move(BiboFeet, TbseFeet, targetMale: true, LocalData.TbseUvMaps);
        Assert.True(SkinSeamMeasure.Smeared(feet.Before).Over10 > 500, "the fault does not show");
        Assert.True(Share(SkinSeamMeasure.Smeared(feet.After)) <= Share(Native(TbseFeet)),
                    $"{SkinSeamMeasure.Smeared(feet.After)} now, {Native(TbseFeet)} TBSE's own");
        Assert.Equal(0, SkinSeamMeasure.Smeared(feet.After).Over10);
        var legs = Move(BiboLegs, TbseLegs, targetMale: true, LocalData.TbseUvMaps);
        Assert.True(SkinSeamMeasure.Smeared(legs.After).Over10 <= SkinSeamMeasure.Smeared(legs.Before).Over10 * 0.05f);
        AssertBetterLit(feet, 0.6f);                                              // 23.7% of corners, 12.6% now
        AssertBetterLit(legs, 0.25f);                                             // 19.1%, 3.8%
    }

    /// <summary>The share of corners lit the wrong way is at most this part of what it was. Measured when this was written.</summary>
    private static void AssertBetterLit(Moved m, float part)
    {
        var (before, after) = (SkinSeamMeasure.WrongWay(m.Before, OnMap(m)), SkinSeamMeasure.WrongWay(m.After, OnMap(m)));
        Assert.True(Share(before) > 0.03f && Share(after) <= Share(before) * part, $"{after} now, {before} today");
    }

    [LocalDataFact(LocalData.UvMaps, AbFeet, AbLegs, RueFeet, RueLegs)]
    [Trait("Plan", "EDGE-gen3-skin-seams-17")]
    public void Rue_skin_onto_a_gen3_body_is_no_more_stretched_than_it_was_made()
    {
        foreach (var (from, to) in new[] { (RueFeet, AbFeet), (RueLegs, AbLegs) })
        {
            var m = Move(from, to);
            Assert.True(SkinSeamMeasure.Smeared(m.Before).Over10 > 200, "the fault does not show");
            Assert.True(SkinSeamMeasure.Smeared(m.After).Over3 <= SkinSeamMeasure.Smeared(m.Was).Over3);
            Assert.Equal(0, SkinSeamMeasure.Smeared(m.After).Over10);
            AssertBetterLit(m, 0.1f);                                             // 56.5% and 74.3%, 4.5% and 2.0% now
        }
    }

    [LocalDataFact(LocalData.UvMaps, Gen2Chest, Gen2Legs, Gen2Feet, AbChest, AbLegs, AbFeet)]
    [Trait("Plan", "EDGE-gen3-skin-seams-18")]
    public void Gen2_skin_onto_a_gen3_body()
    {
        var chest = Move(Gen2Chest, AbChest);
        Assert.True(SkinSeamMeasure.Smeared(chest.Before).Over3 > 50, "the fault does not show");
        Assert.Equal(0, SkinSeamMeasure.Smeared(chest.After).Over3);
        var legs = Move(Gen2Legs, AbLegs);
        Assert.True(SkinSeamMeasure.Smeared(legs.After).Over3 < SkinSeamMeasure.Smeared(legs.Before).Over3 * 0.5f);
        var feet = Move(Gen2Feet, AbFeet);
        Assert.True(SkinSeamMeasure.Smeared(feet.After).Over3 < SkinSeamMeasure.Smeared(feet.Before).Over3);
        AssertBetterLit(chest, 0.1f);                                             // 4.4%, 0.1% now
        AssertBetterLit(legs, 0.1f);                                              // 65.1%, 4.1%
        AssertBetterLit(feet, 0.15f);                                             // 78.4%, 7.5%
    }
}
