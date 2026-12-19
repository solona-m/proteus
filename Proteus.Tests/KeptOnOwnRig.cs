using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Refits of a garment kept on the body it was made for while its legs go onto another body (plan keep-own-body), and
/// the one-body baselines each is held to, through both engine entry points: the automatic refit's
/// (<see cref="RefitCore.PlanRefit"/>) and the Studio's (<see cref="RetargetInputs.StudioPlan"/>), each followed by the
/// skin match its caller makes. Neither models the masks, the hands pair, the YAS box or the watcher's routing (plan D13).
/// </summary>
internal static class KeptOnOwnRig
{
    internal const string Race = "0201";
    internal const string Dresses = LocalData.Mods + ":I Just Really Like Sweater Dresses, OK - by Solona";
    internal const string DressModel = "size/medium/chara/equipment/e6057/model/c0201e6057_top.mdl";
    internal const string Bibo = LocalData.Mods + ":Bibo+";
    internal const string Rue = LocalData.Mods + ":hs-Rue+-2.2.7-y0f";
    internal const string TandF = LocalData.Mods + ":tight&firmgen2body-nsfw-installer";
    internal const string Yab = LocalData.Mods + ":hs-Yet Another Body+-4.2.0-tmi";
    internal const string Tre = LocalData.TreMod;
    internal const string TreLegs = "Tre Legs (SmallClothes)";
    internal const string YabChest = "Chest - Smallclothes";

    internal static readonly Lazy<UVRemapService> Maps =
        new(() => new UVRemapService(Substitute.For<IPluginLog>(), LocalData.Path(LocalData.UvMaps)));

    internal enum Route { Auto, Studio }

    /// <summary>A body mod as the tests read it.</summary>
    internal sealed record Body(string Dir, BodySizeCatalog Catalog)
    {
        public static Body Of(string need) => new(System.IO.Path.GetFileName(LocalData.Path(need)), BodySizeCatalog.Read(LocalData.Path(need)));

        /// <summary>The one option of <paramref name="slot"/> in <paramref name="group"/> named <paramref name="name"/>.</summary>
        public BodyOption Option(string slot, string group, string name)
        {
            var found = Catalog.For(slot, Race).Where(o => string.Equals(o.Group, group, StringComparison.OrdinalIgnoreCase)
                                                            && string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase))
                               .ToList();
            Assert.True(found.Count == 1, $"{Dir} {slot}: {found.Count} options named {group} / {name}; it has "
                                          + string.Join(", ", Catalog.For(slot, Race).Select(o => o.FullLabel)));
            return found[0];
        }

        public string PathOf(BodyOption o) => Catalog.PathOf(o);

        public BodyOption First(string slot) => Catalog.For(slot, Race)[0];

