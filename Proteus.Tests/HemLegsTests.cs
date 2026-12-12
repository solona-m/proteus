extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NSubstitute;
using Proteus.Services;
using Xunit;
using Confidence = Proteus.Services.BodySizeMatch.Confidence;

namespace Proteus.Tests;

/// <summary>
/// The legs a chest piece's hem was made on, as the size set takes them (<see cref="SizeSetRefit.HemLegs"/>, the CLI's
/// --legs-from pin <see cref="SizeSetRefit.LegsPin"/>), and every reader of a chest piece's legs asking for the tucked-hem
/// reading (<see cref="RefitCore.HemReading"/>).
/// </summary>
public sealed class HemLegsTests
{
    private const string LegsPath = "chara/equipment/e0000/model/c0201e0000_dwn.mdl";
    private static readonly BodyOption Small = new("Legs", "", "SFW Small", @"default legs - smallclothes\sfw small.mdl", LegsPath, "_dwn");
    private static readonly BodyOption Medium = new("Legs", "", "SFW Medium", @"default legs - smallclothes\sfw medium.mdl", LegsPath, "_dwn");
    private static readonly IReadOnlyList<BodyOption> Options = [Small, Medium];

    private static BodySizeMatch.Ranking Reading(Confidence confidence, BodyOption best)
        => new(confidence, [new BodySizeMatch.Score(best, 0f, 0.003f), new BodySizeMatch.Score(best == Small ? Medium : Small, 0f, 0.004f)],
               FromCloth: true);

