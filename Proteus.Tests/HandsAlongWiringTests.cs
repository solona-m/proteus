using System;
using System.Linq;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The hands going along with a top (see <c>RefitCore.HandsAlongPair</c>), wired into every refit path: the Studio, the
/// size set, the automatic refit and the CLI. ImGui cannot be drawn headlessly and the watcher needs a game, so the call
/// sites are read from source; the effect is in <see cref="HandsAlongTests"/> and <see cref="HandsAlongLocalTests"/>.
/// </summary>
public class HandsAlongWiringTests
{
    private const string Panel = "Proteus/Gui/BodyRetargetPanel.cs";
    private const string SizeSet = "Proteus/Services/SizeSet/SizeSetRefit.cs";
    private const string Watcher = "Proteus/Services/AutoRefit/AutoRefitWatcher.cs";
    private const string Cli = "Proteus.Refit/Program.cs";
    private const string Helper = "Proteus/Services/AutoRefit/RefitCore.HandsAlong.cs";
    private const string Call = "RefitCore.HandsAlongPair(";

    private static string Code(string relative)
        => string.Join('\n', SourceText.Read(relative).Split('\n').Select(l =>
        {
            int at = l.IndexOf("//", StringComparison.Ordinal);
            return at < 0 ? l : l[..at];
        }));

    private static int At(string code, string text, int from = 0)
    {
        int at = code.IndexOf(text, from, StringComparison.Ordinal);
        Assert.True(at >= 0, $"\"{text}\" not found");
        return at;
    }

    /// <summary>The statement from <paramref name="at"/> to its end.</summary>
    private static string Statement(string code, int at) => code[at..code.IndexOf(';', at)];

