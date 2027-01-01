using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CheapLoc;
using XivLiveMesh;

namespace Proteus.Services;

/// <summary>
/// The ears of the game's own Miqo'te hairstyle, for a port of another race's hair "with ears". Miqo'te ears ship inside
/// the hairstyle (<see cref="EarlessHair"/>), so a port of hair made for anyone else has none; these are cut out of the
/// game's hairstyle of the same number — already where the race's ears sit — and appended to the finished port as a mesh
/// of their own (<see cref="ModelMeshAppendWriter"/>).
/// <para/>
/// They draw with the game's own hair material, which they are textured for: a copy under a name only they use
/// (<see cref="HairMaterialPath.EarsName"/>), its textures copied too, since a hair mod often redirects the game's own
/// hair textures, and ears drawn with those come out garbled. Reads the game only; writes nothing.
/// </summary>
internal static class HairEars
{
    /// <summary>Raised whenever the ears would come out differently, so eared ports — and only those — are made again.
    /// What a port's record says it was made with (<see cref="HairPortRecord.Entry.Ears"/>). 2: tagged, so an option of
    /// the mod can hide them (<see cref="HairEarsSwitch"/>).</summary>
    public const int Version = 2;

    private const string ExtraBonePrefix = "j_ex_";
    private const string HeadBone = "j_kao";

    /// <summary>
    /// How many triangles of ear fur make a pair of ears. The game's own Midlander-and-other hair of a few numbers (h0108,
    /// h0144…) hangs a few strands on the ear bones, up to 37 triangles; the smallest ears of its Miqo'te hairstyles have
    /// 157, and no installed hair mod has anything between (measured 2027-01-01).
    /// </summary>
    private const int MinEars = 100;

    /// <summary>Whether a hairstyle draws ears of its own — the one answer: for the Studio's line, for the
    /// port, for what may be added to, and for what the game has to give.</summary>
    public static bool DrawsEars(byte[] hair) => EarlessHair.DrawnFur(hair) >= MinEars;

    /// <param name="Model">The ears alone, a model of one level of detail on materials of their own names.</param>
    /// <param name="Files">Those materials and their textures, to publish beside the port.</param>
    public sealed record Donor(byte[] Model, IReadOnlyList<HairPortWriter.MaterialWrite> Files);

    /// <summary>Whether the game's own model of the hairstyle for <paramref name="race"/> has ears to take.</summary>
    public static bool GameHas(ushort race, int id, Func<string, byte[]?> readGame)
        => HairPortBaker.HasEars(race) && readGame(HairPortPlan.HairPath(race, id)) is { } hair && DrawsEars(hair);

    /// <summary>The ears of the game's hairstyle <paramref name="id"/> for <paramref name="race"/>, or null with why not.</summary>
    public static Donor? Take(ushort race, int id, Func<string, byte[]?> readGame, out string refusal)
    {
        refusal = "";
        string hairPath = HairPortPlan.HairPath(race, id);
        if (readGame(hairPath) is not { } hair) { refusal = Unreadable(hairPath); return null; }
        if (!HairPortBaker.HasEars(race) || !DrawsEars(hair))
        {
            refusal = string.Format(ProteusLoc.Localize("HairPort.Refused.NoEars.Fmt",
                "the game's own hairstyle {1} for c{0:D4} has no ears to add"), race, id);
            return null;
        }
        string skeletonPath = OtherRaceWearer.BaseSkeletonPath(race);
        if (readGame(skeletonPath) is not { } sklb || HavokSkeleton.Read(sklb) is not { } skeleton)
        {
            refusal = Unreadable(skeletonPath);
            return null;
        }

        try
        {
            var model = Cut(hair, race, out var materials);
            if (EarlessHair.DrawnFur(model) != EarlessHair.DrawnFur(hair)) { refusal = CantAdd("not all of them came out of the game's hairstyle"); return null; }

            // A bone only some hairstyles' own skeletons have, or that the race's base skeleton lacks, would leave its
            // vertices at the origin beside another hairstyle's skeleton: those follow the head. The ear bones, and the
            // few hair bones every head has, are in the base skeleton and stay.
            var have = skeleton.Names.ToHashSet(StringComparer.Ordinal);
            foreach (var bone in SecondSkinWriter.Parse(model).BoneNames.Distinct(StringComparer.Ordinal)
                                                 .Where(b => b.StartsWith(ExtraBonePrefix, StringComparison.Ordinal) || !have.Contains(b)))
                model = ModelAttributeWriter.RenameBone(model, bone, HeadBone);

            // Always, whether or not the mod has the switch: the plain line asked for later then needs no new model.
            model = ModelAttributeWriter.AddAttribute(model, HairEarsSwitch.Attribute(race, id), Submeshes(model));

            return Files(race, id, materials, readGame, out refusal) is { } files ? new Donor(model, files) : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IndexOutOfRangeException or IOException)
        {
            refusal = CantAdd(ex.Message);
            return null;
        }
    }

