using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Switches deleted in Penumbra: the user's report was that a switch made in Proteus and then deleted in Penumbra left
/// the piece flagged "author switch", <c>parts.json</c> still listed it, and a new switch on the piece stacked a second
/// letter (and wrote the deleted option back). The cleanup clears what is left of such switches, and nothing else.
/// </summary>
public partial class MeshToggleServiceTests
{
    private static readonly string OwnGroup = MeshToggleService.GroupNameFor("Body");

    private static string MetaPath(Mod mod) => Path.Combine(mod.Root, "meta.json");
    private static string RecordPath(Mod mod) => Path.Combine(mod.Root, "Proteus", MeshToggleService.RecordFile);
    private static string BackupPath(Mod mod, string rel = ModelRel)
        => Path.Combine(mod.Root, "Proteus", MeshToggleService.BackupSubdir, rel.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Edit the manifest the way Penumbra's own editor would leave it.</summary>
    private static void EditManifest(Mod mod, Action<JsonObject> edit)
    {
        var root = JsonNode.Parse(File.ReadAllText(MetaPath(mod)))!.AsObject();
        edit(root);
        File.WriteAllText(MetaPath(mod), root.ToJsonString());
    }

    private static JsonObject GroupNode(JsonObject root, string name)
        => root["Groups"]!.AsArray().OfType<JsonObject>().Single(g => (string?)g["Name"] == name);

    /// <summary>Penumbra's "delete option": the option leaves the group, the group stays.</summary>
    private static void DeleteOption(Mod mod, string group, string option)
        => EditManifest(mod, r =>
        {
            var options = GroupNode(r, group)["Options"]!.AsArray();
            options.Remove(options.OfType<JsonObject>().Single(o => (string?)o["Name"] == option));
        });

    private static void DeleteGroupNamed(Mod mod, string group)
        => EditManifest(mod, r => r["Groups"]!.AsArray().Remove(GroupNode(r, group)));

    private static int DefaultMask(Mod mod, string group)
        => mod.Group(group).GetProperty("DefaultEntry").GetProperty("AttributeMask").GetInt32();

    private static MeshToggleItem OnlyItem(Mod mod) => Assert.Single(MeshToggleService.ReadRecord(mod.Root)!.Items);

    private static ModelParts PartsOf(Mod mod, string rel = ModelRel) => ModelPartReader.Read(mod.Model(rel))!;

    /// <summary>Two plain submeshes, "Bow" on the first (letter a) and "Belt" on the second (letter b).</summary>
    private static Mod BowAndBelt()
    {
        var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        var parts = PartsOf(mod);
        var r = Write(mod, parts, new MeshToggleService.Plan("Bow", [parts.Parts[0]]),
                                  new MeshToggleService.Plan("Belt", [parts.Parts[1]]));
        Assert.True(r.Ok, r.Message);
        return mod;
    }

    private static Mod OneSwitch(byte[]? model = null, string name = "Bow")
    {
        var mod = new Mod(model ?? SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        var parts = PartsOf(mod);
        var r = Write(mod, parts, new MeshToggleService.Plan(name, [parts.Parts[0]]));
        Assert.True(r.Ok, r.Message);
        return mod;
    }

    /// <summary>A second item in the same mod: trousers, published beside the top.</summary>
    private const string LegsRel = "items/legs.mdl";
    private const string LegsPath = "chara/equipment/e0043/model/c0201e0043_dwn.mdl";

    private static void AddLegs(Mod mod)
    {
        File.WriteAllBytes(Path.Combine(mod.Root, "items", "legs.mdl"),
            SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        EditManifest(mod, r => r["DefaultData"]!["Files"]![LegsPath] = LegsRel);
    }

    private static MeshToggleService.Outcome WriteLegs(Mod mod, params MeshToggleService.Plan[] plans)
    {
        var redirects = Redirects(mod);
        return MeshToggleService.Write(mod.Root, redirects.Single(r => r.File == LegsRel), PartsOf(mod, LegsRel),
            plans, redirects, path => path == "chara/equipment/e0043/e0043.imc" ? Imc() : null);
    }

    // ── the report ──────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-1")]
    [Trait("Plan", "EDGE-ghost-part-switches-1")]
    public void Reconcile_drops_a_deleted_option_and_untags_its_part()
    {
        using var mod = BowAndBelt();
        var bowOption = mod.Group(OwnGroup).GetProperty("Options")[0].GetRawText();
        DeleteOption(mod, OwnGroup, "Belt");

        var outcome = MeshToggleService.Reconcile(mod.Root);

        Assert.True(outcome.Changed);
        Assert.Equal(["Belt"], outcome.Dropped);
        Assert.Equal([ModelRel], outcome.Files);

        var after = PartsOf(mod);
        Assert.Equal(1u, after.Parts[0].AttributeMask);     // Bow keeps atr_tv_a
        Assert.True(after.Parts[0].AuthorSwitched);
        Assert.Equal(0u, after.Parts[1].AttributeMask);     // Belt's atr_tv_b is gone
        Assert.False(after.Parts[1].AuthorSwitched);

        var item = OnlyItem(mod);
        Assert.Equal(["Bow"], item.Toggles.Keys);
        Assert.Equal(["b"], item.Retired!);

        // Belt's bit is set back in the default entry so whatever carries it draws; Bow's option is untouched.
        Assert.Equal(0b10, DefaultMask(mod, OwnGroup) & 0b11);
        Assert.Equal(bowOption, mod.Group(OwnGroup).GetProperty("Options")[0].GetRawText());
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-3")]
    public void Write_after_deleted_option_gives_the_piece_exactly_one_switch()
    {
        // The report's own repro: a switch, its option deleted in Penumbra, then a switch made again on the piece.
        using var mod = OneSwitch(name: "Belt");
        DeleteOption(mod, OwnGroup, "Belt");

        var stale = PartsOf(mod);
        var first = Write(mod, stale, new MeshToggleService.Plan("Belt", [stale.Parts[0]]));
        Assert.False(first.Ok);   // the cleanup changed the model under the caller's parts: read it again

        var fresh = PartsOf(mod);
        var second = Write(mod, fresh, new MeshToggleService.Plan("Belt", [fresh.Parts[0]]));
        Assert.True(second.Ok, second.Message);

        var after = PartsOf(mod);
        uint mask = after.Parts[0].AttributeMask;
        var switches = Enumerable.Range(0, after.AttributeNames.Count)
            .Where(b => (mask & (1u << b)) != 0 && ContentPieceResolver.PartAttributeBit(after.AttributeNames[b]) != null)
            .Select(b => after.AttributeNames[b]).ToList();
        Assert.Equal(["atr_tv_b"], switches);

        var options = mod.Group(OwnGroup).GetProperty("Options").EnumerateArray().ToList();
        var only = Assert.Single(options);
        Assert.Equal("Belt", only.GetProperty("Name").GetString());
        Assert.Equal(0b10, only.GetProperty("AttributeMask").GetInt32());
        Assert.DoesNotContain(options, o => (o.GetProperty("AttributeMask").GetInt32() & 0b01) != 0);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-2")]
    [Trait("Plan", "EDGE-ghost-part-switches-4")]
    public void Reconcile_after_own_group_and_Groups_key_removed_untags_every_switch_and_keeps_files()
    {
        using var mod = BowAndBelt();
        EditManifest(mod, r => r.Remove("Groups"));   // Penumbra leaves the key out once the last group is gone

        var outcome = MeshToggleService.Reconcile(mod.Root);

        Assert.Equal(["Bow", "Belt"], outcome.Dropped.Order(StringComparer.Ordinal).Reverse());
        Assert.All(PartsOf(mod).Parts, p => Assert.Equal(0u, p.AttributeMask));
        var item = OnlyItem(mod);
        Assert.Empty(item.Toggles);
        Assert.Equal([ModelRel], item.Files);
        Assert.Equal(["a", "b"], item.Retired!.Order());
        Assert.True(File.Exists(BackupPath(mod)));
        Assert.False(JsonNode.Parse(File.ReadAllText(MetaPath(mod)))!.AsObject().ContainsKey("Groups"));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-2")]
    [Trait("Plan", "EDGE-ghost-part-switches-8")]
    public void Reconcile_after_adopted_group_deleted_resets_to_a_unique_proteus_name()
    {
        using var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        WriteAuthorImcGroup(mod);
        var parts = PartsOf(mod);
        Assert.True(Write(mod, parts, new MeshToggleService.Plan("Bow", [parts.Parts[0]])).Ok);
        Assert.True(OnlyItem(mod).AdoptedGroup);

        // The author's group goes, and something else in the mod already has Proteus's usual name.
        DeleteGroupNamed(mod, "Straps");
        EditManifest(mod, r => r["Groups"]!.AsArray().Add(new JsonObject { ["Type"] = "Single", ["Name"] = OwnGroup }));

        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);
        var item = OnlyItem(mod);
        Assert.Null(item.AdoptedGroup);
        Assert.Null(item.AdoptedEntryMask);
        Assert.Equal(OwnGroup + " 2", item.GroupName);
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);

        // The next write makes that group, with one option, and leaves the other group alone.
        var fresh = PartsOf(mod);
        var again = Write(mod, fresh, new MeshToggleService.Plan("Lace", [fresh.Parts[1]]));
        Assert.True(again.Ok, again.Message);
        Assert.Single(mod.Group(OwnGroup + " 2").GetProperty("Options").EnumerateArray());
        Assert.Equal("Single", mod.Group(OwnGroup).GetProperty("Type").GetString());
    }

    // ── live switches stay exactly as they are ──────────────────────────────

    private static (byte[] Model, string Meta, string Record) Snapshot(Mod mod)
        => (mod.Model(), File.ReadAllText(MetaPath(mod)), File.ReadAllText(RecordPath(mod)));

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-4")]
    [Trait("Plan", "EDGE-ghost-part-switches-2")]
    public void Reconcile_leaves_a_renamed_option_alone()
    {
        using var mod = OneSwitch();
        EditManifest(mod, r => GroupNode(r, OwnGroup)["Options"]![0]!["Name"] = "Ribbon");
        var before = Snapshot(mod);

        Assert.False(MeshToggleService.Reconcile(mod.Root).Changed);
        var after = Snapshot(mod);
        Assert.Equal(before.Model, after.Model);
        Assert.Equal(before.Meta, after.Meta);
        Assert.Equal(before.Record, after.Record);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-4")]
    [Trait("Plan", "EDGE-ghost-part-switches-3")]
    public void Reconcile_counts_another_imc_group_for_the_item_as_driving()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        EditManifest(mod, r => r["Groups"]!.AsArray().Add(JsonNode.Parse(
            "{\"Type\":\"Imc\",\"Name\":\"Other\",\"Identifier\":{\"ObjectType\":\"Equipment\",\"PrimaryId\":43,"
          + "\"Variant\":1,\"EquipSlot\":\"Body\"},\"DefaultEntry\":{\"AttributeMask\":0},"
          + "\"Options\":[{\"Name\":\"Ribbon\",\"AttributeMask\":1}]}")));
        var before = Snapshot(mod);

        Assert.False(MeshToggleService.Reconcile(mod.Root).Changed);
        Assert.Equal(before.Model, mod.Model());
        Assert.Equal(before.Record, File.ReadAllText(RecordPath(mod)));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-42")]
    public void Reconcile_still_finds_a_switch_dead_under_uniform_full_entry_manipulations()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        const string full = "{\"Type\":\"Imc\",\"Manipulation\":{\"ObjectType\":\"Equipment\",\"PrimaryId\":43,"
                          + "\"Variant\":1,\"EquipSlot\":\"Body\",\"Entry\":{\"MaterialId\":2,\"AttributeMask\":1023}}}";
        EditManifest(mod, r =>
        {
            r["DefaultData"]!["Manipulations"] = JsonNode.Parse($"[{full}]");
            r["Groups"]!.AsArray().Add(JsonNode.Parse(
                "{\"Type\":\"Single\",\"Name\":\"Colour\",\"Options\":["
              + $"{{\"Name\":\"Red\",\"Manipulations\":[{full}]}},{{\"Name\":\"Blue\",\"Manipulations\":[{full}]}}]}}"));
        });

        var outcome = MeshToggleService.Reconcile(mod.Root);
        Assert.Equal(["Bow"], outcome.Dropped);
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);
    }

    // ── Write's own guarantee ───────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-5")]
    [Trait("Plan", "EDGE-ghost-part-switches-18")]
    public void Write_with_stale_parts_refuses_after_clearing_a_deleted_switch()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        var stale = PartsOf(mod);

        var refused = Write(mod, stale, new MeshToggleService.Plan("Lace", [stale.Parts[1]]));

        Assert.False(refused.Ok);
        Assert.Contains("were just cleared from this model", refused.Message);
        Assert.Contains(ModelRel, refused.Files!);
        Assert.NotNull(refused.Reconciled);
        Assert.Equal(["atr_tv_a"], PartsOf(mod).AttributeNames);   // nothing new added
        Assert.All(PartsOf(mod).Parts, p => Assert.Equal(0u, p.AttributeMask));

        var fresh = PartsOf(mod);
        var ok = Write(mod, fresh, new MeshToggleService.Plan("Lace", [fresh.Parts[1]]));
        Assert.True(ok.Ok, ok.Message);
        Assert.Null(ok.Reconciled);
        Assert.Equal(["Lace"], OnlyItem(mod).Toggles.Keys);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-5")]
    [Trait("Plan", "EDGE-ghost-part-switches-19")]
    public void Write_refused_for_another_reason_still_reports_the_cleanups_files()
    {
        using var mod = OneSwitch();
        AddLegs(mod);
        DeleteOption(mod, OwnGroup, "Bow");
        var legs = PartsOf(mod, LegsRel);

        // Two switches claiming one whole part: refused for that, after the cleanup changed the top.
        var refused = WriteLegs(mod, new MeshToggleService.Plan("Hem", [legs.Parts[0]]),
                                     new MeshToggleService.Plan("Cuff", [legs.Parts[0]]));

        Assert.False(refused.Ok);
        Assert.Contains("both claim", refused.Message);
        Assert.Contains(ModelRel, refused.Files!);
        Assert.Equal(["Bow"], refused.Reconciled!.Dropped);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-5")]
    [Trait("Plan", "EDGE-ghost-part-switches-20")]
    public void Write_proceeds_when_the_deleted_switch_is_on_another_item()
    {
        using var mod = OneSwitch();
        AddLegs(mod);
        DeleteOption(mod, OwnGroup, "Bow");
        var legs = PartsOf(mod, LegsRel);

        var result = WriteLegs(mod, new MeshToggleService.Plan("Hem", [legs.Parts[0]]));

        Assert.True(result.Ok, result.Message);
        Assert.Contains(ModelRel, result.Files!);
        Assert.Contains(LegsRel, result.Files!);
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);
        Assert.Equal(1u, PartsOf(mod, LegsRel).Parts[0].AttributeMask);
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-28")]
    public void Reconcile_touches_only_the_item_with_the_deleted_switch()
    {
        using var mod = OneSwitch();
        AddLegs(mod);
        var legs = PartsOf(mod, LegsRel);
        Assert.True(WriteLegs(mod, new MeshToggleService.Plan("Hem", [legs.Parts[0]])).Ok);
        var legsBefore = mod.Model(LegsRel);
        var legsItem = JsonSerializer.Serialize(MeshToggleService.ReadRecord(mod.Root)!.Items.Single(i => i.Slot == "Legs"));
        DeleteOption(mod, OwnGroup, "Bow");

        Assert.Equal([ModelRel], MeshToggleService.Reconcile(mod.Root).Files);
        Assert.Equal(legsBefore, mod.Model(LegsRel));
        Assert.Equal(legsItem,
            JsonSerializer.Serialize(MeshToggleService.ReadRecord(mod.Root)!.Items.Single(i => i.Slot == "Legs")));
    }

    // ── merged author groups ────────────────────────────────────────────────

    private static Mod MergedBow(byte[]? model = null)
    {
        var mod = new Mod(model ?? SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        WriteAuthorImcGroup(mod);
        var parts = PartsOf(mod);
        Assert.True(Write(mod, parts, new MeshToggleService.Plan("Bow", [parts.Parts[0]])).Ok);
        Assert.Equal(1022, DefaultMask(mod, "Straps"));
        return mod;
    }

    private static string WithoutDefaultMask(JsonElement group)
    {
        var o = JsonNode.Parse(group.GetRawText())!.AsObject();
        o["DefaultEntry"]!.AsObject().Remove("AttributeMask");
        return o.ToJsonString();
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-6")]
    [Trait("Plan", "EDGE-ghost-part-switches-7")]
    public void Reconcile_restores_the_authors_default_bits_in_an_adopted_group()
    {
        using var mod = MergedBow();
        DeleteOption(mod, "Straps", "Bow");
        var rest = WithoutDefaultMask(mod.Group("Straps"));

        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);

        Assert.Equal(1023, DefaultMask(mod, "Straps"));
        Assert.Equal(rest, WithoutDefaultMask(mod.Group("Straps")));   // options, order, DefaultSettings, the rest
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-7")]
    public void Reconcile_restores_nothing_without_the_authors_original_mask()
    {
        using var mod = MergedBow();
        DeleteOption(mod, "Straps", "Bow");
        var record = JsonNode.Parse(File.ReadAllText(RecordPath(mod)))!;
        record["Items"]![0]!.AsObject().Remove("AdoptedEntryMask");
        File.WriteAllText(RecordPath(mod), record.ToJsonString());

        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);
        Assert.Equal(1022, DefaultMask(mod, "Straps"));
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-6")]
    [Trait("Plan", "EDGE-ghost-part-switches-9")]
    public void Reconcile_keeps_an_option_that_now_carries_a_dead_switchs_name()
    {
        using var mod = MergedBow();
        DeleteOption(mod, "Straps", "Bow");
        EditManifest(mod, r => GroupNode(r, "Straps")["Options"]![0]!["Name"] = "Bow");   // the author's, renamed
        var rest = WithoutDefaultMask(mod.Group("Straps"));

        Assert.Equal(["Bow"], MeshToggleService.Reconcile(mod.Root).Dropped);

        var options = mod.Group("Straps").GetProperty("Options").EnumerateArray().ToList();
        var kept = Assert.Single(options);
        Assert.Equal(512, kept.GetProperty("AttributeMask").GetInt32());
        Assert.Equal(rest, WithoutDefaultMask(mod.Group("Straps")));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-10")]
    public void Reconcile_sets_the_bit_in_a_group_saved_without_Options_and_never_deletes_it()
    {
        using var mod = OneSwitch();
        EditManifest(mod, r => GroupNode(r, OwnGroup).Remove("Options"));

        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);
        Assert.Equal(1, DefaultMask(mod, OwnGroup) & 1);
        Assert.False(mod.Group(OwnGroup).TryGetProperty("Options", out _));
    }

    // ── backups, Undo and the record ────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-7")]
    [Trait("Plan", "EDGE-ghost-part-switches-26")]
    public void Revert_after_reconcile_restores_the_authors_original_bytes()
    {
        var original = SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0)));
        using var mod = OneSwitch(original);
        DeleteOption(mod, OwnGroup, "Bow");
        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);

        var undo = MeshToggleService.Revert(mod.Root);

        Assert.True(undo.Ok, undo.Message);
        Assert.Equal(original, mod.Model());
        Assert.False(File.Exists(RecordPath(mod)));
        Assert.False(File.Exists(BackupPath(mod)));
        Assert.False(Directory.Exists(Path.Combine(mod.Root, "Proteus", ModelBackupOrder.EditTimesSubdir,
            MeshToggleService.BackupSubdir)));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-7")]
    public void Reconcile_never_deletes_backups_stamps_or_the_record()
    {
        using var mod = OneSwitch();
        DeleteGroupNamed(mod, OwnGroup);

        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);
        Assert.True(File.Exists(BackupPath(mod)));
        Assert.True(File.Exists(RecordPath(mod)));
        Assert.True(File.Exists(StampOf(mod, MeshToggleService.BackupSubdir)));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-34")]
    public void Reconcile_stamps_only_a_changed_model()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        var stamp = StampOf(mod, MeshToggleService.BackupSubdir);
        File.Delete(stamp);

        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);
        Assert.True(ModelBackupOrder.TryParse(File.ReadAllText(stamp), out _, out var written));
        Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(mod.Root, ModelRel)).Ticks, written);

