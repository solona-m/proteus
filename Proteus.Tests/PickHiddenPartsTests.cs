using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using Proteus.Gui;
using Proteus.Services;
using XivLiveMesh;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Parts the game hides are not under the mouse (plan pick-hidden-parts): a hair's switched-off strands hanging in
/// front of the shirt no longer catch the Studio's click-to-pick, nor the brush when the hair is the target.
/// </summary>
public class PickHiddenPartsTests
{
    private const string Side = "atrx_peek_side", Front = "atrx_peek_front", Variant = "atr_hv_a";
    private const string HairPath = "chara/human/c0201/obj/hair/h0181/model/c0201h0181_hir.mdl";

    /// <summary>
    /// A hair: a strand tagged <see cref="Side"/> nearest the camera (z 1), an untagged back strand behind it (z 0.5),
    /// and a strand tagged with an IMC variant off to the side (x 20, z 1). Triangles come out in that order.
    /// </summary>
    private static byte[] Hair() => SyntheticModel.Build([Side, Front, Variant],
        new SyntheticModel.Mesh("/mt_c0201h0181_hir_a.mtrl",
            new SyntheticModel.Sub(0b001, OffsetZ: 1f),
            new SyntheticModel.Sub(0, OffsetZ: 0.5f),
            new SyntheticModel.Sub(0b100, OffsetX: 20f, OffsetZ: 1f)));

    private static byte[] Shirt() => SyntheticModel.Build([],
        new SyntheticModel.Mesh("/mt_c0201e0001_top_a.mtrl", new SyntheticModel.Sub(0, OffsetZ: 0f)));

    private static readonly Vector3 Down = new(0, 0, -1);

    /// <summary>From in front of the character, through the strand, the back strand and the shirt.</summary>
    private static readonly Vector3 ThroughStrand = new(0.7f, 0.3f, 10f);

    /// <summary>Through the variant-tagged strand only.</summary>
    private static readonly Vector3 ThroughVariant = new(20.7f, 0.3f, 10f);

    private static HashSet<string> Set(params string[] names) => new(names, StringComparer.Ordinal);

    private static LiveMeshHit? Cast(SkinnedMesh m, Vector3 from) => LiveMeshPicker.Raycast(m.Positions, m.Triangles, from, Down);

    private static SkinnedMesh ReadWithMasks(byte[] b, out uint[] masks, out string[] names)
        => ModelSkinReader.Read(b, null, HairPath, null, out masks, out names)!;

    // ── AC-1: the garment behind is picked ──

