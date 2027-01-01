using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NSubstitute;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// #143, #152, #166 on the real mods: Slay Ride's top read on Neolithe with a one-size copy of Neolithe's smallclothes
/// body installed; Beach Briefs' TBSE-X cut from the option whose skin sits nearer; the Starlight Tunic still unguessed.
/// </summary>
[Trait("Speed", "Slow")]
public class MadeOnReadingLocalTests(ITestOutputHelper output)
{
    internal const string ProteusDressPack = LocalData.ModPacks + ":ProteusDress.pmp";
    internal const string SlayRideBySolona = LocalData.Mods + ":Slay Ride - by Solona";
    private const string SlayRideTop = "items/top/chara/equipment/e0231/model/c0201e0231_top.mdl";
    private const string Neolithe = "Neolithe [ALL IN ONE]";

    private static (ModelParts Garment, HashSet<string> Bones) Garment(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return (ModelPartReader.Read(bytes)!, new HashSet<string>(SecondSkinWriter.Parse(bytes).BoneNames, StringComparer.Ordinal));
    }

    /// <summary>Every installed body, plus ProteusDress unpacked beside them.</summary>
    private static List<(string Dir, BodySizeCatalog Catalog)> BodiesWithTheCopy(out string copyDir)
    {
        string copy = SizeSetSkinMisfitTests.Unpacked(ProteusDressPack);
        copyDir = "ProteusDress";
        var mods = SizeSetBatch.ScanBodies(LocalData.Path(LocalData.Mods)).Select(b => (b.Dir, b.Catalog)).ToList();
        mods.Add((copyDir, BodySizeCatalog.Read(copy)));
        return mods;
    }

