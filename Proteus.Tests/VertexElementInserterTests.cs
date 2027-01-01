using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>
/// Growing a mesh's vertex record in place (<see cref="VertexElementInserter"/>), the arithmetic the wind and hair flow
/// writers share: a wrong offset here is a crash in the game.
/// </summary>
public class VertexElementInserterTests(ITestOutputHelper o)
{
    /// <summary>SHA-256 of a model → SHA-256 of what the wind writer made of it BEFORE its splice was shared (build 1616).
    /// A model not listed (the game patched it) is reported, never failed.</summary>
    private static readonly Dictionary<string, string> WindBefore = new()
    {
        ["1418276C962BA55054BA31C60700F9F3"] = "DC4BA950BA69F723B523DCC59BFF0FE1",   // toecap.bibo.mdl
        ["D943A99AEE807B7171257D1C25A7B801"] = "C2B1237E2DF2838E100B5EF52F7EDD91",   // toecap.neolithe.mdl
        ["CFC8204DE339E0705CFCD01D0BF20162"] = "FBBEA6455B03F7428A33088EDEBD9778",   // toecap.rue.mdl
        ["4FFD9F63CC8E6D4EAE889330B8F5D0BF"] = "29356FEFF02CF933E4FF84C4CFF1DFD5",   // toecap.yab.mdl
        ["2073B644BD3EBE2E21D84C98C622F941"] = "1C4A1D51DB48E02314D160568C5D6274",   // chara/equipment/e0000/model/c0201e0000_top.mdl
        ["33DE48138188E318718250B6AC5FD47F"] = "CBB1CA555126F323D4B2C8BE51BECAC1",   // chara/equipment/e0233/model/c0201e0233_top.mdl
        ["230053AB49F9C4627B128E14028DB3DB"] = "45BBF5E81971AE9ED9CA79E347DA5E43",   // chara/equipment/e6058/model/c0101e6058_dwn.mdl
    };

    private static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b))[..32];

    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-14")]
    public void Wind_output_is_byte_identical_to_before()
    {
        int known = 0;
        foreach (var (name, before) in VertexColorWriterTests.Models(o))
        {
            var after = VertexColorWriter.EnsureSecondColor(before, out _);
            o.WriteLine($"[\"{Hash(before)}\"] = \"{Hash(after)}\",   // {name}");
            if (!WindBefore.TryGetValue(Hash(before), out var expected)) continue;
            known++;
            Assert.Equal(expected, Hash(after));
        }
        Assert.True(known > 0, "no model with a recorded result");
    }

    /// <summary>
    /// An element put INSIDE the record (where the game keeps hair flow), on every other mesh: each record is the old one
    /// with the new bytes at that place, the elements past it moved on, and everything after LOD0's vertices is the same.
    /// </summary>
    [Fact]
    [Trait("Plan", "EDGE-hair-flow-brush-14")]
    public void Other_regions_survive_an_insert_inside_the_record()
    {
        int grown = 0;
        foreach (var (name, before) in VertexColorWriterTests.Models(o))
        {
            var was = SecondSkinWriter.Parse(before);
            int end = Math.Min(was.Lod0MeshIndex + was.Lod0MeshCount, was.MeshCount);
            var at = new Dictionary<int, int>();   // mesh -> where in its stream 1 record
            var inserts = new List<VertexElementInserter.MeshInsert>();
            for (int m = was.Lod0MeshIndex; m < end; m += 2)
            {
                var second = was.Decls[m].Where(e => e.Stream == 1).Select(e => (int)e.Offset).Order().Skip(1).ToList();
                if (second.Count == 0 || BitConverter.ToUInt16(before, was.MeshStart + m * 36) == 0) continue;
                at[m] = second[0];
                inserts.Add(new(m, 1, second[0], [new(1, (byte)second[0], 8, SecondSkinWriter.UseTangent2, 0)], 4, Added));
            }
            if (inserts.Count == 0) continue;
            grown += inserts.Count;

            var after = VertexElementInserter.Insert(before, inserts);
            var now = SecondSkinWriter.Parse(after);
            Assert.Equal(before.Length + inserts.Sum(i => 4 * BitConverter.ToUInt16(before, was.MeshStart + i.Mesh * 36)), after.Length);

            for (int m = was.Lod0MeshIndex; m < end; m++)
            {
                int mo = was.MeshStart + m * 36, count = BitConverter.ToUInt16(before, mo);
                for (int j = 0; j < 3; j++)
                {
                    int stride = before[mo + 32 + j], wide = after[mo + 32 + j];
                    bool here = j == 1 && at.ContainsKey(m);
                    Assert.Equal(stride + (here ? 4 : 0), wide);
                    for (int k = 0; stride > 0 && k < count; k++)
                    {
                        var old = before.AsSpan((int)(was.Vb + BitConverter.ToUInt32(before, mo + 20 + j * 4)) + k * stride, stride);
                        var rec = after.AsSpan((int)(now.Vb + BitConverter.ToUInt32(after, mo + 20 + j * 4)) + k * wide, wide);
                        int cut = here ? at[m] : stride;
                        bool same = rec[..cut].SequenceEqual(old[..cut])
                                    && (!here || rec.Slice(cut, 4).SequenceEqual(Added(k)) && rec[(cut + 4)..].SequenceEqual(old[cut..]));
                        if (!same) Assert.Fail($"{name}: mesh {m} stream {j} vertex {k} differs");
                    }
                }

                var expected = was.Decls[m].Select(e => at.TryGetValue(m, out var c) && e.Stream == 1 && e.Offset >= c
                                                        ? e with { Offset = (byte)(e.Offset + 4) } : e);
                if (at.TryGetValue(m, out var put)) expected = expected.Append(new(1, (byte)put, 8, SecondSkinWriter.UseTangent2, 0));
                Assert.Equal(expected.OrderBy(e => e.Stream).ThenBy(e => e.Offset), now.Decls[m].OrderBy(e => e.Stream).ThenBy(e => e.Offset));
            }

            VertexColorWriterTests.AssertSameRegion(before, after, 28, 52);
            VertexColorWriterTests.AssertSameRegion(before, after, 20, 44);
            VertexColorWriterTests.AssertSameRegion(before, after, 32, 56);
            VertexColorWriterTests.AssertSameRegion(before, after, 24, 48);
            VertexColorWriterTests.AssertSameRegion(before, after, 36, 60);
        }
        Assert.True(grown > 0, "no mesh had a place inside its record");

        static byte[] Added(int k) => [(byte)k, (byte)(k >> 8), 0xA5, 0xFF];
    }
}