    [Fact, Trait("Plan", "AC-pick-hidden-parts-1")]
    public void Two_models_nearest_wins_reaches_the_garment_behind_a_hidden_strand()
    {
        // As UpdatePick compares them: each worn model read on its own, the nearest hit across them wins.
        static string? Pick(params (string Name, SkinnedMesh? Mesh)[] models)
        {
            string? best = null;
            float dist = float.MaxValue;
            foreach (var (name, m) in models)
                if (m != null && Cast(m, ThroughStrand) is { } h && h.Distance < dist) { dist = h.Distance; best = name; }
            return best;
        }
        var shirt = ModelSkinReader.Read(Shirt(), null, null, Set());

        Assert.Equal("hair", Pick(("hair", ModelSkinReader.Read(Hair(), null, HairPath)), ("shirt", shirt)));

        // With the side strand and the back strand both switched off, nothing of the hair is under the mouse there.
        var hair = ModelSkinReader.Read(Hair(), null, HairPath, Set(Side));
        Assert.Equal("hair", Pick(("hair", hair), ("shirt", shirt)));   // the back strand is drawn: it is in front
        var backless = SyntheticModel.Build([Side],
            new SyntheticModel.Mesh("/mt_c0201h0181_hir_a.mtrl",
                new SyntheticModel.Sub(0b1, OffsetZ: 1f), new SyntheticModel.Sub(0, OffsetX: 20f)));
        Assert.Equal("hair", Pick(("hair", ModelSkinReader.Read(backless, null, HairPath)), ("shirt", shirt)));
        Assert.Equal("shirt", Pick(("hair", ModelSkinReader.Read(backless, null, HairPath, Set(Side))), ("shirt", shirt)));
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-1")]
    public void Read_drops_the_triangles_of_a_hidden_submesh()
    {
        var all = ModelSkinReader.Read(Hair(), null, HairPath)!;
        var filtered = ModelSkinReader.Read(Hair(), null, HairPath, Set(Side))!;

        Assert.Equal(3, all.TriangleCount);
        Assert.Equal(2, filtered.TriangleCount);
        // The strand is triangle 0, vertices 0–2: no kept triangle uses them.
        Assert.DoesNotContain(filtered.Triangles, v => v < 3);
        Assert.Equal(all.Triangles[3..], filtered.Triangles);
    }

    // ── AC-2: what is drawn stays exactly as it was ──

    [Fact, Trait("Plan", "AC-pick-hidden-parts-2")]
    public void Drawn_parts_are_kept()
    {
        var all = ModelSkinReader.Read(Hair(), null, HairPath)!;
        // Front names nothing drawn here; the variant and the back strand stay; only the strand would go.
        var withOn = ModelSkinReader.Read(Hair(), null, HairPath, Set(Front))!;
        Assert.Equal(all.Triangles, withOn.Triangles);
        Assert.Equal(all.BaseTriangles, withOn.BaseTriangles);
        Assert.Equal(all.TriangleMaterials, withOn.TriangleMaterials);

        var expected = Cast(all, ThroughStrand);
        Assert.Equal(expected, LiveBrush.SeeThroughRaycast(all.Positions, all.Triangles, ThroughStrand, Down, [], null, null));
    }

    // ── AC-3: switching a part follows on the next frame ──

    [Fact, Trait("Plan", "AC-pick-hidden-parts-3")]
    public void Pick_key_changes_with_the_hidden_set()
    {
        var bytes = Hair();
        var cache = new LiveBrush.PickMeshCache();
        int reads = 0;
        SkinnedMesh? Read(byte[] b, IReadOnlySet<string>? h) { reads++; return ModelSkinReader.Read(b, null, HairPath, h); }

        var none = Set();
        var side = Set(Side);
        string k0 = LiveBrush.PickMeshCache.Key("hair.mdl", [], none), k1 = LiveBrush.PickMeshCache.Key("hair.mdl", [], side);
        Assert.NotEqual(k0, k1);

        Assert.Equal(3, cache.Get(k0, () => bytes, Read, none)!.Value.Mesh.TriangleCount);
        Assert.Equal(2, cache.Get(k1, () => bytes, Read, side)!.Value.Mesh.TriangleCount);
        Assert.Equal(2, reads);
        Assert.Equal(3, cache.Get(k0, () => bytes, Read, none)!.Value.Mesh.TriangleCount);   // back again: remembered
        Assert.Equal(2, reads);
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-3")]
    public void See_through_flags_follow_the_live_set()
    {
        ReadWithMasks(Hair(), out var masks, out var names);
        var target = new object();
        var memo = new LiveBrush.SeeThroughMemo();

        Assert.Empty(memo.Get(target, masks, names, Set()));
        Assert.Equal([true, false, false], memo.Get(target, masks, names, Set(Side)));
        Assert.Empty(memo.Get(target, masks, names, Set()));
    }

    // ── AC-4: vertices one for one; every other caller unchanged ──

    /// <summary>
    /// The models every parity check reads: the toe-cap models shipped with the tests (real bone weights), and synthetic
    /// ones for shape keys, the pre-Dawntrail layout, several meshes and submeshes, and skinning. Each with the shapes the
    /// second call turns on.
    /// </summary>
    private static List<(string Name, byte[] Bytes, HashSet<string> Shapes)> ParityFixtures()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Meshes");
        var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.mdl") : [];
        Assert.NotEmpty(files);
        var list = files.OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal)
                        .Select(f => (Path.GetFileName(f), File.ReadAllBytes(f), Set()))
                        .ToList();

        list.Add(("shaped", SyntheticModel.Build([Side],
            [new SyntheticModel.Mesh("/mt_c0201e0001_top_a.mtrl", new SyntheticModel.Sub(0, TrianglesPerIsland: 2), new SyntheticModel.Sub(1)) { Spares = 2 }],
            SyntheticModel.V6, [new SyntheticModel.Shape("shp_a", 0, [(0, 9), (4, 10)])]), Set("shp_a")));
        list.Add(("v5", SyntheticModel.Build([Side, Front],
            [new SyntheticModel.Mesh("/mt_c0201e0001_top_a.mtrl", new SyntheticModel.Sub(0b01, Islands: 2), new SyntheticModel.Sub(0b10))],
            SyntheticModel.V5, ["shp_v5"]), Set("shp_v5")));
        list.Add(("multi", SyntheticModel.Build([Side, Front, Variant],
            new SyntheticModel.Mesh("/mt_c0201e0001_top_a.mtrl", new SyntheticModel.Sub(0b001, Islands: 2, TrianglesPerIsland: 2),
                                    new SyntheticModel.Sub(0, OffsetY: 3f)),
            new SyntheticModel.Mesh("/mt_c0201e0001_top_b.mtrl", new SyntheticModel.Sub(0b110, OffsetX: 5f),
                                    new SyntheticModel.Sub(0b100, OffsetZ: 2f, TrianglesPerIsland: 3))), Set()));
        list.Add(("skinned", SyntheticModel.Build([Side],
            new SyntheticModel.Mesh("/mt_c0201e0001_top_a.mtrl",
                new SyntheticModel.Sub(0, TrianglesPerIsland: 2, Weights: [("j_kosi", 0.75f), ("j_sebo_a", 0.25f)]),
                new SyntheticModel.Sub(1, Weights: [("j_sebo_a", 1f)]))), Set()));
        return list;
    }

