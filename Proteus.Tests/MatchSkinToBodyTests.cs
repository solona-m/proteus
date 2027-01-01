using System;
using System.IO;
using System.Linq;
using NSubstitute;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Skin a refit KEEPS of a garment's own is drawn the way the new body draws its skin: in its texture layout and with
/// its skin material — or, on a Rue character, a gen2 or gen3 garment's kept skin shows the wrong skin and none of the
/// tattoos Proteus composites into the body's own. Players reported exactly that. Against real mods, so skipped where
/// they are not installed.
/// </summary>
public class MatchSkinToBodyTests
{
    private const string Slayer = LocalData.Mods + ":Beautiful Slayer - by Solona/default/chara/equipment/e6090/model/c0201e6090_top.mdl";
    private const string Araneidae = LocalData.Mods + ":Araneidae - by Solona/southern seas shirt/chara/equipment/e6109/model/c0201e6109_top.mdl";
    private const string Gen2Body = LocalData.Mods + ":tight&firmgen2body-nsfw-installer";
    private const string Bibo = LocalData.Mods + ":Bibo+";
    private const string Rue = LocalData.Mods + ":hs-Rue+-2.2.7-y0f";

    private static string FirstChest(string modNeed)
    {
        var catalog = BodySizeCatalog.Read(LocalData.Path(modNeed));
        return catalog.PathOf(catalog.For("_top", "0201")[0]);
    }

    private static byte[] Match(string garmentNeed, string sourceModNeed)
        => RefitCore.MatchSkinToBody(File.ReadAllBytes(LocalData.Path(garmentNeed)), FirstChest(sourceModNeed),
                                     FirstChest(Rue), new UVRemapService(Substitute.For<Dalamud.Plugin.Services.IPluginLog>(), "."),
                                     male: false, Substitute.For<Dalamud.Plugin.Services.IPluginLog>());

    [LocalDataFact(Slayer, Gen2Body, Rue)]
    public void A_gen2_garments_own_skin_moves_onto_the_bibo_sheet_and_takes_the_bodys_material()
    {
        var before = File.ReadAllBytes(LocalData.Path(Slayer));
        Assert.True(SecondSkinWriter.TryReadLod0Geometry(before, out var pos, out var uv, out _,
                                                         m => m.StartsWith("/mt_c0201b0001_a.", StringComparison.Ordinal)));

        var after = Match(Slayer, Gen2Body);

        var materials = SecondSkinWriter.Parse(after).MatNames;
        Assert.Contains("/mt_c0201b0001_bibo.mtrl", materials);
        Assert.DoesNotContain(materials, m => m.StartsWith("/mt_c0201b0001_a.", StringComparison.Ordinal));

        // The same surface, with corners added only where a triangle crosses a seam of the new sheet.
        SkinSeamMeasure.AssertSameSurface(before, after, m => m.StartsWith("/mt_c0201b0001_a.", StringComparison.Ordinal), m => m == "/mt_c0201b0001_bibo.mtrl");
        var uv2 = SkinSeamMeasure.OwnUvs(before, after, m => m.StartsWith("/mt_c0201b0001_a.", StringComparison.Ordinal), m => m == "/mt_c0201b0001_bibo.mtrl");
        Assert.Equal(uv.Length, uv2.Length);

        // gen2 is one side of bibo's sheet: the +X side lands in the right half, the -X side in its mirror.
        int checkedSides = 0;
        for (int i = 0; i < pos.Length / 3; i++)
        {
            float x = pos[i * 3];
            if (MathF.Abs(x) < 0.01f) continue;   // the midline's side is a judgement call
            float right = 0.5f + uv[i * 2] * 0.5f;
            float want = x > 0 ? right : UVRemapService.MirrorU(right);
            Assert.InRange(uv2[i * 2], want - 2e-3f, want + 2e-3f);
            Assert.InRange(uv2[i * 2 + 1], uv[i * 2 + 1] - 2e-3f, uv[i * 2 + 1] + 2e-3f);
            checkedSides++;
        }
        Assert.True(checkedSides > 100, $"only {checkedSides} skin vertices off the midline were checked");
    }

    [LocalDataFact(Araneidae, Bibo, Rue)]
    public void A_bibo_garment_naming_another_skin_material_only_takes_the_bodys_name()
    {
        // Araneidae is a Bibo+ garment that names "_b" — which gen3 uses too. Its coordinates are already bibo's; only
        // the name was wrong for a Rue character, and converting them as if they were gen3 would have broken them.
        var before = File.ReadAllBytes(LocalData.Path(Araneidae));
        Assert.True(SecondSkinWriter.TryReadLod0Geometry(before, out _, out var uv, out _));

        var after = Match(Araneidae, Bibo);

        Assert.Contains("/mt_c0201b0001_bibo.mtrl", SecondSkinWriter.Parse(after).MatNames);
        Assert.DoesNotContain(SecondSkinWriter.Parse(after).MatNames, m => m.StartsWith("/mt_c0201b0001_b.", StringComparison.Ordinal));
        Assert.True(SecondSkinWriter.TryReadLod0Geometry(after, out _, out var uv2, out _));
        Assert.Equal(uv, uv2);
    }

