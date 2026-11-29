extern alias RefitCli;
using System.IO;
using System.Linq;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using Data = Proteus.Tests.SizeSetBatchData;
using SizeStatus = Proteus.Services.SizeSetRefit.SizeStatus;

namespace Proteus.Tests;

/// <summary>
/// --made-on-size never overrules a size the pack itself tells: Tutting's skinless pants are named Small, Medium and
/// Large, and its top reads by its skin. Sized with a given size that disagrees with every name (L), on demand.
/// </summary>
[Trait("Speed", "Slow")]
[Trait("Suite", "Diagnostic")]
public class SizeSetMadeOnSizeTuttingLocalTests(ITestOutputHelper output)
{
    private const string Pants = "chara/equipment/e6118/model/c0201e6118_dwn.mdl";
    private const string Top = "chara/equipment/e6118/model/c0201e6118_top.mdl";

    [LocalDataFact(Data.DancePack, Data.Bibo, Data.Rue, LocalData.GameData, LocalData.UvMaps)]
    [Trait("Plan", "AC-refit-made-on-size-2")]
    public void Tutting_names_and_skin_win_over_a_given_size() // [AC-refit-made-on-size-2]
    {
        string copy = Data.UnpackedPack(Data.DancePack);
        try
        {
            var said = new StringWriter();
            var log = Data.Batch(copy, ["rue"], men: false, [Data.Bibo, Data.Rue], readGame: Data.Game(),
                                 madeOn: Data.Folder(Data.Bibo), madeOnSize: "L",
                                 log: RefitCli::Proteus.Refit.ConsoleLog.To(said)).Log;
            string text = said.ToString();
            foreach (var s in log.Sizes) output.WriteLine($"{s.GamePath} {s.Option} {s.Status} {s.ReasonCode} — {s.Reason}");

            foreach (string size in new[] { "Small", "Medium", "Large" })
                Assert.Contains($"{size} hasn't enough skin to tell its size by", text);
            Assert.Contains("by its name", text);
            Assert.DoesNotContain("--made-on-size", text);

            var piece = SizeSetRefit.PiecesOf(copy, Data.Game()).First(p => p.GamePath == Pants);
            Assert.Contains(string.Format(Strings.SizeSet.MadeOnTrustedFmt, piece.Label, "Bibo+"), log.Warnings);
            Assert.DoesNotContain(log.Warnings, w => w.Contains("--made-on-size", System.StringComparison.Ordinal));

            Assert.Contains(log.Sizes, s => s.GamePath == Pants && s.Body == "rue" && s.Status == SizeStatus.Made);
            Assert.Contains(log.Sizes, s => s.GamePath == Top && s.Body == "rue" && s.Status == SizeStatus.Made);
        }
        finally { Data.Delete(copy); }
    }
}