    private const string ParityPath = "chara/equipment/e0001/model/c0201e0001_top.mdl";

    /// <summary>A fixed serialisation of every field of a read, hashed: equal hashes, equal meshes.</summary>
    private static string ReadHash(SkinnedMesh? m)
    {
        if (m == null) return "null";
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(m.Positions.Length); foreach (var p in m.Positions) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
        w.Write(m.Triangles.Length); foreach (var t in m.Triangles) w.Write(t);
        w.Write(m.BaseTriangles.Length); foreach (var t in m.BaseTriangles) w.Write(t);
        w.Write(m.MaterialNames.Length); foreach (var s in m.MaterialNames) w.Write(s);
        w.Write(m.TriangleMaterials.Length); foreach (var t in m.TriangleMaterials) w.Write(t);
        w.Write(m.BoneNames.Length); foreach (var s in m.BoneNames) w.Write(s);
        w.Write(m.BoneIndices.Length); foreach (var b in m.BoneIndices) w.Write(b);
        w.Write(m.BoneWeights.Length); foreach (var f in m.BoneWeights) w.Write(f);
        w.Write(m.GenderRace);
        w.Flush();
        return Convert.ToHexString(SHA256.HashData(ms.ToArray()))[..16];
    }

    /// <summary>
    /// <see cref="ModelSkinReader.Read(byte[], IReadOnlySet{string}?, string?, IReadOnlySet{string}?)"/>'s output on every
    /// parity fixture, captured from the reader as it was BEFORE this change (test 76afcfbc), for
    /// <c>Read(bytes, null, null)</c> then <c>Read(bytes, shapes, ParityPath)</c>. A Meshes model added later needs its
    /// baseline taken from a reader known to be unchanged.
    /// </summary>
    private static readonly Dictionary<string, (string Plain, string Shaped)> Baseline = new()
    {
        ["toecap.bibo.mdl"] = ("54C1584AD6ADB44C", "38D1B23EA9A437DC"),
        ["toecap.neolithe.mdl"] = ("2B98882613FE2BD8", "D3771140EC3D22EA"),
        ["toecap.rue.mdl"] = ("E8CF27FB5B1F1881", "BB093158E0C56818"),
        ["toecap.yab.mdl"] = ("C2DE9ADA6905E6F7", "B0C825984BAB6EFC"),
        ["shaped"] = ("DC4C6B7E283712CA", "8ACB644C3DD17BA5"),
        ["v5"] = ("0E5C66C48AB20673", "0637863F739A7475"),
        ["multi"] = ("08602BFC452F8A6A", "7846C00E01113507"),
        ["skinned"] = ("13F662F66C0A8B58", "21BC9ABB676C89BB"),
    };