    /// <summary>Romper, as solona.art ships it: a women's top whose own skin has islands in V tiles -1 and 0.</summary>
    internal const string RomperPack = LocalData.SolonaArt + ":out/romper/Romper - by Solona.pmp";
    private const string RomperTop = "size/medium/chara/equipment/e0027/model/c0201e0027_top.mdl";

    /// <summary>
    /// Romper's men's sizes tore its torso and arms into stripes: the skin islands in the tile below were handed to the
    /// bibo → TBSE map off its sheet, clamped to the edge. Now every island is converted where the game draws it, so the
    /// skin lands exactly where the same skin moved into one tile does — the oracle here is that copy, run through the
    /// same refit, so mirror sides agree in both runs. Vertices a rounding step from a tile line, and islands that cross
    /// one (the known exception, read as authored), are left out and counted; Half2 uv rounding of the copy is why the
    /// tolerance is 2e-3.
    /// </summary>
    // [AC-skin-uv-tiles-1]
    [LocalDataFact(RomperPack, Bibo, CrossSexRefitLocalTests.Tbse, LocalData.TbseUvMaps)]
    [Trait("Plan", "AC-skin-uv-tiles-1")]
    [Trait("Speed", "Slow")]
    public void Romper_two_tile_skin_on_tbse_lands_where_its_one_tile_copy_does()
    {
        var log = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
        string target = System.IO.Path.Combine(LocalData.Path(CrossSexRefitLocalTests.Tbse), UvBakeInputs.TbseChest);
        var (_, negative) = AssertConvertsLikeItsOneTileCopy(LocalData.PackEntry(RomperPack, RomperTop), FirstChest(Bibo), target,
                                                             new UVRemapService(log, LocalData.Path(LocalData.TbseUvMaps)),
                                                             targetMale: true, "Romper");
        Assert.True(negative >= 2500, $"only {negative} negative-V skin vertices were checked");
    }

    /// <summary>Ruby Weapon Tracksuit's bottoms, as solona.art ships them: the first garment in the skin-uv-tiles scan
    /// whose own skin (gen2's "_a") has islands wholly in two different U tiles, (0,-1) and (1,0).</summary>
    internal const string RubyWeaponPack = LocalData.SolonaArt + ":out/ruby-weapon-tracksuit/Ruby Weapon Tracksuit - by Solona.pmp";
    private const string RubyWeaponBottoms = "default group/chara/equipment/e0347/model/c0201e0347_dwn.mdl";

    private static string FirstLegs(string modNeed)
    {
        var catalog = BodySizeCatalog.Read(LocalData.Path(modNeed));
        return catalog.PathOf(catalog.For("_dwn", "0201")[0]);
    }