        /// <summary>A chest of this body the same size as <paramref name="legs"/> (its first word), else its first.</summary>
        public BodyOption ChestLike(BodyOption legs)
        {
            string word = legs.Name.Split(' ', '-')[0];
            return Catalog.For("_top", Race).FirstOrDefault(o => o.Name.Split(' ', '-')[0].Equals(word, StringComparison.OrdinalIgnoreCase))
                   ?? First("_top");
        }
    }

    /// <summary>A garment and what it was made on: its body, and each part's file there.</summary>
    internal sealed record Garment(string Name, byte[] Bytes, ModelParts Parts, Body MadeOn, string ChestFrom, string LegsFrom);

    /// <summary>One refit's result, the last trace stage's node moves, and the pairs it was planned with.</summary>
    internal sealed record Run(BodyRetarget.Planned Plan, SecondSkinWriter.Vec3[] Last, IReadOnlyList<BodyRetarget.SlotPair> Pairs,
                               List<string> Log);

    /// <summary>
    /// The garment refitted with its chest onto <paramref name="chestTo"/> and its legs onto <paramref name="legsTo"/>, by
    /// one path. <paramref name="across"/> as the caller would set it (StudioPartBodies.Across); the automatic refit
    /// replaces the skin exactly when it goes across, the Studio when <paramref name="layOnBody"/>.
    /// </summary>
    internal static Run Refit(Garment g, Route path, string chestTo, string legsTo, bool across, bool layOnBody = true)
    {
        string? refused = BodyRetarget.BuildPair("_top", g.ChestFrom, chestTo, "_top", false, null, null, Maps.Value, out var chest);
        Assert.True(refused == null, $"chest pair {g.ChestFrom} -> {chestTo}: {refused}");
        refused = BodyRetarget.BuildPair("_dwn", g.LegsFrom, legsTo, "_dwn", false, null, null, Maps.Value, out var legs);
        Assert.True(refused == null, $"legs pair {g.LegsFrom} -> {legsTo}: {refused}");
        BodyRetarget.SlotPair[] pairs = [chest, legs];
        var log = new List<string>();
        SecondSkinWriter.Vec3[]? last = null;
        void Trace(string stage, SecondSkinWriter.Vec3[] nodes) { if (stage == "layer-order") last = nodes; }
        BodyRetarget.Planned plan;
        IReadOnlyList<string> skinOf;
        if (path == Route.Auto)
        {
            plan = RefitCore.PlanRefit(g.Parts, g.Bytes, pairs, "_top", across, gameGear: false, out _, log: log.Add, trace: Trace);
            skinOf = across ? [chestTo, legsTo] : [chestTo];
        }
        else
        {
            var rule = RetargetInputs.StudioSkin(replaceSkin: layOnBody, cutHidden: true, clearBody: false, gameGear: false,
                                                 "_top", crossSex: false);
            plan = RetargetInputs.StudioPlan(g.Parts, g.Bytes, pairs, "_top", new HashSet<int>(), layOnBody, across, rule,
                                             cut: true, pieces: null, carryPiercings: false, liftUnderbust: true,
                                             log: log.Add, trace: Trace);
            skinOf = StudioPartBodies.TargetPaths(chestTo, "chest", [(across ? "legs" : "chest", legsTo)]);
        }
        Assert.NotNull(last);
        plan = RefitCore.MatchSkinToBody(plan, g.ChestFrom, skinOf, Maps.Value, false, Substitute.For<IPluginLog>());
        return new Run(plan, last!, pairs, log);
    }

    /// <summary>Measured against the bodies the refit went onto.</summary>
    internal static MultiBodyMeasure.Outcome Measure(string what, Garment g, Run? run, string chestTo, string legsTo)
        => MultiBodyMeasure.Measure(what, g.Parts, g.Bytes, run?.Plan, MultiBodyMeasure.Targets.Of(chestTo, legsTo));

    /// <summary>
    /// The chest-body baseline (plan D2): the garment refitted onto the body it was made for alone — its chest onto
    /// <paramref name="chestTo"/>, its legs onto its own legs file — as each path would. The automatic refit makes no refit
    /// at all when the chest is already on its own file ("already fits"): the authored garment, measured as it is.
    /// </summary>
    internal static MultiBodyMeasure.Outcome ChestBaseline(Garment g, Route path, string chestTo, bool layOnBody = true)
    {
        bool same = string.Equals(System.IO.Path.GetFullPath(chestTo), System.IO.Path.GetFullPath(g.ChestFrom), StringComparison.OrdinalIgnoreCase);
        if (path == Route.Auto && same) return Measure("B1 (no refit)", g, null, chestTo, g.LegsFrom);
        var run = Refit(g, path, chestTo, g.LegsFrom, across: false, layOnBody);
        return Measure($"B1 {path}", g, run, chestTo, g.LegsFrom);
    }

    /// <summary>The legs-body baseline (plan D2): onto the legs' body alone, its chest the size of the legs target.</summary>
    internal static MultiBodyMeasure.Outcome LegsBaseline(Garment g, Route path, Body legsBody, BodyOption legsTo, bool layOnBody = true)
    {
        string chest = legsBody.PathOf(legsBody.ChestLike(legsTo));
        string legs = legsBody.PathOf(legsTo);
        var run = Refit(g, path, chest, legs, across: StudioPartBodies.Across(g.MadeOn.Dir, legsBody.Dir, [legsBody.Dir], false),
                        layOnBody);
        return Measure($"B2 {path} ({legsBody.ChestLike(legsTo).Name})", g, run, chest, legs);
    }

    /// <summary>The sweater dress, made on Bibo+ "Perky - Medium", with its legs size there.</summary>
    internal static Garment SweaterDress(Body bibo, IEnumerable<Body> candidates)
    {
        var bytes = File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(LocalData.Path(Dresses), DressModel));
        var g = ReadGarment("sweater dress (Bibo+)", bytes, candidates, out string? why);
        Assert.True(g != null, why);
        Assert.Equal(bibo.Dir, g!.MadeOn.Dir);
        return g;
    }

    /// <summary>
    /// A chest model read as the watcher reads it: the body and size it was made on (DetectSource over
    /// <paramref name="candidates"/>) and the legs size it reaches (OtherParts). Null, with <paramref name="why"/>, when it
    /// does not parse, no candidate is detected, or it does not reach the legs.
    /// </summary>
    internal static Garment? ReadGarment(string name, byte[] bytes, IEnumerable<Body> candidates, out string? why)
    {
        why = null;
        var parts = ModelPartReader.Read(bytes);
        if (parts == null) { why = $"{name}: does not parse"; return null; }
        var bones = new HashSet<string>(SecondSkinWriter.Parse(bytes).BoneNames, StringComparer.Ordinal);
        var list = candidates.ToList();
        var pick = RefitCore.DetectSource(parts, bones, "_top", Race, list.Select(b => (b.Dir, b.Catalog)).ToList(), null!, _ => true);
        if (pick == null) { why = $"{name}: no body detected"; return null; }
        var body = list.First(b => b.Dir == pick.Dir);
        var others = AutoRefitWatcher.OtherParts(parts, "_top", Race, pick, body.Catalog,
                                                 (_, options) => BodySizeMatch.Rank(parts, options, body.Catalog.PathOf, bones));
        if (!others.TryGetValue("_dwn", out var legsRel)) { why = $"{name}: does not reach the legs"; return null; }
        var legsFrom = body.Catalog.For("_dwn", Race).FirstOrDefault(o => RefitCore.Normal(o.Rel) == RefitCore.Normal(legsRel));
        if (legsFrom == null) { why = $"{name}: legs {legsRel} not in {body.Dir}'s catalog"; return null; }
        return new Garment(name, bytes, parts, body, body.PathOf(pick.Option), body.PathOf(legsFrom));
    }

    /// <summary>
    /// The user's case stood in for: the sweater dress fitted onto YAB+ <paramref name="medium"/> with YAB+'s legs
    /// (Studio, one body move, skin replaced), its cloth weighted to Medium's j_mune bones. <paramref name="detected"/>
    /// says what DetectSource reads it as, with Bibo+, Rue+ and YAB+ to choose from.
    /// </summary>
    internal static (byte[] Bytes, string LegsFrom, AutoRefitDecisions.Pick? Detected) YabDress(Body bibo, Body yab, IEnumerable<Body> candidates,
                                                                                               BodyOption medium)
    {
        var dress = SweaterDress(bibo, candidates);
        string legs = yab.PathOf(yab.First("_dwn"));
        var run = Refit(dress, Route.Studio, yab.PathOf(medium), legs,
                        across: StudioPartBodies.Across(bibo.Dir, yab.Dir, [yab.Dir], false));
        var bytes = run.Plan.Model;
        var parts = ModelPartReader.Read(bytes)!;
        var bones = new HashSet<string>(SecondSkinWriter.Parse(bytes).BoneNames, StringComparer.Ordinal);
        var detected = RefitCore.DetectSource(parts, bones, "_top", Race, candidates.Select(b => (b.Dir, b.Catalog)).ToList(),
                                              null!, _ => true);
        return (bytes, legs, detected);
    }

    /// <summary>The YAB+ dress read as made on <paramref name="madeOn"/> (the chest file it is refitted from).</summary>
    internal static Garment Reading(byte[] bytes, Body yab, BodyOption madeOn, string legsFrom)
        => new($"YAB+ dress read as {madeOn.Name}", bytes, ModelPartReader.Read(bytes)!, yab, yab.PathOf(madeOn), legsFrom);

    /// <summary>Whether two chest files are the same mesh (one body's sizes, moved point for point).</summary>
    internal static bool SameMesh(string a, string b)
    {
        if (BodyRetarget.BuildPair("_top", a, b, "_top", false, null, null, Maps.Value, out var pair) != null) return false;
        return pair.Correspondence.SameMesh;
    }

    /// <summary>
    /// The sweater dress's other size (plan (O)): the first Bibo+ chest other than the one it was made on that is the same
    /// mesh as it.
    /// </summary>
    internal static BodyOption OtherSize(Body bibo, Garment dress)
        => bibo.Catalog.For("_top", Race).Where(o => bibo.PathOf(o) != dress.ChestFrom)
               .First(o => SameMesh(dress.ChestFrom, bibo.PathOf(o)));

    /// <summary>The skin gate as the Studio asks it (<see cref="KeptOnOwnSkin.Claim"/>), on the garment's own made-for files.</summary>
    internal static KeptOnOwnSkin.ClaimAnswer Claim(Garment g)
        => KeptOnOwnSkin.Claim(g.Bytes, "_top", File.ReadAllBytes(g.ChestFrom), "_dwn", File.ReadAllBytes(g.LegsFrom));

    /// <summary>The garment's skin triangles below its made-for chest's waist line (<see cref="KeptOnOwnSkin.SkinBelowWaist"/>).</summary>
    internal static int SkinBelowWaist(Garment g)
        => KeptOnOwnSkin.SkinBelowWaist(g.Parts, ModelPartReader.Read(File.ReadAllBytes(g.ChestFrom))!);

    /// <summary>The skin gate on the garment's own "made for" files (plan D4).</summary>
    internal static IReadOnlySet<string> Claims(Garment g)
        => KeptOnOwnSkin.SpannedSlots(g.Parts, [("_top", ModelPartReader.Read(File.ReadAllBytes(g.ChestFrom))!),
                                                ("_dwn", ModelPartReader.Read(File.ReadAllBytes(g.LegsFrom))!)]);
}