    [Fact]
    [Trait("Plan", "AC-top-hands-along-1")]
    [Trait("Plan", "EDGE-top-hands-along-17")]
    public void Every_refit_path_adds_the_hands_pair()
    {
        // [AC-top-hands-along-1] Each path calls the helper once, after every other pair is in and before the plan — so
        // [EDGE-top-hands-along-17] the hands go last, the hips, chest beneath and shared parts keeping their order.
        string panel = Code(Panel);
        int shared = At(panel, "pairs.AddRange(shared);");
        int call = At(panel, Call, shared);
        Assert.True(call < At(panel, "RetargetInputs.StudioPlan(", shared));

        string sizeSet = Code(SizeSet);
        int beneath = At(sizeSet, "pairs.Add(chestPair);");
        int legs = At(sizeSet, "pairs.Add(legsPair);");
        call = At(sizeSet, Call);
        Assert.True(call > beneath && call > legs);
        Assert.True(call < At(sizeSet, "BodyRetarget.Plan(", call));

        string watcher = Code(Watcher);
        int chest = At(watcher, "if (chestBeneathTo != null) pairs.Add(chestBeneathPair);");
        call = At(watcher, Call);
        Assert.True(call > chest && call < At(watcher, "RefitCore.PlanRefit(", call));

        string cli = Code(Cli);
        int legsPair = At(cli, "pairs.Add(legsPair);");
        call = At(cli, Call);
        Assert.True(call > legsPair && call < At(cli, "BodyRetarget.Plan(", call));

        foreach (string code in new[] { panel, sizeSet, watcher, cli })
            Assert.Equal(1, code.Split(Call).Length - 1);
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-4")]
    [Trait("Plan", "EDGE-top-hands-along-11")]
    [Trait("Plan", "EDGE-top-hands-along-24")]
    public void Cross_sex_and_mens_versions_never_take_hands()
    {
        // [EDGE-top-hands-along-11] The Studio gates the hands on a pick for the same sex; [EDGE-top-hands-along-24] the
        // size set's men's versions and the cross-sex job never call the helper.
        string panel = Code(Panel);
        Assert.Contains("bool handsAllowed = targetMale == null && !crossSex;", panel);
        Assert.Contains("bool reachesHands = handsAllowed && garmentSlot == \"_top\"", panel);
        foreach (string file in new[] { "Proteus/Services/CrossSexRefitJob.cs", "Proteus/Services/SizeSet/SizeSetRefit.CrossSex.cs" })
            Assert.DoesNotContain("HandsAlongPair", Code(file));
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-4")]
    [Trait("Plan", "EDGE-top-hands-along-23")]
    public void Hands_are_read_only_behind_the_gate_and_never_under_a_racial_bake()
    {
        // [EDGE-top-hands-along-23] The automatic refit under a racial bake goes alone, said — as the Studio's bent catalog,
        // which has no hands, leaves them out. The hands' masks are read only for a top that reaches the hand, so a refit
        // that never wants them never reads them.
        string watcher = Code(Watcher);
        int bake = At(watcher, "if (reachesHands && route.Any)");
        int call = At(watcher, Call);
        Assert.True(bake < call);
        Assert.Contains("else if (reachesHands", watcher[bake..call]);
        Assert.Contains("bool reachesHands = primary == \"_top\" && RefitCore.ClothReachesHands(garment, bytes);", watcher);
        string cli = Code(Cli);
        Assert.Contains("if (reachesHands && " + Call, cli);
        Assert.Contains("bool reachesHands = slot == \"_top\" && !opts.ContainsKey(\"no-hands\")", cli);
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-4")]
    [Trait("Plan", "EDGE-top-hands-along-20")]
    [Trait("Plan", "EDGE-top-hands-along-18")]
    public void Every_path_goes_through_the_one_helper()
    {
        // [EDGE-top-hands-along-20] No path builds the hands pair itself, so the helper's catch covers all four.
        foreach (string file in new[] { Panel, SizeSet, Watcher, Cli })
        {
            string code = Code(file);
            Assert.DoesNotContain("BuildPair(\"_glv\"", code);
            Assert.DoesNotContain("BuildPair(RefitCore.HandsSlot", code);
        }
        string helper = Code(Helper);
        int build = At(helper, "BodyRetarget.BuildPair(HandsSlot");
        Assert.True(helper.LastIndexOf("try", build, StringComparison.Ordinal) > 0);
        Assert.Contains("catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)", helper);
        // [EDGE-top-hands-along-18] The new hands are taken as the chosen option, as every other slot is.
        Assert.Contains("targetMask?.Onto(to)", Statement(helper, build));
    }

    [Fact]
    [Trait("Plan", "AC-top-hands-along-5")]
    public void Asked_slots_per_path()
    {
        // [AC-top-hands-along-5] The slots asked for, never the pairs that survived.
        string panel = Code(Panel);
        Assert.Contains("var handsAsked = RefitCore.AskedSlots(garmentSlot, RetargetInputs.Chosen(Slots(ctx), from, to), []);", panel);
        string watcher = Code(Watcher);
        Assert.Contains("var handsAsked = RefitCore.AskedSlots(primary, others.Select(o => o.Slot), otherFrom.Keys);", watcher);
        Assert.Contains("RefitCore.HandsAlongPair(primary, true, handsAsked,", watcher);
        Assert.Contains("RefitCore.AskedSlots(piece.Slot, [], [])", Code(SizeSet));
        Assert.Contains("RefitCore.AskedSlots(slot, legs != null ? [\"_dwn\"] : [], [])", Code(Cli));
        foreach (string file in new[] { Panel, SizeSet, Watcher, Cli })
        {
            string code = Code(file);
            string call = Statement(code, At(code, Call));
            Assert.DoesNotContain("pairs.Select", call);
            Assert.DoesNotContain("pairs.Skip", call);
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-top-hands-along-16")]
    public void Auto_refit_takes_the_leads_hands()
    {
        // [EDGE-top-hands-along-16] The lead body's catalog and its own mask, never the worn hands' (TargetMask).
        string watcher = Code(Watcher);
        string call = Statement(watcher, At(watcher, Call));
        Assert.Contains("lead.Dir, lead.Catalog, target", call);
        Assert.Contains("RefitCore.MaskOf(lead.Dir, lead.Catalog, RefitCore.HandsSlot", call);
        Assert.DoesNotContain("TargetMask(", call);
    }

    [Fact]
    [Trait("Plan", "EDGE-top-hands-along-22")]
    [Trait("Plan", "EDGE-top-hands-along-14")]
    public void Studio_hands_masks_come_from_the_mods_own_catalogs()
    {
        // [EDGE-top-hands-along-22] Masks from the mods' own catalogs, read on the framework thread; the option picked from
        // the catalogs the sizes are of. Never a part body's mask.
        string panel = Code(Panel);
        string start = panel[At(panel, "private void StartPlan(")..];
        int run = At(start, "planTask = Task.Run(");
        foreach (string capture in new[]
                 {
                     "var handsSourceMod = fromCatalog ?? catalog;", "var handsTargetMod = catalog;",
                     "var handsSourceSelected = SelectedOf(handsMaskSourceDir, handsSourceMod);",
                     "var handsTargetSelected = SelectedOf(handsTargetDir, handsTargetMod);",
                     "string? handsSourceDir = SourceDir ?? bodyDir, handsTargetDir = bodyDir, handsMaskSourceDir = SourceDir;",
                     "var handsAsked = RefitCore.AskedSlots(",
                 })
            Assert.True(At(start, capture) < run, capture);
        string worker = start[run..At(start, "catch (Exception ex)", run)];
        Assert.Contains("RefitCore.MaskOf(handsMaskSourceDir, handsSourceMod, RefitCore.HandsSlot, handsSourceSelected)", worker);
        Assert.Contains("RefitCore.MaskOf(handsTargetDir, handsTargetMod, RefitCore.HandsSlot, handsTargetSelected,", worker);
        foreach (string unread in new[] { "SelectedOf(", "fromCatalog", "partBodies", "PartTarget(RefitCore.HandsSlot", "MasksFor(\"_glv\")" })
            Assert.DoesNotContain(unread, worker);
        string call = Statement(worker, At(worker, Call));
        Assert.Contains("handsSourceDir, sources, garmentFrom!", call);
        Assert.Contains("handsTargetDir, snapshot, option", call);
        // [EDGE-top-hands-along-14] One hands pair per plan, whichever sizes share it.
        Assert.Contains("handsPairs))", call);
        Assert.True(At(worker, "var handsPairs = new RefitCore.HandsPairs();") < At(worker, Call));
        string sizeSet = Code(SizeSet);
        Assert.Contains("out var handsPair, out _, handsPairs))", Statement(sizeSet, At(sizeSet, Call)));
    }
}
