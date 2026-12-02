extern alias RefitCli;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Dalamud.Plugin.Services;
using NSubstitute;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.GlbFixtures;
using GlbDefaultFiles = RefitCli::Proteus.Refit.Glb.GlbDefaultFiles;
using GlbLimits = RefitCli::Proteus.Refit.Glb.GlbLimits;
using GlbSceneWriter = RefitCli::Proteus.Refit.Glb.GlbSceneWriter;

namespace Proteus.Tests;

/// <summary>
/// <c>Proteus.Refit --glb</c>: one pack as one self-contained .glb for solona.art (plan glb-export). The command
/// contract, the variant chosen, the pack-only guarantee, privacy and the resource bounds, on synthetic packs.
/// </summary>
public sealed partial class GlbExportTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "proteus-glb-tests-" + Guid.NewGuid().ToString("N"));

    public GlbExportTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* temp */ }
    }

    private string Out(string name = "out.glb") => Path.Combine(dir, name);

    private string Pack(GlbPackBuilder b, string name = "pack.pmp") => b.Write(Path.Combine(dir, name));

    private static readonly Dictionary<int, Row> RedRow = new() { [0] = new Row(new Vector3(1, 0, 0)) };

    /// <summary>A coloured top: flat normal, all-pair-1-A index map, row 0 red.</summary>
    private static GlbPackBuilder Coloured()
        => Basic(Material(rows: RedRow), FlatNormal(), Flat(4, 4, 0, 255, 0));

    private static string[] Lines(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    // [AC-glb-export-1]
    [Fact]
    public void Glb_WritesSelfContainedGlb_ExitZero_SilentStdout()
    {
        var r = Run(Pack(Coloured()), Out());
        Assert.Equal(0, r.Code);
        Assert.Equal("", r.Stdout);
        var glb = r.Glb;
        Assert.True(glb.Primitives.Any());
        Assert.DoesNotContain("uri", glb.Keys());
        var model = SharpGLTF.Schema2.ModelRoot.ParseGLB(File.ReadAllBytes(r.Out));
        Assert.NotEmpty(model.LogicalMeshes);
    }

    // [AC-glb-export-1] [AC-glb-export-2]
    [Fact]
    public void Glb_RealExe_ExitCodeAndStdout()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "Proteus.Refit.exe");
        Assert.True(File.Exists(exe), $"{exe} is missing: build Proteus.Tests, which builds and copies the CLI");
        (int Code, byte[] Stdout) Spawn(string pack, string output)
        {
            var start = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (var a in new[] { "--glb", pack, "--out", output }) start.ArgumentList.Add(a);
            using var p = Process.Start(start)!;
            using var mem = new MemoryStream();
            var copy = p.StandardOutput.BaseStream.CopyToAsync(mem);
            _ = p.StandardError.ReadToEndAsync();
            Assert.True(p.WaitForExit(120_000));
            copy.Wait();
            return (p.ExitCode, mem.ToArray());
        }

        var ok = Spawn(Pack(Coloured()), Out());
        Assert.Equal(0, ok.Code);
        Assert.Empty(ok.Stdout);
        Assert.True(File.Exists(Out()));

        var refused = Spawn(Pack(new GlbPackBuilder().File("chara/human/c0201/obj/body/b0001/model/c0201b0001_top.mdl",
                                                          Model(Quad("/mt_c0201b0001_a.mtrl"))), "body.pmp"), Out("no.glb"));
        Assert.Equal(2, refused.Code);
        Assert.Equal("{\"why\":\"no-garment\"}\n"u8.ToArray(), refused.Stdout);
    }

    public static TheoryData<string> Kinds => new() { "usage", "not-a-pack", "no-garment", "race-not-covered", "no-geometry" };

    // [AC-glb-export-2]
    [Theory]
    [MemberData(nameof(Kinds))]
    public void Glb_Refusal_PrintsOneKindLine_NoFile(string kind)
    {
        var output = Out(kind + ".glb");
        var r = kind switch
        {
            "usage" => Run(Pack(Coloured()), output, "--race", "x"),
            "not-a-pack" => Run(Path.Combine(dir, "missing.pmp"), output),
            "no-garment" => Run(Pack(new GlbPackBuilder().File("chara/x/y.tex", Flat(4, 4, 1, 2, 3))), output),
            "race-not-covered" => Run(Pack(Coloured()), output, "--race", "c1501"),
            _ => Run(Pack(Basic(Material()).File(TopModel, Model(Quad(TopMaterial) with
                     { Positions = [Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero] }))), output),
        };
        Assert.Equal(2, r.Code);
        Assert.EndsWith("\n", r.Stdout);
        var lines = Lines(r.Stdout);
        Assert.Single(lines);
        using var doc = JsonDocument.Parse(lines[0]);
        Assert.Equal(kind, doc.RootElement.GetProperty("why").GetString());
        Assert.Single(doc.RootElement.EnumerateObject());
        if (kind == "usage") Assert.Contains("Proteus.Refit --glb", r.Stderr);
        else Assert.Equal("refused: " + kind, r.Stderr.Trim());
        Assert.False(File.Exists(output));
    }

    // [AC-glb-export-3]
    [Fact]
    public void Glb_DefaultOptions_PicksDefaultModel()
    {
        var pack = new GlbPackBuilder().File(TopMaterialPath, Material());
        pack.Entries["a.mdl"] = Model(Quad(TopMaterial, x: 0));
        pack.Entries["b.mdl"] = Model(Quad(TopMaterial, x: 10));
        pack.Group("{\"Type\":\"Single\",\"Name\":\"Size\",\"DefaultSettings\":0,\"Options\":["
                 + "{\"Name\":\"A\",\"Files\":{" + GlbPackBuilder.Q(TopModel) + ":\"a.mdl\"}},"
                 + "{\"Name\":\"B\",\"Files\":{" + GlbPackBuilder.Q(TopModel) + ":\"b.mdl\"}}]}");
        var r = Run(Pack(pack), Out());
        Assert.Equal(0, r.Code);
        Assert.All(r.Glb.Triangles(), t => Assert.True(t.A.X < 5 && t.B.X < 5 && t.C.X < 5));
    }

    // [AC-glb-export-3]
    [Fact]
    public void Glb_Race_PrefersC0201_ElseLowest_ElseFlag()
    {
        GlbPackBuilder Races(params (string Race, float X)[] races)
        {
            var b = new GlbPackBuilder().File(TopMaterialPath, Material());
            foreach (var (race, x) in races)
                b.File($"chara/equipment/e9001/model/c{race}e9001_top.mdl", Model(Quad(TopMaterial, x)));
            return b;
        }
        float MinX(Result r) => r.Glb.Triangles().Min(t => t.A.X);

        var both = Pack(Races(("0101", 10), ("0201", 0)), "both.pmp");
        Assert.Equal(0f, MinX(Run(both, Out("a.glb"))));
        Assert.Equal(10f, MinX(Run(both, Out("b.glb"), "--race", "c0101")));
        var noMid = Pack(Races(("0401", 20), ("0101", 10)), "nomid.pmp");
        Assert.Equal(10f, MinX(Run(noMid, Out("c.glb"))));
    }

    // [AC-glb-export-5]
    [Fact]
    public void Glb_MissingMaterial_FlatFallback()
    {
        var r = Run(Pack(new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)))), Out());
        Assert.Equal(0, r.Code);
        var m = Assert.Single(r.Glb.Materials);
        var pbr = m.GetProperty("pbrMetallicRoughness");
        Assert.False(pbr.TryGetProperty("baseColorTexture", out _));
        Assert.Equal(0.6f, pbr.GetProperty("baseColorFactor")[0].GetSingle(), 3);
        Assert.Equal(0, r.Glb.ImageCount);
    }

    // [AC-glb-export-5] [EDGE-glb-export-9]
    [Fact]
    public void Glb_BodySkin_Mannequin()
    {
        string[] skins = ["/mt_c0201b0001_a.mtrl", "/mt_c0201b0001_bibo.mtrl", "/mt_c0201b0001_rue_skin.mtrl"];
        var skinShpk = "/mt_c0201e9001_top_b.mtrl";
        GlbPackBuilder Skins(bool garment)
        {
            var meshes = skins.Select((s, i) => Quad(s, i)).Append(Quad(skinShpk, 5)).ToList();
            if (garment) meshes.Add(Quad(TopMaterial, 20));
            var pack = new GlbPackBuilder()
                .File(TopModel, Model([.. meshes]))
                .File("chara/equipment/e9001/material/v0001/mt_c0201e9001_top_b.mtrl", Material("skin.shpk"))
                .File(NormalTex, FlatNormal()).File(IndexTex, Flat(4, 4, 0, 255, 0));
            foreach (var s in skins)
                pack.File("chara/human/c0201/obj/body/b0001/material/v0001" + s, Material());
            return pack;
        }
        var r = Run(Pack(Skins(garment: true)), Out());
        Assert.Equal(0, r.Code);
        Assert.Equal(0, r.Glb.ImageCount);   // the garment's material isn't shipped; no skin texture is embedded
        Assert.Equal(5, r.Glb.TriangleCount / 2);
        var mannequin = r.Glb.Primitives.Where(p => IsMannequin(r.Glb.Materials[p.GetProperty("material").GetInt32()]));
        Assert.Equal(8, mannequin.Sum(p => r.Glb.Indices(p).Length / 3));

        // Skin alone is a body, never published.
        var skinOnly = Run(Pack(Skins(garment: false), "skin.pmp"), Out("skin.glb"));
        Assert.Equal("{\"why\":\"no-geometry\"}\n", skinOnly.Stdout);
    }

    // [AC-glb-export-7]
    [Fact]
    public void Glb_BindPoseOnly_AttributeAndExtensionWhitelist()
    {
        var skinned = Quad(TopMaterial) with { Weights = [[("j_kosi", 1f)], [("j_sebo_a", 0.5f), ("j_kosi", 0.5f)], null, null] };
        var r = Run(Pack(Basic(Material(rows: RedRow, threshold: 0.5f), FlatNormal(), Flat(4, 4, 0, 255, 0))
                         .File(TopModel, Model(skinned))), Out());
        Assert.Equal(0, r.Code);
        var root = r.Glb.Root;
        foreach (var key in new[] { "skins", "animations", "cameras" }) Assert.False(root.TryGetProperty(key, out _), key);
        Assert.DoesNotContain("targets", r.Glb.Keys());
        Assert.All(r.Glb.Primitives, p => Assert.Subset(new HashSet<string> { "POSITION", "NORMAL", "TEXCOORD_0" },
                                                         p.GetProperty("attributes").EnumerateObject().Select(a => a.Name).ToHashSet()));
        var allowed = new HashSet<string> { "KHR_texture_transform", "KHR_materials_emissive_strength", "KHR_mesh_quantization", "EXT_texture_webp" };
        if (root.TryGetProperty("extensionsRequired", out var required))   // [AC-kan-41-glb-dye-masks-1]
            Assert.DoesNotContain("SOLONA_dye", required.EnumerateArray().Select(e => e.GetString()));
        allowed.Add("SOLONA_dye");   // a root extension, in extensionsUsed only (KAN-41)
        foreach (var key in new[] { "extensionsUsed", "extensionsRequired" })
            if (root.TryGetProperty(key, out var used))
                Assert.Subset(allowed, used.EnumerateArray().Select(e => e.GetString()!).ToHashSet());
    }

    // [AC-glb-export-8]
    [Fact]
    public void Glb_NoNamesNoExtras_NeutralGenerator()
    {
        var r = Run(Pack(Coloured()), Out());
        var keys = r.Glb.Keys().ToList();
        Assert.DoesNotContain("name", keys);
        Assert.DoesNotContain("extras", keys);
        Assert.DoesNotContain("copyright", keys);
        Assert.Equal(GlbSceneWriter.Generator, r.Glb.Root.GetProperty("asset").GetProperty("generator").GetString());
        Assert.Equal("solona.art glb", GlbSceneWriter.Generator);
    }

    // [AC-glb-export-9]
    [Fact]
    public void Glb_UnexpectedError_ExitOne_NoPartialFile()
    {
        var output = Out();
        File.WriteAllBytes(output, [1, 2, 3]);
        var r = Run(Pack(Coloured()), output,
                    GlbLimits.Default with { SceneFault = () => new NullReferenceException("evil\u001b[31m\u202Etext\u2028x\u0085y") });
        Assert.Equal(1, r.Code);
        Assert.Equal("", r.Stdout);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(output));
        Assert.Equal(["out.glb", "pack.pmp"], Directory.GetFiles(dir).Select(f => Path.GetFileName(f)!).Order().ToArray());
        foreach (char c in "\u001b\u202E\u2028\u0085") Assert.DoesNotContain(c, r.Stderr);
        Assert.Contains("evil?[31m?text?x?y", r.Stderr);
        Assert.Equal("a\nb", RefitCli::Proteus.Refit.Glb.GlbCommand.Sanitize("a\nb"));
        Assert.Equal("a\nb?c", RefitCli::Proteus.Refit.Glb.GlbCommand.Sanitize("a\r\nb\rc"));
    }

    // [EDGE-glb-export-1]
    [Theory]
    [InlineData("missing")]
    [InlineData("text")]
    [InlineData("no-meta")]
    [InlineData("../evil")]
    [InlineData("C:/x")]
    [InlineData("/abs")]
    public void Glb_NotAPack_Refused(string kind)
    {
        string path = Path.Combine(dir, "p.pmp");
        switch (kind)
        {
            case "missing": break;
            case "text": File.WriteAllText(path, "not a zip"); break;
            case "no-meta":
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) GlbPackBuilder.Put(zip, "x.txt", [1]);
                break;
            default:
                Coloured().Write(path, zip => GlbPackBuilder.Put(zip, kind, [1]));
                break;
        }
        var r = Run(path, Out());
        Assert.Equal(2, r.Code);
        Assert.Equal("{\"why\":\"not-a-pack\"}\n", r.Stdout);
    }

    // [EDGE-glb-export-2]
    [Fact]
    public void Glb_DirectoryPack_Refused()
    {
        var mod = Path.Combine(dir, "installed");
        var b = Coloured();
        foreach (var (name, bytes) in b.Entries)
        {
            var p = Path.Combine(mod, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, bytes);
        }
        File.WriteAllText(Path.Combine(mod, "meta.json"), b.MetaJson());
        var r = Run(mod, Out());
        Assert.Equal(2, r.Code);
        Assert.Equal("{\"why\":\"not-a-pack\"}\n", r.Stdout);
    }

    // [EDGE-glb-export-3]
    [Theory]
    [InlineData("body")]
    [InlineData("hair")]
    [InlineData("multi-off")]
    [InlineData("swap")]
    [InlineData("retexture")]
    [InlineData("smallclothes-body")]
    public void Glb_NoGarment_Refused(string kind)
    {
        var b = new GlbPackBuilder();
        switch (kind)
        {
            case "body": b.File("chara/human/c0201/obj/body/b0001/model/c0201b0001_top.mdl", Model(Quad("/mt_c0201b0001_a.mtrl"))); break;
            case "hair": b.File("chara/human/c0201/obj/hair/h0001/model/c0201h0001_hir.mdl", Model(Quad("/mt_c0201h0001_hir_a.mtrl"))); break;
            case "multi-off":
                b.Entries["a.mdl"] = Model(Quad(TopMaterial));
                b.Group("{\"Type\":\"Multi\",\"Name\":\"Install\",\"DefaultSettings\":0,\"Options\":[{\"Name\":\"Top\",\"Files\":{"
                      + GlbPackBuilder.Q(TopModel) + ":\"a.mdl\"}}]}");
                break;
            case "swap":
                b.Group("{\"Type\":\"Single\",\"Name\":\"S\",\"DefaultSettings\":0,\"Options\":[{\"Name\":\"A\",\"FileSwaps\":{"
                      + GlbPackBuilder.Q(TopModel) + ":\"chara/equipment/e0001/model/c0201e0001_top.mdl\"}}]}");
                break;
            case "smallclothes-body":
                b.File("chara/equipment/e0000/model/c0201e0000_top.mdl", Model(Quad("/mt_c0201b0001_bibo.mtrl"), Quad("/mt_c0201e0000_top_a.mtrl", 2)));
                break;
            default: b.File(TopMaterialPath, Material()).File(NormalTex, FlatNormal()); break;
        }
        var r = Run(Pack(b), Out());
        Assert.Equal(2, r.Code);
        Assert.Equal("{\"why\":\"no-garment\"}\n", r.Stdout);
    }

    // [EDGE-glb-export-4]
    [Fact]
    public void Glb_RaceNotCovered_Refused()
    {
        var r = Run(Pack(Coloured()), Out(), "--race", "c1501");
        Assert.Equal(2, r.Code);
        Assert.Equal("{\"why\":\"race-not-covered\"}\n", r.Stdout);
    }

    // [EDGE-glb-export-5]
    [Theory]
    [InlineData("no-out")]
    [InlineData("--race", "0201")]
    [InlineData("--race", "c9901")]
    [InlineData("--race", "c0899")]
    [InlineData("--race", "c0104")]
    [InlineData("--max-texture", "0")]
    [InlineData("--max-texture", "9000")]
    [InlineData("--max-texture", "big")]
    [InlineData("same")]
    [InlineData("positional")]
    [InlineData("--slot", "_top")]
    public void Glb_UsageErrors_JsonUsageOnce(params string[] bad)
    {
        var pack = Pack(Coloured());
        string[] args = bad[0] switch
        {
            "no-out" => ["--glb", pack],
            "same" => ["--glb", pack, "--out", pack],
            "positional" => ["--glb", pack, "--out", Out(), "stray"],
            _ => ["--glb", pack, "--out", Out(), .. bad],
        };
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = RefitCli::Proteus.Refit.Program.Dispatch(args, stdout, stderr);
        Assert.Equal(2, code);
        Assert.Equal("{\"why\":\"usage\"}\n", stdout.ToString());
        Assert.Contains("Proteus.Refit --glb", stderr.ToString());
        Assert.False(File.Exists(Out()));
    }

    // [EDGE-glb-export-6]
    [Theory]
    [InlineData("coincident")]
    [InlineData("imc-hidden")]
    [InlineData("nan")]
    [InlineData("garbage")]
    [InlineData("pube-only")]
    public void Glb_NoGeometry_Refused(string kind)
    {
        var b = new GlbPackBuilder().File(TopMaterialPath, Material());
        switch (kind)
        {
            case "coincident":
                b.File(TopModel, Model(Quad(TopMaterial) with { Positions = [Vector3.One, Vector3.One, Vector3.One, Vector3.One] }));
                break;
            case "imc-hidden":
                b.File(TopModel, Model(["atr_tv_a"], Quad(TopMaterial, mask: 1)));
                b.Group(ImcGroup(defaultMask: 0));
                break;
            case "nan":
                b.File(TopModel, Model(Quad(TopMaterial) with { Positions = [new(float.NaN, 0, 0), new(float.NaN, 1, 0), new(1, float.NaN, 0), new(0, 1, float.NaN)] }));
                break;
            case "garbage": b.File(TopModel, Enumerable.Range(0, 300).Select(i => (byte)(i * 31)).ToArray()); break;
            default: b.File(TopModel, Model(Quad("/mt_c0201b0001_bibopube.mtrl"))); break;
        }
        var output = Path.Combine(dir, "sub", "out.glb");
        var r = Run(Pack(b), output);
        Assert.Equal(2, r.Code);
        Assert.Equal("{\"why\":\"no-geometry\"}\n", r.Stdout);
        Assert.False(Directory.Exists(Path.Combine(dir, "sub")));
    }

    /// <summary>An Imc group for the top's item (e9001 Body), default entry mask <paramref name="defaultMask"/>.</summary>
    private static string ImcGroup(int defaultMask, int materialId = 1)
        => "{\"Type\":\"Imc\",\"Name\":\"Parts\",\"DefaultSettings\":0,\"Identifier\":{\"ObjectType\":\"Equipment\","
         + "\"PrimaryId\":9001,\"Variant\":1,\"EquipSlot\":\"Body\"},\"DefaultEntry\":{\"MaterialId\":" + materialId
         + ",\"DecalId\":0,\"VfxId\":0,\"MaterialAnimationId\":0,\"AttributeMask\":" + defaultMask + ",\"SoundId\":0},"
         + "\"Options\":[{\"Name\":\"Hide A\",\"AttributeMask\":1}]}";

    // [EDGE-glb-export-7]
    [Fact]
    public void Glb_TextureNotShipped_ChannelOmitted()
    {
        var r = Run(Pack(Basic(Material(normal: "chara/common/texture/x_n.tex", rows: RedRow), index: Flat(4, 4, 0, 255, 0))), Out());
        Assert.Equal(0, r.Code);
        var m = Assert.Single(r.Glb.Materials);
        Assert.False(m.TryGetProperty("normalTexture", out _));
    }

    // [EDGE-glb-export-8]
    [Theory]
    [InlineData("truncated-mtrl")]
    [InlineData("bogus-format")]
    [InlineData("8192")]
    [InlineData("65535")]
    public void Glb_MalformedMtrlOrTex_Fallback(string kind)
    {
        var normal = FlatNormal();
        byte[] material = Material(rows: RedRow);
        switch (kind)
        {
            case "truncated-mtrl": material = material[..40]; break;
            case "bogus-format": normal = (byte[])normal.Clone(); BitConverter.TryWriteBytes(normal.AsSpan(4), 0x7777u); break;
            default:
                normal = (byte[])normal.Clone();
                ushort side = ushort.Parse(kind);
                BitConverter.TryWriteBytes(normal.AsSpan(8), side); BitConverter.TryWriteBytes(normal.AsSpan(10), side);
                break;
        }
        var r = Run(Pack(Basic(material, normal, Flat(4, 4, 0, 255, 0))), Out());
        Assert.Equal(0, r.Code);
        var m = Assert.Single(r.Glb.Materials);
        Assert.False(m.TryGetProperty("normalTexture", out _));
        if (kind == "truncated-mtrl")
            Assert.Equal(0.6f, m.GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor")[0].GetSingle(), 3);
    }

    // [EDGE-glb-export-17]
    [Fact]
    public void GlbDefaultFiles_MatchesPenumbraPrecedence_V4()
    {
        string F(string entry) => "{\"p/x.tex\":" + GlbPackBuilder.Q(entry) + ",\"p/" + entry + ".tex\":" + GlbPackBuilder.Q(entry) + "}";
        var b = new GlbPackBuilder();
        b.DefaultFiles["p/x.tex"] = "default";
        b.DefaultFiles["p/default.tex"] = "default";
        b.Group("{\"Type\":\"Single\",\"Name\":\"Clamp\",\"Priority\":0,\"DefaultSettings\":7,\"Options\":["
              + "{\"Name\":\"a\",\"Files\":" + F("clampA") + "},{\"Name\":\"b\",\"Files\":" + F("clampB") + "}]}");
        b.Group("{\"Type\":\"Multi\",\"Name\":\"Multi\",\"Priority\":0,\"DefaultSettings\":5,\"Options\":["
              + "{\"Name\":\"m0\",\"Priority\":1,\"Files\":" + F("m0") + "},{\"Name\":\"m1\",\"Files\":" + F("m1") + "},"
              + "{\"Name\":\"m2\",\"Priority\":3,\"Files\":" + F("m2") + "}]}");
        b.Group("{\"Type\":\"Single\",\"Name\":\"Tie\",\"Priority\":0,\"DefaultSettings\":0,\"Options\":[{\"Name\":\"t\",\"Files\":" + F("tie") + "}]}");
        b.Group("{\"Type\":\"Single\",\"Name\":\"High\",\"Priority\":5,\"DefaultSettings\":0,\"Options\":[{\"Name\":\"h\","
              + "\"FileSwaps\":{\"p/swapped.tex\":\"chara/x.tex\"}}]}");
        b.Group("{\"Type\":\"Single\",\"Name\":\"Low\",\"Priority\":-1,\"DefaultSettings\":0,\"Options\":[{\"Name\":\"l\","
              + "\"Files\":{\"p/swapped.tex\":\"low\"}}]}");
        var pack = Pack(b);

        // The default ticks, read off the meta independently of production code.
        using var meta = JsonDocument.Parse(b.MetaJson());
        var ticked = new Dictionary<string, IReadOnlyCollection<string>>();
        foreach (var g in meta.RootElement.GetProperty("Groups").EnumerateArray())
        {
            var opts = g.GetProperty("Options").EnumerateArray().Select(o => o.GetProperty("Name").GetString()!).ToList();
            ulong ds = g.GetProperty("DefaultSettings").GetUInt64();
            ticked[g.GetProperty("Name").GetString()!] = g.GetProperty("Type").GetString() == "Single"
                ? [opts[(int)Math.Min(ds, (ulong)opts.Count - 1)]]
                : opts.Where((_, i) => (ds & (1ul << i)) != 0).ToList();
        }
        var folder = Path.Combine(dir, "extracted");
        ZipFile.ExtractToDirectory(pack, folder);

        var map = GlbDefaultFiles.Resolve(PenumbraPackage.Read(pack));
        foreach (var path in new[] { "p/x.tex", "p/default.tex", "p/clampB.tex", "p/m0.tex", "p/m2.tex", "p/m1.tex", "p/tie.tex" })
            Assert.Equal(PenumbraPrecedence.Winner(folder, path, ticked), map.EntryOf(path));
        Assert.Equal("chara/x.tex", PenumbraPrecedence.Winner(folder, "p/swapped.tex", ticked));
        Assert.Null(map.EntryOf("p/swapped.tex"));
        Assert.True(map.Files.ContainsKey("p/swapped.tex"));
    }

    // [EDGE-glb-export-17]
    [Fact]
    public void GlbDefaultFiles_V3AndCombining_ExplicitAsserts()
    {
        var v3 = Path.Combine(dir, "v3.pmp");
        using (var zip = ZipFile.Open(v3, ZipArchiveMode.Create))
        {
            GlbPackBuilder.Put(zip, "meta.json", Encoding.UTF8.GetBytes("{\"FileVersion\":3,\"Name\":\"n\"}"));
            GlbPackBuilder.Put(zip, "default_mod.json", Encoding.UTF8.GetBytes("{\"Files\":{\"p/a.tex\":\"d\"}}"));
            GlbPackBuilder.Put(zip, "group_001_g.json", Encoding.UTF8.GetBytes(
                "{\"Type\":\"Single\",\"Name\":\"G\",\"DefaultSettings\":1,\"Options\":[{\"Name\":\"0\",\"Files\":{\"p/a.tex\":\"o0\"}},{\"Name\":\"1\",\"Files\":{\"p/a.tex\":\"o1\"}}]}"));
        }
        var twin = new GlbPackBuilder();
        twin.DefaultFiles["p/a.tex"] = "d";
        twin.Group("{\"Type\":\"Single\",\"Name\":\"G\",\"DefaultSettings\":1,\"Options\":[{\"Name\":\"0\",\"Files\":{\"p/a.tex\":\"o0\"}},{\"Name\":\"1\",\"Files\":{\"p/a.tex\":\"o1\"}}]}");
        twin.Group("{\"Type\":\"Combining\",\"Name\":\"C\",\"DefaultSettings\":1,\"Options\":[{\"Name\":\"c\"}],"
                 + "\"Containers\":[{},{\"Files\":{\"p/c.tex\":\"combined\"}}]}");
        var v3Map = GlbDefaultFiles.Resolve(PenumbraPackage.Read(v3));
        var v4Map = GlbDefaultFiles.Resolve(PenumbraPackage.Read(Pack(twin)));
        Assert.Equal("o1", v3Map.EntryOf("p/a.tex"));
        Assert.Equal(v3Map.EntryOf("p/a.tex"), v4Map.EntryOf("p/a.tex"));
        Assert.Null(v4Map.EntryOf("p/c.tex"));
    }

    // [EDGE-glb-export-18]
    [Fact]
    public void Glb_SlotsAcrossRaces_FallbackIncluded()
    {
        var b = Coloured().File("chara/equipment/e9001/model/c0101e9001_sho.mdl", Model(Quad(TopMaterial, 10)));
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        Assert.Equal(4, r.Glb.TriangleCount);
    }

    // [EDGE-glb-export-19]
    [Fact]
    public void Glb_SharedMaterial_OneMaterialOneImageSet()
    {
        var b = Coloured().File("chara/equipment/e9001/model/c0201e9001_dwn.mdl", Model(Quad(TopMaterial, 10)));
        var r = Run(Pack(b), Out());
        Assert.Single(r.Glb.Materials);
        int images = r.Glb.ImageCount;
        var single = Run(Pack(Coloured(), "one.pmp"), Out("one.glb")).Glb.ImageCount;
        Assert.Equal(single, images);
    }

    // [EDGE-glb-export-20]
    [Theory]
    [InlineData(3, 3)]
    [InlineData(0, 1)]
    [InlineData(5, 1)]
    [InlineData(-1, 2)]
    public void Glb_MaterialFolder_ImcThenLowestShipped(int materialId, int expectedFolder)
    {
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial))).File(NormalTex, FlatNormal())
                                    .File(IndexTex, Flat(4, 4, 0, 255, 0));
        int[] folders = materialId < 0 ? [2, 4] : [1, 3];
        foreach (int v in folders)
            b.File($"chara/equipment/e9001/material/v{v:D4}/mt_c0201e9001_top_a.mtrl",
                   Material(rows: new Dictionary<int, Row> { [0] = new Row(new Vector3(v / 10f, 0, 0)) }));
        if (materialId >= 0)
            b.DefaultManipulations = "[{\"Type\":\"Imc\",\"Manipulation\":{\"Entry\":{\"MaterialId\":" + materialId
                + ",\"DecalId\":0,\"VfxId\":0,\"MaterialAnimationId\":0,\"AttributeMask\":1023,\"SoundId\":0},"
                + "\"ObjectType\":\"Equipment\",\"PrimaryId\":9001,\"SecondaryId\":0,\"Variant\":1,\"EquipSlot\":\"Body\",\"BodySlot\":\"Unknown\"}}]";
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        var img = r.Glb.TextureOf(r.Glb.Materials[0], "pbrMetallicRoughness", "baseColorTexture")!;
        Assert.InRange(img.Data[0], GlbMaterialSrgb(expectedFolder / 10f) - 2, GlbMaterialSrgb(expectedFolder / 10f) + 2);
    }

    private static int GlbMaterialSrgb(float linear) => RefitCli::Proteus.Refit.Glb.GlbMaterialBaker.ToSrgb8((float)(Half)linear);

    // [EDGE-glb-export-21]
    [Fact]
    public void Glb_ImcHiddenPart_Omitted_NoEditShowsAll()
    {
        GlbPackBuilder Parts(bool imc)
        {
            var b = new GlbPackBuilder().File(TopMaterialPath, Material())
                .File(TopModel, Model(["atr_tv_a", "atr_tv_b"], Quad(TopMaterial, 0, mask: 1), Quad(TopMaterial, 10, mask: 2)));
            if (imc) b.Group(ImcGroup(defaultMask: 2));
            return b;
        }
        var hidden = Run(Pack(Parts(true), "imc.pmp"), Out("imc.glb"));
        Assert.Equal(0, hidden.Code);
        Assert.All(hidden.Glb.Triangles(), t => Assert.True(t.A.X >= 10));
        var all = Run(Pack(Parts(false), "plain.pmp"), Out("plain.glb"));
        Assert.Equal(4, all.Glb.TriangleCount);
    }

    // [EDGE-glb-export-22]
    [Fact]
    public void Glb_Winding_FollowsAuthoredNormals()
    {
        var r = Run(Pack(Coloured().File(TopModel, Model(Quad(TopMaterial, flipNormals: true)))), Out());
        Assert.Equal(0, r.Code);
        var glb = r.Glb;
        var p = glb.Primitives.Single();
        var pos = glb.Positions(p);
        var nrm = glb.Normals(p);
        var idx = glb.Indices(p);
        int agree = 0;
        for (int i = 0; i < idx.Length; i += 3)
        {
            var face = Vector3.Cross(pos[idx[i + 1]] - pos[idx[i]], pos[idx[i + 2]] - pos[idx[i]]);
            if (Vector3.Dot(face, nrm[idx[i]] + nrm[idx[i + 1]] + nrm[idx[i + 2]]) > 0) agree++;
        }
        Assert.True(agree * 100 > idx.Length / 3 * 99);
        Assert.All(nrm, n => Assert.True(n.Z < 0));
    }

    // [EDGE-glb-export-23]
    [Fact]
    public void Glb_OutFile_UntouchedOnRefusal_ReplacedOnSuccess_FolderAtWriteOnly()
    {
        var output = Out();
        File.WriteAllBytes(output, [9, 9]);
        Assert.Equal(2, Run(Pack(Coloured()), output, "--race", "c1501").Code);
        Assert.Equal([9, 9], File.ReadAllBytes(output));
        Assert.Equal(0, Run(Pack(Coloured(), "b.pmp"), output).Code);
        Assert.Equal("glTF"u8.ToArray(), File.ReadAllBytes(output)[..4]);

        var nested = Path.Combine(dir, "new", "deeper", "out.glb");
        Assert.Equal(2, Run(Pack(Coloured(), "c.pmp"), nested, "--race", "c1501").Code);
        Assert.False(Directory.Exists(Path.Combine(dir, "new")));
        Assert.Equal(0, Run(Pack(Coloured(), "d.pmp"), nested).Code);
        Assert.True(File.Exists(nested));
    }

    // [EDGE-glb-export-24]
    [Fact]
    public void Glb_Privacy_NoPackStringsAnywhere()
    {
        const string secret = "Zqxwvu";
        var folder = Path.Combine(dir, "Folder" + secret + "Name");
        Directory.CreateDirectory(folder);
        var b = Coloured();
        b.Name = "Name" + secret;
        b.Author = "Author" + secret;
        b.Group("{\"Type\":\"Single\",\"Name\":\"Group" + secret + "\",\"DefaultSettings\":0,\"Options\":[{\"Name\":\"Option" + secret + "\"}]}");
        var moved = new GlbPackBuilder { Name = b.Name, Author = b.Author };
        moved.Groups.AddRange(b.Groups);
        foreach (var (game, entry) in b.DefaultFiles) moved.File(game, b.Entries[entry], "Entry" + secret + "/" + Path.GetFileName(entry));
        var pack = moved.Write(Path.Combine(folder, "Pack" + secret + ".pmp"));

        var ok = Run(pack, Path.Combine(folder, "out.glb"));
        Assert.Equal(0, ok.Code);
        var bytes = File.ReadAllBytes(ok.Out);
        foreach (var needle in new[] { secret, "e9001", "mtrl", "chara/" })
        {
            Assert.DoesNotContain(needle, Encoding.UTF8.GetString(bytes), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(needle, Encoding.Unicode.GetString(bytes), StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain(secret, ok.Stdout);

        var refused = Run(pack, Path.Combine(folder, "no.glb"), "--race", "c1501");
        Assert.DoesNotContain(secret, refused.Stdout);
        Assert.DoesNotContain(secret, refused.Stderr);
        var bad = Path.Combine(folder, "Bad" + secret + ".pmp");
        File.WriteAllText(bad, "x");
        var notPack = Run(bad, Path.Combine(folder, "no2.glb"));
        Assert.DoesNotContain(secret, notPack.Stdout + notPack.Stderr);
    }

    // [EDGE-glb-export-25]
    [Fact]
    public void Glb_Deterministic_SameBytes()
    {
        var pack = Pack(Coloured().File("chara/equipment/e9001/model/c0201e9001_dwn.mdl", Model(Quad(TopMaterial, 3))));
        var a = Run(pack, Out("a.glb"));
        var b = Run(pack, Out("b.glb"));
        Assert.Equal(File.ReadAllBytes(a.Out), File.ReadAllBytes(b.Out));
    }

    // [EDGE-glb-export-26]
    [Theory]
    [InlineData("../outside.mtrl")]
    [InlineData("C:/x.mtrl")]
    public void Glb_UnsafeManifestValue_TreatedAsMissing(string value)
    {
        var sentinel = Path.GetFullPath(Path.Combine(dir, "outside.mtrl"));
        File.WriteAllBytes(sentinel, Material(rows: new Dictionary<int, Row> { [0] = new Row(new Vector3(0, 0, 1)) }));
        var b = new GlbPackBuilder().File(TopModel, Model(Quad(TopMaterial)));
        b.DefaultFiles[TopMaterialPath] = value;
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        var m = Assert.Single(r.Glb.Materials);
        Assert.Equal(0.6f, m.GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor")[2].GetSingle(), 3);
    }

    // [EDGE-glb-export-27]
    [Fact]
    public void Glb_InflatingEntry_StopsAtCap()
    {
        var read = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var big = FlatNormal(64, 64);
        var limits = GlbLimits.Default with { MaxEntryBytes = 4096, BytesRead = (n, b) => read[n] = b };
        var r = Run(Pack(Basic(Material(rows: RedRow), big, Flat(4, 4, 0, 255, 0))), Out(), limits);
        Assert.Equal(0, r.Code);
        Assert.False(r.Glb.Materials[0].TryGetProperty("normalTexture", out _));
        Assert.False(read.ContainsKey(NormalTex), "an entry declaring more than the cap is never opened");

        // An entry whose declared size lies: patch the central directory's uncompressed size to 1 KiB.
        var path = Pack(Basic(Material(rows: RedRow), big, Flat(4, 4, 0, 255, 0)), "lying.pmp");
        LieAboutSize(path, NormalTex, 1024);
        read.Clear();
        var lying = Run(path, Out("lying.glb"), limits);
        // The inflater stops at the declared size (or the cap), never at what the entry really inflates to.
        Assert.Equal(0, lying.Code);
        Assert.True(read.TryGetValue(NormalTex, out var n) && n <= 4097, $"read {n} bytes");
    }

    /// <summary>Rewrite <paramref name="entry"/>'s uncompressed size in the local header and central directory.</summary>
    private static void LieAboutSize(string zipPath, string entry, uint size)
    {
        var b = File.ReadAllBytes(zipPath);
        var name = Encoding.UTF8.GetBytes(entry);
        for (int i = 0; i + 46 < b.Length; i++)
        {
            uint sig = BitConverter.ToUInt32(b, i);
            if (sig == 0x04034b50 && b.AsSpan(i + 30, Math.Min(name.Length, b.Length - i - 30)).SequenceEqual(name))
                BitConverter.TryWriteBytes(b.AsSpan(i + 22), size);
            else if (sig == 0x02014b50 && b.AsSpan(i + 46, Math.Min(name.Length, b.Length - i - 46)).SequenceEqual(name))
                BitConverter.TryWriteBytes(b.AsSpan(i + 24), size);
        }
        File.WriteAllBytes(zipPath, b);
    }

    // [EDGE-glb-export-28]
    [Fact]
    public void Glb_V5Model_Read_MeshWithoutUv_Dropped()
    {
        var v5 = SyntheticModel.Build([], [new SyntheticModel.Mesh(TopMaterial, new SyntheticModel.Sub(0))], SyntheticModel.V5);
        var r = Run(Pack(Coloured().File(TopModel, v5)), Out());
        Assert.Equal(0, r.Code);
        Assert.True(r.Glb.TriangleCount > 0);

        // Two meshes; the second's uv0 declaration turned into an unknown usage: that mesh is left out.
        var two = Model(Quad(TopMaterial, 0), Quad("/mt_c0201e9001_top_b.mtrl", 10));
        two[0x44 + 17 * 8 + 4 * 8 + 3] = 0x0F;
        var noUv = Run(Pack(Coloured().File(TopModel, two), "nouv.pmp"), Out("nouv.glb"));
        Assert.Equal(0, noUv.Code);
        Assert.All(noUv.Glb.Triangles(), t => Assert.True(t.A.X < 5));
    }

    // [EDGE-glb-export-29]
    [Fact]
    public void Glb_GameDataTouched_ExitOne()
    {
        var output = Out();
        var r = Run(Pack(Coloured()), output, GlbLimits.Default with { TouchGameData = true });
        Assert.Equal(1, r.Code);
        Assert.False(File.Exists(output));
    }

    // [EDGE-glb-export-29]
    [Fact]
    public void Glb_NeverCallsDataManager()
    {
        var r = Run(Pack(Coloured()), Out());
        Assert.Equal(0, r.Code);   // a recorded game-data call would have made it 1
    }

    // [EDGE-glb-export-30]
    [Fact]
    public void Glb_GenitalPieces_Omitted_ClothKept()
    {
        var (model, capTriangles, clothTriangles) = SyntheticGlbBody.LegsWithMergedPenis(cap: true);
        var (plain, _, _) = SyntheticGlbBody.LegsWithMergedPenis(cap: false);
        GlbPackBuilder Legs(byte[] m) => new GlbPackBuilder()
            .File("chara/equipment/e9001/model/c0201e9001_dwn.mdl", m)
            .File("chara/equipment/e0001/material/v0001/mt_c0201e0001_pouch.mtrl", Material(normal: null, index: null));

        var with = Run(Pack(Legs(model), "with.pmp"), Out("with.glb"));
        var without = Run(Pack(Legs(model), "without.pmp"), Out("without.glb"), GlbLimits.Default with { SkipGenitalRule = true });
        var noCap = Run(Pack(Legs(plain), "plain.pmp"), Out("plain.glb"));
        Assert.Equal(0, with.Code);
        Assert.Equal(0, without.Code);
        Assert.Equal(without.Glb.TriangleCount - capTriangles, with.Glb.TriangleCount);
        Assert.Equal(noCap.Glb.TriangleCount, with.Glb.TriangleCount);
        Assert.Equal(clothTriangles, ClothTriangles(with.Glb));
        Assert.Equal(clothTriangles, ClothTriangles(without.Glb));

        // Unskinned (no bones but n_root): nothing is removed by the genital rule.
        var (rigless, _, _) = SyntheticGlbBody.LegsWithMergedPenis(cap: true, skinned: false);
        var r = Run(Pack(Legs(rigless), "rigless.pmp"), Out("rigless.glb"));
        Assert.Equal(without.Glb.TriangleCount, r.Glb.TriangleCount);
    }

    /// <summary>Triangles drawn on materials other than the mannequin.</summary>
    private static int ClothTriangles(GlbFile glb)
        => glb.Primitives.Where(p => !IsMannequin(glb.Materials[p.GetProperty("material").GetInt32()]))
                         .Sum(p => glb.Indices(p).Length / 3);

    /// <summary>Whether a glTF material is the mannequin (its base factor's red is the flesh tone's).</summary>
    internal static bool IsMannequin(JsonElement m)
        => Math.Abs(BaseFactor(m) - RefitCli::Proteus.Refit.Glb.BakedMaterial.Mannequin.BaseFactor.X) < 1e-3
           && !m.TryGetProperty("normalTexture", out _);

    /// <summary>A material's base colour factor's red, glTF's default 1 when the toolkit left it out.</summary>
    internal static float BaseFactor(JsonElement m)
        => m.TryGetProperty("pbrMetallicRoughness", out var pbr) && pbr.TryGetProperty("baseColorFactor", out var f)
            ? f[0].GetSingle() : 1f;

    // [EDGE-glb-export-31]
    [Fact]
    public void Glb_BodyNamespace_DefaultDeny()
    {
        string[] omitted = ["/mt_c0201b0001_bibopube.mtrl", "/mt_c0201b0001_piercings.mtrl", "/mt_c0201b0001_benis.mtrl", "/mt_c0201b0001_mystery.mtrl"];
        string[] mannequin = ["/mt_c0201b0001_NAILS_long.mtrl", "/mt_c0201b0001_finger.mtrl", "/mt_c0201b0001_neolithe_undies.mtrl", "/mt_c0201b0001_rue_skin.mtrl"];
        var meshes = omitted.Concat(mannequin).Select((m, i) => Quad(m, i * 2)).Append(Quad("/mt_c0201e0000_top_a.mtrl", 40)).ToArray();
        var b = new GlbPackBuilder().File(TopModel, Model(meshes))
            .File("chara/equipment/e0000/material/v0001/mt_c0201e0000_top_a.mtrl", Material(rows: RedRow))
            .File(NormalTex, FlatNormal()).File(IndexTex, Flat(4, 4, 0, 255, 0));
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        var xs = r.Glb.Triangles().Select(t => MathF.Min(t.A.X, MathF.Min(t.B.X, t.C.X))).Distinct().Order().ToList();
        Assert.Equal([8f, 10f, 12f, 14f, 40f], xs);
        Assert.Equal(2, r.Glb.Materials.Length);
    }

    // [EDGE-glb-export-32]
    [Fact]
    public void Glb_ResourceCaps()
    {
        var big = Run(Pack(Coloured(), "m.pmp"), Out("m.glb"), GlbLimits.Default with { MaxManifestBytes = 64 });
        Assert.Equal("{\"why\":\"not-a-pack\"}\n", big.Stdout);

        var many = Coloured();
        for (int i = 0; i < 6; i++) many.Entries[$"pad/{i}.bin"] = [1];
        var count = Run(Pack(many, "n.pmp"), Out("n.glb"), GlbLimits.Default with { MaxEntries = 8 });
        Assert.Equal("{\"why\":\"not-a-pack\"}\n", count.Stdout);

        // Two models on two materials; one material allowed: the second in sorted order falls back.
        var two = Coloured()
            .File("chara/equipment/e9002/model/c0201e9002_dwn.mdl", Model(Quad("/mt_c0201e9002_top_a.mtrl", 10)))
            .File("chara/equipment/e9002/material/v0001/mt_c0201e9002_top_a.mtrl", Material(rows: RedRow));
        var capped = Run(Pack(two, "t.pmp"), Out("t.glb"), GlbLimits.Default with { MaxMaterials = 1 });
        Assert.Equal(0, capped.Code);
        Assert.Contains(capped.Glb.Materials, m => Math.Abs(BaseFactor(m) - 0.6f) < 1e-3);

        var pixels = Run(Pack(Coloured(), "p.pmp"), Out("p.glb"), GlbLimits.Default with { MaxDecodedPixels = 4 });
        Assert.Equal(0, pixels.Code);
        Assert.Equal(0, pixels.Glb.ImageCount);
    }

    // [EDGE-glb-export-33]
    [Theory]
    [InlineData(typeof(IndexOutOfRangeException))]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(InvalidDataException))]
    [InlineData(typeof(EndOfStreamException))]
    [InlineData(typeof(OverflowException))]
    [InlineData(typeof(FormatException))]
    [InlineData(typeof(InvalidOperationException))]
    public void Glb_ParseExceptions_Contained(Type type)
    {
        var b = Coloured().File("chara/equipment/e9001/model/c0201e9001_dwn.mdl", Model(Quad(TopMaterial, 10)));
        var pack = Pack(b);
        Exception Make() => (Exception)Activator.CreateInstance(type)!;
        var model = Run(pack, Out("m.glb"), GlbLimits.Default with { ModelFault = i => i == 0 ? Make() : null });
        var material = Run(pack, Out("t.glb"), GlbLimits.Default with { MaterialFault = _ => Make() });
        if (type == typeof(InvalidOperationException))
        {
            Assert.Equal(1, model.Code);
            Assert.Equal(1, material.Code);
            return;
        }
        Assert.Equal(0, model.Code);
        Assert.Equal(2, model.Glb.TriangleCount);
        Assert.Equal(0, material.Code);
        Assert.Equal(0.6f, material.Glb.Materials[0].GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor")[0].GetSingle(), 3);
    }

    // [EDGE-glb-export-34]
    [Fact]
    public void Glb_GeometryHygiene()
    {
        var mesh = new SyntheticModel.SurfaceMesh(TopMaterial,
            [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0), new(2, 0, 0), new(2, 0, 0), new(5, 0, 0), new(6, 0, 0), new(6, 1, 0)],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.Zero, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [new(0, 0), new(1, 0), new(1, 1), new(0, 1), new(0, 0), new(0, 0), new(float.NaN, 0), new(1, 0), new(1, 1)],
            [null, null, null, null, null, null, null, null, null],
            [(0u, [0, 1, 2, 0, 2, 3, 4, 5, 3, 6, 7, 8])]);
        var r = Run(Pack(Coloured().File(TopModel, Model(mesh))), Out());
        Assert.Equal(0, r.Code);
        Assert.Equal(2, r.Glb.TriangleCount);
        var p = r.Glb.Primitives.Single();
        var pos = r.Glb.Positions(p);
        var nrm = r.Glb.Normals(p);
        int matched = 0;
        for (int i = 0; i < pos.Length; i++)
            if (Vector3.Distance(pos[i], new Vector3(1, 1, 0)) <= GlbFile.PositionTolerance)
            {
                matched++;
                Assert.True(Vector3.Distance(Vector3.UnitZ, nrm[i]) < 1e-4f);
            }
        Assert.True(matched > 0, "the rebuilt-normal corner at (1,1,0) wasn't found");
    }

    // [EDGE-glb-export-37]
    [Fact]
    public void Glb_ManifestNaming()
    {
        // v3 group files with odd names, a tie on 003 and an unnumbered one; each ships the top at its own X, so the
        // winner the export draws tells the group order apart.
        var v3 = Path.Combine(dir, "named.pmp");
        string[] groups = ["group_001_a?.json", "group_002_b!.json", "group_003_c.json", "group_003_d.json", "group_x.json"];
        using (var zip = ZipFile.Open(v3, ZipArchiveMode.Create))
        {
            GlbPackBuilder.Put(zip, "meta.json", Encoding.UTF8.GetBytes("{\"FileVersion\":3,\"Name\":\"n\"}"));
            GlbPackBuilder.Put(zip, "default_mod.json", Encoding.UTF8.GetBytes("{\"Files\":{" + GlbPackBuilder.Q(TopMaterialPath) + ":\"m.mtrl\"}}"));
            GlbPackBuilder.Put(zip, "m.mtrl", Material());
            for (int i = 0; i < groups.Length; i++)
            {
                GlbPackBuilder.Put(zip, groups[i], Encoding.UTF8.GetBytes("{\"Type\":\"Single\",\"Name\":\"g" + i
                    + "\",\"Priority\":0,\"DefaultSettings\":0,\"Options\":[{\"Name\":\"o\",\"Files\":{" + GlbPackBuilder.Q(TopModel) + ":\"" + i + ".mdl\"}}]}"));
                GlbPackBuilder.Put(zip, i + ".mdl", Model(Quad(TopMaterial, x: i * 10)));
            }
            GlbPackBuilder.Put(zip, "group_004_arr.json", Encoding.UTF8.GetBytes("[]"));
        }
        var original = PenumbraPackage.Read(v3);
        Assert.Equal(5, original.Groups.Count);   // the array group is skipped, as Penumbra skips it

        var r = Run(v3, Out());
        Assert.Equal(0, r.Code);
        var winner = GlbDefaultFiles.Resolve(original).EntryOf(TopModel)!;
        float expectedX = int.Parse(winner[..winner.IndexOf('.')]) * 10;
        Assert.All(r.Glb.Triangles(), t => Assert.True(MathF.Abs(MathF.Min(t.A.X, MathF.Min(t.B.X, t.C.X)) - expectedX) <= GlbFile.PositionTolerance));

        // The exporter's own manifest read gives the groups PenumbraPackage.Read gives, name and index alike.
        using (var zip = ZipFile.OpenRead(v3))
        {
            var manifests = zip.Entries.Where(e => !e.FullName.Contains('/') && e.FullName.EndsWith(".json", StringComparison.Ordinal))
                                       .ToDictionary(e => e.FullName, e => { using var st = e.Open(); using var m = new MemoryStream(); st.CopyTo(m); return m.ToArray(); });
            var mine = PenumbraPackage.ReadManifests("pack.pmp", manifests, new Dictionary<string, long>());
            Assert.Equal(original.Groups.Select(g => (g.Name, g.Index)), mine.Groups.Select(g => (g.Name, g.Index)));
        }

        var cased = Path.Combine(dir, "cased.pmp");
        Coloured().Write(cased, zip => GlbPackBuilder.Put(zip, "META.JSON", Encoding.UTF8.GetBytes("{}")));
        Assert.Equal("{\"why\":\"not-a-pack\"}\n", Run(cased, Out("c.glb")).Stdout);

        // Duplicate keys, in meta.json and inside an option's Files: an export or not-a-pack, never exit 1.
        foreach (var (name, json) in new[]
                 {
                     ("dup.pmp", Coloured().MetaJson().Replace("\"Name\":", "\"Name\":\"x\",\"Name\":")),
                     ("dupfiles.pmp", Coloured().Group("{\"Type\":\"Single\",\"Name\":\"G\",\"DefaultSettings\":0,\"Options\":[{\"Name\":\"o\",\"Files\":{\"p/a.tex\":\"a\",\"p/a.tex\":\"b\"}}]}").MetaJson()),
                 })
        {
            var path = Path.Combine(dir, name);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                GlbPackBuilder.Put(zip, "meta.json", Encoding.UTF8.GetBytes(json));
                foreach (var (n, bytes) in Coloured().Entries) GlbPackBuilder.Put(zip, n, bytes);
            }
            var d = Run(path, Out(name + ".glb"));
            Assert.True(d.Code is 0 or 2, d.Stderr);
            if (d.Code == 2) Assert.Equal("{\"why\":\"not-a-pack\"}\n", d.Stdout);
        }
    }

    // [EDGE-glb-export-32]
    [Fact]
    public void Glb_RunWideBounds()
    {
        // The whole run's inflate allowance: with room for the model and material only, the textures read as unreadable.
        var pack = Pack(Coloured(), "budget.pmp");
        var full = Run(pack, Out("full.glb"));
        Assert.True(full.Glb.ImageCount > 0);
        long small = Coloured().Entries.Where(e => e.Key.EndsWith(".mdl") || e.Key.EndsWith(".mtrl")).Sum(e => e.Value.Length);
        var starved = Run(pack, Out("starved.glb"), GlbLimits.Default with { MaxInflatedBytes = small });
        Assert.Equal(0, starved.Code);
        Assert.Equal(0, starved.Glb.ImageCount);
        Assert.Equal(1f, BaseFactor(starved.Glb.Materials[0]), 3);   // the material was read: its red row, not the grey fallback
        Assert.Equal(0f, starved.Glb.Materials[0].GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor")[1].GetSingle(), 3);

        // Models past the cap (in sorted order) are left out.
        var three = Coloured()
            .File("chara/equipment/e9002/model/c0201e9002_dwn.mdl", Model(Quad(TopMaterial, 10)))
            .File("chara/equipment/e9003/model/c0201e9003_sho.mdl", Model(Quad(TopMaterial, 20)));
        Assert.Equal(6, Run(Pack(three, "three0.pmp"), Out("three.glb")).Glb.TriangleCount);
        var two = Run(Pack(three, "three.pmp"), Out("two.glb"), GlbLimits.Default with { MaxModels = 2 });
        Assert.Equal(4, two.Glb.TriangleCount);
        // Slots in ordinal order (dwn, sho, top): the cap keeps the first two. Real packs hold at most ten slots against 64.
        Assert.All(two.Glb.Triangles(), t => Assert.True(t.A.X >= 10));

        // Materials past the per-model cap are left out of that model.
        var many = Coloured().File(TopModel, Model(Quad(TopMaterial, 0), Quad("/mt_c0201e9001_top_b.mtrl", 10), Quad("/mt_c0201e9001_top_c.mtrl", 20)));
        var capped = Run(Pack(many, "many.pmp"), Out("many.glb"), GlbLimits.Default with { MaxMaterialsPerModel = 1 });
        Assert.Equal(2, capped.Glb.TriangleCount);
    }

    // [AC-glb-export-3]
    [Fact]
    public void Glb_OneModelPerSlot_LowestSet()
    {
        var b = Coloured()
            .File("chara/equipment/e9002/model/c0201e9002_top.mdl", Model(Quad(TopMaterial, 10)))
            .File("chara/equipment/e0500/model/c0201e0500_top.mdl", Model(Quad(TopMaterial, 20)));
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        Assert.Equal(2, r.Glb.TriangleCount);
        Assert.All(r.Glb.Triangles(), t => Assert.True(t.A.X >= 20));   // e0500 is the lowest set in the slot
    }

    // [AC-glb-export-3] [EDGE-glb-export-18]
    [Fact]
    public void Glb_SwappedRacePath_StopsFallback()
    {
        // c0201 is claimed by a default option's swap; the pack's c0101 must not stand in for it.
        var b = new GlbPackBuilder().File(TopMaterialPath, Material())
            .File("chara/equipment/e9001/model/c0101e9001_top.mdl", Model(Quad(TopMaterial, 10)))
            .File("chara/equipment/e9001/model/c0201e9001_sho.mdl", Model(Quad(TopMaterial, 0)));
        b.Group("{\"Type\":\"Single\",\"Name\":\"S\",\"DefaultSettings\":0,\"Options\":[{\"Name\":\"A\",\"FileSwaps\":{"
              + GlbPackBuilder.Q(TopModel) + ":\"chara/equipment/e0001/model/c0201e0001_top.mdl\"}}]}");
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        Assert.All(r.Glb.Triangles(), t => Assert.True(t.A.X < 5));   // only the shoes
    }

    // [EDGE-glb-export-8]
    [Fact]
    public void Glb_TruncatedTex_FallsBack()
    {
        var shortTex = FlatNormal(64, 64)[..200];   // the header promises 64x64 B8G8R8A8; the data stops early
        var r = Run(Pack(Basic(Material(rows: RedRow), shortTex, Flat(4, 4, 0, 255, 0))), Out());
        Assert.Equal(0, r.Code);
        Assert.False(r.Glb.Materials[0].TryGetProperty("normalTexture", out _));
    }

    // [EDGE-glb-export-5]
    [Theory]
    [InlineData("--glb=x.pmp")]
    [InlineData("--GLB")]
    public void Glb_MisspelledFlag_StillUsageJson(string flag)
    {
        var stdout = new StringWriter();
        int code = RefitCli::Proteus.Refit.Program.Dispatch([flag, "x.pmp", "--out", Out()], stdout, new StringWriter());
        Assert.Equal(2, code);
        Assert.Equal("{\"why\":\"usage\"}\n", stdout.ToString());
    }

    // [EDGE-glb-export-1]
    [Fact]
    public void Glb_DuplicateEntryName_LastWins()
    {
        var path = Pack(Coloured(), "dup.pmp");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            GlbPackBuilder.Put(zip, TopModel, Model(Quad(TopMaterial, 30)));
        var r = Run(path, Out());
        Assert.Equal(0, r.Code);
        Assert.All(r.Glb.Triangles(), t => Assert.True(t.A.X >= 30));
    }

    // [AC-glb-export-3] [EDGE-glb-export-4]
    [Fact]
    public void Glb_SwappedFallbackRace_StopsWalk()
    {
        // --race c0401 falls to c0201, which a default option swaps: the walk stops there, never reaching the shipped c0101.
        var b = new GlbPackBuilder().File(TopMaterialPath, Material())
            .File("chara/equipment/e9001/model/c0101e9001_top.mdl", Model(Quad(TopMaterial, 10)));
        b.Group("{\"Type\":\"Single\",\"Name\":\"S\",\"DefaultSettings\":0,\"Options\":[{\"Name\":\"A\",\"FileSwaps\":{"
              + GlbPackBuilder.Q(TopModel) + ":\"chara/equipment/e0001/model/c0201e0001_top.mdl\"}}]}");
        var r = Run(Pack(b), Out(), "--race", "c0401");
        Assert.Equal("{\"why\":\"race-not-covered\"}\n", r.Stdout);
    }

    // [AC-glb-export-3]
    [Fact]
    public void Glb_LowestSetCantDraw_NextSetWins()
    {
        // e0500 ships only c0101 and its c0201 is swapped: it can't draw c0201, so the slot goes to e9001.
        var b = Coloured().File("chara/equipment/e0500/model/c0101e0500_top.mdl", Model(Quad(TopMaterial, 20)));
        b.Group("{\"Type\":\"Single\",\"Name\":\"S\",\"DefaultSettings\":0,\"Options\":[{\"Name\":\"A\",\"FileSwaps\":{"
              + "\"chara/equipment/e0500/model/c0201e0500_top.mdl\":\"chara/equipment/e0001/model/c0201e0001_top.mdl\"}}]}");
        var r = Run(Pack(b), Out());
        Assert.Equal(0, r.Code);
        Assert.All(r.Glb.Triangles(), t => Assert.True(t.A.X < 5));
    }

    // [EDGE-glb-export-32]
    [Fact]
    public void Glb_ManifestTotalAndGroupCount_Capped()
    {
        string V3(string name, int groups, int pad)
        {
            var path = Path.Combine(dir, name);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            GlbPackBuilder.Put(zip, "meta.json", Encoding.UTF8.GetBytes("{\"FileVersion\":3,\"Name\":\"n\"}"));
            GlbPackBuilder.Put(zip, "default_mod.json", Encoding.UTF8.GetBytes("{\"Files\":{" + GlbPackBuilder.Q(TopModel) + ":\"m.mdl\","
                + GlbPackBuilder.Q(TopMaterialPath) + ":\"m.mtrl\"}}"));
            GlbPackBuilder.Put(zip, "m.mdl", Model(Quad(TopMaterial)));
            GlbPackBuilder.Put(zip, "m.mtrl", Material());
            for (int i = 0; i < groups; i++)
                GlbPackBuilder.Put(zip, $"group_{i:D3}_g.json", Encoding.UTF8.GetBytes(
                    "{\"Type\":\"Single\",\"Name\":\"g" + i + "\",\"Options\":[]}" + new string(' ', pad)));
            return path;
        }
        var ok = V3("ok.pmp", 4, 100);
        Assert.Equal(0, Run(ok, Out("ok.glb"), GlbLimits.Default with { MaxManifestTotalBytes = 4096, MaxGroupFiles = 4 }).Code);

        var heavy = Run(V3("heavy.pmp", 4, 2000), Out("heavy.glb"), GlbLimits.Default with { MaxManifestTotalBytes = 4096 });
        Assert.Equal("{\"why\":\"not-a-pack\"}\n", heavy.Stdout);
        var many = Run(V3("many.pmp", 5, 0), Out("many.glb"), GlbLimits.Default with { MaxGroupFiles = 4 });
        Assert.Equal("{\"why\":\"not-a-pack\"}\n", many.Stdout);
    }

    // [EDGE-glb-export-1]
    [Fact]
    public void Glb_CorruptCentralDirectory_NotAPack()
    {
        var path = Pack(Coloured());
        var b = File.ReadAllBytes(path);
        int cd = -1;
        for (int i = 0; i + 4 <= b.Length; i++)
            if (BitConverter.ToUInt32(b, i) == 0x02014b50) { cd = i; break; }
        Assert.True(cd > 0);
        b[cd + 2] = 0x7F;   // break the first central-directory record's signature, leave the end record intact
        File.WriteAllBytes(path, b);
        var r = Run(path, Out());
        Assert.Equal(2, r.Code);
        Assert.Equal("{\"why\":\"not-a-pack\"}\n", r.Stdout);
    }
}
