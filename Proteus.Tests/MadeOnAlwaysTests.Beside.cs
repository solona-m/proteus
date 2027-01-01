using System;
using System.Collections.Generic;
using Proteus.Services;
using Xunit;
using Confidence = Proteus.Services.BodySizeMatch.Confidence;
using MadeOnFit = Proteus.Services.SizeSetRefit.MadeOnFit;
using Reading = Proteus.Services.SizeSetRefit.SourceReading;

namespace Proteus.Tests;

/// <summary>What the shoe, glove or wrists piece beside a chest or legs piece takes that piece as made on, once the body
/// chosen under "Made on" is used for it (plan made-on-always).</summary>
public class MadeOnAlwaysBesideTests
{
    private const string File = "leg size/small/x.mdl";

    private static BodyOption Legs(string name)
        => new("Legs", "", name, name + ".mdl", "chara/equipment/e0000/model/c0201e0000_dwn.mdl", "_dwn");

    private static readonly SizeSetRefit.Request Request = new("nowhere", ["rue"], false, false,
        [new("Body B", "Body B", new BodySizeCatalog("b", [Legs("B M")])), new("Body A", "Body A", new BodySizeCatalog("a", [Legs("A M")]))],
        MadeOn: "Body A");

    /// <summary>The legs as the outfit's shoe and as its glove's sibling see them, both readings seeded: no file is opened.</summary>
    private static List<AutoRefitDecisions.Pick?> Seen(AutoRefitDecisions.Pick auto, Reading onPick, bool withMadeOn = true)
    {
        string key = SizeSetRefit.OutfitLegsKey(Request, File);
        var readings = new Dictionary<string, AutoRefitDecisions.Pick?>(StringComparer.Ordinal) { [key] = auto };
        var madeOn = withMadeOn ? new Dictionary<string, Reading>(StringComparer.Ordinal)
        {
            [SizeSetRefit.ReadingKey(File, "_dwn", "0201", "Body B", "Body A")] = onPick,
        } : null;
        var candidate = new SiblingPiece.Candidate("chara/equipment/e0375/model/c0201e0375_dwn.mdl", File, "");
        return [SizeSetRefit.ReadOutfitLegs(Request, File, readings, _ => { }, madeOn),
                SizeSetRefit.SiblingReading(Request, candidate, "_dwn", (_, _) => "Body B", readings, _ => { }, madeOn)];
    }

    private static AutoRefitDecisions.Pick Pick(string dir, Confidence c) => new(dir, Legs(dir), c, false);

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-15")]
    [Trait("Plan", "EDGE-made-on-always-18")]
    public void A_piece_beside_one_the_pick_moved_follows_it() // [EDGE-made-on-always-15] [EDGE-made-on-always-18]
    {
        var auto = Pick("Body B", Confidence.Likely);
        var onSkin = new Reading(Pick("Body A", Confidence.Likely), true, MadeOnFit.Taken);

        // Read there by its skin: that body, never surer than a guess.
        Assert.All(Seen(auto, onSkin), p => Assert.Equal(("Body A", Confidence.Guess), (p!.Dir, p.Confidence)));
        // Too bare to read there, or not taken: as ever. By name it says nothing of the limb.
        Assert.All(Seen(auto, new Reading(null, true, MadeOnFit.NoEvidence) { Bare = "NoBodyMesh" }), p => Assert.Same(auto, p));
        Assert.All(Seen(auto, new Reading(null, true, MadeOnFit.Unclear)), p => Assert.Same(auto, p));
        // Exact on the other body, by points of its own: kept there, as the piece itself is.
        var exact = Pick("Body B", Confidence.Exact);
        Assert.All(Seen(exact, onSkin with { OwnPoints = 100 }), p => Assert.Same(exact, p));
        // Already on the body chosen, and a caller with no "Made on" readings: as ever.
        var there = Pick("Body A", Confidence.Likely);
        Assert.All(Seen(there, onSkin), p => Assert.Same(there, p));
        Assert.All(Seen(auto, onSkin, withMadeOn: false), p => Assert.Same(auto, p));
    }

    [Fact]
    [Trait("Plan", "AC-made-on-always-8")]
    public void The_cli_help_says_the_body_is_always_used() // [AC-made-on-always-8]
    {
        string usage = System.Text.RegularExpressions.Regex.Replace(CrossSexRefitTests.Source("Proteus.Refit/Program.cs"), @"\s+", " ");
        Assert.Contains("always used, but for a size whose skin is clearly another body's", usage);
        Assert.Contains("else --made-on-size's, else on the nearest or its M as a best guess", usage);
        Assert.Contains("none of that body's sizes in its option names", usage);
    }
}