        File.Delete(stamp);
        Assert.False(MeshToggleService.Reconcile(mod.Root).Changed);
        Assert.False(File.Exists(stamp));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-21")]
    public void Reconcile_is_idempotent()
    {
        using var mod = BowAndBelt();
        DeleteOption(mod, OwnGroup, "Belt");
        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);

        var files = new[] { Path.Combine(mod.Root, ModelRel), MetaPath(mod), RecordPath(mod) };
        var bytes = files.Select(File.ReadAllBytes).ToList();
        var times = files.Select(File.GetLastWriteTimeUtc).ToList();
        Thread.Sleep(20);

        Assert.Same(MeshToggleService.ReconcileOutcome.None, MeshToggleService.Reconcile(mod.Root));
        Assert.Equal(bytes, files.Select(File.ReadAllBytes));
        Assert.Equal(times, files.Select(File.GetLastWriteTimeUtc));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-27")]
    public void WrittenNames_frees_a_deleted_switchs_name()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        Assert.Contains("Bow", MeshToggleService.WrittenNames(MeshToggleService.ReadRecord(mod.Root), GamePath));

        MeshToggleService.Reconcile(mod.Root);

        Assert.DoesNotContain("Bow", MeshToggleService.WrittenNames(MeshToggleService.ReadRecord(mod.Root), GamePath));
        var fresh = PartsOf(mod);
        Assert.True(Write(mod, fresh, new MeshToggleService.Plan("Bow", [fresh.Parts[0]])).Ok);
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-14")]
    public void Write_never_reuses_a_retired_letter()
    {
        // A retired "a" on a model whose table never declared it — as a restored older backup's could be.
        using var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        Directory.CreateDirectory(Path.Combine(mod.Root, "Proteus"));
        File.WriteAllText(RecordPath(mod),
            $"{{\"Items\":[{{\"GroupName\":\"{OwnGroup}\",\"SetId\":43,\"Slot\":\"Body\",\"Files\":[],\"Toggles\":{{}},\"Retired\":[\"a\"]}}]}}");
        var parts = PartsOf(mod);

        Assert.True(Write(mod, parts, new MeshToggleService.Plan("Lace", [parts.Parts[0]])).Ok);
        Assert.Equal(["atr_tv_b"], PartsOf(mod).AttributeNames);
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-23")]
    public void HasWork_is_false_without_a_record_or_anything_recorded()
    {
        using var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0))));
        Assert.False(MeshToggleService.HasWork(mod.Root));

        Directory.CreateDirectory(Path.Combine(mod.Root, "Proteus"));
        File.WriteAllText(RecordPath(mod),
            $"{{\"Items\":[{{\"GroupName\":\"{OwnGroup}\",\"SetId\":43,\"Slot\":\"Body\",\"Files\":[\"{ModelRel}\"],\"Toggles\":{{}}}}]}}");
        Assert.False(MeshToggleService.HasWork(mod.Root));

        // No work: the manifest is never read, so even a garbled one is no matter.
        File.WriteAllText(MetaPath(mod), "{garbled");
        Assert.Same(MeshToggleService.ReconcilePlan.Empty, MeshToggleService.PlanReconcile(mod.Root));
    }

    public static TheoryData<string> Unreadable => new() { "missing", "garbled", "v3", "held" };

    [Theory]
    [MemberData(nameof(Unreadable))]
    [Trait("Plan", "AC-ghost-part-switches-10")]
    [Trait("Plan", "EDGE-ghost-part-switches-22")]
    public void Reconcile_does_nothing_on_an_unreadable_held_or_legacy_manifest(string how)
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        var model = mod.Model();
        var record = File.ReadAllText(RecordPath(mod));
        FileStream? hold = null;
        switch (how)
        {
            case "missing": File.Delete(MetaPath(mod)); break;
            case "garbled": File.WriteAllText(MetaPath(mod), "{\"FileVersion\":4,\"Groups\":[{"); break;
            case "v3": EditManifest(mod, r => r["FileVersion"] = 3); break;
            case "held": hold = new FileStream(MetaPath(mod), FileMode.Open, FileAccess.ReadWrite, FileShare.None); break;
        }
        try
        {
            var clock = Stopwatch.StartNew();
            var outcome = MeshToggleService.Reconcile(mod.Root, waitIfHeld: false);
            clock.Stop();

            Assert.Same(MeshToggleService.ReconcileOutcome.None, outcome);
            if (how == "held") Assert.True(clock.ElapsedMilliseconds < 500, $"{clock.ElapsedMilliseconds} ms");
        }
        finally { hold?.Dispose(); }
        Assert.Equal(model, mod.Model());
        Assert.Equal(record, File.ReadAllText(RecordPath(mod)));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-10")]
    [Trait("Plan", "EDGE-ghost-part-switches-24")]
    public void Reconcile_leaves_an_unidentifiable_legacy_item_alone()
    {
        using var mod = OneSwitch();
        DeleteGroupNamed(mod, OwnGroup);
        // A record from before items carried their identity, whose group is gone so it can't be read back either.
        File.WriteAllText(RecordPath(mod),
            $"{{\"GroupName\":\"Gone\",\"Files\":[\"{ModelRel}\"],\"Toggles\":{{\"Bow\":\"a\"}}}}");
        var model = mod.Model();
        var record = File.ReadAllText(RecordPath(mod));

        Assert.False(MeshToggleService.Reconcile(mod.Root).Changed);
        Assert.Equal(model, mod.Model());
        Assert.Equal(record, File.ReadAllText(RecordPath(mod)));
    }

    // ── files: siblings, the author's own names, backups ─────────────────────

    /// <summary>
    /// Two more files serving the top, in a Size group: one plain, one whose author already declares
    /// <c>atr_tv_a</c> (on the other submesh), as an author's own switch would.
    /// </summary>
    private static Mod WithSiblings()
    {
        var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        File.WriteAllBytes(Path.Combine(mod.Root, "items", "plain.mdl"),
            SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        File.WriteAllBytes(Path.Combine(mod.Root, "items", "authored.mdl"),
            SyntheticModel.Build(["atr_tv_a"], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(1))));
        EditManifest(mod, r => r["Groups"]!.AsArray().Add(JsonNode.Parse(
            "{\"Type\":\"Single\",\"Name\":\"Size\",\"Options\":["
          + $"{{\"Name\":\"Plain\",\"Files\":{{\"{GamePath}\":\"items/plain.mdl\"}}}},"
          + $"{{\"Name\":\"Authored\",\"Files\":{{\"{GamePath}\":\"items/authored.mdl\"}}}}]}}")));
        var parts = PartsOf(mod);
        var r = Write(mod, parts, new MeshToggleService.Plan("Bow", [parts.Parts[0]]));
        Assert.True(r.Ok, r.Message);
        Assert.Equal(3, r.FilesPatched);
        return mod;
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-10")]
    [Trait("Plan", "EDGE-ghost-part-switches-15")]
    [Trait("Plan", "EDGE-ghost-part-switches-8")]
    public void Reconcile_clears_every_sibling_but_never_a_name_the_original_declared()
    {
        using var mod = WithSiblings();
        var authored = mod.Model("items/authored.mdl");
        DeleteOption(mod, OwnGroup, "Bow");

        var outcome = MeshToggleService.Reconcile(mod.Root);

        Assert.Equal(["items/plain.mdl", ModelRel], outcome.Files.Order(StringComparer.Ordinal));
        Assert.All(PartsOf(mod).Parts, p => Assert.Equal(0u, p.AttributeMask));
        Assert.All(PartsOf(mod, "items/plain.mdl").Parts, p => Assert.Equal(0u, p.AttributeMask));
        Assert.Equal(authored, mod.Model("items/authored.mdl"));
        Assert.Null(OnlyItem(mod).Unhealed);
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-17")]
    public void Reconcile_lists_an_unreadable_file_as_Unhealed_and_still_retires_the_letter()
    {
        using var mod = WithSiblings();
        File.WriteAllBytes(Path.Combine(mod.Root, "items", "plain.mdl"), [1, 2, 3, 4]);
        DeleteOption(mod, OwnGroup, "Bow");

        var outcome = MeshToggleService.Reconcile(mod.Root);

        Assert.Equal([ModelRel], outcome.Files);
        var item = OnlyItem(mod);
        Assert.Equal(["items/plain.mdl"], item.Unhealed!);
        Assert.Equal(["a"], item.Retired!);
        Assert.Empty(item.Toggles);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-10")]
    [Trait("Plan", "EDGE-ghost-part-switches-16")]
    public void Reconcile_leaves_a_file_with_no_readable_backup()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        File.Delete(BackupPath(mod));
        var model = mod.Model();

        var outcome = MeshToggleService.Reconcile(mod.Root);

        Assert.Equal(["Bow"], outcome.Dropped);
        Assert.Empty(outcome.Files);
        Assert.Equal(model, mod.Model());
        Assert.Null(OnlyItem(mod).Unhealed);
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-31")]
    public void Part_labels_do_not_change_when_an_attribute_is_cleared()
    {
        using var mod = new Mod(SyntheticModel.Build([],
            Mesh(new SyntheticModel.Sub(0, Islands: 3, TrianglesPerIsland: 2), new SyntheticModel.Sub(0))));
        var parts = PartsOf(mod);
        Assert.True(Write(mod, parts, new MeshToggleService.Plan("Buckle", [parts.Parts.Single(p => p.Label == "1.1.2")])).Ok);
        var before = PartsOf(mod).Parts.Select(p => p.Label).ToList();
        DeleteOption(mod, OwnGroup, "Buckle");

        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);
        Assert.Equal(before, PartsOf(mod).Parts.Select(p => p.Label));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-41")]
    public void PlanReconcile_is_empty_after_a_completed_cleanup_and_lists_candidates_without_reading_models()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");

        MeshToggleService.ReconcilePlan plan;
        using (new FileStream(Path.Combine(mod.Root, ModelRel), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (new FileStream(BackupPath(mod), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            plan = MeshToggleService.PlanReconcile(mod.Root);

        Assert.False(plan.IsEmpty);
        Assert.Equal([ModelRel], plan.CandidateFiles);
        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);
        Assert.True(MeshToggleService.PlanReconcile(mod.Root).IsEmpty);
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-37")]
    public void A_pass_after_a_completed_cleanup_reads_no_model_or_backup()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);
        Assert.True(MeshToggleService.HasWork(mod.Root));   // a retired letter is still recorded

        using var model = new FileStream(Path.Combine(mod.Root, ModelRel), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var backup = new FileStream(BackupPath(mod), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Same(MeshToggleService.ReconcileOutcome.None, MeshToggleService.Reconcile(mod.Root));
    }

    // ── another feature edited the model later ──────────────────────────────

    /// <summary>A switch on the brush tests' model, then a brush save over it: the brush's edit is the later one.</summary>
    private static Mod SwitchThenBrush(bool merged = false)
    {
        var (mdl, solve) = Painted();
        var mod = new Mod(mdl);
        if (merged) WriteAuthorImcGroup(mod);
        var parts = PartsOf(mod);
        Assert.True(Write(mod, parts, Toggle(parts)).Ok);
        Thread.Sleep(20);
        Assert.True(MeshVolumeService.Apply(mod.Root, ModelRel, mod.Model(), solve).Ok);
        Assert.NotNull(ModelBackupOrder.LaterEdit(mod.Root, MeshToggleService.BackupSubdir, ModelRel));
        return mod;
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-8")]
    [Trait("Plan", "EDGE-ghost-part-switches-11")]
    [Trait("Plan", "EDGE-ghost-part-switches-43")]
    public void Blocked_by_a_later_brush_with_own_group_leaves_the_model_sets_the_bit_and_is_Shown()
    {
        using var mod = SwitchThenBrush();
        DeleteOption(mod, OwnGroup, "Bow");
        var model = mod.Model();

        // A newly deleted switch whose only file is held: work to do, but no file to read.
        var plan = MeshToggleService.PlanReconcile(mod.Root);
        Assert.False(plan.IsEmpty);
        Assert.Empty(plan.CandidateFiles);

        var outcome = MeshToggleService.Reconcile(mod.Root);

        Assert.Equal(model, mod.Model());
        var blocked = Assert.Single(outcome.Blocked);
        Assert.Equal(ModelRel, blocked.Rel);
        Assert.Equal("the brush", blocked.Feature);
        Assert.True(blocked.Shown);
        Assert.Equal(1, DefaultMask(mod, OwnGroup) & 1);
        var item = OnlyItem(mod);
        Assert.Empty(item.Toggles);
        Assert.Equal([ModelRel], item.Unhealed!);

        // Still held: nothing to do, so a Studio pass neither flushes nor reloads.
        var again = MeshToggleService.PlanReconcile(mod.Root);
        Assert.True(again.IsEmpty);
        Assert.Empty(again.CandidateFiles);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-8")]
    [Trait("Plan", "EDGE-ghost-part-switches-12")]
    public void Reconcile_heals_an_unhealed_file_after_the_brush_undo_and_empties_Unhealed()
    {
        using var mod = SwitchThenBrush();
        DeleteOption(mod, OwnGroup, "Bow");
        MeshToggleService.Reconcile(mod.Root);
        Assert.True(MeshVolumeService.Revert(mod.Root).Ok);
        Assert.NotEqual(0u, PartsOf(mod).Parts[0].AttributeMask);   // the brush's backup still carries our tag

        var outcome = MeshToggleService.Reconcile(mod.Root);

        Assert.Equal([ModelRel], outcome.Files);
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);
        Assert.Null(OnlyItem(mod).Unhealed);
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-13")]
    public void Reconcile_does_not_heal_a_retired_letter_an_option_now_drives()
    {
        using var mod = SwitchThenBrush();
        DeleteOption(mod, OwnGroup, "Bow");
        MeshToggleService.Reconcile(mod.Root);
        Assert.True(MeshVolumeService.Revert(mod.Root).Ok);
        // Something drives "a" again — an author's update, say.
        EditManifest(mod, r => GroupNode(r, OwnGroup)["Options"]!.AsArray()
            .Add(new JsonObject { ["Name"] = "Back", ["AttributeMask"] = 1 }));
        var model = mod.Model();
        var mask = DefaultMask(mod, OwnGroup);

        Assert.False(MeshToggleService.Reconcile(mod.Root).Changed);
        Assert.Equal(model, mod.Model());
        Assert.Equal(mask, DefaultMask(mod, OwnGroup));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-8")]
    [Trait("Plan", "EDGE-ghost-part-switches-35")]
    public void Blocked_with_the_adopted_group_restores_its_bits_and_is_not_Shown()
    {
        using var mod = SwitchThenBrush(merged: true);
        DeleteOption(mod, "Straps", "Bow");

        var outcome = MeshToggleService.Reconcile(mod.Root);

        Assert.False(Assert.Single(outcome.Blocked).Shown);
        Assert.Equal(1023, DefaultMask(mod, "Straps"));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-8")]
    [Trait("Plan", "EDGE-ghost-part-switches-36")]
    public void Blocked_with_the_group_deleted_writes_no_group_and_is_not_Shown()
    {
        using var mod = SwitchThenBrush();
        DeleteGroupNamed(mod, OwnGroup);

        var outcome = MeshToggleService.Reconcile(mod.Root);

        Assert.False(Assert.Single(outcome.Blocked).Shown);
        Assert.Empty(JsonDocument.Parse(File.ReadAllText(MetaPath(mod))).RootElement.GetProperty("Groups").EnumerateArray());
    }

    // ── imported garments ───────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-25")]
    public void Reconcile_drops_a_deleted_switch_from_content_attributes()
    {
        using var mod = new Mod(SyntheticModel.Build([],
            Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))), ContentRel);
        MakeImported(mod);
        var parts = ModelPartReader.Read(mod.Model(ContentRel))!;
        Assert.True(WriteContent(mod, parts, ContentRel, [ContentRow(ContentRel)],
            new MeshToggleService.Plan("Bow", [parts.Parts[1]])).Ok);
        Assert.Single(SidecarAttributes(mod)!);

        DeleteGroupNamed(mod, OwnGroup);
        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);

        Assert.True(SidecarAttributes(mod) is null or { Count: 0 });
        Assert.All(ModelPartReader.Read(mod.Model(ContentRel))!.Parts, p => Assert.Equal(0u, p.AttributeMask));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-1")]
    public void Every_equip_slot_maps_back_to_its_attribute_letter()
    {
        // Compute skips an item whose slot it cannot read, so a wrong spelling would leave that slot's ghosts in place.
        var expected = new (string Label, char Letter)[]
        {
            ("Head", 'm'), ("Body", 't'), ("Hands", 'g'), ("Legs", 'd'), ("Feet", 's'),
            ("Earrings", 'e'), ("Necklace", 'n'), ("Bracelets", 'w'), ("Right ring", 'r'), ("Left ring", 'r'),
        };
        foreach (var (label, letter) in expected)
        {
            var slot = MeshToggleService.PenumbraEquipSlot(label);
            Assert.NotNull(slot);
            Assert.Equal(label, MeshToggleService.SlotLabelOf(slot!));
            Assert.Equal(letter, MeshToggleService.SlotLetterOf(slot!));
            Assert.Equal(letter, MeshToggleService.AttributeSlotLetter(label));
        }
        Assert.Null(MeshToggleService.SlotLetterOf("Weapon"));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-17")]
    public void Unhealed_entries_outside_the_mod_or_the_items_files_are_dropped_as_read()
    {
        using var mod = OneSwitch();
        var json = File.ReadAllText(RecordPath(mod));
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        node["Items"]![0]!["Unhealed"] = new System.Text.Json.Nodes.JsonArray(
            "../../outside.mdl", "items/not-ours.mdl", ModelRel);
        File.WriteAllText(RecordPath(mod), node.ToJsonString());

        var item = Assert.Single(MeshToggleService.ReadRecord(mod.Root)!.Items);
        Assert.Equal([ModelRel], item.Unhealed!);
    }
}
