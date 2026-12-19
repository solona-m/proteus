using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Proteus.Interop;
using Proteus.Services;
using Proteus.Services.OldBiboSkin;
using static Proteus.Services.OldBiboSkin.OldBiboSkinPlan;

namespace Proteus.Tests;

/// <summary>
/// Synthetic bodies, garments and mods for the old Bibo skin tests (plan old-bibo-skin): a flat 20×20 skin patch whose
/// Bibo uvs are a linear function of position, a "gen3" reading that sends them elsewhere on the sheet, and fakes of every
/// read the stage and the hop make, counting them.
/// </summary>
internal static class OldBiboSkinKit
{
    /// <summary>The classes that run the writer share one xunit collection: <see cref="OldBiboSkinWriter.BeforeReplace"/> is
    /// a static test hook, and a test that sets it must never fail another class's write running alongside.</summary>
    internal const string WritesCollection = "old Bibo skin writes";

    internal const string SkinB = "/mt_c0201b0001_b.mtrl";
    internal const string SkinBibo = "/mt_c0201b0001_bibo.mtrl";
    internal const string Cloth = "/mt_c0201e6109_top_a.mtrl";
    internal const string ModelPath = "chara/equipment/e6109/model/c0201e6109_top.mdl";
    internal const string ModelRel = "chara/equipment/e6109/model/c0201e6109_top.mdl";
    internal const string BPath = "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_b.mtrl";
    internal const string BiboPath = "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_bibo.mtrl";
    internal const string BodyTopPath = "chara/equipment/e0000/model/c0201e0000_top.mdl";

    internal static Vector2 BiboUv(float x, float y) => new(0.1f + x * 2f, 0.1f + y * 2f);

    /// <summary>The fake bibo → gen3 reading: somewhere else on the sheet for every point.</summary>
    internal static (float U, float V)? ToGen3(float u, float v, int side)
        => (OldBiboSkinFit.Wrap(0.95f - u * 0.5f), OldBiboSkinFit.Wrap(v * 0.5f + 0.4f));

    internal static Vector2 Gen3Uv(float x, float y)
    {
        var b = BiboUv(x, y);
        var g = ToGen3(b.X, b.Y, 0)!.Value;
        return new Vector2(g.U, g.V);
    }

