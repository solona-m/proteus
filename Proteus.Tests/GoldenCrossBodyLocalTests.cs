using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// Whole cross-body refits — the swap, the weights and the push-out, with real body files — pinned byte for byte. The
/// skinless-target change switches every target surface of the refit on one gate; these pairs are on its far side (the
/// target has skin wherever the source has), so they must come out exactly as they did before it. Recorded 2026-10-20
/// on test cf0fa3d (build 1324), before any of that change was made.
/// </summary>
[Trait("Speed", "Slow")]
public class GoldenCrossBodyLocalTests(ITestOutputHelper output)
{
    internal const string Laurel = LocalData.Mods + ":[Jaque] Laurel Attire [July 2025]";
    private const string Neolithe = LocalData.Mods + ":Neolithe [ALL IN ONE]";
    private const string Bibo = LocalData.Mods + ":Bibo+";
    internal const string Bottoms = "valentione emissary/bottom/chara/equipment/e6144/model/c0201e6144_dwn.mdl";
    private const string BiboLegs = "bottoms - small clothes/type a - medium/chara/equipment/e0000/model/c0201e0000_dwn.mdl";
    private const string MuseGenA = "Smallclothes Legs/Defined - Gen A/chara/equipment/e0000/model/c0201e0000_dwn.mdl";

    /// <summary>The model each refit wrote, by SHA-256, and how many cloth nodes its push moved.</summary>
    private static readonly Dictionary<string, (string Sha, int Pushed)> Recorded = new()
    {
        ["muse gen a / studio"] = ("D2928EDB51CCAD93191D377D94A4E47985AF647961390935523F474DA27D71CF", 3080),
        ["muse gen a / auto"] = ("72D2D55F5453593727A4A21A9383AD2068328EBD3EFA8DDCEECFA35A0AE40D6A", 3080),
        ["bibo+ / studio"] = ("C3E7ABBC64ACCCC936E6466397C7FCD26C46438D6B0EED779170877417E36200", 3266),
        ["bibo+ / auto"] = ("66FC03EBC889E2DAA8AB8672C9830A00ABA9380748EDD471F127F3BBC832E0B3", 3266),
    };

    /// <summary>The same refits as the build makes them now: 1501's coarse-face sag cap and pressed-skin cut on (recorded
    /// 2026-11-24), and slay-ride-bust-clip's held rules (re-recorded 2026-12-02: 22 laid-on nodes and 529 held faces each;
    /// no fold, turned triangle or layer inversion more, skin through Bibo+ 0.14 cm² less, Muse the same — see
    /// <see cref="HeldRulesReachDiagnosticTests"/>). The cases above keep their old bytes with all those knobs.</summary>
    private static readonly Dictionary<string, string> RecordedNow = new()
    {
        ["muse gen a / studio"] = "8C58D791F8EEB8EEBAECD701CA43311E1C410A787BD2DDEA5AD9BB30B3E5C1B2",
        ["muse gen a / auto"] = "81182EAAAC259E78EB4E326E16DB4BCC6A803ED245EE78BE59A4DC9E53AA8285",
        ["bibo+ / studio"] = "B763B2B2DD6750E3481A2B42381A252129794B1154EE3B21286F8A93251136AD",
        ["bibo+ / auto"] = "7D85C8DCF992EB63A16A7EB89B1175F47FA5CCFCE38E3B3565272E2AB188F345",
    };

    [LocalDataTheory(Laurel, Neolithe, Bibo, LocalData.MusePack)]
    [MemberData(nameof(Cases))]
    [Trait("Plan", "AC-starlight-bottoms-4")]
    [Trait("Plan", "EDGE-starlight-bottoms-13")]
    public void A_cross_body_refit_onto_a_body_with_skin_is_as_it_is_now(string target, string path)
    {
        var (sha, pushed, _) = Refit(target, path, current: true);
        output.WriteLine($"[\"{target} / {path}\"] = \"{sha}\", pushed {pushed}");
        Assert.Equal(RecordedNow[$"{target} / {path}"], sha);
    }

    public static IEnumerable<object[]> Cases()
    {
        foreach (var target in new[] { "muse gen a", "bibo+" })
            foreach (var path in new[] { "studio", "auto" })
                yield return [target, path];
    }

