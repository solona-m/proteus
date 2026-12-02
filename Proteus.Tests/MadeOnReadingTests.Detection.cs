using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// #143 on synthetic body mods written to disk: a body is a set of numbered skin islands, so the share of a garment's
/// skin lying on a size is the share of its islands that size draws.
/// </summary>
public partial class MadeOnReadingTests : IDisposable
{
    private const string Skin = "/mt_c0201b0001_bibo.mtrl";
    private const string TopPath = "chara/equipment/e0000/model/c0201e0000_top.mdl";
    private readonly string root = Directory.CreateTempSubdirectory("proteus-made-on").FullName;
    private readonly ITestOutputHelper? output;

    public MadeOnReadingTests(ITestOutputHelper output) => this.output = output;

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch { /* a test folder */ }
        GC.SuppressFinalize(this);
    }

    /// <summary>A skin mesh drawing islands <paramref name="ids"/>: one small triangle each, 1 cm apart.</summary>
    private static byte[] Body(IEnumerable<int> ids)
    {
        var corners = new List<(float, float, float)>();
        foreach (int id in ids)
        {
            float x = (id % 40) * 0.01f - 0.2f, y = 0.9f + (id / 40) * 0.01f;
            corners.Add((x, y, 0f));
            corners.Add((x + 0.003f, y, 0f));
            corners.Add((x, y + 0.003f, 0.001f));
        }
        return SyntheticModel.Build([], new SyntheticModel.Mesh(Skin, new SyntheticModel.Sub(0, Corners: corners.ToArray())));
    }

    private static string ProteusDir([System.Runtime.CompilerServices.CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus");

    private static IEnumerable<int> Range(int from, int count) => Enumerable.Range(from, count);

    /// <summary>A v4 body mod with one Single group, an option per size (null bytes: a zero-byte file).</summary>
    private (string Dir, BodySizeCatalog Catalog) Mod(string name, params byte[]?[] sizes)
    {
        string dir = Path.Combine(root, name);
        Directory.CreateDirectory(Path.Combine(dir, "sizes"));
        var options = new StringBuilder();
        for (int i = 0; i < sizes.Length; i++)
        {
            File.WriteAllBytes(Path.Combine(dir, "sizes", $"s{i}.mdl"), sizes[i] ?? []);
            if (i > 0) options.Append(',');
            options.Append($$"""{ "Name": "Size {{i}}", "Files": { "{{TopPath}}": "sizes/s{{i}}.mdl" }, "FileSwaps": {}, "Manipulations": [] }""");
        }
        File.WriteAllText(Path.Combine(dir, "meta.json"), $$"""
            { "FileVersion": 4, "Name": "{{name}}", "Author": "a", "Version": "1",
              "DefaultData": { "Files": {}, "Manipulations": [] },
              "Groups": [ { "Name": "Size", "Type": "Single", "Priority": 0, "DefaultSettings": 0, "Options": [ {{options}} ] } ] }
            """);
        return (name, BodySizeCatalog.Read(dir));
    }

    /// <summary>A pack of <paramref name="count"/> sizes: common islands 0–7 and eight of its own per size.</summary>
    private static byte[] PackSize(int size) => Body(Range(0, 8).Concat(Range(8 + size * 8, 8)));

    private (AutoRefitDecisions.Pick? Pick, List<string> Notes) Detect(byte[] garmentBytes,
        IReadOnlyList<(string Dir, BodySizeCatalog Catalog)> mods, string preferred = "", Func<string, bool>? enabled = null,
        bool noWholeRead = false)
    {
        var garment = ModelPartReader.Read(garmentBytes)!;
        var notes = new List<string>();
        var pick = BodyRetarget.WithTuning(new BodyRetarget.Tuning(NoWholeRead: noWholeRead),
            () => RefitCore.DetectSource(garment, new HashSet<string>(), "_top", "0201", mods, preferred, enabled ?? (_ => false), notes.Add));
        foreach (var n in notes) output?.WriteLine(n);
        output?.WriteLine($"=> {pick?.Dir} / {pick?.Option.Label} ({pick?.Confidence})");
        return (pick, notes);
    }

    [Fact]
    [Trait("Plan", "AC-made-on-reading-1")]
    [Trait("Plan", "AC-made-on-reading-2")]
    [Trait("Plan", "EDGE-made-on-reading-5")]
    public void A_pack_read_whole_wins_over_its_one_size_copy()
    {
        var pack = Mod("Pack", Range(0, 5).Select(PackSize).ToArray());
        var copy = Mod("Copy", Body(Range(0, 8).Concat(Range(16, 7))));   // pack size 1 minus one island
        var garment = PackSize(1);                                         // never sampled (0, 2, 4)

        var (pick, _) = Detect(garment, [pack, copy]);
        Assert.Equal("Pack", pick?.Dir);
        Assert.Equal("Size 1", pick!.Option.Label);
        Assert.Equal("Copy", Detect(garment, [pack, copy], noWholeRead: true).Pick?.Dir);

        // EDGE-5: the copy really is the closer body — the pack, read whole, still shares less.
        var shifted = Mod("Shifted", Range(0, 5).Select(s => Body(Range(0, 8).Concat(Range(200 + s * 8, 8)))).ToArray());
        var own = Mod("Own", Body(Range(0, 8).Concat(Range(16, 8))));
        Assert.Equal("Own", Detect(garment, [shifted, own]).Pick?.Dir);
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-7")]
    [Trait("Plan", "EDGE-made-on-reading-22")]
    public void A_whole_read_share_survives_step_two_and_a_full_match_stops_the_read()
    {
        // Size 1 of 20 is in neither the 3 nor the 12 samples.
        var pack = Mod("Pack", Range(0, 20).Select(PackSize).ToArray());
        var copy = Mod("Copy", Body(Range(0, 8).Concat(Range(16, 7))));
        var (pick, notes) = Detect(PackSize(1), [pack, copy]);
        Assert.Equal("Pack", pick?.Dir);
        Assert.Contains(notes, n => n.StartsWith("read whole", StringComparison.Ordinal) && n.Contains("Pack 100.0% (2 of 20 sizes read in "));
        Assert.Contains(notes, n => n.StartsWith("family", StringComparison.Ordinal) && n.Contains("Pack 100.0%"));
    }

    /// <summary>Two packs of different skin and a copy: the whole reads run in Prefer's order, and once one shares 100%
    /// the rest are not read.</summary>
    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-27")]
    [Trait("Plan", "EDGE-made-on-reading-22")]
    public void A_full_match_ends_the_whole_reads()
    {
        // Two packs of different skin, each holding the garment's size at an unsampled index; the less-preferred first.
        var aSizes = Range(0, 20).Select(s => Body(Range(0, 8).Concat(Range(700 + s * 8, 8)))).ToArray();
        aSizes[1] = PackSize(1);
        var a = Mod("Pack A", aSizes);
        var b = Mod("Pack B", Range(0, 20).Select(PackSize).ToArray());
        var copy = Mod("Copy", Body(Range(0, 8).Concat(Range(16, 7))));
        static List<string> Reads(List<string> notes) => notes.Where(n => n.StartsWith("read whole", StringComparison.Ordinal) && !n.Contains("too unsure to refit from unattended")).ToList();

        var (pick, notes) = Detect(PackSize(1), [a, b, copy], preferred: "Pack B");
        var reads = Reads(notes);
        Assert.Equal(2, reads.Count);
        Assert.Contains("Pack B 100.0%", reads[0]);
        Assert.Contains("Pack A not read: Pack B already shares 100%", reads[1]);
        Assert.Equal("Pack B", pick?.Dir);
        Assert.Equal("Size 1", pick!.Option.Label);

        (pick, notes) = Detect(PackSize(1), [a, b, copy], preferred: "Pack A");
        reads = Reads(notes);
        Assert.Contains("Pack A 100.0%", reads[0]);
        Assert.Contains("Pack B not read: Pack A already shares 100%", reads[1]);
        Assert.Equal("Pack A", pick?.Dir);

        // A fork group whose later member is switched on, before another switched-on pack holding a 100% size: the
        // group is read first (its first member stands first) and wins, as a full read would have had it.
        var forkSizes = Range(0, 20).Select(PackSize).ToArray();
        var p1a = Mod("P1a", forkSizes);
        var p1b = Mod("P1b", forkSizes);
        (pick, notes) = Detect(PackSize(1), [p1a, a, p1b, copy], enabled: d => d is "P1b" or "Pack A");
        reads = Reads(notes);
        Assert.Contains("P1b 100.0%", reads[0]);
        Assert.Contains("P1a 100.0% (copied)", reads[0]);
        Assert.Contains("Pack A not read", reads[1]);
        Assert.Equal("P1b", pick?.Dir);
        Assert.All(reads.Where(r => r.StartsWith("read whole, as", StringComparison.Ordinal)),
                   r => Assert.Matches(@"\d+ of \d+ sizes read in \d+ ms", r));

        // The variant: the fork group holds no 100% size — both groups are read, and Pack A is chosen.
        var noMatch = Range(0, 20).Select(s => Body(Range(0, 8).Concat(Range(900 + s * 8, 8)))).ToArray();
        var q1a = Mod("Q1a", noMatch);
        var q1b = Mod("Q1b", noMatch);
        (pick, notes) = Detect(PackSize(1), [q1a, a, q1b, copy], enabled: d => d is "Q1b" or "Pack A");
        reads = Reads(notes);
        Assert.Equal(2, reads.Count(r => r.StartsWith("read whole, as", StringComparison.Ordinal)));
        Assert.Equal("Pack A", pick?.Dir);
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-22")]
    [Trait("Plan", "EDGE-made-on-reading-6")]
    public void Whole_reads_run_in_prefer_order_and_stop_at_a_full_match()
    {
        var a = Mod("Pack A", Range(0, 5).Select(s => Body(Range(0, 8).Concat(Range(500 + s * 8, 8)))).ToArray());   // shares 50%
        var b = Mod("Pack B", Range(0, 5).Select(PackSize).ToArray());
        var copy = Mod("Copy", Body(Range(0, 8).Concat(Range(16, 7))));
        // The read lines, not the Proceed guard's (these small synthetic bodies rank TooLittle, so it looks).
        static List<string> Reads(List<string> notes)
            => notes.Where(n => n.StartsWith("read whole", StringComparison.Ordinal) && !n.Contains("too unsure to refit from unattended")).ToList();

        var (pick, notes) = Detect(PackSize(1), [a, b, copy]);
        var reads = Reads(notes);
        Assert.Equal(2, reads.Count);   // A first (input order; A's samples share 50%, more than none), then B
        Assert.Contains("Pack A", reads[0]);
        Assert.Contains("Pack B 100.0%", reads[1]);
        Assert.Equal("Pack B", pick?.Dir);
        Assert.Contains("as Copy (", reads[0]);   // names the copy that led

        (pick, notes) = Detect(PackSize(1), [a, b, copy], preferred: "Pack B");
        reads = Reads(notes);   // B first, and A never read
        Assert.Contains("Pack B 100.0%", reads[0]);
        Assert.Contains("Pack A not read", Assert.Single(reads.Skip(1)));
        Assert.Equal("Pack B", pick?.Dir);
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-8")]
    public void An_unreadable_size_during_the_whole_read_counts_nothing()
    {
        // Seven sizes, sampled 0, 3, 6: the whole read meets the zero-byte size 1 before the garment's size 2.
        var sizes = Range(0, 7).Select(s => (byte[]?)PackSize(s)).ToArray();
        sizes[1] = null;
        var pack = Mod("Pack", sizes);
        var copy = Mod("Copy", Body(Range(0, 8).Concat(Range(24, 7))));   // pack size 2 minus one island
        var (pick, notes) = Detect(PackSize(2), [pack, copy]);
        Assert.Equal("Pack", pick?.Dir);
        Assert.Equal("Size 2", pick!.Option.Label);
        Assert.Contains(notes, n => n.Contains("Pack 100.0% (3 of 7 sizes read in "));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-20")]
    public void A_whole_read_never_lifts_a_garment_out_of_nearness()
    {
        var garmentIds = Range(0, 25).ToList();
        var copy = Mod("Copy", Body(Range(0, 5).Concat(Range(500, 20))));           // 20%
        var sizes = Range(0, 40).Select(s => Body(new[] { 0 }.Concat(Range(1000 + s * 30, 24)))).ToArray();   // samples: 4%
        sizes[7] = Body(Range(0, 10).Concat(Range(2000, 15)));                     // one unsampled size: 40%
        var pack = Mod("Ancestor", sizes);
        var garment = Body(garmentIds);

        var (pick, notes) = Detect(garment, [copy, pack]);
        var (old, _) = Detect(garment, [copy, pack], noWholeRead: true);
        Assert.DoesNotContain(notes, n => n.StartsWith("read whole", StringComparison.Ordinal));
        Assert.Equal(old?.Dir, pick?.Dir);
        Assert.Equal(old?.Option.Label, pick?.Option.Label);
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-21")]
    public void Forks_are_read_once()
    {
        var sizes = Range(0, 5).Select(PackSize).ToArray();
        var a = Mod("Pack A", sizes);
        var b = Mod("Pack B", sizes);
        var copy = Mod("Copy", Body(Range(0, 8).Concat(Range(16, 7))));

        var (_, notes) = Detect(PackSize(1), [a, b, copy]);
        var line = Assert.Single(notes, n => n.StartsWith("read whole", StringComparison.Ordinal) && !n.Contains("too unsure to refit from unattended"));
        Assert.Contains("Pack A 100.0%", line);
        Assert.Contains("Pack B 100.0% (copied)", line);

        (_, notes) = Detect(PackSize(1), [a, b, copy], preferred: "Pack B");
        Assert.Contains("Pack A 100.0% (copied)", Assert.Single(notes, n => n.StartsWith("read whole", StringComparison.Ordinal) && !n.Contains("too unsure to refit from unattended")));
        (_, notes) = Detect(PackSize(1), [a, b, copy], enabled: d => d == "Pack B");
        Assert.Contains("Pack A 100.0% (copied)", Assert.Single(notes, n => n.StartsWith("read whole", StringComparison.Ordinal) && !n.Contains("too unsure to refit from unattended")));
    }

    /// <summary>A body switching its shapes by option is dropped from the mods before step 1, so the whole read (which
    /// works off step 1's samples) never sees it. Pinned in the source: building one needs NIRÆ's Atr manipulations.</summary>
    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-9")]
    public void A_shape_switching_body_is_never_read_whole()
    {
        string src = File.ReadAllText(Path.Combine(ProteusDir(), "Services", "AutoRefit", "RefitCore.cs"));
        int detect = src.IndexOf("private static AutoRefitDecisions.Pick? Detect(", StringComparison.Ordinal);
        int dropped = src.IndexOf("mods = mods.Where(m => !switching.Contains(m.Dir)).ToList();", detect, StringComparison.Ordinal);
        int whole = src.IndexOf("AutoRefitDecisions.ReadWhole(sampled, geometry)", detect, StringComparison.Ordinal);
        Assert.True(detect >= 0 && dropped > detect && whole > dropped, "the switching bodies must be dropped before the whole read");
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-23")]
    public void A_small_body_mod_and_a_pack_bundling_its_size()
    {
        var sizeA = Body(Range(0, 8).Concat(Range(300, 8)));
        var small = Mod("Small", sizeA, Body(Range(0, 8).Concat(Range(400, 8))));
        var bundleSizes = Range(0, 6).Select(PackSize).ToArray();
        bundleSizes[1] = sizeA;   // byte-identical, unsampled (0, 3, 5)
        var bundle = Mod("Bundle", bundleSizes);
        var mods = new[] { small, bundle };

        byte[] Chosen(AutoRefitDecisions.Pick? p) => File.ReadAllBytes(mods.Single(m => m.Dir == p!.Dir).Catalog.PathOf(p!.Option));

        var none = Detect(sizeA, mods).Pick;
        Assert.Equal("Bundle", none?.Dir);
        var on = Detect(sizeA, mods, enabled: d => d == "Small").Pick;
        Assert.Equal("Small", on?.Dir);
        var preferred = Detect(sizeA, mods, preferred: "Small").Pick;
        Assert.Equal("Small", preferred?.Dir);
        Assert.All(new[] { none, on, preferred }, p => Assert.Equal(sizeA, Chosen(p)));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-6")]
    public void The_made_on_note_names_the_tie_rule()
    {
        var sizeA = Body(Range(0, 8).Concat(Range(300, 8)));
        var small = Mod("Small", sizeA, Body(Range(0, 8).Concat(Range(400, 8))));
        var bundleSizes = Range(0, 6).Select(PackSize).ToArray();
        bundleSizes[1] = sizeA;
        var mods = new[] { small, Mod("Bundle", bundleSizes) };
        static string MadeOn(List<string> notes) => notes.Last(n => n.StartsWith("family ", StringComparison.Ordinal));

        Assert.EndsWith("made on Bundle (tie: larger pack)", MadeOn(Detect(sizeA, mods).Notes));
        Assert.EndsWith("made on Small (tie: switched on)", MadeOn(Detect(sizeA, mods, enabled: d => d == "Small").Notes));
    }

    // The Proceed guard (AC-7): enough islands for Rank to judge (at least MinEvidence touching points), and islands that
    // can be lifted off the surface so a pack's sizes can be made too close for the garment to tell apart.

    /// <summary>A skin mesh drawing <paramref name="flat"/> islands as <see cref="Body"/> does, and <paramref name="lifted"/>
    /// islands raised <paramref name="liftMm"/> along z.</summary>
    private static byte[] Body(IEnumerable<int> flat, IEnumerable<int> lifted, float liftMm)
        => Lifted((flat, 0f), (lifted, liftMm));

    /// <summary>A skin mesh drawing each group's islands raised its lift (mm) along z.</summary>
    private static byte[] Lifted(params (IEnumerable<int> Ids, float LiftMm)[] groups)
    {
        var corners = new List<(float, float, float)>();
        foreach (var (ids, liftMm) in groups)
            foreach (int id in ids)
            {
                float x = (id % 40) * 0.01f - 0.2f, y = 0.9f + (id / 40) * 0.01f, dz = liftMm / 1000f;
                corners.Add((x, y, dz));
                corners.Add((x + 0.003f, y, dz));
                corners.Add((x, y + 0.003f, dz + 0.001f));
            }
        return SyntheticModel.Build([], new SyntheticModel.Mesh(Skin, new SyntheticModel.Sub(0, Corners: corners.ToArray())));
    }

    private const float GarmentLiftMm = 0.5f, NearLiftMm = 0f, FarLiftMm = 1.02f;

    /// <summary>The garment: common islands 0–39 flat, its own 100–139 lifted half a millimetre.</summary>
    private static byte[] TieGarment() => Body(Range(0, 40), Range(100, 40), GarmentLiftMm);

    /// <summary>
    /// A pack the garment can't size: sizes 0, 2, 4 draw islands 0–24 only (31% of the garment), sizes 1 and 3 its
    /// islands 0–39 and 100–139 — lifted 0 mm and 1.02 mm, so the garment's lifted islands lie about as far from both.
    /// <paramref name="exactExtra"/> islands are drawn by sizes 1 and 3 exactly where the garment has them.
    /// </summary>
    private (string Dir, BodySizeCatalog Catalog) UnsizablePack(IEnumerable<int>? exactExtra = null)
    {
        var extra = (exactExtra ?? []).ToList();
        byte[] Sampled() => Body(Range(0, 25));
        byte[] Size(float mm) => Lifted((Range(0, 40), 0f), (extra, GarmentLiftMm), (Range(100, 40).Except(extra), mm));
        return Mod("Pack", Sampled(), Size(NearLiftMm), Sampled(), Size(FarLiftMm), Sampled());
    }

    /// <summary>A one-size copy sharing the garment's common islands only (50%).</summary>
    private (string Dir, BodySizeCatalog Catalog) TieCopy() => Mod("Copy", Body(Range(0, 40).Concat(Range(300, 40))));

    private static BodySizeMatch.Ranking RankAll(byte[] garment, (string Dir, BodySizeCatalog Catalog) mod)
    {
        var parts = ModelPartReader.Read(garment)!;
        return BodySizeMatch.Rank(parts, mod.Catalog.For("_top", "0201"), mod.Catalog.PathOf);
    }

    private static float SharedWith(byte[] garment, (string Dir, BodySizeCatalog Catalog) mod)
    {
        var probes = BodySizeMatch.ProbeKeys(ModelPartReader.Read(garment)!);
        return mod.Catalog.For("_top", "0201").Max(o => BodySizeMatch.Shared(probes, mod.Catalog.PathOf(o), out _));
    }

    [Fact]
    [Trait("Plan", "AC-made-on-reading-7")]
    [Trait("Plan", "EDGE-made-on-reading-29")]
    public void A_tie_to_a_pack_it_cannot_size_keeps_the_earlier_reading()
    {
        var garment = TieGarment();
        var pack = UnsizablePack();
        var copy = TieCopy();
        // Preconditions: the pack, read whole, ranks Ambiguous; the copy's own ranking can proceed; the two tie.
        Assert.Equal(BodySizeMatch.Confidence.Ambiguous, RankAll(garment, pack).Confidence);
        Assert.True(AutoRefitDecisions.Proceed(RankAll(garment, copy).Confidence));
        Assert.InRange(SharedWith(garment, pack) - SharedWith(garment, copy), -AutoRefitDecisions.TieMargin, AutoRefitDecisions.TieMargin);

        int seen = 0;
        RefitCore.ChoiceSeen.Value = (_, _, _, _) => seen++;
        try
        {
            var (pick, notes) = Detect(garment, [pack, copy]);
            Assert.Equal("Copy", pick?.Dir);
            Assert.True(AutoRefitDecisions.Proceed(pick!.Confidence));
            Assert.Contains(notes, n => n.StartsWith("read whole, as Copy", StringComparison.Ordinal) && n.Contains("Pack "));
            Assert.Single(notes, n => n.StartsWith("family ", StringComparison.Ordinal));
            Assert.Contains(notes, n => n.EndsWith("made on Pack (tie: larger pack)", StringComparison.Ordinal));
            Assert.Contains(notes, n => n.StartsWith("read whole: Pack / ", StringComparison.Ordinal)
                                        && n.Contains("ranks Ambiguous, too unsure to refit from unattended; the reading before the whole read stands: Copy / ")
                                        && n.Contains("tied within the margin") && n.Contains("(guard "));
            Assert.Equal(1, seen);
        }
        finally { RefitCore.ChoiceSeen.Value = null; }

        var (a, aNotes) = Detect(garment, [pack, copy], noWholeRead: true);
        Assert.Equal("Copy", a?.Dir);
        Assert.DoesNotContain(aNotes, n => n.Contains("too unsure to refit from unattended"));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-32")]
    public void Outside_the_tie_band_the_refusal_stands()
    {
        var garment = TieGarment();
        // Sizes 1 and 3 also draw six of the garment's own islands exactly: the pack shares clearly more than the copy.
        var pack = UnsizablePack(exactExtra: Range(100, 6));
        var copy = TieCopy();
        Assert.True(SharedWith(garment, pack) > SharedWith(garment, copy) + AutoRefitDecisions.TieMargin);
        Assert.Equal(BodySizeMatch.Confidence.Ambiguous, RankAll(garment, pack).Confidence);

        var (pick, notes) = Detect(garment, [pack, copy]);
        Assert.Equal("Pack", pick?.Dir);
        Assert.False(AutoRefitDecisions.Proceed(pick!.Confidence));
        Assert.Contains(notes, n => n.Contains("the reading before the whole read, Copy, shares") && n.Contains("outside the tie margin: not kept (guard "));
        Assert.DoesNotContain(notes, n => n.Contains("tied within the margin"));
        // The earlier reading was there to keep, and deliberately wasn't.
        Assert.Equal("Copy", Detect(garment, [pack, copy], noWholeRead: true).Pick?.Dir);
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-reading-31")]
    public void A_pick_that_can_proceed_is_never_read_again()
    {
        // The pack's own size drawn exactly: read whole, it ranks a size that can proceed.
        var garment = TieGarment();
        var pack = Mod("Pack", Body(Range(0, 25)), Body(Range(0, 40), Range(100, 40), GarmentLiftMm), Body(Range(0, 25)),
                       Body(Range(0, 40), Range(100, 40), FarLiftMm), Body(Range(0, 25)));
        int seen = 0;
        RefitCore.ChoiceSeen.Value = (_, _, _, _) => seen++;
        try
        {
            var (pick, notes) = Detect(garment, [pack, TieCopy()]);
            Assert.Equal("Pack", pick?.Dir);
            Assert.True(AutoRefitDecisions.Proceed(pick!.Confidence));
            Assert.DoesNotContain(notes, n => n.Contains("too unsure to refit from unattended"));
            Assert.Equal(1, seen);
        }
        finally { RefitCore.ChoiceSeen.Value = null; }
    }
}
