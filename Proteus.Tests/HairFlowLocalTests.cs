using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;
using Proteus.Services;
using Proteus.Services.HairFlow;
using Xunit;
using Xunit.Abstractions;

namespace Proteus.Tests;

/// <summary>Hair directions on the game's own hair and on installed hair mods. Only ever read.</summary>
public class HairFlowLocalTests(ITestOutputHelper o)
{
    /// <summary>Half the cores: these run beside other tests.</summary>
    private static readonly ParallelOptions Shared = new() { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };

    /// <summary>The stored directions are taken out before the seed is made, and only compared with afterwards.</summary>
    [LocalDataFact(LocalData.GameData)]
    [Trait("Plan", "AC-hair-flow-brush-3")]
    public void Seed_predicts_vanilla_directions_it_cannot_see()
    {
        var game = new Lumina.GameData(LocalData.Path(LocalData.GameData));
        var models = new List<byte[]>();
        foreach (var race in new[] { "0101", "0201", "0801", "1401", "1801" })
            for (int h = 1; h <= 300; h++)
                if ($"chara/human/c{race}/obj/hair/h{h:D4}/model/c{race}h{h:D4}_hir.mdl" is var path && game.FileExists(path))
                    models.Add(game.GetFile(path)!.Data);
        Assert.True(models.Count > 100, $"only {models.Count} hairs");

        var each = new ConcurrentBag<(long Points, long Right, double Aligned)>();
        Parallel.ForEach(models, Shared, mdl =>
        {
            var stored = SyntheticHair.Read(mdl).Data.Stored;
            var (_, data, seed) = SyntheticHair.Read(SyntheticHair.Stripped(mdl));
            Assert.Empty(data.MeshesWithElement);
            long points = 0, right = 0;
            double aligned = 0;
            for (int v = 0; v < seed.Length; v++)
            {
                Assert.Equal(1f, seed[v].Length(), 1e-3f);
                if (stored[v] == Vector3.Zero) continue;
                float d = Vector3.Dot(stored[v], seed[v]);
                points++;
                aligned += d;
                if (d > 0) right++;
            }
            each.Add((points, right, aligned));
        });
        double n = each.Sum(e => e.Points), sign = each.Sum(e => e.Right) / n, mean = each.Sum(e => e.Aligned) / n;
        o.WriteLine($"{models.Count} hairs, {n} points: right way round {sign:P1}, mean signed alignment {mean:F3}");
        Assert.True(sign >= 0.85, $"right sign on {sign:P1}");
        Assert.True(mean >= 0.63, $"mean alignment {mean:F3}");
    }

    [LocalDataFact(LocalData.Mods)]
    [Trait("Plan", "AC-hair-flow-brush-4")]
    public void Installed_modded_hair_gains_directions_and_reads_back()
    {
        var files = InstalledHair().OrderBy(f => f, StringComparer.Ordinal).ToList();
        // A spread of them, every time the same.
        int step = Math.Max(1, files.Count / 60);
        int added = 0, refused = 0, read = 0;
        Parallel.ForEach(files.Where((_, i) => i % step == 0), Shared, file =>
        {
            var before = File.ReadAllBytes(file);
            if (ModelPartReader.Read(before) is not { } was) return;
            var (_, data, seed) = SyntheticHair.Read(before);
            var all = Enumerable.Repeat(true, data.Count).ToArray();
            var after = HairFlowWriter.Write(before, data, data.Spans.Select(s => s.Mesh).ToHashSet(), all, seed, seed, out var report);
            System.Threading.Interlocked.Add(ref added, report.MeshesAdded);
            System.Threading.Interlocked.Add(ref refused, report.MeshesRefused);
            System.Threading.Interlocked.Increment(ref read);

            var now = ModelPartReader.Read(after)!;
            Assert.Equal(was.Positions, now.Positions);
            Assert.Equal(was.Normals, now.Normals);
            Assert.Equal(was.Wind, now.Wind);
            Assert.Equal(was.Parts.SelectMany(p => p.Triangles), now.Parts.SelectMany(p => p.Triangles));
            var back = HairFlowData.Read(after, now);
            Assert.Equal(data.Uv, back.Uv);
            AssertOtherElementsSame(before, after);
            if (report.MeshesRefused > 0) return;
            for (int v = 0; v < seed.Length; v++)
                if (Vector3.Distance(back.Stored[v], seed[v]) > 0.02f) Assert.Fail($"{file}: vertex {v} holds {back.Stored[v]}, not {seed[v]}");
        });
        o.WriteLine($"{read} of {files.Count} hairs: {added} meshes gained directions, {refused} refused");
        Assert.True(added > 0, "no hair without directions was among them");
    }

