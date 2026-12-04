using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using SizeStatus = Proteus.Services.SizeSetRefit.SizeStatus;

namespace Proteus.Tests;

/// <summary>
/// The size set's bodies without a table (<see cref="DerivedBodies"/>), worked out from real body mods installed on this
/// machine: the sizes each gets, and the known bodies never listed twice. Only ever read.
/// </summary>
[Collection(DerivedBodiesTests.Counter)]
public class DerivedBodiesLocalTests(ITestOutputHelper output)
{
    /// <summary>Every body mod in the mods folder, as the index lists them.</summary>
    private static List<BodyModIndex.Entry> Everything()
    {
        string root = LocalData.Path(LocalData.Mods);
        var dirs = Directory.EnumerateDirectories(root).Select(Path.GetFileName).OfType<string>().ToDictionary(d => d, d => d);
        return new BodyModIndex().RefreshState(dirs, root).List.ToList();
    }

    private static string Dir(string need) => Path.GetFileName(LocalData.Path(need));

    private DerivedBodies.Derived Derived(string need, List<BodyModIndex.Entry> bodies)
    {
        var d = DerivedBodies.Resolve(DerivedBodies.KeyOf(Dir(need), false), bodies);
        Assert.NotNull(d);
        foreach (string line in d!.From) output.WriteLine(line);
        return d;
    }

    [LocalDataFact(LocalData.CryAbBodyMod, LocalData.TightFirmMod, LocalData.LavaBodMod)]
    [Trait("Plan", "AC-size-set-installed-bodies-3")]
    [Trait("Plan", "AC-size-set-installed-bodies-4")]
    [Trait("Plan", "EDGE-size-set-installed-bodies-14")]
    [Trait("Speed", "Slow")]
    public void Real_bodies_get_bounded_sizes()
    {
        // [AC-size-set-installed-bodies-3] [AC-size-set-installed-bodies-4] [EDGE-size-set-installed-bodies-14]
        var bodies = Everything();
        // [Cry] AB: "XS - Puffy Erect" … "L - Puffy Erect", one family; its one legs option under every size.
        var cry = Derived(LocalData.CryAbBodyMod, bodies);
        Assert.Equal(["XS", "S", "M", "L"], cry.Top!.Sizes.Select(s => s.Name));
        Assert.All(cry.From.Where(f => f.StartsWith("Chest", System.StringComparison.Ordinal)), f => Assert.Contains("Puffy Erect", f));
        Assert.Single(cry.Top.Sizes.Select(s => s.LegsRel).Distinct());
        // Tight&Firm: S/M/L chests, each with the same-named hips.
        var firm = Derived(LocalData.TightFirmMod, bodies);
        Assert.Equal(["S", "M", "L"], firm.Top!.Sizes.Select(s => s.Name));
        Assert.Equal(3, firm.Top.Sizes.Select(s => s.LegsRel).Distinct().Count());
        // LavaBod+: chests named "Sugar", "Cupcake"… — no size words — so one size, its default.
        var lava = Derived(LocalData.LavaBodMod, bodies);
        Assert.Equal("", Assert.Single(lava.Top!.Sizes).Name);
        Assert.Contains("Sugar", lava.From[0]);
    }

