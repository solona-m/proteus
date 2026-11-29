using System;
using System.Collections.Generic;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>What the Studio's Body size refit does with the size set's YAS box (see <see cref="StudioYas"/>).</summary>
public class StudioYasTests
{
    private const string Top = "chara/equipment/e0000/model/c0201e0000_top.mdl";
    private const string Legs = "chara/equipment/e0000/model/c0201e0000_dwn.mdl";

    private static BodyOption O(string name, string slot = "_top", string rel = "")
        => new("Chest", "Omit", name, rel.Length > 0 ? rel : $"common/{name.Replace(' ', '_')}/c0201e0000{slot}.mdl",
               slot == "_top" ? Top : Legs, slot);

    private static readonly BodyOption Sugar = O("Sugar"), YiggleSugar = O("Yiggle - Sugar"), Cupcake = O("Cupcake");
    private static readonly BodyOption Small = O("Small", "_dwn"), YiggleSmall = O("Yiggle - Small", "_dwn");

    private static YasVersion.Result Found(BodyOption pick, BodyOption yas) => new(YasVersion.Kind.Found, pick, yas, Marker: "yiggle");

    private static Func<string, BodyOption, YasVersion.Result?> Lookup(params YasVersion.Result[] results)
        => (_, pick) => results.FirstOrDefault(r => r.Picked.Rel == pick.Rel);

    private static Dictionary<string, List<BodyOption>> To(params (string Slot, BodyOption[] Picks)[] slots)
        => slots.ToDictionary(s => s.Slot, s => s.Picks.ToList(), StringComparer.Ordinal);

    private static readonly RetargetInputs.Layout TopLayout = new("_top", "_top", null);
    private static readonly Dictionary<string, BodyOption> FromTre = new() { ["_top"] = O("Tre Small") };

