using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services.Matcap;

namespace Proteus.Services.HairFlow;

/// <summary>The one answer to which meshes of a model can be combed, and why not the others.</summary>
internal static class HairFlowMeshes
{
    internal enum Answer
    {
        Combable,
        /// <summary>Not drawn with hair.shpk, the only shader that reads the directions.</summary>
        NotHair,
        Skin,
        /// <summary>The file has no room to store directions for it.</summary>
        NoRoom,
        /// <summary>It stores directions in a type this cannot write.</summary>
        UnwritableType,
    }

    /// <summary>Judge every mesh of <paramref name="spans"/>. Room is shared, so it is given out over all the hair at once.</summary>
    /// <param name="isHair">Whether a material, by the name the model gives it, is drawn with the hair shader.</param>
    /// <param name="windPainted">Wind is in the same edit, and takes its room first.</param>
    internal static Dictionary<int, Answer> Judge(byte[] mdl, IReadOnlyList<MeshSpan> spans, Func<string, bool> isHair, bool windPainted)
    {
        var src = SecondSkinWriter.Parse(mdl);
        var answers = new Dictionary<int, Answer>();
        var hair = new List<int>();
        foreach (int mesh in spans.Select(s => s.Mesh).Distinct())
        {
            int material = BitConverter.ToUInt16(src.S, src.MeshStart + mesh * 36 + 8);
            var name = material < src.MatNames.Count ? src.MatNames[material] : "";
            if (SecondSkinWriter.IsBodySkinMaterial(name)) answers[mesh] = Answer.Skin;
            else if (!isHair(name)) answers[mesh] = Answer.NotHair;
            else hair.Add(mesh);
        }
        if (hair.Count == 0) return answers;

        foreach (var (mesh, room) in HairFlowWriter.RoomFor(windPainted ? VertexColorWriter.EnsureSecondColor(mdl, out _) : mdl, hair))
            answers[mesh] = room switch
            {
                HairFlowWriter.Room.Full => Answer.NoRoom,
                HairFlowWriter.Room.Unwritable => Answer.UnwritableType,
                _ => Answer.Combable,
            };
        return answers;
    }

    /// <summary>
    /// Whether a material of this model is drawn with the hair shader, by the file the model draws it from: the mod's, else the
    /// game's (<see cref="MatcapStudio.SourceMaterial"/>). One that can't be found counts as hair when its name says so.
    /// </summary>
    internal static Func<string, bool> HairShader(string modRoot, string modelRel, string modelGamePath,
                                                  Func<string, byte[]?> readGameFile, int? wornFolder)
    {
        var target = MatcapPlan.TargetOf(modelGamePath, out _);
        List<PenumbraModMeta.Redirect>? redirects = null;
        var known = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        return name =>
        {
            if (known.TryGetValue(name, out bool hair)) return hair;
            var file = target == null ? null
                : MatcapStudio.SourceMaterial(modRoot, target, name, redirects ??= PenumbraModMeta.ReadAllRedirects(modRoot),
                                              readGameFile, wornFolder, modelRel);
            hair = file != null && CharacterShaderUpgrade.ShaderOf(file) is { } shader
                ? string.Equals(shader, CharacterShaderUpgrade.Hair, StringComparison.OrdinalIgnoreCase)
                : MeshVolumeSolve.IsHairMaterial(name);
            return known[name] = hair;
        };
    }
}
