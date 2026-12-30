using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Proteus.Services;
using Xunit;

namespace Proteus.Tests;

/// <summary>
/// A refit of one piece never changes a worn piece whose part is set to None (<see cref="NoneGuard"/>). Over real temp mod
/// folders: a selection is applied only when the guard allows it, and what the None piece then draws is read back from the
/// mod.
/// </summary>
public sealed class RefitPartNoneGuardTests : IDisposable
{
    private const string Top = "chara/equipment/e6255/model/c0201e6255_top.mdl";
    private const string TopOther = "chara/equipment/e6255/model/c0401e6255_top.mdl";
    private const string Legs = "chara/equipment/e6255/model/c0201e6255_dwn.mdl";
    private const string Gloves = "chara/equipment/e6255/model/c0201e6255_glv.mdl";
    private const string Shoes = "chara/equipment/e6255/model/c0201e6255_sho.mdl";
    private const string Size = "Size";
    private const string Watcher = "Proteus/Services/AutoRefit/AutoRefitWatcher.cs";
    private const string Looking = "Proteus/Services/AutoRefit/AutoRefitWatcher.None.cs";

    private readonly string root = Path.Combine(Path.GetTempPath(), "proteus-none-" + Guid.NewGuid().ToString("N"), "Outfit");

    public RefitPartNoneGuardTests()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, PenumbraModMeta.MetaFile), PenumbraModMeta.NewMetaJson("Outfit", "Someone", ""));
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(root)!, recursive: true); } catch { /* best effort */ }
    }

    private static PenumbraModMeta.FileOption Option(string name, params (string Path, string File)[] files)
        => new(name, files.ToDictionary(f => f.Path, f => f.File));

    private void Author(params PenumbraModMeta.FileOption[] options)
        => PenumbraModMeta.WriteFileOptionGroup(root, Size, _ => 0, options, 0);

    private void Outfit() => Author(Option("M", (Top, "a/m_top.mdl"), (Legs, "a/m_dwn.mdl"), (Gloves, "a/m_glv.mdl"), (Shoes, "a/m_sho.mdl")),
                                    Option("L", (Top, "a/l_top.mdl"), (Legs, "a/l_dwn.mdl"), (Gloves, "a/l_glv.mdl"), (Shoes, "a/l_sho.mdl")),
                                    Option("Long", (Top, "a/m_top.mdl"), (Legs, "a/long_dwn.mdl"), (Gloves, "a/m_glv.mdl"), (Shoes, "a/m_sho.mdl")));

    private void Save(string option, string gamePath, string cutFrom, string rel, string slot)
        => Assert.True(BodyRetargetWriter.Save(root, Size, gamePath, "Rue", "Bibo — M", [new BodyRetargetWriter.Refit(option, [1, 2, 3], option)],
                                               cutFrom, auto: true,
                                               provenance: new BodyRetargetWriter.Provenance("Bibo", "x.mdl", new Dictionary<string, string> { [slot] = rel })).Ok);

    private List<PenumbraModMeta.Redirect> Redirects => PenumbraModMeta.TryReadAllRedirects(root)!;

    /// <summary>What a single-choice selection draws at a path: the option's file, else default data's.</summary>
    private string? Draws(string path, params string[] ticked)
        => ticked.Select(o => Size + " / " + o).Append("")
                 .Select(source => Redirects.Where(r => r.Source == source && r.GamePath == path).Select(r => r.File).FirstOrDefault())
                 .FirstOrDefault(f => f != null);

    private static NoneGuard.Piece Worn(string path, string? file, bool unsure = false)
        => new("_" + Path.GetFileNameWithoutExtension(path)[^3..], path, file, unsure);

    private NoneGuard Guard(string[] ticked, params NoneGuard.Piece[] pieces) => new(Redirects, _ => ticked, pieces);

    // ── a shared option ──────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "AC-refit-part-none-3")]
    [Trait("Plan", "EDGE-refit-part-none-23")]
    public void A_none_chest_keeps_its_file_when_the_legs_are_remade()
    {
        Outfit();
        const string shared = "Rue — S + Legs A", legsOnly = "Rue — Legs A";
        Save(shared, Top, "M", "top/s.mdl", "_top");
        Save(shared, Legs, "M", "dwn/a.mdl", "_dwn");
        string refitted = Draws(Top, shared)!;
        Assert.NotEqual("a/m_top.mdl", refitted);

        // The chest now None: the remake of the legs, cut from the author's option, neither pairs nor joins the shared one.
        var record = BodyRetargetWriter.ReadRecord(root)!;
        var legs = new BodyOption("Legs", "", "Legs A", "dwn/a.mdl", "p", "_dwn");
        var plan = RefitCore.PlanOption(Redirects, record, Size, single: true, ["M"], Legs, "a/m_dwn.mdl", "Rue", s => s == "_dwn",
                                        s => s == "_dwn" ? legs : null);
        Assert.False(plan.Paired);
        Assert.Equal("M", plan.CutFrom);
        string option = RefitCore.JoinOption(record, Size, Legs, "Rue", new Dictionary<string, string> { ["_dwn"] = "dwn/a.mdl" },
                                             new Dictionary<string, string> { ["_dwn"] = "dwn/a.mdl" }, legsOnly);
        Assert.Equal(legsOnly, option);

        var chest = Worn(Top, refitted);
        Assert.Equal(["_top"], Guard([shared], chest).Changed(Size, [option], (option, plan.CutFrom)));
        Assert.Equal(refitted, Draws(Top, shared));   // left: nothing saved, nothing switched
        Assert.DoesNotContain(BodyRetargetWriter.ReadRecord(root)!.Options, e => e.Name == legsOnly);

        // Without the guard, the chest falls back to the author's.
        Save(option, Legs, plan.CutFrom!, "dwn/a.mdl", "_dwn");
        Assert.Equal("a/m_top.mdl", Draws(Top, option));
        Assert.Equal(["_top"], Guard([shared], chest).Changed(Size, [option]));   // and Apply's own look says so too
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-13")]
    public void An_author_option_that_changes_a_none_piece_is_refused()
    {
        Outfit();
        PenumbraModMeta.WriteFileOptionGroup(root, "Other", _ => 0, [Option("x", ("chara/x.mdl", "x.mdl"))], 0);
        var guard = Guard(["M"], Worn(Top, "a/m_top.mdl"));
        Assert.Equal(["_top"], guard.Changed(Size, ["L"]));
        Assert.Empty(guard.Changed(Size, ["Long"]));                              // the same chest file
        Assert.Empty(Guard(["M"]).Changed(Size, ["L"]));                          // not worn
        Assert.Equal(["_top"], guard.Changed(Size, []));                          // the option without the piece
        // Refitted instead, cut from the option worn: the chest comes along as it is.
        Assert.Empty(guard.Changed(Size, ["Rue — Legs A"], ("Rue — Legs A", "M")));
        Save("Rue — Legs A", Legs, "M", "dwn/a.mdl", "_dwn");
        Assert.Equal("a/m_top.mdl", Draws(Top, "Rue — Legs A"));
        Assert.Empty(Guard(["M"], Worn(Top, "a/m_top.mdl")).Changed(Size, ["Rue — Legs A"]));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-25")]
    public void An_earlier_refit_with_another_chest_is_not_put_back()
    {
        Outfit();
        Save("Rue — Legs A", Legs, "M", "dwn/a.mdl", "_dwn");   // holds the author's M chest
        var guard = Guard(["L"], Worn(Top, "a/l_top.mdl"));
        Assert.Equal(["_top"], guard.Changed(Size, ["Rue — Legs A"]));
        // Made again into it, it keeps the files it has.
        Assert.Equal(["_top"], guard.Changed(Size, ["Rue — Legs A"], ("Rue — Legs A", "L")));
        Assert.Empty(guard.Changed(Size, ["Rue — Legs B"], ("Rue — Legs B", "L")));
    }

    [Theory]
    [Trait("Plan", "EDGE-refit-part-none-24")]
    [InlineData(false)]
    [InlineData(true)]
    public void A_switch_back_that_changes_a_none_piece_switches_nothing(bool twoGroups)
    {
        Outfit();
        Save("Refit", Top, "M", "top/s.mdl", "_top");
        Save("Refit", Legs, "M", "dwn/a.mdl", "_dwn");
        PenumbraModMeta.WriteFileOptionGroup(root, "Legs", _ => 0, [Option("Short", (Legs, "a/short.mdl"))], 0);
        var remake = new AutoRefitDecisions.Remake(BodyRetargetWriter.Subfolder + "/x.mdl", Size, "Refit", "M", true, ["M"]);
        (string, string, string?)? author = twoGroups ? ("Legs", "Short", null) : null;
        var guard = new NoneGuard(Redirects, g => g == Size ? ["Refit"] : [], [Worn(Top, Draws(Top, "Refit"))]);
        foreach (bool multi in new[] { false, true })
            Assert.Contains(AutoRefitDecisions.SwitchBacks(remake, author),
                            sb => guard.Changed(sb.Group, RefitCore.SwitchBackSelection(multi, guard.Ticked(sb.Group), sb.Options, sb.CutFrom)).Count > 0);
        // All of its groups are asked before the first is switched.
        string back = SourceText.Method(Watcher, "private async Task<bool> SwitchBackToSource(");
        Assert.True(back.IndexOf("WouldChange(", StringComparison.Ordinal) < back.IndexOf("await Apply(", StringComparison.Ordinal));
        Assert.True(back.IndexOf("WouldChange(", StringComparison.Ordinal) > 0);
    }

    // ── a size the mod already has ───────────────────────────────────────────

    private ExistingSize.Found? FindLegs(NoneGuard guard, string savePath = Legs, string slot = "_dwn", bool ask = true)
        => ExistingSize.Find(root, BodyRetargetWriter.ReadRecord(root), Redirects,
                             new ExistingSize.Query(slot, savePath, new Dictionary<string, ExistingSize.Part> { [slot] = new("Rue", "A", true) }, null)
                             {
                                 Ticked = guard.Ticked,
                                 Drawn = _ => true,
                                 NameOf = d => d,
                                 NoneSlots = guard.Slots,
                                 Allows = (group, option) => !ask || guard.Changed(group, [option]).Count == 0,
                             });

    private void ByHand(string option, string gamePath, string cutFrom)
        => Assert.True(BodyRetargetWriter.Save(root, Size, gamePath, "Rue", "Bibo — M", [new BodyRetargetWriter.Refit(option, [4], "A")], cutFrom).Ok);

    [Theory]
    [Trait("Plan", "EDGE-refit-part-none-14")]
    [InlineData(Top)]
    [InlineData(Legs)]
    [InlineData(Gloves)]
    [InlineData(Shoes)]
    public void An_existing_size_never_changes_a_none_piece(string none)
    {
        // Two options: one sizing nothing else, one that also gives the None piece another file.
        string piece = none == Legs ? Gloves : Legs;
        string slot = none == Legs ? "_glv" : "_dwn";
        var plain = new[] { (none, "a/none.mdl"), (piece, "a/piece.mdl") };
        Author(Option("M", plain), Option("Other", plain.Select(f => f.Item1 == none ? (none, "a/other.mdl") : f).ToArray()));
        ByHand("Bad", piece, "Other");
        var guard = Guard(["M"], Worn(none, plain.Single(f => f.Item1 == none).Item2));
        Assert.Null(FindLegs(guard, piece, slot));
        ByHand("Good", piece, "M");
        guard = Guard(["M"], Worn(none, plain.Single(f => f.Item1 == none).Item2));
        Assert.Equal("Good", FindLegs(guard, piece, slot)?.Option);
        File.Delete(Path.Combine(root, BodyRetargetWriter.ReadRecord(root)!.Options.Single(e => e.Name == "Good").File));
        Assert.Null(FindLegs(guard, piece, slot));
        Assert.Equal("Bad", FindLegs(guard, piece, slot, ask: false)?.Option);   // held back by the guard alone
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-14")]
    public void A_joined_option_holding_another_chest_is_refused()
    {
        Outfit();
        Save("Shared", Shoes, "L", "sho/a.mdl", "_sho");
        string joined = RefitCore.JoinOption(BodyRetargetWriter.ReadRecord(root), Size, Legs, "Rue",
                                             new Dictionary<string, string> { ["_dwn"] = "dwn/a.mdl", ["_sho"] = "sho/a.mdl" },
                                             new Dictionary<string, string> { ["_dwn"] = "dwn/a.mdl", ["_sho"] = "sho/a.mdl" }, "New");
        Assert.Equal("Shared", joined);
        Assert.Equal(["_top"], Guard(["M"], Worn(Top, "a/m_top.mdl")).Changed(Size, [joined], (joined, "M")));
    }

    // ── what counts as a change ──────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-29")]
    public void Another_races_path_for_a_none_piece_is_a_change()
    {
        Author(Option("M", (Top, "a/top.mdl"), (Legs, "a/dwn.mdl")),
               Option("Raced", (Top, "a/top.mdl"), (TopOther, "a/raced.mdl"), (Legs, "a/dwn2.mdl")));
        Assert.Equal(["_top"], Guard(["M"], Worn(Top, "a/top.mdl")).Changed(Size, ["Raced"]));
        Assert.Empty(Guard(["Raced"], Worn(Top, "a/top.mdl")).Changed(Size, ["Raced"]));   // there already
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-29")]
    public void An_existing_size_adding_another_races_path_is_passed_over()
    {
        Author(Option("M", (Gloves, "a/glv.mdl"), (Legs, "a/dwn.mdl")),
               Option("Raced", (Gloves, "a/glv.mdl"), (Gloves.Replace("c0201", "c0401"), "a/raced.mdl"), (Legs, "a/dwn.mdl")));
        ByHand("Existing", Legs, "Raced");
        Assert.NotNull(FindLegs(Guard(["M"])));
        Assert.Null(FindLegs(Guard(["M"], Worn(Gloves, "a/glv.mdl"))));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-30")]
    public void In_a_multi_choice_group_files_are_compared_as_a_set()
    {
        Author(Option("A", (Top, "a/top.mdl")), Option("B", (Top, "a/two.mdl")), Option("C", (Legs, "a/dwn.mdl")));
        var a = Guard(["A", "C"], Worn(Top, "a/top.mdl"));
        Assert.Equal(["_top"], a.Changed(Size, ["A", "C", "B"]));
        var both = Guard(["A", "B"], Worn(Top, "a/top.mdl"));
        Assert.Empty(both.Changed(Size, ["B", "A", "C"]));
        // The selection as it is, but the save adds a path to an option already ticked.
        Assert.Equal(["_top"], a.Changed(Size, ["A", "C"], ("C", "B")));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-31")]
    public void An_outranked_group_does_not_hold_the_refit()
    {
        Outfit();
        Assert.Empty(Guard(["M"], Worn(Top, null)).Changed(Size, ["L"]));             // another mod's
        Assert.Empty(Guard(["M"], Worn(Top, "b/high.mdl")).Changed(Size, ["L"]));     // another group's
        // Drawn from a copy of ours or a live preview: what it is made from can't be told, so it counts.
        Assert.Equal(["_top"], Guard(["M"], Worn(Top, null, unsure: true)).Changed(Size, ["L"]));
        Assert.Empty(Guard(["M"], Worn(Top, null, unsure: true)).Changed(Size, ["Long"]));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-32")]
    public void An_unreadable_manifest_counts_as_a_change()
    {
        Outfit();
        string meta = Path.Combine(root, PenumbraModMeta.MetaFile);
        NoneGuard Read(params NoneGuard.Piece[] pieces) => new(PenumbraModMeta.TryReadAllRedirects(root), _ => ["M"], pieces);
        using (new FileStream(meta, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(["_top"], Read(Worn(Top, "a/m_top.mdl")).Changed(Size, ["Long"]));
        File.WriteAllText(meta, "{ broken");
        var guard = Read(Worn(Top, "a/m_top.mdl"));
        Assert.True(guard.Unreadable);
        Assert.Equal(["_top"], guard.Changed(Size, ["M"]));
        Assert.Empty(Read().Changed(Size, ["L"]));   // no None piece worn: nothing to lose
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-32")]
    public void No_answer_from_penumbra_counts_as_a_change()
    {
        Author(Option("M", (Top, "a/m_top.mdl"), (Legs, "a/m_dwn.mdl")), Option("NoTop", (Legs, "a/n_dwn.mdl")),
               Option("L", (Top, "a/l_top.mdl"), (Legs, "a/l_dwn.mdl")));
        NoneGuard Over(Dictionary<string, List<string>>? options, NoneGuard.Piece chest) => NoneGuard.Over(Redirects, options, [chest]);
        var ticked = new Dictionary<string, List<string>> { ["size"] = ["M"] };   // group names in any case
        var drawn = Worn(Top, "a/m_top.mdl");

        // The settings could not be read: also an option without the piece is refused.
        Assert.Equal(["_top"], Over(null, drawn).Changed(Size, ["NoTop"]));
        Assert.True(Over(null, drawn).Unreadable);
        Assert.Equal(["_top"], Over(ticked, drawn).Changed(Size, ["NoTop"]));
        Assert.Empty(Over(ticked, drawn).Changed(Size, ["M"]));
        // Read, with nothing ticked in the group: not the same as no answer.
        var none = Over([], Worn(Top, null));
        Assert.False(none.Unreadable);
        // A mod just made for the game's own gear has no settings yet: nothing ticked, so its refit goes on.
        Assert.Null(AutoRefitWatcher.TickedIn(null, "New"));
        Assert.Empty(AutoRefitWatcher.TickedIn(new Dictionary<string, Proteus.Interop.PenumbraBridge.ModSettingsSnapshot>(), "New")!);
        Assert.Contains("new NoneLook(TickedIn(effective, dir), pieces)", SourceText.Read(Looking));
        Assert.Empty(none.Changed(Size, ["NoTop"]));

        // The file drawn could not be told: never taken for another mod's.
        Assert.Equal(["_top"], Over(ticked, Worn(Top, null, unsure: true)).Changed(Size, ["L"]));
        InOrder(SourceText.Method(Looking, "private NoneLook? LookAtNone("), "Unsure: modsRoot == null || resolved == null");
        Assert.Contains("NoneGuard.Over(redirects, Options, Pieces)", SourceText.Read(Looking));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-33")]
    public void Starting_to_supply_a_none_piece_is_a_change()
    {
        List<PenumbraModMeta.Redirect> mod =
        [
            new(Legs, "a/dwn.mdl", Size + " / A"), new(Legs, "a/dwn.mdl", Size + " / B"), new(Top, "a/top.mdl", Size + " / B"),
        ];
        NoneGuard On(string ticked, string? drawn, params PenumbraModMeta.Redirect[] more)
            => new([.. mod, .. more], g => g == Size ? [ticked] : [], [Worn(Top, drawn)]);
        Assert.Equal(["_top"], On("A", null).Changed(Size, ["B"]));
        Assert.Equal(["_top"], On("A", "d/top.mdl").Changed(Size, ["B"]));
        Assert.Empty(On("A", "a/top.mdl").Changed(Size, ["B"]));
        // The group stops: default data takes over, unless another group might.
        Assert.Empty(On("B", "a/top.mdl", new PenumbraModMeta.Redirect(Top, "a/top.mdl", "")).Changed(Size, ["A"]));
        Assert.Equal(["_top"], On("B", "a/top.mdl", new PenumbraModMeta.Redirect(Top, "d/top.mdl", "")).Changed(Size, ["A"]));
        Assert.Equal(["_top"], On("B", "a/top.mdl", new(Top, "a/top.mdl", ""), new(Top, "o/top.mdl", "Other / X")).Changed(Size, ["A"]));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-27")]
    public void With_no_none_piece_nothing_is_held()
    {
        Outfit();
        Assert.Empty(Guard(["M"]).Changed(Size, ["L"]));
        // No part None: the look stops there, and no redirects are read.
        InOrder(SourceText.Method(Looking, "private NoneLook? LookAtNone("), "NoneSlots(r);", "if (none.Count == 0) return null;",
                "GetActivePlayerModelPaths(", "GetCollectionModSettings(");
        InOrder(SourceText.Method(Looking, "private async Task<NoneGuard?> NoneGuardFor("), "is not { } look) return null;",
                "TryReadAllRedirects(");
        InOrder(SourceText.Method(Watcher, "private async Task<string?> Apply("), "noneSet = NoneSlots(r).Count > 0;",
                "noneSet ? PenumbraModMeta.TryReadAllRedirects(root) : null;");
    }

    private static void InOrder(string text, params string[] parts)
    {
        int from = 0;
        foreach (string part in parts)
        {
            int at = text.IndexOf(part, from, StringComparison.Ordinal);
            Assert.True(at >= 0, $"\"{part}\" is missing or out of order");
            from = at + part.Length;
        }
    }

    // ── where it is asked ────────────────────────────────────────────────────

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-23")]
    [Trait("Plan", "EDGE-refit-part-none-24")]
    [Trait("Plan", "EDGE-refit-part-none-26")]
    [Trait("Plan", "EDGE-refit-part-none-27")]
    [Trait("Plan", "EDGE-refit-part-none-32")]
    public void The_guard_is_asked_before_every_save_and_switch()
    {
        InOrder(SourceText.Method(Watcher, "private async Task<string?> Apply("), "TryReadAllRedirects(root)", "GivesWayToPick(",
                "LookAtNone(", "LeftForNone(", ".Changed(", "throw new OperationCanceledException(", "penumbra.SetModOption(");
        InOrder(SourceText.Method(Watcher, "private async Task<bool> SwitchToAuthorSize("), "authored = both;", "WouldChange(", "return false;",
                "if (r.Remake != null)", "is already the author's", "WouldChange(", "return false;", "await Apply(");
        string letBe = SourceText.Method(Watcher, "private async Task<bool> LetBeOrPutBack(");
        InOrder(letBe, "if (root == null) return false;", "HeldByNone(saving: true)", "HeldByNone(saving: false)", "await Apply(");
        Assert.DoesNotContain("return false;", letBe[(letBe.IndexOf("if (root == null) return false;", StringComparison.Ordinal) + 32)..]);
        InOrder(SourceText.Method("Proteus/Services/AutoRefit/AutoRefitWatcher.ExistingSize.cs", "private async Task<bool> SwitchToExisting("),
                "NoneGuardFor(", "Allows =", "WouldChange(", "await Apply(");
        Assert.Contains("!q.Allows(group, e.Name)", SourceText.Read("Proteus/Services/AutoRefit/ExistingSize.cs"));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-28")]
    public void A_piece_left_for_a_none_one_says_so_under_the_setting()
    {
        string left = SourceText.Method(Looking, "private bool LeftForNone(");
        Assert.Contains("Chat.AutoRefit.HeldByNone.Fmt", left);
        Assert.Contains("Say(", left);
        Assert.Contains("onTarget: false", left);
        Assert.Contains("Select(SlotName)", left);
        Assert.DoesNotContain(" Chat(", left);
        Assert.DoesNotContain("Fail(", left);
        foreach (string method in new[] { "private async Task<bool> SwitchBackToSource(", "private async Task<bool> LetBeOrPutBack(", "private async Task<string?> Apply(" })
            Assert.Contains("LeftForNone(", SourceText.Method(Watcher, method));
    }

    [Fact]
    [Trait("Plan", "EDGE-refit-part-none-34")]
    public void A_blank_character_uses_the_walks_pieces()
    {
        string look = SourceText.Method(Looking, "private NoneLook? LookAtNone(");
        Assert.Contains("HasBodySlotModel(models)", look);
        Assert.Contains("r.BodyPaths", look);
        // Drawn from a copy of ours or a live preview: marked so, never taken for another mod's.
        InOrder(look, "ManagedModDir", "Unsure: modsRoot == null || resolved == null || ours", "LiveBrushPreview.IsPreviewFile");
        Assert.Contains("BodyPaths:", SourceText.Method(Watcher, "private string WalkSlot("));
    }
}
