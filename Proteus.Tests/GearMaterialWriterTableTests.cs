using System;
using System.Numerics;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary><see cref="GearMaterialWriter.ReadTable"/> and <see cref="GearMaterialWriter.ShaderFlags"/>: read only.</summary>
public sealed class GearMaterialWriterTableTests
{
    // [AC-glb-export-4]
    [Fact]
    public void ReadTable_ReturnsRawHalves_IncludingHdr()
    {
        var m = GlbFixtures.Material(rows: new System.Collections.Generic.Dictionary<int, GlbFixtures.Row>
        {
            [5] = new GlbFixtures.Row(new Vector3(3f, 0.5f, 0f), new Vector3(4f, 0, 1), Roughness: 0.25f, Metalness: 0.75f, Field3: 12f),
        });
        var rows = GearMaterialWriter.ReadTable(m)!;
        Assert.Equal(32, rows.Length);
        Assert.Equal(new Vector3(3f, 0.5f, 0f), rows[5].Diffuse);
        Assert.Equal(new Vector3(4f, 0, 1), rows[5].Emissive);
        Assert.Equal(0.25f, rows[5].Roughness);
        Assert.Equal(0.75f, rows[5].Metalness);
        Assert.Equal(12f, rows[5].Field3);
    }

    // [EDGE-glb-export-10]
    [Fact]
    public void ReadTable_NullForLegacy512TableWithLongShaderSection()
    {
        var m = GlbFixtures.Material(tableBytes: 512, additional: 4, extraConstants: 40);
        Assert.True(GearMaterialWriter.ColorTableStart(m) >= 0);
        Assert.Null(GearMaterialWriter.ReadTable(m));
    }

    // [EDGE-glb-export-10]
    [Theory]
    [InlineData(0x544u)]   // width log 4
    [InlineData(0x434u)]   // height log 4
    [InlineData(0x530u)]   // no table flag
    public void ReadTable_NullWhenWidthOrHeightLogDiffer(uint additional)
        => Assert.Null(GearMaterialWriter.ReadTable(GlbFixtures.Material(additional: additional)));

    // [EDGE-glb-export-15]
    [Fact]
    public void ShaderFlags_ReadsFlagsWord()
    {
        Assert.Equal(0x11u, GearMaterialWriter.ShaderFlags(GlbFixtures.Material(flags: 0x11)));
        Assert.Null(GearMaterialWriter.ShaderFlags(new byte[12]));
    }
}