    /// <summary>The installed hair whose vertices fill the buffer most, without directions of its own.</summary>
    private static (string File, byte[] Mdl) Fullest()
    {
        var best = InstalledHair().Select(f => (File: f, Size: VertexBytes(f))).OrderByDescending(f => f.Size).ThenBy(f => f.File, StringComparer.Ordinal).First();
        return (best.File, File.ReadAllBytes(best.File));

        static uint VertexBytes(string file)
        {
            using var s = File.OpenRead(file);
            var head = new byte[44];
            return s.ReadAtLeast(head, 44, throwOnEndOfStream: false) == 44 ? BitConverter.ToUInt32(head, 40) : 0;
        }
    }

    [LocalDataFact(LocalData.Mods)]
    [Trait("Plan", "EDGE-hair-flow-brush-27")]
    public void Hair_near_the_buffer_limit()
    {
        var (file, mdl) = Fullest();
        var (parts, data, _) = SyntheticHair.Read(mdl);
        o.WriteLine($"{Path.GetFileName(file)}: {BitConverter.ToUInt32(mdl, 40)} bytes, {data.Count} vertices, {data.Spans.Count} meshes, directions on {data.MeshesWithElement.Count}");
        foreach (bool wind in new[] { false, true })
        {
            var answers = HairFlowMeshes.Judge(mdl, parts.MeshSpans, MeshVolumeSolve.IsHairMaterial, wind);
            o.WriteLine($"wind {wind}: {string.Join(", ", answers.OrderBy(a => a.Key).Select(a => a.Value))}");
            var solve = new MeshVolumeSolve(parts);
            solve.UseFlow(data, HairFlowMeshes.Judge(mdl, parts.MeshSpans, MeshVolumeSolve.IsHairMaterial, false));
            if (wind) { solve.PaintWind(new(0f, 1.5f, 0f), 1f, 1f, 1f); solve.EndStroke(wind: true); }
            solve.FlowFromUv();
            var written = MeshVolumeService.Inflate(mdl, solve);
            o.WriteLine($"  {written.Flow}, {BitConverter.ToUInt32(written.Model, 40)} bytes");
            Assert.True(BitConverter.ToUInt32(written.Model, 40) <= HairFlowWriter.MaxVertexBuffer);
            Assert.Equal(answers.Count(a => a.Value == HairFlowMeshes.Answer.NoRoom), written.Flow!.Value.MeshesRefused);
            var back = ModelPartReader.Read(written.Model)!;
            Assert.Equal(parts.Positions, back.Positions);
            Assert.Equal(answers.Where(a => a.Value == HairFlowMeshes.Answer.Combable).Select(a => a.Key).Order(),
                         HairFlowData.Read(written.Model, back).MeshesWithElement.Order());
        }
    }

    /// <summary>Prints what opening the tool and one smoothing dab cost on the fullest hair: what the thread and the dabs a
    /// frame were chosen by.</summary>
    [LocalDataFact(LocalData.Mods)]
    [Trait("Plan", "EDGE-hair-flow-brush-28")]
    public void Opening_and_smoothing_the_densest_hair_is_measured()
    {
        var mdl = Fullest().Mdl;
        var parts = ModelPartReader.Read(mdl)!;
        double Median(Action a) => Enumerable.Range(0, 5).Select(_ =>
        {
            var w = System.Diagnostics.Stopwatch.StartNew();
            a();
            return w.Elapsed.TotalMilliseconds;
        }).Order().ElementAt(2);

        HairFlowData data = null!;
        var solve = new MeshVolumeSolve(parts);
        o.WriteLine($"{parts.Positions.Length / 3} vertices. Reading {Median(() => data = HairFlowData.Read(mdl, parts)):F0} ms");
        var answers = HairFlowMeshes.Judge(mdl, parts.MeshSpans, MeshVolumeSolve.IsHairMaterial, false);
        o.WriteLine($"Judging {Median(() => HairFlowMeshes.Judge(mdl, parts.MeshSpans, MeshVolumeSolve.IsHairMaterial, false)):F0} ms");
        o.WriteLine($"Taking them up {Median(() => new MeshVolumeSolve(parts).UseFlow(data, answers)) - Median(() => new MeshVolumeSolve(parts)):F0} ms");
        solve.UseFlow(data, answers);
        var centre = HairFlowData.Vectors(parts.Positions)[solve.Spans[0].BaseVertex];
        foreach (float radius in new[] { 0.015f, 0.05f, 0.3f })
        {
            int reached = 0;
            double smooth = Median(() => reached = solve.SmoothFlow(centre, radius, 0.5f));
            double comb = Median(() => solve.CombFlow(centre, radius, -Vector3.UnitY, Vector3.UnitZ, 0.1f));
            o.WriteLine($"{radius * 1000:F0} mm, {reached} points: a smoothing dab {smooth:F1} ms, a combing one {comb:F1} ms");
        }
    }