    private static (BodyOption? Legs, List<string> Notes) Decide(BodySizeMatch.Ranking ranking, BodyOption? given,
                                                                 string? whyNot = null)
    {
        var notes = new List<string>();
        return (SizeSetRefit.HemLegs(ranking, given, whyNot, "top.mdl", notes.Add), notes);
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-6")]
    [Trait("Plan", "EDGE-hem-legs-tuck-10")]
    public void HemLegs_pin_agreeing_with_the_reading_says_so()
    {
        var (legs, notes) = Decide(Reading(Confidence.Likely, Small), Small);
        Assert.Equal(Small, legs);
        Assert.Contains("taken as given: SFW Small (the reading agrees)", Assert.Single(notes));
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-6")]
    [Trait("Plan", "EDGE-hem-legs-tuck-19")]
    public void HemLegs_pin_wins_over_a_different_reading_and_names_it()
    {
        var (legs, notes) = Decide(Reading(Confidence.Likely, Medium), Small);
        Assert.Equal(Small, legs);
        Assert.Contains("taken as given: SFW Small; the reading: SFW Medium (Likely)", Assert.Single(notes));
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-6")]
    [Trait("Plan", "EDGE-hem-legs-tuck-12")]
    public void HemLegs_pin_used_when_the_reading_does_not_proceed()
    {
        var (legs, notes) = Decide(Reading(Confidence.Ambiguous, Medium), Small);
        Assert.Equal(Small, legs);
        Assert.Contains("taken as given: SFW Small; the reading: Ambiguous", Assert.Single(notes));
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-6")]
    [Trait("Plan", "EDGE-hem-legs-tuck-11")]
    public void HemLegs_pin_the_body_lacks_leaves_the_reading()
    {
        var pin = new SizeSetRefit.LegsPin(@"default legs - smallclothes\sfw tiny.mdl");
        var (given, whyNot) = pin.Resolve("neo", "Neolithe", Options, "top.mdl", [1]);
        Assert.Null(given);
        Assert.Contains("sfw tiny.mdl", whyNot);
        Assert.Contains("Neolithe", whyNot);

        var (read, notes) = Decide(Reading(Confidence.Likely, Medium), given, whyNot);
        Assert.Equal(Medium, read);
        Assert.Contains("the reading stands", Assert.Single(notes));

        var (none, ambiguous) = Decide(Reading(Confidence.Ambiguous, Medium), given, whyNot);
        Assert.Null(none);
        Assert.Contains(ambiguous, n => n.Contains("hips left as they are"));
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-3")]
    public void HemLegs_without_a_reading_or_pin_leaves_the_hips()
    {
        var (legs, notes) = Decide(Reading(Confidence.Ambiguous, Small), null);
        Assert.Null(legs);
        Assert.Equal("top.mdl: the hem's legs not read (Ambiguous), hips left as they are", Assert.Single(notes));

        var (read, quiet) = Decide(Reading(Confidence.Likely, Small), null);
        Assert.Equal(Small, read);
        Assert.Empty(quiet);
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-6")]
    [Trait("Plan", "EDGE-hem-legs-tuck-25")]
    public void LegsPin_warns_when_it_pins_more_than_one_source_garment()
    {
        string rel = Small.Rel;
        var one = new SizeSetRefit.LegsPin(rel);
        Assert.Equal(Small, one.Resolve("neo", "Neolithe", Options, "top s.mdl", [1, 2]).Given);
        Assert.Equal(Small, one.Resolve("neo", "Neolithe", Options, "copy of top s.mdl", [1, 2]).Given);
        Assert.Empty(one.Warnings());

        var two = new SizeSetRefit.LegsPin(rel);
        Assert.Equal(Small, two.Resolve("neo", "Neolithe", Options, "top s.mdl", [1, 2]).Given);
        Assert.Equal(Small, two.Resolve("neo", "Neolithe", Options, "top m.mdl", [3, 4]).Given);
        var warning = Assert.Single(two.Warnings());
        Assert.Contains("2 source garments", warning);
        Assert.Contains("top s.mdl", warning);
        Assert.Contains("top m.mdl", warning);

        Assert.Empty(new SizeSetRefit.LegsPin(null).Warnings());
        Assert.Equal((null, null), new SizeSetRefit.LegsPin(null).Resolve("neo", "Neolithe", Options, "top.mdl", [1]));
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-6")]
    [Trait("Plan", "EDGE-hem-legs-tuck-26")]
    public void LegsPin_binds_to_the_first_body_it_resolves_in()
    {
        foreach (var (first, second) in new[] { ("A", "B"), ("B", "A") })
        {
            var pin = new SizeSetRefit.LegsPin(Small.Rel);
            Assert.Equal(Small, pin.Resolve(first, "Body " + first, Options, "top.mdl", [1]).Given);

            var (given, whyNot) = pin.Resolve(second, "Body " + second, Options, "other top.mdl", [2]);
            Assert.Null(given);
            Assert.Contains("bound to Body " + first, whyNot);

            Assert.Equal(Small, pin.Resolve(first, "Body " + first, Options, "top.mdl", [1]).Given);
            var warning = Assert.Single(pin.Warnings());
            Assert.Contains("also names a legs file of Body " + second, warning);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(@"default legs - smallclothes\sfw small.mdl")]
    [Trait("Plan", "AC-hem-legs-tuck-6")]
    public void LegsFrom_reaches_the_size_set_request(string? legsFrom)
    {
        var log = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
        var inputs = new SizeSetBatch.Inputs("mod", "mods", ["rue"], Men: false, Ends: false, _ => null, null, log,
                                             LegsFrom: legsFrom);
        Assert.Equal(legsFrom, SizeSetBatch.Request(inputs, ["rue"], []).LegsFrom);
        Assert.Null(new SizeSetBatch.Inputs("mod", "mods", ["rue"], false, false, _ => null, null, log).LegsFrom);
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-6")]
    public void Usage_documents_legs_from_as_a_pin_for_every_chest_piece()
    {
        string usage = System.Text.RegularExpressions.Regex.Replace(RefitCli::Proteus.Refit.Program.Usage, @"\s+", " ");
        int at = usage.IndexOf("[--legs-from <rel>] (the legs body file, in the body the chest was made on",
                               StringComparison.Ordinal);
        Assert.True(at >= 0, "no --legs-from line under --size-set");
        string line = usage[at..Math.Min(usage.Length, at + 400)];
        Assert.Contains("every chest piece", line);
        Assert.Contains("first body mod", line);
        Assert.Contains("the reading is logged when it differs", line);
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-6")]
    [Trait("Plan", "EDGE-hem-legs-tuck-25")]
    public void Size_set_reports_the_pin_warnings()
    {
        string run = SourceText.Method("Proteus/Services/SizeSet/SizeSetRefit.cs",
                                       "internal static int Run(Request request, RunLog runLog");
        Assert.Contains("new LegsPin(request.LegsFrom)", run);
        Assert.Contains("finally", run);
        Assert.Contains("runLog.Warnings.AddRange(legsPin.Warnings())", run);
    }

    public static TheoryData<string, string> SlotPairs()
    {
        var data = new TheoryData<string, string>();
        foreach (string a in AutoRefitDecisions.Slots)
            foreach (string b in AutoRefitDecisions.Slots)
                data.Add(a, b);
        return data;
    }

    [Theory]
    [MemberData(nameof(SlotPairs))]
    [Trait("Plan", "AC-hem-legs-tuck-4")]
    [Trait("Plan", "AC-hem-legs-tuck-5")]
    [Trait("Plan", "EDGE-hem-legs-tuck-13")]
    public void HemReading_is_a_chest_piece_reading_its_legs(string primary, string slot)
        => Assert.Equal(primary == "_top" && slot == "_dwn", RefitCore.HemReading(primary, slot));

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-1")]
    [Trait("Plan", "AC-hem-legs-tuck-4")]
    [Trait("Plan", "AC-hem-legs-tuck-5")]
    [Trait("Plan", "EDGE-hem-legs-tuck-22")]
    public void Every_hem_reader_asks_for_the_hem_reading()
    {
        Assert.Contains("hem: RefitCore.HemReading(piece.Slot, \"_dwn\")",
                        SourceText.Method("Proteus/Services/SizeSet/SizeSetRefit.cs", "BodyOption? SourceLegsOf(Candidate c)"));
        Assert.Contains("hem: RefitCore.HemReading(slot, s)",
                        SourceText.Method("Proteus/Services/AutoRefit/AutoRefitWatcher.cs",
                                          "private (AutoRefitDecisions.Pick? Source, Dictionary<string, string> Others) ReadSource("));
        Assert.Contains("hem: RefitCore.HemReading(layout.Primary, slot)", SourceText.Read("Proteus/Gui/BodyRetargetPanel.cs"));
        Assert.Contains("hem: RefitCore.HemReading(slot, \"_dwn\")",
                        SourceText.Method("Proteus.Refit/Program.cs", "public static Legs? Detect(string slot,"));
        Assert.Contains("Legs.Detect(slot, src, dst,", SourceText.Read("Proteus.Refit/Program.cs"));
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-6")]
    public void A_piece_placed_by_name_keeps_the_tables_legs_and_says_the_pin_was_not_applied()
    {
        // A chest piece placed by its option name (TrustOnOrGiven) has no hem to read: its legs are the table's, and
        // --legs-from given says it was not applied to it.
        string source = SourceText.Read("Proteus/Services/SizeSet/SizeSetRefit.Source.cs");
        int at = source.IndexOf("if (read.Trusted is { } trusted)", StringComparison.Ordinal);
        Assert.True(at >= 0, "the placed-by-name branch moved");
        string branch = source[at..Math.Min(source.Length, at + 700)];
        Assert.Contains("(c.Trusted, c.SourceLegs, c.LegsRead) = (trusted, trusted.Legs, true)", branch);
        Assert.Contains("request.LegsFrom != null", branch);
        Assert.Contains("--legs-from not applied: placed by name", branch);
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-8")]
    [Trait("Plan", "EDGE-hem-legs-tuck-14")]
    public void A_detection_from_the_build_before_is_not_reused()
    {
        Assert.Equal(6, DetectionCache.Reading);
        string key = DetectionCache.KeyOf([1, 2, 3], "_top", "0201", "Bibo", "v:abc");
        Assert.StartsWith("6|", key);

        string dir = Path.Combine(Path.GetTempPath(), "proteus-detect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var cache = new DetectionCache(Path.Combine(dir, "detections.json"),
                                           Substitute.For<Dalamud.Plugin.Services.IPluginLog>());
            cache.Put("5" + key[1..], new DetectionCache.Entry("Bibo", "top.mdl", Confidence.Likely, false, []));
            Assert.Null(cache.TryGet(key));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    [Trait("Plan", "AC-hem-legs-tuck-8")]
    public void Build_number_is_1540_or_later()
        => Assert.True(Plugin.BuildNumber >= 1540, $"BuildNumber {Plugin.BuildNumber}");
}
