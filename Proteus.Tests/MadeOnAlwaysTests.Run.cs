using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using NSubstitute;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Codes = Proteus.Services.SizeSetRefit.Codes;

namespace Proteus.Tests;

/// <summary>Runs over a hand-made mod whose men's legs are, or are not, its women's under the men's name (plan
/// made-on-always): what each refusal says, that it reaches the log, and that it writes nothing.</summary>
public sealed class MadeOnAlwaysRunTests : IDisposable
{
    private const string MenLegs = "chara/equipment/e0375/model/c0101e0375_dwn.mdl";
    private const string HerLegs = "chara/equipment/e0375/model/c0201e0375_dwn.mdl";

    private readonly string dir = Directory.CreateTempSubdirectory("made-on-always-run-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    /// <summary>A strip of 200 points, <paramref name="at"/> metres up.</summary>
    private static byte[] Strip(float at, string material)
    {
        var p = Enumerable.Range(0, 200).Select(i => new Vector3(i / 2 * 0.01f, at + i % 2 * 0.01f, 0f)).ToArray();
        return SyntheticModel.BuildSurface([], new SyntheticModel.SurfaceMesh(
            material, p, p.Select(_ => Vector3.UnitZ).ToArray(), p.Select(v => new Vector2(v.X, v.Y)).ToArray(),
            new (string, float)[]?[p.Length],
            [(0u, Enumerable.Range(0, p.Length - 2).SelectMany(i => new[] { i, i + 1, i + 2 }).ToArray())]));
    }

    private BodyModIndex.Entry BodyA()
    {
        string root = Path.Combine(dir, "Body A");
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "legs.mdl"), Strip(0, "/mt_c0201b0001_bibo.mtrl"));
        return new("Body A", "Body A", new BodySizeCatalog(root,
            [new("Legs", "", "Only", "legs.mdl", "chara/equipment/e0000/model/c0201e0000_dwn.mdl", "_dwn")]));
    }

    /// <summary>The run, with the log it wrote, over a mod giving the men's and women's legs these files.</summary>
    private (SizeSetRefit.RunLog Log, List<string> Lines) Run(byte[] mens, byte[]? hers, UVRemapService? maps = null,
                                                              Func<string, byte[]?>? game = null)
    {
        string root = Path.Combine(dir, "mod");
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "m.mdl"), mens);
        if (hers != null) File.WriteAllBytes(Path.Combine(root, "w.mdl"), hers);
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile),
            "{ \"FileVersion\": 4, \"Name\": \"Jeans\", \"DefaultData\": { \"Files\": {}, \"FileSwaps\": {}, \"Manipulations\": [] },"
          + " \"Groups\": [ { \"Name\": \"Size\", \"Type\": \"Single\", \"Priority\": 0, \"DefaultSettings\": 0, \"Options\": ["
          + $" {{ \"Name\": \"One\", \"Files\": {{ \"{MenLegs}\": \"m.mdl\"" + (hers != null ? $", \"{HerLegs}\": \"w.mdl\"" : "")
          + " } } ] } ] }");
        var before = Files(root);
        var plugin = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
        var log = new SizeSetRefit.RunLog();
        SizeSetRefit.Run(new SizeSetRefit.Request(root, [DerivedBodies.KeyOf("Body M", true)], false, false, [BodyA()], game,
                                                  Across: new SizeSetRefit.AcrossInputs(_ => null), MadeOn: "Body A"),
                         log, maps, plugin, _ => { }, default);
        Assert.Equal(0, log.Made);
        Assert.Equal(before, Files(root));
        return (log, plugin.ReceivedCalls().SelectMany(c => c.GetArguments().OfType<object[]>().SelectMany(a => a).OfType<string>()).ToList());
    }

    private static List<(string, string)> Files(string root)
        => Directory.GetFiles(root, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal)
                    .Select(f => (f, Convert.ToHexString(File.ReadAllBytes(f)))).ToList();

    private static void Said(SizeSetRefit.RunLog log, List<string> lines, string code, Func<string, string> note)
    {
        var size = Assert.Single(log.Sizes, s => s.GamePath == MenLegs);
        string said = note(size.Piece);
        Assert.Equal((code, said), (size.ReasonCode, size.Reason));
        Assert.Contains(said, log.Notes);
        Assert.Contains(said, lines);
    }

    private static readonly byte[] Jeans = Strip(0, "/mt_c0201e0375_dwn_a.mtrl");

    [Fact]
    [Trait("Plan", "AC-made-on-always-6")]
    [Trait("Plan", "AC-made-on-always-7")]
    [Trait("Plan", "EDGE-made-on-always-1")]
    [Trait("Plan", "EDGE-made-on-always-2")]
    public void Every_refusal_is_said_logged_and_writes_nothing() // [AC-made-on-always-6] [AC-made-on-always-7] [EDGE-made-on-always-1] [EDGE-made-on-always-2]
    {
        var s = Strings.SizeSet;
        var (none, noneLines) = Run(Jeans, null);
        Said(none, noneLines, Codes.NotMadeOn, p => string.Format(s.MadeOnNoTwinFmt, p, "Body A"));
        var (other, otherLines) = Run(Strip(5, "/mt_c0201e0375_dwn_a.mtrl"), Jeans);
        Said(other, otherLines, Codes.NotMadeOn, p => string.Format(s.MadeOnOtherShapeFmt, p, "Body A"));
        // A damaged file is no other shape: nothing is said against the body chosen.
        var (damaged, damagedLines) = Run([1, 2, 3], Jeans);
        Said(damaged, damagedLines, Codes.Unreadable, p => string.Format(s.UnreadableFmt, p));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-11")]
    [Trait("Plan", "AC-made-on-always-7")]
    public void Without_maps_or_game_data_nothing_is_written_and_it_is_said() // [EDGE-made-on-always-11] [AC-made-on-always-7]
    {
        var (noMaps, lines) = Run(Jeans, Jeans);
        Said(noMaps, lines, Codes.MenMapsMissing, _ => Strings.SizeSet.MenMapsMissing);

        // The maps are there (only looked for by name before the game's data is), and the game's data is not.
        string maps = Path.Combine(dir, "maps");
        var service = new UVRemapService(Substitute.For<Dalamud.Plugin.Services.IPluginLog>(), maps);
        WriteMaps(maps, service);
        var (noGame, gameLines) = Run(Jeans, Jeans, service);
        Said(noGame, gameLines, Codes.NoGameData, p => string.Format(Strings.SizeSet.UnreadableFmt, p));
    }

    private static void WriteMaps(string dir, UVRemapService service)
    {
        Directory.CreateDirectory(Path.Combine(dir, "uvmaps"));
        foreach (string file in new[] { UVRemapService.BiboToTbseFile, UVRemapService.TbseToBiboFile })
            File.WriteAllBytes(Path.Combine(dir, "uvmaps", file), [0]);
        Assert.True(service.MenMapsPresent());
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-2")]
    public void Legs_following_a_chest_never_take_the_women_s_for_a_mens_design() // [EDGE-made-on-always-2]
    {
        var piece = new SizeSetRefit.Piece(MenLegs, "_dwn", "Size", [("A", "a/m.mdl"), ("B", "b/m.mdl")], "Legs", "Legs", "0101");
        PenumbraModMeta.Redirect R(string path, string file, string option) => new(path, file, "Size / " + option);
        PenumbraModMeta.Redirect[] redirects = [R(MenLegs, "a/m.mdl", "A"), R(HerLegs, "a/w.mdl", "A"),
                                                R(MenLegs, "b/m.mdl", "B"), R(HerLegs, "b/w.mdl", "B"),
                                                R(MenLegs, "a/m.mdl", "A again")];
        // A's men's legs are the women's; B's are the author's own design.
        var twins = new Dictionary<string, string> { [RefitCore.Normal("a/m.mdl")] = "a/w.mdl" };
        Assert.Equal("a/w.mdl", SizeSetRefit.LeadTwin(redirects, piece, "Size", "A", twins));
        Assert.Null(SizeSetRefit.LeadTwin(redirects, piece, "Size", "B", twins));
        // An option sharing A's file, which the piece lists once; and one giving the legs nothing.
        Assert.Equal("a/w.mdl", SizeSetRefit.LeadTwin(redirects, piece, "Size", "A again", twins));
        Assert.Null(SizeSetRefit.LeadTwin(redirects, piece, "Size", "C", twins));
    }

    [Fact]
    [Trait("Plan", "EDGE-made-on-always-18")]
    public void A_reading_kept_for_the_run_holds_no_placing_by_name() // [EDGE-made-on-always-18]
    {
        var body = BodyA();
        var request = new SizeSetRefit.Request(dir, [], false, false, [body], MadeOn: "Body A");
        // 50 m off and no skin: nothing to read it by but its option's name, which is the asking piece's own.
        var bare = ModelPartReader.Read(Strip(50, "/mt_c0201e0375_dwn_a.mtrl"))!;
        var kept = new Dictionary<string, SizeSetRefit.SourceReading>();
        SizeSetRefit.SourceReading? Ask(bool again)
            => SizeSetRefit.SkinReading(request, body, "one.mdl", "_dwn", "0201", "Body A", null, kept,
                                        () => again ? throw new InvalidOperationException("read twice") : (bare, new HashSet<string>()),
                                        "one", _ => { });
        var first = Ask(false)!;
        Assert.NotNull(first.Bare);
        Assert.Null(first.Pick);
        Assert.Null(first.Trusted);
        Assert.Same(first, Ask(true));
    }
}