    /// <summary>Every element but the direction holds the same bytes for every vertex: colours and skinning included.</summary>
    private static void AssertOtherElementsSame(byte[] before, byte[] after)
    {
        var (was, now) = (SecondSkinWriter.Parse(before), SecondSkinWriter.Parse(after));
        int end = Math.Min(was.Lod0MeshIndex + was.Lod0MeshCount, was.MeshCount);
        for (int m = was.Lod0MeshIndex; m < end; m++)
        {
            int mo = was.MeshStart + m * 36, count = BitConverter.ToUInt16(before, mo);
            foreach (var e in was.Decls[m].Where(e => !HairFlowData.IsFlow(e)))
            {
                var f = now.Decls[m].Single(x => (x.Usage, x.UsageIndex, x.Stream, x.Type) == (e.Usage, e.UsageIndex, e.Stream, e.Type));
                int size = e.Type switch { 0 or 5 or 6 or 8 or 9 or 13 or 16 => 4, 1 or 7 or 10 or 14 or 17 => 8, 2 => 12, _ => 16 };
                int a = was.Vb + BitConverter.ToInt32(before, mo + 20 + e.Stream * 4) + e.Offset;
                int b = now.Vb + BitConverter.ToInt32(after, mo + 20 + e.Stream * 4) + f.Offset;
                for (int k = 0; k < count; k++)
                    if (!before.AsSpan(a + k * before[mo + 32 + e.Stream], size).SequenceEqual(after.AsSpan(b + k * after[mo + 32 + e.Stream], size)))
                        Assert.Fail($"mesh {m} usage {e.Usage}.{e.UsageIndex} vertex {k} changed");
            }
        }
    }

