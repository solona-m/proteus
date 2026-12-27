using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;
using static Proteus.Tests.AutoRefitTargetsTests;

namespace Proteus.Tests;

/// <summary>
/// A body mod of its own for one part of a garment in the Studio's Body size tool (<see cref="StudioPartBodies"/>): a
/// long dress's legs onto another body than its chest. The panel is ImGui, which does not run headless; these are the
/// decisions it draws and plans by.
/// </summary>
public class StudioPartBodiesTests
{
    private static readonly RetargetInputs.Layout Whole = new("_top", "_top", null);
    private static readonly RetargetInputs.Layout KeptFeet = new("_dwn", "_sho", "_sho");

    private static Dictionary<string, string> Bodies(params (string Slot, string Dir)[] parts)
        => parts.ToDictionary(p => p.Slot, p => p.Dir, StringComparer.Ordinal);

    private static BodySizeCatalog? CatalogOf(string dir) => Find(dir)?.Catalog;

    // ── the picker ──────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-per-part-target-body-1")]
    [Trait("Plan", "EDGE-per-part-target-body-1")]
    public void Override_is_null_for_the_main_body_and_the_dir_otherwise()
    {
        Assert.Null(StudioPartBodies.Override(Bibo.Dir, Bibo.Dir));
        Assert.Null(StudioPartBodies.Override("Bibo+", "bibo+"));
        Assert.Equal(Yab.Dir, StudioPartBodies.Override(Bibo.Dir, Yab.Dir));
        Assert.Equal(Yab.Dir, StudioPartBodies.Override(null, Yab.Dir));
    }

    [Fact]
    [Trait("Plan", "AC-per-part-target-body-1")]
    public void Resolve_gives_a_part_its_own_body_and_the_rest_the_main_one()
    {
        var bodies = Bodies(("_dwn", Yab.Dir));
        Assert.Equal(new StudioPartBodies.Target(Bibo.Dir, Bibo.Catalog),
                     StudioPartBodies.Resolve("_top", Bibo.Dir, Bibo.Catalog, bodies, CatalogOf));
        Assert.Equal(new StudioPartBodies.Target(Yab.Dir, Yab.Catalog),
                     StudioPartBodies.Resolve("_dwn", Bibo.Dir, Bibo.Catalog, bodies, CatalogOf));
        Assert.Equal(new StudioPartBodies.Target(Bibo.Dir, Bibo.Catalog),
                     StudioPartBodies.Resolve("_glv", Bibo.Dir, Bibo.Catalog, bodies, CatalogOf));
    }

    /// <summary>
    /// The garment's own part never keeps a body of its own: a shoe whose legs were set to one, its box then ticked to keep
    /// the feet, is laid out by its legs — they go onto the body picked above, and their own body goes with its sizes.
    /// </summary>
    [Fact]
    [Trait("Plan", "AC-per-part-target-body-4")]
    [Trait("Plan", "EDGE-per-part-target-body-6")]
    public void A_part_that_becomes_the_garments_own_drops_its_body()
    {
        var stored = Bodies(("_dwn", Yab.Dir));
        var whole = new RetargetInputs.Layout("_sho", "_sho", null);
        Assert.False(StudioPartBodies.DropsForPrimary(stored, whole.Primary));
        Assert.True(StudioPartBodies.DropsForPrimary(stored, KeptFeet.Primary));
    }

    [Fact]
    [Trait("Plan", "AC-per-part-target-body-4")]
    public void A_part_on_its_own_body_never_remembers_its_size_for_the_main_body()
    {
        var stored = Bodies(("_dwn", Yab.Dir));
        Assert.False(StudioPartBodies.Remembers("_dwn", stored));
        Assert.True(StudioPartBodies.Remembers("_top", stored));
        Assert.True(StudioPartBodies.Remembers("_dwn", Bodies()));
    }

