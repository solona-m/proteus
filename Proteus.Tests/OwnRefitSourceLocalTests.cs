using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>#122 on the real Sarelle layout (backslash paths in the manifest): the issue's own pieces trace back.</summary>
[Trait("Speed", "Slow")]
public class OwnRefitSourceLocalTests
{
    [LocalDataFact(LocalData.SarelleMod)]
    [Trait("Plan", "AC-gh122-forced-own-refit-2")]
    public void SarelleTopAndLegs_ResolveToTheAuthorsSizes()
    {
        string copy = SizeSetBatchData.CopyOf(LocalData.SarelleMod, withRecord: false);
        string modRoot = Path.Combine(Path.GetDirectoryName(copy)!, "Sarelle-" + Guid.NewGuid().ToString("N"));
        Directory.Move(copy, modRoot);
        try
        {
            var redirects = PenumbraModMeta.ReadAllRedirects(modRoot);
            string GamePathOf(string rel) => redirects.First(r => RefitCore.Normal(r.File) == RefitCore.Normal(rel)).GamePath;
            string topPath = GamePathOf(SarelleSplitSeamLocalTests.TreMTop), legsPath = GamePathOf(SarelleSplitSeamLocalTests.BiboLLegs);
            string topGroup = redirects.First(r => RefitCore.Normal(r.File) == RefitCore.Normal(SarelleSplitSeamLocalTests.TreMTop)).Source.Split(" / ")[0];
            string legsGroup = redirects.First(r => RefitCore.Normal(r.File) == RefitCore.Normal(SarelleSplitSeamLocalTests.BiboLLegs)).Source.Split(" / ")[0];
            string topOpt = BodyRetargetWriter.OptionOfFile(redirects, SarelleSplitSeamLocalTests.TreMTop, topGroup)!;
            string legsOpt = BodyRetargetWriter.OptionOfFile(redirects, SarelleSplitSeamLocalTests.BiboLLegs, legsGroup)!;

            BodyRetargetWriter.Outcome SaveInto(string group, string gamePath, string from)
                => BodyRetargetWriter.Save(modRoot, group, gamePath, "Rue", "x", [new BodyRetargetWriter.Refit("Rue — M", [1, 2, 3], "M")],
                                           from, auto: true);
            Assert.True(SaveInto(topGroup, topPath, topOpt).Ok);
            Assert.True(SaveInto(legsGroup, legsPath, legsOpt).Ok);
            var record = BodyRetargetWriter.ReadRecord(modRoot)!;
            string dir = Path.GetFileName(modRoot);
            var before = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
            {
                [dir + "|" + topGroup] = [topOpt], [dir + "|" + legsGroup] = [legsOpt],
            };
            var none = new Dictionary<string, List<string>>();

            var top = OwnRefitSource.Resolve(modRoot, topPath, record.Options.Single(e => e.GamePath == topPath).File, before, none, null);
            var legs = OwnRefitSource.Resolve(modRoot, legsPath, record.Options.Single(e => e.GamePath == legsPath).File, before, none, null);
            Assert.Equal(OwnRefitSource.Why.Found, top.Why);
            Assert.Equal(OwnRefitSource.Why.Found, legs.Why);
            Assert.Equal(RefitCore.Normal(SarelleSplitSeamLocalTests.TreMTop), RefitCore.Normal(top.Source!.Rel));
            Assert.Equal(RefitCore.Normal(SarelleSplitSeamLocalTests.BiboLLegs), RefitCore.Normal(legs.Source!.Rel));
        }
        finally
        {
            try { Directory.Delete(modRoot, recursive: true); } catch { /* temp */ }
        }
    }
}