    private static void AssertSame(SkinnedMesh? a, SkinnedMesh? b)
    {
        Assert.Equal(a == null, b == null);
        if (a == null) return;
        Assert.Equal(a.Positions, b!.Positions);
        Assert.Equal(a.Triangles, b.Triangles);
        Assert.Equal(a.BaseTriangles, b.BaseTriangles);
        Assert.Equal(a.MaterialNames, b.MaterialNames);
        Assert.Equal(a.TriangleMaterials, b.TriangleMaterials);
        Assert.Equal(a.BoneNames, b.BoneNames);
        Assert.Equal(a.BoneIndices, b.BoneIndices);
        Assert.Equal(a.BoneWeights, b.BoneWeights);
        Assert.Equal(a.GenderRace, b.GenderRace);
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-4")]
    public void Public_read_is_unchanged_across_fixtures()
    {
        foreach (var (name, bytes, shapes) in ParityFixtures())
        {
            var plain = ModelSkinReader.Read(bytes, null, null);
            var shaped = ModelSkinReader.Read(bytes, shapes, ParityPath);
            Assert.True(Baseline.TryGetValue(name, out var expected), $"no baseline for {name}");
            Assert.Equal((name, expected.Plain), (name, ReadHash(plain)));
            Assert.Equal((name, expected.Shaped), (name, ReadHash(shaped)));

            AssertSame(plain, ModelSkinReader.Read(bytes, null, null, null, out _, out _));
            AssertSame(shaped, ModelSkinReader.Read(bytes, shapes, ParityPath, null, out _, out _));
            if (plain != null && ModelPartReader.Read(bytes) is { } parts)
                Assert.Equal(parts.Positions.Length / 3, plain.VertexCount);
        }
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-4")]
    public void Vertices_are_untouched_by_hidden_attributes()
    {
        var all = ModelSkinReader.Read(Hair(), null, HairPath)!;
        var filtered = ModelSkinReader.Read(Hair(), null, HairPath, Set(Side))!;
        Assert.Equal(all.Positions, filtered.Positions);
        Assert.Equal(all.BoneIndices, filtered.BoneIndices);
        Assert.Equal(all.BoneWeights, filtered.BoneWeights);
        Assert.Equal(ModelPartReader.Read(Hair())!.Positions.Length / 3, filtered.VertexCount);
        Assert.Equal(filtered.TriangleCount * 3, filtered.BaseTriangles.Length);
        Assert.Equal(filtered.TriangleCount, filtered.TriangleMaterials.Length);
    }

    // ── AC-5: the target sees through its own hidden strands ──

    [Fact, Trait("Plan", "AC-pick-hidden-parts-5")]
    public void Target_sees_through_hidden_strands()
    {
        var hair = ReadWithMasks(Hair(), out var masks, out var names);
        var flags = ModelSkinReader.HiddenTriangles(masks, names, Set(Side));

        // The strand is see-through: the back strand behind it is hit.
        var hit = LiveBrush.SeeThroughRaycast(hair.Positions, hair.Triangles, ThroughStrand, Down, flags, null, null);
        Assert.Equal(1, hit?.Triangle);

        // Where only a hidden strand lies, the target is not hit at all — so the pick runs.
        var backless = SyntheticModel.Build([Side],
            new SyntheticModel.Mesh("/mt_c0201h0181_hir_a.mtrl",
                new SyntheticModel.Sub(0b1, OffsetZ: 1f), new SyntheticModel.Sub(0, OffsetX: 20f)));
        var b = ReadWithMasks(backless, out var bm, out var bn);
        Assert.NotNull(LiveBrush.SeeThroughRaycast(b.Positions, b.Triangles, ThroughStrand, Down, [], null, null));
        Assert.Null(LiveBrush.SeeThroughRaycast(b.Positions, b.Triangles, ThroughStrand, Down,
                                                ModelSkinReader.HiddenTriangles(bm, bn, Set(Side)), null, null));
    }

    // ── AC-6: Toggle Parts' own switches stay clickable ──

    [Fact, Trait("Plan", "AC-pick-hidden-parts-6")]
    public void Variant_switched_parts_stay_clickable_on_the_target()
    {
        // Runtime bits: side 0, front 1, variant 2; side and variant are off.
        var live = ModelSkinReader.HiddenAttributes(0b010, [(Side, 0), (Front, 1), (Variant, 2)], includeVariants: false);
        Assert.Equal(Set(Side), live);
        Assert.Equal(Set(Side, Variant), ModelSkinReader.HiddenAttributes(0b010, [(Side, 0), (Front, 1), (Variant, 2)]));

        var hair = ReadWithMasks(Hair(), out var masks, out var names);
        var flags = ModelSkinReader.HiddenTriangles(masks, names, live);
        Assert.False(flags[2]);
        Assert.Equal(2, LiveBrush.SeeThroughRaycast(hair.Positions, hair.Triangles, ThroughVariant, Down, flags, null, null)?.Triangle);
    }

    // ── the wiring in LiveBrush, which the helpers above cannot see ──

    private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string here = "")
        => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "Proteus", relative));

    private static string Method(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"no {signature}");
        int open = source.IndexOf('{', at), depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[open..(i + 1)];
        }
        Assert.Fail($"unbalanced {signature}");
        return "";
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-1")]
    public void Pick_reads_each_model_without_every_hidden_part()
    {
        var brush = Source("Gui/LiveBrush.cs");
        Assert.Contains("PickModel(model, exclude, modsRoot, pbd, ray.Origin, ray.Dir, pose, poser, ref pickWorld, out _)",
                        Method(brush, "private void UpdatePick("));
        var pick = Method(brush, "private PickCandidate? PickModel(");
        Assert.Contains("var hidden = HiddenAttributes(model, handle, includeVariants: true);", pick);
        Assert.Contains("PickMeshCache.Key(BodyShapeReader.PathKey(file), shapes, hidden)", pick);
        Assert.Contains("(b, h) => ModelSkinReader.Read(b, shapes, LiveCharacter.GamePathOf(penumbra, name) ?? name, h)", pick);
        Assert.Contains("SeeThroughRaycast(posedBuffer, m.Triangles, origin, dir, [], null, e.Skin)", pick);
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-5")]
    public void Every_target_hit_test_sees_through_the_hidden_triangles()
    {
        var brush = Source("Gui/LiveBrush.cs");
        Assert.Contains("MouseTargetHit(m, RuleFor(moveTools: false, polygonPick: false, hideLocked), out bool overUi)",
                        Method(brush, "private void UpdateBrush("));
        Assert.Contains("MouseTargetHit(m, RuleFor(moveTools: true, polygonClicked != null && polygonPickable != null, hideLocked: false)",
                        Method(brush, "private void UpdateMove("));
        Assert.Contains("=> MouseRayHit(OverUiNow, MouseScreenRay, (o, d) => TargetHitOn(m, world, rule, o, d, hiddenTriangle), out overUi);",
                        brush);
        Assert.DoesNotContain("MouseHitPastLocked", brush);
        // The flags are only ever set where the target is read, never handed to the pick.
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(brush, @"(?m)^\s+hiddenTriangle = ").Count);
    }

    [Fact, Trait("Plan", "AC-pick-hidden-parts-6")]
    public void The_target_leaves_variant_switches_clickable()
        => Assert.Contains("HiddenAttributes(model, handle, includeVariants: false)",
                           Method(Source("Gui/LiveBrush.cs"), "private bool EnsureTarget("));

    // ── edges ──

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-1")]
    public void Untagged_submesh_always_draws()
    {
        var every = Set(Side, Front, Variant);
        var m = ModelSkinReader.Read(Hair(), null, HairPath, every)!;
        Assert.Equal(1, m.TriangleCount);                 // the back strand alone
        Assert.Equal([3, 4, 5], m.Triangles);
        ReadWithMasks(Hair(), out var masks, out var names);
        Assert.Equal([true, false, true], ModelSkinReader.HiddenTriangles(masks, names, every));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-2")]
    public void One_hidden_attribute_hides_a_submesh_that_names_two()
    {
        var bytes = SyntheticModel.Build([Side, Front],
            new SyntheticModel.Mesh("/mt_c0201h0181_hir_a.mtrl", new SyntheticModel.Sub(0b11), new SyntheticModel.Sub(0, OffsetX: 5f)));
        Assert.Equal(1, ModelSkinReader.Read(bytes, null, null, Set(Front))!.TriangleCount);
        ReadWithMasks(bytes, out var masks, out var names);
        Assert.Equal([true, false], ModelSkinReader.HiddenTriangles(masks, names, Set(Front)));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-3")]
    public void Hidden_names_map_by_name_not_bit()
    {
        // The same two parts, the file's attribute table in opposite orders: the name decides, not the bit.
        static byte[] Model(string bit0, string bit1, uint sideMask, uint frontMask) => SyntheticModel.Build([bit0, bit1],
            new SyntheticModel.Mesh("/mt_c0201h0181_hir_a.mtrl",
                new SyntheticModel.Sub(sideMask), new SyntheticModel.Sub(frontMask, OffsetX: 5f)));
        var a = ModelSkinReader.Read(Model(Side, Front, 0b01, 0b10), null, null, Set(Side))!;
        var b = ModelSkinReader.Read(Model(Front, Side, 0b10, 0b01), null, null, Set(Side))!;
        Assert.Equal(a.Triangles, b.Triangles);
        Assert.Equal([3, 4, 5], a.Triangles);   // the side part (first) is gone in both

        // The runtime map numbers them its own way.
        Assert.Equal(Set(Front), ModelSkinReader.HiddenAttributes(0b0011, [(Side, 1), (Front, 4), (Variant, 0)]));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-4")]
    public void Out_of_range_or_unknown_attributes_hide_nothing()
    {
        Assert.Empty(ModelSkinReader.HiddenAttributes(0, [(Side, -1), (Front, 32), ("", 3)]));
        Assert.Equal(Set(Variant), ModelSkinReader.HiddenAttributes(0, [(Side, -1), (Variant, 31)]));

        var all = ModelSkinReader.Read(Hair(), null, HairPath)!;
        var unknown = ModelSkinReader.Read(Hair(), null, HairPath, Set("atrx_not_in_this_file"))!;
        Assert.Equal(all.Triangles, unknown.Triangles);
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-5")]
    public void Filter_caused_null_is_cached()
    {
        var bytes = SyntheticModel.Build([Side],
            new SyntheticModel.Mesh("/mt_c0201h0181_hir_a.mtrl", new SyntheticModel.Sub(0b1), new SyntheticModel.Sub(0b1, OffsetX: 5f)));
        var side = Set(Side);
        Assert.Null(ModelSkinReader.Read(bytes, null, null, side));

        var cache = new LiveBrush.PickMeshCache();
        int got = 0;
        byte[] Bytes() { got++; return bytes; }
        var key = LiveBrush.PickMeshCache.Key("hair.mdl", [], side);
        Assert.Null(cache.Get(key, Bytes, (b, h) => ModelSkinReader.Read(b, null, null, h), side));
        Assert.Null(cache.Get(key, Bytes, (b, h) => ModelSkinReader.Read(b, null, null, h), side));
        Assert.Equal(1, got);
        // The pick probe tells this apart from an unreadable file (EDGE-21: excluded "all-hidden").
        Assert.True(cache.KnownEmpty(key));
    }

    // ── #210: a file saved under the same name is picked by its new shape ─────────────────────────────────────

    /// <summary>A model file that can be replaced, counting how often it is looked at and read.</summary>
    private sealed class SavedFile(byte[] bytes)
    {
        private readonly LiveBrush.PickMeshCache cache = new();
        public byte[]? Bytes = bytes;
        public LiveBrush.PickStamp? Stamp = new(1, DateTime.UnixEpoch);
        public int Stats, Reads;
        public Action? OnRead;

        public void Save(byte[]? now)
        {
            Bytes = now;
            Stamp = now == null ? null : new(now.Length, (Stamp?.WriteUtc ?? DateTime.UnixEpoch).AddSeconds(1));
        }

        public int? Triangles(long now, params string[] hidden)
        {
            var set = Set(hidden);
            return cache.Get(LiveBrush.PickMeshCache.Key("hair.mdl", [], set),
                () => { Reads++; var b = Bytes; OnRead?.Invoke(); return b; },
                (b, h) => ModelSkinReader.Read(b, null, null, h), set,
                () => { Stats++; return Stamp; }, now)?.Mesh.TriangleCount;
        }
    }

    private static byte[] Subs(params uint[] masks)
        => SyntheticModel.Build([Side], new SyntheticModel.Mesh("/mt_c0201h0181_hir_a.mtrl",
            masks.Select((m, i) => new SyntheticModel.Sub(m, OffsetX: i * 5f)).ToArray()));

    [Fact, Trait("Plan", "AC-issue-sweep-e-11")]
    public void ChangedStamp_ReReads()
    {
        // [AC-issue-sweep-e-11]
        var file = new SavedFile(Subs(0));
        int before = file.Triangles(0)!.Value;
        file.Save(Subs(0, 0));
        Assert.Equal(before, file.Triangles(500));
        Assert.Equal(before * 2, file.Triangles(1000));
        // Gone: nothing to pick, and picked again once it is back.
        file.Save(null);
        Assert.Null(file.Triangles(2000));
        file.Save(Subs(0));
        Assert.Equal(before, file.Triangles(2001));
    }

    [Fact, Trait("Plan", "EDGE-issue-sweep-e-17")]
    public void SameStamp_NoReRead_OneStatPerSecond()
    {
        // [EDGE-issue-sweep-e-17]
        var file = new SavedFile(Subs(0));
        for (long now = 0; now < 3000; now += 16) Assert.NotNull(file.Triangles(now));
        Assert.Equal(1, file.Reads);
        Assert.InRange(file.Stats, 2, 3);
    }

    [Fact, Trait("Plan", "EDGE-issue-sweep-e-32")]
    public void EmptyEntry_ReReadOnNewStamp()
    {
        // [EDGE-issue-sweep-e-32] The hidden switch emptied the model; the saved one has a part it leaves.
        var file = new SavedFile(Subs(0b1));
        Assert.Null(file.Triangles(0, Side));
        Assert.Null(file.Triangles(16, Side));
        Assert.Equal(1, file.Reads);
        file.Save(Subs(0b1, 0));
        Assert.NotNull(file.Triangles(1000, Side));
    }

    [Fact, Trait("Plan", "EDGE-issue-sweep-e-32")]
    public void StampReadBeforeBytes()
    {
        // [EDGE-issue-sweep-e-32] Replaced while being read: the old bytes are not kept as the new file's.
        var file = new SavedFile(Subs(0));
        file.OnRead = () => { file.OnRead = null; file.Save(Subs(0, 0)); };
        int old = file.Triangles(0)!.Value;
        Assert.Equal(old * 2, file.Triangles(1000));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-6")]
    public void Missing_bytes_are_not_cached()
    {
        var cache = new LiveBrush.PickMeshCache();
        int got = 0;
        byte[]? Bytes() { got++; return null; }
        var key = LiveBrush.PickMeshCache.Key("gone.mdl", [], Set());
        Assert.Null(cache.Get(key, Bytes, (b, h) => ModelSkinReader.Read(b, null, null, h), Set()));
        Assert.Null(cache.Get(key, Bytes, (b, h) => ModelSkinReader.Read(b, null, null, h), Set()));
        Assert.Equal(2, got);
        Assert.False(cache.KnownEmpty(key));   // the probe calls this "unreadable", not "all-hidden"
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-7")]
    public void Shape_keys_still_apply_to_kept_triangles()
    {
        // Mesh 0: the kept submesh (vertices 0–2), the hidden one (3–5), then one spare (6). The shape rewires slot 0 → 6.
        var bytes = SyntheticModel.Build([Side],
            [new SyntheticModel.Mesh("/mt_c0201h0181_hir_a.mtrl", new SyntheticModel.Sub(0), new SyntheticModel.Sub(1, OffsetX: 5f)) { Spares = 1 }],
            SyntheticModel.V6, [new SyntheticModel.Shape("shp_a", 0, [(0, 6)])]);
        var m = ModelSkinReader.Read(bytes, Set("shp_a"), null, Set(Side), out var masks, out _)!;
        Assert.Equal(1, m.TriangleCount);
        Assert.Equal([6, 1, 2], m.Triangles);
        Assert.Equal([0, 1, 2], m.BaseTriangles);
        Assert.Equal([0u], masks);
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-8")]
    public void No_hidden_set_is_identical_to_today()
    {
        foreach (var (_, bytes, shapes) in ParityFixtures())
        {
            var today = ModelSkinReader.Read(bytes, shapes, ParityPath);
            AssertSame(today, ModelSkinReader.Read(bytes, shapes, ParityPath, null));
            AssertSame(today, ModelSkinReader.Read(bytes, shapes, ParityPath, Set()));
        }
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-9")]
    public void Hidden_set_order_does_not_change_the_key()
        => Assert.Equal(LiveBrush.PickMeshCache.Key("p", ["s"], ["b", "a"]), LiveBrush.PickMeshCache.Key("p", ["s"], ["a", "b"]));

    /// <summary>Where mesh <paramref name="mesh"/>'s 36-byte header starts in <paramref name="bytes"/>.</summary>
    private static int MeshHeader(byte[] bytes, int mesh) => SecondSkinWriter.Parse(bytes).MeshStart + mesh * 36;

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-10")]
    public void Corrupt_submesh_range_is_bounded()
    {
        // A submesh count running far past the table: only the file's own submeshes are read.
        var many = Hair();
        BitConverter.TryWriteBytes(many.AsSpan(MeshHeader(many, 0) + 12), (ushort)0xFFFF);
        var m = ModelSkinReader.Read(many, null, HairPath, Set(Side))!;
        Assert.Equal([3, 4, 5, 6, 7, 8], m.Triangles);   // the strand still goes, the rest stay

        // The file declares fewer submeshes than the mesh lists: the record past that count is not the file's, so the
        // variant strand it would tag is read untagged — kept, mask 0.
        var short2 = Hair();
        BitConverter.TryWriteBytes(short2.AsSpan(SecondSkinWriter.Parse(short2).Mh + 8), (ushort)2);
        var kept = ModelSkinReader.Read(short2, null, HairPath, Set(Variant), out var shortMasks, out _)!;
        Assert.Equal(3, kept.TriangleCount);
        Assert.Equal(0u, shortMasks[2]);

        // A first submesh beyond the table: no ranges, nothing hidden, nothing thrown.
        var beyond = Hair();
        BitConverter.TryWriteBytes(beyond.AsSpan(MeshHeader(beyond, 0) + 10), (ushort)50);
        Assert.Equal(3, ModelSkinReader.Read(beyond, null, HairPath, Set(Side))!.TriangleCount);

        // Two submeshes made to overlap: deterministic, no throw.
        var overlap = Hair();
        var src = SecondSkinWriter.Parse(overlap);
        BitConverter.TryWriteBytes(overlap.AsSpan(src.SubmeshStart + 16), 0u);   // the back strand now starts at 0 too
        var o1 = ModelSkinReader.Read(overlap, null, HairPath, Set(Side), out var om1, out _);
        var o2 = ModelSkinReader.Read(overlap, null, HairPath, Set(Side), out var om2, out _);
        AssertSame(o1, o2);
        Assert.Equal(om1, om2);
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-11")]
    public void Unreadable_bytes_are_not_cached_and_retried()
    {
        var cache = new LiveBrush.PickMeshCache();
        int got = 0, reads = 0;
        byte[] Bytes() { got++; return [1, 2, 3]; }
        SkinnedMesh? Read(byte[] b, IReadOnlySet<string>? h) { reads++; return ModelSkinReader.Read(b, null, null, h); }
        var side = Set(Side);
        var key = LiveBrush.PickMeshCache.Key("torn.mdl", [], side);
        Assert.Null(cache.Get(key, Bytes, Read, side));
        Assert.Null(cache.Get(key, Bytes, Read, side));
        Assert.Equal(2, got);
        Assert.Equal(4, reads);   // filtered then unfiltered, each time
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-12")]
    public void Target_ray_through_hidden_only_is_no_hit()
    {
        var hair = ReadWithMasks(Hair(), out var masks, out var names);
        var flags = ModelSkinReader.HiddenTriangles(masks, names, Set(Side, Variant));
        // Through the variant strand alone: hit while drawn, nothing at all once it is hidden.
        Assert.Equal(2, LiveBrush.SeeThroughRaycast(hair.Positions, hair.Triangles, ThroughVariant, Down, [], null, null)?.Triangle);
        Assert.Null(LiveBrush.SeeThroughRaycast(hair.Positions, hair.Triangles, ThroughVariant, Down, flags, null, null));
        // Through a hidden strand in front of a drawn one: the drawn one.
        Assert.Equal(1, LiveBrush.SeeThroughRaycast(hair.Positions, hair.Triangles, ThroughStrand, Down, flags, null, null)?.Triangle);
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-13")]
    public void Variant_off_stays_hittable_non_variant_hidden_is_see_through()
    {
        var hair = ReadWithMasks(Hair(), out var masks, out var names);
        var live = ModelSkinReader.HiddenAttributes(0b010, [(Side, 0), (Front, 1), (Variant, 2)], includeVariants: false);
        var flags = ModelSkinReader.HiddenTriangles(masks, names, live);
        Assert.Equal(2, LiveBrush.SeeThroughRaycast(hair.Positions, hair.Triangles, ThroughVariant, Down, flags, null, null)?.Triangle);
        Assert.Equal(1, LiveBrush.SeeThroughRaycast(hair.Positions, hair.Triangles, ThroughStrand, Down, flags, null, null)?.Triangle);
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-14")]
    public void Skin_still_stops_the_target_ray()
    {
        // Triangle 0 is skin in front (z 1), triangle 1 cloth behind it (z 0).
        Vector3[] posed = [new(0, 0, 1), new(1, 0, 1), new(1, 1, 1), new(0, 0, 0), new(1, 0, 0), new(1, 1, 0)];
        int[] tris = [0, 1, 2, 3, 4, 5];
        bool[] skin = [true, false];
        Assert.Null(LiveBrush.SeeThroughRaycast(posed, tris, ThroughStrand, Down, [], null, skin));
        Assert.Equal(1, LiveBrush.SeeThroughRaycast(posed, tris, ThroughStrand, Down, [true, false], null, skin)?.Triangle);
        // And the accept filter still composes with the hidden flags.
        Assert.Null(LiveBrush.SeeThroughRaycast(posed, tris, ThroughStrand, Down, [true, false], t => t != 1, skin));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-15")]
    public void Masks_align_with_triangles()
    {
        var hair = ReadWithMasks(Hair(), out var masks, out var names);
        Assert.Equal(hair.TriangleCount, masks.Length);
        Assert.Equal([0b001u, 0u, 0b100u], masks);
        Assert.Equal([Side, Front, Variant], names);

        var none = Hair();
        BitConverter.TryWriteBytes(none.AsSpan(MeshHeader(none, 0) + 12), (ushort)0);   // no submeshes listed
        var m = ModelSkinReader.Read(none, null, HairPath, null, out var nm, out var nn)!;
        Assert.Equal(m.TriangleCount, nm.Length);
        Assert.All(nm, x => Assert.Equal(0u, x));
        Assert.DoesNotContain(true, ModelSkinReader.HiddenTriangles(nm, nn, Set(Side, Variant)));
    }

    [Fact, Trait("Plan", "EDGE-pick-hidden-parts-16")]
    public void See_through_memo_rebuilds_only_on_change()
    {
        ReadWithMasks(Hair(), out var masks, out var names);
        var memo = new LiveBrush.SeeThroughMemo();
        var t1 = new object();

        var first = memo.Get(t1, masks, names, Set(Side));
        Assert.Same(first, memo.Get(t1, masks, names, Set(Side)));
        Assert.NotSame(first, memo.Get(t1, masks, names, Set(Side, Variant)));

        // Another read — even one equal in value — is another target.
        var a = memo.Get(Tuple.Create(masks), masks, names, Set(Side));
        var b = memo.Get(Tuple.Create(masks), masks, names, Set(Side));
        Assert.NotSame(a, b);

        // An empty read gives no flags; every result is empty or one flag per triangle.
        Assert.Empty(memo.Get(new object(), [], [], Set(Side)));
        foreach (var flags in new[] { first, a, b }) Assert.True(flags.Length is 0 || flags.Length == masks.Length);
    }
}