    [Fact]
    [Trait("Plan", "AC-per-part-target-body-1")]
    [Trait("Plan", "EDGE-per-part-target-body-6")]
    [Trait("Plan", "EDGE-per-part-target-body-7")]
    public void Offered_only_for_the_whole_garment_without_a_picked_race()
    {
        Assert.True(StudioPartBodies.Offered(Whole, explicitRace: false));
        Assert.False(StudioPartBodies.Offered(KeptFeet, explicitRace: false));
        Assert.False(StudioPartBodies.Offered(Whole, explicitRace: true));
    }

    // ── what a refit is made from ───────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-per-part-target-body-2")]
    [Trait("Plan", "EDGE-per-part-target-body-8")]
    [Trait("Plan", "EDGE-per-part-target-body-19")]
    public void Across_when_a_part_goes_onto_another_body_than_made_for()
    {
        // No part bodies: exactly "a made-for body other than the refit-onto one, or a picked race".
        Assert.False(StudioPartBodies.Across("Bibo+", "Bibo+", ["Bibo+"], explicitRace: false));
        Assert.True(StudioPartBodies.Across("Bibo+", "YAB+", ["YAB+"], explicitRace: false));
        Assert.True(StudioPartBodies.Across("Bibo+", "Bibo+", [], explicitRace: true));
        Assert.True(StudioPartBodies.Across(VanillaBodyCatalog.Key, "Bibo+", [], explicitRace: false));
        // A part on a body of its own other than the made-for one.
        Assert.True(StudioPartBodies.Across("Bibo+", "Bibo+", ["YAB+"], explicitRace: false));
        Assert.True(StudioPartBodies.Across("Bibo+", "YAB+", ["Bibo+"], explicitRace: false));
    }

    [Fact]
    [Trait("Plan", "AC-per-part-target-body-2")]
    public void Target_paths_lead_first_then_each_other_body_once()
    {
        Assert.Equal(["lead.mdl"], StudioPartBodies.TargetPaths("lead.mdl", "YAB+", [("YAB+", "yab-legs.mdl")]));
        Assert.Equal(["lead.mdl", "bibo-legs.mdl"],
                     StudioPartBodies.TargetPaths("lead.mdl", "YAB+",
                                                  [("Bibo+", "bibo-legs.mdl"), ("YAB+", "yab-hands.mdl"), ("bibo+", "BIBO-LEGS.mdl")]));
    }

    [Fact]
    [Trait("Plan", "AC-per-part-target-body-2")]
    [Trait("Plan", "EDGE-per-part-target-body-19")]
    public void Option_name_names_each_body_run()
    {
        var mixed = StudioPartBodies.NamedParts(["_top", "_dwn"], ["M", "Gen A"], "A", s => s == "_dwn" ? "B" : "A");
        Assert.Equal("A — M + B — Gen A", RefitCore.OptionName(mixed));

        // One body: exactly the name it always had.
        var one = StudioPartBodies.NamedParts(["_top", "_dwn"], ["M", "L"], "A", _ => "A");
        Assert.Equal(RefitCore.OptionName("A", ["M", "L"]), RefitCore.OptionName(one));

        // A skin-only redraw has one label for no part: the main body's.
        var skin = StudioPartBodies.NamedParts(["_top", "_dwn"], [KeepEnds.SkinOnlyLabel], "A", _ => "B");
        Assert.Equal(RefitCore.OptionName("A", [KeepEnds.SkinOnlyLabel]), RefitCore.OptionName(skin));
    }

    // ── the hold ────────────────────────────────────────────────────────────

    private static readonly HashSet<string> NoClaim = new(StringComparer.Ordinal);
    private static readonly HashSet<string> LegsClaim = new(StringComparer.Ordinal) { "_dwn" };

    private static StudioPartBodies.KeptOnOwnHeld? Held(string garment, (string, string?)[] parts, IReadOnlySet<string> claims,
                                                        bool lay = true, string source = "X", string main = "X")
        => StudioPartBodies.HeldPart(source, main, garment, parts, claims, lay);

