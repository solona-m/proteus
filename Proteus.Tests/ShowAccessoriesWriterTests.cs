using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Proteus.Services;
using Proteus.Services.ShowAccessories;
using Xunit;
using static Proteus.Services.ShowAccessories.ShowAccessoriesPlan;

namespace Proteus.Tests;

/// <summary>A mod folder with a v4 manifest, for the "Show necklaces and bracelets" tests.</summary>
internal sealed class ShowAccessoriesKit : IDisposable
{
    internal const int Set = 330;
    internal const ulong Vanilla = 0x270B, ShowsBoth = 0x3F0B, NecklaceOnly = 0x2F0B;
    internal const string TopPath = "chara/equipment/e0330/model/c0201e0330_top.mdl";

    internal readonly string Mods = Directory.CreateTempSubdirectory("proteus-showacc-").FullName;
    internal string Root { get; private set; }

    internal ShowAccessoriesKit(string manifest)
    {
        Root = Path.Combine(Mods, "Dress");
        Directory.CreateDirectory(Root);
        File.WriteAllText(Meta, manifest);
    }

    internal string Meta => Path.Combine(Root, "meta.json");
    internal string RecordFile => Path.Combine(Root, "Proteus", ShowAccessoriesWriter.RecordFile);
    internal string Text => File.ReadAllText(Meta);

    internal static ulong? Game(int set) => Vanilla;

    internal static string Eqp(ulong entry, string set = "330")
        => $$$"""{"Type":"Eqp","Manipulation":{"Entry":{{{entry}}},"SetId":{{{set}}},"Slot":"Body"}}""";

    internal static string Manifest(string defaultManips, string groups = "", string version = "1.0.0")
        => $$"""
           {"FileVersion":4,"Name":"Dress","Author":"Someone","Version":"{{version}}","Custom":{"Kept":[1,2]},
            "DefaultData":{"Files":{"{{TopPath}}":"top.mdl"},"FileSwaps":{},"Manipulations":[{{defaultManips}}]},
            "Groups":[{{groups}}]}
           """;

    internal static string Sizes(string small, string large)
        => $$"""
           {"Name":"Size","Type":"Single","Priority":3,"Options":[
             {"Name":"Small","Files":{"{{TopPath}}":"s.mdl"},"Manipulations":[{{small}}]},
             {"Name":"Large","Files":{"{{TopPath}}":"l.mdl"},"Manipulations":[{{large}}]}]}
           """;

    /// <summary>Plan and write, as a walk does, for the collection serving <paramref name="effective"/>.</summary>
    internal ShowAccessoriesWriter.Applied Show(ulong? effective = null, Func<bool>? mayWrite = null)
        => ShowAccessoriesWriter.Apply(Root, Set, Plan(effective).Edits, mayWrite ?? (() => true), out _);

    internal Verdict Plan(ulong? effective = null)
    {
        Assert.True(ShowAccessoriesWriter.TryReadRecord(Root, out var r));
        return Judge(Set, Vanilla, effective, ShowAccessoriesWriter.OwnEntries(PenumbraModMeta.TryReadContainerEqp(Root)!, r, Set),
                     PenumbraModMeta.AmbiguousContainers(Root));
    }

    internal ulong? At(string group = "", string? option = null, int? index = null)
        => PenumbraModMeta.TryReadContainerEqp(Root)!.Entries
            .Where(e => e.Container.SameAs(new PenumbraModMeta.ContainerRef(group, option, index))).Select(e => (ulong?)e.Entry).SingleOrDefault();

    internal void Edit(Action<JsonObject> edit)
    {
        var m = JsonNode.Parse(Text)!.AsObject();
        edit(m);
        File.WriteAllText(Meta, m.ToJsonString());
    }

    internal (ShowAccessoriesWriter.Undone Result, int Removed, int Kept) Undo(bool decline = true)
        => (ShowAccessoriesWriter.UndoItem(Root, Set, decline, Game, out var removed, out var kept, out _), removed, kept);

    internal ShowAccessoriesWriter.Reconciled Reconcile() => ShowAccessoriesWriter.Reconcile(Root, Game);

    internal void MoveTo(string name)
    {
        var to = Path.Combine(Mods, name);
        Directory.Move(Root, to);
        Root = to;
    }

    public void Dispose() => Directory.Delete(Mods, true);
}