    /// <summary>A flat n×n patch, <paramref name="size"/> metres across, at height <paramref name="z"/>.</summary>
    internal static SyntheticModel.SurfaceMesh Plane(string material, Func<float, float, Vector2> uv, int n = 20,
                                                     float size = 0.4f, float z = 0f, float x0 = 0f)
    {
        var pos = new List<Vector3>();
        var uvs = new List<Vector2>();
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                float x = x0 + size * i / (n - 1), y = size * j / (n - 1);
                pos.Add(new Vector3(x, y, z));
                uvs.Add(uv(x - x0, y));
            }
        var tris = new List<int>();
        for (int j = 0; j + 1 < n; j++)
            for (int i = 0; i + 1 < n; i++)
            {
                int a = j * n + i, b = a + 1, c = a + n, d = c + 1;
                tris.AddRange([a, b, c, b, d, c]);
            }
        return new SyntheticModel.SurfaceMesh(material, [.. pos], [.. pos.Select(_ => Vector3.UnitZ)], [.. uvs],
                                              [.. pos.Select(_ => ((string, float)[]?)[("j_sebo_c", 1f)])],
                                              [(0u, [.. tris])]);
    }

    /// <summary>A Bibo-layout body piece: its skin named <c>_bibo</c>.</summary>
    internal static byte[] Body() => SyntheticModel.BuildSurface([], Plane(SkinBibo, BiboUv));

    /// <summary>A garment whose skin (named <paramref name="skin"/>) sits on the body with <paramref name="uv"/>, and a cloth.</summary>
    internal static byte[] Garment(Func<float, float, Vector2> uv, string skin = SkinB, int n = 20)
        => SyntheticModel.BuildSurface([], Plane(skin, uv, n, z: 0.001f),
                                       Plane(Cloth, (x, y) => new Vector2(x, y), 4, 0.1f, 0.02f));

    internal static byte[] OldBiboGarment() => Garment(BiboUv);
    internal static byte[] Gen3Garment() => Garment(Gen3Uv);

    // ── mods on disk ───────────────────────────────────────────────────────

    internal sealed class Mods : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "proteus-oldbibo-" + Guid.NewGuid().ToString("N"));
        internal string ModsRoot => Path.Combine(Root, "mods");

        internal string Mod(string dir) => Path.Combine(ModsRoot, dir);

        /// <summary>A mod with <paramref name="files"/> (rel → bytes) and default-data redirects (game path → rel).</summary>
        internal string Add(string dir, IReadOnlyDictionary<string, byte[]> files, IReadOnlyDictionary<string, string> redirects,
                            string groupsJson = "[]")
        {
            var root = Mod(dir);
            Directory.CreateDirectory(root);
            foreach (var (rel, bytes) in files)
            {
                var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                System.IO.File.WriteAllBytes(full, bytes);
            }
            var entries = string.Join(",", redirects.Select(r => $"\"{r.Key}\":\"{r.Value}\""));
            System.IO.File.WriteAllText(Path.Combine(root, "meta.json"),
                "{\"FileVersion\":4,\"Name\":\"" + dir + "\",\"Groups\":" + groupsJson + ",\"DefaultData\":{\"Files\":{" + entries + "}}}");
            return root;
        }

        internal string File(string dir, string rel) => Path.Combine(Mod(dir), rel.Replace('/', Path.DirectorySeparatorChar));

        public void Dispose()
        {
            try { Directory.Delete(Root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>The standard scene: an old Bibo garment mod and a Bibo body mod serving both skin names and the body.</summary>
    internal static (Mods Mods, string Garment, string Body) Scene(byte[]? garment = null)
    {
        var m = new Mods();
        m.Add("Old Top", new Dictionary<string, byte[]> { [ModelRel] = garment ?? OldBiboGarment() },
              new Dictionary<string, string> { [ModelPath] = ModelRel });
        m.Add("Bibo", new Dictionary<string, byte[]>
              {
                  ["b.mtrl"] = [1, 2, 3], ["bibo.mtrl"] = [4, 5, 6], ["body_top.mdl"] = Body(),
              },
              new Dictionary<string, string> { [BPath] = "b.mtrl", [BiboPath] = "bibo.mtrl", [BodyTopPath] = "body_top.mdl" });
        return (m, m.File("Old Top", ModelRel), m.File("Bibo", "body_top.mdl"));
    }

    /// <summary>The hop's answers for <see cref="Scene"/>: Bibo serves both names and the body; the rest echoes.</summary>
    internal static FakeHop HopFor(Mods m) => new()
    {
        Answers =
        {
            [BPath] = m.File("Bibo", "b.mtrl"),
            [BiboPath] = m.File("Bibo", "bibo.mtrl"),
            [BodyTopPath] = m.File("Bibo", "body_top.mdl"),
        },
    };

    internal static OldBiboSkinStage.Inputs InputsFor(Mods m, string garmentFile)
        => new(m.ModsRoot, null, _ => false,
               new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
               {
                   [garmentFile] = new(StringComparer.OrdinalIgnoreCase) { ModelPath },
                   [m.File("Bibo", "bibo.mtrl")] = new(StringComparer.OrdinalIgnoreCase) { BiboPath },
                   [m.File("Bibo", "b.mtrl")] = new(StringComparer.OrdinalIgnoreCase) { BPath },
               },
               [new OldBiboSkinStage.WornSlot(ModelPath, garmentFile, "e6109", "top", false)]);

    // ── fakes ──────────────────────────────────────────────────────────────

    /// <summary>The hop's reads, counted. An unknown path echoes (not redirected).</summary>
    internal sealed class FakeHop : IHopIo
    {
        internal Dictionary<string, string?> Answers { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal HashSet<string> GameFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<Guid, string>? CollectionList { get; set; } = new() { [Player] = "Player" };
        internal Dictionary<(Guid, string), PenumbraBridge.SettingsRead> Settings { get; } = new();
        internal static readonly Guid Player = Guid.Parse("00000000-0000-0000-0000-000000000001");
        internal bool FailResolve { get; set; }

        internal int Resolves, SettingsReads, CollectionReads;

        public IReadOnlyDictionary<string, string?>? Resolve(IReadOnlyList<string> gamePaths)
        {
            Resolves++;
            if (FailResolve) return null;
            return gamePaths.ToDictionary(p => p, p => Answers.TryGetValue(p, out var a) ? a : p, StringComparer.OrdinalIgnoreCase);
        }

        public bool GameHas(string gamePath) => GameFiles.Contains(gamePath);

        public Dictionary<Guid, string>? Collections() { CollectionReads++; return CollectionList; }

        public Guid? PlayerCollection() => Player;

        public PenumbraBridge.SettingsRead ReadSettings(Guid collection, string modDirectory)
        {
            SettingsReads++;
            return Settings.TryGetValue((collection, modDirectory), out var s)
                ? s : new PenumbraBridge.SettingsRead(PenumbraBridge.SettingsReadKind.None, null);
        }

        internal static PenumbraBridge.SettingsRead On(params (string Group, string Option)[] options)
            => new(PenumbraBridge.SettingsReadKind.Ok, new PenumbraBridge.ModSettingsSnapshot(true, 0,
                options.GroupBy(o => o.Group).ToDictionary(g => g.Key, g => g.Select(o => o.Option).ToList()), false, false));

        internal static PenumbraBridge.SettingsRead Off()
            => new(PenumbraBridge.SettingsReadKind.Ok, new PenumbraBridge.ModSettingsSnapshot(false, 0, new(), false, false));

        internal static PenumbraBridge.SettingsRead Failed() => new(PenumbraBridge.SettingsReadKind.Failed, null);
    }

    /// <summary>The stage's worker reads: real files, counted model and map reads, an injectable converter.</summary>
    internal sealed class FakeIo : OldBiboSkinStage.IIo
    {
        private readonly OldBiboSkinFileIo real = new(null!);
        internal UVRemapService.UvConversion? Converter { get; set; } = OldBiboSkinKit.ToGen3;
        internal int ModelReads, MapLoads;

        public Stamp? Stat(string file) => real.Stat(file);
        public byte[]? Read(string file) { ModelReads++; return real.Read(file); }
        public bool Exists(string file) => real.Exists(file);
        public IReadOnlyList<PenumbraModMeta.Redirect>? Redirects(string modRoot) => real.Redirects(modRoot);
        public IReadOnlyList<GroupInfo>? Groups(string modRoot) => real.Groups(modRoot);
        public UVRemapService.UvConversion? ToGen3() { MapLoads++; return Converter; }
        public Stamp? MapStamp() => new Stamp(1, 1);
        public IEnumerable<string> SizeFiles(string bodyModRoot, string race) => real.SizeFiles(bodyModRoot, race);
    }

    internal static OldBiboSkinStage Stage(FakeIo io, FakeHop hop) => new(io, hop, f => f(), null);
}
