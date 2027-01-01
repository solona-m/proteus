using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Proteus.Gui;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.HairPortFixtures;

namespace Proteus.Tests;

/// <summary>
/// What the "Miqo'te with ears" tests build on: a Midlander woman's hair mod (hairstyle 130) without ears, and a game
/// whose own Miqo'te hairstyle 130 has them, with its material, textures and base skeleton.
/// </summary>
internal static class EarsFixtures
{
    public const ushort Miqo = 801;
    public static readonly string Source = HairPortPlan.HairPath(201, Id);
    public static readonly string Target = HairPortPlan.HairPath(Miqo, Id);

    /// <summary>The material the game's Miqo'te hairstyle draws with, and the textures it names.</summary>
    public static readonly string GameMaterial = HairMaterialPath.GamePath(Miqo, Id, "/mt_c0801h0130_hir_a.mtrl")!;
    public const string Norm = "chara/human/c0801/obj/hair/h0130/texture/c0801h0130_hir_norm.tex";
    public const string Mask = "chara/human/c0801/obj/hair/h0130/texture/c0801h0130_hir_mask.tex";
    public const string Common = "chara/common/texture/white.tex";
    public static readonly string Skeleton = OtherRaceWearer.BaseSkeletonPath(Miqo);

    /// <summary>The ears' own material and textures, as the port publishes them.</summary>
    public const string EarsMaterialName = "/mt_c0801h0130_hir_a_ears0801.mtrl";
    public static readonly string EarsMaterial = HairMaterialPath.GamePath(Miqo, Id, EarsMaterialName)!;
    public static readonly string EarsNorm = $"{HairMaterialPath.Folder(Miqo, Id)}/texture/c0801h0130_hir_norm_ears0801.tex";
    public static readonly string EarsMask = $"{HairMaterialPath.Folder(Miqo, Id)}/texture/c0801h0130_hir_mask_ears0801.tex";
    public static readonly string[] EarsFiles = [EarsMaterial, EarsNorm, EarsMask];

    public static byte[] Material() => SyntheticMatcapMod.Material("hair.shpk", [Norm, Mask, Common], [(1, 0), (2, 1), (3, 2)]);

    /// <summary>The ears: on the ear bone, part of each vertex on a bone only that hairstyle's own skeleton has.</summary>
    public static SyntheticModel.SurfaceMesh ExtraBoneEar()
        => Sphere("/mt_c0801h0130_hir_a.mtrl", Head + Offset(Miqo) + new Vector3(0.07f, 0.08f, 0f), 0.02f,
                  [("j_mimi_l", 0.8f), ("j_ex_h0130_ke_a", 0.2f)], rings: 8, segments: 12);

    /// <summary>A mod's hair with a full pair of ears' worth of fur on it.</summary>
    public static byte[] EaredSource(ushort race) => SyntheticModel.BuildSurface([],
        [Sphere($"/mt_c{race:D4}h{Id:D4}_hir_a.mtrl", Head + Offset(race), 0.1f, [("j_kao", 1f)], minY: -0.2f),
         Sphere($"/mt_c{race:D4}h{Id:D4}_hir_a.mtrl", Head + Offset(race) + new Vector3(0.07f, 0.08f, 0f), 0.02f, [("j_mimi_l", 1f)], rings: 8, segments: 12)]);

    public static byte[] GameHair() => SyntheticModel.BuildSurface([],
        [Sphere("/mt_c0801h0130_hir_a.mtrl", Head + Offset(Miqo), 0.1f, [("j_kao", 1f)], minY: -0.2f), ExtraBoneEar()]);