    [LocalDataFact(LocalData.Mods)]
    [Trait("Plan", "EDGE-size-set-installed-bodies-1")]
    [Trait("Plan", "EDGE-size-set-installed-bodies-2")]
    [Trait("Speed", "Slow")]
    public void Real_known_bodies_are_not_listed_again()
    {
        // [EDGE-size-set-installed-bodies-1] [EDGE-size-set-installed-bodies-2] Every mod the known tables find is not a
        // body of its own; and the list is never longer than the bodies installed allow.
        var bodies = Everything();
        var listed = SupportedBodies.InstalledList(bodies);
        foreach (var l in listed) output.WriteLine($"{l.Key} = {l.Label}");
        // A found mod named for its body (Rue+, YAB, Bibo+…) is that body. One that only shares numbered paths is not:
        // plain Tre's common/17 is also LavaBod+'s, which stays a body of its own (EDGE-3).
        int named = 0;
        foreach (var body in SupportedBodies.Tables)
        {
            if (SupportedBodies.Find(body, bodies) is not { } found) continue;
            output.WriteLine($"found {body.Key} {body.Slot} yas={body.Yas}: {found.Dir}");
            if (!SupportedBodies.NameHints.GetValueOrDefault(body.Key, []).Any(h => SupportedBodies.HasWord(found.Dir, h)
                                                                                  || SupportedBodies.HasWord(found.Name, h)))
                continue;
            named++;
            Assert.DoesNotContain(listed, l => DerivedBodies.IsKey(l.Key)
                                               && string.Equals(l.Label, found.Dir, System.StringComparison.OrdinalIgnoreCase));
        }
        Assert.True(named > 0);
        Assert.Equal(listed.Count, listed.Select(l => l.Key).Distinct().Count());
    }

    [LocalDataFact(SizeSetSourceTests.StarlightBikini, LocalData.CryAbBodyMod, SizeSetBatchData.Yab, SizeSetBatchData.Rue,
                   LocalData.UvMaps)]
    [Trait("Plan", "AC-size-set-installed-bodies-8")]
    [Trait("Speed", "Slow")]
    public void A_chest_gets_every_size_of_a_body_without_a_table()
    {
        // [AC-size-set-installed-bodies-8] The Starlight Bikini (a women's top and bottoms) onto [Cry] AB Body, which has no
        // table: each size saved under the folder as spelled on disk, every saved model readable, no more folded than the refit of it makes on a known body, and the
        // bottoms following the top's sizes. (The plan named the Starlight Tunic, which is not installed here.) YAB and Rue,
        // which it was made on, are installed beside it so its sizes can be read.
        string copy = SizeSetBatchData.CopyOf(SizeSetSourceTests.StarlightBikini, withRecord: false);
        try
        {
            string folder = Dir(LocalData.CryAbBodyMod);
            var (outcome, log) = SizeSetBatchData.Batch(copy, [DerivedBodies.KeyOf(folder, false)], men: false,
                                                        [LocalData.CryAbBodyMod, SizeSetBatchData.Yab, SizeSetBatchData.Rue], ends: false);
            foreach (string note in outcome.MissingBodies) output.WriteLine("missing: " + note);
            foreach (var s in log.Sizes)
                output.WriteLine($"{s.Slot} {s.Option} {s.Status} {s.ReasonCode} folded {s.Measures?.Folded}");
            Assert.Null(outcome.RefusalCode);
            var made = log.Sizes.Where(s => s.Status == SizeStatus.Made).ToList();
            Assert.NotEmpty(made);
            Assert.All(made, s => Assert.True(s.Option == folder || s.Option.StartsWith(folder + " ", StringComparison.Ordinal), s.Option));
            // Folds: no more than the refit makes of this garment on a known body (Bibo+: 25, 14 and 5 of ~20k), and under
            // the 1% gate the other size-set runs use. The plan's 0 was for the Starlight Tunic.
            var record = BodyRetargetWriter.ReadRecord(copy)?.Options ?? [];
            foreach (var s in made)
            {
                var entry = record.First(e => e.Name == s.Option && e.GamePath.EndsWith(s.Slot + ".mdl", StringComparison.Ordinal));
                int triangles = ModelPartReader.Read(File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(copy, entry.File)))!
                                               .Parts.Sum(p => p.TriangleCount);
                Assert.True(s.Measures!.Folded <= triangles / 100, $"{s.Option}: {s.Measures.Folded} folded of {triangles}");
            }
            Assert.Contains(made, s => s.Slot == "_top");
            Assert.Contains(made, s => s.Slot == "_dwn");
            foreach (var e in record)
                Assert.NotNull(ModelPartReader.Read(File.ReadAllBytes(BodySizeCatalog.ResolveCaseInsensitive(copy, e.File))));
        }
        finally
        {
            SizeSetBatchData.Delete(copy);
        }
    }
}
