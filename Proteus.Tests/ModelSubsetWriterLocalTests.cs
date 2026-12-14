using System;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// <see cref="ModelSubsetWriter"/> on a real gear export (with its own shape keys where it has them): the cut still
/// parses, lists only what was kept, and builds a valid carrier.
/// </summary>
public class ModelSubsetWriterLocalTests
{
    [LocalDataFact(CrossSexRefitLocalTests.SheerTop)]
    [Trait("Plan", "AC-parts-accessory-2")]
    [Trait("Plan", "EDGE-parts-accessory-31")]
    public void Real_garment_keeps_only_the_ticked_submesh()
    {
        var mdl = File.ReadAllBytes(LocalData.Path(CrossSexRefitLocalTests.SheerTop));
        var parts = ModelPartReader.Read(mdl)!;
        var keep = parts.Parts.Where(p => p.Island < 0 && !Services.Matcap.MatcapPlan.IsSkin(p))
                              .OrderByDescending(p => p.TriangleCount).First();

        var cut = ModelSubsetWriter.Keep(mdl, parts, new System.Collections.Generic.HashSet<string> { keep.Label }, out var stats);

        var after = ModelPartReader.Read(cut)!;
        // An emptied mesh is skipped by the reader, so the kept submesh may read back under a lower label: one part,
        // with exactly the kept triangles.
        var listed = after.Parts.Where(p => p.Island < 0).ToList();
        var only = Assert.Single(listed);
        Assert.Equal(keep.TriangleCount, only.TriangleCount);
        Assert.Equal(mdl.Length, cut.Length);
        Assert.True(stats.Kept > 0);
        SecondSkinWriterVerbatimTests.Validate(cut);
    }
}
