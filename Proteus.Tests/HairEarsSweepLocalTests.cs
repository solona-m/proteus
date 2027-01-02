using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;
using Xunit.Abstractions;
using XivLiveMesh;

namespace Proteus.Tests;

/// <summary>
/// The ears of the game's own Miqo'te hairstyles, every one of them, taken and joined to real hair: they must draw
/// exactly as the game's do, in place, on bones the race has.
/// </summary>
public sealed class HairEarsSweepLocalTests(ITestOutputHelper o)
{
    /// <summary>A few kinds: a Miqo'te-folder style, whose Midlander hair hangs strands on the ear bones, and a
    /// shared-folder one, of each sex.</summary>
    [LocalDataFact(LocalData.GameData)]
    [Trait("Plan", "AC-miqote-ears-2")]
    [Trait("Plan", "AC-hair-ears-toggle-3")]
    public void Sample_ears_join_real_ports()
    {
        var game = HairPortLocalTests.Load();
        foreach (ushort race in new ushort[] { 701, 801 })
            foreach (int id in new[] { 108, 120 })
                Assert.True(Joins(game, race, id, Host(game, race, id)!), $"c{race:D4} h{id:D4}");
    }

    [LocalDataFact(LocalData.GameData)]
    [Trait("Plan", "AC-miqote-ears-2")]
    [Trait("Plan", "EDGE-miqote-ears-9")]
    [Trait("Plan", "EDGE-miqote-ears-18")]
    [Trait("Speed", "Slow")]
    public void Every_game_ear_joins_a_real_port()
    {
        var game = HairPortLocalTests.Load();
        int joined = 0, own = 0;
        var without = new List<string>();
        foreach (ushort race in new ushort[] { 701, 801 })
        {
            var fallback = Host(game, race, 101)!;
            for (int id = 1; id <= 400; id++)
            {
                if (game.File(HairPortPlan.HairPath(race, id)) == null) continue;
                var host = Host(game, race, id);
                if (host != null) own++;
                if (Joins(game, race, id, host ?? fallback)) joined++; else without.Add($"c{race:D4}h{id:D4}");
            }
        }
        o.WriteLine($"{joined} joined, {own} of them onto a port of their own number; no ears: {string.Join(", ", without)}");
        Assert.True(joined >= 200, $"only {joined}");
        Assert.True(without.Count <= 5, string.Join(", ", without));
    }