    private static List<(int Mesh, int Submesh)> Submeshes(byte[] model)
    {
        var src = SecondSkinWriter.Parse(model);
        return Enumerable.Range(0, src.MeshCount)
            .SelectMany(m => Enumerable.Range(0, BitConverter.ToUInt16(model, src.MeshStart + m * 36 + 12)).Select(s => (m, s))).ToList();
    }

    /// <summary>
    /// <paramref name="port"/> with the ears on it, or null with why not. Checked before it is handed back: it draws
    /// the ears' own triangles of fur more than it did. A port that has ears already is refused rather than given two pairs.
    /// </summary>
    public static byte[]? AddTo(byte[] port, Donor donor, out string refusal)
    {
        refusal = "";
        if (DrawsEars(port)) { refusal = CantAdd("it has ears of its own"); return null; }
        try
        {
            var eared = ModelMeshAppendWriter.Append(port, donor.Model);
            if (EarlessHair.DrawnFur(eared) == EarlessHair.DrawnFur(port) + EarlessHair.DrawnFur(donor.Model)) return eared;
            refusal = CantAdd("they did not read back");
        }
        catch (ModelMaterialWriter.Refused ex) { refusal = CantAdd(ex.Message); }
        return null;
    }

    /// <summary>The ears' triangles of the game's hairstyle — every one with a corner on the fur or its skin — vertex data
    /// as it was, on materials of their own names.</summary>
    /// <param name="materials">The hairstyle's material names they drew with, each to its own name.</param>
    private static byte[] Cut(byte[] hair, ushort race, out Dictionary<string, string> materials)
    {
        var src = SecondSkinWriter.Parse(hair);
        var meshes = HatCompatSolve.ReadLod0Meshes(hair);
        // Every mesh listed: one without an entry would be drawn whole.
        var only = Enumerable.Range(0, src.MeshCount).ToDictionary(m => m, _ => new HashSet<ushort>());
        foreach (long key in HatCompatSolve.ReadEarGeometry(hair, src, meshes).Fur)
            only[(int)(key >> 32)].Add((ushort)(key & 0xFFFF));

        materials = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (mesh, _) in only.Where(m => m.Value.Count > 0))
        {
            string name = src.MatNames[BitConverter.ToUInt16(hair, src.MeshStart + mesh * 36 + 8)];
            materials[name] = HairMaterialPath.EarsName(name, race);
        }
        var layers = materials.Select(m => new SecondSkinLayer
        {
            MaterialName = m.Value,
            Geometry = [new ContentGeometry(hair, n => n == m.Key, DrawOnly: only)],
        }).ToList();
        return SecondSkinWriter.Build([], layers, null, out _);
    }

    /// <summary>Each material's copy, pointing at copies of its textures, and those. Null, with why, when the game's file of
    /// one can't be read.</summary>
    private static List<HairPortWriter.MaterialWrite>? Files(ushort race, int id, Dictionary<string, string> materials,
                                                             Func<string, byte[]?> readGame, out string refusal)
    {
        refusal = "";
        var files = new List<HairPortWriter.MaterialWrite>();
        var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, own) in materials)
        {
            string from = HairMaterialPath.GamePath(race, id, name) ?? name;
            if (HairMaterialPath.GamePath(race, id, own) is not { } to || !HairMaterialPath.IsEarsName(to)
                || readGame(from) is not { } mtrl || ShaderUpgradePlan.TexturePaths(mtrl) is not { } textures)
            {
                refusal = Unreadable(from);
                return null;
            }

            // The game's shared textures (chara/common) stay: nothing hair-sized, and the same for everyone.
            var retarget = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var texture in textures.Where(t => t.Length > 0 && !IsCommon(t)))
            {
                if (!copies.TryGetValue(texture, out var copy))
                {
                    if (readGame(texture) is not { } tex) { refusal = Unreadable(texture); return null; }
                    copies[texture] = copy = HairMaterialPath.EarsTexture(race, id, texture, copies.Values);
                    files.Add(new HairPortWriter.MaterialWrite(copy, null, tex));
                }
                retarget[texture] = copy;
            }
            if (retarget.Count > 0)
            {
                if (TextureLoader.RetargetTexturePaths(mtrl, retarget) is not { } rewritten) { refusal = Unreadable(from); return null; }
                mtrl = rewritten;
            }
            files.Add(new HairPortWriter.MaterialWrite(to, null, mtrl));
        }
        return files;
    }

    private static bool IsCommon(string path)
        => path.StartsWith("chara/common/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("common/", StringComparison.OrdinalIgnoreCase);

    private static string Unreadable(string path)
        => string.Format(ProteusLoc.Localize("HairPort.Refused.EarsUnreadable.Fmt",
            "{0}, which its ears need, could not be read from the game"), path);

    private static string CantAdd(string why)
        => string.Format(ProteusLoc.Localize("HairPort.Refused.EarsAppend.Fmt", "the game's ears could not be added to it: {0}"), why);
}
