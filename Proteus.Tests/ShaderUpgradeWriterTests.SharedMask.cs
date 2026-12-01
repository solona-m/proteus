using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Proteus.Services;
using Xunit;
using static Proteus.Services.ShaderUpgradePlan;
using Kit = Proteus.Tests.ShaderUpgradeTestKit;
using MaskEntry = Proteus.Services.ShaderUpgradeWriter.MaskEntry;
using FileEntry = Proteus.Services.ShaderUpgradeWriter.FileEntry;
using OwnerRef = Proteus.Services.ShaderUpgradeWriter.OwnerRef;

namespace Proteus.Tests;

/// <summary>
/// #119: two upgraded diffuse materials on one <c>_s</c> share one content-addressed mask and, where their containers
/// overlap, one redirect. Undoing (or failing, or re-planning) one of them must leave the redirect the other still needs.
/// </summary>
public partial class ShaderUpgradeWriterTests
{
    private const string A = "a.mtrl", B = "b.mtrl", S = "s.tex";

    private static Dictionary<string, string> Ships(params (string Game, string File)[] files)
        => files.ToDictionary(f => f.Game, f => f.File);

    /// <summary>a (top) and b (legs) on one _s, in default data or in option Colour/Red.</summary>
    private static string Twin(Kit kit, string name, bool inOption)
    {
        var files = Ships((Kit.TopPath, A), (Kit.DwnPath, B), (Kit.SpecPath, S));
        var mod = inOption ? kit.Mod(name, null, ("Colour", "Single", [("Red", files)])) : kit.Mod(name, files);
        Kit.Put(mod, A, Kit.FormB());
        Kit.Put(mod, B, Kit.FormB());
        Kit.Put(mod, S, Kit.Fixture("legacy_spec_s.tex"));
        return mod;
    }

    private static Worn WornA(string mod) => Kit.Worn(Kit.TopPath, mod, A);
    private static Worn WornB(string mod) => Kit.Worn(Kit.DwnPath, mod, B);
    private static Func<string, string?> AnyS(string mod) => _ => Path.Combine(mod, S);

    private static HairPortPlan.Owner OwnerOf(string mod, string? option)
        => HairPortPlan.ReadOwners(mod)!.Single(o => option == null ? o.IsDefault : o.Option == option);

    private static string? Served(string mod, string? option, string game)
        => HairPortPlan.FileFor(OwnerOf(mod, option), game)?.Replace('\\', '/');

    private static MaskEntry MaskOf(string mod, string rel)
        => ShaderUpgradeWriter.ReadRecord(mod)!.Files.Single(f => f.Rel == rel).Mask!;