    /// <summary>Old hair (model version 5), as installed mods still ship it, takes the ears and keeps its own skinning.</summary>
    [LocalDataFact(LocalData.Mods, LocalData.GameData)]
    [Trait("Plan", "EDGE-miqote-ears-6")]
    [Trait("Plan", "EDGE-miqote-ears-5")]
    [Trait("Speed", "Slow")]
    public void Installed_old_hair_takes_the_ears()
    {
        var game = HairPortLocalTests.Load();
        var donor = HairEars.Take(801, 130, p => game.File(p), out _)!;
        int old = 0, shaped = 0, all = 0, compared = 0;
        var refused = new List<string>();
        foreach (var root in Directory.EnumerateDirectories(LocalData.Path(LocalData.Mods)))
        {
            if (HairPortPlan.ReadOwners(root) is not { } owners) continue;
            foreach (var rel in owners.SelectMany(w => w.Files)
                                      .Where(f => HairPortPlan.Parse(f.Key) is { } at && !HairPortBaker.HasEars(at.Race))
                                      .Select(f => f.Value).Distinct(StringComparer.OrdinalIgnoreCase)
                                      .Where((rel, i) => i < 3 || IsV5(root, rel)))
            {
                byte[] hair;
                try { hair = File.ReadAllBytes(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar))); }
                catch (IOException) { continue; }
                SecondSkinWriter.Source src;
                try { src = SecondSkinWriter.Parse(hair); } catch (Exception) { continue; }
                if (HairEars.DrawsEars(hair)) continue;
                all++;
                if (HairEars.AddTo(hair, donor, out var why) is not { } eared) { refused.Add($"{Path.GetFileName(root)}/{rel}: {why}"); continue; }
                if (ModelLodTrimmer.LodCount(hair) > 1) continue;
                bool v5 = BitConverter.ToUInt32(hair, 0) == SyntheticModel.V5;
                if (v5) old++;
                if (src.Shapes.Count > 0) shaped++;
                // Every old one compared vertex by vertex; of the rest, enough to see each kind.
                if (!v5 && compared++ >= 20) continue;
                Assert.Equal(ModelMeshAppendWriterTests.Skinning(hair), ModelMeshAppendWriterTests.Skinning(eared, 0, src.MeshCount));
                Assert.Equal(src.Shapes.Keys.Order(), SecondSkinWriter.Parse(eared).Shapes.Keys.Order());
                foreach (var shape in src.Shapes.Keys.Take(2))
                    Assert.Equal(ModelMaterialWriterTests.Drawn(hair, shape).Concat(ModelMaterialWriterTests.Drawn(donor.Model)).Order(StringComparer.Ordinal),
                                 ModelMaterialWriterTests.Drawn(eared, shape));
            }
        }
        o.WriteLine($"{all} hair models: {old} of version 5, {shaped} with shape keys, {refused.Count} refused\n{string.Join("\n", refused)}");
        Assert.True(old > 0, "no version 5 hair installed");
        Assert.True(refused.Count * 20 <= all, string.Join("\n", refused));
    }

    /// <summary>Whether the file is an old model, read from its first bytes alone: every one of those is tried.</summary>
    private static bool IsV5(string root, string rel)
    {
        try
        {
            using var file = File.OpenRead(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
            var version = new byte[4];
            return file.Read(version) == 4 && BitConverter.ToUInt32(version) == SyntheticModel.V5;
        }
        catch (IOException) { return false; }
    }

    /// <summary>The Midlander's own hairstyle of that number, bent onto the race; null when there is none to bend.</summary>
    private static byte[]? Host(HairPortLocalTests.Game game, ushort race, int id)
    {
        ushort from = race == 801 ? (ushort)201 : (ushort)101;
        return game.File(HairPortPlan.HairPath(from, id)) is not { } hair ? null
            : HairPortBaker.Prepare(hair, from, race, id, game.Pbd, game.ExtraBones(race, id), game.Head(from), game.Head(race), out _)?.Model;
    }

    /// <summary>Takes the ears and joins them to <paramref name="host"/>, checking both. False: the style has none.</summary>
    private static bool Joins(HairPortLocalTests.Game game, ushort race, int id, byte[] host)
    {
        string at = $"c{race:D4} h{id:D4}";
        var hair = game.File(HairPortPlan.HairPath(race, id))!;
        int fur = EarlessHair.DrawnFur(hair);
        Assert.Equal(fur > 0, HairEars.GameHas(race, id, p => game.File(p)));
        Assert.Equal(fur > 0, HairEars.DrawsEars(hair));
        if (fur == 0) return false;
        var donor = HairEars.Take(race, id, p => game.File(p), out var why);
        Assert.True(donor != null, $"{at}: {why}");
        Assert.All(donor!.Files, f => Assert.True(HairMaterialPath.IsEarsName(f.GamePath) && f.Bytes is { Length: > 0 }, f.GamePath));

        // Nothing but the ears, every one of their triangles drawn.
        var ears = SecondSkinWriter.Parse(donor.Model);
        Assert.Equal(fur, EarlessHair.DrawnFur(donor.Model));
        Assert.Equal(fur, Enumerable.Range(0, ears.MeshCount).Sum(m => (int)BitConverter.ToUInt32(donor.Model, ears.MeshStart + m * 36 + 4) / 3));

        // On bones the race's base skeleton has, and only the others given to the head.
        var have = HavokSkeleton.Read(game.File(OtherRaceWearer.BaseSkeletonPath(race))!)!.Names.ToHashSet();
        string Kept(string bone) => bone.StartsWith("j_ex_", StringComparison.Ordinal) || !have.Contains(bone) ? "j_kao" : bone;
        var vertices = Vertices(donor.Model, 0, b => b);
        Assert.All(ears.BoneNames, b => Assert.True(have.Contains(b), $"{at}: {b}"));
        var theirs = Vertices(hair, 0, Kept).ToHashSet();
        Assert.All(vertices, v => Assert.True(theirs.Contains(v), $"{at}: {v}"));

        // A hat's reading of the author's mask gains nothing harmful from them.
        Assert.Equal(0, HatCompatSolve.MeasureScalpTagging(donor.Model, game.Head(race), $"{race:D4}")!.Value.Harmful);

        var joined = HairEars.AddTo(host, donor, out why);
        Assert.True(joined != null, $"{at}: {why}");
        int first = SecondSkinWriter.Parse(joined!).MeshCount - ears.MeshCount;
        Assert.Equal(vertices, Vertices(joined!, first, b => b));
        Assert.Equal(ModelMeshAppendWriterTests.Skinning(host, 0, first), ModelMeshAppendWriterTests.Skinning(joined!, 0, first));
        Assert.NotNull(ModelPartReader.Read(joined!));

        // The ears are tagged for the switch, every part of them, and nothing of the hair is.
        var src = SecondSkinWriter.Parse(joined!);
        uint tag = 1u << Array.IndexOf(src.AttrNames, HairEarsSwitch.Attribute(race, id));
        for (int m = 0; m < src.MeshCount; m++)
        {
            int mo = src.MeshStart + m * 36;
            for (int s = 0; s < BitConverter.ToUInt16(joined!, mo + 12); s++)
                Assert.Equal(m >= first, (BitConverter.ToUInt32(joined!, src.SubmeshStart + (BitConverter.ToUInt16(joined!, mo + 10) + s) * 16 + 8) & tag) != 0);
        }
        return true;
    }

    /// <summary>Every vertex of the LOD0 meshes from <paramref name="from"/>: each element's raw bytes, the bones by name.</summary>
    private static List<string> Vertices(byte[] mdl, int from, Func<string, string> bone)
    {
        var src = SecondSkinWriter.Parse(mdl);
        int lod0 = BitConverter.ToUInt16(mdl, src.LodStart) + BitConverter.ToUInt16(mdl, src.LodStart + 2);
        var list = new List<string>();
        for (int m = from; m < lod0; m++)
        {
            int mo = src.MeshStart + m * 36;
            var table = src.BoneTables[BitConverter.ToUInt16(mdl, mo + 14)];
            var decl = src.Decls[m].OrderBy(e => e.Stream).ThenBy(e => e.Offset).ToList();
            int At(SecondSkinWriter.VElem e, int v) => src.Vb + (int)BitConverter.ToUInt32(mdl, mo + 20 + e.Stream * 4)
                                                     + v * mdl[mo + 32 + e.Stream] + e.Offset;
            var weight = decl.First(e => e.Usage == SecondSkinWriter.UseBlendWeight);
            for (int v = 0; v < BitConverter.ToUInt16(mdl, mo); v++)
            {
                var parts = decl.Select((e, i) =>
                {
                    int p = At(e, v);
                    if (e.Usage == SecondSkinWriter.UseBlendIndices)
                        return "bones " + string.Join(",", Enumerable.Range(0, 4).Where(k => mdl[At(weight, v) + k] != 0)
                                                                     .Select(k => bone(src.BoneNames[table[mdl[p + k]]])));
                    int end = i + 1 < decl.Count && decl[i + 1].Stream == e.Stream ? decl[i + 1].Offset : mdl[mo + 32 + e.Stream];
                    return $"{e.Usage}/{e.Type} {Convert.ToHexString(mdl, p, end - e.Offset)}";
                });
                list.Add(string.Join(" ", parts));
            }
        }
        return list;
    }
}