    /// <summary>The game: every race's face and hairstyle 130, and all the Miqo'te ears need.</summary>
    public static Dictionary<string, byte[]> GameFiles()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (ushort race in new ushort[] { 101, 201, 401, 601, 801, 1001, 1101, 1201, 1401, 1601, 1801 })
        {
            files[HairPortPlan.HeadPaths(race).First()] = HeadModel(race);
            files[HairPortPlan.HairPath(race, Id)] = HairModel(race);
            files[HairMaterialPath.GamePath(race, Id, $"/mt_c{race:D4}h{Id:D4}_hir_a.mtrl")!] = [1, 2, 3, (byte)(race / 100)];
        }
        files[Target] = GameHair();
        files[GameMaterial] = Material();
        files[Norm] = [10, 11, 12];
        files[Mask] = [20, 21, 22];
        files[Skeleton] = SyntheticSkeleton.Sklb(new("skeleton", ["n_root", "j_kao", "j_mimi_l", "j_mimi_r"], [-1, 0, 1, 1]));
        return files;
    }

    public static Func<string, byte[]?> Game(Dictionary<string, byte[]>? files = null)
    {
        files ??= GameFiles();
        return path => files.GetValueOrDefault(path);
    }

    /// <summary>A women's hair mod: group "Cut", each option publishing its own Midlander model of hairstyle 130.</summary>
    public static Mod HairMod(string[]? options = null, IDictionary<string, string>? defaults = null, string? source = null)
    {
        options ??= ["Long"];
        source ??= Source;
        var mod = new Mod("[" + Group("Cut", "Single", options.Select(o =>
            (o, new Dictionary<string, string> { [source] = $"{o.ToLowerInvariant()}.mdl" })).ToArray()) + "]", defaults);
        for (int i = 0; i < options.Length; i++)
            mod.Put($"{options[i].ToLowerInvariant()}.mdl", HairModelOf(HairPortPlan.Parse(source)!.Value.Race, Id, 0.1f + i * 0.001f));
        return mod;
    }

    /// <summary>The Miqo'te port in exactly this form, whatever the mod has: what the builder makes of one. The Port button
    /// only ever adds a form (<see cref="Ask"/>).</summary>
    public static HairPortBuilder.Plan Plan(Mod mod, bool ears, Func<string, byte[]?>? game = null, string? source = null)
        => HairPortBuilder.Build(mod.Root, source ?? Source, [Miqo], Pbd(), game ?? Game(), withSharers: false,
                                 ears: new Dictionary<ushort, bool> { [Miqo] = ears });

    /// <summary>The Port button: Miqo'te, with these of its lines ticked.</summary>
    public static HairPortBuilder.Plan Ask(Mod mod, HairLines lines, Func<string, byte[]?>? game = null, string? source = null)
        => HairPortPanel.PlanByHand(mod.Root, source ?? Source, new Dictionary<ushort, HairLines> { [Miqo] = lines }, Pbd(),
                                    game ?? Game(), default, null);

    /// <summary>The Port button pressed: planned and saved as the panel does.</summary>
    public static HairPortWriter.Outcome Press(Mod mod, HairLines lines, Func<string, byte[]?>? game = null, string? source = null)
    {
        var plan = Ask(mod, lines, game, source);
        Assert.Empty(plan.Refused);
        var saved = HairPortPanel.SaveByHand(mod.Root, plan, null);
        Assert.True(saved.Ok, saved.Message);
        return saved;
    }

    public static void Port(Mod mod, bool ears, Func<string, byte[]?>? game = null, string? source = null)
    {
        var plan = Plan(mod, ears, game, source);
        Assert.Empty(plan.Refused);
        var saved = HairPortWriter.Save(mod.Root, plan.Writes, auto: false);
        Assert.True(saved.Ok, saved.Message);
    }

    /// <summary>The automatic path's run for the Miqo'te.</summary>
    public static HairPortBuilder.Plan Auto(Mod mod, Func<string, byte[]?>? game = null)
        => HairPortBuilder.Build(mod.Root, Source, [Miqo], Pbd(), game ?? Game(), withSharers: true);

    public static List<HairPortPanel.Row> Rows(Mod mod, Func<string, byte[]?>? game = null, string? source = null)
        => HairPortPanel.ReadRows(mod.Root, source ?? Source, null, game ?? Game()).Rows;

    public static HairPortRecord.Entry Entry(Mod mod, string option = "Long")
        => HairPortRecord.Read(mod.Root).Ports.Single(e => e.Option == option && e.TargetGamePath == Target);

    /// <summary>Every file of the mod with its bytes, the record's own folder left out.</summary>
    public static Dictionary<string, string> Tree(Mod mod)
        => Directory.EnumerateFiles(mod.Root, "*", SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(mod.Root, f).Replace('\\', '/'))
                    .Where(f => !f.StartsWith("Proteus/", StringComparison.Ordinal))
                    .ToDictionary(f => f, f => HairPortPlan.Sha8(mod.Get(f)));

    public static int GameFur => EarlessHair.DrawnFur(GameHair());
}
