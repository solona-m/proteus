using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The hair the report was about (plan pick-hidden-parts): its alternative strands really are submeshes tagged with
/// <c>atrx_peek_*</c>, so hiding those names takes exactly their triangles out of what the Studio can pick.
/// </summary>
public class PickHiddenPartsLocalTests
{
    [LocalDataFact(LocalData.PeekABangsElezen), Trait("Plan", "AC-pick-hidden-parts-1")]
    public void PeekABangs_elezen_hides_exactly_its_peek_triangles()
    {
        var bytes = File.ReadAllBytes(LocalData.Path(LocalData.PeekABangsElezen));
        var src = SecondSkinWriter.Parse(bytes);
        var peek = src.AttrNames.Where(n => n.StartsWith("atrx_peek_", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(peek);

        // Read the LOD0 submesh table independently: how many triangles name a peek attribute.
        var s = src.S;
        long tagged = 0;
        int end = Math.Min(src.Lod0MeshIndex + src.Lod0MeshCount, src.MeshCount);
        for (int m = src.Lod0MeshIndex; m < end; m++)
        {
            int mo = src.MeshStart + m * 36;
            if (BitConverter.ToUInt16(s, mo) == 0) continue;
            ushort si = BitConverter.ToUInt16(s, mo + 10), sc = BitConverter.ToUInt16(s, mo + 12);
            for (int su = 0; su < sc; su++)
            {
                int ss = src.SubmeshStart + (si + su) * 16;
                uint mask = BitConverter.ToUInt32(s, ss + 8);
                if (SecondSkinWriter.IsHidden(src.AttrNames, mask, peek)) tagged += BitConverter.ToUInt32(s, ss + 4) / 3;
            }
        }
        Assert.True(tagged > 0, "no submesh names an atrx_peek_ attribute");

        var all = ModelSkinReader.Read(bytes, null, null)!;
        var shown = ModelSkinReader.Read(bytes, null, null, peek)!;
        Assert.Equal(all.TriangleCount - tagged, shown.TriangleCount);
        Assert.Equal(all.Positions, shown.Positions);
        Assert.Equal(all.BoneIndices, shown.BoneIndices);
        Assert.Equal(all.BoneWeights, shown.BoneWeights);
    }
}
