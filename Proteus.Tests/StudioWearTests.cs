using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Interop;
using Proteus.Services;
using Xunit;
using Group = Proteus.Services.StudioWearPlan.Group;
using Item = Proteus.Services.StudioWearPlan.Item;
using Redirect = Proteus.Services.PenumbraModMeta.Redirect;

namespace Proteus.Tests;

/// <summary>Which options a model picked in the Studio ticks, and which item shows it.</summary>
public class StudioWearPlanTests
{
    internal const string Top = "chara/equipment/e6255/model/c0201e6255_top.mdl";

    private static StudioWearPlan.Switch Choose(Redirect row, Group[] groups, Redirect[] redirects, Dictionary<string, List<string>> ticked,
                                                params string[] own)
        => StudioWearPlan.Choose(row, groups, redirects, own, ticked);

    [Fact]
    [Trait("Plan", "AC-body-size-ease-9")]
    public void A_single_choice_group_selects_the_option_and_nothing_when_it_is_on()
    {
        var row = new Redirect(Top, "l.mdl", "Size / L");
        Group[] groups = [new("Size", "Single", ["M", "L"])];
        var change = Assert.Single(Choose(row, groups, [row], new() { ["Size"] = ["M"] }).Changes);
        Assert.Equal(("Size", "L"), (change.Group, change.Options.Single()));
        Assert.Empty(Choose(row, groups, [row], new() { ["Size"] = ["L"] }).Changes);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-14")]
    public void A_multi_choice_group_swaps_only_the_options_giving_the_same_model()
    {
        var row = new Redirect(Top, "l.mdl", "Parts / L");
        Group[] groups = [new("Parts", "Multi", ["M", "L", "Bow"])];
        Redirect[] all = [row, new(Top, "m.mdl", "Parts / M"), new("chara/x.mdl", "bow.mdl", "Parts / Bow")];
        var change = Assert.Single(Choose(row, groups, all, new() { ["Parts"] = ["M", "Bow"] }).Changes);
        Assert.Equal(["Bow", "L"], change.Options);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-14")]
    public void What_cannot_be_ticked_from_here_is_never_guessed()
    {
        var combining = new Redirect(Top, "l.mdl", "Mix / #2");
        Assert.True(Choose(combining, [new("Mix", "Combining", ["A", "B"])], [combining], new()).Unclear);

        // "A / B / C" is option "C" of "A / B", or "B / C" of "A": told by the mod's real names, and by neither when both fit.
        var row = new Redirect(Top, "l.mdl", "A / B / C");
        Assert.Equal("A / B", Choose(row, [new("A / B", "Single", ["C"]), new("A", "Single", ["B"])], [row], new()).Changes.Single().Group);
        var both = Choose(row, [new("A / B", "Single", ["C"]), new("A", "Single", ["B / C"])], [row], new());
        Assert.True(both.Unclear);
        Assert.Empty(both.Changes);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-14")]
    public void A_refit_group_of_ours_goes_back_to_original_and_an_authors_group_is_left()
    {
        Group[] groups = [new("Size", "Single", ["M"]), new("Body — top", "Single", ["Original", "Rue — Small"]), new("Alt", "Single", ["Off", "On"])];
        var row = new Redirect(Top, "d.mdl", "");
        Redirect[] all = [row, new(Top, "s.mdl", "Body — top / Rue — Small"), new(Top, "alt.mdl", "Alt / On")];
        var ticked = new Dictionary<string, List<string>> { ["Body — top"] = ["Rue — Small"], ["Alt"] = ["On"] };
        var change = Assert.Single(Choose(row, groups, all, ticked, "Body — top").Changes);
        Assert.Equal(("Body — top", "Original"), (change.Group, change.Options.Single()));

        // The author's size picked: ours would go on winning over it.
        var size = new Redirect(Top, "m.mdl", "Size / M");
        Assert.Equal(["Size", "Body — top"], Choose(size, groups, [.. all, size], ticked, "Body — top").Changes.Select(c => c.Group));
    }

    private static Item I(uint row, int variant, int[] races, bool men = true, bool women = true)
        => new(row, variant, "Item " + row, races.ToHashSet(), men, women);

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-13")]
    public void The_item_is_one_the_character_may_wear_and_always_the_same()
    {
        Item[] items = [I(9, 1, [1]), I(5, 2, [1, 4]), I(7, 1, [1, 4]), I(3, 1, [1, 4], women: false), I(8, 1, [1, 4])];
        Assert.Equal(7u, StudioWearPlan.ItemFor(items, race: 4, male: false)!.Row);
        Assert.Equal(3u, StudioWearPlan.ItemFor(items, race: 4, male: true)!.Row);
        Assert.Null(StudioWearPlan.ItemFor(items, race: 8, male: true));
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-13")]
    public void An_item_filling_several_slots_is_found_by_each_and_none_is_known_until_read()
    {
        var index = new WearableItems();
        Assert.Null(index.For("Body", 6255));
        index.Publish([(["Body", "Legs"], 6255, I(1, 1, [1]))]);
        Assert.Equal(1u, Assert.Single(index.For("Body", 6255)!).Row);
        Assert.Single(index.For("Legs", 6255)!);
        Assert.Empty(index.For("Feet", 6255)!);
    }

    [Theory]
    [Trait("Plan", "EDGE-body-size-ease-16")]
    [InlineData(Top, "Body", 6255)]
    [InlineData("chara/accessory/a0053/model/c0101a0053_ril.mdl", "LFinger", 53)]
    [InlineData("chara/human/c0201/obj/hair/h0001/model/c0201h0001_hir.mdl", null, 0)]
    [InlineData("chara/human/c0201/obj/face/f0001/model/c0201f0001_fac.mdl", null, 0)]
    public void Only_gear_has_an_item(string path, string? slot, int set)
    {
        Assert.Equal(slot, StudioWearPlan.GearOf(path)?.Slot);
        Assert.Equal(set, StudioWearPlan.GearOf(path)?.Set ?? 0);
    }

    private const string Mens = "chara/equipment/e6255/model/c0101e6255_top.mdl";
    private const string Miqote = "chara/equipment/e6255/model/c0801e6255_top.mdl";

    [Theory]
    [Trait("Plan", "EDGE-body-size-ease-13")]
    [InlineData("0201", Mens, null, Top, Top)]        // the game has the women's
    [InlineData("0201", Mens, null, null, null)]      // it has none: the men's is drawn
    [InlineData("0201", Mens, Top, null, Top)]        // the women's is on the character
    [InlineData("0201", Mens, Mens, Top, null)]       // the men's is, whatever the game ships
    [InlineData("0801", Top, null, Miqote, Miqote)]   // the race's own comes before the shared one
    [InlineData("0801", Top, null, Mens, null)]       // the women's comes before the men's
    [InlineData("0201", Miqote, null, Top, Top)]      // another race's is never fallen back to
    public void The_model_drawn_instead_is_the_nearest_of_the_races_own(string race, string picked, string? drawn, string? shipped, string? instead)
        => Assert.Equal(instead, StudioWearPlan.DrawnInstead(picked, race, drawn == null ? [] : [drawn], p => p == shipped));

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-13")]
    public void The_characters_race_is_read_off_its_face_not_its_gear_or_skin()
    {
        Assert.Equal("0801", StudioWearPlan.RaceOf([Top, "chara/human/c0201/obj/body/b0003/model/c0201b0003_top.mdl",
                                                    "chara/human/c0801/obj/face/f0001/model/c0801f0001_fac.mdl"]));
        Assert.Null(StudioWearPlan.RaceOf([Top]));
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-9")]
    public void Worn_is_told_whatever_races_model_is_drawn()
    {
        Assert.True(StudioWearPlan.IsWorn(Top, ["chara/equipment/e6255/model/c0801e6255_top.mdl"]));
        Assert.False(StudioWearPlan.IsWorn(Top, ["chara/equipment/e6255/model/c0201e6255_dwn.mdl", "chara/equipment/e0001/model/c0201e0001_top.mdl"]));
    }
}

/// <summary>A model picked in the Studio put on the character, over a real mod folder and a scripted game.</summary>
public sealed class StudioWearTests : IDisposable
{
    private const string Top = StudioWearPlanTests.Top;
    private readonly string mods = Path.Combine(Path.GetTempPath(), "proteus-wear-" + Guid.NewGuid().ToString("N"));
    private readonly string root;
    private readonly Game game;

    public StudioWearTests()
    {
        root = Path.Combine(mods, "Outfit");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile), PenumbraModMeta.NewMetaJson("Outfit", "Someone", ""));
        foreach (string f in new[] { "m.mdl", "l.mdl" }) File.WriteAllBytes(Path.Combine(root, f), [1]);
        PenumbraModMeta.WriteFileOptionGroup(root, "Size", _ => 0,
            [new PenumbraModMeta.FileOption("M", new Dictionary<string, string> { [Top] = "m.mdl" }),
             new PenumbraModMeta.FileOption("L", new Dictionary<string, string> { [Top] = "l.mdl" })], 0);
        game = new Game(root);
    }

    public void Dispose()
    {
        try { Directory.Delete(mods, recursive: true); } catch { /* best effort */ }
    }

    private StudioWear.Result Pick(string file = "l.mdl", string source = "Size / L", string path = Top)
        => new StudioWear(game, () => true).Put(root, new Redirect(path, file, source));

    /// <summary>Draws what the ticks publish, as Penumbra would.</summary>
    private sealed class Game(string root) : IStudioWearGame
    {
        public bool On = true, Held, HeldByUs, HeldOn = true, GlamourerThere = true;
        public string Ticked = "M", HeldTicked = "M";
        public string? OtherMod;
        public List<string> Drawn = ["chara/equipment/e6255/model/c0201e6255_top.mdl"];
        public IReadOnlyList<Item>? Wearing = [new(77, 1, "Coat", new HashSet<int> { 4 }, false, true)];
        public List<string> Did = [];

        public Guid? InCollection = Guid.Empty;
        public Guid? Collection() => InCollection;
        public PenumbraBridge.ModSettingsSnapshot? Settings(Guid c, string mod)
            => new(Held ? HeldOn : On, 0, new() { ["Size"] = [Held ? HeldTicked : Ticked] }, false, Held);
        public IReadOnlyDictionary<string, List<string>>? TickedBeneath(Guid c, string mod) => new Dictionary<string, List<string>> { ["Size"] = [Ticked] };
        public bool HeldByProteus(Guid c, string mod) => Held && HeldByUs;
        public string HolderOf(Guid c, string mod) => "Glamourer";
        public bool Enable(Guid c, string mod) { Did.Add("enable"); return On = true; }
        public bool SetOption(Guid c, string mod, string group, IReadOnlyList<string> o) { Did.Add("option " + o[0]); Ticked = o[0]; return true; }
        public bool ChangeHold(Guid c, string mod, string group, IReadOnlyList<string> o) { Did.Add("hold " + o[0]); HeldTicked = o[0]; return true; }
        public string? Resolve(string path)
            => OtherMod != null ? Path.Combine(Path.GetDirectoryName(root)!, OtherMod, "x.mdl")
             : (Held ? HeldOn : On) ? Path.Combine(root, (Held ? HeldTicked : Ticked).ToLowerInvariant() + ".mdl") : path;
        public IEnumerable<string> DrawnModels() => Drawn;
        public HashSet<string> Shipped = [];
        public bool GameHas(string path) => Shipped.Contains(path);
        public IReadOnlyList<Item>? Items(string label, int set) => Wearing;
        public (int, bool)? Player() => (4, false);
        public bool Carrier;
        public bool CarrierIn(string slot) => Carrier;
        public string? Equip(string slot, ulong item) { Did.Add($"equip {slot} {item}"); return GlamourerThere ? null : "unavailable"; }
        public void LeaveAsChosen(string mod) => Did.Add("leave " + mod);
        public void Redraw() => Did.Add("redraw");
    }

    [Theory]
    [Trait("Plan", "AC-studio-wear-option-2")]
    [Trait("Plan", "EDGE-studio-wear-option-3")]
    [Trait("Plan", "EDGE-studio-wear-option-6")]
    [InlineData("worn")]
    [InlineData("mod off, not worn")]
    [InlineData("held by another plugin")]
    [InlineData("unreadable")]
    [InlineData("no collection")]
    public void With_the_setting_off_a_pick_changes_nothing(string state)
    {
        switch (state)
        {
            case "mod off, not worn": game.On = false; game.Drawn = []; break;
            case "held by another plugin": game.Held = true; break;
            case "unreadable": File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile), "{ half written"); break;
            case "no collection": game.InCollection = null; break;
        }
        // The state is one a pick would act on or warn about.
        var on = Pick();
        Assert.NotEmpty(state == "worn" ? game.Did : on.Codes);
        if (state == "mod off, not worn") game.On = false;   // that pick switched it on
        game.Did.Clear();

        var r = new StudioWear(game, () => false).Put(root, new Redirect(Top, "m.mdl", "Size / M"));
        Assert.Empty(game.Did);
        Assert.Equal("", r.Message);
        Assert.False(r.Showing);
        Assert.Equal(["setting-off"], r.Codes);
    }

    [Fact]
    [Trait("Plan", "AC-studio-wear-option-1")]
    [Trait("Plan", "EDGE-studio-wear-option-4")]
    public void The_setting_is_read_at_each_pick()
    {
        bool setting = false;
        var wear = new StudioWear(game, () => setting);
        var row = new Redirect(Top, "l.mdl", "Size / L");
        wear.Put(root, row);
        Assert.Empty(game.Did);
        setting = true;
        Assert.True(wear.Put(root, row).Showing);
        Assert.Equal(["leave Outfit", "option L", "redraw"], game.Did);
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-9")]
    [Trait("Plan", "AC-studio-wear-option-1")]
    public void A_worn_piece_changes_size_and_is_not_equipped_again()
    {
        var r = Pick();
        Assert.True(r.Showing);
        Assert.Equal("", r.Message);
        Assert.Equal(["leave Outfit", "option L", "redraw"], game.Did);
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-9")]
    public void A_mod_that_was_off_is_switched_on_and_said_and_its_item_put_on()
    {
        game.On = false;
        game.Drawn = [];
        var r = Pick();
        Assert.True(r.Showing);
        Assert.Equal(["leave Outfit", "enable", "option L", "equip Body 77"], game.Did);
        Assert.Equal(["mod-on", "option", "equipped"], r.Codes);
        Assert.Contains("Coat", r.Message);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-19")]
    public void A_size_already_on_is_only_put_on()
    {
        game.Ticked = "L";
        game.Drawn = [];
        Assert.True(Pick().Showing);
        Assert.Equal(["leave Outfit", "equip Body 77"], game.Did);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-12")]
    public void A_designs_hold_of_ours_changes_too_and_any_other_is_only_said()
    {
        game.Held = game.HeldByUs = true;
        Assert.True(Pick().Showing);
        Assert.Equal(["leave Outfit", "option L", "hold L", "redraw"], game.Did);

        foreach (var (ours, on) in new[] { (false, true), (true, false) })   // another plugin's; ours, with the mod off
        {
            var held = new Game(root) { Held = true, HeldByUs = ours, HeldOn = on };
            var r = new StudioWear(held, () => true).Put(root, new Redirect(Top, "l.mdl", "Size / L"));
            Assert.False(r.Showing);
            Assert.Equal(["held"], r.Codes);
            Assert.Contains("Glamourer", r.Message);
            Assert.Equal(["leave Outfit"], held.Did);
        }
    }

    [Theory]
    [Trait("Plan", "EDGE-body-size-ease-13")]
    [InlineData("none", "no-item")]
    [InlineData("men's", "not-wearable")]
    [InlineData("reading", "items-loading")]
    [InlineData("no glamourer", "not-equipped:unavailable")]
    [InlineData("carrier", "carrier-slot")]
    public void Nothing_to_put_on_still_switches_the_size_and_says_why(string why, string code)
    {
        game.Drawn = [];
        switch (why)
        {
            case "none": game.Wearing = []; break;
            case "men's": game.Wearing = [new(77, 1, "Coat", new HashSet<int> { 4 }, true, false)]; break;
            case "reading": game.Wearing = null; break;
            case "carrier": game.Carrier = true; break;
            default: game.GlamourerThere = false; break;
        }
        var r = Pick();
        Assert.True(r.Showing);
        Assert.Contains("option L", game.Did);
        Assert.Equal(code, r.Codes[^1]);
        Assert.NotEqual("", r.Message);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-14")]
    public void A_mod_that_is_off_stays_off_for_an_option_that_cannot_be_ticked()
    {
        game.On = false;
        var r = Pick(source: "Mix / #2");
        Assert.Equal(["option-unclear"], r.Codes);
        Assert.Equal(["leave Outfit"], game.Did);
        Assert.False(game.On);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-14")]
    public void A_mod_that_cannot_be_read_is_left_and_said()
    {
        game.On = false;
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile), "{ half written");
        var r = Pick();
        Assert.False(r.Showing);
        Assert.Equal(["unreadable"], r.Codes);
        Assert.Contains("Size / L", r.Message);
        Assert.Contains("l.mdl", Pick(source: "").Message);       // the mod's default files have no option to name
        Assert.Equal(["leave Outfit", "leave Outfit"], game.Did);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-15")]
    public void Another_mod_that_wins_is_named_and_nothing_is_equipped()
    {
        game.OtherMod = "Louder Coat";
        game.Drawn = [];
        var r = Pick();
        Assert.False(r.Showing);
        Assert.Equal("other-mod", r.Codes[^1]);
        Assert.Contains("Louder Coat", r.Message);
        Assert.DoesNotContain(game.Did, d => d.StartsWith("equip"));
    }

    private const string MensTop = "chara/equipment/e6255/model/c0101e6255_top.mdl";
    private const string Face = "chara/human/c0801/obj/face/f0001/model/c0801f0001_fac.mdl";

    /// <summary>One more group, "Cut", publishing the men's model, and the women's too when <paramref name="both"/>.</summary>
    private void MensCut(bool both)
    {
        var files = new Dictionary<string, string> { [MensTop] = "m.mdl" };
        if (both) files[Top] = "l.mdl";
        PenumbraModMeta.WriteFileOptionGroup(root, "Cut", _ => 0, [new PenumbraModMeta.FileOption("Wide", files)], 0);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-13")]
    public void Another_races_model_that_is_not_drawn_changes_nothing_and_says_so()
    {
        MensCut(both: false);
        game.On = false;
        game.Drawn = [Face];
        game.Shipped = [Top];
        var r = Pick(file: "m.mdl", source: "Cut / Wide", path: MensTop);
        Assert.False(r.Showing);
        Assert.Equal(["other-race"], r.Codes);
        Assert.Equal(["leave Outfit"], game.Did);
        Assert.False(game.On);

        // The mod says itself which races have the model: what the game ships no longer tells.
        string meta = Path.Combine(root, PenumbraModMeta.MetaFile);
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(meta))!;
        json["DefaultData"] = System.Text.Json.Nodes.JsonNode.Parse(
            """{"Files":{},"FileSwaps":{},"Manipulations":[{"Type":"Eqdp","Manipulation":{"Entry":0,"Gender":"Female","Race":"Midlander","SetId":6255,"Slot":"Body"}}]}""");
        File.WriteAllText(meta, json.ToJsonString());
        Assert.DoesNotContain("other-race", Pick(file: "m.mdl", source: "Cut / Wide", path: MensTop).Codes);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-13")]
    public void The_drawn_races_model_of_the_same_option_is_shown_instead()
    {
        MensCut(both: true);
        game.Ticked = "L";
        game.Drawn = [Face];
        game.Shipped = [Top];
        var r = Pick(file: "m.mdl", source: "Cut / Wide", path: MensTop);
        Assert.True(r.Showing);
        Assert.Equal(["equipped", "race-model"], r.Codes.TakeLast(2));
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-15")]
    public void Proteuss_own_output_is_not_blamed_as_another_mod()
    {
        game.OtherMod = SidecarDiscoveryService.ManagedModDir;
        var r = Pick();
        Assert.Equal("own-output", r.Codes[^1]);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-16")]
    public void Hair_the_character_does_not_have_is_said()
    {
        const string hair = "chara/human/c0801/obj/hair/h0001/model/c0801h0001_hir.mdl";
        PenumbraModMeta.WriteFileOptionGroup(root, "Hair", _ => 0,
            [new PenumbraModMeta.FileOption("On", new Dictionary<string, string> { [hair] = "l.mdl" })], 0);
        game.Ticked = "L";
        Assert.Equal(["not-worn"], Pick(source: "Hair / On", path: hair).Codes);
        game.Drawn = [hair];
        Assert.Empty(Pick(source: "Hair / On", path: hair).Codes);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-16")]
    public void An_imported_piece_has_its_option_ticked_and_nothing_equipped()
    {
        game.Drawn = [];
        var r = Pick(file: "Proteus/content/top.mdl");   // drawn out of Proteus's own mod: the mod publishes no such file
        Assert.Equal(["leave Outfit", "option L", "redraw"], game.Did);
        Assert.Equal("", r.Message);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-16")]
    public void An_imported_piece_is_never_refused_for_the_races_the_game_ships()
    {
        game.Drawn = [Face];
        game.Shipped = ["chara/equipment/e6255/model/c0801e6255_top.mdl"];
        Assert.Equal(["option"], Pick(file: "Proteus/content/top.mdl").Codes);
        Assert.Contains("option L", game.Did);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-16")]
    public void A_weapon_is_not_called_a_hairstyle()
    {
        const string weapon = "chara/weapon/w0801/obj/body/b0006/model/w0801b0006.mdl";
        PenumbraModMeta.WriteFileOptionGroup(root, "Weapon", _ => 0,
            [new PenumbraModMeta.FileOption("On", new Dictionary<string, string> { [weapon] = "l.mdl" })], 0);
        game.Ticked = "L";
        Assert.Empty(Pick(source: "Weapon / On", path: weapon).Codes);
    }
}

/// <summary>Only a click in the model list wears anything, and auto refit leaves what it put on.</summary>
public class StudioWearWiringTests
{
    private const string Panel = "Proteus/Gui/PartsPanel.cs";
    private const string Watcher = "Proteus/Services/AutoRefit/AutoRefitWatcher.cs";

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-11")]
    [Trait("Plan", "EDGE-body-size-ease-19")]
    [Trait("Plan", "EDGE-studio-wear-option-5")]
    [Trait("Plan", "EDGE-studio-wear-option-7")]
    public void Only_the_click_and_the_harness_wear_a_pick()
    {
        static int Count(string text, string part) => text.Split(part).Length - 1;
        Assert.Equal(1, Count(SourceText.Read(Panel), "WearPicked();"));
        Assert.Equal(1, Count(SourceText.Read("Proteus/Gui/PartsPanel.Harness.cs"), "WearPicked(equip)"));
        string picker = SourceText.Method(Panel, "private void DrawModelPicker()");
        // A click on the row already open wears it as well.
        Assert.Matches(@"if \(!picked\) continue;[^;]*\n\s*if \(i != modelIndex\) SelectModel\(i\);\s*else FlushPending\(\);\s*WearPicked\(\);", picker);
    }

    [Fact]
    [Trait("Plan", "AC-studio-wear-option-3")]
    public void The_setting_is_on_the_Settings_page_and_reaches_the_pick()
    {
        string general = SourceText.Method("Proteus/Gui/SettingsTab.cs", "private void DrawGeneralToggles()");
        Assert.Matches(@"if \(ImGui\.Checkbox\(s\.StudioWear, ref studioWear\)\)\s*\{\s*config\.StudioWearPicks = studioWear;\s*config\.Save\(\);\s*\}"
                       + @"\s*if \(ImGui\.IsItemHovered\(\)\)\s*ImGui\.SetTooltip\(s\.StudioWearTip\);", general);
        Assert.Matches(@"new StudioWear\(new StudioWearGame\([^;]*\(\) => config\.StudioWearPicks, log\)\);", SourceText.Read("Proteus/Plugin.cs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-studio-wear-option-2")]
    public void A_pick_with_nothing_to_say_takes_the_last_message_down()
        => Assert.Contains("else if (status != null && status == wearSaid) status = null;",
                           SourceText.Method(Panel, "private StudioWear.Result? WearPicked("));

    [Fact]
    [Trait("Plan", "AC-studio-wear-option-2")]
    [Trait("Plan", "EDGE-studio-wear-option-5")]
    public void Opening_another_model_saves_the_waiting_edit_whatever_the_setting()
    {
        string select = SourceText.Method(Panel, "private void SelectModel(");
        Assert.Matches(@"ResetForNewModel\(\);[^}]*modelIndex = index;", select);
        string reset = SourceText.Method(Panel, "private void ResetForNewModel()");
        Assert.Matches(@"FlushPending\(\);[^}]*EndLivePreview\(refreshGame: true\);", reset);
        Assert.DoesNotContain("StudioWearPicks", select + reset);
    }

    [Theory]
    [Trait("Plan", "AC-body-size-ease-10")]
    [Trait("Plan", "EDGE-body-size-ease-28")]
    [Trait("Plan", "EDGE-body-size-ease-30")]
    [InlineData(false, 200, 200, true)]     // what the pick put on
    [InlineData(false, 200, 1200, false)]   // put on later
    [InlineData(false, 50, 2000, true)]     // asked for before the pick, however long it took
    [InlineData(true, 50, 200, true)]       // "refit now", then a pick
    [InlineData(true, 150, 200, false)]     // a pick, then "refit now"
    public void A_pick_holds_off_a_refit_asked_for_before_it_and_one_nobody_asked_for(bool forced, long asked, long now, bool givesWay)
    {
        Assert.Equal(givesWay, AutoRefitWatcher.GivesWayToPick((100, 1100), forced, asked, now));
        Assert.False(AutoRefitWatcher.GivesWayToPick(null, forced, asked, now));
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-20")]
    [Trait("Plan", "EDGE-body-size-ease-28")]
    public void Every_piece_of_the_mod_is_left_and_a_refit_already_saving_is_not_switched_on()
    {
        // By the piece's mod, whatever its slot; and in the same framework step as the switch, before anything is written.
        Assert.Contains("GivesWayToPick(worn.ModDir, all, asked)", SourceText.Method(Watcher, "private string WalkSlot("));
        string apply = SourceText.Method(Watcher, "private async Task<string?> Apply(");
        int gives = apply.IndexOf("if (GivesWayToPick(dir, r.Forced, r.AskedAt)) throw", StringComparison.Ordinal);
        Assert.True(gives > 0 && gives < apply.IndexOf("penumbra.SetModEnabled(", StringComparison.Ordinal)
                              && gives < apply.IndexOf("penumbra.SetModOption(", StringComparison.Ordinal));
        string leave = SourceText.Method("Proteus/Services/AutoRefit/AutoRefitWatcher.StudioPick.cs", "internal void LeaveAsChosen(");
        Assert.True(leave.IndexOf("CancelSlots(slots);", StringComparison.Ordinal) is var cancel and > 0
                    && cancel < leave.IndexOf("studioPicks[modDir] =", StringComparison.Ordinal));
    }
}