/// <summary>
/// "Show necklaces and bracelets" on disk: the edit, its record, and every way the mod can change under it. SENSITIVE
/// writer: these stay in the quick suite.
/// </summary>
public class ShowAccessoriesWriterTests
{
    private static JsonNode? Json(string text) => JsonNode.Parse(text);
    private static void Same(string expected, string actual) => Assert.True(JsonNode.DeepEquals(Json(expected), Json(actual)), actual);

    [Fact] // [AC-show-accessories-1]
    public void EditEqp_keeps_every_other_key_and_order()
    {
        const string combining = """
            {"Name":"Mix","Type":"Combining","Options":[{"Name":"A"}],"Containers":[
              {"Files":{},"Manipulations":[{"Type":"Eqp","Manipulation":{"Entry":9995,"SetId":"330","Slot":"Body"}}]},
              {"Files":{"a":"b"},"Manipulations":[]}]}
            """;
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest(
            """{"Type":"Eqp","Manipulation":{"Entry":7,"SetId":330,"Slot":"Legs"}},{"Type":"Est","Manipulation":{"Entry":1}}""", combining));
        var before = k.Text;
        Assert.Equal(ShowAccessoriesWriter.Applied.Written, k.Show());
        Assert.Equal(ShowAccessoriesKit.ShowsBoth, k.At("Mix", null, 0));
        Assert.Equal(["FileVersion", "Name", "Author", "Version", "Custom", "DefaultData", "Groups"],
                     Json(k.Text)!.AsObject().Select(p => p.Key));
        // The set id keeps its spelling, and the edit taken back out leaves the manifest as it was.
        Assert.Equal(JsonValueKind.String, Json(k.Text)!["Groups"]![0]!["Containers"]![0]!["Manipulations"]![0]!["Manipulation"]!["SetId"]!.GetValueKind());
        Assert.Equal((ShowAccessoriesWriter.Undone.Restored, 2, 0), k.Undo());
        Same(before, k.Text);
    }

    [Fact] // [AC-show-accessories-2] [AC-show-accessories-6]
    public void Undo_restores_the_manifest_and_declines()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest("",
            ShowAccessoriesKit.Sizes(ShowAccessoriesKit.Eqp(ShowAccessoriesKit.Vanilla), ShowAccessoriesKit.Eqp(ShowAccessoriesKit.NecklaceOnly & ~Necklace))));
        var before = k.Text;
        k.Show();
        Assert.Equal(ShowAccessoriesKit.ShowsBoth, k.At());
        Assert.Equal(ShowAccessoriesKit.ShowsBoth, k.At("Size", "Small"));
        Assert.Equal(ShowAccessoriesKit.ShowsBoth, k.At("Size", "Large"));
        Assert.Equal((ShowAccessoriesWriter.Undone.Restored, 3, 0), k.Undo());
        Same(before, k.Text);
        Assert.True(ShowAccessoriesWriter.TryReadRecord(k.Root, out var r));
        Assert.Empty(r!.Items);
        Assert.Equal(["e0330 Body"], r.Declined);
    }

    [Fact] // [AC-show-accessories-6]
    public void Show_now_lifts_the_decline()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest(""));
        k.Show();
        k.Undo();
        ShowAccessoriesWriter.AskAgain(k.Root, ShowAccessoriesKit.Set);
        Assert.False(File.Exists(k.RecordFile));
        Assert.False(Directory.Exists(Path.GetDirectoryName(k.RecordFile)));   // nothing left behind
        Assert.Equal(ShowAccessoriesWriter.Applied.Written, k.Show());
        Assert.Equal((ShowAccessoriesWriter.Undone.Restored, 1, 0), k.Undo(decline: false));
        Assert.False(File.Exists(k.RecordFile));
    }

    [Fact] // [AC-show-accessories-6]
    public void Every_write_holds_the_manifest_lock()
    {
        var source = File.ReadAllText(OldBiboSkinStageTests.SourcePath("Proteus/Services/ShowAccessories/ShowAccessoriesWriter.cs"));
        foreach (var method in new[] { "internal static Reconciled Reconcile(", "internal static Applied Apply(", "internal static Undone UndoItem(", "internal static void AskAgain(" })
        {
            var at = source.IndexOf(method, StringComparison.Ordinal);
            Assert.True(at > 0, method);
            var body = source[at..];
            int gate = body.IndexOf("lock (ModManifestLock.Gate)", StringComparison.Ordinal);
            Assert.True(gate > 0 && gate < body.IndexOf("TryReadRecord(", StringComparison.Ordinal), method);
        }
    }

    [Fact] // [EDGE-show-accessories-4]
    public void Legacy_folder_is_refused()
    {
        using var k = new ShowAccessoriesKit("""{"FileVersion":3,"Name":"Old"}""");
        var before = k.Text;
        var edits = Judge(ShowAccessoriesKit.Set, ShowAccessoriesKit.Vanilla, null, [], new System.Collections.Generic.HashSet<PenumbraModMeta.ContainerRef>()).Edits;
        Assert.Equal(ShowAccessoriesWriter.Applied.Failed, ShowAccessoriesWriter.Apply(k.Root, ShowAccessoriesKit.Set, edits, () => true, out _));
        Assert.Equal(before, k.Text);
        Assert.False(File.Exists(k.RecordFile));
    }

    [Fact] // [EDGE-show-accessories-11] [EDGE-show-accessories-16]
    public void Changed_or_held_manifest_writes_nothing()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest("",
            ShowAccessoriesKit.Sizes(ShowAccessoriesKit.Eqp(ShowAccessoriesKit.Vanilla), ShowAccessoriesKit.Eqp(ShowAccessoriesKit.Vanilla))));
        var plan = k.Plan();
        k.Edit(m => m["Groups"]![0]!["Options"]![1]!["Manipulations"]![0]!["Manipulation"]!["Entry"] = 1);
        var now = k.Text;
        Assert.Equal(ShowAccessoriesWriter.Applied.Changed, ShowAccessoriesWriter.Apply(k.Root, ShowAccessoriesKit.Set, plan.Edits, () => true, out _));
        Assert.Equal(now, k.Text);                        // not even the option that still matched
        Assert.False(File.Exists(k.RecordFile));

        Assert.Equal(ShowAccessoriesWriter.Applied.Stopped, k.Show(mayWrite: () => false));
        using (new FileStream(k.Meta, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(ShowAccessoriesWriter.Applied.Failed, ShowAccessoriesWriter.Apply(k.Root, ShowAccessoriesKit.Set, plan.Edits, () => true, out _));
        Assert.Equal(now, k.Text);
        Assert.False(File.Exists(k.RecordFile));
    }

    [Fact] // [EDGE-show-accessories-12]
    public void Crash_after_each_step_is_settled()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest(""));
        var before = k.Text;
        k.Show();
        var after = k.Text;
        void Pending() => File.WriteAllText(k.RecordFile, File.ReadAllText(k.RecordFile).Replace("\"Pending\": false", "\"Pending\": true"));

        Pending();                          // the manifest landed, the settling did not
        Assert.Empty(k.Reconcile().ChangedSince);
        Assert.True(ShowAccessoriesWriter.TryReadRecord(k.Root, out var r));
        Assert.False(r!.Find(ShowAccessoriesKit.Set)!.Pending);

        Pending();                          // the record landed, the manifest did not
        File.WriteAllText(k.Meta, before);
        Assert.Empty(k.Reconcile().ChangedSince);
        Assert.False(File.Exists(k.RecordFile));
        Assert.Equal(ShowAccessoriesWriter.Applied.Written, k.Show());
        Same(after, k.Text);
    }

    [Fact] // [AC-show-accessories-6] [EDGE-show-accessories-12]
    public void Undo_cut_short_after_the_manifest_landed_stays_undone()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest(""));
        var before = k.Text;
        k.Show();
        // The game dies between the two writes.
        Assert.Throws<OperationCanceledException>(() => ShowAccessoriesWriter.UndoItem(k.Root, ShowAccessoriesKit.Set, true,
            ShowAccessoriesKit.Game, out _, out _, out _, landed: () => throw new OperationCanceledException()));
        Same(before, k.Text);
        k.Reconcile();
        Assert.True(ShowAccessoriesWriter.TryReadRecord(k.Root, out var r));
        Assert.Empty(r!.Items);
        Assert.True(r.IsDeclined(ShowAccessoriesKit.Set));   // or the next walk would write it again
    }

    [Fact] // [EDGE-show-accessories-12] [EDGE-show-accessories-14]
    public void Undo_cut_short_never_takes_a_hand_edited_entry_for_ours()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest("",
            ShowAccessoriesKit.Sizes(ShowAccessoriesKit.Eqp(ShowAccessoriesKit.NecklaceOnly), "")));
        k.Show();
        k.Edit(m => m["Groups"]![0]!["Options"]![0]!["Manipulations"]![0]!["Manipulation"]!["Entry"] = ShowAccessoriesKit.Vanilla);
        Assert.Throws<OperationCanceledException>(() => ShowAccessoriesWriter.UndoItem(k.Root, ShowAccessoriesKit.Set, true,
            ShowAccessoriesKit.Game, out _, out _, out _, landed: () => throw new OperationCanceledException()));
        Assert.Equal((ShowAccessoriesWriter.Undone.Restored, 0, 1), k.Undo());
        Assert.Equal(ShowAccessoriesKit.Vanilla, k.At("Size", "Small"));        // theirs, both times
        Assert.Null(k.At());
    }

    [Fact] // [AC-show-accessories-6] [EDGE-show-accessories-12]
    public void Undo_whose_record_cannot_be_settled_still_reports_what_it_put_back()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest(""));
        var before = k.Text;
        k.Show();
        FileStream? held = null;
        try
        {
            Assert.Equal(ShowAccessoriesWriter.Undone.Restored, ShowAccessoriesWriter.UndoItem(k.Root, ShowAccessoriesKit.Set, true,
                ShowAccessoriesKit.Game, out var removed, out var kept, out _,
                landed: () => held = new FileStream(k.RecordFile, FileMode.Open, FileAccess.Read, FileShare.Read)));
            Assert.Equal((1, 0), (removed, kept));           // so the walk reloads the mod
            Assert.NotNull(held);
        }
        finally { held?.Dispose(); }
        Same(before, k.Text);
        k.Reconcile();
        Assert.True(ShowAccessoriesWriter.TryReadRecord(k.Root, out var r));
        Assert.Empty(r!.Items);
        Assert.True(r.IsDeclined(ShowAccessoriesKit.Set));
    }

    [Fact] // [AC-show-accessories-6] [EDGE-show-accessories-11]
    public void Undo_refused_by_the_manifest_leaves_the_record_as_it_was()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest(""));
        k.Show();
        var record = File.ReadAllText(k.RecordFile);
        // Readable, but not to be replaced.
        using (new FileStream(k.Meta, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal((ShowAccessoriesWriter.Undone.Failed, 0, 0), k.Undo());
        Assert.Equal(record, File.ReadAllText(k.RecordFile));
        Assert.Equal((ShowAccessoriesWriter.Undone.Restored, 1, 0), k.Undo());
    }

    [Theory] // [EDGE-show-accessories-13]
    [InlineData("{ not json")]
    [InlineData("""{"Version":2,"Items":[],"Declined":[]}""")]
    [InlineData("""{"Version":1,"Items":[null],"Declined":[]}""")]
    [InlineData("""{"Version":1,"Items":null,"Declined":[]}""")]
    [InlineData("null")]
    public void Bad_record_never_writes_or_throws(string record)
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest(""));
        var plan = k.Plan();
        var before = k.Text;
        Directory.CreateDirectory(Path.GetDirectoryName(k.RecordFile)!);
        File.WriteAllText(k.RecordFile, record);
        Assert.False(k.Reconcile().Readable);
        Assert.Equal(ShowAccessoriesWriter.Applied.RecordUnreadable, ShowAccessoriesWriter.Apply(k.Root, ShowAccessoriesKit.Set, plan.Edits, () => true, out _));
        Assert.Equal(ShowAccessoriesWriter.Undone.Failed, k.Undo().Result);
        ShowAccessoriesWriter.AskAgain(k.Root, ShowAccessoriesKit.Set);
        Assert.Equal(before, k.Text);
        Assert.Equal(record, File.ReadAllText(k.RecordFile));
    }

    private static void SetDefault(JsonObject m, ulong entry) => m["DefaultData"]!["Manipulations"]![0]!["Manipulation"]!["Entry"] = entry;

    [Fact] // [EDGE-show-accessories-14]
    public void User_change_is_kept_and_not_rewritten()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest("",
            ShowAccessoriesKit.Sizes(ShowAccessoriesKit.Eqp(ShowAccessoriesKit.Vanilla), "")));
        k.Show();
        k.Edit(m => SetDefault(m, ShowAccessoriesKit.Vanilla));
        var theirs = k.Text;
        Assert.Contains(ShowAccessoriesKit.Set, k.Reconcile().ChangedSince);
        Assert.Contains(ShowAccessoriesKit.Set, k.Reconcile().ChangedSince);   // still so on the next walk
        Assert.Equal(theirs, k.Text);
        Assert.Equal((ShowAccessoriesWriter.Undone.Restored, 1, 1), k.Undo());
        Assert.Equal(ShowAccessoriesKit.Vanilla, k.At());                       // theirs, kept
        Assert.Equal(ShowAccessoriesKit.Vanilla, k.At("Size", "Small"));        // ours, put back
    }

    [Fact] // [EDGE-show-accessories-14] [EDGE-show-accessories-28]
    public void User_change_stands_when_proteus_adds_files_later()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest("", ShowAccessoriesKit.Sizes("", "")));
        k.Show();
        k.Edit(m => SetDefault(m, ShowAccessoriesKit.Vanilla));                 // hidden again by hand
        Assert.Contains(ShowAccessoriesKit.Set, k.Reconcile().ChangedSince);
        Refit(k, "Rue+ — Small");                                               // the mod's files change after that
        Assert.Contains(ShowAccessoriesKit.Set, k.Reconcile().ChangedSince);
        Assert.Contains(ShowAccessoriesKit.Set, k.Reconcile().ChangedSince);
        ShowAccessoriesWriter.AskAgain(k.Root, ShowAccessoriesKit.Set);         // until they ask for it
        Assert.Empty(k.Reconcile().ChangedSince);
        Assert.Equal(ShowAccessoriesWriter.Applied.Written, k.Show(ShowAccessoriesKit.Vanilla));
    }

    [Fact] // [EDGE-show-accessories-15]
    public void Update_without_a_version_bump_is_judged_afresh()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest(""));
        k.Show();
        File.WriteAllText(k.Meta, ShowAccessoriesKit.Manifest("").Replace("top.mdl\"", "new/top.mdl\""));
        // Our entry is gone with the old files: the piece is the author's again.
        Assert.Empty(k.Reconcile().ChangedSince);
        Assert.False(File.Exists(k.RecordFile));
        Assert.Equal(ShowAccessoriesWriter.Applied.Written, k.Show());
    }

    [Fact] // [EDGE-show-accessories-20]
    public void Reconciling_an_intact_mod_rewrites_nothing()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest(""));
        k.Show();
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(k.RecordFile, stamp);
        File.SetLastWriteTimeUtc(k.Meta, stamp);
        k.Reconcile();
        Assert.Empty(k.Plan(ShowAccessoriesKit.ShowsBoth).Edits);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(k.RecordFile));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(k.Meta));
    }

    [Fact] // [EDGE-show-accessories-22]
    public void Undo_works_after_the_folder_moves()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest(""));
        var before = k.Text;
        k.Show();
        k.MoveTo("Dress renamed");
        Assert.Equal((ShowAccessoriesWriter.Undone.Restored, 1, 0), k.Undo());
        Same(before, k.Text);
    }

    [Fact] // [EDGE-show-accessories-23]
    public void Undo_with_nothing_recorded_says_so()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest(""));
        Assert.Equal((ShowAccessoriesWriter.Undone.NothingRecorded, 0, 0), k.Undo());
        Assert.False(File.Exists(k.RecordFile));
    }

    private static void Refit(ShowAccessoriesKit k, string option)
        => Assert.True(BodyRetargetWriter.Save(k.Root, "Size", ShowAccessoriesKit.TopPath, "Rue+", "Bibo+ — Small",
                                               [new BodyRetargetWriter.Refit(option, [1, 2, 3], "Rue+ Small")], fromOption: "Small").Ok);

    [Fact] // [AC-show-accessories-6] [EDGE-show-accessories-28]
    public void Refit_after_edit_then_undo_restores_the_new_size()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest("",
            ShowAccessoriesKit.Sizes(ShowAccessoriesKit.Eqp(ShowAccessoriesKit.Vanilla), ShowAccessoriesKit.Eqp(ShowAccessoriesKit.Vanilla))));
        k.Show();
        Refit(k, "Rue+ — Small");
        Assert.Equal(ShowAccessoriesKit.ShowsBoth, k.At("Size", "Rue+ — Small"));   // the refit carried our entry over
        // A copy made by hand is theirs.
        k.Edit(m => m["Groups"]![0]!["Options"]!.AsArray().Add(Json($$"""{"Name":"Mine","Files":{},"Manipulations":[{{ShowAccessoriesKit.Eqp(ShowAccessoriesKit.ShowsBoth)}}]}""")));
        k.Reconcile();
        Assert.Equal((ShowAccessoriesWriter.Undone.Restored, 4, 0), k.Undo());
        Assert.Equal(ShowAccessoriesKit.Vanilla, k.At("Size", "Rue+ — Small"));
        Assert.Equal(ShowAccessoriesKit.ShowsBoth, k.At("Size", "Mine"));
        Assert.Null(k.At());
    }

    private static void RemoveSmall(JsonObject m) => m["Groups"]![0]!["Options"]!.AsArray().RemoveAt(0);

    [Fact] // [EDGE-show-accessories-29]
    public void Option_removed_then_undo_restores_the_rest()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest("",
            ShowAccessoriesKit.Sizes(ShowAccessoriesKit.Eqp(ShowAccessoriesKit.Vanilla), ShowAccessoriesKit.Eqp(ShowAccessoriesKit.Vanilla))));
        k.Show();
        k.Edit(RemoveSmall);
        k.Reconcile();                                       // the walk the change brings, and the one after it
        k.Reconcile();
        Assert.Equal((ShowAccessoriesWriter.Undone.Restored, 2, 1), k.Undo());
        Assert.Equal(ShowAccessoriesKit.Vanilla, k.At("Size", "Large"));
        Assert.Null(k.At());
    }

    [Fact] // [EDGE-show-accessories-41]
    public void Refit_undo_then_walk_then_undo_restores_the_rest()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest("",
            ShowAccessoriesKit.Sizes(ShowAccessoriesKit.Eqp(ShowAccessoriesKit.Vanilla), "")));
        k.Show();
        Refit(k, "Rue+ — Small");
        k.Reconcile();                                       // adopted
        k.Edit(m =>                                          // auto refit's Undo takes the size out again
        {
            var options = m["Groups"]![0]!["Options"]!.AsArray();
            options.Remove(options.Single(o => o!["Name"]!.GetValue<string>() == "Rue+ — Small"));
        });
        Assert.Empty(k.Reconcile().ChangedSince);            // the files changed too, yet ours are intact
        Assert.Equal((ShowAccessoriesWriter.Undone.Restored, 2, 0), k.Undo());
        Assert.Equal(ShowAccessoriesKit.Vanilla, k.At("Size", "Small"));
        Assert.Null(k.At());
    }

    [Fact] // [EDGE-show-accessories-30]
    public void Identical_reinstall_with_and_without_the_record()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest(""));
        var original = k.Text;
        k.Show();
        File.WriteAllText(k.Meta, original);                 // copied over: the record stayed
        Assert.Contains(ShowAccessoriesKit.Set, k.Reconcile().ChangedSince);
        ShowAccessoriesWriter.AskAgain(k.Root, ShowAccessoriesKit.Set);
        Assert.Equal(ShowAccessoriesWriter.Applied.Written, k.Show());

        Directory.Delete(Path.GetDirectoryName(k.RecordFile)!, true);   // the folder replaced: the record went too
        File.WriteAllText(k.Meta, original);
        Assert.Empty(k.Reconcile().ChangedSince);
        Assert.Equal(ShowAccessoriesWriter.Applied.Written, k.Show());
    }

    [Fact] // [EDGE-show-accessories-21]
    public void Our_added_entry_is_told_from_the_mods_own()
    {
        using var k = new ShowAccessoriesKit(ShowAccessoriesKit.Manifest(""));
        k.Show();
        JsonElement First() => JsonDocument.Parse(k.Text).RootElement.GetProperty("DefaultData").GetProperty("Manipulations")[0].Clone();
        Assert.True(ShowAccessoriesWriter.AddedByUs(k.Root, First()));
        k.Edit(m => SetDefault(m, 1));
        Assert.False(ShowAccessoriesWriter.AddedByUs(k.Root, First()));
    }
}
