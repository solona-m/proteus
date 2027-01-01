using System;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>The size set's ticked keys (<see cref="SizeSetKey"/>): a body alone, "for men" and "for women".</summary>
public class SizeSetKeyTests
{
    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-4")]
    public void Ticks_never_cross_between_mods() // [EDGE-shared-model-womens-sizes-4]
    {
        string[] saved = ["rue", "tbse@women", "yab@men", "tbse", "neolithe@men"];
        Assert.Equal(["neolithe", "yab"], SizeSetKey.Bodies(saved, SizeSetKeyKind.ForWomen));
        Assert.Equal(["tbse"], SizeSetKey.Bodies(saved, SizeSetKeyKind.ForMen));
        Assert.Empty(SizeSetKey.Bodies(["rue", "neolithe", "tbse"], SizeSetKeyKind.ForWomen));
        // A suffix on a body of the wrong sex, or on none, asks for nothing.
        Assert.Empty(SizeSetKey.Bodies(["tbse@men", "nobody@men"], SizeSetKeyKind.ForWomen));
        Assert.Empty(SizeSetKey.Bodies(["rue@women"], SizeSetKeyKind.ForMen));
        // A body mod's folder may hold "@men" itself: it is a folder, not a suffix.
        Assert.Equal(SizeSetKeyKind.Own, SizeSetKey.Parse("mod:women:Shape@men").Kind);
        foreach (string key in saved) Assert.Equal(key, SizeSetKey.Parse(key).ToString());

        // A mod with no borrowed shoe offers no "for women" row, so a saved tick has nothing to run on.
        var basis = new SizeSetRefit.OfferBasis(new System.Collections.Generic.HashSet<string> { "0201" },
                                                new System.Collections.Generic.HashSet<(string, string)> { ("0201", "_dwn") }, false);
        Assert.DoesNotContain(SizeSetRefit.Offered(basis, SupportedBodies.CuratedListed), c => c.ForWomen);
    }

    [Fact]
    [Trait("Plan", "EDGE-shared-model-womens-sizes-18")]
    public void Batch_keys_are_unchanged() // [EDGE-shared-model-womens-sizes-18]
    {
        const string sho = "chara/equipment/e6000/model/c0101e6000_sho.mdl", top = "chara/equipment/e6000/model/c0201e6000_top.mdl";
        SizeSetRefit.Piece P(string path, string slot, string race) => new(path, slot, null, [(null, "a.mdl")], "x", "Body — x", race);
        var all = SizeSetBatch.ParseKeys("all", out _)!;
        Assert.DoesNotContain(all, SizeSetKey.HasSuffix);
        Assert.Equal(["tbse", "tbse-x"], SizeSetBatch.RunKeys([P(sho, "_sho", "0101")], all, men: true));
        var womens = SizeSetBatch.RunKeys([P(top, "_top", "0201")], all, men: true);
        Assert.Contains("rue", womens);
        Assert.Contains("tbse@women", womens);
        Assert.DoesNotContain(womens, k => k.EndsWith("@men", StringComparison.Ordinal));
        Assert.Null(SizeSetBatch.ParseKeys("rue@men", out var error));
        Assert.NotNull(error);
    }

    [Fact]
    [Trait("Plan", "AC-shared-model-womens-sizes-8")]
    public void Every_caller_reads_suffixes_through_the_one_parser() // [AC-shared-model-womens-sizes-8]
    {
        string root = Path.GetDirectoryName(Path.GetDirectoryName(SourceFile())!)!;
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "Proteus"), "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                                 && !f.EndsWith("SizeSetKey.cs", StringComparison.Ordinal)))
            foreach (string line in File.ReadLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)))
                Assert.False(line.Contains("\"@men\"") || line.Contains("\"@women\""), $"{file}: {line}");
    }

    private static string SourceFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
