using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// The cleanup of switches deleted in Penumbra, as in-game QA found it on real mods: choice groups that carry the
/// item's full mask (ModPacker's "Items"), a group of Proteus's name moved to another item, and a model the game holds.
/// </summary>
public partial class MeshToggleServiceTests
{
    /// <summary>An <c>Imc</c> manipulation for the top (e0043 body) on one variant.</summary>
    private static string TopManip(int mask, int variant = 1)
        => "{\"Type\":\"Imc\",\"Manipulation\":{\"ObjectType\":\"Equipment\",\"PrimaryId\":43,\"Variant\":" + variant
         + ",\"EquipSlot\":\"Body\",\"Entry\":{\"MaterialId\":1,\"AttributeMask\":" + mask + "}}}";

    private static void AddGroup(Mod mod, string json)
        => EditManifest(mod, r => r["Groups"]!.AsArray().Add(JsonNode.Parse(json)));

    private static string GroupJson(Mod mod, string name) => mod.Group(name).GetRawText();

    // ── D1: the variation rule ──────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-12")]
    [Trait("Plan", "EDGE-ghost-part-switches-46")]
    public void Reconcile_cleans_a_deleted_switch_beside_a_ModPacker_items_group()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        // The shape QA found: Multi, some options at 1023 on several variants, others with nothing, no DefaultData IMC.
        AddGroup(mod, "{\"Type\":\"Multi\",\"Name\":\"Items\",\"Options\":["
                    + $"{{\"Name\":\"Coat\",\"Manipulations\":[{TopManip(1023, 1)},{TopManip(1023, 2)}]}},"
                    + "{\"Name\":\"Ring\"},{\"Name\":\"Hat\",\"Manipulations\":[]}]}");

        var outcome = MeshToggleService.Reconcile(mod.Root);

