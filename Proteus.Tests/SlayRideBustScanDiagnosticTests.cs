using System;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// On demand: every Slay Ride size model under a folder — <c>PROTEUS_SLAY_DIR</c>, else the installed mod's
/// <c>Body Retarget</c> folder — scanned for skin in front of the bodice over the whole bust
/// (<see cref="NippleClipMeasure.BustScan"/>), with the garment as its author made it first: the bar.
/// </summary>
[Trait("Suite", "Diagnostic")]
[Trait("Speed", "Slow")]
public sealed class SlayRideBustScanDiagnosticTests(ITestOutputHelper o)
{
    /// <summary>The parts the bust is read through: the bodice and the fur roll along its top.</summary>
    internal static readonly string[] Bodice = ["1.1", "1.3"];

    [LocalDataFact(LocalData.SlayRideMod)]
    public void Scan_the_sizes()
    {
        string mod = LocalData.Path(LocalData.SlayRideMod);
        string dir = Environment.GetEnvironmentVariable("PROTEUS_SLAY_DIR") is { Length: > 0 } given
            ? given
            : Path.Combine(mod, "Body Retarget");
        var garment = ModelPartReader.Read(File.ReadAllBytes(Path.Combine(mod, SlayRideNippleClipLocalTests.Garment)))!;
        o.WriteLine($"as authored: {NippleClipMeasure.BustScan(garment, Bodice)}");
        foreach (var file in Directory.EnumerateFiles(dir, "*.mdl", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            var m = ModelPartReader.Read(File.ReadAllBytes(file))!;
            var (mean, edge, edgeMax) = NippleClipMeasure.BodiceStandoff(m, "1.1");
            o.WriteLine($"{Path.GetRelativePath(dir, file)}: {NippleClipMeasure.BustScan(m, Bodice)}; standoff mean "
                      + $"{mean * 1000:F1} mm, top edge {edge * 1000:F1} (max {edgeMax * 1000:F1})");
        }
    }
}
