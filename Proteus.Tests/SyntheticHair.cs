using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Proteus.Services;
using Proteus.Services.HairFlow;

namespace Proteus.Tests;

/// <summary>
/// Hair cards in a valid model: strips of quads whose v runs root to tip, with a binormal and a vertex colour where the game
/// keeps them (stream 1, after the uv), and the direction element between the two when asked for.
/// </summary>
internal static class SyntheticHair
{
    internal const string HairMaterial = "/mt_c0201h0001_hir_a.mtrl";

    /// <summary>One strip: its centre line root to tip, its half width, and which way it faces.</summary>
    /// <param name="FlipV">v runs tip to root, as about a quarter of hair is laid out.</param>
    internal sealed record Card(Vector3[] Line, Vector3 Side, Vector3 Normal, bool FlipV = false);

    /// <summary>A straight strip of <paramref name="rows"/> points.</summary>
    internal static Card Strip(Vector3 root, Vector3 tip, Vector3 normal, int rows = 6, bool flipV = false)
    {
        var line = Enumerable.Range(0, rows).Select(i => Vector3.Lerp(root, tip, i / (rows - 1f))).ToArray();
        return new Card(line, Vector3.Normalize(Vector3.Cross(tip - root, normal)) * 0.005f, Vector3.Normalize(normal), flipV);
    }

    /// <summary>A mesh of cards, two vertices a row, each card its own connected piece.</summary>
    /// <param name="Flow">What the mesh stores per vertex, or null for no element; zero is stored as bytes 127.</param>
    internal sealed record HairMesh(Card[] Cards, Func<int, Vector3>? Flow = null, string Material = HairMaterial,
                                    bool NoUv = false, bool NoNormals = false);

    internal static byte[] Build(params HairMesh[] meshes)
    {
        var mdl = SyntheticModel.BuildSurface([], meshes.Select(Surface).ToArray());
        return VertexElementInserter.Insert(mdl, meshes.Select((mesh, m) =>
        {
            var added = new List<SecondSkinWriter.VElem> { new(1, 8, 8, SecondSkinWriter.UseTangent1, 0) };
            if (mesh.Flow != null) added.Add(new(1, 12, 8, SecondSkinWriter.UseTangent2, 0));
            int colour = mesh.Flow != null ? 16 : 12;
            added.Add(new(1, (byte)colour, 8, SecondSkinWriter.UseColor, 0));
            return new VertexElementInserter.MeshInsert(m, 1, 8, added.ToArray(), colour - 4, k =>
            {
                byte[] record = [(byte)(k * 7), 30, 200, 255];   // a binormal of its own per vertex, so a shift would show
                if (mesh.Flow != null)
                {
                    var f = mesh.Flow(k);
                    record = [.. record, B(f.X), B(f.Y), B(f.Z), (byte)(k % 2 == 0 ? 0 : 255)];
                }
                return [.. record, 255, (byte)k, 255, 255];
            });
        }).ToList());

        static byte B(float v) => (byte)Math.Round((v + 1f) * 127.5f);
    }

    /// <summary>A direction as it reads back from the three bytes it is stored in.</summary>
    internal static Vector3 AsStored(Vector3 v)
    {
        static float Back(float x) => (float)Math.Round((x + 1f) * 127.5f) / 255f * 2f - 1f;
        var d = new Vector3(Back(v.X), Back(v.Y), Back(v.Z));
        return d / d.Length();
    }

    private static SyntheticModel.SurfaceMesh Surface(HairMesh mesh)
    {
        var (pos, nrm, uv, tri) = (new List<Vector3>(), new List<Vector3>(), new List<Vector2>(), new List<int>());
        foreach (var card in mesh.Cards)
        {
            for (int i = 0; i < card.Line.Length; i++)
            {
                int at = pos.Count;
                float v = i / (card.Line.Length - 1f);
                if (card.FlipV) v = 1f - v;
                pos.Add(card.Line[i] - card.Side); pos.Add(card.Line[i] + card.Side);
                nrm.Add(mesh.NoNormals ? default : card.Normal); nrm.Add(mesh.NoNormals ? default : card.Normal);
                uv.Add(mesh.NoUv ? default : new(0f, v)); uv.Add(mesh.NoUv ? default : new(0.1f, v));
                if (i > 0) tri.AddRange([at - 2, at, at - 1, at - 1, at, at + 1]);
            }
        }
        return new SyntheticModel.SurfaceMesh(mesh.Material, pos.ToArray(), nrm.ToArray(), uv.ToArray(),
                                              new (string, float)[]?[pos.Count], [(0u, tri.ToArray())]);
    }

    internal static (ModelParts Parts, HairFlowData Data, Vector3[] Seed) Read(byte[] mdl)
    {
        var parts = ModelPartReader.Read(mdl)!;
        var data = HairFlowData.Read(mdl, parts);
        return (parts, data, data.Seed(HairFlowData.Vectors(parts.Positions), HairFlowData.Vectors(parts.Normals)));
    }

    /// <summary>The same model as one that stores no directions: the element leaves the declaration, its bytes stay unread.</summary>
    internal static byte[] Stripped(byte[] mdl)
    {
        var o = (byte[])mdl.Clone();
        int meshes = BitConverter.ToUInt16(o, 12);
        for (int m = 0; m < meshes; m++)
        {
            int block = 0x44 + m * 136;
            for (int e = 0; e < 17 && o[block + e * 8] != 0xFF; e++)
            {
                if (o[block + e * 8 + 3] != SecondSkinWriter.UseTangent2) continue;
                int at = block + e * 8;
                Array.Copy(o, at + 8, o, at, block + 136 - at - 8);
                o[block + 128] = 0xFF;
                e--;
            }
        }
        return o;
    }
}
