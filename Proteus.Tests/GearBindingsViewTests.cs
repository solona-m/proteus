using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Localization;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.GearRig;

namespace Proteus.Tests;

public class GearBindingsViewTests
{
    private static readonly CommonStrings C = new();
    private static readonly GearBindingsStrings S = new();
    private static readonly BindingsStrings Bs = new();

    private static GearBinding B(GearKey key, string? name, params string[] mods)
    {
        var b = new GearBinding { Slot = key.Slot, ItemId = key.ItemId, ItemName = name, CapturedUtc = DateTime.UtcNow };
        foreach (var m in mods) b.Mods.Add(new ProteusModBinding { ModDirectory = m, Enabled = true, Priority = 3 });
        return b;
    }

    private static List<GearRow> Rows(IReadOnlyList<GearBinding> bs, bool on = true, Func<GearKey, bool>? worn = null,
        Func<GearKey, bool>? coloursOnly = null, string filter = "", IReadOnlyDictionary<string, string>? installed = null,
        ItemNameIndex? names = null, bool actorHostOwned = false)
        => GearBindingsView.Rows(bs, on, worn ?? (_ => false), coloursOnly ?? (_ => false), installed, names, filter, C, S,
            actorHostOwned);

    [Fact]
    [Trait("Plan", "AC-gear-bindings-6")]
    public void Rows_mark_worn_count_mods_and_sort_by_slot_order()
    {
        var rows = Rows([B(Boots, "Boots", "A"), B(Gloves, "Gloves"), B(Shorts, "Shorts", "A", "B"), B(Top, "Top", "C")],
            worn: k => k == Shorts);
        Assert.Equal([Top, Shorts, Boots, Gloves], rows.Select(r => r.Key));
        Assert.True(rows[1].Worn);
        Assert.False(rows[0].Worn);
        Assert.Equal(2, rows[1].ModCount);
        Assert.Equal(string.Format(S.PieceFmt, C.SlotLegs, "Shorts"), rows[1].Label);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-6")]
    public void Filter_matches_item_slot_label_or_mod()
    {
        var all = new List<GearBinding> { B(Shorts, "Denim Shorts", "lace-stockings"), B(Boots, "Riding Boots", "other") };
        Assert.Equal([Shorts], Rows(all, filter: "denim").Select(r => r.Key));
        Assert.Equal([Boots], Rows(all, filter: C.SlotFeet).Select(r => r.Key));
        Assert.Equal([Shorts], Rows(all, filter: "STOCKINGS").Select(r => r.Key));
        Assert.Empty(Rows(all, filter: "nothing-like-it"));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-6")]
    public void Mod_tooltip_lines_show_state_options_missing_and_others_off()
    {
        var b = B(Shorts, "Shorts");
        b.Mods.Add(new ProteusModBinding { ModDirectory = "on", Enabled = true, Priority = 5, Options = { ["Style"] = ["Lace"] } });
        b.Mods.Add(new ProteusModBinding { ModDirectory = "off", Enabled = false });
        b.Mods.Add(new ProteusModBinding { ModDirectory = "gone", Enabled = true });
        b.SwitchOffOthers = true;
        var row = Rows([b], installed: new Dictionary<string, string> { ["on"] = "On Mod", ["off"] = "Off Mod" }).Single();
        var lines = GearBindingsView.ModTooltipLines(row, S, Bs);
        Assert.Equal($"On Mod  ({string.Format(Bs.ModListPriorityFmt, 5)})  Style: Lace", lines[0]);
        Assert.Equal($"Off Mod  ({Bs.ModListOff})", lines[1]);
        Assert.Equal($"gone  ({Bs.ModListMissing})", lines[2]);
        Assert.Equal(S.OthersOff, lines[3]);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-6")]
    public void Toggle_defaults_off()
    {
        Assert.False(new Configuration().GearBindingEnabled);
        Assert.True(new Configuration().DesignBindingEnabled);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-6")]
    [Trait("Plan", "EDGE-gear-bindings-7")]
    public void Overrides_only_row_carries_colours_only_tip()
    {
        var r = new GearRig().WithM();
        r.Bind(Shorts, Mod("M", true, 5));
        r.Engine.Republish([Shorts]);
        var row = Rows(r.Store.All, worn: _ => true, coloursOnly: k => r.Engine.ActiveFor(k)?.OverridesOnly == true).Single();
        Assert.True(row.ColoursOnly);
        Assert.Equal(S.ColoursOnlyTip, GearBindingsView.WornTip(row, S));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-48")]
    public void Full_application_row_has_no_colours_only_tip()
    {
        var r = new GearRig().WithM();
        r.Bind(Shorts, Mod("M", true, 5));
        r.Engine.Republish([Shorts]);
        r.Apply(Shorts);
        var row = Rows(r.Store.All, worn: _ => true, coloursOnly: k => r.Engine.ActiveFor(k)?.OverridesOnly == true).Single();
        Assert.False(row.ColoursOnly);
        Assert.Null(GearBindingsView.WornTip(row, S));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-69")]
    public void Owner_through_hand_over_row_has_no_colours_only_tip()
    {
        foreach (var refused in new[] { false, true })
        {
            var r = new GearRig().WithM();
            r.Bind(Shorts, Mod("M", true, 5, ("G1", ["b"])));
            r.Bind(Boots, Mod("M", true, 7, ("G1", ["c"])));
            r.Engine.Republish([Shorts]);
            r.On(Boots);
            if (refused) r.Port.FailOnce[("enabled", "M")] = Penumbra.Api.Enums.PenumbraApiEc.UnknownError;
            r.Engine.ApplyPlan(new GearPlan([Boots], [], false));
            var row = Rows(r.Store.All, worn: k => k == Shorts,
                coloursOnly: k => r.Engine.ActiveFor(k)?.OverridesOnly == true).Single(x => x.Key == Shorts);
            Assert.Null(GearBindingsView.WornTip(row, S));
        }
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-46")]
    public void Quiesced_key_republished_row_carries_colours_only_tip()
    {
        var r = new GearRig().WithM();
        r.Bind(Shorts, Mod("M", true, 5));
        r.Engine.QuiescedKeys.Add(Shorts);
        var worn = GearBindingPlanner.SlotOrder.ToDictionary(s => s, _ => 0UL);
        worn["Legs"] = Shorts.ItemId;
        r.Engine.SettleRelease(worn, designActive: false);
        var row = Rows(r.Store.All, worn: _ => true, coloursOnly: k => r.Engine.ActiveFor(k)?.OverridesOnly == true).Single();
        Assert.Equal(S.ColoursOnlyTip, GearBindingsView.WornTip(row, S));
    }

    private static readonly List<PopupMod> Mods =
    [
        new("lace", "Lace", Enabled: true, 3, ["chara/equipment/e0123/material/v0001/mt_c0201e0123_dwn_a.mtrl"]),
        new("ink", "Ink", Enabled: false, 1, ["chara/equipment/e0456/material/v0001/mt_c0201e0456_top_a.mtrl"]),
        new("zeta", "Zeta", Enabled: false, 1, []),
    ];

    private static Dictionary<string, ulong> Worn(params (string Slot, ulong Id)[] items)
    {
        var d = GearBindingPlanner.SlotOrder.ToDictionary(s => s, _ => 0UL);
        foreach (var (slot, id) in items) d[slot] = id;
        return d;
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-7")]
    public void Popup_offers_only_filled_non_carrier_slots()
    {
        var m = GearBindingsView.Popup(Worn(("Legs", 100), ("RFinger", 900), ("Head", 0)), ["RFinger"], [], Mods,
            _ => null, null, C, S);
        Assert.Null(m.Note);
        Assert.Equal([new GearKey("Legs", 100)], m.Pieces.Select(p => p.Key));

        var byId = GearBindingsView.Popup(Worn(("Legs", 100), ("Ears", 901)), [], [901UL], Mods, _ => null, null, C, S);
        Assert.Equal([new GearKey("Legs", 100)], byId.Pieces.Select(p => p.Key));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-7")]
    [Trait("Plan", "AC-gear-auto-off-8")]
    public void Popup_lists_enabled_mods_first_and_marks_draws_on_piece()
    {
        var names = ItemNameIndex.Of(new Dictionary<ulong, (string, int)> { [100] = ("Ink Top", 456) });
        var m = GearBindingsView.Popup(Worn(("Body", 100)), [], [], Mods, _ => null, names, C, S);
        var list = GearBindingsView.PopupMods(m, m.Pieces[0]);
        Assert.Equal(["lace", "ink", "zeta"], list.Select(x => x.Mod.ModDirectory));
        Assert.True(list[0].On);
        Assert.False(list[1].On);
        Assert.True(list[1].DrawsOnPiece);
        Assert.False(list[0].DrawsOnPiece);
        Assert.Equal(456, m.Pieces[0].ModelSet);
    }

    [Fact]
    [Trait("Plan", "AC-gear-auto-off-8")]
    public void New_binding_starts_unticked_existing_keeps_its_ticks()
    {
        Assert.Empty(GearBindingsView.StartTicks(null));
        var ticks = GearBindingsView.StartTicks(B(Shorts, "Shorts", "lace", "ink"));
        Assert.Equal(["ink", "lace"], ticks.Order());
        Assert.Contains("LACE", ticks);
        // The popup's own ticks come from it alone.
        var popup = System.IO.File.ReadAllText(System.IO.Path.Combine(Here(), "..", "Proteus", "Gui", "GearBindingsSection.cs"));
        Assert.Contains("_ticked = GearBindingsView.StartTicks(had);", popup);
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;

    [Fact]
    [Trait("Plan", "AC-gear-bindings-7")]
    public void Rebinding_asks_to_replace()
    {
        var existing = B(new GearKey("Legs", 100), "Shorts", "lace");
        var m = GearBindingsView.Popup(Worn(("Legs", 100)), [], [], Mods,
            k => k == existing.Key ? existing : null, null, C, S);
        var q = GearBindingsView.ReplaceQuestion(m.Pieces[0], S);
        Assert.Equal(string.Format(S.PopupReplaceFmt, m.Pieces[0].Label), q);
        Assert.Contains("Shorts", m.Pieces[0].Label);

        var fresh = GearBindingsView.Popup(Worn(("Feet", 200)), [], [], Mods, _ => null, null, C, S);
        Assert.Null(GearBindingsView.ReplaceQuestion(fresh.Pieces[0], S));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-55")]
    [Trait("Plan", "AC-gear-bindings-7")]
    public void Popup_skips_slots_holding_nothing_ids()
    {
        ulong nothing = GlamourerItemIds.NothingIdLow;
        var m = GearBindingsView.Popup(Worn(("Legs", 100), ("Head", nothing)), [], [], Mods, _ => null, null, C, S);
        Assert.Equal([new GearKey("Legs", 100)], m.Pieces.Select(p => p.Key));

        var none = GearBindingsView.Popup(Worn(("Head", nothing)), [], [], Mods, _ => null, null, C, S);
        Assert.Equal(S.PopupNothingWorn, none.Note);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-18")]
    public void Bind_disabled_with_no_mods_and_no_switch_off()
    {
        Assert.False(GearBindingsView.CanBind(0, false));
        Assert.True(GearBindingsView.CanBind(0, true));
        Assert.True(GearBindingsView.CanBind(2, false));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-15")]
    public void Popup_without_glamourer_shows_note()
    {
        var m = GearBindingsView.Popup(null, [], [], Mods, _ => null, null, C, S);
        Assert.Equal(S.PopupNoGlamourer, m.Note);
        Assert.Empty(m.Pieces);

        var noMods = GearBindingsView.Popup(Worn(("Legs", 100)), [], [], [], _ => null, null, C, S);
        Assert.Equal(S.PopupNoMods, noMods.Note);
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-28")]
    public void Item_name_prefers_ready_lookup_then_stored_then_item_id()
    {
        var key = new GearKey("Legs", 100);
        var ready = ItemNameIndex.Of(new Dictionary<ulong, (string, int)> { [100] = ("Game Name", 1) });
        Assert.Equal("Game Name", GearBindingsView.ItemName(key, "Stored", ready, S));
        Assert.Equal("Stored", GearBindingsView.ItemName(key, "Stored", new ItemNameIndex(), S));
        Assert.Equal("Stored", GearBindingsView.ItemName(key, "Stored", null, S));
        Assert.Equal(string.Format(S.ItemFmt, 100), GearBindingsView.ItemName(key, null, new ItemNameIndex(), S));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void Apply_and_Update_disabled_with_tooltips_when_not_worn()
    {
        var row = Rows([B(Shorts, "Shorts", "M")], worn: _ => false).Single();
        Assert.Equal(RowGate.NotWorn, row.Gate);
        Assert.Equal(S.ApplyNotWornTip, GearBindingsView.ApplyTip(row.Gate, S));
        Assert.Equal(S.UpdateNotWornTip, GearBindingsView.UpdateTip(row.Gate, S));

        var worn = Rows([B(Shorts, "Shorts", "M")], worn: _ => true).Single();
        Assert.Equal(RowGate.Allowed, worn.Gate);
        Assert.Equal(S.ApplyTip, GearBindingsView.ApplyTip(worn.Gate, S));
        Assert.Equal(S.UpdateTip, GearBindingsView.UpdateTip(worn.Gate, S));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-8")]
    [Trait("Plan", "EDGE-gear-bindings-67")]
    public void Apply_and_Update_disabled_with_off_tip_when_feature_off()
    {
        var row = Rows([B(Shorts, "Shorts", "M")], on: false, worn: _ => true).Single();
        Assert.Equal(RowGate.Off, row.Gate);
        Assert.Equal(S.OffTip, GearBindingsView.ApplyTip(row.Gate, S));
        Assert.Equal(S.OffTip, GearBindingsView.UpdateTip(row.Gate, S));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-8")]
    [Trait("Plan", "EDGE-gear-bindings-67")]
    public void Rows_show_no_worn_marker_while_off()
    {
        var row = Rows([B(Shorts, "Shorts", "M")], on: false, worn: _ => true, coloursOnly: _ => true).Single();
        Assert.False(row.Worn);
        Assert.False(row.ColoursOnly);
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void Actor_host_owned_rows_show_raw_worn_marker_but_keep_actions_gated_off()
    {
        var row = Rows([B(Shorts, "Shorts", "M")], on: false, worn: _ => true, actorHostOwned: true).Single();
        Assert.True(row.Worn);
        Assert.Equal(RowGate.Off, row.Gate);
        Assert.Equal(S.OffTip, GearBindingsView.ApplyTip(row.Gate, S));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-8")]
    public void Live_worn_lookup_matches_exact_slot_item_and_ignores_empty_slots()
    {
        var worn = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase) { ["Body"] = 52419, ["Feet"] = 0 };
        Assert.True(GearBindingsView.IsWornIn(worn, new GearKey("Body", 52419)));
        Assert.False(GearBindingsView.IsWornIn(worn, new GearKey("Body", 52420)));
        Assert.False(GearBindingsView.IsWornIn(worn, new GearKey("Feet", 0)));
        Assert.False(GearBindingsView.IsWornIn(null, new GearKey("Body", 52419)));
    }

    [Fact]
    [Trait("Plan", "AC-gear-bindings-11")]
    [Trait("Plan", "EDGE-gear-bindings-42")]
    public void ColourNotice_prefers_preset_then_gear_then_design()
    {
        Assert.Equal(ColourNoticeKind.Preset, GearBindingsView.ColourNotice(true, true, true));
        Assert.Equal(ColourNoticeKind.GearBinding, GearBindingsView.ColourNotice(false, true, true));
        Assert.Equal(ColourNoticeKind.DesignBinding, GearBindingsView.ColourNotice(false, false, true));
        Assert.Equal(ColourNoticeKind.None, GearBindingsView.ColourNotice(false, false, false));
    }

    [Fact]
    [Trait("Plan", "EDGE-gear-bindings-50")]
    [Trait("Plan", "AC-gear-bindings-6")]
    public void Slot_labels_map_glamourer_slots_to_gear_names()
    {
        Assert.Equal(C.SlotHead, GearBindingsView.SlotLabel("Head", C));
        Assert.Equal(C.SlotBody, GearBindingsView.SlotLabel("Body", C));
        Assert.Equal(C.SlotHands, GearBindingsView.SlotLabel("Hands", C));
        Assert.Equal(C.SlotLegs, GearBindingsView.SlotLabel("Legs", C));
        Assert.Equal(C.SlotFeet, GearBindingsView.SlotLabel("Feet", C));
        Assert.Equal(C.SlotEarrings, GearBindingsView.SlotLabel("Ears", C));
        Assert.Equal(C.SlotNecklace, GearBindingsView.SlotLabel("Neck", C));
        Assert.Equal(C.SlotBracelets, GearBindingsView.SlotLabel("Wrists", C));
        Assert.Equal(C.SlotRightRing, GearBindingsView.SlotLabel("RFinger", C));
        Assert.Equal(C.SlotLeftRing, GearBindingsView.SlotLabel("LFinger", C));
        Assert.Equal("Weird", GearBindingsView.SlotLabel("Weird", C));
        Assert.NotEqual(C.SlotEars, GearBindingsView.SlotLabel("Ears", C));
    }
}