    private (AutoRefitDecisions.Pick? Pick, List<string> Notes) Detect(IReadOnlyList<(string Dir, BodySizeCatalog Catalog)> mods,
                                                                      Func<string, bool> enabled, bool noWholeRead = false)
    {
        var (garment, bones) = Garment(Path.Combine(LocalData.Path(SlayRideBySolona), SlayRideTop));
        var notes = new List<string>();
        var pick = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoWholeRead: noWholeRead),
            () => RefitCore.DetectSource(garment, bones, "_top", "0201", mods, Neolithe, enabled, notes.Add));
        foreach (var n in notes) output.WriteLine(n);
        output.WriteLine($"=> {pick?.Dir} / {pick?.Option.Rel} ({pick?.Confidence})");
        return (pick, notes);
    }

    [LocalDataFact(LocalData.Mods, SizeSetBatchData.Neolithe, SlayRideBySolona, ProteusDressPack)]
    [Trait("Plan", "AC-made-on-reading-1")]
    [Trait("Plan", "EDGE-made-on-reading-5")]
    [Trait("Plan", "EDGE-made-on-reading-24")]
    public void Slay_Ride_is_read_on_Neolithe_not_its_copy()
    {
        var mods = BodiesWithTheCopy(out string copyDir);
        bool Known(string dir) => dir == Neolithe;   // the size set's KnownBody: the table's body mod

        var (pick, notes) = Detect(mods, Known);
        Assert.NotNull(pick);
        Assert.Equal(Neolithe, pick!.Dir);
        Assert.Equal("extra chest - smallclothes/sfw almond xs.mdl", RefitCore.Normal(pick.Option.Rel));
        Assert.Equal(BodySizeMatch.Confidence.Exact, pick.Confidence);
        Assert.Contains(notes, n => n.StartsWith("read whole", StringComparison.Ordinal) && n.Contains(Neolithe));

        var (before, _) = Detect(mods, Known, noWholeRead: true);   // the repro
        Assert.Equal(copyDir, before?.Dir);
    }

    /// <summary>The whole run (chest, legs, ends): made on Neolithe [ALL IN ONE] / SFW Almond XS (Exact), and no size
    /// cut from ProteusDress, with the copy among the bodies.</summary>
    [LocalDataFact(LocalData.Mods, SizeSetBatchData.Neolithe, SlayRideBySolona, ProteusDressPack, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-made-on-reading-1")]
    public void Slay_Ride_size_set_cuts_from_Neolithe_with_the_copy_installed()
    {
        string copy = SizeSetBatchData.CopyOf(SlayRideBySolona, withRecord: true);
        var bodies = SizeSetBatch.ScanBodies(LocalData.Path(LocalData.Mods)).ToList();
        string dress = SizeSetSkinMisfitTests.Unpacked(ProteusDressPack);
        bodies.Add(new BodyModIndex.Entry("ProteusDress", "ProteusDress", BodySizeCatalog.Read(dress)));
        var plugin = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
        var log = new SizeSetRefit.RunLog();
        SizeSetRefit.Run(new SizeSetRefit.Request(copy, ["neolithe", "rue"], Yas: false, Remake: true, bodies, SizeSetBatchData.Game()),
                         log, new UVRemapService(plugin, LocalData.Path(LocalData.UvMaps)), plugin, _ => { }, CancellationToken.None);
        // Each log call as its line, filled in.
        var lines = plugin.ReceivedCalls().Select(c => c.GetArguments())
                          .Where(a => a.FirstOrDefault() is string && a.Skip(1).FirstOrDefault() is object[])
                          .Select(a => string.Format((string)a[0]!, (object[])a[1]!)).Concat(log.Notes).ToList();
        foreach (var s in log.Sizes) output.WriteLine($"{s.Piece} {s.Option} {s.Status} {s.ReasonCode} from {s.From} cut {s.CutFrom}");

        Assert.True(log.Made > 0);
        // "size set: {piece} from {option} made on {body} / {size} ({confidence})"
        Assert.Contains(lines, l => l.Contains(" made on Neolithe [ALL IN ONE] / ", StringComparison.Ordinal)
                                    && l.Contains("Almond XS", StringComparison.OrdinalIgnoreCase)
                                    && l.EndsWith("(Exact)", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Sizes, s => (s.From ?? "").Contains("ProteusDress", StringComparison.Ordinal)
                                              || (s.CutFrom ?? "").Contains("ProteusDress", StringComparison.Ordinal));
    }

    private const string GeometricSkirt = "leg size/{0}/chara/equipment/e6010/model/c0201e6010_dwn.mdl";

    private (AutoRefitDecisions.Pick? Pick, List<string> Notes) Geometric(string size, IReadOnlyList<(string Dir, BodySizeCatalog Catalog)> mods)
    {
        var (garment, bones) = Garment(Path.Combine(LocalData.Path(LocalData.GeometricMod), string.Format(GeometricSkirt, size)));
        var notes = new List<string>();
        var pick = RefitCore.DetectSource(garment, bones, "_dwn", "0201", mods, Neolithe, _ => true, notes.Add);
        foreach (var n in notes) output.WriteLine(n);
        output.WriteLine($"=> {pick?.Dir} / {pick?.Option.Label} ({pick?.Confidence})");
        return (pick, notes);
    }

    private static bool ReadWholeLine(string n) => n.StartsWith("read whole, as", StringComparison.Ordinal);

    /// <summary>
    /// "fix pubes", a one-size copy of a Bibo+ legs size, installed beside Bibo+. The Small skirt ties the copy (60.4%)
    /// and Bibo+ read whole (60.3%); the tie goes to Bibo+, which ranks its Small sizes Ambiguous, so the reading before
    /// the whole read stands (AC-7). The Medium skirt is Bibo+'s own Type A - Medium. Tre and lithe, sampled under 25%,
    /// are not read whole.
    /// </summary>
    [LocalDataFact(LocalData.Mods, LocalData.GeometricMod, LocalData.FixPubesMod, SizeSetBatchData.Neolithe)]
    [Trait("Plan", "AC-made-on-reading-7")]
    [Trait("Plan", "EDGE-made-on-reading-4")]
    [Trait("Plan", "EDGE-made-on-reading-29")]
    public void Geometrics_skirts_beside_fix_pubes()
    {
        var mods = SizeSetBatch.ScanBodies(LocalData.Path(LocalData.Mods)).Select(b => (b.Dir, b.Catalog)).ToList();
        var target = mods.Single(b => b.Dir == Neolithe);
        var order = RefitCore.SearchOrder(Neolithe, target.Catalog, mods.Where(b => b.Dir != Neolithe), null);

        var (small, smallNotes) = Geometric("small", order);
        Assert.Equal("fix pubes", small?.Dir);
        Assert.True(AutoRefitDecisions.Proceed(small!.Confidence), small.Confidence.ToString());
        Assert.Contains(smallNotes, n => ReadWholeLine(n) && n.Contains(": Bibo+ ", StringComparison.Ordinal));
        Assert.Contains(smallNotes, n => ReadWholeLine(n) && n.Contains(": [IVCS] Bibo+ ", StringComparison.Ordinal));
        Assert.Contains(smallNotes, n => n.StartsWith("read whole: Bibo+ / ", StringComparison.Ordinal) && n.Contains("ranks Ambiguous")
                                         && n.Contains("the reading before the whole read stands: fix pubes / "));

        var (medium, mediumNotes) = Geometric("medium", order);
        Assert.Equal("Bibo+", medium?.Dir);
        Assert.Equal("Type A - Medium", medium!.Option.Label);
        Assert.Equal(BodySizeMatch.Confidence.Exact, medium.Confidence);
        Assert.Contains(mediumNotes, n => ReadWholeLine(n) && n.Contains(": Bibo+ 100.0%", StringComparison.Ordinal));
        Assert.Contains(mediumNotes, n => n.StartsWith("read whole: [IVCS] Bibo+ not read", StringComparison.Ordinal));

        foreach (var n in smallNotes.Concat(mediumNotes).Where(ReadWholeLine))
        {
            Assert.DoesNotContain("Tre", n, StringComparison.Ordinal);
            Assert.DoesNotContain("lithe", n, StringComparison.Ordinal);
        }
    }

    /// <summary>The size set keeps the Small skirt as a source, read as fix pubes — with an author's Made on too, which
    /// a reading that can proceed pre-empts, as builds before made-on-reading did (EDGE-33).</summary>
    [LocalDataTheory(LocalData.Mods, LocalData.GeometricMod, LocalData.FixPubesMod, LocalData.GameData, LocalData.UvMaps)]
    [InlineData(null)]
    [InlineData("Bibo+")]
    [Trait("Plan", "AC-made-on-reading-7")]
    [Trait("Plan", "EDGE-made-on-reading-33")]
    public void Geometrics_size_set_keeps_its_small_skirt_as_a_source(string? madeOn)
    {
        List<string> Run(bool noWholeRead)
        {
            string copy = SizeSetBatchData.CopyOf(LocalData.GeometricMod, withRecord: true);
            var bodies = SizeSetBatch.ScanBodies(LocalData.Path(LocalData.Mods)).ToList();
            var plugin = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
            var log = new SizeSetRefit.RunLog();
            BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoWholeRead: noWholeRead), () =>
            {
                SizeSetRefit.Run(new SizeSetRefit.Request(copy, ["rue"], Yas: false, Remake: true, bodies, SizeSetBatchData.Game(),
                                                          MadeOn: madeOn),
                                 log, new UVRemapService(plugin, LocalData.Path(LocalData.UvMaps)), plugin, _ => { }, CancellationToken.None);
                return 0;
            });
            var lines = plugin.ReceivedCalls().Select(c => c.GetArguments())
                              .Where(a => a.FirstOrDefault() is string && a.Skip(1).FirstOrDefault() is object[])
                              .Select(a => string.Format((string)a[0]!, (object[])a[1]!)).Concat(log.Notes).ToList();
            foreach (var l in lines.Where(l => l.Contains("made on", StringComparison.Ordinal))) output.WriteLine(l);
            return lines;
        }

        // The primary option's line ("… from Small made on fix pubes / … (Guess)") or, under Made on, the per-option note
        // ("Small: read as made on fix pubes (Guess), …"): either says Small was read as the copy and sized from it.
        static bool SmallFromFixPubes(string l) => l.Contains("from Small made on fix pubes / ", StringComparison.Ordinal)
                                                   || l.Contains("Small: read as made on fix pubes (", StringComparison.Ordinal);
        // Without Made on only the primary option's reading is logged, so the run without the whole read (where Medium,
        // read as the copy at 74.6%, is the primary) says nothing of Small: compared with A under Made on only.
        foreach (bool noWholeRead in madeOn == null ? new[] { false } : new[] { false, true })
        {
            var lines = Run(noWholeRead);
            var line = lines.First(SmallFromFixPubes);
            Assert.DoesNotContain("(Ambiguous)", line, StringComparison.Ordinal);
            Assert.DoesNotContain(lines, l => l.Contains("Small", StringComparison.OrdinalIgnoreCase)
                                              && l.Contains("made on Bibo+ / ", StringComparison.Ordinal) && l.Contains("(Ambiguous)"));
            if (madeOn != null)
                Assert.Contains(lines, l => l.Contains("read as made on fix pubes", StringComparison.Ordinal)
                                            && l.Contains("not on the body chosen under Made on", StringComparison.Ordinal));
        }
    }

    [LocalDataFact(LocalData.Mods, SizeSetBatchData.Neolithe, SlayRideBySolona, ProteusDressPack, LocalData.GameData)]
    [Trait("Plan", "AC-made-on-reading-2")]
    [Trait("Plan", "EDGE-made-on-reading-6")]
    public void Auto_refit_reads_Slay_Ride_on_Neolithe_with_the_copy_switched_on()
    {
        var bodies = BodiesWithTheCopy(out _);
        var target = bodies.Single(b => b.Dir == Neolithe);
        var vanilla = VanillaBodyCatalog.Read("0201", SizeSetBatchData.Game());
        var order = RefitCore.SearchOrder(Neolithe, target.Catalog, bodies.Where(b => b.Dir != Neolithe), vanilla);

        var (pick, _) = Detect(order, _ => true);
        Assert.Equal(Neolithe, pick?.Dir);
        Assert.Equal("extra chest - smallclothes/sfw almond xs.mdl", RefitCore.Normal(pick!.Option.Rel));
    }

    private (SizeSetRefit.RunLog Log, List<string> Lines) BeachBriefs(bool noNearerTwin, string? into = null)
    {
        string copy = into ?? SizeSetSkinMisfitTests.Unpacked(LocalData.BeachBriefsPack);
        var log = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
        var runLog = new SizeSetRefit.RunLog();
        BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoNearerTwin: noNearerTwin), () =>
        {
            SizeSetBatch.Run(new SizeSetBatch.Inputs(copy, LocalData.Path(LocalData.Mods), ["tbse", "tbse-x"], true, false,
                                                     SizeSetBatchData.Game(),
                                                     new UVRemapService(log, LocalData.Path(LocalData.TbseUvMaps)), log),
                             runLog, _ => { }, CancellationToken.None);
            return 0;
        });
        var lines = new List<string>();
        foreach (var call in log.ReceivedCalls())
        {
            var args = call.GetArguments();
            // Each call also as its template filled in, so a test can tie an argument to its line.
            if (args.FirstOrDefault() is string template && args.Skip(1).FirstOrDefault() is object[] fill)
                try { lines.Add(string.Format(template, fill)); } catch (FormatException) { }
            foreach (var a in args.OfType<object[]>().SelectMany(x => x).OfType<string>())
                lines.Add(a);
        }
        lines.AddRange(runLog.Notes);
        foreach (var s in runLog.Sizes)
            output.WriteLine($"{s.Body} {s.Status} cut from {s.CutFrom} ({s.ReasonCode}) folded {s.Measures?.Folded} worst {s.Measures?.WorstMoveMm}");
        return (runLog, lines);
    }

    [LocalDataFact(LocalData.Mods, LocalData.BeachBriefsPack, LocalData.TbseUvMaps, LocalData.GameData)]
    [Trait("Plan", "AC-made-on-reading-3")]
    [Trait("Plan", "EDGE-made-on-reading-15")]
    public void Beach_Briefs_TBSE_X_is_cut_from_Default()
    {
        var (run, lines) = BeachBriefs(noNearerTwin: false);
        var tbsex = run.Sizes.Where(s => s.Status == SizeSetRefit.SizeStatus.Made
                                         && (s.Body ?? "").Contains("x", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(tbsex);
        Assert.All(tbsex, s => Assert.Equal("Default (Penis)", s.CutFrom));
        Assert.Contains(lines, l => l.Contains("Twink (Penis) reads as the same size as Default (Penis), whose skin sits nearer it",
                                               StringComparison.Ordinal));
        // EDGE-15: the replaced primary is followed — the primary line names Default.
        Assert.Contains(lines, l => l.Contains("size set:", StringComparison.Ordinal)
                                    && l.Contains("from Default (Penis) made on The Body SE", StringComparison.Ordinal));

        var (before, _) = BeachBriefs(noNearerTwin: true);
        Assert.Contains(before.Sizes, s => s.Status == SizeSetRefit.SizeStatus.Made && s.CutFrom == "Twink (Penis)");
    }

    /// <summary>Sizes an earlier build cut from the farther twin stay as they were: a run without Remake reports them
    /// already there and changes no file.</summary>
    [LocalDataFact(LocalData.Mods, LocalData.BeachBriefsPack, LocalData.TbseUvMaps, LocalData.GameData)]
    [Trait("Plan", "EDGE-made-on-reading-18")]
    public void An_option_already_made_from_the_farther_twin_stays_as_it_was()
    {
        string copy = SizeSetSkinMisfitTests.Unpacked(LocalData.BeachBriefsPack);
        var (first, _) = BeachBriefs(noNearerTwin: true, into: copy);
        var made = first.Sizes.Where(s => s.Status == SizeSetRefit.SizeStatus.Made).ToList();
        Assert.NotEmpty(made);
        var before = Directory.GetFiles(copy, "*", SearchOption.AllDirectories)
                              .ToDictionary(f => f, f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));

        var (second, _) = BeachBriefs(noNearerTwin: false, into: copy);

        foreach (var m in made)
            Assert.Contains(second.Sizes, s => s.Option == m.Option && s.ReasonCode == SizeSetRefit.Codes.AlreadyThere);
        var after = Directory.GetFiles(copy, "*", SearchOption.AllDirectories)
                             .ToDictionary(f => f, f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));
        Assert.Equal(before, after);
    }

    /// <summary>#166: SKIPPED until the owner reinstalls "Starlight Tunic TF3 L" (its .ttmp2 is only on the Desktop).</summary>
    [LocalDataFact(LocalData.Mods, LocalData.StarlightTunicMod, LocalData.CryAbBodyMod)]
    [Trait("Plan", "AC-made-on-reading-5")]
    [Trait("Plan", "EDGE-made-on-reading-3")]
    public void Starlight_tunic_is_still_not_guessed()
    {
        var (garment, bones) = Garment(Path.Combine(LocalData.Path(LocalData.StarlightTunicMod),
                                                    "Base/SFW/chara/equipment/e0231/model/c0201e0231_top.mdl"));
        var mods = SizeSetBatch.ScanBodies(LocalData.Path(LocalData.Mods)).Select(b => (b.Dir, b.Catalog)).ToList();
        var notes = new List<string>();
        Assert.Null(RefitCore.DetectSource(garment, bones, "_top", "0201", mods, Neolithe, _ => true, notes.Add));
        Assert.DoesNotContain(notes, n => n.StartsWith("read whole", StringComparison.Ordinal));

        // The size set, told it was made on AB Body: FreyjaAF Large is read, too far off to be sure, and
        // put there by best guess, that body being always used (made-on-always); without it,
        // it says it couldn't tell.
        var bodies = SizeSetBatch.ScanBodies(LocalData.Path(LocalData.Mods));
        SizeSetRefit.RunLog SizeSet(string? madeOn, out List<string> lines)
        {
            string copy = SizeSetBatchData.CopyOf(LocalData.StarlightTunicMod, withRecord: false);
            var plugin = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
            var log = new SizeSetRefit.RunLog();
            SizeSetRefit.Run(new SizeSetRefit.Request(copy, ["neolithe"], Yas: false, Remake: false, bodies, MadeOn: madeOn),
                             log, null, plugin, _ => { }, CancellationToken.None);
            lines = plugin.ReceivedCalls().SelectMany(c => c.GetArguments().OfType<object[]>().SelectMany(a => a).OfType<string>())
                          .Concat(log.Notes).ToList();
            return log;
        }
        var told = SizeSet("[Cry] AB Body [Body][DT] v2.0.9", out var toldLines);
        Assert.DoesNotContain(told.Sizes, s => s.Slot == "_top" && s.ReasonCode == SizeSetRefit.Codes.NotMadeOn);
        Assert.Contains(toldLines, l => l.Contains("put there by best guess", StringComparison.Ordinal));
        Assert.Contains(toldLines, l => l.Contains("FreyjaAF - Large (Likely", StringComparison.Ordinal)
                                        && l.Contains("not taken (TooFar)", StringComparison.Ordinal));
        var untold = SizeSet(null, out _);
        Assert.Contains(untold.Sizes, s => s.Slot == "_top" && s.ReasonCode == SizeSetRefit.Codes.Unreadable);
    }
}