    /// <summary>Skin laid out across U tiles used to refuse the whole model, so it kept gen2's layout and material on a
    /// bibo body. It is now converted island by island: each vertex lands, mod 1, where gen2 → bibo sends the same uv in
    /// tile 0 (as <see cref="A_gen2_garments_own_skin_moves_onto_the_bibo_sheet_and_takes_the_bodys_material"/> checks a
    /// one-tile skin), and stays in its own tile.</summary>
    // [AC-skin-uv-tiles-2]
    [LocalDataFact(RubyWeaponPack, Gen2Body, Rue)]
    [Trait("Plan", "AC-skin-uv-tiles-2")]
    public void A_real_u_straddling_skin_is_converted()
    {
        var log = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
        var before = LocalData.PackEntry(RubyWeaponPack, RubyWeaponBottoms);
        Assert.Null(FaceUvRewriter.RewriteFaceUv0(before, SecondSkinWriter.IsBodySkinMaterial, (u, v, _) => (u, v), out _,
                                                  tiled: false));   // across U tiles: what used to refuse the model
        Assert.True(SecondSkinWriter.TryReadLod0Geometry(before, out var pos, out var uv, out _,
                                                         m => m.StartsWith("/mt_c0201b0001_a.", StringComparison.Ordinal)));
        var after = RefitCore.MatchSkinToBody(before, FirstLegs(Gen2Body), FirstLegs(Rue),
                                              new UVRemapService(log, "."), male: false, log);
        Assert.True(Logged(log, "lies across UV tiles"), "the garment's skin does not straddle tiles inside one mesh");
        Assert.True(LoggedLines(log).Any(l => System.Text.RegularExpressions.Regex.Match(l, @"lies across UV tiles \(u (-?[\d.]+)\.\.(-?[\d.]+)")
                                                  is { Success: true } mm
                                              && MathF.Floor(float.Parse(mm.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + 0.01f)
                                                 != MathF.Floor(float.Parse(mm.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) - 0.01f)),
                    "no mesh of the garment's skin straddles U tiles");

        Assert.Contains("/mt_c0201b0001_bibo.mtrl", SecondSkinWriter.Parse(after).MatNames);
        SkinSeamMeasure.AssertSameSurface(before, after, m => m.StartsWith("/mt_c0201b0001_a.", StringComparison.Ordinal), m => m == "/mt_c0201b0001_bibo.mtrl");
        var uv2 = SkinSeamMeasure.OwnUvs(before, after, m => m.StartsWith("/mt_c0201b0001_a.", StringComparison.Ordinal), m => m == "/mt_c0201b0001_bibo.mtrl");
        Assert.Equal(uv.Length, uv2.Length);

        static float Tile(float f) => MathF.Floor(f + 0.01f);
        int checkedSides = 0, rightTile = 0;
        for (int i = 0; i < pos.Length / 3; i++)
        {
            float x = pos[i * 3], u = uv[i * 2], v = uv[i * 2 + 1];
            if (MathF.Abs(x) < 0.01f) continue;                                        // the midline's side is a judgement call
            if (MathF.Abs(u - MathF.Round(u)) < 0.01f) continue;                       // a rounding step from a tile line
            float right = 0.5f + (u - Tile(u)) * 0.5f;
            float want = x > 0 ? right : UVRemapService.MirrorU(right);
            Assert.InRange(uv2[i * 2] - Tile(u), want - 2e-3f, want + 2e-3f);           // converted, and in its own u tile
            Assert.InRange(uv2[i * 2 + 1], v - 2e-3f, v + 2e-3f);
            checkedSides++;
            if (Tile(u) == 1f) rightTile++;
        }
        Assert.True(checkedSides > 100, $"only {checkedSides} skin vertices off the midline were checked");
        Assert.True(rightTile > 0, "no skin vertex in the second u tile was checked");
    }

    /// <summary>
    /// Refits <paramref name="original"/>'s own skin onto <paramref name="target"/>, and a copy of it with every island
    /// moved into tile 0 (by the same uv0 writer, untiled), and asserts each skin vertex of the one lands where the
    /// other's does, mod 1 — so mirror sides agree in both runs. Vertices a rounding step from a tile line, and islands
    /// that cross one (the known exception, read as authored), are left out and counted, at most 5% of the skin; Half2
    /// uv rounding of the copy is why the tolerance is 2e-3. Returns how many vertices were checked, and how many of
    /// them had a negative V.
    /// </summary>
    private static (int Checked, int Negative) AssertConvertsLikeItsOneTileCopy(byte[] original, string source, string target,
                                                                              UVRemapService uvRemap, bool targetMale, string label)
    {
        var log = Substitute.For<Dalamud.Plugin.Services.IPluginLog>();
        Assert.True(SecondSkinWriter.TryReadLod0Geometry(original, out _, out var src, out var tris, SecondSkinWriter.IsBodySkinMaterial));
        int n = src.Length / 2;
        for (int i = 0; i < n; i++)
            Assert.True(src[i * 2] >= -0.01f && src[i * 2] <= 1.01f,
                $"precondition: {label}'s skin u {src[i * 2]} lies outside the tile, so it has no one-tile copy");

        var copy = FaceUvRewriter.RewriteFaceUv0(original, SecondSkinWriter.IsBodySkinMaterial,
                                                 (u, v, _) => (u, v < 0 ? v + 1 : v), out _, tiled: false);
        Assert.NotNull(copy);
        Assert.True(SecondSkinWriter.TryReadLod0Geometry(copy!, out _, out var copied, out _, SecondSkinWriter.IsBodySkinMaterial));
        for (int i = 0; i < n; i++)
            Assert.InRange(copied[i * 2 + 1], -0.01f, 1.01f);              // the copy really sits in one tile

        byte[] Refit(byte[] m) => RefitCore.MatchSkinToBody(m, source, target, uvRemap, male: false, log, targetMale: targetMale);
        var a = Refit(original);
        Assert.True(Logged(log, "lies across UV tiles"), $"{label}'s skin does not straddle tiles inside one mesh");
        Assert.True(Logged(log, "own skin converted"), $"{label}'s skin was not converted between layouts");
        var b = Refit(copy!);

        var bodySkin = SecondSkinWriter.Parse(File.ReadAllBytes(target)).MatNames.First(SecondSkinWriter.IsBodySkinMaterial);
        Assert.Contains(bodySkin, SecondSkinWriter.Parse(a).MatNames);
        Assert.Contains(bodySkin, SecondSkinWriter.Parse(b).MatNames);
        Assert.Equal(SkinSeamMeasure.AssertSameSurface(original, a, SecondSkinWriter.IsBodySkinMaterial, m => m == bodySkin),
                     SkinSeamMeasure.AssertSameSurface(copy!, b, SecondSkinWriter.IsBodySkinMaterial, m => m == bodySkin));
        var ua = SkinSeamMeasure.OwnUvs(original, a, SecondSkinWriter.IsBodySkinMaterial, m => m == bodySkin);
        var ub = SkinSeamMeasure.OwnUvs(copy!, b, SecondSkinWriter.IsBodySkinMaterial, m => m == bodySkin);
        Assert.Equal(src.Length, ua.Length);
        Assert.Equal(src.Length, ub.Length);

        // Islands of the source skin, to leave out the ones that cross a tile line.
        var parent = Enumerable.Range(0, n).ToArray();
        int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        for (int t = 0; t + 2 < tris.Length; t += 3)
        {
            parent[Find(tris[t + 1])] = Find(tris[t]);
            parent[Find(tris[t + 2])] = Find(tris[t]);
        }
        var box = new System.Collections.Generic.Dictionary<int, (float U0, float U1, float V0, float V1)>();
        for (int i = 0; i < n; i++)
        {
            int r = Find(i);
            float u = src[i * 2], v = src[i * 2 + 1];
            box[r] = box.TryGetValue(r, out var q)
                ? (MathF.Min(q.U0, u), MathF.Max(q.U1, u), MathF.Min(q.V0, v), MathF.Max(q.V1, v))
                : (u, u, v, v);
        }
        bool Crosses(int r) => MathF.Floor(box[r].U0 + 0.01f) != MathF.Floor(box[r].U1 - 0.01f)
                            || MathF.Floor(box[r].V0 + 0.01f) != MathF.Floor(box[r].V1 - 0.01f);
        static bool NearLine(float f) => MathF.Abs(f - MathF.Round(f)) < 0.01f;
        static float Circ(float p, float q) { float d = MathF.Abs((p - MathF.Floor(p)) - (q - MathF.Floor(q))); return MathF.Min(d, 1f - d); }

        int nearLine = 0, crossing = 0, checkedCount = 0, negative = 0;
        for (int i = 0; i < n; i++)
        {
            float u = src[i * 2], v = src[i * 2 + 1];
            if (NearLine(u) || NearLine(v)) { nearLine++; continue; }
            if (Crosses(Find(i))) { crossing++; continue; }
            Assert.True(Circ(ua[i * 2], ub[i * 2]) < 2e-3f && Circ(ua[i * 2 + 1], ub[i * 2 + 1]) < 2e-3f,
                $"{label} skin vertex {i} (source uv {u:F4}, {v:F4}) landed at ({ua[i * 2]:F4}, {ua[i * 2 + 1]:F4}), "
              + $"its one-tile copy at ({ub[i * 2]:F4}, {ub[i * 2 + 1]:F4})");
            checkedCount++;
            if (v < 0) negative++;
        }
        Console.WriteLine($"{label} skin: {n} vertices, {nearLine} near a tile line and {crossing} in crossing islands left out, "
                        + $"{checkedCount} checked ({negative} with a negative V)");
        Assert.True(nearLine + crossing <= n * 0.05, $"{nearLine + crossing} of {n} skin vertices were left out");
        return (checkedCount, negative);
    }

    /// <summary>Every template and argument <paramref name="log"/> was called with, as text.</summary>
    private static System.Collections.Generic.IEnumerable<string> LoggedLines(Dalamud.Plugin.Services.IPluginLog log)
        => log.ReceivedCalls().SelectMany(c => c.GetArguments().SelectMany(a => a is object[] arr ? arr : [a]))
              .Select(a => a?.ToString()).OfType<string>();

    /// <summary>Whether any call to <paramref name="log"/> carried <paramref name="text"/>, in its template or arguments.</summary>
    private static bool Logged(Dalamud.Plugin.Services.IPluginLog log, string text)
        => LoggedLines(log).Any(l => l.Contains(text, StringComparison.Ordinal));

    [LocalDataFact(Rue)]
    public void A_garment_already_drawn_like_the_body_is_returned_untouched()
    {
        string rue = FirstChest(Rue);
        var body = File.ReadAllBytes(rue);
        var same = RefitCore.MatchSkinToBody(body, rue, rue, null, false, Substitute.For<Dalamud.Plugin.Services.IPluginLog>());
        Assert.Same(body, same);
    }
}