    [Fact]
    [Trait("Plan", "AC-keep-own-body-1")]
    [Trait("Plan", "AC-per-part-target-body-3")]
    [Trait("Plan", "EDGE-keep-own-body-10")]
    [Trait("Plan", "EDGE-keep-own-body-11")]
    [Trait("Plan", "EDGE-keep-own-body-12")]
    [Trait("Plan", "EDGE-keep-own-body-13")]
    [Trait("Plan", "EDGE-keep-own-body-16")]
    [Trait("Plan", "EDGE-keep-own-body-20")]
    [Trait("Plan", "EDGE-per-part-target-body-13")]
    public void Kept_on_own_body_holds_only_unmeasured_shapes()
    {
        var notMeasured = StudioPartBodies.KeptOnOwnReason.NotMeasured;
        // A chest kept on its own body, its legs (claiming none of its skin) onto another: lifted.
        Assert.Null(Held("_top", [("_dwn", "Y")], NoClaim));
        // Legs that claim its skin: held, not measured.
        Assert.Equal(new StudioPartBodies.KeptOnOwnHeld("_dwn", notMeasured), Held("_top", [("_dwn", "Y")], LegsClaim));
        // Hands moved: never measured.
        Assert.Equal(new StudioPartBodies.KeptOnOwnHeld("_glv", notMeasured), Held("_top", [("_glv", "Y")], NoClaim));
        Assert.Equal(new StudioPartBodies.KeptOnOwnHeld("_glv", notMeasured), Held("_top", [("_dwn", "Y"), ("_glv", "Y")], NoClaim));
        // A legs-primary garment whose chest moves: not in the table.
        Assert.Equal(new StudioPartBodies.KeptOnOwnHeld("_top", notMeasured), Held("_dwn", [("_top", "Y")], NoClaim));
        // A part on the main body is not moved.
        Assert.Null(Held("_top", [("_dwn", "x")], LegsClaim));
        Assert.Null(Held("_top", [], NoClaim));
        // Case-insensitive bodies, as everywhere here.
        Assert.Null(Held("_top", [("_dwn", "Y")], NoClaim, source: "x", main: "X"));
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-1")]
    [Trait("Plan", "EDGE-keep-own-body-12")]
    public void Unticked_skin_holds_a_moved_part_with_its_own_reason_after_the_unmeasured_ones()
    {
        Assert.Equal(new StudioPartBodies.KeptOnOwnHeld("_dwn", StudioPartBodies.KeptOnOwnReason.NeedsNewSkin),
                     Held("_top", [("_dwn", "Y")], NoClaim, lay: false));
        // Ticking would not lift an unmeasured part: that reason wins.
        Assert.Equal(new StudioPartBodies.KeptOnOwnHeld("_glv", StudioPartBodies.KeptOnOwnReason.NotMeasured),
                     Held("_top", [("_dwn", "Y"), ("_glv", "Y")], NoClaim, lay: false));
        // Nothing moved: nothing to hold, ticked or not.
        Assert.Null(Held("_top", [("_dwn", "X")], NoClaim, lay: false));
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-7")]
    [Trait("Plan", "EDGE-keep-own-body-14")]
    [Trait("Plan", "EDGE-per-part-target-body-22")]
    public void A_garment_moved_off_its_own_body_is_never_held_here()
    {
        Assert.Null(Held("_top", [("_dwn", "Z")], LegsClaim, lay: false, source: "X", main: "Y"));
        Assert.Null(Held("_top", [("_glv", "X")], NoClaim, source: "X", main: "Y"));   // the chest moves, the hands go to the made-for body
        Assert.Null(Held("_top", [("_dwn", "Y")], NoClaim, source: null, main: "Y"));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-11")]
    public void Lifts_needs_the_table_and_no_claim_while_spans_are_unmeasured()
    {
        Assert.True(StudioPartBodies.Lifts("_top", "_dwn", claimsSkin: false));
        Assert.False(StudioPartBodies.Lifts("_top", "_dwn", claimsSkin: true));
        Assert.False(StudioPartBodies.Lifts("_dwn", "_top", claimsSkin: false));
        Assert.False(StudioPartBodies.Lifts("_top", "_glv", claimsSkin: false));
        Assert.False(StudioPartBodies.Lifts("_top", "_sho", claimsSkin: false));
        Assert.Equal([("_top", "_dwn", false)], StudioPartBodies.KeptOnOwnLifted);
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-1")]
    public void KeptOnOwnBody_is_whether_a_part_is_held()
    {
        foreach (var (garment, parts, claims, lay) in new (string, (string, string?)[], IReadOnlySet<string>, bool)[]
                 {
                     ("_top", [("_dwn", "Y")], NoClaim, true), ("_top", [("_dwn", "Y")], LegsClaim, true),
                     ("_top", [("_dwn", "Y")], NoClaim, false), ("_top", [("_glv", "Y")], NoClaim, true), ("_top", [], NoClaim, false),
                 })
            Assert.Equal(StudioPartBodies.HeldPart("X", "X", garment, parts, claims, lay) != null,
                         StudioPartBodies.KeptOnOwnBody("X", "X", garment, parts, claims, lay));
    }

    [Fact]
    [Trait("Plan", "EDGE-keep-own-body-16")]
    [Trait("Plan", "EDGE-per-part-target-body-12")]
    public void Kept_on_own_body_counts_only_parts_taking_part()
    {
        // The legs have a body of their own but no "made for" size: they do not take part, so nothing is held.
        var stored = Bodies(("_dwn", "Y"));
        var taking = StudioPartBodies.TakingPart(["_top"], stored, offered: true, _ => true);
        string? DirOf(string s) => stored.GetValueOrDefault(s) ?? "X";
        Assert.Null(Held("_top", [.. taking.Where(s => s != "_top").Select(s => (s, DirOf(s)))], LegsClaim));
        var both = StudioPartBodies.TakingPart(["_top", "_dwn"], stored, offered: true, _ => true);
        Assert.NotNull(Held("_top", [.. both.Where(s => s != "_top").Select(s => (s, DirOf(s)))], LegsClaim));
        // The lifted case goes between bodies; under a picked race part bodies are set aside altogether.
        Assert.True(StudioPartBodies.Across("X", "X", ["Y"], explicitRace: false));
        Assert.False(StudioPartBodies.Offered(Whole, explicitRace: true));
    }

    [Fact]
    [Trait("Plan", "AC-keep-own-body-9")]
    [Trait("Plan", "EDGE-keep-own-body-15")]
    public void ExtrasDroppedNote_names_count_body_and_parts()
    {
        Assert.Null(StudioPartBodies.ExtrasDroppedNote(0, "YAB+", ["_dwn"]));
        string note = StudioPartBodies.ExtrasDroppedNote(3, "YAB+", ["_dwn", "_glv"])!;
        Assert.Contains("3", note);
        Assert.Contains("YAB+", note);
        Assert.Contains("_dwn", note);
        Assert.Contains("_glv", note);
    }

    // ── the Rue line ────────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-per-part-target-body-9")]
    [Trait("Plan", "EDGE-per-part-target-body-14")]
    [Trait("Plan", "EDGE-per-part-target-body-22")]
    public void RueApart_warns_across_the_line_only()
    {
        Assert.True(StudioPartBodies.RueApart(Rue.Dir, Rue.Name, Bibo.Dir, Bibo.Name));
        Assert.True(StudioPartBodies.RueApart(Bibo.Dir, Bibo.Name, Rue.Dir, Rue.Name));
        Assert.False(StudioPartBodies.RueApart(Rue.Dir, Rue.Name, LaRue.Dir, LaRue.Name));
        Assert.False(StudioPartBodies.RueApart(Bibo.Dir, Bibo.Name, Yab.Dir, Yab.Name));
    }

    [Fact]
    [Trait("Plan", "EDGE-per-part-target-body-22")]
    public void Rue_apart_never_holds_preview()
    {
        // Rue main, Bibo+ legs, made for another body: offered, and not held — only warned of.
        Assert.True(StudioPartBodies.Offered(Whole, explicitRace: false));
        Assert.Null(StudioPartBodies.HeldPart(Yab.Dir, Rue.Dir, "_top", [("_dwn", Bibo.Dir)], NoClaim, layOnBody: true));
    }

    // ── a part whose body has none of it ────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-per-part-target-body-2")]
    [Trait("Plan", "EDGE-per-part-target-body-3")]
    public void A_part_with_no_sizes_on_its_body_sits_out()
    {
        // LaRue has no hands; "Gone" is not installed.
        var bodies = Bodies(("_glv", LaRue.Dir), ("_sho", "Gone"));
        var hands = StudioPartBodies.Resolve("_glv", Bibo.Dir, Bibo.Catalog, bodies, CatalogOf);
        Assert.Empty(hands.Catalog!.For("_glv", "0201"));
        var feet = StudioPartBodies.Resolve("_sho", Bibo.Dir, Bibo.Catalog, bodies, CatalogOf);
        Assert.Equal("Gone", feet.Dir);
        Assert.Null(feet.Catalog);

        // With nothing to refit onto, the part has no "to" and sits out; the refit is still ready on the chest alone.
        var from = new Dictionary<string, BodyOption> { ["_top"] = Of(Bibo, "_top", "M"), ["_glv"] = Of(Bibo, "_glv", "M") };
        var to = new Dictionary<string, List<BodyOption>> { ["_top"] = [Of(Bibo, "_top", "L")] };
        Assert.Equal(["_top"], RetargetInputs.Chosen(["_top", "_glv"], from, to));
        var inputs = RetargetInputs.Assemble(Whole, ["_top", "_glv"], from, to, null);
        Assert.True(RetargetInputs.Ready(inputs, from, targetHasEnd: false, refused: false));
    }

    // ── two body mods laid out alike ────────────────────────────────────────

    private static readonly BodySizeCatalog RueFiles = new(Path.Combine("mods", "Rue"), [Size("_top", "M"), Size("_dwn", "M")]);
    private static readonly BodySizeCatalog LaRueFiles = new(Path.Combine("mods", "LaRue"), [Size("_top", "M"), Size("_dwn", "M")]);

    [Fact]
    [Trait("Plan", "EDGE-per-part-target-body-4")]
    public void Resolve_takes_each_parts_path_from_its_own_root()
    {
        var bodies = Bodies(("_dwn", "LaRue"));
        BodySizeCatalog? OwnOf(string dir) => dir == "LaRue" ? LaRueFiles : null;
        var legs = StudioPartBodies.Resolve("_dwn", "Rue", RueFiles, bodies, OwnOf);
        var chest = StudioPartBodies.Resolve("_top", "Rue", RueFiles, bodies, OwnOf);
        var size = legs.Catalog!.For("_dwn")[0];
        Assert.Equal(RueFiles.For("_dwn")[0].Rel, size.Rel);   // the same file within each mod...
        Assert.StartsWith(Path.Combine("mods", "LaRue"), legs.Catalog.PathOf(size));   // ...read from the part's own
        Assert.StartsWith(Path.Combine("mods", "Rue"), chest.Catalog!.PathOf(chest.Catalog.For("_top")[0]));
    }

    [Fact]
    [Trait("Plan", "EDGE-per-part-target-body-4")]
    public void Same_rel_on_two_bodies_is_not_the_same_file()
    {
        // What the pair check skips as nothing to do (BodyRetargetPanel.StartValidate): one size of one mod only.
        var rue = RueFiles.For("_dwn")[0];
        var laRue = LaRueFiles.For("_dwn")[0];
        Assert.True(AutoRefitDecisions.SameFile("Rue", rue, "rue", rue));
        Assert.False(AutoRefitDecisions.SameFile("Rue", rue, "LaRue", laRue));
        Assert.NotEqual(RueFiles.PathOf(rue), LaRueFiles.PathOf(laRue));
    }

    // ── set aside, not lost ─────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-per-part-target-body-4")]
    [Trait("Plan", "EDGE-per-part-target-body-6")]
    [Trait("Plan", "EDGE-per-part-target-body-7")]
    public void Effective_hides_but_keeps_part_bodies()
    {
        var stored = Bodies(("_dwn", Yab.Dir));
        Assert.Empty(StudioPartBodies.Effective(stored, offered: false));
        Assert.Equal(stored, StudioPartBodies.Effective(stored, offered: true));
        Assert.Single(stored);   // never cleared by hiding
        Assert.True(StudioPartBodies.SetAside("_dwn", stored, offered: false));
        Assert.False(StudioPartBodies.SetAside("_dwn", stored, offered: true));
        Assert.False(StudioPartBodies.SetAside("_glv", stored, offered: false));
    }

    [Fact]
    [Trait("Plan", "AC-per-part-target-body-4")]
    [Trait("Plan", "EDGE-per-part-target-body-23")]
    public void Hidden_part_bodies_leave_no_trace()
    {
        // The legs set to LaRue, sized there with a file Rue (the main body) has at the same place.
        var stored = Bodies(("_dwn", LaRue.Dir));
        var from = new Dictionary<string, BodyOption> { ["_top"] = Of(Rue, "_top", "M"), ["_dwn"] = Of(Rue, "_dwn", "M") };
        var to = new Dictionary<string, List<BodyOption>>
        {
            ["_top"] = [Of(Rue, "_top", "M")],
            ["_dwn"] = [Of(LaRue, "_dwn", "M")],
        };
        Assert.Equal(Of(Rue, "_dwn", "M").Rel, to["_dwn"][0].Rel);

        // Set aside: the legs sit out of everything a refit is made, keyed and named from.
        var chosen = RetargetInputs.Chosen(["_top", "_dwn"], from, to);
        var taking = StudioPartBodies.TakingPart(chosen, stored, offered: false, _ => true);
        var active = StudioPartBodies.Active(to, stored, offered: false, _ => true);
        Assert.Equal(["_top"], taking);
        Assert.False(active.ContainsKey("_dwn"));
        Assert.Empty(StudioPartBodies.Effective(stored, offered: false));

        // ...exactly as the same refit with no legs body and the legs unchosen. The other parts a plan reads its paths,
        // masks and bodies from are Inputs' Shared (BodyRetargetPanel.StartPlan): none here, so none of them is read.
        var bare = new Dictionary<string, List<BodyOption>> { ["_top"] = [Of(Rue, "_top", "M")] };
        var hiddenInputs = RetargetInputs.Assemble(Whole, ["_top", "_dwn"], from, active, null);
        var bareInputs = RetargetInputs.Assemble(Whole, ["_top", "_dwn"], from, bare, null);
        Assert.Empty(hiddenInputs.Shared);
        Assert.Equal(bareInputs, hiddenInputs with { PrimaryTargets = bareInputs.PrimaryTargets, Shared = bareInputs.Shared });
        // The key, with the part bodies in play as the panel passes them (those of parts taking part, none set aside).
        var inPlay = StudioPartBodies.Effective(stored, offered: false).Where(p => taking.Contains(p.Key))
                                     .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        Assert.Equal(Key(bareInputs, ["_top"], from, bare, null), Key(hiddenInputs, taking, from, active, inPlay));
        Assert.Equal(RefitCore.OptionName("Rue", ["M"]),
                     RefitCore.OptionName(StudioPartBodies.NamedParts(taking, ["M"], "Rue", s => stored.GetValueOrDefault(s) ?? "Rue")));

        // Offered again: the legs come back with their LaRue size.
        Assert.Equal(["_top", "_dwn"], StudioPartBodies.TakingPart(chosen, stored, offered: true, _ => true));
        Assert.Same(to["_dwn"], StudioPartBodies.Active(to, stored, offered: true, _ => true)["_dwn"]);
    }

    /// <summary>
    /// A part whose own body can no longer be read (uninstalled since its size was picked) sits out, rather than being
    /// refitted onto the main body's file of the same name.
    /// </summary>
    [Fact]
    [Trait("Plan", "EDGE-per-part-target-body-3")]
    public void A_part_whose_body_cannot_be_read_sits_out()
    {
        var stored = Bodies(("_dwn", LaRue.Dir));
        var from = new Dictionary<string, BodyOption> { ["_top"] = Of(Rue, "_top", "M"), ["_dwn"] = Of(Rue, "_dwn", "M") };
        var to = new Dictionary<string, List<BodyOption>>
        {
            ["_top"] = [Of(Rue, "_top", "M")],
            ["_dwn"] = [Of(LaRue, "_dwn", "M")],
        };
        bool Gone(string dir) => dir != LaRue.Dir;
        var chosen = RetargetInputs.Chosen(["_top", "_dwn"], from, to);
        Assert.True(StudioPartBodies.SitsOut("_dwn", stored, offered: true, Gone));
        Assert.Equal(["_top"], StudioPartBodies.TakingPart(chosen, stored, offered: true, Gone));
        var active = StudioPartBodies.Active(to, stored, offered: true, Gone);
        Assert.False(active.ContainsKey("_dwn"));
        Assert.Empty(RetargetInputs.Assemble(Whole, ["_top", "_dwn"], from, active, null).Shared);
        // Readable again, it takes part again; a part on the main body never sits out.
        Assert.Equal(["_top", "_dwn"], StudioPartBodies.TakingPart(chosen, stored, offered: true, _ => true));
        Assert.False(StudioPartBodies.SitsOut("_top", stored, offered: false, Gone));
    }

    [Fact]
    [Trait("Plan", "EDGE-per-part-target-body-19")]
    public void Taking_part_is_unchanged_without_part_bodies()
    {
        var none = Bodies();
        Assert.Equal(["_top", "_dwn"], StudioPartBodies.TakingPart(["_top", "_dwn"], none, offered: false, _ => false));
        var to = new Dictionary<string, List<BodyOption>> { ["_dwn"] = [Of(Bibo, "_dwn", "M")] };
        Assert.Same(to, StudioPartBodies.Active(to, none, offered: false, _ => false));
    }

    [Fact]
    [Trait("Plan", "EDGE-per-part-target-body-5")]
    public void Sizes_at_race_read_each_part_from_its_stored_body()
    {
        // At the new race only the legs' own body still offers the legs' file; the main body has none there.
        var mainHere = new BodySizeCatalog("<main>", [Size("_top", "M")]);
        var stored = Bodies(("_dwn", LaRue.Dir));
        var chosen = new Dictionary<string, List<BodyOption>>
        {
            ["_top"] = [Of(Rue, "_top", "M")],
            ["_dwn"] = [Of(LaRue, "_dwn", "M")],
        };
        var kept = RetargetInputs.StillOffered(chosen, StudioPartBodies.SizesAtRace("main", mainHere, stored, CatalogOf, "0201"));
        Assert.Equal(["_dwn", "_top"], kept.Keys.Order(StringComparer.Ordinal));
        // Judged against the main body alone, the legs would be dropped.
        Assert.False(RetargetInputs.StillOffered(chosen, s => mainHere.For(s, "0201")).ContainsKey("_dwn"));
    }

    [Fact]
    [Trait("Plan", "EDGE-per-part-target-body-9")]
    public void Leaving_a_part_out_drops_its_body()
    {
        var stored = Bodies(("_dwn", Yab.Dir), ("_glv", Nails.Dir));
        var left = StudioPartBodies.Without(stored, "_dwn");
        Assert.Equal(["_glv"], left.Keys);
        Assert.Equal(2, stored.Count);
    }

    private static string Key(RetargetInputs.Inputs inputs, IReadOnlyList<string> chosen, Dictionary<string, BodyOption> from,
                              IReadOnlyDictionary<string, List<BodyOption>> to, IReadOnlyDictionary<string, string>? bodies)
        => RetargetInputs.Key("m.mdl", null, inputs, chosen, from, to, [], null, true, true, false, partBodies: bodies);
}