    /// <summary>
    /// A tool, not a check: a .pmp in the temp folder holding one worn hair three ways, for looking at in game. Without
    /// directions, with the ones guessed from its UVs, and with those turned a quarter turn: the control, which has to look
    /// different or the comparison shows nothing.
    /// </summary>
    [LocalDataFact(LocalData.FlowHair, LocalData.FlowMaterial)]
    [Trait("Suite", "Diagnostic")]
    [Trait("Speed", "Slow")]
    public void Build_seed_comparison_pack()
    {
        string file = LocalData.Path(LocalData.FlowHair), leaf = Path.GetFileName(file);
        string race = leaf[..5], hair = leaf[5..10];
        string gamePath = $"chara/human/{race}/obj/hair/{hair}/model/{leaf}";

        var author = File.ReadAllBytes(file);
        var stores = SyntheticHair.Read(author).Data.MeshesWithElement;
        var shipped = stores.Count > 0 ? SyntheticHair.Stripped(author) : author;
        var (parts, data, seed) = SyntheticHair.Read(shipped);
        var normals = HairFlowData.Vectors(parts.Normals);
        var hairMeshes = parts.Parts.Where(p => p.Material.Contains("_hir", StringComparison.OrdinalIgnoreCase)).Select(p => p.Mesh).ToHashSet();
        byte[] With(Vector3[] directions)
        {
            var mdl = HairFlowWriter.Write(shipped, data, hairMeshes, Enumerable.Repeat(true, data.Count).ToArray(), directions, directions, out var report);
            o.WriteLine(report.ToString());
            Assert.Equal(0, report.MeshesRefused);
            Assert.True(report.MeshesAdded > 0);
            return mdl;
        }
        List<(string Name, string Entry, byte[] Mdl)> options =
        [
            ("As shipped", "shipped.mdl", shipped),
            ("Directions added", "added.mdl", With(seed)),
            ("Directions turned 90 degrees", "turned.mdl", With(seed.Select((s, v) => Vector3.Cross(normals[v], s)).ToArray())),
        ];
        if (stores.Count > 0) options.Add(("Author's directions", "author.mdl", author));

        var material = Darkened(File.ReadAllBytes(LocalData.Path(LocalData.FlowMaterial)), 0.25f);
        var materials = parts.Parts.Select(p => p.Material.TrimStart('/')).Distinct(StringComparer.OrdinalIgnoreCase)
                             .Select(m => $"chara/human/{race}/obj/hair/{hair}/material/v0001/{m}").ToList();
        // Glossy all over, whatever the author's mask says: red is specular, green roughness, alpha occlusion.
        string mask = Proteus.Services.Matcap.MatcapMaterial.ReadHeader(material)!.TextureOf(0x8A4E82B6)!;
        var files = materials.ToDictionary(m => m, _ => "dark.mtrl");
        files[mask] = "glossy.tex";
        string name = $"QA hair flow {hair} {DateTime.Now:MMdd-HHmm}", pmp = Path.Combine(Path.GetTempPath(), name + ".pmp");
        using (var zip = ZipFile.Open(pmp, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("meta.json").Open()))
                w.Write(JsonSerializer.Serialize(new
                {
                    FileVersion = 4, Name = name, Author = "Proteus QA", Description = "Test pack, safe to delete.",
                    DefaultData = new { Files = files },
                    Groups = new[]
                    {
                        new
                        {
                            Type = "Single", Name = "Directions", DefaultSettings = 0,
                            Options = options.Select(x => new { x.Name, Files = new Dictionary<string, string> { [gamePath] = x.Entry } }),
                        },
                    },
                }));
            using (var s = zip.CreateEntry("dark.mtrl").Open()) s.Write(material);
            using (var s = zip.CreateEntry("glossy.tex").Open()) s.Write(Solid(r: 255, g: 50, b: 128, a: 255));
            foreach (var x in options)
                using (var s = zip.CreateEntry(x.Entry).Open()) s.Write(x.Mdl);
        }
        o.WriteLine($"stored directions on {stores.Count} of {data.Spans.Count} meshes; {hairMeshes.Count} hair meshes, {data.Count} vertices");
        o.WriteLine(pmp);
    }

    /// <summary>A hair.shpk material with its base colour (<c>g_DiffuseColor</c>) set to one grey.</summary>
    private static byte[] Darkened(byte[] mtrl, float grey)
    {
        Assert.Equal("hair.shpk", CharacterShaderUpgrade.ShaderOf(mtrl));
        int table = BitConverter.ToUInt16(mtrl, 6), strings = BitConverter.ToUInt16(mtrl, 8);
        int at = 16 + 4 * (mtrl[12] + mtrl[13] + mtrl[14]) + strings + mtrl[15] + table;
        int keys = BitConverter.ToUInt16(mtrl, at + 2), constants = BitConverter.ToUInt16(mtrl, at + 4), samplers = BitConverter.ToUInt16(mtrl, at + 6);
        int first = at + 12 + keys * 8, values = first + constants * 8 + samplers * 12;
        int colour = Enumerable.Range(0, constants).Select(i => first + i * 8).First(c => BitConverter.ToUInt32(mtrl, c) == 0x2C2A34DD);
        for (int i = 0; i < 3; i++)
            BitConverter.TryWriteBytes(mtrl.AsSpan(values + BitConverter.ToUInt16(mtrl, colour + 4) + i * 4), grey);
        return mtrl;
    }

    /// <summary>A 16x16 uncompressed .tex of one colour.</summary>
    private static byte[] Solid(byte r, byte g, byte b, byte a)
    {
        var tex = new byte[80 + 16 * 16 * 4];
        BitConverter.TryWriteBytes(tex.AsSpan(0), 0x00800000u);   // 2D
        BitConverter.TryWriteBytes(tex.AsSpan(4), 0x1450u);       // B8G8R8A8
        BitConverter.TryWriteBytes(tex.AsSpan(8), (ushort)16);
        BitConverter.TryWriteBytes(tex.AsSpan(10), (ushort)16);
        BitConverter.TryWriteBytes(tex.AsSpan(12), (ushort)1);
        tex[14] = 1;                                              // one mip
        tex[15] = 1;
        BitConverter.TryWriteBytes(tex.AsSpan(28), 80u);          // where it starts
        for (int i = 80; i < tex.Length; i += 4) (tex[i], tex[i + 1], tex[i + 2], tex[i + 3]) = (b, g, r, a);
        return tex;
    }

    private static IEnumerable<string> InstalledHair()
        => Directory.EnumerateFiles(LocalData.Path(LocalData.Mods), "*_hir.mdl",
                                    new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });
}