    [LocalDataTheory(Laurel, Neolithe, Bibo, LocalData.MusePack)]
    [MemberData(nameof(Cases))]
    [Trait("Plan", "AC-skinless-target-5")]
    [Trait("Plan", "EDGE-seam-weights-15")]
    [Trait("Plan", "EDGE-slay-ride-bust-clip-37")]
    public void A_cross_body_refit_onto_a_body_with_skin_is_as_it_was(string target, string path)
    {
        var (sha, pushed, model) = Refit(target, path);
        output.WriteLine($"[\"{target} / {path}\"] = (\"{sha}\", {pushed}),");
        var (wantSha, wantPushed) = Recorded[$"{target} / {path}"];
        Assert.Equal(wantSha, sha);
        Assert.Equal(wantPushed, pushed);
        // [EDGE-seam-weights-15] With 1382's seam weights: the same refit, weights apart.
        SeamWeightsTests.SameGeometry(model, Refit(target, path, seams: true).Model);
    }

    /// <param name="heldOff">With slay-ride-bust-clip's held rules off (see <see cref="GenitalSwitchesTests.HeldRulesOff"/>),
    /// as the build as it is: what <see cref="HeldRulesReachDiagnosticTests"/> compares against.</param>
    internal static (string Sha, int Pushed, byte[] Model) Refit(string target, string path, bool seams = false,
                                                                 bool current = false, bool heldOff = false,
                                                                 bool laidOnSnapped = false)
    {
        var bodies = new[] { Neolithe }
            .Select(b => (Dir: Path.GetFileName(LocalData.Path(b)), Catalog: BodySizeCatalog.Read(LocalData.Path(b)))).ToList();
        var bytes = File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(LocalData.Path(Laurel), Bottoms));
        var garment = ModelPartReader.Read(bytes)!;
        var from = RefitCore.DetectSource(garment, new HashSet<string>(SecondSkinWriter.Parse(bytes).BoneNames, StringComparer.Ordinal),
                                          "_dwn", "0201", bodies, null, _ => true)!;
        string source = bodies[0].Catalog.PathOf(from.Option);

        string temp = Path.Combine(Path.GetTempPath(), "proteus-golden-cross-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            string targetPath;
            if (target == "bibo+")
                targetPath = BodySizeCatalog.ResolveCaseInsensitive(LocalData.Path(Bibo), BiboLegs);
            else
            {
                targetPath = Path.Combine(temp, "c0201e0000_dwn.mdl");
                File.WriteAllBytes(targetPath, LocalData.PackEntry(LocalData.MusePack, MuseGenA));
            }
            Assert.Null(BodyRetarget.BuildPair("_dwn", source, targetPath, "_dwn", false, null, null, null, out var pair));

            // As it was recorded: a seam's split vertices weighted each on its own, as builds before 1382 did. Measured on
            // these refits at 1382: 136-137 vertices on 55-59 seams took one weighting, the most any moved 0.150, positions
            // untouched (the seam rule writes weights alone); judged in SeamWeightsTests.
            // And before 1501's coarse-face sag cap and pressed-skin cut, and before slay-ride-bust-clip's held rules, unless
            // asked for the build as it is.
            bool held = !current || heldOff;
            var plan = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoSeamWeights: !seams && !current,
                                                                       NoCoarseSag: !current, NoPressedSkinCut: !current, NoKneeStandoff: !current,
                                                                       NoLaidOnHold: held, NoAuthoredThroughHold: held,
                                                                       NoRootedCrossing: held, NoRootedCoverMargin: held,
                                                                       LaidOnSnapped: laidOnSnapped),
                                               () => path == "studio"
                ? BodyRetarget.Plan(garment, bytes, [pair], "_dwn", held: new HashSet<int>(), replaceSkin: true,
                                    acrossBodies: true, cutHidden: true)
                : RefitCore.PlanRefit(garment, bytes, [pair], "_dwn", across: true, gameGear: false, out _));
            return (Convert.ToHexString(SHA256.HashData(plan.Model)), plan.Report.Pushed, plan.Model);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
