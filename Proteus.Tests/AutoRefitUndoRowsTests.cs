using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// Undoing the automatic refit of ONE worn piece: what Settings lists, and what the piece's group goes back to while the
/// other worn pieces keep their sizes. Over real temp mod folders.
/// </summary>
public sealed class AutoRefitUndoRowsTests : IDisposable
{
    [Fact]
    [Trait("Plan", "AC-body-size-ease-5")]
    public void Only_switching_back_a_size_the_mod_had_is_not_said_as_nothing_removed()
    {
        Assert.Equal(Localization.Strings.AutoRefit.UndoBack, AutoRefitWatcher.UndoneMessage(0, 0, 1));
        Assert.Contains("1", AutoRefitWatcher.UndoneMessage(1, 0, 1));
        Assert.NotEqual(Localization.Strings.AutoRefit.UndoBack, AutoRefitWatcher.UndoneMessage(0, 1, 1));
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-5")]
    public void Asking_for_a_refit_drops_what_the_last_undo_said()
    {
        Assert.Contains("ForgetOutcome();", SourceText.Method("Proteus/Services/AutoRefit/AutoRefitWatcher.cs", "public void RunNow()"));
        Assert.Contains("if (!current.Busy)", SourceText.Method("Proteus/Services/AutoRefit/AutoRefitWatcher.cs", "private void ForgetOutcome()"));
    }

    private const string Top = "chara/equipment/e6255/model/c0201e6255_top.mdl";
    private const string Legs = "chara/equipment/e6255/model/c0201e6255_dwn.mdl";
    private const string Shoes = "chara/equipment/e6255/model/c0201e6255_sho.mdl";
    private const string Items = "Items";

    private readonly string mods = Path.Combine(Path.GetTempPath(), "proteus-undorows-" + Guid.NewGuid().ToString("N"));
    private readonly AutoRefitPreference pref = new();
    private readonly Dictionary<string, List<string>> ticks = new(StringComparer.OrdinalIgnoreCase);

    public AutoRefitUndoRowsTests() => Directory.CreateDirectory(mods);

    public void Dispose()
    {
        try { Directory.Delete(mods, recursive: true); } catch { /* best effort */ }
    }

    private static string Key(string group) => AutoRefitDecisions.GroupKey("Outfit", group);
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    /// <summary>A mod whose author ships one group of the given type, each option giving the paths it names.</summary>
    private string Outfit(string type, params (string Option, string[] Paths)[] options)
    {
        string root = Path.Combine(mods, "Outfit");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile), PenumbraModMeta.NewMetaJson("Outfit", "Someone", ""));
        PenumbraModMeta.WriteFileOptionGroup(root, Items, _ => 0, options.Select(o => new PenumbraModMeta.FileOption(
            o.Option, o.Paths.ToDictionary(p => p, p => $"author/{o.Option}/{Path.GetFileName(p)}"))).ToList(), 0);
        if (type == "Multi")
        {
            // Written as Penumbra writes a multi-choice group: only the type and the default differ.
            string meta = File.ReadAllText(Path.Combine(root, PenumbraModMeta.MetaFile));
            File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile), meta.Replace("\"Single\"", "\"Multi\""));
            Assert.True(RefitCore.IsMulti(root, Items));
        }
        return root;
    }

    private static void Save(string root, string group, string option, string gamePath, bool auto, string? from = null)
        => Assert.True(BodyRetargetWriter.Save(root, group, gamePath, "Rue+", "Bibo+ — Medium",
                                               [new BodyRetargetWriter.Refit(option, [1, 2, 3], "Medium")], from, auto: auto).Ok);

    private List<AutoRefitUndo.Row> Rows(params (string Slot, string Path)[] worn)
        => AutoRefitUndo.Rows(mods, worn.Select(w => (w.Slot, "Outfit", w.Path)).ToList(), pref,
                              (_, group) => ticks.GetValueOrDefault(group));

    private AutoRefitUndo.GroupPlan Plan(string root, string group, params string[] paths)
        => Assert.Single(AutoRefitUndo.PlansFor(root, paths, pref, g => ticks.GetValueOrDefault(g)), p => p.Group == group);

    [Fact]
    [Trait("Plan", "AC-body-size-ease-4")]
    public void Each_worn_piece_with_a_refit_is_listed_with_its_mod_and_size()
    {
        string root = Outfit("Single", ("M", [Top]));
        Save(root, "Body — top", "Rue+ — Medium", Top, auto: true);
        Save(root, "Body — legs", "Rue+ — A", Legs, auto: true);

        var rows = Rows(("_top", Top), ("_dwn", Legs), ("_sho", Shoes));

        Assert.Equal([("_top", "Outfit", "Rue+ — Medium"), ("_dwn", "Outfit", "Rue+ — A")], rows.Select(r => (r.Slot, r.ModDir, r.Option)));
        Assert.All(rows, r => Assert.Empty(r.With));
        Assert.Equal([Top, Legs], rows.Select(r => r.GamePath));   // another model in the slot since is another piece
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-4")]
    public void A_size_the_mod_had_is_listed_once_proteus_switched_it_on_and_not_when_the_player_had_it()
    {
        string root = Outfit("Single", ("M", [Top]), ("Rue Medium", [Top]));
        Save(root, Items, "Rue S", Top, auto: false);
        ticks[Items] = ["Rue S"];
        Assert.Empty(Rows(("_top", Top)));                      // the player's own pick: nothing switched here

        pref.SwitchedOn.Add(Key(Items));
        pref.Before[Key(Items)] = ["M"];
        Assert.Equal("Rue S", Assert.Single(Rows(("_top", Top))).Option);

        ticks[Items] = ["Rue Medium"];                          // the author's own size: known only by the switch's name
        Assert.Empty(Rows(("_top", Top)));
        pref.AuthorSwitchedOn[Key(Items)] = "Rue Medium";
        Assert.Equal("Rue Medium", Assert.Single(Rows(("_top", Top))).Option);

        pref.Before[Key(Items)] = ["Rue Medium"];               // ticked before Proteus ever touched it
        Assert.Empty(Rows(("_top", Top)));
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-5")]
    public void Only_the_piece_asked_for_is_undone()
    {
        var worn = new (string, string?)[] { ("_top", "Outfit"), ("_dwn", "Outfit"), ("_sho", "Boots"), ("_glv", null) };

        Assert.Equal(["_top"], AutoRefitUndo.SlotsToUndo(worn, "Outfit", "_top"));
        Assert.Equal(["_top", "_dwn"], AutoRefitUndo.SlotsToUndo(worn, "Outfit", null));   // whose queued refits are dropped
        Assert.Equal(["_top", "_dwn", "_sho", "_glv"], AutoRefitUndo.SlotsToUndo(worn, null, null));
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-6")]
    public void A_piece_taken_off_since_it_was_listed_undoes_nothing()
    {
        Assert.Empty(AutoRefitUndo.SlotsToUndo([("_dwn", "Outfit")], "Outfit", "_top"));      // off
        Assert.Empty(AutoRefitUndo.SlotsToUndo([("_top", "Another")], "Outfit", "_top"));     // another mod's there now
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-3")]
    public void An_option_sizing_top_and_legs_says_so_and_takes_both()
    {
        string root = Outfit("Single", ("M", [Top, Legs]));
        Save(root, Items, "Rue S", Top, auto: false, from: "M");
        ticks[Items] = ["Rue S"];
        pref.SwitchedOn.Add(Key(Items));
        pref.Before[Key(Items)] = ["M"];

        Assert.Equal(["_dwn"], Assert.Single(Rows(("_top", Top), ("_dwn", Legs), ("_sho", Shoes)), r => r.Slot == "_top").With);
        var plan = Plan(root, Items, Top);
        Assert.Equal([Top, Legs], AutoRefitUndo.GoingAlong(plan, ticks[Items], [Top, Legs, Shoes]));
        Assert.Equal(["M"], AutoRefitUndo.PutBack(pref, plan, ticks[Items], null, None).Own);
        Assert.Empty(pref.SwitchedOn);
        Assert.Empty(pref.Before);
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-5")]
    [Trait("Plan", "EDGE-body-size-ease-4")]
    public void In_a_multi_choice_group_the_other_pieces_refit_stays_ticked_though_an_earlier_option_went()
    {
        string root = Outfit("Multi", ("Top", [Top]), ("Legs", [Legs]), ("Glow", ["chara/x.tex"]));
        Save(root, Items, "Rue top", Top, auto: true, from: "Top");
        Save(root, Items, "Rue legs", Legs, auto: true, from: "Legs");
        ticks[Items] = ["Glow", "Rue top", "Rue legs"];
        pref.SwitchedOn.Add(Key(Items));
        pref.Before[Key(Items)] = ["Top", "Legs"];

        var plan = Plan(root, Items, Top);
        var removed = AutoRefitUndo.Undo(root, Top)!.Removed.ToHashSet();
        var back = AutoRefitUndo.PutBack(pref, plan, ticks[Items], null, removed);

        // "Glow", ticked since, stays; the legs keep their size; the top is back on the author's.
        Assert.Equal(["Glow", "Rue legs", "Top"], back.Own);
        // Kept for the legs' own undo.
        Assert.Contains(Key(Items), pref.SwitchedOn);
        ticks[Items] = back.Own!;
        plan = Plan(root, Items, Legs);
        removed = AutoRefitUndo.Undo(root, Legs)!.Removed.ToHashSet();
        Assert.Equal(["Glow", "Top", "Legs"], AutoRefitUndo.PutBack(pref, plan, ticks[Items], null, removed).Own);
        Assert.Empty(pref.SwitchedOn);
        Assert.Empty(pref.Before);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-25")]
    public void Two_sizes_the_mod_had_in_one_multi_choice_group_go_back_one_at_a_time_in_the_collection_and_in_a_hold()
    {
        string root = Outfit("Multi", ("Top", [Top]), ("Legs", [Legs]));
        Save(root, Items, "Rue top", Top, auto: false);
        Save(root, Items, "Rue legs", Legs, auto: false);
        ticks[Items] = ["Rue top", "Rue legs"];
        pref.SwitchedOn.Add(Key(Items));
        pref.AuthorSwitchedOn[Key(Items)] = "Rue legs";          // the one switched on last
        pref.Before[Key(Items)] = ["Top", "Legs"];
        pref.HeldBefore[Key(Items)] = ["Legs"];

        var back = AutoRefitUndo.PutBack(pref, Plan(root, Items, Top), ticks[Items], ["Rue top", "Rue legs"], None);

        Assert.Equal(["Rue legs", "Top"], back.Own);
        Assert.Equal(["Rue legs"], back.Held);
        Assert.Equal("Rue legs", pref.AuthorSwitchedOn[Key(Items)]);   // the legs' own, not the undone piece's
        Assert.Contains(Key(Items), pref.SwitchedOn);

        ticks[Items] = back.Own!;
        back = AutoRefitUndo.PutBack(pref, Plan(root, Items, Legs), ticks[Items], back.Held, None);
        Assert.Equal(["Top", "Legs"], back.Own);
        Assert.Equal(["Legs"], back.Held);
        Assert.Empty(pref.AuthorSwitchedOn);
        Assert.Empty(pref.HeldBefore);
    }

    [Theory]
    [Trait("Plan", "EDGE-body-size-ease-3")]
    [InlineData(true)]
    [InlineData(false)]
    public void One_option_sizing_both_in_a_multi_choice_group_gives_both_pieces_their_earlier_options_back(bool legsRefitToo)
    {
        string root = Outfit("Multi", ("Top", [Top]), ("Legs", [Legs]), ("Glow", ["chara/x.tex"]));
        Save(root, Items, "Rue — Small", Top, auto: true, from: "Top");
        Save(root, Items, "Rue — Small", Legs, auto: true, from: "Legs");
        if (legsRefitToo) Save(root, Items, "Rue legs", Legs, auto: false, from: "Legs");
        ticks[Items] = legsRefitToo ? ["Glow", "Rue — Small", "Rue legs"] : ["Glow", "Rue — Small"];
        pref.SwitchedOn.Add(Key(Items));
        pref.Before[Key(Items)] = ["Top", "Legs"];
        pref.HeldBefore[Key(Items)] = ["Legs", "Top"];

        // Planned for the top alone, as when the legs are not worn or only the top's row is clicked.
        var plan = Plan(root, Items, Top);
        var removed = AutoRefitUndo.Undo(root, Top)!.Removed.ToHashSet();
        var back = AutoRefitUndo.PutBack(pref, plan, ticks[Items], ["Rue — Small"], removed);

        // Another size of the legs that stays on is not laid over with the author's.
        Assert.Equal(legsRefitToo ? ["Glow", "Rue legs", "Top"] : ["Glow", "Top", "Legs"], back.Own);
        Assert.Equal(["Legs", "Top"], back.Held);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-3")]
    public void Legs_the_player_ticked_since_are_not_joined_by_the_earlier_ones()
    {
        string root = Outfit("Multi", ("Top", [Top]), ("Legs", [Legs]), ("Shorts", [Legs]));
        Save(root, Items, "Rue — Small", Top, auto: true, from: "Top");
        Save(root, Items, "Rue — Small", Legs, auto: true, from: "Legs");
        ticks[Items] = ["Rue — Small", "Shorts"];
        pref.SwitchedOn.Add(Key(Items));
        pref.Before[Key(Items)] = ["Top", "Legs"];
        var plan = Plan(root, Items, Top);
        var removed = AutoRefitUndo.Undo(root, Top)!.Removed.ToHashSet();
        Assert.Equal(["Shorts", "Top"], AutoRefitUndo.PutBack(pref, plan, ticks[Items], null, removed).Own);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-27")]
    public void An_option_holding_a_hand_made_piece_too_is_switched_back()
    {
        string root = Outfit("Single", ("M", [Top, Legs]));
        Save(root, Items, "Rue S", Legs, auto: false, from: "M");
        Save(root, Items, "Rue S", Top, auto: true, from: "M");
        ticks[Items] = ["Rue S"];
        pref.SwitchedOn.Add(Key(Items));
        pref.Before[Key(Items)] = ["M"];

        var plan = Plan(root, Items, Top);

        Assert.Null(AutoRefitUndo.Undo(root, Top));
        Assert.Equal(["M"], AutoRefitUndo.PutBack(pref, plan, ticks[Items], null, None).Own);
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-5")]
    public void A_refit_baked_for_another_race_puts_the_same_piece_back()
    {
        // Saved at the wearer's race, cut from an option serving the drawn one: the piece is the same.
        const string baked = "chara/equipment/e6255/model/c0801e6255_top.mdl";
        string root = Outfit("Multi", ("Top", [Top]), ("Legs", [Legs]));
        Save(root, Items, "Rue top", baked, auto: true);
        ticks[Items] = ["Rue top", "Legs"];
        pref.SwitchedOn.Add(Key(Items));
        pref.Before[Key(Items)] = ["Top", "Legs"];

        var plan = Plan(root, Items, baked);

        Assert.Equal(["Legs", "Top"], AutoRefitUndo.PutBack(pref, plan, ticks[Items], null, new HashSet<string> { "Rue top" }).Own);
        Assert.False(AutoRefitUndo.SamePiece(Top, Legs));
    }

    [Fact]
    [Trait("Plan", "AC-body-size-ease-5")]
    public void Nothing_is_written_for_a_group_with_nothing_recorded_and_nothing_moved()
    {
        string root = Outfit("Single", ("M", [Top]));
        Save(root, "Body — top", "Rue+ — Medium", Top, auto: true);
        ticks["Body — top"] = ["Rue+ — Medium"];

        var back = AutoRefitUndo.PutBack(pref, Plan(root, "Body — top", Top), ticks["Body — top"], null, new HashSet<string> { "Rue+ — Medium" });

        Assert.Null(back.Own);
        Assert.Null(back.Held);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-4")]
    public void A_mod_that_cannot_be_read_is_told_from_one_whose_group_is_gone()
    {
        string root = Outfit("Single", ("M", [Top]));
        Save(root, Items, "Rue+ — Medium", Top, auto: true);
        string meta = Path.Combine(root, PenumbraModMeta.MetaFile);
        List<string> Unread()
        {
            var unread = new List<string>();
            AutoRefitUndo.PlansFor(root, [Top], pref, _ => null, unread);
            return unread;
        }
        Assert.Empty(Unread());

        File.WriteAllText(meta, "{ half written");
        Assert.Equal([Items], Unread());

        File.WriteAllText(meta, "{ \"FileVersion\": 4, \"Name\": \"Outfit\", \"Groups\": [] }");   // deleted in Penumbra
        Assert.Empty(Unread());

        // Such a mod keeps its size, and the undo says it isn't done.
        string src = File.ReadAllText(Path.Combine(Here(), "..", "Proteus", "Services", "AutoRefit", "AutoRefitWatcher.cs"));
        int skip = src.IndexOf("if (unread.Contains(dir)) continue;", StringComparison.Ordinal);
        Assert.True(skip > 0 && skip < src.IndexOf("AutoRefitUndo.Undo(", StringComparison.Ordinal));
        Assert.Contains("Failed.Count) + unread.Count;", src);
    }

    [Fact]
    [Trait("Plan", "EDGE-body-size-ease-4")]
    public void The_ticks_are_read_before_the_mod_is_edited()
    {
        string src = File.ReadAllText(Path.Combine(Here(), "..", "Proteus", "Services", "AutoRefit", "AutoRefitWatcher.cs"));
        int undo = src.IndexOf("internal void UndoWorn(string? onlyModDir, string? onlySlot = null)", StringComparison.Ordinal);
        int read = src.IndexOf("ignoreTemporary: true)", undo, StringComparison.Ordinal);
        int plans = src.IndexOf("AutoRefitUndo.PlansFor(", undo, StringComparison.Ordinal);
        int edit = src.IndexOf("AutoRefitUndo.Undo(", undo, StringComparison.Ordinal);
        int write = src.IndexOf("AutoRefitUndo.PutBack(", undo, StringComparison.Ordinal);
        Assert.True(undo > 0 && undo < read && read < plans && plans < edit && edit < write);
    }

    private static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
}
