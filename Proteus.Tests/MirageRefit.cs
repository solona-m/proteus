using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NSubstitute;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The Midnight Mirage's top refitted the way the Studio's Body size tool refits it, by default: its "small chest med
/// butt" size, made on YAS Tre Small, onto a LavaBod+ chest, the new body's skin swapped in.
/// </summary>
internal static class MirageRefit
{
    internal const string Size = "small chest med butt/chara/equipment/e6125/model/c0201e6125_top.mdl";
    internal const string TreSmall = "files/common/3/c0201e0000_top.mdl";
    internal const string LavaSugar = "common/8/c0201e0000_top.mdl";
    internal const string LavaYiggleSugar = "common/36/c0201e0000_top.mdl";

    internal static string Body(string mod, string rel) => Path.Combine(LocalData.Path(mod), rel.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The refit, and its log.</summary>
    internal static (BodyRetarget.Planned Planned, List<string> Log) Run(string sourceBody, string targetBody)
    {
        byte[] bytes = LocalData.PackEntryEndingWith(LocalData.MidnightMiragePack, Size);
        var garment = ModelPartReader.Read(bytes)!;
        var uv = new UVRemapService(Substitute.For<Dalamud.Plugin.Services.IPluginLog>(), LocalData.Path(LocalData.UvMaps));
        string? refused = BodyRetarget.BuildPair("_top", sourceBody, targetBody, "_top", false, null, null, uv, out var pair);
        Assert.Null(refused);
        var log = new List<string>();
        var planned = BodyRetarget.Plan(garment, bytes, [pair], "_top", held: new HashSet<int>(), replaceSkin: true,
                                        acrossBodies: true, cutHidden: true,
                                        keepShape: RefitCore.ShapePieces(garment, RefitCore.DefaultKeepShape(garment)),
                                        log: log.Add, warn: log.Add);
        return (planned, log);
    }

    /// <summary>Per part of a model: whether it is skin, its vertex count, and its summed weight on <c>iv_c_mune_*</c>
    /// and on <c>j_mune_*</c>. Never a path.</summary>
    internal static List<(bool Skin, int Vertices, float Yas, float Plain)> Bust(byte[] model)
    {
        var parts = ModelPartReader.Read(model)!;
        var skin = ModelSkinReader.Read(model, null, null)!;
        var rows = new List<(bool, int, float, float)>();
        foreach (var part in parts.Parts.Where(p => p.Island < 0))
        {
            var verts = part.Triangles.Distinct().ToList();
            float yas = 0f, plain = 0f;
            foreach (int v in verts)
                for (int k = 0; k < XivLiveMesh.SkinnedMesh.MaxInfluences; k++)
                {
                    int at = v * XivLiveMesh.SkinnedMesh.MaxInfluences + k;
                    float w = skin.BoneWeights[at];
                    if (w <= 0f) continue;
                    string b = skin.BoneNames[skin.BoneIndices[at]];
                    if (b.StartsWith("iv_c_mune", StringComparison.Ordinal)) yas += w;
                    else if (b.StartsWith("j_mune", StringComparison.Ordinal)) plain += w;
                }
            rows.Add((SecondSkinWriter.IsBodySkinMaterial(part.Material), verts.Count, yas, plain));
        }
        return rows;
    }
}