    private static void AssertShared(string mod)
    {
        var (ma, mb) = (MaskOf(mod, A), MaskOf(mod, B));
        Assert.Equal(ma.Rel, mb.Rel, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(ma.GamePath, mb.GamePath, StringComparer.OrdinalIgnoreCase);
    }

    private static bool NoMaskFolder(string mod)
    {
        var dir = Path.Combine(mod, "Shader Upgrade");
        return !Directory.Exists(dir) || !Directory.EnumerateFiles(dir).Any();
    }

    [Theory]
    [Trait("Plan", "AC-gh119-shared-mask-undo-1")]
    [Trait("Plan", "EDGE-gh119-shared-mask-undo-7")]
    [InlineData(false, A)]
    [InlineData(false, B)]
    [InlineData(true, A)]
    [InlineData(true, B)]
    public void Undoing_one_sibling_keeps_the_shared_mask_redirect_for_the_other(bool inOption, string first)
    {
        using var kit = new Kit();
        var mod = Twin(kit, "Twin", inOption);
        var shipped = Redirects(mod);
        Assert.Equal(2, kit.Upgrade(mod, [WornA(mod), WornB(mod)], AnyS(mod)).Written.Count);
        AssertShared(mod);
        var mask = MaskOf(mod, A);
        var other = first == A ? B : A;
        var option = inOption ? "Red" : null;

        Assert.Equal(ShaderUpgradeWriter.Undone.Restored, ShaderUpgradeWriter.RevertOrForget(mod, first, false, out _));
        Assert.Equal(Kit.FormB(), Kit.Get(mod, first));
        Assert.True(ShaderUpgradeWriter.IsUpgraded(mod, other));
        Assert.Equal(mask.GamePath, MaskSlotPath(Kit.Get(mod, other)));
        Assert.Equal(mask.Rel, Served(mod, option, mask.GamePath), StringComparer.OrdinalIgnoreCase);
        Assert.True(TextureLoader.IsCompleteTex(Path.Combine(mod, mask.Rel)));
        Assert.Equal(other, Assert.Single(ShaderUpgradeWriter.ReadRecord(mod)!.Files).Rel);

        Assert.Equal(ShaderUpgradeWriter.Undone.Restored, ShaderUpgradeWriter.RevertOrForget(mod, other, false, out _));
        Assert.Equal(shipped, Redirects(mod));
    }

    [Fact]
    [Trait("Plan", "AC-gh119-shared-mask-undo-2")]
    public void Undoing_the_last_sibling_takes_the_redirect_and_mask_out()
    {
        using var kit = new Kit();
        var mod = Twin(kit, "Twin", inOption: false);
        var shipped = Redirects(mod);
        kit.Upgrade(mod, [WornA(mod), WornB(mod)], AnyS(mod));
        AssertShared(mod);
        ShaderUpgradeWriter.RevertOrForget(mod, B, false, out _);
        ShaderUpgradeWriter.RevertOrForget(mod, A, false, out _);
        Assert.Equal(shipped, Redirects(mod));
        Assert.False(Directory.Exists(Path.Combine(mod, "Shader Upgrade")));
        Assert.Equal(Kit.FormB(), Kit.Get(mod, A));
        Assert.Equal(Kit.FormB(), Kit.Get(mod, B));
        Assert.Empty(ShaderUpgradeWriter.ReadRecord(mod)?.Files ?? []);
    }

    [Fact]
    [Trait("Plan", "AC-gh119-shared-mask-undo-3")]
    public void A_failed_new_sibling_keeps_a_redirect_one_written_earlier_owns_and_drops_its_own()
    {
        using var kit = new Kit();
        var mod = kit.Mod("Split", null, ("Colour", "Single", [
            ("Red", Ships((Kit.TopPath, A), (Kit.DwnPath, B), (Kit.SpecPath, S))),
            ("Blue", Ships((Kit.DwnPath, B), (Kit.SpecPath, S)))]));
        Kit.Put(mod, A, Kit.FormB());
        Kit.Put(mod, B, Kit.FormB());
        Kit.Put(mod, S, Kit.Fixture("legacy_spec_s.tex"));
        var shipped = Redirects(mod);

        Assert.Equal([A], kit.Upgrade(mod, [WornA(mod)], AnyS(mod)).Written);
        var mask = MaskOf(mod, A);
        Assert.Equal(mask.Rel, Served(mod, "Red", mask.GamePath), StringComparer.OrdinalIgnoreCase);
        Assert.Null(Served(mod, "Blue", mask.GamePath));

        ShaderUpgradeWriter.Outcome outcome;
        ShaderUpgradeWriter.AfterStep = s => { if (s == "redirects") throw new IOException("disk full"); };
        try { outcome = kit.Upgrade(mod, [WornB(mod)], AnyS(mod)); }
        finally { ShaderUpgradeWriter.AfterStep = null; }

        Assert.Equal((B, LeftReason.WriteFailed), Assert.Single(outcome.Left));
        Assert.Equal(Kit.FormB(), Kit.Get(mod, B));
        Assert.True(ShaderUpgradeWriter.IsUpgraded(mod, A));
        Assert.Equal(mask.Rel, Served(mod, "Red", mask.GamePath), StringComparer.OrdinalIgnoreCase);   // a owns it
        Assert.Null(Served(mod, "Blue", mask.GamePath));                                                   // only b did
        Assert.True(File.Exists(Path.Combine(mod, mask.Rel)));
        Assert.Equal(A, Assert.Single(ShaderUpgradeWriter.ReadRecord(mod)!.Files).Rel);

        ShaderUpgradeWriter.RevertOrForget(mod, A, false, out _);
        Assert.Equal(shipped, Redirects(mod));
        Assert.True(NoMaskFolder(mod));
    }

    [Theory]
    [Trait("Plan", "AC-gh119-shared-mask-undo-4")]
    [InlineData(A)]
    [InlineData(B)]
    public void Shared_mask_redirect_is_kept_only_in_containers_a_sibling_still_owns(string first)
    {
        using var kit = new Kit();
        var mod = kit.Mod("Split", null, ("Colour", "Single", [
            ("Red", Ships((Kit.TopPath, A), (Kit.DwnPath, B), (Kit.SpecPath, S))),
            ("Blue", Ships((Kit.TopPath, A), (Kit.SpecPath, S)))]));
        Kit.Put(mod, A, Kit.FormB());
        Kit.Put(mod, B, Kit.FormB());
        Kit.Put(mod, S, Kit.Fixture("legacy_spec_s.tex"));
        var shipped = Redirects(mod);
        Assert.Equal(2, kit.Upgrade(mod, [WornA(mod), WornB(mod)], AnyS(mod)).Written.Count);
        AssertShared(mod);
        var mask = MaskOf(mod, A);

        ShaderUpgradeWriter.RevertOrForget(mod, first, false, out _);
        if (first == A)
        {
            Assert.Null(Served(mod, "Blue", mask.GamePath));                                                // only a owned Blue
            Assert.Equal(mask.Rel, Served(mod, "Red", mask.GamePath), StringComparer.OrdinalIgnoreCase);   // b owns Red
        }
        else
        {
            Assert.Equal(mask.Rel, Served(mod, "Red", mask.GamePath), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(mask.Rel, Served(mod, "Blue", mask.GamePath), StringComparer.OrdinalIgnoreCase);
        }
        ShaderUpgradeWriter.RevertOrForget(mod, first == A ? B : A, false, out _);
        Assert.Equal(shipped, Redirects(mod));
        Assert.True(NoMaskFolder(mod));
    }

    [Fact]
    [Trait("Plan", "AC-gh119-shared-mask-undo-5")]
    [Trait("Plan", "EDGE-gh119-shared-mask-undo-5")]
    public void An_author_update_of_one_sibling_keeps_the_others_mask_redirect()
    {
        using var kit = new Kit();
        var mod = Twin(kit, "Twin", inOption: false);
        var shipped = Redirects(mod);
        kit.Upgrade(mod, [WornA(mod), WornB(mod)], AnyS(mod));
        AssertShared(mod);
        var mask = MaskOf(mod, A);

        Kit.Put(mod, B, Kit.FormA());   // the author's update: an index/mask material, no mask
        Assert.Equal([B], kit.Upgrade(mod, [WornB(mod)], AnyS(mod)).Written);

        Assert.Equal("character.shpk", CharacterShaderUpgrade.ShaderOf(Kit.Get(mod, B)));
        Assert.Null(ShaderUpgradeWriter.ReadRecord(mod)!.Files.Single(f => f.Rel == B).Mask);
        Assert.True(ShaderUpgradeWriter.IsUpgraded(mod, A));
        Assert.Equal(mask.Rel, Served(mod, null, mask.GamePath), StringComparer.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(mod, mask.Rel)));

        ShaderUpgradeWriter.RevertOrForget(mod, B, false, out _);
        ShaderUpgradeWriter.RevertOrForget(mod, A, false, out _);
        Assert.Equal(shipped, Redirects(mod));
        Assert.True(NoMaskFolder(mod));
    }

    [Fact]
    [Trait("Plan", "AC-gh119-shared-mask-undo-5")]
    [Trait("Plan", "EDGE-gh119-shared-mask-undo-6")]
    public void A_pending_sibling_replanned_with_another_mask_keeps_the_old_mask_for_the_other()
    {
        using var kit = new Kit();
        var mod = Twin(kit, "Twin", inOption: false);
        var shipped = Redirects(mod);
        Assert.Equal([A], kit.Upgrade(mod, [WornA(mod)], AnyS(mod)).Written);
        var oldMask = MaskOf(mod, A);

        ShaderUpgradeWriter.AfterStep = s => { if (s == "redirects") throw new CrashSim(); };
        try { kit.Upgrade(mod, [WornB(mod)], AnyS(mod)); } catch (CrashSim) { }
        finally { ShaderUpgradeWriter.AfterStep = null; }
        Assert.True(ShaderUpgradeWriter.ReadRecord(mod)!.Files.Single(f => f.Rel == B).Pending);

        var plan = kit.Plan([WornB(mod)], AnyS(mod), MaskGloss.MidConstant);
        Assert.Single(ShaderUpgradeWriter.Apply(mod, plan.PerMod[0].Writes, () => true, Kit.WriteTex, TexEncoding.Uncompressed).Written);
        var newMask = MaskOf(mod, B);
        Assert.NotEqual(oldMask.GamePath, newMask.GamePath, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(oldMask.Rel, Served(mod, null, oldMask.GamePath), StringComparer.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(mod, oldMask.Rel)));
        Assert.True(ShaderUpgradeWriter.IsUpgraded(mod, A));
        Assert.Equal(newMask.Rel, Served(mod, null, newMask.GamePath), StringComparer.OrdinalIgnoreCase);

        ShaderUpgradeWriter.RevertOrForget(mod, B, false, out _);
        ShaderUpgradeWriter.RevertOrForget(mod, A, false, out _);
        Assert.Equal(shipped, Redirects(mod));
        Assert.True(NoMaskFolder(mod));
    }

    /// <summary>The material with its whole <c>_s</c> game path replaced in place (same length, exactly one copy).</summary>
    private static byte[] WithSpecDir(byte[] mtrl, string fromSpecPath, string toSpecPath)
    {
        Assert.Equal(fromSpecPath.Length, toSpecPath.Length);
        var from = Encoding.ASCII.GetBytes(fromSpecPath);
        var to = Encoding.ASCII.GetBytes(toSpecPath);
        var hits = new List<int>();
        for (int i = 0; i + from.Length <= mtrl.Length; i++)
            if (mtrl.AsSpan(i, from.Length).SequenceEqual(from)) hits.Add(i);
        var at = Assert.Single(hits);
        var copy = (byte[])mtrl.Clone();
        to.CopyTo(copy, at);
        return copy;
    }

    [Fact]
    [Trait("Plan", "EDGE-gh119-shared-mask-undo-2")]
    public void Same_mask_file_on_two_game_paths_undoes_each_redirect_on_its_own()
    {
        using var kit = new Kit();
        var spec2 = Kit.SpecPath.Replace("e6024/texture", "e6025/texture");
        Assert.NotEqual(Kit.SpecPath, spec2);
        var mod = kit.Mod("Apart", Ships((Kit.TopPath, A), (Kit.DwnPath, B), (Kit.SpecPath, S), (spec2, S)));
        Kit.Put(mod, A, Kit.FormB());
        Kit.Put(mod, B, WithSpecDir(Kit.FormB(), Kit.SpecPath, spec2));
        Kit.Put(mod, S, Kit.Fixture("legacy_spec_s.tex"));
        var shipped = Redirects(mod);

        Assert.Equal(2, kit.Upgrade(mod, [WornA(mod), WornB(mod)], AnyS(mod)).Written.Count);
        var (ma, mb) = (MaskOf(mod, A), MaskOf(mod, B));
        Assert.Equal(ma.Rel, mb.Rel, StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual(ma.GamePath, mb.GamePath, StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual(MaskSlotPath(Kit.Get(mod, A)), MaskSlotPath(Kit.Get(mod, B)));
        Assert.Single(Directory.GetFiles(Path.Combine(mod, "Shader Upgrade")));

        ShaderUpgradeWriter.RevertOrForget(mod, B, false, out _);
        Assert.Null(Served(mod, null, mb.GamePath));
        Assert.Equal(ma.Rel, Served(mod, null, ma.GamePath), StringComparer.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(mod, ma.Rel)));

        ShaderUpgradeWriter.RevertOrForget(mod, A, false, out _);
        Assert.Equal(shipped, Redirects(mod));
        Assert.True(NoMaskFolder(mod));
    }

    private static FileEntry Sib(string rel, string maskRel, string? game, params OwnerRef?[]? owners)
        => new() { Rel = rel, Mask = new MaskEntry { Rel = maskRel, GamePath = game!, Owners = owners == null ? null! : owners.ToList()! } };

    private static OwnerRef Own(string? group, string? option) => new() { Group = group!, Option = option! };

    [Fact]
    [Trait("Plan", "EDGE-gh119-shared-mask-undo-1")]
    [Trait("Plan", "EDGE-gh119-shared-mask-undo-2")]
    [Trait("Plan", "EDGE-gh119-shared-mask-undo-3")]
    public void OwnedByAnother_matches_same_file_same_game_path_same_container_only()
    {
        const string rel = "Shader Upgrade/abc_mask.tex", game = "chara/equipment/e6024/texture/dt_abc_mask.tex";
        var mask = new MaskEntry { Rel = rel, GamePath = game };
        bool Owned(FileEntry sibling, OwnerRef owner, FileEntry? self = null)
            => ShaderUpgradeWriter.OwnedByAnother(new ShaderUpgradeWriter.Record { Files = [sibling] }, mask, owner, self);

        var pending = Sib("x.mtrl", rel, game, Own("Colour", "Red"));
        pending.Pending = true;
        Assert.True(Owned(pending, Own("Colour", "Red")));                                                     // (1)
        Assert.False(Owned(Sib("x.mtrl", rel, "chara/other/dt_abc_mask.tex", Own("Colour", "Red")), Own("Colour", "Red")));   // (2)
        Assert.True(Owned(Sib("x.mtrl", rel, game.Replace('/', '\\').ToUpperInvariant(), Own("Colour", "Red")), Own("Colour", "Red")));
        Assert.True(Owned(Sib("x.mtrl", rel, game, Own("COLOUR", "red")), Own("Colour", "Red")));            // (3)
        Assert.True(Owned(Sib("x.mtrl", rel, game, Own("", "")), Own("", "x")));
        Assert.False(Owned(Sib("x.mtrl", rel, game, Own("Colour", "Blue")), Own("Colour", "Red")));
        Assert.False(Owned(Sib("x.mtrl", rel, game, Own("Other", "Red")), Own("Colour", "Red")));
        Assert.False(Owned(Sib("x.mtrl", rel, game, Own(null, "Red")), Own("Colour", "Red")));
        Assert.False(Owned(Sib("x.mtrl", rel, game, Own("Colour", null)), Own("Colour", "Red")));
        var self = Sib("x.mtrl", rel, game, Own("Colour", "Red"));
        Assert.False(Owned(self, Own("Colour", "Red"), self));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh119-shared-mask-undo-4")]
    public void OwnedByAnother_never_matches_or_throws_on_author_controlled_nulls()
    {
        const string rel = "Shader Upgrade/abc_mask.tex", game = "chara/x/dt_abc_mask.tex";
        var mask = new MaskEntry { Rel = rel, GamePath = game };
        foreach (var sib in new[]
                 {
                     Sib("x.mtrl", rel, game, null), Sib("x.mtrl", rel, null, Own("Colour", "Red")),
                     Sib("x.mtrl", rel, game, Own(null, "Red")), Sib("x.mtrl", rel, game, Own("Colour", null)),
                     Sib("x.mtrl", rel, game, [null]),
                 })
            Assert.False(ShaderUpgradeWriter.OwnedByAnother(new ShaderUpgradeWriter.Record { Files = [sib] }, mask, Own("Colour", "Red"), null));
    }

    [Fact]
    [Trait("Plan", "EDGE-gh119-shared-mask-undo-4")]
    public void A_record_with_null_entries_reads_without_throwing()
    {
        using var kit = new Kit();
        var mod = kit.Dress("D", Kit.FormB(), withSpec: true);
        Assert.True(kit.Upgrade(mod, WornRed(mod), _ => Spec(mod)).ChangedAny);
        PatchRecord(mod, n =>
        {
            n["Files"]!.AsArray().Add(null);
            n["Files"]!.AsArray().Add(new JsonObject { ["Rel"] = null, ["SourceSha8"] = "x" });
            n["Files"]!.AsArray().Add(new JsonObject { ["Rel"] = "", ["SourceSha8"] = "x" });
            n["Declined"] = new JsonArray(null, "", "x.mtrl");
        });

        var record = ShaderUpgradeWriter.ReadRecord(mod);

        Assert.Equal(Red, Assert.Single(record!.Files).Rel);
        Assert.Equal(["x.mtrl"], record.Declined);
        Assert.Equal(ShaderUpgradeWriter.Undone.Restored, ShaderUpgradeWriter.RevertOrForget(mod, Red, false, out _));
    }

    [Theory]
    [Trait("Plan", "EDGE-gh119-shared-mask-undo-4")]
    [InlineData("Files")]
    [InlineData("Declined")]
    public void A_record_with_a_null_list_reads_without_throwing(string list)
    {
        using var kit = new Kit();
        var mod = kit.Dress("D", Kit.FormB(), withSpec: true);
        Assert.True(kit.Upgrade(mod, WornRed(mod), _ => Spec(mod)).ChangedAny);
        PatchRecord(mod, n => n[list] = null);

        var record = ShaderUpgradeWriter.ReadRecord(mod);

        Assert.NotNull(record);
        Assert.Equal(list == "Files" ? 0 : 1, record!.Files.Count);
        Assert.Empty(record.Declined);
    }

    private static void PatchRecord(string mod, Action<JsonNode> edit)
    {
        var at = Path.Combine(mod, "Proteus", ShaderUpgradeWriter.RecordFile);
        var node = JsonNode.Parse(File.ReadAllText(at))!;
        edit(node);
        File.WriteAllText(at, node.ToJsonString());
    }

    [Theory]
    [Trait("Plan", "EDGE-gh119-shared-mask-undo-4")]
    [InlineData("owners")]
    [InlineData("group")]
    [InlineData("option")]
    [InlineData("gamepath")]
    public void Null_fields_in_an_author_controlled_record_are_skipped_never_thrown_on(string field)
    {
        using var kit = new Kit();
        var mod = kit.Dress("D", Kit.FormB(), withSpec: true);
        Assert.True(kit.Upgrade(mod, WornRed(mod), _ => Spec(mod)).ChangedAny);
        var entry = ShaderUpgradeWriter.ReadRecord(mod)!.Files.Single();
        var (maskGame, maskRel) = (entry.Mask!.GamePath, entry.Mask.Rel);
        Assert.Equal(maskRel, Served(mod, "Red", maskGame), StringComparer.OrdinalIgnoreCase);

        PatchRecord(mod, n =>
        {
            var m = n["Files"]![0]!["Mask"]!;
            switch (field)
            {
                case "owners": m["Owners"] = null; break;
                case "group": m["Owners"]![0]!["Group"] = null; break;
                case "option": m["Owners"]![0]!["Option"] = null; break;
                default: m["GamePath"] = null; break;
            }
        });

        var undone = ShaderUpgradeWriter.RevertOrForget(mod, Red, false, out _);

        Assert.Equal(ShaderUpgradeWriter.Undone.Restored, undone);
        Assert.Equal(Kit.FormB(), Kit.Get(mod, Red));
        Assert.Empty(ShaderUpgradeWriter.ReadRecord(mod)?.Files ?? []);
        // Skipped, not removed: the original redirect still names the mask, which is kept because it is named.
        Assert.Equal(maskRel, Served(mod, "Red", maskGame), StringComparer.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(mod, maskRel)));
    }
}