        Assert.Equal(["Bow"], outcome.Dropped);
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);
        Assert.Equal(["a"], OnlyItem(mod).Retired!);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-12")]
    [Trait("Plan", "EDGE-ghost-part-switches-67")]
    public void Reconcile_cleans_a_deleted_switch_on_i_beside_a_uniform_0x0FF_group()
    {
        // Nine switches, a..i, one per part; the user deletes the ninth (letter i) in Penumbra.
        var subs = Enumerable.Range(0, 9).Select(_ => new SyntheticModel.Sub(0)).ToArray();
        using var mod = new Mod(SyntheticModel.Build([], Mesh(subs)));
        var parts = PartsOf(mod);
        var plans = Enumerable.Range(0, 9).Select(i => new MeshToggleService.Plan($"S{i + 1}", [parts.Parts[i]])).ToArray();
        var written = Write(mod, parts, plans);
        Assert.True(written.Ok, written.Message);
        Assert.Equal("i", OnlyItem(mod).Toggles["S9"]);

        DeleteOption(mod, OwnGroup, "S9");
        // Every alternative carries the same 0x0FF (a..h set, i and j clear), and DefaultData agrees: nothing varies.
        EditManifest(mod, r => r["DefaultData"]!["Manipulations"] = JsonNode.Parse($"[{TopManip(0x0FF)}]"));
        AddGroup(mod, "{\"Type\":\"Single\",\"Name\":\"Fit\",\"Options\":["
                    + $"{{\"Name\":\"Loose\",\"Manipulations\":[{TopManip(0x0FF)}]}},{{\"Name\":\"Tight\",\"Manipulations\":[{TopManip(0x0FF)}]}}]}}");

        var outcome = MeshToggleService.Reconcile(mod.Root);

        Assert.Equal(["S9"], outcome.Dropped);
        Assert.Equal(0u, PartsOf(mod).Parts[8].AttributeMask);
        Assert.Equal(1u << 7, PartsOf(mod).Parts[7].AttributeMask);   // S8 (h) is untouched
        var item = OnlyItem(mod);
        Assert.Contains("i", item.Retired!);
        Assert.DoesNotContain("S9", item.Toggles.Keys);
        Assert.DoesNotContain("\"S9\"", File.ReadAllText(RecordPath(mod)));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-4")]
    [Trait("Plan", "EDGE-ghost-part-switches-68")]
    public void Reconcile_keeps_a_switch_driven_by_a_users_multi_group()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        // The user's own one-option Multi group hides Bow (bit a clear) over the game's entry ("none ticked", unknown).
        AddGroup(mod, "{\"Type\":\"Multi\",\"Name\":\"No bow\",\"Options\":["
                    + $"{{\"Name\":\"Hide\",\"Manipulations\":[{TopManip(1023 & ~1)}]}}]}}");
        var before = Snapshot(mod);

        Assert.False(MeshToggleService.Reconcile(mod.Root).Worth);
        var after = Snapshot(mod);
        Assert.Equal(before.Model, after.Model);
        Assert.Equal(before.Meta, after.Meta);
        Assert.Equal(before.Record, after.Record);
    }

    // ── D2: the own group is the recorded name AND the item ─────────────────

    [Theory]
    [InlineData("PrimaryId")]
    [InlineData("EquipSlot")]
    [Trait("Plan", "AC-ghost-part-switches-13")]
    [Trait("Plan", "EDGE-ghost-part-switches-50")]
    [Trait("Plan", "EDGE-ghost-part-switches-51")]
    public void Reconcile_ignores_an_own_named_group_moved_to_another_item(string field)
    {
        using var mod = OneSwitch();
        EditManifest(mod, r => GroupNode(r, OwnGroup)["Identifier"]![field] = field == "PrimaryId" ? 999 : "Legs");
        var moved = GroupJson(mod, OwnGroup);

        var outcome = MeshToggleService.Reconcile(mod.Root);

        // Its options keep nothing alive, and it is never written.
        Assert.Equal(["Bow"], outcome.Dropped);
        Assert.Equal(moved, GroupJson(mod, OwnGroup));
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);
        var item = OnlyItem(mod);
        Assert.Equal(OwnGroup + " 2", item.GroupName);
        Assert.Null(item.AdoptedGroup);

        // The next Write appends a new group and leaves the moved one as it is.
        var fresh = PartsOf(mod);
        var again = Write(mod, fresh, new MeshToggleService.Plan("Lace", [fresh.Parts[1]]));
        Assert.True(again.Ok, again.Message);
        Assert.Single(mod.Group(OwnGroup + " 2").GetProperty("Options").EnumerateArray());
        // Write saves the manifest re-indented: the moved group is compared as JSON.
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(moved), JsonNode.Parse(GroupJson(mod, OwnGroup))));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-13")]
    [Trait("Plan", "EDGE-ghost-part-switches-53")]
    public void Reconcile_treats_an_adopted_group_moved_to_another_item_as_gone()
    {
        using var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        WriteAuthorImcGroup(mod);
        var parts = PartsOf(mod);
        Assert.True(Write(mod, parts, new MeshToggleService.Plan("Bow", [parts.Parts[0]])).Ok);
        Assert.True(OnlyItem(mod).AdoptedGroup);

        EditManifest(mod, r => GroupNode(r, "Straps")["Identifier"]!["PrimaryId"] = 999);
        var moved = GroupJson(mod, "Straps");

        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);
        var item = OnlyItem(mod);
        Assert.Null(item.AdoptedGroup);
        Assert.Null(item.AdoptedEntryMask);
        Assert.NotEqual("Straps", item.GroupName);
        Assert.Equal(moved, GroupJson(mod, "Straps"));   // no adopted-mask restore into someone else's group
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-13")]
    [Trait("Plan", "EDGE-ghost-part-switches-54")]
    public void Revert_leaves_a_same_named_group_for_another_item()
    {
        using var mod = OneSwitch();
        EditManifest(mod, r => GroupNode(r, OwnGroup)["Identifier"]!["PrimaryId"] = 999);
        var moved = GroupJson(mod, OwnGroup);

        var undo = MeshToggleService.Revert(mod.Root);

        Assert.True(undo.Ok, undo.Message);
        Assert.Equal(moved, GroupJson(mod, OwnGroup));
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);   // the model is restored as before
        Assert.False(File.Exists(RecordPath(mod)));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-13")]
    [Trait("Plan", "EDGE-ghost-part-switches-54")]
    public void Revert_keeps_by_name_behaviour_for_an_unidentified_item()
    {
        using var mod = OneSwitch();
        // A record from before items carried their set and slot.
        var record = JsonNode.Parse(File.ReadAllText(RecordPath(mod)))!;
        foreach (var it in record["Items"]!.AsArray()) { it!["SetId"] = -1; it["Slot"] = ""; }
        File.WriteAllText(RecordPath(mod), record.ToJsonString());

        Assert.True(MeshToggleService.Revert(mod.Root).Ok);
        Assert.DoesNotContain(OwnGroup, File.ReadAllText(MetaPath(mod)));
    }

    // ── D3: a model the game holds ──────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-14")]
    [Trait("Plan", "EDGE-ghost-part-switches-55")]
    [Trait("Plan", "EDGE-ghost-part-switches-56")]
    public void Reconcile_without_wait_tries_a_held_model_once_and_lists_it_for_retry()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        var modelFile = Path.Combine(mod.Root, ModelRel.Replace('/', Path.DirectorySeparatorChar));

        MeshToggleService.ReconcileOutcome first, second;
        using (new FileStream(modelFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var clock = Stopwatch.StartNew();
            first = MeshToggleService.Reconcile(mod.Root, waitIfHeld: false);
            Assert.True(clock.ElapsedMilliseconds < 400, $"took {clock.ElapsedMilliseconds} ms");

            // Still held: said again, nothing changed.
            second = MeshToggleService.Reconcile(mod.Root, waitIfHeld: false);
        }

        Assert.Equal(["Bow"], first.Dropped);
        Assert.Equal([ModelRel], first.Retry);
        Assert.DoesNotContain(ModelRel, first.Files);
        var item = OnlyItem(mod);
        Assert.Contains(ModelRel, item.Unhealed!);
        Assert.Equal(["a"], item.Retired!);
        Assert.Empty(item.Toggles);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(modelFile)!, "*.tmp"));

        Assert.False(second.Changed);
        Assert.Equal([ModelRel], second.Retry);
        Assert.True(second.Worth);

        // Released: the next pass clears it.
        var third = MeshToggleService.Reconcile(mod.Root, waitIfHeld: false);
        Assert.Empty(third.Retry);
        Assert.Equal([ModelRel], third.Files);
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);
        Assert.Null(OnlyItem(mod).Unhealed);
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-57")]
    public void Write_cleanup_retries_a_briefly_held_model()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        var modelFile = Path.Combine(mod.Root, ModelRel.Replace('/', Path.DirectorySeparatorChar));

        var hold = new FileStream(modelFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        // A thread of its own: with every pool thread busy in a full run, a timer fired after the retries were over.
        var release = new Thread(() => { Thread.Sleep(150); hold.Dispose(); }) { IsBackground = true };
        release.Start();
        try
        {
            // Write's own cleanup waits (waitIfHeld: true, the default).
            var outcome = MeshToggleService.Reconcile(mod.Root);
            Assert.Empty(outcome.Retry);
            Assert.Equal([ModelRel], outcome.Files);
        }
        finally { release.Join(); hold.Dispose(); }
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-13")]
    [Trait("Plan", "EDGE-ghost-part-switches-50")]
    public void Reconcile_renames_an_item_whose_name_a_users_non_imc_group_now_holds()
    {
        using var mod = OneSwitch();
        DeleteGroupNamed(mod, OwnGroup);
        AddGroup(mod, "{\"Type\":\"Single\",\"Name\":\"" + OwnGroup + "\",\"Options\":[{\"Name\":\"Mine\"}]}");
        var theirs = GroupJson(mod, OwnGroup);

        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);
        Assert.Equal(OwnGroup + " 2", OnlyItem(mod).GroupName);

        var fresh = PartsOf(mod);
        var again = Write(mod, fresh, new MeshToggleService.Plan("Lace", [fresh.Parts[1]]));
        Assert.True(again.Ok, again.Message);
        Assert.Equal("Single", mod.Group(OwnGroup).GetProperty("Type").GetString());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(theirs), JsonNode.Parse(GroupJson(mod, OwnGroup))));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-13")]
    public void A_name_taken_after_the_letter_retired_alone_makes_the_plan_rename()
    {
        using var mod = OneSwitch();
        DeleteGroupNamed(mod, OwnGroup);
        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);   // letter retired, nothing left to do
        var item = OnlyItem(mod);
        Assert.Empty(item.Toggles);
        Assert.True(MeshToggleService.PlanReconcile(mod.Root).IsEmpty);

        // Now a user group takes the item's name: the only reason left to run is that name.
        AddGroup(mod, "{\"Type\":\"Multi\",\"Name\":\"" + item.GroupName + "\",\"Options\":[]}");
        Assert.False(MeshToggleService.PlanReconcile(mod.Root).IsEmpty);
        Assert.True(MeshToggleService.Reconcile(mod.Root).Changed);
        Assert.NotEqual(item.GroupName, OnlyItem(mod).GroupName);
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-17")]
    public void A_file_that_is_not_a_model_is_kept_unhealed_but_never_offered_for_a_retry()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        File.WriteAllBytes(Path.Combine(mod.Root, ModelRel.Replace('/', Path.DirectorySeparatorChar)), [1, 2, 3, 4]);

        var outcome = MeshToggleService.Reconcile(mod.Root, waitIfHeld: false);

        Assert.Empty(outcome.Retry);
        Assert.Equal(["Bow"], outcome.Dropped);
        Assert.Contains(ModelRel, OnlyItem(mod).Unhealed!);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-13")]
    [Trait("Plan", "EDGE-ghost-part-switches-54")]
    public void Revert_leaves_the_groups_alone_when_another_group_shares_the_name()
    {
        using var mod = OneSwitch();
        AddGroup(mod, "{\"Type\":\"Single\",\"Name\":\"" + OwnGroup.ToUpperInvariant() + "\",\"Options\":[{\"Name\":\"Mine\"}]}");

        Assert.True(MeshToggleService.Revert(mod.Root).Ok);
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);   // the model is restored as before
        Assert.Equal("Single", mod.Group(OwnGroup.ToUpperInvariant()).GetProperty("Type").GetString());
    }

    // ── found by in-game QA, round 2 ────────────────────────────────────────

    private const string Top2Rel = "items/top2.mdl";
    private const string Top2Path = "chara/equipment/e0044/model/c0201e0044_top.mdl";

    /// <summary>A second top (e0044) in the same mod: the same slot, so the same "Toggles (Body)" stem.</summary>
    private static MeshToggleService.Outcome WriteSecondTop(Mod mod, string name)
    {
        if (!File.Exists(Path.Combine(mod.Root, "items", "top2.mdl")))
        {
            File.WriteAllBytes(Path.Combine(mod.Root, "items", "top2.mdl"),
                SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
            EditManifest(mod, r => r["DefaultData"]!["Files"]![Top2Path] = Top2Rel);
        }
        var redirects = Redirects(mod);
        var parts = PartsOf(mod, Top2Rel);
        return MeshToggleService.Write(mod.Root, redirects.Single(r => r.File == Top2Rel), parts,
            [new MeshToggleService.Plan(name, [parts.Parts[0]])], redirects,
            path => path == "chara/equipment/e0044/e0044.imc" ? Imc() : null);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-13")]
    public void A_second_item_in_the_same_slot_gets_its_own_group_and_the_first_switch_stays_live()
    {
        using var mod = OneSwitch();
        var first = GroupJson(mod, OwnGroup);

        var second = WriteSecondTop(mod, "Feathers");
        Assert.True(second.Ok, second.Message);

        var record = MeshToggleService.ReadRecord(mod.Root)!;
        Assert.Equal([OwnGroup, OwnGroup + " 2"], record.Items.Select(i => i.GroupName));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(first), JsonNode.Parse(GroupJson(mod, OwnGroup))));

        // The first item's switch is still live: nothing is cleaned.
        Assert.False(MeshToggleService.Reconcile(mod.Root).Worth);
        Assert.Equal(1u, PartsOf(mod).Parts[0].AttributeMask);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-13")]
    public void A_first_write_never_replaces_an_authors_group_of_proteuss_usual_name()
    {
        using var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        AddGroup(mod, "{\"Type\":\"Single\",\"Name\":\"" + OwnGroup + "\",\"Options\":[{\"Name\":\"Mine\",\"Files\":{\"a/b.tex\":\"c.tex\"}}]}");
        var theirs = GroupJson(mod, OwnGroup);
        var parts = PartsOf(mod);

        var r = Write(mod, parts, new MeshToggleService.Plan("Bow", [parts.Parts[0]]));

        Assert.True(r.Ok, r.Message);
        Assert.Equal(OwnGroup + " 2", OnlyItem(mod).GroupName);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(theirs), JsonNode.Parse(GroupJson(mod, OwnGroup))));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-3")]
    [Trait("Plan", "EDGE-ghost-part-switches-47")]
    public void Write_never_hands_out_a_letter_a_choice_group_switches_so_a_deleted_switch_never_stacks()
    {
        using var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        // ModPacker-style Items: one option clears bit a for the top, another carries nothing (the game's entry).
        AddGroup(mod, "{\"Type\":\"Multi\",\"Name\":\"Items\",\"Options\":["
                    + $"{{\"Name\":\"No bow\",\"Manipulations\":[{TopManip(1022)}]}},{{\"Name\":\"Ring\"}}]}}");
        var parts = PartsOf(mod);
        Assert.True(Write(mod, parts, new MeshToggleService.Plan("Bow", [parts.Parts[0]])).Ok);
        Assert.Equal("b", OnlyItem(mod).Toggles["Bow"]);

        // Deleted in Penumbra, it is found dead; a new switch then replaces it.
        DeleteOption(mod, OwnGroup, "Bow");
        Assert.Equal(["Bow"], MeshToggleService.Reconcile(mod.Root).Dropped);
        var fresh = PartsOf(mod);
        Assert.Equal(0u, fresh.Parts[0].AttributeMask);
        Assert.True(Write(mod, fresh, new MeshToggleService.Plan("Bow", [fresh.Parts[0]])).Ok);
        Assert.Equal(1, System.Numerics.BitOperations.PopCount(PartsOf(mod).Parts[0].AttributeMask));
    }

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-16")]
    public void A_model_removed_from_the_mod_is_dropped_from_the_heal_list_not_retried()
    {
        using var mod = OneSwitch();
        DeleteOption(mod, OwnGroup, "Bow");
        File.Delete(Path.Combine(mod.Root, ModelRel.Replace('/', Path.DirectorySeparatorChar)));

        var first = MeshToggleService.Reconcile(mod.Root, waitIfHeld: false);
        Assert.Empty(first.Retry);
        Assert.Equal(["Bow"], first.Dropped);
        Assert.Null(OnlyItem(mod).Unhealed);
        Assert.False(MeshToggleService.Reconcile(mod.Root, waitIfHeld: false).Worth);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-3")]
    public void Letters_a_choice_group_switches_are_handed_out_last_never_refused()
    {
        // A "hide all" option (0) beside one with no manipulation: every letter is choice-driven. Write still has room.
        using var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        AddGroup(mod, "{\"Type\":\"Single\",\"Name\":\"Look\",\"Options\":["
                    + $"{{\"Name\":\"Hidden\",\"Manipulations\":[{TopManip(0)}]}},{{\"Name\":\"Plain\"}}]}}");
        var parts = PartsOf(mod);
        var r = Write(mod, parts, new MeshToggleService.Plan("Bow", [parts.Parts[0]]));
        Assert.True(r.Ok, r.Message);
        Assert.Equal("a", OnlyItem(mod).Toggles["Bow"]);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-13")]
    public void Write_renames_a_recorded_item_whose_name_a_non_imc_group_holds_even_with_nothing_to_clean()
    {
        using var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        // A record item with nothing in it (no switch, letter or file), under a name the author's Single group holds.
        AddGroup(mod, "{\"Type\":\"Single\",\"Name\":\"" + OwnGroup + "\",\"Options\":[{\"Name\":\"Mine\"}]}");
        var theirs = GroupJson(mod, OwnGroup);
        Directory.CreateDirectory(Path.GetDirectoryName(RecordPath(mod))!);
        File.WriteAllText(RecordPath(mod),
            "{\"Items\":[{\"GroupName\":\"" + OwnGroup + "\",\"SetId\":43,\"Slot\":\"Body\",\"Files\":[],\"Toggles\":{}}]}");

        var parts = PartsOf(mod);
        var r = Write(mod, parts, new MeshToggleService.Plan("Bow", [parts.Parts[0]]));

        Assert.True(r.Ok, r.Message);
        Assert.Equal(OwnGroup + " 2", OnlyItem(mod).GroupName);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(theirs), JsonNode.Parse(GroupJson(mod, OwnGroup))));
    }

    // ── second look before merge ────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-ghost-part-switches-54")]
    public void Revert_fails_and_keeps_the_record_while_the_manifest_cannot_be_read()
    {
        using var mod = OneSwitch();

        MeshToggleService.Outcome held;
        using (new FileStream(MetaPath(mod), FileMode.Open, FileAccess.Read, FileShare.None))
            held = MeshToggleService.Revert(mod.Root);

        Assert.False(held.Ok);
        Assert.True(File.Exists(RecordPath(mod)));
        Assert.Contains(OwnGroup, File.ReadAllText(MetaPath(mod)));

        // Released, Undo finishes the job.
        Assert.True(MeshToggleService.Revert(mod.Root).Ok);
        Assert.DoesNotContain(OwnGroup, File.ReadAllText(MetaPath(mod)));
        Assert.False(File.Exists(RecordPath(mod)));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-6")]
    [Trait("Plan", "EDGE-ghost-part-switches-7")]
    public void An_authors_default_bits_are_restored_by_a_later_pass_when_the_first_write_failed()
    {
        using var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        WriteAuthorImcGroup(mod);
        var parts = PartsOf(mod);
        Assert.True(Write(mod, parts, new MeshToggleService.Plan("Bow", [parts.Parts[0]])).Ok);
        Assert.True(OnlyItem(mod).AdoptedGroup);
        DeleteOption(mod, "Straps", "Bow");

        // Readable but not writable: the mask write fails, the dead switch stays recorded.
        using (new FileStream(MetaPath(mod), FileMode.Open, FileAccess.Read, FileShare.Read))
            MeshToggleService.Reconcile(mod.Root, waitIfHeld: false);
        Assert.True(OnlyItem(mod).Toggles.ContainsKey("Bow"));

        Assert.Equal(["Bow"], MeshToggleService.Reconcile(mod.Root).Dropped);
        var mask = JsonNode.Parse(GroupJson(mod, "Straps"))!["DefaultEntry"]!["AttributeMask"]!.GetValue<int>();
        Assert.Equal(1023, mask);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-13")]
    public void A_group_whose_slot_is_not_a_string_never_throws()
    {
        using var mod = OneSwitch();
        AddGroup(mod, "{\"Type\":\"Imc\",\"Name\":\"Odd\",\"Identifier\":{\"ObjectType\":\"Equipment\",\"PrimaryId\":43,"
                    + "\"Variant\":1,\"EquipSlot\":4},\"DefaultEntry\":{\"AttributeMask\":1023},\"Options\":[]}");
        // Read as an unknown slot, as a missing one is; the live switch is kept.
        Assert.Empty(MeshToggleService.Reconcile(mod.Root).Dropped);
        Assert.True(OnlyItem(mod).Toggles.ContainsKey("Bow"));
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-7")]
    [Trait("Plan", "EDGE-ghost-part-switches-54")]
    public void Undo_finishes_after_the_group_was_deleted_in_penumbra_and_cleaned_up()
    {
        using var mod = OneSwitch();
        EditManifest(mod, r => r["Groups"]!.AsArray().Clear());   // deleted in Penumbra
        MeshToggleService.Reconcile(mod.Root);

        var undo = MeshToggleService.Revert(mod.Root);

        Assert.True(undo.Ok, undo.Message);
        Assert.False(File.Exists(RecordPath(mod)));
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);
    }

    [Fact]
    [Trait("Plan", "AC-ghost-part-switches-7")]
    [Trait("Plan", "EDGE-ghost-part-switches-54")]
    public void Undo_finishes_after_an_adopted_authors_group_was_deleted()
    {
        using var mod = new Mod(SyntheticModel.Build([], Mesh(new SyntheticModel.Sub(0), new SyntheticModel.Sub(0))));
        WriteAuthorImcGroup(mod);
        var parts = PartsOf(mod);
        Assert.True(Write(mod, parts, new MeshToggleService.Plan("Bow", [parts.Parts[0]])).Ok);
        Assert.True(OnlyItem(mod).AdoptedGroup);
        EditManifest(mod, r => r["Groups"]!.AsArray().Clear());
        MeshToggleService.Reconcile(mod.Root);

        var undo = MeshToggleService.Revert(mod.Root);

        Assert.True(undo.Ok, undo.Message);
        Assert.False(File.Exists(RecordPath(mod)));
        Assert.Equal(0u, PartsOf(mod).Parts[0].AttributeMask);
    }
}