    private static string KeyFor(IReadOnlyDictionary<string, List<BodyOption>> to)
    {
        var inputs = RetargetInputs.Assemble(TopLayout, ["_top"], FromTre, to, null);
        return RetargetInputs.Key("top.mdl", "tre", inputs, ["_top"], FromTre, to, [], null, true, true, false);
    }

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-1")]
    public void Box_on_maps_targets_to_their_yas_version_and_the_key_follows()
    {
        // [AC-yas-version-bust-1]
        var to = To(("_top", [Sugar]));
        var lookup = Lookup(Found(Sugar, YiggleSugar));

        var used = StudioYas.EffectiveTargets(to, lookup, box: true);
        Assert.Equal(YiggleSugar, Assert.Single(used["_top"]));
        Assert.NotEqual(KeyFor(to), KeyFor(used));
        var inputs = RetargetInputs.Assemble(TopLayout, ["_top"], FromTre, used, null);
        Assert.Equal([YiggleSugar.Label], RetargetInputs.ToLabels(inputs, ["_top"], used["_top"][0], used));
    }

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-2")]
    public void Box_off_keeps_the_pick_and_warns_a_yas_garment_with_the_version_named()
    {
        // [AC-yas-version-bust-2]
        var result = Found(Sugar, YiggleSugar);
        Assert.Equal(Sugar, StudioYas.Effective(Sugar, result, box: false));
        var notes = StudioYas.NotesFor(result, box: false, garmentYas: true, wornRel: null);
        Assert.Equal([StudioYas.Note.YasGarmentPlainHasYas], notes);
        Assert.True(StudioYas.IsWarning(notes[0]));
        Assert.True(StudioYas.ShowsBox(notes));
    }

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-3")]
    public void No_yas_version_or_already_yas_keeps_the_pick()
    {
        // [AC-yas-version-bust-3]
        var none = new YasVersion.Result(YasVersion.Kind.None, Sugar);
        var already = new YasVersion.Result(YasVersion.Kind.PickedIsYas, YiggleSugar);
        Assert.Equal(Sugar, StudioYas.Effective(Sugar, none, box: true));
        Assert.Equal(YiggleSugar, StudioYas.Effective(YiggleSugar, already, box: true));

        Assert.Empty(StudioYas.NotesFor(none, box: true, garmentYas: false, wornRel: null));
        Assert.Equal([StudioYas.Note.YasGarmentPlainNoYas], StudioYas.NotesFor(none, box: true, garmentYas: true, wornRel: null));
        Assert.Empty(StudioYas.NotesFor(already, box: true, garmentYas: true, wornRel: null));
        Assert.False(StudioYas.Applies("0101"));
        Assert.True(StudioYas.Applies("0201"));
    }

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-4")]
    public void Pending_only_with_the_box_on_and_a_lookup_missing()
    {
        // [AC-yas-version-bust-4]
        var to = To(("_top", [Sugar]));
        Assert.True(StudioYas.Pending(to, Lookup(), box: true));
        Assert.False(StudioYas.Pending(to, Lookup(), box: false));
        Assert.False(StudioYas.Pending(to, Lookup(new YasVersion.Result(YasVersion.Kind.Unreadable, Sugar)), box: true));
        Assert.Equal([StudioYas.Note.Looking], StudioYas.NotesFor(null, box: true, garmentYas: null, wornRel: null));
        Assert.Empty(StudioYas.NotesFor(null, box: false, garmentYas: true, wornRel: null));
    }

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-4")]
    [Trait("Plan", "EDGE-yas-version-bust-18")]
    public void Toggling_the_box_changes_the_key_and_the_changed_slots()
    {
        // [AC-yas-version-bust-4] [EDGE-yas-version-bust-18] Whichever box was toggled, the targets as refitted change,
        // and so the key (dropping the preview) and the slots to check again.
        var to = To(("_top", [Sugar]), ("_dwn", [Small]));
        var lookup = Lookup(Found(Sugar, YiggleSugar), new YasVersion.Result(YasVersion.Kind.None, Small));
        var on = StudioYas.EffectiveTargets(to, lookup, box: true);
        var off = StudioYas.EffectiveTargets(to, lookup, box: false);

        Assert.NotEqual(KeyFor(on), KeyFor(off));
        Assert.Equal(["_top"], StudioYas.ChangedSlots(StudioYas.Signature(off), StudioYas.Signature(on)));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-2")]
    public void Refusal_of_the_yas_version_is_labelled_with_it()
    {
        // [EDGE-yas-version-bust-2]
        Assert.StartsWith(YiggleSugar.Label + ": ", StudioYas.RefusalText(Sugar, YiggleSugar, "too far apart"));
        Assert.Equal("too far apart", StudioYas.RefusalText(Sugar, Sugar, "too far apart"));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-4")]
    public void A_result_for_another_rel_or_mod_never_maps_the_current_pick()
    {
        // [EDGE-yas-version-bust-4] The panel keys results by (body, file); a result for another pick is never this one's.
        var other = Found(Cupcake, O("Yiggle - Cupcake"));
        var to = To(("_top", [Sugar]));
        Assert.Equal(Sugar, Assert.Single(StudioYas.EffectiveTargets(to, Lookup(other), box: true)["_top"]));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-5")]
    public void Each_slot_is_looked_up_in_its_own_body()
    {
        // [EDGE-yas-version-bust-5] The lookup is asked per slot, so a part on a body of its own answers from that body.
        var asked = new List<string>();
        var to = To(("_top", [Sugar]), ("_dwn", [Small]));
        StudioYas.EffectiveTargets(to, (slot, pick) => { asked.Add(slot); return null; }, box: true);
        Assert.Equal(["_dwn", "_top"], asked.Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-6")]
    public void Two_picks_mapping_to_one_yas_version_are_deduplicated()
    {
        // [EDGE-yas-version-bust-6]
        var to = To(("_top", [Sugar, YiggleSugar]));
        var used = StudioYas.EffectiveTargets(to, Lookup(Found(Sugar, YiggleSugar),
                                                         new YasVersion.Result(YasVersion.Kind.PickedIsYas, YiggleSugar)), box: true);
        Assert.Equal(YiggleSugar, Assert.Single(used["_top"]));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-7")]
    public void Yas_version_equal_to_made_for_is_the_same_file()
    {
        // [EDGE-yas-version-bust-7] The existing same-size skip sees the size as refitted.
        var used = StudioYas.Effective(Sugar, Found(Sugar, YiggleSugar), box: true);
        Assert.True(AutoRefitDecisions.SameFile("lava", YiggleSugar, "lava", used));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-9")]
    public void Kept_end_limb_targets_are_mapped()
    {
        // [EDGE-yas-version-bust-9] A shoe keeping its feet is laid out by its legs: the legs' target is the YAS version.
        var layout = new RetargetInputs.Layout("_dwn", "_sho", "_sho");
        var to = StudioYas.EffectiveTargets(To(("_dwn", [Small])), Lookup(Found(Small, YiggleSmall)), box: true);
        var inputs = RetargetInputs.Assemble(layout, ["_dwn"], new Dictionary<string, BodyOption> { ["_dwn"] = O("Tre Legs", "_dwn") },
                                             to, null);
        Assert.Equal(YiggleSmall, Assert.Single(inputs.PrimaryTargets));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-20")]
    public void Remembered_size_is_the_pick()
    {
        // [EDGE-yas-version-bust-20] The swap is made on a copy: the picks the panel remembers are left as they were.
        var to = To(("_top", [Sugar]));
        _ = StudioYas.EffectiveTargets(to, Lookup(Found(Sugar, YiggleSugar)), box: true);
        Assert.Equal(Sugar, Assert.Single(to["_top"]));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-21")]
    public void Box_shows_whenever_a_version_exists_or_is_in_force()
    {
        // [EDGE-yas-version-bust-21]
        var found = Found(Sugar, YiggleSugar);
        Assert.True(StudioYas.ShowsBox(StudioYas.NotesFor(found, box: true, garmentYas: true, wornRel: null)));
        Assert.True(StudioYas.ShowsBox(StudioYas.NotesFor(found, box: false, garmentYas: true, wornRel: null)));
        var ambiguous = new YasVersion.Result(YasVersion.Kind.Ambiguous, Sugar, Tied: [YiggleSugar, O("YAS - Sugar")]);
        Assert.True(StudioYas.ShowsBox(StudioYas.NotesFor(ambiguous, box: true, garmentYas: false, wornRel: null)));
        Assert.False(StudioYas.ShowsBox(StudioYas.NotesFor(new YasVersion.Result(YasVersion.Kind.None, Sugar), box: true,
                                                           garmentYas: false, wornRel: null)));
    }

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-3")]
    [Trait("Plan", "EDGE-yas-version-bust-1")]
    public void Notes_never_contradict_or_claim_an_unread_rig()
    {
        // [AC-yas-version-bust-3] [EDGE-yas-version-bust-1] Ambiguous is never followed by "has no YAS version"; a size
        // that could not be read or was never looked up gets no "isn't YAS" claim; a legs garment no bust wording.
        var ambiguous = new YasVersion.Result(YasVersion.Kind.Ambiguous, Sugar, Tied: [YiggleSugar, O("YAS - Sugar")]);
        Assert.Equal([StudioYas.Note.Ambiguous], StudioYas.NotesFor(ambiguous, box: true, garmentYas: true, wornRel: null));
        foreach (var kind in new[] { YasVersion.Kind.Unreadable, YasVersion.Kind.NotLooked })
            Assert.Empty(StudioYas.NotesFor(new YasVersion.Result(kind, Sugar), box: true, garmentYas: true, wornRel: null));

        var none = new YasVersion.Result(YasVersion.Kind.None, Small);
        Assert.Empty(StudioYas.NotesFor(none, box: true, garmentYas: true, wornRel: null, chest: false));
        Assert.Equal([StudioYas.Note.Swapped],
                     StudioYas.NotesFor(Found(Small, YiggleSmall), box: true, garmentYas: false, wornRel: null, chest: false));
    }

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-4")]
    [Trait("Plan", "EDGE-yas-version-bust-29")]
    public void A_pick_whose_answer_was_dropped_is_looked_up_again()
    {
        // [AC-yas-version-bust-4] [EDGE-yas-version-bust-29] After a rescan (answers cleared) or a refill of the rows, every
        // pick with no answer and none running is asked for again, the frame after — never left "Looking" for good.
        var to = To(("_top", [Sugar]), ("_dwn", [Small]));
        var known = new HashSet<string> { Sugar.Rel };
        var again = StudioYas.ToLookUp(to, (_, pick) => known.Contains(pick.Rel));
        Assert.Equal(("_dwn", Small), Assert.Single(again));

        known.Clear();                                           // a rescan
        Assert.Equal(2, StudioYas.ToLookUp(to, (_, pick) => known.Contains(pick.Rel)).Count);
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-22")]
    public void Plain_garment_on_yas_target_gets_the_muted_note()
    {
        // [EDGE-yas-version-bust-22]
        var swapped = StudioYas.NotesFor(Found(Sugar, YiggleSugar), box: true, garmentYas: false, wornRel: null);
        Assert.Contains(StudioYas.Note.PlainGarmentOnYas, swapped);
        var byHand = StudioYas.NotesFor(new YasVersion.Result(YasVersion.Kind.PickedIsYas, YiggleSugar), box: false,
                                        garmentYas: false, wornRel: null);
        Assert.Equal([StudioYas.Note.PlainGarmentOnYas], byHand);
        Assert.False(StudioYas.IsWarning(StudioYas.Note.PlainGarmentOnYas));
    }

    [Fact]
    [Trait("Plan", "EDGE-yas-version-bust-25")]
    public void A_pair_check_for_the_old_effective_target_is_dropped()
    {
        // [EDGE-yas-version-bust-25] A check started for plain Sugar before the lookup landed is not Yiggle - Sugar's.
        Assert.False(StudioYas.ValidationCurrent(Sugar.Rel, YiggleSugar));
        Assert.True(StudioYas.ValidationCurrent(YiggleSugar.Rel, YiggleSugar));
    }

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-9")]
    [Trait("Plan", "EDGE-yas-version-bust-24")]
    [Trait("Plan", "EDGE-yas-version-bust-32")]
    public void A_remembered_size_with_a_worn_plain_size_gets_the_warning()
    {
        // [AC-yas-version-bust-9] [EDGE-yas-version-bust-24] [EDGE-yas-version-bust-32] Whatever filled the row.
        var found = Found(Sugar, YiggleSugar);
        var worn = StudioYas.NotesFor(found, box: true, garmentYas: true, wornRel: Sugar.Rel);
        Assert.Equal([StudioYas.Note.SwappedFromWorn], worn);
        Assert.True(StudioYas.IsWarning(worn[0]));
        Assert.Equal([StudioYas.Note.SwappedFromWorn], StudioYas.NotesFor(found, box: true, garmentYas: true, wornRel: Cupcake.Rel));
        Assert.Equal([StudioYas.Note.Swapped], StudioYas.NotesFor(found, box: true, garmentYas: true, wornRel: YiggleSugar.Rel));
        Assert.Equal([StudioYas.Note.Swapped], StudioYas.NotesFor(found, box: true, garmentYas: true, wornRel: null));
        Assert.False(StudioYas.IsWarning(StudioYas.Note.Swapped));
    }

    [Fact]
    [Trait("Plan", "AC-yas-version-bust-9")]
    [Trait("Plan", "EDGE-yas-version-bust-29")]
    public void Worn_cache_is_per_body_and_slot_and_cleared_on_garment_body_part_pick_and_rescan()
    {
        // [AC-yas-version-bust-9] [EDGE-yas-version-bust-29]
        var cache = new StudioYas.WornCache();
        int asked = 0;
        string? Resolve(string dir, string slot) { asked++; return dir == "lava" ? $"{dir}/{slot}" : null; }
        string Dir(string slot) => slot == "_dwn" ? "rue" : "lava";

        Assert.Equal([("lava", "_top"), ("rue", "_dwn")], cache.Missing(["_top", "_dwn"], Dir));
        for (int frame = 0; frame < 3; frame++) cache.Ensure(["_top", "_dwn"], Dir, Resolve);
        Assert.Equal(2, asked);                                  // once per key, the null answer included
        Assert.Equal("lava/_top", cache.Get("lava", "_top"));
        Assert.Null(cache.Get("rue", "_dwn"));
        Assert.True(cache.Has("rue", "_dwn"));
        Assert.Empty(cache.Missing(["_top", "_dwn"], Dir));

        cache.Set("other", "_top", "x");                         // another body, the same slot: kept apart
        Assert.Equal("lava/_top", cache.Get("lava", "_top"));

        cache.Invalidate("_dwn");                                // a part's own body picked
        Assert.Equal([("rue", "_dwn")], cache.Missing(["_top", "_dwn"], Dir));
        cache.Ensure(["_top", "_dwn"], Dir, Resolve);
        Assert.Equal(3, asked);

        var found = new Dictionary<(string, string), YasVersion.Result> { [("lava", "x")] = Found(Sugar, YiggleSugar) };
        StudioYas.OnRescan(found, cache);                        // a rescan (and garment or body change: InvalidateAll)
        Assert.Empty(found);
        Assert.Equal(2, cache.Missing(["_top", "_dwn"], Dir).Count);
    }
}
